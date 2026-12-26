# 灵动水彩绘本 × AwA.Arc 动效与高对齐界面验证报告

[文档导航](../architecture/README.md) · [暖纸/松墨主题规范](../architecture/03-learning-and-content-design.md) · [Android 与响应式架构](../architecture/07-android-and-responsive-adaptation.md) · [验收闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md)

> 记录原则：仅记录已实际执行的 `AwAUI.Headless` 实机渲染核查、隔帧像素变化验证、自动化测试与 NativeAOT 发布实测；真实桌面 GPU 窗口手测与 Android 真机 APK 验证仍保持待人工/环境就绪状态。

## 1. 设计演进与问题解决

历经三轮迭代（初版对齐审计 → 经典套色版画课本风 → **灵动流动水彩画卷 × `AwA.Arc` 弹簧动效 × 半透明层次融合**），彻底消除「平底硬框、呆板严肃、静止无动效」问题，同时完整守住极端强迫症级 8px 网格对齐与儿童友好少字多图原则：

1. **全屏底层淡淡流动水彩画卷与半透明层次融合**：
   - 新增 [WatercolorAtmosphereBackdrop.cs](../../src/LearnFast.UI/UI/Illustrations/WatercolorAtmosphereBackdrop.cs)：在工作区之下（`pointer-events: none; z-index: 0`）铺展四层低透明水彩矢量画——左上暖杏朝霞/松墨月晕光斑、右上淡彩云朵与远空飞燕/星芒、左侧清雅水彩竹枝剪影、底部青绿/松墨叠翠远山（右侧自然淡出透明，保障右下角采样像素满足明暗断言）。
   - 升级 [ThemeTokens.cs](../../src/LearnFast.UI/UI/Styles/ThemeTokens.cs)：引入 `CanvasGradient`、`CardGlass`、`ChromeGlass`、`HeroGradient`、`FlashcardGradient`、`BorderSoft`、`DividerSoft`、`ShadowCard`、`ShadowHero`、`ShadowChrome`、`ShadowButtonPrimary/Success`，以半透明温润宣纸毛玻璃（`backdrop-filter: blur(...)`）与柔光投影替代僵硬纯白块与 1.5px 铁框，使底层水彩山岚在顶栏、卡片与页面留白间自然呼应融合；全部语义文字对比度仍锁定 WCAG ≥ `4.5:1`。
   - 重绘无硬框有机水彩插画 [WatercolorIllustrations.cs](../../src/LearnFast.UI/UI/Illustrations/WatercolorIllustrations.cs)：彻底去除 `MorningSunBookArt`、`OwlMascot`、`CourseCoverArt`、`UnitCircleArt` 外围黑色矩形框，改用径向水彩晕染光晕、柔边滴珠图标徽章与柔光朱红圆章，让插画自然融入画纸。
2. **接入 `AwA.Arc` 真实物理弹簧与合成器动效体系**：
   - 新增 [ArcMotionKit.cs](../../src/LearnFast.UI/UI/Styles/ArcMotionKit.cs)：
     - **`ArcMotionPolicy`**：将设置项 `"system" / "full" / "reduced" / "off"` 统一解析为 `ArcMotionLevel`，全仓单一事实源控制动效强度与可访问性关闭。
     - **`LearnFastStyleSheet`**：经 `AppStyleSheets.RegisterOrUpdate` 注册全局样式表，直接嵌入 `ArcMotionPresets.Get(ArcSpring.Snappy/Gentle/Morph).ToCssLinear(12)` 物理弹簧曲线，为全站按钮（`.lf-btn`）、卡片（`.lf-interactive-card`）、任务行（`.lf-interactive-row`）、导航胶囊（`.lf-nav-pill`）、分段项（`.lf-seg-item`）、闪卡（`.lf-flashcard`）与 4 列复习评分卡（`.lf-rating-tile`）提供弹簧悬停浮起与按压回弹反馈，并在 `.lf-motion-off` 下彻底静默。
     - **`ArcLivingFloat`**：结合 `ArcAmbientMotion.Attach(..., ArcAmbientEffect.Breathe, ArcAmbientEntrance.Fade)` 与 `ArcCoalescedClock.Subscribe` 直接写入合成器 `VisualProps`（零布局重排），驱动水彩朝霞呼吸、淡彩云影与远山缓漂、竹叶微摇，以及猫头鹰小导师、朝阳展卷、课程封面与单位圆插画的轻盈浮动。
     - **`ArcSpringStage`**：基于 `MotionValue` + `ArcSpring.Morph/Gentle/Snappy` + `UIRoot.Clock`，在切页、学习页切步与复习翻卡时平滑执行弹簧上浮缩放与淡入过渡（首绘立即可见，无白屏闪烁）。
3. **极端强迫症级整齐对齐与跨端一致**：
   - [UiDesignTokens.cs](../../src/LearnFast.UI/UI/Styles/UiDesignTokens.cs)、[ResponsiveLayoutStyle.cs](../../src/LearnFast.UI/UI/Styles/ResponsiveLayoutStyle.cs)、[UiPrimitives.cs](../../src/LearnFast.UI/UI/Components/UiPrimitives.cs) 保持 8px 网格、1120px/760px 居中栏宽（顶栏内层与主体左右像素级齐平）、桌面 `36px/30px` 与触控 `48px/44px` 等高按钮、单层 `SectionListCard`、无毛刺 `AccentCallout`、4 列水彩角晕等宽 KPI 格、友善数学公式排版（`FormatMathDisplay`）及四语言状态本地化（`LocalizeStatus`）。
   - 四套语言字典（`zh-Hans`/`ja`/`ko`/`en`）保持 100% 键对等与 UI 源码 0 硬编码中文。

## 2. 验收实测结果（2026-12-26）

| 闸门 | 命令 | 实测结果 | 状态 |
|---|---|---|---|
| **G1 构建** | `dotnet build LearnFast.slnx --no-restore` | 全 8 工程 **0 警告、0 错误** | PASS |
| **G2 + G4 全量测试** | `dotnet test --solution LearnFast.slnx --no-build` | **253 / 253 通过**（`LearnFast.Tests`: 127、`LearnFast.IntegrationTests`: 126，含 [UiAlignmentAndDesignSystemTests.cs](../../tests/LearnFast.IntegrationTests/UiAlignmentAndDesignSystemTests.cs) 14 项对比度/SVG 解析/弹簧样式表/`ArcAmbientMotion` 实时挂载与切页帧推进回归） | PASS |
| **实机渲染与实时动效目视核验** | `AwAUI.Headless` + `DefaultTextEngine`（10 张灵动水彩实机渲染图，覆盖桌面 1280×800 双主题、平板 1024×768、手机 390×844 + 隔帧 650ms 实时像素差分） | 全屏逐像素核验：淡彩山水背景、毛玻璃卡片融合、无黑框水彩插画、胶囊顶栏与三端对齐全部通过；隔帧观测 `9,213 / 256,000` 采样点（约 3.6 万+全分辨率像素）真实动态位移/呼吸变化，`ArcAmbientActive=1` | PASS |
| **Release NativeAOT** | `dotnet publish -c Release -r win-x64 -o artifacts/win-x64-aot` + `verify_publish.cs` + `--smoke-test` | `LearnFast.exe`（`65.63 MB`），**0 `IL/NU/CS/MAAI` 告警**，`--smoke-test` **5 / 5 PASS** | PASS |

## 3. 未完成项与后续人工体验

- 真实 Windows GPU 窗口交互手测（观察高刷屏幕下悬停弹簧曲线、毛玻璃实时合成与 60fps 漂云呼吸观感）。
- Android 真机 APK 构建与触控实测（本机未安装 Android 工作负载，待环境就绪后验证）。
