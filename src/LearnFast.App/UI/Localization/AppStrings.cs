using System.Globalization;
using AwAUI.Localization;
using LearnFast.Contracts;

namespace LearnFast.App.UI.Localization;

/// <summary>界面语言选项描述符（使用各语言母语自称，避免在非目标语言下无法辨识）。</summary>
public sealed record UiLanguageOption(string Code, string NativeLabel);

/// <summary>
/// 多语言界面文案中心（统一经 <see cref="AwAUI.Localization"/> 管理，默认支持简体中文、日本語、한국어与 English）。
/// </summary>
public static class AppStrings
{
    // AwAUI LocalizationManager 内部持有线程亲和的 State<T>（design/38），按线程创建实例避免跨窗口或并行无头测试越线程读取。
    private static readonly ThreadLocal<LocalizationManager> ThreadManager = new(CreateManager);
    private static string _activeCultureTag = ResolveSupportedCulture(LearnFastDomainConstants.UiLocales.System);

    /// <summary>
    /// 产品在中文界面里的显示名。英文名 LearnFast 只用于标识符（AppId、目录、环境变量、命名空间）。
    /// </summary>
    /// <remarks>
    /// 窗口标题在界面树之外设置（<c>Program.cs</c>），与中文界面文案共用本常量，避免两处显示名各改各的。
    /// </remarks>
    public const string ProductDisplayName = "学得快";

    public static IReadOnlyList<UiLanguageOption> SupportedLanguages { get; } =
    [
        new(LearnFastDomainConstants.UiLocales.ZhHans, "简体中文"),
        new(LearnFastDomainConstants.UiLocales.Ja, "日本語"),
        new(LearnFastDomainConstants.UiLocales.Ko, "한국어"),
        new(LearnFastDomainConstants.UiLocales.En, "English")
    ];

    public static string CurrentCulture => Volatile.Read(ref _activeCultureTag);

    /// <summary>
    /// 将请求或系统区域标签归一化至受支持的中日韩英四语言之一（无法匹配时回退至英文）。
    /// </summary>
    public static string ResolveSupportedCulture(string? requestedTag)
    {
        var raw = string.IsNullOrWhiteSpace(requestedTag)
            || string.Equals(requestedTag, LearnFastDomainConstants.UiLocales.System, StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.CurrentUICulture.Name
            : requestedTag.Trim();

        if (raw.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return LearnFastDomainConstants.UiLocales.ZhHans;
        }

        if (raw.StartsWith("ja", StringComparison.OrdinalIgnoreCase))
        {
            return LearnFastDomainConstants.UiLocales.Ja;
        }

        if (raw.StartsWith("ko", StringComparison.OrdinalIgnoreCase))
        {
            return LearnFastDomainConstants.UiLocales.Ko;
        }

        if (raw.StartsWith("en", StringComparison.OrdinalIgnoreCase))
        {
            return LearnFastDomainConstants.UiLocales.En;
        }

        return LearnFastDomainConstants.UiLocales.En;
    }

    public static void SetCulture(string? requestedTag)
    {
        var resolved = ResolveSupportedCulture(requestedTag);
        Volatile.Write(ref _activeCultureTag, resolved);
        if (ThreadManager.IsValueCreated)
        {
            ThreadManager.Value!.SetCulture(resolved);
        }
    }

    public static string Get(string key)
    {
        var manager = ThreadManager.Value!;
        var target = Volatile.Read(ref _activeCultureTag);
        if (!string.Equals(manager.Culture.Name, target, StringComparison.OrdinalIgnoreCase))
        {
            manager.SetCulture(target);
        }

        return manager.T(key);
    }

    /// <summary>按指定语言读取文案（供多语言无头渲染与并发测试使用，不修改全局语言状态）。</summary>
    public static string GetForCulture(string key, string cultureTag)
    {
        var resolved = ResolveSupportedCulture(cultureTag);
        var dict = CreateCatalogDictionary(resolved);
        return dict.TryGetValue(key, out var value)
            ? value
            : StringsZhHans.Create().GetValueOrDefault(key, key);
    }

    /// <summary>返回指定语言字典快照（供自动化键完备性校验）。</summary>
    public static IReadOnlyDictionary<string, string> GetCatalogSnapshot(string cultureTag) =>
        CreateCatalogDictionary(ResolveSupportedCulture(cultureTag));

    private static LocalizationManager CreateManager()
    {
        var source = new DictionaryLocalizationSource()
            .Add(LearnFastDomainConstants.UiLocales.ZhHans, StringsZhHans.Create())
            .Add(LearnFastDomainConstants.UiLocales.Ja, StringsJa.Create())
            .Add(LearnFastDomainConstants.UiLocales.Ko, StringsKo.Create())
            .Add(LearnFastDomainConstants.UiLocales.En, StringsEn.Create());

        var initial = Volatile.Read(ref _activeCultureTag);
        var manager = new LocalizationManager(CultureInfo.GetCultureInfo(initial))
        {
            FallbackCulture = CultureInfo.GetCultureInfo(LearnFastDomainConstants.UiLocales.ZhHans)
        };
        manager.AddSource(source);
        return manager;
    }

    private static Dictionary<string, string> CreateCatalogDictionary(string resolvedTag) => resolvedTag switch
    {
        LearnFastDomainConstants.UiLocales.ZhHans => StringsZhHans.Create(),
        LearnFastDomainConstants.UiLocales.Ja => StringsJa.Create(),
        LearnFastDomainConstants.UiLocales.Ko => StringsKo.Create(),
        _ => StringsEn.Create()
    };
}
