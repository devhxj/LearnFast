using System.Globalization;
using AwAUI.Localization;

namespace LearnFast.App.UI.Localization;

/// <summary>
/// 简体中文界面文案中心（统一经 <see cref="AwAUI.Localization"/> 管理，服务层保持稳定英文标识）。
/// </summary>
public static class AppStrings
{
    // AwAUI LocalizationManager 内部持有线程亲和的 State<T>（design/38），按线程创建实例避免跨窗口或并行无头测试越线程读取。
    private static readonly ThreadLocal<LocalizationManager> ThreadManager = new(CreateManager);

    public static string Get(string key) => ThreadManager.Value!.T(key);

    private static LocalizationManager CreateManager()
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["app.title"] = "LearnFast",
            ["app.tagline"] = "把原始课件做熟成打开就能学的课程包",
            ["nav.today"] = "今日",
            ["nav.courses"] = "课程",
            ["nav.review"] = "复习",
            ["nav.exam"] = "模拟考",
            ["nav.tutor"] = "导师",
            ["nav.search"] = "搜索 (Ctrl+K)",
            ["nav.settings"] = "设置",
            ["nav.theme.warm"] = "暖纸",
            ["nav.theme.pine"] = "松墨",
            ["nav.new_course"] = "新建课程",
            ["today.empty_title"] = "今天还没有待办任务",
            ["today.empty_desc"] = "打开内置示例课程体验「学 → 刷 → 考」，或导入讲义开始制作第一门课。",
            ["today.open_sample"] = "打开示例课程",
            ["courses.empty_title"] = "还没有课程包",
            ["courses.empty_desc"] = "拖入讲义、PPTX、照片或字幕，确认读取后即可启动做熟。",
            ["courses.sample_ready"] = "内置示例课已就绪",
            ["review.empty_title"] = "今日暂无到期闪卡",
            ["review.empty_desc"] = "学完一课后，闪卡会按 FSRS-6 间隔自动排入复习队列。",
            ["exam.empty_title"] = "还没有模拟考记录",
            ["exam.empty_desc"] = "可从课程主页按模板组卷，中途关闭也会保留剩余时间与草稿。",
            ["tutor.phase2_title"] = "导师对话将于二期 M2.1 开放",
            ["tutor.phase2_desc"] = "一期主链路已保留来源信任状态与回合级防注入接缝。",
            ["onboarding.title"] = "欢迎使用 LearnFast",
            ["onboarding.step1"] = "1. 数据目录",
            ["onboarding.step2"] = "2. 文本模型",
            ["onboarding.step3"] = "3. 口述配置",
            ["onboarding.step4"] = "4. 示例课程",
            ["onboarding.step5"] = "5. 开始学习",
            ["onboarding.copy_sample"] = "复制内置示例课《三角函数与单位圆》",
            ["onboarding.probe_mic"] = "检测麦克风",
            ["onboarding.next"] = "下一步",
            ["onboarding.prev"] = "上一步",
            ["onboarding.finish"] = "完成并进入",
            ["settings.title"] = "设置",
            ["settings.section.llm"] = "文本模型（五协议）",
            ["settings.section.retrieval"] = "向量检索与重排",
            ["settings.section.ocr"] = "本地 OCR",
            ["settings.section.speech"] = "口述语音（本地 / 在线）",
            ["settings.section.appearance"] = "外观与动效",
            ["settings.section.data"] = "数据与示例课",
            ["settings.probe_tools"] = "检测工具调用",
            ["settings.restore_sample"] = "一键恢复内置示例课",
            ["settings.preview_url"] = "请求地址预览",
            ["mic.hold_hint"] = "按住 F9 说话",
            ["mic.undo"] = "撤销纠偏"
        };

        var source = new DictionaryLocalizationSource().Add("zh-Hans", dict);
        var manager = new LocalizationManager(CultureInfo.GetCultureInfo("zh-Hans"));
        manager.AddSource(source);
        return manager;
    }
}
