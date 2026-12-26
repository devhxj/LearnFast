using System.Collections.Frozen;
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
    // 进程级静态缓存四语言只读字典与冻结查表字典，消除 GetForCulture / GetCatalogSnapshot / 跨线程渲染的重复分配。
    private static readonly Dictionary<string, string> RawZhHans = StringsZhHans.Create();
    private static readonly Dictionary<string, string> RawJa = StringsJa.Create();
    private static readonly Dictionary<string, string> RawKo = StringsKo.Create();
    private static readonly Dictionary<string, string> RawEn = StringsEn.Create();

    private static readonly FrozenDictionary<string, string> FrozenZhHans = RawZhHans.ToFrozenDictionary(StringComparer.Ordinal);
    private static readonly FrozenDictionary<string, string> FrozenJa = RawJa.ToFrozenDictionary(StringComparer.Ordinal);
    private static readonly FrozenDictionary<string, string> FrozenKo = RawKo.ToFrozenDictionary(StringComparer.Ordinal);
    private static readonly FrozenDictionary<string, string> FrozenEn = RawEn.ToFrozenDictionary(StringComparer.Ordinal);

    // AwAUI LocalizationManager 内部持有线程亲和的 State<T>（design/38），按线程创建实例避免跨窗口或并行无头测试越线程读取。
    private static readonly ThreadLocal<LocalizationManager> ThreadManager = new(CreateManager);
    // AsyncLocal 作用域覆盖仅作用于当前渲染/异步上下文，避免并发无头测试或局部预览互相污染进程全局语言。
    private static readonly AsyncLocal<string?> ScopedCultureOverride = new();
    private static string _activeCultureTag = ResolveSupportedCulture(LearnFastDomainConstants.UiLocales.System);

    /// <summary>
    /// 产品在简体中文界面里的显示名。其他语言的界面显示英文名 LearnFast，它也是标识符（AppId、目录、环境变量、命名空间）用的名字。
    /// </summary>
    /// <remarks>
    /// 简体中文目录的 <c>app.title</c> 与 <c>onboarding.title</c> 引用本常量，中文名只在这里定义一次。
    /// 窗口标题在界面树之外设置（<c>Program.cs</c>），读的是 <c>app.title</c>，所以随启动时选定的界面语言变化：
    /// 中文界面是「学得快」，其他语言是 LearnFast。
    /// </remarks>
    public const string ProductDisplayName = "学得快";

    public static IReadOnlyList<UiLanguageOption> SupportedLanguages { get; } =
    [
        new(LearnFastDomainConstants.UiLocales.ZhHans, "简体中文"),
        new(LearnFastDomainConstants.UiLocales.Ja, "日本語"),
        new(LearnFastDomainConstants.UiLocales.Ko, "한국어"),
        new(LearnFastDomainConstants.UiLocales.En, "English")
    ];

    public static string CurrentCulture => ScopedCultureOverride.Value ?? Volatile.Read(ref _activeCultureTag);

    /// <summary>在当前异步/渲染作用域内临时覆盖语言，释放后自动还原，不污染全局状态。</summary>
    public static IDisposable PushScopedCulture(string? requestedTag)
    {
        var previous = ScopedCultureOverride.Value;
        ScopedCultureOverride.Value = string.IsNullOrWhiteSpace(requestedTag)
            || string.Equals(requestedTag, LearnFastDomainConstants.UiLocales.System, StringComparison.OrdinalIgnoreCase)
            ? null
            : ResolveSupportedCulture(requestedTag);
        return new ScopedCultureRestorer(previous);
    }

    private sealed class ScopedCultureRestorer(string? previous) : IDisposable
    {
        public void Dispose() => ScopedCultureOverride.Value = previous;
    }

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
        var target = CurrentCulture;
        if (!string.Equals(manager.Culture.Name, target, StringComparison.OrdinalIgnoreCase))
        {
            manager.SetCulture(target);
        }

        return manager.T(key);
    }

    public static string Format(string key, object? arg0) =>
        string.Format(CultureInfo.InvariantCulture, Get(key), arg0);

    public static string Format(string key, object? arg0, object? arg1) =>
        string.Format(CultureInfo.InvariantCulture, Get(key), arg0, arg1);

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, Get(key), args);

    /// <summary>按指定语言读取文案（供多语言无头渲染与并发测试使用，零字典分配且不修改全局语言状态）。</summary>
    public static string GetForCulture(string key, string cultureTag)
    {
        var resolved = ResolveSupportedCulture(cultureTag);
        var dict = GetFrozenCatalog(resolved);
        if (dict.TryGetValue(key, out var value))
        {
            return value;
        }

        return FrozenZhHans.TryGetValue(key, out var fallback) ? fallback : key;
    }

    /// <summary>返回指定语言不可变冻结字典快照（供自动化键完备性校验，零拷贝）。</summary>
    public static IReadOnlyDictionary<string, string> GetCatalogSnapshot(string cultureTag) =>
        GetFrozenCatalog(ResolveSupportedCulture(cultureTag));

    private static LocalizationManager CreateManager()
    {
        var source = new DictionaryLocalizationSource()
            .Add(LearnFastDomainConstants.UiLocales.ZhHans, RawZhHans)
            .Add(LearnFastDomainConstants.UiLocales.Ja, RawJa)
            .Add(LearnFastDomainConstants.UiLocales.Ko, RawKo)
            .Add(LearnFastDomainConstants.UiLocales.En, RawEn);

        var initial = Volatile.Read(ref _activeCultureTag);
        var manager = new LocalizationManager(CultureInfo.GetCultureInfo(initial))
        {
            FallbackCulture = CultureInfo.GetCultureInfo(LearnFastDomainConstants.UiLocales.ZhHans)
        };
        manager.AddSource(source);
        return manager;
    }

    private static FrozenDictionary<string, string> GetFrozenCatalog(string resolvedTag) => resolvedTag switch
    {
        LearnFastDomainConstants.UiLocales.ZhHans => FrozenZhHans,
        LearnFastDomainConstants.UiLocales.Ja => FrozenJa,
        LearnFastDomainConstants.UiLocales.Ko => FrozenKo,
        _ => FrozenEn
    };
}
