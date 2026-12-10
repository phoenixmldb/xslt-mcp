using System.Diagnostics;
using Xunit;

namespace XsltMcpServer.Tests;

/// <summary>The release-train scripts, run with bash.</summary>
public sealed class ReleaseScriptTests : IDisposable
{
    private static readonly string RepoRoot = FindRoot();
    private readonly DirectoryInfo _git = Directory.CreateTempSubdirectory("xslt-mcp-tags-");

    public void Dispose() => _git.Delete(recursive: true);

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "scripts", "check-release-train.sh")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    private static (int Exit, string Output) Run(string workDir, string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { WorkingDirectory = workDir, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, output);
    }

    private void Tags(params string[] tags)
    {
        Run(_git.FullName, "git", "init", "-q");
        Run(_git.FullName, "git", "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "x");
        foreach (var t in tags)
            Run(_git.FullName, "git", "tag", t);
    }

    private string NextTag(string train)
    {
        var (exit, output) = Run(_git.FullName, "bash", Path.Combine(RepoRoot, "scripts", "next-release-tag.sh"), train);
        Assert.True(exit == 0, output);
        return output.Trim();
    }

    [Fact]
    public void NextTag_IsTheTrain_WhenTheMinorHasNoTags()
    {
        Tags("v3.2.0", "v3.2.4");
        Assert.Equal("3.3.1", NextTag("3.3.1"));
    }

    [Fact]
    public void NextTag_IsAboveTheHighestTagInTheMinor()
    {
        Tags("v3.3.0", "v3.3.2");
        Assert.Equal("3.3.3", NextTag("3.3.1"));
    }

    [Fact]
    public void NextTag_SkipsATakenTrainTag()
    {
        Tags("v3.3.0", "v3.3.1");
        Assert.Equal("3.3.2", NextTag("3.3.1"));
    }

    [Fact]
    public void CheckReleaseTrain_RejectsALeadingZero()
    {
        var (exit, output) = Run(RepoRoot, "bash", Path.Combine(RepoRoot, "scripts", "check-release-train.sh"), "3.3.01");
        Assert.True(exit != 0, output);
    }

    [Fact]
    public void FollowWorkflow_PushesMainAndTheTagAtomically()
    {
        var yml = File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", "follow-engine-train.yml"));
        Assert.Contains("git push --atomic origin HEAD:main", yml, StringComparison.Ordinal);
        Assert.DoesNotContain("git push origin HEAD:main", yml, StringComparison.Ordinal);
    }
}
