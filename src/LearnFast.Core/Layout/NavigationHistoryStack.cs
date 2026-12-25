namespace LearnFast.Core.Layout;

/// <summary>
/// 跨平台导航返回栈（服务于 Android 系统返回键 / 边缘侧滑返回及平板/手机顶栏返回按钮）。
/// </summary>
/// <remarks>
/// 连续导航至同一页面时自动去重，深度超过上限（默认 32）时丢弃最早记录，避免长时间学习后内存无界增长。
/// </remarks>
public sealed class NavigationHistoryStack
{
    public const int DefaultMaxDepth = 32;

    private readonly int _maxDepth;
    private readonly List<string> _entries = [];

    public NavigationHistoryStack(string initialTabId, int maxDepth = DefaultMaxDepth)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(initialTabId);
        if (maxDepth < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDepth));
        }

        _maxDepth = maxDepth;
        _entries.Add(initialTabId);
    }

    public string Current => _entries[^1];
    public int Depth => _entries.Count;
    public bool CanGoBack => _entries.Count > 1;

    /// <summary>压入新页面；若与当前页相同则忽略。</summary>
    public bool Push(string tabId)
    {
        if (string.IsNullOrWhiteSpace(tabId) || string.Equals(Current, tabId, StringComparison.Ordinal))
        {
            return false;
        }

        _entries.Add(tabId);
        if (_entries.Count > _maxDepth)
        {
            _entries.RemoveAt(0);
        }

        return true;
    }

    /// <summary>尝试弹出当前页并返回上一页；已在根页时返回 <see langword="false"/>。</summary>
    public bool TryPop(out string previousTabId)
    {
        if (_entries.Count <= 1)
        {
            previousTabId = Current;
            return false;
        }

        _entries.RemoveAt(_entries.Count - 1);
        previousTabId = Current;
        return true;
    }

    /// <summary>清空历史并重置至指定根页面。</summary>
    public void ResetTo(string rootTabId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootTabId);
        _entries.Clear();
        _entries.Add(rootTabId);
    }
}
