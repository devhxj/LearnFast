using System.Text;
using System.Xml.Linq;

// 生成随包分发的第三方许可全文清单 THIRD_PARTY_NOTICES.txt（零外部依赖，纯单文件 C#）。
// 逐包扫描 NuGet 本地缓存（含许可证正文、NOTICE、COPYING 与 THIRD_PARTY_NOTICES 文件），确保满足分发合规要求。
// 用法：dotnet run --file scripts/generate_notices.cs -- <outputFilePath>
if (args.Length < 1)
{
    Console.Error.WriteLine("用法: dotnet run --file scripts/generate_notices.cs -- <outputFilePath>");
    return 2;
}

var outputPath = Path.GetFullPath(args[0]);
var repoRoot = Directory.GetCurrentDirectory();
var propsPath = Path.Combine(repoRoot, "Directory.Packages.props");
if (!File.Exists(propsPath))
{
    Console.Error.WriteLine($"找不到 Directory.Packages.props: {propsPath}");
    return 1;
}

var knownLicenses = new Dictionary<string, (string License, string Note)>(StringComparer.OrdinalIgnoreCase)
{
    ["AwAUI"] = ("MIT", "MIT License"),
    ["AwAUI.Desktop.App"] = ("MIT", "MIT License"),
    ["AwAUI.Headless"] = ("MIT", "MIT License"),
    ["AwAUI.Svg"] = ("MIT", "MIT License"),
    ["AwAUI.Arc.Core"] = ("MIT", "MIT License"),
    ["AwAUI.Arc.StreamMark"] = ("MIT", "MIT License"),
    ["AwAUI.Arc.StreamMark.Mermaid"] = ("MIT", "MIT License"),
    ["AwAUI.Arc.StreamMark.RaTeX"] = ("MIT", "MIT License (bundles KaTeX SIL OFL 1.1 fonts)"),
    ["RaTeX"] = ("MIT / SIL OFL 1.1", "Wrapper MIT (Sylinko), upstream erweixin/RaTeX MIT, KaTeX fonts SIL OFL 1.1, Rust deps MIT / Unicode-3.0"),
    ["Microsoft.Data.Sqlite"] = ("MIT", "MIT License"),
    ["sqlite-vec"] = ("Apache-2.0", "Apache License 2.0"),
    ["Microsoft.ML.OnnxRuntime"] = ("MIT", "MIT License"),
    ["Microsoft.ML.Tokenizers"] = ("MIT", "MIT License"),
    ["LibGit2Sharp"] = ("MIT / GPL-2.0 with linking exception", "Managed wrapper MIT; bundled native libgit2 uses GPL-2.0 with linking exception"),
    ["bblanchon.PDFium.Win32"] = ("MIT / BSD-3-Clause", "Packaging MIT; native pdfium.dll is Chromium PDFium (BSD-3-Clause)"),
    ["Sdcb.SimdCodecs"] = ("MIT", "MIT License (optional HEIF/HEVC package excluded)"),
    ["Sdcb.SimdPaddleOCR"] = ("Apache-2.0", "Apache License 2.0"),
    ["Sdcb.SimdPaddleOCR.Models.ChineseV6Small"] = ("Apache-2.0", "Apache License 2.0 (PaddlePaddle ecosystem model weights)"),
    ["Microsoft.Agents.AI"] = ("MIT", "MIT License"),
    ["Microsoft.Agents.AI.Harness"] = ("MIT", "MIT License"),
    ["Microsoft.Agents.AI.Workflows"] = ("MIT", "MIT License"),
    ["Microsoft.Extensions.AI"] = ("MIT", "MIT License"),
    ["Microsoft.Extensions.AI.Abstractions"] = ("MIT", "MIT License")
};

var doc = XDocument.Load(propsPath);
var sb = new StringBuilder();
sb.AppendLine("LearnFast - Third-Party Software Notices");
sb.AppendLine("========================================");
sb.AppendLine();
sb.AppendLine("Generated deterministically from Directory.Packages.props and NuGet package cache.");
sb.AppendLine("Note: aula (AGPL-3.0-only) and AwA.Code (no license) are strictly excluded.");
sb.AppendLine();
sb.AppendLine("Included Packages:");
sb.AppendLine("------------------");

var packages = doc.Descendants("PackageVersion")
    .Select(e => (Id: e.Attribute("Include")?.Value ?? "", Version: e.Attribute("Version")?.Value ?? ""))
    .Where(p => !string.IsNullOrEmpty(p.Id)
        && !p.Id.StartsWith("xunit.", StringComparison.OrdinalIgnoreCase)
        && !p.Id.Equals("Microsoft.Testing.Platform", StringComparison.OrdinalIgnoreCase))
    .OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
    .ToList();

foreach (var (id, version) in packages)
{
    var (lic, note) = knownLicenses.TryGetValue(id, out var info) ? info : ("See NuGet package", "Verify before redistribution");
    sb.AppendLine($"- {id} {version} | License: {lic} | {note}");
}

// 逐包从 NuGet 缓存提取 LICENSE / NOTICE / COPYING / THIRD_PARTY_NOTICES 原文（包含 LibGit2Sharp、PDFium、ONNX Runtime、RaTeX 等）。
var nugetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
var embeddedCount = 0;

foreach (var (id, version) in packages)
{
    var pkgDir = Path.Combine(nugetRoot, id.ToLowerInvariant(), version);
    if (!Directory.Exists(pkgDir))
    {
        continue;
    }

    var noticeFiles = FindLicenseFiles(pkgDir);
    foreach (var file in noticeFiles)
    {
        var rel = Path.GetRelativePath(pkgDir, file).Replace('\\', '/');
        var content = File.ReadAllText(file, Encoding.UTF8).Trim();
        if (string.IsNullOrEmpty(content))
        {
            continue;
        }

        sb.AppendLine();
        sb.AppendLine($"===== {id} {version} :: {rel} =====");
        sb.AppendLine(content);
        embeddedCount++;
    }
}

// 补充关键传递原生依赖（如 LibGit2Sharp.NativeBinaries / sqlite-vec / ONNX Runtime Managed）的许可原文。
var transitiveHints = new[]
{
    "libgit2sharp.nativebinaries",
    "microsoft.ml.onnxruntime.managed",
    "sqlitepclraw.bundle_e_sqlite3",
    "sqlitepclraw.lib.e_sqlite3",
    "markdig"
};

foreach (var hint in transitiveHints)
{
    var pkgRoot = Path.Combine(nugetRoot, hint);
    if (!Directory.Exists(pkgRoot))
    {
        continue;
    }

    var latest = Directory.EnumerateDirectories(pkgRoot).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    if (latest is null)
    {
        continue;
    }

    var version = Path.GetFileName(latest);
    foreach (var file in FindLicenseFiles(latest))
    {
        var rel = Path.GetRelativePath(latest, file).Replace('\\', '/');
        var content = File.ReadAllText(file, Encoding.UTF8).Trim();
        if (string.IsNullOrEmpty(content))
        {
            continue;
        }

        sb.AppendLine();
        sb.AppendLine($"===== {hint} {version} (transitive) :: {rel} =====");
        sb.AppendLine(content);
        embeddedCount++;
    }
}

var outDir = Path.GetDirectoryName(outputPath);
if (!string.IsNullOrEmpty(outDir))
{
    Directory.CreateDirectory(outDir);
}

File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(false));
Console.WriteLine($"[notices] OK 已生成 {outputPath}（收录 {packages.Count} 个运行包，内嵌 {embeddedCount} 份许可/声明原文）。");
return 0;

static IReadOnlyList<string> FindLicenseFiles(string packageDir)
{
    var results = new List<string>();
    foreach (var file in Directory.EnumerateFiles(packageDir, "*", SearchOption.AllDirectories))
    {
        var name = Path.GetFileName(file);
        var rel = Path.GetRelativePath(packageDir, file);
        if (rel.StartsWith("ref" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || rel.StartsWith("lib" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        if (name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("COPYING", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("NOTICE", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("THIRD_PARTY_NOTICES", StringComparison.OrdinalIgnoreCase)
            || name.Contains("MIT", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            || name.Contains("OFL", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Apache", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            || name.Contains("BSD", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            var info = new FileInfo(file);
            // 仅内嵌合理体积的文本声明（上限 256 KB），跳过二进制文件。
            if (info.Length is > 0 and <= 262_144)
            {
                results.Add(file);
            }
        }
    }

    return results.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
}
