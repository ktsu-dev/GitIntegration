// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Strings;

/// <summary>
/// Checks that <c>Status()</c>, <c>Diff()</c> and <c>Patch()</c> report paths that are legal on
/// Linux and macOS but not on Windows, against a real git binary (#131).
/// </summary>
/// <remarks>
/// POSIX only: Windows does not allow <c>&lt;</c>, <c>&gt;</c> or <c>|</c> in a file name. Before
/// ktsu.Semantics.Paths 6, path validation applied those Windows rules and a 256-character limit on
/// every platform, so one such file made each of these verbs throw for the whole repository.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class GitPosixPathCharacterTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();

	/// <summary>
	/// A repository-relative path of 274 characters, longer than both the old 256-character limit
	/// and Windows' MAX_PATH of 260.
	/// </summary>
	private static readonly string LongPath = string.Concat(Enumerable.Repeat("dir/", 30)) + new string('y', 150) + ".txt";

	private static readonly string[] Paths = ["x|y.txt", "a<b>.txt", LongPath];

	private static readonly string[] ExpectedPaths = [.. Paths.Order(StringComparer.Ordinal)];

	private static void RequirePosix()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Windows file names cannot contain <, > or |.");
		}
	}

	private static string[] Sorted(IEnumerable<string> paths) =>
		[.. paths.Select(path => path.Replace('\\', '/')).Order(StringComparer.Ordinal)];

	private static async Task<GitRepository> CreateRepositoryAsync(TemporaryRepository temporary, CancellationToken cancellationToken)
	{
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitRepository repository = init.Repository;
		await IntegrationGitFixture.ConfigureIdentityAsync(repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);
		return repository;
	}

	[TestMethod]
	public async Task StatusReportsPosixOnlyAndLongPathsAsync()
	{
		RequirePosix();
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await CreateRepositoryAsync(temporary, cancellationToken).ConfigureAwait(false);
		foreach (string path in Paths)
		{
			temporary.WriteFile(path, "new\n");
		}

		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		CollectionAssert.AreEqual(ExpectedPaths, Sorted(status.Entries.Select(entry => entry.Path.WeakString)));
	}

	[TestMethod]
	public async Task DiffAndPatchReportPosixOnlyAndLongPathsAsync()
	{
		RequirePosix();
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await CreateRepositoryAsync(temporary, cancellationToken).ConfigureAwait(false);
		foreach (string path in Paths)
		{
			temporary.WriteFile(path, "old\n");
		}

		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		foreach (string path in Paths)
		{
			temporary.WriteFile(path, "new\n");
		}

		IReadOnlyList<GitDiffEntry> diff = await repository.Diff().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitPatch patch = await repository.Patch().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		CollectionAssert.AreEqual(ExpectedPaths, Sorted(diff.Select(entry => entry.Path.WeakString)));
		CollectionAssert.AreEqual(ExpectedPaths, Sorted(patch.Files.Select(file => file.Path.WeakString)));
	}

	public TestContext TestContext { get; set; } = null!;
}
