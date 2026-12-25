# 二期 M2.1 实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M1.7 报告](m1-7-report.md)

> 记录原则：仅记录已实际执行的构建、测试、发布与自检结果；依赖外部条件或尚未在真实桌面窗口/在线模型上完成的验收项均单独列为「待补 / 未完成」。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**（全 7 工程）。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 151, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 89、`LearnFast.IntegrationTests`: 62，耗时 `6s 689ms`）。
- **Release `win-x64` NativeAOT 发布与校验**：
  - `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` → 退出码 `0`。
  - `dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log` → `PASS`（发布日志无 `IL/NU/CS/MAAI` 告警或错误；`LearnFast.exe` `61.30 MB`、`e_sqlite3.dll` `1.88 MB`、`vec0.dll` `0.27 MB`、`pdfium.dll` `7.51 MB`、`onnxruntime.dll` `19.65 MB`、`git2-*.dll` 齐全）。
  - `artifacts\win-x64-aot\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。
- **远端推送状态**：`git push origin main` 连接 `github.com:443` 失败（`Recv failure: Connection was reset`），先前及本轮提交暂留本地 `main`。

## 已落地范围

- **契约与领域常量**（[LearnFastDomainConstants.cs](../../src/LearnFast.Contracts/LearnFastDomainConstants.cs)、[TutorPayloads.cs](../../src/LearnFast.Contracts/Tutor/TutorPayloads.cs)、[ContractsJsonContext.cs](../../src/LearnFast.Contracts/Serialization/ContractsJsonContext.cs)）：
  - 新增 `CurrentMemorySchemaVersion`、`TrustLevels`、`MemoryLayers`（`preference` / `course_note` / `short_term_focus`）、`MemoryReasonCodes`、`TutorApprovalKinds`、`ApprovalStatuses`、`TutorSessionModes`。
  - 新增记忆条目/仓库/挑选预览、引用、审批卡片、对话/消息、回合请求与结果载荷，全部注册于源生成 `ContractsJsonContext`（`snake_case`、保留未知键）。
- **Core 纯逻辑与安全收口**：
  - [ITutorServices.cs](../../src/LearnFast.Core/Abstractions/ITutorServices.cs)：定义 `IMemoryStoreRepository`、`ITutorConversationRepository`、`ITutorRoleRunner`、`ITutorService` 及只读工具回调。
  - [PromptFenceBuilder.cs](../../src/LearnFast.Core/Security/PromptFenceBuilder.cs) 与 [ReuseKeyCalculator.cs](../../src/LearnFast.Core/Cook/ReuseKeyCalculator.cs)：统一随机 nonce `<untrusted_source_*>` 围栏实现（中和正文中伪造起止标记），并新增单调锁存的 `TurnTrustState`（`origin: "external"` 或 `trust_level: "external_untrusted"` 即污点锁存）。
  - [MemorySelectionPolicy.cs](../../src/LearnFast.Core/Tutor/MemorySelectionPolicy.cs)：记忆预览与实际回合提示词装配共用的挑选策略（显式传入 `utcNow`），覆盖过期剔除、敏感信息拦截（标旗与正则特征检测）、分层/主题匹配、预算裁剪及仅原因代码输出。
- **Agent 导师执行器与工具**（[HarnessAgentFactory.cs](../../src/LearnFast.Agent/Harness/HarnessAgentFactory.cs)、[TutorToolDtos.cs](../../src/LearnFast.Agent/Tools/TutorToolDtos.cs)、[TutorToolRegistry.cs](../../src/LearnFast.Agent/Tools/TutorToolRegistry.cs)、[TutorRoleRunner.cs](../../src/LearnFast.Agent/Runners/TutorRoleRunner.cs)、[AgentToolJsonContext.cs](../../src/LearnFast.Agent/Serialization/AgentToolJsonContext.cs)）：
  - `CreateTutorAgent` 延续精简隔离配置（禁用内置文件记忆、网页搜索、自动审批与遥测）。
  - 仅注册只读 `search_sources` / `read_course` 与零直接写盘的提案工具 `propose_exercise`（经 `SelfCheckAnswerKey` 校验）/ `propose_memory` / `propose_goal_update`。
  - 临时旁问强制空工具集合、空记忆与独立摘录围栏；练习提示语境附加「不泄露最终答案」约束；无工具模型自动走预检索证据回退路径；所有回复引用核对本回合真实检索集合（伪造 `[c999]` 被过滤并计数）。
- **Infrastructure 持久化、假模型与服务**：
  - [FileSystemMemoryStoreRepository.cs](../../src/LearnFast.Infrastructure/Persistence/FileSystemMemoryStoreRepository.cs)（`memory.json` 原子写、高版本拒存与基线哈希校验）与 [FileSystemTutorConversationRepository.cs](../../src/LearnFast.Infrastructure/Persistence/FileSystemTutorConversationRepository.cs)（`Courses/<courseId>/tutor/<conversationId>.json`）。
  - [ScriptedTutorFakeChatClient.cs](../../src/LearnFast.Infrastructure/Tutor/ScriptedTutorFakeChatClient.cs)：离线 G7 假模型，覆盖 `search_sources` 工具调用、练习提示、临时旁问、出题与记忆建议。
  - [TutorService.cs](../../src/LearnFast.Infrastructure/Tutor/TutorService.cs)：串接词法/混合检索、共用记忆挑选、回合信任升级、一次性审批（默认 2 分钟超时）、外部不可信/敏感/批量清除强制二次确认、`baseline_conflict` 防并发覆盖与 `LibGit2Sharp` 快照提交；旁问仅保留内存，显式 `PromoteSideQuestionAsync` 后才落盘。
- **App 组合根与 UI**：
  - [DesktopAppRuntime.cs](../../src/LearnFast.App/Composition/DesktopAppRuntime.cs) 接线 `MemoryStore`、`TutorConversations`、`RetrievalService`、`TutorService`（`LEARNFAST_FAKE_AI=1` 自动切换 `ScriptedTutorFakeChatClient`）。
  - [TutorPageState.cs](../../src/LearnFast.App/State/TutorPageState.cs)、[TutorView.cs](../../src/LearnFast.App/UI/Pages/TutorView.cs)、[AppStrings.cs](../../src/LearnFast.App/UI/Localization/AppStrings.cs)、[MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs)：接入顶部「导师」入口，含主对话（引用角标、`大纲推演` 区分、不可信回合警告、审批卡片）、临时旁问（另存/关闭丢弃）与三层记忆预览（仅原因代码、批量清除二次确认）。
- **自动化测试**（[TutorM21Tests.cs](../../tests/LearnFast.Tests/TutorM21Tests.cs)、[M21TutorEndToEndAndUiTests.cs](../../tests/LearnFast.IntegrationTests/M21TutorEndToEndAndUiTests.cs)）：
  - 新增 3 项 Core 单测与 5 项集成/无头 UI 用例（涵盖 G7 离线工具/无工具回退、引用过滤、练习提示、旁问隔离与另存、预览==实际挑选、外部课程污点强制二次确认、审批超时/重放/基线冲突/Git 快照/高版本 `memory.json` 拒存，以及 3 组 `1024×680` 双主题 `AwAUI.Headless` 渲染）。

## 本轮发现并修复的问题

1. **`TutorService.ApplySaveExerciseAsync` 校验顺序**：原实现先检查 `duplicate_exercise_id` 再依赖保存时的 `expectedBaselineHash`，导致并发外部修改场景可能先报重复题号而非 `baseline_conflict`。已改为在载入主题文件前先校验 `BaselineHash`。
2. **`AtomicJsonStore.WriteAsync` 同路径并发写入竞态**：并发跑全量测试时，`CookWorkflowUiM16Tests` 触发两路泳道同时写 `topics/t01.json`，两者均通过 `File.Exists == false` 后第二次 `File.Move` 抛出 `IOException`。已在 `AtomicJsonStore` 内部按规范化路径引入 `SemaphoreSlim` 串行化写入关键区（含 `schema_version` / 基线哈希核对与临时文件替换）。
3. **测试修复**：`TutorM21Tests.cs` 补齐 `using Xunit;`；`M21TutorEndToEndAndUiTests.cs` 中制造并发冲突改为经仓储真实修改 `Lessons[0].Title`（原字符串替换 `"参考角"` 未命中 JSON Unicode 转义序列）。

## 待补 / 后续项

- **真实桌面交互与输入框接线**：`TutorView` 目前在 `AwAUI.Headless` 完成结构渲染与双主题验证；真实窗口中的多行输入框、流式 token 增量刷屏、学习页右侧栏嵌入式导师/圈选旁问快捷入口与 `F9` 口述实时填入留待后续 UI 打磨与二期后续迭代接通。
- **在线模型联调与分包**：依赖真实供应商 API Key 验证在线五协议下的导师工具调用兼容性，并待 M1.7 记录的 `artifacts/dist-win-x64-core` 无 AVX2 变体与逐包许可全文补齐。
- **远端推送**：待 `github.com:443` 网络恢复后统一推送本地 `main` 提交（`M1.4–M2.1`）。
