using System.Buffers;
using System.Globalization;
using System.Text.RegularExpressions;
using AwA.Arc;
using AwAUI.UI;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>按钮语义等级：兼顾诗意水彩层次与操作克制。</summary>
public enum UiButtonVariant
{
    Primary,
    Success,
    Secondary,
    Ghost,
    TintInfo,
    TintSuccess,
    TintWarning,
    TintDanger
}

/// <summary>语义色调（用于徽章、指标图标、状态条与提示横幅）。</summary>
public enum UiTone
{
    Neutral,
    Info,
    Success,
    Warning,
    Danger,
    Creative
}

/// <summary>分段控制器单个选项。</summary>
public sealed record UiSegmentItem(string Label, bool Active, Action OnClick);

/// <summary>等宽指标项（以无框水墨细线指标带呈现，告别生硬四方块仪表盘）。</summary>
public sealed record UiMetricItem(
    string Label,
    string Value,
    UiTone Tone = UiTone.Info,
    string? Caption = null,
    UiIconKind? Icon = null);

/// <summary>
/// 全仓复用的「画中浮墨 · 无框诗卷」高对齐基础原语：
/// 严苛守住 8px 网格与控件等高尺度，同时弱化一切生硬边框与方块隔阂，
/// 以半透明宣纸薄纱、水墨细线分割与 AwA.Arc 物理弹簧微交互让控件有机融入全屏水印木刻画卷。
/// </summary>
public static partial class UiPrimitives
{
    private static readonly SearchValues<char> LatexDisplayTriggerChars = SearchValues.Create(@"\^{}");
    /// <summary>渲染统一高度、严格垂直居中且自带 AwA.Arc 弹簧悬停/按压反馈的按钮。</summary>
    public static Node Button(
        ThemePalette p,
        AdaptiveLayoutProfile layout,
        string label,
        UiButtonVariant variant,
        Action onClick,
        bool compact = false,
        bool fullWidth = false,
        bool enabled = true,
        UiIconKind? icon = null,
        bool iconOnly = false,
        bool wrapLabel = false)
    {
        var (bg, border, fg, shadow) = variant switch
        {
            UiButtonVariant.Primary => (p.Indigo, "transparent", p.TextOnAccent, p.ShadowButtonPrimary),
            UiButtonVariant.Success => (p.SuccessButtonBg, "transparent", p.TextOnAccent, p.ShadowButtonSuccess),
            UiButtonVariant.Secondary => (p.CardGlass, p.BorderSoft, p.Ink, "none"),
            UiButtonVariant.Ghost => ("transparent", "transparent", p.MutedInk, "none"),
            UiButtonVariant.TintInfo => (SoftHexBorder(p.Indigo, p.IsDark ? 0.22 : 0.12), SoftHexBorder(p.Indigo, 0.28), p.Indigo, "none"),
            UiButtonVariant.TintSuccess => (SoftHexBorder(p.Moss, p.IsDark ? 0.22 : 0.12), SoftHexBorder(p.Moss, 0.28), p.MossText, "none"),
            UiButtonVariant.TintWarning => (SoftHexBorder(p.Ochre, p.IsDark ? 0.22 : 0.13), SoftHexBorder(p.Ochre, 0.30), p.OchreText, "none"),
            UiButtonVariant.TintDanger => (SoftHexBorder(p.Cinnabar, p.IsDark ? 0.22 : 0.12), SoftHexBorder(p.Cinnabar, 0.28), p.CinnabarText, "none"),
            _ => (p.CardGlass, p.BorderSoft, p.Ink, "none")
        };

        if (!enabled)
        {
            bg = p.SurfaceSubtleGlass;
            border = p.BorderSoft;
            fg = p.MutedInk;
            shadow = "none";
        }

        var radius = compact ? UiDesignTokens.RadiusPill : UiDesignTokens.RadiusSm + 8;
        var fontSize = compact ? UiDesignTokens.FontSizeCaption : 13;
        var fontWeight = variant is UiButtonVariant.Primary or UiButtonVariant.Success ? "600" : "500";
        var widthRule = fullWidth ? "width: 100%;" : "align-self: flex-start;";
        var cursor = enabled ? "pointer" : "default";
        var shadowRule = shadow == "none" ? string.Empty : $"box-shadow: {shadow};";

        // 框架的 Button 同时处理键盘激活和无障碍调用。仅为 Div 指定 button 角色仍无法用键盘操作。
        var btn = new Button
        {
            AriaLabel = label, Disabled = !enabled,
            Class = enabled ? "lf-btn" : "lf-btn lf-btn-disabled",
            Style = $"{ResponsiveLayoutStyle.ButtonMetrics(layout, compact, wrapLabel)} {widthRule} border-radius: {radius}px; background-color: {bg}; border: 1px solid {border}; {shadowRule} cursor: {cursor};",
            // 可点击整行也可能包含按钮。先截断冒泡，避免一次点击同时执行按钮和外层行的动作。
            OnClick = enabled ? ev => { ev.StopPropagation(); onClick(); } : null
        };

        if (icon is { } kind)
        {
            btn.Children.Add(WatercolorIllustrations.Icon(kind, fg, fg, compact ? 14 : 16));
        }

        // 窄窗口仍保留本地化名称，供辅助技术与悬停提示使用。
        if (iconOnly && icon.HasValue)
        {
            btn.Attributes.Add("title", label);
            return btn;
        }

        var textFlow = wrapLabel ? "white-space:normal; flex-shrink:1; min-width:0; overflow-wrap:anywhere;" : "white-space:nowrap;";
        btn.Children.Add(new Text(label)
        {
            Style = $"font-size: {fontSize}px; font-weight: {fontWeight}; color: {fg}; {textFlow}"
        });

        return btn;
    }

    /// <summary>渲染极轻透水墨胶囊分段控制器，融于画布之上且选中态清澈唯一。</summary>
    public static Node SegmentedControl(
        ThemePalette p,
        AdaptiveLayoutProfile layout,
        IReadOnlyList<UiSegmentItem> items,
        bool stretch = false)
    {
        var track = new Div
        {
            Style = $"display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 3px; padding: 3px; border-radius: 999px; background-color: {p.SurfaceSubtleGlass}; {p.BackdropBlur(8)} border: 1px solid {p.BorderSoft}; box-sizing: border-box;{(stretch ? " width: 100%;" : " align-self: flex-start;")}"
        };

        foreach (var item in items)
        {
            var bg = item.Active ? p.Indigo : "transparent";
            var fg = item.Active ? p.TextOnAccent : p.Ink;
            var fw = item.Active ? "600" : "500";
            var activeShadow = item.Active ? $"box-shadow: {p.ShadowButtonPrimary};" : string.Empty;
            var choice = new Button
            {
                Class = "lf-seg-item", AriaLabel = item.Label,
                Style = $"{ResponsiveLayoutStyle.PillMetrics(layout)} {(stretch ? "flex: 1;" : string.Empty)} border: none; border-radius: 999px; background-color: {bg}; {activeShadow} cursor: pointer;",
                OnClick = _ => item.OnClick(),
                Children =
                {
                    new Text(item.Label)
                    {
                        Style = $"font-size: {UiDesignTokens.FontSizeCaption}px; font-weight: {fw}; color: {fg}; white-space: nowrap;"
                    }
                }
            };
            choice.Attributes.Add("aria-pressed", item.Active ? "true" : "false");
            track.Children.Add(choice);
        }

        return track;
    }

    /// <summary>渲染统一基线的开阔页面头部（直接浮于水彩晴空/夜幕之上，不加厚重围框）。</summary>
    public static Node PageHeader(
        ThemePalette p,
        AdaptiveLayoutProfile layout,
        string title,
        string? subtitle = null,
        Node? trailing = null,
        UiIconKind? leadingIcon = null,
        UiTone iconTone = UiTone.Info)
    {
        var titleRow = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 11px; min-width: 0;" };
        if (leadingIcon is { } kind)
        {
            var (bg, border, fg) = ResolveToneSurface(p, iconTone);
            titleRow.Children.Add(WatercolorIllustrations.IconBadge(kind, bg, fg, border, boxSizePx: 36, iconSizePx: 19, borderHex: border));
        }

        var textCol = new Div { Style = "display: flex; flex-direction: column; gap: 3px; flex: 1; min-width: 0;" };
        textCol.Children.Add(new Text(title)
        {
            Style = $"font-size: {layout.HeadingFontSizePx}px; font-weight: 700; color: {p.Ink}; line-height: 1.25;"
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            textCol.Children.Add(new Text(subtitle)
            {
                Style = $"font-size: 13px; color: {p.MutedInk}; line-height: 1.4;"
            });
        }

        titleRow.Children.Add(textCol);

        var row = new Div
        {
            Style = layout.IsCompactPhone
                ? "display: flex; flex-direction: column; align-items: stretch; gap: 10px; width: 100%;"
                : "display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 12px; width: 100%;"
        };
        row.Children.Add(titleRow);
        if (trailing is not null)
        {
            row.Children.Add(trailing);
        }

        return row;
    }

    /// <summary>渲染轻透宣纸薄纱分组面（透出画卷韵味，以柔和柔光替代硬边盒子）。</summary>
    public static Node SectionCard(
        ThemePalette p,
        AdaptiveLayoutProfile layout,
        string? title = null,
        string? subtitle = null,
        Node? headerRight = null,
        string? borderColor = null,
        params ReadOnlySpan<Node> children)
    {
        var pad = layout.IsCompactPhone ? 15 : 22;
        var resolvedBorder = string.IsNullOrWhiteSpace(borderColor) ? p.BorderSoft : SoftHexBorder(borderColor, 0.28);
        var card = new Div
        {
            Style = $"padding: {pad}px; border-radius: {UiDesignTokens.RadiusLg + 6}px; background-color: {p.CardGlass}; {p.BackdropBlur(12)} border: 1px solid {resolvedBorder}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: column; gap: 12px; box-sizing: border-box; width: 100%;"
        };

        if (!string.IsNullOrWhiteSpace(title) || headerRight is not null)
        {
            var head = new Div
            {
                Style = "display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 8px; width: 100%;"
            };
            var titleCol = new Div { Style = "display: flex; flex-direction: column; gap: 2px; flex: 1; min-width: 0;" };
            if (!string.IsNullOrWhiteSpace(title))
            {
                titleCol.Children.Add(new Text(title)
                {
                    Style = $"font-size: {UiDesignTokens.FontSizeSection}px; font-weight: 700; color: {p.Ink}; line-height: 1.35;"
                });
            }

            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                titleCol.Children.Add(new Text(subtitle)
                {
                    Style = $"font-size: {UiDesignTokens.FontSizeCaption}px; color: {p.MutedInk}; line-height: 1.4;"
                });
            }

            head.Children.Add(titleCol);
            if (headerRight is not null)
            {
                head.Children.Add(headerRight);
            }

            card.Children.Add(head);
        }

        foreach (var child in children)
        {
            card.Children.Add(child);
        }

        return card;
    }

    /// <summary>渲染单层轻透宣纸薄纱带标题与水墨细线列表。</summary>
    public static Node SectionListCard(
        ThemePalette p,
        AdaptiveLayoutProfile layout,
        string title,
        string? subtitle,
        Node? headerRight,
        IReadOnlyList<Node> rows,
        string? borderColor = null)
    {
        var headPad = layout.IsCompactPhone ? "12px 15px" : "15px 20px";
        var resolvedBorder = string.IsNullOrWhiteSpace(borderColor) ? p.BorderSoft : SoftHexBorder(borderColor, 0.28);
        var box = new Div
        {
            Style = $"border-radius: {UiDesignTokens.RadiusLg + 6}px; background-color: {p.CardGlass}; {p.BackdropBlur(12)} border: 1px solid {resolvedBorder}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: column; width: 100%; box-sizing: border-box; overflow: hidden;"
        };

        var head = new Div
        {
            Style = $"padding: {headPad}; {(rows.Count > 0 ? $"border-bottom: 1px solid {p.DividerSoft};" : string.Empty)} display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 8px; width: 100%; box-sizing: border-box;"
        };
        var titleCol = new Div { Style = "display: flex; flex-direction: column; gap: 2px; flex: 1; min-width: 0;" };
        titleCol.Children.Add(new Text(title)
        {
            Style = $"font-size: {UiDesignTokens.FontSizeSection}px; font-weight: 700; color: {p.Ink}; line-height: 1.35;"
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            titleCol.Children.Add(new Text(subtitle)
            {
                Style = $"font-size: {UiDesignTokens.FontSizeCaption}px; color: {p.MutedInk}; line-height: 1.4;"
            });
        }

        head.Children.Add(titleCol);
        if (headerRight is not null)
        {
            head.Children.Add(headerRight);
        }

        box.Children.Add(head);

        for (var i = 0; i < rows.Count; i++)
        {
            var borderBottom = i < rows.Count - 1 ? $"border-bottom: 1px solid {p.DividerSoft};" : string.Empty;
            box.Children.Add(new Div
            {
                Style = $"{borderBottom} width: 100%; box-sizing: border-box;",
                Children = { rows[i] }
            });
        }

        return box;
    }

    /// <summary>渲染单层轻透薄纱细线列表。</summary>
    public static Node HairlineList(ThemePalette p, IReadOnlyList<Node> rows)
    {
        var box = new Div
        {
            Style = $"border-radius: {UiDesignTokens.RadiusLg + 6}px; background-color: {p.CardGlass}; {p.BackdropBlur(12)} border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: column; width: 100%; box-sizing: border-box; overflow: hidden;"
        };

        for (var i = 0; i < rows.Count; i++)
        {
            var borderBottom = i < rows.Count - 1 ? $"border-bottom: 1px solid {p.DividerSoft};" : string.Empty;
            box.Children.Add(new Div
            {
                Style = $"{borderBottom} width: 100%; box-sizing: border-box;",
                Children = { rows[i] }
            });
        }

        return box;
    }

    /// <summary>渲染无圆角毛刺的柔和语义色条容器。</summary>
    public static Node AccentCallout(string bgColor, string accentColor, string? outerBorderColor, params ReadOnlySpan<Node> contentChildren)
    {
        var borderRule = string.IsNullOrWhiteSpace(outerBorderColor)
            ? string.Empty
            : $"border: 1px solid {SoftHexBorder(outerBorderColor, 0.22)};";
        var content = new Div
        {
            Style = "flex: 1; min-width: 0; padding: 13px 16px; display: flex; flex-direction: column; gap: 6px; box-sizing: border-box;"
        };
        foreach (var child in contentChildren)
        {
            content.Children.Add(child);
        }

        return new Div
        {
            Style = $"display: flex; flex-direction: row; align-items: stretch; border-radius: 13px; background-color: {bgColor}; {borderRule} overflow: hidden; width: 100%; box-sizing: border-box;",
            Children =
            {
                new Div { Style = $"width: 3.5px; flex-shrink: 0; background-color: {accentColor};" },
                content
            }
        };
    }

    /// <summary>
    /// 彻底打破「四个独立白盒子」仪表盘套路：渲染为通栏轻透水墨细线指标带（Open Editorial Metric Ribbon）。
    /// 桌面 4 列由极浅游丝竖线分隔，手机 2×2 自然排布，轻盈浮于水印木刻画卷留白之上，兼顾极高可读性与艺术呼吸感。
    /// </summary>
    public static Node MetricGrid(ThemePalette p, AdaptiveLayoutProfile layout, IReadOnlyList<UiMetricItem> items)
    {
        var cols = layout.IsCompactPhone ? Math.Min(2, items.Count) : Math.Min(Math.Max(1, layout.MetricCardColumns), items.Count);
        var cellPad = layout.IsCompactPhone ? "13px 14px" : "15px 22px";

        var veilMid = p.IsDark ? "rgba(20, 30, 45, 0.44)" : "rgba(252, 251, 246, 0.46)";
        var ribbon = new Div
        {
            Style = $"display: grid; grid-template-columns: repeat({cols}, minmax(0, 1fr)); width: 100%; background-image: linear-gradient(90deg, transparent 0%, {veilMid} 8%, {veilMid} 92%, transparent 100%); {p.BackdropBlur(8)} border-top: 1px solid {p.DividerSoft}; border-bottom: 1px solid {p.DividerSoft}; box-sizing: border-box;"
        };

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var (tintBg, accentBorder, fgColor) = ResolveToneSurface(p, item.Tone);
            var isFirstInRow = (i % cols) == 0;
            var isFirstRow = i < cols;
            var leftDivider = isFirstInRow ? string.Empty : $"border-left: 1px solid {p.DividerSoft};";
            var topDivider = isFirstRow ? string.Empty : $"border-top: 1px solid {p.DividerSoft};";

            var cell = new Div
            {
                Class = "lf-interactive-row",
                Style = $"padding: {cellPad}; {leftDivider} {topDivider} display: flex; flex-direction: row; align-items: center; gap: 13px; box-sizing: border-box;"
            };

            if (item.Icon is { } kind)
            {
                cell.Children.Add(WatercolorIllustrations.IconBadge(kind, tintBg, fgColor, accentBorder, boxSizePx: 38, iconSizePx: 20, borderHex: accentBorder));
            }

            var valueBlock = new Div { Style = "display: flex; flex-direction: column; gap: 2px; min-width: 0;" };
            valueBlock.Children.Add(new Text(item.Value)
            {
                Style = $"font-size: {(layout.IsCompactPhone ? 20 : 24)}px; font-weight: 700; color: {p.Ink}; font-variant-numeric: tabular-nums; line-height: 1.18;"
            });
            valueBlock.Children.Add(new Text(item.Label)
            {
                Style = $"font-size: {UiDesignTokens.FontSizeCaption}px; font-weight: 500; color: {p.MutedInk};"
            });

            cell.Children.Add(valueBlock);
            ribbon.Children.Add(cell);
        }

        return ribbon;
    }

    /// <summary>渲染严格等宽的 CSS Grid 多列容器。</summary>
    public static Node EqualGrid(int columns, int gapPx, IReadOnlyList<Node> items)
    {
        var safeCols = Math.Max(1, columns);
        var grid = new Div
        {
            Style = $"display: grid; grid-template-columns: repeat({safeCols}, minmax(0, 1fr)); gap: {gapPx}px; width: 100%; box-sizing: border-box;"
        };
        foreach (var item in items)
        {
            grid.Children.Add(item);
        }

        return grid;
    }

    /// <summary>今日页和课程总览使用同一份计划的本地考试日期与剩余天数。</summary>
    internal static Node ExamCountdown(ThemePalette p, ExamCountdownPayload exam)
    {
        var date = exam.DaysLeft == 0 ? AppStrings.Format("today.exam_now", exam.Title)
            : AppStrings.Format("today.exam_days", exam.Title, exam.DaysLeft);
        return Badge(p, $"{date} · {exam.LocalDate}", exam.DaysLeft <= 2 ? UiTone.Warning : UiTone.Info);
    }

    /// <summary>渲染极简柔和的水墨微光胶囊徽章。</summary>
    public static Node Badge(ThemePalette p, string text, UiTone tone = UiTone.Neutral, bool centered = false)
    {
        var (bg, border, fg) = ResolveToneSurface(p, tone);
        var alignRule = centered ? "align-self: center;" : "align-self: flex-start;";
        return new Div
        {
            Class = "lf-pill-chip",
            Style = $"height: 25px; padding: 0 10px; border-radius: {UiDesignTokens.RadiusPill}px; background-color: {bg}; border: 1px solid {SoftHexBorder(border, 0.28)}; display: flex; align-items: center; justify-content: center; flex-shrink: 0; {alignRule} box-sizing: border-box;",
            Children =
            {
                new Text(text)
                {
                    Style = $"font-size: {UiDesignTokens.FontSizeMeta}px; font-weight: 600; color: {fg}; white-space: nowrap;"
                }
            }
        };
    }

    /// <summary>渲染左侧柔光语义竖线的提示横幅。</summary>
    public static Node AlertBanner(ThemePalette p, string text, UiTone tone = UiTone.Info)
    {
        var (bg, border, fg) = ResolveToneSurface(p, tone);
        return AccentCallout(
            bg,
            border,
            p.Border,
            new Text(text)
            {
                Style = $"font-size: 13px; color: {(tone == UiTone.Neutral ? p.Ink : fg)}; line-height: 1.45;"
            });
    }

    /// <summary>渲染去框化的诗意空状态区（与水彩晴空/夜幕自然相融）。</summary>
    public static Node EmptyPanel(
        ThemePalette p,
        AdaptiveLayoutProfile layout,
        ArcMotionLevel decoration,
        string title,
        string desc,
        string primaryCtaLabel,
        Action onPrimaryCta,
        params ReadOnlySpan<Node> extraActions)
    {
        var pad = layout.IsCompactPhone ? 18 : 26;
        var actions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px; margin-top: 4px;" };
        actions.Children.Add(Button(p, layout, primaryCtaLabel, UiButtonVariant.Success, onPrimaryCta, icon: UiIconKind.Play));
        foreach (var extra in extraActions)
        {
            actions.Children.Add(extra);
        }

        var textCol = new Div
        {
            Style = "flex: 1; min-width: 200px; display: flex; flex-direction: column; gap: 8px;",
            Children =
            {
                new Text(title) { Style = $"font-size: {(layout.IsCompactPhone ? 18 : 21)}px; font-weight: 700; color: {p.Ink}; line-height: 1.3;" },
                new Text(desc) { Style = $"font-size: {UiDesignTokens.FontSizeBody}px; color: {p.MutedInk}; line-height: 1.55;" },
                actions
            }
        };

        return new Div
        {
            Style = $"padding: {pad}px; border-radius: {UiDesignTokens.RadiusLg + 8}px; background-color: {p.VellumVeil}; background-image: {p.HeroGradient}; {p.BackdropBlur(10)} border-top: 1px solid {p.DividerSoft}; border-bottom: 1px solid {p.DividerSoft}; display: flex; flex-direction: {(layout.IsCompactPhone ? "column" : "row")}; align-items: {(layout.IsCompactPhone ? "flex-start" : "center")}; gap: 22px; width: 100%; box-sizing: border-box;",
            Children =
            {
                new ArcLivingFloat
                {
                    MotionLevel = decoration,
                    Mode = LivingFloatMode.GentleBob,
                    AmplitudePx = 3f,
                    PeriodSeconds = 5.4,
                    Child = WatercolorIllustrations.MorningSunBookArt(p, layout.IsCompactPhone ? 114 : 142, layout.IsCompactPhone ? 76 : 94)
                },
                textCol
            }
        };
    }

    /// <summary>渲染带柔光渐变的纤细水平进度条。</summary>
    public static Node ProgressBar(ThemePalette p, double ratio, string? fillHex = null, int heightPx = 6)
    {
        var clamped = Math.Clamp(double.IsFinite(ratio) ? ratio : 0.0, 0.0, 1.0);
        var pct = (clamped * 100.0).ToString("F1", CultureInfo.InvariantCulture);
        var fill = fillHex ?? p.Indigo;
        return new Div
        {
            Style = $"width: 100%; height: {heightPx}px; border-radius: {UiDesignTokens.RadiusPill}px; background-color: {p.SurfaceSubtleGlass}; overflow: hidden;",
            Children =
            {
                new Div
                {
                    Style = $"width: {pct}%; height: 100%; border-radius: {UiDesignTokens.RadiusPill}px; background: linear-gradient(90deg, {fill} 0%, {p.Ochre} 145%);"
                }
            }
        };
    }

    /// <summary>渲染等高单行设置/操作行（左标签与副描述，右对齐控件组）。</summary>
    public static Node AlignedRow(
        ThemePalette p,
        AdaptiveLayoutProfile layout,
        string title,
        string? description,
        Node rightControl)
    {
        var pad = layout.IsCompactPhone ? "12px 15px" : "15px 20px";
        var left = new Div { Style = "display: flex; flex-direction: column; gap: 3px; flex: 1; min-width: 180px;" };
        left.Children.Add(new Text(title) { Style = $"font-size: 14px; font-weight: 500; color: {p.Ink}; line-height: 1.35;" });
        if (!string.IsNullOrWhiteSpace(description))
        {
            left.Children.Add(new Text(description) { Style = $"font-size: 12px; color: {p.MutedInk}; line-height: 1.45;" });
        }

        return new Div
        {
            Style = $"padding: {pad}; display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 12px; width: 100%; box-sizing: border-box;",
            Children = { left, rightControl }
        };
    }

    /// <summary>清理纯文本节点中的原始 Markdown 粗体/行内代码星号。</summary>
    public static string CleanInlineMarkdown(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cleaned = BoldMarkdownRegex().Replace(raw, "$1");
        cleaned = InlineCodeMarkdownRegex().Replace(cleaned, "$1");
        return cleaned;
    }

    /// <summary>将常见 LaTeX 数学记号美化为直观可读的 Unicode 数学排版，避免向儿童直接裸露反斜杠语法。</summary>
    public static string FormatMathDisplay(string? latex)
    {
        if (string.IsNullOrWhiteSpace(latex))
        {
            return string.Empty;
        }

        var trimmedSpan = latex.AsSpan().Trim();
        // 快路径：纯文本公式不含 \、^、{、} 时跳过全部替换分配。
        if (trimmedSpan.IndexOfAny(LatexDisplayTriggerChars) < 0)
        {
            return trimmedSpan.Length == latex.Length ? latex : trimmedSpan.ToString();
        }

        var s = trimmedSpan.ToString();
        if (s.Contains(@"\frac", StringComparison.Ordinal))
        {
            s = FracRegex().Replace(s, "$1/$2");
        }

        s = s.Replace(@"\sin^2", "sin²", StringComparison.Ordinal)
             .Replace(@"\cos^2", "cos²", StringComparison.Ordinal)
             .Replace(@"\tan^2", "tan²", StringComparison.Ordinal)
             .Replace(@"\sin", "sin", StringComparison.Ordinal)
             .Replace(@"\cos", "cos", StringComparison.Ordinal)
             .Replace(@"\tan", "tan", StringComparison.Ordinal)
             .Replace(@"\theta_r", "θᵣ", StringComparison.Ordinal)
             .Replace(@"\theta", "θ", StringComparison.Ordinal)
             .Replace(@"\alpha", "α", StringComparison.Ordinal)
             .Replace(@"\beta", "β", StringComparison.Ordinal)
             .Replace(@"\pi", "π", StringComparison.Ordinal)
             .Replace(@"^\circ", "°", StringComparison.Ordinal)
             .Replace(@"^2", "²", StringComparison.Ordinal)
             .Replace(@"^3", "³", StringComparison.Ordinal)
             .Replace(@"\le", "≤", StringComparison.Ordinal)
             .Replace(@"\ge", "≥", StringComparison.Ordinal)
             .Replace(@"\times", "×", StringComparison.Ordinal)
             .Replace(@"\cdot", "·", StringComparison.Ordinal)
             .Replace(@"\pm", "±", StringComparison.Ordinal)
             .Replace(@"\sqrt", "√", StringComparison.Ordinal)
             .Replace("{", string.Empty, StringComparison.Ordinal)
             .Replace("}", string.Empty, StringComparison.Ordinal);
        return s;
    }

    /// <summary>将内部英文状态标识符映射为友好的多语言显示标签，避免界面出现程序员黑话。</summary>
    public static string LocalizeStatus(string? rawStatus)
    {
        if (string.IsNullOrWhiteSpace(rawStatus))
        {
            return AppStrings.Get("status.pending");
        }

        var span = rawStatus.AsSpan().Trim();
        if (span.Equals("mastered", StringComparison.OrdinalIgnoreCase)) return AppStrings.Get("status.mastered");
        if (span.Equals("practicing", StringComparison.OrdinalIgnoreCase)) return AppStrings.Get("status.practicing");
        if (span.Equals("learning", StringComparison.OrdinalIgnoreCase)) return AppStrings.Get("status.learning");
        if (span.Equals("ready", StringComparison.OrdinalIgnoreCase)) return AppStrings.Get("status.ready");
        if (span.Equals("completed", StringComparison.OrdinalIgnoreCase)) return AppStrings.Get("status.completed");
        if (span.Equals("running", StringComparison.OrdinalIgnoreCase)) return AppStrings.Get("status.running");
        if (span.Equals("pending", StringComparison.OrdinalIgnoreCase) || span.Equals("queued", StringComparison.OrdinalIgnoreCase)) return AppStrings.Get("status.pending");
        if (span.Equals("draft", StringComparison.OrdinalIgnoreCase)) return AppStrings.Get("status.draft");
        if (span.Equals("failed", StringComparison.OrdinalIgnoreCase)) return AppStrings.Get("status.failed");
        return rawStatus;
    }

    public static (string Bg, string Border, string Fg) ResolveToneSurface(ThemePalette p, UiTone tone) => tone switch
    {
        UiTone.Info => (p.IndigoTint, p.Indigo, p.Indigo),
        UiTone.Success => (p.MossTint, p.Moss, p.MossText),
        UiTone.Warning => (p.OchreTint, p.Ochre, p.OchreText),
        UiTone.Danger => (p.CinnabarTint, p.Cinnabar, p.CinnabarText),
        UiTone.Creative => (p.LavenderTint, p.Lavender, p.LavenderText),
        _ => (p.SurfaceSubtle, p.Border, p.MutedInk)
    };

    /// <summary>将十六进制主题色柔化为半透明描边或薄染面，彻底去除僵硬铁框感。</summary>
    public static string SoftHexBorder(string color, double alpha = 0.30)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            return "transparent";
        }

        var span = color.AsSpan().Trim();
        if (span.IsEmpty || span[0] != '#')
        {
            return span.Length == color.Length ? color : span.ToString();
        }

        var clean = span.TrimStart('#');
        if (clean.Length == 6
            && byte.TryParse(clean[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            && byte.TryParse(clean.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            && byte.TryParse(clean.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return string.Create(CultureInfo.InvariantCulture, $"rgba({r}, {g}, {b}, {alpha:F2})");
        }

        return span.Length == color.Length ? color : span.ToString();
    }

    [GeneratedRegex(@"\*\*([^\*]+)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex BoldMarkdownRegex();

    [GeneratedRegex(@"`([^`]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex InlineCodeMarkdownRegex();

    [GeneratedRegex(@"\\frac\{([^\{\}]+)\}\{([^\{\}]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex FracRegex();
}
