// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;

/// <summary>
/// Lists commits.
/// </summary>
public interface IGitLogBuilder : IGitCommandBuilder<IReadOnlyList<GitCommit>>
{
	/// <summary>Limits the result to at most this many commits.</summary>
	/// <param name="maxCount">The maximum number of commits to return.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="maxCount"/> is negative.</exception>
	public IGitLogBuilder Take(int maxCount);

	/// <summary>Skips this many commits before returning any.</summary>
	/// <param name="count">The number of commits to skip.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
	public IGitLogBuilder Skip(int count);

	/// <summary>
	/// Lists commits reachable from this revision instead of from HEAD. A range expression such as
	/// <c>main..feature</c> is accepted.
	/// </summary>
	/// <param name="revision">The revision or range.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="revision"/> is <see langword="null"/>.</exception>
	public IGitLogBuilder ForRevision(GitRefName revision);

	/// <summary>Limits the result to commits touching this path. May be called more than once.</summary>
	/// <param name="path">The path, relative to the repository root.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
	public IGitLogBuilder ForPath(RelativeFilePath path);

	/// <summary>Follows only the first parent of a merge, hiding the merged-in history.</summary>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitLogBuilder FirstParentOnly();

	/// <summary>
	/// Lists commits reachable from every reference, not only from HEAD or from
	/// <see cref="ForRevision"/>.
	/// </summary>
	/// <remarks>
	/// Emits <c>--all</c>, which covers everything under <c>refs/</c>, and that breadth is
	/// load-bearing rather than incidental. The narrower <c>--branches</c> covers only
	/// <c>refs/heads</c>, which misses a commit on a detached HEAD — and a detached HEAD is the
	/// <em>normal</em> state of a submodule working directory, since a submodule is checked out at
	/// the commit its gitlink records rather than on a branch. Paired with
	/// <see cref="ExcludingRemoteTrackingRefs"/>, a check built on <c>--branches</c> would therefore
	/// report "nothing unpushed" for a submodule holding commits that exist nowhere else, which is
	/// precisely the case where a wrong answer causes data loss.
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitLogBuilder IncludingAllRefs();

	/// <summary>
	/// Excludes every commit any remote-tracking reference already contains.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Emits <c>--not --remotes --glob=refs/prefetch/*</c>. Besides <c>refs/remotes</c>, the
	/// <c>refs/prefetch</c> namespace counts as a remote copy: the prefetch task of
	/// <c>git maintenance start</c> and Scalar fetches remote branches into
	/// <c>refs/prefetch/remotes/&lt;remote&gt;/*</c> without moving the remote-tracking branches, so
	/// a commit found only there came from the remote. No other namespace outside
	/// <c>refs/remotes</c> is treated as remote evidence.
	/// </para>
	/// <para>
	/// Combined with <see cref="IncludingAllRefs"/> this answers
	/// "which commits in this repository does no remote have?" — the check to run before discarding a
	/// working copy, to know whether doing so would destroy work that exists nowhere else. Combined
	/// with <see cref="ForRevision"/> instead, it narrows the same question to one revision's
	/// history. With neither, it answers for HEAD, which the builder then names explicitly: git stops
	/// defaulting to HEAD once <c>--remotes</c> is given, and would otherwise list nothing.
	/// </para>
	/// <para>
	/// Reported as a commit list rather than a bare yes or no, because a caller that only wants the
	/// yes or no reads <c>Count &gt; 0</c>, while one that wants to show a user what is at stake
	/// already has the commits. It composes with <see cref="Take"/>, <see cref="ForPath"/>, and
	/// <see cref="FirstParentOnly"/> for the same reason a dedicated verb was not added.
	/// </para>
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitLogBuilder ExcludingRemoteTrackingRefs();
}

/// <summary>
/// Builds <c>git log -z</c> with this library's pinned format.
/// </summary>
/// <param name="runner">Runs the assembled command.</param>
/// <param name="repositoryPath">The repository to scope the command to.</param>
internal sealed class GitLogBuilder(IGitProcessRunner runner, AbsoluteDirectoryPath repositoryPath)
	: GitCommandBuilder<IReadOnlyList<GitCommit>>(runner, repositoryPath), IGitLogBuilder
{
	private readonly List<RelativeFilePath> _paths = [];
	private int? _maxCount;
	private int? _skip;
	private GitRefName? _revision;
	private bool _firstParentOnly;
	/// <summary>
	/// The namespace git maintenance's prefetch task fetches remote branches into, which counts as a
	/// remote copy for <see cref="IGitLogBuilder.ExcludingRemoteTrackingRefs"/>.
	/// </summary>
	internal const string PrefetchRefsGlob = "--glob=refs/prefetch/*";

	private bool _includingAllRefs;
	private bool _excludingRemoteTrackingRefs;

	/// <inheritdoc />
	public IGitLogBuilder Take(int maxCount)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(maxCount);
		_maxCount = maxCount;
		return this;
	}

	/// <inheritdoc />
	public IGitLogBuilder Skip(int count)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(count);
		_skip = count;
		return this;
	}

	/// <inheritdoc />
	public IGitLogBuilder ForRevision(GitRefName revision)
	{
		_revision = Ensure.NotNull(revision);
		return this;
	}

	/// <inheritdoc />
	public IGitLogBuilder ForPath(RelativeFilePath path)
	{
		_paths.Add(Ensure.NotNull(path));
		return this;
	}

	/// <inheritdoc />
	public IGitLogBuilder FirstParentOnly()
	{
		_firstParentOnly = true;
		return this;
	}

	/// <inheritdoc />
	public IGitLogBuilder IncludingAllRefs()
	{
		_includingAllRefs = true;
		return this;
	}

	/// <inheritdoc />
	public IGitLogBuilder ExcludingRemoteTrackingRefs()
	{
		_excludingRemoteTrackingRefs = true;
		return this;
	}

	/// <inheritdoc />
	protected override bool PassesPathsLiterally => _paths.Count > 0;

	/// <inheritdoc />
	protected override void AppendVerbArguments(ICollection<string> arguments)
	{
		Ensure.NotNull(arguments);

		arguments.Add("log");

		// log.showSignature makes git print each commit's signature check to standard output ahead of
		// the record, custom --format or not, which the parser would read as part of the commit id.
		// Commit() reuses this vector for its read-back, so the same flag keeps it working too.
		arguments.Add("--no-show-signature");

		// log.follow makes git follow renames whenever exactly one path is given, so ForPath would return
		// a different history on a host that sets it, and disagree with RevList().ForPath for the same path.
		arguments.Add("--no-follow");

		// i18n.logOutputEncoding (or i18n.commitEncoding, which it defaults to) makes git re-encode names
		// and messages into that charset, while the parser decodes UTF-8, so a Latin-1 host would read
		// "José" back as "Jos\uFFFD" (ktsu-dev/GitIntegration#246). Commit()'s read-back shares this.
		arguments.Add("--encoding=UTF-8");
		arguments.Add("-z");
		arguments.Add("--format=" + GitOutputFormats.LogFormat);

		if (_maxCount is int maxCount)
		{
			arguments.Add("--max-count=" + maxCount.ToString(CultureInfo.InvariantCulture));
		}

		if (_skip is int skip)
		{
			arguments.Add("--skip=" + skip.ToString(CultureInfo.InvariantCulture));
		}

		if (_firstParentOnly)
		{
			arguments.Add("--first-parent");
		}

		// --all must precede --not: git negates everything following a --not, so "--not --remotes
		// --all" excludes every reference instead of including them, and reports an empty log rather
		// than failing. Verified against git 2.43.
		if (_includingAllRefs)
		{
			arguments.Add("--all");
		}

		if (_excludingRemoteTrackingRefs)
		{
			// The three tokens are emitted together and in this order, and the closing --not is what
			// makes the pair safe rather than merely conventional.
			//
			// --not reverses the sense of every revision specifier that follows it, up to the next
			// --not. Without the closing one, a revision from ForRevision or a pathspec from ForPath
			// would fall inside the negation and be excluded instead of selected — "--not --remotes
			// <revision>" asks for commits in neither, which is a different question that quietly
			// returns nothing rather than failing. Closing the negation immediately scopes it to
			// --remotes alone, so nothing emitted below can be captured by it, now or after a future
			// option is added here.
			//
			// git also requires --not to precede every non-option argument, so this cannot instead be
			// deferred until after the operands: "git log --end-of-options HEAD --not --remotes" dies
			// with "fatal: option '--not' must come before non-option arguments". Both behaviors
			// verified against git 2.43.
			//
			// refs/prefetch/* is excluded with --remotes because it holds remote state too: the
			// prefetch task of "git maintenance start" and Scalar fetches into
			// refs/prefetch/remotes/<remote>/*, deliberately outside refs/remotes so that origin/main
			// does not move. --all includes those refs, so without this a commit that only came from
			// the remote reads as work that exists nowhere else (ktsu-dev/GitIntegration#254).
			// Verified against git 2.43.
			arguments.Add("--not");
			arguments.Add("--remotes");
			arguments.Add(PrefetchRefsGlob);
			arguments.Add("--not");
		}

		bool emittedRevision = true;
		if (_revision is not null)
		{
			AppendOperands(arguments, _revision.WeakString);
		}
		else if (_excludingRemoteTrackingRefs && !_includingAllRefs)
		{
			// git falls back to HEAD only when no revision input was given at all, and --remotes counts
			// as input even when negated, so without an explicit HEAD "--not --remotes --not" selects
			// nothing and reads as "nothing unpushed". Verified against git 2.43.
			AppendOperands(arguments, "HEAD");
		}
		else
		{
			emittedRevision = false;
		}

		if (emittedRevision || _paths.Count > 0)
		{
			// A pathspec goes after --, which is its own end-of-options marker for that position.
			// The revision must already have been emitted: git reads everything after -- as a
			// filename, so a revision placed there returns an empty log rather than failing.
			//
			// The -- is emitted after a revision even with no paths. --end-of-options settles that an
			// operand is not a flag, but not whether it is a revision or a path, and git only stops
			// guessing at --. Without it, a branch named like a directory fails as "ambiguous
			// argument", and a missing revision that matches a path returns that path's history
			// instead of failing (ktsu-dev/GitIntegration#168). GitCheckoutBuilder does the same.
			AppendPathspecs(arguments, _paths);
		}
	}

	/// <inheritdoc />
	protected override IReadOnlyList<GitCommit> ParseResult(GitProcessResult result) =>
		GitLogParser.Parse(Ensure.NotNull(result).StandardOutput);

	/// <inheritdoc />
	public override async Task<IReadOnlyList<GitCommit>> ExecuteAsync(CancellationToken cancellationToken = default)
	{
		try
		{
			return await base.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (GitCommandException) when (ReadsFromHead)
		{
			if (await IsHeadUnbornAsync(cancellationToken).ConfigureAwait(false))
			{
				return [];
			}

			throw;
		}
	}

	/// <inheritdoc />
	public override async Task<GitResult<IReadOnlyList<GitCommit>>> TryExecuteAsync(CancellationToken cancellationToken = default)
	{
		GitResult<IReadOnlyList<GitCommit>> result = await base.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		return !result.Success && ReadsFromHead && await IsHeadUnbornAsync(cancellationToken).ConfigureAwait(false)
			? GitResult<IReadOnlyList<GitCommit>>.FromValue([])
			: result;
	}

	/// <summary>
	/// Whether the log walks from HEAD because the caller named no starting point of their own.
	/// </summary>
	/// <remarks>
	/// <see cref="IncludingAllRefs"/> walks every reference instead, and git already answers that
	/// with an empty log on a repository with no commits. An explicit <see cref="ForRevision"/> is
	/// left alone so a revision that does not exist still fails.
	/// </remarks>
	private bool ReadsFromHead => _revision is null && !_includingAllRefs;

	/// <summary>
	/// Asks git whether HEAD names a branch with no commits yet, as it does straight after
	/// <c>init</c>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Taken only after <c>log</c> has already failed, so the common case still costs one
	/// invocation. On an unborn HEAD <c>log</c> exits 128 with "does not have any commits yet", or
	/// with "unknown revision" once <see cref="ExcludingRemoteTrackingRefs"/> names HEAD explicitly,
	/// so the failure alone does not say which it was, and matching both texts would be brittle.
	/// </para>
	/// <para>
	/// <c>rev-parse --verify -q HEAD</c> exits 1 with no output when HEAD does not resolve, and 128
	/// for everything else that can go wrong, such as the path not being a repository at all, so
	/// only exit code 1 is read as unborn. Verified against git 2.43.
	/// </para>
	/// </remarks>
	/// <param name="cancellationToken">Cancels the probe.</param>
	/// <returns><see langword="true"/> when HEAD has no commit to resolve to.</returns>
	private async Task<bool> IsHeadUnbornAsync(CancellationToken cancellationToken)
	{
		GitResult<string> probe = await new GitTextBuilder(Runner, RepositoryPath, "rev-parse", "--verify", "-q", "HEAD")
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		return !probe.Success && probe.Error?.ExitCode == 1;
	}
}
