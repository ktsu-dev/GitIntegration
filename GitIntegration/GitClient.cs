// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Threading;
using System.Threading.Tasks;

using ktsu.Essentials;
using ktsu.Essentials.FileSystemProviders.Native;
using ktsu.Semantics.Paths;

/// <summary>
/// The shipped <see cref="IGitClient"/>, running everything through an
/// <see cref="IGitProcessRunner"/>.
/// </summary>
/// <remarks>
/// Repository discovery is delegated to <c>git rev-parse --show-toplevel</c>, which performs the
/// upward walk itself. That is why this type takes no filesystem abstraction: there is nothing to
/// walk that git does not already walk, and asking git keeps the answer consistent with what every
/// subsequent verb will see. <c>Init</c> and <c>Clone</c> do need one, because they act on
/// a destination where no repository exists yet to be asked.
/// </remarks>
/// <param name="runner">Runs every command this client issues.</param>
/// <param name="fileSystem">Checks a clone destination before the clone starts.</param>
public sealed class GitClient(IGitProcessRunner runner, IFileSystemProvider fileSystem) : IGitClient
{
	private const string DubiousOwnershipPhrase = "detected dubious ownership in repository";
	private const string NoWorkTreePhrase = "this operation must be run in a work tree";

	private readonly IGitProcessRunner _runner = Ensure.NotNull(runner);
	private readonly IFileSystemProvider _fileSystem = Ensure.NotNull(fileSystem);

	/// <summary>
	/// Initializes a new instance of the <see cref="GitClient"/> class over the real filesystem.
	/// </summary>
	/// <remarks>
	/// Kept because this signature shipped in 2.1.0, before <c>Clone</c> needed a filesystem.
	/// Adding a required parameter to it would be a source-breaking change.
	/// </remarks>
	/// <param name="runner">Runs every command this client issues.</param>
	public GitClient(IGitProcessRunner runner)
		: this(runner, new NativeFileSystemProvider())
	{
	}

	/// <inheritdoc />
	public Task<GitVersion> GetVersionAsync(CancellationToken cancellationToken = default) =>
		new GitVersionBuilder(_runner).ExecuteAsync(cancellationToken);

	/// <inheritdoc />
	public Task<bool> IsRepositoryAsync(AbsoluteDirectoryPath path, CancellationToken cancellationToken = default)
	{
		// Validated here rather than in the async body so that the exception is thrown by the call
		// itself, not deferred until the returned task is awaited.
		Ensure.NotNull(path);

		return IsRepositoryCoreAsync(path, cancellationToken);
	}

	/// <inheritdoc />
	public Task<GitRepository> OpenAsync(AbsoluteDirectoryPath path, CancellationToken cancellationToken = default)
	{
		Ensure.NotNull(path);

		return OpenCoreAsync(path, cancellationToken);
	}

	/// <inheritdoc />
	public Task<GitRepository?> DiscoverAsync(AbsoluteDirectoryPath startingPath, CancellationToken cancellationToken = default)
	{
		Ensure.NotNull(startingPath);

		return DiscoverCoreAsync(startingPath, cancellationToken);
	}

	private Task<bool> IsRepositoryCoreAsync(AbsoluteDirectoryPath path, CancellationToken cancellationToken) =>
		GitProbes.IsWorkTreeAsync(_runner, path, cancellationToken);

	private async Task<GitRepository> OpenCoreAsync(AbsoluteDirectoryPath path, CancellationToken cancellationToken)
	{
		GitRepository? repository = await DiscoverCoreAsync(path, cancellationToken).ConfigureAwait(false);

		return repository ?? throw new GitRepositoryNotFoundException(
			$"'{path.WeakString}' is not inside a git working tree or a bare repository.");
	}

	private async Task<GitRepository?> DiscoverCoreAsync(AbsoluteDirectoryPath startingPath, CancellationToken cancellationToken)
	{
		// The root is a path, so only git's line terminator comes off it: a trailing space is part
		// of a POSIX directory name (#277).
		GitResult<string> topLevel = await new GitTextBuilder(_runner, startingPath, "rev-parse", "--show-toplevel")
		{
			PreservesWhitespace = true,
		}
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		// git refuses a repository owned by another user unless safe.directory admits it. That
		// repository exists, so reporting it as absent would be false, and git's diagnostic carries
		// the exact `git config --global --add safe.directory` line that fixes it. The match relies on
		// the LC_ALL=C the runner pins, as every other phrase match in this library does.
		if (topLevel.Error is { } error &&
			error.StandardError.Contains(DubiousOwnershipPhrase, StringComparison.Ordinal))
		{
			throw new GitCommandException(
				$"git refused the repository containing '{startingPath.WeakString}' as unsafe: {error.StandardError.Trim()}",
				error.ExitCode,
				error.Arguments,
				error.StandardError);
		}

		GitProbes.ThrowIfBareRepositoryRefused(topLevel, startingPath);

		if (topLevel.Error is { } noWorkTree &&
			noWorkTree.StandardError.Contains(NoWorkTreePhrase, StringComparison.Ordinal))
		{
			// A bare repository, or a .git directory, has no working tree for --show-toplevel to
			// print (#263). Only the bare repository is a repository to open; a .git directory
			// belongs to the working tree above it.
			return await DiscoverBareAsync(startingPath, cancellationToken).ConfigureAwait(false);
		}

		if (!topLevel.Success || string.IsNullOrEmpty(topLevel.Value))
		{
			return null;
		}

		// git prints the working tree root with forward slashes on every platform;
		// AbsoluteDirectoryPath canonicalises to the host separator.
		if (!AbsoluteDirectoryPath.TryCreate(topLevel.Value, out AbsoluteDirectoryPath? localPath) ||
			localPath is null)
		{
			throw new GitParseException(
				$"git reported a working tree root that is not an absolute directory path: '{topLevel.Value}'.");
		}

		return new GitRepository
		{
			LocalPath = localPath,
			RemotePath = await ReadOriginUrlAsync(localPath, cancellationToken).ConfigureAwait(false),
			ProcessRunner = _runner,
		};
	}

	private async Task<GitRepository?> DiscoverBareAsync(AbsoluteDirectoryPath startingPath, CancellationToken cancellationToken)
	{
		// The git directory is a path, so, as in DiscoverCoreAsync, only line terminators come off
		// it: a trailing space is part of a POSIX directory name (#277, #317).
		GitResult<string> probe = await new GitTextBuilder(
			_runner, startingPath, "rev-parse", "--is-bare-repository", "--absolute-git-dir")
		{
			PreservesWhitespace = true,
		}
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		if (!probe.Success || probe.Value is null)
		{
			return null;
		}

		string[] lines = probe.Value.Split('\n');

		if (lines.Length < 2 || !string.Equals(lines[0].TrimEnd('\r'), "true", StringComparison.Ordinal))
		{
			return null;
		}

		string gitDir = lines[1].TrimEnd('\r');

		if (!AbsoluteDirectoryPath.TryCreate(gitDir, out AbsoluteDirectoryPath? localPath) || localPath is null)
		{
			throw new GitParseException(
				$"git reported a bare repository directory that is not an absolute directory path: '{gitDir}'.");
		}

		return new GitRepository
		{
			LocalPath = localPath,
			RemotePath = await ReadOriginUrlAsync(localPath, cancellationToken).ConfigureAwait(false),
			ProcessRunner = _runner,
		};
	}

	private async Task<GitRepositoryRemotePath?> ReadOriginUrlAsync(
		AbsoluteDirectoryPath localPath,
		CancellationToken cancellationToken)
	{
		GitResult<string> originUrl = await new GitTextBuilder(_runner, localPath, "remote", "get-url", "origin")
		{
			PreservesWhitespace = true,
		}
			.TryExecuteAsync(cancellationToken).ConfigureAwait(false);

		// A repository with no origin exits 2 here. That is an ordinary state, not a failure, so
		// the metadata stays null and discovery still succeeds.
		return originUrl.Success &&
			!string.IsNullOrEmpty(originUrl.Value) &&
			GitRepositoryRemotePath.TryCreate(originUrl.Value, out GitRepositoryRemotePath? remotePath)
				? remotePath
				: null;
	}

	/// <inheritdoc />
	public IGitInitBuilder Init(AbsoluteDirectoryPath path) =>
		new GitInitBuilder(_runner, Ensure.NotNull(path));

	/// <inheritdoc />
	public IGitCloneBuilder Clone(GitRepositoryRemotePath source, AbsoluteDirectoryPath destination) =>
		new GitCloneBuilder(_runner, _fileSystem, Ensure.NotNull(source), Ensure.NotNull(destination));

	/// <inheritdoc />
	public IGitCloneBuilder Clone(GitRepository repository)
	{
		Ensure.NotNull(repository);

		GitRepositoryRemotePath source = RequireRemotePath(repository);

		// LocalPath is nullable, and a repository a hosting provider enumerated has none: it has
		// never been cloned, and the providers no longer invent a path under the process's current
		// directory to fill the gap. Reported the same way the missing RemotePath is, rather than
		// resurrecting that invented default here — where the working copy goes is the caller's
		// decision, and the two-argument overload is where they make it.
		AbsoluteDirectoryPath destination = repository.LocalPath
			?? throw new ArgumentException(
				"The repository has no LocalPath, so there is nowhere to clone it to. Repositories " +
				"enumerated from a hosting provider carry no local path; use the overload taking an " +
				"explicit destination.",
				nameof(repository));

		return new GitCloneBuilder(_runner, _fileSystem, source, destination, repository);
	}

	/// <inheritdoc />
	public IGitCloneBuilder Clone(GitRepository repository, AbsoluteDirectoryPath destination)
	{
		Ensure.NotNull(repository);
		Ensure.NotNull(destination);

		return new GitCloneBuilder(_runner, _fileSystem, RequireRemotePath(repository), destination, repository);
	}

	/// <summary>Reads the remote path a repository-sourced clone needs.</summary>
	/// <param name="repository">The repository to clone.</param>
	/// <returns>The repository's <see cref="GitRepository.RemotePath"/>.</returns>
	/// <exception cref="ArgumentException"><paramref name="repository"/> has no remote path.</exception>
	private static GitRepositoryRemotePath RequireRemotePath(GitRepository repository) =>
		// Reported at the call rather than left to fail inside git, where an empty source argument
		// produces a message about the destination instead.
		repository.RemotePath
			?? throw new ArgumentException(
				"The repository has no RemotePath, so there is nothing to clone from.",
				nameof(repository));
}
