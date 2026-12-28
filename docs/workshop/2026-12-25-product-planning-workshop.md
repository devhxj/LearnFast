# 产品规划研讨记录（2026-12-25）

[文档导航](../architecture/README.md)

本文记录 LearnFast 的方案是怎样讨论出来的：需求怎样一步步提出，每一轮调研发现了什么，哪些判断被修正，最后落到哪份文档。它是过程记录，不是规则本身。两者不一致时，以 [docs/architecture](../architecture/README.md) 为准。本文由助手根据当天的对话整理。

## 一、研讨概况

| 项 | 内容 |
|---|---|
| 日期 | 2026-12-25 |
| 参与方 | 作者 devhxj 提出需求、纠正方向；助手做调研、给方案、写文档 |
| 形式 | 异步对话，共四轮 |
| 起点 | 一个空目录，一句产品想法，一项技术选型 |
| 结果 | [docs/architecture](../architecture/README.md) 下的七份文档，约 1300 行 |

## 二、需求是怎样提出的

按提出的顺序。「改变了什么」一栏说明每条需求对方案的影响。

| 序 | 提出的需求 | 改变了什么 |
|---|---|---|
| 1 | 用讲义、照片和 PDF 生成能点、能答、能刷的互动课程。输入包括白板照片、幻灯片、PDF、讲课录音和视频，甚至 Moodle、Canvas 的课件。输出是带动画的互动课程（「水彩风课程」）、FSRS 闪卡和模拟考。功能参考 aula。技术用 C# .NET 11、AwAUI、NativeAOT | 定下产品形态和核心技术选型 |
| 2 | 先规划功能设计 | 第一轮的交付物从调研变成功能规划 |
| 3 | 界面框架是 AwAUI，不是 Avalonia | 纠正了助手的误读，调研对象随之更换 |
| 4 | Markdown、公式、Git 可以参考 AwA.Code | 增加一个参考项目 |
| 5 | 使用微软 MAF 和 event harness | 课程生成流程从自写编排改为 MAF 的 Harness 加 Workflows |
| 6 | 工具层接入 SimdPaddleOCR 及相关包 | 读取环节从「交给视觉模型」改为「本地 OCR 先行」 |
| 7 | 加入嵌入模型和重排模型。架构参考作者自己写的 novelist | 检索层和工程分层整体对齐 novelist |
| 8 | 可以接入生图、语音等模型来提升体验，但所有功能必须只靠文本模型、本地功能和 SVG 生成就能支持。功能设计参考 aula，写一份非常扎实的产品设计和技术方案 | 定下全方案的硬约束。交付物从对话里的方案变成仓库里的文档 |
| 9 | 本地 TTS 也可以做，改动不大 | 朗读从增强模型降为本地能力 |
| 10 | 语音输入也要有。口述比打字效率高得多，标准普通话和英语口述是必须配置的 | 语音识别从增强模型改为必配的本地能力，并提到一期 |
| 11 | 把这次沟通也做成一份产品规划研讨文档 | 本文 |

## 三、每一轮做了什么

### 第一轮：从想法到功能规划

**做了什么。** 读了 aula 的 README、功能清单、开发者说明、视觉规范和许可声明。读了 AwAUI 的 README、入门文档、控件清单和平台服务。随后按作者的提示读了 AwA.Code 的 README 和 Markdown 解析器源码。

**关键发现。**

- aula 是 Electron 加 React 的应用，AGPL-3.0-only，附加条款禁止衍生版本使用它的名称和图标。可以借鉴的是功能形态和生成课程时的角色分工：读料、规划、写作、审题、裁判。
- aula 的水彩动画是数据化的。课程包里只有场景规格，没有视频文件。
- AwAUI 是纯 C# 的自绘 UI 引擎，MIT 许可，支持 NativeAOT。本机已经装有 .NET SDK 11.0.100。
- AwA.Code 的 Markdown 解析器是原生实现，Git 走 `git` 可执行文件，分层思路值得参考。但它的语法树里没有公式节点，仓库没有许可证文件，核心库也没有发到 NuGet，只能看思路，不能拿代码。

**给出的方案。** 定位、主流程、约 40 项功能的分期表、课程生成流程、水彩风课程、判分与 FSRS、模拟考、数据目录、六个工程的解决方案结构，以及 M0 到 M3 的路线图。公式建议用 KaTeX 离线转成 SVG，再经 WebView 渲染。

**留下的偏差。** 助手一开始把「awaui」当成了 Avalonia，调研了错误的对象，由作者纠正。

### 第二轮：MAF、Harness 与 OCR

**做了什么。** 核实了 MAF 的现状和 Agent Harness 的能力，读了 MAF 的 Workflows 源码清单和官方示例。核实了 Sdcb.SimdPaddleOCR 及其模型包。

**关键发现。**

- MAF 是 Microsoft Agent Framework，2026 年 4 月 2 日发布 1.0，MIT 许可，当前版本 1.29.0。它的工程声明了 `IsAotCompatible`，但当时没有找到公开的 NativeAOT 实测。
- Agent Harness 在 BUILD 2026 发布。官方示例的说明里自己写了，默认配置在首轮有额外的提示词和工具 schema 开销。
- 「event harness」不是官方术语。助手按「事件驱动的 Harness」理解：隔离的 Harness 运行实例，流式更新经观察者驱动界面，工作流带事件流。这个理解至今待作者确认。
- Sdcb.SimdPaddleOCR 是 Apache-2.0，纯 C#，没有原生依赖，支持 NativeAOT。x64 发布必须设 `IlcInstructionSet=avx2`。它不识别公式，手写识别的质量没有公开数据。
- NuGet 上另有一个别人发的 `PaddleOCR` 包，与 Sdcb 无关，容易装错。

**方案的改动。** 课程生成流程改用 MAF Workflows 编排：断点续跑用工作流检查点，大纲确认用工作流的「请求人工输入」事件。课程生成主流程用精简配置的 Harness，Harness 的完整能力留给二期的增量改课。OCR 既做读取环节的第一道工序，也做成代理可以调用的工具。

### 第三轮：对齐 novelist，形成文档

**做了什么。** 读完 novelist 的五份架构文档、发布流程和关键源码。读了 AwA.Arc 的 README 和几个工程的清单，以及 AwAUI.Svg 的源码。然后写出七份文档。写的过程中作者补了本地 TTS 和语音输入两项，各做了一轮小调研回填。

**关键发现。**

- novelist 与本项目的技术栈相同，并且已经有一整套成熟做法：
  - 五个工程全部 `IsAotCompatible`，Release win-x64 默认 `PublishAot`。
  - 已在 NativeAOT 下使用 MAF 1.29.0、ONNX Runtime、sqlite-vec 和 LibGit2Sharp。
  - 每个运行实例是一个隔离的 Harness，内置的技能发现、网页搜索、文件记忆、待办、计划模式、自动审批和遥测全部关闭，工具由宿主提供。
  - 模型提交的结果经宿主校验，再由独立的运行实例审查。
  - 五种 API 协议的流式客户端是自己写的，请求体直接写 UTF-8。
  - 进程内事件总线在非界面线程发事件时自动切回界面线程。
  - 嵌入用本地的 BGE Small，重排用本地的 BGE Reranker，向量存在 sqlite-vec。向量模型不可用时退回按证据排序。
  - 验收分六道闸门，发布按核心包、运行库、模型分包。
- AwA.Arc 有 61 个包，全部 `IsAotCompatible` 与 `IsTrimmable`，MIT 许可。其中有流式 Markdown 的 StreamMark、纯托管的 Mermaid 引擎、公式排版的 RaTeX，以及对话、富文本、PDF 等控件。
- Arc 的 RaTeX 只发布了 macOS arm64 的原生包。上游的 `RaTeX` 包带五个平台的原生库，其中就有 win-x64。
- AwAUI.Svg 不支持文本、滤镜、蒙版、图案和标记。
- 本地 TTS 在 .NET 上已有成熟的方案。`KokoroSharp` 是 MIT，自带中文模型和音色，分音是纯 C#。
- 本地语音识别同样有官方方案。sherpa-onnx 的 .NET 包是 Apache-2.0，流式与非流式识别都有，同一套库还能做语音合成。

**方案的改动。** 模型能力分级成为全方案的骨架。工程结构改为五个。公式、Markdown、图表、嵌入、重排全部改用现成的实现。朗读和语音输入归入本地能力。

### 第四轮：整理研讨记录

作者要求把讨论过程本身也做成文档，即本文。

## 四、被修正的判断

方案里有八处与早先的说法不同。记下原因，避免以后走回头路。

| 早先的说法 | 现在的结论 | 为什么改 |
|---|---|---|
| 界面框架是 Avalonia | AwAUI | 作者纠正 |
| AwAUI 没有 Markdown，需要自研 | 用 `AwAUI.Arc.StreamMark` | AwAUI 核心包里确实没有，但 Arc 这个包族里有 |
| 公式用 KaTeX 离线转 SVG，经 WebView 渲染 | 用 `AwAUI.Arc.StreamMark.RaTeX`，Windows 的原生库来自上游的 `RaTeX` 包 | Arc 自带公式排版，不需要 WebView |
| 示意图没有着落 | 文本模型写 Mermaid，Arc 引擎在本地排成 SVG | Arc 的 Mermaid 引擎是纯托管的，不需要浏览器 |
| MAF 的 NativeAOT 没有实测，要重点验证 | 风险低，保留一次冒烟即可 | novelist 已在 NativeAOT 下使用 MAF 1.29.0 |
| 解决方案分六个工程 | 分五个：Contracts、Core、Infrastructure、Agent、App | 对齐 novelist |
| 嵌入和重排自己设计 | 沿用 novelist 的契约和实现 | 作者指明架构参考 novelist，那边已有完整实现 |
| 语音识别是增强模型，前三期不承诺 | 必配的本地能力，排在一期 | 作者明确要求 |

## 五、决策记录

状态有三种。**已定**是作者明确要求的。**默认**是助手建议、作者没有表态的。**待确认**是已经列入 [06 · 待确认的决策](../architecture/06-verification-roadmap-and-acceptance-gates.md#待确认的决策) 的。

| 编号 | 决策 | 状态 | 理由 | 放弃的替代方案 |
|---|---|---|---|---|
| 1 | 运行时与界面：.NET 11、AwAUI、NativeAOT | 已定 | 作者的选型 | — |
| 2 | 组件库用 AwAUI 加 AwA.Arc | 默认 | novelist 就是这个组合。Markdown、公式、图表都在 Arc 里 | 只用 AwAUI 加 Shadcn，渲染自研 |
| 3 | 代理与编排用 MAF 的 Harness 和 Workflows | 已定 | 作者的要求 | 自写编排 |
| 4 | 负责生成课程的四个角色用精简配置的 Harness，完整能力留给增量改课 | 默认 | 资料之外的内容无法溯源。官方示例也说明默认配置的开销更大 | 全部用默认配置 |
| 5 | OCR 用 Sdcb.SimdPaddleOCR，默认 Small 模型 | 已定。模型档位是默认 | 作者的要求。Tiny 的字符错误率偏高 | Tiny 或 Medium |
| 6 | 嵌入和重排沿用 novelist：本地 BGE Small 与 BGE Reranker，sqlite-vec | 默认 | 同一作者，实现现成 | 只用在线服务 |
| 7 | 所有功能必须只靠文本模型、本地功能和 SVG 生成就能用 | 已定 | 作者的要求 | — |
| 8 | 工程分层对齐 novelist 的五个工程 | 已定 | 作者指明架构参考 novelist | 六个工程 |
| 9 | 公式用 Arc 的 RaTeX 加上游原生库 | 默认 | 不需要 WebView，也不需要自研 | 自研 TeX 子集排版 |
| 10 | 朗读：归入本地能力，排在二期 | 归入本地能力是已定，排期是默认 | 作者要求支持本地 TTS | 排在一期 |
| 11 | 语音输入：必配，普通话和英语，排在一期 | 已定 | 作者的要求 | — |
| 12 | 本地语音识别默认用 sherpa-onnx | 默认 | 官方 .NET 绑定，流式与非流式都有 | Whisper.net |
| 13 | 首发平台 Windows x64 优先 | 默认 | 作者在 Windows 上开发 | 三平台同时 |
| 14 | 安装包默认要求 AVX2 | 默认 | 兼顾 OCR 的速度 | 不要求 AVX2 |

## 六、需求与落点

| 需求 | 落在哪 |
|---|---|
| 根据资料生成课程包 | [02](../architecture/02-feature-specification.md) 第 1、2 节。[04](../architecture/04-module-architecture-and-boundaries.md#课程生成流程)「课程生成流程」 |
| 水彩风课程 | [02](../architecture/02-feature-specification.md) 第 3 节。[03](../architecture/03-ux-and-watercolor-course.md#水彩风课程)「水彩风课程」。[04](../architecture/04-module-architecture-and-boundaries.md#渲染)「渲染」 |
| FSRS 闪卡 | [02](../architecture/02-feature-specification.md) 第 5 节。[04](../architecture/04-module-architecture-and-boundaries.md#判分与调度)「判分与调度」 |
| 模拟考 | [02](../architecture/02-feature-specification.md) 第 6 节 |
| Moodle 与 Canvas | [02](../architecture/02-feature-specification.md) 第 1 节，排在三期 |
| MAF 与 event harness | [04](../architecture/04-module-architecture-and-boundaries.md#课程生成流程)「课程生成流程」。[05](../architecture/05-data-contracts-and-engineering-standards.md#事件与审批)「事件与审批」 |
| SimdPaddleOCR | [02](../architecture/02-feature-specification.md)「OCR 作为代理工具」。[04](../architecture/04-module-architecture-and-boundaries.md#读取)「读取」 |
| 嵌入与重排 | [04](../architecture/04-module-architecture-and-boundaries.md#检索嵌入与重排)「检索：嵌入与重排」 |
| 架构对齐 novelist | [04](../architecture/04-module-architecture-and-boundaries.md#工程结构与依赖)「工程结构与依赖」「文本模型与请求地址」 |
| 只靠文本模型、本地功能和 SVG 生成 | [01](../architecture/01-product-design-and-principles.md#模型能力分级)「模型能力分级」。[02](../architecture/02-feature-specification.md) 各行的基线行为。[06](../architecture/06-verification-roadmap-and-acceptance-gates.md#验收闸门) 的 G7 |
| 可选的生图与多模态模型 | [01](../architecture/01-product-design-and-principles.md#模型能力分级)「模型能力分级」。[04](../architecture/04-module-architecture-and-boundaries.md#模型能力协商)「模型能力协商」 |
| 本地 TTS | [02](../architecture/02-feature-specification.md) 第 3 节的「朗读」。[04](../architecture/04-module-architecture-and-boundaries.md#语音合成)「语音合成」 |
| 语音输入 | [01](../architecture/01-product-design-and-principles.md#语音输入是必配项)「语音输入是必配项」。[02](../architecture/02-feature-specification.md) 第 13 节。[03](../architecture/03-ux-and-watercolor-course.md#语音输入)「语音输入」。[04](../architecture/04-module-architecture-and-boundaries.md#语音识别)「语音识别」 |

## 七、讨论中澄清的用语

| 用语 | 讨论后的理解 |
|---|---|
| 课程生成 | 根据原始资料生成可学习课程包的全过程 |
| 水彩风课程 | 课内的呈现方式：暖纸底色、手绘笔触、分步晕开、先猜后讲 |
| event harness | 事件驱动的 Harness。这是助手的理解，待作者确认 |
| 生图语言等模型 | 按「生图、语音等多模态模型」理解。原文如此，按笔误处理 |
| 本地功能 | 不依赖任何模型服务、随应用提供的能力 |
| SVG 生成 | 画面由本地引擎从数据渲染成 SVG。文本模型可以直接产出受限子集内的 SVG |
| 必须配置 | 随应用提供，首次启动时是必做的设置步骤，不依赖网络 |

## 八、还没有定的事

技术上的未验证项都在 [06 的 M0 清单](../architecture/06-verification-roadmap-and-acceptance-gates.md#m0-技术验证) 里，共 15 项。讨论中悬空、需要作者表态的是下面几件：

- 「event harness」指的是不是「事件驱动的 Harness」，还是某个具体的项目。
- 「生图语言等模型」的原文含义。
- 第五节里状态含「默认」的九项决策。它们都列在 [06 · 待确认的决策](../architecture/06-verification-roadmap-and-acceptance-gates.md#待确认的决策) 里。
- 朗读排在一期还是二期。语音输入提到一期之后，两者的排期是否要对齐。

## 九、调研来源

| 对象 | 来源 |
|---|---|
| aula | [仓库](https://github.com/luumlabs/aula)。读了 README、`docs/FEATURES.md`、`docs/VISUALS.md`、`docs/MEMORY.md`、`CLAUDE.md`、`NOTICE.md` |
| AwAUI | [仓库](https://github.com/AwAUI/AwAUI)。读了 README、入门文档、平台服务、控件清单、`AwAUI.Svg` 源码 |
| AwA.Arc | [仓库](https://github.com/AwAUI/AwA.Arc)。读了 README、RaTeX 与 Mermaid 的工程文件、`THIRD-PARTY-NOTICES.md` |
| AwA.Code | [仓库](https://github.com/AwAUI/AwA.Code)。读了 README、Markdown 解析器与预览的源码、工程文件 |
| novelist | [仓库](https://github.com/devhxj/novelist)。读了 `docs/architecture/` 全部文档、发布流程、工程文件、Harness、嵌入、重排、事件总线的源码 |
| Microsoft Agent Framework | [仓库](https://github.com/microsoft/agent-framework)。读了 Harness 的选项与示例、Workflows 的文件清单、构建属性。[BUILD 2026 公告](https://devblogs.microsoft.com/agent-framework/microsoft-agent-framework-at-build-2026-announce) |
| Sdcb.SimdPaddleOCR | [仓库](https://github.com/sdcb/SimdPaddleOCR)。读了 README、同机对比文档、平台说明 |
| RaTeX | [上游 .NET 绑定](https://github.com/Sylinko/RaTeX.Net)的包内容 |
| 本地 TTS | [KokoroSharp](https://github.com/Lyrcaxis/KokoroSharp)、[ElBruno.QwenTTS](https://github.com/elbruno/ElBruno.QwenTTS) 的 README 与包清单 |
| 本地语音识别 | [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) 的 [C# API 文档](https://k2-fsa.github.io/sherpa/onnx/csharp-api/index.html)与包清单，Whisper.net 的包清单 |
