using System.Globalization;
using LearnFast.Contracts.Course;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Core.Exercises;

/// <summary>图上标注的公开题面。为 UI 和独立审题者分配相同的中性编号，原始部件名只用于还原判分键。</summary>
public sealed class ExerciseDiagram
{
    private readonly Dictionary<string, string> _keys;

    private ExerciseDiagram(IReadOnlyList<DiagramPartPayload> parts, DiagramSpec spec, Dictionary<string, string> keys) =>
        (PublicParts, Spec, _keys) = (parts, spec, keys);

    public IReadOnlyList<DiagramPartPayload> PublicParts { get; }
    public DiagramSpec Spec { get; }
    public IReadOnlyDictionary<string, string> KeysByMarker => _keys;

    /// <summary>部件名称可能就是答案。只保留几何、样式与本题编号，非目标原语也要移除标签。</summary>
    public static ExerciseDiagram? Create(ExercisePayload exercise)
    {
        if (exercise.Type != Types.DiagramLabeling || exercise.LabelTargets is not { Count: > 0 and <= DiagramBudgets.MaxPrimitives } targets
            || exercise.Primitives is not { } parts || LessonContent.ResolveDiagram(parts, null) is not { } original) return null;
        var markers = new Dictionary<string, string>(StringComparer.Ordinal);
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            var marker = "P" + (markers.Count + 1).ToString(CultureInfo.InvariantCulture);
            if (target is null || string.IsNullOrWhiteSpace(target.PartId) || !markers.TryAdd(target.PartId, marker)) return null;
            keys.Add(marker, target.PartId);
        }
        var present = original.Primitives.Where(p => p.PartId is not null && DiagramSelection.Center(p) is not null)
            .Select(p => p.PartId!).ToHashSet(StringComparer.Ordinal);
        if (!present.IsSupersetOf(markers.Keys)) return null;

        var masked = parts.Select(p => p with
        {
            PartId = p.PartId is { } id ? markers.GetValueOrDefault(id) : null, Label = null
        }).ToArray();
        if (LessonContent.ResolveDiagram(masked, null) is not { } spec) return null;
        try
        {
            // 校验实际带编号的 SVG 字节预算，避免允许一张通过结构校验却无法显示的题图入库。
            DiagramSerializer.RenderToSvg(spec, WatercolorPalette.WarmPaper, showMarkers: true);
        }
        catch (InvalidOperationException) { return null; }
        return new(masked, spec, keys);
    }

    /// <summary>把盲审给出的公开编号还原为原始键。未知编号不参与替换，也不能被当作原始键误判正确。</summary>
    public string RestoreResponse(string response)
    {
        var pairs = GradingEngine.ReadPairs(response);
        if (pairs.Count == 0 || pairs.Keys.Any(marker => !_keys.ContainsKey(marker))) return string.Empty;
        return GradingEngine.WritePairs(pairs.ToDictionary(p => _keys[p.Key], p => p.Value));
    }
}
