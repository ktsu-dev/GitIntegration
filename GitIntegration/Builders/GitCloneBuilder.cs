// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Essentials;
using ktsu.Semantics.Paths;

/// <summary>
/// Copies a remote repository into a local working copy.
/// </summary>
public interface IGitCloneBuilder : IGitCommandBuilder<GitRepository>
{
	/// <summary>Checks this branch out instead of the remote's default.</summary>
	/// <param name="name">The branch to check out.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public IGitCloneBuilder WithBranch(GitBranchName name);

	/// <summary>
	/// Fetches only this many commits of history, producing a shallow clone.
	/// </summary>
	/// <remarks>
	/// A depth also makes the clone use git's pack transport when the source is a local path,
	/// because git ignores <c>--depth</c> for a plain local clone and copies the whole history.
	/// </remarks>
	/// <param name="depth">How many commits of history to fetch. Must be positive.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="depth"/> is not positive.</exception>
	public IGitCloneBuilder WithDepth(int depth);

	/// <summary>Creates a repository with no working tree.</summary>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitCloneBuilder Bare();

	/// <summary>Also clones and checks out the repository's submodules.</summary>
	/// <remarks>
	/// A plain flag here, unlike on <c>Fetch</c> and <c>Pull</c>: a fresh clone has no prior state
	/// for an on-demand decision to compare against, and git's own <c>clone --recurse-submodules</c>
	/// takes no value either. Git additionally accepts an optional pathspec to clone only some
	/// submodules, which can be added later without changing the vector this produces.
	/// </remarks>
	/// <returns>The same builder, to allow chaining.</returns>
	public IGitCloneBuilder RecursingSubmodules();

	/// <summary>
	/// Reports git's progress output as it arrives, rather than only when the clone finishes.
	/// </summary>
	/// <remarks>
	/// Clone writes its entire progress stream to standard error. The sink may be invoked
	/// concurrently by the standard-output and standard-error readers and must be thread-safe.
	/// If the sink throws, the exception is contained: reporting to it stops, git runs to completion, and the result is parsed in full.
	/// </remarks>
	/// <param name="progress">The sink to report to.</param>
	/// <returns>The same builder, to allow chaining.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="progress"/> is <see langword="null"/>.</exception>
	public IGitCloneBuilder ReportingProgress(IProgress<string> progress);
}

/// <summary>
/// Builds <c>git clone</c>.
/// </summary>
/// <param name="runner">Runs the assembled command.</param>
/// <param name="fileSystem">Checks the destination before the clone starts.</param>
/// <param name="source">The repository to clone.</param>
/// <param name="destination">Where the working copy should go.</param>
/// <param name="hostedRepository">
/// The hosting-provider record the clone was requested from, whose <see cref="GitRepository.Name"/>,
/// <see cref="GitRepository.HostRepositoryId"/> and <see cref="GitRepository.WebURI"/> the returned
/// repository carries; <see langword="null"/> when the clone was requested from a bare remote path.
/// </param>
internal sealed class GitCloneBuilder(
	IGitProcessRunner runner,
	IFileSystemProvider fileSystem,
	GitRepositoryRemotePath source,
	AbsoluteDirectoryPath destination,
	GitRepository? hostedRepository = null)
	: GitCommandBuilder<GitRepository>(runner, repositoryPath: null), IGitCloneBuilder
{
	private readonly IFileSystemProvider _fileSystem = Ensure.NotNull(fileSystem);
	private readonly GitRepositoryRemotePath _source = Ensure.NotNull(source);
	private readonly AbsoluteDirectoryPath _destination = Ensure.NotNull(destination);
	private readonly GitRepository? _hostedRepository = hostedRepository;
	private GitBranchName? _branch;
	private int? _depth;
	private bool _bare;
	private bool _recursingSubmodules;

	/// <inheritdoc />
	public IGitCloneBuilder WithBranch(GitBranchName name)
	{
		_branch = Ensure.NotNull(name);
		return this;
	}

	/// <inheritdoc />
	public IGitCloneBuilder WithDepth(int depth)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(depth);
		_depth = depth;
		return this;
	}

	/// <inheritdoc />
	public IGitCloneBuilder RecursingSubmodules()
	{
		_recursingSubmodules = true;
		return this;
	}

	/// <inheritdoc />
	public IGitCloneBuilder Bare()
	{
		_bare = true;
		return this;
	}

	/// <inheritdoc />
	public IGitCloneBuilder ReportingProgress(IProgress<string> progress)
	{
		Progress = Ensure.NotNull(progress);
		return this;
	}

	/// <inheritdoc />
	protected override void AppendVerbArguments(ICollection<string> arguments)
	{
		Ensure.NotNull(arguments);

		arguments.Add("clone");
		AppendProgressFlag(arguments);

		if (_branch is not null)
		{
			// --branch takes its value as a separate argument, unlike --depth.
			arguments.Add("--branch");
			arguments.Add(_branch.WeakString);
		}

		if (_depth is int depth)
		{
			arguments.Add("--depth=" + depth.ToString(CultureInfo.InvariantCulture));

			// git ignores --depth when the source is a plain local path: it hardlinks or copies the
			// whole object store, warns on standard error and still exits 0, so the caller would get
			// a full clone it asked to be shallow. --no-local forces the pack transport the depth
			// needs, and has no effect on a URL, which already uses it.
			arguments.Add("--no-local");
		}

		if (_bare)
		{
			arguments.Add("--bare");
		}

		if (_recursingSubmodules)
		{
			arguments.Add("--recurse-submodules");
		}

		// Both operands are caller-supplied. The source especially: an unvalidated remote path of
		// --upload-pack=... reaching git clone is arbitrary code execution, which is what
		// NotAnOptionAttribute and this marker together close off.
		AppendOperands(arguments, _source.WeakString, _destination.WeakString);
	}

	/// <inheritdoc />
	protected override GitRepository ParseResult(GitProcessResult result)
	{
		Ensure.NotNull(result);

		// Nothing to parse: git clone writes only progress prose, all of it to standard error. The
		// hosting metadata is carried over so a repository cloned from a provider's record can still
		// be opened in a browser and handed back to that provider's pull-request APIs.
		return new GitRepository
		{
			LocalPath = _destination,
			RemotePath = _source,
			ProcessRunner = Runner,
			Name = _hostedRepository?.Name,
			HostRepositoryId = _hostedRepository?.HostRepositoryId,
			WebURI = _hostedRepository?.WebURI,
		};
	}

	/// <inheritdoc />
	/// <remarks>
	/// A clone stopped by <see cref="GitOptions.Timeout"/> or by <paramref name="cancellationToken"/>
	/// has what it created removed before the exception reaches the caller. See
	/// <see cref="RemoveWhatTheCloneCreatedAsync"/>.
	/// </remarks>
	public override async Task<GitRepository> ExecuteAsync(CancellationToken cancellationToken = default)
	{
		ThrowIfDestinationOccupied();

		bool existedBefore = _fileSystem.Directory.Exists(_destination.WeakString);

		try
		{
			return await base.ExecuteAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is GitTimeoutException or OperationCanceledException)
		{
			await RemoveWhatTheCloneCreatedAsync(existedBefore).ConfigureAwait(false);
			throw;
		}
	}

	/// <inheritdoc />
	/// <remarks>
	/// A clone stopped by <see cref="GitOptions.Timeout"/> or by <paramref name="cancellationToken"/>
	/// has what it created removed before the exception reaches the caller. See
	/// <see cref="RemoveWhatTheCloneCreatedAsync"/>.
	/// </remarks>
	public override async Task<GitResult<GitRepository>> TryExecuteAsync(CancellationToken cancellationToken = default)
	{
		if (IsDestinationOccupied())
		{
			return GitResult<GitRepository>.FromError(new GitCommandError
			{
				ExitCode = -1,
				Arguments = [],
				StandardError = DestinationOccupiedMessage,
			});
		}

		bool existedBefore = _fileSystem.Directory.Exists(_destination.WeakString);

		try
		{
			return await base.TryExecuteAsync(cancellationToken).ConfigureAwait(false);
		}
		catch (Exception ex) when (ex is GitTimeoutException or OperationCanceledException)
		{
			await RemoveWhatTheCloneCreatedAsync(existedBefore).ConfigureAwait(false);
			throw;
		}
	}

	/// <summary>
	/// Removes what a clone that was stopped part-way left in the destination.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A timeout or a cancellation kills git rather than asking it to stop, so git's own clean-up
	/// never runs and a partial <c>.git</c> stays behind. <c>IsClonedAsync()</c> and <c>Status()</c>
	/// then both report it as a valid clone of an empty repository, and a retry fails the
	/// occupied-destination check (ktsu-dev/GitIntegration#253).
	/// </para>
	/// <para>
	/// Only a destination this call could have filled is touched: the occupied-destination check has
	/// already refused one that held anything. A destination that did not exist is removed whole; one
	/// that existed, and so was empty, is emptied and kept. Best effort: a file that cannot be removed
	/// is left in place, and the timeout or cancellation still reaches the caller unchanged.
	/// </para>
	/// <para>
	/// A killed process can still be exiting, and writing, when the exception arrives, so a removal
	/// that fails is retried a few times, briefly apart, before it is given up on.
	/// </para>
	/// </remarks>
	/// <param name="existedBefore">Whether the destination existed, empty, before the clone started.</param>
	/// <returns>A task that completes when the removal has succeeded or been given up on.</returns>
	private async Task RemoveWhatTheCloneCreatedAsync(bool existedBefore)
	{
		const int Attempts = 10;

		for (int attempt = 1; attempt <= Attempts; attempt++)
		{
			if (TryRemoveWhatTheCloneCreated(existedBefore) || attempt == Attempts)
			{
				return;
			}

			// No cancellation token: the caller's is already signalled, and this wait is what lets
			// the clean-up it asked for finish.
			await Task.Delay(TimeSpan.FromMilliseconds(100)).ConfigureAwait(false);
		}
	}

	/// <summary>Makes one attempt at <see cref="RemoveWhatTheCloneCreatedAsync"/>.</summary>
	/// <param name="existedBefore">Whether the destination existed, empty, before the clone started.</param>
	/// <returns><see langword="true"/> when nothing the clone created is left.</returns>
	private bool TryRemoveWhatTheCloneCreated(bool existedBefore)
	{
		string destinationPath = _destination.WeakString;

		try
		{
			if (!_fileSystem.Directory.Exists(destinationPath))
			{
				return true;
			}

			ClearReadOnly(destinationPath);

			if (!existedBefore)
			{
				_fileSystem.Directory.Delete(destinationPath, recursive: true);
				return true;
			}

			foreach (string entry in _fileSystem.Directory.GetFileSystemEntries(destinationPath))
			{
				if (_fileSystem.Directory.Exists(entry) &&
					!_fileSystem.File.GetAttributes(entry).HasFlag(System.IO.FileAttributes.ReparsePoint))
				{
					_fileSystem.Directory.Delete(entry, recursive: true);
				}
				else
				{
					_fileSystem.File.Delete(entry);
				}
			}

			return _fileSystem.Directory.GetFileSystemEntries(destinationPath).Length == 0;
		}
		catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
		{
			// Best effort, as the remarks say. The caller's exception is the one that matters.
			return false;
		}
	}

	/// <summary>
	/// Clears the read-only attribute git puts on pack and loose-object files, which would otherwise
	/// stop a recursive delete on Windows.
	/// </summary>
	/// <param name="directory">The directory whose files to clear.</param>
	private void ClearReadOnly(string directory)
	{
		foreach (string file in _fileSystem.Directory.EnumerateFiles(directory, "*", System.IO.SearchOption.AllDirectories))
		{
			System.IO.FileAttributes attributes = _fileSystem.File.GetAttributes(file);

			if (attributes.HasFlag(System.IO.FileAttributes.ReadOnly) &&
				!attributes.HasFlag(System.IO.FileAttributes.ReparsePoint))
			{
				_fileSystem.File.SetAttributes(file, attributes & ~System.IO.FileAttributes.ReadOnly);
			}
		}
	}

	private string DestinationOccupiedMessage =>
		$"The clone destination '{_destination.WeakString}' already exists and is not empty.";

	/// <summary>
	/// Decides whether the destination already holds anything.
	/// </summary>
	/// <remarks>
	/// Advisory only. Git enforces the same rule itself and exits 128 when the destination is
	/// non-empty, leaving no directory behind; this check exists so a clone that cannot possibly
	/// succeed fails before paying its network cost. It is inherently racy — a directory can appear
	/// between this check and the clone — so git's refusal, not this, is the authority.
	/// <para>
	/// "Leaving no directory behind" holds only when git fails on its own. A clone killed by a
	/// timeout or a cancellation never runs git's clean-up, so <see cref="RemoveWhatTheCloneCreatedAsync"/>
	/// does it instead, and a retry to the same destination then passes this check.
	/// </para>
	/// </remarks>
	private bool IsDestinationOccupied() =>
		_fileSystem.Directory.Exists(_destination.WeakString) &&
		_fileSystem.Directory.GetFileSystemEntries(_destination.WeakString).Length > 0;

	private void ThrowIfDestinationOccupied()
	{
		if (IsDestinationOccupied())
		{
			// Exit code -1 and an empty vector, because no git command ran. GitCommandException
			// documents -1 as its "no data" default for exactly this reason.
			throw new GitCommandException(DestinationOccupiedMessage, -1, [], string.Empty);
		}
	}
}
