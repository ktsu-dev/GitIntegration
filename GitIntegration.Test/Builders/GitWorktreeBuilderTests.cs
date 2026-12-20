// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using ktsu.Semantics.Strings;

[TestClass]
public sealed class GitWorktreeBuilderTests
{
	private static readonly string[] GlobalArguments =
	[
		"-C", TestPaths.Root.WeakString,
		"--no-pager",
		"-c", "core.quotepath=false",
		"-c", "color.ui=false",
	];

	private static string[] Expect(params string[] verbArguments) =>
		[.. GlobalArguments, .. verbArguments];

	[TestMethod]
	public void BuildsTheWorktreeListVector()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeListBuilder builder = new(runner, TestPaths.Root);

		IReadOnlyList<string> arguments = builder.BuildArguments();

		CollectionAssert.AreEqual(Expect("worktree", "list", "--porcelain", "-z"), arguments.ToArray());
	}

	[TestMethod]
	public async Task ListsNulTerminatedOnAGitThatSupportsItAsync()
	{
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "git version 2.36.0\n")
			.Then(standardOutput: $"worktree {TestPaths.Root.WeakString}\0branch refs/heads/main\0locked a\nb\0\0");
		GitWorktreeListBuilder builder = new(runner, TestPaths.Root);

		IReadOnlyList<GitWorktree> worktrees = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		CollectionAssert.AreEqual(Expect("worktree", "list", "--porcelain", "-z"), runner.Invocations[1].ToArray());
		Assert.AreEqual(1, worktrees.Count);
		Assert.AreEqual("a\nb", worktrees[0].LockReason);
	}

	[TestMethod]
	public async Task ListsNewlineTerminatedBelowGit236Async()
	{
		// worktree list -z arrived in 2.36. An older git gets the newline form, with its reasons
		// decoded from git's C quoting.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardOutput: "git version 2.35.1\n")
			.Then(standardOutput: $"worktree {TestPaths.Root.WeakString}\nbranch refs/heads/main\nlocked \"a\\nb\"\n\n");
		GitWorktreeListBuilder builder = new(runner, TestPaths.Root);

		IReadOnlyList<GitWorktree> worktrees = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		CollectionAssert.AreEqual(Expect("worktree", "list", "--porcelain"), runner.Invocations[1].ToArray());
		Assert.AreEqual(1, worktrees.Count);
		Assert.AreEqual("a\nb", worktrees[0].LockReason);
	}

	[TestMethod]
	public void DetachesWhenNeitherAModeNorACommitIshIsChosen()
	{
		// Bare `git worktree add <path>` creates a branch named after the folder, or checks out an
		// existing one of that name, so the builder detaches at HEAD instead.
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);

		CollectionAssert.AreEqual(
			Expect("worktree", "add", "--detach", "--end-of-options", TestPaths.Worktree.WeakString),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void PutsACheckedOutBranchInTheCommitIshOperand()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.CheckingOut("feature".As<GitBranchName>());

		CollectionAssert.AreEqual(
			Expect("worktree", "add", "--end-of-options", TestPaths.Worktree.WeakString, "feature"),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	[DataRow("-D")]
	[DataRow("--edit-description")]
	public void RefusesADashLeadingNewBranchName(string name)
	{
		// worktree add runs "git branch <name> <commit-ish>" itself with no marker, so "-D" would
		// delete the branch named by the commit-ish. GitBranchName allows the dash because git
		// reports such names (ktsu-dev/GitIntegration#327), so the builder refuses it.
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		GitBranchName branch = name.As<GitBranchName>();

		Assert.ThrowsExactly<ArgumentException>(() => builder.CreatingBranch(branch));
		Assert.ThrowsExactly<ArgumentException>(() => builder.CreatingOrResettingBranch(branch));
	}

	[TestMethod]
	public void EmitsTheCreateBranchOptionBeforeThePath()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.CreatingBranch("feature".As<GitBranchName>());

		CollectionAssert.AreEqual(
			Expect("worktree", "add", "-b", "feature", "--end-of-options", TestPaths.Worktree.WeakString),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void EmitsTheResettingCreateBranchOption()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.CreatingOrResettingBranch("feature".As<GitBranchName>());

		CollectionAssert.AreEqual(
			Expect("worktree", "add", "-B", "feature", "--end-of-options", TestPaths.Worktree.WeakString),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void CombinesBranchCreationWithAStartPoint()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.CreatingBranch("feature".As<GitBranchName>()).From("origin/main".As<GitRefName>());

		CollectionAssert.AreEqual(
			Expect("worktree", "add", "-b", "feature", "--end-of-options", TestPaths.Worktree.WeakString, "origin/main"),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void CombinesDetachmentWithACommitIsh()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.Detached().From("v1.2.0".As<GitRefName>());

		CollectionAssert.AreEqual(
			Expect("worktree", "add", "--detach", "--end-of-options", TestPaths.Worktree.WeakString, "v1.2.0"),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void TheLastModeSelectionWins()
	{
		// The four modes are one field, resolved rather than accumulated, matching how
		// IGitBranchListBuilder's LocalOnly and RemoteOnly already replace each other. A vector
		// carrying both -b and --detach is one git rejects.
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.CreatingBranch("feature".As<GitBranchName>()).Detached();

		string[] arguments = [.. builder.BuildArguments()];

		CollectionAssert.Contains(arguments, "--detach");
		CollectionAssert.DoesNotContain(arguments, "-b");
		CollectionAssert.DoesNotContain(arguments, "feature");
	}

	[TestMethod]
	public void CreatingABranchAfterDetachedDropsTheDetach()
	{
		// The reverse of TheLastModeSelectionWins: a later CreatingBranch must not leave --detach
		// behind beside -b.
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.Detached().CreatingBranch("feature".As<GitBranchName>());

		string[] arguments = [.. builder.BuildArguments()];

		CollectionAssert.DoesNotContain(arguments, "--detach");
		CollectionAssert.Contains(arguments, "-b");
		Assert.AreEqual("feature", arguments[Array.IndexOf(arguments, "-b") + 1]);
	}

	[TestMethod]
	public void ResettingABranchAfterCreatingOneReplacesTheFlagAndName()
	{
		// -b and -B are two modes of one field, so the second call replaces the first's flag and its
		// branch name rather than emitting both.
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.CreatingBranch("first".As<GitBranchName>())
			.CreatingOrResettingBranch("second".As<GitBranchName>());

		string[] arguments = [.. builder.BuildArguments()];

		CollectionAssert.DoesNotContain(arguments, "-b");
		CollectionAssert.DoesNotContain(arguments, "first");
		CollectionAssert.DoesNotContain(arguments, "--detach");
		CollectionAssert.Contains(arguments, "-B");
		Assert.AreEqual("second", arguments[Array.IndexOf(arguments, "-B") + 1]);
	}

	[TestMethod]
	public void TheLastCommitIshSelectionWins()
	{
		// CheckingOut and From write the same operand slot, so the same resolution applies.
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.CheckingOut("feature".As<GitBranchName>()).From("v1.2.0".As<GitRefName>());

		string[] arguments = [.. builder.BuildArguments()];

		CollectionAssert.Contains(arguments, "v1.2.0");
		CollectionAssert.DoesNotContain(arguments, "feature");
	}

	[TestMethod]
	public void EmitsForceAndNoCheckout()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.Force().WithoutCheckout();

		CollectionAssert.AreEqual(
			Expect("worktree", "add", "--force", "--no-checkout", "--detach", "--end-of-options", TestPaths.Worktree.WeakString),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public async Task ExecuteReportsTheArgumentVectorOnSuccessAsync()
	{
		// git worktree add writes its confirmation to standard error, not a form this library parses,
		// so the result carries the vector rather than a parse of that text.
		RecordingGitProcessRunner runner = new() { StandardError = "Preparing worktree (new branch 'feature')\n" };
		GitWorktreeAddBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);

		GitCompleted completed = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		CollectionAssert.AreEqual(builder.BuildArguments().ToArray(), completed.Arguments.ToArray());
	}

	[TestMethod]
	public void BuildsTheWorktreeRemoveVector()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeRemoveBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);

		CollectionAssert.AreEqual(
			Expect("worktree", "remove", "--end-of-options", TestPaths.Worktree.WeakString),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void EmitsForceOnRemoveBeforeThePath()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeRemoveBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.Force();

		CollectionAssert.AreEqual(
			Expect("worktree", "remove", "--force", "--end-of-options", TestPaths.Worktree.WeakString),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void EmitsForceTwiceOnRemoveIncludingLocked()
	{
		// git removes a locked worktree only when --force is given twice (ktsu-dev/GitIntegration#174).
		RecordingGitProcessRunner runner = new();
		GitWorktreeRemoveBuilder builder = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = builder.IncludingLocked();

		CollectionAssert.AreEqual(
			Expect("worktree", "remove", "--force", "--force", "--end-of-options", TestPaths.Worktree.WeakString),
			builder.BuildArguments().ToArray());
	}

	[TestMethod]
	public void EmitsForceTwiceOnRemoveIncludingLockedWhateverTheOrderWithForce()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreeRemoveBuilder forceFirst = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = forceFirst.Force().IncludingLocked();
		GitWorktreeRemoveBuilder lockedFirst = new(runner, TestPaths.Root, TestPaths.Worktree);
		_ = lockedFirst.IncludingLocked().Force();

		string[] expected = Expect("worktree", "remove", "--force", "--force", "--end-of-options", TestPaths.Worktree.WeakString);
		CollectionAssert.AreEqual(expected, forceFirst.BuildArguments().ToArray());
		CollectionAssert.AreEqual(expected, lockedFirst.BuildArguments().ToArray());
	}

	[TestMethod]
	public void BuildsTheWorktreePruneVector()
	{
		RecordingGitProcessRunner runner = new();
		GitWorktreePruneBuilder builder = new(runner, TestPaths.Root);

		CollectionAssert.AreEqual(
			Expect("worktree", "prune"),
			builder.BuildArguments().ToArray());
	}

	public TestContext TestContext { get; set; } = null!;
}
