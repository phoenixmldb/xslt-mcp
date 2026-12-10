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
    public RunAccess(IEnumerable<string> allowedRoots, bool allowNetwork, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(allowedRoots);
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must be positive.");
        // Canonical paths (symbolic links resolved), because the policy judges a file by its
        // canonical path: a root given through a link would otherwise admit nothing.
        AllowedRoots = allowedRoots.Select(r => ResourcePolicy.CanonicalPath(Path.GetFullPath(r))).Distinct(StringComparer.Ordinal).ToArray();
        AllowNetwork = allowNetwork;
        Timeout = timeout;
    }

    public IReadOnlyList<string> AllowedRoots { get; }

    public bool AllowNetwork { get; }

    public TimeSpan Timeout { get; }

    /// <summary>True when a run can read outside its inputs (any --allow-* option is on).</summary>
    public bool IsOpenWorld => AllowedRoots.Count > 0 || AllowNetwork;

    /// <summary>
    /// The policy for one run. <paramref name="documents"/> are the run's inline documents; they
    /// are served by the server and need no allowance.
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

        if (documents is { Count: > 0 })
            builder.WithResourceResolver(documents);

        return builder.Build();
    }
}
