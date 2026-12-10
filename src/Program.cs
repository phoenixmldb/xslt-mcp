using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using XsltMcpServer;

// Report the server version AND the engine it bundles. A version identifies the package, not
// what it carries: this server sat on PhoenixmlDb.Xslt 1.3.21 for three months while the engine
// shipped up to 1.6.12, and nothing anywhere said so. The same gap once had Martin Honnen
// inferring a stale engine from a repro that kept failing against a version that supposedly
// contained the fix. Printing both is what makes that visible without forcing the two packages
// into lockstep, which would mean releasing this server on every engine patch.
static string VersionOf(System.Reflection.Assembly asm)
{
    var v = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
               .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
               .FirstOrDefault()?.InformationalVersion
            ?? asm.GetName().Version?.ToString(3)
            ?? "unknown";
    var plus = v.IndexOf('+', StringComparison.Ordinal);
    return plus >= 0 ? v[..plus] : v;
}

var serverVersion = VersionOf(System.Reflection.Assembly.GetEntryAssembly()!);
var engineVersion = VersionOf(typeof(PhoenixmlDb.Xslt.XsltTransformer).Assembly);

ServerOptions options;
try
{
    options = ServerOptions.Parse(args, Environment.GetEnvironmentVariable("XSLT_SPEC_PATH"));
}
catch (ArgumentException ex)
{
    await Console.Error.WriteLineAsync($"xslt-mcp: {ex.Message}\n\n{ServerOptions.Usage}");
    return 2;
}

foreach (var ignored in options.IgnoredOptions)
    await Console.Error.WriteLineAsync($"xslt-mcp: unknown option {ignored} ignored");

if (options.ShowHelp)
{
    Console.WriteLine(ServerOptions.Usage);
    return 0;
}

if (options.ShowVersion)
{
    Console.WriteLine($"xslt-mcp {serverVersion}");
    Console.WriteLine($"  PhoenixmlDb.Xslt {engineVersion}");
    return 0;
}

// The embedded corpus, unless a corpus directory is named explicitly. The server used to look
// for *.md files two directories above its own binary first, which picked up whatever Markdown
// happened to sit there (a README, a checkout) before the corpus it ships with.
SpecIndex index;
if (options.CorpusPath != null)
{
    index = SpecIndex.Load(options.CorpusPath);
    await Console.Error.WriteLineAsync(
        $"[xslt-mcp] Loaded {index.GetAll().Count} spec entries from {options.CorpusPath}");
}
else
{
    index = SpecIndex.Embedded;
    await Console.Error.WriteLineAsync(
        $"[xslt-mcp] Loaded {index.GetAll().Count} spec entries from embedded resources");
}

var access = options.ToRunAccess();
await Console.Error.WriteLineAsync(
    $"[xslt-mcp] {serverVersion}, bundling PhoenixmlDb.Xslt {engineVersion}; run access: " +
    (access.IsOpenWorld
        ? string.Join(", ", access.AllowedRoots.Select(r => $"files under {r}").Concat(access.AllowNetwork ? ["network"] : []))
        : "inline inputs only") +
    $"; timeout {access.Timeout.TotalSeconds:0.###} s").ConfigureAwait(false);

if (options.Http)
{
    foreach (var url in options.Urls.Where(HttpRequestGuard.IsNonLoopback))
        await Console.Error.WriteLineAsync(
            $"xslt-mcp: warning: listening on non-loopback address {url}. Requests must name localhost, " +
            "a host from --urls or an --allowed-host; anyone who can reach this address can run stylesheets.");
    var app = McpServerSetup.BuildHttpApp(options, index);
    await Console.Error.WriteLineAsync(
        $"[xslt-mcp] Streamable HTTP on {string.Join(", ", options.Urls)}").ConfigureAwait(false);
    await app.RunAsync().ConfigureAwait(false);
    return 0;
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = [] });
builder.Logging.AddConsole(o =>
{
    // MCP uses stdio — log to stderr only
    o.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services.AddXsltMcpServer(index, access).WithStdioServerTransport();

var host = builder.Build();
await host.RunAsync().ConfigureAwait(false);
return 0;
