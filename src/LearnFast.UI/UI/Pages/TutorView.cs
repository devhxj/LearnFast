using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 二期 M2.1 导师视图：统一分段模式头、清晰主对话气泡、引用徽章、审批卡片、临时旁问与细线记忆预览。
/// </summary>
public sealed partial class TutorView : Component
{
    public required TutorPageState State { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action? OnStateChanged { get; init; }
    public Action<string>? OnSendPrompt { get; init; }
    public Action<string>? OnAskSideQuestion { get; init; }
    public Action? OnPromoteSideQuestion { get; init; }
    public Action<string, bool, bool>? OnResolveApproval { get; init; }
    public Action? OnRequestBulkClearMemory { get; init; }
    public Action? OnRefreshMemoryPreview { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx}px; width: 100%;" };

        root.Children.Add(BuildHeader(p, layout));

        if (State.TurnHasUntrustedExternalInput)
        {
            root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("tutor.untrusted_banner"), UiTone.Danger));
        }

        root.Children.Add(State.PanelMode switch
        {
            TutorPanelMode.SideQuestion => BuildSideQuestionPanel(p, layout),
            TutorPanelMode.MemoryPreview => BuildMemoryPreviewPanel(p, layout),
            _ => BuildMainChatPanel(p, layout)
        });

        return root;
    }

    private Node BuildHeader(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var title = $"{AppStrings.Get("nav.tutor")} · {(string.IsNullOrWhiteSpace(State.CourseTitle) ? State.CourseId : State.CourseTitle)}";
        var tabs = UiPrimitives.SegmentedControl(p, layout,
        [
            new(AppStrings.Get("tutor.tab_chat"), State.PanelMode == TutorPanelMode.MainChat, () =>
            {
                State.PanelMode = TutorPanelMode.MainChat;
                OnStateChanged?.Invoke();
            }),
            new(AppStrings.Get("tutor.tab_side"), State.PanelMode == TutorPanelMode.SideQuestion, () =>
            {
                State.PanelMode = TutorPanelMode.SideQuestion;
                OnStateChanged?.Invoke();
            }),
            new(AppStrings.Get("tutor.tab_memory"), State.PanelMode == TutorPanelMode.MemoryPreview, () =>
            {
                State.PanelMode = TutorPanelMode.MemoryPreview;
                OnRefreshMemoryPreview?.Invoke();
                OnStateChanged?.Invoke();
            })
        ]);

        return UiPrimitives.SectionCard(p, layout, title: title, headerRight: tabs);
    }

    private Node BuildMainChatPanel(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var col = new Div { Style = "display: flex; flex-direction: column; gap: 12px; width: 100%;" };

        if (!string.IsNullOrWhiteSpace(State.ExerciseContextPrompt))
        {
            col.Children.Add(UiPrimitives.AlertBanner(p, $"{AppStrings.Get("tutor.hint_context")}：{State.ExerciseContextPrompt}", UiTone.Info));
        }

        if (State.Messages.Count == 0)
        {
            col.Children.Add(UiPrimitives.SectionCard(
                p,
                layout,
                children: [new Text(AppStrings.Get("tutor.empty_chat")) { Style = $"font-size: 14px; color: {p.MutedInk}; line-height: 1.55;" }]));
        }
        else
        {
            foreach (var msg in State.Messages)
            {
                col.Children.Add(BuildMessageCard(p, msg));
            }
        }

        if (State.IsStreaming)
        {
            col.Children.Add(new Div
            {
                Style = $"padding: 14px 16px; border-radius: {UiDesignTokens.RadiusMd}px; background-color: {p.Card}; border: 1px solid {p.Indigo}; display: flex; flex-direction: column; gap: 6px; box-sizing: border-box;",
                Children =
                {
                    UiPrimitives.Badge(p, AppStrings.Get("tutor.streaming_label"), UiTone.Info),
                    new Text(string.IsNullOrEmpty(State.StreamingReplyText) ? "…" : State.StreamingReplyText) { Style = $"font-size: 14px; color: {p.Ink}; line-height: 1.6;" }
                }
            });
        }

        foreach (var approval in State.Approvals.Where(a => a.Status == LearnFastDomainConstants.ApprovalStatuses.Pending))
        {
            col.Children.Add(BuildApprovalCard(p, layout, approval));
        }

        var composerInput = new TextArea
        {
            Value = State.DraftInput,
            Placeholder = AppStrings.Get("tutor.composer_hint"),
            Style = $"flex: 1; min-height: 56px; padding: 10px 12px; border-radius: 8px; background-color: {p.Paper}; color: {p.Ink}; border: 1px solid {p.Border}; font-size: 13px; box-sizing: border-box;",
            OnInput = ev => State.DraftInput = ev.Value ?? string.Empty,
            OnSubmit = ev =>
            {
                var prompt = !string.IsNullOrWhiteSpace(ev.Value) ? ev.Value : State.DraftInput;
                if (!State.IsStreaming && !string.IsNullOrWhiteSpace(prompt))
                {
                    State.DraftInput = string.Empty;
                    OnSendPrompt?.Invoke(prompt);
                }
            }
        };

        col.Children.Add(new Div
        {
            Style = $"padding: 12px {(layout.IsCompactPhone ? 12 : 16)}px; border-radius: {UiDesignTokens.RadiusMd}px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: {(layout.IsCompactPhone ? "column" : "row")}; gap: 10px; align-items: {(layout.IsCompactPhone ? "stretch" : "flex-end")}; width: 100%; box-sizing: border-box;",
            Children =
            {
                composerInput,
                UiPrimitives.Button(p, layout, AppStrings.Get("tutor.send_sample"), UiButtonVariant.Primary, () =>
                {
                    var prompt = string.IsNullOrWhiteSpace(State.DraftInput) ? AppStrings.Get("tutor.default_prompt") : State.DraftInput;
                    State.DraftInput = string.Empty;
                    OnSendPrompt?.Invoke(prompt);
                }, fullWidth: layout.IsCompactPhone, enabled: !State.IsStreaming)
            }
        });

        return col;
    }

    private static Node BuildMessageCard(ThemePalette p, TutorMessagePayload msg)
    {
        var isUser = string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase);
        var card = new Div
        {
            Style = $"padding: 14px 16px; border-radius: {UiDesignTokens.RadiusMd}px; background-color: {(isUser ? p.Paper : p.Card)}; border: 1px solid {(msg.HasUntrustedExternalInput ? p.Cinnabar : p.Border)}; display: flex; flex-direction: column; gap: 8px; width: 100%; box-sizing: border-box;"
        };
        card.Children.Add(UiPrimitives.Badge(p, isUser ? AppStrings.Get("tutor.role_user") : AppStrings.Get("tutor.role_assistant"), isUser ? UiTone.Neutral : UiTone.Info));
        card.Children.Add(new Text(UiPrimitives.CleanInlineMarkdown(msg.Text)) { Style = $"font-size: 14px; color: {p.Ink}; line-height: 1.6;" });

        if (msg.Citations.Count > 0)
        {
            var citeRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 6px;" };
            foreach (var c in msg.Citations)
            {
                var label = c.IsTopicSeed
                    ? AppStrings.Format("tutor.topic_seed_badge", c.CitationId)
                    : AppStrings.Format("tutor.source_badge", c.CitationId, c.SourceId, c.Locator.Page ?? c.Locator.Slide ?? 1);
                citeRow.Children.Add(UiPrimitives.Badge(p, label, c.IsTopicSeed ? UiTone.Warning : UiTone.Info));
            }

            card.Children.Add(citeRow);
        }

        return card;
    }

    private Node BuildApprovalCard(ThemePalette p, AdaptiveLayoutProfile layout, TutorApprovalRequestPayload a)
    {
        var children = new List<Node>
        {
            new Text(a.Summary) { Style = $"font-size: 13px; color: {p.Ink}; line-height: 1.5;" }
        };

        if (a.ReasonCodes.Count > 0)
        {
            children.Add(new Text(AppStrings.Format("tutor.reason_codes_label", string.Join(", ", a.ReasonCodes)))
            {
                Style = $"font-size: 11px; color: {p.MutedInk};"
            });
        }

        var row = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 8px;" };
        if (a.RequiresDoubleConfirm)
        {
            row.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("tutor.approve_double"), UiButtonVariant.TintDanger, () => OnResolveApproval?.Invoke(a.ApprovalId, true, true), compact: true));
        }
        else
        {
            row.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("tutor.approve"), UiButtonVariant.Success, () => OnResolveApproval?.Invoke(a.ApprovalId, true, false), compact: true));
        }

        row.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("tutor.reject"), UiButtonVariant.Secondary, () => OnResolveApproval?.Invoke(a.ApprovalId, false, false), compact: true));
        children.Add(row);

        if (State.ApprovalFeedback.TryGetValue(a.ApprovalId, out var fb))
        {
            children.Add(new Text(fb) { Style = $"font-size: 12px; color: {p.Cinnabar};" });
        }

        return UiPrimitives.SectionCard(
            p,
            layout,
            title: a.Title,
            borderColor: a.RequiresDoubleConfirm ? p.Cinnabar : p.Ochre,
            children: children.ToArray());
    }

    private Node BuildSideQuestionPanel(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var col = new Div { Style = "display: flex; flex-direction: column; gap: 12px; width: 100%;" };
        col.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("tutor.side_notice"), UiTone.Warning));

        var sideInput = new Input
        {
            Value = State.SideQuestionExcerpt ?? string.Empty,
            Placeholder = AppStrings.Get("tutor.side_placeholder"),
            Style = $"height: {UiDesignTokens.InputHeight(layout)}px; padding: 0 12px; border-radius: 8px; background-color: {p.Card}; color: {p.Ink}; border: 1px solid {p.Border}; font-size: 13px; width: 100%; box-sizing: border-box;",
            OnInput = ev => State.SideQuestionExcerpt = ev.Value
        };
        col.Children.Add(sideInput);

        if (!string.IsNullOrWhiteSpace(State.SideQuestionExcerpt))
        {
            col.Children.Add(new Div
            {
                Style = $"padding: 12px 14px; border-radius: 8px; background-color: {p.Card}; border-left: 3px solid {p.Indigo}; border-top: 1px solid {p.Border}; border-right: 1px solid {p.Border}; border-bottom: 1px solid {p.Border};",
                Children = { new Text(AppStrings.Format("tutor.side_excerpt_label", State.SideQuestionExcerpt)) { Style = $"font-size: 13px; color: {p.MutedInk}; line-height: 1.5;" } }
            });
        }

        foreach (var msg in State.SideMessages)
        {
            col.Children.Add(BuildMessageCard(p, msg));
        }

        var actions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 8px;" };
        col.Children.Add(new Input
        {
            Value = State.SidePrompt, Placeholder = AppStrings.Get("tutor.side_default_question"),
            Style = sideInput.Style, OnInput = ev => State.SidePrompt = ev.Value ?? string.Empty
        });
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("tutor.side_ask"), UiButtonVariant.Primary, () =>
            OnAskSideQuestion?.Invoke(string.IsNullOrWhiteSpace(State.SidePrompt) ? AppStrings.Get("tutor.side_default_question") : State.SidePrompt),
            compact: true, enabled: !State.IsStreaming));
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("tutor.side_save"), UiButtonVariant.Success, () => OnPromoteSideQuestion?.Invoke(), compact: true));
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("tutor.side_discard"), UiButtonVariant.Secondary, () =>
        {
            State.CloseAndDiscardSideQuestion();
            OnStateChanged?.Invoke();
        }, compact: true));
        col.Children.Add(actions);
        return col;
    }

    private Node BuildMemoryPreviewPanel(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var col = new Div { Style = "display: flex; flex-direction: column; gap: 12px; width: 100%;" };
        var preview = State.MemoryPreview;

        var summary = preview is null
            ? AppStrings.Get("tutor.memory_empty")
            : AppStrings.Format("tutor.memory_count", preview.IncludedEntries.Count, preview.Items.Count, preview.TotalEstimatedChars, preview.MaxChars);

        col.Children.Add(UiPrimitives.SectionCard(
            p,
            layout,
            title: AppStrings.Get("tutor.tab_memory"),
            subtitle: summary,
            headerRight: UiPrimitives.Button(p, layout, AppStrings.Get("tutor.memory_clear"), UiButtonVariant.TintDanger, () => OnRequestBulkClearMemory?.Invoke(), compact: true)));

        if (preview is not null && preview.Items.Count > 0)
        {
            var rows = preview.Items.Select<MemorySelectionItemPayload, Node>(item =>
            {
                var statusLabel = item.Included ? AppStrings.Get("tutor.memory_included") : AppStrings.Get("tutor.memory_excluded");
                return new Div
                {
                    Style = "padding: 12px 16px; display: flex; flex-direction: column; gap: 6px; width: 100%; box-sizing: border-box;",
                    Children =
                    {
                        new Div
                        {
                            Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 6px;",
                            Children =
                            {
                                UiPrimitives.Badge(p, item.Layer, UiTone.Neutral),
                                UiPrimitives.Badge(p, statusLabel, item.Included ? UiTone.Success : UiTone.Neutral),
                                UiPrimitives.Badge(p, item.Sensitive ? AppStrings.Get("tutor.memory_sensitive") : AppStrings.Get("tutor.memory_normal"), item.Sensitive ? UiTone.Warning : UiTone.Neutral)
                            }
                        },
                        new Text(item.Content) { Style = $"font-size: 13px; color: {p.Ink}; line-height: 1.5;" },
                        new Text(AppStrings.Format("tutor.reason_codes_label", string.Join(", ", item.ReasonCodes))) { Style = $"font-size: 11px; color: {p.MutedInk};" }
                    }
                };
            }).ToList();

            col.Children.Add(UiPrimitives.HairlineList(p, rows));
        }

        if (State.PendingBulkClearApproval is { Status: LearnFastDomainConstants.ApprovalStatuses.Pending } clearReq)
        {
            col.Children.Add(BuildApprovalCard(p, layout, clearReq));
        }

        return col;
    }
}
