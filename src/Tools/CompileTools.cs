using System.Collections.Concurrent;
using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PhoenixmlDb.Xslt;
using XsltMcpServer.Models;

namespace XsltMcpServer.Tools;

[McpServerToolType]
public static class CompileTools
{
    /// <summary>The text of the tool error for a handle that is not in the cache.</summary>
    public const string UnknownHandleMessage = "unknown or expired handle; call xslt_compile again";

    /// <summary>How many compiled stylesheets the cache keeps; the oldest goes first.</summary>
    internal const int MaxEntries = 256;

    private sealed class Entry(CompiledStylesheet compiled, string stylesheet, long sequence)
    {
        public CompiledStylesheet Compiled { get; } = compiled;
        public string Stylesheet { get; } = stylesheet;
        public long Sequence { get; } = sequence;
    }

    private static long _sequence;

    // Process-wide, keyed by the stylesheet's hash: a handle belongs to no session, so a
    // stateless (2026-07-28) client, a legacy session, and a client that reconnects all reach the
    // same entry. A handle is only a cache key; losing it costs a recompile, never a wrong result.
    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.Ordinal);

    internal static string HandleOf(string stylesheet) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(stylesheet)))[..16];

    /// <summary>Drops a handle, as eviction would. For tests.</summary>
    internal static bool Forget(string handle) => Cache.TryRemove(handle, out _);

    private static bool TryGet(string handle, out Entry entry) => Cache.TryGetValue(handle, out entry!);

    private static void Store(string handle, CompiledStylesheet compiled, string stylesheet)
    {
        Cache.TryAdd(handle, new Entry(compiled, stylesheet, Interlocked.Increment(ref _sequence)));
        // Oldest compiled first out, once the cache is over its size.
        while (Cache.Count > MaxEntries)
        {
            var oldest = Cache.MinBy(kv => kv.Value.Sequence);
            if (oldest.Key is null || !Cache.TryRemove(oldest.Key, out _))
                break;
        }
    }

    [McpServerTool(Name = "xslt_compile", Title = "Compile an XSLT stylesheet", ReadOnly = false, Destructive = false,
        Idempotent = true, OpenWorld = false), Description(
        "Compile an XSLT stylesheet and return a handle that can be reused via xslt_apply. The same stylesheet always produces the same handle (SHA256-based) — calling compile twice is idempotent. " +
        "Handles are kept by the server process, not by a session. The cache keeps the 256 most recently compiled stylesheets; an older handle expires and xslt_apply then fails with \"" + UnknownHandleMessage + "\".")]
    public static async Task<string> Compile(
        [Description("XSLT stylesheet (complete XML)")] string stylesheet,
        RunAccess? access = null,
        CancellationToken cancellationToken = default)
    {
        var handle = HandleOf(stylesheet);
        if (TryGet(handle, out _))
            return System.Text.Json.JsonSerializer.Serialize(new { ok = true, handle }, XsltErrorMapper.JsonOpts);

        access ??= RunAccess.Default;
        var inputs = new InlineDocuments();
        try
        {
            var compiled = await RunSupport.WithTimeoutAsync(ct => access.CompileAsync(() => CompiledStylesheet.CompileAsync(
                stylesheet, XsltErrorMapper.SyntheticBaseUri,
                new XsltCompileOptions { ResourcePolicy = access.BuildPolicy(inputs) }, ct), ct),
                access.Timeout, cancellationToken);
            Store(handle, compiled, stylesheet);
            return System.Text.Json.JsonSerializer.Serialize(new { ok = true, handle }, XsltErrorMapper.JsonOpts);
        }
        catch (Exception ex) when (RunSupport.MapFailure(ex, inputs) is { } failure)
        {
            return RunSupport.Serialize(failure);
        }
    }

    /// <summary>
    /// Apply a previously compiled stylesheet (from xslt_compile) to a source XML document.
    /// Returns the same TransformResult shape as xslt_transform. Each call gets a new
    /// transformer, so parameters never carry over from one call to the next.
    /// </summary>
    [McpServerTool(Name = "xslt_apply", Title = "Apply a compiled stylesheet", ReadOnly = true, Destructive = false,
        Idempotent = true, OpenWorld = false), Description(
        "Apply a previously compiled stylesheet (from xslt_compile) to a source XML document. Returns the same TransformResult shape as xslt_transform. " +
        "Parameters apply to this call only. An unknown or expired handle is a tool error: call xslt_compile again.")]
    public static async Task<string> Apply(
        [Description("Handle returned by xslt_compile")] string handle,
        [Description("Source XML document")] string sourceXml,
        [Description("Optional JSON object mapping parameter name → value, e.g. {\"name\": \"value\", \"count\": 42}. Strings bind as xs:string, numbers as xs:double, booleans as xs:boolean.")] string? parameters = null,
        [Description("Optional JSON object mapping URI → XML for doc()/document() resolution: {\"lookup.xml\": \"<lookup/>\"}. URIs are resolved relative to the stylesheet's base URI; pass absolute or bare names.")] string? documents = null,
        [Description(ExecutionTools.VersionParameter)] string? version = null,
        SpecIndex? index = null,
        RunAccess? access = null,
        CancellationToken cancellationToken = default)
    {
        if (!RunSupport.TryReadVersion(version, out var requested, out var versionError))
            return versionError!;
        if (ExecutionTools.ValidateJsonArguments(parameters, documents) is { } jsonError)
            return jsonError;

        if (!TryGet(handle, out var entry))
            throw new McpException(UnknownHandleMessage);

        access ??= RunAccess.Default;
        var warnings = ExecutionTools.Warnings(VersionLint.CheckStylesheet(entry.Stylesheet, requested, index ?? SpecIndex.Embedded));

        var sw = System.Diagnostics.Stopwatch.StartNew();
        InlineDocuments? inputs = null;
        try
        {
            var output = await RunSupport.WithTimeoutAsync(ct =>
            {
                var (preloaded, inline) = XsltErrorMapper.BuildInputs(documents);
                inputs = inline;
                var t = entry.Compiled.CreateTransformer();
                t.PreloadedResources = preloaded;
                t.ResourcePolicy = access.BuildPolicy(inline);
                t.MessageListener = inline.OnMessage;
                XsltErrorMapper.ApplyParameters(t, parameters);
                return t.TransformAsync(sourceXml, ct);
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
