using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Reflection.PortableExecutable;
using System.Diagnostics;

// NativeAOT 发布产物存在性与零告警断言脚本（G1 / Release Gate）。
// 用法：dotnet run --file scripts/verify_publish.cs -- <publishDir> [publishLogPath] [--dist]
if (args.Length < 1)
{
    Console.Error.WriteLine("用法: dotnet run --file scripts/verify_publish.cs -- <publishDir> [publishLogPath] [--dist]");
    return 2;
}

var publishDir = Path.GetFullPath(args[0]);
var distMode = args.Any(a => string.Equals(a, "--dist", StringComparison.OrdinalIgnoreCase));
var logPath = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)) is { } lp ? Path.GetFullPath(lp) : null;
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

if (!Directory.EnumerateFiles(publishDir, "git2-*.dll").Any())
{
    errors.Add("缺少 LibGit2Sharp 原生库 git2-*.dll");
}
else
{
    Console.WriteLine("[verify] OK 存在 git2-*.dll");
}

if (distMode)
{
    foreach (var extraReq in new[] { "LICENSE.txt", "NOTICE.txt", "THIRD_PARTY_NOTICES.txt", "SHA256SUMS.txt" })
    {
        if (!File.Exists(Path.Combine(publishDir, extraReq)))
        {
            errors.Add($"分发包缺少必需文件: {extraReq}");
        }
    }

    foreach (var name in new[] { "LearnFast.School.dll", "speech/LearnFast.Media.dll", "speech/LearnFast.SpeechWorker.exe", "speech/sherpa-onnx-c-api.dll", "speech/onnxruntime.dll" })
        if (!File.Exists(Path.Combine(publishDir, name))) errors.Add($"缺少语音组件 {name}");

    var manifest = Path.Combine(publishDir, "SHA256SUMS.txt");
    var expected = File.Exists(manifest) ? File.ReadAllLines(manifest) : [];
    var actual = new List<string>();
    foreach (var file in Directory.EnumerateFiles(publishDir, "*", SearchOption.AllDirectories).Where(f => f != manifest))
    {
        var name = Path.GetRelativePath(publishDir, file).Replace('\\', '/');
        using var stream = File.OpenRead(file);
        actual.Add($"{Convert.ToHexStringLower(SHA256.HashData(stream))}  {name}");
        if (Path.GetExtension(file).ToLowerInvariant() is not (".dll" or ".exe")) continue;
        stream.Position = 0;
        using var reader = new PEReader(stream);
        if (reader.PEHeaders.CoffHeader.Machine != Machine.Amd64 || reader.HasMetadata || forbiddenFiles.Contains(Path.GetFileName(file), StringComparer.OrdinalIgnoreCase))
            errors.Add($"非 x64 原生文件 {name}");
        if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            var version = FileVersionInfo.GetVersionInfo(file);
            var prefix = System.Xml.Linq.XDocument.Load("Directory.Build.props").Descendants("VersionPrefix").Single().Value;
            if ($"{version.FileMajorPart}.{version.FileMinorPart}.{version.FileBuildPart}" != prefix)
                errors.Add($"版本不匹配 {name} {version.FileVersion}");
        }
    }
    if (!expected.Order(StringComparer.Ordinal).SequenceEqual(actual.Order(StringComparer.Ordinal)))
        errors.Add("SHA256SUMS.txt 与分发文件不一致");

    foreach (var devFile in Directory.EnumerateFiles(publishDir, "*", SearchOption.AllDirectories)
        .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".pdb" or ".lib"))
    {
        errors.Add($"分发包不得包含开发调试文件: {Path.GetRelativePath(publishDir, devFile)}");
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

Console.WriteLine(distMode
    ? "[verify] PASS: NativeAOT 纯净分发包（白名单原生库、项目许可证与附加条款、第三方许可全文、SHA256SUMS、无 .pdb/.lib/.enc、零告警）断言全部通过。"
    : "[verify] PASS: NativeAOT 发布产物与零告警断言全部通过。");
return 0;
