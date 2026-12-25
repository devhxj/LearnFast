# UI 全量四语言外移与三期（M3.1 / M3.2）实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [i18n 基础报告](i18n-cjk-en-report.md) · [M2.3/M2.4 报告](m2-3-m2-4-report.md)

> 记录原则：仅记录已实际执行的构建、测试、发布、打包与自检结果；依赖真实浏览器登录 Moodle/Canvas 线上站点、真实桌面手测、外部模型 Key 或远端网络的项均单独列为「待补 / 未完成」。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**（全 7 工程）。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 188, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 101、`LearnFast.IntegrationTests`: 87，耗时 `17s 475ms`）。
- **Release `win-x64` NativeAOT 发布与纯净分包校验（更新至 M3.2）**：
  - `dotnet publish` → 退出码 `0`。
  - `generate_notices.cs` → 收录 `23` 个运行包。
  - `package_release.cs` → 产出 `7` 个二进制 + `LICENSE.txt` + `NOTICE.txt` + `THIRD_PARTY_NOTICES.txt` + `SHA256SUMS.txt`（使用了工作区当前的打包脚本）。
  - `verify_publish.cs --dist` → `PASS`（无 `IL/NU/CS/MAAI` 告警或错误；`LearnFast.exe` `62.06 MB`、`e_sqlite3.dll` `1.88 MB`、`vec0.dll` `0.27 MB`、`pdfium.dll` `7.51 MB`、`onnxruntime.dll` `19.65 MB`、`git2-*.dll` 齐全，无 `.pdb`/`.lib`/`.enc`）。
  - `artifacts\dist-win-x64-core\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。

## 已落地范围

### 一、UI 全量硬编码中文外移（`zh-Hans` / `ja` / `ko` / `en`）

- 将 `src/LearnFast.App/UI/Pages/`、`Components/` 与 `Styles/` 下全部 12 个视图与组件中的硬编码中文全部外移至 [StringsZhHans.cs](../../src/LearnFast.App/UI/Localization/StringsZhHans.cs)、[StringsJa.cs](../../src/LearnFast.App/UI/Localization/StringsJa.cs)、[StringsKo.cs](../../src/LearnFast.App/UI/Localization/StringsKo.cs)、[StringsEn.cs](../../src/LearnFast.App/UI/Localization/StringsEn.cs)。
- 在 [AppStrings.cs](../../src/LearnFast.App/UI/Localization/AppStrings.cs) 新增 `Format(key, args)` 与基于 `AsyncLocal` 的 `PushScopedCulture(requestedTag)`（作用域覆盖，避免并发测试或局部渲染互相污染进程全局语言）。
- 新增自动化回归测试 `UiViewsContainZeroHardcodedCjkStringLiterals`（[Phase3AndI18nHardeningTests.cs](../../tests/LearnFast.IntegrationTests/Phase3AndI18nHardeningTests.cs)），证实 UI 层代码行零硬编码中文残留（注释除外），同时四语言字典键集合保持 **100% 对等**。

### 二、三期 M3.1（Moodle / Canvas 三层只读接入与日历）

- **契约**（[LearnFastDomainConstants.cs](../../src/LearnFast.Contracts/LearnFastDomainConstants.cs)、[Phase3Payloads.cs](../../src/LearnFast.Contracts/Phase3/Phase3Payloads.cs)、[ContractsJsonContext.cs](../../src/LearnFast.Contracts/Serialization/ContractsJsonContext.cs)）：`SourceKinds.LmsFile`、`LmsPlatforms`、`LmsActionVerdicts` 与同步/日历载荷。
- **三层只读安全分类器**（[LmsActionSafetyClassifier.cs](../../src/LearnFast.Core/Security/LmsActionSafetyClassifier.cs)）：
  - 第一层：纯逻辑校验 HTTP 方法（仅 `GET`/`HEAD`）、同源公网 HTTPS、禁凭据/私网/回环/云元数据 IP、拦截写路由与危险操作（作业提交/考试作答/发帖/删除/评分/支付/退课），遇验证码/Turnstile/反爬挑战立即报 `block_anti_bot_or_auth` 且绝不绕过。
  - 第二层：复用 `PromptFenceBuilder.WrapUntrustedData` 围栏包裹同步正文。
  - 第三层：`IsAuthorizationActive` 默认 2 分钟超时拒绝。
- **只读同步服务**（[LmsReadOnlySyncService.cs](../../src/LearnFast.Infrastructure/Lms/LmsReadOnlySyncService.cs)）：强制落盘 `source_kind: "lms_file"`、`trust_level: "external_untrusted"`、`status: "pending_check"`（不变量 3）。
- **学习日历与 `.ics` 导出**（[StudyCalendarBuilder.cs](../../src/LearnFast.Core/Calendar/StudyCalendarBuilder.cs)）：聚合考试日、到期复习卡（排除 `new`）与到期错题，导出 RFC 5545 转义 `.ics`（CRLF 行尾）。

### 三、三期 M3.2（笔记/试卷导出、Anki CSV 与个人 FSRS-6 参数拟合）

- **封闭结构导出与闪卡互通**（[CourseExporter.cs](../../src/LearnFast.Core/Export/CourseExporter.cs)）：导出 Markdown 课程笔记与可打印试卷（可选含答案区）；导出 RFC 4180 CSV（中和 `=`/`+`/`-`/`@` 电子表格公式注入并支持往返导入）与 Anki UTF-8 TSV（显式 `#html:false`）。
- **个人 FSRS-6 参数拟合**（[FsrsParameterFitter.cs](../../src/LearnFast.Core/Scheduling/FsrsParameterFitter.cs)）：复用 `Fsrs6Scheduler.DefaultWeights`，过滤 `IsUndo` 记录，低于样本门槛（默认 `30`）保留默认权重，达到门槛执行确定性网格搜索优化幂律衰减指数 `w[20] ∈ [0.05, 0.50]`，保证拟合后对数损失不劣化。
- **工作区视图与接线**：[Phase3WorkspaceView.cs](../../src/LearnFast.App/UI/Pages/Phase3WorkspaceView.cs)（全程四语言资源键）、[DesktopAppRuntime.cs](../../src/LearnFast.App/Composition/DesktopAppRuntime.cs)、[MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs)（`TabPhase3`）。

### 四、本轮修复记录

1. `LmsActionSafetyClassifier.cs`：统一使用 `safeUrl = rawUrl ?? string.Empty`，消除 8 处 `CS8604` 警告。
2. `AppStrings.cs` / `MainPage.cs` / `LocalizationCjkEnTests.cs` / `Phase3AndI18nHardeningTests.cs`：引入 `PushScopedCulture`（`AsyncLocal`）修复并行测试中 `InitialLanguage = "ko"` 污染 `AppShellAndSpeechM15Tests` 断言 `"今日"` 的竞态问题。

### 五、自动化测试

- [Phase3M31M32Tests.cs](../../tests/LearnFast.Tests/Phase3M31M32Tests.cs)：4 项单测（三层只读与反爬/SSRF 拦截、日历与 `.ics`、FSRS-6 低样本回退与对数损失优化、Markdown/试卷/防注入 CSV 往返/Anki TSV）。
- [Phase3AndI18nHardeningTests.cs](../../tests/LearnFast.IntegrationTests/Phase3AndI18nHardeningTests.cs)：3 项集成/红队/无头测试（UI 零硬编码中文扫描、LMS 超时拒绝/反爬停机/`external_untrusted` 落盘、`TabPhase3` 日/韩/英双主题 `1024×680` `AwAUI.Headless` 渲染）。

## 仍待补 / 外部条件清单

- **真实 Moodle / Canvas 隔离浏览器会话**：线上 OAuth/Cookie 登录与真实页面抓包同步需真实学校账号与内置隔离 WebView 会话联调。
- **服务层中文诊断文字国际化**：UI 视图已清零硬编码中文；服务层/校验器返回的错误提示与诊断消息仍为中文，后续如面向多语言分发可升级为稳定错误码由 UI 层映射。
- **导出/打印增强**：PDF / Word 排版导出、真实桌面文件选择器对话框接线、窗口标题按当前语言动态切换与 Windows CJK 字体字形实机核对。
- **既有外部条件**：`sherpa-onnx` 独立分包与实机语音/音频、真实 BGE/Reranker 权重、真实 API Key、FSRS-6 官方向量 JSON 对拍、200 页付费账单、无 AVX2 核心包与逐包完整许可原文、网络恢复后推送 `origin/main`。
