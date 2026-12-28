using System.Globalization;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Core.Validation;
using Blocks = LearnFast.Contracts.LearnFastDomainConstants.BlockTypes;

namespace LearnFast.Infrastructure.Cook;

public sealed partial class ScriptedCookFakeChatClient
{
    /// <summary>离线演示采用可手算的周期角题材，走与在线生成课程相同的规划、写作、盲审和装配协议。</summary>
    private static CookOutlinePayload Plan(CourseScaleProfile scale, string citationId, bool withPaper)
    {
        var titles = new[] { "参考角基础", "单位圆应用", "同终边角", "弧度与角度", "正弦函数",
            "余弦函数", "象限与符号", "诱导公式", "周期性", "图像变换" };
        return new()
        {
            CourseTitle = "三角函数导学",
            Summary = "从单位圆出发，练习化简角度、判断象限与计算参考角。",
            Topics = Enumerable.Range(1, scale.Topics.Min).Select(i => new CookOutlineTopicPayload
            {
                Id = $"t{i:D2}", Title = titles[i - 1], Weight = 3 + (i - 1) % 3, EstimatedMinutes = scale.MinutesPerTopic,
                PrereqTopicIds = i == 1 ? [] : [$"t{i - 1:D2}"], SourceRefs = [citationId]
            }).ToList(),
            ExamTemplate = withPaper ? new()
            {
                Id = "practice", Title = "参考角计算模拟卷", DurationMinutes = 30, SourceRefs = [citationId],
                Sections = [new("计算题", [], 5, 10, LearnFastDomainConstants.ExerciseTypes.Numeric)]
            } : null,
            Glossary = [new("参考角", "终边与 x 轴所夹的锐角。")],
            FormulaSheet = [new("f01", "第二象限参考角", @"\theta_r = 180^\circ - \theta", null, [citationId])]
        };
    }

    private static CookDraftLessonPayload WriteLessons(string topic, CourseScaleProfile scale, string citation)
    {
        ContentBlockPayload Text(string text) => new() { Type = Blocks.Text, Markdown = text, Refs = [citation] };
        ContentBlockPayload Formula(string latex) => new() { Type = Blocks.Formula, Latex = latex, Refs = [citation] };
        ContentBlockPayload Plot(string function) => new()
        {
            Type = Blocks.FunctionPlot, Title = $"y = {function}", Expression = function,
            XMin = -Math.Tau, XMax = Math.Tau, Refs = [citation]
        };

        var angle = Angle(topic, 0);
        var reduced = angle % 360;
        ContentBlockPayload[] blocks =
        [
            new() { Type = Blocks.Heading, Text = "从单位圆读出角度" },
            new() { Type = Blocks.Diagram, Title = "单位圆", Kind = LearnFastDomainConstants.AssetSourceKinds.Builtin,
                Variant = "unit_circle", Refs = [citation] },
            Text("从 x 轴正向出发，逆时针旋转表示正角。每转过一整圈，终边就回到原来的位置。"),
            new() { Type = Blocks.Ask, Kind = LearnFastDomainConstants.ExerciseTypes.SingleChoice,
                Prompt = $"角 {angle}° 的终边在哪个象限？", Options = ["第一象限", "第二象限", "第三象限", "第四象限"],
                Answer = ParseClonedJson("1"), Refs = [citation] },
            Text($"去掉整数圈后得到 {reduced}°。终边位于第二象限，与 x 轴负向的夹角就是参考角。"),
            Formula($@"\theta_r = 180^\circ - {reduced}^\circ = {180 - reduced}^\circ"),
            Text("单位圆上对应点的纵坐标是正弦值。沿圆周移动一圈，正弦值也重复一次。"),
            Plot("sin(x)"),
            Text("把点关于 y 轴反射，纵坐标不变，横坐标变号。"),
            Formula(@"\sin(\pi - x)=\sin(x)"),
            Text("横坐标表示余弦值。第二象限的横坐标为负，参考角的余弦为正。"),
            Plot("cos(x)"),
            Formula(@"\cos(\pi - x)=-\cos(x)"),
            Text("先将角度化到一周内，判断象限，再用参考角计算大小，最后恢复符号。")
        ];
        var perLesson = (scale.Blocks.Min + scale.Lessons.Min - 1) / scale.Lessons.Min;
        return new()
        {
            TopicId = topic,
            Lessons = blocks.Take(scale.Blocks.Min).Chunk(perLesson).Select((group, index) => new LessonPayload
            {
                Id = $"{topic}-l{index + 1:D2}", Title = index == 0 ? $"从 {angle}° 认识参考角" : "从坐标到函数图像",
                Steps = group.Chunk(2).Select(step => (IReadOnlyList<ContentBlockPayload>)step).ToList()
            }).ToList()
        };
    }

    private static CookDraftExercisesPayload WriteExercises(string topic, CourseScaleProfile scale, string citation) => new()
    {
        TopicId = topic,
        Exercises = Enumerable.Range(0, scale.Exercises.Min).Select(i =>
        {
            var angle = Angle(topic, i);
            var reduced = angle % 360;
            var answer = 180 - reduced;
            return new ExercisePayload
            {
                Id = $"{topic}-e{i + 1}", TopicId = topic, Type = LearnFastDomainConstants.ExerciseTypes.Numeric,
                Difficulty = 2, Prompt = $"θ = {angle}° 的参考角是多少度？",
                Answer = ParseClonedJson(answer.ToString(CultureInfo.InvariantCulture)), Hints = ["先去掉整圈，再判断象限。"],
                Solution = $"化到一周内是 {reduced}°，第二象限的参考角为 180° − {reduced}° = {answer}°。", Refs = [citation]
            };
        }).ToList()
    };

    private static CookDraftCardsPayload WriteCards(string topic, CourseScaleProfile scale, string citation) => new()
    {
        TopicId = topic,
        Cards = Enumerable.Range(0, scale.Cards.Min).Select(i =>
        {
            var angle = Angle(topic, i);
            return new CardPayload
            {
                Id = $"{topic}-k{i + 1}", TopicId = topic, Front = $"{angle}° 的参考角是多少？",
                Cloze = i % 2 == 0 ? null : [new("化到一周内为 "), new($"{angle % 360}°", true),
                    new("，参考角为 "), new($"{180 - angle % 360}°", true), new("。")],
                BackMedia = new(Latex: $@"180^\circ-{angle % 360}^\circ={180 - angle % 360}^\circ"),
                Back = $"180° − {angle % 360}° = {180 - angle % 360}°。", Refs = [citation]
            };
        }).ToList()
    };

    private static int Angle(string topic, int index)
    {
        // 同一主题重跑时保持题面和题号稳定，用户添加的主题也可以参与。
        if (int.TryParse(topic.AsSpan(1), CultureInfo.InvariantCulture, out var number) && number is >= 1 and <= 20)
            return 360 * (number - 1) + 150 - index;
        var offset = topic.Aggregate(0, (hash, ch) => (hash * 31 + ch) % 53);
        return 121 + offset - index;
    }

    private static CookDraftAnswerPayload Solve(string exerciseId, string prompt)
    {
        // 审题只从实际题面读角度，按到最近半周的距离求解，不查询出题侧答案键。
        const string prefix = "θ = ";
        var start = prompt.IndexOf(prefix, StringComparison.Ordinal);
        if (start < 0) throw new InvalidDataException("缺少角度。");
        var value = prompt.AsSpan(start + prefix.Length);
        var degrees = int.Parse(value[..value.IndexOf('°')], CultureInfo.InvariantCulture);
        var distance = degrees % 180;
        return new()
        {
            ExerciseId = exerciseId, Answer = Math.Min(distance, 180 - distance).ToString(CultureInfo.InvariantCulture),
            ReasoningSummary = "取与最近的 180° 整数倍之间的夹角。"
        };
    }
}
