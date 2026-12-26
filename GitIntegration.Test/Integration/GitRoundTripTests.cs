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
/// Exercises the verbs against a real git binary, in a throwaway repository per test.
/// </summary>
/// <remarks>
/// Marked as integration tests and skipped when git is not on PATH, so a contributor who has not
/// installed git still sees a green suite rather than a wall of failures. Setting
/// <see cref="IntegrationGitFixture.RequiredEnvironmentVariable"/> reverses that and makes a missing
/// git a hard failure, which is what CI does — a runner without git must not report success having
/// tested nothing.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class GitRoundTripTests
{
	private static readonly GitAuthorName AuthorName = "Fixture Author".As<GitAuthorName>();
	private static readonly GitAuthorEmail AuthorEmail = "fixture@example.com".As<GitAuthorEmail>();

	/// <summary>
	/// Initializes a repository with a deterministic identity and initial branch.
	/// </summary>
	/// <remarks>
	/// The identity is written into the repository's own config rather than taken from the host,
	/// so the tests neither depend on a configured user nor disturb one. The initial branch is
	/// named explicitly for the same reason: <c>init.defaultBranch</c> varies by machine.
	/// </remarks>
	private static async Task<GitRepository> InitializeAsync(
		TemporaryRepository temporary,
		CancellationToken cancellationToken)
	{
		GitClient client = IntegrationGitFixture.CreateClient();

		GitInitResult init = await client
			.Init(temporary.Root)
			.WithInitialBranch("main".As<GitBranchName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(init.AlreadyExisted);

		GitRepository repository = init.Repository;

		await IntegrationGitFixture.ConfigureIdentityAsync(repository, AuthorName, AuthorEmail, cancellationToken)
			.ConfigureAwait(false);

		return repository;
	}

	[TestMethod]
	public async Task InitCreatesARepositoryAndReportsItAsFreshAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(await repository.IsClonedAsync(cancellationToken).ConfigureAwait(false));
	}

	[TestMethod]
	public async Task InitReportsAnExistingRepositoryAsAlreadyExistingAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		_ = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		GitInitResult second = await IntegrationGitFixture.CreateClient()
			.Init(temporary.Root)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(second.AlreadyExisted);
	}

	[TestMethod]
	public async Task InitReportsASeparateGitDirRepositoryAsAlreadyExistingAsync()
	{
		// The target's .git is a file pointing at a git directory elsewhere, so --git-dir prints an
		// absolute path, as it does for an ancestor; git re-initializes it all the same.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository separateGitDir = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);
		IGitProcessRunner runner = repository.ProcessRunner!;

		string gitDir = Path.Join(separateGitDir.RootPath, "sg");
		_ = await new GitTextBuilder(runner, temporary.Root, "init", "--separate-git-dir", gitDir, "s")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(Path.Join(temporary.RootPath, "s").As<AbsoluteDirectoryPath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(init.AlreadyExisted);
	}

	[TestMethod]
	public async Task InitReportsALinkedWorktreeAsAlreadyExistingAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository worktreeParent = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		string worktree = Path.Join(worktreeParent.RootPath, "wt");
		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "worktree", "add", worktree)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(worktree.As<AbsoluteDirectoryPath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsTrue(init.AlreadyExisted);
	}

	[TestMethod]
	public async Task AddWorktreeWithNoModeCreatesNoBranchAndDetachesAtHeadAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository worktreeParent = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Bare `git worktree add <path>` would create a branch named "wt1" here.
		AbsoluteDirectoryPath destination = Path.Join(worktreeParent.RootPath, "wt1").As<AbsoluteDirectoryPath>();
		_ = await repository.AddWorktree(destination).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> branches =
			await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(1, branches.Count);
		Assert.AreEqual("main", branches[0].Name.WeakString);

		IReadOnlyList<GitWorktree> worktrees = await repository.Worktrees().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(2, worktrees.Count);
		Assert.IsTrue(worktrees[1].IsDetached);
		Assert.IsNull(worktrees[1].Branch);
	}

	[TestMethod]
	public async Task WorktreesReportsNoHeadForAFreshRepositoryAsync()
	{
		// A repository with no commits sits on an unborn branch, and git lists its worktree with the
		// null id as HEAD. That id names no commit, so Head must be null rather than forty zeroes.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitWorktree> worktrees = await repository.Worktrees().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, worktrees.Count);
		Assert.IsNull(worktrees[0].Head);
		Assert.AreEqual("main".As<GitBranchName>(), worktrees[0].Branch);
	}

	[TestMethod]
	public async Task WorktreesReportsAnAwkwardPathAndLockReasonAsGitStoresThemAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository worktreeParent = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// A newline is legal in a Linux or macOS path, and is what the newline-terminated listing
		// cannot carry. Windows forbids it, so the path there is plain and only the reason is awkward.
		string worktree = Path.Join(worktreeParent.RootPath, OperatingSystem.IsWindows() ? "plain" : "odd\ndir", "wt");
		const string Reason = "needs \"care\"\nsecond line";

		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "worktree", "add", worktree)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "worktree", "lock", "--reason", Reason, worktree)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitWorktree> worktrees = await repository.Worktrees().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(2, worktrees.Count);
		GitWorktree linked = worktrees[1];
		Assert.IsTrue(linked.IsLocked);
		Assert.AreEqual(Reason, linked.LockReason);

		GitVersion version = await IntegrationGitFixture.CreateClient().GetVersionAsync(cancellationToken).ConfigureAwait(false);

		// Below 2.36 there is no -z, and a newline in a path cannot be represented at all. git reports
		// the resolved path (/private/var/... for macOS's /var/...), so the check is on the directory
		// git names rather than on the spelling of the temp root.
		if (version.AtLeast(2, 36))
		{
			StringAssert.EndsWith(
				linked.Path.WeakString.Replace('\\', '/'),
				Path.GetRelativePath(worktreeParent.RootPath, worktree).Replace('\\', '/'));
			Assert.IsTrue(Directory.Exists(linked.Path.WeakString));
		}
	}

	[TestMethod]
	public async Task InitReportsASubdirectoryOfARepositoryAsFreshAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		_ = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("sub/a.txt", "one\n");

		GitInitResult init = await IntegrationGitFixture.CreateClient()
			.Init(Path.Join(temporary.RootPath, "sub").As<AbsoluteDirectoryPath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(init.AlreadyExisted);
	}

	[TestMethod]
	public async Task IsClonedReportsADirectoryInsideAnotherRepositoryAsNotClonedAsync()
	{
		// git run in either directory would act on the outer repository, which is exactly why
		// "clone if not cloned" must not take them for clones.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository outer = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		string empty = Path.Join(temporary.RootPath, "SomeRepo");
		_ = Directory.CreateDirectory(empty);
		temporary.WriteFile("sub/a.txt", "one\n");

		GitRepository emptyDirectory = new() { LocalPath = empty.As<AbsoluteDirectoryPath>(), ProcessRunner = outer.ProcessRunner };
		GitRepository subdirectory = new() { LocalPath = Path.Join(temporary.RootPath, "sub").As<AbsoluteDirectoryPath>(), ProcessRunner = outer.ProcessRunner };

		Assert.IsFalse(await emptyDirectory.IsClonedAsync(cancellationToken).ConfigureAwait(false), "empty directory");
		Assert.IsFalse(await subdirectory.IsClonedAsync(cancellationToken).ConfigureAwait(false), "non-empty subdirectory");
		Assert.IsTrue(await outer.IsClonedAsync(cancellationToken).ConfigureAwait(false), "the outer repository itself");
	}

	[TestMethod]
	public async Task IsClonedReportsASeparateGitDirCheckoutAsClonedAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository separateGitDir = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		string gitDir = Path.Join(separateGitDir.RootPath, "sg");
		_ = await new GitTextBuilder(repository.ProcessRunner!, temporary.Root, "init", "--separate-git-dir", gitDir, "s")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository checkout = new() { LocalPath = Path.Join(temporary.RootPath, "s").As<AbsoluteDirectoryPath>(), ProcessRunner = repository.ProcessRunner };

		Assert.IsTrue(await checkout.IsClonedAsync(cancellationToken).ConfigureAwait(false));
	}

	[TestMethod]
	public async Task IsClonedReportsALinkedWorktreeAsClonedAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		using TemporaryRepository worktreeParent = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		string worktree = Path.Join(worktreeParent.RootPath, "wt");
		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "worktree", "add", worktree)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository linked = new() { LocalPath = worktree.As<AbsoluteDirectoryPath>(), ProcessRunner = repository.ProcessRunner };

		Assert.IsTrue(await linked.IsClonedAsync(cancellationToken).ConfigureAwait(false));
	}

	[TestMethod]
	public async Task AddAndCommitProduceAReadableCommitAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitCommit commit = await repository
			.Commit("first commit".As<GitCommitMessage>())
			.WithBody("A body line.")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// The readback is the whole reason Commit runs twice — this asserts it returned real data,
		// not the abbreviated summary git prints.
		Assert.AreEqual("first commit", commit.Subject);
		Assert.AreEqual("A body line.", commit.Body);
		Assert.AreEqual(AuthorName, commit.Author.Name);
		Assert.AreEqual(AuthorEmail, commit.Author.Email);
		Assert.AreEqual(0, commit.ParentShas.Count);
		Assert.AreEqual(40, commit.Sha.WeakString.Length);
	}

	[TestMethod]
	public async Task CommitWithAuthorRecordsAnOrdinaryAuthorAsGivenAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		GitAuthorName name = "Zoë O'Brien, Jr.".As<GitAuthorName>();
		GitAuthorEmail email = "zoe+tag@example.com".As<GitAuthorEmail>();

		GitCommit commit = await repository
			.Commit("c1".As<GitCommitMessage>())
			.AllowEmpty()
			.WithAuthor(name, email)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(name, commit.Author.Name);
		Assert.AreEqual(email, commit.Author.Email);
	}

	[TestMethod]
	[DataRow("Doe, \"Johnny\" John", "j;o:h'n@example.com")]
	[DataRow("Ann Jr.", "e@example.com.")]
	[DataRow("\u00A0Ann\u00A0", "e@example.com")]
	public async Task CommitWithAuthorRecordsCrudCharactersInsideAValueAsGivenAsync(string nameValue, string emailValue)
	{
		// git trims , : ; " ' \ and whitespace only from the ends of a name or email, so WithAuthor
		// accepts them inside a value. Every value it accepts must come back exactly as given.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		GitAuthorName name = nameValue.As<GitAuthorName>();
		GitAuthorEmail email = emailValue.As<GitAuthorEmail>();

		GitCommit commit = await repository
			.Commit("c1".As<GitCommitMessage>())
			.AllowEmpty()
			.WithAuthor(name, email)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(name, commit.Author.Name);
		Assert.AreEqual(email, commit.Author.Email);
	}

	[TestMethod]
	public async Task LogAndCommitIgnoreTheHostsShowSignatureSettingAsync()
	{
		// log.showSignature is common among people who sign commits, and with it git prints each signed
		// commit's verification ahead of the record, custom --format or not. The signature here is
		// forged rather than made, so the test needs no key: git still hands it to gpg and prints what
		// gpg says about it, which is all it takes to put text where the parser expects a commit id.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IGitProcessRunner runner = repository.ProcessRunner!;
		string unsigned = await new GitTextBuilder(runner, repository.LocalPath, "cat-file", "commit", "HEAD")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// The header block ends at the first blank line; gpgsig goes last in it, as git writes it.
		int headerEnd = unsigned.IndexOf("\n\n", StringComparison.Ordinal);
		string signed = unsigned[..headerEnd] +
			"\ngpgsig -----BEGIN PGP SIGNATURE-----\n \n iQEzBAABCAAdFiEEAAAAAAAAAAAAAAAAAAAAAAAAAAAFAmYAAAAACgkQAAAAAAAAAAAA\n" +
			" =AAAA\n -----END PGP SIGNATURE-----" +
			unsigned[headerEnd..] + "\n";

		// Written inside .git so the forged object never shows up as working-tree content.
		temporary.WriteFile(".git/forged-commit", signed);
		string forgedSha = await new GitTextBuilder(
			runner, repository.LocalPath, "hash-object", "-t", "commit", "-w", ".git/forged-commit")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(runner, repository.LocalPath, "update-ref", "HEAD", forgedSha)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(runner, repository.LocalPath, "config", "log.showSignature", "true")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> history = await repository.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, history.Count);
		Assert.AreEqual(forgedSha, history[0].Sha.WeakString);

		temporary.WriteFile("b.txt", "two\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit second = await repository.Commit("c2".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual("c2", second.Subject);
		Assert.AreEqual(forgedSha, second.ParentShas.Single().WeakString);
	}

	[TestMethod]
	public async Task LogReadsACommitWhoseZoneMinutesAreSixtyOrMoreAsync()
	{
		// git accepts any ±hhmm digits for a zone (git fsck is clean for "+0099") and prints them
		// unchanged, as "+00:99", which imported history carries and DateTimeOffset refuses (#287).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IGitProcessRunner runner = repository.ProcessRunner!;
		string original = await new GitTextBuilder(runner, repository.LocalPath, "cat-file", "commit", "HEAD")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// An identity line ends "<email> <seconds> <zone>"; keep everything up to the email.
		string[] lines = original.Split('\n');
		for (int index = 0; index < lines.Length; index++)
		{
			string line = lines[index];
			string? zone = line.StartsWith("author ", StringComparison.Ordinal) ? "+0099"
				: line.StartsWith("committer ", StringComparison.Ordinal) ? "+1260"
				: null;
			if (zone is not null)
			{
				lines[index] = line[..(line.LastIndexOf('>') + 1)] + " 1700000000 " + zone;
			}
		}

		// Written inside .git so the forged object never shows up as working-tree content.
		temporary.WriteFile(".git/forged-commit", string.Join('\n', lines));
		string forgedSha = await new GitTextBuilder(
			runner, repository.LocalPath, "hash-object", "-t", "commit", "-w", ".git/forged-commit")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(runner, repository.LocalPath, "update-ref", "HEAD", forgedSha)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> history = await repository.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, history.Count);
		Assert.AreEqual(forgedSha, history[0].Sha.WeakString);
		DateTimeOffset expected = DateTimeOffset.FromUnixTimeSeconds(1700000000);
		Assert.AreEqual(expected, history[0].Author.Timestamp);
		Assert.AreEqual(expected, history[0].Committer.Timestamp);
	}

	[TestMethod]
	public async Task LogAndCommitIgnoreTheHostsEncodingSettingsAsync()
	{
		// i18n.commitEncoding makes git record the message under that charset's encoding header, and
		// i18n.logOutputEncoding (which defaults to it) makes log re-encode names and messages into it.
		// The library writes and reads UTF-8, so without pinning both, a Latin-1 host gets "Jos\uFFFD"
		// back from Log() and mojibake written into history by Commit() (ktsu-dev/GitIntegration#246).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);
		IGitProcessRunner runner = repository.ProcessRunner!;

		// A UTF-8 commit made before the host's setting, as almost all history is.
		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("caf\u00E9".As<GitCommitMessage>())
			.WithAuthor("Jos\u00E9".As<GitAuthorName>(), AuthorEmail)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(runner, repository.LocalPath, "config", "i18n.commitEncoding", "ISO-8859-1")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> history = await repository.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, history.Count);
		Assert.AreEqual("caf\u00E9", history[0].Subject);
		Assert.AreEqual("Jos\u00E9", history[0].Author.Name?.WeakString);

		temporary.WriteFile("b.txt", "two\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit second = await repository.Commit("na\u00EFve".As<GitCommitMessage>())
			.WithAuthor("Jos\u00E9".As<GitAuthorName>(), AuthorEmail)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual("na\u00EFve", second.Subject);
		Assert.AreEqual("Jos\u00E9", second.Author.Name?.WeakString);

		// The object itself must be UTF-8 with no encoding header, so every other reader agrees.
		string raw = await new GitTextBuilder(runner, repository.LocalPath, "cat-file", "commit", "HEAD")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(raw.Contains("\nencoding ", StringComparison.Ordinal), raw);
		StringAssert.Contains(raw, "na\u00EFve");
	}

	[TestMethod]
	public async Task LogForPathIgnoresTheHostsFollowSettingAsync()
	{
		// With log.follow=true git follows renames whenever exactly one path is given, so the history of
		// new.txt would reach back through old.txt on such a host and nowhere else.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);
		IGitProcessRunner runner = repository.ProcessRunner!;

		temporary.WriteFile("old.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("one".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("old.txt", "one\ntwo\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("two".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(runner, repository.LocalPath, "mv", "old.txt", "new.txt")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("three".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(runner, repository.LocalPath, "config", "log.follow", "true")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> history = await repository.Log()
			.ForPath("new.txt".As<RelativeFilePath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		int revListCount = await repository.RevList("HEAD".As<GitRefName>())
			.ForPath("new.txt".As<RelativeFilePath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, history.Count);
		Assert.AreEqual("three", history[0].Subject);
		Assert.AreEqual(revListCount, history.Count);
	}

	[TestMethod]
	public async Task CommittingWithNothingStagedThrowsTheDedicatedExceptionAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Nothing has changed since, so git exits 1 and says so on standard output.
		await Assert.ThrowsExactlyAsync<GitNothingToCommitException>(
			async () => await repository.Commit("c2".As<GitCommitMessage>())
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);
	}

	[TestMethod]
	public async Task StatusReflectsStagedAndUntrackedWorkAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatus clean = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(clean.IsClean);
		Assert.AreEqual("main".As<GitBranchName>(), clean.Branch);

		temporary.WriteFile("untracked.txt", "two\n");
		GitStatus dirty = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(dirty.IsClean);
	}

	[TestMethod]
	public async Task StatusTellsAnUntrackedDirectoryFromAnUntrackedFileAsync()
	{
		// The default untracked mode collapses a directory with no tracked files to one record, so
		// newdir/ and a file named newfile would both come back as a bare untracked path without a
		// directory flag.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("newdir/x.txt", "two\n");
		temporary.WriteFile("newfile", "three\n");

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatusEntry directory = status.Entries.Single(entry => entry.Path == "newdir".As<RelativeFilePath>());
		Assert.AreEqual(GitFileState.Untracked, directory.WorkTreeState);
		Assert.IsTrue(directory.IsDirectory);

		GitStatusEntry file = status.Entries.Single(entry => entry.Path == "newfile".As<RelativeFilePath>());
		Assert.AreEqual(GitFileState.Untracked, file.WorkTreeState);
		Assert.IsFalse(file.IsDirectory);
	}

	[TestMethod]
	public async Task UnstageBeforeTheFirstCommitLeavesTheFileUntrackedAsync()
	{
		// A freshly initialised repository has no HEAD to restore the index from, which is exactly
		// when a user is most likely to have staged too much.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("f.txt", "x\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.Unstage("f.txt".As<RelativeFilePath>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitStatusEntry entry = status.Entries.Single();
		Assert.AreEqual(GitFileState.Untracked, entry.IndexState);
		Assert.AreEqual(GitFileState.Untracked, entry.WorkTreeState);
	}

	[TestMethod]
	public async Task UnstageAfterACommitRestoresTheIndexAndKeepsTheWorkingTreeAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("f.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("f.txt", "two\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.Unstage("f.txt".As<RelativeFilePath>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitStatusEntry entry = status.Entries.Single();
		Assert.AreEqual(GitFileState.Unmodified, entry.IndexState, "The staged change should be gone from the index.");
		Assert.AreEqual(GitFileState.Modified, entry.WorkTreeState, "The change itself should still be in the working tree.");
	}

	[TestMethod]
	public async Task UnstageOfAPathGitDoesNotKnowThrowsAsync()
	{
		// #335: reset exits 0 for an unmatched pathspec, so a differently cased name used to report
		// success while the file stayed staged.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("base.txt", "base\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("README.md", "x\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await repository.Unstage("nope.txt".As<RelativeFilePath>()).ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
		StringAssert.Contains(exception.Message, "nope.txt");

		GitResult<GitCompleted> result = await repository.Unstage("nope.txt".As<RelativeFilePath>())
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(result.Success);

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(GitFileState.Added, status.Entries.Single().IndexState, "README.md should still be staged.");
	}

	[TestMethod]
	public async Task UnstageOfAPathGitDoesNotKnowOnAnUnbornBranchThrowsAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("f.txt", "x\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await repository.Unstage("g.txt".As<RelativeFilePath>()).ExecuteAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
	}

	[TestMethod]
	public async Task UnstageOfATrackedPathWithNoStagedChangeSucceedsAsync()
	{
		// Matches restore --staged, which exits 0 for a known, unchanged path.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("f.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.Unstage("f.txt".As<RelativeFilePath>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsEmpty(status.Entries);
	}

	[TestMethod]
	public async Task UnstageOfAStagedRemovalRestoresTheIndexEntryAsync()
	{
		// rm --cached leaves the path in HEAD only, so the index alone doesn't know it.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("f.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(repository.ProcessRunner!, repository.LocalPath, "rm", "-q", "--cached", "--", "f.txt")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.Unstage("f.txt".As<RelativeFilePath>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsEmpty(status.Entries);
	}

	[TestMethod]
	public async Task StatusReportsUntrackedWorkEvenWhereTheHostHidesItAsync()
	{
		// status.showUntrackedFiles is a host setting — a CI image or a developer's ~/.gitconfig can set
		// it to "no" to keep git status fast in a large tree — and git applies it to any status command
		// carrying no --untracked-files of its own. Written into the throwaway repository's own config
		// rather than the runner's global one: it is the same variable resolved from the nearest scope,
		// so the override is exercised without the test depending on, or disturbing, the host.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "config", "status.showUntrackedFiles", "no")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("untracked.txt", "two\n");

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// IsClean is asserted beside the entry because it is the property a caller reads before
		// discarding a working copy — reporting true here would mean losing that file.
		Assert.IsFalse(status.IsClean);
		Assert.Contains(
			entry => entry.Path.WeakString.EndsWith("untracked.txt", StringComparison.Ordinal),
			status.Entries,
			"Status() dropped the untracked file because the repository's status.showUntrackedFiles said to.");

		// A caller's own choice still wins, including in the direction the config happens to agree with:
		// the pinned default replaces the host's setting rather than overriding the caller's.
		GitStatus suppressed = await repository.Status()
			.WithUntrackedFiles(GitUntrackedFilesMode.No)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(suppressed.IsClean);
	}

	[TestMethod]
	public async Task CommitKeepsHashLinesEvenWhereTheHostStripsCommentsAsync()
	{
		// commit.cleanup is a host setting, and under "strip" git treats every "#"-leading line as a
		// comment. Written into the throwaway repository's own config for the same reason as the
		// status.showUntrackedFiles test above: same variable, nearest scope, host left alone.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		_ = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "config", "commit.cleanup", "strip")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit commit = await repository.Commit("Subject".As<GitCommitMessage>())
			.WithBody("#123 fixed the crash\nsecond")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual("#123 fixed the crash\nsecond", commit.Body, "Commit() dropped the body's \"#\" line.");

		// A "#"-leading subject is the whole message as far as strip is concerned; without the pin
		// git aborts with "empty commit message" instead of recording it.
		temporary.WriteFile("a.txt", "two\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit hashSubject = await repository.Commit("#42: fix login".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual("#42: fix login", hashSubject.Subject);
	}

	[TestMethod]
	public async Task CommitAndLogReadTheUnitSeparatorInASubjectAndAuthorNameAsync()
	{
		// git keeps a literal 0x1F in a subject and a signature name. Before #196 the subject came back
		// cut short and the name shifted every later field, so Log() threw for the whole history.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		const string Subject = "sub\u001fject";
		const string Name = "A\u001fB";

		// WithAuthor refuses a control character, but git itself takes one from user.name.
		_ = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "config", "user.name", Name)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit commit = await repository.Commit(Subject.As<GitCommitMessage>())
			.WithBody("body")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(Subject, commit.Subject);
		Assert.AreEqual("body", commit.Body);
		Assert.AreEqual(Name, commit.Author.Name?.WeakString);
		Assert.AreEqual(AuthorEmail, commit.Author.Email);

		IReadOnlyList<GitCommit> history = await repository.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, history.Count);
		Assert.AreEqual(Subject, history[0].Subject);
		Assert.AreEqual(Name, history[0].Author.Name?.WeakString);
		Assert.AreEqual(Name, history[0].Committer.Name?.WeakString);
	}

	[TestMethod]
	public async Task BranchCreateCheckoutAndDeleteRoundTripAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitBranchName feature = "feature/x".As<GitBranchName>();
		_ = await repository.CreateBranch(feature).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> afterCreate =
			await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(2, afterCreate.Count);

		_ = await repository.Checkout("feature/x".As<GitRefName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitStatus onFeature = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(feature, onFeature.Branch);

		_ = await repository.Checkout("main".As<GitRefName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.DeleteBranch(feature).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> afterDelete =
			await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(1, afterDelete.Count);
	}

	[TestMethod]
	public async Task TagCreateListAndDeleteRoundTripAsync()
	{
		// Runs both kinds of tag against a real git, which is the only way to confirm the format
		// string in GitOutputFormats and the parser reading it agree with what git actually emits —
		// including that %(contents:subject) falls through to the commit's own subject for a
		// lightweight tag, which the parser has to suppress.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit commit = await repository.Commit("c1".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitTagName lightweight = "v0.1.0".As<GitTagName>();
		GitTagName annotated = "v0.2.0".As<GitTagName>();

		_ = await repository.CreateTag(lightweight).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.CreateTag(annotated)
			.Annotating("release 0.2.0".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitTag> tags = await repository.Tags().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(2, tags.Count);

		GitTag light = tags.Single(tag => tag.Name == lightweight);
		Assert.IsFalse(light.IsAnnotated);
		Assert.AreEqual(commit.Sha, light.Sha);

		// The reference points straight at the commit, so there is no separate tag object.
		Assert.AreEqual(light.Sha, light.ObjectSha);

		// The commit's subject is "c1"; a lightweight tag must report no message rather than that.
		Assert.IsNull(light.Message);

		GitTag annotatedTag = tags.Single(tag => tag.Name == annotated);
		Assert.IsTrue(annotatedTag.IsAnnotated);
		Assert.AreEqual("release 0.2.0", annotatedTag.Message);

		// Sha dereferences to the commit while ObjectSha is the tag object git wrote, so the two
		// differ — the distinction the model exists to carry.
		Assert.AreEqual(commit.Sha, annotatedTag.Sha);
		Assert.AreNotEqual(annotatedTag.Sha, annotatedTag.ObjectSha);

		_ = await repository.DeleteTag(lightweight).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitTag> afterDelete =
			await repository.Tags().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(1, afterDelete.Count);
		Assert.AreEqual(annotated, afterDelete[0].Name);
	}

	[TestMethod]
	public async Task AnnotatedTagKeepsHashLeadingLinesAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitTagName name = "v1.0.0".As<GitTagName>();

		_ = await repository.CreateTag(name)
			.Annotating("#123 fixed the crash\n\n# 456 another".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitTag> tags = await repository.Tags().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("#123 fixed the crash", tags.Single().Message);

		// Tags() reports only the subject, so the body line is read from the tag object itself.
		string tagObject = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "cat-file", "-p", "refs/tags/v1.0.0")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		StringAssert.EndsWith(tagObject.Replace("\r\n", "\n", StringComparison.Ordinal), "#123 fixed the crash\n\n# 456 another");
	}

	[TestMethod]
	public async Task BranchAndTagSharingANameAreBothReportedByThatNameAsync()
	{
		// A release branch and a release tag both called v1 make the short name ambiguous, and
		// %(refname:short) then keeps part of the prefix: heads/v1 and tags/v1, which git itself
		// refuses when they are passed back.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.CreateBranch("v1".As<GitBranchName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.CreateTag("v1".As<GitTagName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> branches =
			await repository.Branches().LocalOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(2, branches.Count);
		Assert.IsTrue(branches.Any(static branch => branch.Name.WeakString == "main"));
		Assert.IsTrue(branches.Any(static branch => branch.Name.WeakString == "v1"));

		IReadOnlyList<GitTag> tags = await repository.Tags().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual("v1", tags.Single().Name.WeakString);

		// The reported names are usable: deleting by them succeeds.
		_ = await repository.DeleteBranch(branches.Single(static branch => branch.Name.WeakString == "v1").Name)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.DeleteTag(tags.Single().Name).ExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	[TestMethod]
	public async Task LocalBranchNamedLikeARemoteBranchLeavesTheRemoteNameAndUpstreamIntactAsync()
	{
		// A local branch called origin/main makes refs/remotes/origin/main shorten to
		// remotes/origin/main, which used to leak into both the remote branch's name and the
		// upstream of every branch tracking it.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// The remote is never contacted; git only needs its fetch refspec to resolve the upstream.
		IGitProcessRunner runner = repository.ProcessRunner!;
		_ = await new GitTextBuilder(runner, repository.LocalPath, "remote", "add", "origin", "https://example.invalid/r.git")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(runner, repository.LocalPath, "update-ref", "refs/remotes/origin/main", "HEAD")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(runner, repository.LocalPath, "config", "branch.main.remote", "origin")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(runner, repository.LocalPath, "config", "branch.main.merge", "refs/heads/main")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.CreateBranch("origin/main".As<GitBranchName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> branches =
			await repository.Branches().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitBranch remote = branches.Single(static branch => branch.IsRemote);
		Assert.AreEqual("origin/main", remote.Name.WeakString);

		GitBranch local = branches.Single(static branch => !branch.IsRemote && branch.Name.WeakString == "origin/main");
		Assert.IsFalse(local.IsCurrent);

		GitBranch main = branches.Single(static branch => branch.Name.WeakString == "main");
		Assert.AreEqual("origin/main", main.Upstream?.WeakString);
	}

	[TestMethod]
	public async Task CheckoutResolvesATagRatherThanAFileOfTheSameNameAsync()
	{
		// Checkout emits a trailing "--" rather than a leading --end-of-options, and this is the
		// behavior that choice buys beyond compatibility with git <= 2.43: the operand is read as a
		// revision, so a tag whose name also matches a path on disk resolves to the tag instead of
		// silently restoring the file.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// A committed file and a tag sharing one name is exactly the ambiguity git warns about.
		GitTagName ambiguous = "ambiguous".As<GitTagName>();
		temporary.WriteFile("ambiguous", "file contents\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit second = await repository.Commit("c2".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.CreateTag(ambiguous).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.Checkout("ambiguous".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Resolving the tag detaches HEAD at its commit. Resolving the path instead would have left
		// HEAD on the branch and merely restored the file.
		GitCommitSha head = await repository.RevParse("HEAD".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(second.Sha, head);

		GitStatus status = await repository.Status().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(status.IsDetached);
	}

	[TestMethod]
	public async Task RevParsePeelsAnAnnotatedTagToItsCommitAsync()
	{
		// rev-parse returns the object a revision names, and for an annotated tag that is the tag
		// object, not the commit. RevParse promises a GitCommitSha, so it has to peel; otherwise
		// "is v1 at HEAD?" compares a tag id against a commit id and quietly answers no.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit commit = await repository.Commit("c1".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.CreateTag("v1".As<GitTagName>())
			.Annotating("release 1".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitCommitSha tagged = await repository.RevParse("v1".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommitSha head = await repository.RevParse("HEAD".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(commit.Sha, tagged);
		Assert.AreEqual(head, tagged);
	}

	[TestMethod]
	public async Task RevParseResolvesACommitMessageSearchAsync()
	{
		// git reads everything after ":/" as the message to search for, so a peel suffix appended
		// to the expression would become part of the search and match nothing (#265).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit wanted = await repository.Commit("fix nasty bug".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "two\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c2".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitCommitSha found = await repository.RevParse(":/fix nasty".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(wanted.Sha, found);
	}

	[TestMethod]
	public async Task RevParseRefusesARevisionThatNamesNoCommitAsync()
	{
		// A tree is not a commit, so handing its id back typed as GitCommitSha would be a lie. It
		// fails the way any revision that resolves to no commit does.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitResult<GitCommitSha> result = await repository.RevParse("HEAD^{tree}".As<GitRefName>())
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(result.Success);
	}

	[TestMethod]
	public async Task LogReturnsAnEmptyListBeforeTheFirstCommitAsync()
	{
		// An unborn HEAD makes git log exit 128, with different text depending on whether HEAD was
		// implied or named, while --all on the same repository exits 0 with no output. A history
		// view opened on a fresh repository should see no commits whichever options it chose.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		IGitLogBuilder[] builders =
		[
			repository.Log(),
			repository.Log().ForPath("a.txt".As<RelativeFilePath>()),
			repository.Log().ExcludingRemoteTrackingRefs(),
			repository.Log().IncludingAllRefs(),
		];

		foreach (IGitLogBuilder builder in builders)
		{
			IReadOnlyList<GitCommit> commits = await builder.ExecuteAsync(cancellationToken).ConfigureAwait(false);
			Assert.AreEqual(0, commits.Count);
		}

		GitResult<IReadOnlyList<GitCommit>> result =
			await repository.Log().TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsTrue(result.Success);
		Assert.AreEqual(0, result.Value!.Count);
	}

	[TestMethod]
	public async Task LogStillRefusesAnUnknownRevisionBeforeTheFirstCommitAsync()
	{
		// Only the implied HEAD is forgiven. A revision the caller named is a question about that
		// revision, and on an empty repository it does not exist.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await repository.Log().ForRevision("does-not-exist".As<GitRefName>())
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);

		GitResult<IReadOnlyList<GitCommit>> result = await repository.Log().ForRevision("does-not-exist".As<GitRefName>())
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.IsFalse(result.Success);
	}

	[TestMethod]
	public async Task DiffReportsLineCountsFromARealRepositoryAsync()
	{
		// The parser tests pin the shape of git's output; this pins that git really does emit that
		// shape when asked, including the two sections running together with no delimiter and the
		// dash a binary file gets instead of a count.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		// A NUL byte is what makes git classify a file as binary, and a binary file is the case the
		// nullable counts exist for.
		temporary.WriteFile("text.txt", "one\ntwo\nthree\n");
		temporary.WriteFile("binary.bin", "\0binary\n");
		temporary.WriteFile("gone.txt", "removed\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("text.txt", "one\ntwo\nthree\nfour\n");
		temporary.WriteFile("binary.bin", "\0changed\n");
		temporary.DeleteFile("gone.txt");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c2".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> entries = await repository.Diff()
			.Between("HEAD~1".As<GitRefName>(), "HEAD".As<GitRefName>())
			.WithLineCounts()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(3, entries.Count);

		GitDiffEntry text = entries.Single(entry => entry.Path.WeakString == "text.txt");
		Assert.AreEqual(1, text.Insertions);
		Assert.AreEqual(0, text.Deletions);

		GitDiffEntry removed = entries.Single(entry => entry.Path.WeakString == "gone.txt");
		Assert.AreEqual(GitChangeKind.Deleted, removed.Kind);
		Assert.AreEqual(0, removed.Insertions);
		Assert.AreEqual(1, removed.Deletions);

		// git prints "-" for both counts on a binary file rather than measuring it, which is why the
		// counts are nullable: a binary change is not a zero-line change.
		GitDiffEntry binary = entries.Single(entry => entry.Path.WeakString == "binary.bin");
		Assert.IsNull(binary.Insertions);
		Assert.IsNull(binary.Deletions);

		// Without the option the same diff reports the same paths and no counts at all.
		IReadOnlyList<GitDiffEntry> withoutCounts = await repository.Diff()
			.Between("HEAD~1".As<GitRefName>(), "HEAD".As<GitRefName>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(entries.Count, withoutCounts.Count);
		Assert.IsTrue(withoutCounts.All(entry => entry.Insertions is null && entry.Deletions is null));
	}

	[TestMethod]
	public async Task DiffReportsLineCountsForARenameAsync()
	{
		// A rename is spelled differently in each section — two path tokens after the status in the
		// raw section, an empty path field then two tokens in the numstat one — so it is the case
		// that would break a parser correlating the sections by path rather than by position.
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("before.txt", "one\ntwo\nthree\nfour\nfive\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.DeleteFile("before.txt");
		temporary.WriteFile("after.txt", "one\ntwo\nthree\nfour\nfive\nsix\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c2".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> entries = await repository.Diff()
			.Between("HEAD~1".As<GitRefName>(), "HEAD".As<GitRefName>())
			.DetectRenames()
			.WithLineCounts()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitDiffEntry rename = entries.Single(entry => entry.Kind == GitChangeKind.Renamed);

		Assert.AreEqual("after.txt", rename.Path.WeakString);
		Assert.AreEqual("before.txt", rename.OriginalPath?.WeakString);
		Assert.AreEqual(1, rename.Insertions);
		Assert.AreEqual(0, rename.Deletions);
	}

	[TestMethod]
	public async Task LightweightTagIgnoresTagGpgSignAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit commit = await repository.Commit("c1".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Without --no-sign git tries to sign the tag, which needs a message and so an editor.
		_ = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "config", "tag.gpgSign", "true")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitTagName name = "v1.0.0".As<GitTagName>();
		_ = await repository.CreateTag(name).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitTag tag = (await repository.Tags().ExecuteAsync(cancellationToken).ConfigureAwait(false)).Single();
		Assert.AreEqual(name, tag.Name);
		Assert.IsFalse(tag.IsAnnotated);
		Assert.AreEqual(commit.Sha, tag.Sha);
	}

	[TestMethod]
	public async Task RemoteAddSetUrlAndRemoveRoundTripAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		GitRemoteName origin = "origin".As<GitRemoteName>();
		GitRepositoryRemotePath first = "https://example.com/one.git".As<GitRepositoryRemotePath>();
		GitRepositoryRemotePath second = "https://example.com/two.git".As<GitRepositoryRemotePath>();

		_ = await repository.AddRemote(origin, first).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitRemote> added =
			await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(1, added.Count);
		Assert.AreEqual(first, added[0].FetchUrl);

		_ = await repository.SetRemoteUrl(origin, second).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitRemote> changed =
			await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(second, changed[0].FetchUrl);

		_ = await repository.RemoveRemote(origin).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitRemote> removed =
			await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(0, removed.Count);
	}

	[TestMethod]
	public async Task SetRemoteUrlForPushOnlyReplacesEverySeveralPushUrlsAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		GitRemoteName origin = "origin".As<GitRemoteName>();
		GitRepositoryRemotePath fetch = "https://example.com/fetch.git".As<GitRepositoryRemotePath>();
		GitRepositoryRemotePath replacement = "https://example.com/three.git".As<GitRepositoryRemotePath>();

		_ = await repository.AddRemote(origin, fetch).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// Two mirrors, the shape git remote set-url --push refuses to change.
		foreach (string mirror in new[] { "https://example.com/one.git", "https://example.com/two.git" })
		{
			_ = await new GitTextBuilder(
				repository.ProcessRunner!, repository.LocalPath, "remote", "set-url", "--add", "--push", "origin", mirror)
				.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		}

		Assert.AreEqual(2, (await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false))[0].PushUrls.Count);

		_ = await repository.SetRemoteUrl(origin, replacement).ForPushOnly()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRemote remote = (await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false)).Single();
		CollectionAssert.AreEqual(new[] { replacement }, remote.PushUrls.ToArray());
		Assert.AreEqual(fetch, remote.FetchUrl);
	}

	[TestMethod]
	public async Task SetRemoteUrlReplacesEverySeveralFetchUrlsAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		GitRemoteName origin = "origin".As<GitRemoteName>();
		GitRepositoryRemotePath replacement = "https://example.com/three.git".As<GitRepositoryRemotePath>();

		_ = await repository.AddRemote(origin, "https://example.com/one.git".As<GitRepositoryRemotePath>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "remote", "set-url", "--add", "origin", "https://example.com/two.git")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.SetRemoteUrl(origin, replacement).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		string urls = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "config", "--local", "--get-all", "remote.origin.url")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(replacement.WeakString, urls);
		Assert.AreEqual(replacement, (await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false)).Single().FetchUrl);
	}

	[TestMethod]
	public async Task SetRemoteUrlStillReportsAMissingRemoteAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		GitResult<GitCompleted> result = await repository
			.SetRemoteUrl("origin".As<GitRemoteName>(), "https://example.com/one.git".As<GitRepositoryRemotePath>())
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.IsFalse(result.Success);
		Assert.AreEqual(0, (await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false)).Count);
	}

	[TestMethod]
	public async Task RemotesSkipsAConfiguredRemoteWithNoUrlAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		// The shape a global remote.origin.prune=true leaves in a repository with no origin.
		_ = await new GitTextBuilder(
			repository.ProcessRunner!, repository.LocalPath, "config", "remote.ghost.prune", "true")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitRemote> remotes =
			await repository.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(0, remotes.Count);
	}

	[TestMethod]
	public async Task CloneReproducesTheSourceHistoryAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository source = new();
		GitRepository origin = await InitializeAsync(source, cancellationToken).ConfigureAwait(false);

		source.WriteFile("a.txt", "one\n");
		_ = await origin.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		GitCommit committed = await origin
			.Commit("cloned commit".As<GitCommitMessage>())
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository destinationRoot = new();
		AbsoluteDirectoryPath destination =
			Path.Combine(destinationRoot.RootPath, "copy").As<AbsoluteDirectoryPath>();

		GitRepository clone = await IntegrationGitFixture.CreateClient()
			.Clone(source.RootPath.As<GitRepositoryRemotePath>(), destination)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitCommit> history =
			await clone.Log().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, history.Count);
		Assert.AreEqual(committed.Sha, history[0].Sha);
	}

	[TestMethod]
	public async Task RemotesReadsAPartialCloneAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository source = new();
		GitRepository origin = await InitializeAsync(source, cancellationToken).ConfigureAwait(false);

		source.WriteFile("a.txt", "one\n");
		_ = await origin.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await origin.Commit("first".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await new GitTextBuilder(
			origin.ProcessRunner!, origin.LocalPath, "config", "uploadpack.allowFilter", "true")
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository destinationRoot = new();
		string destination = Path.Combine(destinationRoot.RootPath, "copy");

		// A file:// URL rather than a plain path: git ignores --filter for a local-path clone. The
		// filter leaves remote.origin.partialclonefilter set, so remote -v appends " [blob:none]".
		string sourceUrl = new Uri(source.RootPath).AbsoluteUri;
		_ = await new GitTextBuilder(
			origin.ProcessRunner!, origin.LocalPath, "clone", "--filter=blob:none", sourceUrl, destination)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRepository clone = await IntegrationGitFixture.CreateClient()
			.OpenAsync(destination.As<AbsoluteDirectoryPath>(), cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitRemote> remotes =
			await clone.Remotes().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, remotes.Count);
		Assert.AreEqual("origin".As<GitRemoteName>(), remotes[0].Name);
		Assert.AreEqual(sourceUrl.As<GitRepositoryRemotePath>(), remotes[0].FetchUrl);
	}

	[TestMethod]
	public async Task BranchesListsARemoteBranchNamedReleaseHeadButNotTheRemoteHeadAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository source = new();
		GitRepository origin = await InitializeAsync(source, cancellationToken).ConfigureAwait(false);

		source.WriteFile("a.txt", "one\n");
		_ = await origin.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await origin.Commit("first".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await origin.CreateBranch("release/HEAD".As<GitBranchName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository destinationRoot = new();
		AbsoluteDirectoryPath destination =
			Path.Combine(destinationRoot.RootPath, "copy").As<AbsoluteDirectoryPath>();

		// A clone always writes the symbolic refs/remotes/origin/HEAD, so both cases are present.
		GitRepository clone = await IntegrationGitFixture.CreateClient()
			.Clone(source.RootPath.As<GitRepositoryRemotePath>(), destination)
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitBranch> remotes =
			await clone.Branches().RemoteOnly().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		string[] names = [.. remotes.Select(branch => branch.Name.WeakString)];
		CollectionAssert.Contains(names, "origin/release/HEAD");
		CollectionAssert.Contains(names, "origin/main");
		CollectionAssert.DoesNotContain(names, "origin/HEAD");
	}

	[TestMethod]
	public async Task CloneRefusesANonEmptyDestinationAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository source = new();
		_ = await InitializeAsync(source, cancellationToken).ConfigureAwait(false);

		using TemporaryRepository occupied = new();
		occupied.WriteFile("in-the-way.txt", "x");

		await Assert.ThrowsExactlyAsync<GitCommandException>(
			async () => await IntegrationGitFixture.CreateClient()
				.Clone(source.RootPath.As<GitRepositoryRemotePath>(), occupied.Root)
				.ExecuteAsync(cancellationToken).ConfigureAwait(false))
			.ConfigureAwait(false);
	}

	[TestMethod]
	public async Task DiffReportsAStagedRenameAsync()
	{
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("before.txt", "line1\nline2\nline3\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		// A pure rename: the content must be identical or git scores it below the rename threshold
		// and reports a delete plus an add instead.
		File.Move(
			Path.Combine(temporary.RootPath, "before.txt"),
			Path.Combine(temporary.RootPath, "after.txt"));
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);

		IReadOnlyList<GitDiffEntry> changes = await repository.Diff()
			.Staged()
			.DetectRenames()
			.ExecuteAsync(cancellationToken).ConfigureAwait(false);

		Assert.AreEqual(1, changes.Count);
		Assert.AreEqual(GitChangeKind.Renamed, changes[0].Kind);
		Assert.AreEqual("before.txt".As<RelativeFilePath>(), changes[0].OriginalPath);
		Assert.AreEqual("after.txt".As<RelativeFilePath>(), changes[0].Path);
		Assert.AreEqual(100, changes[0].SimilarityPercent);
	}

	[TestMethod]
	public async Task RevisionVerbsReadABranchNamedLikeADirectoryAsTheBranchAsync()
	{
		// --end-of-options settles that an operand is not a flag, but git still guesses whether it is
		// a revision or a path until it sees --. A branch sharing a tracked directory's name is both,
		// and without the -- every one of these verbs died with "ambiguous argument"
		// (ktsu-dev/GitIntegration#168).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("docs/a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		_ = await repository.CreateBranch("docs".As<GitBranchName>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("docs/a.txt", "two\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c2".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);

		GitRefName docs = "docs".As<GitRefName>();

		// Compared as a typed path rather than as text, since the path type spells separators
		// natively and the text differs on Windows.
		RelativeFilePath changed = "docs/a.txt".As<RelativeFilePath>();

		IReadOnlyList<GitCommit> log = await repository.Log().ForRevision(docs).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.HasCount(1, log, "Log() should list the docs branch's one commit.");

		int count = await repository.RevList(docs).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.AreEqual(1, count);

		IReadOnlyList<GitDiffEntry> diff = await repository.Diff().Against(docs).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.Contains(entry => entry.Path == changed, diff);

		GitPatch patch = await repository.Patch().Against(docs).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		Assert.Contains(file => file.Path == changed, patch.Files);
	}

	[TestMethod]
	public async Task RevisionVerbsRejectAMissingRevisionThatMatchesAPathAsync()
	{
		// With no such revision, git used to fall back to reading the operand as a path and exit 0:
		// Diff() returned the working-tree diff limited to docs/, and Log() HEAD's history limited to
		// it, a confident wrong answer instead of an unknown revision (ktsu-dev/GitIntegration#168).
		CancellationToken cancellationToken = TestContext.CancellationTokenSource.Token;
		await IntegrationGitFixture.RequireGitAsync(cancellationToken).ConfigureAwait(false);

		using TemporaryRepository temporary = new();
		GitRepository repository = await InitializeAsync(temporary, cancellationToken).ConfigureAwait(false);

		temporary.WriteFile("docs/a.txt", "one\n");
		_ = await repository.Add().All().ExecuteAsync(cancellationToken).ConfigureAwait(false);
		_ = await repository.Commit("c1".As<GitCommitMessage>()).ExecuteAsync(cancellationToken).ConfigureAwait(false);
		temporary.WriteFile("docs/a.txt", "two\n");

		GitRefName docs = "docs".As<GitRefName>();

		_ = await Assert.ThrowsExactlyAsync<GitCommandException>(
			() => repository.Diff().Against(docs).ExecuteAsync(cancellationToken)).ConfigureAwait(false);
		_ = await Assert.ThrowsExactlyAsync<GitCommandException>(
			() => repository.Patch().Against(docs).ExecuteAsync(cancellationToken)).ConfigureAwait(false);
		_ = await Assert.ThrowsExactlyAsync<GitCommandException>(
			() => repository.Log().ForRevision(docs).ExecuteAsync(cancellationToken)).ConfigureAwait(false);
		_ = await Assert.ThrowsExactlyAsync<GitCommandException>(
			() => repository.RevList(docs).ExecuteAsync(cancellationToken)).ConfigureAwait(false);
	}

	public TestContext TestContext { get; set; } = null!;
}
