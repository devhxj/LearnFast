# M0 技术验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md)

> 记录原则：只填写实际执行过的命令与观测结果；未执行的验证项明确标为「未开始」或「待验证」，不预填结论。

## 测试环境基线（Batch A，2026-12-25）

| 项 | 实测值 |
|---|---|
| 操作系统 | Microsoft Windows 11 家庭版 中文版 `10.0.26300`（Build 26300） |
| CPU | `12th Gen Intel(R) Core(TM) i5-12500H`（16 逻辑处理器） |
| 内存 | `31.7 GB` |
| .NET SDK | `11.0.100`（`global.json` 锁定 `rollForward: disable`，`test.runner: Microsoft.Testing.Platform`） |
| Git | `2.53.0.windows.1` |
| NuGet 源 | `nuget.config` 锁定单源 `https://api.nuget.org/v3/index.json` |

### 本批次精确锁定包版本（`Directory.Packages.props`）

| 包 | 精确版本 | 备注 |
|---|---|---|
| `AwAUI` / `AwAUI.Desktop.App` / `AwAUI.Headless` | `0.3.20` | 注：在线源最新已达 `0.3.22`，本批按事实基线锁定 `0.3.20` |
| `AwAUI.Arc.Core` / `AwAUI.Arc.StreamMark` / `AwAUI.Arc.StreamMark.Mermaid` | `0.3.9` | 依赖 `AwAUI 0.3.20` |
| `Microsoft.Agents.AI` / `.Harness` / `.Workflows` | `1.29.0` | `net11.0` |
| `Microsoft.Extensions.AI` / `.Abstractions` | `11.0.1` | 由 MAF `1.29.0` 传递对齐 |
| `xunit.v3.mtp-v2` / `Microsoft.Testing.Platform` | `4.0.4` / `2.5.3` | 原生 MTP 模式 |

---

## Batch A：AOT 底座与编排骨架（V1 + V2）

### V1：五工程骨架、AwAUI + AwA.Arc Release win-x64 NativeAOT 发布

- **状态**：**部分通过（无头自检与 AOT 产物已通过；真实桌面窗口 GPU / `--software` 双模式启动待人工核验）**
- **复现命令**：
  1. `dotnet restore LearnFast.slnx`
  2. `dotnet build LearnFast.slnx --no-restore`
  3. `dotnet test --solution LearnFast.slnx --no-build`
  4. `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot`
  5. `dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log`
  6. `artifacts\win-x64-aot\LearnFast.exe --smoke-test`
- **实测结果**：
  - `dotnet restore LearnFast.slnx`：退出码 `0`，零警告零错误（添加 `nuget.config` 单源后消除了 7 条 `NU1507`）。
  - `dotnet build LearnFast.slnx --no-restore`：退出码 `0`，**0 警告、0 错误**（7 工程，耗时 `8.74 s` / `9.42 s`）。
  - `dotnet test --solution LearnFast.slnx --no-build`：退出码 `0`，总计 `10`（`LearnFast.Tests`: `4/4`，`LearnFast.IntegrationTests`: `6/6`），失败 `0`，耗时 `4s 315ms`。
  - `dotnet publish ... -c Release -r win-x64`：退出码 `0`，耗时 `1m 10s`；发布日志全文 13 行，**IL2xxx / IL3xxx 裁剪与动态代码告警数：0**。
  - 发布产物（`artifacts/win-x64-aot/`）：含单一原生可执行文件 **`LearnFast.exe`（`18.76 MB`）** 与调试符号 `.pdb`；**不含** `LearnFast.App.dll`、`LearnFast.dll`、`coreclr.dll`、`hostfxr.dll`。
  - `LearnFast.exe --smoke-test`（直接运行 NativeAOT 产物）：退出码 `0`，5 项全部 PASS（契约源生成 JSON 往返、`AwA.Arc Mermaid` 渲染、MAF Harness 流式工具调用与截断拦截、MAF Workflows 检查点写出与恢复、`AwAUI.Headless` 首帧离屏渲染 `640x360`）。
- **尚未验证 / 留待后续批次**：
  - 真实 Windows 桌面窗口在默认 D3D11 GPU 渲染与 `--software` 强制软件渲染下的启动观感与交互点击（当前为无头验证）。
  - 原生库（PDFium、sqlite-vec、libgit2、`ratex_ffi.dll`、ONNX Runtime）、模型权重与第三方许可全文的存在性断言（待 Batch B–D 与 M1.7 接入）。
  - `Release` 目录目前包含 `.pdb`（未随包删减符号文件），正式打包分包脚本需决定剥离策略。

### V2：MAF 1.29.0 Harness 与 Workflows 在 NativeAOT 下的冒烟

- **状态**：**通过（核心冒烟已跑通）**
- **覆盖范围与实测结果**：
  - **流式工具调用与前缀缓存用量**：`MafSmokeTests.HarnessStreamingToolCallTracksUsageAndSequence` 通过；AOT 手写 `AIFunction` 子类被真实调用 1 次，`InputTokenCount` / `OutputTokenCount` / `CachedInputTokenCount` 累计准确，事件序列严格递增；NativeAOT `LearnFast.exe --smoke-test` 第 3/5 项同样通过。
  - **截断工具调用拦截**：`GuardedChatClient` 在 `ChatFinishReason.Length` 时成功拦截并丢弃半截 `FunctionCallContent`，工具执行次数为 `0`，`TruncatedToolCallsRejected = 1`。
  - **上下文 75% 裁剪**：`ContextTrimmer` 保留 `System` 指令与尾部轮次，裁剪最旧超长 `FunctionResultContent` 后 Token 估算下降，`wasTrimmed = true`。
  - **结束原因与错误分离**：取消映射为 `cancelled`、超时映射为 `timeout`（均 `ErrorMessage == null`），与 `failed` 严格分离。
  - **Workflows 检查点写出与重启恢复**：两段式 `CookSmokeWorkflow`（`plan_stage` → `RequestPort` 人工确认门 → `finalize_stage`）经 `CheckpointManager.CreateJson` + `FileSystemJsonCheckpointStore` 落盘，销毁并重建全新 `Workflow` 与 `CheckpointScope` 后成功恢复、`SendResponseAsync("approved")` 并产出 `CookWorkflowCheckpointPayload`；NativeAOT `LearnFast.exe --smoke-test` 第 4/5 项同样通过。
- **关键实测发现（已回写文档）**：
  1. `HarnessAgentOptions.DisableCompaction` 在 MAF `1.29.0` 中标记为实验性诊断 `MAAI001`，暂时通过局部 `#pragma warning disable MAAI001` 显式关闭，待升级为稳定 API 后移除 pragma。
  2. `StreamingRun.WatchStreamAsync` 的 `blockOnPendingRequest` 默认值为 `true`：在遇 `RequestPort` 人工确认门若未在同一循环内发送响应且未传 `blockOnPendingRequest: false`，流会永久阻塞等待。
  3. `FileSystemJsonCheckpointStore` 在 Windows 上持有 `index.jsonl` 打开句柄，必须通过 `using` 显式释放（已封装 `CheckpointScope`），否则退出或清理检查点目录时抛出 `IOException`。
- **尚未验证**：
  - `GuardedChatClient` 针对真实大模型 API 抛出「上下文超长」时的 50% 激进二次裁剪重试路径（尚未写专项单测与真实供应商验证，将在 V10 补齐）。
  - `AwAUI.Desktop.App` 在 `MainPage` 之外使用 `.awaui` 编译期标记与 `AwAUI.Markup` 源生成器的 AOT 零告警行为（将在 M1.5 验证）。

---

## 其余验证项状态

| 批次 | 编号 | 状态 |
|---|---|---|
| Batch B | V3（RaTeX 公式）、V4（Markdown 与 24 种 Mermaid）、V11（水彩动画）、V12（封闭绘图原语 vs SVG） | 未开始 |
| Batch C | V6（SimdPaddleOCR）、V7（PDFium 与子进程隔离）、V8（受限 PPTX/DOCX）、V9（BGE/sqlite-vec/FTS5） | 未开始 |
| Batch D | V5（本地 TTS 对比）、V10（五协议与 Responses 工具调用）、V14（增强接口）、V15（sherpa-onnx 口述） | 未开始 |
| Batch E | V13（200 页讲义做熟成本与配额校准） | 未开始 |
