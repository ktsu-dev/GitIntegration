// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System.Collections.Generic;
using System.Linq;

[TestClass]
public class GitBranchListBuilderTests
{
	private const string ExpectedFormat =
		"--format=%(refname)%1f%(refname:lstrip=2)%1f%(objectname)%1f%(upstream:lstrip=2)%1f%(HEAD)%1f%(symref)%1f%(upstream)";

	[TestMethod]
	public void BuildsTheDefaultBranchListVector()
	{
		RecordingGitProcessRunner runner = new();
		GitBranchListBuilder builder = new(runner, TestPaths.Root);

		IReadOnlyList<string> arguments = builder.BuildArguments();

		string[] expectedArguments =
		[
			"-C", TestPaths.Root.WeakString,
			"--no-pager",
			"-c", "core.quotepath=false",
			"-c", "color.ui=false",
			"for-each-ref",
			ExpectedFormat,
			"refs/heads",
			"refs/remotes",
		];
		CollectionAssert.AreEqual(expectedArguments, arguments.ToArray());
	}

	[TestMethod]
	public void PinsTheExactFormatStringSentToGit()
	{
		// Asserted literally rather than through GitOutputFormats. The leading %(refname) is what
		// lets the parser tell a local branch from a remote-tracking one and drop the remote HEAD
		// symbolic reference, so silently losing it would break both behaviors at once.
		RecordingGitProcessRunner runner = new();
		GitBranchListBuilder builder = new(runner, TestPaths.Root);

		CollectionAssert.Contains(builder.BuildArguments().ToArray(), ExpectedFormat);
	}

	[TestMethod]
	public void NeverAsksGitForAheadBehindCounts()
	{
		// %(upstream:track) walks history once per branch to count ahead/behind, which made
		// Branches() about 200 times slower on a repository with diverged branches (#319).
		RecordingGitProcessRunner runner = new();

		foreach (GitBranchListBuilder builder in new[]
		{
			new GitBranchListBuilder(runner, TestPaths.Root),
			(GitBranchListBuilder)new GitBranchListBuilder(runner, TestPaths.Root).LocalOnly(),
			(GitBranchListBuilder)new GitBranchListBuilder(runner, TestPaths.Root).RemoteOnly(),
		})
		{
			Assert.IsFalse(builder.BuildArguments().Any(argument => argument.Contains(":track", System.StringComparison.Ordinal)));
		}
	}

	[TestMethod]
	public void LimitsTheReferencePrefixesOnRequest()
	{
		RecordingGitProcessRunner runner = new();

		// A local listing still names refs/remotes: a local branch's upstream is gone exactly when
		// its reference is missing from the listing, and the parser leaves the remote records out.
		GitBranchListBuilder local = new(runner, TestPaths.Root);
		_ = local.LocalOnly();
		string[] localArguments = [.. local.BuildArguments()];
		CollectionAssert.Contains(localArguments, "refs/heads");
		CollectionAssert.Contains(localArguments, "refs/remotes");

		GitBranchListBuilder remote = new(runner, TestPaths.Root);
		_ = remote.RemoteOnly();
		string[] remoteArguments = [.. remote.BuildArguments()];
		CollectionAssert.Contains(remoteArguments, "refs/remotes");
		CollectionAssert.DoesNotContain(remoteArguments, "refs/heads");
	}

	[TestMethod]
	public void TheLastPrefixSelectionWins()
	{
		RecordingGitProcessRunner runner = new();
		GitBranchListBuilder builder = new(runner, TestPaths.Root);

		IGitBranchListBuilder chained = builder.LocalOnly().RemoteOnly();

		Assert.AreSame(builder, chained);
		CollectionAssert.DoesNotContain(builder.BuildArguments().ToArray(), "refs/heads");
	}
}
