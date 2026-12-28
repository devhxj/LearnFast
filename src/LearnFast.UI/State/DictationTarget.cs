using LearnFast.Core.Speech;

namespace LearnFast.App.State;

/// <summary>一次口述绑定到开始时的输入框、正文和编辑版本。只允许在 UI 线程上提交一次并撤销一次纠偏。</summary>
/// <remarks>版本同时覆盖导航与目标自身的编辑。手工把文字改回原样或切回同一页也不接收旧录音。</remarks>
public sealed class DictationTarget
{
    private readonly Func<string> _read;
    private readonly Action<string> _write;
    private readonly Func<bool> _isActive;
    private readonly Func<(long Navigation, long Editor)> _version;
    private (long Navigation, long Editor) _expected;
    private readonly string _before;
    private HotwordCorrectionResult? _result;

    internal DictationTarget(Func<string> read, Action<string> write, Func<bool> isActive,
        Func<(long Navigation, long Editor)> version, DictationPurpose purpose)
    {
        _read = read;
        _write = write;
        _isActive = isActive;
        _version = version;
        _expected = version();
        _before = read();
        Purpose = purpose;
    }

    public DictationPurpose Purpose { get; }
    public HotwordCorrectionResult? CurrentResult => IsCurrent ? _result : null;

    public bool IsCurrent => _expected == _version() && _isActive()
        && _read() == (_result is null ? _before : _before + _result.CorrectedText);
    public bool CanUndo => _result?.WasModified == true && IsCurrent;

    public bool TryAppend(HotwordCorrectionResult result)
    {
        if (_result is not null || string.IsNullOrWhiteSpace(result.CorrectedText) || !IsCurrent) return false;
        _write(_before + result.CorrectedText);
        _result = result;
        _expected = _version();
        return IsCurrent;
    }

    public bool TryUndoCorrection()
    {
        if (!CanUndo) return false;
        _write(_before + _result!.OriginalText);
        _result = new(_result.OriginalText, _result.OriginalText, []);
        _expected = _version();
        return true;
    }

    /// <summary>模型只能改写先前附加的片段。用户输入、换题、撤销后即使文字相同也丢弃迟到的响应。</summary>
    public bool TryCorrect(HotwordCorrectionResult previous, HotwordCorrectionResult suggestion)
    {
        if (Purpose != DictationPurpose.CourseMessage || !ReferenceEquals(previous, CurrentResult)
            || suggestion.OriginalText != previous.CorrectedText || !suggestion.WasModified) return false;
        _write(_before + suggestion.CorrectedText);
        _result = new(previous.OriginalText, suggestion.CorrectedText,
            [.. previous.AppliedReplacements, .. suggestion.AppliedReplacements]);
        _expected = _version();
        return IsCurrent;
    }
}
