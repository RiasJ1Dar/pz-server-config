using System.Globalization;

namespace PzCfg.Core;

/// <summary>
/// Sandbox options that mods add in media\sandbox-options.txt (zombie.sandbox.CustomSandboxOptions).
/// Read the way the game reads them, quirks included, so the program shows exactly the options the server will have.
/// </summary>
public static class ModSandbox
{
    /// <summary>The page id used for a mod's options that name no page (the game shows those nowhere).</summary>
    public const string NoPagePrefix = "_mod:";

    /// <summary>The file the game reads for <paramref name="mod"/>: the version folder's, else common's (getVersionDir, then getCommonDir).</summary>
    public static string? FileOf(ModInfo mod)
    {
        for (var i = mod.ContentDirs.Count - 1; i >= 0; i--)
        {
            var f = Path.Combine(mod.ContentDirs[i], "media", "sandbox-options.txt");
            if (File.Exists(f)) return f;
        }
        return null;
    }

    /// <summary>Options of <paramref name="mods"/> in load order; an id already taken (by the game or an earlier mod) is skipped.</summary>
    public static IReadOnlyList<OptionDef> Read(IEnumerable<ModInfo> mods, ISet<string> taken)
    {
        var res = new List<OptionDef>();
        foreach (var mod in mods)
        {
            if (FileOf(mod) is not { } file) continue;
            string text;
            try { text = File.ReadAllText(file); }
            catch (IOException) { continue; }
            IReadOnlyList<OptionDef> defs;
            try { defs = Parse(text, mod); }
            catch (FormatException) { continue; } // the game logs the error and skips the whole file
            foreach (var d in defs)
                if (taken.Add(d.Key)) res.Add(d);
        }
        return res;
    }

    /// <summary>Parses one file. Throws <see cref="FormatException"/> where the game would reject the whole file.</summary>
    public static IReadOnlyList<OptionDef> Parse(string text, ModInfo? mod = null)
    {
        // BufferedReader.readLine + append: line breaks vanish.
        text = text.Replace("\r", "").Replace("\n", "");
        text = StripComments(text);
        var root = new Block();
        ReadBlock(text, 0, root);
        var version = root.Get("VERSION") is { } v && int.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;
        if (version != 1) throw new FormatException("invalid or missing VERSION");
        var res = new List<OptionDef>();
        foreach (var b in root.Children)
        {
            if (!b.Type.Equals("option", StringComparison.OrdinalIgnoreCase)) throw new FormatException($"unknown block type \"{b.Type}\"");
            if (Option(b, mod) is { } d) res.Add(d);
        }
        return res;
    }

    private static OptionDef? Option(Block b, ModInfo? mod)
    {
        if (string.IsNullOrWhiteSpace(b.Id) || b.Id.Contains('=')) return null;
        var type = b.Get("type")?.Trim();
        if (string.IsNullOrEmpty(type)) return null;
        var page = NullIfBlank(b.Get("page"));
        var tr = NullIfBlank(b.Get("translation"));
        double? min = null, max = null;
        string? def;
        var count = 0;
        string? valueTr = null;
        OptionType t;
        switch (type)
        {
            case "boolean":
                if (b.Get("default") is not { } bd) return null;
                t = OptionType.Boolean;
                def = bd.Trim().Equals("true", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
                break;
            case "double":
                if (Dbl(b, "min") is not { } dmin || Dbl(b, "max") is not { } dmax || Dbl(b, "default") is not { } dd) return null;
                t = OptionType.Double;
                (min, max, def) = (dmin, dmax, Values.FormatDouble(dd));
                break;
            case "integer":
                if (Int(b, "min") is not { } imin || Int(b, "max") is not { } imax || Int(b, "default") is not { } id) return null;
                t = OptionType.Integer;
                (min, max, def) = (imin, imax, id.ToString(CultureInfo.InvariantCulture));
                break;
            case "enum":
                var nv = Int(b, "numValues") ?? -1;
                var ed = Int(b, "default") ?? -1;
                if (nv <= 0 || ed <= 0) return null;
                t = OptionType.Enum;
                (count, def, min, max) = (nv, ed.ToString(CultureInfo.InvariantCulture), 1, nv);
                valueTr = NullIfBlank(b.Get("valueTranslation"));
                break;
            case "string":
                if (b.Get("default") is not { } sd) return null;
                t = OptionType.String;
                def = sd.Trim();
                break;
            default:
                return null;
        }
        return new OptionDef
        {
            Kind = OptionKind.Sandbox,
            Key = b.Id,
            Type = t,
            Min = min,
            Max = max,
            Count = count,
            Default = def,
            Group = page ?? (mod is null ? null : NoPagePrefix + mod.Id),
            Tr = tr,
            ValueTr = valueTr,
            ModId = mod?.Id,
            ModName = mod?.Name,
        };
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // PZMath.tryParseDouble / tryParseInt: Double.parseDouble / Integer.parseInt of the trimmed text.
    private static double? Dbl(Block b, string key) =>
        b.Get(key) is { } s && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !double.IsNaN(d) ? d : null;

    private static int? Int(Block b, string key) =>
        b.Get(key) is { } s && int.TryParse(s.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) ? i : null;

    private sealed class Block
    {
        public string Type = "";
        public string? Id;
        public readonly List<string> Values = [];
        public readonly List<Block> Children = [];

        /// <summary>ScriptParser.Block.getValue: the first "key = value" whose trimmed key matches exactly; the text after '='.</summary>
        public string? Get(string key)
        {
            foreach (var v in Values)
            {
                var p = v.IndexOf('=');
                if (p > 0 && v[..p].Trim() == key) return v[(p + 1)..];
            }
            return null;
        }
    }

    /// <summary>ScriptParser.readBlock: a value is kept only when a comma ends it; text before '}' without a comma is lost.</summary>
    private static int ReadBlock(string s, int start, Block block)
    {
        int i;
        for (i = start; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '{')
            {
                var child = new Block();
                block.Children.Add(child);
                var header = s[start..i].Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                child.Type = header.Length > 0 ? header[0] : "";
                child.Id = header.Length > 1 ? header[1] : null;
                i = ReadBlock(s, i + 1, child);
                start = i;
            }
            else if (c == '}')
            {
                return i + 1;
            }
            else if (c == ',')
            {
                block.Values.Add(s[start..i]);
                start = i + 1;
            }
        }
        return i;
    }

    /// <summary>ScriptParser.stripComments: removes /* */ comments, nested ones too.</summary>
    public static string StripComments(string s)
    {
        var sb = new System.Text.StringBuilder(s);
        var end = LastIndexOf(sb, "*/", sb.Length - 1);
        while (end != -1)
        {
            var start = LastIndexOf(sb, "/*", end - 1);
            if (start == -1) break;
            var innerEnd = LastIndexOf(sb, "*/", end - 1);
            while (innerEnd > start)
            {
                var innerStart = start;
                start = LastIndexOf(sb, "/*", innerStart - 2);
                if (start == -1) break;
                innerEnd = LastIndexOf(sb, "*/", innerStart - 2);
            }
            if (start == -1) break;
            sb.Remove(start, end + 2 - start);
            end = LastIndexOf(sb, "*/", start);
        }
        return sb.ToString();
    }

    /// <summary>Java StringBuilder.lastIndexOf(str, fromIndex).</summary>
    private static int LastIndexOf(System.Text.StringBuilder sb, string str, int from)
    {
        if (from < 0) return -1;
        from = Math.Min(from, sb.Length - str.Length);
        for (var i = from; i >= 0; i--)
        {
            var ok = true;
            for (var j = 0; j < str.Length && ok; j++) ok = sb[i + j] == str[j];
            if (ok) return i;
        }
        return -1;
    }
}
