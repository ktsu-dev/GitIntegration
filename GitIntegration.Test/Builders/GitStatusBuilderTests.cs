// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System.Collections.Generic;
using System.Threading.Tasks;

[TestClass]
public class GitStatusBuilderTests
{
	private const string Nul = "\u0000";

	[TestMethod]
	public void BuildsTheDefaultStatusVector()
	{
		RecordingGitProcessRunner runner = new();
		GitStatusBuilder builder = new(runner, TestPaths.Root);

		IReadOnlyList<string> arguments = builder.BuildArguments();

		string[] expectedArguments =
		[
			"-C", TestPaths.Root.WeakString,
			"--no-pager",
			"-c", "core.quotepath=false",
			"-c", "color.ui=false",

			// A background Status() must not take .git/index.lock to write back refreshed stat data,
			// or the user's own git add or commit fails with "index.lock exists"
			// (ktsu-dev/GitIntegration#197).
			"--no-optional-locks",

			// Rename detection pinned to git's default: left off, a host's status.renames or
			// diff.renames would decide whether a staged move is a rename, a delete plus an add, or
			// whether an added file is a copy.
			"-c", "status.renames=true",
			"status",
			"--porcelain=v2",
			"--branch",
			"-z",

			// Present without the caller asking for it: left off, the mode would come from the host's
			// status.showUntrackedFiles, and a host that sets it to "no" would report a working copy
			// with untracked files in it as clean.
			"--untracked-files=normal",

			// The same for submodules: a host's diff.ignoreSubmodules=all would hide a submodule's
			// unpushed commits and untracked files.
			"--ignore-submodules=none",
		];
		CollectionAssert.AreEqual(expectedArguments, arguments.ToArray());
	}

	[TestMethod]
	public void MapsTheUntrackedFilesModeToItsOption()
	{
		RecordingGitProcessRunner runner = new();

		GitStatusBuilder none = new(runner, TestPaths.Root);
		_ = none.WithUntrackedFiles(GitUntrackedFilesMode.No);
		CollectionAssert.Contains(none.BuildArguments().ToArray(), "--untracked-files=no");

		GitStatusBuilder normal = new(runner, TestPaths.Root);
		_ = normal.WithUntrackedFiles(GitUntrackedFilesMode.Normal);
		CollectionAssert.Contains(normal.BuildArguments().ToArray(), "--untracked-files=normal");

		GitStatusBuilder all = new(runner, TestPaths.Root);
		_ = all.WithUntrackedFiles(GitUntrackedFilesMode.All);
		CollectionAssert.Contains(all.BuildArguments().ToArray(), "--untracked-files=all");
	}

	[TestMethod]
	public void ChoosingAModeReplacesThePinnedDefaultRatherThanJoiningIt()
	{
		// The default is emitted unconditionally, so the risk it introduces is a vector carrying both
		// --untracked-files=normal and the caller's choice. Git would honour the last one, which is the
		// caller's, but only by accident of ordering — and a No caller who silently got a "normal" pass
		// over a large tree first would pay for a mode they declined.
		RecordingGitProcessRunner runner = new();
		GitStatusBuilder builder = new(runner, TestPaths.Root);
		_ = builder.WithUntrackedFiles(GitUntrackedFilesMode.No);

		IReadOnlyList<string> arguments = builder.BuildArguments();

		string untracked = Assert.ContainsSingle(
			argument => argument.StartsWith("--untracked-files=", StringComparison.Ordinal),
			arguments);
		Assert.AreEqual("--untracked-files=no", untracked);
	}

	[TestMethod]
	public void AddsTheIgnoredOptionOnlyWhenAsked()
	{
		RecordingGitProcessRunner runner = new();

		GitStatusBuilder without = new(runner, TestPaths.Root);
		CollectionAssert.DoesNotContain(without.BuildArguments().ToArray(), "--ignored=matching");

		GitStatusBuilder with = new(runner, TestPaths.Root);
		_ = with.IncludeIgnored();
		CollectionAssert.Contains(with.BuildArguments().ToArray(), "--ignored=matching");
	}

	[TestMethod]
	public void RejectsIncludeIgnoredWithUntrackedFilesSwitchedOff()
	{
		// git exits 128 with "Unsupported combination of ignored and untracked-files arguments", an
		// error that names neither builder call. Refusing it before a process starts names both, and
		// the guard must fire whichever order the caller chained them in.
		RecordingGitProcessRunner runner = new();

		GitStatusBuilder ignoredFirst = new(runner, TestPaths.Root);
		_ = ignoredFirst.IncludeIgnored().WithUntrackedFiles(GitUntrackedFilesMode.No);
		InvalidOperationException exception = Assert.ThrowsExactly<InvalidOperationException>(() => _ = ignoredFirst.BuildArguments());
		Assert.Contains("IncludeIgnored", exception.Message);
		Assert.Contains("WithUntrackedFiles", exception.Message);

		GitStatusBuilder untrackedFirst = new(runner, TestPaths.Root);
		_ = untrackedFirst.WithUntrackedFiles(GitUntrackedFilesMode.No).IncludeIgnored();
		Assert.ThrowsExactly<InvalidOperationException>(() => _ = untrackedFirst.BuildArguments());
	}

	[TestMethod]
	public async Task RejectsIncludeIgnoredWithUntrackedFilesSwitchedOffWithoutStartingGitAsync()
	{
		RecordingGitProcessRunner runner = new();
		GitStatusBuilder builder = new(runner, TestPaths.Root);
		_ = builder.WithUntrackedFiles(GitUntrackedFilesMode.No).IncludeIgnored();

		_ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => builder.ExecuteAsync(TestContext.CancellationTokenSource.Token)).ConfigureAwait(false);
		Assert.IsNull(runner.LastRequest, "The contradictory pair reached git instead of being refused up front.");
	}

	[TestMethod]
	public void AllowsIncludeIgnoredWithEveryOtherUntrackedFilesMode()
	{
		RecordingGitProcessRunner runner = new();

		GitStatusBuilder normal = new(runner, TestPaths.Root);
		_ = normal.WithUntrackedFiles(GitUntrackedFilesMode.Normal).IncludeIgnored();
		CollectionAssert.Contains(normal.BuildArguments().ToArray(), "--ignored=matching");

		GitStatusBuilder all = new(runner, TestPaths.Root);
		_ = all.WithUntrackedFiles(GitUntrackedFilesMode.All).IncludeIgnored();
		CollectionAssert.Contains(all.BuildArguments().ToArray(), "--ignored=matching");
	}

	[TestMethod]
	public void ConfigurationMethodsReturnTheSameBuilderForChaining()
	{
		RecordingGitProcessRunner runner = new();
		GitStatusBuilder builder = new(runner, TestPaths.Root);

		IGitStatusBuilder chained = builder
			.WithUntrackedFiles(GitUntrackedFilesMode.All)
			.IncludeIgnored();

		Assert.AreSame(builder, chained);
	}

	[TestMethod]
	public void RejectsAnUnrecognizedUntrackedFilesMode()
	{
		RecordingGitProcessRunner runner = new();
		GitStatusBuilder builder = new(runner, TestPaths.Root);

		// A value outside the enum reaches the builder whenever a caller casts an int, and mapping
		// it to a silent default would send git an option the caller never asked for.
		Assert.ThrowsExactly<System.ComponentModel.InvalidEnumArgumentException>(() => _ = builder.WithUntrackedFiles((GitUntrackedFilesMode)99));
	}

	[TestMethod]
	public async Task ExecuteParsesTheStatusAsync()
	{
		RecordingGitProcessRunner runner = new()
		{
			StandardOutput = "# branch.head main" + Nul + "? untracked.txt" + Nul,
		};
		GitStatusBuilder builder = new(runner, TestPaths.Root);

		GitStatus status = await builder.ExecuteAsync(TestContext.CancellationTokenSource.Token).ConfigureAwait(false);

		Assert.IsFalse(status.IsClean);
		Assert.AreEqual(1, status.Entries.Count);
	}

	public TestContext TestContext { get; set; } = null!;
}
