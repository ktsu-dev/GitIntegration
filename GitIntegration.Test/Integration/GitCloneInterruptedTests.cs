// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Essentials.FileSystemProviders.Native;
using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

/// <summary>
/// Pins that a clone stopped by a timeout or a cancellation leaves its destination as it found it
/// (ktsu-dev/GitIntegration#253).
/// </summary>
/// <remarks>
/// <para>
/// A timeout or cancellation kills git, so git's own clean-up never runs and a partial <c>.git</c>
/// stays behind, which <c>IsClonedAsync()</c> then reports as a clone.
/// </para>
/// <para>
/// To stop the clone at a known point, a global config names an <c>uploadpack.packObjectsHook</c>
/// that sleeps. By then <c>git clone</c> has created the destination's <c>.git</c>, and the server
/// side is waiting in the hook. git reads that hook only from protected config, and drops
/// <c>GIT_CONFIG_PARAMETERS</c> for a local transport, so it goes in a file named by
/// <c>GIT_CONFIG_GLOBAL</c>. That changes the process environment, which is why this class does not
/// run in parallel with the others.
/// </para>
/// </remarks>
[TestClass]
[TestCategory("Integration")]
[DoNotParallelize]
public class GitCloneInterruptedTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();
	private static readonly TimeSpan StopAfter = TimeSpan.FromSeconds(2);

	private static async Task<GitRepositoryRemotePath> CreateSourceAsync(
		TemporaryRepository temporary,
		CancellationToken cancellationToken)
	{
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		await IntegrationGitFixture.ConfigureIdentityAsync(init.Repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await init.Repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await init.Repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// A file:// URL, so the clone goes through upload-pack and its hook rather than copying.
		return new Uri(temporary.RootPath).AbsoluteUri.As<GitRepositoryRemotePath>();
	}

	private static EnvironmentScope StallUploadPack(TemporaryRepository configDirectory)
	{
		// Quoted, because an unquoted ';' starts a comment in git config.
		configDirectory.WriteFile("stall.gitconfig", "[uploadpack]\n\tpackObjectsHook = \"sleep 30;\"\n");

		return new EnvironmentScope(new Dictionary<string, string>
		{
			["GIT_CONFIG_GLOBAL"] = Path.Join(configDirectory.RootPath, "stall.gitconfig"),
		});
	}

	private static GitClient CreateClient(TimeSpan? timeout) =>
		new(new RunCommandGitProcessRunner(new GitOptions { Timeout = timeout }), new NativeFileSystemProvider());

	[TestMethod]
	public async Task ATimedOutCloneRemovesTheDestinationItCreatedAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository source = new();
		using TemporaryRepository parent = new();
		using TemporaryRepository config = new();
		GitRepositoryRemotePath remote = await CreateSourceAsync(source, cancellationToken).ConfigureAwait(false);
		AbsoluteDirectoryPath destination = Path.Join(parent.RootPath, "clone").As<AbsoluteDirectoryPath>();

		using (StallUploadPack(config))
		{
			_ = await Assert.ThrowsExactlyAsync<GitTimeoutException>(
				async () => await CreateClient(StopAfter)
					.Clone(remote, destination)
					.ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
		}

		Assert.IsFalse(Directory.Exists(destination.WeakString), "The timed-out clone left its destination behind.");

		// A clone-if-missing caller retries, and the retry must succeed.
		GitRepository clone = await IntegrationGitFixture.CreateClient()
			.Clone(remote, destination)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(File.Exists(Path.Join(destination.WeakString, "a.txt")));
		Assert.IsTrue(await clone.IsClonedAsync(cancellationToken).ConfigureAwait(false));
	}

	[TestMethod]
	public async Task ACancelledCloneEmptiesAnEmptyDestinationAndKeepsItAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository source = new();
		using TemporaryRepository destinationDirectory = new();
		using TemporaryRepository config = new();
		GitRepositoryRemotePath remote = await CreateSourceAsync(source, cancellationToken).ConfigureAwait(false);

		using (StallUploadPack(config))
		{
			using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			cancel.CancelAfter(StopAfter);

			_ = await Assert.ThrowsAsync<OperationCanceledException>(
				async () => await CreateClient(timeout: null)
					.Clone(remote, destinationDirectory.Root)
					.TryExecuteAsync(cancel.Token).ConfigureAwait(false)).ConfigureAwait(false);
		}

		Assert.IsTrue(Directory.Exists(destinationDirectory.RootPath), "The destination that existed before was removed.");
		Assert.IsEmpty(Directory.GetFileSystemEntries(destinationDirectory.RootPath), "The cancelled clone left files behind.");

		GitRepository halfMade = new() { LocalPath = destinationDirectory.Root, ProcessRunner = new RunCommandGitProcessRunner(new GitOptions()) };
		Assert.IsFalse(await halfMade.IsClonedAsync(cancellationToken).ConfigureAwait(false));
	}

	public TestContext TestContext { get; set; } = null!;
}
