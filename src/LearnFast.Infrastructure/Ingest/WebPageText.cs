using System.Net;
using System.Text;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>静态网页的受限正文提取。只产生纯文本，不构造浏览器文档树或处理资源地址、样式和脚本。</summary>
/// <remarks>仅识别常见块级分隔、换行、HTML 实体与隐藏区域。优先取 main 或 article。
/// 遇到未闭合的主动内容停止读取余下部分，动态网页可以改为粘贴可见正文。</remarks>
internal static class WebPageText
{
    private const int MaxDepth = 128;
    private const int MaxTagLength = 16 * 1024;

    public static string Extract(string html, CancellationToken ct)
    {
        var all = new Paragraphs();
        var article = new Paragraphs();
        var stack = new List<(string Name, bool Hidden, bool Article)>();
        var index = 0;
        bool Hidden() => stack.Count > 0 && stack[^1].Hidden;
        bool Main() => stack.Count > 0 && stack[^1].Article;
        void Break()
        {
            all.Break();
            article.Break();
        }
        void Text(ReadOnlySpan<char> raw)
        {
            if (Hidden() || raw.IsEmpty) return;
            var value = WebUtility.HtmlDecode(raw.ToString());
            all.Append(value);
            if (Main()) article.Append(value);
        }

        while (index < html.Length)
        {
            ct.ThrowIfCancellationRequested();
            var tag = html.IndexOf('<', index);
            if (tag == -1) { Text(html.AsSpan(index)); break; }
            Text(html.AsSpan(index, tag - index));
            index = tag + 1;
            if (html.AsSpan(tag).StartsWith("<!--", StringComparison.Ordinal))
            {
                var endComment = html.IndexOf("-->", tag + 4, StringComparison.Ordinal);
                if (endComment < 0) break;
                index = endComment + 3;
                continue;
            }
            if (index == html.Length || (!char.IsAsciiLetter(html[index]) && html[index] is not ('/' or '!' or '?')))
            {
                Text("<");
                continue;
            }
            var end = TagEnd(html, index);
            if (end < 0) break;
            var body = html.AsSpan(index, end - index).Trim();
            index = end + 1;
            if (body.IsEmpty || body[0] is '!' or '?') continue;
            var closing = body[0] == '/';
            if (closing) body = body[1..].TrimStart();
            var length = 0;
            while (length < body.Length && (char.IsAsciiLetterOrDigit(body[length]) || body[length] is '-' or ':')) length++;
            if (length is 0 or > 64) continue;
            var name = body[..length].ToString().ToLowerInvariant();
            if (!closing && name is "script" or "style" or "textarea" or "title" or "iframe" or "noscript")
            {
                // 其中的尖括号不按 HTML 元素解释，避免脚本里伪造的结束标签关闭外围容器。
                var rawEnd = RawEnd(html, index, name);
                if (rawEnd < 0) break;
                index = rawEnd;
                continue;
            }
            var boundary = name is "p" or "ol" or "ul" or "li" or "div" or "section" or "main" or "article" or "table"
                or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "br" or "hr" or "blockquote" or "pre" or "tr" or "figcaption";
            if (boundary && !Hidden()) Break();
            if (closing)
            {
                for (var i = stack.Count - 1; i >= 0; i--)
                {
                    if (stack[i].Name != name) continue;
                    stack.RemoveRange(i, stack.Count - i);
                    break;
                }
                continue;
            }
            if (name is "td" or "th") Text(" ");
            if (name is "area" or "base" or "br" or "col" or "embed" or "hr" or "img" or "input" or "link" or "meta"
                or "param" or "source" or "track" or "wbr" || body[^1] == '/') continue;
            if (name == "body" && stack.Count > 0 && stack[^1].Name == "head") stack.RemoveAt(stack.Count - 1);
            if (name is "p" or "li" && stack.Count > 0 && stack[^1].Name == name) stack.RemoveAt(stack.Count - 1);
            if (stack.Count >= MaxDepth) throw new InvalidDataException("HTML depth");
            var hidden = Hidden() || name is "head" or "nav" or "footer" or "aside" or "form" or "button" or "select"
                or "template" or "svg" or "canvas" or "object" or "audio" or "video" || IsHidden(body[length..]);
            stack.Add((name, hidden, Main() || name is "main" or "article"));
        }
        return article.Text.Length > 0 ? article.Text.ToString() : all.Text.ToString();
    }

    private static int TagEnd(string html, int start)
    {
        var quote = '\0';
        for (var i = start; i < html.Length; i++)
        {
            if (i - start > MaxTagLength) throw new InvalidDataException("HTML tag length");
            var c = html[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
            }
            else if (c is '\'' or '"') quote = c;
            else if (c == '>') return i;
        }
        return -1;
    }

    private static int RawEnd(string html, int index, string name)
    {
        var close = "</" + name;
        while ((index = html.IndexOf(close, index, StringComparison.OrdinalIgnoreCase)) != -1)
        {
            index += close.Length;
            if (index == html.Length || (html[index] != '>' && !char.IsWhiteSpace(html[index]))) continue;
            var end = TagEnd(html, index);
            return end >= 0 ? end + 1 : -1;
        }
        return -1;
    }

    private static bool IsHidden(ReadOnlySpan<char> attributes)
    {
        while (!(attributes = attributes.TrimStart()).IsEmpty)
        {
            var end = 0;
            while (end < attributes.Length && attributes[end] != '=' && !char.IsWhiteSpace(attributes[end])) end++;
            var name = attributes[..end];
            attributes = attributes[end..].TrimStart();
            if (name.Equals("hidden", StringComparison.OrdinalIgnoreCase)) return true;
            if (attributes.IsEmpty || attributes[0] != '=') continue;
            attributes = attributes[1..].TrimStart();
            if (attributes.IsEmpty) break;
            var quoted = attributes[0] is '\'' or '"';
            var quote = attributes[0];
            if (quoted) attributes = attributes[1..];
            end = 0;
            while (end < attributes.Length && (quoted ? attributes[end] != quote : !char.IsWhiteSpace(attributes[end]))) end++;
            var value = attributes[..end].Trim();
            if (name.Equals("aria-hidden", StringComparison.OrdinalIgnoreCase) &&
                value.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.Equals("style", StringComparison.OrdinalIgnoreCase) && HiddenStyle(value)) return true;
            attributes = attributes[(quoted && end < attributes.Length ? end + 1 : end)..];
        }
        return false;
    }

    // 仅识别明确写在标签上的隐藏声明。外部样式表和动态脚本都不加载，提取结果须由用户检查。
    private static bool HiddenStyle(ReadOnlySpan<char> style)
    {
        foreach (var range in style.Split(';'))
        {
            var declaration = style[range];
            var colon = declaration.IndexOf(':');
            if (colon < 0) continue;
            var key = declaration[..colon].Trim();
            var value = declaration[(colon + 1)..].Trim();
            if (value.EndsWith("!important", StringComparison.OrdinalIgnoreCase))
                value = value[..^"!important".Length].TrimEnd();
            if (key.Equals("display", StringComparison.OrdinalIgnoreCase) && value.Equals("none", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("visibility", StringComparison.OrdinalIgnoreCase) && value.Equals("hidden", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private sealed class Paragraphs
    {
        public readonly StringBuilder Text = new();
        private bool _space;
        private bool _break;

        public void Break() => _break = true;

        public void Append(string value)
        {
            foreach (var c in value)
            {
                if (char.IsWhiteSpace(c)) { _space = true; continue; }
                if (Text.Length > 0)
                {
                    if (_break) Text.Append("\n\n");
                    else if (_space) Text.Append(' ');
                }
                _space = _break = false;
                Text.Append(c);
            }
        }
    }
}
