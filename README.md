<div align="center">

<img src="assets/brand/learnfast-icon-256.png" alt="学得快" width="112" />

# 学得快 · LearnFast

<p>把讲义、课件、白板照片和讲课录音整理成本地课程包，打开就能直接学。</p>

<p>
  <a href="https://github.com/devhxj/LearnFast/actions/workflows/ci.yml"><img src="https://github.com/devhxj/LearnFast/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <img src="https://img.shields.io/badge/.NET-11.0%20NativeAOT-4A6B82?style=flat" alt=".NET 11 NativeAOT" />
  <img src="https://img.shields.io/badge/Platform-Windows%20x64-5B7A3B?style=flat" alt="Windows x64" />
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
> **项目目前仍在早期阶段（2026-12-26）**。M0 技术验证以及一、二、三期的主要代码已经写完，全部工程编译通过，258 项自动化测试也在本机跑通（含本地 BGE 向量嵌入、BGE 重排与 Silero VAD 的真实 ONNX 权重端到端验收）。不过，真实桌面窗口的人工交互核对、接上真实的在线模型 API Key、接入 `sherpa-onnx` 语音识别/本地朗读引擎、连接真实的学习平台账号，以及编译 Android 安装包，这几项目前都还没有实测过。具体进展见[当前状态](#当前状态)。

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
- **分阶段生成，随时暂停续跑**。整个生成流程由 Microsoft Agent Framework 的 Harness 和 Workflows 编排，依次完成规划、大纲确认、分别编写课程与习题、独立复核答案、组装和定稿。每一步都会按内容哈希保存缓存，中途停下可以从断点继续，运行期间也能随时查看进度和费用预算。
- **每门课自带独立检索库**。课程目录下维护一份 `index.sqlite`，同时支持全文关键词检索（FTS5）与向量检索（`sqlite-vec`），合并排序后还预留了重排步骤。

### 学课、练习、复习与模考

- **水彩风互动课程**。阅读时可以在分步引导、自由浏览和纯阅读三种模式之间切换。正文由八种内容模块组成（标题、正文、公式、示意图、函数图像、提示框、先猜一猜以及水彩动画），右侧随时对照原文出处。
- **十一种题型与本地判分**。一期覆盖单选、多选、判断、短答、数值和数学表达式六种题型，二期增加了排序、匹配、图示标注、曲线预测和开放题，还内置了按模板出题的练习，每次按固定种子生成新题目，不需要调用模型就能反复刷题。除开放题按评分细则交由文本模型打分外，其余题目都在本地即时判分，并给出分级提示和常见错误分析。
- **长期记忆与每日安排**。记忆卡片采用 FSRS-6 算法调度，并支持根据你的历史复习记录拟合个人参数；错题本会按第 1、3、7、16、35 天的间隔重新提醒，如果再次答错，就重新从第一天开始巩固。配合按模板组卷的模拟考、分主题成绩报告、跨课程的今日学习计划、全局搜索，以及学习时长、连续天数和掌握度热力图，帮你把每天要学什么、复习什么都安排妥当。

### 导师问答、修改课程与语音

- **随时向导师提问**。看课时遇到不太理解的地方，可以直接在页边发起临时提问，也可以切到完整的导师对话（支持带资料检索或纯对话两种模式），回答同样附带原文引用。学习记忆分三层保存，凡是要写入课程或记忆的改动，都需要你逐条同意。
- **稳妥地修改课程**。想调整已有课程时，程序会先列出修改计划，经你逐项确认后再保存；改得不满意可以通过三方合并撤销，也能随时翻看课程的历史版本。
- **语音输入、朗读与可选增强**。输入框旁配有语音口述按钮，支持用课程里的专业词表纠正识别偏差；另外还准备了带缓存的本地朗读和录音离线转写（语音引擎尚未接入）。视觉理解、图像生成和在线语音都按项单独授权，没有开启时会自动回到纯文本与本地渲染方案。

### 学习平台、导出与多语言

- **只读同步学习平台**。支持接入 Moodle 和 Canvas，只负责拉取课程资料，会拦截提交作业、作答和发帖等所有写入请求。学习日程可以导出为 `.ics` 日历文件。
- **导出与课程包分享**。课程笔记、可打印试卷、CSV 表格和 Anki 牌组都可以直接导出，也能把整门课打包成 `.lfpack` 分享给别人；导入的外部课程包一律按非信任资料隔离处理。
- **四种界面语言**。内置简体中文、日本語、한국어 和 English，既可以跟随系统语言，也能手动切换。简体中文界面显示「学得快」，其他语言显示 LearnFast。

## 快速开始

本地构建需要 **.NET SDK 11.0.100**（已在 `global.json` 中锁定具体版本）和 **Windows x64** 环境。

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
- **默认存储路径**在 Windows 上分别为 `%APPDATA%\LearnFast`（配置文件）和 `%LOCALAPPDATA%\LearnFast`（课程与学习数据）。

### NativeAOT 发布与自检

```bash
dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot
dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log
artifacts/win-x64-aot/LearnFast.exe --smoke-test
```

## 当前状态

截至 **2026-12-26**，本机已经验证通过全部 8 个工程的零警告、零错误编译，以及 258 项自动化测试（单元测试 128 项，集成测试 130 项），其中包括关闭全部增强模型、仅用模拟文本模型的基线回归 G7，以及使用真实 `models/` 权重的本地 BGE 嵌入、BGE 重排与 Silero VAD 端到端集成测试。最近一次 Release `win-x64` NativeAOT 发布（`65.64 MB`）也通过了校验，没有出现 IL 裁剪或动态代码告警，`--smoke-test` 5/5 全部通过。

每次合入代码和发布前，都会对照 [06 的七道验收闸门](docs/architecture/06-verification-roadmap-and-acceptance-gates.md#验收闸门)逐项检查（G1–G7，涵盖构建、全量测试、业务与安全、界面、性能、文档和基线回归）。下面这几块目前**还没有在真实环境里测过**，先把边界交代清楚，方便你评估它现在是否适合自己使用。

- **桌面窗口与 Android 安装包**。目前的界面测试都跑在无窗口的 `AwAUI.Headless` 后端上，真实桌面窗口的打开效果、字体显示和交互细节还没有人工逐一核对；开发机上目前也没有安装 Android 工作负载，安装包尚未编译和上机测试。
- **在线模型与真实学习平台**。五种在线 API 协议目前只验证过请求编码、安全拦截和模拟响应，还没有用真实 API Key 跑过线上请求，也没有实测过用 200 页真实讲义生成一门课需要花多少时间和费用。Moodle 与 Canvas 的只读同步同样只用模拟数据测过，还没有连过真实学校账号。
- **语音引擎与真实硬件实测**。本地 BGE 向量嵌入、BGE 重排和 Silero VAD 已经接入组合根与设置页并通过真实权重端到端测试（缺省关闭以守 G7 基线），但语音识别库 `sherpa-onnx` 尚未随核心包一起分发，本地朗读（Kokoro）和录音转写（Zipformer / SenseVoice）也还没有接上真实解码引擎。真实环境下的口述字错率、朗读音质与延迟，以及扫描讲义和白板照片的 OCR 识别率，都还没有实测。
- **许可原文与多语言细节**。第三方许可清单已经附带了 14 份完整的许可原文，其余部分依赖包在 NuGet 缓存里没有提供独立的许可文件；另外，服务层底层异常文本仍有少量中文。界面语言切换已支持即时同步宿主窗口标题，无需重启应用。

### 里程碑与验证报告

| 阶段 | 内容 | 状态 | 验证报告 |
|---|---|---|---|
| M0 | 技术验证 V1–V15 | 完成（V1 真实桌面窗口启动待人工确认） | [M0](docs/verification/m0-report.md) |
| 一期 M1.1–M1.7 | 导入、读取检查、课程生成、学习、练习、复习、模拟考、今日、搜索、语音输入、设置 | 完成 | [M1.1/M1.2](docs/verification/m1-1-m1-2-report.md) · [M1.3](docs/verification/m1-3-report.md) · [M1.4](docs/verification/m1-4-report.md) · [M1.5](docs/verification/m1-5-report.md) · [M1.6](docs/verification/m1-6-report.md) · [M1.7](docs/verification/m1-7-report.md) |
| 二期 M2.1 | 导师对话、页边提问、轻量学习记忆 | 完成 | [M2.1](docs/verification/m2-1-report.md) |
| 二期 M2.2 | 增量修改课程、三方合并撤销、版本历史、多行输入框、全局快捷键 | 完成 | [M2.2](docs/verification/m2-2-report.md) |
| 二期 M2.3–M2.4 | 错题本、学习统计、五种新题型与练习模板、本地朗读、录音离线转写、增强模型、`.lfpack` 分享 | 完成 | [M2.3/M2.4](docs/verification/m2-3-m2-4-report.md) |
| 界面语言 | 简体中文、日本語、한국어、English，界面文案已全部收入多语言表 | 完成 | [多语言](docs/verification/i18n-cjk-en-report.md) · [文案整理](docs/verification/m3-1-m3-2-report.md) |
| 三期 M3.1–M3.2 | Moodle 与 Canvas 只读同步、学习日历、笔记与试卷导出、CSV 与 Anki 导出、FSRS 参数拟合 | 完成（真实账号联调待做） | [M3.1/M3.2](docs/verification/m3-1-m3-2-report.md) |
| Android 适配与响应式布局 | 手机、平板、桌面三形态自适应、返回栈、滑动复习、切后台自动保存、快照式课程历史 | 代码完成（未装 Android 工作负载，未编译 APK） | [Android](docs/verification/android-responsive-report.md) |
| CI 与发布打包 | GitHub Actions CI、AVX2 / 无 AVX2 双分发包、许可清单与原文内嵌、诊断本地化、原生文件对话框 | 完成 | [自动化验证](docs/verification/automated-completion-report.md) · [离线加固](docs/verification/offline-hardening-report.md) |
| 全面代码评审与优化 | 统一外网地址校验、路径沙箱加固、并发与原子写入修复、关键路径性能优化 | 完成 | [代码评审](docs/verification/code-review-and-optimization-report.md) |
| 水印木刻艺术界面与动效 | 「画中浮墨·无框诗卷」双主题活画卷、去框宣纸薄纱融合、原创矢量插画与 `AwA.Arc` 物理弹簧/呼吸动效 | 完成（无头实机渲染与隔帧动态验证通过；真实 GPU 窗口手测待做） | [界面设计](docs/verification/ui-alignment-redesign-report.md) |
| 本地模型 | 六类模型下载到 `models/` 并逐个核验；嵌入、重排与 Silero VAD 已接入应用并实测通过 | 检索嵌入/重排/VAD 已接入（默认关守 G7）；`sherpa-onnx` ASR/TTS 待接入 | [本地模型](docs/verification/local-models-report.md) |

## 本地模型

> [!NOTE]
> **本地嵌入（BGE Small INT8）、本地重排（BGE Reranker Base INT8）与 Silero VAD 已接入应用与设置页。** 为守住 G7 纯词法基线，向量嵌入与重排默认关闭；当本地 `models/` 目录就绪时，可在设置页一键切换为本地混合检索与重排（实时生效）。语音识别（Zipformer / SenseVoice）与本地朗读（Kokoro）的 `sherpa-onnx` 运行库与解码链路仍在待接入状态。

向量嵌入、结果重排、语音识别、静音检测和本地朗读，未来都会由本地 ONNX 模型完成。这些权重文件不会提交到 Git 仓库，开发时放在根目录的 `models/` 下（已在 `.gitignore` 中忽略），合计约 936 MB。各模型的来源仓库、锁定版本、SHA-256 校验值和单独测试记录，都整理在[本地模型验证报告](docs/verification/local-models-report.md)里。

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
  LearnFast.App/              Windows 桌面入口（窗口、页面、事件分发与 NativeAOT 发布）
tests/
  LearnFast.Tests/            领域与契约单元测试
  LearnFast.IntegrationTests/ 文件、SQLite、Git、检查点、模拟模型端到端测试与 AwAUI.Headless 界面测试
scripts/                      单文件 C# 工具（许可清单、发布校验、发布打包）
assets/brand/                 应用图标（1024 与 256 像素 PNG、多尺寸 ICO）
models/                       本地 ONNX 模型（不入库）
docs/                         架构文档、验证报告、研讨记录、参考项目分析
```

工程之间的依赖严格保持单向，依次为 `Contracts ← Core ← Agent / Infrastructure ← UI ← App`。`Contracts` 不依赖其他任何工程；`Core` 只依赖 `Contracts`，不引入界面框架和代理框架；`Agent` 在此基础上接入三个 Microsoft Agent Framework 包；`Infrastructure` 通过 `Core` 定义的接口与代理协作；`UI` 汇集前面四个工程，最终由 `App` 统一引用并作为 Windows 桌面入口启动。

| 组件 | 版本 | 用途 | 许可 |
|---|---|---|---|
| .NET SDK | 11.0.100 | 运行时与 NativeAOT | 工具链 |
| AwAUI | 0.3.20 | 自绘界面、离屏后端、SVG | MIT |
| AwA.Arc | 0.3.9 | Markdown、Mermaid、公式 | MIT |
| RaTeX | 1.0.0 | 公式排版原生库 | MIT |
| Microsoft Agent Framework | 1.29.0 | Harness、Workflows、检查点 | MIT |
| Sdcb.SimdPaddleOCR | 3.0.0 | 本地 OCR | Apache-2.0 |
| bblanchon.PDFium.Win32 | 162.0.8230 | PDF 渲染与文本层 | MIT / BSD-3-Clause |
| Microsoft.Data.Sqlite / sqlite-vec | 11.0.1 / 0.1.7-alpha.2.1 | 索引与向量存储 | MIT / Apache-2.0 |
| Microsoft.ML.OnnxRuntime / Tokenizers | 1.32.0 / 2.0.0 | 本地嵌入与重排 | MIT |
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
