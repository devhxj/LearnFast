using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace LearnFast.Core.Grading;

/// <summary>表达式等价判定结果。</summary>
public enum ExpressionCompareStatus
{
    Equivalent,
    NotEquivalent,
    FormatError,
    InsufficientDomainPoints
}

/// <summary>
/// 数学表达式词法/AST 解析与多点数值采样等价引擎（纯托管，防栈溢出）。
/// </summary>
/// <remarks>
/// 与函数图像采样共用；支持四则、右结合幂、隐式乘法、阶乘、常用初等函数、希腊字母及常见 LaTeX 写法。
/// 含有 <c>gcd</c>、<c>comb</c> 或阶乘时自动切换整数采样点；<c>-x^2</c> 按数学惯例解析为 <c>-(x^2)</c>。
/// </remarks>
public static class MathExpressionEngine
{
    public const int MaxInputLength = 512;
    public const int MaxNestingDepth = 32;
    public const int MaxAstNodes = 256;
    private const double RelativeTolerance = 1e-6;
    private const double ZeroAbsoluteTolerance = 1e-9;
    private const int RequiredValidSamples = 12;

    private static readonly FrozenDictionary<string, string> LatexGreek = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["\\alpha"] = "alpha", ["\\beta"] = "beta", ["\\gamma"] = "gamma", ["\\delta"] = "delta",
        ["\\epsilon"] = "epsilon", ["\\theta"] = "theta", ["\\lambda"] = "lambda", ["\\mu"] = "mu",
        ["\\pi"] = "pi", ["\\rho"] = "rho", ["\\sigma"] = "sigma", ["\\phi"] = "phi", ["\\omega"] = "omega",
        ["α"] = "alpha", ["β"] = "beta", ["γ"] = "gamma", ["δ"] = "delta",
        ["ε"] = "epsilon", ["θ"] = "theta", ["λ"] = "lambda", ["μ"] = "mu",
        ["π"] = "pi", ["ρ"] = "rho", ["σ"] = "sigma", ["φ"] = "phi", ["ω"] = "omega"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenSet<string> KnownFunctions = new HashSet<string>(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "asin", "acos", "atan",
        "sinh", "cosh", "tanh", "sqrt", "abs", "ln", "log", "exp", "floor", "ceil",
        "gcd", "comb"
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> IntegerFunctions = new HashSet<string>(StringComparer.Ordinal) { "gcd", "comb" }
        .ToFrozenSet(StringComparer.Ordinal);

    public static bool TryParse(string? raw, out ExprNode? node, out string? error)
    {
        node = null;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
        {
            error = "表达式为空。";
            return false;
        }

        if (raw.Length > MaxInputLength)
        {
            error = $"表达式长度超过上限 {MaxInputLength}。";
            return false;
        }

        try
        {
            var normalized = NormalizeLatex(raw);
            var tokens = Tokenize(normalized);
            if (tokens.Count == 0)
            {
                error = "表达式不包含有效记号。";
                return false;
            }

            var parser = new Parser(tokens);
            node = parser.ParseExpression(0);
            if (!parser.IsAtEnd)
            {
                error = $"无法识别多余符号: {parser.Peek().Text}";
                node = null;
                return false;
            }

            return true;
        }
        catch (FormatException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool TryEvaluate(ExprNode node, IReadOnlyDictionary<string, double> env, out double value)
    {
        value = double.NaN;
        try
        {
            value = node.Evaluate(env);
            return double.IsFinite(value);
        }
        catch
        {
            return false;
        }
    }

    public static ExpressionCompareStatus AreEquivalent(
        string? expectedRaw,
        string? actualRaw,
        IReadOnlyList<string>? declaredVariables = null,
        IReadOnlyDictionary<string, (double Min, double Max, bool IntegerOnly)>? domains = null,
        int sampleCount = 48)
    {
        if (!TryParse(expectedRaw, out var expected, out _) || expected is null)
        {
            return ExpressionCompareStatus.FormatError;
        }

        if (!TryParse(actualRaw, out var actual, out _) || actual is null)
        {
            return ExpressionCompareStatus.FormatError;
        }

        // 结构完全一致时直接判等价，避免采样盲区。
        if (string.Equals(expected.CanonicalKey(), actual.CanonicalKey(), StringComparison.Ordinal))
        {
            return ExpressionCompareStatus.Equivalent;
        }

        var vars = new HashSet<string>(StringComparer.Ordinal);
        if (declaredVariables is not null)
        {
            foreach (var v in declaredVariables)
            {
                vars.Add(v.ToLowerInvariant());
            }
        }

        expected.CollectVariables(vars);
        actual.CollectVariables(vars);
        vars.Remove("pi");
        vars.Remove("e");

        var varList = vars.OrderBy(v => v, StringComparer.Ordinal).ToList();
        var forceInteger = expected.UsesIntegerOnlyDomain() || actual.UsesIntegerOnlyDomain();

        // 无自由变量时直接常量求值比对。
        if (varList.Count == 0)
        {
            var emptyEnv = new Dictionary<string, double>(StringComparer.Ordinal);
            var okE = TryEvaluate(expected, emptyEnv, out var ev);
            var okA = TryEvaluate(actual, emptyEnv, out var av);
            if (!okE || !okA)
            {
                return ExpressionCompareStatus.InsufficientDomainPoints;
            }

            return NumbersClose(ev, av) ? ExpressionCompareStatus.Equivalent : ExpressionCompareStatus.NotEquivalent;
        }

        var rng = new Random(20261225);
        var validPoints = 0;
        var invalidPoints = 0;
        var seenIntegerTuples = forceInteger ? new HashSet<string>(StringComparer.Ordinal) : null;
        var env = new Dictionary<string, double>(StringComparer.Ordinal);

        // 先放一组包含负数、零附近、正数的固定代表点，稳定暴露 |x| vs x 等经典反例；多变量按索引错位避免始终落在 x=y 对角线。
        double[] anchors = forceInteger ? [0, 1, 2, 3, 4, 5, 6] : [-5.3, -2.7, -1.3, -0.45, 0.35, 1.25, 2.4, 3.8, 5.1];
        var attempts = Math.Max(sampleCount, anchors.Length * 2);

        for (var i = 0; i < attempts; i++)
        {
            env.Clear();
            for (var vIdx = 0; vIdx < varList.Count; vIdx++)
            {
                var v = varList[vIdx];
                double min = -6.0, max = 6.0;
                var intOnly = forceInteger;
                if (domains is not null && domains.TryGetValue(v, out var dom))
                {
                    min = dom.Min;
                    max = dom.Max;
                    intOnly = intOnly || dom.IntegerOnly;
                }

                double val;
                if (intOnly)
                {
                    // 仅在表达式包含阶乘/组合数等非负整数函数时默认从 0 起步并封顶 12；显式声明的负整数或高区间保持原域。
                    var hasDeclaredDom = domains is not null && domains.ContainsKey(v);
                    var lo = (int)Math.Ceiling(hasDeclaredDom ? min : Math.Max(min, 0));
                    var hi = (int)Math.Floor(hasDeclaredDom ? Math.Min(max, forceInteger ? Math.Max(min + 12, 12) : max) : Math.Min(max, 12));
                    if (hi < lo)
                    {
                        hi = lo;
                    }

                    var anchorVal = anchors[(i + vIdx * 3) % anchors.Length];
                    val = i < anchors.Length && anchorVal >= lo && anchorVal <= hi
                        ? anchorVal
                        : rng.Next(lo, hi == int.MaxValue ? int.MaxValue : hi + 1);
                }
                else
                {
                    var anchorVal = anchors[(i + vIdx * 3) % anchors.Length];
                    val = i < anchors.Length && anchorVal >= min && anchorVal <= max
                        ? anchorVal
                        : min + rng.NextDouble() * (max - min);
                }

                env[v] = val;
            }

            if (seenIntegerTuples is not null)
            {
                var tupleKey = string.Join(',', varList.Select(v => env[v].ToString("G15", CultureInfo.InvariantCulture)));
                if (!seenIntegerTuples.Add(tupleKey))
                {
                    continue;
                }
            }

            var okE = TryEvaluate(expected, env, out var ev);
            var okA = TryEvaluate(actual, env, out var av);

            if (okE != okA)
            {
                // 若一侧在极点/溢出边界产生非有限值，容忍极少数边界点而非单点误杀；超过阈值则判定不等价。
                invalidPoints++;
                if (invalidPoints > 2)
                {
                    return ExpressionCompareStatus.NotEquivalent;
                }

                continue;
            }

            if (!okE)
            {
                continue;
            }

            if (!NumbersClose(ev, av))
            {
                return ExpressionCompareStatus.NotEquivalent;
            }

            validPoints++;
            if (validPoints >= Math.Min(sampleCount, 32) && !forceInteger)
            {
                break;
            }
        }

        var needed = forceInteger ? Math.Min(4, Math.Max(1, seenIntegerTuples?.Count ?? 4)) : Math.Min(RequiredValidSamples, sampleCount);
        return validPoints >= needed
            ? ExpressionCompareStatus.Equivalent
            : ExpressionCompareStatus.InsufficientDomainPoints;
    }

    /// <summary>为本地函数图像 Block 采样折线坐标点（跳过奇点/非有限值）。</summary>
    public static IReadOnlyList<(double X, double Y)> SampleCurve(
        string latexOrExpr,
        string variable,
        double xMin,
        double xMax,
        int sampleCount = 121)
    {
        if (!TryParse(latexOrExpr, out var node, out _) || node is null || sampleCount < 2 || xMax <= xMin)
        {
            return [];
        }

        var pts = new List<(double X, double Y)>(sampleCount);
        var env = new Dictionary<string, double>(StringComparer.Ordinal);
        var varName = variable.ToLowerInvariant();
        var step = (xMax - xMin) / (sampleCount - 1);

        for (var i = 0; i < sampleCount; i++)
        {
            var x = xMin + i * step;
            env[varName] = x;
            if (TryEvaluate(node, env, out var y))
            {
                pts.Add((x, y));
            }
        }

        return pts;
    }

    public static bool NumbersClose(
        double expected,
        double actual,
        double relativeTolerance = RelativeTolerance,
        double? absoluteTolerance = null)
    {
        if (!double.IsFinite(expected) || !double.IsFinite(actual))
        {
            return false;
        }

        var diff = Math.Abs(expected - actual);
        var absTol = absoluteTolerance ?? ZeroAbsoluteTolerance;
        if (Math.Abs(expected) <= ZeroAbsoluteTolerance)
        {
            return diff <= Math.Max(absTol, relativeTolerance * 1e-3);
        }

        return diff <= Math.Max(absTol, Math.Abs(expected) * relativeTolerance);
    }

    private static string NormalizeLatex(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith("$$", StringComparison.Ordinal) && s.EndsWith("$$", StringComparison.Ordinal) && s.Length > 4)
        {
            s = s[2..^2];
        }
        else if (s.StartsWith('$') && s.EndsWith('$') && s.Length > 2)
        {
            s = s[1..^1];
        }

        var hasBackslash = s.Contains('\\');
        var hasNonAscii = false;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] > 0x7F)
            {
                hasNonAscii = true;
                break;
            }
        }

        if (!hasBackslash && !hasNonAscii)
        {
            return s.AsSpan().IndexOfAny('{', '}') >= 0 ? s.Replace('{', '(').Replace('}', ')') : s;
        }

        if (hasNonAscii)
        {
            s = s.Replace("−", "-", StringComparison.Ordinal)
                 .Replace("×", "*", StringComparison.Ordinal)
                 .Replace("·", "*", StringComparison.Ordinal)
                 .Replace("÷", "/", StringComparison.Ordinal)
                 .Replace("（", "(", StringComparison.Ordinal)
                 .Replace("）", ")", StringComparison.Ordinal);
        }

        if (hasBackslash)
        {
            s = s.Replace("\\cdot", "*", StringComparison.Ordinal)
                 .Replace("\\times", "*", StringComparison.Ordinal)
                 .Replace("\\left", "", StringComparison.Ordinal)
                 .Replace("\\right", "", StringComparison.Ordinal);

            s = ExpandFrac(s);
            s = ExpandSqrt(s);

            foreach (var fn in KnownFunctions)
            {
                if (s.Contains(fn, StringComparison.Ordinal))
                {
                    s = s.Replace($"\\{fn}", fn, StringComparison.Ordinal);
                }
            }
        }

        foreach (var (latex, name) in LatexGreek)
        {
            if (s.Contains(latex, StringComparison.Ordinal))
            {
                s = s.Replace(latex, $" {name} ", StringComparison.Ordinal);
            }
        }

        return s.Replace('{', '(').Replace('}', ')');
    }

    private static string ExpandFrac(string input)
    {
        var s = input;
        var guard = 0;
        while (guard++ < 16)
        {
            var idx = s.IndexOf("\\frac", StringComparison.Ordinal);
            if (idx < 0)
            {
                break;
            }

            var pos = idx + 5;
            while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
            if (!TryReadBraceGroup(s, pos, out var num, out var afterNum))
            {
                throw new FormatException("\\frac 分子大括号格式无效。");
            }

            pos = afterNum;
            while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
            if (!TryReadBraceGroup(s, pos, out var den, out var afterDen))
            {
                throw new FormatException("\\frac 分母大括号格式无效。");
            }

            s = $"{s.AsSpan(0, idx)}(({num})/({den})){s.AsSpan(afterDen)}";
        }

        return s;
    }

    private static string ExpandSqrt(string input)
    {
        var s = input;
        var guard = 0;
        while (guard++ < 16)
        {
            var idx = s.IndexOf("\\sqrt", StringComparison.Ordinal);
            if (idx < 0)
            {
                break;
            }

            var pos = idx + 5;
            while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
            string? degree = null;
            if (pos < s.Length && s[pos] == '[')
            {
                var close = s.IndexOf(']', pos + 1);
                if (close < 0)
                {
                    throw new FormatException("\\sqrt 根指数方括号未闭合。");
                }

                degree = s[(pos + 1)..close];
                pos = close + 1;
                while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
            }

            if (!TryReadBraceGroup(s, pos, out var body, out var afterBody))
            {
                throw new FormatException("\\sqrt 被开方数大括号格式无效。");
            }

            var replacement = degree is null
                ? $"sqrt({body})"
                : $"(({body})^(1/({degree})))";
            s = string.Concat(s.AsSpan(0, idx), replacement, s.AsSpan(afterBody));
        }

        return s;
    }

    private static bool TryReadBraceGroup(string s, int start, out string inner, out int endExclusive)
    {
        inner = string.Empty;
        endExclusive = start;
        if (start >= s.Length || s[start] != '{')
        {
            return false;
        }

        var depth = 0;
        for (var i = start; i < s.Length; i++)
        {
            if (s[i] == '{') depth++;
            else if (s[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    inner = s[(start + 1)..i];
                    endExclusive = i + 1;
                    return true;
                }
            }
        }

        return false;
    }

    private enum TokenKind { Number, Identifier, Operator, LParen, RParen, Comma, Bang }
    private sealed record Token(TokenKind Kind, string Text);

    private static List<Token> Tokenize(string s)
    {
        var raw = new List<Token>();
        var i = 0;
        while (i < s.Length)
        {
            var ch = s[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            if (char.IsDigit(ch) || (ch == '.' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
            {
                var start = i;
                while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                // 支持科学计数法（如 1e-3、2.5E+4）：仅当 e/E 后紧跟可选符号与数字时归入数字词元，避免误吞 2e（自然常数）。
                if (i < s.Length && (s[i] is 'e' or 'E'))
                {
                    var expPos = i + 1;
                    if (expPos < s.Length && (s[expPos] is '+' or '-'))
                    {
                        expPos++;
                    }

                    if (expPos < s.Length && char.IsDigit(s[expPos]))
                    {
                        i = expPos;
                        while (i < s.Length && char.IsDigit(s[i])) i++;
                    }
                }

                raw.Add(new Token(TokenKind.Number, s[start..i]));
                continue;
            }

            if (char.IsLetter(ch))
            {
                var start = i;
                while (i < s.Length && (char.IsLetter(s[i]) || s[i] == '_')) i++;
                var ident = s[start..i].ToLowerInvariant();
                if (KnownFunctions.Contains(ident) || ident is "pi")
                {
                    raw.Add(new Token(TokenKind.Identifier, ident));
                }
                else
                {
                    // 单字符变量紧连（如 xy）拆为独立标识并由后续逻辑补隐式乘号。
                    if (ident.Length > 1 && IsGreekWord(ident))
                    {
                        raw.Add(new Token(TokenKind.Identifier, ident));
                    }
                    else
                    {
                        foreach (var c in ident)
                        {
                            raw.Add(new Token(TokenKind.Identifier, c.ToString()));
                        }
                    }
                }

                continue;
            }

            switch (ch)
            {
                case '+' or '-' or '*' or '/' or '^':
                    raw.Add(new Token(TokenKind.Operator, ch.ToString()));
                    break;
                case '(':
                    raw.Add(new Token(TokenKind.LParen, "("));
                    break;
                case ')':
                    raw.Add(new Token(TokenKind.RParen, ")"));
                    break;
                case ',':
                    raw.Add(new Token(TokenKind.Comma, ","));
                    break;
                case '!':
                    raw.Add(new Token(TokenKind.Bang, "!"));
                    break;
                default:
                    throw new FormatException($"不支持的字符: '{ch}'");
            }

            i++;
        }

        // 插入隐式乘号：如 2x、2(x+1)、(x)(y)、x sin(x)、x! y。
        var withImplicit = new List<Token>(raw.Count * 2);
        for (var idx = 0; idx < raw.Count; idx++)
        {
            var cur = raw[idx];
            withImplicit.Add(cur);
            if (idx + 1 >= raw.Count)
            {
                break;
            }

            var next = raw[idx + 1];
            var curEndsValue = cur.Kind is TokenKind.Number or TokenKind.RParen or TokenKind.Bang
                || (cur.Kind == TokenKind.Identifier && !KnownFunctions.Contains(cur.Text));
            var nextStartsValue = next.Kind is TokenKind.Identifier or TokenKind.LParen or TokenKind.Number;
            if (curEndsValue && nextStartsValue)
            {
                withImplicit.Add(new Token(TokenKind.Operator, "*"));
            }
        }

        return withImplicit;
    }

    private static bool IsGreekWord(string ident) =>
        ident is "alpha" or "beta" or "gamma" or "delta" or "epsilon" or "theta" or "lambda" or "mu" or "rho" or "sigma" or "phi" or "omega";

    private sealed class Parser(List<Token> tokens)
    {
        private int _pos;
        private int _nodeCount;

        public bool IsAtEnd => _pos >= tokens.Count;
        public Token Peek() => tokens[_pos];
        private Token Consume() => tokens[_pos++];
        private void CountNode()
        {
            if (++_nodeCount > MaxAstNodes)
            {
                throw new FormatException($"表达式语法树节点数超过上限 {MaxAstNodes}。");
            }
        }

        public ExprNode ParseExpression(int depth)
        {
            CheckDepth(depth);
            var node = ParseTerm(depth + 1);
            while (!IsAtEnd && Peek().Kind == TokenKind.Operator && Peek().Text is "+" or "-")
            {
                var op = Consume().Text;
                var right = ParseTerm(depth + 1);
                CountNode();
                node = new BinaryNode(op, node, right);
            }

            return node;
        }

        private ExprNode ParseTerm(int depth)
        {
            CheckDepth(depth);
            var node = ParseUnary(depth + 1);
            while (!IsAtEnd && Peek().Kind == TokenKind.Operator && Peek().Text is "*" or "/")
            {
                var op = Consume().Text;
                var right = ParseUnary(depth + 1);
                CountNode();
                node = new BinaryNode(op, node, right);
            }

            return node;
        }

        private ExprNode ParseUnary(int depth)
        {
            CheckDepth(depth);
            if (!IsAtEnd && Peek().Kind == TokenKind.Operator && Peek().Text is "+" or "-")
            {
                var op = Consume().Text;
                var operand = ParseUnary(depth + 1);
                return op == "-" ? new UnaryMinusNode(operand) : operand;
            }

            return ParsePower(depth + 1);
        }

        private ExprNode ParsePower(int depth)
        {
            CheckDepth(depth);
            var left = ParsePostfix(depth + 1);
            if (!IsAtEnd && Peek().Kind == TokenKind.Operator && Peek().Text == "^")
            {
                Consume();
                var right = ParseUnary(depth + 1); // 右结合且允许 2^-3
                return new BinaryNode("^", left, right);
            }

            return left;
        }

        private ExprNode ParsePostfix(int depth)
        {
            var node = ParsePrimary(depth);
            while (!IsAtEnd && Peek().Kind == TokenKind.Bang)
            {
                Consume();
                node = new FactorialNode(node);
            }

            return node;
        }

        private ExprNode ParsePrimary(int depth)
        {
            CheckDepth(depth);
            if (IsAtEnd)
            {
                throw new FormatException("表达式意外结束。");
            }

            var tok = Consume();
            switch (tok.Kind)
            {
                case TokenKind.Number:
                    if (!double.TryParse(tok.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) || !double.IsFinite(num))
                    {
                        throw new FormatException($"非法数字: {tok.Text}");
                    }

                    return new NumberNode(num);
                case TokenKind.LParen:
                    var inner = ParseExpression(depth + 1);
                    if (IsAtEnd || Consume().Kind != TokenKind.RParen)
                    {
                        throw new FormatException("缺少右括号 ')'。");
                    }

                    return inner;
                case TokenKind.Identifier:
                    if (KnownFunctions.Contains(tok.Text))
                    {
                        if (IsAtEnd || Consume().Kind != TokenKind.LParen)
                        {
                            throw new FormatException($"函数 {tok.Text} 后缺少 '('。");
                        }

                        var args = new List<ExprNode>();
                        if (!IsAtEnd && Peek().Kind != TokenKind.RParen)
                        {
                            args.Add(ParseExpression(depth + 1));
                            while (!IsAtEnd && Peek().Kind == TokenKind.Comma)
                            {
                                Consume();
                                args.Add(ParseExpression(depth + 1));
                            }
                        }

                        if (IsAtEnd || Consume().Kind != TokenKind.RParen)
                        {
                            throw new FormatException($"函数 {tok.Text} 缺少右括号 ')'。");
                        }

                        ValidateArity(tok.Text, args.Count);
                        return new FunctionNode(tok.Text, args);
                    }

                    return new VariableNode(tok.Text);
                default:
                    throw new FormatException($"意外记号: {tok.Text}");
            }
        }

        private static void CheckDepth(int depth)
        {
            if (depth > MaxNestingDepth)
            {
                throw new FormatException($"表达式嵌套深度超过上限 {MaxNestingDepth}。");
            }
        }

        private static void ValidateArity(string fn, int count)
        {
            var expected = IntegerFunctions.Contains(fn) ? 2 : 1;
            if (count != expected)
            {
                throw new FormatException($"函数 {fn} 需要 {expected} 个参数，实际为 {count}。");
            }
        }
    }

    /// <summary>用括号呈现实解析树，保留学习者的左右操作数顺序。等价判定用的规范键会交换加数和因子，不能作为预览。</summary>
    public static string Describe(ExprNode node) => node switch
    {
        NumberNode number => number.Value.ToString("R", CultureInfo.InvariantCulture),
        VariableNode variable => variable.Name == "pi" ? "π" : variable.Name,
        UnaryMinusNode negative => $"(−{Describe(negative.Operand)})",
        FactorialNode factorial => $"({Describe(factorial.Operand)}!)",
        BinaryNode binary => $"({Describe(binary.Left)} {Symbol(binary.Op)} {Describe(binary.Right)})",
        FunctionNode function => $"{function.Name}({string.Join(", ", function.Args.Select(Describe))})",
        _ => node.CanonicalKey()
    };

    private static string Symbol(string op) => op switch { "*" => "×", "/" => "÷", "-" => "−", _ => op };

    public abstract record ExprNode
    {
        public abstract double Evaluate(IReadOnlyDictionary<string, double> env);
        public abstract void CollectVariables(HashSet<string> vars);
        public abstract bool UsesIntegerOnlyDomain();
        public abstract string CanonicalKey();
    }

    private sealed record NumberNode(double Value) : ExprNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> env) => Value;
        public override void CollectVariables(HashSet<string> vars) { }
        public override bool UsesIntegerOnlyDomain() => false;
        public override string CanonicalKey() => Value.ToString("G12", CultureInfo.InvariantCulture);
    }

    private sealed record VariableNode(string Name) : ExprNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> env) => Name switch
        {
            "pi" => Math.PI,
            "e" => Math.E,
            _ => env.TryGetValue(Name, out var v) ? v : throw new InvalidOperationException($"未知变量: {Name}")
        };

        public override void CollectVariables(HashSet<string> vars) => vars.Add(Name);
        public override bool UsesIntegerOnlyDomain() => false;
        public override string CanonicalKey() => Name;
    }

    private sealed record UnaryMinusNode(ExprNode Operand) : ExprNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> env) => -Operand.Evaluate(env);
        public override void CollectVariables(HashSet<string> vars) => Operand.CollectVariables(vars);
        public override bool UsesIntegerOnlyDomain() => Operand.UsesIntegerOnlyDomain();
        public override string CanonicalKey() => $"(-{Operand.CanonicalKey()})";
    }

    private sealed record FactorialNode(ExprNode Operand) : ExprNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> env)
        {
            var v = Operand.Evaluate(env);
            if (!double.IsFinite(v) || Math.Abs(v - Math.Round(v)) > 1e-9 || v < 0 || v > 170)
            {
                return double.NaN;
            }

            var n = (int)Math.Round(v);
            var res = 1.0;
            for (var i = 2; i <= n; i++) res *= i;
            return res;
        }

        public override void CollectVariables(HashSet<string> vars) => Operand.CollectVariables(vars);
        public override bool UsesIntegerOnlyDomain() => true;
        public override string CanonicalKey() => $"({Operand.CanonicalKey()}!)";
    }

    private sealed record BinaryNode(string Op, ExprNode Left, ExprNode Right) : ExprNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> env)
        {
            var l = Left.Evaluate(env);
            var r = Right.Evaluate(env);
            return Op switch
            {
                "+" => l + r,
                "-" => l - r,
                "*" => l * r,
                "/" => Math.Abs(r) <= 1e-12 ? double.NaN : l / r,
                "^" => Math.Pow(l, r),
                _ => double.NaN
            };
        }

        public override void CollectVariables(HashSet<string> vars)
        {
            Left.CollectVariables(vars);
            Right.CollectVariables(vars);
        }

        public override bool UsesIntegerOnlyDomain() => Left.UsesIntegerOnlyDomain() || Right.UsesIntegerOnlyDomain();

        public override string CanonicalKey()
        {
            // 先缓存左右子树规范键，避免对 +/* 重复递归引发 O(2^N) 指数爆炸（例如 1+1+...+1 长链）。
            var lk = Left.CanonicalKey();
            var rk = Right.CanonicalKey();
            if (Op is "+" or "*" && string.CompareOrdinal(lk, rk) > 0)
            {
                return $"({rk}{Op}{lk})";
            }

            return $"({lk}{Op}{rk})";
        }
    }

    private sealed record FunctionNode(string Name, IReadOnlyList<ExprNode> Args) : ExprNode
    {
        public override double Evaluate(IReadOnlyDictionary<string, double> env)
        {
            var a = Args[0].Evaluate(env);
            return Name switch
            {
                "sin" => Math.Sin(a),
                "cos" => Math.Cos(a),
                "tan" => Math.Abs(Math.Cos(a)) <= 1e-9 ? double.NaN : Math.Tan(a),
                "asin" => Math.Asin(a),
                "acos" => Math.Acos(a),
                "atan" => Math.Atan(a),
                "sinh" => Math.Sinh(a),
                "cosh" => Math.Cosh(a),
                "tanh" => Math.Tanh(a),
                "sqrt" => a < 0 ? double.NaN : Math.Sqrt(a),
                "abs" => Math.Abs(a),
                "ln" => a <= 0 ? double.NaN : Math.Log(a),
                "log" => a <= 0 ? double.NaN : Math.Log10(a),
                "exp" => Math.Exp(a),
                "floor" => Math.Floor(a),
                "ceil" => Math.Ceiling(a),
                "gcd" => ComputeGcd(a, Args[1].Evaluate(env)),
                "comb" => ComputeComb(a, Args[1].Evaluate(env)),
                _ => double.NaN
            };
        }

        public override void CollectVariables(HashSet<string> vars)
        {
            foreach (var arg in Args) arg.CollectVariables(vars);
        }

        public override bool UsesIntegerOnlyDomain() =>
            IntegerFunctions.Contains(Name) || Args.Any(arg => arg.UsesIntegerOnlyDomain());

        public override string CanonicalKey() => $"{Name}({string.Join(',', Args.Select(x => x.CanonicalKey()))})";

        private static double ComputeGcd(double x, double y)
        {
            if (Math.Abs(x - Math.Round(x)) > 1e-9 || Math.Abs(y - Math.Round(y)) > 1e-9) return double.NaN;
            var a = Math.Abs((long)Math.Round(x));
            var b = Math.Abs((long)Math.Round(y));
            while (b != 0)
            {
                (a, b) = (b, a % b);
            }

            return a;
        }

        private static double ComputeComb(double x, double y)
        {
            if (Math.Abs(x - Math.Round(x)) > 1e-9 || Math.Abs(y - Math.Round(y)) > 1e-9) return double.NaN;
            var n = (int)Math.Round(x);
            var k = (int)Math.Round(y);
            // 负整数或超界值不在定义域内；对 0 <= n < k 按组合数学通用约定取 0（与 Python math.comb / SymPy binomial 一致）。
            if (k < 0 || n < 0 || n > 60) return double.NaN;
            if (k > n) return 0.0;
            k = Math.Min(k, n - k);
            var res = 1.0;
            for (var i = 1; i <= k; i++)
            {
                res = res * (n - k + i) / i;
            }

            return Math.Round(res);
        }
    }
}
