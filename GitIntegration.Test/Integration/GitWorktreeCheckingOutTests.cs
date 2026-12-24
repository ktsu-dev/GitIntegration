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
/// Pins that <c>AddWorktree(...).CheckingOut(branch)</c> checks out a branch or refuses, and never
/// leaves a detached worktree behind a reported success (ktsu-dev/GitIntegration#249).
/// </summary>
/// <remarks>
/// git reads the <c>worktree add</c> operand as a branch only when <c>refs/heads/&lt;name&gt;</c>
/// exists, or when exactly one remote has a branch of that name. Any other name that resolves to a
/// commit, such as <c>origin/main</c> or a tag, is checked out detached with exit 0. The remote
/// refs here are written with <c>update-ref</c>, because what the probe reads is the refs and the
/// configured remotes, not a reachable server.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class GitWorktreeCheckingOutTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();

	/// <summary>
	/// Creates a repository on <c>main</c> with one commit, two remotes and a tag:
	/// <c>main</c> and <c>shared</c> on both remotes, <c>feature</c> on <c>origin</c> only, and a
	/// tag <c>release</c>.
	/// </summary>
	private static async Task<GitRepository> CreateRepositoryAsync(
		TemporaryRepository temporary,
		CancellationToken cancellationToken)
	{
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository repository = init.Repository;

		await IntegrationGitFixture.ConfigureIdentityAsync(repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		await RunGitAsync(repository, cancellationToken, "remote", "add", "origin", temporary.RootPath).ConfigureAwait(false);
		await RunGitAsync(repository, cancellationToken, "remote", "add", "second", temporary.RootPath).ConfigureAwait(false);

		foreach (string trackingRef in new[]
		{
			"refs/remotes/origin/main",
			"refs/remotes/second/main",
			"refs/remotes/origin/feature",
			"refs/remotes/origin/shared",
			"refs/remotes/second/shared",
		})
		{
			await RunGitAsync(repository, cancellationToken, "update-ref", trackingRef, "HEAD").ConfigureAwait(false);
		}

		await RunGitAsync(repository, cancellationToken, "tag", "release").ConfigureAwait(false);

		return repository;
	}

	private static async Task RunGitAsync(GitRepository repository, CancellationToken cancellationToken, params string[] arguments)
	{
		GitProcessResult result = await repository.ProcessRunner!.RunAsync(
			new GitProcessRequest { Arguments = ["-C", repository.LocalPath!.WeakString, .. arguments] },
			cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(result.Success, $"git {string.Join(' ', arguments)} failed: {result.StandardError}");
	}

	private static async Task AssertRefusedAsync(string branch, CancellationToken cancellationToken)
	{
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository worktreeParent = new();
		GitRepository repository = await CreateRepositoryAsync(temporary, cancellationToken).ConfigureAwait(false);

		AbsoluteDirectoryPath executed = Path.Join(worktreeParent.RootPath, "executed").As<AbsoluteDirectoryPath>();
		GitCommandException thrown = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await repository.AddWorktree(executed)
				.CheckingOut(branch.As<GitBranchName>())
				.ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
		StringAssert.Contains(thrown.Message, $"'{branch}'");

		AbsoluteDirectoryPath tried = Path.Join(worktreeParent.RootPath, "tried").As<AbsoluteDirectoryPath>();
		GitResult<GitCompleted> result = await repository.AddWorktree(tried)
			.CheckingOut(branch.As<GitBranchName>())
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(result.Success);

		Assert.IsFalse(Directory.Exists(executed.WeakString), "ExecuteAsync created the worktree directory.");
		Assert.IsFalse(Directory.Exists(tried.WeakString), "TryExecuteAsync created the worktree directory.");

		IReadOnlyList<GitWorktree> worktrees = await repository.Worktrees().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.HasCount(1, worktrees);
	}

	private static async Task<GitWorktree> AssertCheckedOutAsync(
		GitRepository repository,
		TemporaryRepository worktreeParent,
		string branch,
		CancellationToken cancellationToken)
	{
		AbsoluteDirectoryPath destination = Path.Join(worktreeParent.RootPath, "wt").As<AbsoluteDirectoryPath>();
		_ = await repository.AddWorktree(destination)
			.CheckingOut(branch.As<GitBranchName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitWorktree> worktrees = await repository.Worktrees().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.HasCount(2, worktrees);

		GitWorktree added = worktrees.Single(static worktree => !worktree.IsMain);
		Assert.IsFalse(added.IsDetached);
		Assert.AreEqual(branch, added.Branch?.WeakString);
		return added;
	}

	[TestMethod]
	public async Task RefusesARemoteTrackingBranchNameAsync() =>
		await AssertRefusedAsync("origin/main", TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

	[TestMethod]
	public async Task RefusesATagNameAsync() =>
		await AssertRefusedAsync("release", TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

	[TestMethod]
	public async Task RefusesABranchThatSeveralRemotesHaveAsync() =>
		await AssertRefusedAsync("shared", TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

	[TestMethod]
	public async Task CreatesATrackingBranchForABranchOnExactlyOneRemoteAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository worktreeParent = new();
		GitRepository repository = await CreateRepositoryAsync(temporary, cancellationToken).ConfigureAwait(false);

		_ = await AssertCheckedOutAsync(repository, worktreeParent, "feature", cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> local =
			await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(local.Any(static branch => branch.Name.WeakString == "feature"), "git's DWIM did not create a local feature branch.");
	}

	[TestMethod]
	public async Task ChecksOutAnExistingLocalBranchAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository worktreeParent = new();
		GitRepository repository = await CreateRepositoryAsync(temporary, cancellationToken).ConfigureAwait(false);

		// A local branch that also exists on both remotes: the local branch decides, as git does.
		await RunGitAsync(repository, cancellationToken, "branch", "shared").ConfigureAwait(false);

		_ = await AssertCheckedOutAsync(repository, worktreeParent, "shared", cancellationToken).ConfigureAwait(false);
	}

	public TestContext TestContext { get; set; } = null!;
}
