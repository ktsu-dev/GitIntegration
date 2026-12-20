// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Strings;

/// <summary>
/// Checks that <see cref="GitRepository.Status"/> leaves the index alone, against a real git binary.
/// </summary>
/// <remarks>
/// Plain <c>git status</c> refreshes stale stat data and writes the index back under an optional
/// <c>index.lock</c>. A caller polling <c>Status()</c> in the background would then make the user's
/// own <c>git add</c> or <c>git commit</c> fail with "index.lock exists"
/// (ktsu-dev/GitIntegration#197).
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class GitStatusOptionalLocksTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();

	[TestMethod]
	public async Task StatusDoesNotRewriteTheIndexAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		GitInitResult init = await client
			.Init(temporary.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		await IntegrationGitFixture.ConfigureIdentityAsync(init.Repository, AuthorName, AuthorEmail, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "a\n");
		_ = await init.Repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await init.Repository.Commit("seed".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Same content, different modification time: the index's stat data for a.txt is now stale,
		// which is what makes git status want to write a refreshed index.
		string tracked = Path.Join(temporary.RootPath, "a.txt");
		File.SetLastWriteTimeUtc(tracked, File.GetLastWriteTimeUtc(tracked).AddHours(-1));

		string index = Path.Join(temporary.RootPath, ".git", "index");
		byte[] before = await File.ReadAllBytesAsync(index, cancellationToken).ConfigureAwait(false);

		GitStatus status = await init.Repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		byte[] after = await File.ReadAllBytesAsync(index, cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(status.IsClean, "Only the modification time changed, so the working copy is clean");
		Assert.IsTrue(before.SequenceEqual(after), "Status() must not write the index back, which needs index.lock");
	}

	public TestContext TestContext { get; set; } = null!;
}
