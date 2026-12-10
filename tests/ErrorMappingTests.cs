using System.Text.Json;
using XsltMcpServer.Tools;
using Xunit;

namespace XsltMcpServer.Tests;

/// <summary>Engine codes survive, and the access hint follows a policy refusal only.</summary>
public sealed class ErrorMappingTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("xslt-mcp-map-");

    public void Dispose() => _dir.Delete(recursive: true);

    [Theory]
    [InlineData("FOUT1170: Resource policy denied ReadText access", "FOUT1170")]
    [InlineData("FODC0002: cannot retrieve", "FODC0002")]
    [InlineData("FOXT0001: no", "FOXT0001")]
    [InlineData("XTDE0640: circular", "XTDE0640")]
    [InlineData("XTSE0165: Resource policy denied import access to 'a.xsl'", "XTSE0165")]
    [InlineData("err:XPTY0004: wrong type", "XPTY0004")]
    [InlineData("Something went wrong", "FALLBACK")]
    public void ExtractErrorCode_ReadsAnyCode(string message, string expected) =>
        Assert.Equal(expected, XsltErrorMapper.ExtractErrorCode(message, "FALLBACK"));

    private string IncludeOutsideInputs()
    {
        var path = Path.Combine(_dir.FullName, "inc.xsl");
        File.WriteAllText(path, """<xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"/>""");
        return $"""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:include href="{new Uri(path).AbsoluteUri}"/>
              <xsl:template match="/"><out/></xsl:template>
            </xsl:stylesheet>
            """;
    }

    [Fact]
    public async Task RefusedInclude_InTransform_HasTheHint()
    {
        var r = JsonDocument.Parse(await ExecutionTools.Transform(IncludeOutsideInputs(), "<r/>")).RootElement;
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.Contains("--allow-root", r.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusedInclude_InValidate_HasTheHint()
    {
        var r = JsonDocument.Parse(await ExecutionTools.Validate(IncludeOutsideInputs())).RootElement;
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.Contains("--allow-root", r.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusedUnparsedText_KeepsTheEngineCode()
    {
        var path = Path.Combine(_dir.FullName, "t.txt");
        File.WriteAllText(path, "x");
        var stylesheet = $"""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/"><out><xsl:value-of select="unparsed-text('{new Uri(path).AbsoluteUri}')"/></out></xsl:template>
            </xsl:stylesheet>
            """;
        var r = JsonDocument.Parse(await ExecutionTools.Transform(stylesheet, "<r/>")).RootElement;
        var error = r.GetProperty("errors")[0];
        Assert.Equal("FOUT1170", error.GetProperty("code").GetString());
        Assert.Contains("--allow-root", error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnrelatedStaticError_HasNoHint()
    {
        // XTSE0090-style "not allowed" wording must not look like a policy refusal.
        var stylesheet = """
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/" bogus="1"><out/></xsl:template>
            </xsl:stylesheet>
            """;
        var r = JsonDocument.Parse(await ExecutionTools.Validate(stylesheet)).RootElement;
        Assert.False(r.GetProperty("ok").GetBoolean());
        var message = r.GetProperty("errors")[0].GetProperty("message").GetString()!;
        Assert.DoesNotContain("--allow-root", message, StringComparison.Ordinal);
    }
}
