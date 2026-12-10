using Xunit;

namespace XsltMcpServer.Tests;

public class ServerOptionsTests
{
    [Fact]
    public void UnknownOptions_AreIgnored_NotAnError()
    {
        var o = ServerOptions.Parse(["--Logging:LogLevel:Default=Warning", "--some-old-option", "value", "--timeout", "5"]);
        Assert.Equal(["--Logging:LogLevel:Default=Warning", "--some-old-option", "value"], o.IgnoredOptions);
        Assert.Equal(TimeSpan.FromSeconds(5), o.Timeout);
    }

    [Theory]
    [InlineData("--timeout", "x")]
    [InlineData("--timeout", "0")]
    [InlineData("--allow-root", "/does/not/exist/xslt-mcp")]
    [InlineData("--urls", "ftp://127.0.0.1")]
    public void BadValues_ForKnownOptions_AreErrors(string option, string value)
    {
        string[] args = option == "--urls" ? ["--http", option, value] : [option, value];
        Assert.Throws<ArgumentException>(() => ServerOptions.Parse(args));
    }

    [Fact]
    public void KnownOption_WithoutValue_IsAnError() =>
        Assert.Throws<ArgumentException>(() => ServerOptions.Parse(["--timeout"]));

    [Fact]
    public void Help_IsRecognized() => Assert.True(ServerOptions.Parse(["--help"]).ShowHelp);
}
