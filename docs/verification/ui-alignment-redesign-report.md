# 「画中浮墨 · 无框诗卷」水印木刻艺术界面与 AwA.Arc 动效验证报告

[文档导航](../architecture/README.md) · [暖纸/松墨主题规范](../architecture/03-learning-and-content-design.md) · [Android 与响应式架构](../architecture/07-android-and-responsive-adaptation.md) · [验收闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md)

> 记录原则：仅记录已实际执行的 `AwAUI.Headless` 实机渲染核查、隔帧像素变化验证、自动化测试与 NativeAOT 发布实测；真实桌面 GPU 窗口手测与 Android 真机 APK 验证仍保持待人工/环境就绪状态。

## 1. 艺术升级与去框化架构

在严守极端强迫症级 8px 网格对齐、儿童友好少字多图与全语义 WCAG ≥ 4.5:1 对比度的基础上，汲取中国现代水印木刻版画的构图诗意与大留白意境，彻底打破常规多盒子仪表盘局限，使界面本身成为可沉浸欣赏的动态艺术长卷：

1. **双主题博物馆级水印木刻全屏活画卷（[WatercolorAtmosphereBackdrop.cs](../../src/LearnFast.UI/UI/Illustrations/WatercolorAtmosphereBackdrop.cs)）**：
   - **宣纸晴岚（`warm_paper` · 晴空桦林·湖心晨思）**：顶部清透天青水彩天幕 + 柔和点染白日晕 + 柔曲阴刻林梢；中上空雕塑感流云与 13 只翩跹掠空的自由鸟群；极左/极右渐细修长白桦树群与柳叶形秋金点叶构框；中部大片温润月白留白承托思考；底部淡烟水纹、黛墨湖心孤岛、婀娜水草荷莲与 24 枚轻盈升腾的白色蒲公英光絮（右侧自然淡出，守护 `(1000, 650)` 明暗测试契约）。
   - **松墨月岚（`pine_ink` · 雪夜钟楼·疏枝暖灯）**：深靛水墨横扫夜云与月华 + 左侧苍劲多叉覆雪古枝水墨剪影 + 右侧优雅穹顶学府钟楼与温暖呼吸的鹅黄钟面/书房连排暖窗/雪地门灯 + 漫天细雪星芒。
2. **彻底去框化与宣纸薄纱层次融合（[ThemeTokens.cs](../../src/LearnFast.UI/UI/Styles/ThemeTokens.cs)、[UiPrimitives.cs](../../src/LearnFast.UI/UI/Components/UiPrimitives.cs)）**：
   - **无框天幕顶栏**：取消顶栏实心底板与底边硬线，改用 `ChromeSkyFade` 顶缘渐隐薄雾，让天青画卷与深靛夜幕直接贯通窗口最上缘。
   - **解放常规区块局限**：
     - [TodayAndSearchView.cs](../../src/LearnFast.UI/UI/Pages/TodayAndSearchView.cs) 欢迎区彻底去框，直接舒展于飞鸟流云的大片天空留白中；
     - `UiPrimitives.MetricGrid` 告别 4 个独立白盒子，演进为两侧渐隐透明的通栏水墨细线指标带；
     - 首页右下 4 项快捷入口收敛为课程薄纱内十字细线索引格，课程页移除外层套盒；
     - [StudyView.cs](../../src/LearnFast.UI/UI/Pages/StudyView.cs) 顶栏与底部步进栏全面去框浮空，仅保留轻透温润的宣纸阅读单页（`ReadingPaper`）与无硬框单位圆题图；
     - [ReviewView.cs](../../src/LearnFast.UI/UI/Pages/ReviewView.cs) 闪卡化为悬于晴空/雪夜之中的雅致诗笺，下方四枚轻透水彩评分印自然透出底色。
3. **全链路 `AwA.Arc` 物理弹簧与合成器动效（[ArcMotionKit.cs](../../src/LearnFast.UI/UI/Styles/ArcMotionKit.cs)）**：
   - `ArcLivingFloat` 结合 `ArcAmbientMotion.Attach(..., ArcAmbientEffect.Breathe)` 与 `ArcCoalescedClock.Subscribe` 驱动六类合成器动效（`AmbientBreathe`、`BirdGlide`、`TreeSway`、`CloudDrift`、`SporeRise`、`GentleBob`），零布局重排；
   - `ArcSpringStage` 驱动切页、切步、翻卡真实物理弹簧过渡；
   - `LearnFastStyleSheet` 内嵌 `ArcMotionPresets.Get(ArcSpring.Snappy/Gentle/Morph).ToCssLinear(12)` 弹簧悬停与按压曲线；
   - `ArcMotionPolicy` 统一响应 `system / full / reduced / off` 动效档位。

## 2. 验收实测结果（2026-12-26）

| 闸门 | 命令 | 实测结果 | 状态 |
|---|---|---|---|
| **G1 构建** | `dotnet build LearnFast.slnx --no-restore` | 全 8 工程 **0 警告、0 错误** | PASS |
| **G2 + G4 全量测试** | `dotnet test --solution LearnFast.slnx --no-build` | **253 / 253 通过**（`LearnFast.Tests`: 127、`LearnFast.IntegrationTests`: 126，含 [UiAlignmentAndDesignSystemTests.cs](../../tests/LearnFast.IntegrationTests/UiAlignmentAndDesignSystemTests.cs) 14 项对比度/SVG 解析/弹簧样式表/`ArcAmbientMotion` 实时挂载与切页帧推进回归） | PASS |
| **实机渲染与实时动效目视核验** | `AwAUI.Headless` + `DefaultTextEngine`（10 张「画中浮墨」实机高清渲染图，覆盖桌面 1280×800 双主题、平板 1024×768、手机 390×844 + 隔帧 650ms 实时像素差分） | 全屏逐张放大核验：无框天幕融合、白桦飞鸟湖岛与冬夜钟楼构图雅致、文字清晰不抢戏、三端对齐严密；隔帧测得 **`49,751 / 256,000`** 采样点（约 19.9 万全分辨率像素）真实连续动态变化，`ArcAmbientActive=1` | PASS |
| **Release NativeAOT** | `dotnet publish -c Release -r win-x64 -o artifacts/win-x64-aot` + `verify_publish.cs` + `--smoke-test` | `LearnFast.exe`（`65.65 MB`），**0 `IL/NU/CS/MAAI` 告警**，`--smoke-test` **5 / 5 PASS** | PASS |

## 3. 未完成项与后续人工体验

- 真实 Windows GPU 窗口交互手测（高刷屏幕下感受白桦摇曳、飞鸟缓翔、冬夜灯火呼吸与弹簧交互手感）。
- Android 真机 APK 构建与触控实测（本机未安装 Android 工作负载，待环境就绪后验证）。
