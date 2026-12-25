using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>父子进程 stdio JSON-Lines 请求帧（<c>--ingest-worker</c>）。</summary>
public sealed record IngestWorkerRequest(string JobId, string Kind, string? Payload = null);

/// <summary>父子进程 stdio JSON-Lines 响应帧。</summary>
public sealed record IngestWorkerResponse(string JobId, string Kind, int CurrentPage = 0, int TotalPages = 0, string? Message = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(IngestWorkerRequest))]
[JsonSerializable(typeof(IngestWorkerResponse))]
public sealed partial class IngestIpcJsonContext : JsonSerializerContext
{
}

/// <summary>
/// <c>--ingest-worker</c> 子进程服务端入口，仅读写 UTF-8 无 BOM 的 stdin/stdout JSON-Lines。
/// </summary>
public static class IngestWorkerHost
{
    public static int Run(TextReader input, TextWriter output)
    {
        while (input.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var req = JsonSerializer.Deserialize(line, IngestIpcJsonContext.Default.IngestWorkerRequest);
            if (req is null)
            {
                continue;
            }

            switch (req.Kind)
            {
                case "hello":
                    Write(output, new IngestWorkerResponse(req.JobId, "result", Message: "ingest-worker:v1"));
                    break;
                case "ping_source":
                    Write(output, new IngestWorkerResponse(req.JobId, "progress", 1, 2, "reading"));
                    Write(output, new IngestWorkerResponse(req.JobId, "result", 2, 2, $"ok:{req.Payload}"));
                    break;
                case "simulate_crash":
                    // 模拟原生 PDFium/OCR 遇到损坏输入导致子进程崩溃退出。
                    return 139;
                case "shutdown":
                    Write(output, new IngestWorkerResponse(req.JobId, "result", Message: "bye"));
                    return 0;
                default:
                    Write(output, new IngestWorkerResponse(req.JobId, "error", Message: $"unknown_kind:{req.Kind}"));
                    break;
            }
        }

        return 0;
    }

    private static void Write(TextWriter output, IngestWorkerResponse response)
    {
        output.WriteLine(JsonSerializer.Serialize(response, IngestIpcJsonContext.Default.IngestWorkerResponse));
        output.Flush();
    }
}

/// <summary>
/// 管理 <c>--ingest-worker</c> 子进程生命周期，保证故障或崩溃只影响当前任务而不拖垮桌面主进程（V7）。
/// </summary>
public sealed class IngestWorkerClient
{
    private readonly string _executablePath;
    private readonly string[] _baseArgs;

    public IngestWorkerClient(string executablePath, params string[] baseArgs)
    {
        _executablePath = executablePath;
        _baseArgs = baseArgs;
    }

    public async Task<(bool Succeeded, IReadOnlyList<IngestWorkerResponse> Responses, int? ExitCode)> RunSingleJobAsync(
        IngestWorkerRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _executablePath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };

        foreach (var arg in _baseArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        psi.ArgumentList.Add("--ingest-worker");

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 --ingest-worker 子进程。");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        var responses = new List<IngestWorkerResponse>();
        var json = JsonSerializer.Serialize(request, IngestIpcJsonContext.Default.IngestWorkerRequest);
        await process.StandardInput.WriteLineAsync(json.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
        await process.StandardInput.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
        process.StandardInput.Close();

        try
        {
            while (await process.StandardOutput.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var resp = JsonSerializer.Deserialize(line, IngestIpcJsonContext.Default.IngestWorkerResponse);
                if (resp is not null)
                {
                    responses.Add(resp);
                }
            }

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var ok = process.ExitCode == 0 && responses.Any(r => r.Kind == "result");
            return (ok, responses, process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程可能已退出。
            }

            return (false, responses, null);
        }
    }
}
