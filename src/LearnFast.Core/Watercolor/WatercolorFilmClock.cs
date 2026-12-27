namespace LearnFast.Core.Watercolor;

/// <summary>单幕水彩动画规格。</summary>
public sealed record FilmSceneSpec(
    string Title,
    string FocusAssetId,
    string Caption,
    string Action,
    double? AudioDurationSeconds = null,
    double? RotationDegrees = null);

/// <summary>某个整数帧对应的确定性动画状态。</summary>
public sealed record FilmFrameState(
    int GlobalFrame,
    int SceneIndex,
    int SceneLocalFrame,
    int SceneTotalFrames,
    double RevealProgress,
    double WashAlpha,
    double OffsetY,
    double Scale,
    double RotationDeg,
    double GlowIntensity,
    int HandDrawnVariantIndex);

/// <summary>
/// 整帧可算的 8 FPS 水彩动画纯函数时钟：任意帧号均可独立计算，拖动进度条、回退与正播画面完全一致。
/// </summary>
public static class WatercolorFilmClock
{
    public const int Fps = 8;
    public const double MinSceneSeconds = 2.5;
    public const double MaxSceneSeconds = 14.0;
    public const int HandDrawnVariants = 3;

    /// <summary>
    /// 按语言与旁白长度计算单幕停留秒数（中英文默认公式待 V11 真实旁白校准后锁定）。
    /// </summary>
    public static double ComputeSceneDurationSeconds(string caption, string language = "zh-Hans", double? audioDurationSeconds = null)
    {
        if (audioDurationSeconds is > 0)
        {
            return Math.Clamp(audioDurationSeconds.Value, MinSceneSeconds, MaxSceneSeconds);
        }

        var len = caption?.Trim().Length ?? 0;
        var raw = language.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? 1.2 + len / 4.2
            : 1.0 + len / 14.0;

        return Math.Clamp(raw, MinSceneSeconds, MaxSceneSeconds);
    }

    public static bool HasUniqueSceneTitles(IReadOnlyList<FilmSceneSpec> scenes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scene in scenes)
        {
            if (string.IsNullOrWhiteSpace(scene.Title) || !seen.Add(scene.Title.Trim()))
            {
                return false;
            }
        }

        return scenes.Count is >= 2 and <= 6;
    }

    public static int[] ComputeSceneFrameCounts(IReadOnlyList<FilmSceneSpec> scenes, string language = "zh-Hans")
    {
        var counts = new int[scenes.Count];
        for (var i = 0; i < scenes.Count; i++)
        {
            var seconds = ComputeSceneDurationSeconds(scenes[i].Caption, language, scenes[i].AudioDurationSeconds);
            counts[i] = Math.Max(Fps, (int)Math.Ceiling(seconds * Fps));
        }

        return counts;
    }

    public static int GetTotalFrames(IReadOnlyList<FilmSceneSpec> scenes, string language = "zh-Hans") =>
        ComputeSceneFrameCounts(scenes, language).Sum();

    /// <summary>根据整数帧号纯函数求值当帧全部渲染参数。</summary>
    public static FilmFrameState Evaluate(
        IReadOnlyList<FilmSceneSpec> scenes,
        int globalFrame,
        string language = "zh-Hans",
        bool reducedMotion = false)
    {
        if (scenes.Count == 0)
        {
            throw new ArgumentException("水彩动画至少需要 1 幕。", nameof(scenes));
        }

        var counts = ComputeSceneFrameCounts(scenes, language);
        var total = counts.Sum();
        var clampedFrame = Math.Clamp(globalFrame, 0, Math.Max(0, total - 1));

        var cursor = clampedFrame;
        var sceneIndex = 0;
        while (sceneIndex < counts.Length - 1 && cursor >= counts[sceneIndex])
        {
            cursor -= counts[sceneIndex];
            sceneIndex++;
        }

        var sceneFrames = counts[sceneIndex];
        var variant = reducedMotion ? 0 : (clampedFrame / 2) % HandDrawnVariants;

        if (reducedMotion)
        {
            return new FilmFrameState(clampedFrame, sceneIndex, sceneFrames - 1, sceneFrames, 1.0, 1.0, 0, 1.0, 0, 0.25, 0);
        }

        // 前 7 帧描线入场，第 3 帧起 5 帧水彩晕开。
        var reveal = Math.Clamp(cursor / 7.0, 0.0, 1.0);
        var wash = Math.Clamp((cursor - 2) / 5.0, 0.0, 1.0);
        var phase = (double)cursor / Math.Max(1, sceneFrames - 1);

        var (offsetY, scale, rotation, glow) = scenes[sceneIndex].Action switch
        {
            LearnFast.Contracts.LearnFastDomainConstants.FilmActions.Rise => (10.0 * (1.0 - EaseOutCubic(reveal)), 1.0, 0.0, 0.0),
            LearnFast.Contracts.LearnFastDomainConstants.FilmActions.Fall => (-10.0 * (1.0 - EaseOutCubic(reveal)), 1.0, 0.0, 0.0),
            LearnFast.Contracts.LearnFastDomainConstants.FilmActions.Grow => (0.0, 0.65 + 0.35 * EaseOutCubic(reveal), 0.0, 0.0),
            LearnFast.Contracts.LearnFastDomainConstants.FilmActions.Spin => (0.0, 1.0, (scenes[sceneIndex].RotationDegrees ?? 360.0) * phase, 0.0),
            LearnFast.Contracts.LearnFastDomainConstants.FilmActions.Glow => (0.0, 1.0, 0.0, 0.35 + 0.65 * Math.Sin(phase * Math.PI)),
            LearnFast.Contracts.LearnFastDomainConstants.FilmActions.Flow => (Math.Sin(phase * Math.PI * 2.0) * 2.5, 1.0, 0.0, 0.1),
            _ => (0.0, 1.0, 0.0, 0.0)
        };

        return new FilmFrameState(clampedFrame, sceneIndex, cursor, sceneFrames, reveal, wash, offsetY, scale, rotation, glow, variant);
    }

    private static double EaseOutCubic(double t)
    {
        var inv = 1.0 - t;
        return 1.0 - inv * inv * inv;
    }
}
