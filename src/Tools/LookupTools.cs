using System.ComponentModel;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace XsltMcpServer.Tools;

[McpServerToolType]
public static class LookupTools
{
    private const string LookupVersion =
        "Optional XSLT version (\"1.0\", \"2.0\", \"3.0\", \"4.0\"). An entry added later is reported as not in that version.";

    private const string ListVersion =
        "Optional XSLT version (\"1.0\", \"2.0\", \"3.0\", \"4.0\"). Entries added later are left out.";

    /// <summary>The entry's page, headed by the version that added it.</summary>
    private static string Page(SpecEntry entry) =>
        XsltVersions.SinceLabel(entry) is { } since ? $"Since: {since}\n\n{entry.Body}" : entry.Body;

    /// <summary>
    /// The page for an exact match, or the "not in this version" answer. Null when the version
    /// argument is not valid (the caller reports it).
    /// </summary>
    private static string Answer(SpecEntry entry, string? version) =>
        version is not null && XsltVersions.IsNewerThan(entry, version)
            ? XsltVersions.NotInVersion(entry, version) + "."
            : Page(entry);

    private static string? BadVersion(string? version, out string? normalized)
    {
        normalized = null;
        if (version is null) return null;
        if (XsltVersions.TryNormalize(version, out var v)) { normalized = v; return null; }
        return $"Unsupported version '{version}'. Use one of: {string.Join(", ", XsltVersions.Supported)}.";
    }

    private static IEnumerable<SpecEntry> InVersion(IEnumerable<SpecEntry> entries, string? version) =>
        version is null ? entries : entries.Where(e => !XsltVersions.IsNewerThan(e, version));

    [McpServerTool(Name = "xslt_lookup_instruction", Title = "Look up an XSLT instruction", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Look up an XSLT instruction by exact name (e.g., 'xsl:for-each-group'). " +
        "Returns the version that added it and the complete spec reference with attributes, content model, examples, and error codes.")]
    public static string LookupInstruction(
        SpecIndex index,
        [Description("XSLT instruction name (e.g., 'xsl:for-each-group', 'xsl:template')")] string name,
        [Description(LookupVersion)] string? version = null)
    {
        if (BadVersion(version, out var v) is { } bad) return bad;
        var entry = index.Lookup("instruction", name)
                    ?? (!name.StartsWith("xsl:", StringComparison.OrdinalIgnoreCase) ? index.Lookup("instruction", "xsl:" + name) : null);
        return entry != null
            ? Answer(entry, v)
            : $"Instruction '{name}' not found. Use xslt_list_instructions to see all available instructions.";
    }

    [McpServerTool(Name = "xslt_lookup_function", Title = "Look up an XPath/XSLT function", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Look up an XPath/XSLT function by exact name (e.g., 'fn:tokenize', 'map:get'). " +
        "Returns the version that added it, signature, parameters, return type, description, and examples.")]
    public static string LookupFunction(
        SpecIndex index,
        [Description("Function name (e.g., 'fn:tokenize', 'fn:count', 'fn:string-join')")] string name,
        [Description(LookupVersion)] string? version = null)
    {
        if (BadVersion(version, out var v) is { } bad) return bad;
        var bare = name.EndsWith("()", StringComparison.Ordinal) ? name[..^2] : name;
        var entry = index.Lookup("function", bare)
                    ?? (!bare.Contains(':', StringComparison.Ordinal) ? index.Lookup("function", "fn:" + bare) : null);
        return entry != null
            ? Answer(entry, v)
            : $"Function '{name}' not found. Use xslt_list_functions to see all available functions.";
    }

    [McpServerTool(Name = "xslt_lookup_output_method", Title = "Look up an output method", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Look up an XSLT output method (xml, html, json, text, xhtml, csv, adaptive). " +
        "Returns the version that added it, all serialization parameters and behavior.")]
    public static string LookupOutputMethod(
        SpecIndex index,
        [Description("Output method name (e.g., 'xml', 'html', 'json', 'text')")] string name,
        [Description(LookupVersion)] string? version = null)
    {
        if (BadVersion(version, out var v) is { } bad) return bad;
        var entry = index.Lookup("output-method", name);
        if (entry != null)
            return Answer(entry, v);

        return $"Output method '{name}' not found. Available methods: " +
               string.Join(", ", InVersion(index.GetByCategory("output-method"), v).Select(e => e.Name).Order(StringComparer.Ordinal));
    }

    [McpServerTool(Name = "xslt_lookup_error_code", Title = "Look up an error code", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Look up an XSLT/XPath error code by exact code (e.g., 'XTSE0010', 'FODC0002'). " +
        "Returns the version that added it, description, conditions, and fix suggestions.")]
    public static string LookupErrorCode(
        SpecIndex index,
        [Description("Error code (e.g., 'XTSE0010', 'FODC0002', 'XPDY0002')")] string code,
        [Description(LookupVersion)] string? version = null)
    {
        if (BadVersion(version, out var v) is { } bad) return bad;
        var entry = index.Lookup("error-code", code.Trim());
        if (entry != null)
            return Answer(entry, v);

        return $"Error code '{code}' not found. Use xslt_search with the error code prefix (e.g., 'XTSE') to find related errors.";
    }

    [McpServerTool(Name = "xslt_search", Title = "Search the XSLT spec corpus", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Search across all XSLT spec files by keyword. Returns matching entries with relevant excerpts.")]
    public static string Search(
        SpecIndex index,
        [Description("Search query — keywords or natural language")] string query,
        [Description("Maximum results to return (default 10)")] int limit = 10,
        [Description(ListVersion)] string? version = null)
    {
        if (BadVersion(version, out var v) is { } bad) return bad;
        var results = InVersion(index.Search(query), v).ToList();
        if (results.Count == 0)
            return v is null ? $"No results found for '{query}'." : $"No results found for '{query}' in XSLT {v}.";

        var sb = new StringBuilder();
        sb.AppendLine(v is null
            ? $"Found {results.Count} result(s) for '{query}':"
            : $"Found {results.Count} result(s) for '{query}' in XSLT {v}:");
        sb.AppendLine();

        foreach (var entry in results.Take(limit))
        {
            sb.AppendLine($"## {entry.Name} ({entry.Category})");
            if (XsltVersions.SinceLabel(entry) is { } since)
                sb.AppendLine($"Since: {since}");

            // Show first ~200 chars of body as excerpt
            var excerpt = entry.Body.Length > 200 ? entry.Body[..200] + "..." : entry.Body;
            // Trim to last complete line
            var lastNewline = excerpt.LastIndexOf('\n');
            if (lastNewline > 100)
                excerpt = excerpt[..lastNewline] + "...";
            sb.AppendLine(excerpt);
            sb.AppendLine();
        }

        return sb.ToString();
    }

    [McpServerTool(Name = "xslt_list_instructions", Title = "List XSLT instructions", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "List all XSLT instructions with the version that added each and a one-line description.")]
    public static string ListInstructions(
        SpecIndex index,
        [Description(ListVersion)] string? version = null)
    {
        if (BadVersion(version, out var v) is { } bad) return bad;
        var instructions = InVersion(index.GetByCategory("instruction"), v).ToList();
        if (instructions.Count == 0)
            return "No instructions found in the spec index.";

        var sb = new StringBuilder();
        sb.AppendLine(v is null ? $"# XSLT Instructions ({instructions.Count})" : $"# XSLT {v} Instructions ({instructions.Count})");
        sb.AppendLine();

        foreach (var entry in instructions.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            var desc = GetFirstDescription(entry.Body);
            var since = XsltVersions.SinceLabel(entry) is { } s ? $" ({s})" : "";
            sb.AppendLine($"- **{entry.Name}**{since} — {desc}");
        }

        return sb.ToString();
    }

    [McpServerTool(Name = "xslt_list_functions", Title = "List XPath/XSLT functions", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "List all XPath/XSLT functions organized by category, with the version that added each.")]
    public static string ListFunctions(
        SpecIndex index,
        [Description(ListVersion)] string? version = null)
    {
        if (BadVersion(version, out var v) is { } bad) return bad;
        var functions = InVersion(index.GetByCategory("function"), v).ToList();
        if (functions.Count == 0)
            return "No functions found in the spec index.";

        var sb = new StringBuilder();
        sb.AppendLine(v is null ? $"# XPath/XSLT Functions ({functions.Count})" : $"# XPath/XSLT Functions in XSLT {v} ({functions.Count})");
        sb.AppendLine();

        var grouped = functions
            .GroupBy(e => GetFunctionGroup(e.FilePath))
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in grouped)
        {
            sb.AppendLine($"## {group.Key}");
            foreach (var entry in group.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                var desc = GetFirstDescription(entry.Body);
                var since = XsltVersions.SinceLabel(entry) is { } s ? $" ({s})" : "";
                sb.AppendLine($"- **{entry.Name}**{since} — {desc}");
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    [McpServerTool(Name = "xslt_compare_versions", Title = "Show when a feature was added", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "For a given XSLT instruction or XPath function, report which spec version introduced it " +
        "and a link to the spec. Useful for disambiguating features added in XSLT 3.0 vs earlier versions, " +
        "and for identifying anything that is an XSLT 4.0 working-draft addition (since: \"4.0\"). " +
        "'since' is the XPath version for functions and axes, and 'sinceXslt' the XSLT version that first has the entry.")]
    public static string CompareVersions(
        SpecIndex index,
        [Description("Instruction or function name (e.g., 'xsl:merge', 'fn:transform', 'xsl:iterate')")] string name)
    {
        var entry = index.Lookup("instruction", name)
                    ?? index.Lookup("function", name)
                    ?? (!name.StartsWith("xsl:", StringComparison.OrdinalIgnoreCase) ? index.Lookup("instruction", "xsl:" + name) : null)
                    ?? (!name.Contains(':', StringComparison.Ordinal) ? index.Lookup("function", "fn:" + name) : null)
                    ?? index.Lookup(name);

        if (entry == null)
            return JsonSerializer.Serialize(new
            {
                ok = false,
                name,
                message = $"No spec entry found for '{name}'. Try xslt_search or xslt_list_instructions."
            }, XsltErrorMapper.JsonOpts);

        return JsonSerializer.Serialize(new
        {
            ok = true,
            name = entry.Name,
            since = string.IsNullOrEmpty(entry.Since) ? null : entry.Since,
            sinceXslt = XsltVersions.ToXslt(entry.Since),
            specUrl = string.IsNullOrEmpty(entry.SpecUrl) ? null : entry.SpecUrl,
            category = string.IsNullOrEmpty(entry.Category) ? null : entry.Category
        }, XsltErrorMapper.JsonOpts);
    }

    [McpServerTool(Name = "xslt_find_examples", Title = "Find curated XSLT examples", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false), Description(
        "Find working, curated XSLT examples for a given feature (e.g., 'xsl:merge', 'streaming', 'fn:transform'). " +
        "Returns one or more example entries with full XSLT code, prose explanation, and common pitfalls. " +
        "Use this BEFORE writing XSLT — examples teach idiom in a way spec prose cannot.")]
    public static string FindExamples(
        SpecIndex index,
        [Description("Feature or topic name (e.g., 'xsl:merge', 'streaming', 'xsl:fork')")] string topic,
        [Description(ListVersion)] string? version = null)
    {
        if (BadVersion(version, out var v) is { } bad) return bad;
        var examples = InVersion(index.GetByCategory("example"), v)
            .Where(e => e.Name.Contains(topic, StringComparison.OrdinalIgnoreCase)
                     || (e.Body ?? "").Contains(topic, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Name.Contains(topic, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e => new
            {
                name = e.Name,
                specUrl = string.IsNullOrEmpty(e.SpecUrl) ? null : e.SpecUrl,
                since = string.IsNullOrEmpty(e.Since) ? null : e.Since,
                content = e.Body
            })
            .Take(5)
            .ToArray();

        return JsonSerializer.Serialize(new
        {
            ok = true,
            topic,
            version = v,
            count = examples.Length,
            examples
        }, XsltErrorMapper.JsonOpts);
    }

    /// <summary>
    /// Extracts the first non-heading, non-empty line from the body as a short description.
    /// </summary>
    private static string GetFirstDescription(string body)
    {
        foreach (var line in body.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;
            // Truncate long descriptions
            return trimmed.Length > 120 ? trimmed[..120] + "..." : trimmed;
        }
        return "(no description)";
    }

    /// <summary>
    /// Infers the function group (string, numeric, etc.) from the file path.
    /// </summary>
    private static string GetFunctionGroup(string filePath)
    {
        // A file path (".../functions/string/fn-concat.md") or an embedded resource name
        // ("XsltMcpServer....functions.string.fn-concat.md"): split on both separators.
        var parts = filePath.Replace('\\', '/').Split('/', '.');
        // Look for the directory name before the filename, under functions/
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (string.Equals(parts[i], "functions", StringComparison.OrdinalIgnoreCase) && i + 1 < parts.Length - 1)
                return char.ToUpperInvariant(parts[i + 1][0]) + parts[i + 1][1..];
        }
        return "Other";
    }
}
