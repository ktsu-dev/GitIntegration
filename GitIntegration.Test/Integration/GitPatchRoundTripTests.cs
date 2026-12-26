// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using ktsu.Semantics.Strings;

/// <summary>
/// Exercises <c>Apply</c> against a real git binary: the round trip that proves the model, the
/// parser, and the builder kept every byte of a patch between reading it and staging it back.
/// </summary>
[TestClass]
[TestCategory("Integration")]
public class GitPatchRoundTripTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();
	private static readonly string[] ExpectedUnmergedPaths = ["bin.dat", "d.txt"];

	[TestMethod]
	public async Task StagingOneHunkLeavesTheOtherUnstagedAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		// Seed a ten-line file, commit it, then change the second and the tenth line so the diff
		// has two separate hunks.
		GitInitResult init = await client.Init(repository.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		await IntegrationGitFixture.ConfigureIdentityAsync(
			init.Repository, AuthorName, AuthorEmail, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		string[] lines = [.. Enumerable.Range(1, 10).Select(number => $"line {number}")];
		repository.WriteFile("f.txt", string.Join('\n', lines) + "\n");
		_ = await init.Repository.Add().All()
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		_ = await init.Repository.Commit("seed".As<GitCommitMessage>())
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		lines[1] = "line 2 changed";
		lines[9] = "line 10 changed";
		repository.WriteFile("f.txt", string.Join('\n', lines) + "\n");

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);

		GitPatch patch = await opened.Patch().WithContext(1).ExecuteAsync().ConfigureAwait(false);
		GitFilePatch file = patch.Files.Single();

		Assert.AreEqual(2, file.Hunks.Count, "The fixture must produce two hunks, or this proves nothing.");

		_ = await opened.Apply(file.PatchFor([file.Hunks[0]])).ToIndex().ExecuteAsync().ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> staged = await opened.Diff().Staged().WithLineCounts()
			.ExecuteAsync().ConfigureAwait(false);
		IReadOnlyList<GitDiffEntry> unstaged = await opened.Diff().WithLineCounts()
			.ExecuteAsync().ConfigureAwait(false);

		Assert.AreEqual(1, staged.Single().Insertions);
		Assert.AreEqual(1, unstaged.Single().Insertions);
	}

	[TestMethod]
	public async Task UnstagingOneHunkOfAStagedRenameKeepsTheRenameAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		GitRepository seeded = await SeedAsync(client, repository, []).ConfigureAwait(false);

		string[] lines = [.. Enumerable.Range(1, 30).Select(number => $"{number}")];
		repository.WriteFile("a", string.Join('\n', lines) + "\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		// Rename a to b, change lines 2 and 28 of b, and stage all of it.
		repository.DeleteFile("a");
		lines[1] = "2 changed";
		lines[27] = "28 changed";
		repository.WriteFile("b", string.Join('\n', lines) + "\n");
		_ = await seeded.Add().All()
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);

		GitFilePatch file = (await opened.Patch().Staged().DetectRenames().ExecuteAsync().ConfigureAwait(false)).Files.Single();

		Assert.AreEqual("a", file.OriginalPath?.WeakString, "The fixture must stage a rename, or this proves nothing.");
		Assert.AreEqual(2, file.Hunks.Count, "The fixture must produce two hunks, or this proves nothing.");

		_ = await opened.Apply(file.PatchFor([file.Hunks[0]])).ToIndex().Reversed().ExecuteAsync().ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> staged = await opened.Diff().Staged().DetectRenames().WithLineCounts()
			.ExecuteAsync().ConfigureAwait(false);
		IReadOnlyList<GitDiffEntry> unstaged = await opened.Diff().WithLineCounts()
			.ExecuteAsync().ConfigureAwait(false);

		GitDiffEntry rename = staged.Single();
		Assert.AreEqual(GitChangeKind.Renamed, rename.Kind);
		Assert.AreEqual("b", rename.Path.WeakString);
		Assert.AreEqual("a", rename.OriginalPath?.WeakString);
		Assert.AreEqual(1, rename.Insertions, "Only the line-28 change stays staged.");

		GitDiffEntry pending = unstaged.Single();
		Assert.AreEqual("b", pending.Path.WeakString);
		Assert.AreEqual(1, pending.Insertions, "Only the line-2 change was unstaged.");
	}

	[TestMethod]
	public async Task UnstagingOneHunkKeepsAStagedModeChangeAsync()
	{
		// A staged edit plus chmod +x: unstaging one hunk must leave the executable bit staged, as it
		// leaves the other hunk (ktsu-dev/GitIntegration#272). update-index --chmod sets the index mode
		// directly, so this holds on Windows too, where core.filemode is false.
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		GitRepository seeded = await SeedAsync(client, repository, []).ConfigureAwait(false);

		string[] lines = [.. Enumerable.Range(1, 30).Select(number => $"{number}")];
		repository.WriteFile("f.sh", string.Join('\n', lines) + "\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		lines[1] = "2 changed";
		lines[27] = "28 changed";
		repository.WriteFile("f.sh", string.Join('\n', lines) + "\n");
		_ = await seeded.Add().All()
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		await RunGitAsync(seeded, "update-index", "--chmod=+x", "f.sh").ConfigureAwait(false);

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);
		GitFilePatch file = (await opened.Patch().Staged().ExecuteAsync().ConfigureAwait(false)).Files.Single();

		Assert.AreEqual(2, file.Hunks.Count, "The fixture must produce two hunks, or this proves nothing.");
		StringAssert.Contains(file.Header, "new mode 100755", "The fixture must stage a mode change, or this proves nothing.");

		_ = await opened.Apply(file.PatchFor([file.Hunks[0]])).ToIndex().Reversed().ExecuteAsync().ConfigureAwait(false);

		Assert.AreEqual("100755", await ReadIndexModeAsync(opened, "f.sh").ConfigureAwait(false));

		IReadOnlyList<GitDiffEntry> staged = await opened.Diff().Staged().WithLineCounts()
			.ExecuteAsync().ConfigureAwait(false);
		Assert.AreEqual(1, staged.Single().Insertions, "Only the line-28 change stays staged.");

		// Every hunk still carries the whole header, so unstaging the rest takes the mode with it.
		GitFilePatch rest = (await opened.Patch().Staged().ExecuteAsync().ConfigureAwait(false)).Files.Single();
		_ = await opened.Apply(rest.PatchFor(rest.Hunks)).ToIndex().Reversed().ExecuteAsync().ConfigureAwait(false);

		Assert.AreEqual("100644", await ReadIndexModeAsync(opened, "f.sh").ConfigureAwait(false));
	}

	[TestMethod]
	public async Task StagingOneHunkLeavesAnUnstagedModeChangeUnstagedAsync()
	{
		// The mirror image of the test above: an unstaged edit plus chmod +x, and one hunk staged.
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("A working-tree mode change needs a filesystem with an executable bit.");
			return;
		}

		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		GitRepository seeded = await SeedAsync(client, repository, [("core.filemode", "true")]).ConfigureAwait(false);

		string[] lines = [.. Enumerable.Range(1, 30).Select(number => $"{number}")];
		repository.WriteFile("f.sh", string.Join('\n', lines) + "\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		lines[1] = "2 changed";
		lines[27] = "28 changed";
		repository.WriteFile("f.sh", string.Join('\n', lines) + "\n");
		File.SetUnixFileMode(
			Path.Join(repository.Root.WeakString, "f.sh"),
			UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
			UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
			UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);
		GitFilePatch file = (await opened.Patch().ExecuteAsync().ConfigureAwait(false)).Files.Single();

		Assert.AreEqual(2, file.Hunks.Count, "The fixture must produce two hunks, or this proves nothing.");
		StringAssert.Contains(file.Header, "new mode 100755", "The fixture must change the mode, or this proves nothing.");

		_ = await opened.Apply(file.PatchFor([file.Hunks[0]])).ToIndex().ExecuteAsync().ConfigureAwait(false);

		Assert.AreEqual("100644", await ReadIndexModeAsync(opened, "f.sh").ConfigureAwait(false));

		IReadOnlyList<GitDiffEntry> staged = await opened.Diff().Staged().WithLineCounts()
			.ExecuteAsync().ConfigureAwait(false);
		Assert.AreEqual(1, staged.Single().Insertions, "Only the line-2 change was staged.");
	}

	[TestMethod]
	public async Task CheckedReportsFailureWhenTheWorkingTreeMovedAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		// Seed and commit a file, then change it without staging the change.
		GitInitResult init = await client.Init(repository.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		await IntegrationGitFixture.ConfigureIdentityAsync(
			init.Repository, AuthorName, AuthorEmail, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		repository.WriteFile("f.txt", "one\ntwo\nthree\n");
		_ = await init.Repository.Add().All()
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		_ = await init.Repository.Commit("seed".As<GitCommitMessage>())
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		repository.WriteFile("f.txt", "one\nCHANGED\nthree\n");

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);
		GitFilePatch file = (await opened.Patch().ExecuteAsync().ConfigureAwait(false)).Files.Single();
		string text = file.PatchFor(file.Hunks);

		repository.WriteFile("f.txt", "something else entirely\n");

		// Not ToIndex(): --cached checks only the index entry, which nothing here has touched
		// since the patch was read, so it would always apply cleanly and prove nothing. Checking
		// the default target is what actually sees the working tree that moved.
		GitResult<GitCompleted> result = await opened.Apply(text).Checked()
			.TryExecuteAsync().ConfigureAwait(false);

		Assert.IsFalse(result.Success, "A caller's refusal depends on this reporting failure rather than throwing.");

		string workingTree = await File.ReadAllTextAsync(
			Path.Join(repository.RootPath, "f.txt"),
			TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.AreEqual(
			"something else entirely\n",
			workingTree,
			"--check must change nothing: the working tree is what it reads, so it is what --check could have disturbed.");
	}

	[TestMethod]
	public async Task CheckedReportsFailureWhenTheIndexMovedAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		// Seed and commit a file, then change it without staging the change.
		GitInitResult init = await client.Init(repository.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		await IntegrationGitFixture.ConfigureIdentityAsync(
			init.Repository, AuthorName, AuthorEmail, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		repository.WriteFile("f.txt", "one\ntwo\nthree\n");
		_ = await init.Repository.Add().All()
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		_ = await init.Repository.Commit("seed".As<GitCommitMessage>())
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		repository.WriteFile("f.txt", "one\nCHANGED\nthree\n");

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);
		GitFilePatch file = (await opened.Patch().ExecuteAsync().ConfigureAwait(false)).Files.Single();
		string text = file.PatchFor(file.Hunks);

		// Stage a different edit to the same line, so the index no longer holds the content the
		// patch's preimage expects. --cached never reads the working tree, so only moving the
		// index this way can make ToIndex().Checked() refuse.
		repository.WriteFile("f.txt", "one\nDIFFERENT\nthree\n");
		_ = await opened.Add().All().ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		GitResult<GitCompleted> result = await opened.Apply(text).ToIndex().Checked()
			.TryExecuteAsync().ConfigureAwait(false);

		Assert.IsFalse(result.Success, "A caller's refusal depends on this reporting failure rather than throwing.");

		string indexContent = await new GitTextBuilder(opened.ProcessRunner!, opened.LocalPath, "show", ":f.txt")
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.AreEqual(
			"one\nDIFFERENT\nthree",
			indexContent,
			"--check must change nothing: the index should still hold what was staged, not the patch's content.");
	}

	[TestMethod]
	public async Task CarriesCarriageReturnsThroughTheRealRunnerAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		GitRepository seeded = await SeedAsync(
			client,
			repository,
			[("core.autocrlf", "false"), ("core.eol", "lf")]).ConfigureAwait(false);

		repository.WriteFile("f.txt", "one\r\ntwo\r\nthree\r\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		repository.WriteFile("f.txt", "one\r\nTWO\r\nthree\r\n");

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);
		GitFilePatch file = (await opened.Patch().ExecuteAsync().ConfigureAwait(false)).Files.Single();

		StringAssert.Contains(
			file.Hunks.Single().Text,
			"\r",
			StringComparison.Ordinal,
			"The fixture tier proves the parser keeps carriage returns. Only the real runner proves the process boundary does.");

		_ = await opened.Apply(file.PatchFor(file.Hunks)).ToIndex().ExecuteAsync().ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> unstaged = await opened.Diff().ExecuteAsync().ConfigureAwait(false);

		Assert.AreEqual(
			0,
			unstaged.Count,
			"The index now matches the working tree byte for byte. A carriage return lost anywhere between reading the patch and staging it would leave a difference here.");
	}

	[TestMethod]
	public async Task RoundTripsUnderHostileDiffConfigurationAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		// Each of these three rewrites the diff into a shape a reader that trusts git's defaults
		// cannot handle: two change the a/ and b/ path prefixes the header is found by, and the
		// third prints an empty context line as a bare newline that ends the hunk body early.
		GitRepository seeded = await SeedAsync(
			client,
			repository,
			[
				("diff.noprefix", "true"),
				("diff.mnemonicPrefix", "true"),
				("diff.suppressBlankEmpty", "true"),
			]).ConfigureAwait(false);

		repository.WriteFile("f.txt", "one\n\ntwo\nthree\nfour\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		repository.WriteFile("f.txt", "one\n\ntwo\nthree\nFOUR\n");

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);
		GitFilePatch file = (await opened.Patch().ExecuteAsync().ConfigureAwait(false)).Files.Single();

		Assert.AreEqual("f.txt", file.Path.WeakString);
		StringAssert.Contains(
			file.Hunks.Single().Text,
			"FOUR",
			StringComparison.Ordinal,
			"A hunk truncated at the blank context line would stop before the change itself.");

		_ = await opened.Apply(file.PatchFor(file.Hunks)).ToIndex().ExecuteAsync().ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> unstaged = await opened.Diff().ExecuteAsync().ConfigureAwait(false);

		Assert.AreEqual(
			0,
			unstaged.Count,
			"The patch read under this configuration has to apply back cleanly, or the verbs work only for users whose git is configured the way the tests assume.");
	}

	[TestMethod]
	public async Task RoundTripsUnderZeroContextConfigurationAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		// diff.context=0 makes a plain git diff emit zero-context hunks, which git apply refuses
		// without --unidiff-zero.
		GitRepository seeded = await SeedAsync(client, repository, [("diff.context", "0")]).ConfigureAwait(false);

		string[] lines = [.. Enumerable.Range(1, 50).Select(number => $"line {number}")];
		repository.WriteFile("f.txt", string.Join('\n', lines) + "\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		lines[24] = "line 25 changed";
		repository.WriteFile("f.txt", string.Join('\n', lines) + "\n");

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);
		GitFilePatch file = (await opened.Patch().ExecuteAsync().ConfigureAwait(false)).Files.Single();

		_ = await opened.Apply(file.PatchFor(file.Hunks)).ToIndex().ExecuteAsync().ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> unstaged = await opened.Diff().ExecuteAsync().ConfigureAwait(false);

		Assert.AreEqual(
			0,
			unstaged.Count,
			"A patch read with no WithContext call must still apply, whatever diff.context the host sets.");
	}

	[TestMethod]
	public async Task KeepsNearbyChangesInSeparateHunksUnderInterHunkContextConfigurationAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		// diff.interHunkContext=10 makes git fuse hunks up to ten lines apart, which turned the two
		// edits below into one hunk (ktsu-dev/GitIntegration#286).
		GitRepository seeded = await SeedAsync(client, repository, [("diff.interHunkContext", "10")]).ConfigureAwait(false);

		string[] lines = [.. Enumerable.Range(1, 30).Select(number => $"{number}")];
		repository.WriteFile("f.txt", string.Join('\n', lines) + "\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		lines[4] = "5 changed";
		lines[14] = "15 changed";
		repository.WriteFile("f.txt", string.Join('\n', lines) + "\n");

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);
		GitFilePatch file = (await opened.Patch().ExecuteAsync().ConfigureAwait(false)).Files.Single();

		Assert.AreEqual(2, file.Hunks.Count, "The host's diff.interHunkContext fused two independent edits into one hunk.");

		_ = await opened.Apply(file.PatchFor([file.Hunks[0]])).ToIndex().ExecuteAsync().ConfigureAwait(false);

		GitFilePatch staged = (await opened.Patch().Staged().ExecuteAsync().ConfigureAwait(false)).Files.Single();
		string[] stagedChanges = [.. staged.Hunks.SelectMany(hunk => hunk.Lines)
			.Where(line => line.Kind == GitPatchLineKind.Added)
			.Select(line => line.Text)];

		Assert.AreEqual("5 changed", stagedChanges.Single(), "Staging the first hunk must stage line 5 alone.");
	}

	[TestMethod]
	[DataRow("true")]
	[DataRow("false")]
	[DataRow("copies")]
	public async Task DiffReportsAStagedRenameAsPatchDoesWhateverTheHostsDiffRenamesAsync(string diffRenames)
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		GitRepository seeded = await SeedAsync(client, repository, [("diff.renames", diffRenames)]).ConfigureAwait(false);

		repository.WriteFile("old.txt", "one\ntwo\nthree\nfour\nfive\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		repository.DeleteFile("old.txt");
		repository.WriteFile("new.txt", "one\ntwo\nthree\nfour\nfive\n");
		_ = await seeded.Add().All().ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);

		// Without DetectRenames, Diff() must agree with Patch(): a delete and an add, never a rename or
		// a copy — a staging UI pairs the file list from one with the hunks from the other.
		IReadOnlyList<GitDiffEntry> plain = await opened.Diff().Staged().ExecuteAsync().ConfigureAwait(false);
		GitPatch patch = await opened.Patch().Staged().ExecuteAsync().ConfigureAwait(false);

		CollectionAssert.AreEquivalent(
			patch.Files.Select(file => (file.Kind, file.Path.WeakString)).ToArray(),
			plain.Select(entry => (entry.Kind, entry.Path.WeakString)).ToArray(),
			$"Diff() and Patch() disagree with diff.renames={diffRenames}.");
		CollectionAssert.AreEquivalent(
			new[] { GitChangeKind.Added, GitChangeKind.Deleted },
			plain.Select(entry => entry.Kind).ToArray());

		IReadOnlyList<GitDiffEntry> detected =
			await opened.Diff().Staged().DetectRenames().ExecuteAsync().ConfigureAwait(false);
		GitDiffEntry renamed = detected.Single();

		Assert.AreEqual(GitChangeKind.Renamed, renamed.Kind);
		Assert.AreEqual("old.txt", renamed.OriginalPath?.WeakString);
	}

	[TestMethod]
	public async Task ReportsAStagedRenameAsDeleteAndAddUnlessRequestedAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();

		GitRepository seeded = await SeedAsync(client, repository, [("diff.renames", "copies")]).ConfigureAwait(false);

		repository.WriteFile("old.txt", "one\ntwo\nthree\nfour\nfive\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		repository.DeleteFile("old.txt");
		repository.WriteFile("new.txt", "one\ntwo\nthree\nfour\nfive\n");
		_ = await seeded.Add().All().ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);

		GitPatch plain = await opened.Patch().Staged().ExecuteAsync().ConfigureAwait(false);

		Assert.AreEqual(2, plain.Files.Count, "Without DetectRenames the rename is a delete and an add.");
		Assert.IsFalse(plain.Files.Any(file => file.Kind == GitChangeKind.Renamed));

		GitPatch detected = await opened.Patch().Staged().DetectRenames().ExecuteAsync().ConfigureAwait(false);
		GitFilePatch renamed = detected.Files.Single();

		Assert.AreEqual(GitChangeKind.Renamed, renamed.Kind);
		Assert.AreEqual("old.txt", renamed.OriginalPath?.WeakString);
	}

	/// <summary>
	/// Creates an empty repository with the fixture identity and any extra configuration a test
	/// needs, before anything is committed.
	/// </summary>
	/// <param name="client">The client to initialize through.</param>
	/// <param name="repository">The throwaway directory to initialize in.</param>
	/// <param name="configuration">Extra config keys and values to pin locally.</param>
	/// <returns>The initialized repository.</returns>
	private async Task<GitRepository> SeedAsync(
		GitClient client,
		TemporaryRepository repository,
		IEnumerable<(string Key, string Value)> configuration)
	{
		GitInitResult init = await client.Init(repository.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		await IntegrationGitFixture.ConfigureIdentityAsync(
			init.Repository, AuthorName, AuthorEmail, TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		foreach ((string key, string value) in configuration)
		{
			_ = await new GitTextBuilder(init.Repository.ProcessRunner!, init.Repository.LocalPath, "config", key, value)
				.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		}

		return init.Repository;
	}

	[TestMethod]
	public async Task PatchAndDiffAgreeOnUnmergedPathsAfterABinaryAndAModifyDeleteConflictAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		GitRepository seeded = await SeedAsync(client, repository, []).ConfigureAwait(false);

		// Both sides change bin.dat, which git cannot merge as text, and one side deletes d.txt
		// while the other modifies it. Neither conflict produces a @@@ hunk.
		repository.WriteFile("bin.dat", "\0\u0001base");
		repository.WriteFile("d.txt", "1\n2\n3\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		await RunGitAsync(seeded, "checkout", "-q", "-b", "other").ConfigureAwait(false);
		repository.WriteFile("bin.dat", "\0\u0001other");
		repository.WriteFile("d.txt", "1\n2\n3\n4\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		await RunGitAsync(seeded, "checkout", "-q", "main").ConfigureAwait(false);
		repository.WriteFile("bin.dat", "\0\u0001main");
		repository.DeleteFile("d.txt");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		// merge is out of scope for this library, so the fixture runs it directly. It is expected
		// to fail, leaving both paths unmerged.
		GitProcessResult merged = await seeded.ProcessRunner!.RunAsync(
			new GitProcessRequest { Arguments = ["-C", repository.RootPath, "merge", "--no-edit", "other"] },
			TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(merged.Success, "the merge was expected to conflict but succeeded");

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> diff = await opened.Diff().ExecuteAsync().ConfigureAwait(false);
		GitPatch patch = await opened.Patch().ExecuteAsync().ConfigureAwait(false);

		string[] diffUnmerged = [.. diff
			.Where(entry => entry.Kind == GitChangeKind.Unmerged)
			.Select(entry => entry.Path.WeakString)
			.Order(StringComparer.Ordinal)];
		string[] patchUnmerged = [.. patch.Files
			.Where(file => file.Kind == GitChangeKind.Unmerged && file.IsConflicted)
			.Select(file => file.Path.WeakString)
			.Order(StringComparer.Ordinal)];

		CollectionAssert.AreEqual(ExpectedUnmergedPaths, diffUnmerged, "the fixture must leave both conflicts");
		CollectionAssert.AreEqual(diffUnmerged, patchUnmerged);
		Assert.IsTrue(patch.Files.All(file => file.Hunks.Count == 0));
	}

	[TestMethod]
	public async Task DiffReportsATextConflictOnceAlongsideABinaryAndAModifyDeleteConflictAsync()
	{
		await IntegrationGitFixture.RequireGitAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		using TemporaryRepository repository = new();
		GitClient client = IntegrationGitFixture.CreateClient();
		GitRepository seeded = await SeedAsync(client, repository, []).ConfigureAwait(false);

		// t.txt is a plain text conflict, for which git prints an unmerged record and then an M record
		// for the same path. bin.dat and d.txt are the conflicts that print only the unmerged record.
		repository.WriteFile("t.txt", "a\nb\n");
		repository.WriteFile("bin.dat", "\0\u0001base");
		repository.WriteFile("d.txt", "1\n2\n3\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		await RunGitAsync(seeded, "checkout", "-q", "-b", "other").ConfigureAwait(false);
		repository.WriteFile("t.txt", "a\nother\n");
		repository.WriteFile("bin.dat", "\0\u0001other");
		repository.WriteFile("d.txt", "1\n2\n3\n4\n");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		await RunGitAsync(seeded, "checkout", "-q", "main").ConfigureAwait(false);
		repository.WriteFile("t.txt", "a\nmain\n");
		repository.WriteFile("bin.dat", "\0\u0001main");
		repository.DeleteFile("d.txt");
		await CommitAllAsync(seeded).ConfigureAwait(false);

		GitProcessResult merged = await seeded.ProcessRunner!.RunAsync(
			new GitProcessRequest { Arguments = ["-C", repository.RootPath, "merge", "--no-edit", "other"] },
			TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(merged.Success, "the merge was expected to conflict but succeeded");

		GitRepository opened = await client.OpenAsync(repository.Root).ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> diff = await opened.Diff().ExecuteAsync().ConfigureAwait(false);
		IReadOnlyList<GitDiffEntry> counted = await opened.Diff().WithLineCounts().ExecuteAsync().ConfigureAwait(false);
		GitPatch patch = await opened.Patch().ExecuteAsync().ConfigureAwait(false);

		string[] expected = ["bin.dat", "d.txt", "t.txt"];

		foreach (IReadOnlyList<GitDiffEntry> entries in new[] { diff, counted })
		{
			Assert.AreEqual(patch.Files.Count, entries.Count);
			Assert.IsTrue(entries.All(entry => entry.Kind == GitChangeKind.Unmerged));
			CollectionAssert.AreEqual(
				expected,
				entries.Select(entry => entry.Path.WeakString).Order(StringComparer.Ordinal).ToArray());
		}
	}

	/// <summary>Runs a git command this library has no verb for, failing the test if git fails.</summary>
	/// <param name="repository">The repository to run in.</param>
	/// <param name="arguments">The git arguments, after <c>-C &lt;root&gt;</c>.</param>
	private async Task RunGitAsync(GitRepository repository, params string[] arguments)
	{
		GitProcessResult result = await repository.ProcessRunner!.RunAsync(
			new GitProcessRequest { Arguments = ["-C", repository.LocalPath!.WeakString, .. arguments] },
			TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsTrue(result.Success, $"git {string.Join(' ', arguments)} failed");
	}

	/// <summary>Reads the mode the index records for a path, as <c>ls-files -s</c> prints it.</summary>
	/// <param name="repository">The repository to read.</param>
	/// <param name="path">The path to look up.</param>
	/// <returns>The six-digit octal mode.</returns>
	private async Task<string> ReadIndexModeAsync(GitRepository repository, string path)
	{
		string entry = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "ls-files", "-s", "--", path)
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		return entry.Split(' ')[0];
	}

	/// <summary>Stages everything in the working tree and commits it.</summary>
	/// <param name="repository">The repository to commit in.</param>
	private async Task CommitAllAsync(GitRepository repository)
	{
		_ = await repository.Add().All()
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
		_ = await repository.Commit("seed".As<GitCommitMessage>())
			.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);
	}

	public TestContext TestContext { get; set; } = null!;
}
