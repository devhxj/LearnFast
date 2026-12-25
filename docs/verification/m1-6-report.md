# 一期 M1.6 实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M0 验证报告](m0-report.md) · [M1.5 报告](m1-5-report.md)

> 记录原则：仅记录已实际执行的构建、测试与发布观测结果；尚未在真实桌面端拖入文件、表单输入编辑及 M1.7 学习页联动的部分单独列为「未完成 / 待补」。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 133, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 86、`LearnFast.IntegrationTests`: 47，耗时 `12s 932ms`）。
- **Release `win-x64` NativeAOT 发布与校验**：
  - `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` → 退出码 `0`。
  - `dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log` → `PASS`，无 `IL/NU/CS/MAAI` 告警或错误。
  - 产物：`LearnFast.exe`（`60.70 MB`）、`e_sqlite3.dll`（`1.88 MB`）、`vec0.dll`（`0.27 MB`）、`pdfium.dll`（`7.51 MB`）、`onnxruntime.dll`（`19.65 MB`），另含 `git2-5853918.dll`。
  - `artifacts\win-x64-aot\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。

## 已落地范围

- **状态机与预估逻辑**（[CourseWorkflowState.cs](../../src/LearnFast.App/State/CourseWorkflowState.cs)）：
  - `IngestReviewState`：低置信度阈值 `0.80` 标出朱砂色描边行；支持文字行人工改写（标记 `EditedByUser`）、公式 LaTeX 补填、图示图注编辑、页序上下调整、排除/恢复、单页与批量确认（排除/失败页不被强行确认），并以 `CanEnterPlanning()` 强制执行「未确认任何资料页禁止进入规划」（不变量 3）。
  - `OutlineEstimateCalculator`：按精简 / 标准 / 深入三档计算预估题量、卡量、耗时与 Token；单价未知时显式返回 `PriceKnown = false`、`EstimatedCost = null`（界面显示「未知」，绝不显示 `0`）。
  - `CookPanelState`：消费实时事件与 `events.jsonl` 回放；对全局序号去重排序，对同一 `runKey` 仅接受严格递增代理序号，保证乱序或重复回放不丢帧不乱序；维护每主题「课 / 练」双泳道状态、待确认列表与 `CanOpenTopicForEarlyStudy(topicId)`（整课未结束时，已 `ready` 主题即可打开先学）。
- **模块化 AwAUI 视图与本地化**：
  - [AppStrings.cs](../../src/LearnFast.App/UI/Localization/AppStrings.cs)：补齐新建课程、读取检查、大纲确认与做熟面板简体中文文案。
  - [IngestReviewView.cs](../../src/LearnFast.App/UI/Pages/IngestReviewView.cs)：左清单 + 右归一化叠框预览（朱砂低置信度描边、靛青虚线公式框、藤黄虚线图示框）+ 页序/排除/重识别/确认按钮与底部规划门禁条。
  - [NewCourseAndOutlineView.cs](../../src/LearnFast.App/UI/Pages/NewCourseAndOutlineView.cs)：资料/零资料 `topic_seed` 切换、三档课程规模与费用预估、主题权重微调与「开始做熟」审批入口。
  - [CookMonitorView.cs](../../src/LearnFast.App/UI/Pages/CookMonitorView.cs)：五阶段进度条、控制栏（暂停/继续/取消/并发 `1..8`/费用）、双泳道主题卡与「可先学」按钮、待确认与人工处理区（含独立复核免责提示）。
  - [MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs)：保持顶部五主入口不变，内部接入 `TabNewCourse`、`TabIngestReview`、`TabOutline`、`TabCookPanel` 与 `OnOpenReadyTopic` 回调。
- **测试**（[CookWorkflowUiM16Tests.cs](../../tests/LearnFast.IntegrationTests/CookWorkflowUiM16Tests.cs)）：
  - `IngestReviewState` 门禁、编辑、排序、排除与费用未知状态断言。
  - 真实 `CookOrchestrator` + `ScriptedCookFakeChatClient`（`chunkDelay: 5 ms`）经 `InProcessEventBus` 驱动 `CookPanelState`，断言整课未完成前已观测到主题 `ready`「可先学」，并将落盘 `events.jsonl` 倒序+重复回放验证零丢帧与全局序号严格递增。
  - `AwAUI.Headless` `1024×680` 渲染 `IngestReview`、`Outline`、`CookPanel` 在暖纸与松墨双主题下的背景亮度与无异常断言。

## 未完成 / 待补事项

- **文件拖放与富表单输入接线**：当前视图完成了状态机、叠框、调权与按钮交互；系统文件选择对话框、拖拽导入文件、公式/图注弹窗文本输入与真正触发后台 `FileSystemIngestService`/`CookOrchestrator` 任务将在 M1.7 桌面端联调收口时接入。
- **远端推送待补**：此前 M1.4/M1.5 期间 `github.com:443` 连接超时，M1.4–M1.6 本地提交待网络恢复后统一推送。
- **既有未完成项仍有效**：`sherpa-onnx` 独立分包与真人 50 句口述 WER、真实 BGE/Reranker 权重耗时、真实 OCR CER、FSRS-6 官方 JSON 向量对拍、外部 API Key、200 页付费账单、M1.7 学习/复习/模考/今日/搜索/打包收口及手动桌面窗口双模式启动。
