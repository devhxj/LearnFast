using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Watercolor;

namespace LearnFast.App.State;

/// <summary>一个动画块的播放游标。拖动暂停并保留精确帧，翻页展示该幕最终几何关系，恢复播放从当前幕开始。</summary>
/// <remarks>所有操作由 UI 线程调用。宿主只发送整数帧增量，播放器只通知对应的绘图组件，帧更新不写课程书签。</remarks>
public sealed class FilmPlayback
{
    private readonly FilmSceneSpec[] _scenes;
    private readonly string _language;
    private int[] _counts;
    private int? _narrationEnd;

    internal FilmPlayback(ContentBlockPayload block, string language)
    {
        Block = block;
        _language = language;
        _scenes = (block.Scenes ?? []).Select(s => new FilmSceneSpec(s.Title, s.Focus, s.Caption,
            s.Action ?? LearnFastDomainConstants.FilmActions.Still, RotationDegrees: s.RotationDegrees)).ToArray();
        _counts = WatercolorFilmClock.ComputeSceneFrameCounts(_scenes, language);
        Playing = _scenes.Length > 0;
    }

    public event Action? Changed;
    public ContentBlockPayload Block { get; }
    public int Count => _counts.Length;
    public int TotalFrames => _counts.Sum();
    public int Frame { get; private set; }
    public bool Playing { get; private set; }
    public bool Pages { get; private set; }
    public int Index => Evaluate(false).SceneIndex;
    public FilmFrameState Evaluate(bool reducedMotion) => Count == 0
        ? new(0, 0, 0, 1, 1, 1, 0, 1, 0, 0, 0)
        : WatercolorFilmClock.Evaluate(_scenes, Frame, _language, reducedMotion || Pages);

    public void TogglePlayback()
    {
        if (Count == 0) return;
        _narrationEnd = null;
        if (Pages) Frame = _counts.Take(Index).Sum();
        else if (!Playing && Frame == TotalFrames - 1) Frame = 0;
        Playing = !Playing;
        Pages = false;
        Changed?.Invoke();
    }

    public void Seek(int frame)
    {
        _narrationEnd = null;
        Playing = false;
        Pages = false;
        Frame = Math.Clamp(frame, 0, Math.Max(0, TotalFrames - 1));
        Changed?.Invoke();
    }

    public void ShowScene(int index)
    {
        if ((uint)index >= Count) return;
        _narrationEnd = null;
        Playing = false;
        Pages = true;
        Frame = _counts.Take(index).Sum();
        Changed?.Invoke();
    }

    public void Advance(int frames)
    {
        if (!Playing || Count == 0 || frames <= 0) return;
        var remaining = (_narrationEnd ?? TotalFrames - 1) - Frame;
        Frame += Math.Min(remaining, frames);
        if (remaining <= frames) Playing = false;
        Changed?.Invoke();
    }

    /// <summary>音频取得后才开始该幕。等待下一段合成时停留在终帧，迟到的语音不会对应到下一幕。</summary>
    public void Narrate(int index, double? durationSeconds, bool reducedMotion)
    {
        if ((uint)index >= Count) return;
        if (durationSeconds.HasValue) SetNarrationDuration(index, durationSeconds.Value);
        Frame = _counts.Take(index).Sum();
        _narrationEnd = Frame + _counts[index] - 1;
        Pages = reducedMotion;
        Playing = !Pages;
        Changed?.Invoke();
    }

    public void EndNarration(bool completed)
    {
        if (_narrationEnd is not { } end) return;
        if (completed) Frame = end;
        _narrationEnd = null;
        Playing = false;
        Changed?.Invoke();
    }

    /// <summary>旁白在后台合成，回到 UI 线程后才校准对应幕长。重算之前幕时保持当前幕的位置。</summary>
    public void SetNarrationDuration(int index, double seconds)
    {
        if ((uint)index >= Count || !double.IsFinite(seconds) || seconds <= 0) return;
        var scene = Index;
        var local = Frame - _counts.Take(scene).Sum();
        _scenes[index] = _scenes[index] with { AudioDurationSeconds = seconds };
        _counts = WatercolorFilmClock.ComputeSceneFrameCounts(_scenes, _language);
        Frame = _counts.Take(scene).Sum() + Math.Min(local, _counts[scene] - 1);
        Changed?.Invoke();
    }
}
