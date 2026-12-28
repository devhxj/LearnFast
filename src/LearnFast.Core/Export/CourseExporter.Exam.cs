using System.Net;
using System.Text;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExamStatuses;

namespace LearnFast.Core.Export;

public static partial class CourseExporter
{
    /// <summary>考试只在已交卷后允许附答案。调用方可始终选择空白卷，阅卷草稿和历史作答不参与导出。</summary>
    public static bool CanExportAnswers(ExamInstancePayload exam) => exam.Status == Status.Submitted;

    public static string ExportPrintableExamMarkdown(CourseManifestPayload manifest, ExamInstancePayload exam,
        IReadOnlyDictionary<string, ExercisePayload> exercisesById, bool includeAnswerKey = false, ExportLabels? labels = null) =>
        Print(manifest, exam, exercisesById, includeAnswerKey, labels ?? new(), html: false);

    /// <summary>单文件打印版，无脚本、无外部资源。仅内嵌宿主从封闭几何生成的题图。</summary>
    public static string ExportPrintableExamHtml(CourseManifestPayload manifest, ExamInstancePayload exam,
        IReadOnlyDictionary<string, ExercisePayload> exercisesById, bool includeAnswerKey = false, ExportLabels? labels = null) =>
        Print(manifest, exam, exercisesById, includeAnswerKey, labels ?? new(), html: true);

    private static string Print(CourseManifestPayload manifest, ExamInstancePayload exam,
        IReadOnlyDictionary<string, ExercisePayload> exercisesById, bool includeAnswerKey, ExportLabels labels, bool html)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(exam);
        ArgumentNullException.ThrowIfNull(exercisesById);
        if (exam.CourseId != manifest.Id || exam.QuestionIds.Count == 0) throw new InvalidDataException("invalid_exam");
        var sb = new StringBuilder();
        var title = $"{manifest.Title} — {exam.ExamId}";
        var summary = labels.Summary(exam.QuestionIds.Count, exam.QuestionIds.Sum(id => (long)ExamScoring.Points(exam, id)));
        if (html)
        {
            var lang = string.IsNullOrWhiteSpace(manifest.Language) ? "zh-Hans" : manifest.Language;
            sb.AppendLine("<!doctype html>");
            sb.AppendLine($"<html lang=\"{Escape(lang)}\"><head><meta charset=\"utf-8\">");
            sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            sb.AppendLine("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">");
            sb.AppendLine($"<title>{Escape(title)}</title>");
            sb.AppendLine("""
                <style>
                body{font-family:system-ui,sans-serif;max-width:46rem;margin:2rem auto;padding:0 1rem;color:#24362e;line-height:1.6;overflow-wrap:anywhere}
                h1{font-size:1.5rem;border-bottom:1px solid #89968f;padding-bottom:.5rem}
                section{margin:2rem 0;break-inside:avoid}
                h2{font-size:1.06rem;margin:.5rem 0}small{color:#455950}
                p,li,h2{white-space:pre-wrap}p{margin:.4rem 0}
                svg{display:block;width:18rem;max-width:95%;margin:1rem auto}
                .line{min-height:2em;border-bottom:1px solid #89968f}
                .fields{display:flex;flex-wrap:wrap;gap:1rem}.fields div{min-width:9rem;flex:1}
                @media print{body{margin:0;max-width:none;padding:0}.page-break{break-before:page}h2{break-after:avoid}}
                </style></head><body>
                """);
            sb.AppendLine($"<h1>{Escape(title)}</h1><p>{Escape(summary)}</p>");
        }
        else sb.AppendLine($"# {Inline(title)}\n\n{Inline(summary)}\n");

        // 已开考试卷只用当时冻结的题面，不能因当前课本删除或修改了题目就漏题或给另一版本的答案。
        var pool = exam.QuestionSnapshot ?? exercisesById;
        var key = includeAnswerKey && CanExportAnswers(exam) ? new StringBuilder() : null;
        for (var i = 0; i < exam.QuestionIds.Count; i++)
        {
            var id = exam.QuestionIds[i];
            if (!pool.TryGetValue(id, out var ex) || ex.Id != id) throw new InvalidDataException("missing_exam_question");
            var question = PrintedQuestion.Create(ex, labels);
            var heading = labels.QuestionTitle(i + 1, ExamScoring.Points(exam, id)) + " · " + question.Kind;
            if (html)
            {
                sb.AppendLine($"<section><small>{Escape(heading)}</small><h2>{Escape(question.Prompt)}</h2>");
                if (question.Diagram is { } svg) sb.AppendLine(svg);
                if (question.Options.Count > 0)
                {
                    sb.AppendLine("<ol type=\"A\">");
                    foreach (var option in question.Options) sb.AppendLine($"<li>{Escape(option)}</li>");
                    sb.AppendLine("</ol>");
                }
                foreach (var note in question.Criteria) sb.AppendLine($"<p>{Escape(note)}</p>");
                sb.AppendLine("<div class=\"fields\">");
                foreach (var field in question.Fields) sb.AppendLine($"<div class=\"line\">{Escape(field)}　</div>");
                sb.AppendLine("</div>");
                if (question.Fields.Count == 0)
                    for (var row = 0; row < (ex.Type == Contracts.LearnFastDomainConstants.ExerciseTypes.OpenEnded ? 4 : 1); row++)
                        sb.AppendLine("<div class=\"line\"></div>");
                sb.AppendLine("</section>");
            }
            else
            {
                sb.AppendLine($"## {Inline(heading)}\n");
                AppendQuestion(sb, question);
            }
            if (key is null) continue;
            var answer = ExerciseAnswer.Format(ex);
            var explanation = string.IsNullOrWhiteSpace(ex.Solution) ? "" : " — " + ex.Solution;
            var text = answer + explanation;
            key.AppendLine(html ? $"<li>{Escape(text)}</li>" : $"{i + 1}. {Inline(text)}");
        }
        if (key is not null)
        {
            if (html) sb.AppendLine($"<h2 class=\"page-break\">{Escape(labels.Key)}</h2><ol>").Append(key).AppendLine("</ol>");
            else sb.AppendLine($"---\n## {Inline(labels.Key)}\n").Append(key);
        }
        if (html) sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    private static void AppendQuestion(StringBuilder sb, PrintedQuestion question)
    {
        sb.AppendLine(Inline(question.Prompt)).AppendLine();
        if (question.Diagram is { } diagram) AppendDiagram(sb, diagram);
        for (var i = 0; i < question.Options.Count; i++)
            sb.AppendLine($"- {(i < 26 ? ((char)('A' + i)).ToString() : (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))}. {Inline(question.Options[i])}");
        foreach (var note in question.Criteria) sb.AppendLine($"- {Inline(note)}");
        foreach (var field in question.Fields) sb.AppendLine($"- {Inline(field)}　＿＿＿＿");
        sb.AppendLine();
    }

    private static void AppendDiagram(StringBuilder sb, string svg) =>
        sb.AppendLine("![](data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg)) + ")").AppendLine();

    private static string Escape(string text) => WebUtility.HtmlEncode(text);

    /// <summary>不把外部课包里的标题、题目、选项与摘录解释为 Markdown 链接、HTML 或嵌入资源。</summary>
    private static string Inline(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var result = new StringBuilder();
        foreach (var ch in text)
        {
            if (ch is '\n' or '\r') result.Append(' ');
            else if (ch is '&' or '<' or '>') result.Append(Escape(ch.ToString()));
            else
            {
                if (ch is '\\' or '`' or '[' or ']' or '*' or '_' or '!' or '#' or '|') result.Append('\\');
                result.Append(ch);
            }
        }
        return result.ToString();
    }
}
