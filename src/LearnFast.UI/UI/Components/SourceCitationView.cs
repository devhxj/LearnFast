using System.Text.Json;
using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>出处卡片先展示课程保存的摘录，再异步定位本地原件。缺少原件的精简包仍可独立阅读。</summary>
public sealed partial class SourceCitationView : Component
{
    public required string CourseId { get; init; }
    public required CitationPayload Citation { get; init; }
    public required ThemePalette Palette { get; init; }
    public ISourcePageReader? Reader { get; init; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action? OnClose { get; set; }
    /// <summary>题面和插图仅显示本地页图，不能在揭示答案前自动展开引文或原文。</summary>
    public bool PictureOnly { get; init; }
    private bool _resolved;
    private SourceEvidence? _evidence;
    private CancellationTokenSource? _loading;
    private bool _expanded;
    private int _picture;

    protected override void OnMount()
    {
        base.OnMount();
        if (Reader is not { } reader) return;
        _loading = new CancellationTokenSource();
        _ = ResolveAsync(reader, _loading.Token);
    }

    private async Task ResolveAsync(ISourcePageReader reader, CancellationToken token)
    {
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        SourceEvidence? evidence;
        try { evidence = await reader.ResolveCitationAsync(CourseId, Citation, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or ArgumentException or InvalidOperationException)
        {
            // 无法读取本地清单时不尝试访问外部路径，也不丢失已随课程存档的摘录。
            evidence = null;
        }
        if (token.IsCancellationRequested) return;
        dispatcher.Post(() =>
        {
            if (token.IsCancellationRequested || !IsMounted) return;
            _resolved = true;
            _evidence = evidence;
            Invalidate();
        });
    }

    protected override void OnUnmount()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        base.OnUnmount();
    }

    protected override Node Build()
    {
        var p = Palette;
        var contents = new List<Node>();
        if (PictureOnly)
        {
            AddPictures(contents);
            if (contents.Count == 0)
                return new Text(AppStrings.Get(_resolved || Reader is null ? "source.unavailable" : "source.loading"))
                    { Style = $"font-size:13px; color:{p.MutedInk};" };
            var group = new Div { Style = "display:flex; flex-direction:column; width:100%; gap:6px;" };
            foreach (var node in contents) group.Children.Add(node);
            return group;
        }

        if (Citation.Locator is { Kind: "url", Url: { Length: > 0 } url })
            contents.Add(new Text(url) { Style = $"font-size:12px; color:{p.MutedInk}; white-space:pre-wrap;" });
        if ((_evidence?.Source.SourceKind ?? Citation.SourceKind) == LearnFast.Contracts.LearnFastDomainConstants.SourceKinds.TopicSeed)
            contents.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("source.inferred"), UiTone.Warning));
        if (Reader is ISourceAudioReader { SupportsAudioClips: true } audio && _evidence is { } evidence &&
            SourceAudioClip.FromPage(CourseId, evidence.Source, evidence.Page) is { } clip)
            contents.Add(new SourceAudioPlayer { Key = clip, Reader = audio, Clip = clip, Palette = p, Layout = Layout });
        AddPictures(contents);

        contents.Add(UiPrimitives.AccentCallout(p.SurfaceSubtleGlass, p.Indigo, p.Border,
            new Text(Citation.Quote ?? AppStrings.Get("study.no_quote"))
            {
                Style = $"font-size: 13px; color: {p.Ink}; line-height: 1.6; white-space: pre-wrap;"
            }));

        if (_evidence is { } original && original.Text != Citation.Quote)
        {
            contents.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(_expanded ? "common.collapse" : "source.expand"),
                UiButtonVariant.Secondary, () => { _expanded = !_expanded; Invalidate(); }, compact: true));
            if (_expanded)
                contents.Add(new Text(original.Text)
                {
                    Style = $"font-size: 13px; color: {p.Ink}; line-height: 1.6; white-space: pre-wrap;"
                });
        }

        return UiPrimitives.SectionCard(p, Layout, title: AppStrings.Get("source.original"),
            subtitle: SourceLabel.Format(_evidence?.Source.Title ?? Citation.SourceId, _evidence?.Locator ?? Citation.Locator),
            headerRight: OnClose is null ? null : UiPrimitives.Button(p, Layout, AppStrings.Get("common.collapse"),
                UiButtonVariant.Secondary, OnClose, compact: true), children: [.. contents]);
    }

    private void AddPictures(List<Node> contents)
    {
        var p = Palette;
        if (Reader is not null && _evidence is { Page.ImagePath: { Length: > 0 } path } item)
        {
            contents.Add(new PageImageView
            {
                Reader = Reader, Image = new(CourseId, item.Source.SourceId, path),
                Palette = p, Height = 235, Marks = Highlight(item)
            });
        }
        else if (Reader is not null && _evidence is { } office)
        {
            // Office 的图示各有独立坐标，只加载当前这一张，避免一次解码整份讲义的所有内嵌图片。
            var figures = office.Page.FigureRegions.Where(f => f.CropPath is not null).ToArray();
            if (figures.Length > 0)
            {
                var picture = figures[_picture];
                var image = new SourcePageImage(CourseId, office.Source.SourceId, picture.CropPath!, IsCrop: true);
                contents.Add(new PageImageView { Key = image, Reader = Reader, Image = image, Palette = p, Height = 235 });
                if (!PictureOnly && !string.IsNullOrWhiteSpace(picture.Caption))
                    contents.Add(new Text(picture.Caption) { Style = $"font-size:13px; color:{p.Ink};" });
                if (!PictureOnly && figures.Length > 1)
                    contents.Add(UiPrimitives.Button(p, Layout, AppStrings.Format("source.picture", _picture + 1, figures.Length),
                        UiButtonVariant.Secondary, () => { _picture = (_picture + 1) % figures.Length; Invalidate(); }, compact: true));
            }
        }
    }

    private IReadOnlyList<PageMark> Highlight(SourceEvidence item)
    {
        if (Citation.Locator.Box is { Length: 4 } box) return [new(box, Palette.Indigo, Selected: true)];
        return DocumentChunker.FindExcerptBoxes(item.Page, Citation.Quote)
            .Select(b => new PageMark(b, Palette.Indigo, Selected: true)).ToArray();
    }
}
