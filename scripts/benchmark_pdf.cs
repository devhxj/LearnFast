#:property PublishAot=false
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Linux 离线读取基准。最后一个参数是待验收包，之前的包只用来比较文字准确率和逐页图像，不读取课程库和个人文件。
if (!OperatingSystem.IsLinux() || args.Length == 0)
{
    Console.Error.WriteLine("dotnet run --file scripts/benchmark_pdf.cs -- <LearnFast> [<LearnFast> ...]");
    return 2;
}

const int count = 200;
var temp = Directory.CreateTempSubdirectory("lf-pdf-");
try
{
    var pdf = Path.Combine(temp.FullName, "数学 讲义.pdf");
    File.WriteAllBytes(pdf, BuildPdf(count));
    Console.WriteLine($"PDF {count} pages, 150 dpi, SHA-256 {Digest(pdf)}");
    string? first = null;
    foreach (var program in args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var ct = timeout.Token;
        var stage = temp.CreateSubdirectory(Guid.NewGuid().ToString("N")).FullName;
        var payload = JsonSerializer.Serialize(new { source_file_path = pdf, source_kind = "pdf", staging_dir = stage,
            pdf_dpi = 150, enable_ocr = false, render_pdf_images = true });
        var request = JsonSerializer.Serialize(new { job_id = "pdf", kind = "ingest_source", payload });
        var start = new ProcessStartInfo(Path.GetFullPath(program))
        {
            ArgumentList = { "--ingest-worker" }, UseShellExecute = false,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        var watch = Stopwatch.StartNew();
        using var worker = Process.Start(start) ?? throw new InvalidOperationException(program);
        try
        {
            var error = worker.StandardError.ReadToEndAsync(ct);
            await worker.StandardInput.WriteLineAsync(request.AsMemory(), ct);
            worker.StandardInput.Close();
            var peak = 0L;
            var pages = 0;
            string? result = null;
            while (await worker.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                using var message = JsonDocument.Parse(line);
                var frame = message.RootElement;
                switch (frame.GetProperty("kind").GetString())
                {
                    case "error": throw new InvalidDataException(line);
                    case "progress":
                        if (frame.GetProperty("current_page").GetInt32() != ++pages) throw new InvalidDataException(line);
                        worker.Refresh();
                        if (!worker.HasExited) peak = Math.Max(peak, worker.PeakWorkingSet64);
                        break;
                    case "result": result = frame.GetProperty("message").GetString(); break;
                }
            }
            await worker.WaitForExitAsync(ct);
            watch.Stop();
            if (worker.ExitCode != 0 || result is null || pages != count) throw new InvalidDataException(await error);
            using var doc = JsonDocument.Parse(result);
            var output = doc.RootElement.GetProperty("pages");
            if (output.GetArrayLength() != count) throw new InvalidDataException(result);
            var signature = new StringBuilder();
            var matching = 0;
            for (var i = 1; i <= count; i++)
            {
                var page = output[i - 1];
                var expected = $"Reference angles exercise {i:D3}";
                var image = $"page-{i:D4}.png";
                if (page.GetProperty("text").GetString() == expected) matching++;
                if (page.GetProperty("page_number").GetInt32() != i ||
                    page.GetProperty("image_path").GetString() != image || page.GetProperty("status").GetString() != "pending_check")
                    throw new InvalidDataException(page.ToString());
                signature.Append(Digest(Path.Combine(stage, image)));
            }
            var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(signature.ToString())));
            Console.WriteLine($"{program} · {pages}/{count} · exact text {matching}/{count} · {watch.Elapsed.TotalSeconds:F2} s · peak RSS {peak / 1048576.0:F2} MiB · PNG SHA-256 {hash}");
            first ??= hash;
            if (hash != first) throw new InvalidDataException("两次读取的逐页 PNG 数据不一致。");
            if (program == args[^1] && matching != count) throw new InvalidDataException("待验收包提取的正文与输入不一致。");
        }
        finally
        {
            if (!worker.HasExited) { worker.Kill(entireProcessTree: true); await worker.WaitForExitAsync(); }
        }
    }
}
finally { temp.Delete(recursive: true); }
return 0;

static string Digest(string file)
{
    using var stream = File.OpenRead(file);
    return Convert.ToHexStringLower(SHA256.HashData(stream));
}

static byte[] BuildPdf(int pages)
{
    var text = new StringBuilder("%PDF-1.4\n");
    var offsets = new List<int> { 0 };
    void Object(string body)
    {
        offsets.Add(text.Length);
        text.Append($"{offsets.Count - 1} 0 obj\n{body}\nendobj\n");
    }
    Object("<< /Type /Catalog /Pages 2 0 R >>");
    var kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{4 + i * 2} 0 R"));
    Object($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>");
    Object("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
    for (var i = 0; i < pages; i++)
    {
        Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>");
        var content = $"BT /F1 18 Tf 72 620 Td (Reference angles exercise {i + 1:D3}) Tj ET";
        Object($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
    }
    var xref = text.Length;
    text.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
    foreach (var offset in offsets.Skip(1)) text.Append($"{offset:D10} 00000 n \n");
    text.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    return Encoding.ASCII.GetBytes(text.ToString());
}
