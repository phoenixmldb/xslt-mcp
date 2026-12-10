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
            return null;
        var uri = Uri.TryCreate(request.Location, UriKind.Absolute, out var abs)
            ? abs
            : new Uri(baseUri ?? XsltErrorMapper.SyntheticBaseUri, request.Location);
        return new ResourceContent(content, uri);
    }

    /// <inheritdoc />
    public override bool? IsAvailable(ResourceRequest request) =>
        Find(request.Location, request.BaseUri) is not null ? true : null;

    /// <inheritdoc />
    public override string? ResolveText(string uri, string? encoding) => Find(uri, null);

    /// <inheritdoc />
    public override bool IsTextAvailable(string uri) => Find(uri, null) is not null;

    /// <inheritdoc />
    public override bool IsDocumentAvailable(string uri) => Find(uri, null) is not null;

    /// <inheritdoc />
    public override string? ResolveStylesheetModule(string href, Uri? baseUri) => Find(href, baseUri);
}
