// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System.Threading.Tasks;

using ktsu.Semantics.Strings;

/// <summary>
/// Pins what a caller sees when the installed git predates <c>--end-of-options</c> (ktsu-dev/GitIntegration#164).
/// </summary>
[TestClass]
public class GitMinimumVersionTests
{
	// What git 2.23's parse-options prints for an option it does not know, ahead of the usage text.
	private const string UnknownEndOfOptions = "error: unknown option `end-of-options'\nusage: git tag [-a | -s | -u <key-id>] [-f] [-m <msg> | -F <file>] <tagname> [<head>]\n";

	private static GitTagName Tag => "v1.2.3".As<GitTagName>();

	[TestMethod]
	public async Task AnOldGitRejectingTheMarkerRaisesATypedExceptionNamingBothVersionsAsync()
	{
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: UnknownEndOfOptions, exitCode: 129)
			.Then(standardOutput: "git version 2.23.0\n");
		GitTagDeleteBuilder builder = new(runner, TestPaths.Root, Tag);

		GitVersionNotSupportedException exception = await Assert.ThrowsExactlyAsync<GitVersionNotSupportedException>(
			() => builder.ExecuteAsync(TestContext.CancellationTokenSource.Token)).ConfigureAwait(false);

		StringAssert.Contains(exception.Message, "2.24", "The message names the required version.");
		StringAssert.Contains(exception.Message, "2.23.0", "The message names the detected version.");
		Assert.AreEqual("2.23.0", exception.DetectedVersion?.Raw);
		Assert.AreEqual(129, exception.ExitCode);
		Assert.AreEqual(UnknownEndOfOptions, exception.StandardError);
		CollectionAssert.Contains(exception.Arguments.ToArray(), "--end-of-options");

		Assert.HasCount(2, runner.Invocations);
		Assert.AreEqual("--version", runner.Invocations[1][^1], "The second invocation is the version probe.");
	}

	[TestMethod]
	public async Task TheExceptionIsAGitCommandExceptionSoExistingHandlersStillCatchItAsync()
	{
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: UnknownEndOfOptions, exitCode: 129)
			.Then(standardOutput: "git version 2.20.1\n");
		GitTagDeleteBuilder builder = new(runner, TestPaths.Root, Tag);

		GitCommandException exception = await Assert.ThrowsAsync<GitCommandException>(
			() => builder.ExecuteAsync(TestContext.CancellationTokenSource.Token)).ConfigureAwait(false);

		Assert.IsInstanceOfType<GitVersionNotSupportedException>(exception);
	}

	[TestMethod]
	public async Task ASupportedGitKeepsTheOrdinaryFailureAsync()
	{
		// The marker can appear in a diagnostic for another reason; a git that supports it is not
		// blamed for the failure.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: "error: tag '--end-of-options' not found.\n", exitCode: 1)
			.Then(standardOutput: "git version 2.43.0\n");
		GitTagDeleteBuilder builder = new(runner, TestPaths.Root, Tag);

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			() => builder.ExecuteAsync(TestContext.CancellationTokenSource.Token)).ConfigureAwait(false);

		Assert.AreEqual(1, exception.ExitCode);
	}

	[TestMethod]
	public async Task AFailedVersionProbeKeepsTheOrdinaryFailureAsync()
	{
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: UnknownEndOfOptions, exitCode: 129)
			.Then(standardError: "something went wrong\n", exitCode: 1);
		GitTagDeleteBuilder builder = new(runner, TestPaths.Root, Tag);

		GitCommandException exception = await Assert.ThrowsExactlyAsync<GitCommandException>(
			() => builder.ExecuteAsync(TestContext.CancellationTokenSource.Token)).ConfigureAwait(false);

		Assert.AreEqual(129, exception.ExitCode);
	}

	[TestMethod]
	public async Task AnUnrelatedFailureDoesNotProbeTheVersionAsync()
	{
		// Only one result is queued: a second invocation would fail the test, so the common failure
		// path stays a single process.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: "error: tag 'v1.2.3' not found.\n", exitCode: 1);
		GitTagDeleteBuilder builder = new(runner, TestPaths.Root, Tag);

		_ = await Assert.ThrowsExactlyAsync<GitCommandException>(
			() => builder.ExecuteAsync(TestContext.CancellationTokenSource.Token)).ConfigureAwait(false);

		Assert.HasCount(1, runner.Invocations);
	}

	[TestMethod]
	public async Task PushReportsTheOldGitTooAsync()
	{
		// Push overrides ExecuteAsync, so it is pinned separately from the base path.
		ScriptedGitProcessRunner runner = new ScriptedGitProcessRunner()
			.Then(standardError: "error: unknown option `end-of-options'\n", exitCode: 129)
			.Then(standardOutput: "git version 2.17.1\n");
		GitPushBuilder builder = new(runner, TestPaths.Root);
		_ = builder.ToRemote("origin".As<GitRemoteName>());

		GitVersionNotSupportedException exception = await Assert.ThrowsExactlyAsync<GitVersionNotSupportedException>(
			() => builder.ExecuteAsync(TestContext.CancellationTokenSource.Token)).ConfigureAwait(false);

		Assert.AreEqual("2.17.1", exception.DetectedVersion?.Raw);
	}

	public TestContext TestContext { get; set; } = null!;
}
