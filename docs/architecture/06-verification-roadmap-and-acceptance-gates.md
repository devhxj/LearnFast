# 06 验证、路线图与验收闸门

[文档导航](README.md) · [运行机制](04-module-architecture-and-boundaries.md) · [工程约定](05-data-contracts-and-engineering-standards.md) · [Android 与响应式适配](07-android-and-responsive-adaptation.md)

**2026-12-27 平台调整**　v0.1.0 首发 Linux x64。下列历史批次与原始 Windows 验证目标保留用于追溯。Linux 命令、实测指标与未测项见 [Linux 验证记录](../verification/linux-0.1.0.md)。

**2026-12-28 Linux 开发版复测**　[当前证据](../verification/linux-development-2026-12-28.md)补充了 Ubuntu 上的构建与测试、按不变量核对的行为、NativeAOT 分发、连续窗口画面、真实模型和离线基线。M0 中的早期「待补」状态保留其原始日期，当前验收请同时核对下表。

| 范围 | 对应证据 | 仍需单独验证 |
|---|---|---|
| G1、G2、G7 | [Linux CI](../../.github/workflows/linux.yml)执行零警告构建、全量测试、延迟模拟模型、隔离的钥匙串和 ALSA null 设备、主程序与独立语音进程自检 | 真实付费模型与学校账号 |
| G3、G6 | [资料与课程合同](05-data-contracts-and-engineering-standards.md#课程包契约)、[读取与工具白名单](04-module-architecture-and-boundaries.md#工具注册表)、分发清单、许可与摘要、导入导出、迁移及恢复 | 正式发布须独立验签，不以开发包摘要替代 |
| G4、G5 | [桌面基准](../../scripts/benchmark_desktop.cs)在解压包上采样连续窗口画面与设置滚动，发出标准关窗请求并等待正常退出。另在隔离的 Wayland 和 XWayland 会话记录 GPU、软件绘制耗时 | 不同设备的触控板、显示链路时延和刷新率 |
| V5–V9、V15 | [200 页 PDF 基准](../../scripts/benchmark_pdf.cs)、[多栏印刷扫描与手写白板 CER](../../scripts/benchmark_ocr.cs)、[普通话和英语各 50 句录音回放](../../scripts/benchmark_speech.cs)、[六组本地模型](../verification/local-models-report.md)的导入和推理 | 实际课堂讲义、有专业术语的实体麦克风口述、朗读听感 |
| V10、V13、V14 | 五协议离线契约、工具与纯文本提交、预算恢复、增强模型按项授权、模拟响应。另用[解压包的读取进程](../../tests/LearnFast.IntegrationTests/PdfCourseLifecycleTests.cs)核对 200 页 PDF 的检查恢复、大纲审批、离线生成与导入前后逐页检索 | 真实供应商兼容性及 200 页付费生成费用 |

## M0 技术验证

写功能之前先做一轮技术验证，一到两周。每一项都有明确的通过标准。不通过的要在这里记录结论和替代方案，并回写到对应文档。

| 编号 | 验证什么 | 通过标准 |
|---|---|---|
| V1 | 五个工程的骨架，AwAUI 加 AwA.Arc 的 Release win-x64 NativeAOT 发布 | 发布日志没有 IL 裁剪告警和动态代码告警。产物含 `LearnFast.exe`，不含 `LearnFast.App.dll` 和 `coreclr.dll`。软件渲染和 GPU 渲染下都能启动。构建后存在性断言覆盖原生库、模型和许可全文（Batch A 进度：AOT 零告警与无头自检已通过，真实桌面双模式窗口与后续批次原生库/模型/许可全文待验证，详见 [m0-report.md](../verification/m0-report.md)） |
| V2 | MAF 1.29.0 的 Harness 与 Workflows 在 AOT 下的冒烟 | 一个 Harness 运行实例完成带工具调用的流式对话。验证结束原因与错误分离、上下文超 75% 裁剪、截断工具调用拦截、前缀提示缓存字段。工作流发出事件流并写出检查点，重启后从检查点恢复（Batch A 进度：已通过，实测细节见 [m0-report.md](../verification/m0-report.md)） |
| V3 | 公式渲染 | Windows x64 上用 Arc 的 RaTeX 托管层加上游 `RaTeX` 的原生库，渲染课程里常见的公式：分式、根式、求和、积分、矩阵。核对上游包的许可证正文（已通过，见 [m0-report.md](../verification/m0-report.md)） |
| V4 | Markdown 与 Mermaid | StreamMark 渲染正文、表格、代码块和行内公式。24 种 Mermaid 图各渲染一例，记录不支持的图种（24/24 已通过，见 [m0-report.md](../verification/m0-report.md)） |
| V5 | 本地语音合成 | 用 sherpa-onnx 的 Kokoro 模型和 KokoroSharp 各朗读同一段中文课文，比较自然度、一段话的生成时间、内存和 AOT 发布日志。KokoroSharp 重点看它依赖的 NumSharp（探针已发现 `onnxruntime.dll` 三方版本冲突，待接权重压测与听感对比，见 [m0-report.md](../verification/m0-report.md)） |
| V6 | Sdcb.SimdPaddleOCR | 比较启用和关闭 AVX2 的推理耗时，核对 .NET 11 GPU 支持。早期合成图结果见 [M0](../verification/m0-report.md)。Linux 开发版另测两页多栏英文印刷扫描和八张英文手写白板，按实际阅读顺序统计 CER。真实课堂讲义和 GPU 加速另验 |
| V7 | PDF 读取与隔离 | 选定 PDFium 的封装包，验证文本层与坐标抽取（阅读顺序/分栏/去页眉页脚）、页图渲染和 AOT 发布；验证 `--ingest-worker` 子进程崩溃不拖垮主进程（崩溃隔离协议已通过，PDFium 实测待补，见 [m0-report.md](../verification/m0-report.md)） |
| V8 | PPTX 与 DOCX 读取 | 受限 ZIP（拒炸弹包、路径穿越、符号链接）加禁 DTD 的容错 XML 解析在 AOT 下跑通，正文、备注、表格和图片都能取出（已通过，见 [m0-report.md](../verification/m0-report.md)） |
| V9 | 嵌入、重排与索引 | 本地 BGE Small 与 sqlite-vec 可用。确认随包的 SQLite 是否启用了 FTS5；验证中文单字/双字兜底与公式/希腊字母分词。记录混合检索与重排的耗时（`FTS5`/`sqlite-vec`/千段词法 12 ms 已通过，BGE/重排全链路待补，见 [m0-report.md](../verification/m0-report.md)） |
| V10 | 文本模型兼容 | 至少两家 OpenAI 兼容供应商跑通流式对话与工具调用，重点核实 OpenAI 带推理的工具调用是否必须走 Responses 接口。验证按供应商记忆已拒参数与签名推理内容。一家不支持工具调用的模型跑通单次提交/文本协议模式（离线契约与激进裁剪重试已通过，在线 Key 待补，见 [m0-report.md](../verification/m0-report.md)） |
| V11 | 水彩动画 | 用 `DrawingSurface` 加图层做一个三幕样例：验证整数帧 8 FPS 时钟拖动与正播画面一致，实测校准中英文旁白停留公式，在无头环境下输出基准图并跑性质断言（对比度、强调色、墨迹检查）。弹簧动效在 60 帧下不掉帧（离线像素一致与对比度已通过，旁白语速与 60 FPS 待补，见 [m0-report.md](../verification/m0-report.md)） |
| V12 | 封闭绘图原语与 SVG 子集 | 做一组对照小样比较「封闭绘图原语（JSON 结构）」与「文本模型直写受限 SVG」的稳定性和表现力，确定最终分工。验证导出走封闭预算序列化，含脚本、外链或超深嵌套的 SVG 被拒绝（封闭原语 + `AwAUI.Svg` + 红队拒收已通过，真实模型一次通过率待补，见 [m0-report.md](../verification/m0-report.md)） |
| V13 | 课程生成成本 | 用一门约 200 页的示例讲义完整生成一次课程，记录耗时、Token 和费用（对比提示缓存命中前后），验证未知单价显示与全局每日预算模拟。据此确定课程规模三档的默认值和预算上限（200 页模拟基准与预算/缓存对比已通过，真实付费账单待补，见 [m0-report.md](../verification/m0-report.md)） |
| V14 | 增强模型接口 | 视觉、生图、语音识别的 OpenAI 兼容接口各接一家供应商，确认请求与响应的格式（端点契约与 SSRF 护栏已通过，真实供应商 Key 待补，见 [m0-report.md](../verification/m0-report.md)） |
| V15 | 本地语音识别 | 麦克风口述普通话和英语各 50 句，包含专业术语，核对错误率、首次预览延迟、静音误触发和整段转写。发布日志零告警。Linux 已用 FLEURS 真人录音各 50 句对照参考文字，分别统计普通话 CER 和英语 WER，并用合成静音与底噪做对照。实体麦克风与课堂字幕比对仍待验证 |

### M0 执行批次、依赖与预设退路

V1–V15 按依赖拆成五个批次推进；Batch A 通过后，Batch B、C、D 可并行展开，最后汇合执行 Batch E：

| 批次 | 包含项 | 前置条件 | 核心产出 | 未通过时的预设退路（Fallback） |
|---|---|---|---|---|
| Batch A：AOT 底座与编排骨架 | V1、V2 | 无 | 五工程 `.slnx` 最小骨架、AOT 零告警发布配置、MAF 检查点冒烟样例 | 若 MAF 某内置组件触发裁剪告警，收紧 `HarnessAgentOptions` 禁用项或用 `Xml` 根描述补齐，不回退非 AOT |
| Batch B：排版、绘图原语与水彩动画 | V3、V4、V11、V12 | Batch A | 公式/Mermaid/8 FPS 动画无头渲染基准、中英文停留公式校准、原语与 SVG 分工结论 | V3 若上游 `RaTeX` 包许可或二进制异常，改从上游源码自行编译 `ratex_ffi.dll`；V12 若模型直写 SVG 合格率过低，基线默认只开放封闭绘图原语与内置对象 |
| Batch C：读取隔离、OCR 与混合检索 | V6、V7、V8、V9 | Batch A | `--ingest-worker` 原型、PDFium 选型、受限 Office 解析器、BGE + sqlite-vec 检索耗时基线 | V7 若现有 PDFium 托管包不兼容 AOT，改用 `LibraryImport` 直封 PDFium C 接口；V9 若随包 SQLite 未开 FTS5，直接启用 Core 纯托管倒排表 `inverted_postings` |
| Batch D：模型协议与本地语音 | V5、V10、V14、V15 | Batch A | 五协议与 Responses 工具调用实测、WASAPI + `sherpa-onnx` 口述延迟与字错率、二期 TTS 选型 | V5 若 `KokoroSharp` 因 `NumSharp` 无法干净 AOT 发布，统一采用 `sherpa-onnx` 同时承担识别与合成 |
| Batch E：全链路课程生成成本与配额校准 | V13 | Batch B、C、D | 200 页示例讲义课程生成耗时/Token/费用实测、提示缓存收益、三档课程规模默认参数定稿 | 若单轮修复返工率偏高，拆分更细的 `submit_*` 粒度并收紧 JSON Schema 提示示例 |

- **实验记录约定。** M0 启动后在 `docs/verification/m0-report.md` 逐项登记实测结果（未执行的项严禁预填结果）。每条记录必须包含：硬件与系统版本、SDK 与包精确版本、复现命令、实测数值、NativeAOT 裁剪/动态代码告警数、通过与否，以及回写到 `01–05` 的具体条款。

## 分期路线图与一期开发计划

| 期 | 交付 | 退出条件 |
|---|---|---|
| M0 | 技术验证报告（`docs/verification/m0-report.md`），V1 到 V15 全部结论 | 全部有实测结论；未通过项已切换到预设退路并回写 `01–05` |
| 一期 | 主链路（M1.1 到 M1.7） | 通过下方「一期完成定义与端到端验收矩阵」及 G1–G7 全量闸门 |
| 二期 | 做深（M2.1 到 M2.4） | 增量改课、导师对话、轻量学习记忆、错题本、统计、朗读、自动转写、更多题型、增强模型接入、课程包分享；逐项通过 G7 |
| 三期 | 做宽（M3.1 到 M3.2） | Moodle 与 Canvas 三层只读接入、笔记与试卷导出、日历、FSRS 参数拟合 |

### 里程碑依赖拓扑

```mermaid
flowchart LR
    M0["M0 技术验证 (V1-V15)"] --> M1_1["M1.1 工程骨架与持久化底座"]
    M1_1 --> M1_2["M1.2 Core 纯领域逻辑与校验器"]
    M1_1 --> M1_3["M1.3 读取子进程、OCR 与混合检索"]
    M1_1 --> M1_5["M1.5 桌面壳、主题设置与本地口述"]
    M1_2 --> M1_4["M1.4 模型层与 MAF 课程生成流程"]
    M1_3 --> M1_4
    M1_4 --> M1_6["M1.6 读取检查、大纲与课程生成进度页"]
    M1_5 --> M1_6
    M1_2 --> M1_7["M1.7 水彩学习、复习、模考与打包收口"]
    M1_6 --> M1_7
```

### novelist 基础设施迁入与适配清单

沿用代码在 M1.1、M1.3、M1.4 按模块分批迁入，统一替换为 `LearnFast.*` 命名空间，不带入任何小说写作领域概念：

| 迁入批次 | novelist 来源模块 | 落入工程与目录 | 迁入后的改造与裁剪 |
|---|---|---|---|
| M1.1 | 原子文件读写、`AES-256-GCM` 配置加密、目录迁移协调器 | `Infrastructure/Persistence`、`App/Composition` | 扩展 `enhancers/config.enc` 与 `asr/config.enc`，全量加上 `schema_version` 守卫 |
| M1.1 | 进程内事件总线（`IBridgeEventSink` + `IDispatcher` 切线程） | `Contracts/Events`、`App/Composition` | 替换为 `cook:*`、`ingest:*`、`index:*` 强类型事件载荷 |
| M1.3 | `HybridEmbeddingClient`、BGE ONNX 会话、重排下载与校验、sqlite-vec 封装 | `Infrastructure/Retrieval`、`Infrastructure/Sqlite` | 改为每门课独立 `index.sqlite`，增加中文单/双字与公式分词及纯托管倒排回退 |
| M1.4 | `LlmEndpoint`、五协议流式客户端、`AotJson`、`Probe` | `Infrastructure/Llm` | 增加按供应商记忆签名推理内容与已拒参数，补齐全局每日预算账本与未知单价状态 |
| M1.4 | `NovelistHarness`、`MafChatAgentRunner`、`ToolApprovalCoordinator` | `Agent/Harness`、`Infrastructure/Cook` | 接入上下文 75% 裁剪、截断工具调用拦截、结束原因四态分离与 2 分钟审批超时拒绝 |
| M1.7 | NativeAOT 分包脚本与校验工具 | `scripts/`（单文件 C#） | 改为 `.cs` 单文件脚本（禁 `.ps1`），加入原生库/模型/许可全文存在性断言与 `--smoke-test` 调用 |

### 一期增量开发里程碑（M1.1 – M1.7）

每个里程碑合入主分支前都必须独立通过 G1、G2 及当期涉及的闸门，不把集成风险堆到末尾：

| 里程碑 | 涉及工程 | 核心交付内容 | 阶段验收出口 |
|---|---|---|---|
| **M1.1 工程骨架与持久化底座** | 全部 7 个工程、`global.json`、CPM | 建立 `LearnFast.slnx`、四层 `JsonSerializerContext`、领域常量、原子 JSON 与高版本拒存/未知键保留、加密配置、事件总线、`Program.cs` 五种启动参数路由及空壳 `--smoke-test`（**主干已落地**：契约、`PathSandbox`、`AtomicJsonStore`、`EncryptedConfigStore`含 DPAPI、`FileSystemCourseRepository` 已通过测试与 AOT 零告警发布；`LibGit2Sharp` 提交封装与 App `IDispatcher` 事件分发待 M1.4/M1.5 接入，见 [m1-1-m1-2-report.md](../verification/m1-1-m1-2-report.md)） | G1 零告警；`Release win-x64` 产出纯净 NativeAOT `LearnFast.exe` 并跑通 `--smoke-test` |
| **M1.2 Core 纯领域逻辑与校验器** | `Contracts`、`Core`、`Tests` | 6 种题型五态判分器、数学表达式 AST 与采样引擎、FSRS-6 调度器（官方向量对拍）、带遗忘 Beta 掌握度与 80% 可信区间、今日计划调度器、75% 阶梯选题器、封闭绘图原语布局与预算序列化、`SvgProfileValidator`、`CourseValidator`（含答案自检与内容规则）（**代码与单测已落地**：80/80 单测通过，表达式 65 组用例全部通过；**待补**：FSRS-6 官方测试向量 JSON 逐位对拍，见 [m1-1-m1-2-report.md](../verification/m1-1-m1-2-report.md)） | `LearnFast.Tests` 100% 通过；FSRS-6 对拍零偏差；表达式 ≥60 组正反例与安全负面用例全部通过 |
| **M1.3 读取子进程、OCR 与混合检索** | `Core`、`Infrastructure`、`IntegrationTests` | `--ingest-worker` stdio JSON-Lines 协议与崩溃恢复、PDFium 页图与坐标阅读顺序重排、受限 PPTX 解析、图片解码、`Sdcb.SimdPaddleOCR` 队列、字幕解析、`topic_seed` 生成、`index.sqlite`（FTS5/倒排 + sqlite-vec + RRF + 重排）（**主干已落地并通过验证**：108/108 测试与零告警 NativeAOT 发布通过，含真实 `pdfium.dll` 子进程读取、损坏 PDF/恶意 PPTX 隔离、`pending_ocr`、FTS5 43 ms 千段基准、`inverted_postings` 回退与 `sqlite-vec`/RRF/重排假模型链路；**待补**：真实 BGE/Reranker 权重耗时与真实手写/印刷 PDF CER，见 [m1-3-report.md](../verification/m1-3-report.md)） | 损坏 PDF/超限 ZIP/恶意 DTD 不拖垮主进程；原文件改字节后确认态自动失效；无嵌入时词法检索正常回退；跑通 G5 读取与检索微基准 |
| **M1.4 模型层与 MAF 课程生成流程** | `Core`、`Infrastructure`、`Agent`、`IntegrationTests` | 五协议客户端、`FakeChatClient`（真实工具序列 + 可调延迟）、只读工具与 `submit_*` 工具、规划/写课/写练/审题/裁判运行器、无工具单次提交回退、Workflows 大纲暂停与检查点、`ReuseKey` 增量跳过、收尾优先并发调度、预算与全局限流停机、内置示例课程包生成与校验（**主干已落地并通过离线 G7 验收**：118/118 测试与零告警 NativeAOT 发布通过，含五协议编码/配置变更停发/已拒参数记忆、大纲确认暂停、宿主校验修复循环、收尾优先并发、渐进 `ready`、429 停机、未知单价记 `null`、`ReuseKey` 零重复续跑、无工具单次提交回退、`LibGit2Sharp` 快照与内置示例课《三角函数与单位圆》；**待补**：真实在线供应商 API Key 联调、`CookPipelineWorkflow` 与真实桌面端 `LEARNFAST_FAKE_AI=1` 接线及 `200` 页付费账单，见 [m1-4-report.md](../verification/m1-4-report.md)） | 在 `LEARNFAST_FAKE_AI=1` 且关闭所有增强/向量条件下，无界面驱动完整跑通「读取确认 → 规划 → 写作 → 审题裁判 → 装配定稿」并中断续跑成功（核心 G7 率先就位） |
| **M1.5 桌面壳、主题设置与本地口述** | `App`、`Infrastructure`、`IntegrationTests` | 暖纸/松墨双主题令牌、顶部五入口骨架、首次启动五步向导（含示例课复制）、设置页（五协议连接与工具探测、检索、OCR、外观）、WASAPI 16kHz 采集 + `sherpa-onnx` 中英流式口述、`F9` 与框旁麦克风按钮、课程术语热词纠偏（**主干已落地**：双主题 WCAG ≥ 4.5:1、`AwAUI.Localization` 线程安全包装、五入口壳、五步向导、设置页、`DesktopAppRuntime` 加密配置/示例课恢复、`winmm.dll` 麦克风探针、`sherpa-onnx` 探测与降级提示、术语热词纠偏撤销已通过 126/126 测试与零告警 NativeAOT 发布；**待补**：独立分包 `sherpa-onnx` 真实流式解码与真人 50 句口述延迟/WER、表单输入控件与全局快捷键、G4 基准 PNG 归档，见 [m1-5-report.md](../verification/m1-5-report.md)） | `AwAUI.Headless` 首屏与设置页截图及对比度断言通过；无麦克风/缺模型降级提示清晰；本地中英口述流式出字延迟达标 |
| **M1.6 读取检查、大纲与课程生成进度页** | `App`、`IntegrationTests` | 新建课程流、读取检查面板（页图叠框、朱砂低置信度描边、公式 LaTeX 补填、图示图注、排除/重识别/确认）、大纲确认与规模/费用预估、双泳道课程生成进度（实时事件流、待确认裁决、暂停/续跑、「可先学」联动）（**主干已落地**：`IngestReviewState`/`OutlineEstimateCalculator`/`CookPanelState` 状态机、`IngestReviewView`/`NewCourseAndOutlineView`/`CookMonitorView` 与 `MainPage` 路由已通过 133/133 测试与零告警 NativeAOT 发布，含倒序+重复 `events.jsonl` 回放验证与整课未结束前「可先学」联动；**待补**：拖放/文件选择器、公式/图注弹窗输入与实时后台任务接线，见 [m1-6-report.md](../verification/m1-6-report.md)） | 回放录制事件与假模型延迟流式测试不丢帧不乱序；未确认资料页无法进入规划；已就绪主题在课程生成完成前即可点开学习 |
| **M1.7 水彩学习、复习、模考与打包收口** | `App`、`scripts/`、全仓 | 学习页（三种走法、两答掌握换题、RaTeX 公式、Mermaid、函数图、内置水彩对象库、8 FPS 整帧动画双模式播放器、引用摘录侧栏）、单题五态答题卡与符号预览、FSRS 复习页（含 `Z` 撤销）、模拟考（组卷、实时草稿续考、报告、练薄弱点）、今日页、全局搜索、第三方许可全文生成、分包与安装自检（**代码主干、单文件 C# 许可/分包脚本与纯净分发包自检已落地**：141/141 测试 0 警告通过，`artifacts/dist-win-x64-core` 零告警剥离 `.pdb`/`.lib` 并附 `THIRD_PARTY_NOTICES.txt` 与 `SHA256SUMS.txt`，`--smoke-test` 5/5 PASS；**待补**：真实桌面窗口双模式启动、全局快捷键/拖拽/位图 SVG 精修、无 AVX2 核心包与外部条件验证项，见 [m1-7-report.md](../verification/m1-7-report.md)） | 一期 DoD 1–8 与 G1–G7 全量通过；Windows x64（AVX2 与无 AVX2 核心包）离线环境实装自检通过 |

### 二、三期阶段拆解与一期预留接缝

二期按 **M2.1 导师对话、旁问与轻量记忆 → M2.2 增量改课与三方合并撤销 → M2.3 错题本、统计、更多题型与练习模板 → M2.4 本地朗读、录音离线转写、增强模型与 `.lfpack` 分享** 四步推进；三期按 **M3.1 Moodle/Canvas 三层只读接入与日历 → M3.2 笔记/试卷导出与 FSRS 参数拟合** 两步推进。

- **M2.1 当前状态（2026-12-25）**：**代码主干与离线 G7 / 安全 / 无头 UI 验收已落地**（151/151 测试与零告警 `win-x64` NativeAOT `61.30 MB` `--smoke-test` 5/5 通过），含 `MemorySelectionPolicy`（预览与回合共用）、`PromptFenceBuilder` / `TurnTrustState`（围栏闭合转义 + 外部不可信回合强制二次确认）、`TutorRoleRunner`（工具/无工具回退/零工具零记忆旁问/引用过滤）、`TutorService`（审批超时/基线冲突/Git 快照）与 `TutorView`；**待补**：真实桌面窗口流式调用联动、在线 API Key 联调及远端推送，详见 [m2-1-report.md](../verification/m2-1-report.md)。
- **M2.2 与桌面交互打磨当前状态（2026-12-25）**：**已落地并更新纯净分发包 `artifacts/dist-win-x64-core`**（160/160 测试 0 警告、`LearnFast.exe` `61.52 MB` 零告警 `verify_publish.cs --dist` 与 `--smoke-test` 5/5 通过），含 `ThreeWayMergeEngine`、`CourseEditService`（显式操作类型、白名单、差异预览、覆盖/外部二次确认、Git 新提交撤销与 `in_progress` 崩溃恢复）、`GitCourseHistoryService` 只读历史与差异、`CreateIncrementalEditAgent`、全局快捷键、`TextArea`/`Input` 控件、流式缓冲与学习页右侧导师/旁问栏；**待补**：真实桌面手测、LLM 在线改课规划联调与远端推送，详见 [m2-2-report.md](../verification/m2-2-report.md)。
- **M2.3 与 M2.4 当前状态（2026-12-25）**：**二期全部里程碑主干与离线/红队验收已收口，`artifacts/dist-win-x64-core` 已更新至 M2.4**（172/172 测试 0 警告、`LearnFast.exe` `61.78 MB` 零告警 `verify_publish.cs --dist` 与 `--smoke-test` 5/5 通过），含 `MistakeBookManager`、`LearningStatsCalculator`、5 类二期题型本地判分与 `OpenEndedGradingService`（多评分中位数+裁判+自评）、`ExerciseTemplateEngine`、`TtsService`（`tts-cache/` 与 `spoken_text` 门禁）、`AudioIngestTranscriber`、`EnhancerClients`（隐私同意与 SSRF 门禁）、`LfpackArchiveService`（封闭导出、不传播 `external`、红队安全导入与重建索引）及配套视图；**待补**：真实 `sherpa-onnx` Kokoro/SenseVoice 分包权重与音频播放、真实在线 API Key、无 AVX2 核心包及远端推送，详见 [m2-3-m2-4-report.md](../verification/m2-3-m2-4-report.md)。
- **UI 全量四语言外移与三期（M3.1 / M3.2）当前状态（2026-12-25）**：**已落地并更新纯净分发包 `artifacts/dist-win-x64-core`**（188/188 测试 0 警告、`LearnFast.exe` `62.06 MB` 零告警 `verify_publish.cs --dist` 与 `--smoke-test` 5/5 通过），UI 视图与组件硬编码中文已清零（由自动化测试锁定），`AppStrings` 支持 `AsyncLocal` 作用域覆盖与四语言 100% 键对等；三期含 `LmsActionSafetyClassifier`（三层只读与反爬不绕过）、`LmsReadOnlySyncService`、`StudyCalendarBuilder`（`.ics`）、`CourseExporter`（Markdown / 可打印试卷 / 防注入 CSV / Anki TSV）、`FsrsParameterFitter` 与 `Phase3WorkspaceView`；详见 [m3-1-m3-2-report.md](../verification/m3-1-m3-2-report.md)。
- **全仓代码评审与系统性优化（2026-12-26）**：**已完成全仓 141 个 C# 文件的架构、安全、并发、正确性与 `.NET` 性能反模式深度评审与修复**（G1 全 8 工程 `0` 警告 `0` 错误；G2 全量 **239/239** 测试通过；G5 微基准 5/5 通过；Release `win-x64` NativeAOT `LearnFast.exe` `65.18 MB` 零 `IL/NU/CS/MAAI` 告警且 `--smoke-test` 5/5 通过）。核心加固包括：`PublicNetworkAddressPolicy` + `SafeHttpClientFactory` 统一 SSRF 建连前 IP 校验、`MathExpressionEngine` 消除 $O(2^N)$ 递归并限定 AST 节点、`DesktopAppRuntime` 加密配置重启加载、`StandardChatCompletionClient` 修复 429 UAF、`CookToolRegistry` 强制不变量 2 宿主引用锁定、`PathSandbox`/`SvgProfileValidator`/`LfpackArchiveService` 纵深防御、`ContextTrimmer` 原子工具组裁剪与 `GuardedChatClient` 实时流式透传、`AtomicJsonStore` 分段锁与 `CourseSearchIndex` 只读模式、FSRS `IsUndo` 与过期考试调度修正，以及 `FrozenDictionary`/`FrozenSet`/`ArrayPool` 热点优化；详见 [code-review-and-optimization-report.md](../verification/code-review-and-optimization-report.md)。
- **套色版画课本风高对齐界面设计系统与全视图重构（2026-12-26）**：**已完成实机核查、4 套绘本风概念设计稿绘制、原创中国经典套色版画/课本插画矢量引擎（`WatercolorIllustrations`，27 套双色套印图标 + 红日展卷版画 + 红领结猫头鹰 + 课本套印单位圆与 8 FPS 动画帧 + 进度环/金星/红方章）、统一 8px 栅格原语库（`UiDesignTokens`、`UiPrimitives`、`ThemePalette` 宣纸/松墨套色且全语义 WCAG ≥ 4.5:1）及全部 14 个视图/组件重构**（G1 全 8 工程 `0` 警告 `0` 错误；G2 + G4 全量 **251/251** 测试通过；11 张桌面/平板/手机实机渲染图多轮目视核验通过；Release `win-x64` NativeAOT `LearnFast.exe` `65.37 MB` 零 `IL/NU/CS/MAAI` 告警且 `--smoke-test` 5/5 通过）；详见 [ui-alignment-redesign-report.md](../verification/ui-alignment-redesign-report.md)。
- **离线收口硬化当前状态（2026-12-25）**：**已完成并双包验证通过**（200/200 测试 0 警告），含 `generate_notices.cs`（23 包内嵌 13 份许可/声明原文，`161,646` B）、`CourseExporter.ExportPrintableExamHtml`（封闭转义无脚本无外链、语言随 `manifest.Language`）、`IPlatformFileDialogService` 接缝、`DiagnosticLocalizer`（四语言同步新增 34 个 `diag.*` 键）、FSRS-6 默认 21 权重与闭式方程对拍（未导入外部 JSON 向量文件），以及 AVX2（`62.07 MB`）与无 AVX2（`IlcInstructionSet=base`，`61.87 MB`）两套纯净核心包均通过 `verify_publish.cs --dist` 零告警与 `--smoke-test` 5/5；真实 Moodle/Canvas 隔离浏览器会话与线上登录同步按计划放最后联调，详见 [offline-hardening-report.md](../verification/offline-hardening-report.md)。
- **自动化收口完成状态（2026-12-25）**：**自动化可执行项已全部完成并通过验证**（206/206 测试 0 警告），含 `WindowsPlatformFileDialogService`（`comdlg32.dll` 免 `/unsafe` 零 AOT 告警）、`MainPage.Actions.cs` 全动作接线（增强/隐私同意/TTS 试听与 `StudyView` 朗读/转写/`.lfpack`/`.ics`/Markdown/HTML 试卷/Anki CSV+TSV/FSRS-6 拟合，诊断码统一经 `DiagnosticLocalizer`）、`generate_notices.cs` 升级提取 27 份 `.nuspec` 元数据与 14 份许可原文（含 `libgit2.license.txt`，`240,214` B）、`.github/workflows/ci.yml` CI 门禁、`G5PerformanceBenchmarkTests`（表达式 `0.048 ms`、千卡今日计划 `2.053 ms`、水彩单帧+SVG `0.015 ms`、词法检索 `4.017 ms`）、FSRS-6 多步序列回归，以及 AVX2（`64.95 MB`，`69 ms`）/ 无 AVX2（`64.74 MB`，`67 ms`）两包 `SHA256SUMS.txt` `10/10 OK`、零 `IL/NU/CS/MAAI` 告警与 `--smoke-test` 5/5；其余须人工/外部资源项统一后置，详见 [automated-completion-report.md](../verification/automated-completion-report.md)。
- **Android 底座与手机/平板响应式适配当前状态（2026-12-25）**：**共享 UI 类库 `LearnFast.UI` 拆分、跨平台底座、全视图自适应布局及移动端交互/生命周期协调器均已落地并通过验证**（全 8 工程 0 警告，225/225 测试 `5s 178ms`，Release `win-x64` NativeAOT `65.06 MB` 零告警 `--smoke-test` 5/5），含 `LearnFast.UI`（零桌面原生依赖，桌面端经 `DesktopPlatformInitializer` 注册 Win32 文件框与 Git）、`LearnFast.Infrastructure` 支持 `-p:EnableAndroidBuild=true` 自动切换 `bblanchon.PDFium.Android 162.0.8230`、`AdaptiveLayoutProfile` / `SafeAreaInsets` / `ViewportMetrics`、`NavigationHistoryStack` + `MainPage.HandleBackNavigation()`、`ReviewGestureController` 触控翻转与四向滑动评分、`IPlatformMediaCaptureService` 拍照导入入口、`AppLifecycleCoordinator`、`FileSnapshotCourseHistoryService`、`IIngestJobRunner` + `InProcessIngestJobRunner`、`IPdfDocumentReader` + `BgrImageEncoder`、7 组手机/平板/桌面 `AwAUI.Headless` 多形态渲染回归，以及 `BetaMasteryCalculator` 性能优化（今日计划千卡编排降至 `0.051 ms`）；已核实 `AwAUI.Android.App 0.3.20` 完整移动 API，待在畅通网络或 Visual Studio Installer 中完成 `.NET android` 工作负载与 JDK 21 安装后即可创建并编译 `LearnFast.Android` APK，详见 [07-android-and-responsive-adaptation.md](07-android-and-responsive-adaptation.md) 与 [android-responsive-report.md](../verification/android-responsive-report.md)。

一期编码时必须一次留好以下六处接缝，避免二、三期破坏持久化兼容：

1. **来源与信任字段。** `course.json` 预留 `origin`（`local` / `external`），`source.json` 预留 `trust_level`，代理上下文预留回合级 `has_untrusted_external_input` 标志位。
2. **未知类型无损透传。** 课程包读取器与 `JsonSerializerContext` 从 M1.1 起保留未知 JSON 键与未知内容块/题型载荷，界面统一走降级占位组件。
3. **图形部件语义锚点。** 封闭绘图原语从 M1.2 起支持可选 `part_id` 与可读标签，二期接入「图上圈画转文字提问」时无需改旧课包格式。
4. **公式朗读文本槽位。** `formula` 内容块从 M1.2 起保留可选 `spoken_text` 字段，二期开启本地 TTS 时可直接流式朗读公式。
5. **语音双模式接口。** `ISpeechRecognizer` 从 M1.5 起同时声明流式 `StreamAsync`（一期口述实现）与文件级 `TranscribeAsync`（二期录音录像离线转写接入）。
6. **主题分文件与基线哈希。** 课程内容从 M1.1 起按 `topics/<topicId>.json` 分文件存储并记录基线哈希，二期增量改课直接按主题文件做计划差异与三方合并。

### 一期完成定义与端到端验收矩阵

| 序号 | 完成定义（DoD） | 验收输入与动作 | 自动化 / 实测通过断言 |
|---|---|---|---|
| 1 | 仅靠文本模型根据 PDF 讲义和照片生成课程包 | 导入含公式双栏 PDF + 手写白板照片，关闭全部增强模型，完成读取检查、大纲确认与课程生成 | 产出合法 `course.json`、`topics/*.json`、术语表与公式表；所有 `refs` 均命中已确认页且带 `quote`；`.git` 生成初始定稿提交 |
| 2 | 学习页分步学完，含公式、示意图、函数图与水彩动画 | 在学习页以分步模式走完一课，切换暖纸/松墨主题并拖动动画进度条、切换逐页模式 | 「先猜一猜」作答前阻塞下一步；首答错触发换题再讲，两次独立答对标记掌握；动画拖动帧与正播帧像素一致；深浅色切换图形自动换色 |
| 3 | 6 种题型本地判分，闪卡 FSRS 复习，模拟考出报告 | 依次作答 6 种题型（含格式错与形式错输入）；复习到期闪卡并按 `Z` 撤销；完成一套模拟考（中途关窗重开一次）并点「练薄弱点」 | 断网下判分 0 网络请求；`FormatError` 不扣尝试次数；`Z` 精确回滚 `reviews.json`；模拟考重开恢复剩余秒数与草稿，报告分主题得分准确并成功抽出失分主题练习 |
| 4 | 今日页汇总跨课程到期内容 | 构造两门不同考期与掌握度的课程（含到期卡与到期错题），打开今日页并调整每日可用时长 | 清单总时长不超预算，复习 ≤40%、错题 ≤30%，考前 3–7 天与 ≤2 天阶段切换符合调度公式 |
| 5 | 课程生成可中断续跑，面板可见全过程事件与渐进先学 | 生成课程途中暂停或模拟 429 停机，先打开已 `ready` 的主题学习，再点「继续生成课程」 | 已完成单元命中 `ReuseKey` 零重复请求跳过；`events.jsonl` 序号连续无乱序；就绪主题在定稿前可正常阅读答题 |
| 6 | `LEARNFAST_FAKE_AI=1` 模拟模型跑通全流程并有集成测试 | 在 CI 无网络环境下开启 `LEARNFAST_FAKE_AI=1` 与流式延迟参数运行全套 `IntegrationTests` | 从新建课程（含零资料 `topic_seed` 与有资料两条路径）到模拟考交卷全链路断言 100% 通过 |
| 7 | Windows x64 NativeAOT 安装包通过离线自检 | 在干净环境解压核心包与完整包，分别执行 `LearnFast.exe --smoke-test` 与 `--software` 启动 | 零裁剪/动态代码告警；无 `coreclr.dll`；产物与第三方许可全文齐全；离线打开内置示例课走完学/刷/考 |
| 8 | 普通话和英语口述在四处入口可用 | 在新建课程描述、读取检查修改框、练习短答框、全局搜索框按 `F9` 及点按钮输入中英文（含课程术语） | 实时显示灰色中间结果，松开落字并带标点；启用文本模型时术语按本课 `glossary` 正确纠偏且可撤销 |

## 标准测试夹具库（Test Fixtures）

`tests/Fixtures/` 统一存放确定性测试资产，**全部采用自制最小样本或公有领域材料**，严禁放入受版权保护的教材或外部 GPL/AGPL 项目文件：

| 类别 | 夹具内容 | 服务于哪些测试与闸门 |
|---|---|---|
| 多格式标准资料 | 单栏矢量 PDF、双栏带页眉页脚与公式 PDF、倾斜白板照片、含表格与备注的 PPTX、`.srt`/`.vtt` 字幕、零资料 `topic_seed` 输入 | M1.3 读取与坐标重排、M1.6 读取检查面板、G7 端到端回归 |
| 算法对拍与边界集 | FSRS-6 官方测试向量 JSON；≥60 组数学表达式等价正反例集（代数/三角恒等、$\sqrt{x^2}$ 与 $x$ 定义域差异、奇点、阶乘/gcd 整数域、深层嵌套）；语言课重音与冠词「差一点」用例 | M1.2 `LearnFast.Tests` 单测、G2、G3 |
| 红队与容错负面集 | 截断损坏 PDF、路径穿越与超限膨胀压缩包、含 DTD 实体的 XML、含 `<script>`/事件属性/外链/超限节点数的 SVG、内嵌提示注入指令的讲义文本、`schema_version: 999` 课程包、含未知块 `type: "future_block"` 与未知顶层键的课程包 | G3 安全与兼容性回归、`--ingest-worker` 崩溃隔离测试 |
| 录制流与内置示例课 | 带并行 `runKey` 的 `events.jsonl` 回放样本；完整内置示例课程包 | M1.6/M1.7 `AwAUI.Headless` G4 渲染测试、首次启动与 `--smoke-test` |

## 验收闸门

合入和发布前逐项检查，做法沿用 novelist。

| 闸门 | 验收要求 |
|---|---|
| G1 构建 | `dotnet restore LearnFast.slnx` 之后 `dotnet build LearnFast.slnx --no-restore`。无错误，无新增的编译或源生成器告警 |
| G2 全量测试 | `dotnet test --solution LearnFast.slnx --no-build`（原生 MTP 模式）全量通过 |
| G3 业务与安全 | 核对[七项不变量](01-product-design-and-principles.md#七项不变量)。重点检查引用与 `quote` 校验、答案自检、高版本拒存与未知键保留、路径沙箱、基线哈希、提示围栏、ZIP/XXE 限制、SSRF 逐跳与连接 IP 校验、外部课程包 `origin` 标记和许可全文存在性。存储变更要验证升级失败时的回滚，以及已有数据是否可用 |
| G4 界面 | 界面改动补充 AwAUI.Headless 渲染或交互测试，核对中文显示、切页、空态、失败反馈与视觉性质断言（对比度、强调色、禁用色、墨迹检查），保存截图。水彩动画的关键帧与基准图比对 |
| G5 性能 | 涉及 OCR、嵌入、检索、语音合成或数据库时，运行对应的微基准 |
| G6 文档 | 行为、接口、目录或命令有变化时同步更新对应文档。验证范围、结果和未验证事项分开记录 |
| G7 基线回归 | 关闭全部增强模型以及在线向量与在线重排，只用 `FakeChatClient`（走真实工具调用序列，并覆盖可调延迟下的流式状态）跑通当期全部功能。任何一项功能在此配置下不可用即不通过 |

### G5 性能微基准预算基线

以下预算为开发期的初始退化红线（基于中端桌面 x64 CPU、AVX2 开启、无独显环境），在 M0 实测后锁定基准并写入微基准断言：

| 测量项 | 初始目标上限 | 说明 |
|---|---|---|
| 桌面冷启动至首帧可交互 | < 800 ms | NativeAOT Release，含加载本地课程库索引 |
| 单页印刷讲义 Small OCR（AVX2 CPU） | < 250 ms / 页 | 不含首次模型懒加载；对比无 AVX2 包记录倍率 |
| 1,000 片段混合检索（词法 + sqlite-vec） | < 60 ms（无重排）/ < 350 ms（含本地重排） | 返回前 8 条带定位片段 |
| 单道数学表达式多点采样判分 | < 5 ms | 含 AST 解析、归一化与定义域采样 |
| 1,000 张闪卡 + 20 主题今日计划编排 | < 10 ms | 纯内存确定性计算 |
| 水彩动画 8 FPS 播放器单帧重绘 | < 4 ms / 帧 | `DisplayList` 缓存命中下 `DrawingSurface` 合成耗时 |

### 分层 CI 门禁流水线

自动化流水线按反馈速度分三层，配置为关闭「遇错即停（fail-fast）」以便单次运行暴露全部问题：

1. **本地提交门禁（Fast Gate，目标 < 2 分钟）。** 执行 G1（`dotnet build --no-restore` 零警告）与 `LearnFast.Tests` 全量单元测试（判分、FSRS-6、掌握度、今日计划、校验器、安全分类器）。
2. **合入门禁（Merge Gate，每次 PR 必跑）。** 执行 G1 + G2 全量测试（含 `LearnFast.IntegrationTests`）、G3 红队与兼容性负面测试、G4 `AwAUI.Headless` 页面渲染与视觉性质断言、G7 `LEARNFAST_FAKE_AI=1` 端到端基线回归、仓库密钥格式扫描（覆盖主流 API Key / JWT / 私钥特征），以及 G6 文档改动核对。
3. **发布门禁**　Linux 在 Ubuntu 24.04 编译主程序和语音进程，检查零告警、ELF、许可、哈希、双进程自检和 Xvfb 窗口。发布分支另用独立下载的真实权重跑检索和语音测试。签名清单绑定版本、提交与归档摘要。发布后从 GitHub Release 下载原包，使用仓库公钥独立验签并重复解压验证。

## 改动与测试的对应关系

| 改动范围 | 重点回归 |
|---|---|
| 文本模型 | 五种协议的请求编码、流式读取、工具调用回传、配置变更后停止发送 |
| 课程生成 | 轮次上限、预算、主动结束、结束后的先学与改课、旧窗口与备份拒绝、续跑、复用键、事件顺序、并行主题之间的隔离 |
| [读取检查草稿](../../tests/LearnFast.IntegrationTests/SourceReviewRecoveryTests.cs) | 关窗前最后的校对、深页定位、原件失效、并发修订、放弃时的附件归属、检查与首次规划交接前后中断 |
| [大纲编辑恢复](../../tests/LearnFast.IntegrationTests/OutlineRecoveryTests.cs) | 未完成标题、增删主题与权重、规模切换、返回校对和原页恢复、原件丢失、预算不足与重新规划、重置、过期版本、未授权引用、关闭窗口与切课 |
| 课程校验 | 结构、引用与 `quote`、答案自检、内容规则（表情/容差/防泄答案/去重）、公式、Mermaid、绘图原语与兜底 SVG 各类不合法输入的退回与修复 |
| 判分与 FSRS | 五态结论、各题型用例、语言「差一点」规则、表达式等价反例集、FSRS-6 官方向量对拍（勿混用 FSRS-4.5 向量） |
| 课内题与结构化作答 | `LessonQuestionTests`、`StructuredAnswerTests`、`AnswerFieldTests`、`AnswerCorrectionTests`、`CookInterventionTests` 覆盖分步门槛、选区与公式、点击标注、拖动插值、部分草稿恢复、盲审和审批撤销 |
| [模考试卷与历史报告](../../tests/LearnFast.IntegrationTests/ExamHistoryTests.cs) | 旧卷与备份续考、独立保存、倒计时、逐题答卷与来源、旧草稿覆盖保护、改课后的成绩与重练、损坏记录隔离 |
| [开放题评分](../../tests/LearnFast.IntegrationTests/RubricTests.cs)与[交卷恢复](../../tests/LearnFast.IntegrationTests/ExamHistoryTests.Grading.cs) | 逐项判分、异常回复拒绝、分歧裁判、旧协议兼容、自评草稿关窗恢复与报告 |
| 掌握度与今日计划 | 带遗忘 Beta 分布、预期分数可信区间、闪卡权重封顶、时间预算占比、考前阶段规则、75% 选题阶梯 |
| 存储与兼容 | 清单加分主题文件、高版本拒存、未知键与未知块保留、损坏回退上一版、导入课程 `origin` 标记与 ZIP/XXE 防护 |
| 安全边界 | 提示围栏、回合级信任状态、联网地址来源闸门、SSRF 逐跳与连接 IP 检查、截断工具调用拦截、Ed25519 签名校验 |
| 读取 | 各格式的样例文件、读取检查里的修改与重新确认、哈希变化后的失效 |
| 检索 | 配置切换、重建索引、事务失败回滚、没有嵌入时的词法检索 |
| 语音 | 普通话与英语口述的字错率、中间结果的延迟、静音误触发。中文朗读的试听、缓存命中、边生成边播放 |
| 界面 | 学习页、课程生成进度页、读取检查、复习和模拟考的无头渲染 |
| 依赖与分发 | 重新发布目标平台 NativeAOT，检查告警，跑发布产物的自检 |

## 风险登记

| 风险 | 影响 | 对策 |
|---|---|---|
| AwAUI 与 AwA.Arc 都很年轻，迭代快，出现过不兼容的改名 | 升级带来编译错误或行为变化 | 锁定精确版本号。升级作为独立改动，单独过全量闸门 |
| Windows 上的公式渲染依赖上游非官方的 `RaTeX` 绑定包 | 许可证或原生库有问题时公式无法显示 | V3 里核对许可证。必要时从 RaTeX 的源码自行构建原生库 |
| AwAUI.Svg 不支持滤镜、蒙版和文本 | 水彩效果和图文混排受限 | 晕染用渐变和叠层实现，文字由文本组件叠加。滤镜需求反馈给 AwAUI |
| 手写白板照片的 OCR 质量未知 | 最常见的一种资料读不准 | V6 实测。基线下靠读取检查和文本模型纠错，开启视觉理解后自动转写 |
| 文本模型生成的结构化内容不合格率偏高 | 生成课程时返工多，费用高 | 宿主校验加修复循环，修复轮次有上限。V13 实测后调整提示词和课程规模 |
| 提示注入 | 资料里的指令被模型执行 | 只读工具加宿主校验，写入与校验分离，见 [04 · 安全边界](04-module-architecture-and-boundaries.md#安全边界) |
| 本地模型的体积 | 安装包过大 | 按核心包、运行库、模型分包。重排模型按需下载 |
| 生成课程的费用不可控 | 用户不敢用 | 运行前显示预估，运行中显示已用，到预算上限暂停 |
| 第三方许可 | 分发受阻 | 逐项核对 [05 · 第三方许可](05-data-contracts-and-engineering-standards.md#第三方许可)，许可全文随包生成、改编逐处列明。不引入 aula 和 AwA.Code 的任何代码 |
| 原生解析器崩溃 | 损坏的 PDF 或图片导致整个桌面进程闪退 | 默认同二进制 `--ingest-worker` 子进程隔离读取与 OCR，主进程独占落盘（V7 验证） |
| 表达式数值采样误判或漏判 | 个别恒等或非恒等式判错 | 定义域采样、整数函数限定与形式约束，并维护独立反例回归集 |
| 更新包同源劫持 | 仅靠 HTTPS 与同站哈希无法防止账号被盗后投放恶意包 | 更新包加 Ed25519 自有独立签名，签名私钥不进 CI |

## 待确认的决策

括号里是当前的默认值。

| 事项 | 选项 | 默认 |
|---|---|---|
| 首发平台 | Linux x64 | v0.1.0 先发 Linux，其他平台单独验收 |
| 「event harness」的含义 | 事件驱动的 Harness，即隔离的运行实例加进程内事件总线。或某个具体的项目 | 前者 |
| AVX2 | 安装包默认要求 AVX2，或不要求 | 要求，另出不要求 AVX2 的核心包，以兼顾 OCR 的速度 |
| 公式引擎 | Arc RaTeX 加上游原生库，或自研 TeX 子集排版 | 前者，V3 通过后确定 |
| 本地语音识别的引擎 | sherpa-onnx 的流式模型，或 Whisper.net | sherpa-onnx。流式与非流式识别都有官方 .NET 绑定，还能顺带承担语音合成 |
| 朗读排在哪一期 | 一期或二期 | 二期 |
| 本地语音合成的引擎 | sherpa-onnx，与识别共用一个原生库。KokoroSharp，复用 ONNX Runtime。或 Qwen3-TTS | V5 比较后确定。Qwen3-TTS 的模型约 5.5 GB，只作可选下载 |
| 中文衬线字体 | 随包分发思源宋体（SIL OFL），或使用系统字体 | 先用系统字体，M0 之后按效果决定 |
| 沿用 novelist 代码的方式 | 直接复制进仓库，或抽成两个项目共用的库 | 先复制，两边都稳定后再抽库 |
| 默认的文本模型供应商 | DeepSeek 或其他 | DeepSeek，与 novelist 一致。只是预设，不绑定 |
| 界面语言 | 仅简体中文，或默认支持多语言 | 默认支持中日韩英四语言（`zh-Hans` / `ja` / `ko` / `en` + 跟随系统），文案经 `AwAUI.Localization`（见 [i18n-cjk-en-report.md](../verification/i18n-cjk-en-report.md)） |
| 产品名与后缀 | LearnFast 与 `.lfpack` | 按目录名暂定 |
| 组件库 | AwAUI 加 AwA.Arc，或只用 AwAUI 加 Shadcn 并自研渲染 | AwAUI 加 AwA.Arc。Markdown、公式和图表都在 Arc 里 |
| 课程生成阶段 Harness 的配置 | 精简配置，或全部使用默认配置 | 精简配置，完整能力留给增量改课 |
| OCR 的模型档位 | Small、Tiny 或 Medium | Small |
| 嵌入与重排的实现 | 沿用 novelist 的本地模型，或只用在线服务 | 沿用 novelist |
| 课程包结构 | `course.json` 清单加 `topics/<topicId>.json` 分文件，或单文件 `course.json` | 清单加分主题文件，便于并行落盘、渐进可用与三方合并 |
| 插画与动画路线 | 内置对象加封闭绘图原语为主、库外对象回退受限 SVG，或全程只允许封闭原语 | 前者，V11、V12 做对照小样后最终确定 |
| 读取隔离方式 | 同二进制 `--ingest-worker` 子进程，或同进程后台队列 | 子进程隔离，V7 实测后确定 |
| 预算口径 | 单次运行预算加可选全局每日上限，或仅单次运行预算 | 前者，未知单价记未知而非 0 |
| 更新包签名 | Ed25519 自有独立签名（私钥不进 CI），或仅 HTTPS 加 SHA-256 | 前者 |
| 开放题多评分者（二期） | 默认单评分并可选多评分取中位数加裁判，或固定单评分 | 前者 |
| 旁白停留默认公式 | 中文 `1.2 + 字数 / 4.2`、英文 `1.0 + 字符数 / 14`、`[2.5, 14]` 秒 | 按此默认，V11 实测校准 |
