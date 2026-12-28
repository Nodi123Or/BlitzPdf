using System.Collections;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using BlitzPdf.Data;

namespace BlitzPdf.Templates;

/// <summary>State of a single render: root data, variables, culture, current time.</summary>
internal sealed class RenderContext(DataItem root, Dictionary<string, DataItem> variables, CultureInfo culture, DateTime now, PdfTemplate template)
{
    public DataItem Root { get; } = root;
    public Dictionary<string, DataItem> Variables { get; } = variables;
    public CultureInfo Culture { get; } = culture;
    public DateTime Now { get; } = now;
    public PdfTemplate Template { get; } = template;
}

/// <summary>Variable chain (foreach, let, component parameters). The value is mutable because of &lt;set&gt;.</summary>
internal sealed class Scope(Scope? parent, string name, DataItem value)
{
    public Scope? Parent { get; } = parent;
    public string Name { get; } = name;
    public DataItem Value { get; set; } = value;

    public static Scope? Find(Scope? scope, string name)
    {
        for (var s = scope; s is not null; s = s.Parent)
            if (string.Equals(s.Name, name, StringComparison.Ordinal))
                return s;
        return null;
    }
}

/// <summary>Expression tree node. No eval or scripting: only paths, operators and a fixed set of functions.</summary>
internal abstract class Expr
{
    public abstract DataItem Eval(Scope? scope, RenderContext ctx);

    /// <summary>For expressions with operands: every one is a call deeper, and "1+1+1…" is as deep as it is long.</summary>
    protected static void CheckStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new InvalidOperationException($"The expression is {StackGuard.TooDeep}.");
    }
}

internal sealed class ConstantExpr(object? value) : Expr
{
    private readonly DataItem _item = DataItem.From(value);
    public object? Value { get; } = value;
    public override DataItem Eval(Scope? scope, RenderContext ctx) => _item;
}

/// <summary>Name: a scope variable, a render variable, <c>now</c> or a field of the root data.</summary>
internal sealed class NameExpr(string name) : Expr
{
    private readonly MemberCache _root = new(name);

    public string Name { get; } = name;

    public override DataItem Eval(Scope? scope, RenderContext ctx)
    {
        if (Scope.Find(scope, Name) is { } s)
            return s.Value;
        if (ctx.Variables.TryGetValue(Name, out var v))
            return v;
        switch (Name)
        {
            case "$root":
                return ctx.Root;
            case "now":
                return DataItem.From(ctx.Now);
        }
        return _root.Get(ctx.Root);
    }
}

/// <summary>Field resolved once per accessor (not per value): <c>r.Name</c> in a loop is just a getter call.</summary>
internal sealed class MemberCache(string name)
{
    private sealed record Entry(IDataAccessor Accessor, IMemberAccessor? Member);

    private Entry? _entry;

    public DataItem Get(DataItem target)
    {
        var accessor = target.Accessor;
        var entry = _entry;
        if (entry is null || !ReferenceEquals(entry.Accessor, accessor))
            _entry = entry = new Entry(accessor, accessor.GetMember(name));
        if (entry.Member is { } member)
            return member.GetValue(target.Value);
        // Lists have no fields; count/length are handy in expressions (items.count).
        if (target.Kind == DataKind.List && name is "count" or "Count" or "length" or "Length")
            return DataItem.From(target.Count);
        return DataItem.Null;
    }
}

internal sealed class MemberExpr(Expr target, string name) : Expr
{
    private readonly MemberCache _cache = new(name);

    public override DataItem Eval(Scope? scope, RenderContext ctx)
    {
        CheckStack();
        var t = target.Eval(scope, ctx);
        return t.Value is null ? DataItem.Null : _cache.Get(t);
    }
}

internal sealed class IndexExpr(Expr target, Expr index) : Expr
{
    public override DataItem Eval(Scope? scope, RenderContext ctx)
    {
        CheckStack();
        var t = target.Eval(scope, ctx);
        if (t.Value is null)
            return DataItem.Null;
        var key = index.Eval(scope, ctx).Scalar;
        if (key is string name)
            return t[name];
        if (Values.TryNumber(key, out var n) && t.Kind == DataKind.List)
        {
            var i = (int)n.Decimal;
            if (t.Value is IList list)
                return i >= 0 && i < list.Count ? DataItem.From(list[i]) : DataItem.Null;
            return t.Items.ElementAtOrDefault(i);
        }
        return DataItem.Null;
    }
}

internal sealed class UnaryExpr(char op, Expr operand) : Expr
{
    public override DataItem Eval(Scope? scope, RenderContext ctx)
    {
        CheckStack();
        var v = operand.Eval(scope, ctx);
        if (op == '!')
            return DataItem.From(!Values.IsTruthy(v));
        var s = v.Scalar;
        if (!Values.TryNumber(s, out var n))
            return DataItem.Null;
        return DataItem.From(n.IsDouble ? -n.Double : n.IsIntegral ? (object)(long)-n.Decimal : -n.Decimal);
    }
}

internal sealed class LogicalExpr(bool and, Expr left, Expr right) : Expr
{
    public override DataItem Eval(Scope? scope, RenderContext ctx)
    {
        CheckStack();
        var l = Values.IsTruthy(left.Eval(scope, ctx));
        if (and ? !l : l)
            return DataItem.From(l);
        return DataItem.From(Values.IsTruthy(right.Eval(scope, ctx)));
    }
}

internal sealed class BinaryExpr(string op, Expr left, Expr right) : Expr
{
    public override DataItem Eval(Scope? scope, RenderContext ctx)
    {
        CheckStack();
        var l = left.Eval(scope, ctx).Scalar;
        var r = right.Eval(scope, ctx).Scalar;
        switch (op)
        {
            case "==": return DataItem.From(Values.AreEqual(l, r));
            case "!=": return DataItem.From(!Values.AreEqual(l, r));
            case "<": return DataItem.From(Values.Compare(l, r) is < 0);
            case "<=": return DataItem.From(Values.Compare(l, r) is <= 0);
            case ">": return DataItem.From(Values.Compare(l, r) is > 0);
            case ">=": return DataItem.From(Values.Compare(l, r) is >= 0);
        }

        if (op == "+" && (l is string || r is string))
            return DataItem.From(Values.ToText(l, null, ctx.Culture) + Values.ToText(r, null, ctx.Culture));
        if (!Values.TryNumber(l, out var a) || !Values.TryNumber(r, out var b))
            return DataItem.Null;

        if (a.IsDouble || b.IsDouble)
        {
            double x = a.Double, y = b.Double;
            return DataItem.From(op switch { "+" => x + y, "-" => x - y, "*" => x * y, "/" => x / y, _ => x % y });
        }
        decimal p = a.Decimal, q = b.Decimal;
        if (op is "/" or "%" && q == 0)
            return DataItem.Null;
        var result = op switch { "+" => p + q, "-" => p - q, "*" => p * q, "/" => p / q, _ => p % q };
        return DataItem.From(a.IsIntegral && b.IsIntegral && op != "/" && result is >= long.MinValue and <= long.MaxValue ? (object)(long)result : result);
    }
}

internal sealed class IfExpr(Expr test, Expr then, Expr otherwise) : Expr
{
    public override DataItem Eval(Scope? scope, RenderContext ctx)
    {
        CheckStack();
        return Values.IsTruthy(test.Eval(scope, ctx)) ? then.Eval(scope, ctx) : otherwise.Eval(scope, ctx);
    }
}

internal sealed class CallExpr(string name, Func<DataItem[], RenderContext, DataItem> function, Expr[] args) : Expr
{
    public string Name { get; } = name;

    public override DataItem Eval(Scope? scope, RenderContext ctx)
    {
        CheckStack();
        var values = new DataItem[args.Length];
        for (var i = 0; i < args.Length; i++)
            values[i] = args[i].Eval(scope, ctx);
        return function(values, ctx);
    }
}

/// <summary>Scalar conversions and comparisons.</summary>
internal static class Values
{
    public readonly record struct Number(decimal Decimal, double Double, bool IsDouble, bool IsIntegral);

    public static bool TryNumber(object? value, out Number number)
    {
        switch (value)
        {
            case int or long or short or byte or sbyte or ushort or uint:
                var l = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                number = new Number(l, l, false, true);
                return true;
            case ulong u:
                number = new Number(u, u, false, true);
                return true;
            case decimal d:
                number = new Number(d, (double)d, false, false);
                return true;
            case double or float:
                var f = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                number = double.IsFinite(f) && Math.Abs(f) < 7.9e27 ? new Number((decimal)f, f, true, false) : new Number(0, f, true, false);
                return true;
            default:
                number = default;
                return false;
        }
    }

    public static bool IsTruthy(DataItem item) => item.Kind switch
    {
        DataKind.Null => false,
        DataKind.List => item.Items.Any(),
        DataKind.Object => true,
        _ => item.Scalar switch
        {
            bool b => b,
            string s => s.Length > 0,
            var v when TryNumber(v, out var n) => n.IsDouble ? n.Double != 0 : n.Decimal != 0,
            _ => true,
        },
    };

    public static bool AreEqual(object? a, object? b)
    {
        if (a is null || b is null)
            return a is null && b is null || a is string { Length: 0 } || b is string { Length: 0 };
        if (TryNumber(a, out var x) && TryNumber(b, out var y))
            return x.IsDouble || y.IsDouble ? x.Double == y.Double : x.Decimal == y.Decimal;
        if (a is Enum || b is Enum)
            return string.Equals(a.ToString(), b.ToString(), StringComparison.OrdinalIgnoreCase);
        return a.Equals(b);
    }

    /// <summary>Compares values of the same kind; null if they are not comparable.</summary>
    public static int? Compare(object? a, object? b)
    {
        if (a is null || b is null)
            return null;
        if (TryNumber(a, out var x) && TryNumber(b, out var y))
            return x.IsDouble || y.IsDouble ? x.Double.CompareTo(y.Double) : x.Decimal.CompareTo(y.Decimal);
        if (a is string s && b is string t)
            return string.CompareOrdinal(s, t);
        if (a.GetType() == b.GetType() && a is IComparable c)
            return c.CompareTo(b);
        return null;
    }

    public static string ToText(object? value, string? format, IFormatProvider provider) => value switch
    {
        null => "",
        string s => s,
        IFormattable f => f.ToString(format, provider),
        _ => value.ToString() ?? "",
    };

    public static string ToText(DataItem item, string? format, IFormatProvider provider) => item.Kind switch
    {
        DataKind.Scalar => ToText(item.Scalar, format, provider),
        DataKind.Null => "",
        // A list in text: items separated by commas (e.g. {party.AddressLines}).
        DataKind.List => string.Join(", ", item.Items.Select(i => ToText(i, format, provider))),
        _ => item.Value?.ToString() ?? "",
    };
}

/// <summary>Result of <c>group(list, 'Field')</c>: a list of the group's items with a <c>key</c> field.</summary>
internal sealed class TemplateGroup(DataItem key, List<DataItem> items)
{
    public DataItem Key { get; } = key;
    public List<DataItem> Items { get; } = items;

    static TemplateGroup() => DataAccessors.Register<TemplateGroup>(Accessor.Instance);

    public static void EnsureRegistered() { }

    private sealed class Accessor : IDataAccessor
    {
        public static readonly Accessor Instance = new();
        private static readonly IMemberAccessor KeyMember = new Member("key", g => g.Key);
        private static readonly IMemberAccessor ItemsMember = new Member("items", g => DataItem.From(g.Items));
        private static readonly IMemberAccessor CountMember = new Member("count", g => DataItem.From(g.Items.Count));

        public DataKind GetKind(object? value) => value is null ? DataKind.Null : DataKind.List;

        public IMemberAccessor? GetMember(string name) => name.ToLowerInvariant() switch
        {
            "key" => KeyMember,
            "items" => ItemsMember,
            "count" or "length" => CountMember,
            _ => null,
        };

        public IEnumerable<DataItem> GetItems(object? value) => value is TemplateGroup g ? g.Items : [];

        public object? GetScalar(object? value) => null;

        private sealed class Member(string name, Func<TemplateGroup, DataItem> get) : IMemberAccessor
        {
            public string Name => name;
            public DataItem GetValue(object? instance) => instance is TemplateGroup g ? get(g) : DataItem.Null;
        }
    }
}

/// <summary>Fixed set of template functions.</summary>
internal static class Functions
{
    private static readonly Dictionary<string, (int Min, int Max, Func<DataItem[], RenderContext, DataItem> Body)> s_functions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["count"] = (1, 1, (a, _) => DataItem.From(a[0].Kind == DataKind.List ? a[0].Count : a[0].IsNull ? 0 : 1)),
            ["sum"] = (1, 2, (a, _) => Aggregate(a, Sum)),
            ["min"] = (1, 2, (a, _) => Aggregate(a, items => items.Select(i => i.Scalar).Where(v => v is not null).Aggregate((object?)null, (m, v) => m is null || Values.Compare(v, m) < 0 ? v : m))),
            ["max"] = (1, 2, (a, _) => Aggregate(a, items => items.Select(i => i.Scalar).Where(v => v is not null).Aggregate((object?)null, (m, v) => m is null || Values.Compare(v, m) > 0 ? v : m))),
            ["group"] = (2, 2, (a, _) => Group(a[0], a[1].ToString())),
            ["first"] = (1, 1, (a, _) => a[0].Items.FirstOrDefault()),
            ["last"] = (1, 1, (a, _) => a[0].Items.LastOrDefault()),
            ["empty"] = (1, 1, (a, _) => DataItem.From(!Values.IsTruthy(a[0]))),
            ["join"] = (1, 2, (a, ctx) => DataItem.From(string.Join(a.Length > 1 ? a[1].ToString() : ", ", a[0].Items.Select(i => Values.ToText(i, null, ctx.Culture))))),
            ["url"] = (1, 1, (a, _) => DataItem.From(Url(a[0].ToString()))),
            ["upper"] = (1, 1, (a, ctx) => DataItem.From(Text(a[0], ctx).ToUpper(ctx.Culture))),
            ["lower"] = (1, 1, (a, ctx) => DataItem.From(Text(a[0], ctx).ToLower(ctx.Culture))),
            ["trim"] = (1, 1, (a, ctx) => DataItem.From(Text(a[0], ctx).Trim())),
            ["replace"] = (3, 3, (a, ctx) => DataItem.From(Text(a[0], ctx).Replace(a[1].ToString(), a[2].ToString(), StringComparison.Ordinal))),
            ["format"] = (2, 2, (a, ctx) => DataItem.From(Values.ToText(a[0], a[1].ToString(), ctx.Culture))),
            ["round"] = (1, 2, (a, _) => Round(a)),
            ["coalesce"] = (1, int.MaxValue, (a, _) => a.FirstOrDefault(i => !i.IsNull && !(i.Scalar is string { Length: 0 }))),
            ["string"] = (1, 1, (a, ctx) => DataItem.From(Text(a[0], ctx))),
        };

    public static bool TryGet(string name, out int min, out int max, out Func<DataItem[], RenderContext, DataItem> body)
    {
        if (s_functions.TryGetValue(name, out var f))
        {
            (min, max, body) = f;
            return true;
        }
        (min, max, body) = (0, 0, null!);
        return false;
    }

    public static IEnumerable<string> Names => s_functions.Keys.Append("if").Order();

    private static string Text(DataItem item, RenderContext ctx) => Values.ToText(item, null, ctx.Culture);

    /// <summary>As in the Shops sample: https:// is added when there is no scheme.</summary>
    public static string Url(string website) =>
        website.Length == 0 || website.Contains("://", StringComparison.Ordinal) || website.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            ? website
            : "https://" + website;

    private static DataItem Aggregate(DataItem[] a, Func<IEnumerable<DataItem>, object?> body)
    {
        var items = a[0].Items;
        if (a.Length > 1)
        {
            var path = a[1].ToString().Split('.');
            items = items.Select(i => path.Aggregate(i, (current, name) => current[name]));
        }
        return DataItem.From(body(items));
    }

    private static object? Sum(IEnumerable<DataItem> items)
    {
        decimal total = 0;
        double totalDouble = 0;
        bool isDouble = false, integral = true;
        foreach (var item in items)
        {
            if (!Values.TryNumber(item.Scalar, out var n))
                continue;
            isDouble |= n.IsDouble;
            integral &= n.IsIntegral;
            total += n.IsDouble ? 0 : n.Decimal;
            totalDouble += n.Double;
        }
        return isDouble ? totalDouble : integral ? (object)(long)total : total;
    }

    private static DataItem Round(DataItem[] a)
    {
        var digits = a.Length > 1 && Values.TryNumber(a[1].Scalar, out var d) ? (int)d.Decimal : 0;
        if (!Values.TryNumber(a[0].Scalar, out var n))
            return DataItem.Null;
        return n.IsDouble
            ? DataItem.From(Math.Round(n.Double, digits, MidpointRounding.AwayFromZero))
            : DataItem.From(Math.Round(n.Decimal, digits, MidpointRounding.AwayFromZero));
    }

    /// <summary>Groups by field value, in order of first occurrence (like LINQ GroupBy).</summary>
    private static DataItem Group(DataItem list, string field)
    {
        TemplateGroup.EnsureRegistered();
        var path = field.Split('.');
        var groups = new List<TemplateGroup>();
        var byKey = new Dictionary<object, TemplateGroup>();
        TemplateGroup? nullGroup = null;
        foreach (var item in list.Items)
        {
            var keyItem = path.Aggregate(item, (current, name) => current[name]);
            var key = keyItem.Scalar;
            TemplateGroup? group;
            if (key is null)
            {
                group = nullGroup ??= Add(DataItem.Null);
            }
            else if (!byKey.TryGetValue(key, out group))
            {
                group = Add(keyItem);
                byKey.Add(key, group);
            }
            group.Items.Add(item);
        }
        return DataItem.From(groups);

        TemplateGroup Add(DataItem key)
        {
            var g = new TemplateGroup(key, []);
            groups.Add(g);
            return g;
        }
    }
}

/// <summary>Expression error (the position is relative to the start of the expression).</summary>
internal sealed class ExpressionException(string message, int position) : Exception(message)
{
    public int Position { get; } = position;
}

/// <summary>Expression parser (recursive descent).</summary>
internal sealed class ExpressionParser
{
    private readonly string _text;
    private int _pos;

    private ExpressionParser(string text) => _text = text;

    public static Expr Parse(string text)
    {
        var parser = new ExpressionParser(text);
        parser.SkipSpace();
        if (parser.AtEnd)
            throw new ExpressionException("Empty expression.", 0);
        var expr = parser.Or();
        parser.SkipSpace();
        if (!parser.AtEnd)
            throw new ExpressionException($"Unexpected character '{text[parser._pos]}'.", parser._pos);
        return expr;
    }

    private bool AtEnd => _pos >= _text.Length;

    private void SkipSpace()
    {
        while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
            _pos++;
    }

    private bool TryWord(string word)
    {
        SkipSpace();
        if (string.CompareOrdinal(_text, _pos, word, 0, word.Length) != 0)
            return false;
        var end = _pos + word.Length;
        if (end < _text.Length && IsIdentChar(_text[end]))
            return false;
        _pos = end;
        return true;
    }

    private bool TrySymbol(string symbol)
    {
        SkipSpace();
        if (string.CompareOrdinal(_text, _pos, symbol, 0, symbol.Length) != 0)
            return false;
        _pos += symbol.Length;
        return true;
    }

    private void Expect(string symbol)
    {
        if (!TrySymbol(symbol))
            throw new ExpressionException(AtEnd ? $"Expected '{symbol}', but the expression ended." : $"Expected '{symbol}'.", _pos);
    }

    private Expr Or()
    {
        var left = And();
        while (TryWord("or") || TrySymbol("||"))
            left = new LogicalExpr(false, left, And());
        return left;
    }

    private Expr And()
    {
        var left = Not();
        while (TryWord("and") || TrySymbol("&&"))
            left = new LogicalExpr(true, left, Not());
        return left;
    }

    /// <summary>Every way to go deeper (brackets, calls, "not", "-") passes here or through <see cref="Unary"/>.</summary>
    private void CheckStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new ExpressionException($"The expression is {StackGuard.TooDeep}.", _pos);
    }

    private Expr Not()
    {
        CheckStack();
        if (TryWord("not"))
            return new UnaryExpr('!', Not());
        SkipSpace();
        if (_pos < _text.Length && _text[_pos] == '!' && !(_pos + 1 < _text.Length && _text[_pos + 1] == '='))
        {
            _pos++;
            return new UnaryExpr('!', Not());
        }
        return Comparison();
    }

    private Expr Comparison()
    {
        var left = Additive();
        // '<' is awkward in XML attributes, so word operators exist too: eq ne lt le gt ge.
        string? op =
            TrySymbol("==") || TryWord("eq") ? "==" :
            TrySymbol("!=") || TryWord("ne") ? "!=" :
            TrySymbol("<=") || TryWord("le") ? "<=" :
            TrySymbol(">=") || TryWord("ge") ? ">=" :
            TrySymbol("<") || TryWord("lt") ? "<" :
            TrySymbol(">") || TryWord("gt") ? ">" : null;
        return op is null ? left : new BinaryExpr(op, left, Additive());
    }

    private Expr Additive()
    {
        var left = Multiplicative();
        while (true)
        {
            if (TrySymbol("+")) left = new BinaryExpr("+", left, Multiplicative());
            else if (TrySymbol("-")) left = new BinaryExpr("-", left, Multiplicative());
            else return left;
        }
    }

    private Expr Multiplicative()
    {
        var left = Unary();
        while (true)
        {
            if (TrySymbol("*")) left = new BinaryExpr("*", left, Unary());
            else if (TrySymbol("/")) left = new BinaryExpr("/", left, Unary());
            else if (TrySymbol("%")) left = new BinaryExpr("%", left, Unary());
            else return left;
        }
    }

    private Expr Unary()
    {
        CheckStack();
        return TrySymbol("-") ? new UnaryExpr('-', Unary()) : Postfix(Primary());
    }

    private Expr Postfix(Expr expr)
    {
        while (true)
        {
            if (TrySymbol("."))
            {
                SkipSpace();
                expr = new MemberExpr(expr, Identifier());
            }
            else if (TrySymbol("["))
            {
                var index = Or();
                Expect("]");
                expr = new IndexExpr(expr, index);
            }
            else
            {
                return expr;
            }
        }
    }

    private Expr Primary()
    {
        SkipSpace();
        if (AtEnd)
            throw new ExpressionException("Incomplete expression.", _pos);
        var c = _text[_pos];

        if (TrySymbol("("))
        {
            var inner = Or();
            Expect(")");
            return inner;
        }
        if (c is '\'' or '"')
            return new ConstantExpr(StringLiteral(c));
        if (char.IsAsciiDigit(c))
            return new ConstantExpr(NumberLiteral());
        if (c == '$' || IsIdentStart(c))
        {
            var start = _pos;
            var name = c == '$' ? "$" + IdentifierAfterDollar() : Identifier();
            switch (name)
            {
                case "true": return new ConstantExpr(true);
                case "false": return new ConstantExpr(false);
                case "null": return new ConstantExpr(null);
            }
            if (TrySymbol("("))
                return Call(name, start);
            return new NameExpr(name);
        }
        throw new ExpressionException($"Unexpected character '{c}'.", _pos);
    }

    private Expr Call(string name, int start)
    {
        var args = new List<Expr>();
        if (!TrySymbol(")"))
        {
            do args.Add(Or());
            while (TrySymbol(","));
            Expect(")");
        }

        if (name.Equals("if", StringComparison.OrdinalIgnoreCase))
        {
            if (args.Count != 3)
                throw new ExpressionException("if(condition, then, else) requires 3 arguments.", start);
            return new IfExpr(args[0], args[1], args[2]);
        }
        if (!Functions.TryGet(name, out var min, out var max, out var body))
            throw new ExpressionException($"Unknown function '{name}'. Available: {string.Join(", ", Functions.Names)}.", start);
        if (args.Count < min || args.Count > max)
            throw new ExpressionException(min == max
                ? $"Function '{name}' requires {min} argument(s), got {args.Count}."
                : $"Function '{name}' requires {min}–{(max == int.MaxValue ? "n" : max.ToString(CultureInfo.InvariantCulture))} arguments, got {args.Count}.", start);
        return new CallExpr(name, body, [.. args]);
    }

    private string IdentifierAfterDollar()
    {
        _pos++;
        return Identifier();
    }

    private string Identifier()
    {
        var start = _pos;
        if (AtEnd || !IsIdentStart(_text[_pos]))
            throw new ExpressionException("Expected a name.", _pos);
        while (_pos < _text.Length && IsIdentChar(_text[_pos]))
            _pos++;
        return _text[start.._pos];
    }

    private string StringLiteral(char quote)
    {
        var start = _pos;
        _pos++;
        var sb = new StringBuilder();
        while (_pos < _text.Length)
        {
            var c = _text[_pos++];
            if (c == quote)
            {
                // A doubled quote is a literal quote: 'it''s'
                if (_pos < _text.Length && _text[_pos] == quote)
                {
                    sb.Append(quote);
                    _pos++;
                    continue;
                }
                return sb.ToString();
            }
            sb.Append(c);
        }
        throw new ExpressionException("String is not closed.", start);
    }

    private object NumberLiteral()
    {
        var start = _pos;
        while (_pos < _text.Length && char.IsAsciiDigit(_text[_pos]))
            _pos++;
        if (_pos + 1 < _text.Length && _text[_pos] == '.' && char.IsAsciiDigit(_text[_pos + 1]))
        {
            _pos++;
            while (_pos < _text.Length && char.IsAsciiDigit(_text[_pos]))
                _pos++;
            return decimal.Parse(_text.AsSpan(start, _pos - start), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        }
        return long.TryParse(_text.AsSpan(start, _pos - start), NumberStyles.None, CultureInfo.InvariantCulture, out var l)
            ? l
            : throw new ExpressionException("Number is too large.", start);
    }

    private static bool IsIdentStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_';
}

/// <summary>
/// Text with expressions: <c>Source: {source}</c>, <c>{total:N2}</c>, <c>{{</c> and <c>}}</c> for literal braces.
/// </summary>
internal sealed class Interpolation
{
    private readonly Part[] _parts;

    private readonly record struct Part(string? Literal, Expr? Expr, string? Format);

    private Interpolation(Part[] parts) => _parts = parts;

    /// <summary>No expressions (value known at compile time).</summary>
    public bool IsConstant => _parts.All(p => p.Expr is null);

    public string? Constant => IsConstant ? string.Concat(_parts.Select(p => p.Literal)) : null;

    /// <summary>Exactly one expression with no format and no surrounding text: the value can be passed as an object.</summary>
    public Expr? SingleExpression => _parts is [{ Expr: { } e, Format: null }] ? e : null;

    public static Interpolation FromConstant(string text) => new([new Part(text, null, null)]);

    public static Interpolation Parse(string text)
    {
        var parts = new List<Part>();
        var literal = new StringBuilder();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '{' && i + 1 < text.Length && text[i + 1] == '{')
            {
                literal.Append('{');
                i += 2;
                continue;
            }
            if (c == '}' && i + 1 < text.Length && text[i + 1] == '}')
            {
                literal.Append('}');
                i += 2;
                continue;
            }
            if (c == '}')
                throw new ExpressionException("Closing '}' without an opening one (write '}}' for a literal '}').", i);
            if (c != '{')
            {
                literal.Append(c);
                i++;
                continue;
            }

            var start = i + 1;
            var (end, colon) = FindEnd(text, start);
            var exprText = text[start..(colon >= 0 ? colon : end)];
            var format = colon >= 0 ? text[(colon + 1)..end] : null;
            Expr expr;
            try
            {
                expr = ExpressionParser.Parse(exprText);
            }
            catch (ExpressionException e)
            {
                throw new ExpressionException(e.Message, start + e.Position);
            }
            if (literal.Length > 0)
            {
                parts.Add(new Part(literal.ToString(), null, null));
                literal.Clear();
            }
            parts.Add(new Part(null, expr, string.IsNullOrEmpty(format) ? null : format));
            i = end + 1;
        }
        if (literal.Length > 0 || parts.Count == 0)
            parts.Add(new Part(literal.ToString(), null, null));
        return new Interpolation([.. parts]);
    }

    /// <summary>End of the expression ('}') and the first top-level ':' (start of the format), outside strings and brackets.</summary>
    private static (int End, int Colon) FindEnd(string text, int start)
    {
        var depth = 0;
        var colon = -1;
        char quote = '\0';
        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                continue;
            }
            if (colon >= 0)
            {
                // The format is literal text up to '}' (may contain ':' and '.', e.g. HH:mm).
                if (c == '}') return (i, colon);
                continue;
            }
            switch (c)
            {
                case '\'' or '"': quote = c; break;
                case '(' or '[': depth++; break;
                case ')' or ']': depth--; break;
                case ':' when depth == 0: colon = i; break;
                case '}' when depth == 0: return (i, -1);
            }
        }
        throw new ExpressionException("Expression is not closed with '}'.", start - 1);
    }

    [ThreadStatic]
    private static StringBuilder? t_builder;

    public string Evaluate(Scope? scope, RenderContext ctx)
    {
        if (_parts.Length == 1)
        {
            var p = _parts[0];
            return p.Expr is null ? p.Literal! : Values.ToText(p.Expr.Eval(scope, ctx), p.Format, ctx.Culture);
        }
        var sb = t_builder ??= new StringBuilder();
        sb.Clear();
        foreach (var p in _parts)
        {
            if (p.Expr is null)
                sb.Append(p.Literal);
            else
                sb.Append(Values.ToText(p.Expr.Eval(scope, ctx), p.Format, ctx.Culture));
        }
        var result = sb.ToString();
        sb.Clear();
        return result;
    }

    /// <summary>The value as an object if the attribute is exactly one expression (<c>{invoice.Seller}</c>), otherwise text.</summary>
    public DataItem EvaluateItem(Scope? scope, RenderContext ctx) =>
        SingleExpression is { } e ? e.Eval(scope, ctx) : DataItem.From(Evaluate(scope, ctx));
}
