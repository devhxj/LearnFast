using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 二期 M2.1 导师视图：支持主对话（含引用角标、练习不泄答案提示与审批卡片）、临时旁问与轻量记忆预览。
/// </summary>
public sealed class TutorView : Component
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
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };

        root.Children.Add(BuildHeader(p));

        if (State.TurnHasUntrustedExternalInput)
        {
            root.Children.Add(new Div
            {
                Style = $"padding: 10px 14px; border-radius: 8px; background-color: {p.Card}; border: 1px solid {p.Cinnabar};",
                Children = { new Text(AppStrings.Get("tutor.untrusted_banner")) { Style = $"font-size: 12px; color: {p.Cinnabar};" } }
            });
        }

        root.Children.Add(State.PanelMode switch
        {
            TutorPanelMode.SideQuestion => BuildSideQuestionPanel(p),
            TutorPanelMode.MemoryPreview => BuildMemoryPreviewPanel(p),
            _ => BuildMainChatPanel(p)
        });

        return root;
    }

    private Node BuildHeader(ThemePalette p)
    {
        var bar = new Div
        {
            Style = $"display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; padding: 12px {Layout.CardPaddingPx}px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; gap: 10px;"
        };
        bar.Children.Add(new Text($"{AppStrings.Get("nav.tutor")} · {(string.IsNullOrWhiteSpace(State.CourseTitle) ? State.CourseId : State.CourseTitle)}")
        {
            Style = $"font-size: 16px; font-weight: 700; color: {p.Ink};"
        });

        var tabs = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 6px;" };
        tabs.Children.Add(ModePill(p, AppStrings.Get("tutor.tab_chat"), State.PanelMode == TutorPanelMode.MainChat, () =>
        {
            State.PanelMode = TutorPanelMode.MainChat;
            OnStateChanged?.Invoke();
        }));
        tabs.Children.Add(ModePill(p, AppStrings.Get("tutor.tab_side"), State.PanelMode == TutorPanelMode.SideQuestion, () =>
        {
            State.PanelMode = TutorPanelMode.SideQuestion;
            OnStateChanged?.Invoke();
        }));
        tabs.Children.Add(ModePill(p, AppStrings.Get("tutor.tab_memory"), State.PanelMode == TutorPanelMode.MemoryPreview, () =>
        {
            State.PanelMode = TutorPanelMode.MemoryPreview;
            OnRefreshMemoryPreview?.Invoke();
            OnStateChanged?.Invoke();
        }));
        bar.Children.Add(tabs);
        return bar;
    }

    private Node BuildMainChatPanel(ThemePalette p)
    {
        var col = new Div { Style = "display: flex; flex-direction: column; gap: 12px;" };

        if (!string.IsNullOrWhiteSpace(State.ExerciseContextPrompt))
        {
            col.Children.Add(new Div
            {
                Style = $"padding: 10px 14px; border-radius: 8px; background-color: {p.Card}; border: 1px solid {p.Indigo};",
                Children = { new Text($"{AppStrings.Get("tutor.hint_context")}：{State.ExerciseContextPrompt}") { Style = $"font-size: 12px; color: {p.Indigo};" } }
            });
        }

        if (State.Messages.Count == 0)
        {
            col.Children.Add(new Div
            {
                Style = $"padding: 20px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border};",
                Children = { new Text(AppStrings.Get("tutor.empty_chat")) { Style = $"font-size: 14px; color: {p.MutedInk};" } }
            });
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
                Style = $"padding: 12px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Indigo}; display: flex; flex-direction: column; gap: 6px;",
                Children =
                {
                    new Text(AppStrings.Get("tutor.streaming_label")) { Style = $"font-size: 11px; font-weight: 600; color: {p.Indigo};" },
                    new Text(string.IsNullOrEmpty(State.StreamingReplyText) ? "…" : State.StreamingReplyText) { Style = $"font-size: 14px; color: {p.Ink};" }
                }
            });
        }

        foreach (var approval in State.Approvals.Where(a => a.Status == LearnFastDomainConstants.ApprovalStatuses.Pending))
        {
            col.Children.Add(BuildApprovalCard(p, approval));
        }

        var composerInput = new TextArea
        {
            Value = State.DraftInput,
            Placeholder = AppStrings.Get("tutor.composer_hint"),
            Style = $"flex: 1; min-height: 54px; padding: 8px 10px; border-radius: 6px; background-color: {p.Paper}; color: {p.Ink}; border: 1px solid {p.Border}; font-size: 13px;",
            OnInput = ev => State.DraftInput = ev.Value ?? string.Empty,
            OnSubmit = ev =>
            {
                var prompt = !string.IsNullOrWhiteSpace(ev.Value) ? ev.Value : State.DraftInput;
                if (!string.IsNullOrWhiteSpace(prompt))
                {
                    State.DraftInput = string.Empty;
                    OnSendPrompt?.Invoke(prompt);
                }
            }
        };

        col.Children.Add(new Div
        {
            Style = $"padding: 10px {Layout.CardPaddingPx}px; border-radius: 8px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: {(Layout.IsCompactPhone ? "column" : "row")}; gap: 10px; align-items: {(Layout.IsCompactPhone ? "stretch" : "flex-end")};",
            Children =
            {
                composerInput,
                Btn(p, AppStrings.Get("tutor.send_sample"), p.Indigo, () =>
                {
                    var prompt = string.IsNullOrWhiteSpace(State.DraftInput) ? AppStrings.Get("tutor.default_prompt") : State.DraftInput;
                    State.DraftInput = string.Empty;
                    OnSendPrompt?.Invoke(prompt);
                })
            }
        });

        return col;
    }

    private Node BuildMessageCard(ThemePalette p, TutorMessagePayload msg)
    {
        var isUser = string.Equals(msg.Role, "user", StringComparison.OrdinalIgnoreCase);
        var card = new Div
        {
            Style = $"padding: 12px 16px; border-radius: 10px; background-color: {(isUser ? p.Paper : p.Card)}; border: 1px solid {(msg.HasUntrustedExternalInput ? p.Cinnabar : p.Border)}; display: flex; flex-direction: column; gap: 6px;"
        };
        card.Children.Add(new Text(isUser ? AppStrings.Get("tutor.role_user") : AppStrings.Get("tutor.role_assistant")) { Style = $"font-size: 11px; font-weight: 600; color: {(isUser ? p.MutedInk : p.Indigo)};" });
        card.Children.Add(new Text(msg.Text) { Style = $"font-size: 14px; color: {p.Ink};" });

        if (msg.Citations.Count > 0)
        {
            var citeRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 6px;" };
            foreach (var c in msg.Citations)
            {
                var label = c.IsTopicSeed
                    ? AppStrings.Format("tutor.topic_seed_badge", c.CitationId)
                    : AppStrings.Format("tutor.source_badge", c.CitationId, c.SourceId, c.Locator.Page ?? c.Locator.Slide ?? 1);
                citeRow.Children.Add(new Div
                {
                    Style = $"padding: 2px 6px; border-radius: 4px; background-color: {p.Paper}; border: 1px solid {p.Border};",
                    Children = { new Text(label) { Style = $"font-size: 11px; color: {(c.IsTopicSeed ? p.Ochre : p.Indigo)};" } }
                });
            }

            card.Children.Add(citeRow);
        }

        return card;
    }

    private Node BuildApprovalCard(ThemePalette p, TutorApprovalRequestPayload a)
    {
        var card = new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {(a.RequiresDoubleConfirm ? p.Cinnabar : p.Ochre)}; display: flex; flex-direction: column; gap: 8px;"
        };
        card.Children.Add(new Text(a.Title) { Style = $"font-size: 14px; font-weight: 700; color: {(a.RequiresDoubleConfirm ? p.Cinnabar : p.Ink)};" });
        card.Children.Add(new Text(a.Summary) { Style = $"font-size: 13px; color: {p.Ink};" });
        if (a.ReasonCodes.Count > 0)
        {
            card.Children.Add(new Text(AppStrings.Format("tutor.reason_codes_label", string.Join(", ", a.ReasonCodes))) { Style = $"font-size: 11px; color: {p.MutedInk};" });
        }

        var row = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        if (a.RequiresDoubleConfirm)
        {
            row.Children.Add(Btn(p, AppStrings.Get("tutor.approve_double"), p.Cinnabar, () => OnResolveApproval?.Invoke(a.ApprovalId, true, true)));
        }
        else
        {
            row.Children.Add(Btn(p, AppStrings.Get("tutor.approve"), p.Moss, () => OnResolveApproval?.Invoke(a.ApprovalId, true, false)));
        }

        row.Children.Add(Btn(p, AppStrings.Get("tutor.reject"), p.MutedInk, () => OnResolveApproval?.Invoke(a.ApprovalId, false, false)));
        card.Children.Add(row);

        if (State.ApprovalFeedback.TryGetValue(a.ApprovalId, out var fb))
        {
            card.Children.Add(new Text(fb) { Style = $"font-size: 12px; color: {p.Cinnabar};" });
        }

        return card;
    }

    private Node BuildSideQuestionPanel(ThemePalette p)
    {
        var col = new Div { Style = "display: flex; flex-direction: column; gap: 12px;" };
        col.Children.Add(new Div
        {
            Style = $"padding: 10px 14px; border-radius: 8px; background-color: {p.Card}; border: 1px solid {p.Ochre};",
            Children = { new Text(AppStrings.Get("tutor.side_notice")) { Style = $"font-size: 12px; color: {p.Ochre};" } }
        });

        var sideInput = new Input
        {
            Value = State.SideQuestionExcerpt ?? string.Empty,
            Placeholder = AppStrings.Get("tutor.side_placeholder"),
            Style = $"padding: 8px 10px; border-radius: 6px; background-color: {p.Paper}; color: {p.Ink}; border: 1px solid {p.Border}; font-size: 13px;",
            OnInput = ev => State.SideQuestionExcerpt = ev.Value
        };
        col.Children.Add(sideInput);

        if (!string.IsNullOrWhiteSpace(State.SideQuestionExcerpt))
        {
            col.Children.Add(new Div
            {
                Style = $"padding: 12px 14px; border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border};",
                Children = { new Text(AppStrings.Format("tutor.side_excerpt_label", State.SideQuestionExcerpt)) { Style = $"font-size: 13px; color: {p.MutedInk};" } }
            });
        }

        foreach (var msg in State.SideMessages)
        {
            col.Children.Add(BuildMessageCard(p, msg));
        }

        var actions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        actions.Children.Add(Btn(p, AppStrings.Get("tutor.side_ask"), p.Indigo, () => OnAskSideQuestion?.Invoke(AppStrings.Get("tutor.side_default_question"))));
        actions.Children.Add(Btn(p, AppStrings.Get("tutor.side_save"), p.Moss, () => OnPromoteSideQuestion?.Invoke()));
        actions.Children.Add(Btn(p, AppStrings.Get("tutor.side_discard"), p.MutedInk, () =>
        {
            State.CloseAndDiscardSideQuestion();
            OnStateChanged?.Invoke();
        }));
        col.Children.Add(actions);
        return col;
    }

    private Node BuildMemoryPreviewPanel(ThemePalette p)
    {
        var col = new Div { Style = "display: flex; flex-direction: column; gap: 12px;" };
        var preview = State.MemoryPreview;

        col.Children.Add(new Div
        {
            Style = $"padding: 12px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: row; justify-content: space-between; align-items: center;",
            Children =
            {
                new Text(preview is null
                    ? AppStrings.Get("tutor.memory_empty")
                    : AppStrings.Format("tutor.memory_count", preview.IncludedEntries.Count, preview.Items.Count, preview.TotalEstimatedChars, preview.MaxChars))
                {
                    Style = $"font-size: 13px; color: {p.Ink};"
                },
                Btn(p, AppStrings.Get("tutor.memory_clear"), p.Cinnabar, () => OnRequestBulkClearMemory?.Invoke())
            }
        });

        if (preview is not null)
        {
            foreach (var item in preview.Items)
            {
                var statusLabel = item.Included ? AppStrings.Get("tutor.memory_included") : AppStrings.Get("tutor.memory_excluded");
                var border = item.Included ? p.Moss : p.Border;
                col.Children.Add(new Div
                {
                    Style = $"padding: 10px 14px; border-radius: 8px; background-color: {p.Card}; border: 1px solid {border}; display: flex; flex-direction: column; gap: 4px;",
                    Children =
                    {
                        new Text($"[{item.Layer}] · {statusLabel} · {(item.Sensitive ? AppStrings.Get("tutor.memory_sensitive") : AppStrings.Get("tutor.memory_normal"))}")
                        {
                            Style = $"font-size: 11px; font-weight: 600; color: {(item.Included ? p.Moss : p.MutedInk)};"
                        },
                        new Text(item.Content) { Style = $"font-size: 13px; color: {p.Ink};" },
                        new Text(AppStrings.Format("tutor.reason_codes_label", string.Join(", ", item.ReasonCodes))) { Style = $"font-size: 11px; color: {p.MutedInk};" }
                    }
                });
            }
        }

        if (State.PendingBulkClearApproval is { Status: LearnFastDomainConstants.ApprovalStatuses.Pending } clearReq)
        {
            col.Children.Add(BuildApprovalCard(p, clearReq));
        }

        return col;
    }

    private static Node ModePill(ThemePalette p, string text, bool active, Action onClick) => new Div
    {
        Style = $"padding: 4px 10px; border-radius: 6px; cursor: pointer; background-color: {(active ? p.Indigo : p.Paper)}; border: 1px solid {(active ? p.Indigo : p.Border)};",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {(active ? p.Card : p.Ink)};" } }
    };

    private static Node Btn(ThemePalette p, string text, string bg, Action onClick) => new Div
    {
        Style = $"padding: 6px 12px; border-radius: 6px; background-color: {bg}; cursor: pointer;",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {p.Card};" } }
    };
}
