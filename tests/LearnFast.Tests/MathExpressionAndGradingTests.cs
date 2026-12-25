using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;
using Xunit;

namespace LearnFast.Tests;

public sealed class MathExpressionAndGradingTests
{
    private readonly GradingEngine _engine = new();

    [Theory]
    // 基础代数与交换/结合/分配（正例）
    [InlineData("x + 1", "1 + x", ExpressionCompareStatus.Equivalent)]
    [InlineData("2*x", "2x", ExpressionCompareStatus.Equivalent)]
    [InlineData("(x+1)*(x-1)", "x^2 - 1", ExpressionCompareStatus.Equivalent)]
    [InlineData("(x+1)^2", "x^2 + 2x + 1", ExpressionCompareStatus.Equivalent)]
    [InlineData("(x-2)^2", "x^2 - 4x + 4", ExpressionCompareStatus.Equivalent)]
    [InlineData("2(x+3)", "2x + 6", ExpressionCompareStatus.Equivalent)]
    [InlineData("x + x + x", "3x", ExpressionCompareStatus.Equivalent)]
    [InlineData("x*x*x", "x^3", ExpressionCompareStatus.Equivalent)]
    [InlineData("1/2 + 1/3", "5/6", ExpressionCompareStatus.Equivalent)]
    [InlineData("\\frac{1}{2} + \\frac{1}{4}", "0.75", ExpressionCompareStatus.Equivalent)]
    [InlineData("\\frac{x^2 - 1}{x - 1}", "x + 1", ExpressionCompareStatus.Equivalent)]
    [InlineData("\\sqrt{x^2}", "abs(x)", ExpressionCompareStatus.Equivalent)]
    [InlineData("\\sqrt[3]{8}", "2", ExpressionCompareStatus.Equivalent)]
    [InlineData("2^3^2", "2^9", ExpressionCompareStatus.Equivalent)]
    [InlineData("-x^2", "-(x^2)", ExpressionCompareStatus.Equivalent)]
    [InlineData("(-x)^2", "x^2", ExpressionCompareStatus.Equivalent)]
    [InlineData("a*b + a*c", "a*(b+c)", ExpressionCompareStatus.Equivalent)]
    [InlineData("sin(x)^2 + cos(x)^2", "1", ExpressionCompareStatus.Equivalent)]
    [InlineData("2*sin(x)*cos(x)", "sin(2x)", ExpressionCompareStatus.Equivalent)]
    [InlineData("cos(2x)", "1 - 2*sin(x)^2", ExpressionCompareStatus.Equivalent)]
    [InlineData("cos(2x)", "2*cos(x)^2 - 1", ExpressionCompareStatus.Equivalent)]
    [InlineData("sin(-x)", "-sin(x)", ExpressionCompareStatus.Equivalent)]
    [InlineData("cos(-x)", "cos(x)", ExpressionCompareStatus.Equivalent)]
    [InlineData("tan(x)", "sin(x)/cos(x)", ExpressionCompareStatus.Equivalent)]
    [InlineData("e^(ln(x^2 + 1))", "x^2 + 1", ExpressionCompareStatus.Equivalent)]
    [InlineData("ln(e^x)", "x", ExpressionCompareStatus.Equivalent)]
    [InlineData("exp(a)*exp(b)", "exp(a+b)", ExpressionCompareStatus.Equivalent)]
    [InlineData("ln(1)", "0", ExpressionCompareStatus.Equivalent)]
    [InlineData("\\sin(\\pi / 2)", "1", ExpressionCompareStatus.Equivalent)]
    [InlineData("\\cos(\\pi)", "-1", ExpressionCompareStatus.Equivalent)]
    [InlineData("2\\pi r", "2*pi*r", ExpressionCompareStatus.Equivalent)]
    [InlineData("\\theta + 0", "theta", ExpressionCompareStatus.Equivalent)]
    [InlineData("log(100)", "2", ExpressionCompareStatus.Equivalent)]
    [InlineData("0.5 * 4", "2", ExpressionCompareStatus.Equivalent)]
    [InlineData("(x/2) + (x/2)", "x", ExpressionCompareStatus.Equivalent)]
    [InlineData("((x+2)(x+3))", "x^2 + 5x + 6", ExpressionCompareStatus.Equivalent)]
    // 整数域函数（正例）
    [InlineData("5!", "120", ExpressionCompareStatus.Equivalent)]
    [InlineData("0!", "1", ExpressionCompareStatus.Equivalent)]
    [InlineData("gcd(12, 18)", "6", ExpressionCompareStatus.Equivalent)]
    [InlineData("comb(5, 2)", "10", ExpressionCompareStatus.Equivalent)]
    [InlineData("comb(0, 1)", "0", ExpressionCompareStatus.Equivalent)]
    [InlineData("comb(n, 1)", "n", ExpressionCompareStatus.Equivalent)]
    [InlineData("comb(n, 2)", "n*(n-1)/2", ExpressionCompareStatus.Equivalent)]
    [InlineData("comb(-1, 1)", "0", ExpressionCompareStatus.InsufficientDomainPoints)]
    // 经典反例（不等价，必须精准拒绝）
    [InlineData("\\sqrt{x^2}", "x", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("-x^2", "(-x)^2", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("(x+1)^2", "x^2 + 1", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("sin(x+y)", "sin(x) + sin(y)", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("2^3^2", "(2^3)^2", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("1/(x+1)", "1/x + 1", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("x + 1", "x + 2", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("x^2", "x^3", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("abs(x)", "-abs(x)", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("sin(x)", "cos(x)", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("ln(x)", "log(x)", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("2x + 3", "2x - 3", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("x/2", "2/x", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("gcd(8, 12)", "6", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("comb(6, 2)", "12", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("4!", "12", ExpressionCompareStatus.NotEquivalent)]
    [InlineData("sqrt(x)", "x^(1/3)", ExpressionCompareStatus.NotEquivalent)]
    // 格式错误与非法输入
    [InlineData("x+1", "(x+1", ExpressionCompareStatus.FormatError)]
    [InlineData("x+1", "   ", ExpressionCompareStatus.FormatError)]
    [InlineData("x+1", "sin()", ExpressionCompareStatus.FormatError)]
    [InlineData("x+1", "x @ y", ExpressionCompareStatus.FormatError)]
    public void MathExpressionEquivalenceCoversOverSixtyCases(string expected, string actual, ExpressionCompareStatus want)
    {
        Assert.Equal(want, MathExpressionEngine.AreEquivalent(expected, actual));
    }

    [Fact]
    public void MathExpressionGuardsAgainstDeepNestingAndOverlongInput()
    {
        var deep = string.Concat(Enumerable.Repeat("(", 45)) + "x" + string.Concat(Enumerable.Repeat(")", 45));
        Assert.False(MathExpressionEngine.TryParse(deep, out _, out var err1));
        Assert.Contains("深度", err1, StringComparison.Ordinal);

        var huge = string.Join("+", Enumerable.Repeat("1", 300));
        Assert.False(MathExpressionEngine.TryParse(huge, out _, out var err2));
        Assert.Contains("长度", err2, StringComparison.Ordinal);

        var curve = MathExpressionEngine.SampleCurve("1/x", "x", -2, 2, sampleCount: 9);
        Assert.DoesNotContain(curve, pt => !double.IsFinite(pt.Y));
    }

    [Fact]
    public void GradingEngineCoversAllSixTypesAndFiveOutcomes()
    {
        // 1. 单选 + 干扰项诊断 + 格式错误
        var single = new ExercisePayload
        {
            Id = "e1", Type = LearnFastDomainConstants.ExerciseTypes.SingleChoice, TopicId = "t1", Prompt = "150° 的参考角？",
            Options = ["30°", "60°", "150°", "210°"],
            Answer = JsonDocument.Parse("0").RootElement.Clone(),
            Diagnosis = new() { ["1"] = "混淆了参考角和余角。" }
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _engine.Grade(single, "A").Outcome);
        var diag = _engine.Grade(single, "1");
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Incorrect, diag.Outcome);
        Assert.Contains("余角", diag.Feedback, StringComparison.Ordinal);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, _engine.Grade(single, "Z").Outcome);

        // 2. 多选
        var multi = new ExercisePayload
        {
            Id = "e2", Type = LearnFastDomainConstants.ExerciseTypes.MultiChoice, TopicId = "t1", Prompt = "偶数？",
            Options = ["2", "3", "4", "5"],
            Answer = JsonDocument.Parse("[0,2]").RootElement.Clone()
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _engine.Grade(multi, "2, 0").Outcome);
        Assert.Contains("漏选 1", _engine.Grade(multi, "0").Feedback, StringComparison.Ordinal);

        // 3. 判断
        var tf = new ExercisePayload
        {
            Id = "e3", Type = LearnFastDomainConstants.ExerciseTypes.TrueFalse, TopicId = "t1", Prompt = "参考角总是锐角",
            Answer = JsonDocument.Parse("true").RootElement.Clone()
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _engine.Grade(tf, "对").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, _engine.Grade(tf, "大概吧").Outcome);

        // 4. 短答（一般归一化 vs 语言课严格「差一点」）
        var lang = new ExercisePayload
        {
            Id = "e4", Type = LearnFastDomainConstants.ExerciseTypes.ShortAnswer, TopicId = "t1", Prompt = "法语咖啡",
            AcceptedAnswers = ["le café"],
            StrictLanguageRules = true
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _engine.Grade(lang, "Le café").Outcome);
        var nearMiss = _engine.Grade(lang, "le cafe");
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Incorrect, nearMiss.Outcome);
        Assert.Equal(0.0, nearMiss.Score);
        Assert.Equal("near_miss", nearMiss.DiagnosticCode);
        Assert.DoesNotContain("café", nearMiss.Feedback, StringComparison.Ordinal);

        // 5. 数值（单位换算、分数、百分数、缺单位 WrongForm、0 附近容差）
        var num = new ExercisePayload
        {
            Id = "e5", Type = LearnFastDomainConstants.ExerciseTypes.Numeric, TopicId = "t1", Prompt = "质量",
            Answer = JsonDocument.Parse("1.5").RootElement.Clone(),
            Tolerance = 0.01,
            Unit = "kg",
            UnitTable = new() { ["kg"] = 1000.0, ["g"] = 1.0 }
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _engine.Grade(num, "1 1/2 kg").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _engine.Grade(num, "1500 g").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.WrongForm, _engine.Grade(num, "1.5").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, _engine.Grade(num, "abc").Outcome);

        var zeroNum = new ExercisePayload
        {
            Id = "e5z", Type = LearnFastDomainConstants.ExerciseTypes.Numeric, TopicId = "t1", Prompt = "sin(0)",
            Answer = JsonDocument.Parse("0").RootElement.Clone(),
            Tolerance = 0.01
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _engine.Grade(zeroNum, "0.0000000005").Outcome);

        // 6. 表达式（等价但形式不符返回 WrongForm）
        var expr = new ExercisePayload
        {
            Id = "e6", Type = LearnFastDomainConstants.ExerciseTypes.Expression, TopicId = "t1", Prompt = "因式分解 x^2-1",
            Answer = JsonDocument.Parse("\"(x+1)(x-1)\"").RootElement.Clone(),
            RequiredForm = "factored"
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _engine.Grade(expr, "(x-1)(x+1)").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.WrongForm, _engine.Grade(expr, "x^2 - 1").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Incorrect, _engine.Grade(expr, "x^2 + 1").Outcome);
    }
}
