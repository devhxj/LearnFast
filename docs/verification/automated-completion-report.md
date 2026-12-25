# 自动化收口报告：对话框与诊断接线、CI 门禁、许可元数据、G5 微基准与双包校验

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [离线收口报告](offline-hardening-report.md)

> 记录原则：仅记录已实际执行的构建、测试、基准、发布、打包与校验结果；凡涉及人工登录、真实浏览器交互、真人说话、外部付费 API Key、独立模型权重或肉眼字体/渲染确认的项均统一列入「须人工参与 / 外部条件清单」放到最后。

## 验证环境与总结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 x64 Release NativeAOT。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**（全 7 工程；`LearnFast.App.csproj` 未改动、未开启 `/unsafe`）。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 206, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 113、`LearnFast.IntegrationTests`: 93，耗时 `15s 390ms`）。
- **UI 硬编码中文零残留**：`UiViewsContainZeroHardcodedCjkStringLiterals` 通过（含新增 [MainPage.Actions.cs](../../src/LearnFast.App/UI/Pages/MainPage.Actions.cs)），四语言字典键集合 100% 对等。
- **密钥扫描**：新增与修改文件正则扫描无 API Key / 私钥命中。

## G5 性能微基准实测

通过 [G5PerformanceBenchmarkTests.cs](../../tests/LearnFast.IntegrationTests/G5PerformanceBenchmarkTests.cs)（`dotnet test --project tests/LearnFast.IntegrationTests/LearnFast.IntegrationTests.csproj --no-build --filter-class '*G5PerformanceBenchmarkTests*' --output Detailed`）实测：

| 测量项 | 实测均值 | `06` 预算上限 | 结论 |
|---|---:|---:|---|
| 单道数学表达式多点采样判分（200 次） | `0.048 ms` | `< 5 ms` | 通过 |
| 1,000 张闪卡 + 20 主题今日计划编排（20 次） | `2.053 ms` | `< 10 ms` | 通过 |
| 水彩动画 8 FPS 单帧时钟 + 封闭原语 SVG 渲染（120 帧） | `0.015 ms` | `< 4 ms` | 通过 |
| 250 页 × 4 行确认资料切片词法检索（10 次，无重排） | `4.017 ms` | `< 60 ms` | 通过 |
| AVX2 包 `--smoke-test` 端到端进程耗时 | `69 ms` | `< 800 ms`（冷启动参照） | 通过 |
| 无 AVX2 包 `--smoke-test` 端到端进程耗时 | `67 ms` | `< 800 ms`（冷启动参照） | 通过 |

## 双指令集 Release `win-x64` NativeAOT 核心包与完整性校验

| 核心包 | `IlcInstructionSet` | `LearnFast.exe` 大小 | SHA-256 | `SHA256SUMS.txt` | 告警检查 | `--smoke-test` |
|---|---|---|---|---|---|---|
| `artifacts/dist-win-x64-core` | `avx2`（默认） | `64.95 MB`（`68,105,728` B） | `6f73d60daf04b1d6f5269a0428b0c4d44d84d52971b836ea054f8ebfe21c977e` | `10/10 OK` | `PASS`（0 `IL/NU/CS/MAAI`） | exit `0`（5/5，`69 ms`） |
| `artifacts/dist-win-x64-core-noavx2` | `base`（无 AVX2） | `64.74 MB`（`67,887,616` B） | `3fd2ec6478fd42e928299af813e645dceeec70cdff8d7cfa2d5b5e69d7f7dde7` | `10/10 OK` | `PASS`（0 `IL/NU/CS/MAAI`） | exit `0`（5/5，`67 ms`） |

## 第三方许可元数据与原文提取（`scripts/generate_notices.cs`）

- 升级 [generate_notices.cs](../../scripts/generate_notices.cs)：解析直接运行包与传递原生依赖的 `.nuspec`（`license` 表达式/`<license type="file">`、`licenseUrl`、`projectUrl`、`authors`、`copyright`），并按文件名规则与 `<license type="file">` 双重提取原文。
- 修正 `sqlite-vec`（`.nuspec` 声明 `MIT`，上游双许可 `MIT / Apache-2.0`）与 `bblanchon.PDFium.Win32`（`.nuspec` 声明 `Apache-2.0`，原生 `pdfium.dll` 为 BSD-3-Clause）注释。
- 实测结果：`artifacts/THIRD_PARTY_NOTICES.txt` 共 `240,214` 字节，收录 `23` 个运行包，提取 `27` 份 `.nuspec` 元数据，内嵌 **`14`** 份许可/声明原文（相比上一轮新增传递原生库 **`libgit2sharp.nativebinaries 2.0.324 :: libgit2/libgit2.license.txt`**）。

## 已完成自动化改动

1. **Windows 原生文件对话框实现**（[WindowsPlatformFileDialogService.cs](../../src/LearnFast.App/Platform/WindowsPlatformFileDialogService.cs)）：基于 `comdlg32.dll` `GetOpenFileNameW`/`GetSaveFileNameW`（单 `nint` 参数 `ExactSpelling` `DllImport`，免 `/unsafe`、零新增包、NativeAOT 零告警）；非 Windows 返回 `null`；含过滤器构造单测。
2. **组合根与 `MainPage` 全动作接线**（[DesktopAppRuntime.cs](../../src/LearnFast.App/Composition/DesktopAppRuntime.cs)、[MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs)、[MainPage.Actions.cs](../../src/LearnFast.App/UI/Pages/MainPage.Actions.cs)）：
   - `TabShare`（`EnhancersAndShareView`）：增强开关与隐私同意持久化、TTS 试听、录音离线转写（`FileDialogs`）、`.lfpack` 导出/安全导入。
   - `TabPhase3`（`Phase3WorkspaceView`）：LMS 只读提示（真实浏览器登录延期说明）、`.ics` 日历导出、Markdown 笔记导出、HTML 可打印试卷导出（`CourseExporter.ExportPrintableExamHtml`）、CSV / Anki TSV 导出与 CSV 导入、读取 `reviews.jsonl` 执行个人 FSRS-6 拟合与重置。
   - `StudyView`：`OnReadAloudStep` 调用 `TtsService.BuildSpeakableTextForBlock` + `SynthesizeAsync`。
   - 所有 `TtsUnavailableException` / `SpeechUnavailableException` 统一经 `DiagnosticLocalizer.Format(ex.Code, ex.Message)` 本地化；四语言字典同步新增 `9` 个 `action.*` 键。
3. **GitHub Actions CI 工作流**（[ci.yml](../../.github/workflows/ci.yml)）：自动化执行 G1 `-warnaserror`、G2/G3/G4/G5/G7 测试、密钥扫描、`generate_notices.cs`、Release `win-x64` NativeAOT 发布与 `verify_publish.cs` + `--smoke-test`（在 `LICENSE`/`NOTICE.md` 入库后自动启用 `--dist` 校验）。
4. **FSRS-6 多步序列回归**（[Fsrs6OfficialParityTests.cs](../../tests/LearnFast.Tests/Fsrs6OfficialParityTests.cs)）：补齐 `New → Learning → Review → Lapse(Relearning) → Review` 多步状态机与稳定性/失误计数回归。

## 须人工参与 / 外部条件清单（放到最后）

1. **真实 Moodle / Canvas 隔离浏览器会话与线上登录同步**：需人工提供学校账号并在可见界面完成登录 / 验证码 / 二次确认。
2. **真实桌面 GPU 窗口手测与字体视觉验收**：需人工打开 `LearnFast.exe` 核对中日韩英四语言字形、缩放、拖放与水彩动画观感。
3. **真实语音模型权重与真人听感/WER**：需人工下载 `sherpa-onnx`（Kokoro/MeloTTS/SenseVoice/Zipformer）独立分包权重，并由真人朗读中英各 50 句测试口述延迟与字错率。
4. **真实 OCR / BGE / Reranker 模型权重测评**：需准备真实印刷/手写白板照片测 OCR CER，及 BGE/Reranker ONNX 权重测重排耗时。
5. **外部付费 API Key 与 200 页实测账单**：五协议文本模型、视觉/生图/在线 ASR/TTS 联调及真实 200 页做熟费用记录。
6. **外部官方文件补齐（如对外正式发布）**：仓库外官方 FSRS-6 JSON 测试向量文件（当前已完成公开 21 权重与闭式方程数学对拍）；少数未在 `.nupkg` 携带独立 LICENSE 文件的包（已完整收录 `.nuspec` 表达式与项目地址）需正式分发前按需补齐原文。
7. **工作区待用户自行提交的文件**：`LICENSE`、`NOTICE.md`、`README.md`、`README.en.md`、`assets/` 等用户原有未提交修改未被本轮触碰；待你提交后 CI 将自动启用 `--dist` 全量打包校验。
