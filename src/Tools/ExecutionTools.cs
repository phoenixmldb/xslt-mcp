using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using PhoenixmlDb.XQuery.Parser;
using PhoenixmlDb.Xslt;
using PhoenixmlDb.Xslt.Engine;
using XsltMcpServer.Models;

namespace XsltMcpServer.Tools;

[McpServerToolType]
public static class ExecutionTools
{
    [McpServerTool(Name = "xslt_transform", Title = "Run an XSLT transformation", ReadOnly = true, Destructive = false,
        Idempotent = true, OpenWorld = false), Description(
        "Execute an XSLT transformation. Provide the stylesheet and source XML. Returns a JSON result with 'ok', 'value', 'elapsedMs', " +
        "or 'errors' with code+location, and 'warnings' when the stylesheet uses a feature newer than its declared XSLT version. " +
        "The run reads no files and no network unless the server allows it; pass secondary documents in 'documents'.")]
    public static async Task<string> Transform(
        [Description("XSLT stylesheet (complete XML)")] string stylesheet,
        [Description("Source XML document to transform")] string sourceXml,
        [Description("Optional JSON object mapping parameter name → value, e.g. {\"name\": \"value\", \"count\": 42}. Strings bind as xs:string, numbers as xs:double, booleans as xs:boolean.")] string? parameters = null,
        [Description("Optional JSON object mapping URI → XML for doc()/document()/xsl:include resolution: {\"lookup.xml\": \"<lookup/>\"}. Relative names resolve against the stylesheet's base URI; pass absolute or bare names.")] string? documents = null,
        [Description(VersionParameter)] string? version = null,
        SpecIndex? index = null,
        RunAccess? access = null,
        CancellationToken cancellationToken = default)
    {
        if (!RunSupport.TryReadVersion(version, out var requested, out var versionError))
            return versionError!;
        if (ValidateJsonArguments(parameters, documents) is { } jsonError)
            return jsonError;

        access ??= RunAccess.Default;
        var lint = VersionLint.CheckStylesheet(stylesheet, requested, index ?? SpecIndex.Embedded);
        var warnings = Warnings(lint);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        InlineDocuments? inputs = null;
        try
        {
            var output = await RunSupport.WithTimeoutAsync(async ct =>
            {
                var (preloaded, inline) = XsltErrorMapper.BuildInputs(documents);
                inputs = inline;
                var transformer = new XsltTransformer
                {
                    PreloadedResources = preloaded,
                    ResourcePolicy = access.BuildPolicy(inline),
                    MessageListener = inline.OnMessage,
                };
                // Use a synthetic base URI so relative doc() references (e.g. "lookup.xml") resolve
                // to http://xslt-mcp.internal/lookup.xml, which the inline documents serve.
                var baseUri = inline.Count > 0 ? XsltErrorMapper.SyntheticBaseUri : null;
                await access.CompileAsync(async () => { await transformer.LoadStylesheetAsync(stylesheet, baseUri); return true; }, ct);
                ct.ThrowIfCancellationRequested();
                XsltErrorMapper.ApplyParameters(transformer, parameters);
                return await transformer.TransformAsync(sourceXml, ct);
            }, access.Timeout, cancellationToken);
            sw.Stop();
            return RunSupport.Serialize(
                TransformResult.Success(output, outputMethod: null, sw.ElapsedMilliseconds) with { Warnings = warnings });
        }
        catch (Exception ex) when (RunSupport.MapFailure(ex, inputs) is { } failure)
        {
            return RunSupport.Serialize(failure with { Warnings = warnings });
        }
    }

    internal const string VersionParameter =
        "Optional XSLT version to check against: \"1.0\", \"2.0\", \"3.0\" or \"4.0\". " +
        "Default: the stylesheet's own version attribute.";

    internal static string? ValidateJsonArguments(string? parameters, string? documents)
    {
        if (!string.IsNullOrEmpty(parameters))
        {
            try { JsonDocument.Parse(parameters).Dispose(); }
            catch (JsonException ex)
            {
                return RunSupport.Fail("XMCP0002", $"Invalid parameters JSON: {ex.Message}");
            }
        }

        if (!string.IsNullOrEmpty(documents))
        {
            try { JsonDocument.Parse(documents).Dispose(); }
            catch (JsonException ex)
            {
                return RunSupport.Fail("XMCP0003", $"Invalid documents JSON: {ex.Message}");
            }
        }
        return null;
    }

    internal static IReadOnlyList<TransformError>? Warnings(VersionLintResult lint) =>
        lint.Findings.Count == 0 ? null : RunSupport.ToErrors(lint);

    [McpServerTool(Name = "xslt_validate", Title = "Validate an XSLT stylesheet", ReadOnly = true, Destructive = false,
        Idempotent = true, OpenWorld = false), Description(
        "Validate an XSLT stylesheet. Compiles without executing, and checks that the stylesheet uses no feature newer than its " +
        "declared XSLT version (the 'version' argument, else the stylesheet's version attribute). Returns a JSON result with 'ok' " +
        "true on success, or 'errors' with code/line/column on failure. A newer feature is error XMCP0005, which names the " +
        "feature and the version that added it.")]
    public static async Task<string> Validate(
        [Description("XSLT stylesheet (complete XML) to validate")] string stylesheet,
        [Description(VersionParameter)] string? version = null,
        SpecIndex? index = null,
        RunAccess? access = null,
        CancellationToken cancellationToken = default)
    {
        if (!RunSupport.TryReadVersion(version, out var requested, out var versionError))
            return versionError!;

        access ??= RunAccess.Default;
        var lintErrors = RunSupport.ToErrors(VersionLint.CheckStylesheet(stylesheet, requested, index ?? SpecIndex.Embedded));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        TransformError[] engineErrors = [];
        var inputs = new InlineDocuments();
        try
        {
            await RunSupport.WithTimeoutAsync(async ct =>
            {
                var transformer = new XsltTransformer { ResourcePolicy = access.BuildPolicy(inputs) };
                await access.CompileAsync(async () => { await transformer.LoadStylesheetAsync(stylesheet); return true; }, ct);
                return true;
            }, access.Timeout, cancellationToken);
        }
        catch (Exception ex) when (RunSupport.MapFailure(ex, inputs) is { } failure)
        {
            engineErrors = failure.Errors!.ToArray();
        }
        sw.Stop();

        if (engineErrors.Length == 0 && lintErrors.Length == 0)
            return RunSupport.Serialize(TransformResult.Success(value: null, outputMethod: null, sw.ElapsedMilliseconds));
        return RunSupport.Serialize(TransformResult.Failure([.. engineErrors, .. lintErrors]));
    }

    [McpServerTool(Name = "xslt_explain_error", Title = "Explain an error code", ReadOnly = true, Destructive = false,
        Idempotent = true, OpenWorld = false), Description(
        "Explain an XSLT/XPath error code. Returns the spec definition, common causes, and fix suggestions. " +
        "An exact code match is returned as is; otherwise the closest entry is returned and marked as a fuzzy match.")]
    public static string ExplainError(
        SpecIndex index,
        [Description("Error code (e.g., 'XTSE0010', 'FODC0002')")] string errorCode)
    {
        var code = errorCode.Trim();
        var entry = index.Lookup("error-code", code);
        if (entry != null)
            return entry.Body;

        // Fuzzy: an error code that starts with what was given (a family prefix such as "XTSE05"),
        // then a full-text search. Never presented as the answer for the code itself.
        var fuzzy = index.GetByCategory("error-code")
                        .Where(e => e.Name.StartsWith(code, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault()
                    ?? (code.Length >= 4 ? index.Search(code).FirstOrDefault() : null);
        if (fuzzy != null)
            return $"Fuzzy match: no entry for '{code}'. The closest entry is {fuzzy.Name} ({fuzzy.Category}); " +
                   $"it may not describe '{code}'.\n\n{fuzzy.Body}";

        return $"Error code '{code}' not found in the spec reference. " +
               "Common prefixes: XTSE (static errors), XTDE (dynamic errors), " +
               "XPDY (XPath dynamic), FODC (functions/operators).";
    }

    [McpServerTool(Name = "xslt_test", Title = "Test an XSLT transformation", ReadOnly = true, Destructive = false,
        Idempotent = true, OpenWorld = false), Description(
        "Apply a stylesheet to source XML and assert the output XML-equals expectedXml (canonicalized DeepEquals comparison, ignoring whitespace differences). " +
        "Returns { passed: bool, actual?: string, expected?: string, diff?: string, warnings?: [...] }. " +
        "Use this for red/green TDD on XSLT — faster than running transform and parsing the result manually.")]
    public static async Task<string> Test(
        [Description("XSLT stylesheet (complete XML)")] string stylesheet,
        [Description("Source XML document")] string sourceXml,
        [Description("Expected output XML — compared via XDocument.DeepEquals after parsing")] string expectedXml,
        [Description("Optional JSON object of stylesheet parameters: {\"name\": \"value\"}")] string? parameters = null,
        [Description("Optional JSON object mapping URI → XML for doc()/document() resolution.")] string? documents = null,
        [Description(VersionParameter)] string? version = null,
        SpecIndex? index = null,
        RunAccess? access = null,
        CancellationToken cancellationToken = default)
    {
        var transformJson = await Transform(stylesheet, sourceXml, parameters, documents, version, index, access, cancellationToken);
        using var doc = JsonDocument.Parse(transformJson);
        if (!doc.RootElement.GetProperty("ok").GetBoolean())
        {
            return JsonSerializer.Serialize(new
            {
                passed = false,
                error = transformJson
            }, XsltErrorMapper.JsonOpts);
        }

        var actual = doc.RootElement.GetProperty("value").GetString() ?? "";
        var warnings = doc.RootElement.TryGetProperty("warnings", out var w) ? w.Clone() : (JsonElement?)null;

        bool passed;
        string? diff = null;
        try
        {
            passed = XmlEquals(actual, expectedXml);
            if (!passed) diff = SimpleDiff(actual, expectedXml);
        }
        catch (System.Xml.XmlException ex)
        {
            passed = actual.Trim() == expectedXml.Trim();
            diff = passed ? null : $"XML parse error during DeepEquals ({ex.Message}); comparing as strings.\n" + SimpleDiff(actual, expectedXml);
        }

        return JsonSerializer.Serialize(new
        {
            passed,
            actual,
            expected = expectedXml,
            diff,
            warnings
        }, XsltErrorMapper.JsonOpts);
    }

    private static bool XmlEquals(string a, string b)
    {
        var da = System.Xml.Linq.XDocument.Parse(a, System.Xml.Linq.LoadOptions.None);
        var db = System.Xml.Linq.XDocument.Parse(b, System.Xml.Linq.LoadOptions.None);
        return System.Xml.Linq.XNode.DeepEquals(da, db);
    }

    private static string SimpleDiff(string a, string b)
    {
        var la = a.Split('\n');
        var lb = b.Split('\n');
        var sb = new System.Text.StringBuilder();
        var max = Math.Max(la.Length, lb.Length);
        for (var i = 0; i < max; i++)
        {
            var actualLine = i < la.Length ? la[i] : "";
            var expectedLine = i < lb.Length ? lb[i] : "";
            if (actualLine != expectedLine)
            {
                sb.AppendLine($"- {expectedLine}");
                sb.AppendLine($"+ {actualLine}");
            }
        }
        return sb.ToString();
    }

    [McpServerTool(Name = "xpath_evaluate", Title = "Evaluate an XPath expression", ReadOnly = true, Destructive = false,
        Idempotent = true, OpenWorld = false), Description(
        "Evaluate an XPath expression against XML. Returns a JSON result with 'ok', 'value', 'elapsedMs', or 'errors' with code+location. " +
        "The expression runs inside an XSLT 3.0 stylesheet (XPath 3.1 rules). With 'version', the expression is also checked " +
        "against that XSLT version's XPath, and features newer than it are reported in 'warnings'.")]
    public static async Task<string> EvaluateXPath(
        [Description("XPath expression to evaluate")] string xpath,
        [Description("Source XML document")] string xml,
        [Description("Optional XSLT version whose XPath to check against: \"1.0\" (XPath 1.0), \"2.0\" (XPath 2.0), \"3.0\" (XPath 3.1), \"4.0\".")] string? version = null,
        SpecIndex? index = null,
        RunAccess? access = null,
        CancellationToken cancellationToken = default)
    {
        if (!RunSupport.TryReadVersion(version, out var requested, out var versionError))
            return versionError!;
        access ??= RunAccess.Default;

        List<TransformError>? warnings = null;
        if (requested is not null)
        {
            warnings = [.. RunSupport.ToErrors(VersionLint.CheckXPath(xpath, requested, index ?? SpecIndex.Embedded))];
            if (requested != "3.0")
            {
                // The check uses the requested version; execution always uses a version="3.0"
                // wrapper, so the result follows XPath 3.1 rules, not those of the requested version.
                warnings.Add(new TransformError("XMCP0012",
                    $"Evaluated as XPath 3.1 in an XSLT 3.0 stylesheet, not under XSLT {requested} rules; " +
                    "results that depend on version-specific behaviour (for example XPath 1.0 node-set to string conversion) can differ.",
                    null, null, null, null));
            }
            if (warnings.Count == 0) warnings = null;
        }

        // Wrap the XPath expression in a minimal XSLT stylesheet.
        var escapedXPath = System.Security.SecurityElement.Escape(xpath);
        var stylesheet = $"""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:output method="text"/>
              <xsl:template match="/">
                <xsl:value-of select="{escapedXPath}"/>
              </xsl:template>
            </xsl:stylesheet>
            """;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var inputs = new InlineDocuments();
        try
        {
            var output = await RunSupport.WithTimeoutAsync(async ct =>
            {
                var transformer = new XsltTransformer { ResourcePolicy = access.BuildPolicy(inputs), MessageListener = inputs.OnMessage };
                await access.CompileAsync(async () => { await transformer.LoadStylesheetAsync(stylesheet); return true; }, ct);
                return await transformer.TransformAsync(xml, ct);
            }, access.Timeout, cancellationToken);
            sw.Stop();
            return RunSupport.Serialize(
                TransformResult.Success(output, outputMethod: null, sw.ElapsedMilliseconds) with { Warnings = warnings });
        }
        catch (Exception ex) when (RunSupport.MapFailure(ex, inputs) is { } failure)
        {
            return RunSupport.Serialize(failure with { Warnings = warnings });
        }
    }
}
