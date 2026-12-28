using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;

namespace LearnFast.Core.Grading;

/// <summary>
/// 全部 11 种受支持题型的本地五态判分器（纯逻辑，永不抛异常，得分恒在 <c>[0, 1]</c>）。
/// </summary>
public sealed partial class GradingEngine : IGradingEngine
{
    private static readonly FrozenSet<string> LeadingArticles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "el", "la", "los", "las", "un", "una", "le", "les", "der", "die", "das"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public GradingResult Grade(ExercisePayload exercise, string? studentResponse, bool usedHint = false)
    {
        try
        {
            if (exercise is null)
            {
                return new GradingResult(LearnFastDomainConstants.GradingOutcomes.FormatError, 0.0, "null_exercise", "题目数据无效。");
            }

            return exercise.Type switch
            {
                LearnFastDomainConstants.ExerciseTypes.SingleChoice => GradeSingleChoice(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.MultiChoice => GradeMultiChoice(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.TrueFalse => GradeTrueFalse(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.ShortAnswer => GradeShortAnswer(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.Numeric => GradeNumeric(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.Expression => GradeExpression(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.Ordering => GradeOrdering(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.Matching => GradeMatching(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.DiagramLabeling => GradeDiagramLabeling(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.CurvePrediction => GradeCurvePrediction(exercise, studentResponse),
                LearnFastDomainConstants.ExerciseTypes.OpenEnded => GradeOpenEndedLocal(exercise, studentResponse),
                _ => new GradingResult(LearnFastDomainConstants.GradingOutcomes.FormatError, 0.0, "unsupported_type", $"暂不支持本地判分的题型：{exercise.Type}")
            };
        }
        catch (Exception ex)
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.FormatError, 0.0, "internal_format_error", $"无法解析作答：{ex.Message}");
        }
    }

    /// <summary>自评、单评分和复评共用分数语义。没有有效评分时禁止产生尝试记录。</summary>
    public static GradingResult FromRubric(LearnFast.Contracts.Learning.OpenEndedGradePayload grade)
    {
        if (grade.GraderScores.Count == 0 || !double.IsFinite(grade.NormalizedScore) || grade.NormalizedScore is < 0 or > 1)
            throw new InvalidDataException("invalid_rubric_score");
        var outcome = grade.NormalizedScore switch
        {
            1 => LearnFastDomainConstants.GradingOutcomes.Correct,
            0 => LearnFastDomainConstants.GradingOutcomes.Incorrect,
            _ => LearnFastDomainConstants.GradingOutcomes.Partial
        };
        GradingMessage message = grade switch
        {
            { SelfGraded: true, MaxPoints: > 0 and var max } => new("self_points", grade.NormalizedScore * max, max),
            { SelfGraded: true } => new("self_score", grade.NormalizedScore),
            { JudgeFeedback: { Length: > 0 } judge } => new("rubric_judged", grade.NormalizedScore, grade.Feedback, judge),
            _ => new("rubric_score", grade.NormalizedScore, grade.Feedback)
        };
        return new(outcome, grade.NormalizedScore, Feedback: grade.Feedback) { Message = message };
    }

    public GradingResult SelfCheckAnswerKey(ExercisePayload exercise)
    {
        try
        {
            if (exercise is null)
            {
                return FormatError("null_exercise", "题目数据无效。");
            }

            if (exercise.Type == LearnFastDomainConstants.ExerciseTypes.OpenEnded)
            {
                if (exercise.RubricCriteria is not { Count: > 0 } || exercise.RubricCriteria.Any(c => string.IsNullOrWhiteSpace(c.Id) || !double.IsFinite(c.MaxPoints) || c.MaxPoints <= 0)
                    || exercise.RubricCriteria.DistinctBy(c => c.Id).Count() != exercise.RubricCriteria.Count
                    || !double.IsFinite(exercise.RubricCriteria.Sum(c => c.MaxPoints)))
                {
                    return FormatError("invalid_rubric", "开放题必须配置至少一项正分值的评分细则。");
                }

                return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "开放题评分细则有效。");
            }

            // 短答题按 05 契约可只填 AcceptedAnswers，无需强制 Answer 字段非空。
            if (exercise.Type == LearnFastDomainConstants.ExerciseTypes.ShortAnswer
                && exercise.AcceptedAnswers is { Count: > 0 })
            {
                var firstAccepted = exercise.AcceptedAnswers.FirstOrDefault(a => !string.IsNullOrWhiteSpace(a));
                if (!string.IsNullOrWhiteSpace(firstAccepted))
                {
                    return Grade(exercise, firstAccepted);
                }
            }

            if (exercise.Answer is not { } ans)
            {
                return new GradingResult(LearnFastDomainConstants.GradingOutcomes.FormatError, 0.0, "missing_answer", "缺少标准答案。");
            }

            if (exercise.Type is LearnFastDomainConstants.ExerciseTypes.SingleChoice or LearnFastDomainConstants.ExerciseTypes.MultiChoice)
            {
                if (exercise.Options is not { Count: >= 2 } options || options.Any(string.IsNullOrWhiteSpace)
                    || options.Distinct(StringComparer.Ordinal).Count() != options.Count || !FitsAnswerShape(exercise, ans))
                    return FormatError("invalid_answer_key", "选择题须有至少两个不同的选项和不重复的答案索引。");
            }
            if (exercise.Type == LearnFastDomainConstants.ExerciseTypes.Numeric
                && (!TryExtractJsonDouble(ans, out var number) || !double.IsFinite(number) ||
                    exercise.Tolerance is { } tol && (!double.IsFinite(tol) || tol < 0) ||
                    exercise.IsApproximateData && exercise.Tolerance is not > 0))
                return FormatError("invalid_answer_key", "数值和容差必须有限，近似数据须指定正容差。");
            if (exercise.Type is LearnFastDomainConstants.ExerciseTypes.Ordering or LearnFastDomainConstants.ExerciseTypes.Matching
                or LearnFastDomainConstants.ExerciseTypes.DiagramLabeling or LearnFastDomainConstants.ExerciseTypes.CurvePrediction
                && !HasValidFields(exercise, ans))
                return FormatError("invalid_answer_key", "选项、标注部件或曲线采样范围与答案不匹配。");

            string? rawKey;
            switch (exercise.Type)
            {
                case LearnFastDomainConstants.ExerciseTypes.SingleChoice when ans.ValueKind == JsonValueKind.Number && ans.TryGetInt32(out var singleIdx):
                    rawKey = singleIdx.ToString(CultureInfo.InvariantCulture);
                    break;
                case LearnFastDomainConstants.ExerciseTypes.MultiChoice when ans.ValueKind == JsonValueKind.Array:
                {
                    var items = new List<string>();
                    foreach (var elem in ans.EnumerateArray())
                    {
                        if (elem.ValueKind != JsonValueKind.Number || !elem.TryGetInt32(out var idx))
                        {
                            return FormatError("invalid_answer_key", "多选答案数组必须全为整数索引。");
                        }

                        items.Add(idx.ToString(CultureInfo.InvariantCulture));
                    }

                    rawKey = string.Join(',', items);
                    break;
                }
                case LearnFastDomainConstants.ExerciseTypes.TrueFalse when ans.ValueKind is JsonValueKind.True or JsonValueKind.False:
                    rawKey = ans.GetBoolean() ? "true" : "false";
                    break;
                case LearnFastDomainConstants.ExerciseTypes.ShortAnswer:
                    rawKey = ans.ValueKind == JsonValueKind.String ? ans.GetString() : null;
                    break;
                case LearnFastDomainConstants.ExerciseTypes.Numeric:
                    rawKey = $"{ans.GetRawText().Trim('"')}{(string.IsNullOrWhiteSpace(exercise.Unit) ? "" : " " + exercise.Unit)}";
                    break;
                case LearnFastDomainConstants.ExerciseTypes.Expression when ans.ValueKind == JsonValueKind.String:
                    rawKey = ans.GetString();
                    break;
                case LearnFastDomainConstants.ExerciseTypes.Ordering when ans.ValueKind == JsonValueKind.Array:
                {
                    var items = new List<string>();
                    foreach (var elem in ans.EnumerateArray())
                    {
                        if (elem.ValueKind != JsonValueKind.Number || !elem.TryGetInt32(out var idx))
                        {
                            return FormatError("invalid_answer_key", "排序答案数组必须全为整数索引。");
                        }

                        items.Add(idx.ToString(CultureInfo.InvariantCulture));
                    }

                    rawKey = string.Join(',', items);
                    break;
                }
                case LearnFastDomainConstants.ExerciseTypes.Matching when ans.ValueKind == JsonValueKind.Object:
                case LearnFastDomainConstants.ExerciseTypes.DiagramLabeling when ans.ValueKind == JsonValueKind.Object:
                    // 直接使用原始 JSON 对象文本，避免值内含逗号或冒号时被拼接分隔符拆坏。
                    rawKey = ans.GetRawText();
                    break;
                case LearnFastDomainConstants.ExerciseTypes.CurvePrediction when ans.ValueKind == JsonValueKind.Array:
                {
                    var items = new List<string>();
                    foreach (var elem in ans.EnumerateArray())
                    {
                        if (elem.ValueKind != JsonValueKind.Number || !elem.TryGetDouble(out var d) || !double.IsFinite(d))
                        {
                            return FormatError("invalid_answer_key", "曲线预测答案数组必须全为有限数值。");
                        }

                        items.Add(d.ToString("R", CultureInfo.InvariantCulture));
                    }

                    rawKey = string.Join(',', items);
                    break;
                }
                default:
                    rawKey = ans.ToString();
                    break;
            }

            return Grade(exercise, rawKey);
        }
        catch (Exception ex)
        {
            return FormatError("invalid_answer_key", $"标准答案自检异常：{ex.Message}");
        }
    }

    private static GradingResult GradeSingleChoice(ExercisePayload ex, string? input)
    {
        if (ex.Answer is not { ValueKind: JsonValueKind.Number } ans || !ans.TryGetInt32(out var expected))
        {
            return FormatError("invalid_answer_key", "单选答案键无效。");
        }

        if (!TryParseChoiceIndex(input, ex.Options?.Count ?? 0, out var picked))
        {
            return FormatError("invalid_choice_index", "请输入有效的选项编号或字母。");
        }

        if (picked == expected)
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "回答正确。");
        }

        var key = picked.ToString(CultureInfo.InvariantCulture);
        var diagnosis = ex.Diagnosis is not null && ex.Diagnosis.TryGetValue(key, out var d) ? d : null;
        return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "wrong_choice", diagnosis ?? "选项不正确，请查看解析。")
        { Message = string.IsNullOrWhiteSpace(diagnosis) ? new("wrong_choice") : null };
    }

    private static GradingResult GradeMultiChoice(ExercisePayload ex, string? input)
    {
        if (ex.Answer is not { ValueKind: JsonValueKind.Array } ans)
        {
            return FormatError("invalid_answer_key", "多选答案键无效。");
        }

        var expected = ans.EnumerateArray().Select(e => e.GetInt32()).ToHashSet();
        if (expected.Count == 0)
        {
            return FormatError("empty_answer_key", "多选答案集合不能为空。");
        }

        if (string.IsNullOrWhiteSpace(input))
        {
            return FormatError("empty_input", "请至少选择一个选项。");
        }

        var picked = new HashSet<int>();
        var parts = SplitChoices(input);
        foreach (var part in parts)
        {
            if (!TryParseChoiceIndex(part, ex.Options?.Count ?? 0, out var idx))
            {
                return FormatError("invalid_choice_index", $"无法识别选项：{part}");
            }

            picked.Add(idx);
        }

        if (picked.SetEquals(expected))
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "全部选对。");
        }

        var missing = expected.Except(picked).Count();
        var wrong = picked.Except(expected).Count();
        var firstWrongDiag = picked.Except(expected)
            .Select(i => ex.Diagnosis is not null && ex.Diagnosis.TryGetValue(i.ToString(CultureInfo.InvariantCulture), out var d) ? d : null)
            .FirstOrDefault(d => !string.IsNullOrWhiteSpace(d));

        var feedback = firstWrongDiag ?? $"漏选 {missing} 项，错选 {wrong} 项。";
        return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "wrong_choice_set", feedback)
        { Message = firstWrongDiag is null ? new("wrong_choice_set", missing, wrong) : null };
    }

    private static GradingResult GradeTrueFalse(ExercisePayload ex, string? input)
    {
        if (ex.Answer is not { ValueKind: JsonValueKind.True or JsonValueKind.False } ans)
        {
            return FormatError("invalid_answer_key", "判断答案键无效。");
        }

        var expected = ans.GetBoolean();
        var norm = NormalizeBasic(input);
        bool? picked = norm switch
        {
            "true" or "t" or "1" or "对" or "正确" or "是" or "yes" or "y" => true,
            "false" or "f" or "0" or "错" or "错误" or "否" or "no" or "n" => false,
            _ => null
        };

        if (picked is null)
        {
            return FormatError("invalid_boolean", "请输入对/错或 true/false。");
        }

        return picked == expected
            ? new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "回答正确。")
            : new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "wrong_boolean", "判断有误。");
    }

    private static GradingResult GradeShortAnswer(ExercisePayload ex, string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return FormatError("empty_input", "作答为空，请输入答案。");
        }

        var candidates = new List<string>();
        if (ex.AcceptedAnswers is not null)
        {
            candidates.AddRange(ex.AcceptedAnswers);
        }

        if (ex.Answer is { ValueKind: JsonValueKind.String } ansStr && !string.IsNullOrWhiteSpace(ansStr.GetString()))
        {
            candidates.Add(ansStr.GetString()!);
        }

        if (candidates.Count == 0)
        {
            return FormatError("missing_answer_key", "短答题缺少标准答案。");
        }

        if (ex.StrictLanguageRules)
        {
            var actualStrict = NormalizeLanguageStrict(input);
            foreach (var cand in candidates)
            {
                if (string.Equals(actualStrict, NormalizeLanguageStrict(cand), StringComparison.Ordinal))
                {
                    return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "回答正确。");
                }
            }

            // 语言课严格计重音、冠词与拼写：「差一点」判 0 分且仅提示检查项而不泄答案。
            var actualLoose = NormalizeLooseForNearMiss(input);
            foreach (var cand in candidates)
            {
                var candStrict = NormalizeLanguageStrict(cand);
                var candLoose = NormalizeLooseForNearMiss(cand);
                if (string.Equals(actualLoose, candLoose, StringComparison.Ordinal))
                {
                    var accentOnly = string.Equals(StripDiacritics(actualStrict), StripDiacritics(candStrict), StringComparison.Ordinal);
                    return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "near_miss",
                        accentOnly ? "差一点，请检查重音或变音符号。" : "差一点，请检查冠词或用词。")
                    { Message = new(accentOnly ? "check_accents" : "check_articles") };
                }

                if (LevenshteinDistance(actualStrict, candStrict) == 1)
                {
                    return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "near_miss", "差一点，请检查拼写。")
                    { Message = new("check_spelling") };
                }
            }

            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "wrong_text", "答案不匹配。");
        }

        var normActual = NormalizeShortAnswerGeneral(input);
        foreach (var cand in candidates)
        {
            if (string.Equals(normActual, NormalizeShortAnswerGeneral(cand), StringComparison.Ordinal))
            {
                return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "回答正确。");
            }
        }

        return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "wrong_text", "答案不匹配。");
    }

    private static GradingResult GradeNumeric(ExercisePayload ex, string? input)
    {
        if (ex.Answer is not { } ans || !TryExtractJsonDouble(ans, out var expectedValue))
        {
            return FormatError("invalid_answer_key", "数值题标准答案无效。");
        }

        if (!TryParseNumericWithUnit(input, out var actualValue, out var actualUnit))
        {
            return FormatError("invalid_number", "无法识别输入的数值格式（支持小数、分数、百分数与科学计数）。");
        }

        var targetValue = expectedValue;
        var expectedUnit = ex.Unit?.Trim();

        if (!string.IsNullOrEmpty(expectedUnit))
        {
            if (string.IsNullOrEmpty(actualUnit))
            {
                return new GradingResult(LearnFastDomainConstants.GradingOutcomes.WrongForm, 0.0, "missing_unit", $"数值已读取，请补上单位（例如 {expectedUnit}）。")
                { Message = new("unit_required", expectedUnit) };
            }

            if (!TryConvertUnit(ex, actualUnit, ref actualValue))
            {
                return new GradingResult(LearnFastDomainConstants.GradingOutcomes.WrongForm, 0.0, "wrong_unit", $"单位与要求不符（期望 {expectedUnit}）。")
                { Message = new("unit_expected", expectedUnit) };
            }
        }

        var tol = ex.Tolerance ?? 1e-6;
        if (MathExpressionEngine.NumbersClose(targetValue, actualValue, tol, absoluteTolerance: ex.Tolerance))
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "回答正确。");
        }

        return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "out_of_tolerance", "数值超出允许容差。");
    }

    private static GradingResult GradeExpression(ExercisePayload ex, string? input)
    {
        if (ex.Answer is not { ValueKind: JsonValueKind.String } ans || string.IsNullOrWhiteSpace(ans.GetString()))
        {
            return FormatError("invalid_answer_key", "表达式题标准答案无效。");
        }

        Dictionary<string, (double Min, double Max, bool IntegerOnly)>? domainMap = null;
        if (ex.Domain is not null)
        {
            domainMap = ex.Domain.ToDictionary(
                p => p.Key.ToLowerInvariant(),
                p => (p.Value.Min, p.Value.Max, p.Value.IntegerOnly),
                StringComparer.Ordinal);
        }

        var cmp = MathExpressionEngine.AreEquivalent(ans.GetString(), input, ex.Variables, domainMap);
        if (cmp == ExpressionCompareStatus.FormatError)
        {
            return FormatError("invalid_expression", "无法解析输入的数学表达式，请检查括号与符号。");
        }

        if (cmp == ExpressionCompareStatus.InsufficientDomainPoints)
        {
            return FormatError("domain_error", "表达式在给定定义域内无法得到足够的有效采样点。");
        }

        if (cmp == ExpressionCompareStatus.NotEquivalent)
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "not_equivalent", "表达式与标准答案不等价。");
        }

        // 值已等价：若题面指定了形式约束（如 factored_no_expand），不符时返回 WrongForm。
        if (string.Equals(ex.RequiredForm, "factored", StringComparison.OrdinalIgnoreCase)
            && input is not null && !input.Contains('('))
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.WrongForm, 0.0, "form_not_factored", "表达式等价，但尚未按要求写成因式分解形式。");
        }

        return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "表达式等价，回答正确。");
    }

    private static GradingResult GradeOrdering(ExercisePayload ex, string? input)
    {
        if (ex.Answer is not { ValueKind: JsonValueKind.Array } ans)
        {
            return FormatError("invalid_answer_key", "排序题标准答案无效。");
        }

        var expected = ans.EnumerateArray().Select(e => e.GetInt32()).ToList();
        if (expected.Count == 0)
        {
            return FormatError("empty_answer_key", "排序题标准答案不能为空。");
        }

        if (string.IsNullOrWhiteSpace(input))
        {
            return FormatError("empty_input", "请按顺序输入编号（如 0,2,1 或 A,C,B）。");
        }

        var parts = SplitOrdering(input);
        var actual = new List<int>(parts.Length);
        foreach (var part in parts)
        {
            if (!TryParseChoiceIndex(part, expected.Count, out var idx))
            {
                return FormatError("invalid_order_item", $"无法识别排序项：{part}");
            }

            actual.Add(idx);
        }

        if (actual.Count != expected.Count || actual.Distinct().Count() != actual.Count)
        {
            return FormatError("invalid_order_length", $"排序结果须包含全部 {expected.Count} 个不重复编号。", expected.Count);
        }

        var exact = 0;
        for (var i = 0; i < expected.Count; i++)
        {
            if (actual[i] == expected[i]) exact++;
        }

        if (exact == expected.Count)
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "顺序完全正确。");
        }

        var ratio = (double)exact / expected.Count;
        return exact > 0
            ? new GradingResult(LearnFastDomainConstants.GradingOutcomes.Partial, ratio, "partial_order", $"有 {exact} / {expected.Count} 个位置正确。")
                { Message = new("partial_order", exact, expected.Count) }
            : new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "wrong_order", "顺序有误，请检查先后关系。");
    }

    private static GradingResult GradeMatching(ExercisePayload ex, string? input)
    {
        if (ex.Answer is not { ValueKind: JsonValueKind.Object } ans)
        {
            return FormatError("invalid_answer_key", "匹配题标准答案无效。");
        }

        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in ans.EnumerateObject())
        {
            expected[prop.Name.Trim()] = (prop.Value.GetString() ?? prop.Value.GetRawText().Trim('"')).Trim();
        }

        if (expected.Count == 0)
        {
            return FormatError("empty_answer_key", "匹配题标准答案不能为空。");
        }

        if (!TryParseKeyValuePairs(input, out var actual) || actual.Count == 0)
        {
            return FormatError("invalid_pairs", "请按 键:值 格式提交配对（例如 0:B,1:A）。");
        }

        var matched = 0;
        foreach (var (k, v) in expected)
        {
            if (actual.TryGetValue(k, out var picked) && string.Equals(NormalizeShortAnswerGeneral(picked), NormalizeShortAnswerGeneral(v), StringComparison.Ordinal))
            {
                matched++;
            }
        }

        if (matched == expected.Count && actual.Count == expected.Count)
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "全部匹配正确。");
        }

        var ratio = (double)matched / expected.Count;
        return matched > 0
            ? new GradingResult(LearnFastDomainConstants.GradingOutcomes.Partial, ratio, "partial_match", $"已正确匹配 {matched} / {expected.Count} 组。")
                { Message = new("partial_match", matched, expected.Count) }
            : new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "wrong_match", "配对关系不正确。");
    }

    private static GradingResult GradeDiagramLabeling(ExercisePayload ex, string? input)
    {
        if (ex.Answer is not { ValueKind: JsonValueKind.Object } ans)
        {
            return FormatError("invalid_answer_key", "图上标注题标准答案无效。");
        }

        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prop in ans.EnumerateObject())
        {
            expected[prop.Name.Trim()] = (prop.Value.GetString() ?? string.Empty).Trim();
        }

        if (expected.Count == 0)
        {
            return FormatError("empty_answer_key", "图上标注答案不能为空。");
        }

        if (!TryParseKeyValuePairs(input, out var actual) || actual.Count == 0)
        {
            return FormatError("invalid_labels", "请按 部件ID:标注文字 格式提交（例如 sun:太阳,panel:太阳能板）。");
        }

        var matched = 0;
        foreach (var (partId, label) in expected)
        {
            if (actual.TryGetValue(partId, out var picked)
                && string.Equals(NormalizeShortAnswerGeneral(picked), NormalizeShortAnswerGeneral(label), StringComparison.Ordinal))
            {
                matched++;
            }
        }

        if (matched == expected.Count && actual.Count == expected.Count)
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "全部图示标注正确。");
        }

        var ratio = (double)matched / Math.Max(expected.Count, actual.Count);
        return matched > 0
            ? new GradingResult(LearnFastDomainConstants.GradingOutcomes.Partial, ratio, "partial_labels", $"已正确标注 {matched} / {expected.Count} 个部件。")
                { Message = new("partial_labels", matched, expected.Count) }
            : new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "wrong_labels", "图示标注不匹配。");
    }

    private static GradingResult GradeCurvePrediction(ExercisePayload ex, string? input)
    {
        if (ex.Answer is not { ValueKind: JsonValueKind.Array } ans)
        {
            return FormatError("invalid_answer_key", "画预测曲线题标准答案无效。");
        }

        var expected = ans.EnumerateArray().Select(e => e.GetDouble()).ToList();
        if (expected.Count == 0)
        {
            return FormatError("empty_answer_key", "曲线采样点答案不能为空。");
        }

        if (string.IsNullOrWhiteSpace(input))
        {
            return FormatError("empty_input", "请提交预测曲线采样值（如 0,0.5,1,0）。");
        }

        var rawParts = SplitSamples(input);
        if (rawParts.Length != expected.Count)
        {
            return FormatError("sample_count_mismatch", $"需要 {expected.Count} 个采样点数值，实际输入 {rawParts.Length} 个。", expected.Count, rawParts.Length);
        }

        var tol = ex.Tolerance ?? 0.1;
        var closeCount = 0;
        for (var i = 0; i < expected.Count; i++)
        {
            if (!TrySample(rawParts[i], out var val))
            {
                return FormatError("invalid_sample_number", $"第 {i + 1} 个采样值不是有效数字：{rawParts[i]}", i + 1);
            }

            if (MathExpressionEngine.NumbersClose(expected[i], val, tol))
            {
                closeCount++;
            }
        }

        if (closeCount == expected.Count)
        {
            return new GradingResult(LearnFastDomainConstants.GradingOutcomes.Correct, 1.0, null, "预测曲线与目标吻合。");
        }

        var ratio = (double)closeCount / expected.Count;
        return closeCount > 0
            ? new GradingResult(LearnFastDomainConstants.GradingOutcomes.Partial, ratio, "partial_curve", $"有 {closeCount} / {expected.Count} 个采样点落在容差内。")
                { Message = new("partial_curve", closeCount, expected.Count) }
            : new GradingResult(LearnFastDomainConstants.GradingOutcomes.Incorrect, 0.0, "wrong_curve", "预测曲线偏差较大，请结合函数特征检查。");
    }

    private static GradingResult GradeOpenEndedLocal(ExercisePayload ex, string? input) =>
        string.IsNullOrWhiteSpace(input)
            ? FormatError("empty_input", "作答为空，请输入解答或选择对照参考答案自评。")
            : FormatError("requires_rubric_grader", "开放题需经评分细则模型评分或由学习者对照参考答案自评。");

    private static bool TryParseKeyValuePairs(string? input, out Dictionary<string, string> map, bool unique = false)
    {
        map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var trimmed = input.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (unique && (prop.Value.ValueKind != JsonValueKind.String || map.ContainsKey(prop.Name.Trim()))) return false;
                    map[prop.Name.Trim()] = (prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : prop.Value.GetRawText()) ?? string.Empty;
                }

                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        foreach (var pair in trimmed.Split([',', '，', ';', '；', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var sep = pair.IndexOfAny([':', '：', '=']);
            if (sep <= 0 || sep >= pair.Length - 1)
            {
                return false;
            }

            if (unique && map.ContainsKey(pair[..sep].Trim())) return false;
            map[pair[..sep].Trim()] = pair[(sep + 1)..].Trim();
        }

        return true;
    }

    /// <summary>将盲审展示顺序的答复还原为题库序号。保留无法识别的输入，交由正常判分流程报告格式错误。</summary>
    public static string RestoreChoiceOrder(string response, IReadOnlyList<int> displayToOriginal)
    {
        if (displayToOriginal.Count == 0) return response;
        var parts = SplitChoices(response);
        for (var i = 0; i < parts.Length; i++)
        {
            if (!TryParseChoiceIndex(parts[i], displayToOriginal.Count, out var index)) return response;
            parts[i] = displayToOriginal[index].ToString(CultureInfo.InvariantCulture);
        }
        return string.Join(",", parts);
    }

    private static string[] SplitChoices(string input) =>
        input.Split([',', '，', ' ', ';', '；'], StringSplitOptions.RemoveEmptyEntries);

    private static bool TryParseChoiceIndex(string? input, int optionCount, out int index)
    {
        index = -1;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var s = input.Trim();
        if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
        {
            index = num;
            return index >= 0 && (optionCount <= 0 || index < optionCount);
        }

        if (s.Length == 1 && char.IsAsciiLetter(s[0]))
        {
            index = char.ToUpperInvariant(s[0]) - 'A';
            return index >= 0 && (optionCount <= 0 || index < optionCount);
        }

        return false;
    }

    private static bool TryLookupUnitFactor(IReadOnlyDictionary<string, double>? table, string unit, out double factor)
    {
        factor = 0;
        if (table is null)
        {
            return false;
        }

        if (table.TryGetValue(unit, out factor))
        {
            return true;
        }

        foreach (var (k, v) in table)
        {
            if (string.Equals(k, unit, StringComparison.OrdinalIgnoreCase))
            {
                factor = v;
                return true;
            }
        }

        return false;
    }

    public static bool TryParseNumericWithUnit(string? input, out double value, out string? unit)
    {
        value = double.NaN;
        unit = null;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var s = input.Trim().Replace("−", "-", StringComparison.Ordinal).Replace("，", "", StringComparison.Ordinal);

        // 带分数：如 "1 1/2 kg"
        var mixed = MixedFractionRegex().Match(s);
        if (mixed.Success)
        {
            var whole = double.Parse(mixed.Groups[1].Value, CultureInfo.InvariantCulture);
            var num = double.Parse(mixed.Groups[2].Value, CultureInfo.InvariantCulture);
            var den = double.Parse(mixed.Groups[3].Value, CultureInfo.InvariantCulture);
            if (den == 0) return false;
            var sign = whole < 0 || mixed.Groups[1].Value.StartsWith('-') ? -1.0 : 1.0;
            value = whole + sign * (num / den);
            unit = NullIfEmpty(mixed.Groups[4].Value);
            return double.IsFinite(value);
        }

        // 分数：如 "3/4 m"
        var frac = SimpleFractionRegex().Match(s);
        if (frac.Success)
        {
            var num = double.Parse(frac.Groups[1].Value, CultureInfo.InvariantCulture);
            var den = double.Parse(frac.Groups[2].Value, CultureInfo.InvariantCulture);
            if (den == 0) return false;
            value = num / den;
            unit = NullIfEmpty(frac.Groups[3].Value);
            return double.IsFinite(value);
        }

        // 小数、整数、科学计数法、百分数
        var numMatch = ScalarWithUnitRegex().Match(s);
        if (!numMatch.Success)
        {
            return false;
        }

        if (!double.TryParse(numMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }

        if (numMatch.Groups[2].Value == "%")
        {
            value /= 100.0;
        }

        unit = NullIfEmpty(numMatch.Groups[3].Value);
        return double.IsFinite(value);
    }

    private static bool TryExtractJsonDouble(JsonElement el, out double value)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            return el.TryGetDouble(out value);
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            return TryParseNumericWithUnit(el.GetString(), out value, out _);
        }

        value = double.NaN;
        return false;
    }

    private static string NormalizeBasic(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var norm = raw.Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant();
        return MultiSpaceRegex().Replace(norm, " ");
    }

    private static string NormalizeShortAnswerGeneral(string raw)
    {
        var s = StripDiacritics(NormalizeBasic(raw));
        s = PunctRegex().Replace(s, " ");
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where((w, i) => !(i == 0 && LeadingArticles.Contains(w)))
            .ToArray();
        return string.Join(' ', words);
    }

    private static string NormalizeLanguageStrict(string raw)
    {
        var s = NormalizeBasic(raw);
        s = PunctRegex().Replace(s, " ");
        return MultiSpaceRegex().Replace(s, " ").Trim();
    }

    private static string NormalizeLooseForNearMiss(string raw)
    {
        var s = StripDiacritics(NormalizeLanguageStrict(raw));
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where((w, i) => !(i == 0 && LeadingArticles.Contains(w)))
            .ToArray();
        return string.Join(' ', words);
    }

    private static string StripDiacritics(string s)
    {
        var formD = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static int LevenshteinDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }

            (prev, curr) = (curr, prev);
        }

        return prev[b.Length];
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static GradingResult FormatError(string code, string message, params object[] arguments) =>
        new(LearnFastDomainConstants.GradingOutcomes.FormatError, 0.0, code, message) { Message = new(code, arguments) };

    [GeneratedRegex(@"^\s*([+-]?\d+)\s+(\d+)\s*/\s*(\d+)\s*(.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex MixedFractionRegex();

    [GeneratedRegex(@"^\s*([+-]?\d+(?:\.\d+)?)\s*/\s*(\d+(?:\.\d+)?)\s*(.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleFractionRegex();

    [GeneratedRegex(@"^\s*([+-]?(?:\d+(?:\.\d+)?|\.\d+)(?:[eE][+-]?\d+)?)(%?)\s*(.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ScalarWithUnitRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();

    [GeneratedRegex(@"[.,;:!?。，；：！？""'“”‘’]+", RegexOptions.CultureInvariant)]
    private static partial Regex PunctRegex();
}
