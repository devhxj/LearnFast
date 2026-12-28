using AwAUI;
using AwAUI.Platform;
using AwAUI.Wayland;

namespace LearnFast.App.Platform;

/// <summary>在窗口第一次获得键盘焦点前向 Wayland 合成器注册文本输入对象。</summary>
/// <remarks>
/// AwAUI 0.3.27–0.3.29 在首次 SetClient 时才发出 get_text_input。wlroots 0.19 在窗口已有
/// 焦点时不会为这个迟到的对象补发 enter，导致第一次点击输入框无法启动中文输入法。
/// 在 ConfigureHost 中同步挂接并移除空文档，只触发注册，不抢焦点、不读取实际文本。
/// 上游在映射窗口前创建 text-input-v3 对象后即可移除。
/// </remarks>
internal sealed class WaylandTextInputRegistration : ITextInputClient
{
    public static void Prepare(WindowImpl window)
    {
        if (window is not WaylandWindow || window.TextInput is not { Client: null } method) return;
        var registration = new WaylandTextInputRegistration();
        try { method.SetClient(registration); }
        finally
        {
            if (ReferenceEquals(method.Client, registration)) method.SetClient(null);
        }
    }

    public TextInputOptions Options => new() { IsReadOnly = true };
    public int Length => 0;
    public TextInputRange Selection { get => default; set { } }
    public TextInputRange? Composition => null;
    public string GetText(TextInputRange range) => string.Empty;
    public Rect GetCaretRect() => default;
    public Rect GetTextBounds(TextInputRange range) => default;
    public void SetComposition(string text, TextInputRange selection) { }
    public void Commit(string text) { }
    public void ReplaceRange(TextInputRange range, string text) { }
}
