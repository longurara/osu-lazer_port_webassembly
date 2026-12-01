using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Realms
{
    /// <summary>
    /// A small interpreter for the subset of Realm Query Language used by osu!:
    /// comparisons (<c>== = != &lt;&gt; &lt; &lt;= &gt; &gt;=</c>, <c>CONTAINS/BEGINSWITH/ENDSWITH/LIKE</c> with optional <c>[c]</c>),
    /// <c>AND/&amp;&amp;</c>, <c>OR/||</c>, <c>NOT/!</c>, parentheses, <c>IN {…}</c>, key paths with <c>.@count</c>/<c>.@size</c>,
    /// <c>$N</c> arguments and literals (numbers, strings, true/false/null, TRUEPREDICATE/FALSEPREDICATE).
    /// </summary>
    internal static class Rql
    {
        public static Expression<Func<T, bool>> Compile<T>(string query, object?[] arguments)
        {
            var parser = new Parser(Tokenize(query), arguments);
            Func<object?, bool> predicate = parser.ParseAll();

            var parameter = Expression.Parameter(typeof(T), "x");
            var call = Expression.Invoke(Expression.Constant(predicate), Expression.Convert(parameter, typeof(object)));
            return Expression.Lambda<Func<T, bool>>(call, parameter);
        }

        #region Tokenizer

        private enum TokenKind
        {
            Identifier,
            Number,
            String,
            Argument,
            Symbol,
            End,
        }

        private readonly record struct Token(TokenKind Kind, string Text);

        private static List<Token> Tokenize(string s)
        {
            var tokens = new List<Token>();
            int i = 0;

            while (i < s.Length)
            {
                char c = s[i];

                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }

                if (c == '\'' || c == '"')
                {
                    int start = ++i;
                    var sb = new System.Text.StringBuilder();

                    while (i < s.Length && s[i] != c)
                    {
                        if (s[i] == '\\' && i + 1 < s.Length)
                            i++;
                        sb.Append(s[i++]);
                    }

                    i++; // closing quote
                    tokens.Add(new Token(TokenKind.String, sb.ToString()));
                    continue;
                }

                if (c == '$')
                {
                    int start = ++i;
                    while (i < s.Length && char.IsDigit(s[i])) i++;
                    tokens.Add(new Token(TokenKind.Argument, s[start..i]));
                    continue;
                }

                if (char.IsDigit(c) || (c == '-' && i + 1 < s.Length && char.IsDigit(s[i + 1])))
                {
                    int start = i++;
                    while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                    tokens.Add(new Token(TokenKind.Number, s[start..i]));
                    continue;
                }

                if (char.IsLetter(c) || c == '_' || c == '@')
                {
                    int start = i++;
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '.' || s[i] == '@')) i++;
                    tokens.Add(new Token(TokenKind.Identifier, s[start..i]));
                    continue;
                }

                string two = i + 1 < s.Length ? s.Substring(i, 2) : string.Empty;

                if (two is "==" or "!=" or "<=" or ">=" or "&&" or "||" or "<>")
                {
                    tokens.Add(new Token(TokenKind.Symbol, two));
                    i += 2;
                    continue;
                }

                if ("()=<>!{},[]".Contains(c))
                {
                    tokens.Add(new Token(TokenKind.Symbol, c.ToString()));
                    i++;
                    continue;
                }

                throw new FormatException($"Unexpected character '{c}' in query \"{s}\".");
            }

            tokens.Add(new Token(TokenKind.End, string.Empty));
            return tokens;
        }

        #endregion

        #region Parser

        private sealed class Parser
        {
            private readonly List<Token> tokens;
            private readonly object?[] arguments;
            private int position;

            public Parser(List<Token> tokens, object?[] arguments)
            {
                this.tokens = tokens;
                this.arguments = arguments;
            }

            private Token peek => tokens[position];

            private Token next() => tokens[position++];

            private bool acceptKeyword(params string[] words)
            {
                var t = peek;

                if ((t.Kind == TokenKind.Identifier || t.Kind == TokenKind.Symbol) && words.Any(w => string.Equals(w, t.Text, StringComparison.OrdinalIgnoreCase)))
                {
                    position++;
                    return true;
                }

                return false;
            }

            private void expect(string symbol)
            {
                var t = next();
                if (t.Text != symbol)
                    throw new FormatException($"Expected '{symbol}' but found '{t.Text}'.");
            }

            public Func<object?, bool> ParseAll()
            {
                var result = parseOr();

                if (peek.Kind != TokenKind.End)
                    throw new FormatException($"Unexpected token '{peek.Text}'.");

                return result;
            }

            private Func<object?, bool> parseOr()
            {
                var left = parseAnd();

                while (acceptKeyword("OR", "||"))
                {
                    var l = left;
                    var r = parseAnd();
                    left = o => l(o) || r(o);
                }

                return left;
            }

            private Func<object?, bool> parseAnd()
            {
                var left = parseNot();

                while (acceptKeyword("AND", "&&"))
                {
                    var l = left;
                    var r = parseNot();
                    left = o => l(o) && r(o);
                }

                return left;
            }

            private Func<object?, bool> parseNot()
            {
                if (acceptKeyword("NOT", "!"))
                {
                    var inner = parseNot();
                    return o => !inner(o);
                }

                return parsePrimary();
            }

            private Func<object?, bool> parsePrimary()
            {
                if (peek.Text == "(")
                {
                    next();
                    var inner = parseOr();
                    expect(")");
                    return inner;
                }

                if (acceptKeyword("TRUEPREDICATE"))
                    return _ => true;

                if (acceptKeyword("FALSEPREDICATE"))
                    return _ => false;

                var left = parseOperand();

                if (acceptKeyword("IN"))
                {
                    expect("{");
                    var values = new List<Func<object?, object?>>();

                    if (peek.Text != "}")
                    {
                        values.Add(parseOperand());
                        while (peek.Text == ",")
                        {
                            next();
                            values.Add(parseOperand());
                        }
                    }

                    expect("}");
                    return o =>
                    {
                        object? l = left(o);
                        return values.Any(v => Runtime.AreEqual(l, v(o), false));
                    };
                }

                string op = next().Text.ToUpperInvariant();
                bool caseInsensitive = false;

                if (peek.Text == "[")
                {
                    next();
                    caseInsensitive = next().Text.Contains('c', StringComparison.OrdinalIgnoreCase);
                    expect("]");
                }

                var right = parseOperand();

                return op switch
                {
                    "==" or "=" => o => Runtime.AreEqual(left(o), right(o), caseInsensitive),
                    "!=" or "<>" => o => !Runtime.AreEqual(left(o), right(o), caseInsensitive),
                    "<" => o => Runtime.Compare(left(o), right(o)) is int c && c < 0,
                    "<=" => o => Runtime.Compare(left(o), right(o)) is int c && c <= 0,
                    ">" => o => Runtime.Compare(left(o), right(o)) is int c && c > 0,
                    ">=" => o => Runtime.Compare(left(o), right(o)) is int c && c >= 0,
                    "CONTAINS" => o => Runtime.StringOp(left(o), right(o), caseInsensitive, (a, b, cmp) => a.Contains(b, cmp)),
                    "BEGINSWITH" => o => Runtime.StringOp(left(o), right(o), caseInsensitive, (a, b, cmp) => a.StartsWith(b, cmp)),
                    "ENDSWITH" => o => Runtime.StringOp(left(o), right(o), caseInsensitive, (a, b, cmp) => a.EndsWith(b, cmp)),
                    "LIKE" => o => Runtime.Like(left(o), right(o), caseInsensitive),
                    _ => throw new FormatException($"Unsupported operator '{op}'."),
                };
            }

            private Func<object?, object?> parseOperand()
            {
                var t = next();

                switch (t.Kind)
                {
                    case TokenKind.Argument:
                        object? arg = arguments[int.Parse(t.Text, CultureInfo.InvariantCulture)];
                        return _ => arg;

                    case TokenKind.Number:
                        object number = t.Text.Contains('.')
                            ? double.Parse(t.Text, CultureInfo.InvariantCulture)
                            : long.Parse(t.Text, CultureInfo.InvariantCulture);
                        return _ => number;

                    case TokenKind.String:
                        string text = t.Text;
                        return _ => text;

                    case TokenKind.Identifier:
                        switch (t.Text.ToLowerInvariant())
                        {
                            case "null":
                            case "nil":
                                return _ => null;

                            case "true":
                                return _ => true;

                            case "false":
                                return _ => false;
                        }

                        string[] path = t.Text.Split('.');
                        return o => Runtime.ResolvePath(o, path);

                    default:
                        throw new FormatException($"Unexpected token '{t.Text}'.");
                }
            }
        }

        #endregion

        private static class Runtime
        {
            public static object? ResolvePath(object? target, string[] path)
            {
                object? current = target;

                foreach (string segment in path)
                {
                    if (current == null)
                        return null;

                    if (segment is "@count" or "@size")
                    {
                        current = current switch
                        {
                            string s => s.Length,
                            ICollection c => c.Count,
                            IEnumerable e => e.Cast<object?>().Count(),
                            _ => null,
                        };
                        continue;
                    }

                    // Collections in the middle of a path: Realm treats comparisons as "ANY". Not needed by osu!, so unsupported.
                    var prop = current.GetType().GetProperty(segment, BindingFlags.Public | BindingFlags.Instance)
                               ?? throw new MissingMemberException(current.GetType().Name, segment);

                    current = prop.GetValue(current);
                }

                return current;
            }

            public static bool AreEqual(object? a, object? b, bool caseInsensitive)
            {
                if (a == null || b == null)
                    return a == null && b == null;

                if (a is string sa && b is string sb)
                    return string.Equals(sa, sb, caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

                if (isNumeric(a) && isNumeric(b))
                    return toDecimal(a) == toDecimal(b);

                if (a is Guid ga && b is string gs)
                    return Guid.TryParse(gs, out var parsed) && parsed == ga;

                if (b is Guid gb && a is string gs2)
                    return Guid.TryParse(gs2, out var parsed2) && parsed2 == gb;

                return ReferenceEquals(a, b) || a.Equals(b);
            }

            public static int? Compare(object? a, object? b)
            {
                if (a == null || b == null)
                    return null;

                if (isNumeric(a) && isNumeric(b))
                    return toDecimal(a).CompareTo(toDecimal(b));

                if (a is IComparable ca && a.GetType() == b.GetType())
                    return ca.CompareTo(b);

                return null;
            }

            public static bool StringOp(object? a, object? b, bool caseInsensitive, Func<string, string, StringComparison, bool> op)
            {
                if (a is not string sa || b is not string sb)
                    return false;

                return op(sa, sb, caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            }

            public static bool Like(object? a, object? b, bool caseInsensitive)
            {
                if (a is not string sa || b is not string pattern)
                    return false;

                string regex = "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                var options = caseInsensitive ? System.Text.RegularExpressions.RegexOptions.IgnoreCase : System.Text.RegularExpressions.RegexOptions.None;
                return System.Text.RegularExpressions.Regex.IsMatch(sa, regex, options);
            }

            private static bool isNumeric(object o) => o is byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal || o.GetType().IsEnum;

            private static decimal toDecimal(object o) => o.GetType().IsEnum ? Convert.ToDecimal(Convert.ToInt64(o, CultureInfo.InvariantCulture)) : Convert.ToDecimal(o, CultureInfo.InvariantCulture);
        }
    }
}
