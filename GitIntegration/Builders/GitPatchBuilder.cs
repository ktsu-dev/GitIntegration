// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;

using ktsu.Semantics.Paths;

/// <summary>
/// Reads a patch: the hunks and lines a caller needs to show or stage a change, rather than the
/// per-file counts <see cref="IGitDiffBuilder"/> reports.
/// </summary>
/// <remarks>
/// An untracked file never appears, because <c>git diff</c> does not show one. Staging it is
/// <see cref="IGitAddBuilder"/>. A staging view therefore draws its file list from
/// <see cref="IGitStatusBuilder"/> and its hunks from here, and those two sources disagree about
/// untracked content.
/// <para>
/// Git's output is decoded as UTF-8, so a file whose bytes are not valid UTF-8 comes back with
/// every invalid byte replaced by U+FFFD. Git diffs such a file as text, because it decides binary
/// on NUL bytes rather than on encoding validity, and <see cref="GitRepository.Apply"/> refuses a
/// patch carrying that character rather than staging the replacement bytes.
/// </para>
/// </remarks>
public interface IGitPatchBuilder : IGitCommandBuilder<GitPatch>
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
	public IGitPatchBuilder Staged();

	/// <summary>Sets how many lines of surrounding context each hunk carries.</summary>
	/// <remarks>
	/// Zero is refused. A zero-context patch is one <c>git apply</c> accepts only under
	/// <c>--unidiff-zero</c>, an option <see cref="IGitApplyBuilder"/> does not offer, so a hunk read
	/// that way could never be staged through this library and the failure would name the index
	/// rather than the setting that caused it.
	/// </remarks>
	/// <param name="lines">
	/// The number of context lines, at least one. Three, git's stock default, applies when this is
	/// never called, whatever <c>diff.context</c> the host has configured.
	/// </param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="lines"/> is less than one.</exception>
	public IGitPatchBuilder WithContext(int lines);

	/// <summary>Limits the result to this path. May be called more than once.</summary>
	/// <param name="path">The path, relative to the repository root.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
	public IGitPatchBuilder ForPath(RelativeFilePath path);

	/// <summary>
	/// Compares against one revision. Replaces any previous revision selection.
	/// </summary>
	/// <param name="revision">The revision to compare against.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="revision"/> is <see langword="null"/>.</exception>
	public IGitPatchBuilder Against(GitRefName revision);

	/// <summary>
	/// Compares two revisions. Replaces any previous revision selection.
	/// </summary>
	/// <param name="fromRevision">The revision to compare from.</param>
	/// <param name="toRevision">The revision to compare to.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException">
	/// <paramref name="fromRevision"/> or <paramref name="toRevision"/> is <see langword="null"/>.
	/// </exception>
	public IGitPatchBuilder Between(GitRefName fromRevision, GitRefName toRevision);

	/// <summary>Reports a delete and an add of similar content as a rename.</summary>
	/// <remarks>
	/// Detection is off until this is called, whatever <c>diff.renames</c> the host has configured.
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitPatchBuilder DetectRenames();
}

/// <summary>
/// Builds <c>git diff</c>, with every option and setting pinned that would otherwise change the
/// shape of the patch, and parses its output through <see cref="GitPatchParser"/>.
/// </summary>
/// <param name="runner">Runs the assembled command.</param>
/// <param name="repositoryPath">The repository to scope the command to.</param>
internal sealed class GitPatchBuilder(IGitProcessRunner runner, AbsoluteDirectoryPath repositoryPath)
	: GitCommandBuilder<GitPatch>(runner, repositoryPath), IGitPatchBuilder
{
	private readonly List<RelativeFilePath> _paths = [];

	// One slot, so Against and Between cannot combine into a three-revision vector git would reject.
	private string[] _revisions = [];
	private bool _staged;
	// Git's stock default, pinned so diff.context in a config file cannot change the hunk shape.
	// diff.interHunkContext is pinned beside it in AppendVerbArguments, for the same reason.
	private const int DefaultContextLines = 3;

	private int? _contextLines;
	private bool _detectRenames;

	/// <inheritdoc />
	public IGitPatchBuilder Staged()
	{
		_staged = true;
		return this;
	}

	/// <inheritdoc />
	public IGitPatchBuilder WithContext(int lines)
	{
		if (lines < 1)
		{
			throw new ArgumentOutOfRangeException(
				nameof(lines),
				lines,
				"A hunk needs at least one line of context. Git apply reads a zero-context patch only "
				+ "with --unidiff-zero, which this library does not offer, so a patch read that way "
				+ "could never be staged back through Apply.");
		}

		_contextLines = lines;
		return this;
	}

	/// <inheritdoc />
	public IGitPatchBuilder ForPath(RelativeFilePath path)
	{
		_paths.Add(Ensure.NotNull(path));
		return this;
	}

	/// <inheritdoc />
	public IGitPatchBuilder Against(GitRefName revision)
	{
		_revisions = [Ensure.NotNull(revision).WeakString];
		return this;
	}

	/// <inheritdoc />
	public IGitPatchBuilder Between(GitRefName fromRevision, GitRefName toRevision)
	{
		_revisions = [Ensure.NotNull(fromRevision).WeakString, Ensure.NotNull(toRevision).WeakString];
		return this;
	}

	/// <inheritdoc />
	public IGitPatchBuilder DetectRenames()
	{
		_detectRenames = true;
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

		// diff.suppressBlankEmpty makes git print an empty context line as a bare newline with no
		// leading space, which a patch reader cannot tell from the end of a hunk. A -c on the
		// vector beats the value in any config file, and it has to precede the subcommand to be
		// read at all.
		arguments.Add("-c");
		arguments.Add("diff.suppressBlankEmpty=false");

		arguments.Add("diff");

		// Correctness, not tidiness. A repository with a gitattributes diff driver emits
		// human-readable output in place of a patch, which no caller can apply, and --no-color
		// guards a config setting color.diff to always, which would put escape sequences into text
		// that goes back to apply. color.ui on the base vector does not cover that: git lets
		// color.diff take precedence over it.
		arguments.Add("--no-ext-diff");
		arguments.Add("--no-textconv");
		arguments.Add("--no-color");

		// diff.noprefix drops the a/ and b/ prefixes entirely, and diff.mnemonicPrefix replaces
		// them with i/ and w/. Either leaves a header with no new-side path for the parser to find,
		// and a patch that needs -p0 to apply. Pinning both prefixes overrides both settings.
		arguments.Add("--src-prefix=a/");
		arguments.Add("--dst-prefix=b/");

		// diff.submodule=log prints a moved submodule as a "Submodule sub a..b:" summary with no
		// diff --git block, so the change is missing from the patch, and =diff prints the
		// submodule's own files as if they were the superproject's, which apply then refuses.
		// Only the short form is a gitlink patch that stages (ktsu-dev/GitIntegration#124).
		arguments.Add("--submodule=short");

		// And diff.ignoreSubmodules=all would leave the gitlink out of the patch altogether, so the
		// submodule's change could never be staged from it (ktsu-dev/GitIntegration#190). Like the
		// other pins, this overrides diff.ignoreSubmodules and submodule.<name>.ignore. It is "dirty"
		// rather than "none" because a submodule with uncommitted work but an unmoved HEAD comes out
		// as a "-dirty" gitlink hunk that apply stages with exit 0 while changing nothing
		// (ktsu-dev/GitIntegration#173). A moved gitlink is still reported, and Status() and Diff()
		// still report the dirty submodule.
		arguments.Add("--ignore-submodules=dirty");

		if (_staged)
		{
			arguments.Add("--cached");
		}

		// Always emitted. diff.context=0 would otherwise give a zero-context patch, which is the
		// shape WithContext refuses because Apply can never stage it.
		arguments.Add($"-U{_contextLines ?? DefaultContextLines}");

		// diff.interHunkContext moves hunk boundaries too: a host value of 10 fuses two edits ten
		// lines apart into one hunk, so PatchFor could no longer stage one without the other. Zero is
		// git's stock default (ktsu-dev/GitIntegration#286).
		arguments.Add("--inter-hunk-context=0");

		// Git detects renames by default, and diff.renames=copies adds copy headers this parser
		// does not read, so the host's setting is overridden in both directions.
		arguments.Add(_detectRenames ? "--find-renames" : "--no-renames");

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
	protected override GitPatch ParseResult(GitProcessResult result) =>
		GitPatchParser.Parse(Ensure.NotNull(result).StandardOutput);
}
