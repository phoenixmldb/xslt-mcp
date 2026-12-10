using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace XsltMcpServer.Tests.Protocol;

/// <summary>
/// The Streamable HTTP transport: one endpoint, sessions for initialize clients, stateless for
/// 2026-07-28 clients, and Host/Origin validation.
/// </summary>
public sealed class HttpProtocolTests : IAsyncLifetime
{
    private WebApplication? _app;
    private Uri _endpoint = null!;
    private readonly HttpClient _http = new();

    public async Task InitializeAsync()
    {
        var options = ServerOptions.Parse(["--http", "--urls", "http://127.0.0.1:0"]);
        _app = McpServerSetup.BuildHttpApp(options, SpecIndex.Embedded, logging => logging.SetMinimumLevel(LogLevel.Warning));
        await _app.StartAsync();
        _endpoint = new Uri(_app.Urls.First());
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private Task<McpClient> ConnectAsync(string? protocolVersion) =>
        McpClient.CreateAsync(
            new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = _endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
            }),
            new McpClientOptions { ProtocolVersion = protocolVersion, DiscoverProbeTimeout = TimeSpan.FromSeconds(30) });

    [Fact]
    public async Task LegacyAndModernClients_ShareTheEndpoint()
    {
        await using var legacy = await ConnectAsync("2025-11-25");
        await using var modern = await ConnectAsync(null);

        Assert.Equal("2025-11-25", legacy.NegotiatedProtocolVersion);
        Assert.False(string.IsNullOrEmpty(legacy.SessionId));

        Assert.Equal("2026-07-28", modern.NegotiatedProtocolVersion);
        Assert.Null(modern.SessionId);

        var modernTools = await modern.ListToolsAsync(new ListToolsRequestParams());
        Assert.Equal(McpServerSetup.ListTimeToLive, modernTools.TimeToLive);
        Assert.Equal(CacheScope.Public, modernTools.CacheScope);

        var legacyTools = await legacy.ListToolsAsync(new ListToolsRequestParams());
        Assert.Null(legacyTools.TimeToLive);
        Assert.Equal(modernTools.Tools.Select(t => t.Name), legacyTools.Tools.Select(t => t.Name));

        foreach (var client in new[] { legacy, modern })
        {
            var result = await client.CallToolAsync("xpath_evaluate",
                new Dictionary<string, object?> { ["xpath"] = "count(//a)", ["xml"] = "<r><a/><a/></r>" });
            using var json = JsonDocument.Parse(((TextContentBlock)result.Content[0]).Text);
            Assert.Equal("2", json.RootElement.GetProperty("value").GetString());
        }
    }

    private const string DiscoverRequest = """
        {"jsonrpc":"2.0","id":1,"method":"server/discover","params":{"_meta":{"io.modelcontextprotocol/protocolVersion":"2026-07-28","io.modelcontextprotocol/clientInfo":{"name":"test","version":"1.0"},"io.modelcontextprotocol/clientCapabilities":{}}}}
        """;

    private const string InitializeRequest = """
        {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}
        """;

    private async Task<HttpResponseMessage> PostAsync(string body, string? protocolVersion, string? mcpMethod,
        string? origin = null, string? host = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (protocolVersion is not null) request.Headers.Add("MCP-Protocol-Version", protocolVersion);
        if (mcpMethod is not null) request.Headers.Add("Mcp-Method", mcpMethod);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (host is not null) request.Headers.Host = host;
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await _http.SendAsync(request);
    }

    private static async Task<JsonDocument> ReadJsonRpcAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            text = string.Join("\n", text.Split('\n')
                .Where(l => l.StartsWith("data:", StringComparison.Ordinal))
                .Select(l => l["data:".Length..].Trim()));
        }
        return JsonDocument.Parse(text);
    }

    [Fact]
    public async Task ServerDiscover_ListsSupportedVersions_WithoutSessionId()
    {
        using var response = await PostAsync(DiscoverRequest, "2026-07-28", "server/discover");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(response.Headers.Contains("Mcp-Session-Id"), "a 2026-07-28 response must not carry Mcp-Session-Id");

        using var json = await ReadJsonRpcAsync(response);
        var versions = json.RootElement.GetProperty("result").GetProperty("supportedVersions")
            .EnumerateArray().Select(v => v.GetString()).ToList();
        // server/discover names the handshake-free revisions; initialize clients negotiate separately.
        Assert.Contains("2026-07-28", versions);
    }

    [Fact]
    public async Task LegacyInitialize_GetsASessionId()
    {
        using var response = await PostAsync(InitializeRequest, protocolVersion: null, mcpMethod: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(string.IsNullOrEmpty(Assert.Single(response.Headers.GetValues("Mcp-Session-Id"))));
    }

    [Fact]
    public async Task ForeignOrigin_IsRefused()
    {
        using var response = await PostAsync(DiscoverRequest, "2026-07-28", "server/discover", origin: "http://attacker.example");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task LoopbackOrigin_IsAccepted()
    {
        using var response = await PostAsync(DiscoverRequest, "2026-07-28", "server/discover", origin: $"http://localhost:{_endpoint.Port}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task ForeignHost_IsRefused()
    {
        // DNS rebinding: a name that resolves to 127.0.0.1 but is not one the server answers to.
        using var response = await PostAsync(DiscoverRequest, "2026-07-28", "server/discover", host: "rebound.example:80");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
