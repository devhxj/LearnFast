<div align="center">

[![Today's Verse](https://v2.jinrishici.com/one.svg?font-size=20&spacing=2&color=Chocolate)](https://v2.jinrishici.com/one.svg?font-size=20&spacing=2&color=Chocolate)

<img src="assets/brand/learnfast-icon-256.png" alt="学得快图标" width="128" />

# LearnFast（学得快）

**简体中文** · [English](README.en.md)

</div>

把讲义、幻灯片、白板照片、PDF 和讲课录音「做熟」成打开就能学的课程包：能点的课、能答的题、能刷的卡、能模考的卷，每段内容都能追溯到原资料的那一页、那一秒。

LearnFast 是本地优先的桌面应用，课程、进度和密钥都留在本机。

- **运行时与界面**：C#、.NET 11、AwAUI、AwA.Arc、NativeAOT
- **代理与编排**：Microsoft Agent Framework 的 Harness 与 Workflows
- **本地能力**：Sdcb.SimdPaddleOCR、本地嵌入与重排、语音输入、判分、FSRS-6 调度
- **硬约束**：所有功能只靠「文本模型 + 本地能力 + SVG 生成」就能使用。视觉、生图、在线语音等模型是逐项开启的增强，缺了不影响功能能否使用

学得快起于一本书：作者想学李博杰著的《深入理解 AI Agent：设计原理与工程实践》（[开源发布](https://github.com/bojieli/ai-agent-book)，Apache-2.0），这个应用就是因为要学它才开始的。

> **状态（2026-12-26）**：M0 技术验证和三期（一期 M1.1–M1.7、二期 M2.1–M2.4、三期 M3.1–M3.2）的代码主干都已完成，各有验证报告。项目仍处于早期：真实桌面窗口、在线模型、本地模型接入后的效果和真实学习平台账号都还没有在真机上验收，Android 安装包也还没有编译过，详见[当前状态](#当前状态)。

## 当前状态

| 阶段 | 内容 | 状态 | 验证报告 |
|---|---|---|---|
| M0 | 技术验证 V1–V15 | 完成。V1 部分通过：真实桌面窗口启动待人工确认 | [M0](docs/verification/m0-report.md) |
| 一期 M1.1–M1.7 | 导入、读取检查、做熟、学习、练习、复习、模拟考、今日、搜索、语音输入、设置 | 完成 | [M1.1/M1.2](docs/verification/m1-1-m1-2-report.md) · [M1.3](docs/verification/m1-3-report.md) · [M1.4](docs/verification/m1-4-report.md) · [M1.5](docs/verification/m1-5-report.md) · [M1.6](docs/verification/m1-6-report.md) · [M1.7](docs/verification/m1-7-report.md) |
| 二期 M2.1 | 导师对话、旁问、轻量学习记忆 | 完成 | [M2.1](docs/verification/m2-1-report.md) |
| 二期 M2.2 | 增量改课、三方合并撤销、课程版本历史、多行输入框、全局快捷键 | 完成 | [M2.2](docs/verification/m2-2-report.md) |
| 二期 M2.3–M2.4 | 错题本、学习统计、五种新题型与练习模板、本地朗读、录音离线转写、增强模型、`.lfpack` 课程包分享 | 完成 | [M2.3/M2.4](docs/verification/m2-3-m2-4-report.md) |
| 界面语言 | 简体中文、日本語、한국어、English，可跟随系统或手动切换。界面文案已全部收进多语言表 | 完成 | [多语言](docs/verification/i18n-cjk-en-report.md) · [文案全量外移](docs/verification/m3-1-m3-2-report.md) |
| 三期 M3.1–M3.2 | Moodle 与 Canvas 只读接入、学习日历、笔记与试卷导出、CSV 与 Anki 导出、FSRS 参数拟合 | 完成。真实 Moodle 或 Canvas 账号联调待做 | [M3.1/M3.2](docs/verification/m3-1-m3-2-report.md) |
| Android 底座与响应式布局 | 手机、平板、桌面三种形态自适应；返回栈、滑动复习、切后台自动保存；不依赖 LibGit2Sharp 的快照式课程历史 | 代码完成。开发机没装 Android 工作负载，APK 编译和真机测试没做 | [Android](docs/verification/android-responsive-report.md) |
| 工程化收口 | GitHub Actions CI、AVX2 与无 AVX2 两种分发包、许可清单生成与许可原文内嵌、诊断信息本地化、Windows 原生文件对话框 | 完成 | [自动化收口](docs/verification/automated-completion-report.md) · [离线加固](docs/verification/offline-hardening-report.md) |
| 全仓代码评审与优化 | 统一联网请求的地址校验、路径沙箱、并发与原子写修复、热点路径的性能优化 | 完成 | [代码评审](docs/verification/code-review-and-optimization-report.md) |
| 本地模型 | 六类模型下载到 `models/` 并逐个校验，嵌入用真实权重验证通过 | 模型就绪，应用还没接上 | [本地模型](docs/verification/local-models-report.md) |

**已验证（2026-12-26，本机；数据来自上面的验证报告）**

- 构建：8 个工程，0 警告，0 错误
- 测试：239 个全部通过（单元 127，集成 112）
- 基线回归 G7：对应的自动化测试随全量测试一起通过。配置是关闭全部增强模型，只用模拟文本模型
- 最近一次（代码评审报告）：Release win-x64 NativeAOT 发布通过校验，没有 IL 裁剪和动态代码告警，`--smoke-test` 5/5 通过

**尚未验证**

- 真实桌面窗口的启动与交互。目前界面验收都在 `AwAUI.Headless` 下完成
- 真实在线供应商的 API Key。五种协议只验证了编码、拦截和模拟模型
- 本地模型接入应用后的端到端效果。权重已下载并单独验证，但嵌入和重排在代码里固定为关闭，语音引擎没有接入
- 本地语音识别的真实口述字错率。识别引擎还没有随核心包分发
- 本地朗读和录音转写还没有接真实模型，音质和延迟没有测过
- 真实讲义和白板照片的 OCR 准确率
- FSRS-6 官方 JSON 测试向量逐位对拍
- 200 页真实讲义的做熟耗时与费用
- 部分运行包的许可全文。许可清单已内嵌 14 份原文，其余包在 NuGet 缓存里没有附带
- Android 安装包的编译和真机测试。开发机还没装 Android 工作负载
- 真实的 Moodle 或 Canvas 账号。只读接入只用模拟数据测过
- 服务层的错误和诊断信息还是中文。切换界面语言后，窗口标题要重启应用才跟着变

## 快速开始

需要 .NET SDK 11.0.100（`global.json` 锁定，不向上滚动）和 Windows x64。

```bash
git clone https://github.com/devhxj/LearnFast.git
cd LearnFast
dotnet restore LearnFast.slnx
dotnet build LearnFast.slnx --no-restore
dotnet test --solution LearnFast.slnx --no-build
dotnet run --project src/LearnFast.App
```

- 首次启动进入向导：数据目录、文本模型、口述配置、示例课程
- 没有模型密钥时设置 `LEARNFAST_FAKE_AI=1`，整个应用改用脚本化的模拟模型
- 命令行参数：`--software` 强制软件渲染，`--smoke-test` 无窗口自检（通过时退出码为 0），`--ingest-worker` 读取子进程
- 配置目录默认 `%APPDATA%\LearnFast`，数据目录默认 `%LOCALAPPDATA%\LearnFast`

NativeAOT 发布与自检：

```bash
dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot
dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log
artifacts/win-x64-aot/LearnFast.exe --smoke-test
```

## 本地模型

向量嵌入、重排、语音识别、静音检测和朗读合成都用本地 ONNX 模型。它们不随 Git 提交：开发时放在仓库根目录的 `models/`（已在 `.gitignore`），共约 936 MB。

| 目录 | 用途 | 上游许可 |
|---|---|---|
| `bge-small-zh-v1.5-int8/` | 本地向量嵌入 | 上游 BAAI 声明 MIT |
| `bge-reranker-base-int8/` | 本地重排 | 上游 BAAI 声明 MIT |
| `sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/` | 口述听写，流式识别 | Apache-2.0 |
| `sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/` | 整段转写，非流式识别 | FunASR 模型开源协议 v1.1，允许商用，要求署名 |
| `silero-vad/` | 静音检测 | MIT |
| `sherpa-onnx-kokoro-int8-multi-lang-v1_1/` | 本地朗读 | 模型与音色 Apache-2.0；另含 GPL-3.0 的 `espeak-ng-data/` |

来源仓库、固定版本、每个文件的 SHA-256 和验证结果见[本地模型验证报告](docs/verification/local-models-report.md)。

**应用目前还不读取这些模型。** 嵌入与重排在组合根里固定为关闭，语音引擎和 `sherpa-onnx` 运行库还没有接入。把模型下载下来不会改变应用现在的行为，检索暂时只用词法匹配。

## 功能

| 领域 | 已有 | 期 |
|---|---|---|
| 导入与读取 | PDF（文本层与扫描页）、PPTX、DOCX、图片、字幕、纯文本。读取在独立子进程里跑 | 一期 |
| 读取检查 | 页图叠识别框，低置信度描边，公式补 LaTeX，图注，页序调整，排除，重新识别。确认过的页才进入做熟 | 一期 |
| 检索 | 每门课一个 `index.sqlite`。词法（FTS5）与向量（sqlite-vec）混合，倒数排名融合，可加重排 | 一期 |
| 做熟 | 规划、大纲确认、写作（课与练拆分）、审题与裁判、装配、定稿。按内容哈希续跑，有预算账本和做熟面板 | 一期 |
| 水彩风课程 | 分步、自由浏览、纯阅读三种走法。八种内容块：标题、正文、公式、示意图、函数图像、提示框、先猜一猜、水彩动画。引用侧栏 | 一期 |
| 练习与判分 | 一期六种题型：单选、多选、判断、短答、数值、表达式。本地判分，分级提示，常见错误诊断 | 一期 |
| 闪卡与模拟考 | FSRS-6 调度。模拟考按模板抽题，出分主题报告 | 一期 |
| 今日与搜索 | 跨课程的今日计划。全局搜索 | 一期 |
| 语音输入 | 输入框旁的口述按钮，术语热词纠偏。识别引擎待接入 | 一期 |
| 导师对话 | 工具模式、无工具模式、临时旁问。回答带引用。学习记忆分三层。写入逐项批准 | 二期 M2.1 |
| 增量改课 | 计划、逐项审批、三方合并撤销、课程版本历史浏览 | 二期 M2.2 |
| 错题本与统计 | 错题按 1、3、7、16、35 天重现，做错从头再来。学习时长、连续天数、正确率、分主题掌握度和热力图 | 二期 M2.3 |
| 更多题型 | 在一期六种之外增加排序、匹配、图示标注、曲线预测和开放题。参数化练习模板按固定种子出题，不调用模型 | 二期 M2.3 |
| 朗读与转写 | 本地朗读，带缓存。录音离线转写成待确认的资料页 | 二期 M2.4 |
| 增强模型与分享 | 视觉理解、生图、在线语音逐项授权，缺了就回到基线路径。`.lfpack` 课程包导入导出，导入的内容一律按外部资料对待 | 二期 M2.4 |
| 界面语言 | 简体中文、日本語、한국어、English，可跟随系统或手动切换。中文界面叫「学得快」，其他语言叫 LearnFast | 二期 |
| 学习平台与日历 | 只读接入 Moodle 和 Canvas：只取文件，拦下提交、作答、发帖等写操作。学习日历可导出 `.ics` | 三期 M3.1 |
| 导出与参数拟合 | 导出课程笔记、可打印试卷、CSV 和 Anki 牌组。按个人复习记录拟合 FSRS-6 参数 | 三期 M3.2 |

## 工程结构

```
LearnFast.slnx
src/
  LearnFast.Contracts/        跨层的请求、结果、事件载荷、领域常量
  LearnFast.Core/             服务接口与纯领域逻辑：判分、FSRS-6、掌握度、今日计划、课程校验、切片
  LearnFast.Infrastructure/   文件、SQLite、Git、模型客户端、读取、OCR、检索、做熟编排
  LearnFast.Agent/            MAF Harness 工厂、工具注册表、各角色的运行器、工作流
  LearnFast.UI/               共享界面层：组合根、多语言文案表、界面状态、平台接缝，桌面与 Android 共用
  LearnFast.App/              Windows 桌面入口：窗口、页面、事件分发、NativeAOT 发布
tests/
  LearnFast.Tests/            领域与契约的单元测试
  LearnFast.IntegrationTests/ 文件、SQLite、Git、检查点、模拟模型驱动的全流程、AwAUI.Headless 界面测试
scripts/                      单文件 C#：许可清单、发布包校验、发布打包
assets/brand/                 应用图标：1024 与 256 像素的 PNG、多尺寸 ICO
models/                       本地 ONNX 模型，不入库
docs/                         架构文档、验证报告、研讨记录、参考项目分析
```

引用规则：Contracts 不引用任何工程。Core 只引用 Contracts，不引用 AwAUI 和 MAF。Agent 引用 Contracts、Core 和三个 MAF 包。Infrastructure 引用 Contracts、Core，通过 Core 里的接口使用代理。UI 引用上面四个工程。App 引用全部五个。

## 技术栈

| 组件 | 版本 | 用途 | 许可 |
|---|---|---|---|
| .NET SDK | 11.0.100 | 运行时与 NativeAOT | — |
| AwAUI | 0.3.20 | 自绘界面、离屏后端、SVG | MIT |
| AwA.Arc | 0.3.9 | Markdown、Mermaid、公式 | MIT |
| RaTeX | 1.0.0 | 公式排版的原生库 | MIT |
| Microsoft Agent Framework | 1.29.0 | Harness、Workflows、检查点 | MIT |
| Sdcb.SimdPaddleOCR | 3.0.0 | 本地 OCR | Apache-2.0 |
| bblanchon.PDFium.Win32 | 162.0.8230 | PDF 渲染与文本层 | MIT / BSD-3-Clause |
| Microsoft.Data.Sqlite、sqlite-vec | 11.0.1、0.1.7-alpha.2.1 | 索引与向量 | MIT、Apache-2.0 |
| Microsoft.ML.OnnxRuntime、Microsoft.ML.Tokenizers | 1.32.0、2.0.0 | 本地嵌入与重排 | MIT |
| LibGit2Sharp | 0.32.0 | 课程包版本历史 | MIT |

完整的依赖清单和许可注意事项见 [05 · 第三方许可](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可)。

## 文档

- [架构文档导航](docs/architecture/README.md)：阅读顺序、事实基线、参考项目取什么
- [01 产品目标与七项不变量](docs/architecture/01-product-design-and-principles.md)
- [02 功能规格](docs/architecture/02-feature-specification.md)
- [03 使用流程与界面](docs/architecture/03-ux-and-watercolor-course.md)
- [04 模块边界与运行机制](docs/architecture/04-module-architecture-and-boundaries.md)
- [05 数据与工程约定](docs/architecture/05-data-contracts-and-engineering-standards.md)
- [06 验证、路线图与验收闸门](docs/architecture/06-verification-roadmap-and-acceptance-gates.md)
- [验证报告](docs/verification/)：M0 与各里程碑的实际执行记录
- [产品规划研讨记录](docs/workshop/2026-12-25-product-planning-workshop.md)：方案是怎样讨论出来的
- [aula 分析](docs/research/2026-12-25-aula-analysis.md)：同类产品的设计、数据模型和工程做法
- [AGENTS.md](AGENTS.md)：给编码代理的仓库约定

## 验证

合入和发布前逐项过 [06 的七道闸门](docs/architecture/06-verification-roadmap-and-acceptance-gates.md#验收闸门)：构建、全量测试、业务与安全、界面、性能、文档、基线回归。其中基线回归是硬约束：关闭全部增强模型和在线向量服务，只用模拟文本模型，当期全部功能都必须可用。

## 许可

源代码以 [GNU Affero General Public License v3.0](LICENSE)（AGPL-3.0-only）授权：任何人都可以自由使用、修改和分发，分发时要以同样的许可提供完整源代码；修改后拿去提供网络服务，也要向使用者提供源代码。

不想受这些义务约束时（比如要放进闭源产品），可以另行取得商业授权，请通过 GitHub [@devhxj](https://github.com/devhxj) 联系作者。

另附两条 AGPL 第 7 条允许的附加条款：修改版必须改用别的名字和图标，并标明自己是修改版。全文见 [NOTICE.md](NOTICE.md)。

第三方依赖的许可见 [05 · 第三方许可](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可)。

## 参考项目

| 项目 | 取什么 | 不取什么 |
|---|---|---|
| [aula](https://github.com/luumlabs/aula) | 功能形态、做熟的角色分工、水彩动画的数据化设计、错题重现的间隔。分析见 [aula 分析](docs/research/2026-12-25-aula-analysis.md) | 代码、提示词、素材、名称与图标 |
| [novelist](https://github.com/devhxj/novelist) | 工程分层、MAF Harness 的用法、多协议模型客户端、嵌入与重排、事件总线、验收与发布流程 | 写作领域的逻辑 |
| [AwA.Code](https://github.com/AwAUI/AwA.Code) | Git 与 Markdown 放在不依赖界面的核心层的思路 | 代码 |
