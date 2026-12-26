// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;

/// <summary>
/// Records the staged changes as a new commit.
/// </summary>
public interface IGitCommitBuilder : IGitCommandBuilder<GitCommit>
{
	/// <summary>
	/// Adds a body below the subject, separated from it by a blank line.
	/// </summary>
	/// <param name="body">The body text.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
	public IGitCommitBuilder WithBody(string body);

	/// <summary>
	/// Records a commit even when nothing is staged.
	/// </summary>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitCommitBuilder AllowEmpty();

	/// <summary>
	/// Stages every modified and deleted tracked file first, leaving untracked files alone.
	/// </summary>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitCommitBuilder StageTrackedFiles();

	/// <summary>
	/// Records a different author than the committer.
	/// </summary>
	/// <remarks>
	/// This changes the author only. The committer still comes from git's configuration, which is
	/// how git distinguishes who wrote a change from who applied it.
	/// </remarks>
	/// <param name="name">The author's name.</param>
	/// <param name="email">The author's email address.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException">
	/// <paramref name="name"/> or <paramref name="email"/> is <see langword="null"/>.
	/// </exception>
	/// <exception cref="ArgumentException">
	/// <paramref name="name"/> or <paramref name="email"/> contains <c>&lt;</c>, <c>&gt;</c> or a
	/// control character. Git strips or splits on these rather than refusing them, so the commit
	/// would record a different author than the one asked for.
	/// </exception>
	public IGitCommitBuilder WithAuthor(GitAuthorName name, GitAuthorEmail email);
}

/// <summary>
/// Builds <c>git commit</c>, then reads the resulting commit back.
/// </summary>
/// <remarks>
/// One of two verbs in this library that needs two invocations. <c>git commit</c> prints a human
/// summary — <c>[main (root-commit) 6b93c10] first commit</c> — carrying an abbreviated object id
/// and nothing else, and offers no machine-readable alternative. So the commit is followed by a
/// <c>log -1</c> using the same pinned format every other commit in this library is parsed from.
/// </remarks>
/// <param name="runner">Runs the assembled commands.</param>
/// <param name="repositoryPath">The repository to scope the commands to.</param>
/// <param name="message">The commit subject.</param>
internal sealed class GitCommitBuilder(
	IGitProcessRunner runner,
	AbsoluteDirectoryPath repositoryPath,
	GitCommitMessage message)
	: GitCommandBuilder<GitCommit>(runner, repositoryPath), IGitCommitBuilder
{
	// Held separately from the base's nullable RepositoryPath because the readback constructs a
	// GitLogBuilder, which requires a non-null path. Commit is always repository-scoped.
	private readonly AbsoluteDirectoryPath _repositoryPath = Ensure.NotNull(repositoryPath);
	private readonly GitCommitMessage _message = Ensure.NotNull(message);
	private string? _body;
	private string? _author;
	private bool _allowEmpty;
	private bool _stageTrackedFiles;

	/// <inheritdoc />
	public IGitCommitBuilder WithBody(string body)
	{
		_body = Ensure.NotNull(body);
		return this;
	}

	/// <inheritdoc />
	public IGitCommitBuilder AllowEmpty()
	{
		_allowEmpty = true;
		return this;
	}

	/// <inheritdoc />
	public IGitCommitBuilder StageTrackedFiles()
	{
		_stageTrackedFiles = true;
		return this;
	}

	/// <inheritdoc />
	public IGitCommitBuilder WithAuthor(GitAuthorName name, GitAuthorEmail email)
	{
		string nameValue = Ensure.NotNull(name).WeakString;
		string emailValue = Ensure.NotNull(email).WeakString;
		RequireIdentValue(nameValue, nameof(name));
		RequireIdentValue(emailValue, nameof(email));

		// git parses a single "Name <email>" string here; passing two arguments would make it read
		// the second as a pathspec.
		_author = $"{nameValue} <{emailValue}>";
		return this;
	}

	/// <summary>
	/// Refuses a value git would not record as given.
	/// </summary>
	/// <remarks>
	/// Git splits "Name &lt;email&gt;" at the first <c>&lt;</c> and the first <c>&gt;</c> after it, and
	/// strips <c>&lt;</c>, <c>&gt;</c> and newlines from the name, all without failing. It also
	/// trims what <c>ident.c</c> calls crud from both ends of the name and the email: whitespace and
	/// <c>,</c> <c>:</c> <c>;</c> <c>"</c> <c>'</c> <c>\</c>, so <c>"Doe, John"</c> is recorded as
	/// <c>Doe, John</c>. The same characters inside a value are kept. Checked here rather than on
	/// <see cref="GitAuthorName"/> and <see cref="GitAuthorEmail"/> because those types also carry
	/// identities read back from history, which must stay readable whatever they hold.
	/// </remarks>
	private static void RequireIdentValue(string value, string parameterName)
	{
		foreach (char c in value)
		{
			if (c is '<' or '>' || char.IsControl(c))
			{
				throw new ArgumentException(
					$"The author value \"{value}\" contains '<', '>' or a control character, which git " +
					"would split on or strip, recording a different author than the one asked for.",
					parameterName);
			}
		}

		if (value.Length > 0 && (IsIdentCrud(value[0]) || IsIdentCrud(value[^1])))
		{
			throw new ArgumentException(
				$"The author value \"{value}\" starts or ends with whitespace or one of , : ; \" ' \\, " +
				"which git would strip, recording a different author than the one asked for.",
				parameterName);
		}
	}

	/// <summary>
	/// Reports whether git trims this character from either end of an author name or email.
	/// </summary>
	/// <remarks>
	/// Mirrors <c>crud()</c> in git's <c>ident.c</c>, less the characters
	/// <see cref="RequireIdentValue"/> already refuses anywhere. Git compares bytes at or below
	/// 0x20, so of the characters that survive the control-character check only the ASCII space
	/// counts; a non-ASCII space such as U+00A0 is kept. <c>.</c> is not crud, so "Jr." is
	/// recorded as given.
	/// </remarks>
	/// <param name="c">The first or last character of the value.</param>
	/// <returns><see langword="true"/> when git would strip it.</returns>
	private static bool IsIdentCrud(char c) => c is ' ' or ',' or ':' or ';' or '"' or '\'' or '\\';

	/// <inheritdoc />
	protected override void AppendVerbArguments(ICollection<string> arguments)
	{
		Ensure.NotNull(arguments);

		// commit --all reads diff.ignoreSubmodules and has no --ignore-submodules of its own, so a
		// host's "all" would leave a moved submodule out of the commit, or abort a submodule-only
		// commit as having nothing to commit, while Status() reports the submodule as changed
		// (ktsu-dev/GitIntegration#290). A -c on the vector beats every config file, and has to
		// precede the subcommand. A repository's own submodule.<name>.ignore still takes precedence,
		// as it does for Status().
		if (_stageTrackedFiles)
		{
			arguments.Add("-c");
			arguments.Add("diff.ignoreSubmodules=none");
		}

		// The message and author reach git as UTF-8 argv bytes, which i18n.commitEncoding would record
		// under another charset's encoding header, writing mojibake into history that only a rewrite
		// can undo (ktsu-dev/GitIntegration#246). Pinned here for the same reason as above.
		arguments.Add("-c");
		arguments.Add("i18n.commitEncoding=UTF-8");

		arguments.Add("commit");

		if (_stageTrackedFiles)
		{
			arguments.Add("--all");
		}

		if (_allowEmpty)
		{
			arguments.Add("--allow-empty");
		}

		if (_author is not null)
		{
			arguments.Add("--author=" + _author);
		}

		// Pinned because commit.cleanup is a host setting: under "strip" or "scissors" git treats every
		// "#"-leading line as a comment and drops it, so "#123 fixed the crash" vanishes from the body
		// and a "#42: fix login" subject aborts the commit as empty. "whitespace" is git's own default
		// for a message that never opens an editor, so an unconfigured host stores the same message.
		arguments.Add("--cleanup=whitespace");

		// --message rather than -m, and repeated for the body: git joins repeated values with a
		// blank line between them, which is precisely the subject-then-body convention.
		arguments.Add("--message");
		arguments.Add(_message.WeakString);

		if (_body is not null)
		{
			arguments.Add("--message");
			arguments.Add(_body);
		}
	}

	/// <summary>
	/// Turns the readback invocation's output into the committed <see cref="GitCommit"/>.
	/// </summary>
	/// <remarks>
	/// Called with the output of the <c>log -1</c> readback, not of the commit itself — the base
	/// class never invokes it here, because <see cref="ExecuteAsync"/> is overridden.
	/// </remarks>
	/// <param name="result">The readback invocation's outcome.</param>
	/// <returns>The commit that was just recorded.</returns>
	/// <exception cref="GitParseException">The readback returned no commit.</exception>
	protected override GitCommit ParseResult(GitProcessResult result)
	{
		IReadOnlyList<GitCommit> commits = GitLogParser.Parse(Ensure.NotNull(result).StandardOutput);

		return commits.Count > 0
			? commits[0]
			: throw new GitParseException(
				"git reported a successful commit but reading it back returned no commit.");
	}

	/// <inheritdoc />
	public override async Task<GitCommit> ExecuteAsync(CancellationToken cancellationToken = default)
	{
		GitProcessResult result = await Runner.RunAsync(
			new GitProcessRequest { Arguments = BuildArguments(), Progress = Progress },
			cancellationToken).ConfigureAwait(false);

		if (!result.Success)
		{
			throw CreateException(result);
		}

		// git commit has already exited 0 and moved HEAD, so the caller's token must not turn the
		// bounded readback into a cancellation that invites a duplicate commit on retry.
		return await ReadBackAsync(CancellationToken.None).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public override async Task<GitResult<GitCommit>> TryExecuteAsync(CancellationToken cancellationToken = default)
	{
		GitProcessResult result = await Runner.RunAsync(
			new GitProcessRequest { Arguments = BuildArguments(), Progress = Progress },
			cancellationToken).ConfigureAwait(false);

		// The readback is skipped entirely when the commit failed — there is nothing to read back,
		// and running it would report the previous commit as though it were this one.
		return result.Success
			? GitResult<GitCommit>.FromValue(await ReadBackAsync(CancellationToken.None).ConfigureAwait(false))
			: GitResult<GitCommit>.FromError(new GitCommandError
			{
				ExitCode = result.ExitCode,
				Arguments = result.Arguments,
				StandardError = GetDiagnostic(result),
			});
	}

	/// <summary>
	/// Falls back to standard output when git left standard error empty.
	/// </summary>
	/// <remarks>
	/// Commit is the verb whose diagnostic lands on standard output rather than standard error —
	/// "nothing to commit" is git's headline finding here, and <see cref="CreateException"/> already
	/// special-cases it. Overriding the base class's seam keeps that same text reachable from both
	/// entry points: the fallback in <see cref="CreateException"/> builds its message from this
	/// method, so a failure git explained only on standard output no longer reaches a caller of
	/// <see cref="IGitCommandBuilder{TResult}.ExecuteAsync"/> as an empty string.
	/// </remarks>
	/// <param name="result">The failed invocation outcome.</param>
	/// <returns>The diagnostic text.</returns>
	protected override string GetDiagnostic(GitProcessResult result) =>
		string.IsNullOrWhiteSpace(Ensure.NotNull(result).StandardError)
			? result.StandardOutput
			: result.StandardError;

	/// <summary>
	/// Classifies a failed commit, recognizing the one failure that is an ordinary program state.
	/// </summary>
	/// <remarks>
	/// Overridden because the base class inspects standard error and git reports "nothing to
	/// commit" on standard <em>output</em>, leaving standard error empty. All three of git's
	/// phrasings are matched: the tree may be clean ("nothing to commit"), it may hold only untracked
	/// files ("nothing added to commit"), or tracked files may be modified with nothing staged ("no
	/// changes added to commit"). None of these messages contains another. The match depends on the <c>LC_ALL=C</c> that
	/// <c>RunCommandGitProcessRunner</c> forces on every invocation. A failing pre-commit hook whose
	/// own standard output happened to contain one of these phrases would be misclassified as
	/// <see cref="GitNothingToCommitException"/>; that risk is accepted as narrow.
	/// </remarks>
	/// <param name="result">The failed invocation outcome.</param>
	/// <returns>The exception to throw.</returns>
	protected override GitCommandException CreateException(GitProcessResult result)
	{
		Ensure.NotNull(result);

		if (result.StandardOutput.Contains("nothing to commit", StringComparison.Ordinal) ||
			result.StandardOutput.Contains("nothing added to commit", StringComparison.Ordinal) ||
			result.StandardOutput.Contains("no changes added to commit", StringComparison.Ordinal))
		{
			return new GitNothingToCommitException(
				$"There is nothing staged to commit: {result.StandardOutput.Trim()}",
				result.ExitCode,
				result.Arguments,
				result.StandardError);
		}

		return base.CreateException(result);
	}

	private async Task<GitCommit> ReadBackAsync(CancellationToken cancellationToken)
	{
		// GitLogBuilder is used for its argument vector only, so the pinned format string stays in
		// exactly one place. Running it here rather than calling its ExecuteAsync keeps the "no
		// commit came back" failure attributable to the commit, not to a stray log call.
		GitLogBuilder log = new(Runner, _repositoryPath);
		_ = log.Take(1);

		GitProcessResult result = await Runner.RunAsync(
			new GitProcessRequest { Arguments = log.BuildArguments() },
			cancellationToken).ConfigureAwait(false);

		if (!result.Success)
		{
			throw base.CreateException(result);
		}

		return ParseResult(result);
	}
}
