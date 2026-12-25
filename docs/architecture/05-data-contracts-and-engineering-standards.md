# 05 数据与工程约定

[文档导航](README.md) · [运行机制](04-module-architecture-and-boundaries.md)

## 文件与数据库

配置目录和数据目录分开。Windows 下默认分别是 `%APPDATA%\LearnFast` 和 `%LOCALAPPDATA%\LearnFast`，其他平台按 .NET 的 `ApplicationData` 和 `LocalApplicationData` 解析。配置目录里的 `config.json` 指向实际数据目录。

| 相对配置目录的路径 | 用途 |
|---|---|
| `config.json` | 指向实际数据目录 |
| `app_settings.json` | 当前选用的模型、审批模式、并发数 |
| `ui-theme.json` | 明暗模式、配色、行距、动效档位 |
| `llm/config.enc` | 文本模型的供应商与模型配置，按敏感数据处理 |
| `embedding/config.enc` | 向量服务配置 |
| `rerank.enc` | 重排配置 |
| `enhancers/config.enc` | 增强模型配置 |
| `asr/config.enc` | 语音输入配置：语言、快捷键、模型目录，在线模式下的密钥 |
| `models/bge-reranker-base-int8/` | 按需下载的重排模型 |

| 相对数据目录的路径 | 用途 |
|---|---|
| `library.json` | 课程库索引 |
| `Courses/<courseId>/course.json` | 课程内容 |
| `Courses/<courseId>/sources/` | 原始资料的副本、抽取结果、页图 |
| `Courses/<courseId>/assets/` | 插画、生成的 SVG、位图素材 |
| `Courses/<courseId>/progress.json` | 学习进度与答题记录 |
| `Courses/<courseId>/reviews.json` | FSRS 调度状态 |
| `Courses/<courseId>/reviews.jsonl` | 复习日志，只追加 |
| `Courses/<courseId>/exams/` | 模拟考的实例与报告 |
| `Courses/<courseId>/index.sqlite` | 检索索引 |
| `Courses/<courseId>/runs/<runId>/` | 做熟运行的事件日志、检查点、用量 |
| `Courses/<courseId>/.git/` | 版本历史 |
| `tts-cache/` | 本地生成的朗读音频缓存 |

- JSON 写入先写临时文件、刷盘，再替换目标。替换前保留上一份副本。
- 迁移数据目录先复制，保留来源并写清单。用户确认结果之前不删除源目录。
- 持久化的 JSON 字段名用 snake_case，与 novelist 一致。界面上的中文显示名称在界面层映射。
- 数据库结构变更要验证旧数据与关联。升级时在同一个事务里先备份旧表再变更。
- 模型运行期间不持有 SQLite 写事务。

## 课程包契约

`course.json` 带 `schema_version`。修改时保持已有字段名，新增字段给默认值，老版本的课程必须能继续打开。

```json
{
  "schema_version": 1,
  "id": "3f0c…",
  "title": "三角函数",
  "language": "zh-Hans",
  "exam_date": "2027-05-20",
  "topics": [
    {
      "id": "t01", "title": "任意角的三角函数", "weight": 3,
      "lessons": [
        {
          "id": "l01", "title": "参考角",
          "steps": [
            [
              { "type": "heading", "text": "参考角" },
              { "type": "text", "markdown": "…", "refs": ["c01"] }
            ],
            [
              {
                "type": "ask", "kind": "single_choice", "prompt": "150° 的参考角是多少？",
                "options": ["30°", "60°", "150°", "210°"], "answer": 0,
                "diagnosis": { "1": "把参考角和余角弄混了。", "3": "参考角不超过 90°。" },
                "refs": ["c02"]
              }
            ],
            [
              { "type": "formula", "latex": "\\theta_r = 180^\\circ - \\theta" },
              { "type": "film", "assets": ["…"], "scenes": ["…"] }
            ]
          ],
          "exercise_ids": ["e01", "e02"],
          "card_ids": ["k01"]
        }
      ]
    }
  ],
  "exercises": [
    {
      "id": "e01", "type": "numeric", "topic_id": "t01", "prompt": "…",
      "answer": "…", "tolerance": 0.01, "hints": ["…", "…"], "solution": "…",
      "refs": ["c03"], "review": { "status": "verified" }
    }
  ],
  "cards": [ { "id": "k01", "front": "…", "back": "…", "topic_id": "t01", "refs": ["c01"] } ],
  "citations": {
    "c01": { "source_id": "s01", "locator": { "kind": "page", "page": 3 } },
    "c05": { "source_id": "s04", "locator": { "kind": "time", "start": 752, "end": 769 } }
  },
  "exam_templates": ["…"]
}
```

| 概念 | 约定 |
|---|---|
| 步 | `steps` 的每一项是一个数组，里面是这一步的内容块。分步模式按数组逐个揭示 |
| 引用 | 内容块、题、卡通过 `refs` 指向 `citations` 的编号，每个引用指向一份资料里的一个位置 |
| 定位 | `page` 用于 PDF 和图片，可带区域框；`slide` 用于 PPTX，可带形状；`time` 用于字幕来源，带起止秒数；`web` 用于网页，带地址和锚点 |
| 复核状态 | `verified` 独立解答一致；`corrected` 裁判修正过答案；`disputed` 无法裁决，标为待用户确认；`pending` 尚未复核。`disputed` 的题不进入模拟考 |
| 标识 | 主题、课、题、卡的编号在课程内唯一，生成后不再改变，进度和复习记录靠它关联 |

## 做熟运行

`runs/<runId>/` 下有四个文件。

| 文件 | 内容 |
|---|---|
| `run.json` | 课程规模、预算、启动时的能力档位、提示词版本、算法版本 |
| `events.jsonl` | 全部做熟事件，按序号追加 |
| `checkpoints/` | 各阶段的检查点 |
| `usage.json` | 按角色汇总的请求数、Token 数和折算金额 |

每个单元的状态有五种：待处理、进行中、已完成、失败、待人工处理。失败和待人工处理的单元在做熟面板里单独列出。

## 事件与审批

事件经进程内事件总线分发。总线实现 `IBridgeEventSink`，按事件名订阅，绑定界面 `IDispatcher` 后在非界面线程发事件时自动切回界面线程。单个订阅者的异常不影响其他订阅者。

| 频道 | 载荷要点 | 接收方应做的事 |
|---|---|---|
| `cook:started` | 运行编号、课程编号、能力档位 | 做熟面板用运行编号绑定本次运行 |
| `cook:stage` | 运行编号、阶段、状态、计数 | 更新阶段进度 |
| `cook:progress` | 运行编号、序号、阶段、单元类型与编号、主题编号、状态 | 更新主题卡片的进度，待人工处理的单独标出 |
| `cook:agent:{runKey}` | 序号、种类（正文、推理、工具调用、工具结果、用量） | 先核对运行与单元，再按序号追加到对应的卡片 |
| `cook:approval_required` | 运行编号、请求类型、请求编号 | 显示确认入口。请求类型有确认大纲和覆盖内容两种 |
| `cook:paused`、`cook:resumed`、`cook:cancelled` | 运行编号、原因 | 更新控制按钮和「怎样继续」的提示 |
| `cook:failed` | 运行编号、原因、能否续跑 | 显示中文错误和继续入口 |
| `cook:completed` | 运行编号、汇总 | 刷新课程主页，提示查看。汇总含主题数、题数、卡数、用量和待确认数 |
| `ingest:progress` | 资料编号、已处理页数、总页数 | 更新读取检查里的进度 |
| `index:progress` | 课程编号、已嵌入的片段数、总数 | 更新检索设置里的状态 |

- 同一运行内的代理事件按序号递增。并行的单元用 `runKey` 区分。
- 回放历史只展示已经记录的结果，不发起新的工具调用。
- 审批协调器沿用 novelist 的 `ToolApprovalCoordinator`。模式分手动和自动，自动模式只自动批准新增内容，覆盖与删除仍然需要确认。
- 审批标识一次性使用，绑定课程、运行和请求。执行写入时再次检查路径和基线哈希，拒绝并发覆盖。取消或过期的审批不能复用。

## 契约定义

| 领域 | 位置 |
|---|---|
| 课程内容、引用定位、题型、内容块类型 | `LearnFast.Contracts/Course/CoursePayloads.cs` |
| 资料、资料页、读取状态 | `LearnFast.Contracts/Ingest/IngestPayloads.cs` |
| 做熟运行、单元状态、预算 | `LearnFast.Contracts/Cook/CookPayloads.cs` |
| 文本模型、向量、重排、语音输入、语音合成、增强模型的配置 | `LearnFast.Contracts/App/` 下的对应文件 |
| 做熟事件 | `LearnFast.Contracts/Events/CookEventPayloads.cs` |
| 领域常量：题型、块类型、动作词、编号规则 | `LearnFast.Contracts/LearnFastDomainConstants.cs` |

- 事件载荷是强类型对象，在所属层的源生成 `JsonSerializerContext` 里注册。
- 中文显示名称在 `LearnFast.App/UI/Localization` 里映射，枚举和标识在服务层保持稳定。
- 哈希从原始字节计算。解码 UTF-8 后去掉开头的 BOM，把 CRLF 和 CR 归一成 LF。偏移按规范化文本里从 0 起的 UTF-16 代码单元计算，区间左闭右开。

## 界面、资源与 NativeAOT

- 组件在 `OnMount` 订阅状态，在 `OnUnmount` 取消请求并释放订阅。跨课程和切页的更新要核对请求版本，不能只依赖 `AdoptProps` 触发加载。
- `.awaui` 列表使用稳定的 `@key`。
- Arc 与 Shadcn 的组件名冲突时用别名，别名组件的字符串属性用显式表达式。
- 主题配置为窗口、Arc 和 Shadcn 设置语义色，`Styles/app.css` 定义样式与状态色。自绘表面订阅调色板的变化，同一明暗模式下换色也要重画。
- 正文排版：标题衬线，正文无衬线，数字等宽。行距使用实际行高。
- 记录可诊断的错误，并向用户显示中文提示。不得用空的异常处理隐藏失败。
- 五个产品工程启用 `IsAotCompatible`。新 JSON 类型在所属层的 `JsonSerializerContext` 里注册。保持已有的字段名、数据库快照和哈希计算方式。改动后检查发布日志里的裁剪和动态代码告警。
- AwAUI 的源生成器在 0.3.16 有一个已知问题：为 `.awaui` 生成的分部类没有发射可空上下文，合法的可空 `[State]` 字段会误报 CS8669。novelist 用 `NoWarn` 压掉了它，升级 AwAUI 后再核对是否还需要。

## 第三方许可

分发前逐一核对下表，并把各组件要求的许可说明随包带上。

| 组件 | 许可 | 注意 |
|---|---|---|
| AwAUI | MIT | — |
| AwA.Arc | MIT | — |
| Microsoft Agent Framework 及其依赖 | MIT | — |
| Sdcb.SimdPaddleOCR 及模型包 | Apache-2.0 | 模型来自 PaddlePaddle 生态，分发时保留来源和许可说明 |
| RaTeX 原生库 | MIT，据 Arc 的第三方声明 | 上游 `RaTeX` 包的许可证是包内文件，正文待核对 |
| KaTeX 字体 | SIL OFL 1.1 | 随 Arc 的公式包内嵌，保留字体名称声明 |
| ONNX Runtime | MIT | — |
| Microsoft.ML.Tokenizers | MIT | — |
| sqlite-vec | Apache-2.0 | 分发前核对 |
| Microsoft.Data.Sqlite | MIT | — |
| Markdig | BSD-2-Clause | — |
| LibGit2Sharp | MIT | 它带入的 libgit2 是 GPL-2.0 附链接例外，随二进制分发时需遵守该例外的条款 |
| KokoroSharp | MIT | 它依赖的 NumSharp、NAudio、Silk.NET 各有自己的许可，分发前一并核对 |
| Kokoro 语音模型与音色 | Apache-2.0 | 随完整包分发或按需下载时带上许可说明 |
| sherpa-onnx 及其各平台 runtime 包 | Apache-2.0 | 语音识别、静音检测，以及可选的语音合成 |
| 语音识别模型 | 随模型的许可 | Zipformer、SenseVoice 等模型的许可各不相同，下载和分发时逐个核对 |
| BGE Small、BGE Reranker | 随模型的许可 | 下载和分发时保留许可文件 |

aula 是 AGPL-3.0-only，AwA.Code 没有许可证文件。LearnFast 不包含这两个项目的任何代码、提示词或素材。
