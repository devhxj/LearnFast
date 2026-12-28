# 一期 M1.4 实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M0 验证报告](m0-report.md) · [M1.3 报告](m1-3-report.md)

> 记录原则：仅记录已实际执行的构建、测试与发布观测结果；尚未在真实在线供应商 Key、真实桌面界面或 200 页付费讲义上验证的事项单独列为「未完成 / 待补」，不预填结论。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- 依赖接线：`LearnFast.Infrastructure.csproj` 正式引用已锁定的 `LibGit2Sharp 0.32.0`（MIT；底层 `libgit2` 为 GPL-2.0 附链接例外，需在 M1.7 许可全文随包分发）。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 118, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 85、`LearnFast.IntegrationTests`: 33，耗时 `8s 419ms`）。
- **Release `win-x64` NativeAOT 发布与校验**：
  - `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` → 退出码 `0`。
  - `dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log` → `PASS`，无 `IL/NU/CS/MAAI` 告警或错误。
  - 实测关键产物：`LearnFast.exe`（`60.32 MB`）、`e_sqlite3.dll`（`1.88 MB`）、`vec0.dll`（`0.27 MB`）、`pdfium.dll`（`7.51 MB`）、`onnxruntime.dll`（`19.65 MB`）、`git2-5853918.dll`（`1.92 MB`）。
  - `artifacts\win-x64-aot\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。

## 已落地范围

### 契约与 Core 纯领域逻辑

- [CookPipelinePayloads.cs](../../src/LearnFast.Contracts/Cook/CookPipelinePayloads.cs) + [ContractsJsonContext.cs](../../src/LearnFast.Contracts/Serialization/ContractsJsonContext.cs)：新增 `LlmProviderConfigPayload`、`CookOutlinePayload`、`CookDraftLessonPayload`、`CookDraftExercisesPayload`、`CookDraftCardsPayload`、`CookDraftAnswerPayload`、`CookDraftVerdictPayload`、`CookRunRecordPayload`、`CookUsageSummaryPayload`、`CookEventLogEntryPayload` 并注册源生成上下文。
- [ReuseKeyCalculator.cs](../../src/LearnFast.Core/Cook/ReuseKeyCalculator.cs)：实现 `04` 约定的确定性 `ReuseKey` 公式（与输入哈希顺序无关，对算法/提示/角色/模型摘要/推理档位/能力开关/资料哈希任一变化敏感），以及 `WrapUntrustedSourceFence` 随机编号防注入围栏。
- [ICookPipelineServices.cs](../../src/LearnFast.Core/Abstractions/ICookPipelineServices.cs)：定义 `ICourseGitService`、`ICookDraftSession`、`CookReadOnlyToolCallbacks` 与 `ICookDraftExecutor`，保持 `Infrastructure` 不直接引用 `Agent`。

### 五协议流式客户端、模拟替身与内置示例课

- [StandardChatCompletionClient.cs](../../src/LearnFast.Infrastructure/Llm/StandardChatCompletionClient.cs)：支持 `ChatCompletions`、`Responses`、`AnthropicMessages`、`GoogleInteractions`、`GoogleGenerateContent` 五种协议的流式 SSE 与非流式调用；纯 `Utf8JsonWriter` 直写 UTF-8 JSON（零反射）；内置 `ProviderRequestPacer`（默认同 `provider_key` 间隔 ≥ 2 秒）、请求前后配置/凭据摘要核对停发、`ProviderRuntimeMemory`（已拒可选参数记忆并重试一次、Responses 签名推理回传）、禁用自动重定向、HTTP `429`（`LlmRateLimitException`）与 `401/402/403`/额度错误（`LlmFatalStopException`）分类以及 `ProbeToolSupportAsync`。
- [ScriptedCookFakeChatClient.cs](../../src/LearnFast.Infrastructure/Cook/ScriptedCookFakeChatClient.cs)：面向 G7 / `LEARNFAST_FAKE_AI=1` 的角色感知模拟客户端，覆盖工具模式（先 `search_sources` 再 `submit_*`）与无工具模式（围栏 JSON），支持注入首次非法引用触发修复循环、429 限流与流式延迟。
- [BuiltinSampleCourseFactory.cs](../../src/LearnFast.Infrastructure/Cook/BuiltinSampleCourseFactory.cs)：原创示例课程《三角函数与单位圆》（`origin: "local"`），包含已确认 `topic_seed`、2 个主题、一期全部 8 种内容块与全部 6 种练习题型，经 `CourseValidator` 零问题校验通过。

### MAF 工具、角色执行器、工作流、Git 快照与课程生成编排器

- [CookToolRegistry.cs](../../src/LearnFast.Agent/Tools/CookToolRegistry.cs)：只读 `search_sources`、`read_page`（带随机围栏并将引用编号写入本回合允许集）与 `submit_outline`/`submit_lesson`/`submit_exercises`/`submit_cards`/`submit_answer`/`submit_verdict`；全部经宿主 `ICourseValidator` 校验后才接收，否则返回结构化错误清单供模型同轮修正。
- [CookPipelineRoleRunner.cs](../../src/LearnFast.Agent/Runners/CookPipelineRoleRunner.cs)：按 `CapabilityProfile.SupportsTools` 自动分派 MAF `HarnessAgent` 工具模式或无工具单次 JSON 提交回退模式（最多 3 轮修复，截断输出拒收）。
- [CookPipelineWorkflow.cs](../../src/LearnFast.Agent/Workflows/CookPipelineWorkflow.cs)：基于 `RequestPort` 大纲人工确认暂停点与 `CheckpointScope` 文件句柄安全释放的正式工作流骨架。
- [GitCourseHistoryService.cs](../../src/LearnFast.Infrastructure/Git/GitCourseHistoryService.cs)：基于 `LibGit2Sharp` 管理课程包 `.git/` 快照提交，默认 `.gitignore` 排除 `runs/`、`index.sqlite*`、`tts-cache/`、`*.enc`、`progress.json` 与 `reviews.*`。
- [CookOrchestrator.cs](../../src/LearnFast.Infrastructure/Cook/CookOrchestrator.cs)：单课程互斥锁、仅已确认页门禁（不变量 3）、索引构建、能力快照不可变守卫、`BudgetLedger` 管控（未知单价记 `null`/`unknown`）、大纲确认暂停、收尾优先并发调度（`verdict=300` > `review=200` > `writing=100`）、单主题完成即先落盘标 `ready`「可先学」、确定性打乱选项的盲测审题、429 阈值重试与硬停机、`events.jsonl`/`run.json`/`usage.json` 落盘与 `ReuseKey` 断点续跑跳过（零重复调用），并等待全部异步事件任务结束后再释放同步原语。

### 新增测试

- [LlmProtocolAndReuseKeyTests.cs](../../tests/LearnFast.Tests/LlmProtocolAndReuseKeyTests.cs)（`ReuseKeyTests`：验证复用键顺序无关与全维度敏感性、随机围栏）。
- [CookPipelineG7Tests.cs](../../tests/LearnFast.IntegrationTests/CookPipelineG7Tests.cs)（内置示例课零问题校验；G7 全链路含大纲暂停、非法引用被拒修复、Git 快照、未知单价记 `null`、续跑 `ReuseKey` 零重复调用、无工具单次提交回退；429 限流停机；`StandardChatCompletionClient` 已拒参数记忆与配置变更停发；五协议 UTF-8 JSON 载荷编码）。

## 本轮修复记录

1. `CookOrchestrator.cs`：将异步代理事件发射改为 `pendingEmits` 集中追踪并在 `finally` 等待完成后再释放 `eventLock`，并将 `reuseKeys`/`unitStatuses` 并发读写加 `stateLock` 保护，避免并发竞态与 `ObjectDisposedException`；在写作单元完成时即时保存部分主题文件并保留已有复核状态，确保断点续跑真实命中 `ReuseKey`。
2. `LlmProtocolAndReuseKeyTests.cs` / `CookPipelineG7Tests.cs`：保持 `LearnFast.Tests` 仅引用 `Contracts` + `Core`，将五协议 `StandardChatCompletionClient` 编码测试迁至 `LearnFast.IntegrationTests`。
3. `BuiltinSampleCourseFactory.cs`：将 `Diagram` 块的 `Caption` 修正为契约字段 `Title`，并为 `e04` 短答题补齐显式 `Answer` 字段以通过 `SelfCheckAnswerKey`。
4. `ScriptedCookFakeChatClient.cs`：发现并修复 MAF `HarnessAgent` 将 `HarnessInstructions` 传入 `ChatOptions.Instructions` 而非 `System` 消息的行为差异，合并读取两处来源。
5. `CookPipelineG7Tests.cs`：新增 `DeleteDirectoryForce` 在清理临时目录前解除 Windows 下 `.git/objects` 的只读属性。

## 未完成 / 待补事项

- **真实在线五协议 API Key 联调未运行**（V10）：当前仅完成离线编码、参数拒收记忆、配置变更停发与 `429` 分类测试，待接入至少两家真实供应商验证 SSE 分片细节与 OpenAI Responses 推理工具调用。
- **M1.5–M1.7 桌面端接线待开发**：`DesktopAppRuntime` 组合根、`LEARNFAST_FAKE_AI=1` 界面全流程、`CookPipelineWorkflow` 与面板暂停按钮对接、以及 M1.7 分包剥离 `.pdb`/`.lib` 与第三方许可全文自动生成（含 `libgit2` GPL-2.0 链接例外声明）。
- **`verify_publish.cs` 尚未断言 `git2-*.dll`**：将在 M1.7 分包白名单脚本中一并纳入。
- **既有未完成项仍有效**：真实 BGE/Reranker 权重耗时、真实 OCR CER、FSRS-6 官方 JSON 向量对拍、真人 50 句口述与 WER、中文语音权重听感、200 页真实付费账单与手动桌面窗口双模式启动。
