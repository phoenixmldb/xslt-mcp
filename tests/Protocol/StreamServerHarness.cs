using System.IO.Pipelines;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace XsltMcpServer.Tests.Protocol;

/// <summary>
/// The server as it runs over stdio, but on in-process pipes: one server, one client.
/// </summary>
internal sealed class StreamServerHarness : IAsyncDisposable
{
    private readonly Pipe _clientToServer = new();
    private readonly Pipe _serverToClient = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ServiceProvider _services;
    private readonly Task _serverTask;

    public StreamServerHarness(RunAccess? access = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddXsltMcpServer(SpecIndex.Embedded, access ?? RunAccess.Default)
            .WithStreamServerTransport(_clientToServer.Reader.AsStream(), _serverToClient.Writer.AsStream());
        _services = services.BuildServiceProvider();
        _serverTask = _services.GetRequiredService<McpServer>().RunAsync(_cts.Token);
    }

    /// <summary>
    /// A client. <paramref name="protocolVersion"/> null prefers 2026-07-28 (server/discover);
    /// an older version forces the initialize handshake.
    /// </summary>
    public Task<McpClient> ConnectAsync(string? protocolVersion = null) =>
        McpClient.CreateAsync(
            new StreamClientTransport(_clientToServer.Writer.AsStream(), _serverToClient.Reader.AsStream()),
            new McpClientOptions { ProtocolVersion = protocolVersion, DiscoverProbeTimeout = TimeSpan.FromSeconds(30) });

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        await _clientToServer.Writer.CompleteAsync();
        await _serverToClient.Writer.CompleteAsync();
        try { await _serverTask; } catch (OperationCanceledException) { }
        await _services.DisposeAsync();
        _cts.Dispose();
    }
}
