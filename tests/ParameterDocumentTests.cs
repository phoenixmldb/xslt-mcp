using System.Text.Json;
using XsltMcpServer.Tools;
using Xunit;

namespace XsltMcpServer.Tests;

/// <summary>
/// Serialization parameter documents are reads like any other: under the default policy no
/// route loads one from a file, by absolute or by relative URI.
/// </summary>
public sealed class ParameterDocumentTests : IDisposable
{
    private const string OutputNs = "http://www.w3.org/2010/xslt-xquery-serialization";

    // If this document is read, the output method becomes text and the marker appears.
    private static readonly string Params = $"""
        <output:serialization-parameters xmlns:output="{OutputNs}">
          <output:method value="text"/>
          <output:item-separator value="PARAMDOC-WAS-READ"/>
        </output:serialization-parameters>
        """;

    private readonly string _absolutePath;
    private readonly string _relativeName = $"xslt-mcp-params-{Guid.NewGuid():N}.xml";
    private readonly string _relativePath;

    public ParameterDocumentTests()
    {
        _absolutePath = Path.Combine(Path.GetTempPath(), $"xslt-mcp-params-{Guid.NewGuid():N}.xml");
        File.WriteAllText(_absolutePath, Params);
        // A relative name resolves against the process directory when there is no base URI.
        _relativePath = Path.Combine(Environment.CurrentDirectory, _relativeName);
        File.WriteAllText(_relativePath, Params);
    }

    public void Dispose()
    {
        File.Delete(_absolutePath);
        File.Delete(_relativePath);
    }

    private string Absolute => new Uri(_absolutePath).AbsoluteUri;

    private static void AssertNotRead(string json)
    {
        Assert.DoesNotContain("PARAMDOC-WAS-READ", json, StringComparison.Ordinal);
        var r = JsonDocument.Parse(json).RootElement;
        if (r.GetProperty("ok").GetBoolean())
        {
            // Ran without it: the xml method is still in force.
            Assert.Contains("<out", r.GetProperty("value").GetString(), StringComparison.Ordinal);
        }
    }

    private static string OutputWithParameterDocument(string href) => $"""
        <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:output parameter-document="{href}"/>
          <xsl:template match="/"><out>a</out><out>b</out></xsl:template>
        </xsl:stylesheet>
        """;

    [Fact]
    public async Task XslOutput_Absolute_IsRefused()
    {
        var json = await ExecutionTools.Transform(OutputWithParameterDocument(Absolute), "<r/>");
        AssertNotRead(json);
        Assert.False(JsonDocument.Parse(json).RootElement.GetProperty("ok").GetBoolean(), json);
        Assert.Contains("--allow-root", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task XslOutput_Relative_IsRefused()
    {
        AssertNotRead(await ExecutionTools.Transform(OutputWithParameterDocument(_relativeName), "<r/>"));
        AssertNotRead(await ExecutionTools.Validate(OutputWithParameterDocument(_relativeName)));
        // With inline documents the stylesheet has the synthetic base; the name is still not read.
        AssertNotRead(await ExecutionTools.Transform(OutputWithParameterDocument(_relativeName), "<r/>",
            documents: """{"other.xml": "<x/>"}"""));
    }

    [Fact]
    public async Task XslOutput_InCompile_IsRefused()
    {
        var json = await CompileTools.Compile(OutputWithParameterDocument(Absolute));
        Assert.False(JsonDocument.Parse(json).RootElement.GetProperty("ok").GetBoolean(), json);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResultDocument_ParameterDocument_IsRefused(bool absolute)
    {
        var href = absolute ? Absolute : _relativeName;
        var stylesheet = $"""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/">
                <xsl:result-document parameter-document="{href}"><out>a</out><out>b</out></xsl:result-document>
              </xsl:template>
            </xsl:stylesheet>
            """;
        AssertNotRead(await ExecutionTools.Transform(stylesheet, "<r/>"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FnSerialize_ParameterDocumentOption_IsNotRead(bool absolute)
    {
        var href = absolute ? Absolute : _relativeName;
        var stylesheet = $$"""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/">
                <out><xsl:value-of select="serialize((1, 2), map{'parameter-document': '{{href}}'})"/></out>
              </xsl:template>
            </xsl:stylesheet>
            """;
        AssertNotRead(await ExecutionTools.Transform(stylesheet, "<r/>"));
    }

    [Fact]
    public async Task FnSerialize_ParametersElement_WithParameterDocument_IsNotRead()
    {
        var stylesheet = $"""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"
                            xmlns:output="{OutputNs}">
              <xsl:template match="/">
                <xsl:variable name="p">
                  <output:serialization-parameters>
                    <output:parameter-document value="{Absolute}"/>
                  </output:serialization-parameters>
                </xsl:variable>
                <out><xsl:value-of select="serialize((1, 2), $p/*)"/></out>
              </xsl:template>
            </xsl:stylesheet>
            """;
        AssertNotRead(await ExecutionTools.Transform(stylesheet, "<r/>"));
    }

    [Fact]
    public async Task XslOutput_Absolute_IsReadUnderAllowRoot()
    {
        // The positive control: the route exists and the policy is what stops it.
        var access = new RunAccess([Path.GetTempPath()], allowNetwork: false, RunAccess.DefaultTimeout);
        var json = await ExecutionTools.Transform(OutputWithParameterDocument(Absolute), "<r/>", access: access);
        var r = JsonDocument.Parse(json).RootElement;
        Assert.True(r.GetProperty("ok").GetBoolean(), json);
        Assert.DoesNotContain("<out", r.GetProperty("value").GetString(), StringComparison.Ordinal);
    }
}
