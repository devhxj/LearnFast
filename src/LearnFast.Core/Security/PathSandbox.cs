namespace LearnFast.Core.Security;

/// <summary>
/// 课程包目录路径沙箱：拒绝绝对路径、盘符、父级穿越与指向目录外的路径。
/// </summary>
public static class PathSandbox
{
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
            || relativePath.Contains(':'))
        {
            throw new InvalidOperationException($"禁止使用绝对路径或驱动器路径: {relativePath}");
        }

        var normalizedRelative = relativePath.Replace('\\', '/');
        if (normalizedRelative.Split('/').Any(seg => seg is ".." or ""))
        {
            throw new InvalidOperationException($"禁止路径穿越或非法空段: {relativePath}");
        }

        var fullRoot = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullCandidate = Path.GetFullPath(Path.Combine(fullRoot, normalizedRelative.Replace('/', Path.DirectorySeparatorChar)));

        var rootPrefix = fullRoot + Path.DirectorySeparatorChar;
        if (!fullCandidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"解析路径越界: {relativePath}");
        }

        // 若目标已存在且为重解析点（符号链接/联接点），拒绝访问。
        if (File.Exists(fullCandidate) || Directory.Exists(fullCandidate))
        {
            var attrs = File.GetAttributes(fullCandidate);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException($"禁止访问符号链接或重解析点: {relativePath}");
            }
        }

        return fullCandidate;
    }

    public static void ValidateSafeIdentifier(string id, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(id)
            || id.Contains('/')
            || id.Contains('\\')
            || id.Contains("..", StringComparison.Ordinal)
            || id.Contains(':'))
        {
            throw new ArgumentException($"标识包含非法路径字符: {id}", parameterName);
        }
    }
}
