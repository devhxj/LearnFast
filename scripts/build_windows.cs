using System.Diagnostics;
using System.Xml.Linq;

// 从仓库根目录调用。两个模块分别随宿主及语音进程部署，使用 Visual Studio 自带 Windows SDK。
if (!OperatingSystem.IsWindows() || args.Length != 1) return 2;
var output = Path.GetFullPath(args[0]);
Directory.CreateDirectory(Path.Combine(output, "speech"));
var vswhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
    @"Microsoft Visual Studio\Installer\vswhere.exe");
using var query = Process.Start(new ProcessStartInfo(vswhere,
    "-latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath")
    { RedirectStandardOutput = true, UseShellExecute = false })!;
var install = query.StandardOutput.ReadToEnd().Trim();
query.WaitForExit();
var setup = Path.Combine(install, @"VC\Auxiliary\Build\vcvars64.bat");
if (!File.Exists(setup)) throw new FileNotFoundException(setup);
var version = XDocument.Load("Directory.Packages.props").Descendants("WebViewVersion").Single().Value;
var nuget = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
var sdk = Path.Combine(nuget, "microsoft.web.webview2", version, "build", "native");
var build = Path.GetFullPath("artifacts/native");
Directory.CreateDirectory(build);
var source = Path.GetFullPath("src/LearnFast.App/Windows");
var compile = "cl /nologo /std:c++17 /utf-8 /W3 /WX /MT /EHsc /O2 /LD /guard:cf /DUNICODE /D_UNICODE";
var commands = new[]
{
    $"call \"{setup}\"",
    $"{compile} \"{source}\\Media.cpp\" /Fe:LearnFast.Media.dll /link mfplat.lib mfreadwrite.lib mfuuid.lib ole32.lib",
    $"{compile} /external:I\"{sdk}\\include\" /external:W0 \"{source}\\School.cpp\" /Fe:LearnFast.School.dll /link \"{sdk}\\x64\\WebView2LoaderStatic.lib\" user32.lib ole32.lib shlwapi.lib advapi32.lib version.lib shell32.lib"
};
using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/d /s /c \"" + string.Join(" && ", commands) + "\"")
    { WorkingDirectory = build, UseShellExecute = false })!;
process.WaitForExit();
if (process.ExitCode != 0) return process.ExitCode;
File.Copy(Path.Combine(build, "LearnFast.School.dll"), Path.Combine(output, "LearnFast.School.dll"), true);
File.Copy(Path.Combine(build, "LearnFast.Media.dll"), Path.Combine(output, "speech", "LearnFast.Media.dll"), true);
return 0;
