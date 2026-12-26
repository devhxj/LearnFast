using System.Diagnostics;
using System.Net;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Phase3;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Calendar;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Chunking;
using LearnFast.Core.Cook;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Editing;
using LearnFast.Core.Exercises;
using LearnFast.Core.Export;
using LearnFast.Core.Grading;
using LearnFast.Core.Scheduling;
using LearnFast.Core.Security;
using LearnFast.Core.Speech;
using LearnFast.Core.Tutor;
using LearnFast.Core.Validation;
using Xunit;

namespace LearnFast.Tests;

/// <summary>
/// 全仓代码评审与优化专项单元测试（覆盖 Core 安全策略、数学与判分边界、调度、合并、切片与 Agent 护栏回归）。
/// </summary>
public sealed class CodeReviewHardeningTests
{
    private readonly GradingEngine _grading = new();

    [Fact]
    public void MathExpressionEngine_LongAdditiveChainIsLinearAndSupportsScientificNotation()
    {
        // C1：35 项左偏加法链曾触发 BinaryNode.CanonicalKey O(2^34) 挂死；现应毫秒级完成。
        var chain = string.Join("+", Enumerable.Repeat("1", 35));
        var sw = Stopwatch.StartNew();
        var status = MathExpressionEngine.AreEquivalent(chain, "35");
        sw.Stop();
        Assert.Equal(ExpressionCompareStatus.Equivalent, status);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"长链等价判定耗时异常：{sw.ElapsedMilliseconds}ms");

        // H8：科学计数法（1e-3 与 2.5E+4）不应被拆为自然常数 e 的乘法。
        Assert.Equal(ExpressionCompareStatus.Equivalent, MathExpressionEngine.AreEquivalent("1e-3", "0.001"));
        Assert.Equal(ExpressionCompareStatus.Equivalent, MathExpressionEngine.AreEquivalent("2.5E+4", "25000"));
        Assert.Equal(ExpressionCompareStatus.NotEquivalent, MathExpressionEngine.AreEquivalent("x - y", "0"));

        // 负整数域不应被硬截断到 [0, 12]。
        var negDom = new Dictionary<string, (double Min, double Max, bool IntegerOnly)>(StringComparer.Ordinal)
        {
            ["n"] = (-10, -2, true)
        };
        Assert.Equal(ExpressionCompareStatus.Equivalent, MathExpressionEngine.AreEquivalent("abs(n)", "-n", domains: negDom));
    }

    [Fact]
    public void GradingEngine_SelfCheckNeverThrowsAndFixesEdgeCases()
    {
        // C3：非法答案键永不抛异常，返回 FormatError。
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, _grading.SelfCheckAnswerKey(null!).Outcome);

        using var badMultiDoc = JsonDocument.Parse("[\"oops\"]");
        var badMulti = new ExercisePayload
        {
            Id = "bad_mc",
            Type = LearnFastDomainConstants.ExerciseTypes.MultiChoice,
            TopicId = "t01",
            Prompt = "坏多选",
            Options = ["A", "B"],
            Answer = badMultiDoc.RootElement.Clone()
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, _grading.SelfCheckAnswerKey(badMulti).Outcome);

        // H9.1：ShortAnswer 仅配置 AcceptedAnswers（Answer 为 null）应通过自检。
        var shortAns = new ExercisePayload
        {
            Id = "sa1",
            Type = LearnFastDomainConstants.ExerciseTypes.ShortAnswer,
            TopicId = "t01",
            Prompt = "短答",
            AcceptedAnswers = ["reference angle"]
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _grading.SelfCheckAnswerKey(shortAns).Outcome);

        // H9.2：负选项下标在空 Options 下也必须拒收。
        using var negIdxDoc = JsonDocument.Parse("-1");
        var badSingle = new ExercisePayload
        {
            Id = "sc_neg",
            Type = LearnFastDomainConstants.ExerciseTypes.SingleChoice,
            TopicId = "t01",
            Prompt = "负下标",
            Answer = negIdxDoc.RootElement.Clone()
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, _grading.SelfCheckAnswerKey(badSingle).Outcome);

        // H9.3：单位换算表大小写不敏感。
        using var numDoc = JsonDocument.Parse("1");
        var unitEx = new ExercisePayload
        {
            Id = "num_u",
            Type = LearnFastDomainConstants.ExerciseTypes.Numeric,
            TopicId = "t01",
            Prompt = "长度",
            Answer = numDoc.RootElement.Clone(),
            Unit = "m",
            UnitTable = new Dictionary<string, double> { ["m"] = 1.0, ["cm"] = 0.01 }
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _grading.Grade(unitEx, "100 CM").Outcome);

        // H9.4：Matching/DiagramLabeling 值含逗号或冒号时自检通过，且多余键不能拿满分。
        using var mapDoc = JsonDocument.Parse("""{"p1":"A:B,C","p2":"D"}""");
        var diagEx = new ExercisePayload
        {
            Id = "diag1",
            Type = LearnFastDomainConstants.ExerciseTypes.DiagramLabeling,
            TopicId = "t01",
            Prompt = "标注",
            Answer = mapDoc.RootElement.Clone()
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _grading.SelfCheckAnswerKey(diagEx).Outcome);
        var withExtra = _grading.Grade(diagEx, """{"p1":"A:B,C","p2":"D","p3":"EXTRA"}""");
        Assert.NotEqual(LearnFastDomainConstants.GradingOutcomes.Correct, withExtra.Outcome);

        // H9.5：标准答案为 0 且显式 Tolerance=0.01 时，0.005 应判 Correct。
        using var zeroDoc = JsonDocument.Parse("0");
        var zeroEx = new ExercisePayload
        {
            Id = "num_zero",
            Type = LearnFastDomainConstants.ExerciseTypes.Numeric,
            TopicId = "t01",
            Prompt = "零值",
            Answer = zeroDoc.RootElement.Clone(),
            Tolerance = 0.01
        };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, _grading.Grade(zeroEx, "0.005").Outcome);
    }

    [Fact]
    public void SvgProfileValidator_BlocksSplitStyleBypassAndAllowsQuotedLocalUrl()
    {
        // H1：注释/CDATA 拆分 <style>、CSS 转义、带前缀事件属性与 xml:base 均须拦截。
        var commentSplit = """<svg xmlns="http://www.w3.org/2000/svg"><style>ur<!-- x -->l(https://evil.test/x)</style></svg>""";
        Assert.False(SvgProfileValidator.Validate(commentSplit).IsValid);

        var cdataSplit = """<svg xmlns="http://www.w3.org/2000/svg"><style><![CDATA[@im]]><![CDATA[port "https://evil.test";]]></style></svg>""";
        Assert.False(SvgProfileValidator.Validate(cdataSplit).IsValid);

        var cssEscape = """<svg xmlns="http://www.w3.org/2000/svg"><style>\75rl(https://evil.test)</style></svg>""";
        Assert.False(SvgProfileValidator.Validate(cssEscape).IsValid);

        var prefixedEvent = """<svg xmlns="http://www.w3.org/2000/svg" xmlns:x="urn:x"><rect x:onload="alert(1)" width="10" height="10" /></svg>""";
        Assert.False(SvgProfileValidator.Validate(prefixedEvent).IsValid);

        // H1 正例：带单/双引号的页内引用 url('#grad1') 必须放行（原正则回溯曾误杀）。
        var validLocalRef = """<svg xmlns="http://www.w3.org/2000/svg"><defs><linearGradient id="grad1"><stop offset="0%" stop-color="#fff"/></linearGradient></defs><rect width="10" height="10" fill="url('#grad1')" /></svg>""";
        var ok = SvgProfileValidator.Validate(validLocalRef);
        Assert.True(ok.IsValid, string.Join("; ", ok.Issues.Select(i => i.Message)));
    }

    [Fact]
    public void PublicNetworkPolicyAndLmsClassifier_BlockExtendedSsrfAndEncodedRoutesWithoutFalsePositives()
    {
        // H2：FQDN 尾点、CGNAT（含阿里云元数据）、组播/广播、NAT64、6to4、Teredo 全部拦截。
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedHostOrIp("localhost."));
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedHostOrIp("foo.local."));
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedHostOrIp("metadata.google.internal"));
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedAddress(IPAddress.Parse("100.100.100.200")));
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedAddress(IPAddress.Parse("224.0.0.1")));
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedAddress(IPAddress.Parse("255.255.255.255")));
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedAddress(IPAddress.Parse("ff02::1")));
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedAddress(IPAddress.Parse("64:ff9b::127.0.0.1")));
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedAddress(IPAddress.Parse("2002:7f00:0001::1")));
        Assert.True(PublicNetworkAddressPolicy.IsDisallowedAddress(IPAddress.Parse("2001:0000::1")));
        Assert.False(PublicNetworkAddressPolicy.IsDisallowedAddress(IPAddress.Parse("8.8.8.8")));

        // 百分号编码绕过拦截
        var encodedSubmit = LmsActionSafetyClassifier.Classify("GET", "https://lms.example.edu/courses/1/%73ubmit", "https://lms.example.edu");
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockMutating, encodedSubmit.Verdict);

        var encodedCaptcha = LmsActionSafetyClassifier.Classify("GET", "https://lms.example.edu/%63aptcha/check", "https://lms.example.edu");
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockAntiBotOrAuth, encodedCaptcha.Verdict);

        // 合法只读 PDF 文件名（poster / cartesian）不再被误拦
        var posterPdf = LmsActionSafetyClassifier.Classify("GET", "https://lms.example.edu/files/poster.pdf", "https://lms.example.edu");
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.AllowRead, posterPdf.Verdict);

        var cartesianPdf = LmsActionSafetyClassifier.Classify("GET", "https://lms.example.edu/files/cartesian.pdf", "https://lms.example.edu");
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.AllowRead, cartesianPdf.Verdict);
    }

    [Fact]
    public void PathSandbox_RejectsDotReservedNamesAndIllegalChars()
    {
        var dir = Directory.CreateTempSubdirectory("lf-sandbox-");
        try
        {
            Assert.Throws<InvalidOperationException>(() => PathSandbox.ResolveSafePath(dir.FullName, "."));
            Assert.Throws<ArgumentException>(() => PathSandbox.ValidateSafeIdentifier(".", "id"));
            Assert.Throws<ArgumentException>(() => PathSandbox.ValidateSafeIdentifier("CON", "id"));
            Assert.Throws<ArgumentException>(() => PathSandbox.ValidateSafeIdentifier("nul.json", "id"));
            Assert.Throws<ArgumentException>(() => PathSandbox.ValidateSafeIdentifier("bad.", "id"));
            Assert.Throws<ArgumentException>(() => PathSandbox.ValidateSafeIdentifier("a*b", "id"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void SchedulingMasteryTemplatesHotwordsMergeMemoryChunkingAndExport_EdgeCasesAreHardened()
    {
        var now = new DateTimeOffset(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

        // H10：Fsrs6Scheduler 拒绝 NaN 保留率与非正 w[20]，且大稳定度封顶 MaxIntervalDays。
        Assert.Throws<ArgumentOutOfRangeException>(() => new Fsrs6Scheduler(desiredRetention: double.NaN));
        var badWeights = Fsrs6Scheduler.DefaultWeights.ToArray();
        badWeights[20] = 0.0;
        Assert.Throws<ArgumentOutOfRangeException>(() => new Fsrs6Scheduler(weights: badWeights));
        var fsrs = new Fsrs6Scheduler();
        Assert.Equal(Fsrs6Scheduler.MaxIntervalDays, fsrs.NextIntervalDays(1e12));

        // M6：BetaMasteryCalculator 遇到 NaN 分数绝不会落入 mastered。
        var mastery = new BetaMasteryCalculator();
        var updatedMastery = mastery.RecordAttempt(new TopicMasteryPayload(), double.NaN, 3, false, "practice", now);
        var summary = mastery.Summarize(updatedMastery, now);
        Assert.NotEqual("mastered", summary.Level);
        Assert.True(double.IsFinite(summary.Mean));

        // H11：已过期考试（daysLeft < 0）不应阻塞常规新课学习或误推考前收口。
        var scheduler = new DailyPlanScheduler(mastery);
        var expiredCourse = new CoursePlanInput(
            new CourseManifestPayload
            {
                Id = "c-exp",
                Title = "已考完课程",
                ExamDate = "2026-11-01",
                Topics = [new TopicSummaryPayload { Id = "t01", Title = "主题一", Status = LearnFastDomainConstants.TopicStatuses.Ready, Weight = 2, EstimatedMinutes = 20, File = "topics/t01.json" }]
            },
            new ProgressPayload
            {
                TopicMastery = new Dictionary<string, TopicMasteryPayload>
                {
                    ["t01"] = new() { Alpha = 2.0, Beta = 2.0, LastDecayUtc = now }
                }
            },
            new ReviewsSnapshotPayload());
        var plan = scheduler.BuildPlan([expiredCourse], now, "2026-12-25", budgetMinutes: 30);
        Assert.DoesNotContain(plan.Items, i => i.Reason == "final_cram");
        Assert.Contains(plan.Items, i => i.Kind == "lesson");

        // H13：负参数代入 a^2 必须算出 +9 而非 -9。
        var tpl = new ExerciseTemplatePayload
        {
            Id = "tpl_neg",
            TopicId = "t01",
            Pattern = "计算 {{a}}^2",
            AnswerExpression = "a^2",
            Parameters = new Dictionary<string, TemplateParameterSpecPayload>
            {
                ["a"] = new() { Min = -3, Max = -3 }
            }
        };
        var inst = ExerciseTemplateEngine.Instantiate(tpl, seedOverride: 1);
        Assert.Equal(9.0, inst.Answer!.Value.GetDouble(), precision: 6);

        // M1：术语热词纠偏不重复拼接已有标准词，也不误伤英文子串。
        var glossary = new[]
        {
            new GlossaryEntryPayload("正弦函数", "sin", ["正弦"]),
            new GlossaryEntryPayload("AI", "Artificial Intelligence", ["ai"])
        };
        var res1 = GlossaryHotwordCorrector.ApplyGlossaryAliases("正弦函数与正弦图像，train 上的 ai 模型", glossary);
        Assert.Equal("正弦函数与正弦函数图像，train 上的 AI 模型", res1.CorrectedText);

        // M2：超过 2000 行主题文件在两处不重叠微改时，先剥离前后缀应无冲突三方合并成功。
        var baseLines = Enumerable.Range(0, 2500).Select(i => $"line-{i}").ToArray();
        var afterEdit = (string[])baseLines.Clone();
        afterEdit[10] = "line-10-ai-edit";
        var currentDisk = (string[])afterEdit.Clone();
        currentDisk[2490] = "line-2490-user-edit";
        var merged = ThreeWayMergeEngine.MergeUndo("topics/t01.json", string.Join('\n', baseLines), string.Join('\n', afterEdit), string.Join('\n', currentDisk));
        Assert.False(merged.HadConflicts);
        Assert.Contains("line-10\n", merged.MergedText, StringComparison.Ordinal);
        Assert.Contains("line-2490-user-edit", merged.MergedText, StringComparison.Ordinal);

        // M5：现代含连字符密钥（sk-proj-...）被识别为敏感并在同意注入时保留 Sensitive=true。
        var mem = new MemoryEntryPayload { Id = "m1", Layer = LearnFastDomainConstants.MemoryLayers.Preference, Content = "key sk-proj-AbCdEf1234567890", CreatedAtUtc = now };
        Assert.True(MemorySelectionPolicy.LooksSensitive(mem.Content));
        var selWithConsent = MemorySelectionPolicy.Select([mem], "c1", null, now, includeSensitiveWithConsent: true);
        Assert.Single(selWithConsent.IncludedEntries);
        Assert.True(selWithConsent.Items[0].Sensitive);

        // H12：音频源使用 time 定位与 seg- 前缀，公式区域修改触发指纹与 ReuseKey 失效。
        var audioSrc = new SourceManifestPayload
        {
            SourceId = "aud1",
            Title = "录音",
            SourceKind = LearnFastDomainConstants.SourceKinds.Audio,
            RawSha256 = "sha256:aaa",
            Pages = [new SourcePagePayload { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "语音文本", StartSeconds = 1.5, EndSeconds = 5.0 }]
        };
        var (chunks1, fp1) = DocumentChunker.BuildConfirmedChunks([audioSrc]);
        Assert.Single(chunks1);
        Assert.Equal("seg-0001", chunks1[0].PageOrSegment);
        Assert.Contains("\"kind\":\"time\"", chunks1[0].LocatorJson, StringComparison.OrdinalIgnoreCase);

        var audioSrcEdited = audioSrc with
        {
            Pages = [audioSrc.Pages[0] with { FormulaRegions = [new FormulaRegionPayload("f1", [0, 0, 1, 1], "E=mc^2")] }]
        };
        var (_, fp2) = DocumentChunker.BuildConfirmedChunks([audioSrcEdited]);
        Assert.NotEqual(fp1, fp2);

        var rkNoImg = ReuseKeyCalculator.Compute("a1", "p1", "lesson", "m1", null, new CapabilityProfile { ImageGenerationAvailable = false }, [fp1]);
        var rkWithImg = ReuseKeyCalculator.Compute("a1", "p1", "lesson", "m1", null, new CapabilityProfile { ImageGenerationAvailable = true }, [fp1]);
        Assert.NotEqual(rkNoImg, rkWithImg);

        // M8：CSV 前导空白/制表符公式中和、Anki 首字符 # 转义与 ICS 畸形日期拦截。
        var csv = CourseExporter.ExportFlashcardsCsv([new CardPayload { Id = "k1", TopicId = "t01", Front = " =CMD()", Back = "\t+1+1", Refs = ["=HYPERLINK()"] }]);
        Assert.Contains("' =CMD()", csv, StringComparison.Ordinal);
        Assert.Contains("'\t+1+1", csv, StringComparison.Ordinal);
        Assert.Contains("'=HYPERLINK()", csv, StringComparison.Ordinal);

        var tsv = CourseExporter.ExportFlashcardsAnkiTsv([new CardPayload { Id = "k1", TopicId = "t01", Front = "#heading", Back = "body" }]);
        Assert.Contains("\\#heading\tbody", tsv, StringComparison.Ordinal);

        var ics = StudyCalendarBuilder.ExportIcs([new CalendarEventPayload("e1", "c1", "exam", "2027-01-01\r\nSUMMARY:INJECTED", "Test", 1)], now);
        Assert.DoesNotContain("INJECTED", ics, StringComparison.Ordinal);

        // M9：DiagramSerializer 拒绝非法 StrokeWidth 与过小网格步长。
        var badDiagram = DiagramSerializer.Validate(new DiagramSpec("bad", [new AxisPrimitive(ShowGrid: true, Step: 1) { StrokeWidth = double.NaN }]));
        Assert.False(badDiagram.IsValid);
    }
}
