using System.Text.Json;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Llm;

public sealed partial class StandardChatCompletionClient
{
    private sealed partial class ResponseDecoder
    {
        private int? _thoughtIndex;

        private void ReadGenerateContent(JsonElement root)
        {
            if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
            {
                var candidate = candidates[0];
                if (String(candidate, "finishReason") is { } reason)
                    Finish(reason == "STOP" ? ChatFinishReason.Stop :
                        reason == "MAX_TOKENS" ? ChatFinishReason.Length : ChatFinishReason.ContentFilter);
                if (candidate.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
                {
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True) continue;
                        if (part.TryGetProperty("functionCall", out var fn))
                        {
                            var call = Call(_calls.Count);
                            call.Id = String(fn, "id") ?? memory.NewLocalCallId();
                            call.Name = String(fn, "name");
                            call.Initial = Arguments(fn, "args") ?? "{}";
                            call.Signature = String(part, "thoughtSignature");
                        }
                        else Text(String(part, "text"));
                    }
                }
            }
            if (root.TryGetProperty("promptFeedback", out var feedback) && String(feedback, "blockReason") is not null)
                Finish(ChatFinishReason.ContentFilter);
            if (root.TryGetProperty("usageMetadata", out var usage))
            {
                _usage = new UsageDetails
                {
                    InputTokenCount = Count(usage, "promptTokenCount"),
                    OutputTokenCount = checked(Count(usage, "candidatesTokenCount") + (Count(usage, "thoughtsTokenCount") ?? 0)),
                    CachedInputTokenCount = Count(usage, "cachedContentTokenCount")
                };
            }
        }

        private void ReadInteractions(JsonElement root)
        {
            switch (String(root, "status"))
            {
                case "completed":
                case "requires_action":
                    Finish(ChatFinishReason.Stop);
                    break;
                case "incomplete":
                case "budget_exceeded":
                case "requires_continuation":
                    Finish(ChatFinishReason.Length);
                    break;
                case "failed":
                case "cancelled":
                    throw new InvalidDataException("模型请求未完成。");
            }
            if (root.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
            {
                var index = 0;
                foreach (var step in steps.EnumerateArray()) ReadStep(step, index++, !_sentText);
            }
            if (!_sentText && _texts.Count == 0) Text(String(root, "output_text"));
            if (root.TryGetProperty("usage", out var usage))
            {
                _usage = new UsageDetails
                {
                    InputTokenCount = Count(usage, "total_input_tokens"),
                    OutputTokenCount = Count(usage, "total_output_tokens"),
                    CachedInputTokenCount = Count(usage, "total_cached_tokens")
                };
            }
        }

        private void ReadStep(JsonElement step, int index, bool includeText)
        {
            switch (String(step, "type"))
            {
                case "thought":
                    _thoughtIndex = index;
                    _signature = String(step, "signature");
                    break;
                case "function_call":
                    var call = Call(index);
                    call.Id = String(step, "id") ?? call.Id;
                    call.Name = String(step, "name") ?? call.Name;
                    call.Initial = Arguments(step, "arguments") ?? call.Initial;
                    call.Signature ??= TakeSignature();
                    break;
                case "model_output" when includeText && step.TryGetProperty("content", out var parts):
                    foreach (var part in parts.EnumerateArray())
                        if (String(part, "type") == "text") Text(String(part, "text"));
                    break;
            }
        }

        private void ReadInteractionsEvent(string type, JsonElement root)
        {
            switch (type)
            {
                case "step.start" when root.TryGetProperty("step", out var step):
                    ReadStep(step, Index(root), true);
                    break;
                case "step.delta" when root.TryGetProperty("delta", out var delta):
                    var index = Index(root);
                    switch (String(delta, "type"))
                    {
                        case "text" when index != _thoughtIndex: Text(String(delta, "text")); break;
                        case "thought_signature": _signature = String(delta, "signature"); break;
                        case "arguments_delta": Call(index).Fragments.Append(String(delta, "arguments")); break;
                    }
                    break;
                case "interaction.completed" when root.TryGetProperty("interaction", out var result):
                    ReadInteractions(result);
                    break;
            }
        }
    }
}
