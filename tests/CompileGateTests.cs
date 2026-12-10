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

    private static async Task WaitUntil(Func<bool> condition)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), "condition not reached");
            await Task.Delay(20);
        }
    }

    private static string Code(string json) =>
        JsonDocument.Parse(json).RootElement.GetProperty("errors")[0].GetProperty("code").GetString()!;

    [Fact]
    public async Task RunawayStaticEvaluation_TimesOut_AndHoldsItsSlot_LaterCallsAreBusy()
    {
        // One slot: the first compile takes it and times out; the second waits and times out
        // without starting, so it cannot add a second busy thread.
        var access = new RunAccess([], allowNetwork: false, TimeSpan.FromSeconds(2), compileSlots: 1);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var first = JsonDocument.Parse(await ExecutionTools.Validate(RunawayUseWhen, access: access)).RootElement;
        var second = JsonDocument.Parse(await ExecutionTools.Validate(RunawayUseWhen + "<!-- 2 -->", access: access)).RootElement;
        sw.Stop();

        Assert.Equal("XMCP0004", first.GetProperty("errors")[0].GetProperty("code").GetString());
        // The second call never started: it is told the server is busy, not that it timed out.
        Assert.Equal("XMCP0008", second.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.Contains("server busy", second.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Equal(1, access.CompilesStarted);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"took {sw.Elapsed}");
    }

    [Fact]
    public async Task WaitingQueue_IsBounded_AndTheExtraCallIsRefusedAtOnce()
    {
        var access = new RunAccess([], allowNetwork: false, TimeSpan.FromSeconds(4), compileSlots: 1);
        var runaway = ExecutionTools.Validate(RunawayUseWhen + "<!-- q0 -->", access: access);
        await WaitUntil(() => access.CompilesStarted == 1);

        // One slot: up to four callers may wait.
        var waiting = Enumerable.Range(1, 4)
            .Select(i => ExecutionTools.Validate(RunawayUseWhen + $"<!-- q{i} -->", access: access)).ToList();
        await WaitUntil(() => access.CompileWaiters == 4);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var refused = await ExecutionTools.Validate(RunawayUseWhen + "<!-- q5 -->", access: access);
        sw.Stop();
        Assert.Equal("XMCP0008", Code(refused));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"took {sw.Elapsed}");

        Assert.Equal("XMCP0004", Code(await runaway));
        foreach (var w in waiting)
            Assert.Equal("XMCP0008", Code(await w));
    }

    [Fact]
    public async Task Streamability_WhenBusy_ReturnsAResult()
    {
        var access = new RunAccess([], allowNetwork: false, TimeSpan.FromSeconds(2), compileSlots: 1);
        var runaway = ExecutionTools.Validate(RunawayUseWhen + "<!-- s0 -->", access: access);
        await WaitUntil(() => access.CompilesStarted == 1);

        var json = await StreamabilityTools.Explain(RunawayUseWhen + "<!-- s1 -->", access);
        Assert.Equal("XMCP0008", Code(json));
        Assert.Equal("XMCP0004", Code(await runaway));
    }
}
