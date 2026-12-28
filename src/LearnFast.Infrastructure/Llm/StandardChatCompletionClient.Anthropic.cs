using System.Text.Json;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Llm;

public sealed partial class StandardChatCompletionClient
{
    private sealed partial class ResponseDecoder
    {
        private void ReadMessages(JsonElement root)
        {
            if (root.TryGetProperty("content", out var blocks))
            {
                var index = 0;
                foreach (var block in blocks.EnumerateArray()) ReadBlock(index++, block);
            }
            if (String(root, "stop_reason") is { } reason) Finish(MapFinishReason(reason));
            ReadMessagesUsage(root);
        }

        private void ReadBlock(int index, JsonElement block)
        {
            switch (String(block, "type"))
            {
                case "text": Text(String(block, "text")); break;
                case "tool_use":
                    var call = Call(index);
                    call.Id = String(block, "id");
                    call.Name = String(block, "name");
                    call.Initial = Arguments(block, "input");
                    break;
            }
        }

        private void ReadMessagesEvent(string type, JsonElement root)
        {
            switch (type)
            {
                case "message_start" when root.TryGetProperty("message", out var message):
                    ReadMessagesUsage(message);
                    break;
                case "content_block_start" when root.TryGetProperty("content_block", out var block):
                    ReadBlock(Index(root), block);
                    break;
                case "content_block_delta" when root.TryGetProperty("delta", out var delta):
                    if (String(delta, "type") == "text_delta") Text(String(delta, "text"));
                    if (String(delta, "partial_json") is { } json) Call(Index(root)).Fragments.Append(json);
                    break;
                case "message_delta":
                    if (root.TryGetProperty("delta", out var end) && String(end, "stop_reason") is { } reason)
                        Finish(MapFinishReason(reason));
                    ReadMessagesUsage(root);
                    break;
            }
        }

        private void ReadMessagesUsage(JsonElement root)
        {
            if (!root.TryGetProperty("usage", out var usage)) return;
            // Messages 的普通输入不含缓存读写。转换成预算账本的“输入总量，其中包含缓存命中”。
            // message_delta 中的输出是累计数，不能将其和 message_start 的输出相加。
            _usage ??= new UsageDetails();
            if (Count(usage, "input_tokens") is { } input)
            {
                _usage.CachedInputTokenCount = Count(usage, "cache_read_input_tokens") ?? _usage.CachedInputTokenCount;
                _usage.InputTokenCount = checked(input + (_usage.CachedInputTokenCount ?? 0) + (Count(usage, "cache_creation_input_tokens") ?? 0));
            }
            _usage.OutputTokenCount = Count(usage, "output_tokens") ?? _usage.OutputTokenCount;
        }
    }
}
