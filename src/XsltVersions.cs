using System.Globalization;

namespace XsltMcpServer;

/// <summary>
/// XSLT version numbers as the tools take them ("1.0", "2.0", "3.0", "4.0"), and the mapping
/// from a corpus entry's <c>since</c> to the XSLT version that first has it.
/// </summary>
/// <remarks>
/// The corpus records functions and axes by the XPath / F&amp;O version that added them, and
/// everything else by the XSLT version. XSLT 1.0 uses XPath 1.0, XSLT 2.0 uses XPath 2.0, and
/// XSLT 3.0 uses XPath 3.0 with maps, so an XPath 3.1 entry is available in XSLT 3.0.
/// </remarks>
public static class XsltVersions
{
    /// <summary>The versions the <c>version</c> parameter accepts.</summary>
    public static readonly IReadOnlyList<string> Supported = ["1.0", "2.0", "3.0", "4.0"];

    /// <summary>
    /// Normalizes a requested version. Accepts "1.0".."4.0" and the bare digits "1".."4".
    /// Returns false for anything else.
    /// </summary>
    public static bool TryNormalize(string? requested, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(requested))
            return false;
        var v = requested.Trim();
        if (v.Length == 1 && v[0] is >= '1' and <= '4')
            v += ".0";
        if (!Supported.Contains(v, StringComparer.Ordinal))
            return false;
        normalized = v;
        return true;
    }

    /// <summary>
    /// The XSLT version a stylesheet's <c>version</c> attribute selects. Any decimal is
    /// accepted (XSLT 3.0 §3.9): below 2.0 is 1.0, below 3.0 is 2.0, below 4.0 is 3.0, and
    /// anything higher is 4.0. Null when the value is not a number.
    /// </summary>
    public static string? FromAttribute(string? value)
    {
        if (value is null
            || !decimal.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)
            || d <= 0)
            return null;
        return d < 2.0m ? "1.0" : d < 3.0m ? "2.0" : d < 4.0m ? "3.0" : "4.0";
    }

    /// <summary>
    /// True when a version attribute asks for forwards-compatible processing: a number that is
    /// not 1.0, 2.0, 3.0 or 4.0 (for example DocBook's "1.1"). False for those four and for a
    /// value that is not a number.
    /// </summary>
    public static bool IsForwardsCompatible(string? value) =>
        value is not null
        && decimal.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var d)
        && d > 0 && d is not (1.0m or 2.0m or 3.0m or 4.0m);

    /// <summary>
    /// The XSLT version in which a corpus <c>since</c> value is available: "3.1" (XPath 3.1)
    /// is XSLT 3.0. Null for an empty or unreadable value.
    /// </summary>
    public static string? ToXslt(string? since) => since?.Trim() switch
    {
        "1.0" => "1.0",
        "2.0" => "2.0",
        "3.0" or "3.1" => "3.0",
        "4.0" => "4.0",
        _ => null,
    };

    /// <summary>Numeric comparison of two normalized versions.</summary>
    public static int Compare(string a, string b) =>
        decimal.Parse(a, CultureInfo.InvariantCulture).CompareTo(decimal.Parse(b, CultureInfo.InvariantCulture));

    /// <summary>True when <paramref name="entry"/> was added after XSLT <paramref name="version"/>.</summary>
    public static bool IsNewerThan(SpecEntry entry, string version) =>
        ToXslt(entry.Since) is { } x && Compare(x, version) > 0;

    /// <summary>True for entries whose <c>since</c> is an XPath version (functions, axes).</summary>
    public static bool IsXPathEntry(SpecEntry entry) =>
        string.Equals(entry.Category, "function", StringComparison.OrdinalIgnoreCase)
        || string.Equals(entry.Category, "axis", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A label for where an entry was added: "XSLT 3.0", or "XPath 3.1 / XSLT 3.0" for XPath
    /// entries. Null when the entry has no <c>since</c>.
    /// </summary>
    public static string? SinceLabel(SpecEntry entry)
    {
        if (string.IsNullOrEmpty(entry.Since))
            return null;
        var xslt = ToXslt(entry.Since) ?? entry.Since;
        return IsXPathEntry(entry) ? $"XPath {entry.Since} / XSLT {xslt}" : $"XSLT {xslt}";
    }

    /// <summary>The refusal text for an entry newer than <paramref name="version"/>.</summary>
    public static string NotInVersion(SpecEntry entry, string version) =>
        $"{entry.Name} is not in XSLT {version} (added in {SinceLabel(entry)})";
}
