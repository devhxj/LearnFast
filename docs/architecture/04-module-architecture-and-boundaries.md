# 04 模块边界与运行机制

[文档导航](README.md) · [数据与工程约定](05-data-contracts-and-engineering-standards.md)

## 工程结构与依赖

当前解决方案包含七个产品工程和两个测试工程。Linux 平台验证与分发命令见 [v0.1.0 验证记录](../verification/linux-0.1.0.md)和[开发版复测](../verification/linux-development-2026-12-28.md)。

```
LearnFast.slnx
src/
  LearnFast.Contracts/        跨层的请求、结果、事件载荷和领域常量
  LearnFast.Core/             服务接口与纯领域逻辑：判分、FSRS、表达式等价、课程校验器、SVG 子集校验、切片器
  LearnFast.Infrastructure/   文件、SQLite、Git、模型客户端、读取、OCR、检索、后台任务、课程生成任务的编排
  LearnFast.Agent/            MAF Harness 工厂、工具注册表、各角色的运行器、工作流定义
  LearnFast.UI/               组合根、界面状态、页面与组件、事件分发
  LearnFast.App/              桌面窗口、平台文件选择与自检
  LearnFast.SpeechWorker/     独立语音识别和合成进程
tests/
  LearnFast.Tests/            领域与契约的单元测试
  LearnFast.IntegrationTests/ 文件、SQLite、Git、检查点、模拟模型驱动的全流程、AwAUI.Headless 界面测试
```

| 工程 | 引用 | 不引用 |
|---|---|---|
| Contracts | 无 | 全部 |
| Core | Contracts | 其余全部，包括 AwAUI 和 MAF |
| Agent | Contracts、Core，以及 `Microsoft.Agents.AI`、`.Workflows`、`.Harness` 三个包 | Infrastructure、App |
| Infrastructure | Contracts、Core | Agent、App。需要代理时通过 Core 里的接口 |
| UI | Contracts、Core、Agent、Infrastructure | App、SpeechWorker |
| App | UI 与其依赖的四个工程 | SpeechWorker 通过进程通信调用 |
| SpeechWorker | sherpa-onnx | 其他产品工程 |

- 界面直接调用强类型服务，并订阅进程内事件总线。
- 不创建也不运行 PowerShell 脚本文件。自动化用单文件 C#，从仓库根目录以 `dotnet run --file scripts/Name.cs -- <参数>` 运行。
- .NET 命令一律从仓库根目录执行。

### 模块内部目录与职责归属

按阶段与领域职责划分目录，禁止建立 `Helpers`、`Common`、`Misc` 等无边界目录：

```
src/
  LearnFast.Contracts/
    App/                模型、向量、重排、OCR、语音、主题与全局预算配置载荷
    Course/             课程清单、主题文件、内容块、绘图原语、题型与引用定位载荷
    Ingest/             资料清单、资料页、识别框、子进程 IPC 帧载荷
    Cook/               课程生成任务、检查点摘要、预算账本、审批请求载荷
    Learning/           学习进度、FSRS 状态、模拟考实例与今日计划载荷
    Events/             进程内事件总线频道与强类型事件载荷
    Serialization/      ContractsJsonContext（源生成 snake_case 序列化上下文）
    LearnFastDomainConstants.cs
  LearnFast.Core/
    Abstractions/       跨层服务接口（仓储、读取、检索、课程生成、代理运行器、语音、审批）
    Capabilities/       CapabilityProfile 能力汇总与降级决策
    Validation/         CourseValidator（含答案自检）、DiagramValidator、SvgProfileValidator
    Grading/            五态判分器、文本归一化、数值与单位换算、数学表达式 AST 与采样引擎
    Scheduling/         Fsrs6Scheduler、BetaMasteryCalculator、DailyPlanScheduler、AdaptiveExerciseSelector
    Chunking/           段落切片器、中文单/双字与公式/希腊字母词法分词器
    Diagrams/           封闭绘图原语布局、防遮挡几何检查与带预算的确定性 SVG 序列化器
    Security/           路径白名单、联网地址来源闸门、三期平台危险动作分类器
  LearnFast.Infrastructure/
    Persistence/        原子 JSON 读写、AES-256-GCM 加密配置、平台安全存储桥接、课程包仓储
    LocalModels/        固定的权重清单、来源、续传、离线导入与完整性检查
    Git/                LibGit2Sharp 快照提交、差异读取与二期三方合并撤销
    Sqlite/             index.sqlite 管理、sqlite-vec 向量表、FTS5 与纯托管倒排回退
    Llm/                LlmEndpoint、五协议流式客户端、AotJson、供应商运行态记忆、FakeChatClient
    Ingest/             IngestWorkerProcessManager、--ingest-worker 子模式入口、PDF/PPTX/图片/字幕抽取、SimdPaddleOCR 队列
    Retrieval/          HybridEmbeddingClient、BGE 本地 ONNX 会话、重排服务、RRF 混合检索实现
    Speech/             桌面 16 kHz 采集、sherpa-onnx 流式/离线识别、TTS 分派与 tts-cache 管理
    Cook/               CookOrchestrator、ReuseKey 计算、预算账本、工具审批协调器
  LearnFast.Agent/
    Harness/            HarnessAgentFactory（精简课程生成与二期改课配置）、MafChatClientAdapter、上下文 75% 裁剪器
    Tools/              ToolRegistry、只读检索/翻页/OCR 工具、submit_* 草稿提交工具、二期改课工具
    Runners/            规划、写作（课/练）、审题、裁判角色运行器及无工具单次提交回退器
    Workflows/          MAF Workflows 阶段编排、大纲人工确认暂停点与 JSON 检查点桥接
  LearnFast.App/
    Program.cs          启动参数路由（--desktop / --ingest-worker / --smoke-test / --software / --devtools）
    Platform/           桌面文件对话框与系统服务注册
  LearnFast.UI/
    Composition/        DesktopAppRuntime 组合根、CoordinatedAppInitializationService、进程内事件总线分发
    State/              各顶层入口的强类型 ViewState 与请求版本号协调
    UI/
      Pages/            Today、Library、CourseHome、IngestReview、CookPanel、Study、Review、Exam、Settings
      Components/       练习答题卡、公式与图表块、引用侧栏、口述麦克风按钮、大纲编辑器
      Watercolor/       8 FPS 整帧水彩动画播放器、内置水彩矢量对象库、函数绘图表面
      Localization/     中日韩英文案映射（AwAUI.Localization）
      Styles/           暖纸/松墨语义色令牌与 app.css
```

### 核心服务接口（Core）

Infrastructure 与 Agent 通过 `LearnFast.Core/Abstractions` 中的接口协作，UI 经 `DesktopAppRuntime` 消费同一批接口：

| 接口 | 实现所在层 | 核心职责与边界约定 |
|---|---|---|
| `ICapabilityProfileProvider` | Infrastructure | 汇总当前配置与本地模型就绪态，产出不可变 `CapabilityProfile` 快照 |
| `ICourseRepository` | Infrastructure | 课程清单、主题文件、资料状态、进度、复习与考试的原子读写及 `schema_version` 守卫 |
| `IIngestService` | Infrastructure | 调度 `--ingest-worker` 子进程完成抽取与 OCR，维护确认状态与原始字节哈希 |
| `ISourcePageOcr` | Infrastructure | 只读复核已保存的页图或选区。不提供确认、替换和保存入口 |
| `IRetrievalService` | Infrastructure | 按课程或跨课程执行词法/向量混合检索与可选重排，返回带定位片段 |
| `ICookOrchestrator` | Infrastructure | 驱动整次课程生成生命周期、并发槽位（收尾优先）、预算账本、复用键跳过与定稿提交 |
| `ICookRoleRunner` | Agent | 执行规划、写课、写练、审题、裁判单次角色任务（工具模式或无工具回退） |
| `IGradingEngine` | Core | 纯函数判分与标准答案自检，永不抛异常，返回五态结论与诊断码 |
| `IFsrsScheduler` | Core | 纯函数 FSRS-6 状态转移、当日队列构建与单步撤销计算（显式传入 `utcNow`） |
| `IMasteryCalculator` | Core | 纯函数更新带遗忘的 `Beta(α, β)`，计算五级掌握度、预期总分与 80% 可信区间 |
| `IDailyPlanService` | Core | 纯函数按可用时长、时间占比上限与考前阶段规则编排跨课程今日清单 |
| `ISpeechRecognizer` / `ITtsService` | Infrastructure | 本地与在线语音识别/合成统一分派、热词注入与音频缓存 |
| `IToolApprovalCoordinator` | Infrastructure | 管理大纲确认与二期文件覆盖的一次性审批令牌、超时拒绝与基线哈希复核 |

## 从启动入口看代码

`Program.cs` 初始化日志并按命令行参数路由运行模式：

| 参数 | 行为 |
|---|---|
| `--desktop`（默认） | 正常启动桌面窗口。`AwAuiDesktopApplication` 读取窗口设置，创建 `DesktopAppRuntime` |
| `--ingest-worker` | 进入无窗口读取与 OCR 子进程模式，只读写 `stdin`/`stdout` JSON-Lines 与指定暂存目录 |
| `--smoke-test` | 主程序执行七项离线自检，覆盖契约、公式与图表、MAF、无头渲染、示例课和课程生成。独立语音进程用同名参数检查原生接口 |
| `--speech-test` | 加载另装权重，对内置测试句执行合成、流式识别和整段转写 |
| `--software` | 强制启用软件光栅渲染后端，用于无 GPU 虚拟机与显卡驱动故障排查 |
| `--trace-frames` | 课程库加载后记录已绘制的页面标识和课程数，切页时再记录 |
| `--trace-timings` | 输出后端、单调时钟、滚动标志，以及构建、样式、布局、绘制、光栅化与总用时。单位毫秒，不记录正文 |

新增服务时在 `DesktopAppRuntime` 这个组合根里核对依赖、后台任务的启动顺序和释放顺序。桌面入口先锁定配置目录，再解析并锁定数据目录。加载课程前先恢复被中断的清除操作。迁移或清空时暂停旧工作区的写入，提交后由 `DesktopWorkspaceHost` 在同一窗口重建组合根与页面。迁移保留旧数据，配置指针原子替换前取消仍使用旧目录。

## 文本模型与请求地址

这一层直接沿用 novelist 的实现。两个项目是同一作者，novelist 以 MITNC-1.0 授权。

| 沿用的部分 | novelist 中的位置 | LearnFast 中的调整 |
|---|---|---|
| 请求地址构造 | `LlmEndpoint` | 不变 |
| 五种协议的非流式与流式客户端 | `StandardChatCompletionClient.*`、`NativeStream` | 不变 |
| 请求体直接写 UTF-8 字节 | `AotJson` | 增加视觉、生图、语音接口的编码 |
| 模型配置的加密保存 | `FileSystemLlmConfigurationService` | 增加增强模型的配置 |
| 模型配置摘要 | `ModelVersion` | 摘要字段加入生成课程所用的能力开关 |
| 工具调用检测 | `StandardChatCompletionClient.Probe` | 不变 |
| 模型选择 | `ModelSelection` | 课程生成和导师可以各自选模型 |

- 协议由用户选择，域名不参与判断。只填主机和端口时，各协议自动补默认前缀。
- 每次请求之前和之后核对模型配置与凭据，发生变化就停止发送。
- 同一供应商键的请求起点错开至少 2 秒。
- 密钥只以密文落盘。密钥摘要只在运行中的任务内比较，不写入进度、日志或事件。
- 新添加的模型默认只能对话。生成课程需要工具调用，用户在设置里检测或手动开启。
- 客户端层按供应商键在进程内记忆两类运行态信息：必须原样回传的签名推理内容，以及该服务端已拒绝过的参数，避免重复失败。
- 模型单价来源依次为：用户填写、供应商目录、带核对日期的内置价格表。查不到单价时记为未知，不记为 0。
- 五种协议客户端沿用 novelist；[V10](06-verification-roadmap-and-acceptance-gates.md#m0-技术验证) 需重点核实 OpenAI 带推理的工具调用必须走 Responses 接口的行为。

## 模型能力协商

`CapabilityProfile`（Core）汇总当前可用的能力。开始生成课程时读取一次，运行中发生变化则暂停并提示。

| 能力 | 来源 | 决定什么 |
|---|---|---|
| 工具调用 | 模型配置，检测或手选 | 走工具模式还是单次提交模式 |
| 结构化输出 | 模型配置 | 用 JSON Schema 约束还是解析 JSON 代码块 |
| 上下文窗口 | 模型配置 | 证据包大小、资料切分粒度 |
| 嵌入可用 | 向量检索配置 | 混合检索还是纯词法检索 |
| 重排可用 | 检索重排配置 | 检索结果是否重排 |
| 本地 OCR 可用 | 发行包的识别引擎及只读服务 | 有工具通道且有可复核页图时，作者可核对已读取的确认文字 |
| 视觉理解可用 | 增强模型配置 | 照片里的公式、手写、图示是否自动转写 |
| 生图可用 | 增强模型配置 | 水彩素材用矢量还是位图 |
| 语音合成可用 | 语音合成配置 | 朗读是否可用，用本地还是在线 |
| 语音识别可用 | 语音识别配置 | 口述输入是否可用，用本地还是在线 |

每一项增强模型都是一张独立的供应商卡片：地址、密钥、模型、开关和同意说明。接口按 OpenAI 兼容协议设计：视觉走多模态消息，生图走 `images/generations`，语音识别走 `audio/transcriptions`，语音合成走 `audio/speech`。各供应商的差异放在预设数据里，不写进代码。各供应商对这些接口的兼容程度列入 [M0 清单](06-verification-roadmap-and-acceptance-gates.md#m0-技术验证)。

## 课程生成流程

### 阶段

```
读取(本地) → 建索引(本地) → 规划(代理) → 用户确认大纲
  → 写作(每个主题一个代理，并发) → 审题(每题一个独立代理) → 有分歧时裁判
  → 装配(本地) → 定稿(写入课程包并建立快照)
```

| 阶段 | 执行者 | 输出 | 检查点粒度 |
|---|---|---|---|
| 读取 | 本地代码 | 已确认的资料页 | 每份资料 |
| 建索引 | 本地代码 | 检索索引 | 每门课 |
| 规划 | Harness 运行实例 | 主题地图和证据位置 | 每门课 |
| 写作 | Harness 运行实例，每个主题拆为「课」与「练」两个独立单元 | 课、题、卡的草稿（任一半失败不影响另一半） | 每个单元 |
| 审题与裁判 | Harness 运行实例，每题一个（只给纯文本题面，选项按种子打乱） | 独立解答与题目指纹。有分歧时附裁决 | 每道题 |
| 装配 | 本地代码 | 去重排序后的课程内容与主题文件 | 每个主题 / 每门课 |
| 定稿 | 本地代码 | `course.json` 清单、`topics/*.json` 和版本快照 | 每次发布 |

### Harness 的用法

沿用 novelist 的 `NovelistHarness`。每个运行实例是一个隔离的 `HarnessAgent`，有自己的历史、工具和预算。

```csharp
new HarnessAgent(client, new HarnessAgentOptions
{
    Name = name,
    HarnessInstructions = instructions,
    ChatOptions = options,
    MaximumIterationsPerRequest = iterations,
    DisableAgentSkillsProvider = true,
    DisableWebSearch = true,
    DisableToolAutoApproval = true,
    DisableFileMemory = true,
    DisableTodoProvider = true,
    DisableAgentModeProvider = true,
    DisableOpenTelemetry = true
});
```

- 工具全部由宿主提供。文件写入和审批留在 LearnFast。
- 负责生成课程的四个角色都关闭 Harness 自带的技能发现、网页搜索、文件记忆、待办、计划模式和自动审批。原因有两条：资料之外的内容无法溯源，网页搜索还会把资料发出去；MAF 官方示例也说明默认配置在首轮有额外的提示词和工具 schema 开销。
- 二期的增量改课是另一套配置：开启计划模式和待办，文件访问限定在课程包目录内，覆盖已有内容走审批协调器。

### IChatClient 的适配

沿用 `MafChatAgentRunner` 的做法：把宿主的流式客户端包成一个 `IChatClient`，MAF 的消息映射为供应商的历史，工具调用通过 `AIFunction` 的子类交回宿主执行。

- 供应商发完整批工具调用、且每个调用都通过校验之后才分发。原生工具支持有限并行执行（上限默认 4），结果按调用顺序回传；单个工具失败不中止回合，错误信息交还模型自纠。
- 模型返回未授权的工具或重复的调用编号时直接报错；被输出长度上限截断的工具调用绝不执行，要求模型分批重发。
- 多主题共享的系统上下文和资料摘要统一前置，以命中供应商的前缀提示缓存。
- **上下文裁剪。** 按保守比例估算已用上下文，超过窗口 75% 时先裁旧的工具结果与长参数，不够再裁整轮；遇「上下文超长」报错则多裁一轮重试一次。
- **结束原因与错误分离。** 正常结束、到达轮次上限（触发一次不带工具的总结）、超时、取消四种状态均不是异常，在结果中单独标明。
- 轮次上限由调用方给定。

### 工具注册表

| 工具 | 作用 | 谁能用 | 是否写入 |
|---|---|---|---|
| `search_sources` | 检索本课已确认资料，返回片段、定位与引用 | 规划、写作、裁判 | 否 |
| `read_page` | 读取指定确认页的文本 | 规划、写作、裁判 | 否 |
| `ocr_page`、`ocr_region` | 在本地复核本角色已读的确认文字，沿用原引用 | 讲解、习题、闪卡作者 | 否 |
| `read_course` | 读取已定稿的课程内容 | 增量改课、导师 | 否 |
| `submit_outline` | 提交主题地图 | 规划 | 写草稿 |
| `submit_lesson`、`submit_exercises`、`submit_cards` | 提交写作结果 | 写作 | 写草稿 |
| `submit_answer` | 提交独立解答 | 审题 | 写草稿 |
| `submit_verdict` | 提交裁决 | 裁判 | 写草稿 |
| `request_changes`、`apply_changes` | 列出并应用课程改动 | 增量改课 | 写课程文件，经审批 |

- 注册表只缓存工具的名称、说明和参数结构。执行时按名称创建工具，并绑定本次课程、运行和审批的上下文。
- 工具白名单由运行器约束。禁止联网，禁止写入课程包以外的路径，禁止递归委派。
- 提交类工具的参数用源生成的 JSON 上下文序列化。
- `CookSourceReader` 按运行建立确认页索引。各角色独立登记读到的证据，共享一个本地 OCR 执行名额。只有逐字包含在确认正文中的整段识别结果才能放入随机围栏并交回模型。失败不返回原图、差异或路径，取消信号向外传播。独立审题只提供 `submit_answer`，无工具通道时也不附资料。

### 宿主校验与修复循环

每次 `submit_*` 都经过 `CourseValidator`（Core）。

| 检查 | 不通过时 |
|---|---|
| 结构与类型 | 退回，列出出错的字段路径 |
| 引用必须指向本次运行检索到的证据编号，并附简短原文摘录（`quote`） | 退回 |
| 答案自检：调用本地判分引擎对标准答案自答一次 | 退回 |
| 内容规则：禁表情符号、近似数据须带容差、提示不得泄露填空答案、跨主题重复题去重 | 退回 |
| 公式能被 LaTeX 解析器接受 | 退回 |
| Mermaid 能被引擎识别并渲染 | 退回 |
| 绘图原语结构合法；兜底直写的 SVG 落在 SVG 子集内，大小和元素数不超限 | 退回 |
| 内容块数、题数、卡数在课程规模的范围内 | 退回 |
| 单个单元的文本长度超过预算 | 退回并说明上限 |

解码前只对有把握的语法偏差做确定性 JSON 规整，不猜测语义。退回时，错误清单作为工具结果交还给模型，模型在同一轮里修正。每个单元的修复轮次有上限（默认 3 轮），到顶后保留已通过校验的部分并标为「待人工处理」，完全没有内容的标为「失败」，不影响其他单元。

单题重新审题沿用 `CookOrchestrator` 的独立作答和分歧裁决，单独记录用量并计入当日预算。盲审看不到原答案、解析、提示或资料。仍有分歧时保留原题。`CourseEditService` 按用户看到的题目指纹生成差异，审批时再核对整份主题基线。更正短答时同步清除旧答案别名和诊断，配对键、选项范围、排序长度、采样点数由原题限定。先学期间允许保存学习进度，涉及主题覆盖的改课和撤销要等生成定稿或明确取消，防止被续跑草稿覆盖。

独立审题和界面共用 `ExerciseDiagram` 的公开图形，去除原始部件名与标签，按目标次序生成中性编号。宿主收到作答后还原对应关系。预测只提供公开横坐标和已声明的纵轴范围。更正答案不得使旧提示直接泄露新短答。讲解、出题和复核的提示更新为 `0.1.0-p6`，规划与闪卡的复用键仍用 `0.1.0-p5`，避免无关改动重置已编辑的大纲。

### 无工具调用模型

模型不支持工具调用时，同一个角色改走单次提交或受限文本协议。

1. 宿主按主题预先检索，组好证据包。
2. 提示词附上输出格式和证据清单。
3. 模型一次性返回 JSON（或文本协议工具块），宿主解析后跑同一套校验；JSON 不完整或被截断的调用绝不执行，只报告格式问题。
4. 校验不过时带着错误清单再请求，同样有次数上限。

这条路径的检索质量低于工具模式，因为模型不能主动翻页，所以证据包默认取得更大。

### 工作流、检查点与复用

新课在首次规划前使用同一运行号保存[读取检查记录](05-data-contracts-and-engineering-standards.md#课程生成任务)。`MaterialDraft` 等所有资料写入后才准备入口，界面接收时原子发布。提前取消仍由读取会话清理。给已有课程追加录音继续使用独立的临时目录。

`CourseDraftSession` 在界面线程捕获资料引用、原页号、规模和大纲手稿。每次校对以新的资料记录替换旧记录，后台队列按序保存变化的资料和大纲。两处编辑使用同一份运行记录，按实际写入顺序推进版本。关闭窗口时等待本地写入完成，写入任务不等待界面回调。恢复在后台单独加载选中的运行，切页会使迟到的恢复结果失效。

`CookRunSnapshot.CancelAsync` 在本地结束已接管的任务。课程库保留展示时的主文件摘要，编辑中的会话等待已有写入完成。持有课程写入权并核对所选版本后才提交终态。此操作无须重新打开原件、恢复账本或调用模型。`CookEventLog` 为生成、恢复和结束串行分配事件序号，追加到磁盘后依序通知界面。

`SourceReviewStore` 与 `CookOrchestrator` 共用 `CourseMutation`。保存前检查整批资料主清单，替换各文件时再次核对基线摘要，最后提交新修订号。首次规划等待保存并复核全部资料，原件变动会撤销对应确认。编排器核对修订号后先写入 `running`，再发出首条事件。中断后从生成进度继续，旧的检查会话不再拥有写入权。

`SourceFileVersions` 记录各份资料交给界面时的实际文件摘要。重开时从同一次读取中取得摘要和内容，原件失效会撤销内存中的确认，摘要仍取自撤销前的文件。批准和重新规划都在课程写锁内复核原件、资料主文件和界面快照。资料发生改变时须先重新规划，旧窗口不能通过再次保存覆盖较新的内容。

- **工作流与检查点实测约束（MAF 1.29.0）。** `StreamingRun.WatchStreamAsync` 默认 `blockOnPendingRequest: true`，在 `RequestPort` 暂停点若不由当前循环直接响应，须传 `blockOnPendingRequest: false` 以便先释放流等待 UI 确认；`FileSystemJsonCheckpointStore` 在 Windows 上持有 `index.jsonl` 打开句柄，须以 `using` 显式释放（见 `CookSmokeWorkflow.CheckpointScope`）；`HarnessAgentOptions.DisableCompaction` 当前标记为实验诊断 `MAAI001`，已在工厂处局部抑制并注明移除条件。
- 阶段之间用 MAF Workflows 串接。大纲确认用工作流的「请求人工输入」事件暂停，等用户在界面上确认后继续。
- 检查点用 `CheckpointManager.CreateJson` 加文件存储，写进课程包的 `runs/<runId>/`。模型运行期间不持有 SQLite 写事务。
- 每个单元的结果带一个确定性复用键，按以下字段规范化拼接后计算 `SHA-256`：
  `ReuseKey = SHA-256(algorithm_version | prompt_version | role | model_version_digest | reasoning_effort | capability_flags | sorted_input_hashes)`
  其中规划单元的输入哈希取全部已确认资料页的确认指纹；写作单元取大纲中该主题条目哈希与关联证据片段哈希；审题单元取题目规范化指纹。上游任何一项变化只触发受影响单元重算，其余单元直接沿用。
- 同一门课同时只允许一个课程生成任务。

### 并发、预算与事件

- **并发与调度。** 写作按主题并发，上限默认 3，可调；审题按题并发。**收尾工作（审题、裁判、修复）优先占位**，排在启动新主题写作之前，已通过校验与复核的主题先标为「可先学」。同一供应商键的请求起点错开。
- **限流与失败停机。** 短暂的 429 在阈值与任务期限内退避重试；超过阈值，或遇到额度用完、余额不足、密钥缺失、断网时，整次运行暂停等待续跑，不逐单元空重试。
- **预算。** 每个运行实例有轮次上限和单次输出上限。整个运行有 Token 与金额上限，另可设可选的全局每日金额上限；失败和取消的调用同样记账，未知单价记为未知而非 0。到顶时暂停并发出事件。
- **事件。** 工作流的 `WorkflowEvent` 流和各运行实例的流式更新合成为课程生成事件，经进程内事件总线分发，频道见 [05 · 事件与审批](05-data-contracts-and-engineering-standards.md#事件与审批)。同一运行内的代理事件按序号递增，并行的主题用 `RunKey` 区分。事件日志写到 `runs/<runId>/events.jsonl`，用来重放课程生成进度页和排错。

## 检索：嵌入与重排

契约和实现沿用 novelist。

### 契约

| 类型 | 作用 |
|---|---|
| `IEmbeddingClient` | `EmbedAsync(inputs, options)`，返回模型、维度和向量 |
| `EmbeddingRequestOptions` | 供应商键、端点、密钥、模型、维度、本地模型路径、序列上限、是否归一化、输入类型 |
| `IRerankService` | 读取与保存配置、测试、下载、`ScoreAsync(query, documents)` |
| `RerankConfigPayload` | 模式、候选数、返回数、超时、模型目录、端点、模型、密钥、在线同意 |
| `IRetrievalService` | LearnFast 新增。按课程做混合检索，返回带定位的片段 |

### 模型

| 用途 | 本地 | 在线 |
|---|---|---|
| 嵌入 | BGE Small zh v1.5，INT8，512 维，`[CLS]` 池化，序列上限 512，查询加指令前缀。权重与词表另装 | OpenAI 兼容的 embeddings 接口，需单独同意 |
| 重排 | BGE Reranker Base，INT8。显式安装，复用 ONNX 会话 | Cohere 格式与百炼兼容接口，需要单独同意 |

- `HybridEmbeddingClient` 按 `provider_type` 在本地与在线之间分派。
- `LocalModelPackage` 固定下载源和摘要。BGE、Zipformer 与 SenseVoice 使用 ModelScope 固定修订，Silero 与 Kokoro 使用 sherpa-onnx 的 GitHub 附件。仅用户发起安装或导入时写入数据目录，普通检索不触发下载。见[本地模型报告](../verification/local-models-report.md)。
- 推理用 ONNX Runtime，分词用 `Microsoft.ML.Tokenizers`。
- 逻辑处理器超过 12 个时，内置嵌入模型的算子线程数限制为 6。应用关闭时先停后台工作，再释放模型。

### 索引

- 每门课一个 `index.sqlite`，随课程包走。
- 片段按「资料页 → 段落」切分，带上标题路径和定位。本地 BGE 的片段上限 480 个字符，在线模型 1800 个字符。切片器的版本写进索引状态。
| 索引里有片段表、词法表和 sqlite-vec 向量表。词法检索优先用 FTS5，随包的 SQLite 没有启用 FTS5 时在 Core 里自写倒排索引。词法分词统一做大小写与重音归一化，数字与公式整体成词、希腊字母按名；中文按单字切分，无空格查询用双字兜底，并支持短语和前缀匹配。（M0 V9 实测：`Microsoft.Data.Sqlite 11.0.1` 已启用 FTS5，`sqlite-vec 0.1.7-alpha.2.1` 的 `vec0.dll` 可正常加载与召回。） |
- 模型、维度或切片器版本变化后需要重建。发布索引时把片段、向量和状态放在同一个事务里，失败则回滚。
- 建索引期间课程内容变化时，保留旧索引并报告冲突。

### 检索流程

```
查询 → 词法检索 ──┐
     → 向量检索 ──┴→ 倒数排名融合 → 取前 N（默认 30）→ 重排 → 返回前 K
```

| 情况 | 行为 |
|---|---|
| 嵌入可用，重排开启 | 混合检索后重排 |
| 嵌入可用，重排关闭或失败 | 混合检索，按融合分返回 |
| 嵌入不可用 | 只做词法检索 |
| 检索完全不可用 | 写作退回按资料页顺序分页阅读 |

- 重排分数不写入索引。重排失败或超时按原顺序返回。原文始终来自本地片段。
- 返回数 K：写作证据 8，导师回答 5，搜索按用户需要。候选数与返回数的可填范围沿用 novelist：候选 2 到 40，返回 1 到 20 且不超过候选数。

### 使用点

| 场景 | 检索范围 | 用途 |
|---|---|---|
| 课程规划与写作 | 已确认的资料页 | 组证据包，供写作时引用 |
| 审题与裁判 | 已确认的资料页 | 独立解题时查资料，裁决时找依据 |
| 导师对话 | 资料页加课程内容 | 回答并带引用 |
| 全局搜索 | 当前课程或全部课程 | 找片段 |
| 去重 | 本次生成的题和卡 | 向量余弦相似度，没有嵌入时用词法相似度 |
| 错题归因 | 已有的题 | 找相似的错题 |

## 读取

| 格式 | 读取方式 | 依赖 | AOT 风险 |
|---|---|---|---|
| PDF | PDFium 抽取文字和坐标，重排阅读顺序并处理重复页眉页脚。按页渲染与释放像素缓冲，缺少文字层时接入本地 OCR | `bblanchon.PDFium.Linux 162.0.8230` | Linux x64 已验证，见 [200 页对照](../verification/linux-development-2026-12-28.md#资料课程与本地模型) |
| PPTX、DOCX | 受限 ZIP 读取加自写容错 XML 解析（禁 DTD 与实体展开，不依赖 Open XML SDK） | 无 | 无 |
| JPEG、PNG、WebP | 解码成 BGR24 交给 OCR | `Sdcb.SimdCodecs` 或 `AwAUI.Imaging` | 无 |
| 字幕 | 解析 `.srt` 与 `.vtt` | 自写 | 无 |
| 网页 | 抓取后受限解析抽取正文，不执行脚本、不加载外部资源 | 自写 | 无 |

- **进程隔离。** Linux 桌面使用同一可执行文件的 `--ingest-worker` 子模式，通过标准输入输出传输 JSON-Lines。子进程只读取原件快照、执行 OCR 并写暂存图。主进程独占课程包和 SQLite 写入。无头测试也可注入进程内执行器。
- **待 OCR 标记。** 扫描页无法抽取文本或本地 OCR 引擎不可用时，标记为 `pending_ocr`（「待 OCR」），不静默跳过。

### 子进程通信协议（`--ingest-worker`）

- **通道约定。** 父子进程经 UTF-8 无 BOM 的 `stdin`/`stdout` 传输单行 JSON 帧；`stderr` 仅用于输出诊断日志，不混入业务载荷。
- **消息帧种类。** 请求帧含 `hello`（版本与模型目录握手）、`ingest_source`（解析整份资料）、`ocr_region`（重识别单页或局部框）、`cancel`（取消指定 `job_id`）；响应帧含 `progress`（单调不回退的页进度）、`result`（抽取的页结构与暂存图相对路径）、`error`（结构化错误码与可恢复标记）。
- **暂存目录沙箱。** 页图与图示裁剪图只允许写入主进程为本次任务分配的 `runs/tmp-ingest/<jobId>/` 目录；主进程校验文件大小、图像头与路径合法性后，再原子移入 `Courses/<courseId>/sources/<sourceId>/` 并更新 `source.json`。
- **超时与崩溃恢复。** 桌面从启动到首个有效进度、相邻进度以及最后一页到结果的等待默认各限两分钟。只有当前任务、总页数不变且页码前进的进度才能续期。图片的第 0 页表示开始解码。子进程崩溃或超时时清理暂存目录，下一份资料使用新进程。用户取消优先于故障记录，不提交迟到结果。进程内执行器也逐条消费响应，在下一次写出时检查取消，不能强制中断正在执行的原生调用。两种执行方式均向调用方传播进度回调自身的异常，避免误报为资料读取失败。

### OCR 链路

```
页图 → 方向检测和校正 → 照片模式可展平 → 文字行 OCR
                                         ├→ 快速模式遇到并排正文时校正分栏顺序
                                         └→ 文档和照片模式分析版面、表格、公式区和图示区
```

| 项 | 约定 |
|---|---|
| 包 | `Sdcb.SimdPaddleOCR` 3.0.0，以及 ChineseV6Tiny、ChineseV6Small、ChineseV6Medium、DocLayoutV4、TableStructure、DocumentOrientation、DocumentUnwarping |
| 模型档位 | 默认 Small，可选 Tiny 或 Medium。新配置只应用于后续读取和主动重识别，不改变既有页图和校对坐标 |
| 阅读顺序 | [`OcrReadingOrder`](../../src/LearnFast.Core/Chunking/OcrReadingOrder.cs) 用实际像素比例排除短编号。至少三行并排正文共享竖向间隙时，快速模式也按 DocLayoutV4 的区域排列文字行。只调整顺序，完整保留行框和文字。行内置信度不能判断是否串栏 |
| GPU | `OcrBackend.Auto`。有可用的 Vulkan 或 Metal 设备就用，否则留在 CPU。注：`Sdcb.SimdPaddleOCR 3.0.0` 包描述注明 Vulkan/Metal GPU 后端为 `.NET 10 only`，`.NET 11` 下默认按 CPU 路径规划（待实机验证） |
| 线程 | OCR 是计算密集任务，放进单独的工作队列，不与界面线程和嵌入推理抢核 |
| 纠错 | OCR 结果连同课程主题交给文本模型纠错。只改字词，不改行数和顺序。改动在读取检查里高亮 |

作者公布的同机数据（5800X，每张图）：Tiny 40 毫秒，字符错误率 2.62%；Small 99 毫秒，0.58%；Medium 437 毫秒，0.31%。

## 渲染

| 内容 | 引擎 | 说明 |
|---|---|---|
| 正文 | `AwAUI.Arc.StreamMark` | 流式 Markdown。自带的残缺语法补全也适合导师对话 |
| 公式 | `AwAUI.Arc.StreamMark.RaTeX` | 托管层加原生库 `ratex_ffi.dll`（M0 V3 实测：上游 `RaTeX 1.0.0` 包自带 `win-x64` 原生库与完整 MIT/OFL 许可，且 `StreamMark.RaTeX.RaTeXEngine` 可直接命中渲染 5 类核心公式） |
| 桌面入口 | `AwAUI.Desktop.App` | 统一打包 Windows/macOS/Linux 后端并按目标 RID 裁剪；默认自动检测平台，无需调用已过时的 `UsePlatformDetect()` |
| 示意图 | `AwAUI.Arc.StreamMark.Mermaid` | 24 种图。`StreamMark.Mermaid.MermaidRenderer.RenderSvg` 直接得到 SVG（注意命名空间为 `StreamMark.Mermaid`） |
| 封面与插画 | `AwAUI.Svg` | 解析后录制成 `DisplayList` 缓存 |
| 水彩动画 | `DrawingSurface` 加 Arc 弹簧引擎 | 自绘播放器，逐层合成 SVG |
| 函数图像 | 本地求值，自写 SVG 生成器 | 表达式解析器与判分共用 |
| 资料页 | `AwAUI.Arc.Pdf` 的 `PdfViewer` | 后端是可插拔的 `IPdfBackend`，PDFium 后端需要自己接 |
| 对话 | `AwAUI.Arc.Chat` | `ChatThread` 与 `ChatComposer` |
| 代理运行面板 | `AwAUI.Arc.Special.Ai.Agents` | `AgentPlan`、`AgentTimeline`、`ToolCall` |

### 封闭绘图原语

课程内的图形来源分两层：**默认优先使用内置水彩对象库与封闭绘图原语（JSON 结构）**，只有库外对象才退回由文本模型生成受限 SVG。两者的最终分工在 [V11、V12](06-verification-roadmap-and-acceptance-gates.md#m0-技术验证) 做对照小样后确定。

- **封闭绘图原语（主路径）。** 模型只提供概念、对象名、数值与关系，不写代码或 XML。原语集合闭合（线条、箭头、矩形、圆、椭圆、弧、折线、多边形、曲线、坐标轴、网格、对象、刻度与标注等），样式分干净与手绘，填色分实色与水彩叠层；排版、防遮挡检查和渲染全在本地确定性完成。
- **导出管线。** 导出 SVG/PNG 时始终从封闭渲染结构按字节、原语数和路径段预算序列化，**不对任意 XML 做字符串清洗**。
- **图上标记（二期预留）。** 图形内有语义的部件遵守统一命名约定，用户圈画标记后可翻译为文字描述交给纯文本基线模型。

### SVG 子集

作为库外对象的兜底路径，AwAUI.Svg 支持的范围决定了文本模型可以生成什么。`SvgProfileValidator`（Core）在内容写入课程包之前校验。

| 允许 | 禁止 |
|---|---|
| `svg`、`g`、`defs`、`symbol`、`use` | `script`、事件属性、外部链接 |
| `path`、`rect`、`circle`、`ellipse`、`line`、`polyline`、`polygon` | `text`、`filter`、`mask`、`pattern`、`marker` |
| 线性与径向渐变、`clipPath`、透明度、填充规则、描边属性、`transform` | 外部位图。位图只能经解析选项里的 `ImageResolver` 提供 |
| 表现属性、`style` 属性、最小范围的 `<style>` | |

- 上限沿用 `SvgParseOptions` 的默认值：输入长度、嵌套深度、元素数、属性数和路径段数。
- 文字不画在 SVG 里。旁白和标签由播放器用文本组件叠加，保证字体一致并可以本地化。
- 水彩效果靠多层半透明色块和径向渐变，不依赖滤镜。
- 校验不通过的 SVG 不落盘，退回内置素材，并在课程生成进度页提示。

### 水彩动画播放器

1. 规格里的每个素材解析成 `SvgDocument` 或封闭原语渲染树，按固有尺寸录制成 `DisplayList`。位图素材解码后缓存。
2. 播放器使用**整帧可算的整数帧时钟**（每秒 8 帧），任意帧可直接算出，不依赖前序帧状态，因此拖动进度条、回退与正播画面完全一致。每幕停留时长按语言与旁白长度公式计算并设 `[2.5, 14]` 秒上下限（见 [03 · 水彩动画](03-ux-and-watercolor-course.md#水彩动画)），开启朗读时跟随音频长度。
3. 每幕各图层按帧号依次晕开，焦点对象按动作词做变换。每个手绘对象预生成 3 至 4 份轻微不同的扰动描边，按固定帧步周期切换。
4. 画面用 `DrawingSurface` 绘制，只在时钟前进时重画，离屏时暂停。
5. 减少动效开启时，直接渲染各幕完成态，由用户手动切换。

### 从规格到 SVG

| 规格 | 生成方式 |
|---|---|
| Mermaid | 文本模型写源码，Arc 引擎排版 |
| 函数图像 | 本地对表达式采样，按坐标轴范围生成路径 |
| 示意对象 | 内置库，或文本模型直接写 SVG |
| 封面 | 程序按课程名的哈希选母题、配色和构图，叠上水彩底纹 |

## 语音识别

口述输入的基线是本地语音识别，不依赖任何在线服务。

| 项 | 约定 |
|---|---|
| 接口 | `ISpeechRecognizer`。`StreamAsync(audioStream)` 边收音边返回中间结果和最终结果。`TranscribeAsync(file)` 整段转写并带时间戳 |
| 本地引擎 | 独立的 `speech/LearnFast.SpeechWorker` 使用 sherpa-onnx。Zipformer 做实时预览，SenseVoice 做整段确认和文件转写。宿主用独立版本的 ONNX Runtime 运行可选的 Silero VAD |
| 在线引擎 | 兼容 `audio/transcriptions`。在线口述和文件转写分别同意。录音结束时复核配置与授权，空录音和数字静音不上传 |
| 收音 | Linux 用 ALSA 的 `arecord`，Windows 用 `waveIn`。只有主动开始录音才打开设备。采样格式见 [`SpeechPcmFormat`](../../src/LearnFast.Contracts/App/SpeechPcmFormat.cs)，16 kHz 单声道小端 PCM16，预览每帧 100 ms。试录最长 8 秒，口述最长 60 秒 |
| 语言与回退 | 普通话、英语需要 SenseVoice。自动检测的「准确优先」在已安装时使用整段确认，确认失败或无有效文字时可回退已结束的预览片段。已判定无人声、采集失败或取消时丢弃预览。「速度优先」和未安装确认模型的自动模式只使用 Zipformer |
| 输入边界 | [`DictationTranscript`](../../src/LearnFast.Infrastructure/Speech/DictationTranscript.cs) 在确认进程正常退出后才交付最终片段。试录与口述共用合并逻辑。停止设备后可取消识别。只有原输入框、页、题目及编辑版本均未变化时才可落字 |
| 音量与静音 | 仅对 Zipformer 浮点缓冲按累计峰值提高音量，最高增益 64 倍，目标半幅。整段识别每 25 秒分块，数字静音跳过推理。有 Silero 时，把未检出任何人声的块替换为等长静音。模型不可用或推理失败时保留原音。原件、时间戳与在线输入不受过滤影响 |
| 文件 | WAV 直接解析 PCM16 和 IEEE Float32 单声道或双声道，先混音再限幅，拒绝非有限值。Linux 压缩音视频由系统 FFmpeg 通过管道解码，长文件按块转写 |
| 术语与格式 | 结束后在本机按课程术语表替换别名，按输入用途整理标点和格式。导师或改课消息只有在用户主动校对时，才把这次口述文字和选定术语交给文本模型。可以撤销 |
| 生命周期 | 模型由用户按需安装并验摘要。首个非空预览交付后，资源充足时才提前为本次录音加载确认进程。资源受限时等预览结束再启动。取消、退出枚举和正常结束均释放进程，短录音副本只保留在内存中 |

[`SpeechInferenceBudget`](../../src/LearnFast.Infrastructure/Speech/SpeechInferenceBudget.cs) 限制离线识别和朗读的并行度。最多使用四个线程，单核机器至少使用一个。预加载要求至少四个逻辑核、4 GiB 运行时可用内存上限，并检查上次 GC 报告的内存负载与高压线之间还有至少 1 GiB 余量。这是调度估算，桌面和系统实际占用可能继续变化。自动口述的偏好与缺省值见 [05](05-data-contracts-and-engineering-standards.md)。

## 语音合成

朗读的基线是本地语音合成，不依赖任何在线服务。

| 项 | 约定 |
|---|---|
| 接口 | `ITtsService.SynthesizeAsync(text, voice, speed)` 返回音频流。实现按 `provider_type` 在本地与在线之间分派，做法与 `HybridEmbeddingClient` 相同 |
| 本地引擎 | 使用 sherpa-onnx 的 Kokoro，复用独立语音进程。模型与音色需单独安装 |
| 在线引擎 | OpenAI 兼容的 `audio/speech` 接口，需要单独同意 |
| 播放 | `DesktopAudio` 在 Linux 使用 ALSA 的 `aplay`，Windows 使用 `PlaySound`。当前语句播放时本地最多预取下一句，在线等播放端实际请求下一句才提交 |
| 文本预处理 | 本地按句切分。数字、单位和符号按规则读出。公式块在写作阶段由文本模型附带一份读法，没有读法的公式不朗读 |
| 水彩动画 | 旁白逐幕合成。开启朗读时，每幕的停留时长跟随音频的长度 |
| 缓存 | 生成的音频按引擎、音色、语速和文本的哈希缓存在数据目录的 `tts-cache/`，不进导出包 |
| 进程与缓存 | [`NarrateAsync`](../../src/LearnFast.Infrastructure/Speech/TtsService.Narration.cs) 按顺序交付音频流，推进到下一段时释放上一段。多段本地朗读仅在首次未命中缓存时启动 Kokoro。[`NarrationProtocol`](../../src/LearnFast.Contracts/App/NarrationProtocol.cs) 定义单行 Base64 请求和按 RIFF 长度分隔的 WAV 回复。停止播放时取消尚未交付的预取。配置改变时结束原会话 |

- KokoroSharp 依赖 NumSharp、NAudio 和 Silk.NET。M0 V5 探针还发现三方 `onnxruntime.dll` 版本冲突：`KokoroSharp.CPU 0.8.5` 带 `1.22.0` + `soft_oal.dll`，`sherpa-onnx 2.0.4` 带 `1.28.2`，而 BGE 检索拟用 `1.32.0`。因此默认优先使用 `sherpa-onnx` 统一承担语音识别与合成，避免混装冲突（Linux 真实权重推理已验证，听感待核对）。
- Qwen3-TTS 的中文效果更好，但模型约 5.5 GB，只作为可选下载，不随包分发。

## 判分与调度

判分、掌握度、今日计划调度和 FSRS 都在 Core 里，是纯逻辑，不调用模型，且时钟一律作为显式参数传入以保证确定性与可测性。

- **判分结果五态。** 判分从不抛异常，得分恒在 `[0, 1]` 之间。结论为 `Correct`（正确）、`Incorrect`（错误）、`Partial`（部分正确）、`FormatError`（格式没看懂，**不计作错误尝试**）、`WrongForm`（值正确但形式不符要求）。

| 题型 | 判分规则 |
|---|---|
| 单选、判断 | 选项编号相等 |
| 多选 | 选项集合相等。漏选和错选都算错，反馈里分别指出 |
| 短答填空 | 归一化后比较：去首尾空白、统一全半角和大小写、合并空白、接受预设同义写法。语言课程严格计重音、冠词与拼写，「差一点」判 0 分并仅提示检查项而不泄答案 |
| 数值 | 解析数值与单位，按相对容差（仅答案恰好为 0 时用极小绝对容差）。单位换算按题面给的单位表 |
| 数学表达式 | 归一化后比较结构。结构不同时在定义域内多点采样比较数值（阶乘、组合、gcd 等仅取整数）；全部一致才算等价。M0 必须配反例回归集 |
| 排序、匹配、图上标注 | 按位置或对应关系计部分分。题面和判分共用 `GradingEngine` 的字段约束，配对键不区分大小写 |
| 预测曲线 | 比较每个采样点的纵坐标，按容差内的点数占比计分。数量不符、空项及非有限值按格式问题处理 |
| 开放题 | `OpenEndedGradingService` 解析逐项分值与理由。`RubricScoring` 按原题细则校验编号、范围和完整性，计算原始分之和与总分上限之比。默认单次评分，复评取整份评分的中位数，偶数份取居中两份的逐项平均。最高与最低得分率相差超过 0.25 时，裁判仅接收题目、细则、作答和初评分数，按相同规则独立重评 |

- **数学引擎防护。** 表达式解析器与函数图像共用，支持分数、根式、幂、常用函数、希腊字母和 π，对嵌套深度和输入长度设上限防恶意输入。
- **参数化练习模板（二期预留）。** 题目可由带占位符与固定种子的模板生成，同一种子稳定重现同一道题，不调用模型。
- **FSRS-6。** 采用 FSRS-6 算法，用 FSRS-6 官方向量对拍（勿混用旧版 FSRS-4.5 的向量）。四档评分，每日新卡上限可调。
- **模拟考。** `ExamPlanner` 为预览与开考提供同一份题序和分值。`CourseWorkspace` 优先恢复仍在作答或评分的试卷，历史列表只常驻摘要。`ExamSessionState` 按开考快照计分，`ExamScoring` 从交卷结果恢复报告。改课后仅重练和专项练习使用新题库。`LearningSnapshot.CanSaveOver` 拒绝倒退计时和覆盖已交卷的记录。
- **掌握度模型（带遗忘的 Beta 分布）。** 每个主题维护 `Beta(α, β)`，从 `Beta(1, 1)` 起步；旧证据按半衰期衰减回先验。每次作答按难度、提示、作答时间与场景加权（考试权重高于课内练习；闪卡评分权重封顶，避免只刷卡虚高掌握度）。输出五级掌握度（未接触、学习中、练习中、稳固、掌握），并按主题考试权重汇总预期分数与 80% 可信区间。
- **今日计划调度。** 按「每分钟期望提分 = 权重 × (1 − 掌握度) ÷ 预计分钟」排序（解锁先修主题加权），总时长不超过每日可用时间。顺序与上限：到期复习（≤40%）→ 到期错题（≤30%）→ 冷启动无数据时先做诊断 → 距考试 3–7 天且覆盖足够时推荐模拟考 → 剩余时间排高提分主题 → 距考试 ≤2 天聚焦复习、错题与公式表。跨课程先排考试最近者，再在课程间交替。
- **练习选题与引导学习。** 练习选题瞄准约 75% 预计答对概率（答对升难度、答错降难度，避开近期已做题）。分步引导模式下，每个概念需两次独立首答正确才算掌握；答错、用提示或看解答后换题再讲。

## 版本历史

- 用 LibGit2Sharp 管理每门课的本地历史，仓库在课程包目录下的 `.git`。
- 每次定稿和每次增量改课各提交一次。提交信息写明改动的来源：课程生成、增量改课或手动编辑。
- 历史只读浏览，逐块显示差异。回滚生成一次新的提交，不改写历史。
- 二期增量改课的自动修改支持按内容哈希做三方合并撤销：用户后续修改不冲突则保留，冲突处以用户为准并提示；撤销中途中断时下次启动回滚到底。用户手动进度不进入变更历史。
- 导出 `.lfpack` 时不带 `.git`。

## Linux 桌面边界

- `LinuxRendering` 在 AwAUI 初始化前设置 X11 软件帧的提交方式。AwAUI.X11 0.3.27–0.3.29 下默认禁用单缓冲的 MIT-SHM，避免服务端读帧时缓冲已被复用。无 DRI3 的纯 X11 主动选择软件模式。Wayland 保留原生渲染，`WaylandTextInputRegistration` 在窗口获得焦点前完成输入对象注册，使首次点入文本框就可组字。上游修复后分别复测连续画面和首次组字，再移除临时处理。
- Linux 主窗口选择软件后端后，[SoftwareRasterPolicy](../../src/LearnFast.App/Platform/SoftwareRasterPolicy.cs) 按实际帧缓冲面积计算绘制线程上限。每 4 MiB RGBA 像素分配一个线程，向上取整，最多使用 8 个线程和三分之二的逻辑核。计算结果不超过 4 时保持或恢复 AwAUI 自动调度。显式线程设置与 GPU 路径不受影响。
- `MainPage` 在实际布局后的帧末调用 [ScrollFrameSync](../../src/LearnFast.UI/UI/Styles/ScrollFrameSync.cs)，仅在滚动容器集合变化时更新订阅。水平和垂直偏移直接触发一次合并的布局回调，使纯合成帧也能应用位移。页面卸载时释放订阅。
- 三种导航布局共用主工作区。[WorkspaceScroll](../../src/LearnFast.UI/UI/Styles/WorkspaceScroll.cs) 在同页刷新时保留滚动控制器，切页时换用显式归零的控制器，隔离上一页未结束的惯性。开启动效时，普通纵向滚轮的下一个刻度按界面时钟补算前一段的位移，再累加到目标值。AwAUI 负责缓动曲线和后续绘制。其他操作打断后旧目标失效。精确像素输入、带手势相位或修饰键的事件、横向滚动和嵌套列表保留框架的路由。减弱或关闭动效时，`MainPage` 临时禁用宿主平滑滚动，恢复全部动效或卸载时还原宿主原有的设置。
- [Linux x64 桌面工程](../../src/LearnFast.App/LearnFast.App.csproj)在 Debug 下默认关闭动态 PGO，减轻第一次连续滚动期间软件绘制的预热开销。保留分层编译，允许 `-p:TieredPGO=true` 覆盖。Release、NativeAOT 和其他平台不使用此默认值。升级运行时后按[开发版验证记录](../verification/linux-development-2026-12-28.md#第三轮定位与对照)复测。
- Linux 根样式使用 `system-ui, sans-serif`，由系统匹配字体和补齐缺字，避免首次排版中日韩长表单时反复查询不存在的字体族。文本模型、检索和语音设置按编辑草稿标识输入区，重绘只更新操作回调。切换语言保留编辑焦点、光标和滚动位置，切换草稿时重新绑定输入区。
- `DesktopWorkspaceHost` 在 Linux 关闭实时背景模糊，实际渲染后端决定软件模式。[WatercolorAtmosphereBackdrop](../../src/LearnFast.UI/UI/Illustrations/WatercolorAtmosphereBackdrop.Paper.cs) 按窗口比例缓存长边 512 像素的纸面。GPU 用最近邻采样，软件模式由同一底图生成至多 128 条横向色带。只对部分有动效的复合渐变和细枝预绘透明位图，按显示缩放重建，最高 2 倍。缓存随组件释放。整页过渡仅平移，课内步骤和卡片使用局部过渡。
- 课程库、课程会话、Git 差异与生成前的资料准备在后台执行，界面只接收当前操作的结果。进度和导师回复合并刷新，可见区域之外的资料行按需挂载。
- `BuildVisualCapabilities` 只解析已保存的视觉与生图授权，页面重建不探测本地语音和向量目录。课程及导师任务在此基础上补齐完整能力快照。
- 默认使用 XDG 配置与数据目录。配置加密所用密钥由 `LinuxSecretServiceKeyProvider` 经 libsecret 存取，钥匙串故障时不写明文密钥。文件选择使用 Zenity。
- `DesktopSchoolBrowser` 检查学校站点与解析地址，仅向 `xdg-open` 传递 HTTPS 站点根地址。登录、跳转和下载由系统浏览器负责，选中文件按 `LmsMaterialReader` 的格式与 64 MiB 限制复制到本次读取目录。
- `DesktopAudio` 通过 ALSA 录放音。压缩媒体由系统 FFmpeg 从管道解码。宿主只从安装目录启动 `speech/LearnFast.SpeechWorker`，语音与检索各自加载独立版本的 ONNX Runtime。
- `DesktopAppRuntime` 把 `FormulaView.CanRender` 注入课程校验器，学习页与课程生成流程共享 Arc RaTeX 排版。旧课包公式可回退为文本。减少动效时水彩时钟使用本幕最后一帧，保留图形的目标角度。

## NativeAOT 发布

| 项 | 约定 |
|---|---|
| 工程 | 产品工程启用 `IsAotCompatible`。主程序与独立语音进程在 Release linux-x64 和 win-x64 下默认 `PublishAot` |
| JSON | 每层使用源生成的 `JsonSerializerContext`，新类型必须注册实际使用的输入、输出和集合 |
| 指令集 | Linux x64 核心包不强制 AVX2，Windows 默认设置 `IlcInstructionSet=avx2` |
| 全球化 | 关闭 `InvariantGlobalization`，中文按系统规则排序和格式化 |
| 原生库 | Linux 主目录包括 ONNX Runtime、SQLite、sqlite-vec、libgit2、`libratex_ffi.so` 与 PDFium。保留整个 `speech/` 子目录 |
| 检查 | 禁止 IL 裁剪与动态代码告警。Linux 包校验 ELF64 x86-64、执行位、文件白名单、许可和逐文件 SHA-256 |

### 分包

Linux 主归档含两个 NativeAOT 程序、对应运行库和内置 OCR 模型。BGE、Silero、Kokoro、Zipformer 与 SenseVoice 权重单独安装。目录结构与来源见[本地模型报告](../verification/local-models-report.md)。未启用向量与重排时仍可使用词法检索。

## 测试策略

| 层 | 放什么 | 替身 |
|---|---|---|
| `LearnFast.Tests` | 判分、表达式等价、FSRS 对拍、课程校验器、SVG 子集校验、切片器、请求地址与 JSON 编码 | 无 |
| `LearnFast.IntegrationTests` | 文件、SQLite、Git、检查点与续跑、预算、审批、读取、检索，以及模拟模型驱动的全流程 | `FakeChatClient`、假嵌入、假重排、假生图、假语音合成 |
| 无头界面测试 | `AwAUI.Headless` 渲染学习页、课程生成进度页和读取检查，核对中文显示、空态和失败反馈。水彩动画的关键帧做基准图比对 | 回放录制的课程生成事件 |

- `FakeChatClient` 是脚本化的 `IChatClient`，按角色返回预置的真实工具调用序列和提交内容，并支持配置延迟以测流式竞态。设置环境变量 `LEARNFAST_FAKE_AI=1` 后，整个应用在演示和自检时都使用它。
- 基线回归：关掉全部增强模型和向量模型，只用 `FakeChatClient` 跑通一期全部功能，见 [G7](06-verification-roadmap-and-acceptance-gates.md#验收闸门)。
- 视觉回归：关键帧基准图比对之外，补充不依赖内部状态的性质断言（墨迹召回/精确率、对比度、禁用色与强调色数量）。
- 构建断言：发布后自动检查原生库、模型文件和第三方许可全文是否存在。
- 性能：OCR、嵌入和检索各有微基准，涉及这三者的改动必须跑。

## 安全边界

| 风险 | 对策 |
|---|---|
| 提示注入 | 资料页和外部课程包是数据。系统指令声明不执行其中指令，外部正文进提示时包在随机编号围栏内。代理只有只读工具，所有提交经宿主校验，写入只发生在校验之后 |
| 回合权限提升 | 二期导师、增量改课与三期平台接入后，维护回合级信任状态：一旦读过外部不可信内容，本回合内写入、记记忆、改目标等操作强制升级为用户二次确认 |
| 路径越界 | 课程包内的路径白名单。写入前检查规范化后的路径 |
| 并发覆盖 | 写入课程文件时核对基线哈希，不一致就拒绝并提示 |
| 压缩包与 XML | `.lfpack`、PPTX、DOCX 解压拒绝对路径、`..` 和符号链接，限制条目数与解压总字节数；XML 禁 DTD 与实体展开防 XXE；导入课程包打「来自外部」标记（不随导出传播） |
| 网络请求与 SSRF | 在线端点只接受公网 HTTPS 地址，禁止自动跳转。联网闸门按地址来源放行（本回合搜索结果、用户输入或资料原样无参数地址、开放百科域名）。抓网页与平台接入在每一跳重定向和实际连接 IP 上拦截回环、私网与云元数据，禁 `file:`/`javascript:`/`data:` 及带凭据 URL |
| 恶意 SVG 与导出 | 优先用封闭绘图原语；兜底 SVG 过子集校验与解析上限（禁脚本、事件属性和外部链接）；导出从封闭结构序列化，不清洗任意 XML |
| 密钥泄露 | 密钥加密落盘。导出包、日志和事件里不出现密钥 |
| 外部内容与平台 | 网页和学习平台内容一律按资料处理。三期平台接入执行三层只读（纯逻辑危险动作分类器、页面围栏策略与遇验证码/拦截墙不绕过、隔离浏览器上下文），授权超时默认拒绝 |
| 更新包供应链 | 更新下载只走 HTTPS 并校验哈希；另加 Ed25519 自有独立签名（私钥不进 CI），防同源站点被劫持 |
