using PhoenixmlDb.XQuery.Security;

namespace XsltMcpServer;

/// <summary>
/// What the run tools (xslt_transform, xslt_apply, xslt_test, xpath_evaluate) may read, and how
/// long they may run. Set once at server start; every run gets a policy built from it.
/// </summary>
/// <remarks>
/// By default a run reads nothing outside its inputs: no files and no network, for document(),
/// doc(), xsl:source-document, unparsed-text*, collection(), xsl:include / xsl:import /
/// xsl:use-package by location, and schema imports. The inline <c>documents</c> map is served by
/// the server itself and is always readable. <c>--allow-root &lt;dir&gt;</c> (repeatable) allows
/// file reads and imports below a directory; <c>--allow-network</c> allows http and https reads
/// and imports. Writes (xsl:result-document to a file) stay refused in every configuration.
/// </remarks>
public sealed class RunAccess
{
    /// <summary>Default per-run timeout.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Deny all reads, 30 s timeout: the configuration with no options.</summary>
    public static RunAccess Default { get; } = new([], allowNetwork: false, DefaultTimeout);

    /// <param name="allowedRoots">Directories (any form; canonicalized here) whose files a run may read.</param>
    /// <param name="allowNetwork">Whether a run may read over http and https.</param>
    /// <param name="timeout">The per-run timeout.</param>
    /// <param name="compileSlots">How many compiles may run at once; default the processor count.</param>
    public RunAccess(IEnumerable<string> allowedRoots, bool allowNetwork, TimeSpan timeout, int? compileSlots = null)
    {
        ArgumentNullException.ThrowIfNull(allowedRoots);
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must be positive.");
        // Canonical paths (symbolic links resolved), because the policy judges a file by its
        // canonical path: a root given through a link would otherwise admit nothing.
        AllowedRoots = allowedRoots.Select(r => ResourcePolicy.CanonicalPath(Path.GetFullPath(r))).Distinct(StringComparer.Ordinal).ToArray();
        AllowNetwork = allowNetwork;
        Timeout = timeout;
        var slots = compileSlots ?? Environment.ProcessorCount;
        if (slots < 1)
            throw new ArgumentOutOfRangeException(nameof(compileSlots), "At least one compile slot is needed.");
        _compileGate = new SemaphoreSlim(slots, slots);
        _maxWaiters = MaxWaitersPerSlot * slots;
    }

    public IReadOnlyList<string> AllowedRoots { get; }

    public bool AllowNetwork { get; }

    /// <summary>How many compiles this configuration has started.</summary>
    public int CompilesStarted => _compilesStarted;

    private int _compilesStarted;

    /// <summary>How many compiles are waiting for a slot now.</summary>
    public int CompileWaiters => _compileWaiters;

    private int _compileWaiters;

    private readonly SemaphoreSlim _compileGate;
    private readonly int _maxWaiters;

    /// <summary>How many callers may wait for each compile slot; more are refused at once.</summary>
    public const int MaxWaitersPerSlot = 4;

    /// <summary>Raised when a compile could not get a slot: all in use, or the queue is full.</summary>
    internal sealed class ServerBusyException() : Exception("server busy: all compile slots are in use; try again");

    /// <summary>
    /// Runs a stylesheet compile in a bounded number of slots.
    /// </summary>
    /// <remarks>
    /// The engine does not stop static evaluation (use-when, static parameters) when its
    /// compile is cancelled; its token is checked only before the parse starts. A compile that
    /// times out therefore keeps running. It keeps its slot until it really ends, so runaway
    /// compiles occupy at most the slot count (the processor count by default) and cannot
    /// fill the thread pool; a later compile waits for a slot within its own timeout.
    /// </remarks>
    internal async Task<T> CompileAsync<T>(Func<Task<T>> compile, CancellationToken cancellationToken)
    {
        // A full queue is refused at once; a caller that waits and gets no slot within its
        // time is told the server is busy, not that its (never started) compile timed out.
        if (!_compileGate.Wait(0))
        {
            if (Interlocked.Increment(ref _compileWaiters) > _maxWaiters)
            {
                Interlocked.Decrement(ref _compileWaiters);
                throw new ServerBusyException();
            }
            try
            {
                await _compileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new ServerBusyException();
            }
            finally
            {
                Interlocked.Decrement(ref _compileWaiters);
            }
        }
        Task<T> task;
        try
        {
            Interlocked.Increment(ref _compilesStarted);
            task = compile();
        }
        catch
        {
            _compileGate.Release();
            throw;
        }
        _ = task.ContinueWith(static (_, gate) => ((SemaphoreSlim)gate!).Release(), _compileGate,
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public TimeSpan Timeout { get; }

    /// <summary>True when a run can read outside its inputs (any --allow-* option is on).</summary>
    public bool IsOpenWorld => AllowedRoots.Count > 0 || AllowNetwork;

    /// <summary>
    /// The policy for one run. <paramref name="documents"/> are the run's inline documents; they
    /// are served by the server and need no allowance, and they record what the policy refused.
    /// </summary>
    public ResourcePolicy BuildPolicy(InlineDocuments? documents)
    {
        var builder = ResourcePolicy.CreateBuilder()
            // xsl:evaluate and fn:transform read nothing of their own; what they load is still
            // judged by this policy.
            .AllowXslEvaluate()
            .AllowTransformFunction();

        foreach (var root in AllowedRoots)
        {
            builder.AllowReadFrom("file", null, root);
            builder.AllowImportFrom("file", null, root);
        }

        if (AllowNetwork)
        {
            foreach (var scheme in new[] { "http", "https" })
            {
                builder.AllowReadFrom(scheme);
                builder.AllowImportFrom(scheme);
            }
        }

        // Always attached, also with no inline documents: the engine offers every load to it
        // first, which is how a refusal by this policy is told apart from other errors.
        documents ??= new InlineDocuments();
        builder.WithResourceResolver(documents);
        var policy = builder.Build();
        documents.Policy = policy;
        return policy;
    }
}
