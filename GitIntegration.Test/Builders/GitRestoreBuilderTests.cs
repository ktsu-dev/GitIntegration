// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Linq;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

[TestClass]
public class GitRestoreBuilderTests
{
	[TestMethod]
	public void BuildsTheResetVector()
	{
		// reset rather than restore --staged: restore reads the index back from HEAD and dies with
		// "could not resolve HEAD" before the first commit, where reset leaves the file untracked.
		RecordingGitProcessRunner runner = new();
		GitRestoreBuilder builder = new(runner, TestPaths.Root, "f.txt".As<RelativeFilePath>());

		string[] arguments = [.. builder.BuildArguments()];

		Assert.AreSequenceEqual(["reset", "-q", "--", "f.txt"], arguments[^4..]);
		Assert.IsFalse(arguments.Contains("restore"));
	}

	[TestMethod]
	public void SeparatesThePathWithABareDoubleDash()
	{
		RecordingGitProcessRunner runner = new();
		GitRestoreBuilder builder = new(runner, TestPaths.Root, "f.txt".As<RelativeFilePath>());

		string[] arguments = [.. builder.BuildArguments()];

		Assert.AreEqual("--", arguments[^2]);
		Assert.IsFalse(
			arguments.Contains("--end-of-options"),
			"A bare -- protects a dash-leading path on every git, while --end-of-options needs 2.24.");
	}

	[TestMethod]
	public void RefusesANullPath()
	{
		RecordingGitProcessRunner runner = new();
		GitRepository repository = new() { LocalPath = TestPaths.Root, ProcessRunner = runner };

		_ = Assert.ThrowsExactly<ArgumentNullException>(() => _ = repository.Unstage(null!));
	}

	[TestMethod]
	public async Task ChecksTheIndexThenResetsWithNoVersionProbeAsync()
	{
		// reset behaves the same on every supported git, so nothing needs to ask which one is
		// installed first. It exits 0 for a path git doesn't know, though, so the path is looked up
		// in the index first (#335).
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "f.txt\n")
			.Then(standardOutput: string.Empty);
		GitRestoreBuilder builder = new(runner, TestPaths.Root, "f.txt".As<RelativeFilePath>());

		_ = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.HasCount(2, runner.Invocations);
		string[] probe = [.. runner.Invocations[0]];
		Assert.AreSequenceEqual(["ls-files", "--error-unmatch", "--", "f.txt"], probe[^4..]);
		Assert.Contains("--literal-pathspecs", probe);
		Assert.AreSequenceEqual(["reset", "-q", "--", "f.txt"], runner.Invocations[1].ToArray()[^4..]);
	}

	[TestMethod]
	public async Task ResetsAPathOnlyHeadKnowsAsync()
	{
		// A committed file removed from the index with `rm --cached`: the index probe misses it,
		// HEAD has it, and reset puts it back.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: "error: pathspec 'f.txt' did not match any file(s) known to git\n", exitCode: 1)
			.Then(standardOutput: "f.txt\n")
			.Then(standardOutput: string.Empty);
		GitRestoreBuilder builder = new(runner, TestPaths.Root, "f.txt".As<RelativeFilePath>());

		_ = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.HasCount(3, runner.Invocations);
		Assert.AreSequenceEqual(["ls-tree", "--name-only", "HEAD", "--", "f.txt"], runner.Invocations[1].ToArray()[^5..]);
		Assert.AreSequenceEqual(["reset", "-q", "--", "f.txt"], runner.Invocations[2].ToArray()[^4..]);
	}

	[TestMethod]
	public async Task ThrowsNamingAPathNeitherTheIndexNorHeadKnowsAsync()
	{
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: "error: pathspec 'Readme.md' did not match any file(s) known to git\n", exitCode: 1)
			.Then(standardOutput: string.Empty);
		GitRestoreBuilder builder = new(runner, TestPaths.Root, "Readme.md".As<RelativeFilePath>());

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false)).ConfigureAwait(false);

		StringAssert.Contains(exception.Message, "Readme.md");
		Assert.HasCount(2, runner.Invocations, "reset must not run for a path git doesn't know.");
	}

	[TestMethod]
	public async Task TryExecuteReportsAPathGitDoesNotKnowAsync()
	{
		// An unborn branch: ls-tree HEAD fails, which counts as HEAD not knowing the path.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: "error: pathspec 'x.txt' did not match any file(s) known to git\n", exitCode: 1)
			.Then(standardError: "fatal: Not a valid object name HEAD\n", exitCode: 128);
		GitRestoreBuilder builder = new(runner, TestPaths.Root, "x.txt".As<RelativeFilePath>());

		GitResult<GitCompleted> result = await builder.TryExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(result.Success);
		StringAssert.Contains(result.Error?.StandardError, "x.txt");
		Assert.HasCount(2, runner.Invocations);
	}

	public TestContext TestContext { get; set; } = null!;
}
