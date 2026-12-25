using System.Text.Json.Serialization;

namespace LearnFast.App.Serialization;

/// <summary>
/// 桌面界面层源生成 JSON 上下文（窗口布局快照、界面偏好等）。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(WindowLayoutSnapshot))]
public sealed partial class AppUiJsonContext : JsonSerializerContext
{
}

/// <summary>窗口尺寸与渲染偏好快照。</summary>
public sealed record WindowLayoutSnapshot(
    int Width,
    int Height,
    bool SoftwareRendering,
    string ThemeMode = "warm_paper");
