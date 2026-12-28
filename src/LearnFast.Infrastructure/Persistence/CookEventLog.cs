using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using Channels = LearnFast.Contracts.LearnFastDomainConstants.EventChannels;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;
using Stages = LearnFast.Contracts.LearnFastDomainConstants.CookStages;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>生成、续跑和本地结束共用一条事件序列。由持有课程写入权的一方打开，平行单元在同一锁内提交与发布。</summary>
internal sealed class CookEventLog : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _path;
    private readonly string _runId;
    private readonly IBridgeEventSink? _sink;
    private long? _sequence;

    internal CookEventLog(string runDirectory, string runId, IBridgeEventSink? sink)
    {
        _runId = runId;
        _sink = sink;
        _path = PathSandbox.ResolveSafePath(runDirectory, "events.jsonl");
    }

    // 接管检查稿、写入 running 之后再尝试第一条事件。首次日志写入失败时仍能从同一运行号恢复。
    private long ReadSequence()
    {
        if (!File.Exists(_path)) return 0;
        if (!LocalFile.IsRegular(_path)) throw new UnauthorizedAccessException("课程生成事件日志不可写。");
        if (File.ReadLines(_path).LastOrDefault(line => !string.IsNullOrWhiteSpace(line)) is not { } last) return 0;
        var entry = JsonSerializer.Deserialize(last, ContractsJsonContext.Default.CookEventLogEntryPayload);
        if (entry is not { Sequence: > 0 and < long.MaxValue } || entry.RunId != _runId)
            throw new InvalidDataException("无法恢复课程生成事件序号。");
        return entry.Sequence;
    }

    internal async Task AppendAsync<T>(string channel, string kind, string? runKey, Func<long, T> create, JsonTypeInfo<T> type)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var seq = checked((_sequence ?? ReadSequence()) + 1);
            var payload = create(seq);
            var entry = new CookEventLogEntryPayload(seq, channel, _runId, runKey, kind,
                JsonSerializer.Serialize(payload, type), DateTimeOffset.UtcNow.ToString("O"));
            await AtomicJsonStore.AppendLineAsync(_path, entry, ContractsJsonContext.Default.CookEventLogEntryPayload).ConfigureAwait(false);
            _sequence = seq;
            // 无 UI 调度器时订阅回调同步执行，不能让并行单元同时修改进度面板。
            _sink?.Publish(channel, payload);
        }
        finally { _gate.Release(); }
    }

    /// <summary>只在检查点提交后发布。只传稳定原因码，不把供应商的响应正文写进事件。</summary>
    internal Task ReportStopAsync(CookRunRecordPayload run)
    {
        var channel = run.EndReason switch
        {
            EndReasons.AwaitingOutlineApproval => Channels.CookApprovalRequired,
            EndReasons.Cancelled => Channels.CookCancelled,
            EndReasons.Paused or EndReasons.RateLimited => Channels.CookPaused,
            _ => Channels.CookFailed
        };
        var approval = run.EndReason == EndReasons.AwaitingOutlineApproval;
        var payload = approval
            ? new CookStageEventPayload(_runId, "outline_approval", "pending", 1, 1)
            : new CookStageEventPayload(_runId, run.Stage ?? Stages.Plan, run.EndReason,
                run.ReadyTopicIds?.Count ?? 0, run.ApprovedOutline?.Topics.Count ?? 0);
        return AppendAsync(channel, approval ? "approval_required" : run.EndReason, approval ? "plan" : null,
            _ => payload, ContractsJsonContext.Default.CookStageEventPayload);
    }

    public void Dispose() => _gate.Dispose();
}
