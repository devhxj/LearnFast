using System.Text.Json;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.Agent.Harness;
using LearnFast.Agent.Workflows;
using LearnFast.App.Serialization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Infrastructure.Llm;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using StreamMark.Mermaid;

namespace LearnFast.App;

/// <summary>
/// 无窗口离线自检（<c>--smoke-test</c>），供 NativeAOT 发布产物与 CI 校验调用。
/// </summary>
public static class SmokeTestRunner
{
    public static async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            Console.WriteLine("[smoke] 1/7 校验契约源生成 JSON 往返...");
            VerifySourceGeneratedJson();

            Console.WriteLine("[smoke] 2/7 校验 AwA.Arc Mermaid 与 RaTeX 渲染...");
            if (!UI.Components.FormulaView.CanRender(@"\frac{1}{2}")) throw new InvalidOperationException("RaTeX");
            var svg = MermaidRenderer.RenderSvg("flowchart LR\n  A[原始资料] --> B[课程包]");
            if (string.IsNullOrWhiteSpace(svg) || !svg.Contains("<svg", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("MermaidRenderer 未产出有效 SVG。");
            }

            Console.WriteLine("[smoke] 3/7 校验 MAF Harness 流式工具调用与截断拦截...");
            await VerifyMafHarnessAsync(cancellationToken).ConfigureAwait(false);

            Console.WriteLine("[smoke] 4/7 校验 MAF Workflows 检查点写出与恢复...");
            await VerifyMafWorkflowCheckpointAsync(cancellationToken).ConfigureAwait(false);

            Console.WriteLine("[smoke] 5/7 校验 AwAUI.Headless 首帧离屏渲染...");
            var (width, height) = VerifyHeadlessRender();

            Console.WriteLine("[smoke] 6/7 打开内置课、判分、复习撤销与续考...");
            await DistributionChecks.SampleAsync(cancellationToken).ConfigureAwait(false);
            Console.WriteLine("[smoke] 7/7 根据主题生成课程、审批与 Git 快照...");
            await DistributionChecks.CookAsync(cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"[smoke] PASS: 全部 7 项离线自检通过 (headless {width}x{height})。");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[smoke] FAIL: {ex}");
            return 1;
        }
    }

    public static (int Width, int Height) VerifyHeadlessRender()
    {
        using var session = new HeadlessSession();
        var platform = session.Platform;
        var options = new WindowOptions
        {
            Title = "LearnFast Smoke",
            Size = new Size(640, 360)
        };

        using var window = (HeadlessWindow)platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var textEngine = new TestTextEngine();
        var host = new UIHost(window, backend, textEngine, platform.Dispatcher, platform.HeadlessSettings, options);
        host.Mount(new MainPage { SoftwareMode = true });
        host.RunFrame();

        var snapshot = host.CaptureSnapshot(1.0f)
            ?? throw new InvalidOperationException("Headless 首帧截图为空。");
        if (snapshot.Width <= 0 || snapshot.Height <= 0)
        {
            throw new InvalidOperationException("Headless 首帧截图尺寸无效。");
        }

        return (snapshot.Width, snapshot.Height);
    }

    private static void VerifySourceGeneratedJson()
    {
        var manifest = new CourseManifestPayload
        {
            Id = "smoke-course",
            Title = "冒烟示例课",
            Origin = LearnFastDomainConstants.CourseOrigins.Local,
            Topics =
            [
                new TopicSummaryPayload
                {
                    Id = "t01",
                    Title = "示例主题",
                    Status = LearnFastDomainConstants.TopicStatuses.Ready,
                    File = "topics/t01.json"
                }
            ]
        };

        var manifestJson = JsonSerializer.Serialize(manifest, ContractsJsonContext.Default.CourseManifestPayload);
        var manifestBack = JsonSerializer.Deserialize(manifestJson, ContractsJsonContext.Default.CourseManifestPayload);
        if (manifestBack is null || manifestBack.Id != manifest.Id)
        {
            throw new InvalidOperationException("CourseManifestPayload 源生成 JSON 往返失败。");
        }

        var layout = new WindowLayoutSnapshot(1280, 800, false);
        var layoutJson = JsonSerializer.Serialize(layout, AppUiJsonContext.Default.WindowLayoutSnapshot);
        var layoutBack = JsonSerializer.Deserialize(layoutJson, AppUiJsonContext.Default.WindowLayoutSnapshot);
        if (layoutBack is null || layoutBack.Width != 1280)
        {
            throw new InvalidOperationException("WindowLayoutSnapshot 源生成 JSON 往返失败。");
        }
    }

    private static async Task VerifyMafHarnessAsync(CancellationToken cancellationToken)
    {
        var toolCount = 0;
        var tool = new SmokeEchoTool(q =>
        {
            Interlocked.Increment(ref toolCount);
            return $"ok:{q}";
        });

        var client = new FakeChatClient(
        [
            FakeChatTurn.ToolCall(
                "c-1",
                tool.Name,
                new Dictionary<string, object?> { ["query"] = "smoke" },
                usage: new UsageDetails { InputTokenCount = 40, OutputTokenCount = 10, CachedInputTokenCount = 20 }),
            FakeChatTurn.Text(
                "完成。",
                usage: new UsageDetails { InputTokenCount = 50, OutputTokenCount = 5, CachedInputTokenCount = 40 })
        ]);

        var runner = new MafCookRoleRunner(() => client, [tool]);
        var outcome = await runner.RunAsync(
            new CookRoleRequest
            {
                RunId = "smoke-run",
                RunKey = "smoke-key",
                RoleName = "smoke_role",
                Instructions = "仅返回冒烟结果。",
                UserPrompt = "开始",
                Capabilities = new CapabilityProfile { SupportsTools = true, ContextWindowTokens = 4_096 },
                MaxIterations = 4
            },
            onEvent: null,
            cancellationToken).ConfigureAwait(false);

        if (outcome.EndReason != LearnFastDomainConstants.RunEndReasons.Completed || toolCount != 1 || outcome.CachedInputTokens != 60)
        {
            throw new InvalidOperationException($"Harness 冒烟断言失败: end={outcome.EndReason}, tools={toolCount}, cached={outcome.CachedInputTokens}");
        }
    }

    private static async Task VerifyMafWorkflowCheckpointAsync(CancellationToken cancellationToken)
    {
        var tempDir = Directory.CreateTempSubdirectory("learnfast-smoke-wf-");
        try
        {
            CheckpointInfo? checkpoint = null;
            var wf1 = CookSmokeWorkflow.Build();
            using (var scope1 = CookSmokeWorkflow.CreateFileCheckpointScope(tempDir))
            {
                await using var run1 = await InProcessExecution.RunStreamingAsync(wf1, "smoke", scope1.Manager, cancellationToken: cancellationToken).ConfigureAwait(false);
                // 传 blockOnPendingRequest: false，使流在 RequestPort 人工确认暂停点返回而不无限阻塞等待。
                await foreach (var evt in run1.WatchStreamAsync(blockOnPendingRequest: false, cancellationToken).ConfigureAwait(false))
                {
                    if (evt is SuperStepCompletedEvent step && step.CompletionInfo?.Checkpoint is not null)
                    {
                        checkpoint = step.CompletionInfo.Checkpoint;
                    }
                }
            }

            if (checkpoint is null)
            {
                throw new InvalidOperationException("Workflow 未写出检查点。");
            }

            var wf2 = CookSmokeWorkflow.Build();
            CookWorkflowCheckpointPayload? output = null;

            using (var scope2 = CookSmokeWorkflow.CreateFileCheckpointScope(tempDir))
            {
                await using var run2 = await InProcessExecution.ResumeStreamingAsync(wf2, checkpoint, scope2.Manager, cancellationToken).ConfigureAwait(false);
                var sent = false;
                await foreach (var evt in run2.WatchStreamAsync(blockOnPendingRequest: true, cancellationToken).ConfigureAwait(false))
                {
                    if (!sent && evt is RequestInfoEvent req)
                    {
                        sent = true;
                        await run2.SendResponseAsync(req.Request.CreateResponse("approved")).ConfigureAwait(false);
                    }
                    else if (evt is WorkflowOutputEvent outEvt && outEvt.Data is CookWorkflowCheckpointPayload payload)
                    {
                        output = payload;
                    }
                }
            }

            if (output is null || !output.OutlineApproved)
            {
                throw new InvalidOperationException("Workflow 从检查点恢复失败。");
            }
        }
        finally
        {
            if (tempDir.Exists)
            {
                tempDir.Delete(recursive: true);
            }
        }
    }

    private sealed class SmokeEchoTool(Func<string, string> callback) : AIFunction
    {
        private static readonly JsonElement Schema = CreateSchema();

        private static JsonElement CreateSchema()
        {
            using var doc = JsonDocument.Parse(
                """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""");
            return doc.RootElement.Clone();
        }

        public override string Name => "smoke_lookup";
        public override string Description => "离线冒烟只读工具。";
        public override JsonElement JsonSchema => Schema;

        protected override ValueTask<object?> InvokeCoreAsync(
            AIFunctionArguments arguments,
            CancellationToken cancellationToken)
        {
            var query = arguments.TryGetValue("query", out var raw) ? raw?.ToString() ?? string.Empty : string.Empty;
            return ValueTask.FromResult<object?>(callback(query));
        }
    }
}
