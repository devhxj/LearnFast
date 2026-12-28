using System.Text.Json;
using LearnFast.Agent.Serialization;
using LearnFast.Contracts.Cook;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;

namespace LearnFast.Agent.Workflows;

/// <summary>
/// 正式课程生成阶段 MAF 工作流：规划摘要 → 人工大纲确认暂停点（<see cref="RequestPort"/>）→ 确认放行检查点。
/// </summary>
/// <remarks>
/// 与 <see cref="CookSmokeWorkflow"/> 遵循相同的 NativeAOT 序列化与句柄释放约束：
/// 调用 <c>WatchStreamAsync</c> 暂停等待 UI 时须传 <c>blockOnPendingRequest: false</c>，
/// 并在退出时释放 <see cref="CookSmokeWorkflow.CheckpointScope"/> 以关闭 Windows 下 <c>index.jsonl</c> 句柄。
/// </remarks>
public static class CookPipelineWorkflow
{
    public const string OutlineApprovalPortId = "cook_outline_approval";

    public static Workflow Build(string runId, string courseId)
    {
        var plan = new PlanGateExecutor();
        var approval = RequestPort.Create<CookOutlinePayload, string>(OutlineApprovalPortId);
        var approveFinish = new ApproveFinishExecutor(runId, courseId);

        return new WorkflowBuilder(plan)
            .WithName("LearnFast.CookPipeline")
            .AddEdge(plan, approval)
            .AddEdge(approval, approveFinish)
            .WithOutputFrom(approveFinish)
            .Build();
    }

    private static readonly JsonSerializerOptions CachedCheckpointJsonOptions = CreateCheckpointJsonOptions();

    public static CookSmokeWorkflow.CheckpointScope CreateCheckpointScope(DirectoryInfo checkpointDirectory)
    {
        ArgumentNullException.ThrowIfNull(checkpointDirectory);
        checkpointDirectory.Create();

        var store = new FileSystemJsonCheckpointStore(checkpointDirectory);
        return new CookSmokeWorkflow.CheckpointScope(CheckpointManager.CreateJson(store, CachedCheckpointJsonOptions), store);
    }

    private static JsonSerializerOptions CreateCheckpointJsonOptions()
    {
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        jsonOptions.TypeInfoResolverChain.Add(AgentToolJsonContext.Default);
        jsonOptions.TypeInfoResolverChain.Add(LearnFast.Contracts.Serialization.ContractsJsonContext.Default);
        return jsonOptions;
    }

    private sealed class PlanGateExecutor() : Executor<CookOutlinePayload, CookOutlinePayload>("cook_plan_gate")
    {
        public override ValueTask<CookOutlinePayload> HandleAsync(
            CookOutlinePayload message,
            IWorkflowContext context,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(message);
    }

    private sealed class ApproveFinishExecutor(string runId, string courseId)
        : Executor<string, CookWorkflowCheckpointPayload>("cook_outline_approved")
    {
        public override async ValueTask<CookWorkflowCheckpointPayload> HandleAsync(
            string message,
            IWorkflowContext context,
            CancellationToken cancellationToken = default)
        {
            var approved = string.Equals(message, "approved", StringComparison.OrdinalIgnoreCase);
            var payload = new CookWorkflowCheckpointPayload
            {
                RunId = runId,
                CourseId = courseId,
                CurrentStage = approved ? "writing" : "awaiting_outline_approval",
                OutlineApproved = approved,
                CompletedStages = approved ? ["ingest", "index", "plan", "outline_approval"] : ["ingest", "index", "plan"],
                OutlineSummary = message,
                UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O")
            };

            await context.YieldOutputAsync(payload, cancellationToken).ConfigureAwait(false);
            return payload;
        }
    }
}
