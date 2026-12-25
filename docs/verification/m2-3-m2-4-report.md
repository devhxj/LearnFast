# 二期 M2.3 与 M2.4 实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M2.2 报告](m2-2-report.md)

> 记录原则：仅记录已实际执行的构建、测试、发布、打包与自检结果；依赖真实权重（`sherpa-onnx` Kokoro/SenseVoice）、在线供应商 API Key、真实桌面窗口手测或远端网络的项均单独列为「待补 / 未完成」。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**（全 7 工程）。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 172, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 97、`LearnFast.IntegrationTests`: 75，耗时 `8s 027ms`）。
- **Release `win-x64` NativeAOT 发布与纯净分包校验（更新至 M2.4）**：
  - `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` → 退出码 `0`。
  - `dotnet run --file scripts/generate_notices.cs -- artifacts/THIRD_PARTY_NOTICES.txt` → 收录 `23` 个运行包。
  - `dotnet run --file scripts/package_release.cs -- artifacts/win-x64-aot artifacts/dist-win-x64-core artifacts/THIRD_PARTY_NOTICES.txt` → 产出 `7` 个二进制 + `LICENSE.txt` + `THIRD_PARTY_NOTICES.txt` + `SHA256SUMS.txt`。
  - `dotnet run --file scripts/verify_publish.cs -- artifacts/dist-win-x64-core artifacts/win-x64-aot-publish.log --dist` → `PASS`（发布日志无 `IL/NU/CS/MAAI` 告警或错误；`LearnFast.exe` `61.78 MB`、`e_sqlite3.dll` `1.88 MB`、`vec0.dll` `0.27 MB`、`pdfium.dll` `7.51 MB`、`onnxruntime.dll` `19.65 MB`、`git2-*.dll` 齐全，无 `.pdb`/`.lib`/`.enc`）。
  - `artifacts\dist-win-x64-core\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。

## 已落地范围

### M2.3 错题本、学习统计、更多题型与参数化练习模板

- **契约与源生成**（[LearnFastDomainConstants.cs](../../src/LearnFast.Contracts/LearnFastDomainConstants.cs)、[CoursePayloads.cs](../../src/LearnFast.Contracts/Course/CoursePayloads.cs)、[LearningPayloads.cs](../../src/LearnFast.Contracts/Learning/LearningPayloads.cs)、[ContractsJsonContext.cs](../../src/LearnFast.Contracts/Serialization/ContractsJsonContext.cs)）：
  - 新增 `ordering`、`matching`、`diagram_labeling`、`curve_prediction`、`open_ended` 五种二期题型与 `SourceKinds.Audio`。
  - 新增 `RubricCriterionPayload`、`DiagramLabelTargetPayload`、`TemplateParameterSpecPayload`、`MistakeBookViewItemPayload`、`StudyHeatmapDayPayload`、`TopicMasteryStatPayload`、`LearningStatsPayload`、`OpenEndedGradePayload`。
- **Core 纯逻辑**：
  - [MistakeBookManager.cs](../../src/LearnFast.Core/Scheduling/MistakeBookManager.cs)：严格按 `1、3、7、16、35` 天阶段重现；做错重置回阶段 0 并累计错次；通过 35 天阶段后移出错题本。
  - [LearningStatsCalculator.cs](../../src/LearnFast.Core/Scheduling/LearningStatsCalculator.cs)：总学习时长、连续天数、正确率、分主题掌握度与连续学习热力图（`0..4` 档）。
  - [GradingEngine.cs](../../src/LearnFast.Core/Grading/GradingEngine.cs)：补充 `ordering`、`matching`、`diagram_labeling`（绑定封闭绘图原语 `part_id`）、`curve_prediction` 四类本地判分（含部分分与格式错区分），以及 `open_ended` 本地细则自检与「需评分细则/自评」分流。
  - [ExerciseTemplateEngine.cs](../../src/LearnFast.Core/Exercises/ExerciseTemplateEngine.cs)：固定种子确定性实例化题目与计算答案（复用 `MathExpressionEngine.TryParse` / `TryEvaluate`），零模型调用。
- **Infrastructure 开放题评分服务**（[OpenEndedGradingService.cs](../../src/LearnFast.Infrastructure/Grading/OpenEndedGradingService.cs)）：默认单评分者，可选多评分者取中位数并在分歧 > `0.25` 时调用裁判，支持无模型时 `CreateSelfGraded` 自评。
- **App 视图**（[MistakeBookAndStatsView.cs](../../src/LearnFast.App/UI/Pages/MistakeBookAndStatsView.cs)）：错题本与学习统计/热力图视图，接入 `MainPage`（`TabMistakes` / `TabStats`）。

### M2.4 本地朗读、录音离线转写、增强模型接入与 `.lfpack` 分享

- **契约**（[EnhancersAndTtsPayloads.cs](../../src/LearnFast.Contracts/App/EnhancersAndTtsPayloads.cs)）：`EnhancerProviderCardPayload`、`EnhancersConfigPayload`（视觉/生图/在线 ASR/TTS 缺省全关且 `OnlineConsent = false`）、`LfpackManifestPayload`。
- **本地朗读与缓存**（[TtsService.cs](../../src/LearnFast.Infrastructure/Speech/TtsService.cs)）：按 `provider_type` 分派，按 `SHA-256(provider_type | model | voice | speed | text)` 缓存在 `<dataDir>/tts-cache/`（不进导出包），含按句切分 `SplitSentences` 与公式 `spoken_text` 门禁（无 `spoken_text` 跳过朗读）；缺少本地模型时抛出结构化 `TtsUnavailableException` 中文提示。
- **录音离线转写**（[AudioIngestTranscriber.cs](../../src/LearnFast.Infrastructure/Speech/AudioIngestTranscriber.cs)）：复用 `ISpeechRecognizer.TranscribeAsync`，传入本课 `glossary` 作为热词，产出 `source_kind: "audio"` 且带 `StartSeconds`/`EndSeconds` 的 `pending_check` 资料页（遵循不变量 3）。
- **增强模型统一门禁**（[EnhancerClients.cs](../../src/LearnFast.Infrastructure/Enhancers/EnhancerClients.cs)）：视觉理解与图像生成均强制校验 `Enabled && OnlineConsent && PublicHttps`（禁自动重定向），否则返回 `null` 回退基线路径。
- **`.lfpack` 封闭导出与红队安全导入**（[LfpackArchiveService.cs](../../src/LearnFast.Infrastructure/Packaging/LfpackArchiveService.cs)）：
  - 导出仅包含封闭清单内允许的文件（进度可选），严格排除 `.git/`、`runs/`、`edits/`、`index.sqlite*`、`tts-cache/`、`*.enc`/`.exe`/`.dll`/脚本等，且重置 `origin = "local"` 不传播外部标记。
  - 导入强校验封闭清单 SHA-256、`schema_version`（拒高版本）、条目数上限、实测解压字节上限、绝对路径/`..`/盘符与 Unix 符号链接（`S_IFLNK = 0xA000`），强制打上 `origin = "external"` 并在本机重建 `index.sqlite`。
- **App 组合根与 UI**：[EnhancersAndShareView.cs](../../src/LearnFast.App/UI/Pages/EnhancersAndShareView.cs)、[DesktopAppRuntime.cs](../../src/LearnFast.App/Composition/DesktopAppRuntime.cs)（`SaveEnhancersConfigAsync` 加密落盘至 `enhancers/config.enc` 并更新 `BuildCapabilitySnapshot()`）、[StudyView.cs](../../src/LearnFast.App/UI/Pages/StudyView.cs)（「朗读」入口）、[MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs)（`TabShare`）。

### 自动化测试

- [M23DomainAndGradingTests.cs](../../tests/LearnFast.Tests/M23DomainAndGradingTests.cs)：4 项单测（1/3/7/16/35 天错题本、连续天数与热力图、5 类二期题型五态判分与自检、模板种子确定性）。
- [M23AndM24EndToEndAndUiTests.cs](../../tests/LearnFast.IntegrationTests/M23AndM24EndToEndAndUiTests.cs)：6 项集成/红队/无头测试（开放题多评分中位数+裁判与自评、TTS 缓存命中与公式 `spoken_text` 门禁、录音转写热词与 `pending_check`、增强模型同意与 SSRF 拦截、`.lfpack` 导出剥离与不传播 `external` / 导入打 `external` 重建索引 / 路径穿越+符号链接+高版本+超限解压红队拒绝、`TabMistakes`/`TabStats`/`TabShare` 双主题 `1024×680` `AwAUI.Headless` 渲染）。

## 待补 / 后续项（进入三期前边界清单）

- **真实权重与在线供应商联调**：`sherpa-onnx` Kokoro/MeloTTS 与 SenseVoice 独立分包及真实音频质量/延迟实测；真实视觉/生图/在线 ASR/在线 TTS API Key 联调。
- **真实桌面交互与发版收尾**：实际 Windows 窗口操作、音频播放（`AwAUI.Media` / `AudioPlayer` 实时流播放与动画停留时长联动）、文件选择对话框接入导出/导入/转写按钮、无 AVX2 核心包与逐包完整许可原文、以及网络恢复后的 `git push origin main`。
- **三期范围**：`M3.1`（Moodle/Canvas 三层只读接入与日历）与 `M3.2`（笔记/试卷导出、CSV/Anki 与个人 FSRS 参数拟合）。
