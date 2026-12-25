# 二期 M2.2 与桌面交互打磨验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M2.1 报告](m2-1-report.md)

> 记录原则：仅记录已实际执行的构建、测试、发布、打包与自检结果；依赖真实桌面手测、外部 API Key 或远端网络的项均单独列为「待补 / 未完成」。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**（全 7 工程；另已全仓扫描 `src/` 确认无反射式 `JsonSerializer.SerializeToElement` 调用）。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 160, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 93、`LearnFast.IntegrationTests`: 67，耗时 `9s 405ms`）。
- **Release `win-x64` NativeAOT 发布与纯净分包校验（基于 M2.2 更新 `dist-win-x64-core`）**：
  - `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` → 退出码 `0`。
  - `dotnet run --file scripts/generate_notices.cs -- artifacts/THIRD_PARTY_NOTICES.txt` → 收录 `23` 个运行包。
  - `dotnet run --file scripts/package_release.cs -- artifacts/win-x64-aot artifacts/dist-win-x64-core artifacts/THIRD_PARTY_NOTICES.txt` → 产出 `7` 个二进制 + `LICENSE.txt` + `THIRD_PARTY_NOTICES.txt` + `SHA256SUMS.txt`。
  - `dotnet run --file scripts/verify_publish.cs -- artifacts/dist-win-x64-core artifacts/win-x64-aot-publish.log --dist` → `PASS`（发布日志无 `IL/NU/CS/MAAI` 告警或错误；`LearnFast.exe` `61.52 MB`、`e_sqlite3.dll` `1.88 MB`、`vec0.dll` `0.27 MB`、`pdfium.dll` `7.51 MB`、`onnxruntime.dll` `19.65 MB`、`git2-*.dll` 齐全，无 `.pdb`/`.lib`/`.enc`）。
  - `artifacts\dist-win-x64-core\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。
- **远端推送状态**：重试 `git push origin main` 连接 `github.com:443` 仍被重置（`Recv failure: Connection was reset`），本地提交待网络恢复后统一推送。

## 已落地范围

### 一、M2.2 增量改课与三方合并撤销

- **契约与领域常量**（[LearnFastDomainConstants.cs](../../src/LearnFast.Contracts/LearnFastDomainConstants.cs)、[CourseEditPayloads.cs](../../src/LearnFast.Contracts/Editing/CourseEditPayloads.cs)、[ContractsJsonContext.cs](../../src/LearnFast.Contracts/Serialization/ContractsJsonContext.cs)）：
  - 新增 `CourseEditOperations`、`CourseEditPlanStatuses`、`UndoTransactionStatuses` 与改课计划、冲突明细、撤销事务日志、只读提交摘要/差异契约，均注册于 `ContractsJsonContext`（`snake_case`）。
- **Core 纯逻辑与接口**（[ThreeWayMergeEngine.cs](../../src/LearnFast.Core/Editing/ThreeWayMergeEngine.cs)、[ICourseEditServices.cs](../../src/LearnFast.Core/Abstractions/ICourseEditServices.cs)、[ICookPipelineServices.cs](../../src/LearnFast.Core/Abstractions/ICookPipelineServices.cs)）：
  - `ThreeWayMergeEngine` 实现确定性行级差异（`BuildLineDiff`）与三方合并撤销（`MergeUndo`）：以改课落地后的 `afterEditText` 为共同祖先，无冲突保留用户后续修改；双方修改重叠时以用户版本为准并返回结构化冲突项。
  - 新增 `ICourseHistoryReader`（不破坏既有 `ICourseGitService` 实现兼容）。
- **Agent 增量改课工厂配置**（[HarnessAgentFactory.cs](../../src/LearnFast.Agent/Harness/HarnessAgentFactory.cs)）：
  - 新增 `CreateIncrementalEditAgent`：按 `04` 约定启用计划模式（`AgentModeProvider`）与待办（`TodoProvider`），同时继续禁用网页搜索、自动审批、内置文件记忆与遥测。
- **Infrastructure 服务与 Git 只读历史**（[GitCourseHistoryService.cs](../../src/LearnFast.Infrastructure/Git/GitCourseHistoryService.cs)、[CourseEditService.cs](../../src/LearnFast.Infrastructure/Editing/CourseEditService.cs)）：
  - `GitCourseHistoryService` 忽略 `edits/`，新增 `ListCommits` 与 `GetCommitDiff`（`LibGit2Sharp` `Patch` 差异）。
  - `CourseEditService` 限制目标路径在 `course.json` / `topics/*.json` 白名单内，基于显式 `requestedOperation` 生成计划（不从中文文本猜测语义），覆盖/删除/外部课程包强制二次确认（`auto` 模式仅允许无污染的新增项免二次确认），落盘前复核 `BaselineHash` 与答案自检，提交新 Git 快照；撤销前先持久化 `undo-*.json`（`in_progress`），支持 `RecoverIncompleteUndosAsync` 崩溃恢复回滚到底；撤销始终生成新提交而不改写 Git 历史。

### 二、桌面交互打磨

- **真实输入控件与流式刷新**：
  - [TutorView.cs](../../src/LearnFast.App/UI/Pages/TutorView.cs) 与 [TutorPageState.cs](../../src/LearnFast.App/State/TutorPageState.cs)：接入 `AwAUI.UI.TextArea` 多行提问框与 `Input` 旁问摘录框，新增 `BeginStreaming` / `AppendStreamingToken` 流式输出卡片。
  - [TodayAndSearchView.cs](../../src/LearnFast.App/UI/Pages/TodayAndSearchView.cs)：`GlobalSearchView` 接入 `AwAUI.UI.Input` 搜索框。
  - [CourseHistoryAndEditView.cs](../../src/LearnFast.App/UI/Pages/CourseHistoryAndEditView.cs)：新增增量改课与只读版本历史面板（多行 `TextArea`、显式操作选择、红绿差异预览、审批/放弃/三方合并撤销、提交历史与差异查看）。
- **学习页侧栏联动与全局快捷键**：
  - [StudyView.cs](../../src/LearnFast.App/UI/Pages/StudyView.cs)：增加顶部导师切换与每块「临时旁问」入口，展开右侧嵌入式导师/旁问栏。
  - [MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs)：绑定 `OnKeyDown` 与 `HandleShortcut`（`Ctrl/⌘+1..5`、`Ctrl/⌘+K`、`Ctrl/⌘+N`、`Ctrl/⌘+,` 及复习页单键 `Space`/`1..4`/`Z`），IME 组字（`IsComposing`）及文本框聚焦时自动退让不抢键；[DesktopAppRuntime.cs](../../src/LearnFast.App/Composition/DesktopAppRuntime.cs) 接线 `CourseEdits`。

### 三、自动化测试

- [CourseEditM22Tests.cs](../../tests/LearnFast.Tests/CourseEditM22Tests.cs)：4 项单测（无冲突撤销、保留非冲突用户编辑、冲突保用户并提示、确定性行级差异）。
- [M22EditAndUiPolishTests.cs](../../tests/LearnFast.IntegrationTests/M22EditAndUiPolishTests.cs)：3 项集成/无头测试（`auto` 新增与覆盖强制二次确认、`LibGit2Sharp` 历史/差异、三方合并撤销、崩溃 `in_progress` 事务恢复、放弃计划、全局快捷键/IME/输入框退让/流式缓冲，以及 `CourseEdit` 与嵌入式导师 `StudyView` 的 `1024×680` 双主题 `AwAUI.Headless` 渲染）。

## 待补 / 后续项

- **远端推送**：因 `github.com:443` 持续连接重置，本地 `main` 全部 `M1.4–M2.2` 提交待网络恢复后推送至 `origin/main`。
- **真实桌面窗口与外部条件**：实际 Windows 窗口 GPU / `--software` 启动手感与流式实时调用联动、无 AVX2 核心包与逐包完整许可原文、M2.3（错题本、统计、更多题型、参数化练习模板）、M2.4（本地朗读、录音离线转写、增强模型与 `.lfpack` 分享），以及 M0 既有外部验证项（BGE/Reranker 权重、`sherpa-onnx` 与真人 50 句口述、真实 OCR CER、FSRS-6 官方向量、真实 API Key、200 页付费账单）。
