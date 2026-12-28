# 05 数据与工程约定

[文档导航](README.md) · [运行机制](04-module-architecture-and-boundaries.md)

## 文件与数据库

配置目录和数据目录分开。Ubuntu 遵循 XDG，默认分别为 `~/.config/LearnFast` 和 `~/.local/share/LearnFast`。Windows 下默认分别是 `%APPDATA%\LearnFast` 和 `%LOCALAPPDATA%\LearnFast`。配置目录里的 `config.json` 指向实际数据目录。

| 相对配置目录的路径 | 用途 |
|---|---|
| `config.json` | 指向实际数据目录 |
| `app_settings.json` | 审批模式、并发数、每日学习预算、OCR 模式与引擎配置 |
| `onboarding.json` | 首次引导步骤与完成状态 |
| `ui-theme.json` | 明暗模式、配色、行距、动效档位 |
| `llm/config.enc` | 文本模型的供应商与模型配置，按敏感数据处理 |
| `tutor_model/config.enc` | 导师单独选用的文本模型，未指定时跟随课程模型 |
| `embedding/config.enc` | 向量服务配置 |
| `rerank/config.enc` | 重排配置。读取时兼容旧文件 `rerank.enc` |
| `enhancers/config.enc` | 增强模型配置 |
| `asr/config.enc` | 口述语言、快捷键、实时与确认模型目录、自动检测时的识别偏好，以及独立的在线口述授权和密钥 |

[`AsrConfigPayload`](../../src/LearnFast.Contracts/App/AsrConfigPayloads.cs) 的 `local_model_dir` 指向 Zipformer，`offline_model_dir` 指向 SenseVoice。`confirm_auto_dictation` 只影响本地 `language: "auto"` 的口述。默认及旧配置缺键时为 `true`，优先使用已安装的确认模型。设为 `false` 时直接采用流式识别的最终片段。切到 `zh` 或 `en` 仍保留该偏好，但固定语言一律要求整段确认。文件转写使用独立配置。新增偏好不触发模型下载，也不授予在线访问权限。

开发机上，各类本地模型统一放在仓库根目录的 `models/`（不入库），目录布局、固定版本、校验值与许可核对见[本地模型验证报告](../verification/local-models-report.md)。

| 相对数据目录的路径 | 用途 |
|---|---|
| `models/<模型目录>/` | 自动发现与显式安装的本地权重、词表和语音数据。显式指定的外部目录独立管理 |
| `library.json` | 课程库索引 |
| `Courses/<courseId>/course.json` | 课程清单与元数据（主题索引、考试信息、模拟考蓝图、术语表、公式表、引用索引、来源标记 `origin`） |
| `Courses/<courseId>/topics/<topicId>.json` | 单个主题的课、题、卡与练习模板（默认按主题拆分，便于并行落盘、渐进可用与三方合并） |
| `Courses/<courseId>/sources/<sourceId>/source.json` | 单份资料的原始哈希、抽取文本、识别框、公式/图示区域与页级确认状态 |
| `Courses/<courseId>/sources/<sourceId>/` | `raw/` 下按内容摘要保存原件，`pages/` 保存页图，`crops/` 保存图示选区 |
| `Courses/<courseId>/assets/` | 插画、生成的 SVG、位图素材 |
| `Courses/<courseId>/progress.json` | 学习进度与答题记录 |
| `Courses/<courseId>/reviews.json` | FSRS 调度状态 |
| `Courses/<courseId>/reviews.jsonl` | 复习日志，只追加 |
| `Courses/<courseId>/exams/` | 模拟考的实例与报告 |
| `Courses/<courseId>/index.sqlite` | 检索索引 |
| `Courses/<courseId>/runs/<runId>/` | 课程生成任务的事件日志、检查点、用量 |
| `Courses/<courseId>/.git/` | 版本历史 |
| `tts-cache/` | 本地生成的朗读音频缓存 |

- JSON 写入先写临时文件、刷盘，再替换目标。替换前保留上一份副本；主文件损坏时回退读取上一版副本，不静默覆盖损坏文件。
- `.enc` 敏感配置文件采用带魔数头、`schema_version` 与随机 96 位 Nonce 的 `AES-256-GCM` 认证加密；主密钥经 AwAUI 平台安全存储接口由系统级凭据库（Windows DPAPI、macOS Keychain、Linux Secret Service）保护，不在代码、注册表、日志或导出包中落盘明文。
- 所有持久化 JSON（含课程清单、主题文件、`source.json`、`progress.json`、`reviews.json`、`app_settings.json`、`ui-theme.json` 及二期记忆文件）均带 `schema_version`。
- **单写者约定。** `--ingest-worker` 读取子进程只返回抽取结果，课程包与 `index.sqlite` 由主进程独占写入。
- 迁移到用户选择的空目录，逐文件复制后回读并核对摘要，最后切换配置指针。保留源目录和外部模型目录。清除操作只针对预览中确认的内容，崩溃恢复先检查同名冲突。个人学习备份与分享包各有单独范围。备份可能含原始资料和学习记录，需按未加密的私人文件保存。
- 持久化的 JSON 字段名用 snake_case，与 novelist 一致。界面上的中文显示名称在界面层映射。
- 数据库结构变更要验证旧数据与关联。升级时在同一个事务里先备份旧表再变更。
- 模型运行期间不持有 SQLite 写事务。

## 课程包契约

`course.json` 与 `topics/<topicId>.json` 均带 `schema_version`。修改时保持已有字段名，新增字段给默认值，老版本课程必须能继续打开。

- **读取容错。** 缺字段或类型不符时取默认值；列表中读不动的项跳过并记录警告；不认识的内容块类型与答案类型原样保留并标记为未知；保存时保留未知键。
- **防降级覆盖。** 读到高于当前程序支持的 `schema_version` 时拒绝保存并提示升级，防止静默丢失新字段。

`course.json`（清单示例）：

```json
{
  "schema_version": 1,
  "id": "3f0c…",
  "title": "三角函数",
  "language": "zh-Hans",
  "origin": "local",
  "exam_date": "2027-05-20",
  "topics": [
    {
      "id": "t01", "title": "任意角的三角函数", "weight": 3,
      "prereq_topic_ids": [], "estimated_minutes": 35,
      "status": "ready", "file": "topics/t01.json"
    }
  ],
  "citations": {
    "c01": { "source_id": "s01", "locator": { "kind": "page", "page": 3 }, "quote": "终边相同的角…" },
    "c05": { "source_id": "s04", "locator": { "kind": "time", "start": 752, "end": 769 }, "quote": "参考角总是锐角" }
  },
  "glossary": [],
  "formula_sheet": [],
  "exam_templates": ["…"]
}
```

`topics/t01.json`（主题文件示例）：

```json
{
  "schema_version": 1,
  "topic_id": "t01",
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
          { "type": "film", "title": "参考角的旋转演示", "assets": ["…"], "scenes": ["…"] }
        ]
      ],
      "exercise_ids": ["e01", "e02"],
      "card_ids": ["k01"]
    }
  ],
  "exercises": [
    {
      "id": "e01", "type": "numeric", "topic_id": "t01", "prompt": "…",
      "answer": "…", "tolerance": 0.01, "hints": ["…", "…"], "solution": "…",
      "refs": ["c03"], "review": { "status": "verified", "fingerprint": "sha256:…" }
    }
  ],
  "cards": [ { "id": "k01", "front": "…", "back": "…", "topic_id": "t01", "refs": ["c01"] } ],
  "templates": []
}
```

| 概念 | 约定 |
|---|---|
| 步 | `steps` 的每一项是一个数组，里面是这一步的内容块。分步模式按数组逐个揭示 |
| 主题状态 | `empty`（空）、`draft`（草稿）、`ready`（就绪，可先学）、`needs_review`（超限待人工处理） |
| 来源标记 | `origin` 取 `local` 或 `external`。导入 `.lfpack` 时强制设为 `external`，不随再次导出传播 |
| 引用 | 内容块、题、卡通过 `refs` 指向 `citations` 的编号，每个引用指向一份资料里的一个位置，可附简短原文摘录 `quote` |
| 定位 | `page` 用于文档和图片，`slide` 用于 PPTX，`time` 用于字幕和音频的时间段。网页的 `source_kind` 为 `web`，定位类型为 `url`，带公开地址、段号和稳定锚点 |
| 封面 | 可选的 `cover_sha256` 指向 `assets/lf-cover-<64 位小写十六进制摘要>.png`。摘要含 `sha256:` 前缀。先解码并重编码 PNG 去除元数据，边长上限 2,048 像素，显示用缩略图长边上限 512 像素。未采用时不保存候选图或提示词。已保存图片损坏时阅读回退本地插画，分享须先通过完整性校验 |
| 复核状态 | `verified` 独立解答一致或人工确认原答案，`corrected` 裁判或用户更正答案，`disputed` 无法裁决，`pending` 尚未复核，`rubric_validated` 开放题通过评分细则校验。结论附完整题目指纹 `fingerprint`，`disputed` 的题不进入练习和模拟考 |
| 标识 | 主题、课、题、卡的编号在课程内唯一，生成后不再改变，进度和复习记录靠它关联 |

## 资料、内容块与题型契约

### 资料与读取检查（`source.json`）

- **资料种类 `source_kind`。** 按 `LearnFastDomainConstants.SourceKinds` 区分 `pdf`、`image`、`pptx`、`docx`、`audio`、`subtitle`、`text`、`topic_seed`、`web`、`flashcards` 和 `lms_file`。网页使用去掉查询和片段的 `source_url` 与离线段落快照，重开时不请求网页。
- **原件。** 可选的 `original` 和音视频的 `companion_subtitle` 各保存扩展名与带前缀的内容摘要。原始文件名仅用于显示。读取与识别使用同一份快照，保存时先提交不可变原件，再更新清单。仓储在本机判断原件可用性，外部 JSON 不得替代文件校验。
- **页状态 `status`。** `pending_check`（待用户确认）、`confirmed`（已确认，可用于建立索引和生成课程）、`excluded`（用户手动排除）、`pending_ocr`（扫描页待 OCR）、`failed`（单页解析失败）。
- **确认失效规则。** `source.json` 记录原文件字节的 `raw_sha256` 以及确认完成时的 `confirmed_raw_sha256`；当检测到原文件变化时，受影响页自动退回 `pending_check`，引用该页的单元复用键随之失效。
- **页内区域。** 每页包含 `lines`（文字、归一化矩形框 `[x, y, w, h]`、OCR 置信度、是否经模型纠错或人工改写）、`formula_regions`（框坐标、人工或模型补填的 `latex`）与 `figure_regions`（框坐标、裁剪图路径、`caption`）。
- **识别与编辑。** `recognition` 可记录方向、置信度、是否旋转或展平、版面与表格数量、回退状态及引擎。框坐标都基于保存后的同一张页图。排除页用 `status_before_exclusion` 保留先前状态，恢复后仍需核对。校对原文、公式或图注后重新确认，失效的候选结果不能写回。

### 一期内容块类型（`step` 元素）

| `type` | 核心字段 | 说明 |
|---|---|---|
| `heading` | `text`、`level`（可选） | 步内小标题 |
| `text` | `markdown`、`refs` | 正文、列表、表格、代码块与行内公式 |
| `formula` | `latex`、`spoken_text`（可选，供二期朗读）、`refs` | 独占一行的公式，需通过 RaTeX 解析校验 |
| `diagram` | `kind`（`mermaid` / `primitives` / `svg` / `image`）、对应载荷、`caption`、`refs` | 示意图、封闭原语插画、兜底 SVG 或资料裁剪图 |
| `function_plot` | `expressions`、`x_range`、`y_range`、`parameters`（二期滑杆）、`refs` | 函数图像，由本地数学引擎采样生成 |
| `callout` | `variant`（`key_point` / `pitfall` / `extension`）、`title`、`markdown`、`refs` | 要点、易错、延伸三类折叠提示框 |
| `ask` | `kind`（`single_choice` / `multi_choice` / `numeric`）、`prompt`、`answer`、`diagnosis`、`refs`。选项和数值字段与同型练习一致 | 分步模式下未预览的首个有效回答计入概念检查。复用课次、步骤和块位置定位，课内题不加入组卷池 |
| `film` | `title`、`assets`、`scenes`（`title` 互异、`focus`、`caption`、`action`）、`refs` | 2–6 幕水彩动画，同时支持整帧播放与逐页翻看 |

### 封闭绘图原语（`diagram.kind = "primitives"`）

- **画布与主题解耦。** 默认坐标系为 `[-50, 50] × [-50, 50]`（中心原点）；颜色一律存储**语义色令牌**（`ink`、`muted_ink`、`cinnabar`、`indigo`、`moss`、`ochre`、`card`），不在数据中写死十六进制色值，从而在浅色「暖纸」与深色「松墨」模式间自动切换。
- **闭合原语集合。** 支持 `line`、`arrow`、`polyline`、`polygon`、`rect`、`circle`、`ellipse`、`arc`、`curve`、`axis`、`grid`、`tick`、`brace`、`builtin_object`（引用内置水彩对象并支持平移、缩放、旋转、翻转）和 `label`（由本地排版器叠放文字并做碰撞检查）。
- **部件标识与导出预算。** 有教学语义的元素带稳定的 `part_id` 与可读名称（供二期图上圈画翻译为文本描述）；单个图形限制原语数 ≤ 120、路径控制点总数 ≤ 2,000、序列化输出 ≤ 64 KB。

### 一期六种练习题型（`exercises[*]`）

所有题型共有字段：`id`、`type`、`topic_id`、`difficulty`（`1..5`）、`prompt`（Markdown 或内容块数组）、`hints`（2–3 条，禁含填空答案）、`solution`、`refs`、`review`（`status` + `fingerprint`）。

| `type` | 特有判分字段 | 答案自检要求 |
|---|---|---|
| `single_choice` | `options`（数组）、`answer`（索引）、`diagnosis`（干扰项索引到诊断文案映射） | `answer` 在合法下标内，选项文本互不重复 |
| `multi_choice` | `options`、`answer`（去重排序索引数组，至少 1 项）、`diagnosis` | 下标均合法，答案集合非空 |
| `true_false` | `answer`（布尔值）、`diagnosis`（可选） | 类型为布尔值 |
| `short_answer` | `accepted_answers`（至少 1 项）、`strict_language_rules`（语言课开启重音/冠词/拼写严格模式） | 首选标准答案经自身归一化后判为 `Correct` |
| `numeric` | `answer`（数值）、`tolerance`（相对容差，近似值必填）、`unit`、`unit_table`（可选换算表） | `answer` 为有限实数，容差 ≥ 0，带单位自答判为 `Correct` |
| `expression` | `answer`（标准表达式）、`variables`、`domain`（各变量采样区间或整数域标记）、`required_form`（可选） | 标准答案可被数学引擎无错解析，在定义域内无未捕获奇点且自答判为 `Correct` |

### 二期五种练习题型

| `type` | 题面与答案 | 草稿及约束 |
|---|---|---|
| `ordering` | `options` 按题面次序，`answer` 为从零开始的完整索引排列 | 草稿按选择次序记录索引，兼容字母编号。旧题无选项时只读取答案长度 |
| `matching` | `answer` 为键到非空答案文本的对象 | 仅展示键。草稿保存为 JSON 对象，仍读取旧的分隔符格式 |
| `diagram_labeling` | `primitives` 沿用课文的封闭原语，`label_targets` 每个 `part_id` 绑定一个部件，`answer` 以原始编号为键 | 公开图使用 P1、P2 等中性编号。颜色、几何、编号唯一性和目标完整性通过宿主检查。旧题可以没有图 |
| `curve_prediction` | `prediction_sample_points` 为严格递增的横坐标，`answer` 是等长的有限纵坐标数组。可选 `prediction_y_range` 的 `min`、`max` 覆盖答案 | 完整草稿使用逗号分隔的数值，未填完的草稿用 JSON 字符串数组保留空位。无横坐标时按从零开始的序号绘制 |
| `open_ended` | `rubric_criteria` 每项有唯一 `id`、`title` 和正的有限分值 `max_points` | 多行文本。交卷后冻结作答，待评分题可在重开后继续处理 |

## 进度、复习与模拟考契约

- **`progress.json`（学习进度与掌握度）。** 记录三部分：一是 `concept_states`（各课概念的首答独立正确计数 `0..2`、`passed_unchecked` 标记、已用过的题编号）；二是 `topic_mastery`（各主题的 `alpha`、`beta`、`last_decay_utc`，默认起步 `1.0, 1.0`）；三是 `mistake_book`（错题当前重现阶段 `0..4` 对应 `1, 3, 7, 16, 35` 天、累计错次、`next_due_utc`，供一期今日页到期错题调度与二期独立错题本视图共用）及按本地日期聚合的学习时长秒数。
- **`reviews.json` 与 `reviews.jsonl`（FSRS-6）。** `reviews.json` 存放每张卡的当前调度快照（`state`: `new` / `learning` / `review` / `relearning`、`step`、`stability`、`difficulty`、`due_utc`、`last_review_utc`）；`reviews.jsonl` 以只追加方式记录每次评分前后的状态快照与时间戳，按 `Z` 撤销时回滚最后一条记录并写入撤销标记。
- **`exams/<examId>.json`（模拟考实例）。** 保存组卷种子、分节与题目编号列表、`status`（`in_progress` / `grading` / `submitted` / `abandoned`）、`remaining_seconds`、题目快照 `question_snapshot`、当前题 `current_question_id`、每题实时作答草稿与标记状态；交卷后同文件固化总分、分主题得分率和逐题判分明细。 新试卷按场次分配独立编号，记录 `started_at_utc` 和 `submitted_at_utc`。旧版 `current.json` 按原编号打开，不从文件修改时间推断考试时间。损坏的单份试卷不影响其他试卷与课文，界面提示并保留原件。
- **试卷与进度的保存顺序。** 课程会话按发起顺序写入。每份文件以上一次成功保存或读取时的摘要为基线，摘要只留在内存。另一个窗口即使在同一秒改写，也会使旧基线失效。从备份恢复后显式保存会单独保留损坏的主文件，并保护已有的高版本文件。
- **记录成绩。** 本机确认交卷并完成全部评分后，先将 `include_in_progress` 和最终成绩一起写入试卷，再将试卷编号写入 `progress.json` 的 `recorded_exam_ids`，与掌握度和错题同一次保存。中间退出会在下次打开时按提交顺序补记。旧卷与分享包导入的历史成绩不重放。放弃时写入 `abandoned` 并清除未确认的分项草稿，保留原作答，不生成报告。
  - 评分中的 `rubric_drafts` 以题号和细则编号为两级键，保存文本输入，允许暂时为空或不完整。确认一题即移除该题草稿。
  - 开放题在 `results[题号].assessment` 记录评分方式、评阅者分数与反馈。`criteria` 各项由 `id`、原始 `points` 和模型的 `reason` 组成。模型必须按细则各给一次分和理由，不能缺项、重复或越界。自评可省略理由。总分由宿主按原卷换算，模型不能覆盖本地计算。旧版总分回复和旧卷不补造分项。

## 检索数据库结构（`index.sqlite`）

每门课独立一个 SQLite 文件，开启 WAL 模式；课程生成模型运行期间绝不持有写事务：

| 表名 | 主要字段 | 说明 |
|---|---|---|
| `index_meta` | `key PRIMARY KEY, value` | 存放 `schema_version`、`chunker_version`、`embedding_model`、`embedding_dim`、`sources_fingerprint`、`built_at_utc` |
| `chunks` | `chunk_id PRIMARY KEY, source_id, page_or_segment, locator_json, heading_path, normalized_text, token_count` | 资料页与已定稿课程内容的切分片段 |
| `chunks_fts` / `inverted_postings` | `chunk_id`、分词词项与位置权重 | 优先使用 SQLite `FTS5` 虚拟表；运行环境未启用 FTS5 时自动启用纯托管分词器写入 `inverted_postings` 普通表 |
| `chunk_vectors` | `chunk_id PRIMARY KEY, embedding` | `sqlite-vec` 虚拟表，维度由当前嵌入模型决定；嵌入不可用时该表为空，检索自动降级为纯词法 |

重建索引时在单个写事务内写入新数据并更新 `index_meta`，中途取消或异常即整事务回滚，旧索引保持可读。

## 课程生成任务

`runs/<runId>/` 按阶段创建以下记录。

| 文件 | 内容 |
|---|---|
| `run.json` | 运行与课程编号、资料编号序列、考试日期、课程规模、提示词和算法版本、运行状态 `end_reason`、检查位置或大纲与单元进度 |
| `events.jsonl` | 全部课程生成事件，按序号追加 |
| `checkpoints/` | 各阶段的检查点 |
| `usage.json` | 按角色汇总的请求数、Token 数、折算金额和单价来源（`user` / `provider_catalog` / `builtin_table` / `unknown`；未知单价不记 0） |

新课读完资料后先写 `run.json.pending`，检查页接收后改名为 `run.json`。此时 `end_reason` 为 `awaiting_source_review`，只有资料和检查记录，没有模型事件、用量或课程清单。

- `source_review` 包含 `title`、`source_id`、`page_number`、`saved_at_utc` 和从零开始的 `revision`。每次保存都增加修订号。页号始终指原页，调序只改变资料清单里的数组顺序。校对内容和确认状态仍以各自的 `source.json` 为准。
- 可选的 `review_attachments` 按资料编号记录初始 `original`、`companion_subtitle` 和 `crop_hashes`。原件和字幕沿用资料清单的内容寻址，裁剪图使用资料内相对路径和 SHA-256。多次保存使旧引用退出备份后，放弃草稿仍可核对这些文件。遇到额外文件、链接、附件摘要变化或无法确认身份的清单时保留目录。
- `review_file_hashes` 记录首次检查中各份 `source.json` 的最后写入摘要。删除前核对清单，外部修改后保留目录。
- 上述三个字段仅用于本机首次检查。恢复时要求主记录有效，备份不能授权覆盖或删除。首次规划复核后将记录改为 `running` 并移除这些字段。旧运行可以没有这些字段。课包导出排除整个 `runs/`。

有大纲的运行还可带 `outline_edits`，只保存原规划版本、课程名、主题列表、是否采用样卷和当前选择的规模。恢复时按 `approved_outline` 的版本验证，术语、公式、证据和样卷仍来自原规划。草稿可以有未填完的标题，不能直接交给写作。保存与批准都先核对打开时的 `run.json` 摘要。批准后由宿主重新校验并清除编辑记录。

首次规划后再校对，使用独立的 `source_edits` 书签记录原页号和修订号。它不授予删除课程目录的权限，且要求 `outline_approved` 为假。恢复手稿时允许保留原规划已有、当前仍在检查的引用编号。真正批准时只接受本轮已确认的证据。重新规划中断时保留书签，取得待审的大纲后清除。

开始写作后，`stage` 记录最近阶段，`unit_issues` 按单元编号保存未完成项的主题、类型、原因码和可选题号，`ready_topic_ids` 记录本次确认可先学的主题。旧检查点允许省略这些字段。恢复面板同时核对课程清单的就绪状态，从同一运行的 `usage.json` 读取用量，不回放未校验文本。单元超时和轮次上限不停止其他主题，装配失败按 `CourseValidationIssue.Part` 失效相关草稿。限流、断网和预算保护仍优先停止全局派发。

每个单元可处于待处理、进行中、已完成、失败、待人工处理五种状态。大纲等待批准时使用 `awaiting_outline_approval`。运行记录还区分 `paused`、`completed`、`max_iterations`、`timeout`、`cancelled`、`rate_limited`、`failed`，仅 `completed` 和 `cancelled` 关闭恢复入口。

本地结束将 `end_reason` 改为 `cancelled`，更新 `completed_at_utc` 并清空 `pause_reason`、`outline_edits` 和 `source_edits`，保留已批准的大纲、已完成单元和 `usage.json`。主记录提交后追加一个结束事件。旧日志损坏时保留原文件并提示用户，课程库仍以主记录决定能否恢复。

## 事件与审批

事件经进程内事件总线分发。总线实现 `IBridgeEventSink`，按事件名订阅，绑定界面 `IDispatcher` 后在非界面线程发事件时自动切回界面线程。单个订阅者的异常不影响其他订阅者。

| 频道 | 载荷要点 | 接收方应做的事 |
|---|---|---|
| `cook:started` | 运行编号、课程编号、能力档位 | 课程生成进度页用运行编号绑定本次运行 |
| `cook:stage` | 运行编号、阶段、状态、计数 | 更新阶段进度 |
| `cook:progress` | 运行编号、序号、阶段、单元类型（课/练/题）与编号、主题编号、单元状态与主题状态（就绪时为 `ready`） | 更新主题卡片的进度，待人工处理的单独标出；主题就绪后开放「先学」 |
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
- 审批标识一次性使用，绑定课程、运行和请求。默认超时（如 2 分钟）未响应即视为拒绝。执行写入时再次检查路径和基线哈希，拒绝并发覆盖。取消或过期的审批不能复用。

## 契约定义

| 领域 | 位置 |
|---|---|
| 课程内容、引用定位、题型、内容块类型 | `LearnFast.Contracts/Course/CoursePayloads.cs` |
| 资料、资料页、读取状态 | `LearnFast.Contracts/Ingest/IngestPayloads.cs` |
| 课程生成任务、单元状态、预算 | `LearnFast.Contracts/Cook/CookPayloads.cs` |
| 文本模型、向量、重排、语音输入、语音合成、增强模型的配置 | `LearnFast.Contracts/App/` 下的对应文件 |
| 课程生成事件 | `LearnFast.Contracts/Events/CookEventPayloads.cs` |
| 领域常量：题型、块类型、绘图原语、判分五态、主题状态、结束原因、动作词、单价来源、读取状态（含 `pending_ocr`）、信任级别、编号规则 | `LearnFast.Contracts/LearnFastDomainConstants.cs` |

- 事件载荷是强类型对象，在所属层的源生成 `JsonSerializerContext` 里注册。
- 中文显示名称在 `LearnFast.App/UI/Localization` 里映射，枚举和标识在服务层保持稳定。
- 哈希从原始字节计算。解码 UTF-8 后去掉开头的 BOM，把 CRLF 和 CR 归一成 LF。偏移按规范化文本里从 0 起的 UTF-16 代码单元计算，区间左闭右开。

## 课程装配与交换

`CourseValidator.ValidateNextTopic` 逐主题核对同一课程内的课次、题目、卡片编号。并行草稿不预占编号，只有通过校验的主题才在串行装配时占用编号。导入闪卡和外部课包同样检查跨主题冲突。

`.lfpack` 的声明与实际条目须一一对应，大小、摘要和分享范围须匹配。附带资料和学习进度是两个独立开关，默认均关闭。前者包括原件及字幕，后者包括模考作答。导入时先在同一文件系统的暂存目录中验证内容、标记外部来源并建立索引，再移动到目标目录。失败时丢弃暂存目录。保留未知块和字段，允许分享只含引用摘录的课包。导出遍历跳过符号链接。

## 构建配置与源生成序列化

- **工具链与包版本锁定。** 仓库根目录放置 `global.json`（锁定 .NET SDK `11.0.101`）、`Directory.Build.props`（统一 `TargetFramework=net11.0`、`Nullable=enable`、`ImplicitUsings=enable`、`IsAotCompatible=true`、`Deterministic=true`、`InvariantGlobalization=false`）和 `Directory.Packages.props`（启用 Central Package Management 和 `CentralPackageTransitivePinningEnabled` 锁定直接与传递依赖，禁止浮动版本号）。
- **分层源生成 JSON 上下文。** 产品代码使用源生成的 `JsonSerializerContext`，持久化字段名采用 `JsonKnownNamingPolicy.SnakeCaseLower`，写出保持确定性字段顺序。
  - `ContractsJsonContext`（`LearnFast.Contracts`）：课程包、资料、进度、复习、考试、配置与事件总线全部跨层契约。
  - `InfrastructureJsonContext`（`LearnFast.Infrastructure`）负责内部检查点存储、单价目录与本地缓存清单。
  - `IngestIpcJsonContext`（`LearnFast.Infrastructure`）负责读取子进程的消息帧及请求和结果载荷。
  - `AgentToolJsonContext`（`LearnFast.Agent`）：所有代理工具入参 Schema 与 `submit_*` 草稿载荷。
  - `AppUiJsonContext`（`LearnFast.UI`）负责窗口布局快照。

## 界面、资源与 NativeAOT

- 组件在 `OnMount` 订阅状态，在 `OnUnmount` 取消请求并释放订阅。跨课程和切页的更新要核对请求版本，不能只依赖 `AdoptProps` 触发加载。
- `.awaui` 列表使用稳定的 `@key`。
- Arc 与 Shadcn 的组件名冲突时用别名，别名组件的字符串属性用显式表达式。
- 主题配置为窗口、Arc 和 Shadcn 设置语义色，`Styles/app.css` 定义样式与状态色。自绘表面订阅调色板的变化，同一明暗模式下换色也要重画。
- 正文排版：标题衬线，正文无衬线，数字等宽。行距使用实际行高。
- 记录可诊断的错误，并向用户显示中文提示。不得用空的异常处理隐藏失败。
- 七个产品工程启用 `IsAotCompatible`。新 JSON 类型在所属层的 `JsonSerializerContext` 里注册。保持已有的字段名、数据库快照和哈希计算方式。改动后检查发布日志里的裁剪和动态代码告警。
- AwAUI 的源生成器在 0.3.16 有一个已知问题：为 `.awaui` 生成的分部类没有发射可空上下文，合法的可空 `[State]` 字段会误报 CS8669。novelist 用 `NoWarn` 压掉了它，升级 AwAUI 后再核对是否还需要。

## 第三方许可

Linux 使用系统提供的 Zenity、libsecret、ALSA 工具、xdg-open 和 FFmpeg。发布工具按两个可执行工程的 Linux 还原图生成第三方声明。仅声明 SPDX 表达式的包引用共享许可正文，保留各自的版权元数据。包内含 OCR 与文档模型，检索和语音权重、词典和音色另装。

Windows 的独立课件浏览窗口使用 Microsoft.Web.WebView2 1.0.4443.33 包内的 Win32 头文件和静态加载器，BSD-3-Clause，打包工具自动附带该包的 LICENSE.txt 与 NOTICE.txt。浏览器运行时由 Windows 提供。音视频读取调用系统 Media Foundation，不分发外部解码器。

分发前逐一核对下表，并遵守三条随包要求：一是构建时自动生成**第三方许可全文文件**，列出包内全部依赖的名称、版本、许可和全文并随安装目录分发；二是对任何从宽松许可上游改编的文件，在声明清单与文件头**逐处列明来源**；三是 `scripts/package_release.cs` 把仓库根目录的 `LICENSE` 和 `NOTICE.md` 以 `LICENSE.txt`、`NOTICE.txt` 放进分发包，`scripts/verify_publish.cs --dist` 校验它们存在，发布页上二进制与同一标签的源码放在一处（GitHub Release 会自动附上源码包）。

| 组件 | 许可 | 注意 |
|---|---|---|
| AwAUI | MIT | — |
| AwA.Arc | MIT | — |
| Microsoft Agent Framework 及其依赖 | MIT | — |
| Sdcb.SimdPaddleOCR 及模型包 | Apache-2.0 | 模型来自 PaddlePaddle 生态，分发时保留来源和许可说明 |
| Sdcb.SimdCodecs | MIT | 不引入可选的 HEIF/HEVC 子包（`project.assets.json` 已核对无 `Heif` 依赖） |
| bblanchon.PDFium.Win32 / PDFium | MIT / BSD-3-Clause | 包装包为 MIT，内含 `pdfium.dll` 为 Chromium PDFium（BSD-3-Clause），分发时保留许可全文 |
| RaTeX 原生库 | MIT | M0 V3 已核对 `RaTeX 1.0.0` 包内 `LICENSE`（Sylinko, MIT）、`licenses/RaTeX-MIT.txt`（erweixin, MIT）及 `THIRD_PARTY_NOTICES.win-x64.txt`（依赖全部 MIT / Unicode-3.0） |
| KaTeX 字体 | SIL OFL 1.1 | 随 Arc 的公式包与 `RaTeX 1.0.0` 内嵌，保留 `KaTeX-fonts-NOTICE.txt` 与 `SIL-OFL-1.1.txt` |
| ONNX Runtime | MIT | — |
| Microsoft.ML.Tokenizers | MIT | — |
| sqlite-vec | Apache-2.0 | 分发前核对 |
| Microsoft.Data.Sqlite | MIT | — |
| Markdig | BSD-2-Clause | — |
| LibGit2Sharp | MIT | 它带入的 libgit2 是 GPL-2.0 附链接例外，随二进制分发时需遵守该例外的条款 |
| KokoroSharp | MIT | 它依赖的 NumSharp、NAudio、Silk.NET 各有自己的许可，分发前一并核对 |
| Kokoro 语音模型与音色 | Apache-2.0 | 模型与音色为 Apache-2.0。sherpa-onnx 的多语言包另带 `espeak-ng-data/`（espeak-ng，GPL-3.0，包内没有许可说明）和 CppJieba 词典（MIT）；随完整包分发或按需下载时带上各自的许可说明，作者的授权不覆盖这些第三方数据 |
| sherpa-onnx 及其各平台 runtime 包 | Apache-2.0 | 语音识别、静音检测，以及可选的语音合成 |
| 语音识别模型 | 随模型的许可 | Zipformer 双语流式模型为 Apache-2.0；SenseVoiceSmall 采用 FunASR 模型开源协议 v1.1，允许商用与再分发，要求署名并保留模型名称，另含不得诋毁、违约自动终止、协议可修订等条款；Silero VAD 为 MIT。已核对的来源、版本与校验值见[本地模型验证报告](../verification/local-models-report.md) |
| BGE Small、BGE Reranker | MIT | 上游 BAAI 的模型卡声明 MIT；Hugging Face 上的 ONNX 转换仓库未声明许可。下载和分发时保留上游的许可说明 |

aula 是 AGPL-3.0-only，AwA.Code 没有许可证文件。LearnFast 不包含这两个项目的任何代码、提示词或素材。

LearnFast 自身的代码以 **AGPL-3.0-only** 授权，全文见仓库根目录 `LICENSE`。`NOTICE.md` 依据 AGPL 第 7 条附加两条：名称与图标（`assets/brand/` 下的美术作品）不随许可证授权，修改版必须改名、换图标并标明自己是修改版。另向需要闭源使用的用户提供商业授权。双授权成立的前提是 `src/` 下每一行代码的版权都属于项目作者：因此不引入来源或许可不明的代码；接收外部贡献前先签署贡献者许可协议，否则这部分代码不能进入商业授权版本。
