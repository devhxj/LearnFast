# 本地模型获取与验证报告

[文档导航](../architecture/README.md) · [验证清单与闸门](../architecture/06-verification-roadmap-and-acceptance-gates.md) · [M0 验证报告](m0-report.md) · [离线加固报告](offline-hardening-report.md)

## Linux x64 开发版（2026-12-28）

设置页支持按需下载、断点续传、离线目录导入和校验。[安装清单](../../src/LearnFast.Infrastructure/LocalModels/LocalModelPackage.cs)锁定每个文件或压缩包的版本、大小、来源和 SHA-256。Zipformer、SenseVoice、BGE Small 和 BGE Reranker 的内置下载使用 ModelScope 固定修订，Silero 与 Kokoro 使用 sherpa-onnx 的 GitHub 发布附件。下文 12 月 26 日的镜像获取步骤和当时尚未接入的语音功能仅作历史记录。

安装目标为数据目录下的 `models/`。图形程序优先使用显式配置的路径，指定路径无效时提示修正。留空时依次检查数据目录与程序目录的 `models/`，Debug 开发版还可从仓库定位。显式执行 `--speech-test` 时从**命令所在目录**或程序目录的 `models/` 读取测试权重。可在仓库根目录运行解压包，也可在数据目录运行程序的绝对路径。

本次本机清单的 388 个文件摘要全部匹配，六组模型离线导入及校验均通过。检索使用 ONNX Runtime 1.32.0 与 Tokenizers 3.0.0，独立语音进程使用 sherpa-onnx 2.0.4 随附的运行库。实测值与复现命令见[开发版验证记录](linux-development-2026-12-28.md#资料课程与本地模型)。

| 选择 | 加载与降级规则 |
|---|---|
| 本地口述 | Zipformer 负责普通话和英语预览。自动检测语言默认使用已安装的 SenseVoice 确认。「速度优先」只用 Zipformer。指定普通话或英语须安装两个模型 |
| 整段确认和文件转写 | 传给 SenseVoice 的每 25 秒采样按原始位置计时。已安装的 Silero VAD 可筛掉整段背景噪声，检测不可用时保留音频。数字静音不送入识别模型 |
| 本地朗读 | 一次朗读中的多个片段共用一次 Kokoro 加载，已缓存的片段不需要加载模型。运行时读取模型、音色、词表及三份中英词典。旧模型包的 `espeak-ng-data/` 仍按原安装清单核验，当前解码进程已不传入该目录 |

自动检测语言、准确优先，在 FLEURS 普通话和英语各 50 句录音上分别得到 9.59% 字错率和 9.02% 词错率。另在虚拟 ALSA 设备上验证按键输入、切页取消和正在口述时关窗。没有录制实体麦克风，也未进行人工听感评测。详见[口述与朗读](linux-development-2026-12-28.md#口述与朗读)。

## Linux x64 更新（2026-12-27）

Ubuntu 24.04 CI 已在真实权重上验证 BGE、Silero VAD、Kokoro、Zipformer 和 SenseVoice。见 [Linux 测量记录](linux-0.1.0.md)。后面的 12 月 26 日结论保留当时的测试范围。

Linux 包内的 `speech/` 提供独立解码器。按下表目录名把权重放在数据目录或可执行程序旁的 `models/` 中。Kokoro 上游解压目录需要加 `sherpa-onnx-` 前缀，并保留音色、语言数据和词典。使用 `./LearnFast --speech-test` 可运行本地语音验证。下载来源与哈希检查见 [语音验证步骤](../../.github/actions/test-speech/action.yml) 和 [检索验证步骤](../../.github/workflows/linux.yml)。

## 结论（2026-12-26 · 更新：检索嵌入/重排与 Silero VAD 已接入应用并实测通过）

- [04](../architecture/04-module-architecture-and-boundaries.md) 选定的 6 类本地模型已下载到仓库根目录的 `models/`，共 `399` 个文件、`936 MB`。`models/` 在 `.gitignore` 里，不入库。
- `399` 个文件全部通过 SHA-256 校验：`398` 个对照镜像站文件树接口给出的元数据，VAD 的 `1` 个对照 GitHub 发布附件的摘要。
- **本地嵌入（`bge-small-zh-v1.5-int8`）、本地交叉编码器重排（`bge-reranker-base-int8`）与本地静音检测（`silero_vad.onnx`）已正式接入应用代码、组合根与设置页**（见 `LocalModelLocator.cs`、`LocalBgeEmbeddingClient.cs`、`LocalBgeRerankClient.cs`、`RerankService.cs`、`SileroVadService.cs`、`DesktopAppRuntime.cs`、`MainPage.cs`），经 `LocalModelsAndWiringTests` 使用应用自身 ONNX Runtime `1.32.0` + `Microsoft.ML.Tokenizers 2.0.0` 实测端到端通过，且缺省仍保持关闭以守护 G7 纯词法基线。
- **流式/离线语音识别（Zipformer / SenseVoice）与本地朗读（Kokoro）尚未接入**：`sherpa-onnx-c-api.dll` 未随核心包分发，解码/合成链路仍在待接入状态。
- 许可核对有两处与 [05](../architecture/05-data-contracts-and-engineering-standards.md#第三方许可) 原来的记录不同，已回写：SenseVoice 采用 FunASR 的模型开源协议而不是标准许可；sherpa-onnx 的 Kokoro 多语言包里带有 GPL-3.0 的 `espeak-ng-data/`。

## 目录与来源

Hugging Face（`huggingface.co`）在本机无法直连，模型经镜像站 `hf-mirror.com` 按固定的 commit 下载。

| 目录 | 用途 | 来源仓库与版本 | 上游许可 |
|---|---|---|---|
| `bge-small-zh-v1.5-int8/` | 本地嵌入，512 维 | `Xenova/bge-small-zh-v1.5` @ `75c43b069aac4d136ba6bc1122f995fedcfd2781`。权重取自 `onnx/model_quantized.onnx`，落盘为 `model.onnx` | 上游 `BAAI/bge-small-zh-v1.5` 的模型卡声明 MIT；转换仓库未声明许可 |
| `bge-reranker-base-int8/` | 本地重排 | `Xenova/bge-reranker-base` @ `280bcc27a84e0b898c251e06fddb25171bd9b101`。权重取自 `onnx/model_quantized.onnx`，落盘为 `model.onnx` | 上游 `BAAI/bge-reranker-base` 的模型卡声明 MIT；转换仓库未声明许可 |
| `sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/` | 口述听写，流式识别 | `csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20` @ `98590b7ed6443e77b714204da2757d75e1a642f4`，整个目录 | Apache-2.0（仓库 README 声明，目录内没有许可文件） |
| `sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/` | 整段转写，非流式识别 | `csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17` @ `2365baeacb507f821a0c8120fcee3d484dba7a07` | FunASR 模型开源协议 v1.1，见「许可核对」 |
| `sherpa-onnx-kokoro-int8-multi-lang-v1_1/` | 本地朗读，模型与音色 | `csukuangfj/kokoro-int8-multi-lang-v1_1` @ `1355334be009ccce397060ee639a874137a128fa`，整个目录 | 模型与音色 Apache-2.0（目录内 `LICENSE`）；另含 GPL-3.0 的 `espeak-ng-data/`，见「许可核对」 |
| `silero-vad/` | 静音检测 | GitHub `k2-fsa/sherpa-onnx` 的发布附件 `asr-models/silero_vad.onnx`，附件 id `271935959` | 上游 `snakers4/silero-vad` 的 `LICENSE` 为 MIT；附件不带许可文件 |

`models/README.md` 是这个目录的说明，`models/SHA256SUMS.txt` 列出全部 `399` 个文件的大小与 SHA-256。这两个文件不入库。

## 关键文件的校验值

| 文件 | 字节数 | SHA-256 |
|---|---:|---|
| `bge-small-zh-v1.5-int8/model.onnx` | 24,010,842 | `15b717c382bcb518ba457b93ea6850ede7f4f1cd8937454aa06972366cd19bcc` |
| `bge-small-zh-v1.5-int8/vocab.txt` | 109,540 | `45bbac6b341c319adc98a532532882e91a9cefc0329aa57bac9ae761c27b291c` |
| `bge-reranker-base-int8/model.onnx` | 279,301,077 | `dd98f3e67837d23210a6b7550c08cced4f61845b940ac45be3565840a10f3244` |
| `sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/encoder-epoch-99-avg-1.int8.onnx` | 181,895,032 | `8fa764187a261844f859d7143ebaa563af5d10adfece4c18a8f414c88cba2a9b` |
| `sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/decoder-epoch-99-avg-1.int8.onnx` | 13,091,040 | `1a70c593d71e53f023f5f55b0b4cfff5055abb786ee3992e5f63dc2e273cc4fa` |
| `sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/joiner-epoch-99-avg-1.int8.onnx` | 3,228,404 | `1ed689c5ed19dbaa725d9d191bb4822b5f4855a39e1ffd28cbc1f340d25b2ee0` |
| `sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/model.int8.onnx` | 239,233,841 | `c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51` |
| `sherpa-onnx-kokoro-int8-multi-lang-v1_1/model.int8.onnx` | 114,203,914 | `05d793700b0b507f760c183c0e39bdd6a97b43d32fdc7bf7b54a5179f1b11222` |
| `sherpa-onnx-kokoro-int8-multi-lang-v1_1/voices.bin` | 53,790,720 | `e64a5a581d8c2a350d848f51c3121657cd83aa07ed6109172177345874a7244c` |
| `silero-vad/silero_vad.onnx` | 643,854 | `9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6` |

## 验证结果

环境：Windows 11 `10.0.26300` x64，12th Gen Intel Core i5-12500H（16 个逻辑处理器，命中 `LocalBgeEmbeddingClient` 里「超过 12 个时把 `IntraOpNumThreads` 限为 6」的分支），.NET SDK `11.0.100`，`Microsoft.ML.OnnxRuntime 1.32.0`，`Microsoft.ML.Tokenizers 2.0.0`。

应用代码取自已提交的 `ddf375b`。工作区里同时有另一会话未提交的修改，为了让结果对应一个确定的版本，用 `git archive` 把该提交的源码导出到仓库外，再让一个临时的控制台程序引用导出的 `LearnFast.Infrastructure`。临时程序没有留在仓库里。

### 本地嵌入：应用代码加真实权重

直接调用 [LocalBgeEmbeddingClient.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalBgeEmbeddingClient.cs)，`provider_type = "local"`，`local_model_dir` 指向 `models/bge-small-zh-v1.5-int8`。

| 检查项 | 结果 |
|---|---|
| `IsAvailable` | `True`（目录内有 `model.onnx` 与 `vocab.txt`） |
| 维度 | `512` |
| 归一化 | 6 个向量的 L2 范数均为 `1.000000` |
| 首次调用（加载模型加 6 句文本） | `368 ms` |
| 热身后单句 | `4 ms` |
| 余弦相似度：三角函数定义与「正弦、余弦和正切」 | `0.6392`（相关） |
| 余弦相似度：三角函数定义与「今天中午我吃了一碗牛肉面」 | `0.2918`（无关） |
| 余弦相似度：三角函数定义与「光合作用把光能转化为化学能」 | `0.4673`（无关） |
| 余弦相似度：英文 `The unit circle is a circle with a radius of one.` 与中文「单位圆是半径为一的圆。」 | `0.5764`（中英同义） |
| 查询「什么是三角函数」（带指令前缀）与三角函数定义 | `0.7009` |
| 同一查询与「牛肉面」 | `0.1761` |
| 同一查询与「光合作用」 | `0.3317` |

判定：五组比较里，相关的一对都要比无关的一对高出 `0.15` 以上。结果 `PASS`。

### 本地重排：权重检查

应用还没有实现本地重排推理，[RerankService.cs](../../src/LearnFast.Infrastructure/Retrieval/RerankService.cs) 只有在线接口和一个没有调用方的 `VerifyModelFileSha256`。所以这一项用独立脚本检查，**不是应用代码**：Hugging Face `tokenizers` 读取 `tokenizer.json`，Python 的 onnxruntime `1.30.0` 跑模型。BGE Reranker Base 是 XLM-RoBERTa 交叉编码器，输入 `(query, doc)`，输出 `logits[batch, 1]`，取 sigmoid 作为相关度。

每组查询配一个相关文档和两个干扰项，后三组加入了同题材的干扰项。

| 查询 | 相关文档得分 | 最高的干扰项得分 |
|---|---:|---:|
| 120 度角的参考角是多少度 | 0.0509 | 0.0000 |
| 什么是单位圆 | 0.9999 | 0.0020 |
| Why do we use flashcards for review | 0.0542 | 0.0000 |
| 光圈的大小怎样影响景深（干扰项讲 ISO 与噪点） | 0.9953 | 0.0547 |
| 怎样求直角三角形的斜边（干扰项讲锐角互余） | 0.9993 | 0.5693 |
| What causes the seasons on Earth（干扰项讲月球绕地） | 0.9995 | 0.0239 |

`6/6` 组把相关文档排在第一位。模型加载 `1243 ms`，平均每对 `18 ms`（6 个线程）。这些是一次性测量，不是基准。

**接入时要记住的一点**：相关文档的绝对得分从 `0.05` 到 `0.9999` 不等，所以本地重排必须按分数排序后取前 `TopK` 条，不能用固定阈值判断「相关」。

### ONNX 加载

用应用自带的 ONNX Runtime `1.32.0` 为每个文件建立推理会话，只建会话，不跑推理。加载时间是一次性测量。

| 文件 | 大小 | 加载 | 输入 | 输出 |
|---|---:|---:|---|---|
| `bge-small-zh-v1.5-int8/model.onnx` | 22.9 MB | 305 ms | `input_ids`、`attention_mask`、`token_type_ids` | `last_hidden_state` |
| `bge-reranker-base-int8/model.onnx` | 266.4 MB | 758 ms | `input_ids`、`attention_mask` | `logits` |
| Zipformer `encoder-epoch-99-avg-1.int8.onnx` | 173.5 MB | 1095 ms | `x[?,39,80]` 与 35 个流式缓存张量 | `encoder_out` 与对应的 35 个新缓存 |
| Zipformer `decoder-epoch-99-avg-1.int8.onnx` | 12.5 MB | 21 ms | `y[?,2]` | `decoder_out` |
| Zipformer `joiner-epoch-99-avg-1.int8.onnx` | 3.1 MB | 11 ms | `encoder_out[?,512]`、`decoder_out[?,512]` | `logit` |
| SenseVoice `model.int8.onnx` | 228.2 MB | 1844 ms | `x[?,?,560]`、`x_length`、`language`、`text_norm` | `logits` |
| Kokoro `model.int8.onnx` | 108.9 MB | 1598 ms | `tokens[1,?]`、`style[1,256]`、`speed[1]` | `audio` |
| `silero-vad/silero_vad.onnx` | 0.6 MB | 22 ms | `x[1,512]`、`h[2,1,64]`、`c[2,1,64]` | `prob`、`new_h`、`new_c` |

`8/8` 加载成功。

## 应用如何使用这些模型（更新：2026-12-26 接入状态与实测）

| 模型 | 配置契约 | 消费代码 | 状态 |
|---|---|---|---|
| 嵌入 | `EmbeddingConfigPayload`（`embedding/config.enc`）：`provider_type`、`local_model_dir` | [LocalBgeEmbeddingClient.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalBgeEmbeddingClient.cs) + [LocalModelLocator.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalModelLocator.cs) | **已接入组合根与设置页**（微批推理 + `Vector<float>` SIMD 归一化 + 低内存释放）。默认关闭以守 G7，开启后实时生效 |
| 重排 | `RerankConfigPayload`（`rerank/config.enc`，兼容读 `rerank.enc`）：`mode`、`local_model_dir`、`expected_model_sha256` | [LocalBgeRerankClient.cs](../../src/LearnFast.Infrastructure/Retrieval/LocalBgeRerankClient.cs) + [RerankService.cs](../../src/LearnFast.Infrastructure/Retrieval/RerankService.cs) | **已接入组合根与设置页**（`SentencePieceTokenizer` + XLM-RoBERTa 偏移 + 长度分桶微批 + SHA-256 核验 + 降序排 TopK 无固定阈值） |
| 静音检测 | [IVoiceActivityDetector](../../src/LearnFast.Core/Abstractions/ISpeechServices.cs) | [SileroVadService.cs](../../src/LearnFast.Infrastructure/Speech/SileroVadService.cs) | **已接入组合根（`DesktopAppRuntime.VadService`）**，复写固定张量缓冲，零逐帧堆分配，提供语音段检测、PCM16 解码与静音裁剪 |
| 流式听写 | `AsrConfigPayload`（`asr/config.enc`）：`provider_type`、`local_model_dir` | `SherpaOnnxRuntimeProbe.Probe`，要求应用目录或模型目录里有 `sherpa-onnx-c-api.dll`，模型目录里有 `tokens.txt` 和 `*.onnx` | 运行库未引用，解码未接入。`models/` 里没有 `sherpa-onnx-c-api.dll` |
| 整段转写 | 同上 | 同上 | 未接入 |
| 朗读 | `EnhancersConfigPayload.Tts`：`provider_type`、`local_model_dir` | [TtsService.cs](../../src/LearnFast.Infrastructure/Speech/TtsService.cs) 的本地后端接缝 | 未接入 |

### 应用内真实权重端到端实测（`LocalModelsAndWiringTests`，ONNX Runtime `1.32.0` + `Microsoft.ML.Tokenizers 2.0.0`）

复现命令：`dotnet test --project tests/LearnFast.IntegrationTests/LearnFast.IntegrationTests.csproj --no-build --filter-class LearnFast.IntegrationTests.LocalModelsAndWiringTests --output Detailed`

| 检查项 | 实测结果 | 状态 |
|---|---|---|
| `LocalBgeRerankClient` 6 组查询（18 对，含冷加载 + SHA-256 校验与篡改拒绝） | `6/6` 相关文档均排第 1；错误 SHA-256 返回 `null` 拒绝加载；总耗时 `8617 ms` | PASS |
| 经 `DesktopAppRuntime` 真实 BGE Small 向量入库 + `sqlite-vec` RRF + 本地 BGE 重排（V9 补测） | 8 段建库 `281 ms`；首次冷查（含加载重排模型）`3499 ms`；热查 `455 ms`；中英跨语言查询命中目标页且 `UsedVector=true, UsedRerank=true` | PASS |
| `SileroVadService` 真实 `silero_vad.onnx` 2.4 秒 16 kHz PCM 与 PCM16 字节流 | 全程 `48 ms`（约 50× 实时），准确切出 `1` 段语音区间并裁剪静音（`trimmed_ratio=0.56`） | PASS |
| Release `win-x64` NativeAOT 发布与 `--smoke-test` | `LearnFast.exe`（`65.64 MB`），`verify_publish.cs` 0 `IL/NU/CS/MAAI` 告警，`--smoke-test` `5/5 PASS` | PASS |

## 许可核对

这一节记录的是各上游仓库和模型卡的原文声明，不是法律意见。

| 模型 | 核对结果 | 分发或按需下载时的要求 |
|---|---|---|
| BGE Small、BGE Reranker | 上游 `BAAI` 的两个模型卡都是 `mit`。Hugging Face 上 `Xenova` 的 ONNX 转换仓库没有声明许可 | 保留上游的 MIT 许可说明与署名。转换仓库本身没有许可声明，这一点记在这里 |
| Zipformer 双语流式 | 仓库 README 的元数据是 `license: apache-2.0`，目录内没有许可文件 | 附 Apache-2.0 的许可说明 |
| SenseVoice | 目录内的 `LICENSE` 只有一行，指向 FunASR。模型卡 `FunAudioLLM/SenseVoiceSmall` 声明 `license: other`、`license_name: funasr-model-license-v1.1`，并写明「Commercial use is permitted」，允许在设备或服务器上运行、再分发原始或转换后的权重 | 需要作者决定，见下 |
| Kokoro 多语言包 | 目录内 `LICENSE` 是 Apache License 2.0。包里的 `espeak-ng-data/`（355 个文件）是 espeak-ng 的音素数据，espeak-ng 以 GPL-3.0 发布，包内没有附它的许可说明。`dict/` 按 CppJieba 的说明，CppJieba 是 MIT。`lexicon-*.txt` 与 `*.fst` 的来源没有逐个核对 | 需要作者决定，见下 |
| Silero VAD | 上游仓库的 `LICENSE` 是 MIT。README 里的许可徽章图片写 MIT，替代文本却写 `CC BY-NC 4.0`，两者不一致。`k2-fsa` 的附件（643,854 字节）与 Silero 仓库自带的 `src/silero_vad/data/silero_vad.onnx`（2,204,103 字节）不是同一个文件，它的导出来源没有独立核实 | 以 `LICENSE` 文件为准，但分发前留意上面两处不确定 |

需要作者决定的两件事：

1. **SenseVoice 的协议条款。** [FunASR 模型开源协议 v1.1](https://github.com/modelscope/FunASR/blob/master/MODEL_LICENSE)（2024-11-20 修订）允许使用、复制、修改和分享，要求注明出处和作者并保留模型名称。它还含四类条款：禁止诋毁，违反即视为自动放弃全部许可；违反任何条款时许可自动终止；协议可以随时修订，继续使用即视为接受新版本；模型「仅供参考和学习」，阿里巴巴不承担任何责任。这不是 OSI 认可的开源许可。同意这些条款时，分发要附上协议全文并保留 SenseVoiceSmall 的名称。
2. **Kokoro 包里的 GPL-3.0 数据。** LearnFast 是 AGPL-3.0-only，分发时要把 `espeak-ng-data/` 按 GPL-3.0 对待：附许可全文，并告知获取对应源码的途径。商业授权只覆盖作者自己的代码，不改变这些数据的许可，随包分发它们时需要单独评估。如果不想带 GPL-3.0 的数据，[04](../architecture/04-module-architecture-and-boundaries.md) 在朗读一节列的另一个候选不需要 espeak：KokoroSharp 加纯 C# 的 MisakiSharp。这个候选在 M0 的 V5 里因为 `onnxruntime.dll` 版本冲突没有被选中。

## 回写与待决定

- 已回写 [05](../architecture/05-data-contracts-and-engineering-standards.md#第三方许可)：许可表里 Kokoro、语音识别模型、BGE 三行改为上面的核对结果。
- **待决定：重排模型的下载来源。** [04](../architecture/04-module-architecture-and-boundaries.md) 写的是「第一次使用时从 ModelScope 下载，校验 SHA-256」。本次验证的权重来自 Hugging Face 的转换仓库，与 ModelScope 上的文件不是同一份字节。实现下载功能时二选一，并为选定的那份固定 SHA-256；上表 `dd98f3e6…` 对应的是 Hugging Face 转换仓库的 `onnx/model_quantized.onnx`。
- **已完成接入：本地嵌入、本地重排与 Silero VAD。** `EmbeddingConfigPayload` 与 `RerankConfigPayload` 已接进组合根与设置页（默认关闭以保持 G7 基线），并已补测真实权重全链路耗时（见上节）。

## 未执行

- 没有跑 Zipformer / SenseVoice 语音识别与 Kokoro 朗读推理。字错率、首字延迟和合成自然度尚未测量，因为 `sherpa-onnx` 引擎和运行库尚未接入。
- 没有和 `huggingface.co` 直连交叉核对。直连不通，SHA-256 来自镜像站的文件树接口。
- 没有逐个核对 Kokoro 包里 `dict/`、`lexicon-*.txt`、`*.fst` 的来源与许可。

## 复现方法

- 下载：按「目录与来源」的仓库与版本，用 `resolve/<版本>/<路径>` 的地址逐个下载。路径里的空格要编码成 `%20`。
- VAD：`github.com` 的发布附件在本机直连被重置。改用 `api.github.com/repos/k2-fsa/sherpa-onnx/releases/assets/271935959`，请求头带 `Accept: application/octet-stream`，可以下载。
- 校验：在 `models/` 下执行 `sha256sum -c SHA256SUMS.txt`。
- 下载与检查用的临时脚本已删除，没有留在仓库里。
