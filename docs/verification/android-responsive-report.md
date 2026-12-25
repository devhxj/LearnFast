# Android（手机/平板）跨平台底座与响应式自适应布局验证报告

[文档导航](../architecture/README.md) · [Android 与响应式架构](../architecture/07-android-and-responsive-adaptation.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md)

> 记录原则：仅记录已实际执行的构建、测试、无头渲染、基准与 NativeAOT 发布结果；当前开发机未安装 `.NET android` 工作负载与 Android SDK，`net11.0-android` 真机/APK 编译与真机手测明确列为「待环境就绪后验证」。

## 验证结果总览（2026-12-25）

- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**（全 7 工程，含 `LearnFast.Infrastructure.csproj` 平台条件守卫）。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 225, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 121、`LearnFast.IntegrationTests`: 104，耗时 `9s 085ms`）。
- **新增移动交互与生命周期验证**：
  - `NavigationHistoryStack` 去重、上限 32 裁剪、弹栈与重置；
  - `MainPage.HandleBackNavigation()` 优先级返回链（关闭引用抽屉 → 退回课程页 → 退回今日根页 → 交还系统返回 `false`）；
  - `ReviewGestureController` 轻触翻转、未翻面滑动拦截、四向滑动映射 FSRS 1–4 档与斜滑/抖动过滤；
  - `AppLifecycleCoordinator` 切后台自动落盘未交卷模拟考草稿/剩余时间并暂停做熟、`OnLowMemory()` 清理回调与 `OnResuming()` 记录。
- **本机 Android 环境探测**：`%LOCALAPPDATA%\Android\Sdk`（含 `adb.exe` 与 `android-24/25/29/34/35` 平台）已存在，但当前 `JAVA_HOME` 为 JDK 8 且 `dotnet workload list` 未安装 `android` 工作负载。
- **G4 多形态无头渲染**（[AndroidReadinessAndResponsiveUiTests.cs](../../tests/LearnFast.IntegrationTests/AndroidReadinessAndResponsiveUiTests.cs)）：
  - 覆盖手机竖屏 `390×844`（学习/复习/读取检查/统计，暖纸与松墨双主题）、平板竖屏 `768×1024`、平板横屏 `1280×800` 与桌面 `1024×680` 共 7 组 `AwAUI.Headless` 实渲染断言，及动态 `MainPage.UpdateViewport(...)` 旋屏/展开切壳验证。
  - UI 层硬编码中文零残留测试（`UiViewsContainZeroHardcodedCjkStringLiterals`）继续通过。
- **G5 调度优化实测**：优化 `BetaMasteryCalculator.LogGamma` 静态系数表、`Beta(1,1)` 闭式分位数与 `DailyPlanScheduler` $O(T)$ 先修集合后，1,000 张闪卡 + 20 主题今日计划编排均值由 `2.053 ms` 降至 **`0.051 ms`**（预算 `< 10 ms`）。
- **Release `win-x64` NativeAOT 回归**：拆出 `LearnFast.UI` 共享库后全 8 工程 `0` 警告 `0` 错误（225/225 测试 `5s 178ms`），`artifacts/dist-win-x64-core`（`LearnFast.exe` `65.06 MB`）通过 `verify_publish.cs --dist` 零 `IL/NU/CS/MAAI` 告警断言与 `--smoke-test` 5/5 PASS。
- **NuGet 元数据核实**：已实查 `AwAUI.Android.App 0.3.20`（`AwAUIActivity`、`AndroidAppBuilder`）与 `AwAUI.Android 0.3.20`（`AwAUIAndroidActivity`、`AndroidBackButtonService`、`AndroidStorageProvider`、`AndroidShareService`、`AndroidHapticsService`、`AndroidSystemBarsService`、`AndroidScreens`），以及 `bblanchon.PDFium.Android 162.0.8230`，均已登记至 `Directory.Packages.props`。
- **本机安装阻塞记录（2026-12-25）**：本机 `%LOCALAPPDATA%\Android\Sdk`（`android-34`/`35`、`build-tools 36.0.0`、`adb.exe`）已就绪；但 `.NET android` 工作负载（44 个包，约 1.5 GB）与 `Microsoft.OpenJDK.21`（约 180 MB）在无代理直连下大文件下载持续限速/重置（`ProxyEnable=0`），已中止后台下载并清理临时缓存。待开启代理或通过 Visual Studio Installer 勾选安装 Android 工作负载与 JDK 21 后，即可立即创建并编译 `LearnFast.Android` `.apk`。

## 已落地代码

1. **单一响应式规则源**：[AdaptiveLayoutProfile.cs](../../src/LearnFast.Core/Layout/AdaptiveLayoutProfile.cs)（`SafeAreaInsets`、`ViewportMetrics`、`FormFactorClass`、`NavigationChromeKind`、`AdaptiveLayoutProfile.Resolve`，遵循 Material 3 / Android WindowSizeClass `600dp` / `840dp` 断点、横屏矮手机高度保护、IME 软键盘底部避让 `EffectiveBottom` 与 48dp 触控热区）。
2. **全视图自适应升级**：[ResponsiveLayoutStyle.cs](../../src/LearnFast.App/UI/Styles/ResponsiveLayoutStyle.cs)、[MainPage.cs](../../src/LearnFast.App/UI/Pages/MainPage.cs)（手机底部 5 入口导航栏 + 精简顶栏 / 平板 88dp 左侧导航轨 / 桌面顶栏 + 动态 `UpdateViewport`），以及 `StudyView`、`IngestReviewView`、`ReviewView`、`TutorView`、`MistakeBookAndStatsView`、`TodayAndSearchView`、`ExamView`、`CookMonitorView`、`NewCourseAndOutlineView`、`CourseHistoryAndEditView`、`EnhancersAndShareView`、`Phase3WorkspaceView` 全量接入 `AdaptiveLayoutProfile` 与折行/双栏切换。
3. **无桌面原生依赖的 Android 底座接缝**：
   - [FileSnapshotCourseHistoryService.cs](../../src/LearnFast.Infrastructure/History/FileSnapshotCourseHistoryService.cs)（实现 `ICourseGitService` + `ICourseHistoryReader`，纯托管内容寻址 `.snapshots/`，无 `LibGit2Sharp` 依赖，已通过增量改课与三方合并撤销端到端测试；`DesktopAppRuntime` 在 Android/iOS 自动切换）。
   - [IngestWorkerProtocol.cs](../../src/LearnFast.Infrastructure/Ingest/IngestWorkerProtocol.cs) & [FileSystemIngestService.cs](../../src/LearnFast.Infrastructure/Ingest/FileSystemIngestService.cs)：抽象 `IIngestJobRunner` 并新增 `InProcessIngestJobRunner`（复用 `IngestWorkerHost`，绕开 Android SELinux/W^X 限制，已通过端到端无子进程字幕读取测试）。
   - [IIngestAndRetrievalServices.cs](../../src/LearnFast.Core/Abstractions/IIngestAndRetrievalServices.cs) & [PdfiumDocumentReader.cs](../../src/LearnFast.Infrastructure/Ingest/PdfiumDocumentReader.cs)：新增跨平台 `IPdfDocumentReader` 契约与 `PdfiumDocumentReaderAdapter`。
4. **架构文档**：新增 [07-android-and-responsive-adaptation.md](../../docs/architecture/07-android-and-responsive-adaptation.md) 记录完整 Android 架构、依赖兼容矩阵与头工程拆分路线。

## 待安装 Android SDK / 工作负载后推进项

- 安装 `.NET android` 工作负载（`dotnet workload install android`）与 Android SDK / JDK；
- 拆出共享 UI 类库 `LearnFast.UI`（纯 `net11.0`，`LearnFast.App` 桌面薄壳与 `LearnFast.Android` `net11.0-android` 头工程共同引用），对 `LearnFast.Infrastructure` 的 `bblanchon.PDFium.Win32` / `LibGit2Sharp` 加平台条件引用；
- 接入 `AwAUI.Android.App`（`MainActivity : AwAUIActivity` + OpenGL ES 3 + `WindowInsetsCompat` 注入 `UpdateViewport`）以及 Android 原生适配器（`AndroidKeyStore`、`PdfRenderer` / `bblanchon.PDFium.Android`、SAF 文件选择与相机拍照、`AudioRecord`）；
- 在 Android 手机与平板真机/模拟器完成 APK/AAB 构建、触控、旋屏、分屏、软键盘与中日韩英字形实测。
