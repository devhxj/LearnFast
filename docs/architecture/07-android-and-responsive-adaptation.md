# 07 Android（手机与平板）跨平台与响应式适配架构

[文档导航](README.md) · [模块架构与边界](04-module-architecture-and-boundaries.md) · [验证清单与闸门](06-verification-roadmap-and-acceptance-gates.md)

## 设计目标

LearnFast（学得快）不仅面向 Windows x64 桌面端，同时在架构与 UI 层原生规划 **Android 手机与平板应用**（基于 `AwAUI.Android.App` 的 OpenGL ES 3 自绘原生渲染，无 WebView 套壳，与桌面端共享同一套 C# 领域逻辑与页面组件树）。

核心原则：
1. **单套逻辑、单套 UI 树**：`Contracts`、`Core`、`Agent` 与 `Infrastructure` 保持纯 `net11.0` 跨平台兼容；UI 视图消费单一事实来源 `AdaptiveLayoutProfile`，不把手机/平板布局分叉成两套页面代码。
2. **不变量 1–7 跨平台保持不变**：离线可用、引用可追溯、宿主校验与确认门禁、加密存储、本地基线零依赖增强模型，全部在 Android 手机与平板上同等生效。
3. **手机与平板差异由架构规则决定**：按 Material 3 / Android `WindowSizeClass` 标准断点自动切换导航壳层、单双栏与触控热区，支持旋屏、折叠屏展开、分屏多窗口与 IME 软键盘动态避让。

## 手机 / 平板 / 桌面响应式断点与布局规则

规则唯一归属：[AdaptiveLayoutProfile.cs](../../src/LearnFast.Core/Layout/AdaptiveLayoutProfile.cs)（纯 Core 逻辑，与 UI 框架解耦）。

| 形态分级（`FormFactorClass`） | 触发条件（逻辑 dp） | 主导航（`NavigationChromeKind`） | 读取检查页 | 学习页引用 / 导师侧栏 | 统计指标网格 | 最小触控热区 | 键鼠快捷键后缀 |
|---|---|---|---|---|---|---|---|
| `PhoneCompact`（手机竖屏 / 窄分屏） | 宽度 `< 600 dp` | 精简顶栏 + **底部 5 入口导航栏** | 上下堆叠 | 上下堆叠（抽屉/卡片） | 2 列折行 | `48 dp` | 隐藏 |
| `TabletMedium`（平板竖屏 / 折叠屏 / 横屏矮手机） | `600–839 dp`（或触控高度 `< 500 dp`） | **左侧竖排导航轨（88 dp）** | 左右双栏（左 `220 dp`） | 上下堆叠 | 4 列 | `48 dp` | 仅外接键盘时显示 |
| `TabletExpanded`（平板横屏 / DeX 触控） | 宽度 `≥ 840 dp` 且触控为主 | **左侧竖排导航轨（88 dp）** | 左右双栏（左 `280 dp`） | 左右双栏（右 `280 dp`） | 4 列 | `48 dp` | 仅外接键盘时显示 |
| `Desktop`（Windows / macOS / Linux 键鼠） | 宽度 `≥ 840 dp` 且键鼠为主 | **顶部 5 入口导航栏** | 左右双栏（左 `280 dp`） | 左右双栏（右 `320 dp`） | 4 列 | `32 px` | 显示 |

- **安全区与软键盘避让**：`SafeAreaInsets(Top, Bottom, Left, Right, KeyboardBottom)` 通过 `EffectiveBottom = max(Bottom, KeyboardBottom)` 统一避让 Android 状态栏、刘海/挖孔、全面屏手势条与弹出的 IME 软键盘。
- **动态旋屏与分屏**：宿主在窗口尺寸变化、屏幕旋转、折叠屏展开或软键盘显隐时调用 `MainPage.UpdateViewport(ViewportMetrics)`，驱动导航壳层与各子视图即时重排。
- **Android 系统返回栈与优先级**（[NavigationHistoryStack.cs](../../src/LearnFast.Core/Layout/NavigationHistoryStack.cs) + `MainPage.HandleBackNavigation()`）：按「关闭学习页引用抽屉 → 关闭导师侧栏 → 退出临时旁问 → 弹出历史返回栈 → 退回今日根页 → 交还系统退出」优先级响应系统返回键与手势侧滑返回，并在手机顶栏与平板导航轨显示返回按钮。
- **触控手势与相机拍照导入**（[ReviewGestureController.cs](../../src/LearnFast.Core/Layout/ReviewGestureController.cs)、[IPlatformMediaCaptureService.cs](../../src/LearnFast.Core/Abstractions/IPlatformMediaCaptureService.cs)）：闪卡复习页支持轻触翻转、翻开后四向滑动评分（左重来 / 右良好 / 上容易 / 下困难，拒绝斜滑与未翻面误触）；新建课程页预留「拍照导入白板/讲义」入口。
- **移动端生命周期与低内存协同**（[IAppLifecycleCoordinator.cs](../../src/LearnFast.Core/Abstractions/IAppLifecycleCoordinator.cs) + [AppLifecycleCoordinator.cs](../../src/LearnFast.App/Composition/AppLifecycleCoordinator.cs)）：在 Android `OnPause`/`OnStop` 切后台时自动落盘未交卷模拟考草稿与剩余时间并暂停活跃做熟任务，在 `OnTrimMemory` 低内存时清理非关键缓存而不丢弃用户草稿。
- **工程条件依赖守卫**（[LearnFast.Infrastructure.csproj](../../src/LearnFast.Infrastructure/LearnFast.Infrastructure.csproj)）：已对 `sqlite-vec`、`LibGit2Sharp` 与 `bblanchon.PDFium.Win32` 及对应桌面适配器源码加上 `-android`/`-ios` 条件排除，确保未来多目标构建不引入 Win32 原生库。

## 跨平台依赖与原生边界矩阵（已核实）

以下矩阵基于本地 NuGet 缓存与上游包 `runtimes/` 实查结果制定：

| 能力 / 依赖 | Windows x64（桌面） | Android `arm64-v8a`（手机 / 平板） | 抽象接缝与状态 |
|---|---|---|---|
| UI 渲染与宿主机 | `AwAUI.Desktop.App`（D3D11 / Vulkan / Software） | `AwAUI.Android.App`（`MainActivity : AwAUIActivity`，OpenGL ES 3） | 待装 `android` 工作负载后拆出 `LearnFast.UI` 共享库与 `LearnFast.Android` 头工程 |
| 契约 / Core / MAF Agent | `net11.0` 纯托管 | `net11.0` 纯托管（100% 直接复用） | 已就绪 |
| 图像解码与本地 OCR | `Sdcb.SimdCodecs` + `Sdcb.SimdPaddleOCR`（AVX2 / Base） | 纯 C# SIMD（ARM64 AdvSimd 直接运行，无原生二进制锁定） | 已就绪 |
| 本地推理（ONNX） | `Microsoft.ML.OnnxRuntime 1.32.0`（`win-x64`） | `Microsoft.ML.OnnxRuntime 1.32.0`（**已内置 `runtimes/android`**） | 已就绪 |
| SQLite + 词法检索 | `Microsoft.Data.Sqlite` + FTS5 + `sqlite-vec` | `Microsoft.Data.Sqlite` + FTS5 / 纯托管 `inverted_postings`（`sqlite-vec` 当前包无 Android 二进制，自动降级词法） | `CourseSearchIndex` 已内置无 `vec0` 降级 |
| 课程版本历史 | `GitCourseHistoryService`（`LibGit2Sharp`，`.git`） | **`FileSnapshotCourseHistoryService`**（纯托管内容寻址 `.snapshots/`，零原生库） | **已落地并通过测试**；`DesktopAppRuntime` 在 Android/iOS 自动切换 |
| PDF 读取与页图 | `PdfiumDocumentReaderAdapter`（`bblanchon.PDFium.Win32`） | 接入 `IPdfDocumentReader`：首选系统内置 `Android.Graphics.Pdf.PdfRenderer`（零包体增量）或 `bblanchon.PDFium.Android`（完整文本层坐标） | **`IPdfDocumentReader` 接缝已落地** |
| 读取任务隔离 | `IngestWorkerClient`（`--ingest-worker` 子进程崩溃隔离） | **`InProcessIngestJobRunner`**（复用 `IngestWorkerHost`，绕开 SELinux/W^X 禁拉任意子进程限制；后续可升级 Android `isolatedProcess` Service） | **`IIngestJobRunner` 与 `InProcessIngestJobRunner` 已落地并通过测试** |
| 公式渲染（RaTeX） | `RaTeX 1.0.0`（`win-x64` 原生库） | `RaTeX 1.0.0` 当前无 Android `.so`；降级文本/Unicode 展示，后续可交叉编译 `aarch64-linux-android` `libratex_ffi.so` | `StudyView` 已有安全降级展示 |
| 主密钥加密 | `WindowsDpapiMasterKeyProvider`（DPAPI） | `AndroidKeystoreMasterKeyProvider`（`AndroidKeyStore` 硬件 AES-GCM） | `IMasterKeyProvider` 接缝已就绪，Android 实现待装 SDK 后接入 |
| 文件选择与拍照导入 | `WindowsPlatformFileDialogService`（`comdlg32.dll`） | Android SAF（`ACTION_OPEN_DOCUMENT` / `ACTION_CREATE_DOCUMENT`）+ 相机拍摄白板/讲义照片 | `IPlatformFileDialogService` 接缝已就绪，Android 实现待装 SDK 后接入 |
| 麦克风与口述 | `WindowsAudioCaptureProbe`（`winmm.dll`）+ `F9` 热键 | `AndroidAudioCaptureProbe`（`AudioRecord` + 运行时录音权限）+ 按住麦克风按钮 | `IAudioCaptureProbe` 接缝已就绪，Android 实现待装 SDK 后接入 |

## Android 头工程落地路线（待安装 `android` 工作负载后执行）

当前开发机仅安装 `wasm-tools` 工作负载，尚未安装 .NET `android` 工作负载与 Android SDK。待环境就绪后按三步落地，零破坏现有 Windows NativeAOT 管线：

1. **拆出共享 UI 库 `src/LearnFast.UI/LearnFast.UI.csproj`**（`net11.0`，仅引用 `AwAUI`、`AwAUI.Svg`、`AwAUI.Arc.*`、`Contracts`、`Core`、`Agent`、`Infrastructure`，不含任何 `AwAUI.Desktop.App` 或 Win32 P/Invoke）。
   - `LearnFast.App` 瘦身为桌面薄壳（`Program.cs`、`WindowsPlatformFileDialogService`、`AwAUI.Desktop.App`、`learnfast.ico`），引用 `LearnFast.UI`。
   - `LearnFast.Infrastructure` 对 `bblanchon.PDFium.Win32` 与 `LibGit2Sharp` 按目标平台做条件引用（Android 构建不打包桌面 `.dll`/`.so`）。
2. **新增 `src/LearnFast.Android/LearnFast.Android.csproj`**（`TargetFramework=net11.0-android`，`SupportedOSPlatformVersion=26.0`，`RuntimeIdentifiers=android-arm64;android-x64`，引用 `AwAUI.Android.App` 与 `LearnFast.UI`）：
   - `MainActivity : AwAUIActivity` 挂载共享 `MainPage`，监听 `OnConfigurationChanged` / `WindowInsetsCompat`（含 `Type.Ime()` 与 `Type.DisplayCutout()`）实时调用 `MainPage.UpdateViewport(...)`。
   - 注入 Android 原生适配器：`AndroidKeystoreMasterKeyProvider`、`AndroidPdfDocumentReader`、`AndroidStorageFileDialogService`（含相机拍照导入）、`AndroidAudioCaptureProbe`、`FileSnapshotCourseHistoryService`、`InProcessIngestJobRunner`。
   - 数据目录指向 `Context.FilesDir`（私有沙箱），导出的 `.lfpack` / `.html` / `.ics` / `.csv` 经 SAF 写入用户自选目录。
3. **Android 端专项验收（M4 / G4-Mobile）**：
   - 真机或模拟器覆盖手机竖屏/横屏、平板竖屏/横屏、分屏多窗口、暗色/暖纸主题与中日韩英四语言字形。
   - APK/AAB 签名构建，校验包体积与离线打开内置示例课走完「学 → 刷 → 考」。
