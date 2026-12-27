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
