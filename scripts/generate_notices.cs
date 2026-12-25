using System.Text;
using System.Xml.Linq;

// 生成随包分发的第三方许可全文清单 THIRD_PARTY_NOTICES.txt（零外部依赖，纯单文件 C#）。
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
sb.AppendLine("Generated deterministically from Directory.Packages.props.");
sb.AppendLine("Note: aula (AGPL-3.0-only) and AwA.Code (no license) are strictly excluded.");
sb.AppendLine();
sb.AppendLine("Included Packages:");
sb.AppendLine("------------------");

var packages = doc.Descendants("PackageVersion")
    .Select(e => (Id: e.Attribute("Include")?.Value ?? "", Version: e.Attribute("Version")?.Value ?? ""))
    .Where(p => !string.IsNullOrEmpty(p.Id) && !p.Id.StartsWith("xunit.", StringComparison.OrdinalIgnoreCase) && !p.Id.Equals("Microsoft.Testing.Platform", StringComparison.OrdinalIgnoreCase))
    .OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)
    .ToList();

foreach (var (id, version) in packages)
{
    var (lic, note) = knownLicenses.TryGetValue(id, out var info) ? info : ("See NuGet package", "Verify before redistribution");
    sb.AppendLine($"- {id} {version} | License: {lic} | {note}");
}

// 附加上游 NuGet 缓存中 RaTeX 1.0.0 等自带的许可全文（若本机存在）。
var nugetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
var extraFiles = new[]
{
    Path.Combine(nugetRoot, "ratex", "1.0.0", "LICENSE"),
    Path.Combine(nugetRoot, "ratex", "1.0.0", "licenses", "RaTeX-MIT.txt"),
    Path.Combine(nugetRoot, "ratex", "1.0.0", "THIRD_PARTY_NOTICES.win-x64.txt"),
    Path.Combine(nugetRoot, "ratex", "1.0.0", "licenses", "SIL-OFL-1.1.txt")
};

foreach (var file in extraFiles)
{
    if (File.Exists(file))
    {
        sb.AppendLine();
        sb.AppendLine($"===== {Path.GetFileName(file)} (from RaTeX 1.0.0) =====");
        sb.AppendLine(File.ReadAllText(file, Encoding.UTF8).Trim());
    }
}

var outDir = Path.GetDirectoryName(outputPath);
if (!string.IsNullOrEmpty(outDir))
{
    Directory.CreateDirectory(outDir);
}

File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(false));
Console.WriteLine($"[notices] OK 已生成 {outputPath}（收录 {packages.Count} 个运行包）。");
return 0;
