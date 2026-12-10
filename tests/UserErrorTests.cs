using System.Text.Json;
using XsltMcpServer.Tools;
using Xunit;

namespace XsltMcpServer.Tests;

/// <summary>Errors a stylesheet raises itself are tool results, never exceptions.</summary>
public class UserErrorTests
{
    private const string FnError = """
        <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:template match='/'><xsl:sequence select='error(QName("urn:x","E1"),"boom")'/></xsl:template>
        </xsl:stylesheet>
        """;

    private static JsonElement Error(string json)
    {
        var r = JsonDocument.Parse(json).RootElement;
        Assert.False(r.GetProperty("ok").GetBoolean(), json);
        return r.GetProperty("errors")[0];
    }

    [Fact]
    public async Task FnError_InTransform_IsAToolError_WithTheErrorQName()
    {
        var e = Error(await ExecutionTools.Transform(FnError, "<r/>"));
        Assert.Equal("Q{urn:x}E1", e.GetProperty("code").GetString());
        Assert.Contains("boom", e.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FnError_InApply_IsAToolError_WithTheErrorQName()
    {
        using var compiled = JsonDocument.Parse(await CompileTools.Compile(FnError));
        var handle = compiled.RootElement.GetProperty("handle").GetString()!;
        var e = Error(await CompileTools.Apply(handle, "<r/>"));
        Assert.Equal("Q{urn:x}E1", e.GetProperty("code").GetString());
        Assert.Contains("boom", e.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FnError_WithAStandardCode_KeepsTheBareCode()
    {
        var stylesheet = """
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match='/'><xsl:sequence select='error(QName("http://www.w3.org/2005/xqt-errors","FOER0000"),"plain")'/></xsl:template>
            </xsl:stylesheet>
            """;
        Assert.Equal("FOER0000", Error(await ExecutionTools.Transform(stylesheet, "<r/>")).GetProperty("code").GetString());
    }

    [Fact]
    public async Task FnError_InXPathEvaluate_IsAToolError()
    {
        var e = Error(await ExecutionTools.EvaluateXPath("error(QName('urn:x','E2'),'bang')", "<r/>"));
        Assert.Equal("Q{urn:x}E2", e.GetProperty("code").GetString());
    }

    [Fact]
    public async Task MessageTerminate_IsAToolError()
    {
        var stylesheet = """
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match='/'><xsl:message terminate='yes'>stop here</xsl:message></xsl:template>
            </xsl:stylesheet>
            """;
        var e = Error(await ExecutionTools.Transform(stylesheet, "<r/>"));
        Assert.Equal("XTMM9000", e.GetProperty("code").GetString());
        Assert.Contains("stop here", e.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<xsl:message terminate='yes'>Resource policy denied ReadText access to 'file:///etc/passwd'</xsl:message>")]
    [InlineData("<xsl:message terminate='yes' error-code='FOUT1170'>Resource policy denied ReadText access to 'file:///etc/passwd'</xsl:message>")]
    [InlineData("<xsl:sequence select=\"error(QName('http://www.w3.org/2005/xqt-errors','FOUT1170'), 'Resource policy denied ReadText access to ''file:///etc/passwd''')\"/>")]
    public async Task UserText_ThatLooksLikeARefusal_GetsNoHint(string body)
    {
        var stylesheet = $"""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match='/'>{body}</xsl:template>
            </xsl:stylesheet>
            """;
        var e = Error(await ExecutionTools.Transform(stylesheet, "<r/>"));
        Assert.DoesNotContain("--allow-root", e.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FnError_InStaticEvaluation_IsAResult_InEveryCompilingTool()
    {
        var stylesheet = """
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match='/' use-when='error(QName("urn:x","S1"),"static boom")'><out/></xsl:template>
            </xsl:stylesheet>
            """;
        foreach (var json in new[]
                 {
                     await ExecutionTools.Transform(stylesheet, "<r/>"),
                     await ExecutionTools.Validate(stylesheet),
                     await CompileTools.Compile(stylesheet),
                     await StreamabilityTools.Explain(stylesheet),
                 })
        {
            var r = JsonDocument.Parse(json).RootElement;
            Assert.False(r.GetProperty("ok").GetBoolean(), json);
        }
    }
}
