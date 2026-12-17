using System.Text;
using System.Text.RegularExpressions;

namespace PzCfg.Core;

/// <summary>One entry of the server log: its level (LOG, WARN, ERROR, DEBUG…), subsystem, text with any continuation
/// lines (a Lua or Java stack), and the mod the text points at, when it names a file of one.</summary>
/// <param name="Where">The game class and method that wrote it ("FluidContainerScript.load"), when the line says.</param>
/// <param name="Count">How many times in a row the same entry was written.</param>
public sealed record LogEntry(int Line, string Level, string Sub, string? Where, string Text, string? Mod, int Count = 1);

public sealed record LogTail(string Path, bool Exists, long Size, DateTime? Modified, int Errors, int Warnings, int ModProblems,
    IReadOnlyList<LogEntry> Entries, bool Truncated);

/// <summary>Which entries a log view shows: all, errors only, or warnings and errors that point at a mod.</summary>
public enum LogFilter { All, Errors, Mods }

/// <summary>
/// The dedicated server's log, &lt;profile&gt;\server-console.txt (the game's server writes it there because of
/// -cachedir; a server hosted from the game writes the same file). Lines look like
/// <c>ERROR: Lua          f:0 st:1,234&gt; text</c>; lines without that prefix continue the entry above.
/// </summary>
public static class ServerLog
{
    public const string FileName = "server-console.txt";

    public static string PathOf(string profileDir) => System.IO.Path.Combine(profileDir, FileName);

    private static readonly Regex Head = new(@"^(LOG|WARN|ERROR|DEBUG|TRACE|INFO|SEVERE)\s*:\s*(\S+)\s+(?:f:\d+\s*)?(?:st:[\d,]+\s*)?(?:at\s+(.*?))?\s*>\s?(.*)$");
    // Lua of a mod: "at Lua((MOD:Rabbit Hash, KY [B42+ Update])).File.lua"; the game's own Lua is "Lua(Vanilla)".
    private static readonly Regex LuaMod = new(@"^Lua\(\(MOD:(.+)\)\)", RegexOptions.IgnoreCase);
    // A mod folder named in a path: ...\mods\<id>\... or .../mods/<id>/... (Workshop items keep mods\ inside).
    private static readonly Regex ModPath = new(@"[\\/]mods[\\/]([^\\/:*?""<>|\s]+)[\\/]", RegexOptions.IgnoreCase);
    private static readonly Regex ModWord = new(@"\bmod(?:\s+id)?\s*[:=]\s*""?([A-Za-z0-9_.\-]+)", RegexOptions.IgnoreCase);

    /// <summary>The mod an entry points at: the mod whose Lua wrote it, a mods\&lt;id&gt;\ path in it, or "mod: &lt;id&gt;".</summary>
    public static string? ModOf(string text, string? where = null) =>
        where is not null && LuaMod.Match(where) is { Success: true } l ? l.Groups[1].Value
        : ModPath.Match(text) is { Success: true } m ? m.Groups[1].Value
        : ModWord.Match(text) is { Success: true } w ? w.Groups[1].Value : null;

    public static bool IsProblem(string level) => level is "ERROR" or "SEVERE" or "WARN";
    public static bool IsError(LogEntry e) => e.Level is "ERROR" or "SEVERE";
    public static bool IsModProblem(LogEntry e) => e.Mod is not null && IsProblem(e.Level);

    /// <summary>Parses log text into entries (line numbers from <paramref name="firstLine"/>).</summary>
    public static List<LogEntry> Parse(IEnumerable<string> lines, int firstLine = 1)
    {
        var list = new List<LogEntry>();
        var n = firstLine - 1;
        string? level = null, sub = null, where = null;
        StringBuilder? text = null;
        var start = 0;
        void Flush()
        {
            if (text is null) return;
            var s = text.ToString().TrimEnd();
            text = null;
            if (list.Count > 0 && list[^1] is var last && last.Level == level && last.Sub == sub && last.Where == where && last.Text == s)
                list[^1] = last with { Count = last.Count + 1 };
            else list.Add(new LogEntry(start, level!, sub!, where, s, ModOf(s, where)));
        }
        foreach (var raw in lines)
        {
            n++;
            var line = raw.TrimEnd('\r');
            if (Head.Match(line) is { Success: true } m)
            {
                Flush();
                level = m.Groups[1].Value;
                sub = m.Groups[2].Value;
                where = m.Groups[3].Success ? m.Groups[3].Value : null;
                text = new StringBuilder(m.Groups[4].Value);
                start = n;
            }
            else if (text is not null)
            {
                if (line.Length > 0 && text.Length < 20000) text.Append('\n').Append(line);
            }
            else if (line.Trim().Length > 0)
            {
                level = "LOG"; sub = ""; where = null;
                text = new StringBuilder(line);
                start = n;
            }
        }
        Flush();
        return list;
    }

    /// <summary>
    /// The end of the log (at most <paramref name="maxBytes"/>), read while the server keeps writing it, as entries; with
    /// <paramref name="problemsOnly"/> only warnings and errors. The newest <paramref name="max"/> entries are kept.
    /// </summary>
    public static LogTail Tail(string profileDir, int max = 300, LogFilter filter = LogFilter.All, long maxBytes = 2 * 1024 * 1024)
    {
        var path = PathOf(profileDir);
        if (!File.Exists(path)) return new LogTail(path, false, 0, null, 0, 0, 0, [], false);
        var info = new FileInfo(path);
        string text;
        var truncated = false;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (fs.Length > maxBytes)
            {
                fs.Seek(-maxBytes, SeekOrigin.End);
                truncated = true;
            }
            using var sr = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            text = sr.ReadToEnd();
        }
        var lines = text.Split('\n').ToList();
        if (truncated && lines.Count > 0) lines.RemoveAt(0); // a cut line
        var entries = Parse(lines);
        var errors = entries.Where(IsError).Sum(e => e.Count);
        var warnings = entries.Where(e => e.Level == "WARN").Sum(e => e.Count);
        var modProblems = entries.Where(IsModProblem).Sum(e => e.Count);
        var shown = filter switch
        {
            LogFilter.Errors => entries.Where(IsError).ToList(),
            LogFilter.Mods => entries.Where(IsModProblem).ToList(),
            _ => entries,
        };
        if (shown.Count > max) shown = shown.GetRange(shown.Count - max, max);
        return new LogTail(path, true, info.Length, info.LastWriteTime, errors, warnings, modProblems, shown, truncated);
    }
}
