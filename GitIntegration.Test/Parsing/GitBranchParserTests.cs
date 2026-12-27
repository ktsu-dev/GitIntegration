// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System.Collections.Generic;
using System.Linq;

using ktsu.Semantics.Strings;

[TestClass]
public class GitBranchParserTests
{
	private const string Us = "\u001f";

	private const string LocalSha = "9429d2063d91f1097de51a196cb8203b06335738";
	private const string RemoteSha = "94947d6da5c05bf1c86af335b33cff8cee83cb3f";

	// Captured from a fresh clone. Note refs/remotes/origin/HEAD, the only record with a
	// %(symref), and the single space %(HEAD) emits for a branch that is not checked out.
	private const string FreshClone =
		"refs/heads/main" + Us + "main" + Us + LocalSha + Us + "origin/main" + Us + "*" + Us + Us + "\n" +
		"refs/remotes/origin/HEAD" + Us + "origin/HEAD" + Us + LocalSha + Us + Us + " " + Us + "refs/remotes/origin/main" + Us + "\n" +
		"refs/remotes/origin/feature/x" + Us + "origin/feature/x" + Us + RemoteSha + Us + Us + " " + Us + Us + "\n" +
		"refs/remotes/origin/main" + Us + "origin/main" + Us + RemoteSha + Us + Us + " " + Us + Us + "\n";

	private const string LocalBranchNamedLikeARemote =
		"refs/heads/origin/main" + Us + "origin/main" + Us + LocalSha + Us + Us + " " + Us + Us + "\n";

	// A real branch called release/HEAD on the remote, beside the symbolic origin/HEAD.
	private const string RemoteBranchEndingInHead =
		"refs/remotes/origin/HEAD" + Us + "origin/HEAD" + Us + RemoteSha + Us + Us + " " + Us + "refs/remotes/origin/main" + Us + "\n" +
		"refs/remotes/origin/main" + Us + "origin/main" + Us + RemoteSha + Us + Us + " " + Us + Us + "\n" +
		"refs/remotes/origin/release/HEAD" + Us + "origin/release/HEAD" + Us + LocalSha + Us + Us + " " + Us + Us + "\n";

	// A branch tracking origin/side after origin/side was deleted and pruned, one whose upstream
	// exists, one that tracks nothing, and one whose upstream is the local branch main
	// (branch.<name>.remote=.). The last field is %(upstream), the upstream's full reference name.
	private const string GoneUpstream =
		"refs/heads/x" + Us + "x" + Us + LocalSha + Us + "origin/side" + Us + " " + Us + Us + "refs/remotes/origin/side\n" +
		"refs/heads/main" + Us + "main" + Us + LocalSha + Us + "origin/main" + Us + "*" + Us + Us + "refs/remotes/origin/main\n" +
		"refs/heads/local" + Us + "local" + Us + LocalSha + Us + Us + " " + Us + Us + "\n" +
		"refs/heads/topic" + Us + "topic" + Us + LocalSha + Us + "main" + Us + " " + Us + Us + "refs/heads/main\n" +
		"refs/remotes/origin/main" + Us + "origin/main" + Us + RemoteSha + Us + Us + " " + Us + Us + "\n";

	[TestMethod]
	public void ReportsABranchWhoseUpstreamIsGone()
	{
		IReadOnlyList<GitBranch> branches = GitBranchParser.Parse(GoneUpstream);

		Assert.AreEqual("origin/side".As<GitBranchName>(), branches[0].Upstream);
		Assert.IsTrue(branches[0].IsUpstreamGone);
		Assert.IsFalse(branches[1].IsUpstreamGone);
		Assert.IsFalse(branches[2].IsUpstreamGone);
	}

	[TestMethod]
	public void ReportsAnUpstreamThatIsALocalBranchAsPresent()
	{
		IReadOnlyList<GitBranch> branches = GitBranchParser.Parse(GoneUpstream);

		GitBranch topic = branches.Single(branch => branch.Name == "topic".As<GitBranchName>());
		Assert.AreEqual("main".As<GitBranchName>(), topic.Upstream);
		Assert.IsFalse(topic.IsUpstreamGone);
	}

	[TestMethod]
	public void LocalOnlyLeavesOutRemoteBranchesButStillUsesThemForGone()
	{
		// origin/main is read to know main's upstream exists, then left out of the result.
		IReadOnlyList<GitBranch> branches = GitBranchParser.Parse(GoneUpstream, localOnly: true);

		Assert.AreEqual(4, branches.Count);
		Assert.IsFalse(branches.Any(branch => branch.IsRemote));
		Assert.IsTrue(branches.Single(branch => branch.Name == "x".As<GitBranchName>()).IsUpstreamGone);
		Assert.IsFalse(branches.Single(branch => branch.Name == "main".As<GitBranchName>()).IsUpstreamGone);
	}

	[TestMethod]
	public void ReadsTheCurrentBranchWithItsUpstream()
	{
		IReadOnlyList<GitBranch> branches = GitBranchParser.Parse(FreshClone);

		GitBranch main = branches[0];
		Assert.AreEqual("main".As<GitBranchName>(), main.Name);
		Assert.AreEqual(LocalSha.As<GitCommitSha>(), main.Sha);
		Assert.AreEqual("origin/main".As<GitBranchName>(), main.Upstream);
		Assert.IsTrue(main.IsCurrent);
		Assert.IsFalse(main.IsRemote);
	}

	[TestMethod]
	public void SkipsTheRemoteHeadSymbolicRef()
	{
		// refs/remotes/origin/HEAD shortens to origin/HEAD, so without this filter every clone
		// reports a phantom branch of that name.
		IReadOnlyList<GitBranch> branches = GitBranchParser.Parse(FreshClone);

		Assert.AreEqual(3, branches.Count);
		Assert.IsFalse(branches.Any(branch => branch.Name == "origin/HEAD".As<GitBranchName>()));
	}

	[TestMethod]
	public void KeepsARemoteBranchWhoseNameEndsInHead()
	{
		// release/HEAD is a legal branch name. Only the symbolic reference is dropped, so its
		// remote-tracking copy must survive even though its full name also ends in /HEAD.
		IReadOnlyList<GitBranch> branches = GitBranchParser.Parse(RemoteBranchEndingInHead);

		Assert.AreEqual(2, branches.Count);
		Assert.AreEqual("origin/main".As<GitBranchName>(), branches[0].Name);
		Assert.AreEqual("origin/release/HEAD".As<GitBranchName>(), branches[1].Name);
		Assert.IsTrue(branches[1].IsRemote);
		Assert.AreEqual(LocalSha.As<GitCommitSha>(), branches[1].Sha);
	}

	[TestMethod]
	public void MarksBranchesUnderRefsRemotesAsRemote()
	{
		IReadOnlyList<GitBranch> branches = GitBranchParser.Parse(FreshClone);

		Assert.IsTrue(branches[1].IsRemote);
		Assert.AreEqual("origin/feature/x".As<GitBranchName>(), branches[1].Name);
		Assert.IsTrue(branches[2].IsRemote);
		Assert.IsNull(branches[1].Upstream);
		Assert.IsFalse(branches[1].IsCurrent);
	}

	[TestMethod]
	public void TreatsALocalBranchWithASlashAsLocal()
	{
		// The whole reason the format leads with %(refname): "origin/main" as a short name is
		// ambiguous, and only the full reference name settles it.
		IReadOnlyList<GitBranch> branches = GitBranchParser.Parse(LocalBranchNamedLikeARemote);

		Assert.AreEqual(1, branches.Count);
		Assert.IsFalse(branches[0].IsRemote);
		Assert.AreEqual("origin/main".As<GitBranchName>(), branches[0].Name);
	}

	[TestMethod]
	public void ReturnsAnEmptyListForNoOutput()
	{
		// An empty repository has no branch references at all.
		Assert.AreEqual(0, GitBranchParser.Parse(string.Empty).Count);
	}

	[TestMethod]
	public void ToleratesCarriageReturnLineEndings()
	{
		string output = "refs/heads/main" + Us + "main" + Us + LocalSha + Us + Us + "*" + Us + Us + "\r\n";

		IReadOnlyList<GitBranch> branches = GitBranchParser.Parse(output);

		Assert.AreEqual("main".As<GitBranchName>(), branches[0].Name);
		Assert.IsTrue(branches[0].IsCurrent);
	}

	[TestMethod]
	public void RejectsARecordWithTooFewFields()
	{
		Assert.ThrowsExactly<GitParseException>(
			() => GitBranchParser.Parse("refs/heads/main" + Us + "main\n"));
	}
}
