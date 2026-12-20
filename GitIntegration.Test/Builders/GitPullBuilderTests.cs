// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Threading.Tasks;

using ktsu.Semantics.Strings;

[TestClass]
public class GitPullBuilderTests
{
	private const string ConflictOutput =
		"Auto-merging c.txt\n" +
		"CONFLICT (content): Merge conflict in c.txt\n" +
		"Automatic merge failed; fix conflicts and then commit the result.\n";

	[TestMethod]
	[DataRow("-foo")]
	[DataRow("--upload-pack=touch pwned")]
	public void RefusesADashLeadingRemote(string name)
	{
		// git pull runs "git fetch --update-head-ok <remote>" itself with no --end-of-options, so a remote of
		// --upload-pack=... would run a command. GitRemoteName allows the dash because git reports
		// such names (ktsu-dev/GitIntegration#327), so the builder refuses it.
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		Assert.ThrowsExactly<ArgumentException>(() => builder.FromRemote(name.As<GitRemoteName>()));
	}

	[TestMethod]
	public void BuildsTheDefaultPullVector()
	{
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		string[] expectedArguments =
		[
			"-C", TestPaths.Root.WeakString,
			"--no-pager",
			"-c", "core.quotepath=false",
			"-c", "color.ui=false",
			"-c", "rebase.backend=merge",
			"pull",
		];
		CollectionAssert.AreEqual(expectedArguments, builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void MapsTheOptionFlags()
	{
		RecordingGitProcessRunner runner = new();

		GitPullBuilder ffOnly = new(runner, TestPaths.Root);
		_ = ffOnly.FastForwardOnly();
		CollectionAssert.Contains(ffOnly.BuildArguments().ToArray(), "--ff-only");

		GitPullBuilder rebase = new(runner, TestPaths.Root);
		_ = rebase.Rebase();
		CollectionAssert.Contains(rebase.BuildArguments().ToArray(), "--rebase");

		GitPullBuilder prune = new(runner, TestPaths.Root);
		_ = prune.Prune();
		CollectionAssert.Contains(prune.BuildArguments().ToArray(), "--prune");
	}

	[TestMethod]
	public void RejectsAskingForBothFastForwardOnlyAndRebase()
	{
		// git accepts both and lets one win silently. Since they mean opposite things about
		// history — refuse to merge, versus rewrite to avoid merging — a caller who asked for both
		// has a bug, and reporting it beats guessing which they meant.
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		_ = builder.FastForwardOnly().Rebase();

		Assert.ThrowsExactly<InvalidOperationException>(() => _ = builder.BuildArguments());
	}

	[TestMethod]
	public void MergeEmitsNoRebaseThenFfImmediatelyAfterThePullVerb()
	{
		// --ff overrides a host's merge.ff=only (or merge.ff=false), which --no-rebase alone leaves
		// in force for the merge pull runs.
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		_ = builder.Merge();

		string[] expectedArguments =
		[
			"-C", TestPaths.Root.WeakString,
			"--no-pager",
			"-c", "core.quotepath=false",
			"-c", "color.ui=false",
			"-c", "rebase.backend=merge",
			"pull",
			"--no-rebase",
			"--ff",
		];
		CollectionAssert.AreEqual(expectedArguments, builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void RejectsAskingForBothRebaseAndMerge()
	{
		// Opposite values of the same reconciliation switch, and git accepts both at parse time and
		// lets one silently win — exactly the trap FastForwardOnly and Rebase share.
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		_ = builder.Rebase().Merge();

		Assert.ThrowsExactly<InvalidOperationException>(() => _ = builder.BuildArguments());
	}

	[TestMethod]
	public void MergeAndFastForwardOnlyAreCompatibleAndBothEmitted()
	{
		// git pull --no-rebase --ff-only is coherent: reconcile by merging, but only accept a
		// fast-forward. Asserted as the exact vector, not merely that the call did not throw, so a
		// regression that silently dropped one flag — or reordered the two — would still fail this
		// test.
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		_ = builder.Merge().FastForwardOnly();

		// No --ff here: git takes the last of --ff/--ff-only, so emitting it would quietly undo
		// FastForwardOnly.

		string[] expectedArguments =
		[
			"-C", TestPaths.Root.WeakString,
			"--no-pager",
			"-c", "core.quotepath=false",
			"-c", "color.ui=false",
			"-c", "rebase.backend=merge",
			"pull",
			"--ff-only",
			"--no-rebase",
		];
		CollectionAssert.AreEqual(expectedArguments, builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void PutsTheRemoteAndBranchBehindTheMarkerInOrder()
	{
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		_ = builder.FromRemote("origin".As<GitRemoteName>()).WithBranch("main".As<GitBranchName>());

		string[] arguments = [.. builder.BuildArguments()];
		int marker = Array.IndexOf(arguments, "--end-of-options");

		Assert.AreEqual("origin", arguments[marker + 1]);
		Assert.AreEqual("refs/heads/main", arguments[marker + 2]);
	}

	[TestMethod]
	public void RejectsABranchWithoutARemote()
	{
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		_ = builder.WithBranch("main".As<GitBranchName>());

		Assert.ThrowsExactly<InvalidOperationException>(() => _ = builder.BuildArguments());
	}

	[TestMethod]
	public void RejectsNullArguments()
	{
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		Assert.ThrowsExactly<ArgumentNullException>(() => _ = builder.FromRemote(null!));
		Assert.ThrowsExactly<ArgumentNullException>(() => _ = builder.WithBranch(null!));
		Assert.ThrowsExactly<ArgumentNullException>(() => _ = builder.ReportingProgress(null!));
	}

	[TestMethod]
	public async Task ExecuteSucceedsOnACleanPullAsync()
	{
		RecordingGitProcessRunner runner = new()
		{
			StandardOutput = "Updating 4bafe6a..0631bf6\nFast-forward\n c.txt | 1 +\n",
		};
		GitPullBuilder builder = new(runner, TestPaths.Root);

		GitCompleted completed = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		CollectionAssert.AreEqual(builder.BuildArguments().ToArray(), completed.Arguments.ToArray());
	}

	[TestMethod]
	public async Task ThrowsConflictWhenTheMergeLeavesConflictsAsync()
	{
		// Captured from git 2.50: the conflict is reported on STANDARD OUTPUT with exit 128, so the
		// base classifier — which reads standard error — cannot see it.
		RecordingGitProcessRunner runner = new()
		{
			ExitCode = 128,
			StandardOutput = ConflictOutput,
			StandardError = "From C:/dev/origin\n * branch main -> FETCH_HEAD\n",
		};
		GitPullBuilder builder = new(runner, TestPaths.Root);

		GitPullConflictException exception = await Assert.ThrowsExactlyAsync<GitPullConflictException>(
			async () => await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.AreEqual(128, exception.ExitCode);
		StringAssert.Contains(exception.Message, "c.txt");
		Assert.AreEqual(GitPullConflictKind.Merge, exception.Kind);
	}

	[TestMethod]
	public async Task RecognizesARebaseConflictTooAsync()
	{
		// A rebase reports its conflicts with different prose but the same "CONFLICT" marker, and
		// leaves the repository mid-rebase rather than mid-merge. Both are conflicts to a caller.
		RecordingGitProcessRunner runner = new()
		{
			ExitCode = 1,
			StandardOutput = "CONFLICT (content): Merge conflict in c.txt\n",
			StandardError = "error: could not apply 0631bf6... mine\n",
		};
		GitPullBuilder builder = new(runner, TestPaths.Root);

		GitPullConflictException exception = await Assert.ThrowsExactlyAsync<GitPullConflictException>(
			async () => await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.AreEqual(GitPullConflictKind.Rebase, exception.Kind);
		StringAssert.Contains(exception.Message, "mid-rebase");
	}

	[TestMethod]
	public async Task AnOrdinaryPullFailureStaysAGenericCommandExceptionAsync()
	{
		RecordingGitProcessRunner runner = new()
		{
			ExitCode = 128,
			StandardError = "fatal: 'nosuch' does not appear to be a git repository\n",
		};
		GitPullBuilder builder = new(runner, TestPaths.Root);

		await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false))
			.ConfigureAwait(false);
	}

	[TestMethod]
	public async Task TryExecuteReportsAConflictWithItsDiagnosticTextAsync()
	{
		// The conflict text is on standard output, so an error built only from standard error would
		// carry the fetch progress and nothing about the conflict.
		RecordingGitProcessRunner runner = new()
		{
			ExitCode = 128,
			StandardOutput = ConflictOutput,
			StandardError = string.Empty,
		};
		GitPullBuilder builder = new(runner, TestPaths.Root);

		GitResult<GitCompleted> result =
			await builder.TryExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(result.Success);
		StringAssert.Contains(result.Error?.StandardError ?? string.Empty, "CONFLICT");
	}

	[TestMethod]
	public async Task TryExecuteJoinsStandardErrorAndStandardOutputWithASingleNewlineAsync()
	{
		// The join itself is what the correction was about: two present parts must land separated
		// by exactly one newline, not concatenated raw. Asserting only that both substrings appear
		// would still pass if the join regressed to plain concatenation, so this checks the exact
		// joined string instead.
		const string FetchProgress = "From C:/dev/origin\n * branch main -> FETCH_HEAD\n";
		RecordingGitProcessRunner runner = new()
		{
			ExitCode = 128,
			StandardOutput = ConflictOutput,
			StandardError = FetchProgress,
		};
		GitPullBuilder builder = new(runner, TestPaths.Root);

		GitResult<GitCompleted> result =
			await builder.TryExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		string expected = "From C:/dev/origin\n * branch main -> FETCH_HEAD" + "\n" + ConflictOutput;
		Assert.AreEqual(expected, result.Error?.StandardError);
	}

	[TestMethod]
	public async Task TryExecuteReportsStandardErrorAloneWithNoTrailingNewlineAsync()
	{
		// The common plain failure: standard output is empty, so joining unconditionally would leave
		// a trailing blank line after the trimmed standard error, defeating the trim's own purpose.
		RecordingGitProcessRunner runner = new()
		{
			ExitCode = 128,
			StandardOutput = string.Empty,
			StandardError = "fatal: 'nosuch' does not appear to be a git repository\n",
		};
		GitPullBuilder builder = new(runner, TestPaths.Root);

		GitResult<GitCompleted> result =
			await builder.TryExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.AreEqual(
			"fatal: 'nosuch' does not appear to be a git repository",
			result.Error?.StandardError);
	}

	[TestMethod]
	public async Task ExecuteReportsANonConflictFailureExplainedOnStandardOutputAsync()
	{
		// The two entry points must describe the identical failure identically. This one is not a
		// conflict, so CreateException hands it to the base implementation — which used to build its
		// message from standard error alone and produced "git exited with code 1: " with nothing
		// after the colon, while TryExecuteAsync returned the real explanation.
		const string Explanation = "You have divergent branches and need to specify how to reconcile them.\n";
		RecordingGitProcessRunner runner = new()
		{
			ExitCode = 128,
			StandardOutput = Explanation,
			StandardError = string.Empty,
		};
		GitPullBuilder builder = new(runner, TestPaths.Root);

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false))
			.ConfigureAwait(false);

		StringAssert.Contains(exception.Message, "divergent branches");
		StringAssert.Contains(exception.StandardError, "divergent branches");
	}

	[TestMethod]
	public async Task ExecuteAndTryExecuteReportTheSameDiagnosticForTheSameFailureAsync()
	{
		// The point of routing both entry points through one seam: they cannot drift. Asserting the
		// two texts against each other pins that directly, rather than pinning each against a
		// literal that a future change could update in one place only.
		const string FetchProgress = "From /srv/origin\n * branch main -> FETCH_HEAD\n";
		const string Explanation = "error: Your local changes would be overwritten by merge.\n";

		RecordingGitProcessRunner throwingRunner = new()
		{
			ExitCode = 1,
			StandardOutput = Explanation,
			StandardError = FetchProgress,
		};
		GitPullBuilder throwing = new(throwingRunner, TestPaths.Root);

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await throwing.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false))
			.ConfigureAwait(false);

		RecordingGitProcessRunner resultRunner = new()
		{
			ExitCode = 1,
			StandardOutput = Explanation,
			StandardError = FetchProgress,
		};
		GitPullBuilder returning = new(resultRunner, TestPaths.Root);

		GitResult<GitCompleted> result =
			await returning.TryExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.AreEqual(result.Error?.StandardError, exception.StandardError);
	}

	[TestMethod]
	public async Task ForwardsProgressToTheRequestAsync()
	{
		// A pull writes its fetch phase's transfer progress to standard error as it runs, so the
		// sink has to reach the request rather than being accepted and dropped.
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);
		Progress<string> progress = new(static _ => { });

		_ = builder.ReportingProgress(progress);
		_ = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsNotNull(runner.LastRequest);
		Assert.AreSame(progress, runner.LastRequest.Progress);
	}

	public TestContext TestContext { get; set; } = null!;

	[TestMethod]
	public void PassesProgressOnlyWhenASinkIsAttached()
	{
		// git writes transfer progress to a redirected standard error only when asked (issue #154),
		// and the flag stays off without a sink so a failure's diagnostic stays short.
		RecordingGitProcessRunner runner = new();
		GitPullBuilder builder = new(runner, TestPaths.Root);

		CollectionAssert.DoesNotContain(builder.BuildArguments().ToArray(), "--progress");

		_ = builder.ReportingProgress(new Progress<string>(static _ => { }));

		CollectionAssert.Contains(builder.BuildArguments().ToArray(), "--progress");
	}
}
