using System.Globalization;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;

namespace LearnFast.Core.Exercises;

/// <summary>无模型练习生成器。只从有出处的原句中挖空，按 Unicode 文本元素切分，保留确定的原文答案。</summary>
public static class ExcerptExercise
{
    public static ExercisePayload? Create(string id, string topicId, string reference, string? quote, int variant = 0, int difficulty = 2)
    {
        if (string.IsNullOrWhiteSpace(quote)) return null;
        var positions = StringInfo.ParseCombiningCharacters(quote);
        if (positions.Length < 2) return null;
        var choices = positions.Where(pos => char.IsLetterOrDigit(quote, pos)).ToArray();
        if (choices.Length == 0) return null;
        var start = choices[(int)((choices.Length / 3L + Math.Abs((long)variant)) % choices.Length)];
        var index = Array.BinarySearch(positions, start);
        var size = 1;
        while (size < difficulty && index + size < positions.Length && size + 1 < positions.Length &&
            char.IsLetterOrDigit(quote, positions[index + size])) size++;
        var end = index + size < positions.Length ? positions[index + size] : quote.Length;
        var answer = quote[start..end];
        var hints = new[] { "先根据前后文判断缺少的概念或数值。", $"空格处对应原文的 {size} 个字符。" };
        return new()
        {
            Id = id, TopicId = topicId, Type = LearnFastDomainConstants.ExerciseTypes.ShortAnswer,
            Prompt = $"补全原文：{quote[..start]}____{quote[end..]}", Difficulty = Math.Clamp(difficulty, 1, 5),
            Answer = JsonSerializer.SerializeToElement(answer, ContractsJsonContext.Default.String),
            Hints = hints.Where(h => !h.Contains(answer, StringComparison.OrdinalIgnoreCase)).ToArray(),
            Solution = quote, Refs = [reference]
        };
    }
}
