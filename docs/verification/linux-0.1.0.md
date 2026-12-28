# LearnFast v0.1.0 Linux x64 验证记录

2026-12-27，首发平台调整为 Linux x64。开发机为 Ubuntu 26.04.1 x86-64。正式分发选用 Ubuntu 24.04 的 GitHub Actions 构建，避免依赖开发机较新的 glibc。两台机器产物分别验证，哈希以签名清单为准。

## 范围与结果

| 闸门 | 本机验证 |
|---|---|
| G1 | SDK 11.0.101，9 个工程零警告零错误。主程序和语音进程均以 Release linux-x64 NativeAOT 发布。发布日志未检出 IL、NU、CS、MAAI 告警 |
| G2 | 128 项单元测试与 156 项集成测试全部通过。另在临时 D-Bus、GNOME Keyring 和 ALSA null 设备中重跑 LinuxPlatformTests，4/4 通过。环境受限的测试需单独启用，不能从总数推断真实模型推理已运行 |
| G3 | 复核[七项不变量](../architecture/01-product-design-and-principles.md#七项不变量)。覆盖引用与答案自检、跨主题编号冲突、未知块保留、外部来源降信任、清单完整性、索引失败回滚、审批与基线哈希。密钥格式扫描通过。分发包有 11 个 ELF 文件，91 条包元数据、37 份许可与声明正文。缺库、额外文件、错误 ELF、执行位丢失和哈希不一致均被拒绝 |
| G4 | AwAUI.Headless 四语言布局、明暗主题、公式分式、动画帧 0/46/92 的基准图比对。独立绘制 90° 旋转的起止帧，断言减少动效时保留目标角度。Xvfb 中验证 X11 默认与软件模式、窗口缩放、Ctrl+N、Ctrl+逗号和 Zenity 选图。截图保存在 artifacts/screens |
| G5 | 本机本次 600×320 印刷样图 OCR 48.93 ms，千段词法检索 0.916 ms，千卡 20 主题编排 0.048 ms，表达式判分 0.057 ms，水彩帧状态与 SVG 生成 0.004 ms。后者未包含实际 GPU 合成 |
| G6 | 同步中英文 README、架构导航、04、05、06 与模型报告。核对 NuGet 索引和项目还原图，AwAUI 0.3.27、Arc 0.3.11、Microsoft.Extensions.AI 11.1.0、Tokenizers 3.0.0。sqlite-vec 暂无稳定版，锁定 0.1.7-alpha.2.1 |
| G7 | CI 关闭在线增强并设 LEARNFAST_FAKE_AI=1，验证含延迟的工具调用、生成课程与修复续跑、学习、判分、复习撤销、续考、导师与改课、导入导出。主程序离线自检 7/7，独立语音进程原生接口自检成功 |

### 真实模型测量

[Ubuntu 24.04 首轮 CI](https://github.com/devhxj/LearnFast/actions/runs/52129351388) 对应提交 `f9e2139`，当时共 277 项测试。以下是该轮数据，最终构建的结果以发布提交对应的 Linux x64 工作流为准。

- 千段混合检索前八条，关闭重排 6.30 ms，启用本地 BGE 重排 121.11 ms。Silero VAD 已执行推理。印刷样图 OCR 65.44 ms。
- Kokoro 冷启动 5109 ms，生成 213550 字节 WAV。使用测试音频运行 Zipformer，首次流式输出 705 ms，最终输出 869 ms。通过系统 FFmpeg 管道运行 SenseVoice，冷启动 773 ms，返回 1 段。
- 权重独立获取，见[本地模型报告](local-models-report.md)。正式包包括语音运行库，用户另装对应权重。基础检索默认使用 FTS5。

## 复现

从仓库根目录执行。Ubuntu 构建工具包括 clang、zlib1g-dev，窗口、钥匙串和音频依赖见 [快速开始](../../README.md#快速开始)。完整命令和环境隔离见 [Linux 工作流](../../.github/workflows/linux.yml)。

```bash
export LEARNFAST_FAKE_AI=1 LEARNFAST_FAKE_DELAY_MS=2
dotnet restore LearnFast.slnx -warnaserror
dotnet build LearnFast.slnx --no-restore -warnaserror
dotnet test --solution LearnFast.slnx --no-build
mkdir -p artifacts/linux-x64
set -o pipefail
dotnet publish src/LearnFast.SpeechWorker -c Release -r linux-x64 -o artifacts/linux-x64/speech -warnaserror 2>&1 | tee artifacts/linux-x64.log
dotnet publish src/LearnFast.App -c Release -r linux-x64 -o artifacts/linux-x64 -warnaserror 2>&1 | tee -a artifacts/linux-x64.log
dotnet run --file scripts/generate_notices.cs -- artifacts/notices-linux.txt linux-x64
dotnet run --file scripts/verify_publish.cs -- artifacts/linux-x64 artifacts/linux-x64.log
dotnet run --file scripts/package_release.cs -- artifacts/linux-x64 artifacts/dist-linux-x64 artifacts/notices-linux.txt
dotnet run --file scripts/verify_publish.cs -- artifacts/dist-linux-x64 artifacts/linux-x64.log --dist
(cd artifacts/dist-linux-x64 && sha256sum -c SHA256SUMS.txt && ./speech/LearnFast.SpeechWorker --smoke-test && ./LearnFast --smoke-test)
```

## 验证下载包

从 [v0.1.0 发布页](https://github.com/devhxj/LearnFast/releases/tag/v0.1.0) 下载五项资产。用事先信任的仓库副本中的 [Ed25519 公钥](../../scripts/release-ed25519.pub) 核对下载的公钥。公钥文件 SHA-256 为 `0818b0690e94c7bc455554fd25e47237c26705b310478c60817f8eec224e7924`。以下命令在下载目录运行。清单首行必须与发布标签和源码提交一致。

```bash
set -e
echo '0818b0690e94c7bc455554fd25e47237c26705b310478c60817f8eec224e7924  release-ed25519.pub' | sha256sum -c
openssl pkeyutl -verify -pubin -inkey release-ed25519.pub -rawin -in SHA256SUMS.txt -sigfile SHA256SUMS.txt.sig
head -1 SHA256SUMS.txt
sha256sum -c SHA256SUMS.txt
sha256sum -c LearnFast-linux-x64.tar.gz.sha256
mkdir extracted
tar -xzf LearnFast-linux-x64.tar.gz -C extracted
(cd extracted && sha256sum -c SHA256SUMS.txt && ./speech/LearnFast.SpeechWorker --smoke-test && ./LearnFast --smoke-test)
```

签名私钥保留在 CI 之外。[草稿流程](../../.github/workflows/linux-stage.yml) 核对发布分支成功记录、main 提交、签名和实际归档摘要。正式发布事件触发独立下载、验签、解压、自检与桌面启动验证。

## 尚未验证

尚未使用真实学校账户、付费在线 API、付费在线生成 200 页讲义课程、真人麦克风语料或真实扫描讲义和白板数据。模拟讲义与语音推理不能证明实际成本、字错率或听感。物理摄像头、完整 Wayland 环境、真实 GPU 帧时间和桌面首帧交互时延未验收。Linux 的学校资料入口采用浏览器登录后手动选取下载文件，不做后台账户同步。本次未验证其他平台的发行包。
