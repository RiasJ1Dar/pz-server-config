using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>
/// The server's &lt;name&gt;_SandboxVars.lua: a Lua file of the form <c>SandboxVars = { ... }</c>.
/// Only the text of a changed value is replaced; comments, order and spacing stay.
/// The game runs this file as Lua and stops the server when it fails, so every edit is
/// re-parsed before the text is accepted.
/// </summary>
public sealed partial class LuaDocument
{
    /// <summary>A scalar value: <c>Key = value</c>, addressed by a dotted path ("ZombieLore.Speed").</summary>
    public sealed record Entry(string Path, int Start, int End, LuaValueKind ValueKind, string Raw, string? Text);

    private sealed record TableInfo(string Path, int Open, int Close, string? EntryIndent, int LastFieldEnd, bool LastFieldHasSeparator, string Indent);

    private string _text;
    private readonly bool _bom;
    private Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private Dictionary<string, TableInfo> _tables = new(StringComparer.Ordinal);

    public string RootName { get; private set; } = "SandboxVars";

    private LuaDocument(string text, bool bom)
    {
        _text = text;
        _bom = bom;
        Reparse();
    }

    public static LuaDocument Load(string path) => FromBytes(File.ReadAllBytes(path));

    public static LuaDocument FromBytes(byte[] bytes)
    {
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        return new LuaDocument(text, bom);
    }

    public static LuaDocument Parse(string text) => new(text, false);

    public string Text => _text;

    public byte[] ToBytes()
    {
        var body = new UTF8Encoding(false).GetBytes(_text);
        return _bom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }

    public IReadOnlyCollection<Entry> Entries => _entries.Values;

    public IEnumerable<string> TablePaths => _tables.Keys.Where(k => k.Length > 0);

    public Entry? GetEntry(string path) => _entries.GetValueOrDefault(path);

    /// <summary>The value in file form: "true", "5", "1.0", or the unescaped string; null when absent.</summary>
    public string? Get(string path) => _entries.TryGetValue(path, out var e)
        ? (e.ValueKind == LuaValueKind.String ? e.Text : e.Raw)
        : null;

    /// <summary>Sets <paramref name="path"/> to a Lua literal (see <see cref="Literal"/>); adds the key when absent.</summary>
    public void SetLiteral(string path, string literal)
    {
        string next;
        if (_entries.TryGetValue(path, out var e))
        {
            next = _text[..e.Start] + literal + _text[e.End..];
        }
        else
        {
            var dot = path.LastIndexOf('.');
            var tablePath = dot < 0 ? "" : path[..dot];
            var key = dot < 0 ? path : path[(dot + 1)..];
            if (_tables.TryGetValue(tablePath, out var t))
            {
                next = InsertField(_text, t, key, literal);
            }
            else
            {
                var segs = tablePath.Split('.');
                var have = 0;
                for (var i = segs.Length; i > 0; i--)
                    if (_tables.ContainsKey(string.Join('.', segs[..i]))) { have = i; break; }
                var parent = _tables[have == 0 ? "" : string.Join('.', segs[..have])];
                var rest = segs[have..].Append(key).ToArray();
                var indent = parent.EntryIndent ?? parent.Indent + "    ";
                next = InsertField(_text, parent, rest[0], NestedTable(rest[1..], literal, indent));
            }
        }
        var old = _text;
        _text = next;
        try
        {
            Reparse();
        }
        catch
        {
            _text = old;
            Reparse();
            throw;
        }
        if (!_entries.ContainsKey(path))
        {
            _text = old;
            Reparse();
            throw new InvalidOperationException($"Could not set {path}");
        }
    }

    private string NestedTable(string[] keys, string literal, string indent)
    {
        var nl = Newline();
        var inner = indent + "    ";
        var value = keys.Length == 1 ? literal : NestedTable(keys[1..], literal, inner);
        return "{" + nl + inner + Key(keys[0]) + " = " + value + "," + nl + indent + "}";
    }

    private string Newline() => _text.Contains("\r\n") ? "\r\n" : "\n";

    private string InsertField(string text, TableInfo t, string key, string literal)
    {
        var nl = Newline();
        var lineStart = text.LastIndexOf('\n', Math.Max(0, t.Close - 1)) + 1;
        var closeOnOwnLine = text[lineStart..t.Close].Trim().Length == 0 && lineStart > t.Open;
        var indent = t.EntryIndent ?? t.Indent + "    ";
        var field = Key(key) + " = " + literal + ",";
        string result;
        if (closeOnOwnLine)
            result = text[..lineStart] + indent + field + nl + text[lineStart..];
        else
            result = text[..t.Close] + " " + field + " " + text[t.Close..];
        if (t.LastFieldEnd >= 0 && !t.LastFieldHasSeparator)
            result = result[..t.LastFieldEnd] + "," + result[t.LastFieldEnd..];
        return result;
    }

    /// <summary>A Lua key: bare when it is a plain identifier, otherwise ["..."].</summary>
    public static string Key(string name) => IdentRe().IsMatch(name) && !Keywords.Contains(name)
        ? name
        : "[\"" + Escape(name) + "\"]";

    /// <summary>The Lua literal for a value of <paramref name="type"/> already in file form.</summary>
    public static string Literal(OptionType type, string value) => type switch
    {
        OptionType.String or OptionType.Text => "\"" + Escape(value) + "\"",
        _ => value,
    };

    private static string Escape(string s) => s
        .Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");

    private static readonly HashSet<string> Keywords =
    [
        "and", "break", "do", "else", "elseif", "end", "false", "for", "function", "goto", "if", "in",
        "local", "nil", "not", "or", "repeat", "return", "then", "true", "until", "while",
    ];

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$")]
    private static partial Regex IdentRe();

    // ---------- parser ----------

    private void Reparse()
    {
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var tables = new Dictionary<string, TableInfo>(StringComparer.Ordinal);
        var lx = new Lexer(_text);
        var first = lx.Next();
        if (first.Kind == TokKind.Name && first.Value == "return")
        {
            RootName = "return";
        }
        else
        {
            if (first.Kind != TokKind.Name) throw lx.Error(first, "expected SandboxVars = {");
            RootName = first.Value;
            Expect(lx, TokKind.Symbol, "=");
        }
        var open = Expect(lx, TokKind.Symbol, "{");
        ParseTable(lx, "", open, entries, tables);
        var end = lx.Next();
        if (end.Kind == TokKind.Symbol && end.Value == ";") end = lx.Next();
        if (end.Kind == TokKind.Name && end.Value == "return")
        {
            // "return SandboxVars" sometimes follows; accept it.
            lx.Next();
            end = lx.Next();
        }
        if (end.Kind != TokKind.Eof) throw lx.Error(end, "unexpected text after the table");
        _entries = entries;
        _tables = tables;
    }

    private static Tok Expect(Lexer lx, TokKind kind, string value)
    {
        var t = lx.Next();
        if (t.Kind != kind || t.Value != value) throw lx.Error(t, $"expected '{value}'");
        return t;
    }

    private void ParseTable(Lexer lx, string prefix, Tok open, Dictionary<string, Entry> entries, Dictionary<string, TableInfo> tables)
    {
        string? entryIndent = null;
        var lastFieldEnd = -1;
        var lastHasSep = true;
        while (true)
        {
            var t = lx.Next();
            if (t.Kind == TokKind.Symbol && t.Value == "}")
            {
                tables[prefix] = new TableInfo(prefix, open.Start, t.Start, entryIndent, lastFieldEnd, lastHasSep, LineIndent(open.Start));
                return;
            }
            if (t.Kind == TokKind.Eof) throw lx.Error(t, "unclosed table");

            string? key = null;
            var fieldStart = t.Start;
            if (t.Kind == TokKind.Name && lx.Peek() is { Kind: TokKind.Symbol, Value: "=" })
            {
                key = t.Value;
                lx.Next();
                t = lx.Next();
            }
            else if (t.Kind == TokKind.Symbol && t.Value == "[")
            {
                var k = lx.Next();
                key = k.Kind switch
                {
                    TokKind.String => k.Value,
                    TokKind.Number => k.Value,
                    _ => throw lx.Error(k, "expected a key"),
                };
                Expect(lx, TokKind.Symbol, "]");
                Expect(lx, TokKind.Symbol, "=");
                t = lx.Next();
            }
            entryIndent ??= LineIndentIfFirst(fieldStart);
            var path = key is null ? null : (prefix.Length == 0 ? key : prefix + "." + key);

            int valueEnd;
            if (t.Kind == TokKind.Symbol && t.Value == "{")
            {
                ParseTable(lx, path ?? prefix + ".#", t, entries, tables);
                valueEnd = tables[path ?? prefix + ".#"].Close + 1;
            }
            else
            {
                var start = t.Start;
                var neg = false;
                if (t.Kind == TokKind.Symbol && t.Value == "-")
                {
                    neg = true;
                    t = lx.Next();
                    if (t.Kind != TokKind.Number) throw lx.Error(t, "expected a number");
                }
                var kind = t.Kind switch
                {
                    TokKind.Number => LuaValueKind.Number,
                    TokKind.String => LuaValueKind.String,
                    TokKind.Name when t.Value is "true" or "false" => LuaValueKind.Boolean,
                    TokKind.Name when t.Value == "nil" => LuaValueKind.Nil,
                    _ => throw lx.Error(t, "expected a value"),
                };
                if (neg && kind != LuaValueKind.Number) throw lx.Error(t, "expected a number");
                valueEnd = t.End;
                var raw = _text[start..valueEnd];
                if (path is not null)
                    entries[path] = new Entry(path, start, valueEnd, kind, kind == LuaValueKind.Number ? raw.Replace(" ", "") : raw,
                        kind == LuaValueKind.String ? t.Value : null);
            }
            lastFieldEnd = valueEnd;
            var sep = lx.Peek();
            if (sep.Kind == TokKind.Symbol && sep.Value is "," or ";")
            {
                lx.Next();
                lastHasSep = true;
            }
            else
            {
                lastHasSep = false;
                if (!(sep.Kind == TokKind.Symbol && sep.Value == "}")) throw lx.Error(sep, "expected ',' or '}'");
            }
        }
    }

    private string LineIndent(int pos)
    {
        var ls = _text.LastIndexOf('\n', Math.Max(0, pos - 1)) + 1;
        var i = ls;
        while (i < _text.Length && (_text[i] == ' ' || _text[i] == '\t')) i++;
        return _text[ls..i];
    }

    private string? LineIndentIfFirst(int pos)
    {
        var ls = _text.LastIndexOf('\n', Math.Max(0, pos - 1)) + 1;
        return _text[ls..pos].Trim().Length == 0 ? _text[ls..pos] : null;
    }

    private enum TokKind { Name, Number, String, Symbol, Eof }

    private readonly record struct Tok(TokKind Kind, string Value, int Start, int End);

    private sealed class Lexer(string s)
    {
        private int _pos;
        private Tok? _peeked;

        public Tok Peek() => _peeked ??= Read();

        public Tok Next()
        {
            if (_peeked is { } p)
            {
                _peeked = null;
                return p;
            }
            return Read();
        }

        public FormatException Error(Tok t, string message)
        {
            var line = 1 + s.Take(Math.Min(t.Start, s.Length)).Count(c => c == '\n');
            return new FormatException($"Lua, line {line}: {message}");
        }

        private Tok Read()
        {
            SkipSpaceAndComments();
            if (_pos >= s.Length) return new Tok(TokKind.Eof, "", s.Length, s.Length);
            var start = _pos;
            var c = s[_pos];
            if (char.IsLetter(c) || c == '_')
            {
                while (_pos < s.Length && (char.IsLetterOrDigit(s[_pos]) || s[_pos] == '_')) _pos++;
                return new Tok(TokKind.Name, s[start.._pos], start, _pos);
            }
            if (char.IsDigit(c) || (c == '.' && _pos + 1 < s.Length && char.IsDigit(s[_pos + 1])))
            {
                if (c == '0' && _pos + 1 < s.Length && (s[_pos + 1] == 'x' || s[_pos + 1] == 'X'))
                {
                    _pos += 2;
                    while (_pos < s.Length && Uri.IsHexDigit(s[_pos])) _pos++;
                }
                else
                {
                    while (_pos < s.Length && (char.IsDigit(s[_pos]) || s[_pos] == '.')) _pos++;
                    if (_pos < s.Length && (s[_pos] == 'e' || s[_pos] == 'E'))
                    {
                        _pos++;
                        if (_pos < s.Length && (s[_pos] == '+' || s[_pos] == '-')) _pos++;
                        while (_pos < s.Length && char.IsDigit(s[_pos])) _pos++;
                    }
                }
                return new Tok(TokKind.Number, s[start.._pos], start, _pos);
            }
            if (c == '"' || c == '\'')
            {
                _pos++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (_pos >= s.Length || s[_pos] == '\n') throw Error(new Tok(TokKind.String, "", start, start), "unfinished string");
                    var ch = s[_pos++];
                    if (ch == c) break;
                    if (ch != '\\')
                    {
                        sb.Append(ch);
                        continue;
                    }
                    if (_pos >= s.Length) throw Error(new Tok(TokKind.String, "", start, start), "unfinished string");
                    var e = s[_pos++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'a': sb.Append('\a'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'v': sb.Append('\v'); break;
                        case '\n': sb.Append('\n'); break;
                        case '\r':
                            sb.Append('\n');
                            if (_pos < s.Length && s[_pos] == '\n') _pos++;
                            break;
                        default:
                            if (char.IsDigit(e))
                            {
                                var n = e - '0';
                                for (var k = 0; k < 2 && _pos < s.Length && char.IsDigit(s[_pos]); k++) n = n * 10 + (s[_pos++] - '0');
                                sb.Append((char)n);
                            }
                            else sb.Append(e);
                            break;
                    }
                }
                return new Tok(TokKind.String, sb.ToString(), start, _pos);
            }
            if (c == '[' && LongBracketLevel(_pos) is { } lvl)
            {
                var body = ReadLong(lvl);
                return new Tok(TokKind.String, body, start, _pos);
            }
            if ("{}=,;[]-".Contains(c))
            {
                _pos++;
                return new Tok(TokKind.Symbol, c.ToString(), start, _pos);
            }
            throw Error(new Tok(TokKind.Symbol, c.ToString(), start, start), $"unexpected '{c}'");
        }

        private int? LongBracketLevel(int at)
        {
            if (at >= s.Length || s[at] != '[') return null;
            var i = at + 1;
            var level = 0;
            while (i < s.Length && s[i] == '=') { level++; i++; }
            return i < s.Length && s[i] == '[' ? level : null;
        }

        private string ReadLong(int level)
        {
            _pos += level + 2;
            var close = "]" + new string('=', level) + "]";
            var end = s.IndexOf(close, _pos, StringComparison.Ordinal);
            if (end < 0) throw Error(new Tok(TokKind.String, "", _pos, _pos), "unfinished long string or comment");
            var body = s[_pos..end];
            _pos = end + close.Length;
            if (body.StartsWith("\r\n")) body = body[2..];
            else if (body.StartsWith('\n')) body = body[1..];
            return body;
        }

        private void SkipSpaceAndComments()
        {
            while (_pos < s.Length)
            {
                if (char.IsWhiteSpace(s[_pos])) { _pos++; continue; }
                if (s[_pos] == '-' && _pos + 1 < s.Length && s[_pos + 1] == '-')
                {
                    _pos += 2;
                    if (LongBracketLevel(_pos) is { } lvl) { ReadLong(lvl); continue; }
                    while (_pos < s.Length && s[_pos] != '\n') _pos++;
                    continue;
                }
                break;
            }
        }
    }
}

public enum LuaValueKind { Number, String, Boolean, Nil }

internal static class LuaNumber
{
    public static bool TryParse(string raw, out double v) =>
        double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
}
