using AwA.Arc.Motion;
using AwAUI;
using AwAUI.UI;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// M0 Batch A 最小桌面壳页面（暖纸语义色令牌），用于验证 AwAUI 与 AwA.Arc 在 NativeAOT 下可启动并响应交互。
/// </summary>
public sealed class MainPage : Component
{
    private readonly State<int> _clicks = new(0);

    public bool SoftwareMode { get; init; }

    protected override Node Build()
    {
        var spring = SpringSpec.FromVisual(0.28, 0.15);
        var modeText = SoftwareMode ? "软件渲染 (--software)" : "默认渲染 (GPU 优先，自动回退软件)";

        return new Div
        {
            Style = "display: flex; flex-direction: column; gap: 16px; padding: 32px; background-color: #F5EFE4; color: #2A2823; min-height: 100%;",
            Children =
            {
                new Text("LearnFast · M0 Batch A")
                {
                    Style = "font-size: 26px; font-weight: 600; color: #2A2823;"
                },
                new Text("把原始课件做熟成打开就能学的课程包。")
                {
                    Style = "font-size: 15px; color: #6B655A;"
                },
                new Div
                {
                    Style = "padding: 16px 20px; border-radius: 10px; background-color: #FCF8F0; border: 1px solid #E3DACB; display: flex; flex-direction: column; gap: 8px;",
                    Children =
                    {
                        new Text($"渲染模式：{modeText}")
                        {
                            Style = "font-size: 14px; color: #2E5E78;"
                        },
                        new Text($"Arc 弹簧刚度：{spring.Stiffness:F1} · 阻尼：{spring.Damping:F2}")
                        {
                            Style = "font-size: 13px; color: #6B655A;"
                        },
                        new Div
                        {
                            Style = "margin-top: 8px; padding: 8px 16px; border-radius: 6px; background-color: #2E5E78; color: #FCF8F0; width: 160px; cursor: pointer;",
                            OnClick = _ => _clicks.Value++,
                            Children =
                            {
                                Text.Bind(() => $"交互冒烟点击：{_clicks.Value}")
                            }
                        }
                    }
                }
            }
        };
    }
}
