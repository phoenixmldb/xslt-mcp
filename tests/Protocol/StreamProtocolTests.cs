using System.Text.Json;
using ModelContextProtocol.Protocol;
using XsltMcpServer.Tools;
using Xunit;

namespace XsltMcpServer.Tests.Protocol;

/// <summary>Protocol behaviour over stdio-like streams, with a legacy and a 2026-07-28 client.</summary>
public class StreamProtocolTests
{
    private const string Legacy = "2025-11-25";
    private const string Modern = "2026-07-28";

    private const string Identity = """
        <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:template match="/"><xsl:copy-of select="."/></xsl:template>
        </xsl:stylesheet>
        """;

    [Fact]
    public async Task LegacyInitializeClient_Works_AndGetsNoCachingHints()
    {
        await using var server = new StreamServerHarness();
        await using var client = await server.ConnectAsync(Legacy);

        Assert.Equal(Legacy, client.NegotiatedProtocolVersion);
        var tools = await client.ListToolsAsync(new ListToolsRequestParams());
        Assert.Contains(tools.Tools, t => t.Name == "xslt_transform");
        // ttlMs/cacheScope are 2026-07-28 fields; an older client must not receive them.
        Assert.Null(tools.TimeToLive);
        Assert.Null(tools.CacheScope);

        var result = await client.CallToolAsync("xslt_transform",
            new Dictionary<string, object?> { ["stylesheet"] = Identity, ["sourceXml"] = "<r/>" });
        Assert.True(result.IsError is not true);
        using var json = JsonDocument.Parse(((TextContentBlock)result.Content[0]).Text);
        Assert.True(json.RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task ModernClient_NegotiatesJuly2026_WithoutSession()
    {
        await using var server = new StreamServerHarness();
        await using var client = await server.ConnectAsync();

        Assert.Equal(Modern, client.NegotiatedProtocolVersion);
        Assert.Null(client.SessionId);
    }

    [Fact]
    public async Task ModernClient_ListAndReadResults_CarryPublicCachingHints()
    {
        await using var server = new StreamServerHarness();
        await using var client = await server.ConnectAsync();

        var tools = await client.ListToolsAsync(new ListToolsRequestParams());
        Assert.Equal(McpServerSetup.ListTimeToLive, tools.TimeToLive);
        Assert.Equal(CacheScope.Public, tools.CacheScope);

        var prompts = await client.ListPromptsAsync(new ListPromptsRequestParams());
        Assert.Equal(McpServerSetup.ListTimeToLive, prompts.TimeToLive);
        Assert.Equal(CacheScope.Public, prompts.CacheScope);

        var resources = await client.ListResourcesAsync(new ListResourcesRequestParams());
        Assert.Equal(McpServerSetup.ListTimeToLive, resources.TimeToLive);
        Assert.Equal(CacheScope.Public, resources.CacheScope);

        var templates = await client.ListResourceTemplatesAsync(new ListResourceTemplatesRequestParams());
        Assert.Equal(McpServerSetup.ListTimeToLive, templates.TimeToLive);
        Assert.Equal(CacheScope.Public, templates.CacheScope);

        var read = await client.ReadResourceAsync("xslt://index");
        Assert.Equal(McpServerSetup.ListTimeToLive, read.TimeToLive);
        Assert.Equal(CacheScope.Public, read.CacheScope);
    }

    [Fact]
    public async Task ToolsList_IsSortedByName_AndTheSameOnEveryCall()
    {
        await using var server = new StreamServerHarness();
        await using var client = await server.ConnectAsync();

        var first = (await client.ListToolsAsync(new ListToolsRequestParams())).Tools.Select(t => t.Name).ToList();
        var second = (await client.ListToolsAsync(new ListToolsRequestParams())).Tools.Select(t => t.Name).ToList();

        Assert.Equal(first.OrderBy(n => n, StringComparer.Ordinal), first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task EveryTool_HasFullAnnotations_ClosedWorldByDefault()
    {
        await using var server = new StreamServerHarness();
        await using var client = await server.ConnectAsync();

        var tools = (await client.ListToolsAsync(new ListToolsRequestParams())).Tools;
        Assert.Equal(21, tools.Count);
        foreach (var tool in tools)
        {
            var a = tool.Annotations;
            Assert.True(a is not null, $"{tool.Name} has no annotations");
            Assert.False(string.IsNullOrWhiteSpace(a!.Title), $"{tool.Name} has no title");
            Assert.NotNull(a.ReadOnlyHint);
            Assert.False(a.DestructiveHint ?? true, $"{tool.Name} must not be destructive");
            Assert.NotNull(a.IdempotentHint);
            Assert.False(a.OpenWorldHint ?? true, $"{tool.Name} must be closed-world under the default policy");
        }

        var byName = tools.ToDictionary(t => t.Name);
        foreach (var lookup in new[] { "xslt_lookup_instruction", "xslt_lookup_function", "xslt_search", "xslt_list_functions",
                                       "xslt_list_instructions", "xml_format", "xslt_explain_streamability" })
        {
            Assert.True(byName[lookup].Annotations!.ReadOnlyHint);
            Assert.True(byName[lookup].Annotations!.IdempotentHint);
        }
        Assert.True(byName["xslt_compile"].Annotations!.IdempotentHint);
        Assert.False(byName["xslt_compile"].Annotations!.ReadOnlyHint);
    }

    [Fact]
    public async Task AllowOptions_MakePolicyToolsOpenWorld()
    {
        var dir = Directory.CreateTempSubdirectory("xslt-mcp-ow-");
        try
        {
            await using var server = new StreamServerHarness(new RunAccess([dir.FullName], allowNetwork: false, RunAccess.DefaultTimeout));
            await using var client = await server.ConnectAsync();

            var tools = (await client.ListToolsAsync(new ListToolsRequestParams())).Tools.ToDictionary(t => t.Name);
            foreach (var name in McpServerSetup.PolicyGovernedTools)
                Assert.True(tools[name].Annotations!.OpenWorldHint, name);
            Assert.False(tools["xslt_lookup_function"].Annotations!.OpenWorldHint);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InjectedParameters_AreNotPartOfTheInputSchema()
    {
        await using var server = new StreamServerHarness();
        await using var client = await server.ConnectAsync();

        var transform = (await client.ListToolsAsync(new ListToolsRequestParams())).Tools.Single(t => t.Name == "xslt_transform");
        var properties = transform.InputSchema.GetProperty("properties");
        Assert.True(properties.TryGetProperty("version", out _));
        Assert.False(properties.TryGetProperty("index", out _));
        Assert.False(properties.TryGetProperty("access", out _));
        Assert.False(properties.TryGetProperty("cancellationToken", out _));
    }

    [Fact]
    public async Task UnknownHandle_IsAToolError()
    {
        await using var server = new StreamServerHarness();
        await using var client = await server.ConnectAsync();

        var result = await client.CallToolAsync("xslt_apply",
            new Dictionary<string, object?> { ["handle"] = "0000000000000000", ["sourceXml"] = "<r/>" });
        Assert.True(result.IsError);
        Assert.Contains(CompileTools.UnknownHandleMessage, ((TextContentBlock)result.Content[0]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Handle_IsNotTiedToTheSessionThatCompiledIt()
    {
        var stylesheet = Identity + "<!-- handle-scope -->";
        string handle;
        await using (var first = new StreamServerHarness())
        await using (var a = await first.ConnectAsync(Legacy))
        {
            var compiled = await a.CallToolAsync("xslt_compile", new Dictionary<string, object?> { ["stylesheet"] = stylesheet });
            using var json = JsonDocument.Parse(((TextContentBlock)compiled.Content[0]).Text);
            handle = json.RootElement.GetProperty("handle").GetString()!;
        }

        await using var second = new StreamServerHarness();
        await using var b = await second.ConnectAsync();
        var applied = await b.CallToolAsync("xslt_apply",
            new Dictionary<string, object?> { ["handle"] = handle, ["sourceXml"] = "<r/>" });
        Assert.True(applied.IsError is not true);
        using var result = JsonDocument.Parse(((TextContentBlock)applied.Content[0]).Text);
        Assert.True(result.RootElement.GetProperty("ok").GetBoolean());
    }
}
