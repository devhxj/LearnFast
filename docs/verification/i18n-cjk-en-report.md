# 中日韩英国际化与本地化（i18n）实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M2.3/M2.4 报告](m2-3-m2-4-report.md)

> 记录原则：仅记录已实际执行的构建、测试、发布与自检结果；尚未全面逐页汉化/本地化的硬编码局部提示文字及真实桌面字体回退效果单独列为「待补」。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**（全 7 工程）。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 179, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 97、`LearnFast.IntegrationTests`: 82，耗时 `13s 392ms`）。
- **Release `win-x64` NativeAOT 发布与纯净分包校验**：
  - `dotnet publish` → 退出码 `0`。
  - `generate_notices.cs` → 收录 `23` 个运行包。
  - `package_release.cs` → `7` 个二进制 + `LICENSE.txt` + `THIRD_PARTY_NOTICES.txt` + `SHA256SUMS.txt`。
  - `verify_publish.cs --dist` → `PASS`（发布日志无 `IL/NU/CS/MAAI` 告警或错误；`LearnFast.exe` `61.80 MB`）。
  - `artifacts\dist-win-x64-core\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。

## 已落地范围

- **契约常量与持久化**（[LearnFastDomainConstants.cs](../../src/LearnFast.Contracts/LearnFastDomainConstants.cs)、[AppConfigPayloads.cs](../../src/LearnFast.Contracts/App/AppConfigPayloads.cs)）：
  - 新增 `UiLocales`（`system` / `zh-Hans` / `ja` / `ko` / `en`）。
  - `UiThemePayload` 新增 `Language`（默认 `"system"`，向后兼容旧 `ui-theme.json`）。
- **多语言中心与四套独立字典**（[AppStrings.cs](../../src/LearnFast.App/UI/Localization/AppStrings.cs)、[StringsZhHans.cs](../../src/LearnFast.App/UI/Localization/StringsZhHans.cs)、[StringsJa.cs](../../src/LearnFast.App/UI/Localization/StringsJa.cs)、[StringsKo.cs](../../src/LearnFast.App/UI/Localization/StringsKo.cs)、[StringsEn.cs](../../src/LearnFast.App/UI/Localization/StringsEn.cs)）：
  - 基于 `AwAUI.Localization`（按线程隔离 `LocalizationManager`，支持 `SetCulture` 动态切换与 `zh-Hans` 缺失键兜底）。
  - 区域标签自动归一化（`zh-CN`/`zh-SG` → `zh-Hans`，`ja-JP` → `ja`，`ko-KR` → `ko`，`en-*` 及其他非中日韩系统区域 → `en`）。
  - 中文显示名继续保持 `AppStrings.ProductDisplayName`（`"学得快"`）；日/韩/英界面使用 `"LearnFast"`；语言选择按钮使用母语自称（`简体中文` / `日本語` / `한국어` / `English`）。
- **运行时与设置页接线**（[DesktopAppRuntime.cs](../../src/LearnFast.App/Composition/DesktopAppRuntime.cs)、[MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs)）：
  - 启动时若 `ui-theme.json` 已显式指定语言则自动应用；设置页「外观、语言与动效」卡片内新增语言切换栏并实时刷屏与落盘。
  - 将顶部「向导」与课程入口「错题本 / 学习统计 / 增强与分享 / 动效」切换为 `AppStrings.Get(...)`。
- **自动化测试**（[LocalizationCjkEnTests.cs](../../tests/LearnFast.IntegrationTests/LocalizationCjkEnTests.cs)）：
  - 四语言字典键集合 **100% 对等**（零缺失、零多余、零空值）。
  - 区域标签归一化与多语言文案查表校验。
  - `UiThemePayload.Language` 序列化往返与旧版 JSON 默认 `"system"` 兼容性测试。
  - `AwAUI.Headless` `1024×680` 四语言（`zh-Hans` / `ja` / `ko` / `en`）双主题渲染测试。

## 待补 / 后续收口

- **子视图局部硬编码文案外移**：目前壳层与全部 `AppStrings` 字典键均已覆盖四语言；各子视图内部仍存在部分直接书写的中文辅助说明/按钮标签（如 `Settings` 描述、`StudyView` / `TutorView` / `EnhancersAndShareView` 内部分说明句），以及服务层返回的错误/状态消息（仍保留中文诊断文字），后续可逐步收敛为资源键或错误码映射。
- **窗口标题与字体实机核对**：`Program.cs` 中启动窗口标题当前使用 `AppStrings.ProductDisplayName`；日文/韩文汉字字形回退与真实桌面切换手感待启动 Windows 实机窗口复核。
- **远端推送**：待网络恢复后推送本地 `main` 提交至 `origin/main`。
