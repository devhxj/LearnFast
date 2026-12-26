using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;

namespace LearnFast.Core.Exercises;

/// <summary>
/// 参数化练习模板确定性生成器（二期 M2.3）：同一种子稳定复现同一道题，零模型调用。
/// </summary>
public static partial class ExerciseTemplateEngine
{
    public static ExercisePayload Instantiate(ExerciseTemplatePayload template, int? seedOverride = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        var seed = seedOverride ?? template.DefaultSeed;
        var rng = new Random(seed);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var numericValues = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        if (template.Parameters is not null)
        {
            foreach (var (name, spec) in template.Parameters.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (spec.Choices is { Count: > 0 })
                {
                    var picked = spec.Choices[rng.Next(spec.Choices.Count)];
                    values[name] = picked;
                    if (double.TryParse(picked, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                    {
                        numericValues[name] = num;
                    }
                }
                else
                {
                    var min = spec.Min ?? 1;
                    var max = Math.Clamp(spec.Max ?? 10, min, int.MaxValue - 1);
                    var n = rng.Next(min, max + 1);
                    values[name] = n.ToString(CultureInfo.InvariantCulture);
                    numericValues[name] = n;
                }
            }
        }

        var prompt = PlaceholderRegex().Replace(template.Pattern, m =>
            values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

        var type = string.IsNullOrWhiteSpace(template.ExerciseType)
            ? LearnFastDomainConstants.ExerciseTypes.Numeric
            : template.ExerciseType;

        JsonElement answerEl;
        if (!string.IsNullOrWhiteSpace(template.AnswerExpression))
        {
            var substituted = SubstituteVariables(template.AnswerExpression, values);
            if (MathExpressionEngine.TryParse(substituted, out var node, out _)
                && node is not null
                && MathExpressionEngine.TryEvaluate(node, numericValues, out var evalVal))
            {
                using var doc = JsonDocument.Parse(evalVal.ToString("G15", CultureInfo.InvariantCulture));
                answerEl = doc.RootElement.Clone();
            }
            else
            {
                using var doc = JsonDocument.Parse($"\"{JsonEncodedText.Encode(substituted).Value}\"");
                answerEl = doc.RootElement.Clone();
            }
        }
        else
        {
            using var doc = JsonDocument.Parse("0");
            answerEl = doc.RootElement.Clone();
        }

        return new ExercisePayload
        {
            Id = $"{template.Id}_s{seed}",
            Type = type,
            TopicId = template.TopicId,
            Difficulty = 3,
            Prompt = prompt,
            Answer = answerEl,
            Tolerance = template.Tolerance ?? 0.01,
            Unit = template.Unit,
            Hints = ["代入题目给定的具体数值后分步计算。"],
            Solution = $"由模板 {template.Id}（种子 {seed}）确定性生成。",
            Review = new ExerciseReviewPayload { Status = "verified", Fingerprint = $"seed:{template.Id}:{seed}" }
        };
    }

    private static string SubstituteVariables(string expr, IReadOnlyDictionary<string, string> values)
    {
        // 先替换 {{name}} 显式占位符，再做单遍标识符替换（负数值自动括入括号防止 -3^2 按 -(3^2) 求值错误，避免级联二次替换与 $ 反向引用注入）。
        static string WrapValue(string val) =>
            val.StartsWith('-') ? $"({val})" : val;

        var result = PlaceholderRegex().Replace(expr, m =>
            values.TryGetValue(m.Groups[1].Value, out var v) ? WrapValue(v) : m.Value);

        return IdentifierWordRegex().Replace(result, m =>
            values.TryGetValue(m.Value, out var v) ? WrapValue(v) : m.Value);
    }

    [GeneratedRegex(@"\{\{([a-zA-Z0-9_]+)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"\b[a-zA-Z_][a-zA-Z0-9_]*\b", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierWordRegex();
}
