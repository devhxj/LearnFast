# 一期 M1.7 实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M0 验证报告](m0-report.md) · [M1.6 报告](m1-6-report.md)

> 记录原则：仅记录已实际执行的构建、测试、打包与发布校验结果；依赖外部条件或尚未在桌面窗口/实机硬件上完成的验收项均单独列为「未完成 / 待补」。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**（全 7 工程，含测试分析器）。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 141, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 86、`LearnFast.IntegrationTests`: 55，耗时 `7s 341ms`）。
- **Release `win-x64` NativeAOT 发布、许可生成与纯净分包校验**：
  - `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` → 退出码 `0`。
  - `dotnet run --file scripts/generate_notices.cs -- artifacts/THIRD_PARTY_NOTICES.txt` → `PASS`（收录 23 个运行包，并附 `RaTeX 1.0.0` 上游 `LICENSE`、`RaTeX-MIT.txt`、`THIRD_PARTY_NOTICES.win-x64.txt`、`SIL-OFL-1.1.txt` 若本机存在）。
  - `dotnet run --file scripts/package_release.cs -- artifacts/win-x64-aot artifacts/dist-win-x64-core artifacts/THIRD_PARTY_NOTICES.txt` → `PASS`（剥离 `.pdb`/`.lib`，产出 7 个二进制 + `THIRD_PARTY_NOTICES.txt` + `SHA256SUMS.txt`）。
  - `dotnet run --file scripts/verify_publish.cs -- artifacts/dist-win-x64-core artifacts/win-x64-aot-publish.log --dist` → `PASS`，无 `IL/NU/CS/MAAI` 告警或错误；白名单全部存在，黑名单 `.pdb`/`.lib`/`.enc`/`LearnFast.App.dll`/`coreclr.dll` 全部不存在。
  - `artifacts\dist-win-x64-core\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。

### 纯净分发包明细（`artifacts/dist-win-x64-core`）

| 文件 | 大小（MB） |
|---|---|
| `LearnFast.exe` | `60.82` |
| `onnxruntime.dll` | `19.65` |
| `onnxruntime_providers_shared.dll` | `0.02` |
| `pdfium.dll` | `7.51` |
| `git2-5853918.dll` | `1.92` |
| `e_sqlite3.dll` | `1.88` |
| `vec0.dll` | `0.27` |
| `THIRD_PARTY_NOTICES.txt` | `0.01` |
| `SHA256SUMS.txt` | `0.00` |

## 已落地范围

- **状态机与渲染辅助**（[StudyAndAssessmentState.cs](../../src/LearnFast.App/State/StudyAndAssessmentState.cs)）：
  - `BuiltinWatercolorObjects`：内置水彩单位圆与函数图像采样 SVG（复用 `DiagramSerializer` 与 `MathExpressionEngine.SampleCurve`，随暖纸/松墨自动换色，均通过 `SvgProfileValidator`）及 `TryRenderMermaidOrFallback`。
  - `ExerciseCardState`：五态答题卡状态机（`FormatError` 不扣尝试次数、实时解析预览、逐级提示与解析）。
  - `StudyPageState`：三种走法（分步引导 / 自由浏览 / 纯阅读）、`ask`「先猜一猜」阻塞下一步、8 FPS 整数帧动画双模式（复用 `WatercolorFilmClock`）、引用摘录侧栏与两次独立首答掌握追踪。
  - `ReviewSessionState`：FSRS-6 当日队列、翻转、`1–4` 评分、`Z` 单步撤销回滚与自由复习。
  - `ExamSessionState`：按模板与种子组卷（严格排除 `disputed` 题）、实时草稿与剩余秒数持久化恢复、交卷报告、分主题得分率、「练薄弱点」与「只看错题」。
- **模块化 AwAUI 视图与路由**：
  - [StudyView.cs](../../src/LearnFast.App/UI/Pages/StudyView.cs)（含未知块温和占位）、[ReviewView.cs](../../src/LearnFast.App/UI/Pages/ReviewView.cs)、[ExamView.cs](../../src/LearnFast.App/UI/Pages/ExamView.cs)、[TodayAndSearchView.cs](../../src/LearnFast.App/UI/Pages/TodayAndSearchView.cs)（`TodayPlanView` + `GlobalSearchView`）。
  - [AppStrings.cs](../../src/LearnFast.App/UI/Localization/AppStrings.cs) 与 [MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs)（接入 `TabStudy`、`TabReview`、`TabExam`、`TabToday`、`TabSearch`）。
- **单文件 C# 许可与分包脚本**：
  - [generate_notices.cs](../../scripts/generate_notices.cs)
  - [package_release.cs](../../scripts/package_release.cs)
  - [verify_publish.cs](../../scripts/verify_publish.cs)（扩展 `git2-*.dll` 断言与 `--dist` 模式校验 `THIRD_PARTY_NOTICES.txt`、`SHA256SUMS.txt`、禁含 `.pdb`/`.lib`）。
- **端到端与 G4 测试**（[M17EndToEndAndUiTests.cs](../../tests/LearnFast.IntegrationTests/M17EndToEndAndUiTests.cs)）：
  - `ask` 阻塞与解锁、引用侧栏、8 FPS 动画跳转==正播、双主题 SVG 子集校验、五态答题卡、FSRS 复习与 `Z` 撤销回滚、模拟考排除 `disputed` / 草稿续考 / 报告 / 练薄弱点、今日计划、全局搜索 `index.sqlite` 词法基线，以及 `AwAUI.Headless` `1024×680` 六组双主题视图渲染。

## 本轮修复记录

1. `StudyAndAssessmentState.cs` / `ExamView.cs` / `M17EndToEndAndUiTests.cs`：对齐 `ExamInstancePayload` 既有契约字段（`CourseId`、`QuestionIds`、`FlaggedQuestionIds`、`TopicScores`），移除多余 `StringComparerComparerOrdinal()` 包装。
2. `M17EndToEndAndUiTests.cs`：消除 8 条 `xUnit1031` / `xUnit1051` 警告（改为 `async Task` + `await` + `TestContext.Current.CancellationToken`）。
3. `verify_publish.cs`：更新通过提示文案，去除过期的「待 Batch B–D / M1.7 接入」标注。

## 一期结束时仍待补的外部条件与后续打磨项

- **真实桌面交互与视觉精修**：当前所有页面已在 `AwAUI.Headless` 完成结构渲染与背景亮度断言，并已跑通状态机闭环；实际 Windows 窗口 GPU / `--software` 启动手感、全局快捷键（`Ctrl+1..5`、`Ctrl+K`、`Ctrl+,`、`Space`/`1..4`/`Z`/`F9`）、真实 RaTeX/Mermaid/SVG 位图嵌入绘制、文件拖拽与弹窗输入控件、关键帧基准 PNG 对比仍待人工启动实测与精修。
- **无 AVX2 兼容核心包与分包拆分**：本轮已产出默认 AVX2 纯净核心包 `artifacts/dist-win-x64-core`；无 AVX2 变体、独立 ONNX 运行库包与 BGE 嵌入模型包、Ed25519 更新签名流程留待正式对外发版前补充。
- **第三方许可全文补齐**：`generate_notices.cs` 已覆盖 `Directory.Packages.props` 全部 23 个运行包并附带 `RaTeX 1.0.0` 全文（若缓存命中）；其余包（如 `libgit2`、`PDFium`、`Sdcb.SimdPaddleOCR`）的逐包完整原文文本建议在 CI 正式发版时进一步从各 `.nupkg` 解压内嵌。
- **远端推送待补**：因先前 `github.com:443` 连接超时，M1.4–M1.7 本地提交待网络恢复后统一推送至 `origin/main`。
- **M0 / M1.x 既有外部条件未完成项**：真实 BGE/Reranker 权重耗时、`sherpa-onnx` 独立分包与真人 50 句口述延迟/WER、真实印刷/手写 OCR CER、FSRS-6 官方 JSON 向量对拍、真实在线五协议/增强模型 API Key、200 页付费讲义账单。
