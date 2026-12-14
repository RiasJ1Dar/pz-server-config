using System.Globalization;

namespace PzCfg.Core;

/// <summary>Checks and formats option values the way the game reads them.</summary>
public static class Values
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Formats a double like Java's String.valueOf for ordinary values ("1.0", "0.65").</summary>
    public static string FormatDouble(double v)
    {
        var s = v.ToString("R", Inv);
        if (s.Contains('E')) s = v.ToString("0.0###############", Inv);
        return s.Contains('.') ? s : s + ".0";
    }

    /// <summary>
    /// Checks <paramref name="input"/> for <paramref name="def"/>.
    /// Returns null when valid and puts the file form into <paramref name="normalized"/>;
    /// otherwise returns an error code with arguments (see i18n "err.*").
    /// </summary>
    public static ValueError? Validate(OptionDef def, string? input, out string normalized)
    {
        normalized = input ?? "";
        var s = (input ?? "").Trim();
        switch (def.Type)
        {
            case OptionType.Boolean:
                if (s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1") { normalized = "true"; return null; }
                if (s.Equals("false", StringComparison.OrdinalIgnoreCase) || s == "0") { normalized = "false"; return null; }
                return new ValueError("err.boolean");

            case OptionType.Integer:
            case OptionType.Enum:
            {
                if (!long.TryParse(s, NumberStyles.AllowLeadingSign, Inv, out var n))
                    return new ValueError("err.integer");
                double min = def.Type == OptionType.Enum ? 1 : def.Min ?? int.MinValue;
                double max = def.Type == OptionType.Enum ? def.Count : def.Max ?? int.MaxValue;
                if (n < min || n > max) return new ValueError("err.range", Num(min), Num(max));
                normalized = n.ToString(Inv);
                return null;
            }

            case OptionType.Double:
            {
                if (!double.TryParse(s.Replace(',', '.'), NumberStyles.Float, Inv, out var d) || double.IsNaN(d) || double.IsInfinity(d))
                    return new ValueError("err.number");
                if ((def.Min is { } mn && d < mn) || (def.Max is { } mx && d > mx))
                    return new ValueError("err.range", Num(def.Min ?? double.MinValue), Num(def.Max ?? double.MaxValue));
                normalized = FormatDouble(d);
                return null;
            }

            default: // String, Text
                var raw = input ?? "";
                if (raw.Contains('\n') || raw.Contains('\r'))
                {
                    if (def.Kind == OptionKind.Server) return new ValueError(def.Type == OptionType.Text ? "err.newlineText" : "err.newline");
                }
                if (def.MaxLength is > 0 && raw.Length > def.MaxLength)
                    return new ValueError("err.length", def.MaxLength.Value.ToString(Inv));
                normalized = raw;
                return null;
        }
    }

    /// <summary>The value the game ends up using: the file value when valid, otherwise the default.</summary>
    public static ValueStatus Status(OptionDef def, string? fileValue)
    {
        if (fileValue is null) return ValueStatus.Missing;
        return Validate(def, fileValue, out _) is null ? ValueStatus.Ok : ValueStatus.Invalid;
    }

    private static string Num(double d) => d == Math.Floor(d) && Math.Abs(d) < 1e15
        ? ((long)d).ToString(Inv)
        : d.ToString("R", Inv);
}

public sealed record ValueError(string Code, params string[] Args);

public enum ValueStatus
{
    /// <summary>The file holds a value the game accepts.</summary>
    Ok,
    /// <summary>The file has no such key: the game uses the default and adds it on next start.</summary>
    Missing,
    /// <summary>The file value is rejected by the game, which then uses the default.</summary>
    Invalid,
}
