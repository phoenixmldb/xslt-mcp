using System.Text.Json;
using XsltMcpServer.Tools;
using Xunit;

namespace XsltMcpServer.Tests;

/// <summary>
/// The engine does not stop static evaluation (use-when, static parameters) when a compile is
/// cancelled. The server bounds how many such compiles run at once.
/// </summary>
public class CompileGateTests
{
    private const string RunawayUseWhen = """
        <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:template match="/" use-when="sum(for $i in 1 to 300000000 return $i mod 2) ge 0"><out/></xsl:template>
        </xsl:stylesheet>
        """;

    [Fact]
    public async Task RunawayStaticEvaluation_TimesOut_AndHoldsItsSlot()
    {
        // One slot: the first compile takes it and times out; the second waits and times out
        // without starting, so it cannot add a second busy thread.
        var access = new RunAccess([], allowNetwork: false, TimeSpan.FromSeconds(2), compileSlots: 1);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var first = JsonDocument.Parse(await ExecutionTools.Validate(RunawayUseWhen, access: access)).RootElement;
        var second = JsonDocument.Parse(await ExecutionTools.Validate(RunawayUseWhen + "<!-- 2 -->", access: access)).RootElement;
        sw.Stop();

        Assert.Equal("XMCP0004", first.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.Equal("XMCP0004", second.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.Equal(1, access.CompilesStarted);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"took {sw.Elapsed}");
    }
}
