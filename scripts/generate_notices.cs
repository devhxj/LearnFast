using System.Text;
using System.Text.Json;
using System.Xml.Linq;

// 生成随包分发的第三方许可全文清单 THIRD_PARTY_NOTICES.txt（零外部依赖，纯单文件 C#）。
// 同时解析每个包及其关键传递原生依赖的 .nuspec 元数据（license/licenseUrl/projectUrl/authors/copyright），
// 并递归提取 LICENSE / COPYING / NOTICE / THIRD_PARTY_NOTICES 原文（含 <license type="file"> 指定路径，如 libgit2/libgit2.license.txt）。
// 用法：dotnet run --file scripts/generate_notices.cs -- <outputFilePath> [linux-x64|win-x64]
if (args.Length < 1)
{
    Console.Error.WriteLine("用法: dotnet run --file scripts/generate_notices.cs -- <outputFilePath> [linux-x64|win-x64]");
    return 2;
}

var rid = args.Length > 1 ? args[1] : "win-x64";
if (rid is not ("linux-x64" or "win-x64")) return 2;
var outputPath = Path.GetFullPath(args[0]);
var repoRoot = Directory.GetCurrentDirectory();
var propsPath = Path.Combine(repoRoot, "Directory.Packages.props");
if (!File.Exists(propsPath))
{
    Console.Error.WriteLine($"找不到 Directory.Packages.props: {propsPath}");
    return 1;
}

var packages = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
var sb = new StringBuilder("LearnFast - Third-Party Software Notices\n");
var embeddedSections = new StringBuilder();
var embeddedCount = 0;
var metadataCount = 0;

// 仅依赖本次还原解析出的准确版本，不从本机缓存猜测哪个传递版本参与发布。
foreach (var project in new[] { "LearnFast.App", "LearnFast.SpeechWorker" })
{
    using var assets = JsonDocument.Parse(File.ReadAllBytes($"src/{project}/obj/project.assets.json"));
    var document = assets.RootElement;
    var folders = document.GetProperty("packageFolders").EnumerateObject().Select(x => x.Name).ToArray();
    foreach (var value in document.GetProperty("targets").GetProperty($"net11.0/{rid}").EnumerateObject())
    {
        if (value.Value.GetProperty("type").GetString() != "package"
            || value.Name.StartsWith(rid == "win-x64" ? "bblanchon.PDFium.Linux/" : "bblanchon.PDFium.Win32/", StringComparison.Ordinal)) continue;
        AddPackage(value.Name);
    }
    // SDK 还原的运行时包属于下载依赖，不出现在普通 PackageReference 列表。
    var runtime = document.GetProperty("project").GetProperty("frameworks").GetProperty("net11.0")
        .GetProperty("downloadDependencies").EnumerateArray()
        .Single(dep => dep.GetProperty("name").GetString() == $"Microsoft.NETCore.App.Runtime.{rid}");
    var runtimeVersion = runtime.GetProperty("version").GetString()!.TrimStart('[').Split(',')[0];
    AddPackage($"Microsoft.NETCore.App.Runtime.{rid}/{runtimeVersion}");
    if (project == "LearnFast.App" && rid == "win-x64")
        AddPackage("Microsoft.Web.WebView2/" + XDocument.Load(propsPath).Descendants("WebViewVersion").Single().Value);
    if (project == "LearnFast.SpeechWorker")
        AddPackage("org.k2fsa.sherpa.onnx/" + XDocument.Load(propsPath).Descendants("SherpaVersion").Single().Value);

    void AddPackage(string name)
    {
        packages[name] = folders.Select(f => Path.Combine(f, name.ToLowerInvariant())).First(Directory.Exists);
    }
}
foreach (var (name, pkgDir) in packages)
{
    var id = name.Split('/')[0];
    var version = name.Split('/')[1];
    var meta = ReadNuspecMetadata(pkgDir);
    if (id.StartsWith("AwAUI", StringComparison.OrdinalIgnoreCase) && meta.LicenseExpression is null)
        meta = meta with { LicenseExpression = "MIT" };
    if (meta.LicenseExpression is null && meta.LicenseFile is null)
        throw new InvalidDataException($"缺少许可元数据 {name}");
    sb.AppendLine(FormatMetadataLine(id, version, meta, isTransitive: false));
    metadataCount++;
    var count = AppendLicenseFiles(embeddedSections, id, version, pkgDir, meta.LicenseFile, false);
    if (meta.LicenseFile is not null && !File.Exists(Path.Combine(pkgDir, meta.LicenseFile)))
        throw new InvalidDataException($"缺少包声明的许可文件 {name}");
    if (count == 0 && meta.LicenseExpression is not ("MIT" or "Apache-2.0" or "BSD-3-Clause"))
        throw new InvalidDataException($"未找到许可全文 {name}");
    // 仅有 SPDX 元数据的包共用对应条款，版权信息仍逐包保留。
    if (count == 0)
    {
        var section = meta.LicenseExpression switch
        {
            "MIT" => "MIT",
            "BSD-3-Clause" when id == "Google.Protobuf" => "Protobuf",
            "Apache-2.0" => "Apache-2.0",
            _ => throw new InvalidDataException(name)
        };
        sb.AppendLine($"  Full license: {section}");
    }
    embeddedCount += count;
}
foreach (var license in new[] { "Apache-2.0", "AwA.Arc", "AwAUI", "PDFium", "Protobuf" })
{
    var content = File.ReadAllText($"scripts/licenses/{license}.txt");
    if (content.Length < 900) throw new InvalidDataException(license);
    embeddedSections.AppendLine($"\n===== {license} =====").AppendLine(content);
    embeddedCount++;
}
var mit = File.ReadAllText("scripts/licenses/AwAUI.txt");
var permission = mit.IndexOf("Permission is hereby granted", StringComparison.Ordinal);
if (permission < 0 || !mit.Contains("THE SOFTWARE IS PROVIDED")) throw new InvalidDataException("MIT");
embeddedSections.AppendLine("\n===== MIT =====").AppendLine(mit[permission..]);
embeddedCount++;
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
        if (info.Length is <= 0 or > 4_194_304)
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
            || name.Contains("NOTICE", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("THIRD_PARTY_NOTICES", StringComparison.OrdinalIgnoreCase)
            || (name.Contains("MIT", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            || (name.Contains("OFL", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            || (name.Contains("Apache", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            || (name.Contains("BSD", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
        {
            var info = new FileInfo(file);
            // 仅内嵌合理体积的文本声明（上限 4 MB），跳过二进制文件。
            if (info.Length is > 0 and <= 4_194_304)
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
