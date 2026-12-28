using System.Collections.Frozen;

namespace LearnFast.Core.Security;

/// <summary>
/// 课程包目录路径沙箱：拒绝绝对路径、盘符、父级穿越、非法标识符及目录链路上的任何符号链接/重解析点。
/// </summary>
public static class PathSandbox
{
    private static readonly FrozenSet<string> WindowsReservedDeviceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static string ResolveSafePath(string rootDirectory, string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidOperationException("相对路径不能为空。");
        }

        if (Path.IsPathRooted(relativePath)
            || relativePath.StartsWith('/')
            || relativePath.StartsWith('\\')
            || relativePath.Contains(':')
            || relativePath.Contains('\0'))
        {
            throw new InvalidOperationException($"禁止使用绝对路径或驱动器路径: {relativePath}");
        }

        var normalizedRelative = relativePath.Replace('\\', '/');
        foreach (var seg in normalizedRelative.Split('/'))
        {
            if (seg is "" or "." or "..")
            {
                throw new InvalidOperationException($"禁止路径穿越或非法路径段: {relativePath}");
            }
        }

        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        var fullCandidate = Path.GetFullPath(Path.Combine(fullRoot, normalizedRelative.Replace('/', Path.DirectorySeparatorChar)));

        var rootPrefix = Path.EndsInDirectorySeparator(fullRoot) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        if (!fullCandidate.StartsWith(rootPrefix, pathComparison))
        {
            throw new InvalidOperationException($"解析路径越界: {relativePath}");
        }

        // 逐级检查从目标到根目录之间的每一层已存在目录/文件，防止经中间符号链接目录读写目录外路径。
        var probe = fullCandidate;
        while (!string.IsNullOrEmpty(probe) && probe.Length > fullRoot.Length)
        {
            if (File.Exists(probe) || Directory.Exists(probe))
            {
                var attrs = File.GetAttributes(probe);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException($"禁止访问符号链接或重解析点: {relativePath}");
                }
            }
            else if (new FileInfo(probe).LinkTarget is not null)
            {
                // 目标尚不存在的链接也会影响后续 CreateNew、目录创建或移动。
                throw new InvalidOperationException($"禁止访问无效链接: {relativePath}");
            }

            var parent = Path.GetDirectoryName(probe);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, probe, pathComparison))
            {
                break;
            }

            probe = parent;
        }

        return fullCandidate;
    }

    public static void ValidateSafeIdentifier(string id, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(id)
            || id is "." or ".."
            || id.Contains('/')
            || id.Contains('\\')
            || id.Contains("..", StringComparison.Ordinal)
            || id.Contains(':')
            || id.EndsWith('.')
            || id.EndsWith(' ')
            || id.StartsWith(' ')
            || ContainsControlOrIllegalFileNameChar(id))
        {
            throw new ArgumentException($"标识包含非法路径字符: {id}", parameterName);
        }

        var baseName = id;
        var dotIdx = baseName.IndexOf('.');
        if (dotIdx >= 0)
        {
            baseName = baseName[..dotIdx];
        }

        if (WindowsReservedDeviceNames.Contains(baseName))
        {
            throw new ArgumentException($"标识不能使用系统保留设备名: {id}", parameterName);
        }
    }

    private static bool ContainsControlOrIllegalFileNameChar(string id)
    {
        foreach (var ch in id)
        {
            if (ch < 0x20 || ch is '<' or '>' or '"' or '|' or '?' or '*')
            {
                return true;
            }
        }

        return false;
    }
}
