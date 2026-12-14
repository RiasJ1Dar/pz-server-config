using System.Text;

namespace PzCfg.Core;

/// <summary>
/// The server's &lt;name&gt;.ini, edited line by line: untouched lines (comments, unknown keys,
/// spacing, line endings) stay exactly as they were.
/// The game trims each line, skips empty lines and lines starting with '#',
/// and splits at the first '='; the key is not trimmed, so we always write "Key=Value".
/// </summary>
public sealed class IniDocument
{
    private readonly List<string> _lines;
    private readonly string _newline;
    private readonly bool _bom;
    private readonly bool _finalNewline;

    private IniDocument(List<string> lines, string newline, bool bom, bool finalNewline)
    {
        _lines = lines;
        _newline = newline;
        _bom = bom;
        _finalNewline = finalNewline;
    }

    public static IniDocument Load(string path) => FromBytes(File.ReadAllBytes(path));

    public static IniDocument FromBytes(byte[] bytes)
    {
        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        return Parse(text, bom);
    }

    public static IniDocument Parse(string text, bool bom = false)
    {
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var finalNewline = text.EndsWith('\n');
        var body = finalNewline ? text[..^(text.EndsWith("\r\n") ? 2 : 1)] : text;
        var lines = body.Length == 0 && !finalNewline ? new List<string>() : body.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        return new IniDocument(lines, newline, bom, finalNewline || lines.Count == 0);
    }

    private static bool TryParseLine(string line, out string key, out string value)
    {
        var t = line.Trim();
        key = value = "";
        if (t.Length == 0 || t[0] == '#') return false;
        var i = t.IndexOf('=');
        if (i < 0) return false;
        key = t[..i];
        value = t[(i + 1)..];
        return true;
    }

    /// <summary>The value of <paramref name="key"/> (the last one when repeated), or null.</summary>
    public string? Get(string key)
    {
        string? found = null;
        foreach (var line in _lines)
            if (TryParseLine(line, out var k, out var v) && k == key) found = v;
        return found;
    }

    /// <summary>All key/value pairs, the last occurrence winning.</summary>
    public IReadOnlyDictionary<string, string> All()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in _lines)
            if (TryParseLine(line, out var k, out var v)) d[k] = v;
        return d;
    }

    /// <summary>Sets every occurrence of <paramref name="key"/>; appends it when absent.</summary>
    public void Set(string key, string value)
    {
        if (key.Contains('=') || key.Contains('\n') || key.Trim() != key || key.Length == 0)
            throw new ArgumentException($"Bad ini key: {key}", nameof(key));
        if (value.Contains('\n') || value.Contains('\r'))
            throw new ArgumentException("An ini value cannot contain a line break", nameof(value));
        var line = key + "=" + value;
        var hit = false;
        for (var i = 0; i < _lines.Count; i++)
        {
            if (TryParseLine(_lines[i], out var k, out _) && k == key)
            {
                _lines[i] = line;
                hit = true;
            }
        }
        if (hit) return;
        var at = _lines.Count;
        while (at > 0 && _lines[at - 1].Trim().Length == 0) at--;
        _lines.Insert(at, line);
    }

    public string ToText()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < _lines.Count; i++)
        {
            sb.Append(_lines[i]);
            if (i < _lines.Count - 1 || _finalNewline) sb.Append(_newline);
        }
        return sb.ToString();
    }

    public byte[] ToBytes()
    {
        var body = new UTF8Encoding(false).GetBytes(ToText());
        return _bom ? [0xEF, 0xBB, 0xBF, .. body] : body;
    }
}
