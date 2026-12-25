using System.Text;
using System.Xml.Linq;

// 生成随包分发的第三方许可全文清单 THIRD_PARTY_NOTICES.txt（零外部依赖，纯单文件 C#）。
// 同时解析每个包及其关键传递原生依赖的 .nuspec 元数据（license/licenseUrl/projectUrl/authors/copyright），
// 并递归提取 LICENSE / COPYING / NOTICE / THIRD_PARTY_NOTICES 原文（含 <license type="file"> 指定路径，如 libgit2/libgit2.license.txt）。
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
    ["sqlite-vec"] = ("MIT", "NuGet metadata declares MIT (upstream dual-licensed MIT / Apache-2.0)"),
    ["Microsoft.ML.OnnxRuntime"] = ("MIT", "MIT License"),
    ["Microsoft.ML.Tokenizers"] = ("MIT", "MIT License"),
    ["LibGit2Sharp"] = ("MIT / GPL-2.0 with linking exception", "Managed wrapper MIT; bundled native libgit2 uses GPL-2.0 with linking exception"),
    ["bblanchon.PDFium.Win32"] = ("Apache-2.0 / BSD-3-Clause", "NuGet metadata declares Apache-2.0; native pdfium.dll is Chromium PDFium (BSD-3-Clause)"),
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
var nugetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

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

// 传递关键原生依赖列表
var transitiveHints = new[]
{
    "libgit2sharp.nativebinaries",
    "microsoft.ml.onnxruntime.managed",
    "sqlitepclraw.bundle_e_sqlite3",
    "sqlitepclraw.lib.e_sqlite3",
    "markdig"
};

sb.AppendLine();
sb.AppendLine("Package Metadata (.nuspec):");
sb.AppendLine("---------------------------");

var embeddedCount = 0;
var metadataCount = 0;
var embeddedSections = new StringBuilder();

foreach (var (id, version) in packages)
{
    var pkgDir = Path.Combine(nugetRoot, id.ToLowerInvariant(), version);
    if (!Directory.Exists(pkgDir))
    {
        sb.AppendLine($"- {id} {version} | cache_missing");
        continue;
    }

    var meta = ReadNuspecMetadata(pkgDir);
    sb.AppendLine(FormatMetadataLine(id, version, meta, isTransitive: false));
    metadataCount++;

    embeddedCount += AppendLicenseFiles(embeddedSections, id, version, pkgDir, meta.LicenseFile, isTransitive: false);
}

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
    var meta = ReadNuspecMetadata(latest);
    sb.AppendLine(FormatMetadataLine(hint, version, meta, isTransitive: true));
    metadataCount++;

    embeddedCount += AppendLicenseFiles(embeddedSections, hint, version, latest, meta.LicenseFile, isTransitive: true);
}

sb.Append(embeddedSections);

var outDir = Path.GetDirectoryName(outputPath);
if (!string.IsNullOrEmpty(outDir))
{
    Directory.CreateDirectory(outDir);
}

File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(false));
Console.WriteLine($"[notices] OK 已生成 {outputPath}（收录 {packages.Count} 个运行包，提取 {metadataCount} 份 .nuspec 元数据，内嵌 {embeddedCount} 份许可/声明原文）。");
return 0;

static NuspecMeta ReadNuspecMetadata(string pkgDir)
{
    var nuspec = Directory.EnumerateFiles(pkgDir, "*.nuspec", SearchOption.TopDirectoryOnly).FirstOrDefault();
    if (nuspec is null)
    {
        return new NuspecMeta(null, null, null, null, null, null);
    }

    var doc = XDocument.Load(nuspec);
    var meta = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
    if (meta is null)
    {
        return new NuspecMeta(null, null, null, null, null, null);
    }

    string? Elem(string name) => meta.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value?.Trim();
    var licEl = meta.Elements().FirstOrDefault(e => e.Name.LocalName == "license");
    var licType = licEl?.Attribute("type")?.Value;
    var licText = licEl?.Value?.Trim();
    var licExpr = string.Equals(licType, "expression", StringComparison.OrdinalIgnoreCase) ? licText : null;
    var licFile = string.Equals(licType, "file", StringComparison.OrdinalIgnoreCase) ? licText : null;
    return new NuspecMeta(licExpr, licFile, Elem("licenseUrl"), Elem("projectUrl"), Elem("authors"), Elem("copyright"));
}

static string FormatMetadataLine(string id, string version, NuspecMeta meta, bool isTransitive)
{
    var parts = new List<string>();
    if (!string.IsNullOrWhiteSpace(meta.LicenseExpression)) parts.Add($"license={meta.LicenseExpression}");
    if (!string.IsNullOrWhiteSpace(meta.LicenseFile)) parts.Add($"licenseFile={meta.LicenseFile}");
    if (!string.IsNullOrWhiteSpace(meta.LicenseUrl)) parts.Add($"licenseUrl={meta.LicenseUrl}");
    if (!string.IsNullOrWhiteSpace(meta.ProjectUrl)) parts.Add($"projectUrl={meta.ProjectUrl}");
    if (!string.IsNullOrWhiteSpace(meta.Authors)) parts.Add($"authors={meta.Authors}");
    if (!string.IsNullOrWhiteSpace(meta.Copyright)) parts.Add($"copyright={meta.Copyright}");
    var tag = isTransitive ? " (transitive)" : string.Empty;
    return $"- {id} {version}{tag} | {(parts.Count > 0 ? string.Join(" | ", parts) : "no_metadata")}";
}

static int AppendLicenseFiles(StringBuilder target, string id, string version, string pkgDir, string? nuspecLicenseFile, bool isTransitive)
{
    var files = new List<string>(FindLicenseFiles(pkgDir));
    if (!string.IsNullOrWhiteSpace(nuspecLicenseFile))
    {
        var candidate = Path.GetFullPath(Path.Combine(pkgDir, nuspecLicenseFile.Replace('/', Path.DirectorySeparatorChar)));
        if (File.Exists(candidate)
            && candidate.StartsWith(Path.GetFullPath(pkgDir), StringComparison.OrdinalIgnoreCase)
            && !files.Contains(candidate, StringComparer.OrdinalIgnoreCase))
        {
            files.Add(candidate);
        }
    }

    var count = 0;
    var tag = isTransitive ? " (transitive)" : string.Empty;
    foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
    {
        var info = new FileInfo(file);
        if (info.Length is <= 0 or > 262_144)
        {
            continue;
        }

        var rel = Path.GetRelativePath(pkgDir, file).Replace('\\', '/');
        var content = File.ReadAllText(file, Encoding.UTF8).Trim();
        if (string.IsNullOrEmpty(content))
        {
            continue;
        }

        target.AppendLine();
        target.AppendLine($"===== {id} {version}{tag} :: {rel} =====");
        target.AppendLine(content);
        count++;
    }

    return count;
}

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

        if (name.Contains("license", StringComparison.OrdinalIgnoreCase)
            || name.Contains("licence", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("COPYING", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("NOTICE", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("THIRD_PARTY_NOTICES", StringComparison.OrdinalIgnoreCase)
            || (name.Contains("MIT", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            || (name.Contains("OFL", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            || (name.Contains("Apache", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            || (name.Contains("BSD", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
        {
            var info = new FileInfo(file);
            // 仅内嵌合理体积的文本声明（上限 256 KB），跳过二进制文件。
            if (info.Length is > 0 and <= 262_144)
            {
                results.Add(file);
            }
        }
    }

    return results;
}

internal sealed record NuspecMeta(
    string? LicenseExpression,
    string? LicenseFile,
    string? LicenseUrl,
    string? ProjectUrl,
    string? Authors,
    string? Copyright);
