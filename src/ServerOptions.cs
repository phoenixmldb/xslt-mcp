using System.Globalization;

namespace XsltMcpServer;

/// <summary>The command line of the server.</summary>
public sealed class ServerOptions
{
    /// <summary>The port of the default HTTP address, http://127.0.0.1:3002.</summary>
    public const int DefaultHttpPort = 3002;

    public static string DefaultHttpUrl => $"http://127.0.0.1:{DefaultHttpPort.ToString(CultureInfo.InvariantCulture)}";

    public bool ShowVersion { get; private set; }

    public bool ShowHelp { get; private set; }

    /// <summary>Serve Streamable HTTP instead of stdio.</summary>
    public bool Http { get; private set; }

    /// <summary>The addresses to listen on in HTTP mode. Loopback by default.</summary>
    public IReadOnlyList<string> Urls { get; private set; } = [DefaultHttpUrl];

    /// <summary>True when --urls was given.</summary>
    public bool UrlsGiven { get; private set; }

    public List<string> AllowedRoots { get; } = [];

    /// <summary>Host names, besides loopback and the hosts in --urls, that HTTP requests may use.</summary>
    public List<string> AllowedHosts { get; } = [];

    public bool AllowNetwork { get; private set; }

    public TimeSpan Timeout { get; private set; } = RunAccess.DefaultTimeout;

    /// <summary>
    /// Options that were not recognized and were ignored, in order. Older client configurations
    /// can pass options that earlier versions handed to the host configuration; they must still
    /// start the server.
    /// </summary>
    public List<string> IgnoredOptions { get; } = [];

    /// <summary>A spec corpus directory to load instead of the embedded one; null for the embedded corpus.</summary>
    public string? CorpusPath { get; private set; }

    public const string Usage = """
        Usage: xslt-mcp [options]

          (no options)            Serve MCP over stdio.
          --http                  Serve MCP over Streamable HTTP instead of stdio.
          --urls <url[;url]>      HTTP listen addresses (default http://127.0.0.1:3002).
                                  Loopback is the default; a non-loopback address must be given here.
          --allowed-host <name>   A host name HTTP requests may use, besides loopback and the
                                  hosts in --urls (repeatable). Needed for remote use.
          --allow-root <dir>      Let run tools read files below <dir> (repeatable). Default: no file reads.
          --allow-network         Let run tools read over http and https. Default: no network reads.
          --timeout <seconds>     Per-run time limit for run, compile and validate tools (default 30).
          --corpus <dir>          Load the spec corpus from <dir> instead of the embedded copy.
                                  The XSLT_SPEC_PATH environment variable and --spec-path do the same.
          --version               Print the server and engine versions and exit.
          --help                  Print this text and exit.
        """;

    /// <summary>
    /// Parses the command line. Throws <see cref="ArgumentException"/> on a bad value for a known
    /// option. An unknown option is not an error: it is added to <see cref="IgnoredOptions"/>.
    /// </summary>
    public static ServerOptions Parse(IReadOnlyList<string> args, string? specPathEnvironment = null)
    {
        var o = new ServerOptions { CorpusPath = string.IsNullOrWhiteSpace(specPathEnvironment) ? null : specPathEnvironment };

        string Value(ref int i, string name)
        {
            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"{name} needs a value.");
            return args[++i];
        }

        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            switch (a)
            {
                case "--version": o.ShowVersion = true; break;
                case "--help" or "-h": o.ShowHelp = true; break;
                case "--http": o.Http = true; break;
                case "--allow-network": o.AllowNetwork = true; break;
                case "--urls":
                    var urls = Value(ref i, a).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (urls.Length == 0)
                        throw new ArgumentException("--urls needs at least one address.");
                    foreach (var u in urls)
                    {
                        if (!Uri.TryCreate(u.Replace("://*", "://wildcard.invalid", StringComparison.Ordinal)
                                             .Replace("://+", "://wildcard.invalid", StringComparison.Ordinal), UriKind.Absolute, out var parsed)
                            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
                            throw new ArgumentException($"--urls: '{u}' is not an http or https address.");
                    }
                    o.Urls = urls;
                    o.UrlsGiven = true;
                    break;
                case "--allowed-host":
                    var h = Value(ref i, a).Trim();
                    if (h.Length == 0 || h.Contains('/', StringComparison.Ordinal) || h.Contains("://", StringComparison.Ordinal))
                        throw new ArgumentException($"--allowed-host: '{h}' is not a host name.");
                    o.AllowedHosts.Add(h);
                    break;
                case "--allow-root":
                    var dir = Value(ref i, a);
                    if (!Directory.Exists(dir))
                        throw new ArgumentException($"--allow-root: '{dir}' is not a directory.");
                    o.AllowedRoots.Add(dir);
                    break;
                case "--timeout":
                    var t = Value(ref i, a);
                    if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                        || seconds <= 0 || double.IsInfinity(seconds) || double.IsNaN(seconds) || seconds > int.MaxValue / 1000.0)
                        throw new ArgumentException($"--timeout: '{t}' is not a positive number of seconds.");
                    o.Timeout = TimeSpan.FromSeconds(seconds);
                    break;
                case "--corpus" or "--spec-path":
                    o.CorpusPath = Value(ref i, a);
                    break;
                default:
                    o.IgnoredOptions.Add(a);
                    break;
            }
        }

        if (o.UrlsGiven && !o.Http)
            throw new ArgumentException("--urls applies to HTTP mode only; add --http.");
        return o;
    }

    /// <summary>The run-tool access these options select.</summary>
    public RunAccess ToRunAccess() => new(AllowedRoots, AllowNetwork, Timeout);
}
