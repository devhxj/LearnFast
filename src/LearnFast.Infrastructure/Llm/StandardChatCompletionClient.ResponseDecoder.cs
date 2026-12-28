using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Llm;

public sealed partial class StandardChatCompletionClient
{
    /// <summary>单次响应的解码状态。正文即时返回，累计用量和调用等到整轮正常结束才统一提交。</summary>
    private sealed partial class ResponseDecoder(LlmApiProtocol protocol, string model, ProviderRuntimeMemory memory)
    {
        private sealed class PendingCall
        {
            public string? Id;
            public string? Name;
            public string? Initial;
            public string? Signature;
            public StringBuilder Fragments { get; } = new();
        }

        private readonly SortedDictionary<int, PendingCall> _calls = [];
        private readonly List<AIContent> _texts = [];
        private ChatFinishReason? _finish;
        private UsageDetails? _usage;
        private string? _signature;
        private bool _sentText;

        public ChatResponse ReadResponse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            CheckError(root);
            switch (protocol)
            {
                case LlmApiProtocol.ChatCompletions: ReadChat(root, false); break;
                case LlmApiProtocol.Responses: ReadResponses(root); break;
                case LlmApiProtocol.AnthropicMessages: ReadMessages(root); break;
                case LlmApiProtocol.GoogleGenerateContent: ReadGenerateContent(root); break;
                case LlmApiProtocol.GoogleInteractions: ReadInteractions(root); break;
            }
            Complete(_texts);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, _texts))
                { ModelId = model, FinishReason = _finish, Usage = _usage };
        }

        public ChatResponseUpdate? AcceptEvent(string eventName, string data)
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            CheckError(root);
            var type = String(root, "event_type") ?? String(root, "type") ?? eventName;
            if (type is "error" or "response.failed" or "interaction.failed" or "interaction.cancelled")
                throw new InvalidDataException("模型服务未完成响应。");
            switch (protocol)
            {
                case LlmApiProtocol.ChatCompletions: ReadChat(root, true); break;
                case LlmApiProtocol.Responses: ReadResponsesEvent(type, root); break;
                case LlmApiProtocol.AnthropicMessages: ReadMessagesEvent(type, root); break;
                case LlmApiProtocol.GoogleGenerateContent: ReadGenerateContent(root); break;
                case LlmApiProtocol.GoogleInteractions: ReadInteractionsEvent(type, root); break;
            }
            if (_texts.Count == 0) return null;
            _sentText = true;
            var update = new ChatResponseUpdate(ChatRole.Assistant, _texts.ToList()) { ModelId = model };
            _texts.Clear();
            return update;
        }

        public ChatResponseUpdate FinishStream()
        {
            var content = new List<AIContent>();
            if (_usage is not null) content.Add(new UsageContent(_usage));
            Complete(content);
            return new ChatResponseUpdate(ChatRole.Assistant, content) { ModelId = model, FinishReason = _finish };
        }

        private void Complete(List<AIContent> target)
        {
            // 拿到一个完整的 JSON 片段也不等于整轮正常完成。断流、截断或被服务拦截时，
            // 即使此前某一项已拼完，也不允许下发同一轮里的任何工具。
            _finish ??= ChatFinishReason.Length;
            if (_finish != ChatFinishReason.Stop && _finish != ChatFinishReason.ToolCalls) return;
            if (_calls.Count == 0) return;
            if (_chatTrace.Length > 0) _calls.First().Value.Signature = _chatTrace.ToString();
            var ready = new List<(FunctionCallContent Call, string? Signature)>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var pending in _calls.Values)
                {
                    var arguments = pending.Fragments.Length > 0 ? pending.Fragments.ToString() : pending.Initial;
                    if (string.IsNullOrWhiteSpace(pending.Id) || string.IsNullOrWhiteSpace(pending.Name)
                        || !seen.Add(pending.Id) || string.IsNullOrWhiteSpace(arguments))
                        throw new InvalidDataException("工具调用缺少必要字段或编号重复。");
                    ready.Add((new FunctionCallContent(pending.Id, pending.Name, ParseJsonObjectToDict(arguments)), pending.Signature));
                }
            }
            catch (Exception e) when (e is InvalidDataException or JsonException)
            {
                _finish = ChatFinishReason.Length;
                return;
            }
            foreach (var (call, signature) in ready)
            {
                if (!string.IsNullOrEmpty(signature)) memory.SaveSignedReasoning(call.CallId, signature);
                target.Add(call);
            }
            _finish = ChatFinishReason.ToolCalls;
        }

        private void Finish(ChatFinishReason reason)
        {
            if (_finish != ChatFinishReason.Length && _finish != ChatFinishReason.ContentFilter) _finish = reason;
        }

        private void Text(string? value)
        {
            if (!string.IsNullOrEmpty(value)) _texts.Add(new TextContent(value));
        }

        private PendingCall Call(int index)
        {
            if (!_calls.TryGetValue(index, out var call))
                _calls.Add(index, call = new PendingCall { Signature = TakeSignature() });
            return call;
        }

        private string? TakeSignature()
        {
            var signature = _signature;
            _signature = null;
            return signature;
        }

        private static void CheckError(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                throw new InvalidDataException("模型服务返回了错误。");
        }

        private static string? String(JsonElement item, string key) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;

        private static long? Count(JsonElement item, string key) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number &&
            v.TryGetInt64(out var n) && n >= 0 ? n : null;

        private static int Index(JsonElement root, string key = "index") => checked((int)(Count(root, key) ?? 0));

        private static string? Arguments(JsonElement item, string key) =>
            item.TryGetProperty(key, out var args) ? args.ValueKind == JsonValueKind.String ? args.GetString() : args.GetRawText() : null;
    }
}
