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
	[DataRow(true, false)]
	[DataRow(false, false)]
	[DataRow(false, true)]
	public async Task UnsafeGitDirectoryTargetsFailWithoutChangesAsync(bool existingBare, bool requestBare)
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);
		using TemporaryRepository temporary = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		IGitInitBuilder setup = client.Init(temporary.Root);
		await (existingBare ? setup.Bare() : setup).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		string directory = existingBare ? temporary.RootPath : Path.Combine(temporary.RootPath, ".git");
		string config = Path.Combine(directory, "config");
		byte[] beforeConfig = File.ReadAllBytes(config);
		string[] beforeEntries = [.. Directory.GetFileSystemEntries(directory).Order(StringComparer.Ordinal)];
		IGitInitBuilder builder = client.Init(directory.As<AbsoluteDirectoryPath>());
		if (requestBare)
		{
			builder.Bare();
		}

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await builder.ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
		Assert.AreEqual(-1, exception.ExitCode);
		GitResult<GitInitResult> result = await builder.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(result.Success);
		Assert.AreEqual(-1, result.Error?.ExitCode);
		CollectionAssert.AreEqual(beforeConfig, File.ReadAllBytes(config));
		CollectionAssert.AreEqual(beforeEntries, Directory.GetFileSystemEntries(directory).Order(StringComparer.Ordinal).ToArray());
	}

	public TestContext TestContext { get; set; } = null!;
}
