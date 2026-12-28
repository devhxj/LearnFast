using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using LearnFast.Core.Layout;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;

namespace LearnFast.App.UI.Pages;

/// <summary>展示原文字与本次重识别差异。识别结果不直接替换任何已确认文字。</summary>
public sealed partial class IngestReviewView
{
    private static string ReadingMethod(SourceManifestPayload source) => source.SourceKind switch
    {
        Kinds.Subtitle => AppStrings.Get("ingest.subtitles"),
        Kinds.Audio when source.CompanionSubtitle is not null => AppStrings.Get("ingest.subtitles"),
        Kinds.Audio => AppStrings.Get("ingest.transcription"),
        Kinds.TopicSeed => AppStrings.Get("ingest.manual"),
        Kinds.Image => "OCR",
        Kinds.Pdf when source.Pages.Any(p => p.Recognition is not null) =>
            source.Pages.All(p => p.Recognition is not null) ? "OCR" : AppStrings.Get("ingest.direct_text") + " · OCR",
        _ => AppStrings.Get("ingest.direct_text")
    };

    private static void ShowRecognition(Div card, ThemePalette p, PageRecognitionPayload recognition)
    {
        if (recognition.Engine is { } engine && OcrEngineProfile.Models.Contains(engine.Model))
            card.Children.Add(new Text("OCR · " + AppStrings.Get("ocr." + engine.Model) + " · " +
                AppStrings.Get(engine.AllowGpu ? "ocr.auto" : "ocr.cpu")) { Style = $"font-size:12px; color:{p.MutedInk};" });
        if (recognition.OrientationDegrees != 0)
            card.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Format(
                recognition.RotationApplied ? "ingest.rotated" : "ingest.tilted", recognition.OrientationDegrees), UiTone.Warning));
        if (recognition.UsedFallback)
            card.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("ingest.fallback"), UiTone.Warning));
        if (recognition.Unwarped || recognition.LayoutRegions > 0)
        {
            var text = AppStrings.Format("ingest.layout_summary", recognition.LayoutRegions, recognition.Tables);
            if (recognition.Unwarped) text = AppStrings.Get("ingest.flattened") + " · " + text;
            card.Children.Add(new Text(text) { Style = $"font-size:12px; color:{p.MutedInk};" });
        }
    }

    private Node BuildCandidate(RecognitionCandidate candidate, ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var previous = candidate.Request.Page;
        var rows = new Div { Style = "display:flex; flex-direction:column; gap:8px; max-height:240px; width:100%; overflow-y:auto;" };
        void Pair(string title, string before, string after)
        {
            rows.Children.Add(new Text(title) { Style = $"font-size:12px; color:{p.MutedInk};" });
            rows.Children.Add(new Text(before) { Style = $"font-size:14px; color:{p.Ink}; white-space:pre-wrap;" });
            rows.Children.Add(new Text("→ " + after) { Style = $"font-size:14px; color:{p.Indigo}; white-space:pre-wrap;" });
        }

        var proofread = candidate.Request is { Annotation: null, Method: RecognitionMethod.Proofread };
        if (candidate.Request.Annotation is { } target)
        {
            Pair(AppStrings.Get("ingest.before_annotation"), target.Text, candidate.Text);
            if (target.Key.Kind == ReviewRegionKind.Formula) rows.Children.Add(FormulaView.Build(candidate.Text, p));
        }
        else if (proofread)
        {
            for (var i = 0; i < previous.Lines.Count; i++)
            {
                var updated = candidate.Lines![i];
                if (updated.Text != previous.Lines[i].Text)
                    Pair(AppStrings.Format("ingest.changed_line", i + 1), previous.Lines[i].Text, updated.Text);
            }
        }
        else Pair(AppStrings.Get("ingest.before"), previous.Text, candidate.Text);

        var actions = new Div { Style = "display:flex; flex-direction:row; gap:8px; flex-wrap:wrap;" };
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("ingest.accept"), UiButtonVariant.Primary, () =>
        {
            if (ReviewState.AcceptRecognition(candidate)) OnStateChanged?.Invoke();
        }, compact: true));
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("ingest.discard"), UiButtonVariant.Secondary, () =>
        {
            if (!ReferenceEquals(ReviewState.Candidate, candidate)) return;
            ReviewState.DiscardRecognition();
            OnStateChanged?.Invoke();
        }, compact: true));
        if (candidate.Request.Annotation is null && candidate.Lines is null && previous.Lines.Count > 0)
            rows.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("ingest.replace_warning"), UiTone.Warning));
        return UiPrimitives.SectionCard(p, layout, title: AppStrings.Get(proofread ? "ingest.changes" : "ingest.candidate"),
            children: [rows, actions]);
    }
}
