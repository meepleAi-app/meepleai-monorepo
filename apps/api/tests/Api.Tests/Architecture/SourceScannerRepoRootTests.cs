using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
public sealed class SourceScannerRepoRootTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "repo-root-" + Guid.NewGuid().ToString("N"));

    public SourceScannerRepoRootTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void IsRepoRoot_GitDirectory_IsTrue()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));

        SourceScanner.IsRepoRoot(_root).Should().BeTrue();
    }

    [Fact]
    public void IsRepoRoot_GitFile_IsTrue()
    {
        // Un worktree (`git worktree add`) ha `.git` come FILE: "gitdir: <path>".
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: D:/somewhere/.git/worktrees/x\n");

        SourceScanner.IsRepoRoot(_root).Should().BeTrue();
    }

    [Fact]
    public void IsRepoRoot_NoGit_IsFalse()
    {
        SourceScanner.IsRepoRoot(_root).Should().BeFalse();
    }

    [Fact]
    public void FindRepoRoot_FromDeepInsideAWorktree_StopsAtTheGitFile()
    {
        // La forma di un worktree: la risalita parte dalla cartella dei binari e trova `.git` come FILE.
        File.WriteAllText(Path.Combine(_root, ".git"), "gitdir: D:/somewhere/.git/worktrees/x\n");
        var bin = Directory.CreateDirectory(Path.Combine(_root, "apps", "api", "tests", "Api.Tests", "bin", "Release"));

        SourceScanner.FindRepoRoot(bin.FullName)!.FullName.Should().Be(new DirectoryInfo(_root).FullName);
    }

    [Fact]
    public void FindRepoRoot_FromDeepInsideAClone_StopsAtTheGitDirectory()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        var bin = Directory.CreateDirectory(Path.Combine(_root, "apps", "api", "tests", "Api.Tests", "bin", "Release"));

        SourceScanner.FindRepoRoot(bin.FullName)!.FullName.Should().Be(new DirectoryInfo(_root).FullName);
    }

    [Fact]
    public void FindRepoRoot_StartingAtTheRoot_ReturnsItself()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));

        SourceScanner.FindRepoRoot(_root)!.FullName.Should().Be(new DirectoryInfo(_root).FullName);
    }

    [Fact]
    public void FindRepoRoot_WithoutAStart_ClimbsFromTheTestBinaries()
    {
        // Il caso di tutti i chiamanti: questo binario sta dentro il repo, clone o worktree che sia.
        var root = SourceScanner.FindRepoRoot();

        root.Should().NotBeNull("il binario dei test deve stare dentro il repo meepleai-monorepo");
        AppContext.BaseDirectory.Should().StartWith(root!.FullName);
        Directory.Exists(Path.Combine(root.FullName, "apps", "api", "tests", "Api.Tests")).Should().BeTrue();
    }
}
