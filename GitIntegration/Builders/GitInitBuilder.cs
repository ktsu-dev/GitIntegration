// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;

/// <summary>
/// Creates a repository.
/// </summary>
public interface IGitInitBuilder : IGitCommandBuilder<GitInitResult>
{
	/// <summary>Creates a repository with no working tree.</summary>
	/// <remarks>
	/// <para>
	/// Refused when the target is already the root of a working tree. git would not convert that
	/// repository: it would write a second, bare repository's files (<c>HEAD</c>, <c>config</c>,
	/// <c>objects/</c> and so on) into the working tree as untracked files, and exit 0.
	/// <see cref="IGitCommandBuilder{TResult}.ExecuteAsync"/> throws a
	/// <see cref="GitCommandException"/> with exit code -1, and
	/// <see cref="IGitCommandBuilder{TResult}.TryExecuteAsync"/> returns the matching error, before
	/// git runs. An existing bare repository at the target is re-initialized as usual.
	/// </para>
	/// <para>
	/// The reverse is refused the same way: an <c>Init</c> without <c>Bare()</c> on an existing bare
	/// repository. git would not re-initialize it, but create a new, empty repository in a
	/// <c>.git</c> directory inside it, after which the bare repository's files read as untracked
	/// files of the new one. A target that is the <c>.git</c> directory of a repository with a working
	/// tree is refused with or without <c>Bare()</c>: plain <c>init</c> would nest another repository
	/// inside it, and <c>init --bare</c> would set <c>core.bare</c> on the working copy (#318).
	/// </para>
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitInitBuilder Bare();

	/// <summary>
	/// Names the branch the repository starts on instead of taking git's configured default.
	/// </summary>
	/// <remarks>
	/// Ignored by git when the repository already exists, which is why
	/// <see cref="GitInitResult.AlreadyExisted"/> is worth checking after asking for one.
	/// </remarks>
	/// <param name="name">The initial branch name.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public IGitInitBuilder WithInitialBranch(GitBranchName name);
}

/// <summary>
/// Builds <c>git init</c>, preceded by a probe for an existing repository.
/// </summary>
/// <remarks>
/// The target is passed as an operand rather than through <c>-C</c>, because <c>-C</c> requires the
/// directory to exist and <c>init</c> is frequently the thing that creates it.
/// </remarks>
/// <param name="runner">Runs the assembled commands.</param>
/// <param name="targetPath">Where the repository should be.</param>
internal sealed class GitInitBuilder(IGitProcessRunner runner, AbsoluteDirectoryPath targetPath)
	: GitCommandBuilder<GitInitResult>(runner, repositoryPath: null), IGitInitBuilder
{
	private readonly AbsoluteDirectoryPath _targetPath = Ensure.NotNull(targetPath);
	private GitBranchName? _initialBranch;
	private bool _bare;
	private bool _alreadyExisted;
	private string? _refusal;

	/// <inheritdoc />
	public IGitInitBuilder Bare()
	{
		_bare = true;
		return this;
	}

	/// <inheritdoc />
	public IGitInitBuilder WithInitialBranch(GitBranchName name)
	{
		_initialBranch = Ensure.NotNull(name);
		return this;
	}

	/// <inheritdoc />
	protected override void AppendVerbArguments(ICollection<string> arguments)
	{
		Ensure.NotNull(arguments);

		arguments.Add("init");

		if (_bare)
		{
			arguments.Add("--bare");
		}

		if (_initialBranch is not null)
		{
			arguments.Add("--initial-branch=" + _initialBranch.WeakString);
		}

		AppendOperands(arguments, _targetPath.WeakString);
	}

	/// <summary>
	/// Builds the result, taking the already-existed answer from the probe run just before.
	/// </summary>
	/// <remarks>
	/// The probe's answer arrives through a field rather than through <paramref name="result"/>,
	/// because it is not in <c>init</c>'s output — it cannot be, which is the whole reason the probe
	/// exists. Holding it in a field is safe: a builder is single-use and not thread-safe by
	/// contract, and both entry points set it immediately before delegating to the base.
	/// </remarks>
	/// <param name="result">The invocation outcome, which carries nothing this result needs.</param>
	/// <returns>The initialized repository and whether it was already there.</returns>
	protected override GitInitResult ParseResult(GitProcessResult result)
	{
		Ensure.NotNull(result);

		return new GitInitResult
		{
			Repository = new GitRepository
			{
				LocalPath = _targetPath,
				ProcessRunner = Runner,
			},
			AlreadyExisted = _alreadyExisted,
		};
	}

	/// <inheritdoc />
	public override async Task<GitInitResult> ExecuteAsync(CancellationToken cancellationToken = default)
	{
		// Probe first, then let the base run init and call ParseResult exactly as it does for every
		// other verb. Reimplementing the run-and-classify flow here would duplicate the base's
		// failure handling for no gain.
		await ProbeAsync(cancellationToken).ConfigureAwait(false);

		if (_refusal is not null)
		{
			// Exit code -1 and an empty vector, because no git command ran. GitCommandException
			// documents -1 as its "no data" default for exactly this reason.
			throw new GitCommandException(_refusal, -1, [], string.Empty);
		}

		return await base.ExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public override async Task<GitResult<GitInitResult>> TryExecuteAsync(CancellationToken cancellationToken = default)
	{
		await ProbeAsync(cancellationToken).ConfigureAwait(false);

		if (_refusal is not null)
		{
			return GitResult<GitInitResult>.FromError(new GitCommandError
			{
				ExitCode = -1,
				Arguments = [],
				StandardError = _refusal,
			});
		}

		return await base.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Decides, from the probe's answer, whether <c>git init</c> would damage what is at the target
	/// rather than create or re-initialize a repository, and if so says why.
	/// </summary>
	/// <param name="output">The trimmed output of the probe.</param>
	/// <param name="bare">Whether <c>Bare()</c> was asked for.</param>
	/// <param name="target">The target, for the message.</param>
	/// <returns>The reason to refuse, or <see langword="null"/> when <c>git init</c> may run.</returns>
	internal static string? RefusalFor(string output, bool bare, string target)
	{
		if (bare && IsWorkTreeRoot(output))
		{
			// git init --bare writes a bare repository's files into the working tree, and exits 0.
			return $"The bare init target '{target}' is the root of an existing working tree; " +
				"git would write a bare repository's files into it.";
		}

		if (!IsGitDirectory(output))
		{
			return null;
		}

		if (!IsBare(output))
		{
			// The .git directory of a repository with a working tree: plain init nests a .git/.git,
			// and init --bare sets core.bare=true on the working copy.
			return $"The init target '{target}' is the git directory of a repository with a working tree; " +
				(bare
					? "git would mark that repository bare, and its working tree would stop working."
					: "git would create a new repository nested inside it.");
		}

		// A bare repository: init --bare re-initializes it, but plain init creates a new, empty
		// repository in a .git directory inside it.
		return bare
			? null
			: $"The init target '{target}' is a bare repository; git would create a new, empty " +
				"repository nested inside it instead of re-initializing it. Use Bare() to re-initialize it.";
	}

	/// <summary>Reads the probe's answer: whether the target is itself a git directory.</summary>
	/// <param name="output">The trimmed output of the probe.</param>
	/// <returns><see langword="true"/> when <c>--git-dir</c> printed <c>.</c>.</returns>
	internal static bool IsGitDirectory(string output)
	{
		string[] lines = Ensure.NotNull(output).Split('\n');

		return lines.Length >= 2 && string.Equals(lines[1].TrimEnd('\r'), ".", StringComparison.Ordinal);
	}

	private static bool IsBare(string output) =>
		string.Equals(Ensure.NotNull(output).Split('\n')[0].TrimEnd('\r'), "true", StringComparison.Ordinal);

	private async Task ProbeAsync(CancellationToken cancellationToken)
	{
		// Asks "is there a repository at exactly this path", deliberately not via
		// GitProbes.IsWorkTreeAsync's --is-inside-work-tree: that answers a different question,
		// whether the path is inside *some* working tree. That wrongly reports AlreadyExisted =
		// true for a plain subdirectory of an existing repository (git init there creates a
		// nested repository), and wrongly reports AlreadyExisted = false for an existing bare
		// repository (git init there only prints a re-init warning).
		//
		// TryExecuteAsync, because failure is the expected answer: the directory may hold no
		// repository, or may not exist at all, and both exit 128 and both mean "not yet".
		GitResult<string> probe = await new GitTextBuilder(
			Runner, _targetPath, "rev-parse", "--is-bare-repository", "--git-dir", "--show-cdup")
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		// git init itself would reinitialise the refused repository and exit 0, so without this the
		// result would claim a new repository where one already stood (#323).
		GitProbes.ThrowIfBareRepositoryRefused(probe, _targetPath);

		bool found = probe.Success && probe.Value is not null;
		_alreadyExisted = found && IsRepositoryRoot(probe.Value!);
		_refusal = found ? RefusalFor(probe.Value!, _bare, _targetPath.WeakString) : null;
	}

	/// <summary>
	/// Reads the probe's answer: whether the target is the root of a working tree, as opposed to a
	/// git directory (a bare repository or a <c>.git</c> directory), or not a repository root at all.
	/// </summary>
	/// <remarks>
	/// A repository root whose <c>--git-dir</c> is anything but <c>.</c> has a working tree there:
	/// an ordinary repository (<c>.git</c>), or a submodule, linked worktree or
	/// <c>--separate-git-dir</c> repository (an absolute path).
	/// </remarks>
	/// <param name="output">The trimmed output of the probe.</param>
	/// <returns><see langword="true"/> when the target is the root of an existing working tree.</returns>
	internal static bool IsWorkTreeRoot(string output)
	{
		string[] lines = Ensure.NotNull(output).Split('\n');

		return IsRepositoryRoot(output) &&
			!string.Equals(lines[1].TrimEnd('\r'), ".", StringComparison.Ordinal);
	}

	/// <summary>
	/// Reads the probe's answer: whether the repository git found is rooted at the target itself.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>--git-dir</c> alone cannot tell. It prints <c>.git</c> for an ordinary repository at the
	/// target and <c>.</c> for a bare one, but an absolute path both for a repository rooted above
	/// the target and for one at the target whose <c>.git</c> is a file pointing elsewhere — a
	/// submodule, a linked worktree, or a <c>--separate-git-dir</c> repository. git re-initializes
	/// the latter, so it is the working-tree root, not the git directory, that decides.
	/// </para>
	/// <para>
	/// <c>--show-cdup</c> gives that root relative to the target: empty at the root, <c>../</c>
	/// and so on below it. It prints nothing at all outside a working tree, and the output is
	/// trimmed, so a missing line and an empty one read the same; the bare check comes first
	/// because a subdirectory of a bare repository is the one place that difference would matter.
	/// </para>
	/// </remarks>
	/// <param name="output">The trimmed output of the probe.</param>
	/// <returns><see langword="true"/> when a repository already exists at the target.</returns>
	internal static bool IsRepositoryRoot(string output)
	{
		string[] lines = Ensure.NotNull(output).Split('\n');

		if (lines.Length < 2)
		{
			return false;
		}

		// "." is the target itself being a git directory: a bare repository, or a .git directory.
		if (string.Equals(lines[1].TrimEnd('\r'), ".", StringComparison.Ordinal))
		{
			return true;
		}

		if (string.Equals(lines[0].TrimEnd('\r'), "true", StringComparison.Ordinal))
		{
			return false;
		}

		return lines.Length < 3 || lines[2].TrimEnd('\r').Length == 0;
	}
}
