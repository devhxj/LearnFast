using System.Text.RegularExpressions;

// NativeAOT 发布产物存在性与零告警断言脚本（G1 / Release Gate 雏形）。
// 用法：dotnet run --file scripts/verify_publish.cs -- <publishDir> [publishLogPath]
if (args.Length < 1)
{
    Console.Error.WriteLine("用法: dotnet run --file scripts/verify_publish.cs -- <publishDir> [publishLogPath]");
    return 2;
}

var publishDir = Path.GetFullPath(args[0]);
var logPath = args.Length >= 2 ? Path.GetFullPath(args[1]) : null;
var errors = new List<string>();

if (!Directory.Exists(publishDir))
{
    Console.Error.WriteLine($"[verify] 发布目录不存在: {publishDir}");
    return 1;
}

var requiredFiles = new[] { "LearnFast.exe", "e_sqlite3.dll", "vec0.dll", "pdfium.dll", "onnxruntime.dll" };
var forbiddenFiles = new[] { "LearnFast.App.dll", "LearnFast.dll", "coreclr.dll", "hostfxr.dll" };

foreach (var file in requiredFiles)
{
    var path = Path.Combine(publishDir, file);
    if (!File.Exists(path))
    {
        errors.Add($"缺少必需产物: {file}");
    }
    else
    {
        var sizeMb = new FileInfo(path).Length / 1024.0 / 1024.0;
        Console.WriteLine($"[verify] OK 存在 {file} ({sizeMb:F2} MB)");
    }
}

foreach (var file in forbiddenFiles)
{
    if (File.Exists(Path.Combine(publishDir, file)))
    {
        errors.Add($"检测到非 NativeAOT 黑名单产物: {file}");
    }
}

foreach (var enc in Directory.EnumerateFiles(publishDir, "*.enc", SearchOption.AllDirectories))
{
    errors.Add($"发布目录不得包含加密配置或密钥文件: {Path.GetRelativePath(publishDir, enc)}");
}

if (logPath is not null)
{
    if (!File.Exists(logPath))
    {
        errors.Add($"未找到发布日志: {logPath}");
    }
    else
    {
        var logText = File.ReadAllText(logPath);
        var aotMatches = Regex.Matches(logText, @"\b(?:warning|error)\s+(?:IL[23]\d{3}|NU\d{4}|CS\d{4}|MAAI\d{3})\b", RegexOptions.IgnoreCase);
        if (aotMatches.Count > 0)
        {
            errors.Add($"发布日志包含 {aotMatches.Count} 条告警/错误诊断: {string.Join(", ", aotMatches.Select(m => m.Value).Distinct())}");
        }
        else
        {
            Console.WriteLine("[verify] OK 发布日志无 IL/NU/CS/MAAI 告警或错误。");
        }
    }
}

if (errors.Count > 0)
{
    foreach (var err in errors)
    {
        Console.Error.WriteLine($"[verify] FAIL: {err}");
    }

    return 1;
}

Console.WriteLine("[verify] PASS: NativeAOT 产物与告警断言全部通过（注：原生库、模型权重与第三方许可全文待 Batch B–D / M1.7 接入）。");
return 0;
