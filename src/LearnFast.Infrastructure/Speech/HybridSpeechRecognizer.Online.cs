using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Llm;

namespace LearnFast.Infrastructure.Speech;

public sealed partial class HybridSpeechRecognizer
{
    private static string ResolveLanguage(string language, AsrConfigPayload config) =>
        (language == "auto" ? config.Language : language) switch { "zh" => "zh", "en" => "en", _ => "auto" };

    internal static bool OnlineReady(AsrConfigPayload config) =>
        config is { ProviderType: "online", OnlineConsent: true } && !string.IsNullOrWhiteSpace(config.ApiKey)
        && LlmEndpoint.TryValidatePublicHttpsUri(config.Endpoint, out var uri) && uri is { Query.Length: 0, Fragment.Length: 0 };

    private static void EnsureOnlineReady(AsrConfigPayload config)
    {
        if (!OnlineReady(config))
            throw new SpeechUnavailableException("online_asr_not_configured", "在线转写未配置或未获同意。");
    }

    /// <summary>兼容接口以一条完整录音为单位。松键前不发请求，授权变更、取消、空音频时均不上传。</summary>
    private async IAsyncEnumerable<SpeechTranscriptSegment> RecognizeMicrophoneOnlineAsync(
        AsrConfigPayload config, Stream pcm, string language, [EnumeratorCancellation] CancellationToken ct)
    {
        EnsureOnlineReady(config);
        using var recording = new MemoryStream();
        recording.Position = Pcm16Mono.HeaderSize;
        await Pcm16Mono.RecordAsync(pcm, recording, null, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (_configProvider() != config)
            throw new SpeechUnavailableException("online_asr_not_configured", "录音期间配置已变更。");
        if (recording.Length <= Pcm16Mono.HeaderSize) yield break;
        var bytes = checked((int)recording.Length - Pcm16Mono.HeaderSize);
        if (!Pcm16Mono.HasSignal(recording.GetBuffer().AsSpan(Pcm16Mono.HeaderSize, bytes))) yield break;
        recording.Position = 0;
        Pcm16Mono.WriteWaveHeader(recording, bytes);
        recording.Position = 0;
        var result = await UploadAsync(config, recording, "dictation.wav", language, ct).ConfigureAwait(false);
        foreach (var segment in result)
            yield return segment with { EndSeconds = bytes / (double)Pcm16Mono.BytesPerSecond };
    }

    private async Task<IReadOnlyList<SpeechTranscriptSegment>> UploadAsync(
        AsrConfigPayload cfg, Stream audio, string name, string language, CancellationToken cancellationToken)
    {
        var url = LlmEndpoint.BuildEnhancerUri(cfg.Endpoint!, EnhancerEndpointKind.AudioTranscription);
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
        using var form = new MultipartFormDataContent();
        var file = new StreamContent(audio);
        if (Path.GetExtension(name).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", name);
        form.Add(new StringContent(cfg.Model ?? "whisper-1"), "model");
        if (language != "auto") form.Add(new StringContent(language), "language");
        request.Content = form;
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        var root = doc.RootElement;
        if (root.TryGetProperty("segments", out var segments) && segments.ValueKind == JsonValueKind.Array)
        {
            var result = new List<SpeechTranscriptSegment>();
            foreach (var item in segments.EnumerateArray())
            {
                if (!item.TryGetProperty("start", out var start) || !item.TryGetProperty("end", out var end) ||
                    !item.TryGetProperty("text", out var part) || string.IsNullOrWhiteSpace(part.GetString()) ||
                    !start.TryGetDouble(out var from) || !end.TryGetDouble(out var to) || !double.IsFinite(from) ||
                    !double.IsFinite(to) || from < 0 || to <= from) continue;
                result.Add(new SpeechTranscriptSegment(part.GetString()!, true, from, to));
            }
            if (result.Count != 0) return result;
        }
        var text = root.TryGetProperty("text", out var txt) ? txt.GetString() : null;
        return string.IsNullOrWhiteSpace(text) ? [] : [new SpeechTranscriptSegment(text, true)];
    }
}
