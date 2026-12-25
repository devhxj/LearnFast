using System.Security.Cryptography;
using System.Text;

// 从 NativeAOT 发布目录生成纯净分发包（剥离 .pdb/.lib，附第三方许可全文与 SHA256SUMS.txt）。
// 用法：dotnet run --file scripts/package_release.cs -- <publishDir> <distDir> <noticesPath>
if (args.Length < 3)
{
    Console.Error.WriteLine("用法: dotnet run --file scripts/package_release.cs -- <publishDir> <distDir> <noticesPath>");
    return 2;
}

var publishDir = Path.GetFullPath(args[0]);
var distDir = Path.GetFullPath(args[1]);
var noticesPath = Path.GetFullPath(args[2]);

if (!Directory.Exists(publishDir))
{
    Console.Error.WriteLine($"[pack] 发布目录不存在: {publishDir}");
    return 1;
}

if (!File.Exists(noticesPath))
{
    Console.Error.WriteLine($"[pack] 缺少第三方许可文件: {noticesPath}");
    return 1;
}

if (Directory.Exists(distDir))
{
    Directory.Delete(distDir, recursive: true);
}

Directory.CreateDirectory(distDir);

var allowedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exe", ".dll" };
var copied = 0;
foreach (var file in Directory.EnumerateFiles(publishDir))
{
    var ext = Path.GetExtension(file);
    if (!allowedExtensions.Contains(ext))
    {
        continue; // 剥离 .pdb、.lib 等开发调试产物
    }

    var name = Path.GetFileName(file);
    File.Copy(file, Path.Combine(distDir, name), overwrite: true);
    copied++;
}

File.Copy(noticesPath, Path.Combine(distDir, "THIRD_PARTY_NOTICES.txt"), overwrite: true);

var sumSb = new StringBuilder();
foreach (var file in Directory.EnumerateFiles(distDir).OrderBy(Path.GetFileName, StringComparer.Ordinal))
{
    var name = Path.GetFileName(file);
    using var fs = File.OpenRead(file);
    var hash = Convert.ToHexStringLower(SHA256.HashData(fs));
    sumSb.AppendLine($"{hash}  {name}");
}

File.WriteAllText(Path.Combine(distDir, "SHA256SUMS.txt"), sumSb.ToString(), new UTF8Encoding(false));
Console.WriteLine($"[pack] OK 已产出纯净分发目录 {distDir}（含 {copied} 个二进制 + THIRD_PARTY_NOTICES.txt + SHA256SUMS.txt）。");
return 0;
