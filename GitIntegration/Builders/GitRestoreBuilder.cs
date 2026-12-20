// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;

/// <summary>
/// Removes a whole file's staged changes, leaving the working tree alone.
/// </summary>
/// <remarks>
/// Unstaging one hunk of a file's patch is <c>Apply(text).ToIndex().Reversed()</c>. This builder is
/// the file-level verb, and the only option for a binary file, which has no hunks to apply in
/// reverse.
/// </remarks>
public interface IGitRestoreBuilder : IGitCommandBuilder<GitCompleted>
{
}

/// <summary>
/// Builds <c>git reset -q -- &lt;path&gt;</c>, which unstages the path.
/// </summary>
/// <remarks>
/// <c>git restore --staged</c> would read as the modern spelling, but with no <c>--source</c> it
/// restores the index from <c>HEAD</c>, and in a repository with no commits yet it dies with "could
/// not resolve HEAD". That is exactly when a user is most likely to have staged too much.
/// <c>git reset -- &lt;path&gt;</c> copies the path's entry from <c>HEAD</c> into the index, and
/// on an unborn branch it removes the entry, leaving the file untracked. It behaves that way on
/// every supported git, so there is no version to probe for.
/// <para>
/// <c>reset</c> exits 0 without a word for a path that matches nothing, where <c>restore --staged</c>
/// reports <c>did not match any file(s) known to git</c>. So the path is looked up first, in the
/// index with <c>ls-files --error-unmatch</c> and then in <c>HEAD</c> with <c>ls-tree</c>, and a
/// path neither knows fails with <c>ls-files</c>'s diagnostic rather than reporting success while
/// the file it was meant to name stays staged (#335). A known path with no staged change still
/// succeeds as a no-op, as it does under <c>restore --staged</c>.
/// </para>
/// </remarks>
/// <param name="runner">Runs the assembled command.</param>
/// <param name="repositoryPath">The repository to scope the command to.</param>
/// <param name="path">The path, relative to the repository root, to unstage.</param>
internal sealed class GitRestoreBuilder(IGitProcessRunner runner, AbsoluteDirectoryPath repositoryPath, RelativeFilePath path)
	: GitCommandBuilder<GitCompleted>(runner, repositoryPath), IGitRestoreBuilder
{
	private readonly RelativeFilePath _path = Ensure.NotNull(path);

	/// <inheritdoc />
	protected override bool PassesPathsLiterally => true;

	/// <summary>
	/// Appends the verb and the path, separating the two with a bare <c>--</c> rather than through
	/// <c>AppendOperands</c>.
	/// </summary>
	/// <remarks>
	/// A bare <c>--</c> has separated options from pathspecs for git's whole history, so it gives
	/// the same protection against a dash-leading path as the <c>--end-of-options</c> that
	/// <c>AppendOperands</c> writes, without needing git 2.24. <c>-q</c> suppresses the list of
	/// paths that still have unstaged changes, which <c>reset</c> otherwise prints.
	/// </remarks>
	/// <param name="arguments">The vector being assembled.</param>
	protected override void AppendVerbArguments(ICollection<string> arguments)
	{
		Ensure.NotNull(arguments);

		arguments.Add("reset");
		arguments.Add("-q");
		arguments.Add("--");
		arguments.Add(_path.WeakString);
	}

	/// <inheritdoc />
	public override async Task<GitCompleted> ExecuteAsync(CancellationToken cancellationToken = default)
	{
		GitProcessResult? unknown = await FindUnknownPathAsync(cancellationToken).ConfigureAwait(false);

		if (unknown is not null)
		{
			throw await CreateExceptionAsync(unknown, cancellationToken).ConfigureAwait(false);
		}

		return await base.ExecuteAsync(cancellationToken).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public override async Task<GitResult<GitCompleted>> TryExecuteAsync(CancellationToken cancellationToken = default)
	{
		GitProcessResult? unknown = await FindUnknownPathAsync(cancellationToken).ConfigureAwait(false);

		return unknown is null
			? await base.TryExecuteAsync(cancellationToken).ConfigureAwait(false)
			: GitResult<GitCompleted>.FromError(new GitCommandError
			{
				ExitCode = unknown.ExitCode,
				Arguments = unknown.Arguments,
				StandardError = GetDiagnostic(unknown),
			});
	}

	/// <summary>
	/// Looks the path up in the index and then in <c>HEAD</c>.
	/// </summary>
	/// <remarks>
	/// The index alone is not enough: a committed file removed with <c>rm --cached</c> is only in
	/// <c>HEAD</c>, and <c>reset</c> puts it back. On an unborn branch <c>ls-tree HEAD</c> fails, which
	/// is the right answer there, since the index is then all git knows.
	/// </remarks>
	/// <param name="cancellationToken">Cancels the lookups.</param>
	/// <returns>
	/// The failed index lookup when neither knows the path, or <see langword="null"/> when one does.
	/// A failure to run git in the repository at all also comes back here, for
	/// <see cref="GitCommandBuilder{TResult}.CreateException"/> to classify.
	/// </returns>
	private async Task<GitProcessResult?> FindUnknownPathAsync(CancellationToken cancellationToken)
	{
		GitProcessResult inIndex = await RunProbeAsync(["ls-files", "--error-unmatch"], cancellationToken).ConfigureAwait(false);

		if (inIndex.Success)
		{
			return null;
		}

		GitProcessResult inHead = await RunProbeAsync(["ls-tree", "--name-only", "HEAD"], cancellationToken).ConfigureAwait(false);

		return inHead.Success && !string.IsNullOrEmpty(inHead.StandardOutput) ? null : inIndex;
	}

	private Task<GitProcessResult> RunProbeAsync(string[] verb, CancellationToken cancellationToken) =>
		Runner.RunAsync(
			new GitProcessRequest { Arguments = new PathProbe(Runner, RepositoryPath, verb, _path).BuildArguments() },
			cancellationToken);

	/// <inheritdoc />
	protected override GitCompleted ParseResult(GitProcessResult result) =>
		new() { Arguments = Ensure.NotNull(result).Arguments };

	/// <summary>
	/// Assembles a lookup of the path with the same scoping and literal pathspecs as the reset.
	/// </summary>
	private sealed class PathProbe(IGitProcessRunner runner, AbsoluteDirectoryPath? repositoryPath, string[] verb, RelativeFilePath path)
		: GitCommandBuilder<GitCompleted>(runner, repositoryPath)
	{
		protected override bool PassesPathsLiterally => true;

		protected override void AppendVerbArguments(ICollection<string> arguments)
		{
			foreach (string argument in verb)
			{
				arguments.Add(argument);
			}

			arguments.Add("--");
			arguments.Add(path.WeakString);
		}

		protected override GitCompleted ParseResult(GitProcessResult result) =>
			new() { Arguments = Ensure.NotNull(result).Arguments };
	}
}
