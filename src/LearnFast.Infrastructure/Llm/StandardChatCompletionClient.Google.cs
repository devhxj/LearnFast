using System.Text.Json;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Llm;

public sealed partial class StandardChatCompletionClient
{
    /// <summary>
    /// Interactions 的无状态历史是有类型的步骤。函数调用、返回值和模型输出是不同步骤，
    /// 合并成单段文本会丢失调用链和原始信任边界。
    /// </summary>
    private static void WriteGoogleInteractionsBody(Utf8JsonWriter w, string model, IReadOnlyList<ChatMessage> messages,
        ChatOptions? options, bool stream, ProviderRuntimeMemory? memory)
    {
        w.WriteStartObject();
        w.WriteString("model", model);
        w.WriteBoolean("stream", stream);
        w.WriteBoolean("store", false);
        var system = string.Join("\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        if (!string.IsNullOrEmpty(system)) w.WriteString("system_instruction", system);

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        w.WriteStartArray("input");
        foreach (var message in messages.Where(m => m.Role != ChatRole.System))
        {
            foreach (var part in message.Contents)
            {
                if (part is TextContent { Text.Length: > 0 } text)
                {
                    w.WriteStartObject();
                    w.WriteString("type", message.Role == ChatRole.Assistant ? "model_output" : "user_input");
                    w.WriteStartArray("content");
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", text.Text);
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                else if (part is FunctionCallContent call)
                {
                    names[call.CallId] = call.Name;
                    if (memory?.TryGetSignedReasoning(call.CallId, out var signature) == true)
                    {
                        w.WriteStartObject();
                        w.WriteString("type", "thought");
                        w.WriteString("signature", signature);
                        w.WriteEndObject();
                    }
                    w.WriteStartObject();
                    w.WriteString("type", "function_call");
                    w.WriteString("name", call.Name);
                    w.WriteString("id", call.CallId);
                    w.WritePropertyName("arguments");
                    WriteRawJsonObject(w, SerializeArgumentsJson(call.Arguments));
                    w.WriteEndObject();
                }
                else if (part is FunctionResultContent result)
                {
                    w.WriteStartObject();
                    w.WriteString("type", "function_result");
                    w.WriteString("call_id", result.CallId);
                    w.WriteString("name", FunctionName(names, result));
                    w.WriteString("result", result.Result?.ToString() ?? string.Empty);
                    w.WriteEndObject();
                }
            }
        }
        w.WriteEndArray();
        WriteFunctionDeclarations(w, options);
        if (options?.MaxOutputTokens is { } maxTok)
        {
            w.WriteStartObject("generation_config");
            w.WriteNumber("max_output_tokens", maxTok);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    /// <summary>GenerateContent 的签名属于原始 Part。工具名从同一段对话中对应的调用读取，不能用调用编号代替。</summary>
    private static void WriteGoogleGenerateContentBody(Utf8JsonWriter w, IReadOnlyList<ChatMessage> messages,
        ChatOptions? options, ProviderRuntimeMemory? memory)
    {
        w.WriteStartObject();
        var sys = string.Join("\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        if (!string.IsNullOrEmpty(sys))
        {
            w.WriteStartObject("systemInstruction");
            w.WriteStartArray("parts");
            w.WriteStartObject();
            w.WriteString("text", sys);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        }

        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        w.WriteStartArray("contents");
        foreach (var msg in messages.Where(m => m.Role != ChatRole.System))
        {
            w.WriteStartObject();
            w.WriteString("role", msg.Role == ChatRole.Assistant ? "model" : "user");
            w.WriteStartArray("parts");
            foreach (var part in msg.Contents)
            {
                if (part is TextContent { Text.Length: > 0 } text)
                {
                    w.WriteStartObject();
                    w.WriteString("text", text.Text);
                    w.WriteEndObject();
                }
                else if (part is FunctionCallContent call)
                {
                    names[call.CallId] = call.Name;
                    w.WriteStartObject();
                    if (memory?.TryGetSignedReasoning(call.CallId, out var signature) == true)
                        w.WriteString("thoughtSignature", signature);
                    w.WriteStartObject("functionCall");
                    if (memory?.HasLocalCallId(call.CallId) != true) w.WriteString("id", call.CallId);
                    w.WriteString("name", call.Name);
                    w.WritePropertyName("args");
                    WriteRawJsonObject(w, SerializeArgumentsJson(call.Arguments));
                    w.WriteEndObject();
                    w.WriteEndObject();
                }
                else if (part is FunctionResultContent result)
                {
                    w.WriteStartObject();
                    w.WriteStartObject("functionResponse");
                    if (memory?.HasLocalCallId(result.CallId) != true) w.WriteString("id", result.CallId);
                    w.WriteString("name", FunctionName(names, result));
                    w.WriteStartObject("response");
                    w.WriteString("content", result.Result?.ToString() ?? string.Empty);
                    w.WriteEndObject();
                    w.WriteEndObject();
                    w.WriteEndObject();
                }
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        WriteFunctionDeclarations(w, options, generateContent: true);
        if (options?.MaxOutputTokens is { } maxTok)
        {
            w.WriteStartObject("generationConfig");
            w.WriteNumber("maxOutputTokens", maxTok);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }

    private static string FunctionName(Dictionary<string, string> names, FunctionResultContent result) =>
        names.TryGetValue(result.CallId, out var name) ? name : throw new InvalidDataException("工具结果缺少匹配的调用。");

    /// <summary>Responses 与 Interactions 使用扁平函数声明，GenerateContent 要求多包一层 functionDeclarations。</summary>
    private static void WriteFunctionDeclarations(Utf8JsonWriter w, ChatOptions? options, bool generateContent = false)
    {
        if (options?.Tools is not { Count: > 0 } tools) return;
        w.WriteStartArray("tools");
        if (generateContent)
        {
            w.WriteStartObject();
            w.WriteStartArray("functionDeclarations");
        }
        foreach (var fn in tools.OfType<AIFunction>())
        {
            w.WriteStartObject();
            if (!generateContent) w.WriteString("type", "function");
            w.WriteString("name", fn.Name);
            w.WriteString("description", fn.Description);
            w.WritePropertyName(generateContent ? "parametersJsonSchema" : "parameters");
            fn.JsonSchema.WriteTo(w);
            w.WriteEndObject();
        }
        if (generateContent)
        {
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
