using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;

namespace LearnFast.Core.Exercises;

/// <summary>以固定种子生成数值题。只做确定性取样，引用范围与可入课资格仍由 CourseValidator 判定。</summary>
public static partial class ExerciseTemplateEngine
{
    /// <summary>只有本机支持的题型和带出处的模板能进入本地练习。取值有效性仍逐题检查。</summary>
    public static bool CanOffer(ExerciseTemplatePayload template) =>
        template.Refs is { Count: > 0 } && IsNumeric(template);

    private static bool IsNumeric(ExerciseTemplatePayload template) =>
        template.ExerciseType is null or "" or LearnFastDomainConstants.ExerciseTypes.Numeric;

    /// <summary>供已知有效的模板调用。没有答案、不能求值或未支持的题型会明确失败。</summary>
    public static ExercisePayload Instantiate(ExerciseTemplatePayload template, int? seedOverride = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (TryInstantiate(template, seedOverride ?? template.DefaultSeed, out var result)) return result;
        throw new ArgumentException("模板参数或答案无法生成有效的数值题。", nameof(template));
    }

    /// <summary>未知模板可保留在课程中，但不会推断占位答案，更不会作为已审题内容进入题库。</summary>
    public static bool TryInstantiate(ExerciseTemplatePayload template, int seed, [NotNullWhen(true)] out ExercisePayload? result)
    {
        result = null;
        if (!IsNumeric(template)
            || string.IsNullOrWhiteSpace(template.Id) || template.Id.Length > 128 || string.IsNullOrWhiteSpace(template.TopicId)
            || string.IsNullOrWhiteSpace(template.Pattern) || template.Pattern.Length > CourseScaleLimits.Default.MaxBlockChars
            || string.IsNullOrWhiteSpace(template.AnswerExpression) || template.AnswerExpression.Length > MathExpressionEngine.MaxInputLength
            || template.Parameters is not { Count: > 0 and <= 32 } parameters || template.Difficulty is < 1 or > 5
            || template.Refs is null || template.Tolerance is { } tolerance && (!double.IsFinite(tolerance) || tolerance < 0)) return false;

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var numbers = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var random = new Random(seed);
        foreach (var (name, spec) in parameters.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!Identifier().IsMatch(name) || values.ContainsKey(name) || spec is null
                || name.Equals("pi", StringComparison.OrdinalIgnoreCase) || name.Equals("e", StringComparison.OrdinalIgnoreCase))
                return false;
            if (spec.Choices is { } choices)
            {
                if (choices.Count == 0) return false;
                var literal = choices[random.Next(choices.Count)];
                if (string.IsNullOrWhiteSpace(literal) || literal.Length > 128) return false;
                values[name] = literal;
                if (double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
                    numbers[name] = number;
            }
            else
            {
                var min = spec.Min ?? 1;
                var max = spec.Max ?? 10;
                if (max < min) return false;
                // 保留旧模板的随机序列。仅在端点无法用 int 表示时使用长整数取样。
                var value = max == int.MaxValue ? random.NextInt64(min, (long)max + 1) : random.Next(min, max + 1);
                values[name] = value.ToString(CultureInfo.InvariantCulture);
                numbers[name] = value;
            }
        }

        var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prompt = Placeholder().Replace(template.Pattern, match =>
        {
            var name = match.Groups[1].Value;
            shown.Add(name);
            return values.GetValueOrDefault(name, match.Value);
        });
        if (shown.Count == 0 || !shown.IsSubsetOf(values.Keys) || prompt.Length > CourseScaleLimits.Default.MaxBlockChars
            || prompt.Contains("{{", StringComparison.Ordinal) || prompt.Contains("}}", StringComparison.Ordinal)) return false;

        // 通用数学输入把 xy 解析为 x·y，模板里的多字母名称则是一个参数。只替换为宿主解析过的数值，
        // 不拼接选项原文。括号让负值的平方与按变量求值一致，单次扫描避免替换结果再次被解释。
        var variables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var expression = ParameterReference().Replace(template.AnswerExpression, match =>
        {
            var name = match.Groups[1].Success ? match.Groups[1].Value : match.Value;
            if (!numbers.TryGetValue(name, out var number)) return match.Value;
            variables.Add(name);
            return "(" + number.ToString("G17", CultureInfo.InvariantCulture) + ")";
        });
        if (variables.Count == 0 || !variables.IsSubsetOf(shown) ||
            !MathExpressionEngine.TryParse(expression, out var parsed, out _) || parsed is null
            || !MathExpressionEngine.TryEvaluate(parsed, new Dictionary<string, double>(), out var answer)) return false;
        var raw = answer.ToString("G17", CultureInfo.InvariantCulture);
        using var doc = JsonDocument.Parse(raw);
        var question = new ExercisePayload
        {
            Id = template.Id, TopicId = template.TopicId, Type = LearnFastDomainConstants.ExerciseTypes.Numeric,
            Difficulty = template.Difficulty, Prompt = prompt, Answer = doc.RootElement.Clone(),
            Tolerance = template.Tolerance ?? 0.01, Unit = template.Unit, Refs = template.Refs,
            Solution = $"{expression} = {raw} {template.Unit}".TrimEnd(), TemplateInstance = new(template.Id, seed)
        };
        // 不同种子可能恰好产生同一道题。以实际题面和答案去重，不能靠反复抽取相同值取得独立首答。
        var fingerprint = CourseValidator.ComputeExerciseFingerprint(question);
        result = question with { Id = $"{template.TopicId}:variant:{fingerprint}", Review = new() { Fingerprint = fingerprint } };
        return true;
    }

    [GeneratedRegex(@"\{\{([a-zA-Z_][a-zA-Z0-9_]*)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\A[a-zA-Z_][a-zA-Z0-9_]{0,31}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\{\{([a-zA-Z_][a-zA-Z0-9_]*)\}\}|\b[a-zA-Z_][a-zA-Z0-9_]*\b", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterReference();
}
