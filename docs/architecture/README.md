# LearnFast 文档导航

LearnFast（中文名「学得快」）是本地优先的桌面学习应用。把讲义、幻灯片、照片、PDF、讲课录音等原始资料「做熟」成打开就能学的课程包：能点的课、能答的题、能刷的卡、能模考的卷，每段内容都能追溯到原资料的那一页、那一秒。

- 运行时与界面：.NET 11、AwAUI、AwA.Arc、NativeAOT
- 代理与编排：Microsoft Agent Framework（MAF）的 Harness 与 Workflows
- 本地识别与检索：Sdcb.SimdPaddleOCR，本地或在线的嵌入模型与重排模型
- 工程分层对齐 [novelist](https://github.com/devhxj/novelist)，功能形态对标 [aula](https://github.com/luumlabs/aula)

## 阅读顺序

| 要做的事 | 先读 |
|---|---|
| 了解产品为谁解决什么问题、范围边界、零资料启动和必须守住的规则 | [01 产品目标与七项不变量](01-product-design-and-principles.md) |
| 查某个功能怎么做、课程规模配额，缺少模型时怎样降级 | [02 功能规格](02-feature-specification.md) |
| 核对页面、练习交互、空态降级和水彩风课程规范 | [03 使用流程与界面](03-ux-and-watercolor-course.md) |
| 查工程目录树、Core 服务接口、MAF、子进程读取、检索与渲染 | [04 模块边界与运行机制](04-module-architecture-and-boundaries.md) |
| 修改课程包、资料、题型、原语、`index.sqlite`、事件或源生成序列化 | [05 数据与工程约定](05-data-contracts-and-engineering-standards.md) |
| 开工前核对 M0 批次与退路、一期 M1.1–M1.7 开发计划、测试夹具与验收闸门 | [06 验证、路线图与验收闸门](06-verification-roadmap-and-acceptance-gates.md) |
| 了解方案是怎样讨论出来的，哪些判断被修正过 | [产品规划研讨记录](../workshop/2026-12-25-product-planning-workshop.md)。它是过程记录，与架构文档不一致时以架构文档为准 |
| 了解同类产品 aula 的设计、数据模型和工程做法 | [aula 分析](../research/2026-12-25-aula-analysis.md)。它是研究材料，与架构文档不一致时以架构文档为准 |

产品边界调整先核对 01、02。同一规则只在一处维护，其他页面链接到原文。

## 方案的三条主线

1. **模型能力分级。** 所有功能只靠「文本模型 + 本地能力 + SVG 生成」就必须可用。视觉、生图、语音等模型是逐项开启的增强，缺了不影响功能能否使用。见 [01 · 模型能力分级](01-product-design-and-principles.md#模型能力分级)。
2. **做熟流水线。** 规划、写作（课与练拆分）、审题与裁判、装配、定稿五个阶段，由 MAF Harness 的隔离运行实例和 Workflows 编排，收尾优先占位并支持主题级渐进可用，带检查点、预算和事件流。见 [04 · 做熟流水线](04-module-architecture-and-boundaries.md#做熟流水线)。
3. **内容是数据，渲染在本地。** 课程包只存结构化数据，不存脚本和可执行内容。公式、图表、插画和水彩动画都由本地引擎从数据渲染；默认优先使用内置对象与封闭绘图原语，库外对象才回退受限 SVG 生成，可选模型只替换素材来源。见 [04 · 渲染](04-module-architecture-and-boundaries.md#渲染)。

## 事实基线

以下事实在 2026-12-25 核对过版本、许可和源码。标「待验证」的条目已列入 [06 的 M0 清单](06-verification-roadmap-and-acceptance-gates.md#m0-技术验证)。

| 组件 | 版本 | 许可 | 核对结论 |
|---|---|---|---|
| .NET SDK | 11.0.100，本机已安装 | — | AwAUI、AwA.Arc、MAF 都以 net11.0 为目标 |
| AwAUI | 0.3.20，2026-12-24 发布 | MIT | 自绘 UI 引擎，`.awaui` 加 CSS 动画，支持 NativeAOT。自带无窗口离屏后端 `AwAUI.Headless`，以及安全存储、文件选择、托盘、全局快捷键和媒体播放等平台服务 |
| AwAUI.Svg | 随 AwAUI 发布 | MIT | 支持图形、路径、线性与径向渐变、裁剪、透明度、变换、`use`/`symbol` 和位图。不支持文本、滤镜、蒙版、图案、标记 |
| AwA.Arc | 0.3.9 | MIT | 61 个包，`net10.0;net11.0`，全部 `IsAotCompatible` 与 `IsTrimmable`。依赖 AwAUI 0.3.20 |
| Arc StreamMark 与 Mermaid | 0.3.9 | MIT | 流式 Markdown 引擎。纯托管 Mermaid 引擎，24 种图表输出 SVG，不依赖浏览器和 Skia |
| Arc StreamMark.RaTeX | 0.3.9 | MIT | LaTeX 公式排版的托管层，内嵌 KaTeX 字体（SIL OFL），需要原生库 `libratex_ffi`。Arc 官方只发布了 macOS arm64 的原生包 |
| 上游 RaTeX | 1.0.0，Sylinko/RaTeX.Net | 许可证为包内文件，正文待核对 | 含 win-x64、linux-x64、linux-arm64、osx-x64、osx-arm64 五个平台的原生库。在 Windows 上驱动 Arc 公式渲染的效果待验证 |
| Microsoft Agent Framework | 1.29.0，`Microsoft.Agents.AI`、`.Workflows`、`.Harness` | MIT | 2026-04-02 发布 1.0。工程声明 `IsAotCompatible`。Workflows 带事件流与检查点 |
| Sdcb.SimdPaddleOCR | 3.0.0 | Apache-2.0 | 纯 C# 推理，无原生依赖，支持 NativeAOT。x64 发布须设 `IlcInstructionSet=avx2`。手写识别质量、.NET 11 上的 GPU 后端待验证 |
| 本地语音合成 | KokoroSharp 0.8.5、ElBruno.QwenTTS 1.11.0 | 均为 MIT | 都基于 ONNX Runtime 加纯 C#。KokoroSharp 自带 Kokoro 82M 的 v1.1-zh 中文模型和音色，模型为 Apache-2.0，全精度约 320 MB。中文自然度和 NativeAOT 发布是否干净待验证 |
| 本地语音识别 | org.k2fsa.sherpa.onnx 2.0.4 及各平台 runtime 包 | Apache-2.0 | 官方 .NET 绑定，经 P/Invoke 调用原生库，完全离线。流式与非流式识别都支持，覆盖中英日韩粤。同一套库还提供语音合成与静音检测。普通话和英语的口述准确率、NativeAOT 发布待验证 |
| novelist | 主分支 | MITNC-1.0 | 五个工程全部 `IsAotCompatible`，Release win-x64 默认 `PublishAot`。已在 NativeAOT 下使用 MAF 1.29.0、ONNX Runtime 1.32.0、sqlite-vec、LibGit2Sharp 0.32.0 |
| aula | 仅作功能参考 | AGPL-3.0-only | 第 7 条附加条款禁止衍生版本使用其名称与图标。只借鉴功能与交互 |
| AwA.Code | 仅作结构参考 | 无许可证文件 | 只参考 Git 与 Markdown 的分层思路，不复制代码 |

## 三个参考项目各取什么

| 项目 | 取 | 不取 |
|---|---|---|
| [aula](https://github.com/luumlabs/aula) | 功能形态，做熟的角色分工，水彩动画的数据化设计，FSRS 与错题重现的间隔。详见 [aula 分析](../research/2026-12-25-aula-analysis.md) | 代码、提示词、素材、名称与图标 |
| [novelist](https://github.com/devhxj/novelist) | 工程分层，MAF Harness 的用法，多协议模型客户端，嵌入、重排与索引的实现，事件总线，验收与发布流程。与 LearnFast 同一作者，代码可以直接沿用 | 写作领域的逻辑 |
| [AwA.Code](https://github.com/AwAUI/AwA.Code) | Git 与 Markdown 放在不依赖界面的核心层的思路 | 代码 |

## 未定的事项

以下决策需要作者确认，当前按括号里的默认值推进。完整的清单在 [06 · 待确认的决策](06-verification-roadmap-and-acceptance-gates.md#待确认的决策)。

- 首发平台（Windows x64 优先，架构上保留三平台）
- 「event harness」的含义（按「事件驱动的 Harness」理解：隔离的 Harness 运行实例加进程内事件总线）
- x64 安装包是否默认要求 AVX2（默认要求，另出不要求 AVX2 的核心包）
- 朗读排在哪一期（默认二期，本地语音合成）
- 课程包结构（默认 `course.json` 清单加 `topics/<topicId>.json` 分文件）
- 插画与动画路线（默认内置对象加封闭绘图原语为主，库外对象回退受限 SVG，待 V11/V12 对照确定）
- 读取隔离方式（默认同二进制 `--ingest-worker` 子进程，待 V7 验证）
