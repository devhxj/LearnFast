# 一期 M1.3 实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M0 验证报告](m0-report.md) · [M1.1/M1.2 报告](m1-1-m1-2-report.md)

> 记录原则：仅填写已实际执行的构建、测试、基准与发布观测结果；尚未在真实语料/真实 ONNX 权重/实机 GPU 上验证的事项单独列为「未完成 / 待补」，不预填结论。

## 验证环境与结果（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- 新增锁定包（`Directory.Packages.props`）：
  - `bblanchon.PDFium.Win32` `162.0.8230`（MIT；含 `pdfium.dll`，PDFium 本体为 BSD-3-Clause）
  - `Sdcb.SimdCodecs` `2.1.0`（MIT；已核对 `project.assets.json` 未引入 `Heif` 子包）
  - `Sdcb.SimdPaddleOCR` `3.0.0` + `Sdcb.SimdPaddleOCR.Models.ChineseV6Small` `1.0.0`（Apache-2.0；此前在 M0 探针验证）
  - `Microsoft.ML.OnnxRuntime` `1.32.0` + `Microsoft.ML.Tokenizers` `2.0.0`（MIT；已在 CPM 锁定，本轮正式接入 `LearnFast.Infrastructure`）
- **G1 构建**：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**。
- **G2 全量测试**：`dotnet test --solution LearnFast.slnx --no-build` → `Passed: 108, Failed: 0, Skipped: 0`（`LearnFast.Tests`: 84、`LearnFast.IntegrationTests`: 24，耗时 `10s 184ms`）。
- **G5 千段 FTS5 检索微基准**（Debug，含开库、`PRAGMA`、FTS5 探测、分词、BM25、RRF、关库与定位解析）：`[G5] 1000-chunk FTS5 lexical search: 43 ms`（低于 `< 60 ms` 红线）。
- **Release `win-x64` NativeAOT 发布与校验**：
  - `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` → 退出码 `0`。
  - `dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log` → `PASS`，无 `IL/NU/CS/MAAI` 告警或错误。
  - 产物：`LearnFast.exe`（`60.13 MB`，含内嵌 `ChineseV6Small` OCR 模型）、`e_sqlite3.dll`（`1.88 MB`）、`vec0.dll`（`0.27 MB`）、`pdfium.dll`（`7.51 MB`）、`onnxruntime.dll`（`19.65 MB`）。
  - `artifacts\win-x64-aot\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。
  - `artifacts\win-x64-aot\LearnFast.exe --ingest-worker` `hello` 握手 → 退出码 `0`，返回 `{"job_id":"aot-1","kind":"result","current_page":0,"total_pages":0,"message":"ingest-worker:v1"}`（另验证非法 JSON 帧返回结构化 `error` 帧不崩溃）。

## 已落地范围

### 契约与 Core 纯领域逻辑

- [LearnFastDomainConstants.cs](../../src/LearnFast.Contracts/LearnFastDomainConstants.cs)：新增 `SourceKinds`（`pdf` / `image` / `pptx` / `docx` / `subtitle` / `topic_seed`）。
- [RetrievalConfigPayloads.cs](../../src/LearnFast.Contracts/App/RetrievalConfigPayloads.cs) + [ContractsJsonContext.cs](../../src/LearnFast.Contracts/Serialization/ContractsJsonContext.cs)：新增 `EmbeddingConfigPayload` 与 `RerankConfigPayload` 并注册源生成序列化。
- [IIngestAndRetrievalServices.cs](../../src/LearnFast.Core/Abstractions/IIngestAndRetrievalServices.cs)：定义 `IIngestService`、`IEmbeddingClient`、`IRerankService`、`IRetrievalService` 与跨层 `RetrievalHit`。
- [IPersistenceServices.cs](../../src/LearnFast.Core/Abstractions/IPersistenceServices.cs)：向 `ICourseRepository` 补充 `GetCourseDirectory(string courseId)` 供读取与检索服务获取受沙箱保护的课程目录。
- [DocumentChunker.cs](../../src/LearnFast.Core/Chunking/DocumentChunker.cs)：仅对 `confirmed` 页执行确定性段落切分（本地上限 `480` 字符、在线 `1800` 字符），输出 `page` / `slide` / `time` 强类型定位与 `sources_fingerprint`。
- [PdfLayoutReorderer.cs](../../src/LearnFast.Core/Chunking/PdfLayoutReorderer.cs)：字符聚行（按行内非空白字符中位宽度 `× 0.55` 估空格阈值，宽缝隙 `> 0.06` 拆栏，CJK 相邻不插空格）、双栏识别重排与跨页重复页眉页脚（归一化数字）剥离。

### 读取隔离、PDFium、OCR 与字幕解析

- [PdfiumDocumentReader.cs](../../src/LearnFast.Infrastructure/Ingest/PdfiumDocumentReader.cs)：`LibraryImport("pdfium")` 直封 PDFium C ABI（按头文件核对 `FPDF_LoadMemDocument`、`FPDF_GetLastError`、`FPDFText_GetCharBox`、`FPDF_RenderPageBitmap` 等签名），静态锁串行调用，左下角坐标归一化翻转为左上角 `[0,1]`，经 `Sdcb.SimdCodecs` 输出 PNG。
- [OcrEngineQueue.cs](../../src/LearnFast.Infrastructure/Ingest/OcrEngineQueue.cs)：独占 `SemaphoreSlim(1, 1)` 串行化 OCR 队列，懒加载 `ChineseV6SmallModels.Default`（设 `SpaceGapRatio = 0.3f` 保留中英/数字间隙），自动应用 EXIF 方向，支持 `normalizedCropBox` 局部裁剪重识别；采用 `PaddleOcrDetectionBox` 与 `RecognitionScore`。
- [SubtitleParser.cs](../../src/LearnFast.Infrastructure/Ingest/SubtitleParser.cs)：纯托管 `.srt` / `.vtt` 解析、标签剥离与约 30 秒时间段聚合。
- [IngestWorkerProtocol.cs](../../src/LearnFast.Infrastructure/Ingest/IngestWorkerProtocol.cs)：保留 M0 V7 兼容接口，扩展 `ingest_source`、`ocr_region`、`cancel` 与 `stderr` 异步排空（防管道死锁）；子进程仅写 `StagingDir` 暂存图。
- [FileSystemIngestService.cs](../../src/LearnFast.Infrastructure/Ingest/FileSystemIngestService.cs)：主进程独占落盘，校验暂存图单段文件名/大小/PNG 魔数头，失败或崩溃清理暂存目录，未开 OCR 或无文字页显式标 `pending_ocr`，支持零资料 `CreateTopicSeedAsync`。

### 混合检索、FTS5 / 倒排回退与重排

- [CourseSearchIndex.cs](../../src/LearnFast.Infrastructure/Sqlite/CourseSearchIndex.cs)：新增 `GetMeta(string)`、`forceManagedInvertedIndex` 开关；词法查询优先走 `FTS5` `bm25(chunks_fts)`（全词元双引号转义），FTS5 不可用或缺失时自动退回纯托管 `inverted_postings`。
- [LocalBgeEmbeddingClient.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalBgeEmbeddingClient.cs)：`LocalBgeEmbeddingClient`（`IntraOpNumThreads = 6` 当逻辑处理器 > 12、`[CLS]` 池化 + L2 归一化、缺权重安全报不可用）与 `HybridEmbeddingClient`（按 `provider_type` 在 `disabled` / `local` / `online` 间分派）。
- [RerankService.cs](../../src/LearnFast.Infrastructure/Retrieval/RerankService.cs)：支持 `disabled` 与需显式 `online_consent` 的 Cohere/百炼兼容接口（失败/超时静默回退），并提供 `VerifyModelFileSha256` 校验。
- [HybridRetrievalService.cs](../../src/LearnFast.Infrastructure/Retrieval/HybridRetrievalService.cs)：仅从已确认页构建 `index.sqlite`（单写事务原子提交，嵌入中途失败整体退回纯词法），检索按「词法 + 可选向量 → RRF → 可选重排」执行，强制钳制候选数 `2..40` 与返回数 `1..20`。
- [LlmEndpoint.cs](../../src/LearnFast.Infrastructure/Llm/LlmEndpoint.cs) 与 [InfrastructureJsonContext.cs](../../src/LearnFast.Infrastructure/Serialization/InfrastructureJsonContext.cs)：补充 `TryValidatePublicHttpsUri` 并注册在线检索 DTO 源生成上下文。

### 新增测试

- [ChunkingAndLayoutTests.cs](../../tests/LearnFast.Tests/ChunkingAndLayoutTests.cs)（4 个单测：切片确定性与未确认页隔离、双栏重排与重复页眉页脚剥离、宽缝隙拆栏与 CJK 紧接、窄拉丁字形不误插空格）。
- [IngestAndRetrievalM13Tests.cs](../../tests/LearnFast.IntegrationTests/IngestAndRetrievalM13Tests.cs)（3 个集成测试：`.srt`/`.vtt` 解析；真实 `--ingest-worker` 子进程跑通最小合法 PDF 1.4、损坏 PDF 隔离、路径穿越 PPTX 拒绝、图片关闭 OCR 标 `pending_ocr`、字幕、`topic_seed` 与改哈希确认态自动失效；FTS5 G5 千段微基准、`inverted_postings` 回退、假嵌入 + 真实 `sqlite-vec` RRF + 重排翻转与失败回退、SHA-256 校验与 `LocalBgeEmbeddingClient` 缺权重降级）。

## 本轮修复记录

1. `DocumentChunker.cs`：将 `SourceLocatorPayload` 属性名从误写的 `StartSeconds`/`EndSeconds`/`Page`（幻灯片分支）对齐为契约字段 `Start`/`End`/`Slide`。
2. `IngestWorkerProtocol.cs`：保留 3 参数兼容重载 `RunSingleJobAsync(request, timeout, cancellationToken)`，不破坏 M0 V7 既有测试。
3. `OcrEngineQueue.cs`：反射核对 `Sdcb.SimdPaddleOCR 3.0.0` 程序集后，将 `internal PointD`、`line.Score` 和 `result.Lines.Count` 修正为 `PaddleOcrDetectionBox`、`line.RecognitionScore` 和 `result.Lines is { Length: > 0 }`。
4. `PdfLayoutReorderer.cs`：真实 PDFium 测试捕获比例字体窄字形（`r`/`l`）旁误插空格问题（`"Refe rence Ang l e 30 deg"`），改为按行内非空白字符中位宽度的 `0.55` 倍估计隐式空格阈值，并补回归单测。

## 未完成 / 待补事项

- **真实 BGE Small / BGE Reranker INT8 ONNX 权重实测未运行**：本轮仅验证代码路径与 `LocalBgeEmbeddingClient` 缺权重降级及 `sqlite-vec` + 假嵌入/假重排全链路，尚未随仓库提供真实 `model.onnx` / `vocab.txt` 测端到端嵌入+重排耗时（G5 `< 350 ms`）。
- **真实 OCR 准确率与复杂版式未实测**：尚未用真实印刷讲义、双栏学术论文 PDF 与手写白板照片测量 OCR CER 与 `DocLayoutV4` / `TableStructure` 链路（当前先接入 `ChineseV6Small` 主 OCR 引擎）。
- **打包体积优化与许可全文生成留待 M1.7**：`LearnFast.exe` 当前 `60.13 MB`（含内嵌 `ChineseV6Small` 模型），`onnxruntime.dll`（`19.65 MB`）随核心包复制；M1.7 打包阶段需按 `04` 决策核实是否拆分 ONNX 运行库并生成第三方许可全文（含 `bblanchon.PDFium.Win32` / PDFium / `Sdcb.SimdCodecs` / `Sdcb.SimdPaddleOCR`）。
- **M1.1/M1.2 与 M0 既有未完成项仍有效**：FSRS-6 官方 JSON 向量对拍、`LibGit2Sharp` 快照封装、App `IDispatcher` 事件总线、真实 API Key（V10/V14）、真人 50 句口述与 WER（V15）、中文语音权重听感对比（V5）、真实 200 页付费账单（V13）与手动桌面窗口双模式启动。
