// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;

/// <summary>
/// Creates an additional working tree.
/// </summary>
/// <remarks>
/// <see cref="CheckingOut"/>, <see cref="CreatingBranch"/>, <see cref="CreatingOrResettingBranch"/>
/// and <see cref="Detached"/> are four settings of one mode, and a later call replaces an earlier
/// one, as <c>IGitBranchListBuilder</c>'s <c>LocalOnly</c> and <c>RemoteOnly</c> already do. A vector
/// carrying two of them at once is one git rejects.
/// </remarks>
public interface IGitWorktreeAddBuilder : IGitCommandBuilder<GitCompleted>
{
	/// <summary>Checks out an existing branch in the new worktree. Replaces any previous mode.</summary>
	/// <remarks>
	/// <para>
	/// The branch must exist locally, or exist on exactly one remote, in which case git creates a
	/// local branch of that name tracking it. Any other name is refused before a worktree is created:
	/// <c>ExecuteAsync</c> throws <see cref="GitCommandException"/> and <c>TryExecuteAsync</c>
	/// returns a failed result. Without that check git checks out whatever the name resolves to, such
	/// as a remote-tracking branch (<c>origin/main</c>), a tag or an abbreviated object id, as a
	/// detached <c>HEAD</c>, and reports success.
	/// </para>
	/// <para>
	/// To detach at such a ref, use <see cref="Detached"/> with <see cref="From"/>. To create a local
	/// branch from a remote one, use <see cref="CreatingBranch"/> with <see cref="From"/>.
	/// </para>
	/// </remarks>
	/// <param name="branch">The branch to check out.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitWorktreeAddBuilder CheckingOut(GitBranchName branch);

	/// <summary>Creates a branch and checks it out in the new worktree. Replaces any previous mode.</summary>
	/// <remarks>Fails when the branch already exists; see <see cref="CreatingOrResettingBranch"/>.</remarks>
	/// <param name="branch">The branch to create.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitWorktreeAddBuilder CreatingBranch(GitBranchName branch);

	/// <summary>
	/// Creates a branch, resetting it when it already exists, and checks it out. Replaces any
	/// previous mode.
	/// </summary>
	/// <param name="branch">The branch to create or reset.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitWorktreeAddBuilder CreatingOrResettingBranch(GitBranchName branch);

	/// <summary>
	/// Checks out a commit rather than a branch. Replaces any previous mode. Also what a builder
	/// with no mode and no commit-ish does, at <c>HEAD</c>.
	/// </summary>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitWorktreeAddBuilder Detached();

	/// <summary>
	/// Sets the commit-ish the new worktree starts from: the start point for the branch-creating
	/// modes, and the commit to detach at for <see cref="Detached"/>.
	/// </summary>
	/// <remarks>
	/// Writes the same operand as <see cref="CheckingOut"/>, so the later of the two calls wins.
	/// Distinct from it only in taking a <see cref="GitRefName"/>, which admits a tag or a raw
	/// revision rather than a branch alone.
	/// </remarks>
	/// <param name="commitish">The revision to start from.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitWorktreeAddBuilder From(GitRefName commitish);

	/// <summary>Creates the worktree even when git would otherwise refuse.</summary>
	/// <remarks>
	/// Git refuses when the branch is already checked out in another worktree, and when the
	/// destination is a missing-but-registered worktree directory.
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitWorktreeAddBuilder Force();

	/// <summary>Registers the worktree without populating its working directory.</summary>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitWorktreeAddBuilder WithoutCheckout();
}

/// <summary>
/// Builds <c>git worktree add</c>.
/// </summary>
/// <remarks>
/// <para>
/// With no mode and no commit-ish, the builder emits <c>--detach</c>: a worktree at <c>HEAD</c> with
/// no branch. Bare <c>git worktree add &lt;path&gt;</c> would instead create a branch named after the
/// path's last segment, check out an existing branch of that name, or (under the host's
/// <c>worktree.guessRemote</c>) base one on a remote branch, so the outcome would depend on the
/// folder's name and the host's config rather than on what the caller asked for.
/// </para>
/// <para>
/// <c>--guess-remote</c> is deliberately not exposed. Plain <c>git worktree add &lt;path&gt;
/// &lt;branch&gt;</c> already creates a local tracking branch when the name matches exactly one
/// remote, which covers creating a worktree for a branch that exists only on the remote.
/// <c>--guess-remote</c> extends that to the case where no branch is named at all, which this
/// builder never leaves to git: it either names a branch or detaches.
/// </para>
/// </remarks>
/// <param name="runner">Runs the assembled command.</param>
/// <param name="repositoryPath">The repository to scope the command to.</param>
/// <param name="path">Where the new worktree goes.</param>
internal sealed class GitWorktreeAddBuilder(
	IGitProcessRunner runner,
	AbsoluteDirectoryPath repositoryPath,
	AbsoluteDirectoryPath path)
	: GitCommandBuilder<GitCompleted>(runner, repositoryPath), IGitWorktreeAddBuilder
{
	private enum AddMode
	{
		Plain,
		CreateBranch,
		CreateOrResetBranch,
		Detach,
	}

	private readonly AbsoluteDirectoryPath _path = Ensure.NotNull(path);

	private AddMode _mode = AddMode.Plain;
	private string? _branch;
	private string? _commitish;
	private string? _checkingOut;
	private bool _force;
	private bool _withoutCheckout;

	/// <inheritdoc />
	public IGitWorktreeAddBuilder CheckingOut(GitBranchName branch)
	{
		Ensure.NotNull(branch);

		_mode = AddMode.Plain;
		_branch = null;
		_commitish = branch.WeakString;
		_checkingOut = branch.WeakString;
		return this;
	}

	/// <inheritdoc />
	public IGitWorktreeAddBuilder CreatingBranch(GitBranchName branch)
	{
		Ensure.NotNull(branch);

		_mode = AddMode.CreateBranch;
		_checkingOut = null;
		_branch = OptionGuard.NotAnOption(branch.WeakString, "A new worktree branch", nameof(branch));
		return this;
	}

	/// <inheritdoc />
	public IGitWorktreeAddBuilder CreatingOrResettingBranch(GitBranchName branch)
	{
		Ensure.NotNull(branch);

		_mode = AddMode.CreateOrResetBranch;
		_checkingOut = null;
		_branch = OptionGuard.NotAnOption(branch.WeakString, "A new worktree branch", nameof(branch));
		return this;
	}

	/// <inheritdoc />
	public IGitWorktreeAddBuilder Detached()
	{
		_mode = AddMode.Detach;
		_checkingOut = null;
		_branch = null;
		return this;
	}

	/// <inheritdoc />
	public IGitWorktreeAddBuilder From(GitRefName commitish)
	{
		Ensure.NotNull(commitish);

		_commitish = commitish.WeakString;
		_checkingOut = null;
		return this;
	}

	/// <inheritdoc />
	public IGitWorktreeAddBuilder Force()
	{
		_force = true;
		return this;
	}

	/// <inheritdoc />
	public IGitWorktreeAddBuilder WithoutCheckout()
	{
		_withoutCheckout = true;
		return this;
	}

	/// <inheritdoc />
	protected override void AppendVerbArguments(ICollection<string> arguments)
	{
		Ensure.NotNull(arguments);

		arguments.Add("worktree");
		arguments.Add("add");

		if (_force)
		{
			arguments.Add("--force");
		}

		if (_withoutCheckout)
		{
			arguments.Add("--no-checkout");
		}

		switch (_mode)
		{
			case AddMode.CreateBranch:
				arguments.Add("-b");
				arguments.Add(_branch!);
				break;
			case AddMode.CreateOrResetBranch:
				arguments.Add("-B");
				arguments.Add(_branch!);
				break;
			case AddMode.Detach:
				arguments.Add("--detach");
				break;
			case AddMode.Plain when _commitish is null:
				// Without a branch or commit-ish git invents a branch from the path's last segment,
				// or reuses one of that name; detaching at HEAD is the only side-effect-free reading.
				arguments.Add("--detach");
				break;
			case AddMode.Plain:
			default:
				break;
		}

		// The path and the commit-ish are both caller-supplied operands and share one end-of-options
		// marker, which git reads as applying to everything after it.
		if (_commitish is null)
		{
			AppendOperands(arguments, _path.WeakString);
		}
		else
		{
			AppendOperands(arguments, _path.WeakString, _commitish);
		}
	}

	/// <inheritdoc />
	protected override GitCompleted ParseResult(GitProcessResult result) =>
		new() { Arguments = Ensure.NotNull(result).Arguments };

	/// <inheritdoc />
	public override async Task<GitCompleted> ExecuteAsync(CancellationToken cancellationToken = default)
	{
		string? refusal = await ProbeCheckingOutAsync(cancellationToken).ConfigureAwait(false);

		if (refusal is not null)
		{
			// Exit code -1 and an empty vector, because no git command that changes anything ran.
			// GitCommandException documents -1 as its "no data" default for exactly this reason.
			throw new GitCommandException(refusal, -1, [], string.Empty);
		}

		return await base.ExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public override async Task<GitResult<GitCompleted>> TryExecuteAsync(CancellationToken cancellationToken = default)
	{
		string? refusal = await ProbeCheckingOutAsync(cancellationToken).ConfigureAwait(false);

		if (refusal is not null)
		{
			return GitResult<GitCompleted>.FromError(new GitCommandError
			{
				ExitCode = -1,
				Arguments = [],
				StandardError = refusal,
			});
		}

		return await base.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Decides whether the branch <see cref="CheckingOut"/> named is one git will check out as a
	/// branch, rather than as a detached <c>HEAD</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// git reads the operand as a branch only when <c>refs/heads/&lt;name&gt;</c> exists, or when it
	/// can create one from a remote-tracking branch of that name on exactly one remote. Otherwise it
	/// checks out whatever the name resolves to, detached, and exits 0
	/// (ktsu-dev/GitIntegration#249). This probe applies the same two rules before
	/// <c>worktree add</c> runs, and refuses any other name.
	/// </para>
	/// <para>
	/// When git cannot answer the probe, the name is not refused: <c>worktree add</c> then runs and
	/// its own failure, such as "not a git repository", is the one the caller sees.
	/// </para>
	/// </remarks>
	/// <param name="cancellationToken">Cancels the probe.</param>
	/// <returns>The reason for refusing, or <see langword="null"/> to go ahead.</returns>
	private async Task<string?> ProbeCheckingOutAsync(CancellationToken cancellationToken)
	{
		if (_mode != AddMode.Plain || _checkingOut is null)
		{
			return null;
		}

		string name = _checkingOut;

		GitResult<string> refs = await new GitTextBuilder(
				Runner,
				RepositoryPath,
				"for-each-ref",
				"--format=%(refname)",
				"--end-of-options",
				$"refs/heads/{name}",
				$"refs/remotes/*/{name}")
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		if (!refs.Success || refs.Value is null)
		{
			return null;
		}

		string[] refNames = refs.Value.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		if (refNames.Contains($"refs/heads/{name}", StringComparer.Ordinal))
		{
			return null;
		}

		int trackingRemotes = 0;

		if (refNames.Any(static refName => refName.StartsWith("refs/remotes/", StringComparison.Ordinal)))
		{
			GitResult<string> remotes = await new GitTextBuilder(Runner, RepositoryPath, "remote")
				.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

			if (!remotes.Success || remotes.Value is null)
			{
				return null;
			}

			// Matched against the configured remotes rather than by splitting the ref name, because a
			// remote's name may itself contain a slash.
			trackingRemotes = remotes.Value
				.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Count(remote => refNames.Contains($"refs/remotes/{remote}/{name}", StringComparer.Ordinal));
		}

		return trackingRemotes switch
		{
			1 => null,
			0 => $"'{name}' is not a local branch, and no remote has a branch of that name, so git would "
				+ "check it out as a detached HEAD. Use Detached().From(...) to detach at a ref, or "
				+ "CreatingBranch(...).From(...) to create a branch from one.",
			_ => $"'{name}' is not a local branch, and {trackingRemotes} remotes have a branch of that "
				+ "name, so git cannot tell which to track. Use CreatingBranch(...).From(...) to create "
				+ "the branch from one of them.",
		};
	}
}
