namespace XsltMcpServer.Models;

public sealed record TransformResult(
    bool Ok,
    string? Value,
    string? OutputMethod,
    long? ElapsedMs,
    IReadOnlyList<TransformError>? Errors)
{
    /// <summary>
    /// Findings that did not stop the run, such as a feature newer than the stylesheet's
    /// declared XSLT version. Null when there are none.
    /// </summary>
    public IReadOnlyList<TransformError>? Warnings { get; init; }

    public static TransformResult Success(string? value, string? outputMethod, long? elapsedMs) =>
        new(true, value, outputMethod, elapsedMs, null);

    public static TransformResult Failure(IReadOnlyList<TransformError> errors) =>
        new(false, null, null, null, errors);
}
