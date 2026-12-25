# 一期 M1.5 实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M0 验证报告](m0-report.md) · [M1.4 报告](m1-4-report.md)

> 记录原则：仅记录已实际执行的构建、测试与发布结果；涉及真实麦克风 50 句口述、独立分包 `sherpa-onnx` 推理压测、人工启动桌面双模式窗口及未成功的远端推送等事项均单独列为「未完成 / 待补」。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 126, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 86、`LearnFast.IntegrationTests`: 40，耗时 `7s 421ms`）。
- **Release `win-x64` NativeAOT 发布与校验**：
  - `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` → 退出码 `0`。
  - `dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log` → `PASS`，无 `IL/NU/CS/MAAI` 告警或错误。
  - 产物：`LearnFast.exe`（`60.60 MB`）、`e_sqlite3.dll`（`1.88 MB`）、`vec0.dll`（`0.27 MB`）、`pdfium.dll`（`7.51 MB`）、`onnxruntime.dll`（`19.65 MB`），另含 `LibGit2Sharp` 原生库 `git2-5853918.dll`。
  - `artifacts\win-x64-aot\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。

## 已落地范围

### 契约、Core 术语热词与语音服务

- [AsrConfigPayloads.cs](../../src/LearnFast.Contracts/App/AsrConfigPayloads.cs) + [ContractsJsonContext.cs](../../src/LearnFast.Contracts/Serialization/ContractsJsonContext.cs)：新增 `AsrConfigPayload`（`asr/config.enc`）与 `OnboardingStatePayload`（`onboarding.json`）并注册源生成上下文。
- [GlossaryHotwordCorrector.cs](../../src/LearnFast.Core/Speech/GlossaryHotwordCorrector.cs)：纯逻辑热词表生成与别名确定性纠偏（保留原文供一键撤销）。
- [SpeechDictationServices.cs](../../src/LearnFast.Infrastructure/Speech/SpeechDictationServices.cs)：
  - `WindowsAudioCaptureProbe`：`LibraryImport("winmm.dll")` 调 `waveInGetNumDevs()` 实机探测 Windows 麦克风数量（零新增 NuGet 包、AOT 安全）。
  - `SherpaOnnxRuntimeProbe`：探测运行库与流式模型目录（避免与 M0 V5 发现的 `onnxruntime.dll` `1.28.2` vs `1.32.0` 冲突而强行混装）。
  - `HybridSpeechRecognizer`：按 `provider_type`（`local` / `online` / `disabled`）分派；在线路径走 OpenAI 兼容 `audio/transcriptions` 并强制 `online_consent` 与公网 HTTPS 校验。
  - `DictationController`：维护 `Idle` / `Listening` / `Processing` / `Unavailable` / `Error` 状态机、灰色中间结果、术语纠偏与撤销。

### 桌面壳、双主题、本地化、组合根、向导与设置页

- [ThemeTokens.cs](../../src/LearnFast.App/UI/Styles/ThemeTokens.cs)：严格对齐 03 文档的「暖纸（`warm_paper`）」与「松墨（`pine_ink`）」语义色令牌，内置 WCAG 2.1 相对亮度对比度计算函数。
- [AppStrings.cs](../../src/LearnFast.App/UI/Localization/AppStrings.cs)：简体中文文案全部经 `AwAUI.Localization`（`DictionaryLocalizationSource` + `LocalizationManager`）管理，按线程创建 `LocalizationManager` 以遵守 AwAUI `design/38` `State<T>` 线程亲和约束。
- [DesktopAppRuntime.cs](../../src/LearnFast.App/Composition/DesktopAppRuntime.cs)：统一组合根（分离配置/数据目录、DPAPI/内存加密配置存储、课程仓储、Git 快照、判分/校验/FSRS/掌握度/今日计划、事件总线、口述控制器、请求地址预览、`LEARNFAST_FAKE_AI=1` 开关与示例课一键复制/恢复）。
- [DictationMicButton.cs](../../src/LearnFast.App/UI/Components/DictationMicButton.cs)：输入框旁口述状态角标按钮（含 `按住 F9 说话`、探测与撤销纠偏入口）。
- [MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs) + [Program.cs](../../src/LearnFast.App/Program.cs)：顶部五入口导航（今日 / 课程 / 复习 / 模拟考 / 导师）、首次启动五步向导（数据目录 → 文本模型 → 口述配置 → 示例课程 → 开始使用）、设置页（五协议切换与 URL 预览、工具探测入口、检索/OCR/口述说明、暖纸/松墨/动效档位切换、一键恢复示例课）。

### 新增测试

- [GlossaryHotwordTests.cs](../../tests/LearnFast.Tests/GlossaryHotwordTests.cs)（热词去重、别名纠偏与原文保留）。
- [AppShellAndSpeechM15Tests.cs](../../tests/LearnFast.IntegrationTests/AppShellAndSpeechM15Tests.cs)（双主题 WCAG ≥ 4.5:1 自动断言、`AwAUI.Headless` `1024×680` 五组主壳/向导/设置/双主题离屏渲染与背景像素校验、`DesktopAppRuntime` 加密落盘无明文与示例课恢复、无麦克风 / 缺 `sherpa-onnx` 清晰中文降级、流式中间结果 → 术语纠偏 → 撤销）。

## 本轮修复记录

1. `AppStrings.cs`：修正为 `AwAUI.Localization 0.3.20` 实际 API（`DictionaryLocalizationSource().Add(...)`、`LocalizationManager(CultureInfo)`、`Manager.T(key)`），并改用 `ThreadLocal<LocalizationManager>` 解决并行测试下 AwAUI `design/38` `State<T>` 跨线程异常。
2. `MainPage.cs`：在首次 `Build()` 前执行 `EnsureInitializedFromProps()`，避免 `AwAUI` 首次渲染阶段尚未调用 `OnMount()` 导致 `InitialTab`/`InitialThemeMode` 晚一帧生效。
3. `AppShellAndSpeechM15Tests.cs`：补齐 `using AwAUI.Platform;`。

## 未完成 / 待补事项

- **远端推送待补**：本轮尝试 `git push origin main` 两次均因 `github.com:443` 连接超时失败，M1.4（`baea88b`、`afd37f1`、`66a92e4`）与 M1.5 提交当前保存在本地 `main`。
- **本地 `sherpa-onnx` 真实流式解码与 50 句口述 WER 未实测（V15）**：因 M0 V5 已发现 `onnxruntime.dll` 版本冲突（`1.28.2` vs `1.32.0`），核心包未混装 `sherpa-onnx` 原生库；待独立分包/统一 `onnxruntime` 版本并接入真实 Zipformer/SenseVoice 权重后补真人延迟与字错率实测。
- **快捷键全局绑定、设置页表单输入控件与基准截图归档**：当前设置页已提供协议切换/URL 预览/主题切换/示例课恢复与状态反馈，完整的 API Key 文本输入框、`Ctrl+1..5`/`Ctrl+,`/`F9` 全局快捷键分发及 G4 基准 PNG 对比图随 M1.6/M1.7 交互完善补齐。
- **既有未完成项仍有效**：真实在线 API Key（V10/V14）、真实 BGE/Reranker 权重耗时、真实 OCR CER、FSRS-6 官方 JSON 向量对拍、200 页付费账单与手动桌面窗口双模式启动。
