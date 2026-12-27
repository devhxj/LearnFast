# Windows x64 v0.1.0 验收记录

## 课程流程

2026-12-27 在 Linux x64、SDK 11.0.100 下运行以下命令。桌面课程会话、制作与审批、学习、导师、复习撤销和模拟考草稿恢复接入后，构建 0 警告，128 个单元测试、137 个集成测试通过。

```bash
dotnet restore LearnFast.slnx
dotnet build LearnFast.slnx --no-restore -warnaserror
LEARNFAST_FAKE_AI=1 LEARNFAST_FAKE_DELAY_MS=2 dotnet test --solution LearnFast.slnx --no-build
```

`DesktopWorkspaceTests` 通过桌面组合根分别处理主题种子和自制字幕。宿主约束证据范围，盲审后恢复选项顺序。通过课程库打开已有课程不会重新生成并覆盖已编辑的示例。课程切换时从本地恢复学习、复习和模拟考状态。

## 验证边界

模拟模型覆盖离线协议。真实在线供应商、学校账户、物理音频设备、真实讲义与手写照片的识别误差另行验证。早期 CI 52113397989 仅验证了改动前的 Windows 交付流程。

## 分发检查

Windows 运行 52116001750 中两条桌面流程在清理只读 Git 对象时抛出异常，现与已有的 G7 夹具共用清理路径。新增的 `LearnFast.SpeechWorker` 单独编译为 NativeAOT，独立加载其 Windows x64 运行库。CI 分别以 `avx2` 和 `base` 发布，验证 PE 类型、版本、递归文件清单和解压后的自检。第三方清单按两个工程的 win-x64 还原结果生成。上游补充文本见 `scripts/licenses/`，来自 AwAUI f3e0a5c、AwA.Arc 87e8422、Protobuf v30.2、PDFium 和 Apache License 2.0。

## 学习、图形与语音

学前单选题与题库共用本地判分器，只有有效作答才能通过。模拟考试冻结题目分值与交卷结果。函数图读取 expression、x_min、x_max，封闭绘图读取 primitives 的 type、coordinates、part_id、label 和主题色令牌。外部 SVG 在显示前重新校验。

按住 F9 或点击输入页底部按钮开始本地口述，最长一分钟，切页后丢弃未提交结果。新建课程可选 PCM16 WAV，源文件支持单声道和立体声。独立目录 speech 中的语音进程与主程序各自加载自己的原生运行库。按[权重清单](local-models-report.md)部署到数据目录或安装目录的 models 子目录。运行库随程序分发，权重单独安装。独立运行 `LearnFast.exe --speech-test` 验证合成、实时识别与分段转写，不录制麦克风。

2026-12-27 Linux 运行 `dotnet run --project src/LearnFast.App --no-build -- --smoke-test` 通过 6 项。窗口运行、Windows 原生发布和真实模型需单独验收。测试截图输出到 artifacts/screens，动画基准图位于 tests/Fixtures。

## 断点恢复与材料导入

制课协议由源生成元数据生成。每波任务结束后保存 runs/<runId>/drafts.json，恢复时重新确认审批，已校验且复用键相同的单元可跳过。待复核主题不进入学习题库。课程库可恢复未完成任务。订正前后都按本轮证据和预期题号校验。

CSV 导入新建外部课程并按主题分片，重开后可复习。Moodle 和 Canvas 的只读 HTTPS 文件链接仅跟随同源跳转，限制文件格式和大小，不读取浏览器凭据。登录页不当作课件。学习页按 8 FPS 播放，支持拖动和逐幕查看。2026-12-27 在 Linux 重跑上述命令，构建无告警，128 个单元测试和 141 个集成测试全部通过。

## 开放题和分发自检

开放题按各条细则自评，也可明确发送给文本模型单评或复评。交卷后冻结作答，尚未评分的答案保存在 grading 状态，全部评分后才出报告。格式不合法的模型响应不扣分。单元与集成测试合计 271 项在 Linux 通过。自制四行印刷样张（600×320）预热后 OCR 平均 164.02 ms，此数值不代表整页讲义或手写白板。

分发自检扩至 7 项，新增模拟文本模型制课与 Git 快照，本机已通过。CI 独立运行模型测试，强制要求三份权重齐备。签名覆盖版本、完整提交号、两种 ZIP 的文件名和 SHA-256。公钥见 scripts/release-ed25519.pub，签名在仓库和 CI 之外计算。Windows distribution 的暂存任务核对来源与签名并复测 ZIP，发布事件另行从正式版本下载检查。
