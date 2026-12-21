// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Semantics.Paths;

/// <summary>
/// Sends local commits to a remote.
/// </summary>
/// <remarks>
/// The one verb in this library whose two entry points differ in more than exception-versus-result,
/// because a rejected push exits non-zero while still printing a complete account of every
/// reference. <see cref="IGitCommandBuilder{TResult}.ExecuteAsync"/> stays strict and throws
/// <see cref="GitPushRejectedException"/>, which carries that account so nothing is lost.
/// <see cref="IGitCommandBuilder{TResult}.TryExecuteAsync"/> returns the account as a value and
/// leaves the caller to check <see cref="GitPushResult.HasRejections"/> — git ran and said exactly
/// what happened, which is what "try" should surface.
/// </remarks>
public interface IGitPushBuilder : IGitCommandBuilder<GitPushResult>
{
	/// <summary>Pushes to this remote instead of the branch's configured upstream.</summary>
	/// <param name="name">The remote to push to.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public IGitPushBuilder ToRemote(GitRemoteName name);

	/// <summary>
	/// Pushes this branch. Requires a remote, which git reads as the first positional operand.
	/// </summary>
	/// <remarks>
	/// The requirement is checked when the argument vector is built, not here: a caller may set the
	/// branch before the remote, so only the finished configuration knows whether the pair is
	/// complete. <c>BuildArguments</c> therefore throws <see cref="InvalidOperationException"/> for
	/// a branch with no remote — a configuration error, not I/O, so its purity is intact.
	/// The branch is passed to git as <c>refs/heads/&lt;name&gt;</c>, so a tag of the same name is
	/// never pushed in its place.
	/// </remarks>
	/// <param name="name">The branch to push.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public IGitPushBuilder WithBranch(GitBranchName name);

	/// <summary>Records the pushed branch as the local branch's upstream.</summary>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitPushBuilder SettingUpstream();

	/// <summary>Overwrites the remote branch even when that discards commits.</summary>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitPushBuilder Force();

	/// <summary>
	/// Overwrites the remote branch, but only if it has not moved since it was last fetched.
	/// </summary>
	/// <remarks>Replaces <see cref="Force"/> when both are requested, being the safer of the two.</remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitPushBuilder ForceWithLease();

	/// <summary>Deletes the named branch on the remote rather than updating it.</summary>
	/// <remarks>
	/// Requires <see cref="WithBranch"/>. <c>BuildArguments</c> throws
	/// <see cref="InvalidOperationException"/> when no branch is named. Only a branch is deleted: a
	/// remote tag of the same name is left alone.
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitPushBuilder DeletingRemoteBranch();

	/// <summary>Reports what would happen without changing anything on the remote.</summary>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitPushBuilder DryRun();

	/// <summary>
	/// Sets what git should do about the submodules' own commits before pushing the superproject.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Deliberately <em>not</em> called <c>RecursingSubmodules</c>, even though git spells the flag
	/// <c>--recurse-submodules</c> here exactly as it does on <c>clone</c>, <c>fetch</c>,
	/// <c>checkout</c>, and <c>pull</c>. On those verbs the flag means "also operate on the
	/// submodules' working trees or refs". Here it means something else entirely: a superproject
	/// commit referencing a submodule commit that no remote has is a commit nobody else can use, and
	/// this governs whether git checks for, or pushes, those submodule commits to their own remotes
	/// first. Putting one word on two unrelated behaviors would be the easiest possible thing for a
	/// caller to get wrong, so the two carry different method names and different enums.
	/// </para>
	/// <para>
	/// Note that <see cref="GitSubmodulePushCheck.Only"/> pushes the submodules and stops, leaving
	/// the superproject unpushed — which means a push that "succeeded" under that value did not push
	/// what a caller may have thought it did.
	/// </para>
	/// </remarks>
	/// <param name="check">What to do about the submodules' commits.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="InvalidEnumArgumentException"><paramref name="check"/> is not a recognized value.</exception>
	public IGitPushBuilder CheckingSubmodules(GitSubmodulePushCheck check);

	/// <summary>Reports git's progress output as it arrives.</summary>
	/// <param name="progress">
	/// The sink to report to. Must be thread-safe. If the sink throws, the exception is contained: reporting to it stops, git runs to completion, and the result is parsed in full.
	/// </param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="progress"/> is <see langword="null"/>.</exception>
	public IGitPushBuilder ReportingProgress(IProgress<string> progress);
}

/// <summary>
/// Builds <c>git push --porcelain</c>.
/// </summary>
/// <param name="runner">Runs the assembled command.</param>
/// <param name="repositoryPath">The repository to scope the command to.</param>
internal sealed class GitPushBuilder(IGitProcessRunner runner, AbsoluteDirectoryPath repositoryPath)
	: GitCommandBuilder<GitPushResult>(runner, repositoryPath), IGitPushBuilder
{
	private GitRemoteName? _remote;
	private GitBranchName? _branch;
	private bool _setUpstream;
	private bool _force;
	private bool _forceWithLease;
	private bool _delete;
	private bool _dryRun;
	private GitSubmodulePushCheck? _submoduleCheck;

	/// <inheritdoc />
	public IGitPushBuilder ToRemote(GitRemoteName name)
	{
		Ensure.NotNull(name);
		_ = OptionGuard.NotAnOption(name.WeakString, "A pushed-to remote", nameof(name));
		_remote = name;
		return this;
	}

	/// <inheritdoc />
	public IGitPushBuilder WithBranch(GitBranchName name)
	{
		_branch = Ensure.NotNull(name);
		return this;
	}

	/// <inheritdoc />
	public IGitPushBuilder SettingUpstream()
	{
		_setUpstream = true;
		return this;
	}

	/// <inheritdoc />
	public IGitPushBuilder Force()
	{
		_force = true;
		return this;
	}

	/// <inheritdoc />
	public IGitPushBuilder ForceWithLease()
	{
		_forceWithLease = true;
		return this;
	}

	/// <inheritdoc />
	public IGitPushBuilder DeletingRemoteBranch()
	{
		_delete = true;
		return this;
	}

	/// <inheritdoc />
	public IGitPushBuilder DryRun()
	{
		_dryRun = true;
		return this;
	}

	/// <inheritdoc />
	public IGitPushBuilder CheckingSubmodules(GitSubmodulePushCheck check)
	{
		// Validated at the fluent call rather than deferred into AppendVerbArguments, matching
		// IGitStatusBuilder.WithUntrackedFiles: BuildArguments is documented as a pure computation
		// with no exceptions of its own.
		if (!Enum.IsDefined(check))
		{
			throw new InvalidEnumArgumentException(nameof(check), (int)check, typeof(GitSubmodulePushCheck));
		}

		_submoduleCheck = check;
		return this;
	}

	/// <inheritdoc />
	public IGitPushBuilder ReportingProgress(IProgress<string> progress)
	{
		Progress = Ensure.NotNull(progress);
		return this;
	}

	/// <inheritdoc />
	protected override void AppendVerbArguments(ICollection<string> arguments)
	{
		Ensure.NotNull(arguments);

		arguments.Add("push");
		AppendProgressFlag(arguments);

		// Unconditional: it is what makes the outcome machine-readable, and it is the only reason
		// a rejected push can be reported as data rather than as prose.
		arguments.Add("--porcelain");

		if (_setUpstream)
		{
			arguments.Add("--set-upstream");
		}

		// The lease wins when both were asked for: it refuses if the remote moved since it was last
		// fetched, so letting the blunter flag override it would quietly remove that protection.
		if (_forceWithLease)
		{
			arguments.Add("--force-with-lease");
		}
		else if (_force)
		{
			arguments.Add("--force");
		}

		if (_delete)
		{
			arguments.Add("--delete");
		}

		if (_dryRun)
		{
			arguments.Add("--dry-run");
		}

		if (_submoduleCheck is GitSubmodulePushCheck check)
		{
			arguments.Add("--recurse-submodules=" + ToOptionValue(check));
		}

		AppendRefspec(arguments);
	}

	private void AppendRefspec(ICollection<string> arguments)
	{
		if (_remote is null)
		{
			// git push <refspec> with no remote reads the first operand as the remote, so a branch
			// on its own would be silently misinterpreted rather than rejected.
			if (_branch is not null)
			{
				throw new InvalidOperationException(
					"A branch was given without a remote. git reads the first operand as the remote name, " +
					"so call ToRemote as well.");
			}

			return;
		}

		if (_branch is null)
		{
			// git push --delete with no refspec dies with "--delete doesn't make sense without any
			// refs", so the incomplete configuration is refused here, as a branch without a remote is.
			if (_delete)
			{
				throw new InvalidOperationException(
					"DeletingRemoteBranch was called without a branch. Call WithBranch to name the branch to delete.");
			}

			AppendOperands(arguments, _remote.WeakString);
			return;
		}

		// A bare name is resolved by git against every ref namespace, so "v1" could push or delete a
		// tag. Qualifying it confines the push to the branch. With no :dst, git updates the remote
		// ref of the same full name, refs/heads/<name>, and --set-upstream still records it.
		AppendOperands(arguments, _remote.WeakString, QualifiedBranch(_branch));
	}

	/// <summary>Qualifies a branch name as a full ref, so git can't resolve it to a tag.</summary>
	/// <param name="branch">The branch name.</param>
	/// <returns><c>refs/heads/</c> followed by the name.</returns>
	internal static string QualifiedBranch(GitBranchName branch) => "refs/heads/" + branch.WeakString;

	/// <inheritdoc />
	protected override GitPushResult ParseResult(GitProcessResult result) =>
		GitPushParser.Parse(Ensure.NotNull(result).StandardOutput);

	/// <inheritdoc />
	public override async Task<GitPushResult> ExecuteAsync(CancellationToken cancellationToken = default)
	{
		GitProcessResult result = await RunAsync(cancellationToken).ConfigureAwait(false);

		if (result.Success)
		{
			return ParseResult(result);
		}

		// A non-zero exit means one of two very different things. If a porcelain record is a
		// rejection, git got far enough to talk about references and refused some of them, and the
		// caller wants that detail. Otherwise the push failed for another reason: git never reached
		// the remote, or, with several pushurls, reached one and printed its updates before failing
		// to reach the next, so records that are all successes still describe a failed push.
		GitPushResult parsed = ParseResult(result);

		throw parsed.HasRejections
			? new GitPushRejectedException(
				$"git refused at least one reference: {result.StandardOutput.Trim()}",
				result.ExitCode,
				result.Arguments,
				result.StandardError,
				parsed)
			: await CreateExceptionAsync(result, cancellationToken).ConfigureAwait(false);
	}

	/// <inheritdoc />
	public override async Task<GitResult<GitPushResult>> TryExecuteAsync(CancellationToken cancellationToken = default)
	{
		GitProcessResult result = await RunAsync(cancellationToken).ConfigureAwait(false);

		if (result.Success)
		{
			return GitResult<GitPushResult>.FromValue(ParseResult(result));
		}

		GitPushResult parsed = ParseResult(result);

		// Deliberately a success carrying rejections rather than an error: git ran and reported
		// precisely what happened to every reference, so there is a value to return. Callers
		// distinguish the two with GitPushResult.HasRejections. Records without a rejection are
		// not that case: with several pushurls, git prints the updates for the one it reached and
		// then fails on the next, and returning those updates as a value would hide that failure.
		return parsed.HasRejections
			? GitResult<GitPushResult>.FromValue(parsed)
			: GitResult<GitPushResult>.FromError(new GitCommandError
			{
				ExitCode = result.ExitCode,
				Arguments = result.Arguments,
				StandardError = result.StandardError,
			});
	}

	private Task<GitProcessResult> RunAsync(CancellationToken cancellationToken) =>
		Runner.RunAsync(
			new GitProcessRequest { Arguments = BuildArguments(), Progress = Progress },
			cancellationToken);

	/// <summary>Maps the submodule check onto the value git's flag takes.</summary>
	/// <param name="check">The check to map.</param>
	/// <returns>The flag value.</returns>
	private static string ToOptionValue(GitSubmodulePushCheck check) => check switch
	{
		GitSubmodulePushCheck.No => "no",
		GitSubmodulePushCheck.Check => "check",
		GitSubmodulePushCheck.OnDemand => "on-demand",
		GitSubmodulePushCheck.Only => "only",

		// Unreachable once CheckingSubmodules validates: this arm only exists to satisfy the
		// compiler's exhaustiveness check over the switch.
		_ => throw new InvalidEnumArgumentException(nameof(check), (int)check, typeof(GitSubmodulePushCheck)),
	};
}
