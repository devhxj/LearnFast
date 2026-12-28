using System.Globalization;
using System.Text.RegularExpressions;

namespace LearnFast.Core.Speech;

/// <summary>只整理自然语言草稿，搜索、公式、逐行校对和作答保留识别器给出的文本。</summary>
public enum DictationPurpose { Verbatim, Prose, CourseMessage }

/// <summary>离线口述的保守逆文本规范化。保留识别器已有标点，不推断无单位的数词或有歧义的小数点。</summary>
/// <remarks>例如「九点十分」有明确分钟标志，「九点一米」是长度，「九点一」既可能是小数也可能是时间。
/// 转换以完整数词为单位。无法解析时保留原文，避免把数词尾部当成新的测量值。</remarks>
public static partial class DictationFormatter
{
    // 「千」紧邻米或克时属于单位，避免把「两千克」改写成「2000克」而丢失原单位。
    private const string Whole = @"(?:[0-9零〇一二两三四五六七八九十百万亿]|千(?![米克]))+";
    private const string Quantity = Whole + @"(?:[点.][0-9零〇一二三四五六七八九]+)?";
    private const string EnglishOnes = "one|two|three|four|five|six|seven|eight|nine";
    private const string EnglishTens = "twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety";
    private const string EnglishSmall = "zero|" + EnglishOnes + "|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen";
    private const string EnglishNumber = "(?:(?:" + EnglishTens + ")(?:[ -](?:" + EnglishOnes + "))?|" + EnglishSmall + @"|[0-9]+(?:\.[0-9]+)?)";
    private static readonly string[] Small = EnglishSmall.Split('|');
    private static readonly string[] Tens = EnglishTens.Split('|');

    [GeneratedRegex(@"(?<hour>" + Whole + @")点(?:(?<half>半)|(?<minute>" + Whole + @")分(?!钟))"
        + @"|百分之(?<percent>" + Quantity + @")"
        + @"|(?<count>" + Quantity + @")(?<unit>千米|公里|厘米|毫米|米|千克|公斤|毫克|克|毫升|升|毫秒|秒|分钟|小时|摄氏度|度|年|月|日|页|题)"
        + @"|" + Quantity, RegexOptions.CultureInvariant, 100)]
    private static partial Regex ChineseQuantities();

    [GeneratedRegex(@"\b(?<number>" + EnglishNumber + @") (?<unit>percent|degrees?|kilograms?|kilometers?|meters?|centimeters?|millimeters?|seconds?|minutes?|hours?|pages?|questions?|a\.?m|p\.?m)\b",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 100)]
    private static partial Regex EnglishQuantities();

    /// <summary>以整次口述为单位转换。只有明确的段落输入才添加句末标点。</summary>
    public static string Format(string text, DictationPurpose purpose)
    {
        if (purpose == DictationPurpose.Verbatim || string.IsNullOrWhiteSpace(text) || text.Length > 8192) return text;
        try
        {
            var chinese = text.Any(c => c is >= '\u3400' and <= '\u9fff');
            var value = EnglishQuantities().Replace(ChineseQuantities().Replace(text.Trim(), FormatChinese), FormatEnglish);
            if (!char.IsLetterOrDigit(value[^1]) && value[^1] is not ('%' or '°' or '℃')) return value;
            return value + (chinese ? "。" : ".");
        }
        catch (RegexMatchTimeoutException) { return text; }
    }

    private static string FormatChinese(Match match)
    {
        if (match.Groups["hour"].Success)
        {
            var hour = Integer(match.Groups["hour"].Value);
            var minute = match.Groups["half"].Success ? 30 : Integer(match.Groups["minute"].Value);
            return hour is >= 0 and <= 23 && minute is >= 0 and < 60
                ? FormattableString.Invariant($"{hour}:{minute:00}") : match.Value;
        }

        var percent = match.Groups["percent"].Success;
        var group = match.Groups[percent ? "percent" : "count"];
        if (!group.Success) return match.Value;
        var parts = group.Value.Split(['点', '.']);
        if (Integer(parts[0]) is not { } whole) return match.Value;
        var digits = whole.ToString(CultureInfo.InvariantCulture);
        if (parts.Length == 2)
        {
            var fraction = parts[1].Select(Digit).ToArray();
            if (fraction.Any(d => d < 0)) return match.Value;
            digits += "." + string.Concat(fraction.Select(d => (char)('0' + d)));
        }
        return digits + (percent ? "%" : match.Groups["unit"].Value);
    }

    private static int Digit(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        '〇' => 0, '两' => 2,
        _ => "零一二三四五六七八九".IndexOf(c)
    };

    private static int? Integer(string text)
    {
        if (text.Length is 0 or > 9) return null;
        if (text.All(c => Digit(c) >= 0))
            return text.Aggregate(0, (number, c) => number * 10 + Digit(c));
        // 仅处理位值严格递减、个位明确的常用写法。「一百二」的末位可能是 2 或 20。
        var result = 0;
        var previous = 10000;
        var pending = -1;
        var gap = false;
        foreach (var c in text)
        {
            var digit = Digit(c);
            if (digit >= 0)
            {
                if (pending >= 0) return null;
                if (digit == 0) gap = true;
                else pending = digit;
                continue;
            }
            var unit = c switch { '千' => 1000, '百' => 100, '十' => 10, _ => 0 };
            if (unit == 0 || unit >= previous) return null;
            if (pending < 0 && (unit != 10 || result != 0)) return null;
            result += unit * Math.Max(1, pending);
            previous = unit;
            pending = -1;
            gap = false;
        }
        return pending < 0 ? result : previous == 10 || gap ? result + pending : null;
    }

    private static string FormatEnglish(Match match)
    {
        var words = match.Groups["number"].Value.ToLowerInvariant().Split([' ', '-']);
        var small = Array.IndexOf(Small, words[0]);
        var tens = Array.IndexOf(Tens, words[0]);
        var value = small >= 0 ? small.ToString(CultureInfo.InvariantCulture)
            : tens < 0 ? words[0]
            : ((tens + 2) * 10 + (words.Length == 1 ? 0 : Array.IndexOf(Small, words[1]))).ToString(CultureInfo.InvariantCulture);
        var unit = match.Groups["unit"].Value;
        return unit.Equals("percent", StringComparison.OrdinalIgnoreCase) ? value + "%" : value + " " + unit;
    }
}
