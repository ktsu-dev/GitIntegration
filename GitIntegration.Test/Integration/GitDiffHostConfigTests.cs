// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Strings;

/// <summary>
/// Exercises <see cref="IGitDiffBuilder"/> against a real git binary in a repository whose config
/// sets what a host's config might.
/// </summary>
/// <remarks>
/// The settings are written into the throwaway repository's own config rather than the runner's
/// global one: it is the same variable resolved from the nearest scope, so the override is exercised
/// without the test depending on, or disturbing, the host.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class GitDiffHostConfigTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();

	private static async Task<GitRepository> InitializeWithOneCommitAsync(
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
		return repository;
	}

	[TestMethod]
	public async Task DiffIgnoresAStatDirtyFileEvenWhereTheHostTurnsOffIndexRefreshAsync()
	{
		// diff.autoRefreshIndex=false makes git diff report a file whose stat changed but whose
		// content did not as modified, and WithLineCounts then fails the whole diff because that
		// entry has no numstat record (ktsu-dev/GitIntegration#300).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeWithOneCommitAsync(temporary, cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "config", "diff.autoRefreshIndex", "false")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Touch the committed file: same content, new modification time.
		File.SetLastWriteTimeUtc(Path.Join(temporary.RootPath, "a.txt"), DateTime.UtcNow.AddHours(1));

		IReadOnlyList<GitDiffEntry> unstaged = await repository.Diff()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		IReadOnlyList<GitDiffEntry> againstHead = await repository.Diff()
			.Against("HEAD".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		IReadOnlyList<GitDiffEntry> withLineCounts = await repository.Diff()
			.WithLineCounts()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsEmpty(unstaged);
		Assert.IsEmpty(againstHead);
		Assert.IsEmpty(withLineCounts);
	}

	public TestContext TestContext { get; set; } = null!;
}
