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
        var guard = new HttpRequestGuard(options.Urls);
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
/// <para>Host: a request must name a loopback host (localhost, 127.0.0.1, [::1]) or a host from
/// <c>--urls</c>. When <c>--urls</c> binds a wildcard (*, +, 0.0.0.0, [::]), any Host is accepted,
/// because the names the server is reached by are not known.</para>
/// <para>Origin: a request without Origin (a non-browser client) is accepted. With one, its host
/// must be a loopback host, a host from <c>--urls</c>, or the request's own Host; otherwise the
/// answer is 403. "null" is refused.</para>
/// </remarks>
public sealed class HttpRequestGuard
{
    private static readonly string[] LoopbackHosts = ["localhost", "127.0.0.1", "[::1]", "::1"];
    private readonly HashSet<string> _hosts = new(LoopbackHosts, StringComparer.OrdinalIgnoreCase);
    private readonly bool _anyHost;

    public HttpRequestGuard(IEnumerable<string> urls)
    {
        ArgumentNullException.ThrowIfNull(urls);
        foreach (var url in urls)
        {
            var hostPart = url;
            var schemeEnd = hostPart.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd >= 0) hostPart = hostPart[(schemeEnd + 3)..];
            var slash = hostPart.IndexOf('/', StringComparison.Ordinal);
            if (slash >= 0) hostPart = hostPart[..slash];
            var host = hostPart.StartsWith('[') ? hostPart[..(hostPart.IndexOf(']', StringComparison.Ordinal) + 1)]
                : hostPart.Contains(':', StringComparison.Ordinal) ? hostPart[..hostPart.LastIndexOf(':')] : hostPart;
            if (host is "*" or "+" or "0.0.0.0" or "[::]")
                _anyHost = true;
            else if (host.Length > 0)
                _hosts.Add(host);
        }
    }

    /// <summary>True if the request may proceed; otherwise writes 403 and returns false.</summary>
    public async Task<bool> CheckAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var requestHost = context.Request.Host.Host;
        if (!_anyHost && !IsAllowedHost(requestHost))
            return await RefuseAsync(context, "Host not allowed").ConfigureAwait(false);

        var origin = context.Request.Headers.Origin.ToString();
        if (origin.Length == 0)
            return true;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
            || (originUri.Scheme != Uri.UriSchemeHttp && originUri.Scheme != Uri.UriSchemeHttps))
            return await RefuseAsync(context, "Origin not allowed").ConfigureAwait(false);
        var originHost = originUri.HostNameType == UriHostNameType.IPv6 ? $"[{originUri.IdnHost.Trim('[', ']')}]" : originUri.IdnHost;
        if (IsAllowedHost(originHost) || string.Equals(originHost, requestHost, StringComparison.OrdinalIgnoreCase)
            || string.Equals(originHost.Trim('[', ']'), requestHost.Trim('[', ']'), StringComparison.OrdinalIgnoreCase))
            return true;
        return await RefuseAsync(context, "Origin not allowed").ConfigureAwait(false);
    }

    private bool IsAllowedHost(string host) =>
        _hosts.Contains(host) || _hosts.Contains(host.Trim('[', ']')) || _hosts.Contains($"[{host.Trim('[', ']')}]");

    private static async Task<bool> RefuseAsync(HttpContext context, string reason)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync(reason).ConfigureAwait(false);
        return false;
    }
}
