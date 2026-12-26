# 全仓代码评审与系统性优化报告

[文档导航](../architecture/README.md) · [产品原则与七项不变量](../architecture/01-product-design-and-principles.md) · [模块边界与安全边界](../architecture/04-module-architecture-and-boundaries.md) · [验收闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md)

> 记录原则：仅记录已实际运行验证的扫描统计、测试、性能基准与 NativeAOT 发布实测；未执行项与后续非阻塞改进项均单列说明。

## 1. 评审范围、方法与基线环境

- **评审基线**：`main` 分支（提交 `c26aa9f` 之后，严格保留工作区既有未提交的品牌/许可/图标等 16 项改动未触碰）。
- **工具链与运行环境**：Windows x64，`.NET SDK 11.0.100`，目标框架 `net11.0`，`AwAUI 0.3.20`、`AwA.Arc 0.3.9`、`Microsoft.Agents.AI 1.29.0`（NativeAOT Release `IlcInstructionSet=avx2`）。
- **评审维度**：
  1. **架构分层与边界**（Clean Architecture / SOLID、`AGENTS.md` 单一规则源与反硬编码原则、七项不变量）；
  2. **简洁设计与代码异味**（Kent Beck 原则：去重复、统一边界、避免防御性碎片化）；
  3. **安全边界与数据完整性**（SSRF 逐跳/DNS 解析前校验、路径沙箱与符号链接、SVG/CSS/CSV/ZIP/Prompt 注入、密钥落盘与生命周期、不变量 2/3 宿主强制校验）；
  4. **并发、异步、生命周期与跨平台健壮性**（UI 线程派发、连接池、流式工具调用、`Dispose` 完整性、Windows CP936 编码）；
  5. **`.NET` 性能反模式定量扫描**（覆盖 `src/` 全部 138 → 141 个 C# 源码文件；参考 `analyzing-dotnet-performance` 规则集）。

---

## 2. 定量扫描执行清单（优化前 vs 优化后）

> 说明：扫描器遍历 `src/` 下全部生产 C# 文件（不含 `obj/`、`bin/`），在优化前（138 文件）与优化后（141 文件，新增 3 个单一规则源模块：`PublicNetworkAddressPolicy.cs`、`SafeHttpClientFactory.cs`、`AgentToolHelpers.cs`）各执行一次精确计数。

| 扫描项（Recipe） | 优化前（138 文件） | 优化后（141 文件） | 变化说明 |
|---|---:|---:|---|
| 同步阻塞异步（`GetAwaiter().GetResult()` / `.Wait()` / `.Result`） | 6 | 8 | 消除 `FileSnapshotCourseHistoryService` 与 `MainPage.TriggerCopySample` 2 处真实 sync-over-async；新增 3 处为同步方法内 `SemaphoreSlim.Wait()` 并发锁（非 `Task.Wait`）与 1 处启动构造读取加密配置 |
| `async void` | 0 | 0 | 全仓保持零 `async void` |
| 缺 `StringComparison` 的 `.IndexOf` / `.StartsWith` / `.EndsWith` | 0 | 0 | 全仓保持零命中 |
| 裸 `.Contains(string)` | 7 | 7 | 全部为 `ScriptedCookFakeChatClient` 中的 `HashSet<string>.Contains`（非字符串重载） |
| `.Substring(` 分配 | 1 | **0** | `DocumentChunker` 已改为 `AsSpan` |
| `.ToLower()` / `.ToUpper()` | 0 | 0 | 全仓零区域敏感大小写分配 |
| 链式 `.Replace()`（≥ 3 次） | 1 | **0** | `PromptFenceBuilder.SanitizeLabel` 改为单次 `string.Create` |
| 字符串上的 LINQ（`.All`/`.Any(char.*)`） | 0 | 0 | 全仓零命中 |
| `new Regex(` / `RegexOptions.Compiled` | 0 / 0 | 0 / 0 | 全仓零运行期正则编译 |
| `[GeneratedRegex]` 源码生成正则 | 26 | **28** | 新增 `ExerciseTemplateEngine.IdentifierWordRegex` 等 |
| `static readonly Dictionary` / `HashSet` | 12 | **4** | Core 与 Infrastructure 静态查找表全部冻结；剩余 4 处为 `AppStrings` 构建 `FrozenDictionary` 的源字典 |
| `FrozenDictionary` / `FrozenSet` | 0 | **33** | 全面覆盖 Core、Infrastructure 与 `AppStrings` 静态查找表 |
| `new HttpClient(` 实例点 | 6 | **1** | 收口至 `SafeHttpClientFactory` 单一工厂；`DesktopAppRuntime` 复用单一共享实例 |
| `new JsonSerializerOptions` | 2（每次调用） | **2（静态缓存）** | `CookPipelineWorkflow` / `CookSmokeWorkflow` 提升为 `static readonly`，单次运行零重复分配 |
| `ArrayPool<T>` / `stackalloc` 使用点 | 0 / 1 | **4 / 6** | 用于大文件流复制、`LfpackArchiveService`、`OfficeDocumentReader`、UTF-8 哈希与热点缓冲区 |
| 未密封（unsealed）非抽象非静态类 / record | 0 / 0 | **0 / 0** | `105` 个 `sealed class` + `189` 个 `sealed record`，密封率 **100%**（294/294） |

---

## 3. 分级评审发现与已落地修复

按严重度分组（🔴 Critical → 🟡 High / Moderate → ℹ️ Medium / Low），全部已修复并通过自动化回归测试锁定。

### 🔴 Critical（必须修复，共 9 项，已全部修复）

#### C1. 数学表达式引擎 `BinaryNode.CanonicalKey()` 存在 $O(2^N)$ 指数递归 DoS 与 AST 节点无上限（1 处）
- **影响**：嵌套加法/乘法表达式（如 `((((x+1)+(x+2))+...))`）反复对左右子树重复调用 `CanonicalKey()`，导致指数级 CPU/内存耗尽，且无节点数上限。
- **文件**：[MathExpressionEngine.cs](../../src/LearnFast.Core/Grading/MathExpressionEngine.cs)
- **修复**：在 `BinaryNode.CanonicalKey()` 缓存 `lk`/`rk` 将复杂度降至 $O(N)$；解析器强制 `MaxAstNodes = 256` 上限；顺带补齐科学计数法（`1e-3`、`2.5E+4`）、负/大整数定义域采样与去重、多变量错位锚点及极点容差。

#### C2. 加密配置文件在重启时未从磁盘加载（持久化静默丢失）（1 处）
- **影响**：`SaveLlmConfigAsync` / `SaveAsrConfigAsync` / `SaveEnhancersConfigAsync` 虽写入 `config.enc`，但 `DesktopAppRuntime` 构造时从未解密读回，导致用户重启应用后所有模型与密钥配置重置为默认值。
- **文件**：[DesktopAppRuntime.cs](../../src/LearnFast.UI/Composition/DesktopAppRuntime.cs)
- **修复**：构造时同步加载 `llm/config.enc`、`asr/config.enc`、`enhancers/config.enc`（遇 `SchemaVersionMismatchException` 直接上抛绝不静默吞掉）；新增 `DefaultMasterKeyProviderFactory` 跨平台接缝，为 Android Keystore / macOS Keychain 预留注入点。

#### C3. SSRF 校验存在 DNS 重绑定、私有网段缺漏与 FQDN 尾点绕过（6 处）
- **影响**：多处手写 `new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })` 未在连接前校验解析后的目标 IP；`LlmEndpoint` 与 `LmsActionSafetyClassifier` 重复判断宿主地址，且漏拦 CGNAT `100.64.0.0/10`（含云元数据 `100.100.100.200`）、IPv6 映射/NAT64/6to4/Teredo 及 `localhost.` 尾点。
- **文件**：[PublicNetworkAddressPolicy.cs](../../src/LearnFast.Core/Security/PublicNetworkAddressPolicy.cs)、[SafeHttpClientFactory.cs](../../src/LearnFast.Infrastructure/Llm/SafeHttpClientFactory.cs)、[LlmEndpoint.cs](../../src/LearnFast.Infrastructure/Llm/LlmEndpoint.cs)、[LmsActionSafetyClassifier.cs](../../src/LearnFast.Core/Security/LmsActionSafetyClassifier.cs)
- **修复**：在 Core 建立单一规则源 `PublicNetworkAddressPolicy`；在 Infrastructure 建立 `SafeHttpClientFactory`（`AllowAutoRedirect = false` + `PooledConnectionLifetime = 5 min` + `ConnectCallback` 在建连前校验 DNS 解析出的所有 IP 并直连）；统一替换全部 6 个 `HttpClient` 创建点并在 `DesktopAppRuntime` 复用共享实例。

#### C4. `StandardChatCompletionClient` 在 HTTP 429 重试读取 `Retry-After` 时触发 Use-After-Dispose（1 处）
- **影响**：`using var response` 在内层退出销毁后，外层重试逻辑访问 `response.Headers.RetryAfter` 抛出 `ObjectDisposedException`，且重试请求绕过了 `LlmRequestPacer` 与配置摘要检查。
- **文件**：[StandardChatCompletionClient.cs](../../src/LearnFast.Infrastructure/Llm/StandardChatCompletionClient.cs)
- **修复**：在 `try/finally` 释放响应前提前提取 `Retry-After`（兼容 `Delta` 与 `Date`）；重试前同样执行配置摘要比对与限流等待；并将反射式 `AIFunctionFactory.Create` 替换为 AOT 安全的 `StaticProbeFunction`；当 `sawLengthFinish` 为真时不再 flush 被截断的工具调用参数。

#### C5. 不变量 2（引用宿主核验）与 `submit_outline` 标识符校验缺口（2 处）
- **影响**：`CookToolRegistry` 仅校验 `SourceRefs` 是否包含在提示文本中而未锁定本回合真实检索到的权威 `(SourceId, Locator)`；`submit_outline` 未校验 `TopicId` 安全标识符（潜在路径穿越风险）与重复项。
- **文件**：[ICookPipelineServices.cs](../../src/LearnFast.Core/Abstractions/ICookPipelineServices.cs)、[CookToolRegistry.cs](../../src/LearnFast.Agent/Tools/CookToolRegistry.cs)、[CookOrchestrator.cs](../../src/LearnFast.Infrastructure/Cook/CookOrchestrator.cs)
- **修复**：`ICookDraftSession` 新增 `AllowedEvidenceCitations` 与 `RegisterEvidenceCitations`，宿主在检索返回时登记权威引用，提交时强制校验 `(SourceId, Locator)` 必须命中本回合证据；`submit_outline` 强制通过 `PathSandbox.ValidateSafeIdentifier` 校验主题 ID 与唯一性。

#### C6. `GradingEngine.SelfCheckAnswerKey` 存在未捕获异常破坏契约与答案校验漏洞（1 处）
- **影响**：非数值 `JsonElement` 导致 `GetDouble()` / `GetInt32()` 抛异常破坏返回 `CourseValidationError` 列表的契约；负索引选项 `-1` 漏检；`ShortAnswer` 在 `Answer == null` 且提供 `AcceptedAnswers` 时被误拒；`DiagramLabeling` 忽略多余映射项。
- **文件**：[GradingEngine.cs](../../src/LearnFast.Core/Grading/GradingEngine.cs)
- **修复**：全路径空值保护 + `TryGetInt32`/`TryGetDouble` + `try/catch` 兜底；拒绝负数选项下标；允许 `ShortAnswer` 仅配 `AcceptedAnswers`；`DiagramLabeling` 强制 `actual.Count == expected.Count`；`UnitTable` 改为忽略大小写查表并透传 `ex.Tolerance`。

#### C7. `PathSandbox` 漏检不存在子文件的中间符号链接目录与 Windows 保留设备名（1 处）
- **影响**：写入尚未创建的子文件时，仅对叶节点检查 `ReparsePoint` 会放过中间符号链接/目录联接；`ValidateSafeIdentifier` 允许 `.`、尾点/尾空格及 `CON`/`NUL`/`PRN` 等保留设备名。
- **文件**：[PathSandbox.cs](../../src/LearnFast.Core/Security/PathSandbox.cs)
- **修复**：逐级向上遍历至 `fullRoot` 检测每一层 `FileAttributes.ReparsePoint`；禁止返回 `fullRoot` 本身或 `.`；OS 感知路径比较；使用 `FrozenSet` 拦截保留设备名及非法文件名字符。

#### C8. `SvgProfileValidator` 存在分片 `<style>` / CSS 注释与转义绕过及 `xml:base` 遗漏（1 处）
- **影响**：恶意 SVG 可通过 `CDATA` + 文本节点拆分 `url(...)`、插入 `/*...*/` 或 `\` 转义绕过样式校验；仅查 `LocalName` 可能漏过带前缀属性；正则回溯误判合法内部锚点 `url('#grad1')`。
- **文件**：[SvgProfileValidator.cs](../../src/LearnFast.Core/Validation/SvgProfileValidator.cs)
- **修复**：用 `StringBuilder` 聚合同一 `<style>` 全部 `Text`/`CDATA` 节点于 `EndElement` 统一校验，剥离 CSS 注释并拒绝 `\` 转义；同时检查 `LocalName` 与 `Name` 的 `on*` 事件与 `xml:base`；校验内联 `style` 属性；使用原子组 `(?>...)` 修复合法内部 `url('#...')` 锚点误报。

#### C9. `.lfpack` 导入存在清单无界读取、冲突覆盖与缺省安全门禁（1 处）
- **影响**：`lfpack_manifest.json` 未限制读取字节数；超长 `CourseId` 截断导致目录冲突或覆盖已有课程；未对导入包全部 `.json` 校验 `schema_version` 与 `.svg` 执行 `SvgProfileValidator`；缺少原子暂存目录迁移与临时目录清理。
- **文件**：[LfpackArchiveService.cs](../../src/LearnFast.Infrastructure/Packaging/LfpackArchiveService.cs)
- **修复**：强制 `DefaultMaxManifestBytes = 2 MB`；拒绝目标目录已存在及清单/ZIP 重复路径；全量 `.json` 校验 `schema_version` 与 `.svg` 走 `SvgProfileValidator`；采用 `ArrayPool<byte>.Shared`、`useAsync: true` 与原子暂存目录切换，失败自动清理。

---

### 🟡 High / Moderate（架构、并发、数据正确性与热点性能，共 15 组，已全部修复）

1. **H1. UI 线程并发安全与未观测异步异常** — [MainPage.Actions.cs](../../src/LearnFast.UI/UI/Pages/MainPage.Actions.cs)、[MainPage.cs](../../src/LearnFast.UI/UI/Pages/MainPage.cs)、[InProcessEventBus.cs](../../src/LearnFast.UI/Composition/InProcessEventBus.cs)、[AppLifecycleCoordinator.cs](../../src/LearnFast.UI/Composition/AppLifecycleCoordinator.cs)：收敛 `RunUiAction` / `RunBackgroundSave` / `DispatchUi` 消除 `.ConfigureAwait(false)` 跨线程改写 `State<T>`；消除 `TriggerCopySample` 同步阻塞异步；文件选择器先于后台 IO 执行；CSV 导入限 10 MB；`CycleMotionLevel()` 落盘持久化；事件总线支持 `DispatchToUi` 与空通道回收；生命周期低内存回调改为线程安全集合并接入 `BuiltinWatercolorObjects.ClearCaches`。
2. **H2. Agent 运行器客户端泄漏、流式延迟、裁剪破坏工具配对与多轮修复失忆** — [ContextTrimmer.cs](../../src/LearnFast.Agent/Harness/ContextTrimmer.cs)、[GuardedChatClient.cs](../../src/LearnFast.Agent/Harness/GuardedChatClient.cs)、[MafCookRoleRunner.cs](../../src/LearnFast.Agent/Harness/MafCookRoleRunner.cs)、[CookPipelineRoleRunner.cs](../../src/LearnFast.Agent/Runners/CookPipelineRoleRunner.cs)、[TutorRoleRunner.cs](../../src/LearnFast.Agent/Runners/TutorRoleRunner.cs)、[AgentToolHelpers.cs](../../src/LearnFast.Agent/Tools/AgentToolHelpers.cs)：统一 `using var guarded` 释放客户端；`GuardedChatClient` 纯文本 chunk 实时流式透传（仅暂存含工具调用的 chunk 直至流结束）并用 `ExceptionDispatchInfo` 保留原始溢出异常；`ContextTrimmer` 按原子 `Assistant(FunctionCall)+Tool(FunctionResult)*` 组裁剪且维护增量 `totalChars`；`CookPipelineRoleRunner` 强制 `request.Timeout` 并保留上轮错误草稿与证据；`TutorRoleRunner` 工具模式传入 `request.History`、无条件传递 `PrepackedSawUntrusted`、缩小 `[C4]` 引用误报；抽出共享 `AgentToolHelpers` 消除工具定义与 JSON 拒收拼接重复。
3. **H3. `AtomicJsonStore` 锁字典无界增长与加密配置缺 `.bak` 回退** — [AtomicJsonStore.cs](../../src/LearnFast.Infrastructure/Persistence/AtomicJsonStore.cs)、[EncryptedConfigStore.cs](../../src/LearnFast.Infrastructure/Persistence/EncryptedConfigStore.cs)：以 128 槽位固定分段 `SemaphoreSlim` 池替换无界 `ConcurrentDictionary<string, SemaphoreSlim>` 并统一协调读写追加；`ComputeNormalizedSha256` 走零分配 UTF-8 路径；基线哈希校验遇文件不存在抛出 `BaselineHashMismatchException`；新增 `WriteBytesAtomicAsync`；`EncryptedConfigStore` 增加 `.bak` 回退，DPAPI 提供者实现 `IDisposable` 在释放时清零内存密钥。
4. **H4. `CookOrchestrator` 并发竞态与事件序列号空洞** — [CookOrchestrator.cs](../../src/LearnFast.Infrastructure/Cook/CookOrchestrator.cs)：校验 `CourseId`/`RunId` 标识符；`RecordFatalStop` 改用 `Interlocked.CompareExchange`；加锁保护 `TopicWorkState` 与单调 `EmitWithSeqAsync`；盲审题干洗牌改为基于 SHA-256 的确定性整型种子。
5. **H5. 跨平台子进程 Windows CP936 编码乱码、子进程泄漏与 OCR 资源释放** — [IngestWorkerProtocol.cs](../../src/LearnFast.Infrastructure/Ingest/IngestWorkerProtocol.cs)、[OcrEngineQueue.cs](../../src/LearnFast.Infrastructure/Ingest/OcrEngineQueue.cs)、[OfficeDocumentReader.cs](../../src/LearnFast.Infrastructure/Ingest/OfficeDocumentReader.cs)、[PdfiumDocumentReader.cs](../../src/LearnFast.Infrastructure/Ingest/PdfiumDocumentReader.cs)、[FileSystemIngestService.cs](../../src/LearnFast.Infrastructure/Ingest/FileSystemIngestService.cs)：Worker 进程读写双端显式指定 UTF-8 无 BOM；`finally` 中确保回收子进程并排空 `stderrTask`；`InProcessIngestJobRunner` 共享单一 `OcrEngineQueue`；`OcrEngineQueue.Dispose()` 加锁释放；`OfficeDocumentReader` 跳过无关媒体二进制解压并用 `ArrayPool` 拒绝重复 ZIP 路径；`PdfiumDocumentReader` 正确解码非 BMP 代理对；大文件哈希改为异步 `SHA256.HashDataAsync`。
6. **H6. SQLite 索引防 DLL 劫持、只读查询零写开销与维度变更重建** — [CourseSearchIndex.cs](../../src/LearnFast.Infrastructure/Sqlite/CourseSearchIndex.cs)、[HybridRetrievalService.cs](../../src/LearnFast.Infrastructure/Retrieval/HybridRetrievalService.cs)、[LocalBgeEmbeddingClient.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalBgeEmbeddingClient.cs)、[RerankService.cs](../../src/LearnFast.Infrastructure/Retrieval/RerankService.cs)：消除 `AllDirectories` 递归扫描 `vec0`（改为静态缓存精确目录）；增加 `PRAGMA busy_timeout=5000` 与 `readOnly` 打开模式（检索跳过建表与 FTS5 探针）；`embedding_dim` 变更时自动重建 `chunk_vectors`；修复 BGE ONNX 会话释放锁间隙并增加在线向量维度一致性与错误回退；`RerankService` 正确上抛调用方取消异常。
7. **H7. FSRS-6 调度器、参数拟合 `IsUndo` 漏洞、Beta 掌握度 `NaN` 泄漏与过期考试劫持今日计划** — [Fsrs6Scheduler.cs](../../src/LearnFast.Core/Scheduling/Fsrs6Scheduler.cs)、[FsrsParameterFitter.cs](../../src/LearnFast.Core/Scheduling/FsrsParameterFitter.cs)、[BetaMasteryCalculator.cs](../../src/LearnFast.Core/Scheduling/BetaMasteryCalculator.cs)、[DailyPlanScheduler.cs](../../src/LearnFast.Core/Scheduling/DailyPlanScheduler.cs)、[MistakeBookManager.cs](../../src/LearnFast.Core/Scheduling/MistakeBookManager.cs)：`DefaultWeights` / `IntervalsDays` 改为 `ImmutableArray` 防止外部篡改；校验有限权重与 `w[20] > 0`，封顶间隔 `36,500` 天并修复跨天学习态复习；`FsrsParameterFitter` 遇 `IsUndo = true` 正确撤销前一条复习记录并在取整后重算 `LossAfter`；`BetaMasteryCalculator` 拦截 `NaN`/非有限参数绝不返回 `"mastered"`；`DailyPlanScheduler` 忽略已过期考试（`diff < 0`）并固定 `GainPerMin` 平局决胜规则；消除 `MistakeBookManager` 与 `MistakeBookScheduler` 重复调度表。
8. **H8. 开放题评分提示注入、增强客户端严格校验与 Tutor/History/Edit 边界加固** — [OpenEndedGradingService.cs](../../src/LearnFast.Infrastructure/Grading/OpenEndedGradingService.cs)、[EnhancerClients.cs](../../src/LearnFast.Infrastructure/Enhancers/EnhancerClients.cs)、[TutorService.cs](../../src/LearnFast.Infrastructure/Tutor/TutorService.cs)、[CourseEditService.cs](../../src/LearnFast.Infrastructure/Editing/CourseEditService.cs)、[FileSnapshotCourseHistoryService.cs](../../src/LearnFast.Infrastructure/History/FileSnapshotCourseHistoryService.cs)、[GitCourseHistoryService.cs](../../src/LearnFast.Infrastructure/Git/GitCourseHistoryService.cs)：学生作答用 `PromptFenceBuilder.WrapUntrustedData` 围栏隔离并释放每次创建的 `IChatClient`；视觉增强强制 MIME 白名单与 `Utf8JsonWriter`；`TutorService` 校验 `TopicId`、`sourceCache` 改为 `ConcurrentDictionary`、有界清理 `_pendingApprovals`（上限 256）；`CourseEditService` 捕获 `BaselineHashMismatchException` 并以原子写完成撤销收尾；`FileSnapshotCourseHistoryService` 加单课并发锁、流式哈希、同步原子写与 `.bak` 兜底；`GitCourseHistoryService` 忽略 `.snapshots/`。
9. **H9. 三期导出注入、日历过期与 LMS URL 编码绕过修复** — [CourseExporter.cs](../../src/LearnFast.Core/Export/CourseExporter.cs)、[StudyCalendarBuilder.cs](../../src/LearnFast.Core/Calendar/StudyCalendarBuilder.cs)、[LmsActionSafetyClassifier.cs](../../src/LearnFast.Core/Security/LmsActionSafetyClassifier.cs)：Markdown 补全 `Diagram`/`FunctionPlot`/`Ask`/`Film` 全块导出；CSV 全列防公式注入（含 `\t`/`\r`/前导空白）与 Anki 行首 `#` 转义；日历正确处理 `todayLocalDate` 逾期项与 `yyyy-MM-dd` 校验；LMS 安全分类器对 `PathAndQuery` 做最多 2 轮 URL 解码拦截 `/%73ubmit`、并为写操作路由增加路径段边界避免误拦 `/files/poster.pdf`。
10. **H10. 契约未知字段前向兼容与 `ReuseKey` 缓存一致性** — [AppConfigPayloads.cs](../../src/LearnFast.Contracts/App/AppConfigPayloads.cs)、[CookPipelinePayloads.cs](../../src/LearnFast.Contracts/Cook/CookPipelinePayloads.cs)、[CoursePayloads.cs](../../src/LearnFast.Contracts/Course/CoursePayloads.cs)、[CourseEditPayloads.cs](../../src/LearnFast.Contracts/Editing/CourseEditPayloads.cs)、[IngestPayloads.cs](../../src/LearnFast.Contracts/Ingest/IngestPayloads.cs)、[LearningPayloads.cs](../../src/LearnFast.Contracts/Learning/LearningPayloads.cs)、[DocumentChunker.cs](../../src/LearnFast.Core/Chunking/DocumentChunker.cs)、[ReuseKeyCalculator.cs](../../src/LearnFast.Core/Cook/ReuseKeyCalculator.cs)：6 个持久载荷补齐 `[JsonExtensionData]`；`DocumentChunker` 支持音频 `time` 定位与 `FormulaRegions`/`FigureRegions`；`ReuseKey` 纳入 `ImageGenerationAvailable`。
11. **H11. 热词纠偏重复替换、三方合并大文本阈值、练习模板负值括号与隐私记忆正则** — [GlossaryHotwordCorrector.cs](../../src/LearnFast.Core/Speech/GlossaryHotwordCorrector.cs)、[ThreeWayMergeEngine.cs](../../src/LearnFast.Core/Editing/ThreeWayMergeEngine.cs)、[ExerciseTemplateEngine.cs](../../src/LearnFast.Core/Exercises/ExerciseTemplateEngine.cs)、[MemorySelectionPolicy.cs](../../src/LearnFast.Core/Tutor/MemorySelectionPolicy.cs)：热词按长度降序单遍替换且跳过规范词本身与 ASCII 单词内部误伤（如 `"trAIn"`）；三方合并先剥离公共前后缀再判断 `4,000,000` DP 阈值；练习模板负数参数自动加括号并改为单遍 `[GeneratedRegex]`；记忆策略扩展 `sk-`/`AIza`/`ghp_` 密钥模式并统一 `IsSensitive` 传递。
12. **H12. 热点集合冻结与分配消除（本地化、词法分词、水彩缓存、TTS 并发计数）** — [AppStrings.cs](../../src/LearnFast.UI/UI/Localization/AppStrings.cs)、[LexicalTokenizer.cs](../../src/LearnFast.Core/Chunking/LexicalTokenizer.cs)、[StudyAndAssessmentState.cs](../../src/LearnFast.UI/State/StudyAndAssessmentState.cs)、[TtsService.cs](../../src/LearnFast.Infrastructure/Speech/TtsService.cs)、[CourseValidator.cs](../../src/LearnFast.Core/Validation/CourseValidator.cs)、[DiagramPrimitives.cs](../../src/LearnFast.Core/Diagrams/DiagramPrimitives.cs)、[PdfLayoutReorderer.cs](../../src/LearnFast.Core/Chunking/PdfLayoutReorderer.cs)、[IngestReviewView.cs](../../src/LearnFast.UI/UI/Pages/IngestReviewView.cs)：`AppStrings` 静态冻结 4 语言字典并增 1/2 参无数组 `Format` 重载；`LexicalTokenizer` 使用 `EnumerateMatches(ReadOnlySpan<char>)` 与 ASCII 快路径并补全希腊字母表；`BuiltinWatercolorObjects` SVG 缓存加上限与 `ClearCaches()`；`TtsService` 使用 `Interlocked` 统计缓存命中与 `InvariantCulture` 缓存键；`CourseValidator` 补齐重复 ID 与全字段表情拦截；`IngestReviewView` CSS 百分比改用 `InvariantCulture`。

### ℹ️ Info / Low（代码清理与零泄漏收口）

- 释放 [BuiltinSampleCourseFactory.cs](../../src/LearnFast.Infrastructure/Cook/BuiltinSampleCourseFactory.cs)、[ScriptedCookFakeChatClient.cs](../../src/LearnFast.Infrastructure/Cook/ScriptedCookFakeChatClient.cs)、[SmokeTestRunner.cs](../../src/LearnFast.App/SmokeTestRunner.cs) 中 4 处临时 `JsonDocument`。
- 为 `ProviderRuntimeMemory._signedReasoningTokens` 增加上限 512 防长会话内存增长；[AudioIngestTranscriber.cs](../../src/LearnFast.Infrastructure/Speech/AudioIngestTranscriber.cs) 改用异步流式 SHA-256。

---

## 4. 架构与工程正向亮点

- ✅ **严格单向依赖**：`Contracts` 零引用，`Core` 仅引用 `Contracts`（无 UI / MAF 依赖），`Agent` 仅引用 `Contracts` + `Core` + MAF，`Infrastructure` 经 Core 接口协作，`UI` 经组合根消费强类型服务。
- ✅ **100% 密封类型与全链路 NativeAOT 源码生成**：全部 `105` 个非抽象业务类与 `189` 个记录类型均为 `sealed`，零运行期 `new Regex(`，零反射序列化，NativeAOT 持续保持 0 `IL/NU/CS/MAAI` 告警。
- ✅ **单一规则源落实**：网络地址策略收口于 `PublicNetworkAddressPolicy` + `SafeHttpClientFactory`，工具公共逻辑收口于 `AgentToolHelpers`，错题间隔收口于 `MistakeBookScheduler`。
- ✅ **零 `async void` 与零区域敏感大小写/字符串比较缺陷**：全仓所有字符串比较均显式指定 `StringComparison`。

---

## 5. 回归测试与全闸门验收实测（2026-12-26）

### 5.1 新增与更新的回归测试

- **新增单元测试**：[CodeReviewHardeningTests.cs](../../tests/LearnFast.Tests/CodeReviewHardeningTests.cs)（6 组测试覆盖 C1/C3/C6/C7/C8/H7/H9/H10/H11/H12，含 40 层嵌套表达式线性耗时、SSRF 私有网段/尾点/IPv6、SVG 分片样式与 CSS 注释绕过、`GradingEngine` 非法答案不抛异常、过期考试不劫持今日计划、`IsUndo` 撤销拟合、CSV 公式中和、LMS URL 编码绕过与热词边界）。
- **新增集成测试**：[CodeReviewHardeningIntegrationTests.cs](../../tests/LearnFast.IntegrationTests/CodeReviewHardeningIntegrationTests.cs)（8 组测试覆盖 C2/C4/C5/C9/H2/H3/H4/H6/H8，含加密配置跨重启持久加载、`.lfpack` 超大清单/非法 SVG/目录冲突拒收、`CookToolRegistry` 宿主引用锁定与非法 `TopicId` 拦截、`ContextTrimmer` 原子工具组裁剪、`GuardedChatClient` 纯文本零缓冲流式输出、`CourseSearchIndex` 只读查询与维度切换重建、`FileSnapshotCourseHistoryService` 并发提交与 `AtomicJsonStore` 缺失基线异常）。
- **既有测试修正**：[Phase3M31M32Tests.cs](../../tests/LearnFast.Tests/Phase3M31M32Tests.cs)（原断言未扣除 1 条 `IsUndo` 撤销记录，由 `40` 更正为 `39`）、[AndroidReadinessAndResponsiveUiTests.cs](../../tests/LearnFast.IntegrationTests/AndroidReadinessAndResponsiveUiTests.cs)（`DesktopAppRuntime` 现注册内置水彩缓存清理回调，清理次数断言由 `1` 更新为 `>= 2`）。

### 5.2 验收闸门执行结果

| 闸门 | 复现命令 | 实测结果 | 状态 |
|---|---|---|---|
| **G1 构建** | `dotnet build LearnFast.slnx --no-restore` | 全 8 工程 **0 个警告，0 个错误** | PASS |
| **G2 全量测试** | `dotnet test --solution LearnFast.slnx --no-build` | **总计 239，通过 239，失败 0，跳过 0**（`LearnFast.Tests`: 127、`LearnFast.IntegrationTests`: 112，耗时 `6s 527ms`） | PASS |
| **G5 性能微基准** | `dotnet test --project tests/LearnFast.IntegrationTests/LearnFast.IntegrationTests.csproj --no-build --filter-class LearnFast.IntegrationTests.G5PerformanceBenchmarkTests --output Detailed` | 5/5 通过：`daily_plan_1000cards_20topics_avg_ms = 0.067`（< 10 ms）、`math_expression_avg_ms = 0.042`（< 5 ms）、`lexical_retrieval_1000blocks_avg_ms = 1.880`（< 60 ms）、`watercolor_frame_and_svg_avg_ms = 0.005`（< 4 ms） | PASS |
| **Release NativeAOT** | `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` + `verify_publish.cs` + `LearnFast.exe --smoke-test` | `LearnFast.exe`（`65.18 MB`），`IL/NU/CS/MAAI` 告警数 **0**，`--smoke-test` **5/5 PASS** | PASS |

---

## 6. 汇总表与后续非阻塞建议

| 严重度 | 发现数 | 已修复 | 代表性关键问题 |
|---|---:|---:|---|
| 🔴 Critical | 9 | 9 | 表达式 $O(2^N)$ DoS、加密配置重启未加载、SSRF 建连前 IP 校验、HTTP 429 UAF、不变量 2 引用锁定、SVG 分片绕过、`.lfpack` 导入安全 |
| 🟡 High / Moderate | 15 组 | 15 组 | UI 线程安全、Agent 客户端泄漏与原子裁剪、SQLite 只读与防劫持、FSRS `IsUndo`、过期考试调度、UTF-8 子进程与热点 `FrozenDictionary`/`FrozenSet` |
| ℹ️ Info / Low | 2 组 | 2 组 | `JsonDocument` 显式释放、推理缓存上限与异步流式哈希 |

### 后续非阻塞建议（留作独立增量）

1. **Core / State 残留诊断文案本地化**：`DailyPlanScheduler`、`CourseWorkflowState`、`ExerciseCardState.GetLiveParsePreview`、`DictationController.StatusMessage` 中少量状态/诊断提示字符串可在下一轮 i18n 增量中统一改为强类型码表由 UI 层映射。
2. **超大 PDF 流式页读取**：`PdfiumDocumentReader.ReadAllPages` 当前一次返回页列表；若后续在移动端常态处理 500 页以上高 DPI 扫描 PDF，可演进为逐页回调落盘以进一步压低峰值内存。
3. **非 Windows 平台安全主密钥提供者**：`DesktopAppRuntime.DefaultMasterKeyProviderFactory` 接缝已就位，待 Android 工作负载或 macOS 构建就绪后接入 `AndroidKeyStore` / Keychain 持久化实现。

---

## 7. 二轮功能收口与热点性能优化（2026-12-26）

### 7.1 已落地的未完成功能补齐

1. **本地 ONNX 嵌入（BGE Small INT8）与交叉编码器重排（BGE Reranker Base INT8）全链路接线** — [LocalModelLocator.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalModelLocator.cs)、[LocalBgeRerankClient.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalBgeRerankClient.cs)、[RerankService.cs](../../src/LearnFast.Infrastructure/Retrieval/RerankService.cs)、[HybridRetrievalService.cs](../../src/LearnFast.Infrastructure/Retrieval/HybridRetrievalService.cs)、[DesktopAppRuntime.cs](../../src/LearnFast.UI/Composition/DesktopAppRuntime.cs)、[MainPage.cs](../../src/LearnFast.UI/UI/Pages/MainPage.cs)：实现 `SentencePieceTokenizer` + XLM-RoBERTa fairseq 偏移映射与 SHA-256 核验、组合根加密配置持久化（`embedding/config.enc`、`rerank/config.enc`）与动态配置委托、设置页切换与四语言文案完备性、以及低内存 ONNX 会话与水彩背景缓存释放。缺省仍保持关闭以守护 G7 基线。
2. **本地 Silero VAD 语音活动检测服务** — [ISpeechServices.cs](../../src/LearnFast.Core/Abstractions/ISpeechServices.cs)、[SileroVadService.cs](../../src/LearnFast.Infrastructure/Speech/SileroVadService.cs)：以预分配固定张量缓冲（`x[1,512]`、`h[2,1,64]`、`c[2,1,64]`）实现逐帧人声概率、语音段检测、PCM16 解码与静音裁剪，缺权重时静默降级不阻断主路径。
3. **界面语言切换即时更新窗口标题** — [MainPage.cs](../../src/LearnFast.UI/UI/Pages/MainPage.cs)：`SetLanguage` 与 `OnMount` 同步写回 `HostWindow.Title` / `WindowManager.MainWindow.Title` 及回调，切换中/英/日/韩无需重启即可更新窗口标题。
4. **FSRS-6 遗忘上限规范对拍** — [Fsrs6Scheduler.cs](../../src/LearnFast.Core/Scheduling/Fsrs6Scheduler.cs)、[Fsrs6OfficialParityTests.cs](../../tests/LearnFast.Tests/Fsrs6OfficialParityTests.cs)：`NextForgetStability` 补齐官方 FSRS-6 上限 `s / exp(w[17] * w[18])`，防止遗忘后立即同日 Good 推高稳定度，并补充高保留率边界回归测试。

### 7.2 热点路径性能与内存优化

- **SQLite 检索与建库**（[CourseSearchIndex.cs](../../src/LearnFast.Infrastructure/Sqlite/CourseSearchIndex.cs)）：`Search()` 消除 N+1 逐条查表改为单次 `WHERE chunk_id IN (...)` 批量查询；`RebuildAtomically()` 复用词频 `Dictionary<string, int>`（`CollectionsMarshal.GetValueRefOrAddDefault`）与单块 `byte[]` 向量缓冲替代每段 `GroupBy` 与 `.ToArray()`；只读查询校验 `chunk_vectors` 存在性与维度匹配，避免先词法建库后开嵌入报错。
- **词法分词、RRF 与文档切片**（[LexicalTokenizer.cs](../../src/LearnFast.Core/Chunking/LexicalTokenizer.cs)、[DocumentChunker.cs](../../src/LearnFast.Core/Chunking/DocumentChunker.cs)）：停用词改用 `FrozenSet.GetAlternateLookup<ReadOnlySpan<char>>()` + `stackalloc` 零堆分配过滤；`ReciprocalRankFusion` 使用 `CollectionsMarshal` 与原地 `List.Sort`；`DocumentChunker` 改用 `ArrayPool<byte>.Shared` + `stackalloc byte[32]` 零分配 UTF-8 SHA-256 哈希。
- **嵌入与重排推理**（[LocalBgeEmbeddingClient.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalBgeEmbeddingClient.cs)、[LocalBgeRerankClient.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalBgeRerankClient.cs)）：长度排序分桶微批推理（批大小 8）+ `ArrayPool<long>` 复用张量输入 + `System.Numerics.Vector<float>` SIMD 向量化 L2 归一化。
- **调度与 Beta 掌握度**（[Fsrs6Scheduler.cs](../../src/LearnFast.Core/Scheduling/Fsrs6Scheduler.cs)、[BetaMasteryCalculator.cs](../../src/LearnFast.Core/Scheduling/BetaMasteryCalculator.cs)）：`BuildDailyQueue` 改为单遍分区 + 预计算 `Retrievability` 排序；`BetaQuantile` 将 `LogBeta = LogGamma(a)+LogGamma(b)-LogGamma(a+b)` 提升至 40 次二分循环外，消除每次 `Summarize()` 240 次冗余 Lanczos 计算；移除热点 `ToLowerInvariant()` 分配。
- **UI 原语零数组渲染**（[UiPrimitives.cs](../../src/LearnFast.UI/UI/Components/UiPrimitives.cs)、[MainPage.cs](../../src/LearnFast.UI/UI/Pages/MainPage.cs)）：`SectionCard` / `AccentCallout` / `EmptyPanel` 升级 C# 13 `params ReadOnlySpan<Node>`（`params Node[]` 归零）；`FormatMathDisplay` 增加 `SearchValues<char>` 快路径跳过无公式字符时的 21 次 `.Replace()`；`SoftHexBorder` / `LocalizeStatus` / `HandleShortcut` 全面改为 `ReadOnlySpan<char>` 零子串分配。

### 7.3 二轮验证实测（2026-12-26）

| 闸门 | 实测结果 | 状态 |
|---|---|---|
| **G1 构建** | `dotnet build LearnFast.slnx --no-restore`：全 8 工程 **0 警告，0 错误** | PASS |
| **G2 全量测试** | `dotnet test --solution LearnFast.slnx --no-build`：**258/258 通过**（`LearnFast.Tests`: 128，`LearnFast.IntegrationTests`: 130，含真实本地 ONNX 权重端到端验收） | PASS |
| **G5 独立微基准** | `daily_plan_1000cards_20topics_avg_ms = 0.052 ms`（较 0.067 ms 再降 22%，预算 < 10 ms）、`math_expression_avg_ms = 0.044 ms`（< 5 ms）、`lexical_retrieval_1000blocks_avg_ms = 2.058 ms`（< 60 ms）、`watercolor_frame_and_svg_avg_ms = 0.006 ms`（< 4 ms） | PASS |
| **Release NativeAOT** | `LearnFast.exe`（`65.64 MB`），`verify_publish.cs` **0 `IL/NU/CS/MAAI` 告警**，`--smoke-test` **5/5 PASS** | PASS |
| **UI 国际化 hygiene** | `src/LearnFast.UI/UI/`（排除 `Localization/`）硬编码中文字符串字面量 **0 处**；4 语言字典键 100% 对等 | PASS |

> ⚠️ **Disclaimer:** These results are generated by an AI assistant and are non-deterministic. Findings may include false positives, miss real issues, or suggest changes that are incorrect for your specific context. Always verify recommendations with benchmarks and human review before applying changes to production code.
