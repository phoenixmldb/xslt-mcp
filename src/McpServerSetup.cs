using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace XsltMcpServer;

/// <summary>The server's MCP configuration, shared by the stdio and the HTTP transport.</summary>
public static class McpServerSetup
{
    /// <summary>
    /// How long a client may cache tools/list, prompts/list, resources/list,
    /// resources/templates/list and resources/read results. The corpus and the tool set are
    /// fixed for the life of the process, and the same for every caller (cache scope Public).
    /// </summary>
    public static readonly TimeSpan ListTimeToLive = TimeSpan.FromHours(1);

    /// <summary>The 2026-07-28 revision, which added ttlMs and cacheScope to these results.</summary>
    private const string CachingHintsProtocolVersion = "2026-07-28";

    /// <summary>
    /// Tools that read stylesheets, imports or documents through the run policy. They are
    /// closed-world under the default policy and open-world when an --allow-* option is on.
    /// </summary>
    public static readonly IReadOnlySet<string> PolicyGovernedTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "xslt_transform", "xslt_apply", "xslt_test", "xpath_evaluate", "xslt_compile", "xslt_validate",
    };

    /// <summary>
    /// Adds the MCP server with this server's tools, prompts, resources and filters. The caller
    /// adds the transport.
    /// </summary>
    public static IMcpServerBuilder AddXsltMcpServer(this IServiceCollection services, SpecIndex index, RunAccess access)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(access);

        services.AddSingleton(index);
        services.AddSingleton(access);

        var assembly = typeof(McpServerSetup).Assembly;
        return services
            .AddMcpServer()
            .WithToolsFromAssembly(assembly)
            .WithPromptsFromAssembly(assembly)
            .WithResourcesFromAssembly(assembly)
            .WithRequestFilters(filters =>
            {
                filters.AddListToolsFilter(next => async (request, ct) =>
                {
                    var result = await next(request, ct).ConfigureAwait(false);
                    // Reflection order is not guaranteed; a cached list must compare equal.
                    result.Tools = result.Tools.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
                    // The annotations are static attributes; OpenWorld depends on the start options.
                    if (access.IsOpenWorld)
                    {
                        foreach (var tool in result.Tools.Where(t => PolicyGovernedTools.Contains(t.Name)))
                        {
                            tool.Annotations ??= new ToolAnnotations();
                            tool.Annotations.OpenWorldHint = true;
                        }
                    }
                    Stamp(result, request);
                    return result;
                });
                filters.AddListPromptsFilter(next => async (request, ct) =>
                {
                    var result = await next(request, ct).ConfigureAwait(false);
                    result.Prompts = result.Prompts.OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
                    Stamp(result, request);
                    return result;
                });
                filters.AddListResourcesFilter(next => async (request, ct) =>
                {
                    var result = await next(request, ct).ConfigureAwait(false);
                    result.Resources = result.Resources.OrderBy(r => r.Uri, StringComparer.Ordinal).ToList();
                    Stamp(result, request);
                    return result;
                });
                filters.AddListResourceTemplatesFilter(next => async (request, ct) =>
                {
                    var result = await next(request, ct).ConfigureAwait(false);
                    result.ResourceTemplates = result.ResourceTemplates.OrderBy(r => r.UriTemplate, StringComparer.Ordinal).ToList();
                    Stamp(result, request);
                    return result;
                });
                filters.AddReadResourceFilter(next => async (request, ct) =>
                {
                    var result = await next(request, ct).ConfigureAwait(false);
                    Stamp(result, request);
                    return result;
                });
            });
    }

    /// <summary>
    /// Sets the caching hints on a 2026-07-28 (or later) request. Earlier revisions do not know
    /// the fields and may reject them, so their results are left as they are.
    /// </summary>
    private static void Stamp<TParams>(ICacheableResult result, RequestContext<TParams> request)
    {
        var version = request.JsonRpcRequest.Context?.ProtocolVersion ?? request.Server.NegotiatedProtocolVersion;
        if (string.IsNullOrEmpty(version) || StringComparer.Ordinal.Compare(version, CachingHintsProtocolVersion) < 0)
            return;
        result.TimeToLive = ListTimeToLive;
        result.CacheScope = CacheScope.Public;
    }

    /// <summary>
    /// Builds the Streamable HTTP server: one endpoint that serves 2026-07-28 clients statelessly
    /// and keeps sessions for clients that start with <c>initialize</c>.
    /// </summary>
    public static WebApplication BuildHttpApp(ServerOptions options, SpecIndex index, Action<ILoggingBuilder>? configureLogging = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        configureLogging?.Invoke(builder.Logging);
        // Only the addresses on the command line: ASPNETCORE_URLS and appsettings cannot widen them.
        builder.WebHost.UseUrls([.. options.Urls]);

        builder.Services.AddXsltMcpServer(index, options.ToRunAccess())
            .WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.StatefulForInitializeClients);

        var app = builder.Build();
        var guard = new HttpRequestGuard(options.Urls, options.AllowedHosts);
        app.Use(async (context, next) =>
        {
            if (await guard.CheckAsync(context).ConfigureAwait(false))
                await next(context).ConfigureAwait(false);
        });
        app.MapMcp();
        return app;
    }
}

/// <summary>
/// Host and Origin validation for the HTTP transport, against DNS rebinding (MCP Streamable HTTP:
/// "Servers MUST validate the Origin header on all incoming connections"). The SDK does not do
/// it, so it is done here.
/// </summary>
/// <remarks>
/// <para>Allowed hosts: the loopback names (localhost, 127.0.0.1, [::1]), the host names given
/// explicitly in <c>--urls</c>, and each <c>--allowed-host</c>. A wildcard bind (*, +, 0.0.0.0,
/// [::]) adds no name: a server on all interfaces answers only to the names it was given.</para>
/// <para>Host: the request's Host name must be an allowed host.</para>
/// <para>Origin: a request without Origin (a non-browser client) is accepted. With one, the
/// Origin must be exactly the request's scheme, an allowed host, and this server's own port. A
/// page served from another port of the same machine is refused, and so is "null".</para>
/// </remarks>
public sealed class HttpRequestGuard
{
    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]"];
    private static readonly string[] WildcardHosts = ["*", "+", "0.0.0.0", "[::]"];
    private readonly HashSet<string> _hosts = new(LoopbackHosts, StringComparer.OrdinalIgnoreCase);

    public HttpRequestGuard(IEnumerable<string> urls, IEnumerable<string>? allowedHosts = null)
    {
        ArgumentNullException.ThrowIfNull(urls);
        foreach (var url in urls)
        {
            var host = HostOf(url);
            if (host.Length > 0 && !WildcardHosts.Contains(host, StringComparer.Ordinal))
                _hosts.Add(Normalize(host));
        }
        foreach (var host in allowedHosts ?? [])
        {
            if (!string.IsNullOrWhiteSpace(host))
                _hosts.Add(Normalize(host.Trim()));
        }
    }

    /// <summary>The host part of a listen address (brackets kept for IPv6).</summary>
    internal static string HostOf(string url)
    {
        var hostPart = url;
        var schemeEnd = hostPart.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd >= 0) hostPart = hostPart[(schemeEnd + 3)..];
        var slash = hostPart.IndexOf('/', StringComparison.Ordinal);
        if (slash >= 0) hostPart = hostPart[..slash];
        return hostPart.StartsWith('[') ? hostPart[..(hostPart.IndexOf(']', StringComparison.Ordinal) + 1)]
            : hostPart.Contains(':', StringComparison.Ordinal) ? hostPart[..hostPart.LastIndexOf(':')] : hostPart;
    }

    /// <summary>True when a listen address is not a loopback address.</summary>
    public static bool IsNonLoopback(string url) =>
        !LoopbackHosts.Contains(Normalize(HostOf(url)), StringComparer.OrdinalIgnoreCase);

    // An IPv6 literal compares in brackets: Kestrel's Host and Uri.Host differ on them.
    private static string Normalize(string host) =>
        host.Contains(':', StringComparison.Ordinal) && !host.StartsWith('[') ? $"[{host}]" : host;

    /// <summary>True if the request may proceed; otherwise writes 403 and returns false.</summary>
    public async Task<bool> CheckAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!_hosts.Contains(Normalize(context.Request.Host.Host)))
            return await RefuseAsync(context, "Host not allowed").ConfigureAwait(false);

        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length == 0)
            return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var o)
            || !string.Equals(o.Scheme, context.Request.Scheme, StringComparison.OrdinalIgnoreCase)
            || o.Port != context.Connection.LocalPort
            || !_hosts.Contains(Normalize(o.Host)))
            return await RefuseAsync(context, "Origin not allowed").ConfigureAwait(false);
        return true;
    }

    private static async Task<bool> RefuseAsync(HttpContext context, string reason)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync(reason).ConfigureAwait(false);
        return false;
    }
}
