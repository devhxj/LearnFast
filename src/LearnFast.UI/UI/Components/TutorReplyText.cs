using AwAUI.UI;
using LearnFast.App.State;

namespace LearnFast.App.UI.Components;

/// <summary>按请求绑定当前回复。只重绘这一段，输入框、历史消息和学习侧栏保持挂载。</summary>
public sealed partial class TutorReplyText : Component
{
    public required TutorReplyBuffer Reply { get; init; }
    public required string Ink { get; set; }

    protected override void OnMount()
    {
        base.OnMount();
        Reply.Changed += Invalidate;
    }

    protected override void OnUnmount()
    {
        Reply.Changed -= Invalidate;
        base.OnUnmount();
    }

    protected override Node Build() => new Text(Reply.Text is { Length: > 0 } text ? text : "…")
    {
        Style = $"font-size:14px; color:{Ink}; line-height:1.6;"
    };
}
