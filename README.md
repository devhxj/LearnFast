# LearnFast

把讲义、幻灯片、白板照片、PDF 和讲课录音「做熟」成打开就能学的课程包：能点的课、能答的题、能刷的卡、能模考的卷，每段内容都能追溯到原资料的那一页、那一秒。

LearnFast 是本地优先的桌面应用，课程、进度和密钥都留在本机。

- **运行时与界面**：C#、.NET 11、AwAUI、AwA.Arc、NativeAOT
- **代理与编排**：Microsoft Agent Framework 的 Harness 与 Workflows
- **本地能力**：Sdcb.SimdPaddleOCR、本地嵌入与重排、语音输入、判分、FSRS-6 调度
- **硬约束**：所有功能只靠「文本模型 + 本地能力 + SVG 生成」就能使用。视觉、生图、在线语音等模型是逐项开启的增强，缺了不影响功能能否使用

> **状态（2026-12-25）**：M0 技术验证和一期主链路已完成，二期做到 M2.1，M2.2 在开发中。项目处于早期：真实桌面窗口、在线模型和几项本地模型权重还没有在真机上验收，详见[当前状态](#当前状态)。

## 当前状态

| 阶段 | 内容 | 状态 | 验证报告 |
|---|---|---|---|
| M0 | 技术验证 V1–V15 | 完成。V1 部分通过：真实桌面窗口启动待人工确认 | [M0](docs/verification/m0-report.md) |
| 一期 M1.1–M1.7 | 导入、读取检查、做熟、学习、练习、复习、模拟考、今日、搜索、语音输入、设置 | 完成 | [M1.1/M1.2](docs/verification/m1-1-m1-2-report.md) · [M1.3](docs/verification/m1-3-report.md) · [M1.4](docs/verification/m1-4-report.md) · [M1.5](docs/verification/m1-5-report.md) · [M1.6](docs/verification/m1-6-report.md) · [M1.7](docs/verification/m1-7-report.md) |
| 二期 M2.1 | 导师对话、旁问、轻量学习记忆 | 完成 | [M2.1](docs/verification/m2-1-report.md) |
| 二期 M2.2 | 增量改课、三方合并撤销、课程版本历史 | 开发中，尚无验证报告 | — |
| 二期 M2.3–M2.4 | 错题本、统计、更多题型、朗读、录音转写、增强模型、课程包分享 | 未开始 | [06](docs/architecture/06-verification-roadmap-and-acceptance-gates.md) |
| 三期 M3.1–M3.2 | Moodle 与 Canvas 只读接入、笔记导出、日历、FSRS 参数拟合 | 未开始 | [06](docs/architecture/06-verification-roadmap-and-acceptance-gates.md) |

**已验证（2026-12-25，本机）**

- 构建：7 个工程，0 警告，0 错误
- 测试：160 个全部通过（单元 93，集成 67）
- 基线回归 G7：对应的自动化测试随全量测试一起通过。配置是关闭全部增强模型，只用模拟文本模型
- M2.1 报告记录：Release win-x64 NativeAOT 发布没有 IL 裁剪和动态代码告警，`--smoke-test` 5/5 通过

**尚未验证**

- 真实桌面窗口的启动与交互。目前界面验收都在 `AwAUI.Headless` 下完成
- 真实在线供应商的 API Key。五种协议只验证了编码、拦截和模拟模型
- 真实的 BGE 嵌入与重排 ONNX 权重
- 本地语音识别的真实口述字错率。识别引擎还没有随核心包分发
- 真实讲义和白板照片的 OCR 准确率
- FSRS-6 官方 JSON 测试向量逐位对拍
- 200 页真实讲义的做熟耗时与费用
- 不要求 AVX2 的核心包，以及逐包的许可全文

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

## 功能

| 领域 | 已有 | 期 |
|---|---|---|
| 导入与读取 | PDF（文本层与扫描页）、PPTX、DOCX、图片、字幕、纯文本。读取在独立子进程里跑 | 一期 |
| 读取检查 | 页图叠识别框，低置信度描边，公式补 LaTeX，图注，页序调整，排除，重新识别。确认过的页才进入做熟 | 一期 |
| 检索 | 每门课一个 `index.sqlite`。词法（FTS5）与向量（sqlite-vec）混合，倒数排名融合，可加重排 | 一期 |
| 做熟 | 规划、大纲确认、写作（课与练拆分）、审题与裁判、装配、定稿。按内容哈希续跑，有预算账本和做熟面板 | 一期 |
| 水彩风课程 | 分步、自由浏览、纯阅读三种走法。八种内容块：标题、正文、公式、示意图、函数图像、提示框、先猜一猜、水彩动画。引用侧栏 | 一期 |
| 练习与判分 | 单选、多选、判断、短答、数值、表达式六种题型，本地判分，分级提示，常见错误诊断 | 一期 |
| 闪卡与模拟考 | FSRS-6 调度。模拟考按模板抽题，出分主题报告 | 一期 |
| 今日与搜索 | 跨课程的今日计划。全局搜索 | 一期 |
| 语音输入 | 输入框旁的口述按钮，术语热词纠偏。识别引擎待接入 | 一期 |
| 导师对话 | 工具模式、无工具模式、临时旁问。回答带引用。学习记忆分三层。写入逐项批准 | 二期 M2.1 |
| 增量改课 | 计划、逐项审批、三方合并撤销、课程版本历史浏览 | 二期 M2.2，开发中 |

## 工程结构

```
LearnFast.slnx
src/
  LearnFast.Contracts/        跨层的请求、结果、事件载荷、领域常量
  LearnFast.Core/             服务接口与纯领域逻辑：判分、FSRS-6、掌握度、今日计划、课程校验、切片
  LearnFast.Infrastructure/   文件、SQLite、Git、模型客户端、读取、OCR、检索、做熟编排
  LearnFast.Agent/            MAF Harness 工厂、工具注册表、各角色的运行器、工作流
  LearnFast.App/              组合根、窗口、界面状态、页面、事件分发
tests/
  LearnFast.Tests/            领域与契约的单元测试
  LearnFast.IntegrationTests/ 文件、SQLite、Git、检查点、模拟模型驱动的全流程、AwAUI.Headless 界面测试
scripts/                      单文件 C#：许可清单、发布包校验、发布打包
docs/                         架构文档、验证报告、研讨记录、参考项目分析
```

引用规则：Contracts 不引用任何工程。Core 只引用 Contracts，不引用 AwAUI 和 MAF。Agent 引用 Contracts、Core 和三个 MAF 包。Infrastructure 引用 Contracts、Core，通过 Core 里的接口使用代理。App 引用全部。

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

仓库还没有许可证文件。第三方依赖的许可见 [05 · 第三方许可](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可)。

## 参考项目

| 项目 | 取什么 | 不取什么 |
|---|---|---|
| [aula](https://github.com/luumlabs/aula) | 功能形态、做熟的角色分工、水彩动画的数据化设计、错题重现的间隔。分析见 [aula 分析](docs/research/2026-12-25-aula-analysis.md) | 代码、提示词、素材、名称与图标 |
| [novelist](https://github.com/devhxj/novelist) | 工程分层、MAF Harness 的用法、多协议模型客户端、嵌入与重排、事件总线、验收与发布流程 | 写作领域的逻辑 |
| [AwA.Code](https://github.com/AwAUI/AwA.Code) | Git 与 Markdown 放在不依赖界面的核心层的思路 | 代码 |
