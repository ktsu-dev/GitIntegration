// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;

using ktsu.Semantics.Paths;

/// <summary>
/// Lists the paths that differ between two states of the repository.
/// </summary>
public interface IGitDiffBuilder : IGitCommandBuilder<IReadOnlyList<GitDiffEntry>>
{
	/// <summary>
	/// Compares the index instead of the working tree: against HEAD, or against the revision
	/// <see cref="Against"/> names.
	/// </summary>
	/// <remarks>
	/// Cannot be combined with <see cref="Between"/>: git refuses <c>--cached</c> alongside two
	/// revisions. A caller may set both in either order, so only the finished configuration can
	/// detect the contradiction; <c>BuildArguments</c> throws <see cref="InvalidOperationException"/>
	/// when both are set, before a process is even spawned.
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitDiffBuilder Staged();

	/// <summary>
	/// Compares against one revision. Replaces any previous revision selection.
	/// </summary>
	/// <param name="revision">The revision to compare against.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="revision"/> is <see langword="null"/>.</exception>
	public IGitDiffBuilder Against(GitRefName revision);

	/// <summary>
	/// Compares two revisions. Replaces any previous revision selection.
	/// </summary>
	/// <param name="fromRevision">The revision to compare from.</param>
	/// <param name="toRevision">The revision to compare to.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException">
	/// <paramref name="fromRevision"/> or <paramref name="toRevision"/> is <see langword="null"/>.
	/// </exception>
	public IGitDiffBuilder Between(GitRefName fromRevision, GitRefName toRevision);

	/// <summary>Reports a delete and an add of similar content as a rename.</summary>
	/// <remarks>
	/// Detection is off until this or <see cref="DetectCopies"/> is called, whatever
	/// <c>diff.renames</c> the host has configured.
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitDiffBuilder DetectRenames();

	/// <summary>Reports an add whose content came from an existing file as a copy.</summary>
	/// <remarks>
	/// Copies are not reported until this is called, whatever <c>diff.renames</c> the host has
	/// configured.
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitDiffBuilder DetectCopies();

	/// <summary>Limits the result to this path. May be called more than once.</summary>
	/// <param name="path">The path, relative to the repository root.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
	public IGitDiffBuilder ForPath(RelativeFilePath path);

	/// <summary>
	/// Reports how many lines each change added and removed, in
	/// <see cref="GitDiffEntry.Insertions"/> and <see cref="GitDiffEntry.Deletions"/>.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Opt-in rather than always on. Without it the command and its output volume are unchanged for
	/// the many callers that only want the path list, and nothing about the default result shifts.
	/// </para>
	/// <para>
	/// Switches the command from <c>--name-status</c> to <c>--raw --numstat</c>, because the two
	/// display formats a caller might expect to combine do not: asking for <c>--name-status</c> and
	/// <c>--numstat</c> together makes the last one win rather than producing both. <c>--raw</c> is
	/// the form that does combine, and it carries everything <c>--name-status</c> does — the change
	/// letter and the similarity score — so nothing is lost and no second invocation is needed.
	/// </para>
	/// <para>
	/// Counting how many <em>files</em> changed needs none of this: the result already holds one
	/// entry per path, so <c>Count</c> is the file count.
	/// </para>
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitDiffBuilder WithLineCounts();
}

/// <summary>
/// Builds <c>git diff --name-status -z</c>, or <c>git diff --raw --numstat -z</c> when line counts
/// were asked for.
/// </summary>
/// <param name="runner">Runs the assembled command.</param>
/// <param name="repositoryPath">The repository to scope the command to.</param>
internal sealed class GitDiffBuilder(IGitProcessRunner runner, AbsoluteDirectoryPath repositoryPath)
	: GitCommandBuilder<IReadOnlyList<GitDiffEntry>>(runner, repositoryPath), IGitDiffBuilder
{
	private readonly List<RelativeFilePath> _paths = [];

	// One slot, so Against and Between cannot combine into a three-revision vector git would reject.
	private string[] _revisions = [];
	private bool _staged;
	private bool _detectRenames;
	private bool _detectCopies;
	private bool _withLineCounts;

	/// <inheritdoc />
	public IGitDiffBuilder Staged()
	{
		_staged = true;
		return this;
	}

	/// <inheritdoc />
	public IGitDiffBuilder Against(GitRefName revision)
	{
		_revisions = [Ensure.NotNull(revision).WeakString];
		return this;
	}

	/// <inheritdoc />
	public IGitDiffBuilder Between(GitRefName fromRevision, GitRefName toRevision)
	{
		_revisions = [Ensure.NotNull(fromRevision).WeakString, Ensure.NotNull(toRevision).WeakString];
		return this;
	}

	/// <inheritdoc />
	public IGitDiffBuilder DetectRenames()
	{
		_detectRenames = true;
		return this;
	}

	/// <inheritdoc />
	public IGitDiffBuilder DetectCopies()
	{
		_detectCopies = true;
		return this;
	}

	/// <inheritdoc />
	public IGitDiffBuilder ForPath(RelativeFilePath path)
	{
		_paths.Add(Ensure.NotNull(path));
		return this;
	}

	/// <inheritdoc />
	public IGitDiffBuilder WithLineCounts()
	{
		_withLineCounts = true;
		return this;
	}

	/// <inheritdoc />
	protected override bool PassesPathsLiterally => _paths.Count > 0;

	/// <inheritdoc />
	protected override void AppendVerbArguments(ICollection<string> arguments)
	{
		Ensure.NotNull(arguments);

		// Real git answers "diff --cached <a> <b>" with its whole usage screen and exit 129 (verified
		// against git 2.43), which names neither call. Against shares the revision slot with Between
		// and takes one revision, which --cached accepts, so only Between conflicts with Staged.
		if (_staged && _revisions.Length > 1)
		{
			throw new InvalidOperationException(
				"Staged and Between cannot both be requested: git refuses --cached alongside two " +
				"revisions.");
		}

		// With diff.autoRefreshIndex=false, git diff skips refreshing stat information and reports a
		// file whose stat changed but whose content did not (an editor save, touch, a build tool) as
		// modified. With --numstat that phantom entry has no numstat record, so WithLineCounts fails
		// the whole diff, and Diff and Status disagree depending on which ran first. A -c on the
		// vector beats the value in any config file, and it has to precede the subcommand to be read
		// at all (ktsu-dev/GitIntegration#300).
		arguments.Add("-c");
		arguments.Add("diff.autoRefreshIndex=true");

		arguments.Add("diff");

		// --name-status and --numstat are both display formats, and git lets the last one win rather
		// than emitting both. --raw is the form that combines with --numstat, and it is a superset of
		// --name-status for this library's purposes: the same change letter and similarity score,
		// plus modes and blob object ids this parser ignores. Verified against git 2.43 and 2.55.
		if (_withLineCounts)
		{
			arguments.Add("--raw");
			arguments.Add("--numstat");
		}
		else
		{
			arguments.Add("--name-status");
		}

		arguments.Add("-z");

		// diff.ignoreSubmodules=all in a host's config would drop a moved or dirty submodule from the
		// list entirely, so the same working copy reports different changes on different machines
		// (ktsu-dev/GitIntegration#190).
		arguments.Add("--ignore-submodules=none");

		if (_staged)
		{
			arguments.Add("--cached");
		}

		// Git has defaulted diff.renames to true since 2.9, so leaving detection unspecified hands the
		// choice to the host's config: DetectRenames() becomes a no-op, diff.renames=copies reports
		// copies nobody asked for, and Diff() disagrees with Patch(), which pins this the same way.
		if (_detectRenames)
		{
			arguments.Add("--find-renames");
		}

		if (_detectCopies)
		{
			arguments.Add("--find-copies");
		}

		if (!_detectRenames && !_detectCopies)
		{
			arguments.Add("--no-renames");
		}

		if (_revisions.Length > 0)
		{
			AppendOperands(arguments, _revisions);
		}

		// After a revision even with no paths, as in GitLogBuilder: without it git guesses whether
		// the operand is a revision or a path, so a missing revision that matches a directory returns
		// that directory's working-tree diff instead of failing (ktsu-dev/GitIntegration#168).
		if (_revisions.Length > 0 || _paths.Count > 0)
		{
			AppendPathspecs(arguments, _paths);
		}
	}

	/// <inheritdoc />
	protected override IReadOnlyList<GitDiffEntry> ParseResult(GitProcessResult result) =>
		_withLineCounts
			? GitDiffParser.ParseWithLineCounts(Ensure.NotNull(result).StandardOutput)
			: GitDiffParser.Parse(Ensure.NotNull(result).StandardOutput);
}
