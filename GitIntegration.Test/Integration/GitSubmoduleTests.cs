// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

/// <summary>
/// Exercises the submodule verbs against a real git binary and real submodules.
/// </summary>
/// <remarks>
/// The unit tests pin this library's reading of captured output; only a real repository can confirm
/// git actually emits that output, and that <c>ls-files</c> and <c>submodule status</c> agree the
/// way the parser assumes. Both commands are read here in every state a submodule can be in.
/// <para>
/// Every git invocation that reaches a submodule's remote runs with
/// <c>protocol.file.allow=always</c>, because these tests use a local directory as the submodule's
/// remote and git has refused the <c>file://</c> transport for submodules by default since the
/// CVE-2022-39253 fix. That is a property of the fixture, not of this library.
/// </para>
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class GitSubmoduleTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();
	private static readonly GitBranchName Main = "main".As<GitBranchName>();

	/// <summary>Creates a repository with one commit, to stand in for a submodule's remote.</summary>
	private static async Task<GitRepository> CreateRepositoryAsync(
		TemporaryRepository temporary,
		string fileName,
		CancellationToken cancellationToken)
	{
		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.WithInitialBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository repository = init.Repository;

		await IntegrationGitFixture.ConfigureIdentityAsync(repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		temporary.WriteFile(fileName, "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		return repository;
	}

	/// <summary>
	/// Runs <c>git submodule add</c>, which this library does not wrap.
	/// </summary>
	/// <remarks>
	/// Adding a submodule is out of scope for the library — the issues that brought submodules in
	/// asked for listing, updating, and the recursion flags, not for creation. The fixture therefore
	/// sets one up through the runner directly, so the verbs under test have something real to read.
	/// </remarks>
	private static async Task AddSubmoduleAsync(
		GitRepository superproject,
		AbsoluteDirectoryPath submoduleRemote,
		string path,
		CancellationToken cancellationToken)
	{
		GitProcessResult result = await superproject.ProcessRunner!.RunAsync(
			new GitProcessRequest
			{
				Arguments =
				[
					"-C", superproject.LocalPath!.WeakString,
					"-c", "protocol.file.allow=always",
					"submodule", "add", "--", submoduleRemote.WeakString, path,
				],
			},
			cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(result.Success, $"submodule add failed: {result.StandardError}");

		_ = await superproject.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await superproject.Commit("add submodule".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	[TestMethod]
	public async Task StatusAndDiffReportAMissingSubmoduleGitDirectoryAsACommandFailureAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		// A copy or bind mount that left out .git/modules.
		superDirectory.DeleteDirectory(Path.Join(".git", "modules", "libs", "sub"));

		GitCommandException status = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await super.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
		// git 2.43 names the missing .git/modules/libs/sub; git 2.56 names the submodule's gitfile,
		// libs/sub/.git. Either way the message points at the broken submodule.
		StringAssert.Contains(status.Message, "libs/sub");

		_ = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await super.Diff().ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);

		// A directory outside any repository is still reported as one.
		using TemporaryRepository outside = new();
		GitRepository nothing = new() { LocalPath = outside.Root, ProcessRunner = super.ProcessRunner };
		_ = await Assert.ThrowsExactlyAsync<GitRepositoryNotFoundException>(
			async () => await nothing.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
	}

	[TestMethod]
	public async Task ReportsASynchronisedSubmoduleAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitSubmodule> submodules =
			await super.Submodules().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, submodules.Count);
		Assert.AreEqual("libs/sub".As<RelativeDirectoryPath>(), submodules[0].Path);

		// The leading-space marker. This is the assertion that fails if the status output is ever
		// trimmed before it reaches the parser, since the marker is itself a space.
		Assert.AreEqual(GitSubmoduleState.InSync, submodules[0].State);
		Assert.AreEqual(submodules[0].Sha, submodules[0].CheckedOutSha);
		Assert.IsNotNull(submodules[0].Describe);
	}

	[TestMethod]
	public async Task AGitlinkWithNoGitmodulesMappingLeavesTheOtherSubmodulesStateIntactAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		// A nested repository committed directly, as git's "embedded repository" warning describes:
		// a gitlink with no .gitmodules entry, on which `git submodule status` dies with exit 128.
		GitInitResult inner = await IntegrationGitFixture.CreateClient()
			.Init(Path.Join(superDirectory.RootPath, "inner").As<AbsoluteDirectoryPath>())
			.WithInitialBranch(Main)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		await IntegrationGitFixture.ConfigureIdentityAsync(inner.Repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);
		superDirectory.WriteFile(Path.Join("inner", "i.txt"), "one\n");
		_ = await inner.Repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await inner.Repository.Commit("i1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await super.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await super.Commit("embed inner".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitSubmodule> executed =
			await super.Submodules().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitResult<IReadOnlyList<GitSubmodule>> tried =
			await super.Submodules().TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(tried.Success);

		foreach (IReadOnlyList<GitSubmodule> submodules in new[] { executed, tried.Value! })
		{
			Assert.AreEqual(2, submodules.Count);

			GitSubmodule configured = submodules.Single(s => s.Path == "libs/sub".As<RelativeDirectoryPath>());
			Assert.AreEqual(GitSubmoduleState.InSync, configured.State);
			Assert.AreEqual(configured.Sha, configured.CheckedOutSha);

			GitSubmodule unmapped = submodules.Single(s => s.Path == "inner".As<RelativeDirectoryPath>());
			Assert.AreEqual(GitSubmoduleState.Unknown, unmapped.State);
			Assert.IsNull(unmapped.CheckedOutSha);
		}
	}

	[TestMethod]
	public async Task IsClonedReportsASubmoduleCheckoutButNotTheDirectoryHoldingItAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		GitRepository submodule = new() { LocalPath = Path.Join(superDirectory.RootPath, "libs", "sub").As<AbsoluteDirectoryPath>(), ProcessRunner = super.ProcessRunner };
		GitRepository libs = new() { LocalPath = Path.Join(superDirectory.RootPath, "libs").As<AbsoluteDirectoryPath>(), ProcessRunner = super.ProcessRunner };

		Assert.IsTrue(await submodule.IsClonedAsync(cancellationToken).ConfigureAwait(false), "the submodule's checkout");
		Assert.IsFalse(await libs.IsClonedAsync(cancellationToken).ConfigureAwait(false), "the superproject directory holding it");
	}

	[TestMethod]
	public async Task ReportsTheGitlinkAndTheCheckoutSeparatelyWhenTheyDivergeAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitSubmodule> before =
			await super.Submodules().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Commit inside the submodule's own working directory. The superproject's gitlink does not
		// move, so the two ids diverge — which is the whole reason the model carries both.
		GitRepository checkout = new()
		{
			// Path.Join rather than Path.Combine: the intent is "append these segments to this base",
			// and Combine resets to a later segment if one is ever rooted.
			LocalPath = System.IO.Path.Join(superDirectory.RootPath, "libs", "sub").As<AbsoluteDirectoryPath>(),
			ProcessRunner = super.ProcessRunner,
		};

		await IntegrationGitFixture.ConfigureIdentityAsync(checkout, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		// A single relative literal: WriteFile combines it under the fixture root itself, and git and
		// both platforms accept a forward slash here.
		superDirectory.WriteFile("libs/sub/s.txt", "two\n");
		_ = await checkout.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit moved = await checkout.Commit("c2".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitSubmodule> after =
			await super.Submodules().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(GitSubmoduleState.DifferentCommit, after[0].State);

		// The gitlink is unchanged — the superproject still records what it always did.
		Assert.AreEqual(before[0].Sha, after[0].Sha);

		// The checkout is the new commit, and it is not the gitlink.
		Assert.AreEqual(moved.Sha, after[0].CheckedOutSha);
		Assert.AreNotEqual(after[0].Sha, after[0].CheckedOutSha);
	}

	[TestMethod]
	[DataRow("log")]
	[DataRow("diff")]
	public async Task PatchReportsAMovedSubmoduleAsItsGitlinkWhateverDiffSubmoduleSaysAsync(string format)
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		// Move the submodule's checkout on by a commit, so the superproject sees its gitlink change.
		GitRepository checkout = new()
		{
			LocalPath = System.IO.Path.Join(superDirectory.RootPath, "libs", "sub").As<AbsoluteDirectoryPath>(),
			ProcessRunner = super.ProcessRunner,
		};

		await IntegrationGitFixture.ConfigureIdentityAsync(checkout, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		superDirectory.WriteFile("libs/sub/s.txt", "two\n");
		_ = await checkout.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await checkout.Commit("c2".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Written into the superproject's own config, which is the nearest scope git reads it from.
		_ = await new GitTextBuilder(super.ProcessRunner!, super.LocalPath, "config", "diff.submodule", format)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitPatch patch = await super.Patch().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// "log" left the change out entirely, and "diff" reported libs/sub/s.txt in its place
		// (ktsu-dev/GitIntegration#124).
		GitFilePatch file = patch.Files.Single();
		Assert.AreEqual("libs/sub".As<RelativeFilePath>(), file.Path);

		_ = await super.Apply(file.PatchFor(file.Hunks)).ToIndex().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitPatch staged = await super.Patch().Staged().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("libs/sub".As<RelativeFilePath>(), staged.Files.Single().Path);
	}

	[TestMethod]
	public async Task PatchLeavesOutASubmoduleThatIsOnlyDirtyAsync()
	{
		// A submodule with uncommitted edits but an unmoved HEAD came out as a "-dirty" gitlink hunk
		// that Apply().ToIndex() staged with exit 0 while changing nothing, so "Stage hunk" in a
		// source-control view succeeded forever (ktsu-dev/GitIntegration#173). Status() and Diff()
		// still report the submodule, so a caller can see it has work in it.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		superDirectory.WriteFile("libs/sub/s.txt", "edited\n");
		superDirectory.WriteFile("libs/sub/untracked.txt", "new\n");

		RelativeFilePath submodulePath = "libs/sub".As<RelativeFilePath>();

		IReadOnlyList<GitDiffEntry> diff = await super.Diff().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.Contains(entry => entry.Path == submodulePath, diff, "The fixture must dirty the submodule, or this proves nothing.");

		GitPatch patch = await super.Patch().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsEmpty(patch.Files, "Patch() handed out a hunk that stages nothing.");
	}

	[TestMethod]
	public async Task PatchStagesASubmoduleThatMovedAndIsDirtyAsync()
	{
		// Moved and dirty: the gitlink change is still in the patch, and staging it records the new
		// commit (ktsu-dev/GitIntegration#173).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		GitRepository checkout = new()
		{
			LocalPath = Path.Join(superDirectory.RootPath, "libs", "sub").As<AbsoluteDirectoryPath>(),
			ProcessRunner = super.ProcessRunner,
		};
		await IntegrationGitFixture.ConfigureIdentityAsync(checkout, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);
		GitCommitSha moved = await CommitInSubmoduleAsync(checkout, superDirectory, Main, "two\n", cancellationToken).ConfigureAwait(false);
		superDirectory.WriteFile("libs/sub/untracked.txt", "new\n");

		GitPatch patch = await super.Patch().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitFilePatch file = patch.Files.Single();
		Assert.AreEqual("libs/sub".As<RelativeFilePath>(), file.Path);

		_ = await super.Apply(file.PatchFor(file.Hunks)).ToIndex().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		string entry = await new GitTextBuilder(super.ProcessRunner!, super.LocalPath, "ls-files", "-s", "--", "libs/sub")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		StringAssert.Contains(entry, moved.WeakString, "Staging the hunk did not record the submodule's new commit.");
	}

	[TestMethod]
	public async Task WithDepthIsIgnoredForALocalPathSubmoduleButNotForAFileUrlAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);

		// Three commits, so a shallow clone and a full one differ.
		foreach (string message in new[] { "c2", "c3" })
		{
			subDirectory.WriteFile("s.txt", message + "\n");
			_ = await sub.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
			_ = await sub.Commit(message.As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		}

		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);
		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		// The documented limit: a local-path URL makes git clone locally, and the depth is dropped.
		(GitProcessResult local, string localShallow, string localCount) =
			await CloneAndUpdateWithDepthOneAsync(super, superDirectory, url: null, cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(local.Success, $"submodule update failed: {local.StandardError}");
		StringAssert.Contains(local.StandardError, "--depth is ignored in local clones");
		Assert.AreEqual("false", localShallow);
		Assert.AreEqual("3", localCount);

		// The remedy the remarks give: the same submodule through a file:// URL is shallow.
		string fileUrl = new System.Uri(subDirectory.RootPath).AbsoluteUri;
		(GitProcessResult file, string fileShallow, string fileCount) =
			await CloneAndUpdateWithDepthOneAsync(super, superDirectory, fileUrl, cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(file.Success, $"submodule update failed: {file.StandardError}");
		Assert.AreEqual("true", fileShallow);
		Assert.AreEqual("1", fileCount);
	}

	/// <summary>
	/// Clones <paramref name="super"/> without its submodule, optionally points the submodule at
	/// <paramref name="url"/>, then runs <c>UpdateSubmodules().Initialize().WithDepth(1)</c>.
	/// </summary>
	private static async Task<(GitProcessResult Update, string IsShallow, string Count)> CloneAndUpdateWithDepthOneAsync(
		GitRepository super,
		TemporaryRepository superDirectory,
		string? url,
		CancellationToken cancellationToken)
	{
		using TemporaryRepository cloneDirectory = new();
		IGitProcessRunner runner = super.ProcessRunner!;

		GitProcessResult cloned = await runner.RunAsync(
			new GitProcessRequest { Arguments = ["clone", "--", superDirectory.RootPath, cloneDirectory.RootPath] },
			cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(cloned.Success, $"clone failed: {cloned.StandardError}");

		GitRepository clone = new() { LocalPath = cloneDirectory.Root, ProcessRunner = runner };

		if (url is not null)
		{
			_ = await new GitTextBuilder(runner, clone.LocalPath, "config", "-f", ".gitmodules", "submodule.libs/sub.url", url)
				.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		}

		GitProcessResult updated = await runner.RunAsync(
			new GitProcessRequest
			{
				Arguments =
				[
					"-C", cloneDirectory.RootPath,
					"-c", "protocol.file.allow=always",
					.. clone.UpdateSubmodules().Initialize().WithDepth(1).BuildArguments(),
				],
			},
			cancellationToken).ConfigureAwait(false);

		AbsoluteDirectoryPath checkout = System.IO.Path.Join(cloneDirectory.RootPath, "libs", "sub").As<AbsoluteDirectoryPath>();
		string shallow = await new GitTextBuilder(runner, checkout, "rev-parse", "--is-shallow-repository")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		string count = await new GitTextBuilder(runner, checkout, "rev-list", "--count", "HEAD")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		return (updated, shallow, count);
	}

	[TestMethod]
	public async Task ReportsAnUninitializedSubmoduleAndThenUpdatesItAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();
		using TemporaryRepository cloneDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		// A plain clone leaves the submodule registered but not checked out, which is the state the
		// "-" marker names and the one a caller most needs to be able to detect.
		GitProcessResult cloned = await super.ProcessRunner!.RunAsync(
			new GitProcessRequest
			{
				Arguments =
				[
					"-c", "protocol.file.allow=always",
					"clone", "--", superDirectory.RootPath, cloneDirectory.RootPath,
				],
			},
			cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(cloned.Success, $"clone failed: {cloned.StandardError}");

		GitRepository clone = await IntegrationGitFixture.CreateClient()
			.OpenAsync(cloneDirectory.Root, cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitSubmodule> before =
			await clone.Submodules().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, before.Count);
		Assert.AreEqual(GitSubmoduleState.Uninitialized, before[0].State);

		// Nothing is checked out, so nothing is reported — even though git prints the recorded
		// gitlink again on that line, which would otherwise make this look synchronised.
		Assert.IsNull(before[0].CheckedOutSha);
		Assert.IsNull(before[0].Describe);

		GitProcessResult updated = await clone.ProcessRunner!.RunAsync(
			new GitProcessRequest
			{
				Arguments =
				[
					"-C", cloneDirectory.RootPath,
					"-c", "protocol.file.allow=always",
					.. clone.UpdateSubmodules().Initialize().Recursive().BuildArguments(),
				],
			},
			cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(updated.Success, $"submodule update failed: {updated.StandardError}");

		IReadOnlyList<GitSubmodule> after =
			await clone.Submodules().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(GitSubmoduleState.InSync, after[0].State);
		Assert.AreEqual(after[0].Sha, after[0].CheckedOutSha);
	}

	[TestMethod]
	public async Task ReportsAConflictedSubmoduleOnceWithNoCheckedOutCommitAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		// The submodule's own working copy, as a repository in its own right — the same composition a
		// caller uses to recurse, and the only way to move the gitlink somewhere the superproject can
		// then record.
		GitRepository checkout = new()
		{
			LocalPath = System.IO.Path.Join(superDirectory.RootPath, "libs", "sub").As<AbsoluteDirectoryPath>(),
			ProcessRunner = super.ProcessRunner,
		};

		await IntegrationGitFixture.ConfigureIdentityAsync(checkout, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		// Both branches are cut from the submodule's single commit before either moves, so the two
		// commits below genuinely diverge. git resolves a submodule merge itself when one side is an
		// ancestor of the other, and a merge it can resolve produces no conflict to read.
		GitBranchName ours = "ours".As<GitBranchName>();
		GitBranchName theirs = "theirs".As<GitBranchName>();

		_ = await checkout.CreateBranch(ours).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await checkout.CreateBranch(theirs).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitCommitSha oursSha = await CommitInSubmoduleAsync(
			checkout, superDirectory, ours, "ours\n", cancellationToken).ConfigureAwait(false);
		GitCommitSha theirsSha = await CommitInSubmoduleAsync(
			checkout, superDirectory, theirs, "theirs\n", cancellationToken).ConfigureAwait(false);

		// A branch of the superproject per side, each recording its own gitlink. "other" is the branch
		// the merge runs on, so its gitlink is the one git stages as stage 2.
		GitBranchName other = "other".As<GitBranchName>();
		_ = await super.CreateBranch(other).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await super.Checkout("other".As<GitRefName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		await RecordGitlinkAsync(super, checkout, ours, cancellationToken).ConfigureAwait(false);

		_ = await super.Checkout("main".As<GitRefName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		await RecordGitlinkAsync(super, checkout, theirs, cancellationToken).ConfigureAwait(false);

		_ = await super.Checkout("other".As<GitRefName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// merge is out of scope for this library, so the fixture runs it directly. It is expected to
		// fail: "Recursive merging with submodules currently only supports trivial cases", which is
		// precisely the unmerged index this test needs.
		GitProcessResult merged = await super.ProcessRunner!.RunAsync(
			new GitProcessRequest
			{
				Arguments = ["-C", superDirectory.RootPath, "merge", "--no-edit", "main"],
			},
			cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(merged.Success, "the submodule merge was expected to conflict but succeeded");

		IReadOnlyList<GitSubmodule> submodules =
			await super.Submodules().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// One entry, not one per merge stage: ls-files emits three records for this path, and the
		// directory they all describe exists once.
		Assert.AreEqual(1, submodules.Count);
		Assert.AreEqual("libs/sub".As<RelativeDirectoryPath>(), submodules[0].Path);
		Assert.AreEqual(GitSubmoduleState.Conflicted, submodules[0].State);

		// Stage 2 — what the branch being merged into records — rather than the merge base or theirs.
		Assert.AreEqual(oursSha, submodules[0].Sha);
		Assert.AreNotEqual(theirsSha, submodules[0].Sha);

		// git prints its null object id here. Reporting it verbatim would present forty zeroes as a
		// commit, which is well-formed enough that nothing downstream would question it.
		Assert.IsNull(submodules[0].CheckedOutSha);
	}

	/// <summary>Commits a change on one of the submodule's branches, and reports the commit.</summary>
	private static async Task<GitCommitSha> CommitInSubmoduleAsync(
		GitRepository checkout,
		TemporaryRepository superDirectory,
		GitBranchName branch,
		string contents,
		CancellationToken cancellationToken)
	{
		_ = await checkout.Checkout(branch.WeakString.As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		superDirectory.WriteFile("libs/sub/s.txt", contents);

		_ = await checkout.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitCommit commit = await checkout.Commit(branch.WeakString.As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		return commit.Sha;
	}

	/// <summary>Checks a branch out in the submodule and records the result as the superproject's gitlink.</summary>
	private static async Task RecordGitlinkAsync(
		GitRepository super,
		GitRepository checkout,
		GitBranchName branch,
		CancellationToken cancellationToken)
	{
		_ = await checkout.Checkout(branch.WeakString.As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await super.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await super.Commit($"record {branch.WeakString}".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	[TestMethod]
	public async Task StatusDiffAndPatchReportASubmoduleTheHostIgnoresAsync()
	{
		// diff.ignoreSubmodules is a host setting, and git applies it to status, diff and a patch
		// alike when the command carries no --ignore-submodules of its own. Written into the
		// superproject's own config, the nearest scope, so the host is left alone.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(
			super.ProcessRunner!, super.LocalPath, "config", "diff.ignoreSubmodules", "all")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Unpushed work in the submodule: a new commit, and an untracked file beside it.
		GitRepository checkout = new()
		{
			LocalPath = Path.Join(superDirectory.RootPath, "libs", "sub").As<AbsoluteDirectoryPath>(),
			ProcessRunner = super.ProcessRunner,
		};
		await IntegrationGitFixture.ConfigureIdentityAsync(checkout, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);
		_ = await CommitInSubmoduleAsync(checkout, superDirectory, Main, "two\n", cancellationToken).ConfigureAwait(false);
		superDirectory.WriteFile("libs/sub/untracked.txt", "three\n");

		// Compared as a typed path rather than as text, since the path type spells separators
		// natively and the text differs on Windows.
		RelativeFilePath submodulePath = "libs/sub".As<RelativeFilePath>();

		GitStatus status = await super.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// IsClean is the property a caller reads before discarding a working copy, and true here
		// would mean losing the submodule's commit.
		Assert.IsFalse(status.IsClean, "Status() reported clean because the host ignores submodules.");
		Assert.Contains(entry => entry.Path == submodulePath, status.Entries);

		IReadOnlyList<GitDiffEntry> diff = await super.Diff().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.Contains(entry => entry.Path == submodulePath, diff, "Diff() dropped the submodule.");

		GitPatch patch = await super.Patch().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.Contains(file => file.Path == submodulePath, patch.Files, "Patch() dropped the submodule.");
	}

	/// <summary>
	/// Sets up the scenario of ktsu-dev/GitIntegration#285: branch <c>other</c> records the
	/// submodule's first commit, <c>main</c> records its second, the submodule sits on the second with
	/// an uncommitted edit, and the superproject's config sets <c>submodule.recurse=true</c>.
	/// </summary>
	private static async Task<(GitRepository Super, GitRepository Checkout, GitCommitSha Moved)> CreateRecursingHostAsync(
		TemporaryRepository subDirectory,
		TemporaryRepository superDirectory,
		CancellationToken cancellationToken)
	{
		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);
		_ = await super.CreateBranch("other".As<GitBranchName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository checkout = new()
		{
			LocalPath = Path.Join(superDirectory.RootPath, "libs", "sub").As<AbsoluteDirectoryPath>(),
			ProcessRunner = super.ProcessRunner,
		};
		await IntegrationGitFixture.ConfigureIdentityAsync(checkout, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		GitCommitSha moved = await CommitInSubmoduleAsync(checkout, superDirectory, Main, "two\n", cancellationToken)
			.ConfigureAwait(false);
		_ = await super.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await super.Commit("record c2".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		superDirectory.WriteFile("libs/sub/s.txt", "dirty\n");

		// Written into the superproject's own config, the nearest scope, so the host is left alone.
		_ = await new GitTextBuilder(super.ProcessRunner!, super.LocalPath, "config", "submodule.recurse", "true")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		return (super, checkout, moved);
	}

	[TestMethod]
	public async Task ForcedCheckoutLeavesADirtySubmoduleAloneWhenTheHostRecursesAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		(GitRepository super, GitRepository checkout, GitCommitSha moved) =
			await CreateRecursingHostAsync(subDirectory, superDirectory, cancellationToken).ConfigureAwait(false);

		_ = await super.Checkout("other".As<GitRefName>()).Force().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Recursing would have moved the submodule back to its first commit and reset the edit.
		GitCommitSha head = await checkout.RevParse("HEAD".As<GitRefName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(moved, head, "Force() moved the submodule although recursion was not requested.");
		string contents = await File.ReadAllTextAsync(
			Path.Join(superDirectory.RootPath, "libs", "sub", "s.txt"), cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("dirty\n", contents, "Force() discarded the submodule's uncommitted edit.");
	}

	[TestMethod]
	public async Task CheckoutSucceedsPastADirtySubmoduleWhenTheHostRecursesAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		(GitRepository super, GitRepository checkout, GitCommitSha moved) =
			await CreateRecursingHostAsync(subDirectory, superDirectory, cancellationToken).ConfigureAwait(false);

		// Recursing, git refuses: "Entry 'libs/sub/s.txt' not uptodate. Cannot merge."
		GitResult<GitCompleted> result = await super.Checkout("other".As<GitRefName>())
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(result.Success, $"checkout failed: {result.Error?.StandardError}");

		GitCommitSha head = await checkout.RevParse("HEAD".As<GitRefName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(moved, head);
	}

	[TestMethod]
	[DataRow(false)]
	[DataRow(true)]
	public async Task CommitAllRecordsASubmoduleTheHostIgnoresAsync(bool alongsideAFile)
	{
		// commit --all reads diff.ignoreSubmodules, so "all" left the moved gitlink out: alone it
		// aborted as nothing to commit, and beside another change it was silently dropped
		// (ktsu-dev/GitIntegration#290).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository subDirectory = new();
		using TemporaryRepository superDirectory = new();

		GitRepository sub = await CreateRepositoryAsync(subDirectory, "s.txt", cancellationToken).ConfigureAwait(false);
		GitRepository super = await CreateRepositoryAsync(superDirectory, "m.txt", cancellationToken).ConfigureAwait(false);

		await AddSubmoduleAsync(super, sub.LocalPath!, "libs/sub", cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(
			super.ProcessRunner!, super.LocalPath, "config", "diff.ignoreSubmodules", "all")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository checkout = new()
		{
			LocalPath = Path.Join(superDirectory.RootPath, "libs", "sub").As<AbsoluteDirectoryPath>(),
			ProcessRunner = super.ProcessRunner,
		};
		await IntegrationGitFixture.ConfigureIdentityAsync(checkout, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);
		GitCommitSha moved = await CommitInSubmoduleAsync(checkout, superDirectory, Main, "two\n", cancellationToken)
			.ConfigureAwait(false);

		if (alongsideAFile)
		{
			superDirectory.WriteFile("m.txt", "two\n");
		}

		_ = await super.Commit("commit all".As<GitCommitMessage>()).StageTrackedFiles()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitSubmodule> submodules =
			await super.Submodules().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(moved, submodules.Single().Sha, "The commit left out the submodule's new gitlink.");

		GitStatus status = await super.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(status.IsClean, "Status() still reports a change the commit should have recorded.");
	}

	[TestMethod]
	public async Task ReportsNoSubmodulesForARepositoryWithNoneAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await CreateRepositoryAsync(temporary, "m.txt", cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitSubmodule> submodules =
			await repository.Submodules().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(0, submodules.Count);
	}

	public TestContext TestContext { get; set; } = null!;
}
