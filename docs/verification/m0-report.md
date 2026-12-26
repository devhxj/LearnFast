# M0 技术验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md)

> 记录原则：只填写实际执行过的命令与观测结果；凡依赖外部 API Key、真人麦克风、真实白板照片/200 页付费讲义或人工听感的事项，明确标为「待外部条件实测」，不预填结论。

## 测试环境基线（2026-12-25）

| 项 | 实测值 |
|---|---|
| 操作系统 | Microsoft Windows 11 家庭版 中文版 `10.0.26300`（Build 26300） |
| CPU | `12th Gen Intel(R) Core(TM) i5-12500H`（16 逻辑处理器） |
| 内存 | `31.7 GB` |
| .NET SDK | `11.0.100`（`global.json` 锁定 `rollForward: disable`，`test.runner: Microsoft.Testing.Platform`） |
| Git | `2.53.0.windows.1` |
| NuGet 源 | 主仓库 `nuget.config` 锁定单源 `https://api.nuget.org/v3/index.json`；大体积探针临时在 `artifacts/m0-probes/` 下使用 `huaweicloud` 镜像 |

### 已锁定精确包版本（`Directory.Packages.props`）

| 包 | 精确版本 | 备注 |
|---|---|---|
| `AwAUI` / `AwAUI.Desktop.App` / `AwAUI.Headless` / `AwAUI.Svg` | `0.3.20` | 在线最新已达 `0.3.22`，本阶段锁定 `0.3.20` |
| `AwAUI.Arc.Core` / `StreamMark` / `Mermaid` / `RaTeX` | `0.3.9` | 依赖 `AwAUI 0.3.20` |
| `RaTeX` | `1.0.0` | 含 `win-x64` 原生库 `ratex_ffi.dll` 与完整许可清单 |
| `Microsoft.Agents.AI` / `.Harness` / `.Workflows` | `1.29.0` | `net11.0` |
| `Microsoft.Extensions.AI` / `.Abstractions` | `11.0.1` | 与 MAF `1.29.0` 对齐 |
| `Microsoft.Data.Sqlite` / `sqlite-vec` | `11.0.1` / `0.1.7-alpha.2.1` | 产出 `e_sqlite3.dll` 与 `vec0.dll` |
| `Microsoft.ML.OnnxRuntime` / `Microsoft.ML.Tokenizers` / `LibGit2Sharp` | `1.32.0` / `2.0.0` / `0.32.0` | 已锁定版本号（待 M1.3 / M1.7 接入） |
| `xunit.v3.mtp-v2` / `Microsoft.Testing.Platform` | `4.0.4` / `2.5.3` | 原生 MTP 模式 |

---

## V1–V15 总览

| 编号 | 批次 | 状态 | 实测结论摘要 | 待补实测（外部条件） |
|---|---|---|---|---|
| V1 | A | **部分通过** | 7 工程 0 警告 0 错误；NativeAOT `LearnFast.exe` **`18.80 MB`** + `e_sqlite3.dll`（1.88 MB）+ `vec0.dll`（0.27 MB）；0 条 `IL/NU/CS/MAAI` 告警；无头 `--smoke-test` 5/5 PASS | 真实桌面 D3D11 GPU 与 `--software` 窗口启动、许可全文自动生成与 `.pdb` 剥离 |
| V2 | A | **通过** | MAF `1.29.0` Harness 流式工具调用、前缀缓存用量、截断工具调用拦截、上下文 75% 裁剪与 50% 激进重试、结束原因四态分离、Workflows 检查点写出与重启恢复均通过（含 NativeAOT `--smoke-test`） | — |
| V3 | B | **通过** | **许可证已核实**（`RaTeX 1.0.0` MIT、上游 `erweixin/RaTeX` MIT、KaTeX 字体 SIL OFL 1.1、Rust 依赖全部 MIT / Unicode-3.0）；分式/根式/求和/积分/矩阵在**上游 `RaTeX.Ratex` 与 `AwA.Arc.StreamMark.RaTeXEngine` 直连均 5/5 PASS** | 需将 `RaTeX` 原生库与许可全文正式纳入主 App 发布分包 |
| V4 | B | **通过** | `StreamMark.Mermaid.MermaidRenderer.RenderSvg` 全量 **24/24 种图 PASS（`FAIL: none`，总耗时 359 ms）** | 界面级视觉排版观感待 M1.7 截图验收 |
| V5 | D | **探针通过（发现冲突）** | `sherpa-onnx 2.0.4` 与 `KokoroSharp.CPU 0.8.5` 均 0 告警完成最小 NativeAOT 发布；**关键发现**：`sherpa-onnx` 带 `onnxruntime.dll 1.28.2`（16.97 MB），`KokoroSharp.CPU` 带 `onnxruntime.dll 1.22.20250508.2`（11.84 MB）+ `soft_oal.dll`（1.06 MB），与 BGE 拟用 `1.32.0` **存在三方原生库版本冲突**。建议统一使用 `sherpa-onnx` 承担识别与合成 | 需在接入真实中文语音模型后跑完整推理 AOT 压测与人工自然度听感对比 |
| V6 | C | **吞吐探针通过** | `Sdcb.SimdPaddleOCR 3.0.0` + `ChineseV6Small 1.0.0` 纯 C# NativeAOT **0 告警**；640×320 合成图：AVX2 (`Avx2.IsSupported=True`) 平均 **`20.9 ms`**（冷加载 `642 ms`），非 AVX2 (`Avx2.IsSupported=False`) 平均 **`26.3 ms`**（慢约 25.8%，冷加载 `243 ms`）；**关键发现**：包描述明确 Vulkan/Metal GPU 后端为 `.NET 10 only` | 真实印刷讲义、扫描件与白板手写照片的字符错误率（CER）以及 `.NET 11` 下 GPU 实际可用性 |
| V7 | C | **隔离协议通过** | `--ingest-worker` stdio JSON-Lines 真实子进程测试通过：`hello` → `simulate_crash`（exit 139）→ 主进程无损捕获并立即拉起新子进程完成 `ping_source` | PDFium 封装包（如 `bblanchon.PDFium.Win32 162.0.8230`）文本层/坐标重排与页图渲染 NativeAOT 实测 |
| V8 | C | **通过** | `OfficeDocumentReader` 纯托管受限 ZIP + 禁 DTD XML 解析：自制 PPTX（正文、演讲者备注、表格、图片）与 DOCX 提取通过；路径穿越 `..`、绝对路径、XXE DTD 实体、Zip Bomb 超限全部拦截 | 复杂真实课件（SmartArt、多级列表、公式对象）回归样本 |
| V9 | C | **通过** | **`hasFts5 = True`**、**`hasSqliteVec = True`**（已成功加载 `vec0.dll` 并跑通 4 维向量写入与 `MATCH` 召回）；1,000 片段中文双字 + 希腊字母词法检索耗时 **`12 ms`**（远低于 `< 60 ms` 红线）；模拟事务提交前故障成功回滚保留 1,000 条旧索引 | 真实 BGE Small INT8 ONNX 512 维嵌入 + BGE Reranker 重排全链路耗时。2026-12-26：两类权重已下载并单独验证，见[本地模型验证报告](local-models-report.md)；全链路耗时待模型接入应用后补测 |
| V10 | D | **契约与离线护栏通过** | `LlmEndpoint` 五协议地址构造与公网 HTTPS/SSRF 拦截、`ProviderRuntimeMemory`（已拒参数 + 签名推理记忆）、`GuardedChatClient` 上下文超长 50% 激进裁剪单次重试均通过 | 至少两家真实在线供应商 API Key 实测（含验证 OpenAI 带推理工具调用走 Responses）与无工具调用模型实测 |
| V11 | B | **离线像素与对比度通过** | `WatercolorFilmClock` 8 FPS 整数帧纯函数时钟：正播帧与跳帧拖回帧 **320×320 逐像素 100% 一致**；对比度：**暖纸 `12.87:1`、松墨 `13.01:1`**（远超 `4.5:1`）；Debug 无缓存软光栅均值 `8.70 ms/帧`（满足 8 FPS 125 ms 预算；Release 加 `DisplayList` 缓存待再测） | 真实中英文朗读旁白语速校准（暂用默认公式）、`DrawingSurface` 60 FPS 弹簧动画帧率与基准截图 |
| V12 | B | **通过** | `DiagramSerializer` 封闭绘图原语导出可同时通过 `SvgProfileValidator` 与真实 `AwAUI.Svg.SvgDocument.TryParse` 渲染，语义色自动切换暖纸/松墨；`<script>`、事件属性、外链、`text`/`filter`/`mask`、DTD 实体与超深嵌套全部拒绝。**结论**：维持「内置对象 + 封闭绘图原语为主，受限 SVG 兜底」分工 | 真实文本模型生成封闭原语 vs 直写 SVG 的一次通过率对比 |
| V13 | E | **模拟基准通过** | 程序生成 200 页/600 片段模拟讲义 + `FakeChatClient` 17 单元管线：建索引 `829 ms`、模拟编排 `138 ms`；`54,400 + 26,500` Token（前缀缓存命中 `32,000`），示例计价下无缓存 `0.3208` vs 有缓存 `0.2728`（**模拟节省 `15.0%`**）；未知单价记 `unknown`/`null` 与全局每日预算停机断言通过 | 真实付费文本模型对 200 页真实讲义的返工率、耗时与实际账单金额 |
| V14 | D | **端点契约通过** | 视觉、生图、`audio/transcriptions`、`audio/speech` OpenAI 兼容端点规范化与 SSRF 拒收通过 | 各接入一家真实供应商 API Key 验证请求/响应载荷细节 |
| V15 | D | **AOT 编译探针通过** | `org.k2fsa.sherpa.onnx 2.0.4` + `runtime.win-x64` NativeAOT 发布 **0 告警**，产出 `onnxruntime.dll`（16.97 MB）+ `sherpa-onnx-c-api.dll`（5.59 MB）；`ISpeechRecognizer` 双模式接口已落盘；**发现**：`sherpa-onnx` 元包默认传递依赖全部 9 平台 runtime 包，正式工程应显式控制目标平台下载 | 麦克风真人中英文各 50 句口述字错率（WER）、首字延迟、静音误触发及整段录音转写对拍 |

---

## 关键实测发现（已同步回写至架构文档 `04`、`05`、`06`）

1. **MAF `1.29.0` 运行态行为（V2）**：
   - `HarnessAgentOptions.DisableCompaction` 标记为实验诊断 `MAAI001`，已在 `HarnessAgentFactory` 局部抑制并注明移除条件。
   - `StreamingRun.WatchStreamAsync` 默认 `blockOnPendingRequest: true`，遇 `RequestPort` 暂停须传 `false`。
   - `FileSystemJsonCheckpointStore` 在 Windows 上持有 `index.jsonl` 打开句柄，须以 `using` 释放（已封装 `CheckpointScope`）。
2. **`AwAUI 0.3.20` 与 `AwA.Arc 0.3.9`（V1/V3/V4）**：
   - 桌面统一入口包为 `AwAUI.Desktop.App`（无需调用已过时的 `UsePlatformDetect()`）。
   - `MermaidRenderer` 命名空间为 `StreamMark.Mermaid`，24/24 图种全部通过。
   - `RaTeX 1.0.0` 许可证完全清晰（MIT + SIL OFL 1.1 + Unicode-3.0），且 `AwA.Arc.StreamMark.RaTeXEngine` 在 Windows x64 上可直接命中上游 `ratex_ffi.dll`。
3. **原生运行库与包依赖冲突（V5/V6/V15）**：
   - `onnxruntime.dll` 存在三方版本差异：`KokoroSharp.CPU 0.8.5`（`1.22.0` + `soft_oal.dll`）、`sherpa-onnx 2.0.4`（`1.28.2`）、BGE 检索拟用 `Microsoft.ML.OnnxRuntime 1.32.0`。因此 V5 倾向统一用 `sherpa-onnx` 处理语音识别与合成，并隔离或统一 `onnxruntime.dll`。
   - `Sdcb.SimdPaddleOCR 3.0.0` 声明 Vulkan/Metal GPU 后端为 `.NET 10 only`；在 `.NET 11` NativeAOT 下不设 `IlcInstructionSet=avx2` 会将 `Avx2.IsSupported` 静态折叠为 `False`。
   - `org.k2fsa.sherpa.onnx 2.0.4` 传递依赖全部 9 平台 runtime 包，正式打包须做裁剪评估。

## 最终构建与验证命令输出（2026-12-25）

```text
dotnet test --solution LearnFast.slnx --no-build
  LearnFast.Tests:            7/7 PASS
  LearnFast.IntegrationTests: 18/18 PASS
  总计: 25, 失败: 0, 已跳过: 0, 持续时间: 5s 150ms

dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot
  EXIT=0, 0 warnings, 0 IL2xxx/IL3xxx trimming or AOT diagnostics
  Artifacts: LearnFast.exe (18.80 MB), e_sqlite3.dll (1.88 MB), vec0.dll (0.27 MB) + .pdb

dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log
  PASS

artifacts\win-x64-aot\LearnFast.exe --smoke-test
  PASS (5/5, headless 640x360)
```

### V4 Mermaid 24/24 全量通过清单
`flowchart`、`sequenceDiagram`、`classDiagram`、`stateDiagram-v2`、`erDiagram`、`journey`、`gantt`、`pie`、`quadrantChart`、`requirementDiagram`、`gitGraph`、`C4Context`、`mindmap`、`timeline`、`zenuml`、`sankey-beta`、`xychart-beta`、`block-beta`、`packet-beta`、`kanban`、`architecture-beta`、`radar-beta`、`treemap-beta`、`graph-tb`（`FAIL: none`）。

### 探针限制声明
- `SherpaProbe`、`KokoroProbe`、`OcrProbe` 位于 `artifacts/m0-probes/`（未入库，不污染主工程依赖）。
- `SherpaProbe` 与 `KokoroProbe` 仅引用顶层入口类型以验证依赖图与 NativeAOT 链接告警，未加载真实语音权重执行推理循环（`NumSharp` 动态路径仍需接入权重后复测）。
- `OcrProbe` 使用程序生成的 640×320 合成条纹图测试吞吐与 AVX2 折叠行为，不代表真实讲义或手写白板字错率。
