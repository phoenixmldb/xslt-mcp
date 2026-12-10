using System.Text.Json;
using XsltMcpServer.Tools;
using Xunit;

namespace XsltMcpServer.Tests;

public class VersionLintTests
{
    private static readonly SpecIndex Index = SpecIndex.Embedded;

    private const string Xslt10WithIterate = """
        <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:template match="/">
            <out>
              <xsl:iterate select="//item">
                <x><xsl:value-of select="."/></x>
              </xsl:iterate>
            </out>
          </xsl:template>
        </xsl:stylesheet>
        """;

    private const string Xslt20WithMap = """
        <xsl:stylesheet version="2.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:template match="/">
            <xsl:variable name="m" select="map{'a': 1}"/>
            <out><xsl:value-of select="$m('a')"/></out>
          </xsl:template>
        </xsl:stylesheet>
        """;

    private const string Xslt30WithIterateAndMap = """
        <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:template match="/">
            <xsl:variable name="m" select="map{'a': 1}"/>
            <out>
              <xsl:iterate select="//item"><x><xsl:value-of select=". || $m('a')"/></x></xsl:iterate>
            </out>
          </xsl:template>
        </xsl:stylesheet>
        """;

    private static JsonElement Root(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public async Task Validate_Rejects_Xslt10_UsingIterate_NamingFeatureAndVersion()
    {
        var r = Root(await ExecutionTools.Validate(Xslt10WithIterate));
        Assert.False(r.GetProperty("ok").GetBoolean());
        var error = r.GetProperty("errors").EnumerateArray()
            .Single(e => e.GetProperty("code").GetString() == RunSupport.VersionFindingCode);
        Assert.Equal("xsl:iterate is not in XSLT 1.0 (added in XSLT 3.0)", error.GetProperty("message").GetString());
        Assert.Equal(4, error.GetProperty("line").GetInt32());
    }

    [Fact]
    public async Task Transform_Runs_Xslt10_UsingIterate_WithAWarning()
    {
        var r = Root(await ExecutionTools.Transform(Xslt10WithIterate, "<r><item>1</item><item>2</item></r>"));
        Assert.True(r.GetProperty("ok").GetBoolean());
        Assert.Contains("<x>1</x>", r.GetProperty("value").GetString(), StringComparison.Ordinal);
        var warning = Assert.Single(r.GetProperty("warnings").EnumerateArray());
        Assert.Contains("xsl:iterate", warning.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_Rejects_Xslt20_UsingAMap()
    {
        var r = Root(await ExecutionTools.Validate(Xslt20WithMap));
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.Contains(r.GetProperty("errors").EnumerateArray(), e =>
            e.GetProperty("message").GetString() == "map constructor map{...} is not in XSLT 2.0 (added in XPath 3.1 / XSLT 3.0)");
    }

    [Fact]
    public async Task Validate_Accepts_Xslt30_UsingIterateAndMap()
    {
        var r = Root(await ExecutionTools.Validate(Xslt30WithIterateAndMap));
        Assert.True(r.GetProperty("ok").GetBoolean(), r.ToString());
    }

    [Fact]
    public async Task ExplicitVersion_OverridesTheStylesheetVersion()
    {
        var r = Root(await ExecutionTools.Validate(Xslt30WithIterateAndMap, version: "2.0"));
        Assert.False(r.GetProperty("ok").GetBoolean());
        var messages = r.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("message").GetString()).ToList();
        Assert.Contains("xsl:iterate is not in XSLT 2.0 (added in XSLT 3.0)", messages);
        Assert.Contains("string concatenation operator || is not in XSLT 2.0 (added in XPath 3.0 / XSLT 3.0)", messages);
    }

    [Fact]
    public async Task UnsupportedVersion_IsReported()
    {
        var r = Root(await ExecutionTools.Validate(Xslt30WithIterateAndMap, version: "3.1"));
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.Equal("XMCP0006", r.GetProperty("errors")[0].GetProperty("code").GetString());
    }

    [Fact]
    public void Functions_AreCheckedByExpandedName()
    {
        var lint = VersionLint.CheckStylesheet("""
            <xsl:stylesheet version="2.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"
                            xmlns:m="http://www.w3.org/2005/xpath-functions/math">
              <xsl:template match="/">
                <a href="{fn:apply(true#0, [])}"/>
                <xsl:value-of select="m:pi(), format-number(1, '0'), 'head(x)'"/>
              </xsl:template>
            </xsl:stylesheet>
            """, null, Index);
        var features = lint.Findings.Select(f => f.Feature).ToList();
        Assert.Contains("math:pi()", features);       // prefix bound to the math namespace
        Assert.DoesNotContain("fn:format-number()", features); // XSLT 1.0 function
        Assert.DoesNotContain("fn:head()", features); // inside a string literal
    }

    [Fact]
    public void Attributes_ShadowAttributes_AndTextValueTemplates_AreChecked()
    {
        var lint = VersionLint.CheckStylesheet("""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/" expand-text="yes">
                <xsl:variable name="v" as="xs:string" select="'x'" xmlns:xs="http://www.w3.org/2001/XMLSchema"/>
                <xsl:value-of _select="'a'"/>
                <out>{head((1, 2))}</out>
              </xsl:template>
            </xsl:stylesheet>
            """, null, Index);
        var features = lint.Findings.Select(f => f.Feature).ToList();
        Assert.Contains("@expand-text on xsl:template", features);
        Assert.Contains("@as on xsl:variable", features);
        Assert.Contains("shadow attribute _select on xsl:value-of", features);
        Assert.Contains("fn:head()", features);
    }

    [Fact]
    public void NestedVersionAttribute_ChangesTheVersionForItsSubtree()
    {
        var lint = VersionLint.CheckStylesheet("""
            <xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/" version="3.0">
                <xsl:iterate select="*"/>
              </xsl:template>
            </xsl:stylesheet>
            """, null, Index);
        Assert.Empty(lint.Findings);
    }

    [Fact]
    public void Xslt10_CorpusCorrections_AreHonoured()
    {
        // true(), false() and format-number() are XPath/XSLT 1.0; doc() is XPath 2.0.
        var lint = VersionLint.CheckXPath("true() and not(false()) and format-number(1,'0') and doc('a.xml')", "1.0", Index);
        Assert.Equal(["fn:doc()"], lint.Findings.Select(f => f.Feature));
    }

    [Fact]
    public async Task XPathEvaluate_ChecksTheRequestedVersion_AndWarnsAboutTheWrapper()
    {
        var r = Root(await ExecutionTools.EvaluateXPath("if (1) then 'a' else 'b'", "<r/>", version: "1.0"));
        Assert.True(r.GetProperty("ok").GetBoolean());
        Assert.Equal("a", r.GetProperty("value").GetString());
        var codes = r.GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString()).ToList();
        Assert.Contains(RunSupport.VersionFindingCode, codes);
        Assert.Contains("XMCP0012", codes);
    }

    [Fact]
    public void Lookup_OfANewerEntry_SaysWhereItWasAdded()
    {
        Assert.Equal("xsl:iterate is not in XSLT 2.0 (added in XSLT 3.0).",
            LookupTools.LookupInstruction(Index, "xsl:iterate", "2.0"));
        Assert.Equal("fn:apply is not in XSLT 2.0 (added in XPath 3.1 / XSLT 3.0).",
            LookupTools.LookupFunction(Index, "fn:apply", "2.0"));
    }

    [Fact]
    public void Lookup_ReturnsSince_AndTheInstructionPageNotTheExample()
    {
        var page = LookupTools.LookupInstruction(Index, "xsl:iterate");
        Assert.StartsWith("Since: XSLT 3.0", page, StringComparison.Ordinal);
        Assert.Contains("# xsl:iterate", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Lists_AndSearch_LeaveOutNewerEntries()
    {
        var list = LookupTools.ListInstructions(Index, "1.0");
        Assert.Contains("**xsl:template**", list, StringComparison.Ordinal);
        Assert.DoesNotContain("**xsl:iterate**", list, StringComparison.Ordinal);
        Assert.DoesNotContain("**xsl:for-each-group**", list, StringComparison.Ordinal);

        var functions = LookupTools.ListFunctions(Index, "2.0");
        Assert.Contains("**fn:tokenize**", functions, StringComparison.Ordinal);
        Assert.DoesNotContain("**map:get**", functions, StringComparison.Ordinal);

        Assert.DoesNotContain("## xsl:iterate (instruction)", LookupTools.Search(Index, "iterate", 50, "2.0"), StringComparison.Ordinal);
        Assert.Contains("## xsl:iterate (instruction)", LookupTools.Search(Index, "iterate", 50, "3.0"), StringComparison.Ordinal);
    }

    [Fact]
    public void ExplainError_MarksAFuzzyMatch()
    {
        var exact = ExecutionTools.ExplainError(Index, "XTSE0010");
        Assert.DoesNotContain("Fuzzy match", exact, StringComparison.Ordinal);
        var fuzzy = ExecutionTools.ExplainError(Index, "XTSE00");
        Assert.StartsWith("Fuzzy match: no entry for 'XTSE00'.", fuzzy, StringComparison.Ordinal);
    }
}
