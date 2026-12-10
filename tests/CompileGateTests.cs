using System.Text.Json;
using XsltMcpServer.Tools;
using Xunit;

namespace XsltMcpServer.Tests;

/// <summary>Tests that take compile slots run alone, so no other test competes for them.</summary>
[CollectionDefinition(nameof(CompileSlotCollection), DisableParallelization = true)]
public sealed class CompileSlotCollection;

/// <summary>
/// The compile gate. The queue and busy logic is driven by compiles the test controls (a
/// TaskCompletionSource), so it does not depend on CPU speed or core count. One test runs a
/// real runaway use-when to prove the engine path, and asserts only what is deterministic.
/// </summary>
[Collection(nameof(CompileSlotCollection))]
public class CompileGateTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(60);

    /// <summary>One gated compile, as the tools run it, reported as a tool result code.</summary>
    private static async Task<string> RunAsync(RunAccess access, Func<Task<bool>> compile, TimeSpan timeout)
    {
        try
        {
            await RunSupport.WithTimeoutAsync(ct => access.CompileAsync(compile, ct), timeout, CancellationToken.None);
            return "ok";
        }
        catch (Exception ex) when (RunSupport.MapFailure(ex, null) is { } failure)
        {
            return failure.Errors![0].Code;
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition not reached in 30 s");
            await Task.Delay(20);
        }
    }

    private static Task<bool> Done() => Task.FromResult(true);

    [Fact]
    public async Task NoFreeSlot_IsBusy_NotATimeout()
    {
        var access = new RunAccess([], allowNetwork: false, Long, compileSlots: 1);
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = RunAsync(access, () => hold.Task, Long);
        await WaitUntil(() => access.CompilesStarted == 1);

        Assert.Equal("XMCP0008", await RunAsync(access, Done, TimeSpan.FromSeconds(1)));

        hold.SetResult(true);
        Assert.Equal("ok", await holder);
        Assert.Equal("ok", await RunAsync(access, Done, Long));
    }

    [Fact]
    public async Task TimedOutCompile_KeepsItsSlot_UntilItReallyEnds()
    {
        var access = new RunAccess([], allowNetwork: false, Long, compileSlots: 1);
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        // The compile ignores the timeout, as the engine's static evaluation does.
        Assert.Equal("XMCP0004", await RunAsync(access, () => hold.Task, TimeSpan.FromSeconds(1)));
        Assert.Equal("XMCP0008", await RunAsync(access, Done, TimeSpan.FromSeconds(1)));
        Assert.Equal(1, access.CompilesStarted);

        hold.SetResult(true);
        Assert.Equal("ok", await RunAsync(access, Done, Long));
    }

    [Fact]
    public async Task WaitingQueue_IsBounded_AndTheExtraCallIsRefusedAtOnce()
    {
        var access = new RunAccess([], allowNetwork: false, Long, compileSlots: 1);
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = RunAsync(access, () => hold.Task, Long);
        await WaitUntil(() => access.CompilesStarted == 1);

        var waiting = Enumerable.Range(0, RunAccess.MaxWaitersPerSlot).Select(_ => RunAsync(access, Done, Long)).ToList();
        await WaitUntil(() => access.CompileWaiters == RunAccess.MaxWaitersPerSlot);

        // One more than the queue holds: refused while the slot is still held, without waiting.
        var extra = RunAsync(access, Done, Long);
        await WaitUntil(() => extra.IsCompleted);
        Assert.Equal("XMCP0008", await extra);
        Assert.False(hold.Task.IsCompleted);

        hold.SetResult(true);
        Assert.Equal("ok", await holder);
        foreach (var w in waiting)
            Assert.Equal("ok", await w);
        Assert.Equal(0, access.CompileWaiters);
    }

    [Fact]
    public async Task Streamability_WhenBusy_ReturnsAResult()
    {
        var access = new RunAccess([], allowNetwork: false, TimeSpan.FromSeconds(2), compileSlots: 1);
        var hold = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = RunAsync(access, () => hold.Task, Long);
        await WaitUntil(() => access.CompilesStarted == 1);

        var json = await StreamabilityTools.Explain("""
            <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
              <xsl:template match="/"><out/></xsl:template>
            </xsl:stylesheet>
            """, access);
        Assert.Equal("XMCP0008", JsonDocument.Parse(json).RootElement.GetProperty("errors")[0].GetProperty("code").GetString());

        hold.SetResult(true);
        Assert.Equal("ok", await holder);
    }

    private const string RunawayUseWhen = """
        <xsl:stylesheet version="3.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
          <xsl:template match="/" use-when="sum(for $i in 1 to 300000000 return $i mod 2) ge 0"><out/></xsl:template>
        </xsl:stylesheet>
        """;

    [Fact]
    public async Task RealRunawayUseWhen_IsBounded_ByTheTimeoutAndTheGate()
    {
        // The engine path. Which code each call gets depends on the machine: a timeout, busy,
        // or an error the engine raises itself (FOER0000 was seen on CI runners) once the first
        // runaway ends. What holds everywhere: each call returns an error result and does not
        // throw, and no more compiles start than slots + 1.
        const int slots = 1;
        var access = new RunAccess([], allowNetwork: false, TimeSpan.FromSeconds(5), compileSlots: slots);

        var codes = new List<string?>();
        foreach (var stylesheet in new[] { RunawayUseWhen, RunawayUseWhen + "<!-- 2 -->" })
        {
            var r = JsonDocument.Parse(await ExecutionTools.Validate(stylesheet, access: access)).RootElement;
            Assert.False(r.GetProperty("ok").GetBoolean(), r.ToString());
            codes.Add(r.GetProperty("errors")[0].GetProperty("code").GetString());
        }
        output.WriteLine($"codes: {string.Join(", ", codes)}; compiles started: {access.CompilesStarted}");
        Assert.InRange(access.CompilesStarted, 1, slots + 1);
    }
}
