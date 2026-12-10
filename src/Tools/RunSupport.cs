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

    /// <summary>How long a timed-out call waits for its work to report "busy" instead.</summary>
    private static readonly TimeSpan BusyReportGrace = TimeSpan.FromSeconds(5);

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
        Task<T>? task = null;
        try
        {
            task = work(cts.Token);
            return await task.WaitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!requestToken.IsCancellationRequested && cts.IsCancellationRequested)
        {
            // A call still waiting for a compile slot fails with "busy" on the same token, at once
            // (the gate's wait ends on the cancellation). Give it that moment, so it reports busy
            // rather than a timeout of work that never started. The bound only matters for work
            // that ignores the token.
            if (task is not null
                && await Task.WhenAny(task, Task.Delay(BusyReportGrace, CancellationToken.None)).ConfigureAwait(false) == task
                && task.Exception?.InnerException is RunAccess.ServerBusyException busy)
                throw busy;
            throw new RunTimeoutException(timeout);
        }
        catch (RunAccess.ServerBusyException) when (requestToken.IsCancellationRequested)
        {
            // The client cancelled while the call waited for a slot.
            throw new OperationCanceledException(requestToken);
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
    /// Maps an exception from a run to a failure result. Every exception becomes a result except
    /// a cancellation by the client, out of memory, and an <see cref="ModelContextProtocol.McpException"/>
    /// (a deliberate tool error); the caller rethrows those (null). The engine's own error code is
    /// kept; an error the stylesheet raises with fn:error keeps its QName.
    /// </summary>
    /// <remarks>
    /// The access hint is added only when this run's policy refused a read: the exception is a
    /// <see cref="ResourceAccessDeniedException"/>, or the run's resolver recorded a refused
    /// location. Where the engine checks the policy before it asks the resolver (unparsed-text,
    /// some module loads) it drops the cause, and the engine offers no hook on the policy
    /// (ResourcePolicy is sealed and has no callback). For those, and only for an engine
    /// error (an <see cref="XsltException"/> that no xsl:message terminate raised, never an
    /// fn:error), the refused location is read from the engine's refusal text and put to
    /// the run's policy again.
    /// </remarks>
    internal static TransformResult? MapFailure(Exception ex, InlineDocuments? inputs)
    {
        if (ex is OperationCanceledException or OutOfMemoryException or ModelContextProtocol.McpException)
            return null;

        var refused = inputs is { Refused.Count: > 0 } || HasDeniedCause(ex)
            || (ex is XsltException && inputs is { TerminatedByMessage: false } && PolicyRefusesNamedLocation(ex, inputs));
        string Hint(string message) => refused ? message + AccessHint : message;

        return ex switch
        {
            RunTimeoutException t => TransformResult.Failure([new TransformError("XMCP0004", t.Message, null, null, null, null)]),
            RunAccess.ServerBusyException b => TransformResult.Failure([new TransformError("XMCP0008", b.Message, null, null, null, null)]),
            ResourceAccessDeniedException d => TransformResult.Failure([new TransformError("XMCP0007", d.Message + AccessHint, null, null, null, null)]),
            ArgumentException a when a.Message.StartsWith("XMCP0003", StringComparison.Ordinal) =>
                TransformResult.Failure([new TransformError("XMCP0003", a.Message, null, null, null, null)]),
            XsltException x => TransformResult.Failure(XsltErrorMapper.ToErrors(x).Select(e => e with { Message = Hint(e.Message) }).ToArray()),
            XQueryParseException p => TransformResult.Failure(XsltErrorMapper.ToErrors(p)),
            PhoenixmlDb.XQuery.Execution.XQueryRuntimeException r => TransformResult.Failure([new TransformError(
                r.ErrorCode?.ToString() is { Length: > 0 } c ? c : XsltErrorMapper.ExtractErrorCode(r.Message, "XPDY0000"),
                Hint(r.Message), null, null, null, null)]),
            PhoenixmlDb.XQuery.Functions.XQueryException q => TransformResult.Failure([new TransformError(
                ErrorQName(q), q.Message, q.Line, q.Column, null, null)]),
            System.Xml.XmlException xml => TransformResult.Failure(XsltErrorMapper.ToErrors(xml)),
            _ => TransformResult.Failure([new TransformError("XMCP0009",
                $"Internal error ({ex.GetType().Name}): {ex.Message}", null, null, null, null)]),
        };
    }

    /// <summary>
    /// The code of an error raised as an <see cref="PhoenixmlDb.XQuery.Functions.XQueryException"/>
    /// (fn:error among others): the bare local name in the standard error namespace, else
    /// Q{uri}local.
    /// </summary>
    internal static string ErrorQName(PhoenixmlDb.XQuery.Functions.XQueryException q)
    {
        var code = q.ErrorCode ?? "";
        if (code.StartsWith("Q{", StringComparison.Ordinal))
            return code;
        var local = code[(code.LastIndexOf(':') + 1)..];
        var ns = q.ErrorNamespaceUri;
        return string.IsNullOrEmpty(ns) || ns == "http://www.w3.org/2005/xqt-errors" ? local : $"Q{{{ns}}}{local}";
    }

    private static readonly System.Text.RegularExpressions.Regex PolicyRefusal = new(
        @"Resource policy denied (?<kind>[A-Za-z]+) access to '(?<uri>[^']+)'",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The refused location named in an engine refusal, put to this run's policy again: true
    /// only when the policy itself does not allow that location for that access.
    /// </summary>
    private static bool PolicyRefusesNamedLocation(Exception ex, InlineDocuments inputs)
    {
        if (inputs.Policy is not { } policy)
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
