using System.Text.Json;
using XsltMcpServer.Tools;
using Xunit;

namespace XsltMcpServer.Tests;

/// <summary>Forwards-compatible mode, xsl:fallback and availability guards are not version errors.</summary>
public class ForwardsCompatibleLintTests
{
    private static readonly SpecIndex Index = SpecIndex.Embedded;

    // The shape of DocBook XSL's oldchunker.xsl: version="1.1" and xsl:document.
    private const string OldChunker = """
        <xsl:stylesheet version="1.1" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:template match="/">
            <xsl:document href="chunk.html" method="html"><html/></xsl:document>
            <out/>
          </xsl:template>
        </xsl:stylesheet>
        """;

    [Fact]
    public void Version11_IsForwardsCompatible_ElementsAreNotRejected()
    {
        var lint = VersionLint.CheckStylesheet(OldChunker, null, Index);
        Assert.DoesNotContain(lint.Findings, f => f.Feature == "xsl:document");
    }

    [Fact]
    public async Task Validate_AcceptsTheOldChunkerShape()
    {
        var r = JsonDocument.Parse(await ExecutionTools.Validate(OldChunker)).RootElement;
        Assert.DoesNotContain(r.TryGetProperty("errors", out var e) ? e.EnumerateArray().ToList() : [],
            x => x.GetProperty("code").GetString() == RunSupport.VersionFindingCode);
    }

    [Fact]
    public void ElementWithFallback_IsNotRejected()
    {
        var lint = VersionLint.CheckStylesheet("""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/">
                <xsl:iterate select="*">
                  <xsl:next-iteration/>
                  <xsl:fallback><xsl:for-each select="*"/></xsl:fallback>
                </xsl:iterate>
              </xsl:template>
            </xsl:stylesheet>
            """, null, Index);
        Assert.Empty(lint.Findings);
    }

    [Fact]
    public void AvailabilityGuards_AreHonoured_OtherwiseIsNot()
    {
        var lint = VersionLint.CheckStylesheet("""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/">
                <xsl:if test="element-available('xsl:iterate')"><xsl:iterate select="*"/></xsl:if>
                <xsl:choose>
                  <xsl:when test="function-available('head')"><xsl:value-of select="head(*)"/></xsl:when>
                  <xsl:otherwise><xsl:for-each-group select="*" group-by="."/></xsl:otherwise>
                </xsl:choose>
                <xsl:sequence use-when="element-available('xsl:sequence')" select="1"/>
              </xsl:template>
            </xsl:stylesheet>
            """, null, Index);
        Assert.Equal(["xsl:for-each-group"], lint.Findings.Select(f => f.Feature));
    }
}
