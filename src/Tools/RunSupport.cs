using System.Text.Json;
using PhoenixmlDb.XQuery.Parser;
using PhoenixmlDb.XQuery.Security;
using PhoenixmlDb.Xslt;
using PhoenixmlDb.Xslt.Engine;
using XsltMcpServer.Models;

namespace XsltMcpServer.Tools;

/// <summary>What the run and validate tools share: timeout, version parameter, error mapping.</summary>
internal static class RunSupport
{
    /// <summary>Code of a version-lint finding (a feature newer than the declared version).</summary>
    internal const string VersionFindingCode = "XMCP0005";

    /// <summary>Thrown when a run exceeds the server's timeout.</summary>
    internal sealed class RunTimeoutException(TimeSpan timeout)
        : Exception($"The run did not finish within {timeout.TotalSeconds:0.###} s (the server's --timeout).")
    {
        public TimeSpan Timeout { get; } = timeout;
    }

    /// <summary>
    /// Runs <paramref name="work"/> with the server timeout and the MCP request's cancellation.
    /// A timeout raises <see cref="RunTimeoutException"/>; a cancellation by the client
    /// propagates as <see cref="OperationCanceledException"/>.
    /// </summary>
    /// <remarks>
    /// The engine receives the token. <see cref="Task.WaitAsync(CancellationToken)"/> also stops
    /// the wait, so the tool answers on time even where the engine checks the token late.
    /// </remarks>
    internal static async Task<T> WithTimeoutAsync<T>(Func<CancellationToken, Task<T>> work, TimeSpan timeout,
        CancellationToken requestToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(requestToken);
        cts.CancelAfter(timeout);
        try
        {
            return await work(cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!requestToken.IsCancellationRequested && cts.IsCancellationRequested)
        {
            throw new RunTimeoutException(timeout);
        }
    }

    /// <summary>
    /// Reads the optional <c>version</c> parameter. Returns false, with a failure result in
    /// <paramref name="errorJson"/>, when it is not one of the supported versions.
    /// </summary>
    internal static bool TryReadVersion(string? version, out string? normalized, out string? errorJson)
    {
        normalized = null;
        errorJson = null;
        if (version is null)
            return true;
        if (XsltVersions.TryNormalize(version, out var v))
        {
            normalized = v;
            return true;
        }
        errorJson = Fail("XMCP0006",
            $"Unsupported version '{version}'. Use one of: {string.Join(", ", XsltVersions.Supported)}.");
        return false;
    }

    internal static TransformError[] ToErrors(VersionLintResult lint) =>
        lint.Findings.Select(f => new TransformError(VersionFindingCode, f.Message, f.Line, f.Column, null, null)).ToArray();

    internal static string Fail(string code, string message) =>
        JsonSerializer.Serialize(
            TransformResult.Failure([new TransformError(code, message, null, null, null, null)]),
            XsltErrorMapper.JsonOpts);

    internal static string Serialize(TransformResult result) => JsonSerializer.Serialize(result, XsltErrorMapper.JsonOpts);

    /// <summary>
    /// Maps an exception from a run to a failure result, or returns null when it is not one
    /// the tools report as a result (the caller rethrows it). The engine's own error code is
    /// kept. The access hint is added only when the policy refused a read: the exception is a
    /// <see cref="ResourceAccessDeniedException"/>, or <paramref name="inputs"/> recorded a
    /// refused location during the run. Message text is not used to decide it.
    /// </summary>
    internal static TransformResult? MapFailure(Exception ex, InlineDocuments? inputs)
    {
        var refused = inputs is { Refused.Count: > 0 } || HasDeniedCause(ex) || PolicyRefusesNamedLocation(ex, inputs);
        string Hint(string message) => refused ? message + AccessHint : message;

        return ex switch
        {
            RunTimeoutException t => TransformResult.Failure([new TransformError("XMCP0004", t.Message, null, null, null, null)]),
            ResourceAccessDeniedException d => TransformResult.Failure([new TransformError("XMCP0007", d.Message + AccessHint, null, null, null, null)]),
            ArgumentException a when a.Message.StartsWith("XMCP0003", StringComparison.Ordinal) =>
                TransformResult.Failure([new TransformError("XMCP0003", a.Message, null, null, null, null)]),
            XsltException x => TransformResult.Failure(XsltErrorMapper.ToErrors(x).Select(e => e with { Message = Hint(e.Message) }).ToArray()),
            XQueryParseException p => TransformResult.Failure(XsltErrorMapper.ToErrors(p)),
            PhoenixmlDb.XQuery.Execution.XQueryRuntimeException r => TransformResult.Failure([new TransformError(
                r.ErrorCode?.ToString() is { Length: > 0 } c ? c : XsltErrorMapper.ExtractErrorCode(r.Message, "XPDY0000"),
                Hint(r.Message), null, null, null, null)]),
            System.Xml.XmlException xml => TransformResult.Failure(XsltErrorMapper.ToErrors(xml)),
            _ => null,
        };
    }

    private static readonly System.Text.RegularExpressions.Regex PolicyRefusal = new(
        @"Resource policy denied (?<kind>[A-Za-z]+) access to '(?<uri>[^']+)'",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Some engine paths authorize before the host resolver is asked, and wrap the refusal in an
    /// XTSE/FOUT error without its cause. There the refused location is read from the refusal and
    /// put to this run's policy again: the hint is added only when the policy itself does not
    /// allow that location for that access. Text alone never decides it.
    /// </summary>
    private static bool PolicyRefusesNamedLocation(Exception ex, InlineDocuments? inputs)
    {
        if (inputs?.Policy is not { } policy)
            return false;
        var m = PolicyRefusal.Match(ex.Message);
        if (!m.Success || !Enum.TryParse<ResourceAccessKind>(m.Groups["kind"].Value, out var kind) || kind == ResourceAccessKind.None)
            return false;
        var uri = ResourcePolicy.Resolve(m.Groups["uri"].Value);
        if (uri is null || !uri.IsAbsoluteUri)
            return false;
        try { return !policy.IsAllowed(uri, kind); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
    }

    private static bool HasDeniedCause(Exception ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
            if (e is ResourceAccessDeniedException)
                return true;
        return false;
    }

    private const string AccessHint =
        " Runs read no files and no network unless the server was started with --allow-root <dir> or --allow-network; pass the content in the 'documents' argument instead.";
}
