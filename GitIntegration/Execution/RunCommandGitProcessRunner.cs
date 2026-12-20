// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using ktsu.RunCommand;

/// <summary>
/// Runs git through <c>ktsu.RunCommand</c>, using its argument-vector overload so that no shell
/// is involved and no argument needs manual quoting.
/// </summary>
/// <param name="options">Configures the executable location and the per-invocation timeout.</param>
public sealed class RunCommandGitProcessRunner(GitOptions options) : IGitProcessRunner
{
	// Snapshotted at construction rather than read per invocation. GitOptions is registered as a
	// mutable singleton, so any consumer that resolves it and sets a property would otherwise
	// change the behavior of every other consumer mid-flight. The properties cannot simply be
	// made init-only: the Action<GitOptions> configure delegate receives an already-constructed
	// instance, and init accessors are settable only during object initialization.
	private readonly string _executablePath = Ensure.NotNull(options).ExecutablePath;
	private readonly TimeSpan? _timeout = Ensure.NotNull(options).Timeout;

	/// <summary>
	/// The environment applied over the inherited one for every git invocation.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <c>GIT_TERMINAL_PROMPT=0</c> stops git blocking forever on a credential prompt. Output is
	/// redirected and no terminal is attached, so a prompt could never be answered; without this,
	/// a fetch or push against a repository needing credentials hangs until the timeout fires.
	/// With it, git fails immediately and says why.
	/// </para>
	/// <para>
	/// <c>LC_ALL=C</c> forces English, machine-stable output. Git translates its messages when the
	/// host has the catalogs installed, which would otherwise make every message-matching decision
	/// in this library — and every parser built on it — silently locale-dependent.
	/// </para>
	/// <para>
	/// The <c>null</c> entries remove variables that would override the arguments this library
	/// passes. <c>GIT_DIR</c>, <c>GIT_WORK_TREE</c>, <c>GIT_INDEX_FILE</c> and the other
	/// repository-locating variables take priority over <c>-C</c>, and git exports them to hooks. A
	/// tool that runs from a hook and opens a different repository would otherwise read, and write,
	/// the hook's repository. <c>GIT_DIFF_OPTS</c> overrides the <c>-U</c> that <c>Patch()</c> always
	/// passes, so it could produce zero-context hunks that <c>Apply</c> rejects
	/// (ktsu-dev/GitIntegration#139). <c>GIT_EXTERNAL_DIFF</c> is already neutralised by
	/// <c>--no-ext-diff</c>.
	/// </para>
	/// <para>
	/// Git refuses to combine <c>--literal-pathspecs</c>, which every builder that passes caller paths
	/// adds, with any other global pathspec setting, so an inherited <c>GIT_ICASE_PATHSPECS</c>,
	/// <c>GIT_GLOB_PATHSPECS</c> or <c>GIT_NOGLOB_PATHSPECS</c> would fail every path-filtered verb.
	/// <c>GIT_LITERAL_PATHSPECS</c> is cleared too, so that the argument alone decides. Git sets
	/// <c>GIT_QUARANTINE_PATH</c> for <c>pre-receive</c> and <c>update</c> hooks and refuses every ref
	/// update while it is set, so a tool running from such a hook could not commit, branch, tag, fetch
	/// or push (ktsu-dev/GitIntegration#237).
	/// </para>
	/// <para>
	/// None of this was possible before <c>ktsu.RunCommand</c> 1.5.0, which added
	/// <see cref="CommandOptions.EnvironmentVariables"/> and removes a variable whose value is
	/// <c>null</c>. The entries are an overlay, so every other variable the calling process had is
	/// inherited unchanged.
	/// </para>
	/// </remarks>
	internal static IReadOnlyDictionary<string, string?> EnvironmentOverlay { get; } =
		new Dictionary<string, string?>(StringComparer.Ordinal)
		{
			["GIT_TERMINAL_PROMPT"] = "0",
			["LC_ALL"] = "C",
			["GIT_DIR"] = null,
			["GIT_WORK_TREE"] = null,
			["GIT_INDEX_FILE"] = null,
			["GIT_OBJECT_DIRECTORY"] = null,
			["GIT_ALTERNATE_OBJECT_DIRECTORIES"] = null,
			["GIT_COMMON_DIR"] = null,
			["GIT_NAMESPACE"] = null,
			["GIT_PREFIX"] = null,
			["GIT_DIFF_OPTS"] = null,
			["GIT_LITERAL_PATHSPECS"] = null,
			["GIT_GLOB_PATHSPECS"] = null,
			["GIT_NOGLOB_PATHSPECS"] = null,
			["GIT_ICASE_PATHSPECS"] = null,
			["GIT_QUARANTINE_PATH"] = null,
		};

	/// <inheritdoc />
	public async Task<GitProcessResult> RunAsync(GitProcessRequest request, CancellationToken cancellationToken = default)
	{
		Ensure.NotNull(request);

		IReadOnlyList<string> arguments = request.Arguments;
		IProgress<string>? progress = request.Progress;

		StringBuilder standardOutput = new();
		StringBuilder standardError = new();

		// Chunks are reported to the progress sink as ktsu.RunCommand delivers them, which is what
		// makes push and fetch observable while they are still running, rather than only after the
		// process exits. Each chunk is appended before it is reported, so a sink that throws cannot
		// cost the result parser any output.
		ContainedProgress? sink = progress is null ? null : new(progress);
		OutputHandler outputHandler = new(
			onStandardOutput: chunk =>
			{
				standardOutput.Append(chunk);
				sink?.Report(chunk);
			},
			onStandardError: chunk =>
			{
				standardError.Append(chunk);
				sink?.Report(chunk);
			});

		using CancellationTokenSource linked = CreateLinkedTokenSource(cancellationToken);

		int exitCode;
		try
		{
			// Fully qualified on purpose: `RunCommand` names both the namespace
			// `ktsu.RunCommand` and the static class `ktsu.RunCommand.RunCommand`, so the short
			// form is ambiguous to read even where it compiles.
			exitCode = await ktsu.RunCommand.RunCommand.ExecuteAsync(
				_executablePath,
				arguments,
				outputHandler,
				new CommandOptions
				{
					Elevation = Elevation.Default,
					EnvironmentVariables = EnvironmentOverlay,
				},
				linked.Token).ConfigureAwait(false);
		}
		catch (Win32Exception ex)
		{
			// Thrown when the executable cannot be found or started at all.
			throw new GitExecutableNotFoundException(
				$"Could not start the git executable '{_executablePath}'. Is git installed and on PATH?",
				ex);
		}
		catch (OperationCanceledException ex) when (_timeout is not null && !cancellationToken.IsCancellationRequested)
		{
			// The caller's own token was not signalled, so this cancellation can only have come from
			// the internal timer started in CreateLinkedTokenSource.
			throw new GitTimeoutException(
				$"git did not complete within {_timeout.Value}.",
				_timeout.Value,
				ex);
		}

		// RunCommand delivers cancellation two ways at once: a registration that kills the process, and
		// WaitForExitAsync observing the token. When the kill wins that race the process exits before the
		// await faults, so ExecuteAsync returns normally carrying a killed process's exit code (-1 on
		// Windows) and a canceled run is indistinguishable from an ordinary git failure. Classify it the
		// same way the catch clause does, so both paths reach the caller with identical semantics.
		//
		// Gated on a non-zero exit code as well, because the token being signalled does not by
		// itself mean the process was killed: git can exit successfully microseconds before the
		// timeout timer fires, and discarding that valid result as a timeout would be wrong. A
		// killed process never exits 0 on any platform, so a zero exit code proves git finished
		// on its own.
		if (linked.IsCancellationRequested && exitCode != 0)
		{
			cancellationToken.ThrowIfCancellationRequested();

			if (_timeout is TimeSpan timeout)
			{
				throw new GitTimeoutException(
					$"git did not complete within {timeout}.",
					timeout,
					new OperationCanceledException(linked.Token));
			}

			throw new OperationCanceledException(linked.Token);
		}

		return new GitProcessResult
		{
			ExitCode = exitCode,
			StandardOutput = standardOutput.ToString(),
			StandardError = standardError.ToString(),

			// Copied, not aliased: the caller's list must not be observable through the result,
			// and a caller holding a mutable List<string> could otherwise change what the result
			// reports the command was.
			Arguments = [.. arguments],
		};
	}

	/// <summary>
	/// Forwards output to a caller's progress sink until the sink first throws, then stops.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The sink runs inside ktsu.RunCommand's output pump while git is still running. Letting its
	/// exception escape there would fault the whole invocation after git may already have changed
	/// the remote, or stop the pump and truncate the output the result parser reads, and the caller
	/// could not tell which had happened. Containing it keeps the remote outcome knowable: git runs
	/// to completion and its result is parsed in full, exactly as if no sink had been attached.
	/// </para>
	/// <para>
	/// Reporting stops at the first exception rather than carrying on, because a sink that has
	/// failed once is in an unknown state. Reports are serialized under a lock so that holds even
	/// though the standard-output and standard-error readers can arrive together: without it both
	/// could pass the failure check before either recorded the throw, and the failed sink would be
	/// entered a second time. Progress chunks are infrequent, so the lock costs nothing that
	/// matters.
	/// </para>
	/// </remarks>
	/// <param name="inner">The caller's sink.</param>
	internal sealed class ContainedProgress(IProgress<string> inner)
	{
		private readonly Lock _gate = new();
		private bool _failed;

		public void Report(string chunk)
		{
			lock (_gate)
			{
				if (_failed)
				{
					return;
				}

				try
				{
					inner.Report(chunk);
				}
#pragma warning disable CA1031 // A progress sink is caller code; any exception it throws is contained by design.
				catch (Exception exception) when (exception is not OutOfMemoryException)
#pragma warning restore CA1031
				{
					// OutOfMemoryException is left to propagate: it says the process, not the sink, is
					// in trouble, and swallowing it would hide that from the caller.
					_failed = true;
				}
			}
		}
	}

	private CancellationTokenSource CreateLinkedTokenSource(CancellationToken cancellationToken)
	{
		CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

		if (_timeout is TimeSpan timeout)
		{
			linked.CancelAfter(timeout);
		}

		return linked;
	}
}
