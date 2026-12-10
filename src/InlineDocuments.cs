using PhoenixmlDb.XQuery.Security;
using XsltMcpServer.Tools;

namespace XsltMcpServer;

/// <summary>
/// Serves a run's inline <c>documents</c> map to the engine. The resource policy offers every
/// load to this resolver first, so an inline document is read without a file or network
/// allowance, while every other location still goes through the policy.
/// </summary>
/// <remarks>
/// Keys are resolved against <see cref="XsltErrorMapper.SyntheticBaseUri"/>, the base URI the
/// tools give a stylesheet that has inline documents, so <c>doc('lookup.xml')</c> and an
/// absolute key both match.
/// </remarks>
public sealed class InlineDocuments : ResourceResolverBase
{
    private readonly Dictionary<string, string> _byUri = new(StringComparer.Ordinal);
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _refused = new();

    /// <summary>The policy this resolver serves, set by <see cref="RunAccess.BuildPolicy"/>.</summary>
    internal ResourcePolicy? Policy { get; set; }

    /// <summary>
    /// True once xsl:message terminate="yes" ran in this run: its text is the stylesheet's, so
    /// it never counts as a policy refusal.
    /// </summary>
    public bool TerminatedByMessage { get; private set; }

    /// <summary>A message listener for the run's transformer that notes a terminating message.</summary>
    public void OnMessage(string message, bool terminate)
    {
        if (terminate)
            TerminatedByMessage = true;
    }

    /// <summary>Locations this run asked for that the policy does not allow.</summary>
    public IReadOnlyCollection<string> Refused => _refused;

    public int Count => _byUri.Count;

    /// <summary>Adds a document under its resolved absolute URI.</summary>
    public void Add(Uri uri, string content)
    {
        ArgumentNullException.ThrowIfNull(uri);
        _byUri[uri.AbsoluteUri] = content;
    }

    private string? Find(string location, Uri? baseUri)
    {
        if (string.IsNullOrEmpty(location))
            return null;
        Uri? resolved = Uri.TryCreate(location, UriKind.Absolute, out var abs)
            ? abs
            : Uri.TryCreate(baseUri ?? XsltErrorMapper.SyntheticBaseUri, location, out var rel) ? rel : null;
        return resolved is not null && _byUri.TryGetValue(resolved.AbsoluteUri, out var content) ? content : null;
    }

    /// <inheritdoc />
    public override ResourceContent? ResolveContent(ResourceRequest request)
    {
        var baseUri = request.BaseUri;
        var content = Find(request.Location, baseUri);
        if (content is null)
        {
            NoteIfRefused(request.Location, baseUri, request.Access);
            return null;
        }
        var uri = Uri.TryCreate(request.Location, UriKind.Absolute, out var abs)
            ? abs
            : new Uri(baseUri ?? XsltErrorMapper.SyntheticBaseUri, request.Location);
        return new ResourceContent(content, uri);
    }

    /// <inheritdoc />
    public override bool? IsAvailable(ResourceRequest request)
    {
        if (Find(request.Location, request.BaseUri) is not null)
            return true;
        NoteIfRefused(request.Location, request.BaseUri, request.Access);
        return null;
    }

    /// <inheritdoc />
    public override string? ResolveText(string uri, string? encoding) => FindOrNote(uri, ResourceAccessKind.ReadText);

    /// <inheritdoc />
    public override bool IsTextAvailable(string uri) => FindOrNote(uri, ResourceAccessKind.ReadText) is not null;

    /// <inheritdoc />
    public override bool IsDocumentAvailable(string uri) => FindOrNote(uri, ResourceAccessKind.ReadDocument) is not null;

    /// <inheritdoc />
    public override PhoenixmlDb.Xdm.Nodes.XdmDocument? ResolveDocument(string uri, ResourceAccessKind access)
    {
        FindOrNote(uri, access);
        return null; // inline documents are served as content (ResolveContent), never as nodes
    }

    /// <inheritdoc />
    public override IEnumerable<PhoenixmlDb.Xdm.Nodes.XdmNode>? ResolveCollection(string? uri)
    {
        if (uri is not null)
            NoteIfRefused(uri, null, ResourceAccessKind.ReadCollection);
        return null;
    }

    private string? FindOrNote(string uri, ResourceAccessKind access)
    {
        var content = Find(uri, null);
        if (content is null)
            NoteIfRefused(uri, null, access);
        return content;
    }

    /// <inheritdoc />
    public override string? ResolveStylesheetModule(string href, Uri? baseUri)
    {
        var content = Find(href, baseUri);
        if (content is null)
            NoteIfRefused(href, baseUri, ResourceAccessKind.ImportStylesheet);
        return content;
    }

    /// <summary>
    /// Records a location the engine is about to load that the policy refuses. The engine turns a
    /// refusal into its own error (XTSE0165, FODC0002, FOUT1170 …) and drops the cause; this record
    /// is how the tools know the policy, not the stylesheet, stopped the run.
    /// </summary>
    private void NoteIfRefused(string location, Uri? baseUri, ResourceAccessKind access)
    {
        if (Policy is null || string.IsNullOrEmpty(location) || access == ResourceAccessKind.None)
            return;
        var uri = ResourcePolicy.Resolve(location, baseUri);
        if (uri is null || !uri.IsAbsoluteUri)
            return;
        bool allowed;
        try { allowed = Policy.IsAllowed(uri, access); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { allowed = false; }
        if (!allowed)
            _refused.Enqueue(location);
    }
}
