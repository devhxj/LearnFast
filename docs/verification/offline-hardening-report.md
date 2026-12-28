# 离线收口硬化：许可原文内嵌、诊断本地化、FSRS-6 闭式对拍、HTML 试卷导出与双指令集核心包报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M3.1/M3.2 报告](m3-1-m3-2-report.md)

> 记录原则：仅记录已实际执行的构建、测试、发布、打包与自检结果；真实 Moodle/Canvas 隔离浏览器会话与线上登录同步按要求放在最后联调，依赖真实外部硬件/模型权重/API Key 的项均单独列为「待补 / 未完成」。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 x64 Release NativeAOT。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**（全 7 工程）。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 200, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 112、`LearnFast.IntegrationTests`: 88，耗时 `7s 916ms`）。
- **密钥扫描**：对本次新增及修改的 `scripts/`、`src/`、`tests/` 文件执行正则扫描，无 API Key / 私钥命中。
- **第三方许可全文生成**（`scripts/generate_notices.cs`）：
  - 命令：`dotnet run --file scripts/generate_notices.cs -- artifacts/THIRD_PARTY_NOTICES.txt`
  - 结果：收录 `23` 个运行包，递归扫描 NuGet 缓存并内嵌 `13` 份许可/声明原文（总计 `161,646` 字节，SHA-256 `f91e296ea34abac325ada05fac9a8fc308eed01f431ee0e46a08fa95af8d561d`）。
  - 已内嵌原文：`AwAUI.Arc.StreamMark.RaTeX` (`SIL-OFL-1.1.txt`)、`LibGit2Sharp` (`App_Readme/LICENSE.md`)、`Microsoft.ML.OnnxRuntime` (`LICENSE`)、`microsoft.ml.onnxruntime.managed` 传递依赖 (`LICENSE.txt`)、`Microsoft.ML.Tokenizers` (`LICENSE`)、`RaTeX` (`LICENSE`、`RaTeX-MIT.txt`、`SIL-OFL-1.1.txt` 及 5 平台 `THIRD_PARTY_NOTICES.*.txt`)。
  - 诚实边界：其余包（如 `AwAUI*`、`Microsoft.Data.Sqlite`、`sqlite-vec`、`bblanchon.PDFium.Win32`、`Sdcb.Simd*`、`Microsoft.Agents.AI*`、`Microsoft.Extensions.AI*`、`LibGit2Sharp.NativeBinaries`）当前本地 `.nupkg` 缓存未携带独立 LICENSE/NOTICE 文本文件（部分仅在 `.nuspec` 声明 SPDX 表达式），后续对外正式分发前需按需补齐官方仓库许可证全文。

## 双指令集 Release `win-x64` NativeAOT 核心包

| 核心包 | `IlcInstructionSet` | `LearnFast.exe` 大小 | SHA-256 | 告警检查 (`verify_publish.cs --dist`) | `--smoke-test` |
|---|---|---|---|---|---|
| `artifacts/dist-win-x64-core` | `avx2`（默认） | `62.07 MB`（`65,087,488` B） | `15d2197ceeba594076b2955d029736c5adac0a01248679f5954e07e2c4ea1ef0` | `PASS`（0 `IL/NU/CS/MAAI`） | `PASS`（5/5） |
| `artifacts/dist-win-x64-core-noavx2` | `base`（无 AVX2） | `61.87 MB`（`64,878,080` B） | `d2fa2b7c5237f32211cc2cbaee00b380b039d0101048d6765eecd8b291cd017d` | `PASS`（0 `IL/NU/CS/MAAI`） | `PASS`（5/5） |

- 两份分发包均含 `7` 个白名单二进制（`LearnFast.exe`、`e_sqlite3.dll`、`vec0.dll`、`pdfium.dll`、`onnxruntime.dll`、`git2-*.dll` 等）+ `LICENSE.txt` + `NOTICE.txt` + `THIRD_PARTY_NOTICES.txt` + `SHA256SUMS.txt`，无 `.pdb`/`.lib`/`.enc` 与非 AOT 黑名单文件。
- 两份 `LearnFast.exe` 的 SHA-256 与字节数不同，证实 `-p:IlcInstructionSet=base` 生效并生成独立的无 AVX2 兼容二进制。

## 已落地改动

1. **第三方许可全文提取**（[generate_notices.cs](../../scripts/generate_notices.cs)）：递归扫描 NuGet 缓存与关键传递原生依赖（跳过 `ref/`、`lib/` 与超过 256 KB 的非文本文件），内嵌 13 份许可/声明正文。
2. **可打印 HTML 试卷导出**（[CourseExporter.cs](../../src/LearnFast.Core/Export/CourseExporter.cs)）：新增 `ExportPrintableExamHtml(manifest, exam, exercisesById, includeAnswerKey)`，严格使用 `WebUtility.HtmlEncode` 封闭转义（零脚本、无外链、`@media print` 分页样式），`<html lang="...">` 随 `manifest.Language` 输出并默认回退 `zh-Hans`。
3. **平台文件对话框接缝**（[IPlatformFileDialogService.cs](../../src/LearnFast.Core/Abstractions/IPlatformFileDialogService.cs)）：定义 `PickOpenFileAsync` / `PickSaveFileAsync` 最小抽象接口，解耦桌面弹窗与无头测试（具体平台实现待桌面端接线）。
4. **诊断码四语言本地化映射**（[DiagnosticLocalizer.cs](../../src/LearnFast.UI/UI/Localization/DiagnosticLocalizer.cs)）：在 `StringsZhHans.cs` / `StringsJa.cs` / `StringsKo.cs` / `StringsEn.cs` 同步新增 `34` 个 `diag.*` 键，覆盖 `LmsActionSafetyClassifier`、`TtsUnavailableException`、`SpeechUnavailableException` 与 `GradingEngine` 主要诊断码；支持 `Format` 与无全局副作用的 `FormatForCulture`，未知码回退至原回退消息或原码。
5. **FSRS-6 规范闭式对拍与安全测试**（[Fsrs6OfficialParityTests.cs](../../tests/LearnFast.Tests/Fsrs6OfficialParityTests.cs)、[LocalizationCjkEnTests.cs](../../tests/LearnFast.IntegrationTests/LocalizationCjkEnTests.cs)）：
   - 逐位核对 `open-spaced-repetition` FSRS-6 公开默认 21 参数。
   - 闭式公式对拍 `InitStability(1..4)`、`InitDifficulty(1..4)`、幂律遗忘曲线与 `NextIntervalDays`（`desiredRetention` `0.9` / `0.85`）、`SameDayStability(1..4)`（含 `rating >= 3` 时 `S' >= S`）、`NextDifficulty`（线性阻尼与均值回归）及跨日 `NextRecallStability` / `NextForgetStability`。
   - 验证 `ExportPrintableExamHtml` 对 `<script>`/`<img onerror>` 的 XSS 转义、无外链、`@media print`、语言属性与答案区开关。
   - 验证 `DiagnosticLocalizer` 34 个诊断码在四语言下均返回非空且互异的本地化文本，以及未知码/空码回退。
   - 诚实说明：本轮已完成公开 FSRS-6 默认权重与闭式方程的数学对拍，**未**在仓库内导入外部官方 FSRS-6 JSON 测试向量文件。

## 延期与外部条件（未完成，如实列出）

- **放在最后联调**：真实 Moodle / Canvas 隔离浏览器会话与线上登录同步（按用户指定延期至最后）。
- **外部硬件 / 权重 / Key / 人工视觉**：
  - `sherpa-onnx` 独立分包（Kokoro/MeloTTS/SenseVoice/Zipformer 权重）与真人 50 句口述 WER/延迟；
  - 真实 BGE / Reranker ONNX 模型权重与全链路重排耗时；
  - 真实印刷/手写白板照片 OCR CER；
  - 外部 API Key（五协议文本模型、视觉/生图/在线 ASR/TTS）联调及 200 页真实付费课程生成账单；
  - 桌面端真实 GPU 窗口启动、文件对话框实现接线与 Windows CJK 字体字形人工视觉核对。
- **许可补齐**：上文列出的未随 `.nupkg` 携带独立许可正文的包，需在正式对外发布前补录其官方仓库许可原文。
