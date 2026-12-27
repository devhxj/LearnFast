using System.Security.Cryptography;
using System.Text;

// 从 NativeAOT 发布目录生成纯净分发包（剥离 .pdb/.lib，附项目许可证、附加条款、第三方许可全文与 SHA256SUMS.txt）。
// 用法：dotnet run --file scripts/package_release.cs -- <publishDir> <distDir> <noticesPath> [licensePath] [additionalTermsPath]
// licensePath 省略时取当前目录（应为仓库根目录）下的 LICENSE；additionalTermsPath 省略时取 NOTICE.md。
if (args.Length < 3)
{
    Console.Error.WriteLine("用法: dotnet run --file scripts/package_release.cs -- <publishDir> <distDir> <noticesPath> [licensePath] [additionalTermsPath]");
    return 2;
}

var publishDir = Path.GetFullPath(args[0]);
var distDir = Path.GetFullPath(args[1]);
var thirdPartyNoticesPath = Path.GetFullPath(args[2]);
var repoRoot = Directory.GetCurrentDirectory();
// 项目以 AGPL-3.0 授权并附第 7 条附加条款，分发目标代码时必须随附两份文本；任一缺失都不产出分发包。
var licensePath = args.Length >= 4 ? Path.GetFullPath(args[3]) : Path.Combine(repoRoot, "LICENSE");
var additionalTermsPath = args.Length >= 5 ? Path.GetFullPath(args[4]) : Path.Combine(repoRoot, "NOTICE.md");

if (!Directory.Exists(publishDir))
{
    Console.Error.WriteLine($"[pack] 发布目录不存在: {publishDir}");
    return 1;
}

if (!File.Exists(licensePath))
{
    Console.Error.WriteLine($"[pack] 缺少项目许可证文件: {licensePath}");
    return 1;
}

if (!File.Exists(additionalTermsPath))
{
    Console.Error.WriteLine($"[pack] 缺少附加条款文件: {additionalTermsPath}");
    return 1;
}

if (!File.Exists(thirdPartyNoticesPath))
{
    Console.Error.WriteLine($"[pack] 缺少第三方许可文件: {thirdPartyNoticesPath}");
    return 1;
}

if (Directory.Exists(distDir))
{
    Directory.Delete(distDir, recursive: true);
}

Directory.CreateDirectory(distDir);

var linux = File.Exists(Path.Combine(publishDir, "LearnFast"));
bool Include(string path, string executable) => linux
    ? Path.GetFileName(path) == executable || Path.GetExtension(path) == ".so"
    : Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".dll";
var copied = 0;
foreach (var file in Directory.EnumerateFiles(publishDir))
{
    if (!Include(file, "LearnFast"))
    {
        continue; // 剥离 .pdb、.lib 等开发调试产物
    }

    var name = Path.GetFileName(file);
    File.Copy(file, Path.Combine(distDir, name), overwrite: true);
    copied++;
}

var speechDir = Path.Combine(publishDir, "speech");
if (Directory.Exists(speechDir))
{
    Directory.CreateDirectory(Path.Combine(distDir, "speech"));
    foreach (var file in Directory.EnumerateFiles(speechDir).Where(f => Include(f, "LearnFast.SpeechWorker")))
    {
        File.Copy(file, Path.Combine(distDir, "speech", Path.GetFileName(file)));
        copied++;
    }
}

// 以 .txt 扩展名存放，Windows 上双击即可打开。
File.Copy(licensePath, Path.Combine(distDir, "LICENSE.txt"), overwrite: true);
File.Copy(additionalTermsPath, Path.Combine(distDir, "NOTICE.txt"), overwrite: true);
File.Copy(thirdPartyNoticesPath, Path.Combine(distDir, "THIRD_PARTY_NOTICES.txt"), overwrite: true);

var sumSb = new StringBuilder();
foreach (var file in Directory.EnumerateFiles(distDir, "*", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal))
{
    var name = Path.GetRelativePath(distDir, file).Replace('\\', '/');
    using var fs = File.OpenRead(file);
    var hash = Convert.ToHexStringLower(SHA256.HashData(fs));
    sumSb.AppendLine($"{hash}  {name}");
}

File.WriteAllText(Path.Combine(distDir, "SHA256SUMS.txt"), sumSb.ToString(), new UTF8Encoding(false));
Console.WriteLine($"[pack] OK 已产出纯净分发目录 {distDir}（含 {copied} 个二进制 + LICENSE.txt + NOTICE.txt + THIRD_PARTY_NOTICES.txt + SHA256SUMS.txt）。");
return 0;
