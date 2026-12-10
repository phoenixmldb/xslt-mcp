using Microsoft.AspNetCore.Http;
using Xunit;

namespace XsltMcpServer.Tests.Http;

/// <summary>Host and Origin validation against DNS rebinding, including with a wildcard bind.</summary>
public class HttpRequestGuardTests
{
    private static async Task<int> StatusAsync(HttpRequestGuard guard, string host, string? origin, int localPort = 3002, string scheme = "http")
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = scheme;
        context.Request.Host = HostString.FromUriComponent(host);
        context.Connection.LocalPort = localPort;
        if (origin is not null)
            context.Request.Headers.Origin = origin;
        context.Response.Body = new MemoryStream();
        return await guard.CheckAsync(context) ? StatusCodes.Status200OK : context.Response.StatusCode;
    }

    [Fact]
    public async Task WildcardBind_RefusesARebindingHostAndOrigin()
    {
        var guard = new HttpRequestGuard(["http://0.0.0.0:3002"]);
        Assert.Equal(403, await StatusAsync(guard, "rebind.attacker.example:3002", "http://rebind.attacker.example:3002"));
        Assert.Equal(403, await StatusAsync(guard, "evil.com", origin: null));
    }

    [Fact]
    public async Task WildcardBind_AcceptsLoopbackAndAllowedHosts()
    {
        var guard = new HttpRequestGuard(["http://0.0.0.0:3002"], ["mcp.internal.example"]);
        Assert.Equal(200, await StatusAsync(guard, "127.0.0.1:3002", origin: null));
        Assert.Equal(200, await StatusAsync(guard, "mcp.internal.example:3002", origin: null));
        Assert.Equal(200, await StatusAsync(guard, "mcp.internal.example:3002", "http://mcp.internal.example:3002"));
    }

    [Fact]
    public async Task ExplicitHostInUrls_IsAllowed()
    {
        var guard = new HttpRequestGuard(["http://myhost.example:3002"]);
        Assert.Equal(200, await StatusAsync(guard, "myhost.example:3002", "http://myhost.example:3002"));
    }

    [Fact]
    public async Task Origin_MustMatchSchemeHostAndThisPort()
    {
        var guard = new HttpRequestGuard(["http://127.0.0.1:3002"]);
        Assert.Equal(200, await StatusAsync(guard, "localhost:3002", "http://localhost:3002"));
        Assert.Equal(200, await StatusAsync(guard, "127.0.0.1:3002", "http://127.0.0.1:3002"));
        // A page served by another local port.
        Assert.Equal(403, await StatusAsync(guard, "localhost:3002", "http://localhost:3000"));
        // Another scheme.
        Assert.Equal(403, await StatusAsync(guard, "localhost:3002", "https://localhost:3002"));
        Assert.Equal(403, await StatusAsync(guard, "localhost:3002", "null"));
    }

    [Fact]
    public void AllowedHostOption_IsRepeatable()
    {
        var o = ServerOptions.Parse(["--http", "--allowed-host", "a.example", "--allowed-host", "b.example"]);
        Assert.Equal(["a.example", "b.example"], o.AllowedHosts);
    }
}
