using System.Text;
using LearnFast.Contracts.Course;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Validation;
using Blocks = LearnFast.Contracts.LearnFastDomainConstants.BlockTypes;

namespace LearnFast.Core.Export;

public static partial class CourseExporter
{
    /// <summary>按课程清单顺序导出离线讲义。只携带实际引用的摘录、由宿主绘制的图和公开题面。</summary>
    /// <remarks>课程目录、作答、参考答案和原始资料均不随讲义复制。没有图形时保留图注及出处。</remarks>
    public static string ExportCourseMarkdown(CourseManifestPayload manifest, IReadOnlyList<TopicFilePayload> topics,
        ExportLabels? labels = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(topics);
        labels ??= new();
        var byId = topics.ToDictionary(t => t.TopicId, StringComparer.Ordinal);
        var references = new Dictionary<string, int>(StringComparer.Ordinal);
        var sb = new StringBuilder().AppendLine($"# {Inline(manifest.Title)}").AppendLine();
        if (!string.IsNullOrWhiteSpace(manifest.ExamDate))
            sb.AppendLine($"- {Inline(labels.ExamDate)} · {Inline(manifest.ExamDate)}");
        sb.AppendLine($"- {Inline(labels.Language)} · {Inline(manifest.Language)}").AppendLine();

        foreach (var summary in manifest.Topics)
        {
            sb.AppendLine($"## {Inline(summary.Title)}").AppendLine();
            if (!byId.TryGetValue(summary.Id, out var topic)) continue;
            foreach (var lesson in topic.Lessons)
            {
                sb.AppendLine($"### {Inline(lesson.Title)}").AppendLine();
                foreach (var step in lesson.Steps)
                {
                    foreach (var block in step)
                    {
                        AppendBlock(sb, block, labels);
                        AppendRefs(block.Refs);
                        sb.AppendLine();
                    }
                }
            }
            if (topic.Exercises.Count == 0) continue;
            sb.AppendLine($"### {Inline(labels.Exercises)}").AppendLine();
            foreach (var exercise in topic.Exercises)
            {
                var question = PrintedQuestion.Create(exercise, labels);
                sb.AppendLine($"#### {Inline(exercise.Id)} · {Inline(question.Kind)}").AppendLine();
                AppendQuestion(sb, question);
                AppendRefs(exercise.Refs);
                sb.AppendLine();
            }
        }

        if (manifest.FormulaSheet.Count > 0)
        {
            sb.AppendLine($"## {Inline(labels.FormulaSheet)}").AppendLine();
            foreach (var item in manifest.FormulaSheet)
            {
                sb.AppendLine($"### {Inline(item.Title)}").AppendLine();
                AppendFormula(sb, item.Latex);
                if (!string.IsNullOrWhiteSpace(item.Note)) sb.AppendLine(Inline(item.Note));
                AppendRefs(item.Refs);
                sb.AppendLine();
            }
        }
        if (manifest.Glossary.Count > 0)
        {
            sb.AppendLine($"## {Inline(labels.Glossary)}").AppendLine();
            foreach (var entry in manifest.Glossary)
            {
                var names = string.Join(" / ", new[] { entry.Term }.Concat(entry.Aliases ?? []).Select(Inline));
                sb.AppendLine($"- **{names}** — {Inline(entry.Definition)}");
            }
            sb.AppendLine();
        }
        if (references.Count > 0)
        {
            sb.AppendLine($"## {Inline(labels.References)}").AppendLine();
            foreach (var (id, number) in references.OrderBy(r => r.Value))
            {
                var reference = manifest.Citations[id];
                sb.AppendLine($"{number}. **{Inline(id)}** · {Inline(reference.SourceId)} · {Inline(labels.Location(reference.Locator))}");
                if (!string.IsNullOrWhiteSpace(reference.Quote))
                    sb.AppendLine($"   > {Inline(reference.Quote)}");
            }
        }
        return sb.ToString();

        void AppendRefs(IReadOnlyList<string>? ids)
        {
            if (ids is not { Count: > 0 }) return;
            var markers = new List<string>();
            foreach (var id in ids.Distinct(StringComparer.Ordinal))
            {
                // 只编号当前课程可以回查的引用。不得用别的主题或资料中的近似文字补齐出处。
                if (!manifest.Citations.ContainsKey(id)) continue;
                references.TryAdd(id, references.Count + 1);
                markers.Add($"[{references[id]}]");
            }
            if (markers.Count != 0) sb.AppendLine($"{Inline(labels.References)} {string.Join(" ", markers)}");
        }
    }

    private static void AppendBlock(StringBuilder sb, ContentBlockPayload block, ExportLabels labels)
    {
        switch (block.Type)
        {
            case Blocks.Heading:
                sb.AppendLine($"#### {Inline(block.Text ?? block.Title)}");
                break;
            case Blocks.Text:
            case Blocks.Callout:
                var prefix = block.Type == Blocks.Callout ? "> " : "";
                if (!string.IsNullOrWhiteSpace(block.Title)) sb.AppendLine($"{prefix}**{Inline(block.Title)}**");
                foreach (var line in (block.Markdown ?? block.Text ?? "").ReplaceLineEndings("\n").Split('\n'))
                    sb.AppendLine(prefix + Inline(line) + "  ");
                break;
            case Blocks.Formula:
                AppendFormula(sb, block.Latex);
                break;
            case Blocks.Ask:
                if (LessonContent.TryCreateQuestion(block, out var exercise))
                    AppendQuestion(sb, PrintedQuestion.Create(exercise, labels));
                else sb.AppendLine(Inline(block.Prompt));
                break;
            case Blocks.FunctionPlot:
            case Blocks.Diagram:
            case Blocks.Film:
                if (!string.IsNullOrWhiteSpace(block.Title)) sb.AppendLine($"**{Inline(block.Title)}**").AppendLine();
                var plot = block.Type == Blocks.FunctionPlot ? FunctionPlot.Create(block) : null;
                if (plot is not null)
                {
                    foreach (var expression in plot.Expressions) sb.AppendLine($"- y = {Inline(expression)}");
                    sb.AppendLine(FormattableString.Invariant($"- {plot.XMin:G} ≤ x ≤ {plot.XMax:G}"));
                    if (block.YRange is [var min, var max]) sb.AppendLine(FormattableString.Invariant($"- {min:G} ≤ y ≤ {max:G}"));
                    foreach (var p in plot.Parameters)
                        sb.AppendLine(FormattableString.Invariant($"- {p.Name} = {p.Value:G} ({p.Min:G} … {p.Max:G}, Δ = {p.Step:G})"));
                    sb.AppendLine();
                }
                var spec = block.Type == Blocks.FunctionPlot ? plot?.Draw() : LessonContent.ResolveIllustration(block);
                if (spec is not null)
                {
                    try { AppendDiagram(sb, DiagramSerializer.RenderToSvg(spec, WatercolorPalette.WarmPaper)); }
                    catch (InvalidOperationException)
                    {
                        // 展开后超出 SVG 预算的旧插图和学习页一样保留图注，不回退到原始文件或原始 XML。
                    }
                }
                if (!string.IsNullOrWhiteSpace(block.Caption)) sb.AppendLine(Inline(block.Caption));
                if (block.Type == Blocks.Film && block.Scenes is { } scenes)
                    for (var i = 0; i < scenes.Count; i++)
                        sb.AppendLine($"{i + 1}. **{Inline(scenes[i].Title)}** — {Inline(scenes[i].Caption)}");
                break;
            default:
                sb.AppendLine(Inline(block.Title ?? block.Text ?? block.Caption ?? block.Type));
                break;
        }
    }

    private static void AppendFormula(StringBuilder sb, string? latex)
    {
        // 常见数学记号保留公式排版。含任意宏、换行或 Markdown 定界符的表达式按可复制的原文输出，
        // 不交给未知阅读器执行 TeX 扩展或解析图像地址。
        if (string.IsNullOrWhiteSpace(latex)) return;
        if (latex.All(c => char.IsLetterOrDigit(c) || " +-*/^_={}().,|".Contains(c)))
            sb.AppendLine("$$").AppendLine(latex).AppendLine("$$");
        else
        {
            sb.AppendLine();
            foreach (var line in latex.ReplaceLineEndings("\n").Split('\n')) sb.Append("    ").AppendLine(line);
        }
        sb.AppendLine();
    }
}
