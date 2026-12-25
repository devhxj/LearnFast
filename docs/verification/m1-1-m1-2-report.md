# 一期 M1.1 / M1.2 实现与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M0 验证报告](m0-report.md)

> 记录原则：仅记录已实际执行的构建、测试与发布结果；尚未接入或待对拍的事项单独列为「未完成 / 待补」，不预填结论。

## 验证环境与命令（2026-12-25）

- 工具链：.NET SDK `11.0.100`（`global.json` 原生 MTP 模式）、Windows 11 `10.0.26300`、x64 Release NativeAOT（`IlcInstructionSet=avx2`）。
- 构建（G1）：`dotnet build LearnFast.slnx --no-restore` → **0 警告、0 错误**。
- 全量测试（G2）：`dotnet test --solution LearnFast.slnx --no-build` → **101/101 通过**（`LearnFast.Tests`: 80、`LearnFast.IntegrationTests`: 21、`0` 失败、`0` 跳过，耗时 `5s 633ms`）。
- NativeAOT 发布与校验：
  - `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot` → 退出码 `0`。
  - `dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log` → `PASS`，无 `IL/NU/CS/MAAI` 告警或错误；产出 `LearnFast.exe`（`19.56 MB`）、`e_sqlite3.dll`（`1.88 MB`）、`vec0.dll`（`0.27 MB`）。
  - `artifacts\win-x64-aot\LearnFast.exe --smoke-test` → `PASS`（5/5，`headless 640x360`）。

## 已落地范围

### M1.1 持久化底座与契约扩展

- 契约与源生成注册：[CoursePayloads.cs](../../src/LearnFast.Contracts/Course/CoursePayloads.cs)、[IngestPayloads.cs](../../src/LearnFast.Contracts/Ingest/IngestPayloads.cs)、[LearningPayloads.cs](../../src/LearnFast.Contracts/Learning/LearningPayloads.cs)、[AppConfigPayloads.cs](../../src/LearnFast.Contracts/App/AppConfigPayloads.cs)、[ContractsJsonContext.cs](../../src/LearnFast.Contracts/Serialization/ContractsJsonContext.cs)。均保留 `[JsonExtensionData]` 以无损透传未知顶层键与未知块。
- 抽象与路径沙箱：[IPersistenceServices.cs](../../src/LearnFast.Core/Abstractions/IPersistenceServices.cs)、[PathSandbox.cs](../../src/LearnFast.Core/Security/PathSandbox.cs)（拒绝根目录、盘符、`..`、重解析点与非法标识符）。
- 持久化实现：
  - [AtomicJsonStore.cs](../../src/LearnFast.Infrastructure/Persistence/AtomicJsonStore.cs)：去 BOM 与 CRLF/CR → LF 归一化 SHA-256、临时文件刷盘（`Flush(flushToDisk: true)`）+ `File.Replace` 生成 `.bak`、主文件损坏时回退读 `.bak`（不覆盖损坏原文件）、高于支持版本的 `schema_version` 拒存、基线哈希并发校验与 JSONL 追加。
  - [EncryptedConfigStore.cs](../../src/LearnFast.Infrastructure/Persistence/EncryptedConfigStore.cs)：`LFEC` 头 + AES-256-GCM 认证加密（篡改密文即抛 `CryptographicException`），落盘同样执行刷盘与 `.bak` 替换；`WindowsDpapiMasterKeyProvider` 采用 `LibraryImport` 直调 `crypt32.dll` / `kernel32.dll`（`LearnFast.Infrastructure.csproj` 因此开启 `AllowUnsafeBlocks` 供源生成桩使用），加 `Lock` 保护并发初始化、`File.Move(..., overwrite: false)` 防覆盖已有主密钥，并在释放前清零非托管明文缓冲。
  - [FileSystemCourseRepository.cs](../../src/LearnFast.Infrastructure/Persistence/FileSystemCourseRepository.cs)：按 `Courses/<courseId>/` 读写清单、分主题文件、资料、进度、复习快照与日志、试卷；读资料时若 `RawSha256 != ConfirmedRawSha256`，自动把已确认页退回 `pending_check` 并清空 `ConfirmedRawSha256`（不变量 3）。
- 集成测试：[PersistenceAndEncryptionTests.cs](../../tests/LearnFast.IntegrationTests/PersistenceAndEncryptionTests.cs)（3 个用例覆盖原子备份恢复、未知键/未来块透传、高版本拒存、基线哈希冲突、AES-GCM 篡改拒绝、Windows DPAPI 往返、哈希变化自动失效与 `reviews.jsonl` 追加）。

### M1.2 Core 纯领域逻辑与校验器

- 数学表达式与判分：[MathExpressionEngine.cs](../../src/LearnFast.Core/Grading/MathExpressionEngine.cs)（AST、LaTeX 规范化、隐式乘法、右结合幂、`-x^2` 惯例、整数域采样、输入长度 512 / 嵌套深度 32 护栏、曲线采样）、[GradingEngine.cs](../../src/LearnFast.Core/Grading/GradingEngine.cs)（一期 6 种题型、五态结论、永不抛异常、语言课严格「差一点」判 0 分不泄答案、分数/带分数/百分数/科学计数/单位换算、`SelfCheckAnswerKey`）。
- 调度与掌握度：[Fsrs6Scheduler.cs](../../src/LearnFast.Core/Scheduling/Fsrs6Scheduler.cs)（FSRS-6 21 参数模型、幂律遗忘曲线、同日/跨日公式、学习/重学步、`BuildDailyQueue`、`Undo`）、[BetaMasteryCalculator.cs](../../src/LearnFast.Core/Scheduling/BetaMasteryCalculator.cs)（指数半衰期衰减、闪卡证据封顶 6 次、80% 可信区间、模拟考权重更高、错题本 1/3/7/16/35 天五阶段、`ConceptMasteryTracker` 两次独立首答正确）、[DailyPlanScheduler.cs](../../src/LearnFast.Core/Scheduling/DailyPlanScheduler.cs)（复习 ≤40%、错题 ≤30%、冷启动诊断、考前 3–7 天模考 / ≤2 天公式收口、按每分钟期望提分排入、75% 阶梯选题并排除 `disputed`）。
- 课程校验：[CourseValidator.cs](../../src/LearnFast.Core/Validation/CourseValidator.cs)（证据集白名单 + 清单引用 + 非空 `quote`、答案自检、禁表情、近似题缺容差、短答提示防泄答案、重复题指纹、`film` 标题唯一、SVG 兜底走 `SvgProfileValidator`、块长度读取 `CourseScaleLimits.MaxBlockChars`）。
- 单元测试：[MathExpressionAndGradingTests.cs](../../tests/LearnFast.Tests/MathExpressionAndGradingTests.cs)（65 组表达式等价/反例/边界/格式错误用例 + 深度/长度护栏 + 6 题型 5 态判分）、[Fsrs6AndSchedulingTests.cs](../../tests/LearnFast.Tests/Fsrs6AndSchedulingTests.cs)、[CourseValidatorAndSandboxTests.cs](../../tests/LearnFast.Tests/CourseValidatorAndSandboxTests.cs)。

## 本轮修复记录

1. `MathExpressionEngine.cs`：`ExpandFrac` 的 7 段 `string.Concat` 命中 `params object?[]` 导致 `CS1503`，改为跨度插值字符串 `$"..."`。
2. `MathExpressionEngine.cs`：`ComputeComb` 对 `0 <= n < k` 原先返回 `NaN`，导致 `comb(n, 1)` 在整数锚点 `n = 0` 处误判 `NotEquivalent`；改为遵循组合数学通用约定返回 `0.0`（负整数与 `n > 60` 仍返回 `NaN`），并补充 `comb(0, 1)`、`comb(n, 2)` 与 `comb(-1, 1)` 边界用例。
3. `LearnFast.Infrastructure.csproj` 与 `EncryptedConfigStore.cs`：`LibraryImportGenerator` 生成的 DPAPI 桩代码要求 `/unsafe`，在项目文件补充 `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` 与原因注释，并补齐落盘刷盘、并发锁、`overwrite: false` 防覆盖与非托管明文缓冲清零。
4. `CourseValidator.cs`：`ValidateBlock` 改为读取 `_limits.MaxBlockChars`，消除对 `8_000` 的重复硬编码。

## 未完成 / 待补事项

- **FSRS-6 官方测试向量对拍未运行**：当前仅验证幂律保留率、初始稳定度单调性、同日/跨日演化与撤销快照等不变量，尚未导入 `open-spaced-repetition` FSRS-6 官方 JSON 向量做逐位对拍。
- **`LibGit2Sharp` 课程包 Git 快照提交未接入**：`LibGit2Sharp 0.32.0` 已在 CPM 锁定，但仓储层尚未接入自动提交封装（随 M1.4 定稿与 M1.7 打包接入）。
- **App 级事件总线与 `IDispatcher` 线程切换未接入**：随 M1.5 桌面壳接入。
- **M0 遗留外部条件事项仍待补**：真实桌面 D3D11 GPU / `--software` 启动、真实在线 API Key（V10/V14）、真人 50 句口述与 WER（V15）、真实中文语音权重与听感对比（V5）、真实白板/讲义 OCR CER（V6）、PDFium 实测（V7）、BGE/重排 ONNX 全链路耗时（V9）、真实付费 200 页账单（V13）。
