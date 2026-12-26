using System.Buffers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Tools;

/// <summary>代理工具注册表共享辅助：安全解析静态 Schema、提取载荷、输出规范 JSON 拒绝响应与可取消委托工具。</summary>
internal static class AgentToolHelpers
{
    public static JsonElement ParseClonedSchema(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static string ExtractStringPayload(object? raw) => raw switch
    {
        string s => s,
        JsonElement el when el.ValueKind == JsonValueKind.String => el.GetString() ?? string.Empty,
        JsonElement el => el.GetRawText(),
        _ => raw?.ToString() ?? string.Empty
    };

    public static string ExtractJsonBlock(string text, bool fallbackToBraces)
    {
        var start = text.IndexOf("```json", StringComparison.OrdinalIgnoreCase);
        if (start >= 0)
        {
            start += 7;
            var end = text.IndexOf("```", start, StringComparison.Ordinal);
            if (end > start)
            {
                return text[start..end].Trim();
            }
        }

        if (fallbackToBraces)
        {
            var firstBrace = text.IndexOf('{');
            var lastBrace = text.LastIndexOf('}');
            if (firstBrace >= 0 && lastBrace > firstBrace)
            {
                return text[firstBrace..(lastBrace + 1)];
            }
        }

        return text.Trim();
    }

    /// <summary>使用 <see cref="Utf8JsonWriter"/> 输出严格布尔 <c>false</c> 的工具拒绝载荷（AOT 安全，零反射）。</summary>
    public static string BuildRejectionJson(string flagPropertyName, string code, string message)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteBoolean(flagPropertyName, false);
            writer.WriteString("code", code);
            writer.WriteString("message", message);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    internal sealed class DelegateTool(
        string name,
        string description,
        JsonElement schema,
        string rejectionFlagName,
        Func<AIFunctionArguments, CancellationToken, Task<string>> handler) : AIFunction
    {
        public override string Name => name;
        public override string Description => description;
        public override JsonElement JsonSchema => schema;

        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            try
            {
                return await handler(arguments, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 严禁吞掉取消或超时异常，确保运行控制边界实时生效。
                throw;
            }
            catch (Exception ex)
            {
                return BuildRejectionJson(rejectionFlagName, "tool_error", ex.Message);
            }
        }
    }
}
