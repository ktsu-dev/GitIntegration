// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

/// <summary>
/// Exercises <c>Init(path).Bare()</c> against a real git binary, on targets that already hold a
/// repository.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class GitBareInitTests
{
	[TestMethod]
	public async Task BareInitOnAWorkingTreeRootFailsAndWritesNothingAsync()
	{
		// git init --bare on an existing working-tree root does not convert it: it writes a second,
		// bare repository's HEAD, config, objects/ and the rest into the working tree and exits 0.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(init.AlreadyExisted);
		temporary.WriteFile("readme", "x\n");
		string[] before = [.. Directory.GetFileSystemEntries(temporary.RootPath).Order(StringComparer.Ordinal)];

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await IntegrationGitFixture.CreateClient()
				.Init(temporary.Root)
				.Bare()
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);
		Assert.AreEqual(-1, exception.ExitCode);

		GitResult<GitInitResult> result = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.Bare()
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(result.Success);
		Assert.AreEqual(-1, result.Error?.ExitCode);

		string[] after = [.. Directory.GetFileSystemEntries(temporary.RootPath).Order(StringComparer.Ordinal)];
		CollectionAssert.AreEqual(before, after);
	}

	[TestMethod]
	public async Task BareInitOnAnExistingBareRepositoryReinitializesItAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		GitInitResult first = await client.Init(temporary.Root).Bare().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitInitResult second = await client.Init(temporary.Root).Bare().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(first.AlreadyExisted);
		Assert.IsTrue(second.AlreadyExisted);
	}

	[TestMethod]
	public async Task PlainInitOnABareRepositoryFailsAndWritesNothingAsync()
	{
		// #318: git init <bare> does not re-initialize it. It creates a new, empty repository in
		// <bare>/.git, and the bare repository's files then read as untracked files of that one.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		_ = await IntegrationGitFixture.CreateClient().Init(temporary.Root).Bare().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		await AssertInitIsRefusedAndChangesNothingAsync(temporary.RootPath, bare: false, cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(Directory.Exists(Path.Combine(temporary.RootPath, ".git")), "A repository was nested inside the bare one.");
	}

	[TestMethod]
	public async Task PlainInitOnAGitDirectoryFailsAndWritesNothingAsync()
	{
		// #318: git init <repo>/.git creates a nested <repo>/.git/.git.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		_ = await IntegrationGitFixture.CreateClient().Init(temporary.Root).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		string gitDirectory = Path.Combine(temporary.RootPath, ".git");

		await AssertInitIsRefusedAndChangesNothingAsync(gitDirectory, bare: false, cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(Directory.Exists(Path.Combine(gitDirectory, ".git")), "A repository was nested inside the .git directory.");
	}

	[TestMethod]
	public async Task BareInitOnAGitDirectoryFailsAndLeavesTheWorkingCopyNonBareAsync()
	{
		// #318: git init --bare <repo>/.git re-initializes the repository with core.bare=true, after
		// which every verb on the working copy fails with "must be run in a work tree".
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		_ = await IntegrationGitFixture.CreateClient().Init(temporary.Root).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		string gitDirectory = Path.Combine(temporary.RootPath, ".git");

		await AssertInitIsRefusedAndChangesNothingAsync(gitDirectory, bare: true, cancellationToken).ConfigureAwait(false);
		Assert.DoesNotContain("bare = true", await File.ReadAllTextAsync(Path.Combine(gitDirectory, "config"), cancellationToken).ConfigureAwait(false));
	}

	/// <summary>
	/// Runs <c>Init</c> on <paramref name="target"/> through both entry points, and checks that each
	/// fails with exit code -1 and that neither the listing under the target nor its config changed.
	/// </summary>
	private static async Task AssertInitIsRefusedAndChangesNothingAsync(string target, bool bare, CancellationToken cancellationToken)
	{
		string[] before = Snapshot(target);
		string configBefore = await File.ReadAllTextAsync(Path.Combine(target, "config"), cancellationToken).ConfigureAwait(false);
		AbsoluteDirectoryPath path = target.As<AbsoluteDirectoryPath>();

		IGitInitBuilder Builder()
		{
			IGitInitBuilder builder = IntegrationGitFixture.CreateClient().Init(path);
			return bare ? builder.Bare() : builder;
		}

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await Builder().ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);
		Assert.AreEqual(-1, exception.ExitCode);

		GitResult<GitInitResult> result = await Builder().TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(result.Success);
		Assert.AreEqual(-1, result.Error?.ExitCode);

		CollectionAssert.AreEqual(before, Snapshot(target));
		Assert.AreEqual(configBefore, await File.ReadAllTextAsync(Path.Combine(target, "config"), cancellationToken).ConfigureAwait(false));
	}

	private static string[] Snapshot(string directory) =>
		[.. Directory.GetFileSystemEntries(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

	public TestContext TestContext { get; set; } = null!;
}
