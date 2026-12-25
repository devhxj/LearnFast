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
/// <c>text</c>、<c>filter</c>、<c>mask</c>、<c>pattern</c> 与 <c>marker</c>。
/// 任何校验不通过的 SVG 均不得进入课程包。
/// </remarks>
public static partial class SvgProfileValidator
{
    private static readonly HashSet<string> AllowedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "svg", "g", "defs", "symbol", "use",
        "path", "rect", "circle", "ellipse", "line", "polyline", "polygon",
        "linearGradient", "radialGradient", "stop", "clipPath", "style"
    };

    private static readonly HashSet<string> ForbiddenExplicitElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "foreignObject", "text", "tspan", "filter", "mask", "pattern", "marker", "image", "iframe", "a"
    };

    public static SvgValidationResult Validate(string? svg, SvgProfileLimits? limits = null)
    {
        limits ??= SvgProfileLimits.Default;
        var issues = new List<SvgValidationIssue>();

        if (string.IsNullOrWhiteSpace(svg))
        {
            issues.Add(new SvgValidationIssue("/", "empty", "SVG 内容为空。"));
            return new SvgValidationResult(false, issues);
        }

        var byteCount = System.Text.Encoding.UTF8.GetByteCount(svg);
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

        var stack = new Stack<string>();
        var elementCount = 0;
        var sawRootSvg = false;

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
                        var path = stack.Count == 0 ? $"/{localName}" : $"/{string.Join('/', stack.Reverse())}/{localName}";

                        if (!sawRootSvg)
                        {
                            sawRootSvg = true;
                            if (!string.Equals(localName, "svg", StringComparison.OrdinalIgnoreCase))
                            {
                                issues.Add(new SvgValidationIssue(path, "root_not_svg", $"根元素必须为 svg，实际为 {localName}。"));
                            }
                        }

                        elementCount++;
                        if (elementCount > limits.MaxElements)
                        {
                            issues.Add(new SvgValidationIssue(path, "max_elements", $"元素总数超过上限 {limits.MaxElements}。"));
                            return new SvgValidationResult(false, issues);
                        }

                        if (depth > limits.MaxDepth)
                        {
                            issues.Add(new SvgValidationIssue(path, "max_depth", $"嵌套深度 {depth} 超过上限 {limits.MaxDepth}。"));
                            return new SvgValidationResult(false, issues);
                        }

                        if (ForbiddenExplicitElements.Contains(localName))
                        {
                            issues.Add(new SvgValidationIssue(path, "forbidden_element", $"禁止使用元素 <{localName}>。"));
                        }
                        else if (!AllowedElements.Contains(localName))
                        {
                            issues.Add(new SvgValidationIssue(path, "unknown_element", $"元素 <{localName}> 不在 LearnFast SVG 子集内。"));
                        }

                        ValidateAttributes(reader, path, localName, limits, issues);

                        if (!isEmpty)
                        {
                            stack.Push(localName);
                        }

                        break;
                    }
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                        if (stack.Count > 0 && string.Equals(stack.Peek(), "style", StringComparison.OrdinalIgnoreCase))
                        {
                            var css = reader.Value;
                            if (ForbiddenCssRegex().IsMatch(css))
                            {
                                issues.Add(new SvgValidationIssue("/svg/style", "forbidden_css", "内联 <style> 不允许包含外链 url()、@import 或表达式。"));
                            }
                        }

                        break;
                    case XmlNodeType.EndElement:
                        if (stack.Count > 0)
                        {
                            stack.Pop();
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

    private static void ValidateAttributes(
        XmlReader reader,
        string path,
        string elementName,
        SvgProfileLimits limits,
        List<SvgValidationIssue> issues)
    {
        if (reader.AttributeCount > limits.MaxAttributesPerElement)
        {
            issues.Add(new SvgValidationIssue(path, "max_attributes", $"属性数量 {reader.AttributeCount} 超过上限 {limits.MaxAttributesPerElement}。"));
        }

        if (!reader.MoveToFirstAttribute())
        {
            return;
        }

        do
        {
            var attrName = reader.Name;
            var attrValue = reader.Value ?? string.Empty;

            if (attrName.StartsWith("on", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new SvgValidationIssue(path, "forbidden_event_attr", $"禁止事件属性 {attrName}。"));
            }

            if (string.Equals(reader.LocalName, "href", StringComparison.OrdinalIgnoreCase))
            {
                var trimmed = attrValue.Trim();
                if (!trimmed.StartsWith('#'))
                {
                    issues.Add(new SvgValidationIssue(path, "external_link", $"href 仅允许页内引用 (#id)，禁止外部链接: {trimmed}"));
                }
            }

            if (attrValue.Contains("javascript:", StringComparison.OrdinalIgnoreCase)
                || ExternalUrlInValueRegex().IsMatch(attrValue))
            {
                issues.Add(new SvgValidationIssue(path, "forbidden_url", $"属性 {attrName} 含有禁止的外部引用或脚本协议。"));
            }

            if (string.Equals(elementName, "path", StringComparison.OrdinalIgnoreCase)
                && string.Equals(reader.LocalName, "d", StringComparison.OrdinalIgnoreCase))
            {
                var segmentCount = PathCommandRegex().Count(attrValue);
                if (segmentCount > limits.MaxPathSegments)
                {
                    issues.Add(new SvgValidationIssue(path, "max_path_segments", $"路径命令段数 {segmentCount} 超过上限 {limits.MaxPathSegments}。"));
                }
            }
        }
        while (reader.MoveToNextAttribute());

        reader.MoveToElement();
    }

    [GeneratedRegex(@"(@import|expression\s*\(|javascript:|url\s*\(\s*['""]?\s*(?!#))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForbiddenCssRegex();

    [GeneratedRegex(@"url\s*\(\s*['""]?\s*(?!#)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExternalUrlInValueRegex();

    [GeneratedRegex(@"[MmZzLlHhVvCcSsQqTtAa]", RegexOptions.CultureInvariant)]
    private static partial Regex PathCommandRegex();
}
