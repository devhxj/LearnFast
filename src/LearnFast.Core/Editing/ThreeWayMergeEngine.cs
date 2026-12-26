using LearnFast.Contracts.Editing;

namespace LearnFast.Core.Editing;

/// <summary>三方合并撤销结果。</summary>
public sealed record ThreeWayMergeResult(
    string MergedText,
    bool HadConflicts,
    IReadOnlyList<MergeConflictPayload> Conflicts);

/// <summary>
/// 纯 Core 文本差异与三方合并引擎，服务于增量改课计划预览与安全撤销。
/// </summary>
/// <remarks>
/// 撤销语义遵循 04 约定：以改课落地后的 <c>afterEditText</c> 为共同祖先，
/// 对比撤销目标（<c>beforeEditText</c>）与当前磁盘内容（<c>currentDiskText</c>）；
/// 用户后续不冲突的修改完整保留，双方修改同一区域时以用户当前版本为准并产出结构化冲突提示。
/// </remarks>
public static class ThreeWayMergeEngine
{
    public static string NormalizeLineEndings(string text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>生成确定性的简洁行级统一差异（用于改课计划预览）。</summary>
    public static IReadOnlyList<string> BuildLineDiff(string beforeText, string afterText, int maxLines = 120)
    {
        var a = SplitLines(NormalizeLineEndings(beforeText));
        var b = SplitLines(NormalizeLineEndings(afterText));
        var ops = ComputeLineOps(a, b);
        var output = new List<string>();

        foreach (var op in ops)
        {
            if (output.Count >= maxLines)
            {
                output.Add("... (差异已截断)");
                break;
            }

            if (op.Kind == DiffKind.Equal)
            {
                continue;
            }

            output.Add(op.Kind == DiffKind.Delete ? $"- {op.Line}" : $"+ {op.Line}");
        }

        return output;
    }

    /// <summary>
    /// 执行三方合并撤销：尝试将 <paramref name="afterEditText"/> → <paramref name="beforeEditText"/> 的改动
    /// 反向应用到当前磁盘文本 <paramref name="currentDiskText"/> 上。
    /// </summary>
    public static ThreeWayMergeResult MergeUndo(
        string relativePath,
        string beforeEditText,
        string afterEditText,
        string currentDiskText)
    {
        var before = NormalizeLineEndings(beforeEditText);
        var after = NormalizeLineEndings(afterEditText);
        var current = NormalizeLineEndings(currentDiskText);

        if (string.Equals(current, after, StringComparison.Ordinal))
        {
            return new ThreeWayMergeResult(before, false, []);
        }

        if (string.Equals(current, before, StringComparison.Ordinal))
        {
            return new ThreeWayMergeResult(current, false, []);
        }

        var baseLines = SplitLines(after);
        var undoLines = SplitLines(before);
        var userLines = SplitLines(current);

        // 基于共同祖先（afterEdit）分别计算 undo 与 user 相对于每一行的替换/插入区间。
        var undoHunks = BuildHunksRelativeToBase(baseLines, undoLines);
        var userHunks = BuildHunksRelativeToBase(baseLines, userLines);

        var result = new List<string>();
        var conflicts = new List<MergeConflictPayload>();
        var uIdx = 0;
        var kIdx = 0;
        var basePos = 0;

        while (uIdx < undoHunks.Count || kIdx < userHunks.Count)
        {
            var hasUndo = uIdx < undoHunks.Count;
            var hasUser = kIdx < userHunks.Count;

            if (hasUndo && (!hasUser || undoHunks[uIdx].End <= userHunks[kIdx].Start && !(undoHunks[uIdx].Start == userHunks[kIdx].Start && undoHunks[uIdx].End == userHunks[kIdx].End)))
            {
                var uh = undoHunks[uIdx++];
                AppendRange(result, baseLines, basePos, uh.Start);
                result.AddRange(uh.Replacement);
                basePos = uh.End;
            }
            else if (hasUser && (!hasUndo || userHunks[kIdx].End <= undoHunks[uIdx].Start && !(undoHunks[uIdx].Start == userHunks[kIdx].Start && undoHunks[uIdx].End == userHunks[kIdx].End)))
            {
                var kh = userHunks[kIdx++];
                AppendRange(result, baseLines, basePos, kh.Start);
                result.AddRange(kh.Replacement);
                basePos = kh.End;
            }
            else
            {
                // 区间重叠或同点插入：合并冲突窗口。
                var start = Math.Min(undoHunks[uIdx].Start, userHunks[kIdx].Start);
                var end = Math.Max(undoHunks[uIdx].End, userHunks[kIdx].End);
                var mergedUndo = new List<Hunk> { undoHunks[uIdx++] };
                var mergedUser = new List<Hunk> { userHunks[kIdx++] };

                var expanded = true;
                while (expanded)
                {
                    expanded = false;
                    while (uIdx < undoHunks.Count && undoHunks[uIdx].Start <= end && (undoHunks[uIdx].Start < end || undoHunks[uIdx].End == end))
                    {
                        end = Math.Max(end, undoHunks[uIdx].End);
                        mergedUndo.Add(undoHunks[uIdx++]);
                        expanded = true;
                    }

                    while (kIdx < userHunks.Count && userHunks[kIdx].Start <= end && (userHunks[kIdx].Start < end || userHunks[kIdx].End == end))
                    {
                        end = Math.Max(end, userHunks[kIdx].End);
                        mergedUser.Add(userHunks[kIdx++]);
                        expanded = true;
                    }
                }

                AppendRange(result, baseLines, basePos, start);
                var userSpan = MaterializeSpan(baseLines, start, end, mergedUser);
                var undoSpan = MaterializeSpan(baseLines, start, end, mergedUndo);

                if (userSpan.SequenceEqual(undoSpan, StringComparer.Ordinal))
                {
                    result.AddRange(userSpan);
                }
                else
                {
                    // 冲突处严格以用户后续修改为准，同时记录冲突说明供界面提示。
                    result.AddRange(userSpan);
                    conflicts.Add(new MergeConflictPayload(
                        relativePath,
                        StartLine: start + 1,
                        UserKeptLines: userSpan,
                        UndoSkippedLines: undoSpan,
                        Reason: "用户在此区间有后续修改，撤销已保留用户内容。"));
                }

                basePos = end;
            }
        }

        AppendRange(result, baseLines, basePos, baseLines.Length);
        return new ThreeWayMergeResult(string.Join('\n', result), conflicts.Count > 0, conflicts);
    }

    private static string[] SplitLines(string text) =>
        text.Length == 0 ? [] : text.Split('\n');

    private static void AppendRange(List<string> target, string[] source, int start, int end)
    {
        for (var i = start; i < end && i < source.Length; i++)
        {
            target.Add(source[i]);
        }
    }

    private static List<string> MaterializeSpan(string[] baseLines, int start, int end, List<Hunk> hunks)
    {
        var list = new List<string>();
        var pos = start;
        foreach (var h in hunks)
        {
            AppendRange(list, baseLines, pos, h.Start);
            list.AddRange(h.Replacement);
            pos = h.End;
        }

        AppendRange(list, baseLines, pos, end);
        return list;
    }

    private static List<Hunk> BuildHunksRelativeToBase(string[] baseLines, string[] targetLines)
    {
        var ops = ComputeLineOps(baseLines, targetLines);
        var hunks = new List<Hunk>();
        var bIdx = 0;
        var i = 0;

        while (i < ops.Count)
        {
            if (ops[i].Kind == DiffKind.Equal)
            {
                bIdx++;
                i++;
                continue;
            }

            var start = bIdx;
            var replacement = new List<string>();
            while (i < ops.Count && ops[i].Kind != DiffKind.Equal)
            {
                if (ops[i].Kind == DiffKind.Delete)
                {
                    bIdx++;
                }
                else
                {
                    replacement.Add(ops[i].Line);
                }

                i++;
            }

            hunks.Add(new Hunk(start, bIdx, replacement));
        }

        return hunks;
    }

    private static List<DiffOp> ComputeLineOps(string[] a, string[] b)
    {
        // 先剥离首尾公共行，再对真正发生变化的中间窗口决定是否走 LCS DP，避免大文件局部微改时分配 LOH 或产生整块假冲突。
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && string.Equals(a[prefix], b[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        var suffix = 0;
        while (suffix < a.Length - prefix
               && suffix < b.Length - prefix
               && string.Equals(a[a.Length - 1 - suffix], b[b.Length - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        var n = a.Length - prefix - suffix;
        var m = b.Length - prefix - suffix;

        var ops = new List<DiffOp>(a.Length + b.Length);
        for (var i = 0; i < prefix; i++) ops.Add(new DiffOp(DiffKind.Equal, a[i]));

        if (n == 0)
        {
            for (var j = 0; j < m; j++) ops.Add(new DiffOp(DiffKind.Insert, b[prefix + j]));
        }
        else if (m == 0)
        {
            for (var i = 0; i < n; i++) ops.Add(new DiffOp(DiffKind.Delete, a[prefix + i]));
        }
        else if ((long)n * m > 4_000_000)
        {
            for (var i = 0; i < n; i++) ops.Add(new DiffOp(DiffKind.Delete, a[prefix + i]));
            for (var j = 0; j < m; j++) ops.Add(new DiffOp(DiffKind.Insert, b[prefix + j]));
        }
        else
        {
            var dp = new int[n + 1, m + 1];
            for (var i = n - 1; i >= 0; i--)
            {
                for (var j = m - 1; j >= 0; j--)
                {
                    dp[i, j] = string.Equals(a[prefix + i], b[prefix + j], StringComparison.Ordinal)
                        ? dp[i + 1, j + 1] + 1
                        : Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }

            int x = 0, y = 0;
            while (x < n && y < m)
            {
                if (string.Equals(a[prefix + x], b[prefix + y], StringComparison.Ordinal))
                {
                    ops.Add(new DiffOp(DiffKind.Equal, a[prefix + x]));
                    x++;
                    y++;
                }
                else if (dp[x + 1, y] >= dp[x, y + 1])
                {
                    ops.Add(new DiffOp(DiffKind.Delete, a[prefix + x]));
                    x++;
                }
                else
                {
                    ops.Add(new DiffOp(DiffKind.Insert, b[prefix + y]));
                    y++;
                }
            }

            while (x < n) ops.Add(new DiffOp(DiffKind.Delete, a[prefix + x++]));
            while (y < m) ops.Add(new DiffOp(DiffKind.Insert, b[prefix + y++]));
        }

        for (var i = a.Length - suffix; i < a.Length; i++) ops.Add(new DiffOp(DiffKind.Equal, a[i]));
        return ops;
    }

    private enum DiffKind { Equal, Delete, Insert }
    private sealed record DiffOp(DiffKind Kind, string Line);
    private sealed record Hunk(int Start, int End, List<string> Replacement);
}
