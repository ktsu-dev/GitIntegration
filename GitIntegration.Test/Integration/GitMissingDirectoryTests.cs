// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System.IO;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

/// <summary>
/// Regression tests for #334: a verb on a repository whose directory was deleted after it was opened
/// reports <see cref="GitRepositoryNotFoundException"/>, as <see cref="GitClient.OpenAsync"/> does for
/// the same path.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class GitMissingDirectoryTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();

	private static async Task<GitRepository> InitializeAsync(AbsoluteDirectoryPath path, CancellationToken cancellationToken)
	{
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(path)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		await IntegrationGitFixture.ConfigureIdentityAsync(init.Repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		return init.Repository;
	}

	[TestMethod]
	public async Task StatusOnADeletedRepositoryDirectoryThrowsRepositoryNotFoundAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		AbsoluteDirectoryPath path = Path.Join(temporary.RootPath, "repo").As<AbsoluteDirectoryPath>();
		_ = await InitializeAsync(path, cancellationToken).ConfigureAwait(false);

		GitRepository repository = await IntegrationGitFixture.CreateClient().OpenAsync(path, cancellationToken).ConfigureAwait(false);
		temporary.DeleteDirectory("repo");

		_ = await Assert.ThrowsExactlyAsync<GitRepositoryNotFoundException>(
			async () => await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
	}

	[TestMethod]
	public async Task StatusOnADeletedLinkedWorktreeFolderThrowsRepositoryNotFoundAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository worktreeParent = new();
		GitRepository main = await InitializeAsync(temporary.Root, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await main.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await main.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		AbsoluteDirectoryPath destination = Path.Join(worktreeParent.RootPath, "wt").As<AbsoluteDirectoryPath>();
		_ = await main.AddWorktree(destination).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository worktree = await IntegrationGitFixture.CreateClient().OpenAsync(destination, cancellationToken).ConfigureAwait(false);

		// A user deletes the worktree's folder in a file manager.
		worktreeParent.DeleteDirectory("wt");

		_ = await Assert.ThrowsExactlyAsync<GitRepositoryNotFoundException>(
			async () => await worktree.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

		// The main working tree is untouched.
		_ = await main.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	public TestContext TestContext { get; set; } = null!;
}
