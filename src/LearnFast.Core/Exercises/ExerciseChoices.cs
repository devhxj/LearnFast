using System.Globalization;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Core.Exercises;

/// <summary>选择、判断和排序共用的公开题面与草稿操作。索引从零开始，点击和键盘提交同一种表示。</summary>
public static class ExerciseChoices
{
    public static IReadOnlyList<string> Options(ExercisePayload exercise) => exercise.Type switch
    {
        Types.SingleChoice or Types.MultiChoice => exercise.Options ?? [],
        Types.TrueFalse => ["✓", "✗"],
        Types.Ordering => Enumerable.Range(0, GradingEngine.ItemCount(exercise))
            .Select(i => ExerciseAnswer.OptionLabel(exercise, i)).ToArray(),
        _ => []
    };

    /// <summary>排序题在快捷键路径只读项目数量，避免为测试按键范围生成全部选项文字。</summary>
    public static int Count(ExercisePayload exercise) =>
        exercise.Type == Types.Ordering ? GradingEngine.ItemCount(exercise) : Options(exercise).Count;

    public static string Token(ExercisePayload exercise, int index) => exercise.Type == Types.TrueFalse
        ? index == 0 ? "true" : "false"
        : index.ToString(CultureInfo.InvariantCulture);

    /// <summary>返回修改后的输入。多选按题面顺序写入；排序保留操作顺序，再选同一项会将其撤回。</summary>
    public static string? Select(ExercisePayload exercise, string draft, int index)
    {
        if (index < 0 || index >= Count(exercise)) return null;
        if (exercise.Type == Types.Ordering)
        {
            var sequence = GradingEngine.ReadOrder(exercise, draft).ToList();
            if (!sequence.Remove(index)) sequence.Add(index);
            return Order(sequence);
        }
        if (exercise.Type != Types.MultiChoice) return Token(exercise, index);
        var selected = GradingEngine.ReadChoices(exercise, draft);
        if (!selected.Add(index)) selected.Remove(index);
        return Order(selected.Order());
    }

    public static string Order(IEnumerable<int> indices) =>
        string.Join(",", indices.Select(i => i.ToString(CultureInfo.InvariantCulture)));
}
