using System.Text.Json;
using LearnFast.Agent.Serialization;
using LearnFast.Contracts.Cook;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;

namespace LearnFast.Agent.Workflows;

/// <summary>
/// V2 冒烟用两段式 MAF 工作流：规划生成摘要 → 人工确认门（<see cref="RequestPort"/>）→ 装配输出。
/// </summary>
/// <remarks>
/// 用于验证 <see cref="CheckpointManager.CreateJson"/> 与 <see cref="FileSystemJsonCheckpointStore"/>
/// 在 NativeAOT 和重启恢复场景下的事件流与检查点序列化行为。
/// </remarks>
public static class CookSmokeWorkflow
{
    public const string OutlineApprovalPortId = "outline_approval_port";

    public static Workflow Build()
    {
        var planExecutor = new PlanStageExecutor();
        var approvalPort = RequestPort.Create<string, string>(OutlineApprovalPortId);
        var finalizeExecutor = new FinalizeStageExecutor();

        return new WorkflowBuilder(planExecutor)
            .WithName("LearnFast.CookSmoke")
            .AddEdge(planExecutor, approvalPort)
            .AddEdge(approvalPort, finalizeExecutor)
            .WithOutputFrom(finalizeExecutor)
            .Build();
    }

    private static readonly JsonSerializerOptions CachedCheckpointJsonOptions = CreateCheckpointJsonOptions();

    public static CheckpointScope CreateFileCheckpointScope(DirectoryInfo checkpointDirectory)
    {
        ArgumentNullException.ThrowIfNull(checkpointDirectory);
        checkpointDirectory.Create();

        var store = new FileSystemJsonCheckpointStore(checkpointDirectory);
        return new CheckpointScope(CheckpointManager.CreateJson(store, CachedCheckpointJsonOptions), store);
    }

    private static JsonSerializerOptions CreateCheckpointJsonOptions()
    {
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        jsonOptions.TypeInfoResolverChain.Add(AgentToolJsonContext.Default);
        return jsonOptions;
    }

    /// <summary>
    /// 绑定 <see cref="CheckpointManager"/> 与底层 <see cref="FileSystemJsonCheckpointStore"/> 的生命周期，
    /// 确保 Windows 下退出时释放 <c>index.jsonl</c> 文件句柄。
    /// </summary>
    public sealed class CheckpointScope(CheckpointManager manager, FileSystemJsonCheckpointStore store) : IDisposable
    {
        public CheckpointManager Manager { get; } = manager;

        public void Dispose() => store.Dispose();
    }

    private sealed class PlanStageExecutor() : Executor<string, string>("plan_stage")
    {
        public override ValueTask<string> HandleAsync(
            string message,
            IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult($"outline:{message}");
        }
    }

    private sealed class FinalizeStageExecutor() : Executor<string, CookWorkflowCheckpointPayload>("finalize_stage")
    {
        public override async ValueTask<CookWorkflowCheckpointPayload> HandleAsync(
            string message,
            IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            var payload = new CookWorkflowCheckpointPayload
            {
                RunId = "smoke-run",
                CourseId = "smoke-course",
                CurrentStage = "completed",
                OutlineApproved = string.Equals(message, "approved", StringComparison.OrdinalIgnoreCase),
                CompletedStages = ["plan", "outline_approval", "finalize"],
                OutlineSummary = message,
                UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
            };

            await context.YieldOutputAsync(payload, cancellationToken).ConfigureAwait(false);
            return payload;
        }
    }
}
