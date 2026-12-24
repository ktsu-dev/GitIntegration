// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

[TestClass]
public class GitInitBuilderTests
{
	private static AbsoluteDirectoryPath Target =>
		(OperatingSystem.IsWindows() ? @"C:\dev\new-repo" : "/dev/new-repo").As<AbsoluteDirectoryPath>();

	[TestMethod]
	public void BuildsTheInitVectorWithoutRepositoryScoping()
	{
		// No -C: the target is not a repository yet, so git would fail trying to change into it
		// before doing any work. The path is an operand instead.
		RecordingGitProcessRunner runner = new();
		GitInitBuilder builder = new(runner, Target);

		string[] expectedArguments =
		[
			"--no-pager",
			"-c", "core.quotepath=false",
			"-c", "color.ui=false",
			"init",
			"--end-of-options",
			Target.WeakString,
		];
		CollectionAssert.AreEqual(expectedArguments, builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void MapsTheOptionFlagsBeforeTheMarker()
	{
		RecordingGitProcessRunner runner = new();
		GitInitBuilder builder = new(runner, Target);

		_ = builder.Bare().WithInitialBranch("main".As<GitBranchName>());

		string[] arguments = [.. builder.BuildArguments()];
		int marker = Array.IndexOf(arguments, "--end-of-options");

		Assert.IsTrue(Array.IndexOf(arguments, "--bare") < marker);
		Assert.IsTrue(Array.IndexOf(arguments, "--initial-branch=main") < marker);
	}

	[TestMethod]
	public void ConfigurationMethodsReturnTheSameBuilderForChaining()
	{
		RecordingGitProcessRunner runner = new();
		GitInitBuilder builder = new(runner, Target);

		Assert.AreSame(builder, builder.Bare().WithInitialBranch("main".As<GitBranchName>()));
	}

	[TestMethod]
	public void RejectsNullArguments()
	{
		RecordingGitProcessRunner runner = new();

		Assert.ThrowsExactly<ArgumentNullException>(() => _ = new GitInitBuilder(runner, null!));

		GitInitBuilder builder = new(runner, Target);
		Assert.ThrowsExactly<ArgumentNullException>(() => _ = builder.WithInitialBranch(null!));
	}

	[TestMethod]
	public async Task ProbesBeforeInitializingAndReportsAFreshRepositoryAsync()
	{
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: "fatal: not a git repository (or any of the parent directories): .git\n", exitCode: 128)
			.Then(standardOutput: "Initialized empty Git repository in /dev/new-repo/.git/\n");
		GitInitBuilder builder = new(runner, Target);

		GitInitResult result = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(result.AlreadyExisted);
		Assert.AreEqual(Target, result.Repository.LocalPath);
		Assert.IsNotNull(result.Repository.ProcessRunner);

		Assert.AreEqual(2, runner.Invocations.Count);
		CollectionAssert.Contains(runner.Invocations[0].ToArray(), "--git-dir");
		CollectionAssert.Contains(runner.Invocations[1].ToArray(), "init");
	}

	[TestMethod]
	public async Task ReportsAnExistingRepositoryAsAlreadyExistingAsync()
	{
		// git init on an existing repository exits 0 and only says "Reinitialized" in prose, so the
		// probe is the sole machine-readable signal. ".git" is what --git-dir prints for a non-bare
		// repository at exactly this path, and --show-cdup prints an empty line at its root.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "false\n.git\n\n")
			.Then(standardOutput: "Reinitialized existing Git repository in /dev/new-repo/.git/\n");
		GitInitBuilder builder = new(runner, Target);

		GitInitResult result = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsTrue(result.AlreadyExisted);
	}

	[TestMethod]
	public async Task StillRunsInitWhenTheRepositoryAlreadyExistsAsync()
	{
		// The probe reports, it does not gate: git init is idempotent and running it is harmless.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "false\n.git\n\n")
			.Then(standardOutput: "Reinitialized existing Git repository\n");
		GitInitBuilder builder = new(runner, Target);

		_ = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.AreEqual(2, runner.Invocations.Count);
		CollectionAssert.Contains(runner.Invocations[1].ToArray(), "init");
	}

	[TestMethod]
	public async Task ReportsAFreshRepositoryWhenTheProbeFindsOnlyAnAncestorRepositoryAsync()
	{
		// --git-dir prints an absolute path when the target is inside a repository rooted somewhere
		// above it: a real repository exists, but not at this path, so init here creates a new one
		// nested inside it. That must not be reported as AlreadyExisted.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "false\n" + (OperatingSystem.IsWindows() ? @"C:\dev\.git" : "/dev/.git") + "\n../\n")
			.Then(standardOutput: "Initialized empty Git repository in /dev/new-repo/sub/.git/\n");
		GitInitBuilder builder = new(runner, Target);

		GitInitResult result = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(result.AlreadyExisted);
	}

	[TestMethod]
	public async Task ReportsABareRepositoryAtTheTargetAsAlreadyExistingAsync()
	{
		// --git-dir prints "." for a bare repository at exactly this path — the case
		// --is-inside-work-tree got backwards, since a bare repository has no working tree to be
		// inside.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "true\n.\n")
			.Then(standardOutput: "Reinitialized existing Git repository in /dev/new-repo/\n");
		GitInitBuilder builder = new(runner, Target);
		_ = builder.Bare();

		GitInitResult result = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsTrue(result.AlreadyExisted);
	}

	[TestMethod]
	public async Task ReportsARepositoryWhoseGitDirectoryLivesElsewhereAsAlreadyExistingAsync()
	{
		// A submodule, a linked worktree or a --separate-git-dir repository has a .git file at the
		// target pointing elsewhere, so --git-dir prints an absolute path just as it does for an
		// ancestor. The empty --show-cdup line is what says the working tree is rooted here.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "false\n" + (OperatingSystem.IsWindows() ? @"C:\elsewhere\sg" : "/elsewhere/sg") + "\n\n")
			.Then(standardOutput: "Reinitialized existing Git repository in /elsewhere/sg/\n");
		GitInitBuilder builder = new(runner, Target);

		GitInitResult result = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsTrue(result.AlreadyExisted);
	}

	[TestMethod]
	public void ReadsTheProbeOutputForEveryLayout()
	{
		Assert.IsTrue(GitInitBuilder.IsRepositoryRoot("false\n.git"), "non-bare repository at the target");
		Assert.IsTrue(GitInitBuilder.IsRepositoryRoot("true\n."), "bare repository at the target");
		Assert.IsTrue(GitInitBuilder.IsRepositoryRoot("false\n/elsewhere/sg"), ".git file at the target");
		Assert.IsFalse(GitInitBuilder.IsRepositoryRoot("false\n/dev/.git\n../"), "subdirectory of a repository");
		Assert.IsFalse(GitInitBuilder.IsRepositoryRoot("true\n/dev/bare"), "subdirectory of a bare repository");
		Assert.IsFalse(GitInitBuilder.IsRepositoryRoot(string.Empty), "no output");
	}

	[TestMethod]
	public void RefusesOnlyTheInitsThatWouldDamageTheTarget()
	{
		// #318: a target that is itself a git directory ("." from --git-dir) was always let through.
		Assert.IsNotNull(GitInitBuilder.RefusalFor("true\n.", bare: false, "t"), "plain init on a bare repository nests a new one");
		Assert.IsNull(GitInitBuilder.RefusalFor("true\n.", bare: true, "t"), "bare init on a bare repository re-initializes it");
		Assert.IsNotNull(GitInitBuilder.RefusalFor("false\n.", bare: false, "t"), "plain init on a .git directory nests a new one");
		Assert.IsNotNull(GitInitBuilder.RefusalFor("false\n.", bare: true, "t"), "bare init on a .git directory marks the working copy bare");
		Assert.IsNotNull(GitInitBuilder.RefusalFor("false\n.git", bare: true, "t"), "bare init on a working-tree root");
		Assert.IsNull(GitInitBuilder.RefusalFor("false\n.git", bare: false, "t"), "plain init on a working-tree root re-initializes it");
		Assert.IsNull(GitInitBuilder.RefusalFor("false\n/elsewhere/sg", bare: false, "t"), ".git file at the target");
		Assert.IsNull(GitInitBuilder.RefusalFor("false\n/dev/.git\n../", bare: false, "t"), "subdirectory of a repository");
		Assert.IsNull(GitInitBuilder.RefusalFor("true\n/dev/bare", bare: false, "t"), "subdirectory of a bare repository");
	}

	[TestMethod]
	public async Task RefusesAPlainInitOnABareRepositoryBeforeRunningGitAsync()
	{
		// Only the probe is scripted: git init must not run.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "true\n.\n");
		GitInitBuilder builder = new(runner, Target);

		GitResult<GitInitResult> result = await builder.TryExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(result.Success);
		Assert.AreEqual(-1, result.Error?.ExitCode);
	}

	[TestMethod]
	public void TellsAWorkingTreeRootFromAGitDirectory()
	{
		Assert.IsTrue(GitInitBuilder.IsWorkTreeRoot("false\n.git"), "non-bare repository at the target");
		Assert.IsTrue(GitInitBuilder.IsWorkTreeRoot("false\n/elsewhere/sg"), ".git file at the target");
		Assert.IsFalse(GitInitBuilder.IsWorkTreeRoot("true\n."), "bare repository at the target");
		Assert.IsFalse(GitInitBuilder.IsWorkTreeRoot("false\n."), ".git directory as the target");
		Assert.IsFalse(GitInitBuilder.IsWorkTreeRoot("false\n/dev/.git\n../"), "subdirectory of a repository");
		Assert.IsFalse(GitInitBuilder.IsWorkTreeRoot(string.Empty), "no output");
	}

	[TestMethod]
	public async Task RefusesABareInitOnAWorkingTreeRootBeforeRunningGitAsync()
	{
		// git init --bare there would write HEAD, config, objects/ and the rest into the working
		// tree as untracked files and exit 0. Only the probe may run.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "false\n.git\n");
		GitInitBuilder builder = new(runner, Target);
		_ = builder.Bare();

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.AreEqual(-1, exception.ExitCode);
		Assert.AreEqual(1, runner.Invocations.Count);
	}

	[TestMethod]
	public async Task TryExecuteReportsABareInitOnAWorkingTreeRootAsAResultAsync()
	{
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "false\n.git\n");
		GitInitBuilder builder = new(runner, Target);
		_ = builder.Bare();

		GitResult<GitInitResult> result =
			await builder.TryExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(result.Success);
		Assert.AreEqual(-1, result.Error?.ExitCode);
		Assert.AreEqual(1, runner.Invocations.Count);
	}

	[TestMethod]
	public async Task ThrowsWhenInitItselfFailsAsync()
	{
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: "fatal: not a git repository\n", exitCode: 128)
			.Then(standardError: "fatal: cannot mkdir /dev/new-repo: Permission denied\n", exitCode: 128);
		GitInitBuilder builder = new(runner, Target);

		await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false))
			.ConfigureAwait(false);
	}

	[TestMethod]
	public async Task TryExecuteReportsAnInitFailureAsAResultAsync()
	{
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: "fatal: not a git repository\n", exitCode: 128)
			.Then(standardError: "fatal: cannot mkdir: Permission denied\n", exitCode: 128);
		GitInitBuilder builder = new(runner, Target);

		GitResult<GitInitResult> result =
			await builder.TryExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(result.Success);
		Assert.AreEqual(128, result.Error?.ExitCode);
	}

	public TestContext TestContext { get; set; } = null!;
}
