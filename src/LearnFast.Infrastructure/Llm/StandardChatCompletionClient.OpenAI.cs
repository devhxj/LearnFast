using System.Text.Json;
using System.Text;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Llm;

public sealed partial class StandardChatCompletionClient
{
    private sealed partial class ResponseDecoder
    {
        // 部分 Chat Completions 服务要求在同一会话后续请求原样回传此字段。只在内存缓存，不进正文或事件。
        private readonly StringBuilder _chatTrace = new();

        private void ReadChat(JsonElement root, bool streaming)
        {
            _usage = ParseOpenAiUsage(root) ?? _usage;
            if (!root.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0) return;
            var choice = choices[0];
            if (String(choice, "finish_reason") is { } reason)
                Finish(MapFinishReason(reason));
            if (!choice.TryGetProperty(streaming ? "delta" : "message", out var message)) return;
            Text(String(message, "content"));
            _chatTrace.Append(String(message, "reasoning_content"));
            if (!message.TryGetProperty("tool_calls", out var calls) || calls.ValueKind != JsonValueKind.Array) return;
            foreach (var item in calls.EnumerateArray())
            {
                var call = Call(streaming ? Index(item) : _calls.Count);
                call.Id = String(item, "id") ?? call.Id;
                if (item.TryGetProperty("function", out var fn))
                {
                    call.Name += String(fn, "name");
                    call.Fragments.Append(String(fn, "arguments"));
                }
            }
        }

        private void ReadResponses(JsonElement root, string? eventType = null)
        {
            var status = String(root, "status");
            if (status == "incomplete" || eventType == "response.incomplete")
            {
                var filtered = root.TryGetProperty("incomplete_details", out var details) && String(details, "reason") == "content_filter";
                Finish(filtered ? ChatFinishReason.ContentFilter : ChatFinishReason.Length);
            }
            else if (status == "completed" || eventType == "response.completed") Finish(ChatFinishReason.Stop);
            else if (status is "failed" or "cancelled") throw new InvalidDataException("模型请求未完成。");
            _usage = ParseOpenAiUsage(root) ?? _usage;
            if (!root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array) return;
            // 最终对象可能再次携带所有工具和正文。按 output_index 覆盖参数，只在没有增量正文时回填文本。
            var index = 0;
            foreach (var item in output.EnumerateArray())
                ReadOutputItem(item, index++, !_sentText);
        }

        private void ReadOutputItem(JsonElement item, int index, bool includeText)
        {
            switch (String(item, "type"))
            {
                case "reasoning":
                    _signature = String(item, "encrypted_content");
                    break;
                case "function_call":
                    var call = Call(index);
                    call.Signature ??= TakeSignature();
                    call.Id = String(item, "call_id") ?? call.Id;
                    call.Name = String(item, "name") ?? call.Name;
                    if (String(item, "arguments") is { Length: > 0 } args)
                    {
                        call.Initial = args;
                        call.Fragments.Clear();
                    }
                    if (String(item, "status") is "incomplete" or "failed") Finish(ChatFinishReason.Length);
                    break;
                case "message" when includeText && item.TryGetProperty("content", out var parts):
                    foreach (var part in parts.EnumerateArray()) Text(String(part, "text"));
                    break;
            }
        }

        private void ReadResponsesEvent(string type, JsonElement root)
        {
            switch (type)
            {
                case "response.output_text.delta": Text(String(root, "delta")); break;
                case "response.output_item.added":
                case "response.output_item.done":
                    if (root.TryGetProperty("item", out var item))
                        ReadOutputItem(item, Index(root, "output_index"), false);
                    break;
                case "response.function_call_arguments.delta":
                    Call(Index(root, "output_index")).Fragments.Append(String(root, "delta"));
                    break;
                case "response.function_call_arguments.done":
                    var call = Call(Index(root, "output_index"));
                    call.Initial = String(root, "arguments");
                    if (call.Initial is not null) call.Fragments.Clear();
                    break;
                case "response.completed":
                case "response.incomplete":
                    if (root.TryGetProperty("response", out var response)) ReadResponses(response, type);
                    break;
            }
        }
    }
}
