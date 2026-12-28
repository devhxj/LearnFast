using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Tutor;

namespace LearnFast.App.UI.Pages;

/// <summary>独立的用户触发检索。关键词和导师提问始终使用不同的输入框，结果按纯文本显示。</summary>
public sealed partial class TutorView
{
    private void CloseWebSearch()
    {
        State.CloseWebSearch();
        OnStateChanged?.Invoke();
        Invalidate();
    }

    private Node BuildSearch(TutorWebSearchState search)
    {
        var p = Palette;
        var body = new Div { Style = "width:100%; display:flex; flex-direction:column; gap:10px;" };
        body.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("web.privacy"), UiTone.Info));
        body.Children.Add(new Input
        {
            Key = search, AriaLabel = AppStrings.Get("web.query"), Placeholder = AppStrings.Get("web.query"),
            Value = search.Query, Disabled = search.Busy,
            OnInput = e => search.Query = e.Value ?? "",
            OnFocus = _ => FocusInput(),
            Style = $"height:40px; width:100%; border:1px solid {p.Border}; color:{p.Ink}; background-color:{p.Paper}; padding:8px; box-sizing:border-box;"
        });
        var actions = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
        actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("web.run"), UiButtonVariant.Primary,
            () => OnWebSearch?.Invoke(), compact: true, enabled: !search.Busy));
        actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(search.Busy ? "cook.cancel" : "nav.back"),
            UiButtonVariant.Secondary, CloseWebSearch, compact: true));
        body.Children.Add(actions);
        if (search.FeedbackKey is { } key)
            body.Children.Add(UiPrimitives.AlertBanner(p, key == "web.invalid" ?
                AppStrings.Format(key, TutorWebSources.MaxQueryLength) : AppStrings.Get(key), UiTone.Info));
        foreach (var item in search.Results)
        {
            body.Children.Add(WebSource(item));
            body.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("web.attach"), UiButtonVariant.TintInfo,
                () => { State.AttachWebSource(item); OnStateChanged?.Invoke(); Invalidate(); }, compact: true));
        }
        return body;
    }

    private Node WebSource(TutorWebSourcePayload source) => new Div
    {
        Style = $"display:flex; flex-direction:column; gap:4px; width:100%; padding:10px; background-color:{Palette.Paper}; box-sizing:border-box;",
        Children =
        {
            new Text(AppStrings.Get("web.external")) { Style = $"font-size:12px; color:{Palette.OchreText};" },
            new Text(source.Title) { Style = $"font-size:14px; color:{Palette.Ink}; overflow-wrap:anywhere;" },
            new Text(source.Publisher) { Style = $"font-size:12px; color:{Palette.MutedInk}; overflow-wrap:anywhere;" },
            // DOI 可选择复制，避免自动打开外站或触发额外的网络请求。
            new Input
            {
                ReadOnly = true, Value = source.Doi, AriaLabel = "DOI " + source.Doi,
                Style = $"width:100%; height:32px; font-size:12px; color:{Palette.Indigo}; background-color:{Palette.Paper};"
            }
        }
    };
}
