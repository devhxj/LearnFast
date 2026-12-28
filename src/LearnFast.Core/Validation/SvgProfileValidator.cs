using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace LearnFast.Core.Validation;

/// <summary>SVG 子集校验上限，默认对齐保守解析预算。</summary>
public sealed record SvgProfileLimits
{
    public int MaxInputBytes { get; init; } = 128 * 1024;
    public int MaxDepth { get; init; } = 16;
    public int MaxElements { get; init; } = 512;
    public int MaxAttributesPerElement { get; init; } = 32;
    public int MaxPathSegments { get; init; } = 1_024;

    public static SvgProfileLimits Default { get; } = new();
}

/// <summary>单条 SVG 校验问题。</summary>
public sealed record SvgValidationIssue(string Path, string Code, string Message);

/// <summary>SVG 子集校验结果。</summary>
public sealed record SvgValidationResult(bool IsValid, IReadOnlyList<SvgValidationIssue> Issues);

/// <summary>
/// 校验文本模型生成的兜底 SVG 是否严格落在 LearnFast SVG 子集内（与 <c>AwAUI.Svg</c> 支持范围一致）。
/// </summary>
/// <remarks>
/// 解析全程禁止 DTD、外部实体与外部网络解析，拦截 <c>script</c>、事件属性、外链、
/// <c>text</c>、<c>filter</c>、<c>mask</c>、<c>pattern</c> 与 <c>marker</c>，
/// 并对跨注释/CDATA 拆分的 <c>&lt;style&gt;</c> 文本聚合校验以防 CSS 注入绕过。
/// 任何校验不通过的 SVG 均不得进入课程包。
/// </remarks>
public static partial class SvgProfileValidator
{
    private static readonly FrozenSet<string> AllowedElements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "svg", "g", "defs", "symbol", "use",
        "path", "rect", "circle", "ellipse", "line", "polyline", "polygon",
        "linearGradient", "radialGradient", "stop", "clipPath", "style"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> ForbiddenExplicitElements = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "script", "foreignObject", "text", "tspan", "filter", "mask", "pattern", "marker", "image", "iframe", "a"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static SvgValidationResult Validate(string? svg, SvgProfileLimits? limits = null) =>
        ValidateCore(svg, limits, localChart: false);

    /// <summary>只用于本机图表引擎刚生成的内存图形，可保留图中文字和箭头。此输出不得作为课包 SVG 进行存储或导出。</summary>
    public static SvgValidationResult ValidateRenderedChart(string? svg) => ValidateCore(svg, null, localChart: true);

    private static SvgValidationResult ValidateCore(string? svg, SvgProfileLimits? limits, bool localChart)
    {
        limits ??= SvgProfileLimits.Default;
        var issues = new List<SvgValidationIssue>();

        if (string.IsNullOrWhiteSpace(svg))
        {
            issues.Add(new SvgValidationIssue("/", "empty", "SVG 内容为空。"));
            return new SvgValidationResult(false, issues);
        }

        var byteCount = Encoding.UTF8.GetByteCount(svg);
        if (byteCount > limits.MaxInputBytes)
        {
            issues.Add(new SvgValidationIssue("/", "max_bytes", $"SVG 字节数 {byteCount} 超过上限 {limits.MaxInputBytes}。"));
            return new SvgValidationResult(false, issues);
        }

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = limits.MaxInputBytes
        };

        var stack = new List<string>(limits.MaxDepth);
        var elementCount = 0;
        var sawRootSvg = false;
        StringBuilder? styleBuffer = null;

        try
        {
            using var stringReader = new StringReader(svg);
            using var reader = XmlReader.Create(stringReader, settings);

            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                    {
                        var localName = reader.LocalName;
                        var isEmpty = reader.IsEmptyElement;
                        var depth = stack.Count + 1;

                        if (!sawRootSvg)
                        {
                            sawRootSvg = true;
                            if (!string.Equals(localName, "svg", StringComparison.OrdinalIgnoreCase))
                            {
                                issues.Add(new SvgValidationIssue(BuildPath(stack, localName), "root_not_svg", $"根元素必须为 svg，实际为 {localName}。"));
                            }
                        }

                        elementCount++;
                        if (elementCount > limits.MaxElements)
                        {
                            issues.Add(new SvgValidationIssue(BuildPath(stack, localName), "max_elements", $"元素总数超过上限 {limits.MaxElements}。"));
                            return new SvgValidationResult(false, issues);
                        }

                        if (depth > limits.MaxDepth)
                        {
                            issues.Add(new SvgValidationIssue(BuildPath(stack, localName), "max_depth", $"嵌套深度 {depth} 超过上限 {limits.MaxDepth}。"));
                            return new SvgValidationResult(false, issues);
                        }

                        var localOnly = localChart && localName is "text" or "tspan" or "marker";
                        if (!localOnly && ForbiddenExplicitElements.Contains(localName))
                        {
                            issues.Add(new SvgValidationIssue(BuildPath(stack, localName), "forbidden_element", $"禁止使用元素 <{localName}>。"));
                        }
                        else if (!localOnly && !AllowedElements.Contains(localName))
                        {
                            issues.Add(new SvgValidationIssue(BuildPath(stack, localName), "unknown_element", $"元素 <{localName}> 不在 LearnFast SVG 子集内。"));
                        }

                        ValidateAttributes(reader, stack, localName, limits, issues);

                        if (!isEmpty)
                        {
                            stack.Add(localName);
                            if (string.Equals(localName, "style", StringComparison.OrdinalIgnoreCase))
                            {
                                styleBuffer = new StringBuilder();
                            }
                        }

                        break;
                    }
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                        // 聚合同一 <style> 内所有 Text/CDATA 节点，防止经注释或相邻 CDATA 拆分绕过正则检测。
                        if (styleBuffer is not null)
                        {
                            styleBuffer.Append(reader.Value);
                        }

                        break;
                    case XmlNodeType.EndElement:
                        if (stack.Count > 0)
                        {
                            var closed = stack[^1];
                            if (styleBuffer is not null && string.Equals(closed, "style", StringComparison.OrdinalIgnoreCase))
                            {
                                ValidateCssContent(styleBuffer.ToString(), "/svg/style", issues);
                                styleBuffer = null;
                            }

                            stack.RemoveAt(stack.Count - 1);
                        }

                        break;
                }
            }
        }
        catch (XmlException ex)
        {
            issues.Add(new SvgValidationIssue("/", "xml_error", $"XML 解析失败（可能含 DTD 或格式非法）: {ex.Message}"));
        }

        if (!sawRootSvg && issues.Count == 0)
        {
            issues.Add(new SvgValidationIssue("/", "missing_root", "未找到 <svg> 根元素。"));
        }

        return new SvgValidationResult(issues.Count == 0, issues);
    }

    private static string BuildPath(List<string> stack, string localName) =>
        stack.Count == 0 ? $"/{localName}" : $"/{string.Join('/', stack)}/{localName}";

    private static void ValidateCssContent(string rawCss, string path, List<SvgValidationIssue> issues)
    {
        if (string.IsNullOrWhiteSpace(rawCss))
        {
            return;
        }

        // 剥离 CSS 注释并禁止反斜杠字符转义（例如 \75rl(...) 绕过 url() 检查）。
        var stripped = CssCommentRegex().Replace(rawCss, string.Empty);
        if (stripped.Contains('\\') || ForbiddenCssRegex().IsMatch(stripped))
        {
            issues.Add(new SvgValidationIssue(path, "forbidden_css", "内联 <style> 或样式属性不允许包含外链 url()、@import、CSS 转义或表达式。"));
        }
    }

    private static void ValidateAttributes(
        XmlReader reader,
        List<string> stack,
        string elementName,
        SvgProfileLimits limits,
        List<SvgValidationIssue> issues)
    {
        if (reader.AttributeCount > limits.MaxAttributesPerElement)
        {
            issues.Add(new SvgValidationIssue(BuildPath(stack, elementName), "max_attributes", $"属性数量 {reader.AttributeCount} 超过上限 {limits.MaxAttributesPerElement}。"));
        }

        if (!reader.MoveToFirstAttribute())
        {
            return;
        }

        do
        {
            var attrName = reader.Name;
            var attrLocalName = reader.LocalName;
            var attrValue = reader.Value ?? string.Empty;

            if (attrName.StartsWith("on", StringComparison.OrdinalIgnoreCase)
                || attrLocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new SvgValidationIssue(BuildPath(stack, elementName), "forbidden_event_attr", $"禁止事件属性 {attrName}。"));
            }

            if (string.Equals(attrLocalName, "base", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new SvgValidationIssue(BuildPath(stack, elementName), "forbidden_base_attr", $"禁止基准地址属性 {attrName}。"));
            }

            if (string.Equals(attrLocalName, "href", StringComparison.OrdinalIgnoreCase))
            {
                var trimmed = attrValue.Trim();
                if (!trimmed.StartsWith('#'))
                {
                    issues.Add(new SvgValidationIssue(BuildPath(stack, elementName), "external_link", $"href 仅允许页内引用 (#id)，禁止外部链接: {trimmed}"));
                }
            }

            if (string.Equals(attrLocalName, "style", StringComparison.OrdinalIgnoreCase))
            {
                ValidateCssContent(attrValue, BuildPath(stack, elementName), issues);
            }
            else if (attrValue.Contains("javascript:", StringComparison.OrdinalIgnoreCase)
                || ExternalUrlInValueRegex().IsMatch(attrValue))
            {
                issues.Add(new SvgValidationIssue(BuildPath(stack, elementName), "forbidden_url", $"属性 {attrName} 含有禁止的外部引用或脚本协议。"));
            }

            if (string.Equals(elementName, "path", StringComparison.OrdinalIgnoreCase)
                && string.Equals(attrLocalName, "d", StringComparison.OrdinalIgnoreCase))
            {
                var segmentCount = PathCommandRegex().Count(attrValue);
                if (segmentCount > limits.MaxPathSegments)
                {
                    issues.Add(new SvgValidationIssue(BuildPath(stack, elementName), "max_path_segments", $"路径命令段数 {segmentCount} 超过上限 {limits.MaxPathSegments}。"));
                }
            }
        }
        while (reader.MoveToNextAttribute());

        reader.MoveToElement();
    }

    [GeneratedRegex(@"/\*[\s\S]*?\*/", RegexOptions.CultureInvariant)]
    private static partial Regex CssCommentRegex();

    // 使用原子组 (?>...) 锁定引号与空白，防止 url('#grad1') 因回溯释放引号导致 (?!#) 误判合法页内引用。
    [GeneratedRegex(@"(@import|expression\s*\(|javascript:|url\s*\((?>\s*['""]?\s*)(?!#))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenCssRegex();

    [GeneratedRegex(@"url\s*\((?>\s*['""]?\s*)(?!#)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExternalUrlInValueRegex();

    [GeneratedRegex(@"[MmZzLlHhVvCcSsQqTtAa]", RegexOptions.CultureInvariant)]
    private static partial Regex PathCommandRegex();
}
