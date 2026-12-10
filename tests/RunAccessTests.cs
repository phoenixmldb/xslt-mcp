using System.Text.Json;
using XsltMcpServer.Tools;
using Xunit;

namespace XsltMcpServer.Tests;

/// <summary>Run tools read no files unless allowed, and stop at the timeout.</summary>
public sealed class RunAccessTests : IDisposable
{
    private readonly DirectoryInfo _allowed = Directory.CreateTempSubdirectory("xslt-mcp-allowed-");
    private readonly DirectoryInfo _other = Directory.CreateTempSubdirectory("xslt-mcp-other-");

    public void Dispose()
    {
        _allowed.Delete(recursive: true);
        _other.Delete(recursive: true);
    }

    private static string ReadDocument(string uri) => $"""
        <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:template match="/"><out><xsl:value-of select="document('{uri}')/secret"/></out></xsl:template>
        </xsl:stylesheet>
        """;

    private static string WriteSecret(DirectoryInfo dir)
    {
        var path = Path.Combine(dir.FullName, "secret.xml");
        File.WriteAllText(path, "<secret>s3cret</secret>");
        return new Uri(path).AbsoluteUri;
    }

    private static JsonElement Root(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public async Task FileRead_IsRefusedByDefault()
    {
        var uri = WriteSecret(_allowed);
        var r = Root(await ExecutionTools.Transform(ReadDocument(uri), "<r/>"));
        Assert.False(r.GetProperty("ok").GetBoolean(), r.ToString());
        Assert.DoesNotContain("s3cret", r.ToString(), StringComparison.Ordinal);
        Assert.Contains("--allow-root", r.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FileRead_IsAllowedUnderAllowRoot()
    {
        var uri = WriteSecret(_allowed);
        var access = new RunAccess([_allowed.FullName], allowNetwork: false, RunAccess.DefaultTimeout);
        var r = Root(await ExecutionTools.Transform(ReadDocument(uri), "<r/>", access: access));
        Assert.True(r.GetProperty("ok").GetBoolean(), r.ToString());
        Assert.Contains("s3cret", r.GetProperty("value").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FileRead_OutsideTheAllowedRoot_IsRefused()
    {
        var uri = WriteSecret(_other);
        var access = new RunAccess([_allowed.FullName], allowNetwork: false, RunAccess.DefaultTimeout);
        var r = Root(await ExecutionTools.Transform(ReadDocument(uri), "<r/>", access: access));
        Assert.False(r.GetProperty("ok").GetBoolean(), r.ToString());
        Assert.DoesNotContain("s3cret", r.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task XPathDoc_IsRefusedByDefault()
    {
        var uri = WriteSecret(_allowed);
        var r = Root(await ExecutionTools.EvaluateXPath($"doc('{uri}')/secret", "<r/>"));
        Assert.False(r.GetProperty("ok").GetBoolean(), r.ToString());
        Assert.DoesNotContain("s3cret", r.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Include_ByFileLocation_IsRefusedByDefault()
    {
        var path = Path.Combine(_allowed.FullName, "inc.xsl");
        File.WriteAllText(path, """<xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"/>""");
        var stylesheet = $"""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:include href="{new Uri(path).AbsoluteUri}"/>
              <xsl:template match="/"><out/></xsl:template>
            </xsl:stylesheet>
            """;
        var r = Root(await ExecutionTools.Validate(stylesheet));
        Assert.False(r.GetProperty("ok").GetBoolean(), r.ToString());
    }

    [Fact]
    public async Task InlineDocuments_StillResolve_UnderTheDefaultPolicy()
    {
        var stylesheet = """
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:include href="inc.xsl"/>
              <xsl:template match="/"><out><xsl:value-of select="doc('lookup.xml')/v"/><xsl:call-template name="t"/></out></xsl:template>
            </xsl:stylesheet>
            """;
        var documents = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["lookup.xml"] = "<v>42</v>",
            ["inc.xsl"] = """<xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"><xsl:template name="t">!</xsl:template></xsl:stylesheet>""",
        });
        var r = Root(await ExecutionTools.Transform(stylesheet, "<r/>", documents: documents));
        Assert.True(r.GetProperty("ok").GetBoolean(), r.ToString());
        Assert.Contains("<out>42!</out>", r.GetProperty("value").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ResultDocument_NeverWritesAFile()
    {
        var target = Path.Combine(_allowed.FullName, "written.xml");
        var stylesheet = $"""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/"><xsl:result-document href="{new Uri(target).AbsoluteUri}"><w/></xsl:result-document><out/></xsl:template>
            </xsl:stylesheet>
            """;
        var access = new RunAccess([_allowed.FullName], allowNetwork: true, RunAccess.DefaultTimeout);
        var json = await ExecutionTools.Transform(stylesheet, "<r/>", access: access);
        Assert.False(File.Exists(target), json);
    }

    [Fact]
    public async Task LongRun_StopsAtTheTimeout()
    {
        var stylesheet = """
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/"><out><xsl:value-of select="count((1 to 2000000000)[. mod 7 = 3])"/></out></xsl:template>
            </xsl:stylesheet>
            """;
        var access = new RunAccess([], allowNetwork: false, TimeSpan.FromMilliseconds(500));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = Root(await ExecutionTools.Transform(stylesheet, "<r/>", access: access));
        sw.Stop();
        Assert.False(r.GetProperty("ok").GetBoolean(), r.ToString());
        Assert.Equal("XMCP0004", r.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task RequestCancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ExecutionTools.Transform("<xsl:stylesheet version='3.0' xmlns:xsl='http://www.w3.org/1999/XSL/Transform'/>", "<r/>",
                cancellationToken: cts.Token));
    }
}
