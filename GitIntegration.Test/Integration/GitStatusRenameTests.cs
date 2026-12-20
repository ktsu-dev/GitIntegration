// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Strings;

/// <summary>
/// Checks that <see cref="IGitStatusBuilder"/> reports renames and copies the same way on every host,
/// against a real git binary.
/// </summary>
/// <remarks>
/// The builder pins <c>status.renames=true</c>, git's own default, so neither <c>status.renames</c> nor
/// <c>diff.renames</c> in a host's config changes the result (ktsu-dev/GitIntegration#156).
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class GitStatusRenameTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();

	[TestMethod]
	[DataRow("true")]
	[DataRow("false")]
	[DataRow("copies")]
	public async Task StatusReportsAStagedMoveTheSameWayWhateverTheHostsRenameSettingAsync(string renames)
	{
		// status.renames is a host setting. Under "false" git reported a staged move as a Deleted plus
		// an Added with no OriginalPath, and under "copies" it reported a staged copy of a modified
		// file as Copied (ktsu-dev/GitIntegration#156). Written into the throwaway repository's own
		// config rather than the runner's global one, so the override is exercised without the test
		// depending on, or disturbing, the host.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		GitInitResult init = await client
			.Init(temporary.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitRepository repository = init.Repository;
		await IntegrationGitFixture.ConfigureIdentityAsync(repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		string lines = string.Concat(Enumerable.Range(1, 50).Select(line => $"line {line}\n"));
		temporary.WriteFile("a.txt", lines);
		temporary.WriteFile("c.txt", lines.Replace("line", "row", StringComparison.Ordinal));
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "config", "status.renames", renames)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// A move: a.txt becomes b.txt. And a copy: d.txt duplicates c.txt, which is itself modified,
		// the case in which "copies" reports d.txt as Copied from c.txt.
		temporary.DeleteFile("a.txt");
		temporary.WriteFile("b.txt", lines);
		temporary.WriteFile("d.txt", lines.Replace("line", "row", StringComparison.Ordinal));
		temporary.WriteFile("c.txt", lines.Replace("line", "row", StringComparison.Ordinal) + "extra\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		string Describe() => string.Join(", ", status.Entries.Select(entry =>
			$"{entry.IndexState} {entry.Path.WeakString} <- {entry.OriginalPath?.WeakString ?? "(none)"}"));

		GitStatusEntry moved = status.Entries.Single(entry => entry.Path.WeakString == "b.txt");
		Assert.AreEqual(GitFileState.Renamed, moved.IndexState, $"status.renames={renames}: {Describe()}");
		Assert.AreEqual("a.txt", moved.OriginalPath?.WeakString, $"status.renames={renames}: {Describe()}");
		Assert.DoesNotContain(
			entry => entry.Path.WeakString == "a.txt",
			status.Entries,
			$"status.renames={renames} split the move into a delete and an add: {Describe()}");

		GitStatusEntry copied = status.Entries.Single(entry => entry.Path.WeakString == "d.txt");
		Assert.AreEqual(GitFileState.Added, copied.IndexState, $"status.renames={renames}: {Describe()}");
		Assert.IsNull(copied.OriginalPath, $"status.renames={renames}: {Describe()}");
	}

	public TestContext TestContext { get; set; } = null!;
}
