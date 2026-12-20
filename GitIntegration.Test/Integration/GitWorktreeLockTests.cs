// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

/// <summary>
/// Removes a locked worktree against a real git binary (ktsu-dev/GitIntegration#174).
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class GitWorktreeLockTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();

	[TestMethod]
	public async Task RemoveWorktreeIncludingLockedRemovesALockedWorktreeAsync()
	{
		// Force() alone is refused for a locked worktree; git wants --force twice
		// (ktsu-dev/GitIntegration#174).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository worktreeParent = new();
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitRepository repository = init.Repository;
		await IntegrationGitFixture.ConfigureIdentityAsync(repository, AuthorName, AuthorEmail, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		string worktree = Path.Join(worktreeParent.RootPath, "wt");
		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "worktree", "add", "--lock", worktree)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		AbsoluteDirectoryPath path = worktree.As<AbsoluteDirectoryPath>();

		GitResult<GitCompleted> forced = await repository.RemoveWorktree(path).Force()
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(forced.Success, "Force() alone should still be refused for a locked worktree, as git refuses it");

		_ = await repository.RemoveWorktree(path).IncludingLocked().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitWorktree> worktrees = await repository.Worktrees().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(1, worktrees.Count, "Only the main worktree should remain");
		Assert.IsFalse(Directory.Exists(worktree));
	}

	public TestContext TestContext { get; set; } = null!;
}
