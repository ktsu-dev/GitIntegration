// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

/// <summary>
/// Exercises tag, branch and remote names that begin with a dash against a real git binary.
/// </summary>
/// <remarks>
/// git accepts such names when they arrive through <c>update-ref</c>, a push or a hosting API, so
/// the listing verbs must report them and the write verbs must take them as operands
/// (ktsu-dev/GitIntegration#327).
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class GitDashLeadingNameTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();

	private static async Task<GitRepository> InitializeAsync(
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
		return repository;
	}

	private static async Task<GitRepository> InitializeWithOneCommitAsync(TemporaryRepository temporary, CancellationToken cancellationToken)
	{
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);
		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		return repository;
	}

	private static string SortedNames(IEnumerable<string> names) => string.Join(",", names.Order(StringComparer.Ordinal));

	[TestMethod]
	public async Task ADashLeadingTagACloneReceivesIsListedAndCanBeDeletedAsync()
	{
		// git accepts refs/tags/-rc1 from update-ref, a push or a hosting API, and a remote that
		// carries one hands it to every clone. It used to make Tags() throw GitParseException, hiding
		// every other tag, with no way to delete it through the library (ktsu-dev/GitIntegration#327).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository upstreamDirectory = new();
		using TemporaryRepository cloneParent = new();
		GitRepository upstream = await InitializeWithOneCommitAsync(upstreamDirectory, cancellationToken).ConfigureAwait(false);
		_ = await upstream.CreateTag("v1".As<GitTagName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(upstream.ProcessRunner!, upstream.LocalPath, "update-ref", "refs/tags/-rc1", "HEAD")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		AbsoluteDirectoryPath destination = Path.Join(cloneParent.RootPath, "c1").As<AbsoluteDirectoryPath>();
		GitRepository clone = await IntegrationGitFixture.CreateClient()
			.Clone(upstreamDirectory.RootPath.As<GitRepositoryRemotePath>(), destination)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitTag> tags = await clone.Tags().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("-rc1,v1", SortedNames(tags.Select(static tag => tag.Name.WeakString)));

		// --end-of-options keeps the reported name an operand.
		_ = await clone.DeleteTag(tags.Single(static tag => tag.Name.WeakString == "-rc1").Name)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		tags = await clone.Tags().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("v1", SortedNames(tags.Select(static tag => tag.Name.WeakString)));
	}

	[TestMethod]
	public async Task ADashLeadingBranchIsListedAndCanBeDeletedAsync()
	{
		// update-ref can create refs/heads/-wip, and git branch lists it (ktsu-dev/GitIntegration#327).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeWithOneCommitAsync(temporary, cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "update-ref", "refs/heads/-wip", "HEAD")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> branches =
			await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("-wip,main", SortedNames(branches.Select(static branch => branch.Name.WeakString)));

		_ = await repository.DeleteBranch(branches.Single(static branch => branch.Name.WeakString == "-wip").Name)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		branches = await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("main", SortedNames(branches.Select(static branch => branch.Name.WeakString)));
	}

	[TestMethod]
	public async Task ADashLeadingRemoteIsListedAndCanBeRemovedAsync()
	{
		// "git remote add -- -foo url" succeeds, and git remote -v lists it (ktsu-dev/GitIntegration#327).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeWithOneCommitAsync(temporary, cancellationToken).ConfigureAwait(false);
		GitRemoteName dashRemote = "-foo".As<GitRemoteName>();
		_ = await repository.AddRemote(dashRemote, "https://example.invalid/a.git".As<GitRepositoryRemotePath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.AddRemote("origin".As<GitRemoteName>(), "https://example.invalid/b.git".As<GitRepositoryRemotePath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitRemote> remotes = await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("-foo,origin", SortedNames(remotes.Select(static remote => remote.Name.WeakString)));

		_ = await repository.RemoveRemote(dashRemote).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		remotes = await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("origin", SortedNames(remotes.Select(static remote => remote.Name.WeakString)));
	}

	public TestContext TestContext { get; set; } = null!;
}
