// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.Collections.Generic;

using ktsu.Semantics.Strings;

[TestClass]
public sealed class GitWorktreeParserTests
{
	private static readonly string MainOnly =
		$"worktree {AbsolutePath("project")}\n" +
		"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\n" +
		"branch refs/heads/main\n" +
		"\n";

	private static readonly string ThreeWorktrees =
		$"worktree {AbsolutePath("project")}\n" +
		"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\n" +
		"branch refs/heads/main\n" +
		"\n" +
		$"worktree {AbsolutePath("project-feature")}\n" +
		"HEAD 2b8e4d0f6a8c0e2a4c6e8b0d2f4a6c8e0b2d4f6a\n" +
		"branch refs/heads/feature\n" +
		"locked contains uncommitted experiment\n" +
		"\n" +
		$"worktree {AbsolutePath("project-review")}\n" +
		"HEAD 9c1a7f2e4b6d8a0c2e4f6a8b0d2c4e6f8a0b2d4c\n" +
		"detached\n" +
		"prunable gitdir file points to non-existent location\n" +
		"\n";

	/// <summary>Builds a platform-appropriate absolute directory path from a simple name, for fixtures.</summary>
	private static string AbsolutePath(string name) =>
		OperatingSystem.IsWindows() ? $@"C:\{name}" : $"/{name}";

	[TestMethod]
	public void ReadsTheOnlyWorktreeAsTheMainOne()
	{
		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(MainOnly);

		Assert.AreEqual(1, worktrees.Count);
		Assert.AreEqual(AbsolutePath("project"), worktrees[0].Path.WeakString);
		Assert.AreEqual("7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f".As<GitCommitSha>(), worktrees[0].Head);
		Assert.AreEqual("main".As<GitBranchName>(), worktrees[0].Branch);
		Assert.IsTrue(worktrees[0].IsMain);
		Assert.IsFalse(worktrees[0].IsBare);
		Assert.IsFalse(worktrees[0].IsDetached);
		Assert.IsFalse(worktrees[0].IsLocked);
		Assert.IsFalse(worktrees[0].IsPrunable);
	}

	[TestMethod]
	[DataRow("0000000000000000000000000000000000000000")]
	[DataRow("0000000000000000000000000000000000000000000000000000000000000000")]
	public void ReportsNoHeadForAnUnbornBranch(string nullObjectId)
	{
		// git still prints a HEAD line on an unborn branch, carrying the null id. That is git's "no
		// commit", not a commit, so reporting it would hand a caller a revision git then refuses.
		string output =
			$"worktree {AbsolutePath("project")}\n" +
			$"HEAD {nullObjectId}\n" +
			"branch refs/heads/main\n" +
			"\n";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output);

		Assert.AreEqual(1, worktrees.Count);
		Assert.IsNull(worktrees[0].Head);
		Assert.AreEqual("main".As<GitBranchName>(), worktrees[0].Branch);
	}

	[TestMethod]
	public void StripsTheRefsHeadsPrefixFromTheBranch()
	{
		// The hosting half of this library already hands back bare branch names. A caller should not
		// have to know which half produced a name to know its shape.
		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(MainOnly);

		Assert.AreEqual("main".As<GitBranchName>(), worktrees[0].Branch);
	}

	[TestMethod]
	public void MarksOnlyTheFirstRecordAsMain()
	{
		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(ThreeWorktrees);

		Assert.AreEqual(3, worktrees.Count);
		Assert.IsTrue(worktrees[0].IsMain);
		Assert.IsFalse(worktrees[1].IsMain);
		Assert.IsFalse(worktrees[2].IsMain);
	}

	[TestMethod]
	public void ReadsALockReasonWhenGitGivesOne()
	{
		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(ThreeWorktrees);

		Assert.IsTrue(worktrees[1].IsLocked);
		Assert.AreEqual("contains uncommitted experiment", worktrees[1].LockReason);
	}

	[TestMethod]
	public void ReportsALockWithNoReasonAsLockedWithoutOne()
	{
		// "locked" alone and "locked <reason>" are different facts, and a caller showing the reason
		// must be able to tell "no reason recorded" from "not locked".
		string output =
			$"worktree {AbsolutePath("project")}\n" +
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\n" +
			"branch refs/heads/main\n" +
			"locked\n" +
			"\n";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output);

		Assert.IsTrue(worktrees[0].IsLocked);
		Assert.IsNull(worktrees[0].LockReason);
	}

	[TestMethod]
	public void ReadsADetachedWorktreeWithNoBranch()
	{
		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(ThreeWorktrees);

		Assert.IsTrue(worktrees[2].IsDetached);
		Assert.IsNull(worktrees[2].Branch);
		Assert.AreEqual("9c1a7f2e4b6d8a0c2e4f6a8b0d2c4e6f8a0b2d4c".As<GitCommitSha>(), worktrees[2].Head);
	}

	[TestMethod]
	public void ReadsAPrunableReason()
	{
		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(ThreeWorktrees);

		Assert.IsTrue(worktrees[2].IsPrunable);
		Assert.AreEqual("gitdir file points to non-existent location", worktrees[2].PrunableReason);
	}

	[TestMethod]
	public void ReportsAPrunableWorktreeWithNoReasonAsPrunableWithoutOne()
	{
		// The prunable counterpart of ReportsALockWithNoReasonAsLockedWithoutOne: a bare "prunable"
		// line is prunable with no reason recorded, not an empty reason and not "not prunable".
		string output =
			$"worktree {AbsolutePath("project-gone")}\n" +
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\n" +
			"detached\n" +
			"prunable\n" +
			"\n";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output);

		Assert.IsTrue(worktrees[0].IsPrunable);
		Assert.IsNull(worktrees[0].PrunableReason);
		Assert.IsFalse(worktrees[0].IsLocked);
	}

	[TestMethod]
	public void ReadsABareWorktreeWithNeitherHeadNorBranch()
	{
		string output =
			$"worktree {AbsolutePath("project-bare")}\n" +
			"bare\n" +
			"\n";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output);

		Assert.AreEqual(1, worktrees.Count);
		Assert.IsTrue(worktrees[0].IsBare);
		Assert.IsNull(worktrees[0].Head);
		Assert.IsNull(worktrees[0].Branch);
	}

	[TestMethod]
	public void DoesNotInventARecordFromTheTrailingBlankLine()
	{
		// --porcelain emits a blank line after the last record as well as between records. A naive
		// split on the separator turns that into a phantom entry.
		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(ThreeWorktrees);

		Assert.AreEqual(3, worktrees.Count);
	}

	[TestMethod]
	public void ReadsRecordsSeparatedByCarriageReturnLineFeeds()
	{
		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(MainOnly.Replace("\n", "\r\n", StringComparison.Ordinal));

		Assert.AreEqual(1, worktrees.Count);
		Assert.AreEqual("main".As<GitBranchName>(), worktrees[0].Branch);
	}

	[TestMethod]
	public void ReadsNothingFromEmptyOutput()
	{
		Assert.AreEqual(0, GitWorktreeParser.Parse(string.Empty).Count);
	}

	[TestMethod]
	public void RejectsARecordWithNoWorktreePath()
	{
		// Every attribute is optional except the one naming what the record describes.
		string output =
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\n" +
			"branch refs/heads/main\n" +
			"\n";

		_ = Assert.ThrowsExactly<GitParseException>(() => GitWorktreeParser.Parse(output));
	}

	[TestMethod]
	public void IgnoresAnAttributeItDoesNotRecognize()
	{
		// Git may add attributes. An unknown one must not fail a listing that is otherwise readable.
		string output =
			$"worktree {AbsolutePath("project")}\n" +
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\n" +
			"branch refs/heads/main\n" +
			"somethingnew value\n" +
			"\n";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output);

		Assert.AreEqual(1, worktrees.Count);
		Assert.AreEqual("main".As<GitBranchName>(), worktrees[0].Branch);
	}

	[TestMethod]
	public void RejectsAWorktreePathThatIsNotAbsolute()
	{
		// AbsoluteDirectoryPath is expected to refuse a relative path, but ToAbsoluteDirectoryPath
		// must hold that contract itself rather than merely trust the semantic type to enforce it.
		string output =
			"worktree relative/project\n" +
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\n" +
			"branch refs/heads/main\n" +
			"\n";

		_ = Assert.ThrowsExactly<GitParseException>(() => GitWorktreeParser.Parse(output));
	}

	[TestMethod]
	public void DecodesAQuotedLockReason()
	{
		// Without -z git C-quotes a reason holding a quote, a backslash or a newline.
		string output =
			$"worktree {AbsolutePath("project")}\n" +
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\n" +
			"branch refs/heads/main\n" +
			"locked \"needs \\\"care\\\"\\nsecond line\"\n" +
			"\n";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output);

		Assert.AreEqual("needs \"care\"\nsecond line", worktrees[0].LockReason);
	}

	[TestMethod]
	public void DecodesAQuotedPrunableReason()
	{
		string output =
			$"worktree {AbsolutePath("project")}\n" +
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\n" +
			"detached\n" +
			"prunable \"back\\\\slash\"\n" +
			"\n";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output);

		Assert.AreEqual("back\\slash", worktrees[0].PrunableReason);
	}

	[TestMethod]
	public void ReadsANulTerminatedListing()
	{
		// Under -z an empty field closes a record, the way a blank line does without it.
		string output =
			$"worktree {AbsolutePath("project")}\0" +
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\0" +
			"branch refs/heads/main\0" +
			"\0" +
			$"worktree {AbsolutePath("project-review")}\0" +
			"HEAD 9c1a7f2e4b6d8a0c2e4f6a8b0d2c4e6f8a0b2d4c\0" +
			"detached\0" +
			"prunable gitdir file points to non-existent location\0" +
			"\0";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output, nulTerminated: true);

		Assert.AreEqual(2, worktrees.Count);
		Assert.AreEqual(AbsolutePath("project"), worktrees[0].Path.WeakString);
		Assert.IsTrue(worktrees[0].IsMain);
		Assert.AreEqual("main".As<GitBranchName>(), worktrees[0].Branch);
		Assert.AreEqual(AbsolutePath("project-review"), worktrees[1].Path.WeakString);
		Assert.IsTrue(worktrees[1].IsDetached);
		Assert.AreEqual("gitdir file points to non-existent location", worktrees[1].PrunableReason);
	}

	[TestMethod]
	public void KeepsANewlineInAPathUnderNulTermination()
	{
		if (OperatingSystem.IsWindows())
		{
			Assert.Inconclusive("Windows paths cannot contain a newline.");
		}

		// Without -z this path arrives as "worktree /odd" followed by a line "dir/wt2", and the
		// worktree would be reported at /odd.
		string path = AbsolutePath("odd\ndir");
		string output =
			$"worktree {path}\0" +
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\0" +
			"branch refs/heads/main\0" +
			"\0";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output, nulTerminated: true);

		Assert.AreEqual(1, worktrees.Count);
		Assert.AreEqual(path, worktrees[0].Path.WeakString);
	}

	[TestMethod]
	public void KeepsARawReasonUnderNulTermination()
	{
		// -z prints reasons raw, so one that happens to start and end with a quote is not decoded.
		string output =
			$"worktree {AbsolutePath("project")}\0" +
			"HEAD 7f3c9a1b2d4e6f8a0c2e4a6b8d0f2a4c6e8b0d2f\0" +
			"branch refs/heads/main\0" +
			"locked \"needs \\\"care\\\"\"\nsecond line\0" +
			"\0";

		IReadOnlyList<GitWorktree> worktrees = GitWorktreeParser.Parse(output, nulTerminated: true);

		Assert.AreEqual("\"needs \\\"care\\\"\"\nsecond line", worktrees[0].LockReason);
	}
}
