// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

/// <summary>
/// Exercises fetch, pull, and push against a real git binary and a real remote.
/// </summary>
/// <remarks>
/// The remote is a bare repository on the local filesystem, which git treats exactly like any other
/// remote. That gives real push negotiation and real rejection behavior with no network and no
/// credentials — the two things that would make these tests flaky or unrunnable in CI.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class GitRemoteSyncTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();
	private static readonly GitRemoteName Origin = "origin".As<GitRemoteName>();
	private static readonly GitBranchName Main = "main".As<GitBranchName>();

	/// <summary>Creates a bare repository that can stand in for a remote.</summary>
	private static async Task<AbsoluteDirectoryPath> CreateBareRemoteAsync(
		TemporaryRepository temporary,
		CancellationToken cancellationToken)
	{
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.Bare()
			.WithInitialBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(init.AlreadyExisted);

		// LocalPath is nullable on GitRepository because a repository a hosting provider enumerated
		// has none. One that Init produced always does — it is the path Init was given — so this
		// asserts rather than propagating the nullability into every caller of this helper.
		Assert.IsNotNull(init.Repository.LocalPath);

		return init.Repository.LocalPath;
	}

	/// <summary>
	/// Creates a working repository with a deterministic identity, wired to a remote.
	/// </summary>
	private static async Task<GitRepository> CreateWorkingCopyAsync(
		TemporaryRepository temporary,
		AbsoluteDirectoryPath remote,
		CancellationToken cancellationToken)
	{
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.WithInitialBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository repository = init.Repository;

		await IntegrationGitFixture.ConfigureIdentityAsync(repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		_ = await repository
			.AddRemote(Origin, remote.WeakString.As<GitRepositoryRemotePath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		return repository;
	}

	private static async Task<GitCommit> CommitFileAsync(
		GitRepository repository,
		TemporaryRepository temporary,
		string name,
		string contents,
		string message,
		CancellationToken cancellationToken)
	{
		temporary.WriteFile(name, contents);

		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		return await repository
			.Commit(message.As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	[TestMethod]
	public async Task ReportsOnlyTheCommitsNoRemoteHasAsync()
	{
		// The query this pair of options exists for, run against a real bare remote so the answer is
		// git's rather than this library's idea of it. The argument-order tests pin the vector; this
		// pins that the vector means what it is meant to mean — and it is the test that would fail if
		// the closing --not were dropped, since the revision would then fall inside the negation.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "pushed", cancellationToken).ConfigureAwait(false);

		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.SettingUpstream()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Everything is on the remote, so nothing is at stake yet.
		IReadOnlyList<GitCommit> beforeLocalWork = await repository.Log()
			.IncludingAllRefs()
			.ExcludingRemoteTrackingRefs()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(0, beforeLocalWork.Count);

		GitCommit unpushed = await CommitFileAsync(
			repository, workingDirectory, "b.txt", "two\n", "unpushed", cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> afterLocalWork = await repository.Log()
			.IncludingAllRefs()
			.ExcludingRemoteTrackingRefs()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Exactly the one commit the remote has never seen — not the whole history, and not nothing.
		Assert.AreEqual(1, afterLocalWork.Count);
		Assert.AreEqual(unpushed.Sha, afterLocalWork[0].Sha);
	}

	[TestMethod]
	public async Task TreatsPrefetchedCommitsAsAlreadyOnTheRemoteAsync()
	{
		// git maintenance's prefetch task and Scalar fetch into refs/prefetch/remotes/<remote>/*
		// without moving origin/main. --all includes that namespace and --remotes does not, so a
		// commit that came from the remote used to be reported as work that exists nowhere else
		// (ktsu-dev/GitIntegration#254). A commit on a local branch or a detached HEAD still is.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "pushed", cancellationToken).ConfigureAwait(false);

		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.SettingUpstream()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Stand in for a prefetch: a commit reachable only from refs/prefetch/remotes/origin/main, with
		// main and origin/main left where they were.
		_ = await CommitFileAsync(repository, workingDirectory, "b.txt", "two\n", "remote-new", cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "update-ref", "refs/prefetch/remotes/origin/main", "HEAD")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "reset", "--hard", "HEAD~1")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> prefetchedOnly = await repository.Log()
			.IncludingAllRefs()
			.ExcludingRemoteTrackingRefs()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(0, prefetchedOnly.Count);

		GitCommit onBranch = await CommitFileAsync(
			repository, workingDirectory, "c.txt", "three\n", "local", cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "checkout", "--detach")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit detached = await CommitFileAsync(
			repository, workingDirectory, "d.txt", "four\n", "detached", cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> localWork = await repository.Log()
			.IncludingAllRefs()
			.ExcludingRemoteTrackingRefs()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		CollectionAssert.AreEquivalent(
			new[] { onBranch.Sha, detached.Sha },
			localWork.Select(static commit => commit.Sha).ToArray());
	}

	[TestMethod]
	public async Task NarrowsTheUnpushedQueryToARevisionWithoutNegatingItAsync()
	{
		// Combining ExcludingRemoteTrackingRefs with ForRevision is the case the closing --not
		// protects. Without it git would read "--not --remotes <revision>" as asking for commits in
		// neither, and answer zero — which looks exactly like a correct "nothing unpushed".
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "pushed", cancellationToken).ConfigureAwait(false);

		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.SettingUpstream()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitCommit unpushed = await CommitFileAsync(
			repository, workingDirectory, "b.txt", "two\n", "unpushed", cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> commits = await repository.Log()
			.ExcludingRemoteTrackingRefs()
			.ForRevision("HEAD".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, commits.Count);
		Assert.AreEqual(unpushed.Sha, commits[0].Sha);
	}

	[TestMethod]
	public async Task ReportsUnpushedCommitsFromHeadWithoutARevisionAsync()
	{
		// The bare call is the natural "what have I not pushed?" query. --remotes counts as revision
		// input, so unless HEAD is named git lists nothing, which reads as "nothing unpushed".
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "pushed", cancellationToken).ConfigureAwait(false);

		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.SettingUpstream()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitCommit unpushed = await CommitFileAsync(
			repository, workingDirectory, "b.txt", "two\n", "unpushed", cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> commits = await repository.Log()
			.ExcludingRemoteTrackingRefs()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, commits.Count);
		Assert.AreEqual(unpushed.Sha, commits[0].Sha);
	}

	[TestMethod]
	public async Task ReportsEveryCommitAsUnpushedWithoutAnyRemoteAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository workingDirectory = new();

		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(workingDirectory.Root)
			.WithInitialBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitRepository repository = init.Repository;

		await IntegrationGitFixture.ConfigureIdentityAsync(repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		GitCommit first = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "first", cancellationToken).ConfigureAwait(false);
		GitCommit second = await CommitFileAsync(repository, workingDirectory, "b.txt", "two\n", "second", cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> commits = await repository.Log()
			.ExcludingRemoteTrackingRefs()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(2, commits.Count);
		Assert.AreEqual(second.Sha, commits[0].Sha);
		Assert.AreEqual(first.Sha, commits[1].Sha);
	}

	[TestMethod]
	public async Task CountsCommitsAndDivergenceAgainstARealRemoteAsync()
	{
		// Runs both rev-list builders against a real repository, so the ahead/behind mapping is
		// checked against git's actual output rather than against a scripted string. Divergence is
		// also cross-checked against GitStatus, which answers the same question by a different route
		// — if the two disagree, one of them is reading git backwards.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);

		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.SettingUpstream()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(repository, workingDirectory, "b.txt", "two\n", "c2", cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(repository, workingDirectory, "c.txt", "three\n", "c3", cancellationToken).ConfigureAwait(false);

		int total = await repository.RevList("HEAD".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(3, total);

		// A range counts only what the right side has and the left does not.
		int unpushed = await repository.RevList("origin/main..HEAD".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(2, unpushed);

		// A pathspec narrows the count to commits touching that path.
		int touchingB = await repository.RevList("HEAD".As<GitRefName>())
			.ForPath("b.txt".As<RelativeFilePath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(1, touchingB);

		GitDivergence divergence = await repository
			.Divergence("origin/main".As<GitRefName>(), "HEAD".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(2, divergence.Ahead);
		Assert.AreEqual(0, divergence.Behind);
		Assert.IsFalse(divergence.IsInSync);

		// The same numbers GitStatus reports for HEAD against its configured upstream. Reversing the
		// left/right mapping would make these disagree.
		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(status.Ahead, divergence.Ahead);
		Assert.AreEqual(status.Behind, divergence.Behind);
	}

	[TestMethod]
	public async Task PushCreatesTheBranchOnTheRemoteAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();
		using TemporaryRepository readerDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		GitCommit committed = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);

		GitPushResult result = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.SettingUpstream()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(result.HasRejections);
		Assert.AreEqual(1, result.Updates.Count);
		Assert.AreEqual(GitRefUpdateKind.Created, result.Updates[0].Kind);
		Assert.AreEqual("refs/heads/main".As<GitRefName>(), result.Updates[0].Reference);

		// Independent confirmation, following FetchReportsTheUpdatedRemoteTrackingBranchAsync and
		// PullBringsTheOtherRepositorysCommitAcrossAsync: a second repository reads the branch back
		// out of the bare remote rather than trusting push's own parsed porcelain output alone.
		GitRepository reader = await CreateWorkingCopyAsync(readerDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await reader.Pull().FromRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> history = await reader.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, history.Count);
		Assert.AreEqual(committed.Sha, history[0].Sha);
	}

	[TestMethod]
	public async Task PushingTwiceReportsUpToDateAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();
		using TemporaryRepository readerDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		GitCommit committed = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);
		_ = await repository.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitPushResult second = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(GitRefUpdateKind.UpToDate, second.Updates[0].Kind);

		// Independent confirmation that the remote actually holds the branch and its commit, not
		// only that the second push reported it as up to date.
		GitRepository reader = await CreateWorkingCopyAsync(readerDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await reader.Pull().FromRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> history = await reader.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, history.Count);
		Assert.AreEqual(committed.Sha, history[0].Sha);
	}

	[TestMethod]
	public async Task ARejectedPushThrowsAndCarriesTheDetailAsync()
	{
		// The behavior the whole push design exists for: git exits non-zero and still reports
		// exactly which reference it refused and why.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);

		GitRepository first = await CreateWorkingCopyAsync(firstDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(first, firstDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);
		_ = await first.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// A second repository — created independently and pulling before it commits — advances the
		// remote, so the first repository's next push is behind.
		GitRepository second = await CreateWorkingCopyAsync(secondDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await second.Pull().FromRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(second, secondDirectory, "b.txt", "two\n", "c2", cancellationToken).ConfigureAwait(false);
		_ = await second.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(first, firstDirectory, "c.txt", "three\n", "c3", cancellationToken).ConfigureAwait(false);

		GitPushRejectedException exception = await Assert.ThrowsExactlyAsync<GitPushRejectedException>(
			async () => await first.Push().ToRemote(Origin).WithBranch(Main)
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.IsNotNull(exception.Result);
		Assert.IsTrue(exception.Result.HasRejections);
		StringAssert.Contains(exception.Result.Updates[0].Summary, "rejected");
	}

	[TestMethod]
	public async Task TryPushReturnsTheRejectionAsAValueAsync()
	{
		// The deliberate divergence between the two entry points, exercised against real git.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);

		GitRepository first = await CreateWorkingCopyAsync(firstDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(first, firstDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);
		_ = await first.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository second = await CreateWorkingCopyAsync(secondDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await second.Pull().FromRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(second, secondDirectory, "b.txt", "two\n", "c2", cancellationToken).ConfigureAwait(false);
		_ = await second.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(first, firstDirectory, "c.txt", "three\n", "c3", cancellationToken).ConfigureAwait(false);

		GitResult<GitPushResult> result = await first.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(result.Success);
		Assert.IsNotNull(result.Value);
		Assert.IsTrue(result.Value.HasRejections);
	}

	[TestMethod]
	public async Task FetchReportsTheUpdatedRemoteTrackingBranchAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);

		GitRepository first = await CreateWorkingCopyAsync(firstDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(first, firstDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);
		_ = await first.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository second = await CreateWorkingCopyAsync(secondDirectory, remote, cancellationToken).ConfigureAwait(false);

		GitFetchResult fetched = await second.Fetch()
			.FromRemote(Origin)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// The itemised account is only available on git 2.41 and above. Below that the fetch still
		// worked, so assert the reference landed either way and the detail only when it is offered.
		if (fetched.DetailAvailable)
		{
			Assert.AreEqual(1, fetched.Updates.Count);
			Assert.AreEqual("refs/remotes/origin/main".As<GitRefName>(), fetched.Updates[0].Reference);
		}

		IReadOnlyList<GitBranch> branches =
			await second.Branches().RemoteOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, branches.Count);
		Assert.IsTrue(branches[0].IsRemote);
	}

	[TestMethod]
	public async Task FetchWithRecursionExplicitlyOffStillReportsTheUpdatesAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);

		GitRepository first = await CreateWorkingCopyAsync(firstDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(first, firstDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);
		_ = await first.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository second = await CreateWorkingCopyAsync(secondDirectory, remote, cancellationToken).ConfigureAwait(false);

		// The real git has to accept --porcelain alongside --recurse-submodules=no, or this throws.
		GitFetchResult fetched = await second.Fetch()
			.FromRemote(Origin)
			.RecursingSubmodules(GitSubmoduleRecursion.No)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitVersion version = await IntegrationGitFixture.CreateClient().GetVersionAsync(cancellationToken).ConfigureAwait(false);

		// Only the version threshold may take the detail away here; the explicit "no" must not.
		Assert.AreEqual(version.AtLeast(2, 41), fetched.DetailAvailable);

		if (fetched.DetailAvailable)
		{
			Assert.AreEqual(1, fetched.Updates.Count);
			Assert.AreEqual("refs/remotes/origin/main".As<GitRefName>(), fetched.Updates[0].Reference);
		}
	}

	/// <summary>
	/// Makes a clone whose tag <c>v1</c> the upstream has since moved, alongside a new commit on
	/// <c>main</c>, so the next tag fetch updates the branch and refuses the tag.
	/// </summary>
	private static async Task<GitRepository> CreateCloneWithAMovedTagAsync(
		TemporaryRepository upstreamDirectory,
		TemporaryRepository cloneDirectory,
		CancellationToken cancellationToken)
	{
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(upstreamDirectory.Root)
			.WithInitialBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitRepository upstream = init.Repository;
		Assert.IsNotNull(upstream.LocalPath);

		await IntegrationGitFixture.ConfigureIdentityAsync(upstream, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		GitTagName tag = "v1".As<GitTagName>();
		_ = await CommitFileAsync(upstream, upstreamDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);
		_ = await upstream.CreateTag(tag).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository clone = await CreateWorkingCopyAsync(cloneDirectory, upstream.LocalPath, cancellationToken).ConfigureAwait(false);
		_ = await clone.Fetch().FromRemote(Origin).WithTags().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(upstream, upstreamDirectory, "b.txt", "two\n", "c2", cancellationToken).ConfigureAwait(false);
		_ = await upstream.CreateTag(tag).Force().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		return clone;
	}

	[TestMethod]
	public async Task AFetchThatRefusesAMovedTagThrowsAndCarriesTheUpdatesThatLandedAsync()
	{
		// git exits 1 with nothing on standard error and reports the refusal only as a porcelain
		// "!" record, so before ktsu-dev/GitIntegration#188 this was "git exited with code 1: ".
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		GitVersion version = await IntegrationGitFixture.CreateClient().GetVersionAsync(cancellationToken).ConfigureAwait(false);
		if (!version.AtLeast(2, 41))
		{
			Assert.Inconclusive("fetch --porcelain needs git 2.41 or later.");
		}

		using TemporaryRepository upstreamDirectory = new();
		using TemporaryRepository cloneDirectory = new();

		GitRepository clone = await CreateCloneWithAMovedTagAsync(upstreamDirectory, cloneDirectory, cancellationToken).ConfigureAwait(false);

		GitFetchRejectedException exception = await Assert.ThrowsExactlyAsync<GitFetchRejectedException>(
			async () => await clone.Fetch().FromRemote(Origin).WithTags()
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.IsNotNull(exception.Result);
		Assert.IsTrue(exception.Result.HasRejections);

		GitRefUpdate branch = exception.Result.Updates.Single(update => update.Reference == "refs/remotes/origin/main".As<GitRefName>());
		GitRefUpdate tag = exception.Result.Updates.Single(update => update.Reference == "refs/tags/v1".As<GitRefName>());
		Assert.IsFalse(branch.IsRejected);
		Assert.AreEqual(GitRefUpdateKind.Rejected, tag.Kind);
	}

	[TestMethod]
	public async Task TryFetchReturnsAMovedTagRefusalAsAValueAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		GitVersion version = await IntegrationGitFixture.CreateClient().GetVersionAsync(cancellationToken).ConfigureAwait(false);
		if (!version.AtLeast(2, 41))
		{
			Assert.Inconclusive("fetch --porcelain needs git 2.41 or later.");
		}

		using TemporaryRepository upstreamDirectory = new();
		using TemporaryRepository cloneDirectory = new();

		GitRepository clone = await CreateCloneWithAMovedTagAsync(upstreamDirectory, cloneDirectory, cancellationToken).ConfigureAwait(false);

		GitResult<GitFetchResult> result = await clone.Fetch()
			.FromRemote(Origin)
			.WithTags()
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(result.Success);
		Assert.IsNotNull(result.Value);
		Assert.IsTrue(result.Value.HasRejections);
		Assert.IsTrue(result.Value.Updates.Any(update => update.Reference == "refs/remotes/origin/main".As<GitRefName>() && !update.IsRejected));
	}

	[TestMethod]
	public async Task FetchingTwiceReportsNothingTheSecondTimeAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);

		GitRepository first = await CreateWorkingCopyAsync(firstDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(first, firstDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);
		_ = await first.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository second = await CreateWorkingCopyAsync(secondDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await second.Fetch().FromRemote(Origin).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitFetchResult again = await second.Fetch()
			.FromRemote(Origin)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(0, again.Updates.Count);

		if (again.DetailAvailable)
		{
			Assert.IsTrue(again.IsUpToDate);
		}
	}

	[TestMethod]
	public async Task PullBringsTheOtherRepositorysCommitAcrossAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);

		GitRepository first = await CreateWorkingCopyAsync(firstDirectory, remote, cancellationToken).ConfigureAwait(false);
		GitCommit committed = await CommitFileAsync(first, firstDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);
		_ = await first.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository second = await CreateWorkingCopyAsync(secondDirectory, remote, cancellationToken).ConfigureAwait(false);

		_ = await second.Pull()
			.FromRemote(Origin)
			.WithBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> history =
			await second.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, history.Count);
		Assert.AreEqual(committed.Sha, history[0].Sha);
	}

	[TestMethod]
	public async Task AConflictingPullThrowsAndLeavesAnUnmergedPathAsync()
	{
		// The one pull outcome with its own type, and the reason it has one: the repository is left
		// mid-merge, and Status() is how a caller finds out what needs attention.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);

		GitRepository first = await CreateWorkingCopyAsync(firstDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(first, firstDirectory, "c.txt", "line1\nline2\n", "base", cancellationToken).ConfigureAwait(false);
		_ = await first.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository second = await CreateWorkingCopyAsync(secondDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await second.Pull().FromRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(second, secondDirectory, "c.txt", "line1\nTHEIRS\n", "theirs", cancellationToken).ConfigureAwait(false);
		_ = await second.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(first, firstDirectory, "c.txt", "line1\nMINE\n", "mine", cancellationToken).ConfigureAwait(false);

		// .Merge() states this pull's own intent rather than leaning on the pull.rebase pinned into
		// each repository's config by CreateWorkingCopyAsync to supply it implicitly — the library
		// expressing what it wants is better than a test reaching around it. The config pin stays
		// regardless: the other pulls in this file must not depend on host state either, and this is
		// simply the one pull that actually diverges to prove it.
		GitPullConflictException exception = await Assert.ThrowsExactlyAsync<GitPullConflictException>(
			async () => await first.Pull().FromRemote(Origin).WithBranch(Main).Merge()
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.AreEqual(GitPullConflictKind.Merge, exception.Kind);

		// The repository is mid-merge, and that state is inspectable through the read-only verbs
		// rather than needing any conflict machinery in this library.
		GitStatus status = await first.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(status.IsClean);
		Assert.IsTrue(status.Entries.Any(entry => entry.IndexState == GitFileState.Unmerged));
	}

	[TestMethod]
	public async Task AConflictingRebasePullReportsARebaseConflictAsync()
	{
		// A rebase conflict leaves the repository mid-rebase on a detached HEAD, where merge --abort
		// fails. The exception must say so rather than describe a merge (#242).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		GitRepository first = await CreateConflictingHistoriesAsync(
			remoteDirectory, firstDirectory, secondDirectory, cancellationToken).ConfigureAwait(false);

		GitPullConflictException exception = await Assert.ThrowsExactlyAsync<GitPullConflictException>(
			async () => await first.Pull().FromRemote(Origin).WithBranch(Main).Rebase()
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.AreEqual(GitPullConflictKind.Rebase, exception.Kind);
		StringAssert.Contains(exception.Message, "mid-rebase");
		Assert.IsTrue(Directory.Exists(Path.Join(firstDirectory.RootPath, ".git", "rebase-merge")));
	}

	[TestMethod]
	public async Task APlainPullFollowingPullRebaseReportsARebaseConflictAsync()
	{
		// Pull() without Merge() or Rebase() sets no mode, so pull.rebase decides, and the caller
		// may not know a rebase ran at all (#242).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		GitRepository first = await CreateConflictingHistoriesAsync(
			remoteDirectory, firstDirectory, secondDirectory, cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(first.ProcessRunner!, first.LocalPath!, "config", "pull.rebase", "true")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitPullConflictException exception = await Assert.ThrowsExactlyAsync<GitPullConflictException>(
			async () => await first.Pull().FromRemote(Origin).WithBranch(Main)
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.AreEqual(GitPullConflictKind.Rebase, exception.Kind);
		Assert.IsTrue(Directory.Exists(Path.Join(firstDirectory.RootPath, ".git", "rebase-merge")));
	}

	[TestMethod]
	public async Task AConflictingRebasePullUnderTheApplyBackendReportsARebaseConflictAsync()
	{
		// rebase.backend=apply stops on a conflict without the sequencer's "could not apply", so
		// the pull pins the merge backend rather than misreport a rebase as a merge (#326).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		GitRepository first = await CreateConflictingHistoriesAsync(
			remoteDirectory, firstDirectory, secondDirectory, cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(first.ProcessRunner!, first.LocalPath!, "config", "rebase.backend", "apply")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitPullConflictException exception = await Assert.ThrowsExactlyAsync<GitPullConflictException>(
			async () => await first.Pull().FromRemote(Origin).WithBranch(Main).Rebase()
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.AreEqual(GitPullConflictKind.Rebase, exception.Kind);
		StringAssert.Contains(exception.Message, "mid-rebase");
		Assert.IsTrue(Directory.Exists(Path.Join(firstDirectory.RootPath, ".git", "rebase-merge")));
	}

	[TestMethod]
	public async Task APlainPullFollowingPullRebaseUnderTheApplyBackendReportsARebaseConflictAsync()
	{
		// The same host setting reaches a plain Pull() when pull.rebase picks a rebase (#326).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		GitRepository first = await CreateConflictingHistoriesAsync(
			remoteDirectory, firstDirectory, secondDirectory, cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(first.ProcessRunner!, first.LocalPath!, "config", "pull.rebase", "true")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(first.ProcessRunner!, first.LocalPath!, "config", "rebase.backend", "apply")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitPullConflictException exception = await Assert.ThrowsExactlyAsync<GitPullConflictException>(
			async () => await first.Pull().FromRemote(Origin).WithBranch(Main)
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);

		Assert.AreEqual(GitPullConflictKind.Rebase, exception.Kind);
		Assert.IsTrue(Directory.Exists(Path.Join(firstDirectory.RootPath, ".git", "rebase-merge")));
	}

	/// <summary>
	/// Builds a remote and two clones whose <c>main</c> branches change the same line, and returns
	/// the first, whose next pull from <c>origin</c> conflicts.
	/// </summary>
	private static async Task<GitRepository> CreateConflictingHistoriesAsync(
		TemporaryRepository remoteDirectory,
		TemporaryRepository firstDirectory,
		TemporaryRepository secondDirectory,
		CancellationToken cancellationToken)
	{
		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);

		GitRepository first = await CreateWorkingCopyAsync(firstDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(first, firstDirectory, "c.txt", "line1\nline2\n", "base", cancellationToken).ConfigureAwait(false);
		_ = await first.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository second = await CreateWorkingCopyAsync(secondDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await second.Pull().FromRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(second, secondDirectory, "c.txt", "line1\nTHEIRS\n", "theirs", cancellationToken).ConfigureAwait(false);
		_ = await second.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(first, firstDirectory, "c.txt", "line1\nMINE\n", "mine", cancellationToken).ConfigureAwait(false);

		return first;
	}

	[TestMethod]
	public async Task MergeReconcilesDivergedBranchesOnAHostWithMergeFfOnlyAsync()
	{
		// Merge() promises a merge commit when one is needed. --no-rebase alone leaves the merge
		// honouring merge.ff, so with merge.ff=only git aborts with "Not possible to fast-forward".
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository firstDirectory = new();
		using TemporaryRepository secondDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);

		GitRepository first = await CreateWorkingCopyAsync(firstDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(first, firstDirectory, "base.txt", "base\n", "base", cancellationToken).ConfigureAwait(false);
		_ = await first.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository second = await CreateWorkingCopyAsync(secondDirectory, remote, cancellationToken).ConfigureAwait(false);
		_ = await second.Pull().FromRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit theirs = await CommitFileAsync(second, secondDirectory, "theirs.txt", "theirs\n", "theirs", cancellationToken).ConfigureAwait(false);
		_ = await second.Push().ToRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitCommit mine = await CommitFileAsync(first, firstDirectory, "mine.txt", "mine\n", "mine", cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(first.ProcessRunner!, first.LocalPath!, "config", "merge.ff", "only")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await first.Pull().FromRemote(Origin).WithBranch(Main).Merge()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> history =
			await first.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// The merge commit on top, with both diverged commits beneath it.
		Assert.AreEqual(4, history.Count);
		Assert.IsTrue(history.Any(commit => commit.Sha == mine.Sha));
		Assert.IsTrue(history.Any(commit => commit.Sha == theirs.Sha));
	}

	[TestMethod]
	public async Task BranchesReportsOnlyTheBranchWhoseUpstreamWasDeletedAsGoneAsync()
	{
		// The cleanup job "delete local branches whose upstream is gone" needs this for every
		// branch, not only the checked-out one Status() describes.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);
		IGitProcessRunner runner = repository.ProcessRunner!;
		GitBranchName side = "side".As<GitBranchName>();
		GitBranchName untracked = "untracked".As<GitBranchName>();

		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "first", cancellationToken).ConfigureAwait(false);
		_ = await repository.CreateBranch(side).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.CreateBranch(untracked).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Push().ToRemote(Origin).WithBranch(Main).SettingUpstream().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Push().ToRemote(Origin).WithBranch(side).SettingUpstream().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> tracking = await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(tracking.Any(branch => branch.IsUpstreamGone));

		// Deleting through the same repository also removes refs/remotes/origin/side, which is
		// what a fetch --prune would do after someone else deleted it.
		_ = await new GitTextBuilder(runner, repository.LocalPath, "push", "origin", "--delete", "side")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> branches = await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitBranch gone = branches.Single(branch => branch.Name == side);
		Assert.AreEqual("origin/side".As<GitBranchName>(), gone.Upstream);
		Assert.IsTrue(gone.IsUpstreamGone);
		Assert.IsFalse(branches.Single(branch => branch.Name == Main).IsUpstreamGone);
		Assert.IsFalse(branches.Single(branch => branch.Name == untracked).IsUpstreamGone);
	}

	[TestMethod]
	public async Task BranchesReportsAnUpstreamThatIsALocalBranchAsPresentAsync()
	{
		// branch.<name>.remote=. makes another local branch the upstream. Its reference is under
		// refs/heads, so it must count as present, and as gone once that branch is deleted.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);
		IGitProcessRunner runner = repository.ProcessRunner!;
		GitBranchName topic = "topic".As<GitBranchName>();
		GitBranchName basis = "basis".As<GitBranchName>();

		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "first", cancellationToken).ConfigureAwait(false);
		_ = await repository.CreateBranch(basis).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(runner, repository.LocalPath, "branch", "--track", "topic", "basis")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> branches = await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitBranch tracking = branches.Single(branch => branch.Name == topic);
		Assert.AreEqual(basis, tracking.Upstream);
		Assert.IsFalse(tracking.IsUpstreamGone);

		_ = await new GitTextBuilder(runner, repository.LocalPath, "branch", "-D", "basis")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> afterDelete = await repository.Branches().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(afterDelete.Single(branch => branch.Name == topic).IsUpstreamGone);
	}

	[TestMethod]
	public async Task StatusReportsAnUpstreamDeletedOnTheRemoteAsGoneAsync()
	{
		// Once the remote branch is deleted, git can no longer count ahead/behind and reports neither,
		// so 0/0 alone would make a branch with an unpushed commit look safe to throw away.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);
		IGitProcessRunner runner = repository.ProcessRunner!;
		GitBranchName feature = "feat".As<GitBranchName>();

		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "first", cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(runner, repository.LocalPath, "checkout", "-b", "feat")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(feature)
			.SettingUpstream()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatus tracking = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(tracking.IsUpstreamGone);

		_ = await CommitFileAsync(repository, workingDirectory, "b.txt", "two\n", "unpushed", cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(runner, repository.LocalPath, "push", "origin", "--delete", "feat")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual("origin/feat".As<GitBranchName>(), status.Upstream);
		Assert.IsTrue(status.IsUpstreamGone);
	}

	[TestMethod]
	public async Task CloneWithDepthFromALocalPathIsShallowAsync()
	{
		// git ignores --depth for a plain local path and exits 0 with a full clone, so before
		// issue #251 WithDepth(1) here quietly copied every commit.
		CancellationToken cancellationToken = TestContext.CancellationToken;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();
		using TemporaryRepository cloneDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one", "first", cancellationToken).ConfigureAwait(false);
		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "two", "second", cancellationToken).ConfigureAwait(false);
		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository clone = await IntegrationGitFixture.CreateClient()
			.Clone(remote.WeakString.As<GitRepositoryRemotePath>(), cloneDirectory.Root)
			.WithDepth(1)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> commits = await clone.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.HasCount(1, commits);
		Assert.IsTrue(File.Exists(Path.Combine(cloneDirectory.Root.WeakString, ".git", "shallow")));
	}

	[TestMethod]
	public async Task CloneAndFetchReportTransferProgressToASinkAsync()
	{
		// git writes "Receiving objects" to a redirected standard error only under --progress, so
		// before issue #154 a sink saw nothing during the network phase. A file:// URL forces the
		// pack transport (a plain path clone hardlinks instead), and more than fetch.unpackLimit's
		// 100 objects keeps the fetch on index-pack, which is what reports "Receiving objects".
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();
		using TemporaryRepository cloneDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		await CommitManyFilesAsync(repository, workingDirectory, "first", cancellationToken).ConfigureAwait(false);
		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.SettingUpstream()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		RecordingProgress cloneProgress = new();
		GitRepository clone = await IntegrationGitFixture.CreateClient()
			.Clone(new Uri(remote.WeakString).AbsoluteUri.As<GitRepositoryRemotePath>(), cloneDirectory.Root)
			.ReportingProgress(cloneProgress)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		StringAssert.Contains(cloneProgress.Text, "Receiving objects");

		await CommitManyFilesAsync(repository, workingDirectory, "second", cancellationToken).ConfigureAwait(false);
		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		RecordingProgress fetchProgress = new();
		_ = await clone.Fetch()
			.ReportingProgress(fetchProgress)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		StringAssert.Contains(fetchProgress.Text, "Receiving objects");
	}

	[TestMethod]
	public async Task ThrowingProgressSinkIsContainedAndTheResultIsParsedInFullAsync()
	{
		// Issue #147: a sink that throws on its first chunk must not fault the verb or cost the
		// parser any output. Each verb gets a fresh sink, which must be entered exactly once: the
		// first chunk throws and reporting to that sink stops.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();
		using TemporaryRepository cloneDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		await CommitManyFilesAsync(repository, workingDirectory, "first", cancellationToken).ConfigureAwait(false);

		ThrowingProgress pushProgress = new();
		GitPushResult pushed = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.SettingUpstream()
			.ReportingProgress(pushProgress)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, pushProgress.Calls);
		Assert.IsFalse(pushed.HasRejections);
		Assert.AreEqual(1, pushed.Updates.Count);
		Assert.AreEqual(GitRefUpdateKind.Created, pushed.Updates[0].Kind);
		Assert.AreEqual("refs/heads/main".As<GitRefName>(), pushed.Updates[0].Reference);

		ThrowingProgress cloneProgress = new();
		GitRepository clone = await IntegrationGitFixture.CreateClient()
			.Clone(new Uri(remote.WeakString).AbsoluteUri.As<GitRepositoryRemotePath>(), cloneDirectory.Root)
			.ReportingProgress(cloneProgress)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, cloneProgress.Calls);
		Assert.IsNotNull(clone.LocalPath);

		GitCommit second = await CommitFileAsync(repository, workingDirectory, "b.txt", "two\n", "second", cancellationToken).ConfigureAwait(false);
		_ = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		ThrowingProgress fetchProgress = new();
		GitFetchResult fetched = await clone.Fetch()
			.ReportingProgress(fetchProgress)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, fetchProgress.Calls);
		Assert.IsTrue(fetched.DetailAvailable);
		Assert.AreEqual(1, fetched.Updates.Count);
		Assert.AreEqual("refs/remotes/origin/main".As<GitRefName>(), fetched.Updates[0].Reference);
		Assert.AreEqual(second.Sha, fetched.Updates[0].NewSha);
	}

	/// <summary>
	/// Creates a non-bare repository with one commit on <c>main</c>, to stand in for a remote whose
	/// tags a test creates directly.
	/// </summary>
	private static async Task<GitRepository> CreateUpstreamAsync(
		TemporaryRepository upstreamDirectory,
		CancellationToken cancellationToken)
	{
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(upstreamDirectory.Root)
			.WithInitialBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitRepository upstream = init.Repository;
		Assert.IsNotNull(upstream.LocalPath);

		await IntegrationGitFixture.ConfigureIdentityAsync(upstream, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		_ = await CommitFileAsync(upstream, upstreamDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);

		return upstream;
	}

	[TestMethod]
	public async Task DeletingABranchNamedLikeARemoteTagLeavesTheTagAsync()
	{
		// The remote has tag v1 and no branch v1. A bare "v1" refspec deletes the tag.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository upstreamDirectory = new();
		using TemporaryRepository cloneDirectory = new();

		GitRepository upstream = await CreateUpstreamAsync(upstreamDirectory, cancellationToken).ConfigureAwait(false);
		Assert.IsNotNull(upstream.LocalPath);

		GitTagName tag = "v1".As<GitTagName>();
		_ = await upstream.CreateTag(tag).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository clone = await CreateWorkingCopyAsync(cloneDirectory, upstream.LocalPath, cancellationToken).ConfigureAwait(false);

		GitResult<GitPushResult> deleted = await clone.Push()
			.ToRemote(Origin)
			.WithBranch("v1".As<GitBranchName>())
			.DeletingRemoteBranch()
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		// git reports a delete of a branch that doesn't exist as deleted, with a warning, so the
		// assertion is about which ref it names, not whether it names one.
		if (deleted.Value is not null)
		{
			Assert.IsFalse(deleted.Value.Updates.Any(update => update.Reference == "refs/tags/v1".As<GitRefName>()));
		}

		IReadOnlyList<GitTag> tags = await upstream.Tags().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(tags.Any(t => t.Name == tag));
	}

	[TestMethod]
	public async Task PushesABranchThatSharesItsNameWithALocalTagAsync()
	{
		// A bare "v2" matches both refs/heads/v2 and refs/tags/v2, and git refuses it as ambiguous.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository remoteDirectory = new();
		using TemporaryRepository workingDirectory = new();

		AbsoluteDirectoryPath remote = await CreateBareRemoteAsync(remoteDirectory, cancellationToken).ConfigureAwait(false);
		GitRepository repository = await CreateWorkingCopyAsync(workingDirectory, remote, cancellationToken).ConfigureAwait(false);

		GitBranchName name = "v2".As<GitBranchName>();
		_ = await CommitFileAsync(repository, workingDirectory, "a.txt", "one\n", "c1", cancellationToken).ConfigureAwait(false);
		_ = await repository.CreateBranch(name).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.CreateTag("v2".As<GitTagName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitPushResult result = await repository.Push()
			.ToRemote(Origin)
			.WithBranch(name)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(result.HasRejections);
		Assert.AreEqual(1, result.Updates.Count);
		Assert.AreEqual("refs/heads/v2".As<GitRefName>(), result.Updates[0].Reference);
	}

	[TestMethod]
	public async Task PullingABranchThatIsOnlyARemoteTagFailsAsync()
	{
		// The remote has tag onlytag and no branch of that name. A bare "onlytag" makes git fetch
		// the tag and fast-forward the current branch to it.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository upstreamDirectory = new();
		using TemporaryRepository cloneDirectory = new();

		GitRepository upstream = await CreateUpstreamAsync(upstreamDirectory, cancellationToken).ConfigureAwait(false);
		Assert.IsNotNull(upstream.LocalPath);

		GitRepository clone = await CreateWorkingCopyAsync(cloneDirectory, upstream.LocalPath, cancellationToken).ConfigureAwait(false);
		_ = await clone.Pull().FromRemote(Origin).WithBranch(Main).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		IReadOnlyList<GitCommit> before = await clone.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await CommitFileAsync(upstream, upstreamDirectory, "b.txt", "two\n", "c2", cancellationToken).ConfigureAwait(false);
		_ = await upstream.CreateTag("onlytag".As<GitTagName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await Assert.ThrowsAsync<GitCommandException>(
			async () => await clone.Pull()
				.FromRemote(Origin)
				.WithBranch("onlytag".As<GitBranchName>())
				.FastForwardOnly()
				.ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

		IReadOnlyList<GitCommit> after = await clone.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(1, after.Count);
		Assert.AreEqual(before[0].Sha, after[0].Sha);
	}

	private static async Task CommitManyFilesAsync(
		GitRepository repository,
		TemporaryRepository temporary,
		string prefix,
		CancellationToken cancellationToken)
	{
		for (int i = 0; i < 150; i++)
		{
			temporary.WriteFile($"{prefix}-{i}.txt", $"{prefix} {i}\n");
		}

		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository
			.Commit(prefix.As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Throws on every report, counting how many times it was entered.
	/// </summary>
	private sealed class ThrowingProgress : IProgress<string>
	{
		private int _calls;

		public int Calls => Volatile.Read(ref _calls);

		public void Report(string value)
		{
			_ = Interlocked.Increment(ref _calls);
			throw new InvalidOperationException("The progress sink failed.");
		}
	}

	/// <summary>
	/// Collects reports synchronously. <see cref="Progress{T}"/> posts each report through the
	/// synchronization context, so asserting on what it received would race the callbacks.
	/// </summary>
	private sealed class RecordingProgress : IProgress<string>
	{
		private readonly Lock _gate = new();
		private readonly System.Text.StringBuilder _received = new();

		public string Text
		{
			get
			{
				lock (_gate)
				{
					return _received.ToString();
				}
			}
		}

		public void Report(string value)
		{
			lock (_gate)
			{
				_ = _received.Append(value);
			}
		}
	}

	public TestContext TestContext { get; set; } = null!;
}
