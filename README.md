<div align="center">

<img src="assets/brand/learnfast-icon-256.png" alt="学得快" width="112" />

# 学得快 · LearnFast

<p>把讲义、课件、白板照片和讲课录音整理成本地课程包，打开就能直接学。</p>

<p>
  <a href="https://github.com/devhxj/LearnFast/actions/workflows/linux.yml"><img src="https://github.com/devhxj/LearnFast/actions/workflows/linux.yml/badge.svg" alt="CI" /></a>
  <img src="https://img.shields.io/badge/.NET-11.0%20NativeAOT-4A6B82?style=flat" alt=".NET 11 NativeAOT" />
  <img src="https://img.shields.io/badge/Platform-Linux%20x64-5B7A3B?style=flat" alt="Linux x64" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-AGPL--3.0--only-C68B2C?style=flat" alt="AGPL-3.0-only" /></a>
</p>

<p><b>简体中文</b> · <a href="README.en.md">English</a></p>

<p>
  <a href="https://v2.jinrishici.com/one.svg?font-size=16&spacing=2&color=Chocolate"><img src="https://v2.jinrishici.com/one.svg?font-size=16&spacing=2&color=Chocolate" alt="今日诗词" /></a>
</p>

</div>

---

学得快起于一本书。当初想认真学一遍李博杰开源的《[深入理解 AI Agent：设计原理与工程实践](https://github.com/bojieli/ai-agent-book)》（Apache-2.0），却发现手头存着的资料往往不太好直接学。PDF 不会停下来问你懂了没有，讲课录音也很难一下子找到重点，整章翻完，还是说不清自己到底卡在哪里。

于是就动手写了这个本地优先的桌面应用。你可以把讲义、幻灯片、白板照片、PDF 或讲课录音放进来，先核对一遍程序识别得对不对，再让它整理成一份存在自己电脑里的课程包。打开课程包，里面有配着水彩插画、一步步推进的互动课程，有在本地直接判分的练习题，也有按 FSRS-6 节奏安排的记忆卡片和模拟试卷。每一段讲解、每一道题都标明了出处，点开就能回到原资料对应的那一页或那一秒。你的课程、学习进度和加密保存的密钥，都只留在本地。

设计之初定下了一条原则，**只要有一个普通文本模型，配合本机自带的识别、判分、调度和本地 SVG 绘图，所有功能就都必须能正常使用**。视觉理解、图像生成和在线语音都是可选项，由你按需逐项开启。不开它们，画面会朴素些，或者少一点自动化，但不会有任何功能因此失效。

> [!NOTE]
> **v0.1.0 首发平台为 Linux x64。** 可以用内置示例课离线试用。自己生成课程时请配置文本模型，本地语音与向量检索的权重需另行安装。见[快速开始](#快速开始)和[验证范围](docs/verification/linux-0.1.0.md)。

下文功能以 `main` 为准。**已下载 v0.1.0 的用户**若遇到窗口闪烁或滚动停住，可按[源码运行步骤](#从源码运行)使用包含修复的开发版。12 月 27 日的签名包保持原样。详见[后续改动与验证](docs/verification/linux-development-2026-12-28.md)。

## 界面预览

采用**「画中浮墨 · 无框诗卷」**中国现代水印木刻风格，内置「宣纸晴岚（晴空桦林·湖心晨思）」与「松墨月岚（雪夜钟楼·疏枝暖灯）」两幅由 `AwA.Arc` 合成器动效实时驱动的全屏活画卷，控件化为轻透宣纸薄纱与水墨细线自然融于画中（以下图片均为 `AwAUI.Headless` 实机渲染图）：

| 宣纸晴岚 · 今日学习台（暖纸） | 松墨月岚 · 今日学习台（深色） |
| :---: | :---: |
| ![宣纸晴岚今日学习台](docs/assets/screenshots/today-warm.png) | ![松墨月岚今日学习台](docs/assets/screenshots/today-pine.png) |
| **沉浸学习页 · 无框水彩题图与小猫头鹰书童** | **FSRS-6 复习诗笺 · 雪夜钟楼暖灯** |
| ![水彩学习页](docs/assets/screenshots/study-warm.png) | ![雪夜复习诗笺](docs/assets/screenshots/review-pine.png) |

<details>
<summary>展开查看平板横屏与手机竖屏自适应实机渲染</summary>

| 平板横屏（1024×768 · 薄纱侧轨） | 手机竖屏（390×844 · 胶囊底栏） |
| :---: | :---: |
| <img src="docs/assets/screenshots/tablet-study-warm.png" alt="平板学习页" width="520" /> | <img src="docs/assets/screenshots/phone-today-warm.png" alt="手机今日页" width="210" /> |

</details>

## 它能做什么

### 把零散资料整理成一门课

- **先核对原文，再开始生成**。支持导入 PDF（文本层与扫描页）、PPTX、DOCX、图片、字幕和纯文本，文档解析在独立的子进程里完成。正式生成前，会先展示识别结果供你核对，页图上标出文字框和置信度偏低的区域，你可以给公式补填 LaTeX、给插图加说明，也能调整页序、排除不需要的页面或重扫单页。只有确认过的页面才会用来生成课程。
- **检查分栏和手写内容**。快速识别遇到并排正文时会自动整理阅读顺序。需要提取表格、公式区和插图时可选文档模式。手写白板建议对照原图逐行检查。
- **下次接着校对**。新课的资料读完后会自动保存。下次在课程库点「继续检查资料」，就能回到上次选中的页，之前的修改、排序和确认状态也会保留。放弃草稿需再次确认，导入时选的原文件会保留。
- **分阶段生成，随时暂停续跑**。整个生成流程由 Microsoft Agent Framework 的 Harness 和 Workflows 编排，依次完成规划、大纲确认、分别编写课程与习题、独立复核答案、组装和定稿。每一步都会按内容哈希保存缓存，中途停下可以从断点继续，运行期间也能随时查看进度和费用预算。
- **每门课自带独立检索库**。课程目录下维护一份 `index.sqlite`，同时支持全文关键词检索（FTS5）与向量检索（`sqlite-vec`），可选用本地 BGE 对合并结果重排。

### 学课、练习、复习与模考

- **水彩风互动课程**。阅读时可以在分步引导、自由浏览和纯阅读三种模式之间切换。正文由八种内容模块组成（标题、正文、公式、示意图、函数图像、提示框、先猜一猜以及水彩动画），右侧随时对照原文出处。
- **十一种题型与本地判分**。一期覆盖单选、多选、判断、短答、数值和数学表达式六种题型，二期增加了排序、匹配、图示标注、曲线预测和开放题，还内置了按模板出题的练习，每次按固定种子生成新题目，不需要调用模型就能反复刷题。开放题可对照参考答案自评或交给文本模型逐项评分。模考会保留自评草稿和每题的评分依据。其余题目在本地即时判分，并给出分级提示和常见错误分析。
- **模拟考与历史试卷**。每场考试独立保存，重新打开课程能继续答题或评分。交卷后可以逐题对照作答、参考答案、解析与出处，再按失分主题练习。
- **长期记忆与每日安排**。记忆卡片采用 FSRS-6 算法调度，并支持根据你的历史复习记录拟合个人参数；错题本会按第 1、3、7、16、35 天的间隔重新提醒，如果再次答错，就重新从第一天开始巩固。配合按模板组卷的模拟考、分主题成绩报告、跨课程的今日学习计划、全局搜索，以及学习时长、连续天数和掌握度热力图，帮你把每天要学什么、复习什么都安排妥当。

### 导师问答、修改课程与语音

- **随时向导师提问**。看课时遇到不太理解的地方，可以直接在页边发起临时提问，也可以切到完整的导师对话（支持带资料检索或纯对话两种模式），回答同样附带原文引用。学习记忆分三层保存，凡是要写入课程或记忆的改动，都需要你逐条同意。
- **稳妥地修改课程**。想调整已有课程时，程序会先列出修改计划，经你逐项确认后再保存；改得不满意可以通过三方合并撤销，也能随时翻看课程的历史版本。
- **本地口述和转写**。安装语音模型后，按住 `F9` 说话，松开结束。自动检测语言默认优先保证准确度，使用 Zipformer 实时预览和已安装的 SenseVoice 确认文字。想更快落字可选「速度优先」。录音和录像也可以离线转成带时间标记的资料。
- **连续朗读**。本地朗读会在播放当前段时准备下一段，并缓存已生成的音频。视觉理解、图像生成和在线语音均需单独授权。

### 学习平台、导出与多语言

- **从学习平台获取资料**。Linux 通过系统浏览器打开 Moodle 或 Canvas 站点，你登录下载后，选择要导入的文件。应用不读取浏览器会话。学习日程可以导出为 `.ics` 日历文件。
- **导出与课程包分享**。课程笔记、可打印试卷、CSV 表格和 Anki 牌组都可以直接导出，也能把整门课打包成 `.lfpack` 分享给别人；导入的外部课程包一律按非信任资料隔离处理。
- **四种界面语言**。内置简体中文、日本語、한국어 和 English，既可以跟随系统语言，也能手动切换。简体中文界面显示「学得快」，其他语言显示 LearnFast。

## 快速开始

从 [GitHub Release](https://github.com/devhxj/LearnFast/releases/tag/v0.1.0) 下载 Linux x64 压缩包、校验文件和签名。正式包基于 Ubuntu 24.04 构建，无需安装 .NET。先按[签名验证步骤](docs/verification/linux-0.1.0.md#验证下载包)确认来源，再在下载目录执行以下命令。

```bash
sudo apt install zenity libsecret-1-0 gnome-keyring xdg-utils fonts-noto-cjk alsa-utils ffmpeg
mkdir -p LearnFast-0.1.0
sha256sum -c LearnFast-linux-x64.tar.gz.sha256
tar -xzf LearnFast-linux-x64.tar.gz -C LearnFast-0.1.0
cd LearnFast-0.1.0
sha256sum -c SHA256SUMS.txt
./LearnFast --smoke-test
LEARNFAST_FAKE_AI=1 ./LearnFast
```

日常使用运行 `./LearnFast`。Zenity 提供文件选择，密钥持久化需要已解锁的 Secret Service。可选的 `alsa-utils` 用于录放音，FFmpeg 用于压缩音视频转写。默认配置在 `~/.config/LearnFast`，课程数据在 `~/.local/share/LearnFast`，可通过 XDG 环境变量调整。

### 从源码运行

构建需要 **.NET SDK 11.0.101**，发布 NativeAOT 还需 `clang` 和 `zlib1g-dev`。

```bash
git clone https://github.com/devhxj/LearnFast.git
cd LearnFast
dotnet restore LearnFast.slnx
dotnet build LearnFast.slnx --no-restore
dotnet test --solution LearnFast.slnx --no-build
dotnet run --project src/LearnFast.App
```

- **首次启动**会进入引导向导，带你选好数据目录、配置文本模型与口述设置，并载入一门内置的示例课程。
- **没有 API Key 也能先试**，设置环境变量 `LEARNFAST_FAKE_AI=1` 后，整个应用会切换到内置的模拟模型，不联网也能完整体验一遍流程。
- **常用启动参数**包括 `--software`（强制开启软件渲染）、`--smoke-test`（无窗口自检，通过时返回退出码 `0`）和 `--ingest-worker`（供文档解析子进程内部调用）。
- **桌面诊断**可用 `--trace-frames` 记录页面切换，或用 `--trace-timings` 查看每帧构建、布局、绘制与光栅化用时。软件模式默认减少背景动效，可在外观设置中调整。安装本地语音模型后可运行 `./LearnFast --speech-test` 自检。

### NativeAOT 发布与自检

```bash
dotnet publish src/LearnFast.SpeechWorker -c Release -r linux-x64 -o artifacts/linux-x64/speech -warnaserror
dotnet publish src/LearnFast.App -c Release -r linux-x64 -o artifacts/linux-x64 -warnaserror
dotnet run --file scripts/generate_notices.cs -- artifacts/notices-linux.txt linux-x64
dotnet run --file scripts/package_release.cs -- artifacts/linux-x64 artifacts/dist-linux-x64 artifacts/notices-linux.txt
dotnet run --file scripts/verify_publish.cs -- artifacts/dist-linux-x64 --dist
artifacts/dist-linux-x64/speech/LearnFast.SpeechWorker --smoke-test
artifacts/dist-linux-x64/LearnFast --smoke-test
```

## 当前状态

2026-12-28，Ubuntu 上的 9 个工程构建零警告、零错误，861 项测试全部通过（234 项单元测试、627 项集成测试）。Linux NativeAOT 包含独立语音进程，主程序离线自检覆盖 7 项。参阅[开发版验收记录](docs/verification/linux-development-2026-12-28.md)、[正式版签名与验证](docs/verification/linux-0.1.0.md)和 [G1–G7](docs/architecture/06-verification-roadmap-and-acceptance-gates.md#验收闸门)。

已在隔离的 Wayland、XWayland 和 X11 环境中检查快捷键、滚动和正常关窗。本地权重实测包括检索、朗读、普通话和英语各 50 句真人录音回放。另测了 2 页多栏英文扫描件和 8 张手写白板。课堂讲义、实体麦克风和相机、朗读听感、学校账户、付费接口和 200 页付费生成仍待验证。下表保留各阶段当时的验证记录。

### 里程碑与验证报告

| 阶段 | 内容 | 状态 | 验证报告 |
|---|---|---|---|
| M0 | 技术验证 V1–V15 | 分批验证，Linux 补测见上文 | [M0](docs/verification/m0-report.md) |
| 一期 M1.1–M1.7 | 导入、读取检查、课程生成、学习、练习、复习、模拟考、今日、搜索、语音输入、设置 | 完成 | [M1.1/M1.2](docs/verification/m1-1-m1-2-report.md) · [M1.3](docs/verification/m1-3-report.md) · [M1.4](docs/verification/m1-4-report.md) · [M1.5](docs/verification/m1-5-report.md) · [M1.6](docs/verification/m1-6-report.md) · [M1.7](docs/verification/m1-7-report.md) |
| 二期 M2.1 | 导师对话、页边提问、轻量学习记忆 | 完成 | [M2.1](docs/verification/m2-1-report.md) |
| 二期 M2.2 | 增量修改课程、三方合并撤销、版本历史、多行输入框、全局快捷键 | 完成 | [M2.2](docs/verification/m2-2-report.md) |
| 二期 M2.3–M2.4 | 错题本、学习统计、五种新题型与练习模板、本地朗读、录音离线转写、增强模型、`.lfpack` 分享 | 完成 | [M2.3/M2.4](docs/verification/m2-3-m2-4-report.md) |
| 界面语言 | 简体中文、日本語、한국어、English，界面文案已全部收入多语言表 | 完成 | [多语言](docs/verification/i18n-cjk-en-report.md) · [文案整理](docs/verification/m3-1-m3-2-report.md) |
| 三期 M3.1–M3.2 | Linux 通过浏览器下载并手动导入 Moodle 与 Canvas 资料、学习日历、笔记与试卷导出、CSV 与 Anki 导出、FSRS 参数拟合 | 完成（真实账号联调待做） | [M3.1/M3.2](docs/verification/m3-1-m3-2-report.md) |
| Android 适配与响应式布局 | 手机、平板、桌面三形态自适应、返回栈、滑动复习、切后台自动保存、快照式课程历史 | 代码完成（未装 Android 工作负载，未编译 APK） | [Android](docs/verification/android-responsive-report.md) |
| CI 与发布打包 | GitHub Actions CI、AVX2 / 无 AVX2 双分发包、许可清单与原文内嵌、诊断本地化、原生文件对话框 | 完成 | [自动化验证](docs/verification/automated-completion-report.md) · [离线加固](docs/verification/offline-hardening-report.md) |
| 全面代码评审与优化 | 统一外网地址校验、路径沙箱加固、并发与原子写入修复、关键路径性能优化 | 完成 | [代码评审](docs/verification/code-review-and-optimization-report.md) |
| 桌面界面与动效 | 双主题插画、动态背景、水彩课程与长资料列表 | 已核对关键帧，并在 Intel GPU 与软件模式下实测窗口滚动 | [界面设计](docs/verification/ui-alignment-redesign-report.md) · [Linux 复测](docs/verification/linux-development-2026-12-28.md) |
| 本地模型 | 六类模型下载到 `models/` 并逐个核验；嵌入、重排与 Silero VAD 已接入应用并实测通过 | 检索、VAD 与独立语音进程已接入 | [本地模型](docs/verification/local-models-report.md) |

## 本地模型

开发版可在设置中按需下载，或选择已下载的本地模型目录导入。安装程序会核验固定版本与文件摘要。下面也保留手动部署的目录结构。

> [!NOTE]
> **本地嵌入（BGE Small INT8）、本地重排（BGE Reranker Base INT8）与 Silero VAD 已接入应用与设置页。** 为守住 G7 纯词法基线，向量嵌入与重排默认关闭；当本地 `models/` 目录就绪时，可在设置页一键切换为本地混合检索与重排（实时生效）。Linux 包中的 `speech/` 提供 `sherpa-onnx` 运行库和独立解码进程，支持 Zipformer、SenseVoice 与 Kokoro。

向量嵌入、结果重排、语音识别、静音检测和本地朗读，可由本地 ONNX 模型完成。将下列模型目录放在数据目录的 `models/` 下。这些权重文件不会提交到 Git 仓库，开发时放在根目录的 `models/` 下（已在 `.gitignore` 中忽略），合计约 936 MB。各模型的来源仓库、锁定版本、SHA-256 校验值和单独测试记录，都整理在[本地模型验证报告](docs/verification/local-models-report.md)里。

<details>
<summary>展开查看 6 类本地模型目录与上游许可</summary>

| 目录 | 用途 | 上游许可 |
|---|---|---|
| `bge-small-zh-v1.5-int8/` | 本地向量嵌入 | 上游 BAAI 声明 MIT |
| `bge-reranker-base-int8/` | 本地重排 | 上游 BAAI 声明 MIT |
| `sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/` | 口述听写（流式识别） | Apache-2.0 |
| `sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/` | 整段转写（非流式识别） | FunASR 模型开源协议 v1.1（允许商用，要求署名） |
| `silero-vad/` | 静音检测 | MIT |
| `sherpa-onnx-kokoro-int8-multi-lang-v1_1/` | 本地朗读 | 模型与音色 Apache-2.0；另含 GPL-3.0 的 `espeak-ng-data/` |

</details>

## 工程结构与技术栈

```text
LearnFast.slnx
src/
  LearnFast.Contracts/        跨层共享的请求、返回结果、事件消息与领域常量
  LearnFast.Core/             核心接口与纯业务逻辑（判分、FSRS-6、掌握度、今日计划、课程校验、文本切片）
  LearnFast.Infrastructure/   文件、SQLite、Git、模型客户端、文档解析、OCR、检索与课程生成编排
  LearnFast.Agent/            MAF Harness 工厂、工具注册表、各角色运行器与工作流
  LearnFast.UI/               共享界面层（服务装配、多语言文案、界面状态与平台适配，桌面与 Android 共用）
  LearnFast.App/              桌面入口、文件选择与 NativeAOT 发布
  LearnFast.SpeechWorker/     语音识别和合成的独立 NativeAOT 进程
tests/
  LearnFast.Tests/            领域与契约单元测试
  LearnFast.IntegrationTests/ 文件、SQLite、Git、检查点、模拟模型端到端测试与 AwAUI.Headless 界面测试
scripts/                      单文件 C# 工具（许可清单、发布校验、发布打包）
assets/brand/                 应用图标（1024 与 256 像素 PNG、多尺寸 ICO）
models/                       本地 ONNX 模型（不入库）
docs/                         架构文档、验证报告、研讨记录、参考项目分析
```

工程之间的依赖严格保持单向，依次为 `Contracts ← Core ← Agent / Infrastructure ← UI ← App`。`Contracts` 不依赖其他任何工程；`Core` 只依赖 `Contracts`，不引入界面框架和代理框架；`Agent` 在此基础上接入三个 Microsoft Agent Framework 包；`Infrastructure` 通过 `Core` 定义的接口与代理协作；`UI` 汇集前面四个工程，最终由 `App` 统一引用并作为桌面入口启动。

| 组件 | 版本 | 用途 | 许可 |
|---|---|---|---|
| .NET SDK | 11.0.101 | 运行时与 NativeAOT | 工具链 |
| AwAUI | 0.3.29 | 自绘界面、离屏后端、SVG | MIT |
| AwA.Arc | 0.3.11 | Markdown、Mermaid、公式 | MIT |
| RaTeX | 1.0.0 | 公式排版原生库 | MIT |
| Microsoft Agent Framework | 1.29.0 | Harness、Workflows、检查点 | MIT |
| Sdcb.SimdPaddleOCR | 3.0.0 | 本地 OCR | Apache-2.0 |
| bblanchon.PDFium.Linux | 162.0.8230 | PDF 渲染与文本层 | MIT / BSD-3-Clause |
| Microsoft.Data.Sqlite / sqlite-vec | 11.0.1 / 0.1.7-alpha.2.1 | 索引与向量存储 | MIT / Apache-2.0 |
| Microsoft.ML.OnnxRuntime / Tokenizers | 1.32.0 / 3.0.0 | 本地嵌入与重排 | MIT |
| LibGit2Sharp | 0.32.0 | 课程包版本历史 | MIT |

完整的依赖清单与许可注意事项见 [05 · 第三方许可](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可)。

## 文档

**架构设计**

- [架构文档导航](docs/architecture/README.md)（阅读顺序、事实基线与参考边界）
- [01 产品目标与七项不变量](docs/architecture/01-product-design-and-principles.md)
- [02 功能规格](docs/architecture/02-feature-specification.md)
- [03 使用流程与界面](docs/architecture/03-ux-and-watercolor-course.md)
- [04 模块边界与运行机制](docs/architecture/04-module-architecture-and-boundaries.md)
- [05 数据与工程约定](docs/architecture/05-data-contracts-and-engineering-standards.md)
- [06 验证、路线图与验收闸门](docs/architecture/06-verification-roadmap-and-acceptance-gates.md)

**过程记录与仓库约定**

- [验证报告目录](docs/verification/)（M0 与各里程碑的实际运行记录）
- [产品规划研讨记录](docs/workshop/2026-12-25-product-planning-workshop.md)（方案是怎样一步步讨论出来的）
- [aula 分析](docs/research/2026-12-25-aula-analysis.md)（同类产品的设计、数据模型与工程做法）
- [AGENTS.md](AGENTS.md)（面向编码代理的仓库约定）

## 灵感来源与边界

- **[aula](https://github.com/luumlabs/aula)** 启发了产品的整体形态、多角色分工生成课程的思路、水彩动画的数据化设计和错题重现间隔（调研笔记见 [aula 分析](docs/research/2026-12-25-aula-analysis.md)）。项目里不包含它的任何代码、提示词、素材、名称或图标。
- **[novelist](https://github.com/devhxj/novelist)** 是同作者的另一个开源项目，学得快的工程分层、MAF Harness 用法、多协议模型客户端、向量检索、事件总线和发布验证流程都沿用了它的实践，只去掉了小说写作相关的业务逻辑。
- **[AwA.Code](https://github.com/AwAUI/AwA.Code)** 参考了它把 Git 和 Markdown 放进无界面核心层的思路，没有复用代码。

## 许可协议

源代码以 [GNU Affero General Public License v3.0](LICENSE)（`AGPL-3.0-only`）发布。你可以自由使用、修改和分发；分发副本时须按同一协议提供完整源代码，修改后用于对外提供网络服务时，也需要向使用者公开修改后的源代码。

如果打算集成到闭源产品中，或者上述开源条款不适合你的场景，可以另行获取商业授权，欢迎通过 GitHub [@devhxj](https://github.com/devhxj) 联系作者。

另外，依据 AGPL 第 7 条附有两条附加条款，修改版必须改用不同的名称与图标，并清楚标明自己是修改版，完整声明见 [NOTICE.md](NOTICE.md)。第三方依赖的许可说明整理在 [05 · 第三方许可](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可)。
