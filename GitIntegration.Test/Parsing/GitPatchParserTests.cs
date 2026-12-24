// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration.Test;

using System;
using System.IO;
using System.Linq;

using ktsu.Semantics.Paths;
using ktsu.Semantics.Strings;

[TestClass]
public class GitPatchParserTests
{
	// Fixtures captured from git version 2.54.0 (Apple Git-157) on macOS, with
	// `git -c color.ui=false diff --no-ext-diff --no-textconv -U3`. patch-new-file.txt and
	// patch-deleted-file.txt add `--cached` to that, because `new file mode` and `deleted file
	// mode` headers only appear for a change that is already in the index.
	//
	// patch-rename-pure.txt and patch-mode-change.txt were captured from git 2.43.0 on Linux with the
	// same command, adding `--cached -M` for the rename (a `git mv` with no edit) and using an
	// unstaged `chmod +x` for the mode change. Each is followed by an ordinary modified file, so a
	// parser that swallowed the next `diff --git` line as header would be caught (#186).

	/// <summary>Reads a captured fixture's raw text from the test output's Fixtures directory.</summary>
	private static string Fixture(string name) =>
		File.ReadAllText(Path.Join(AppContext.BaseDirectory, "Fixtures", name));

	[TestMethod]
	public void ParsesTwoHunksWithTheirLineNumbers()
	{
		GitPatch patch = GitPatchParser.Parse(Fixture("patch-two-hunks.txt"));

		GitFilePatch file = patch.Files.Single();

		Assert.AreEqual("f.txt", file.Path.WeakString);
		Assert.AreEqual(GitChangeKind.Modified, file.Kind);
		Assert.AreEqual(2, file.Hunks.Count);

		GitHunk first = file.Hunks[0];
		Assert.AreEqual(1, first.OldStart);
		Assert.IsTrue(first.Text.StartsWith("@@", StringComparison.Ordinal));
		Assert.IsTrue(
			first.Lines.Any(line => line.Kind == GitPatchLineKind.Added),
			"A modification has at least one added line.");
	}

	[TestMethod]
	public void KeepsTheNoNewlineMarkerInsideTheHunkText()
	{
		GitPatch patch = GitPatchParser.Parse(Fixture("patch-no-newline.txt"));

		StringAssert.Contains(
			patch.Files.Single().Hunks.Single().Text,
			"\\ No newline at end of file",
			StringComparison.Ordinal);
	}

	[TestMethod]
	public void ReadsARenamedFileThatAlsoChanged()
	{
		GitPatch patch = GitPatchParser.Parse(Fixture("patch-rename-modified.txt"));

		GitFilePatch file = patch.Files.Single();

		Assert.AreEqual(GitChangeKind.Renamed, file.Kind);
		Assert.IsNotNull(file.OriginalPath);
		Assert.AreNotEqual(file.OriginalPath!.WeakString, file.Path.WeakString);
		Assert.IsTrue(
			file.Hunks.Count > 0,
			"A rename can carry content changes too, and treating rename as hunkless drops them.");
	}

	[TestMethod]
	public void ReadsAPureRenameAsHeadersWithNoHunks()
	{
		GitPatch patch = GitPatchParser.Parse(Fixture("patch-rename-pure.txt"));

		Assert.AreEqual(2, patch.Files.Count);

		GitFilePatch rename = patch.Files[0];
		Assert.AreEqual(GitChangeKind.Renamed, rename.Kind);
		Assert.AreEqual("new.txt", rename.Path.WeakString);
		Assert.AreEqual("old.txt", rename.OriginalPath?.WeakString);
		Assert.IsEmpty(rename.Hunks, "A 100% similar rename has headers and no hunks.");
		Assert.IsFalse(rename.IsBinary);
		Assert.IsFalse(rename.IsConflicted);
		StringAssert.Contains(rename.Header, "similarity index 100%", StringComparison.Ordinal);
		StringAssert.Contains(rename.Header, "rename from old.txt", StringComparison.Ordinal);
		StringAssert.Contains(rename.Header, "rename to new.txt", StringComparison.Ordinal);
		Assert.IsFalse(
			rename.Header.Contains("other.txt", StringComparison.Ordinal),
			"The next file's diff --git line starts a new entry rather than joining this header.");

		AssertFollowingFileParses(patch.Files[1]);
	}

	[TestMethod]
	public void ReadsAModeOnlyChangeAsHeadersWithNoHunks()
	{
		GitPatch patch = GitPatchParser.Parse(Fixture("patch-mode-change.txt"));

		Assert.AreEqual(2, patch.Files.Count);

		GitFilePatch mode = patch.Files[0];
		Assert.AreEqual(GitChangeKind.Modified, mode.Kind);
		Assert.AreEqual("build.sh", mode.Path.WeakString);
		Assert.IsNull(mode.OriginalPath);
		Assert.IsEmpty(mode.Hunks, "A chmod with no content change has headers and no hunks.");
		Assert.IsFalse(mode.IsBinary);
		Assert.IsFalse(mode.IsConflicted);
		StringAssert.Contains(mode.Header, "old mode 100644", StringComparison.Ordinal);
		StringAssert.Contains(mode.Header, "new mode 100755", StringComparison.Ordinal);
		Assert.IsFalse(
			mode.Header.Contains("other.txt", StringComparison.Ordinal),
			"The next file's diff --git line starts a new entry rather than joining this header.");

		AssertFollowingFileParses(patch.Files[1]);
	}

	private static void AssertFollowingFileParses(GitFilePatch file)
	{
		Assert.AreEqual("other.txt", file.Path.WeakString);
		Assert.AreEqual(GitChangeKind.Modified, file.Kind);
		GitHunk hunk = file.Hunks.Single();
		Assert.AreEqual(1, hunk.OldStart);
		Assert.AreEqual(2, hunk.OldCount);
		Assert.AreEqual(1, hunk.NewStart);
		Assert.AreEqual(2, hunk.NewCount);
		Assert.AreEqual(1, hunk.Lines.Count(line => line.Kind == GitPatchLineKind.Removed));
		Assert.AreEqual(1, hunk.Lines.Count(line => line.Kind == GitPatchLineKind.Added));
	}

	[TestMethod]
	public void ReadsAPathThatContainsTheNewSidePrefix()
	{
		GitFilePatch file = GitPatchParser.Parse(Fixture("patch-b-slash-in-path.txt")).Files.Single();

		Assert.AreEqual(
			"Plan b/notes.txt".As<RelativeFilePath>().WeakString,
			file.Path.WeakString,
			"The last ' b/' in 'a/Plan b/notes.txt b/Plan b/notes.txt' is inside the path itself.");
		Assert.AreEqual(GitChangeKind.Modified, file.Kind);
		Assert.AreEqual(1, file.Hunks.Count);
	}

	[TestMethod]
	public void DecodesAPathGitQuoted()
	{
		GitFilePatch file = GitPatchParser.Parse(Fixture("patch-quoted-path.txt")).Files.Single();

		Assert.AreEqual("say \"hi\".txt", file.Path.WeakString);
		Assert.AreEqual(1, file.Hunks.Count);
	}

	[TestMethod]
	public void DecodesQuotedRenamePaths()
	{
		GitFilePatch file = GitPatchParser.Parse(Fixture("patch-quoted-rename.txt")).Files.Single();

		Assert.AreEqual(GitChangeKind.Renamed, file.Kind);
		Assert.AreEqual("old \"x\".txt", file.OriginalPath?.WeakString);
		Assert.AreEqual("new \"y\".txt", file.Path.WeakString);
	}

	[TestMethod]
	public void DecodesOctalEscapesAsUtf8Bytes()
	{
		const string output = "diff --git \"a/caf\\303\\251\\\"q\\\".txt\" \"b/caf\\303\\251\\\"q\\\".txt\"\n"
			+ "index 814f4a4..879de50 100644\n";

		GitFilePatch file = GitPatchParser.Parse(output).Files.Single();

		Assert.AreEqual("caf\u00e9\"q\".txt", file.Path.WeakString);
	}

	[TestMethod]
	public void DecodesEveryNamedEscape()
	{
		Assert.AreEqual(
			"\a\b\t\n\v\f\r\"\\",
			GitPatchParser.UnquotePath("\"\\a\\b\\t\\n\\v\\f\\r\\\"\\\\\"", "line"));
	}

	[TestMethod]
	public void LeavesAnUnquotedPathAlone()
	{
		Assert.AreEqual("plain.txt", GitPatchParser.UnquotePath("plain.txt", "line"));
	}

	[TestMethod]
	public void KeepsCharactersOutsideTheBasicPlane()
	{
		Assert.AreEqual("a\U0001F600b.txt", GitPatchParser.UnquotePath("\"a\U0001F600b.txt\"", "line"));
	}

	[TestMethod]
	public void RefusesMalformedQuoting()
	{
		_ = Assert.ThrowsExactly<GitParseException>(() => GitPatchParser.UnquotePath("\"a\\qb\"", "line"));
		_ = Assert.ThrowsExactly<GitParseException>(() => GitPatchParser.UnquotePath("\"never closed", "line"));
		_ = Assert.ThrowsExactly<GitParseException>(() => GitPatchParser.UnquotePath("\"a\" trailing", "line"));
	}

	[TestMethod]
	public void ReadsAQuotedNewSideAfterAnUnquotedOldSide()
	{
		const string output = "diff --git a/plain.txt \"b/new \\\"y\\\".txt\"\n"
			+ "similarity index 100%\n"
			+ "rename from plain.txt\n"
			+ "rename to \"new \\\"y\\\".txt\"\n";

		GitFilePatch file = GitPatchParser.Parse(output).Files.Single();

		Assert.AreEqual(GitChangeKind.Renamed, file.Kind);
		Assert.AreEqual("plain.txt", file.OriginalPath?.WeakString);
		Assert.AreEqual("new \"y\".txt", file.Path.WeakString);
	}

	[TestMethod]
	public void ReadsAnUnquotedNewSideAfterAQuotedOldSide()
	{
		const string output = "diff --git \"a/old \\\"x\\\".txt\" b/plain.txt\n"
			+ "similarity index 100%\n"
			+ "rename from \"old \\\"x\\\".txt\"\n"
			+ "rename to plain.txt\n";

		GitFilePatch file = GitPatchParser.Parse(output).Files.Single();

		Assert.AreEqual("old \"x\".txt", file.OriginalPath?.WeakString);
		Assert.AreEqual("plain.txt", file.Path.WeakString);
	}

	[TestMethod]
	public void RefusesAQuotedHeaderWithNoNewSidePath()
	{
		_ = Assert.ThrowsExactly<GitParseException>(
			() => GitPatchParser.Parse("diff --git \"a/x.txt\" \"c/x.txt\"\n"));
		_ = Assert.ThrowsExactly<GitParseException>(
			() => GitPatchParser.Parse("diff --git a/x.txt \"c/x.txt\"\n"));
	}

	[TestMethod]
	public void OneQuotedPathDoesNotBreakTheOtherFiles()
	{
		string output = Fixture("patch-quoted-path.txt") + Fixture("patch-two-hunks.txt");

		GitPatch patch = GitPatchParser.Parse(output);

		Assert.AreEqual(2, patch.Files.Count);
		Assert.AreEqual("f.txt", patch.Files[1].Path.WeakString);
	}

	[TestMethod]
	public void FlagsABinaryFileAndGivesItNoHunks()
	{
		GitFilePatch file = GitPatchParser.Parse(Fixture("patch-binary.txt")).Files.Single();

		Assert.IsTrue(file.IsBinary);
		Assert.AreEqual(0, file.Hunks.Count);
	}

	[TestMethod]
	public void FlagsAConflictedFileAndGivesItNoHunks()
	{
		GitFilePatch file = GitPatchParser.Parse(Fixture("patch-conflict.txt")).Files.Single();

		Assert.IsTrue(
			file.IsConflicted,
			"Combined format is not an applyable patch, so it must not be parsed into ordinary hunks.");
		Assert.AreEqual(0, file.Hunks.Count);
	}

	[TestMethod]
	public void FlagsAConflictedBinaryFileAndAModifyDeleteConflict()
	{
		// Captured with git 2.43.0 on Linux after a merge left bin.dat changed on both sides (UU)
		// and d.txt deleted on one side and modified on the other (DU). Neither has a @@@ line.
		GitPatch patch = GitPatchParser.Parse(Fixture("patch-unmerged-binary-and-deleted.txt"));

		Assert.AreEqual(2, patch.Files.Count);

		GitFilePatch binary = patch.Files[0];
		Assert.AreEqual("bin.dat", binary.Path.WeakString);
		Assert.AreEqual(GitChangeKind.Unmerged, binary.Kind);
		Assert.IsTrue(binary.IsConflicted);
		Assert.AreEqual(0, binary.Hunks.Count);

		GitFilePatch deleted = patch.Files[1];
		Assert.AreEqual("d.txt", deleted.Path.WeakString);
		Assert.AreEqual(GitChangeKind.Unmerged, deleted.Kind);
		Assert.IsTrue(deleted.IsConflicted);
		Assert.AreEqual(0, deleted.Hunks.Count);
	}

	[TestMethod]
	public void FlagsALongFormCombinedHeaderAsConflicted()
	{
		const string output = "diff --combined f.txt\nindex 305b879,1ebef9c..0000000\nBinary files differ\n";

		GitFilePatch file = GitPatchParser.Parse(output).Files.Single();

		Assert.AreEqual("f.txt", file.Path.WeakString);
		Assert.AreEqual(GitChangeKind.Unmerged, file.Kind);
		Assert.IsTrue(file.IsConflicted);
	}

	[TestMethod]
	public void ParsesCarriageReturnContentWithoutStrippingIt()
	{
		GitFilePatch file = GitPatchParser.Parse(Fixture("patch-crlf.txt")).Files.Single();

		StringAssert.Contains(
			file.Hunks.Single().Text,
			"\r",
			StringComparison.Ordinal,
			"A patch is byte-sensitive, so content line endings survive parsing.");
	}

	[TestMethod]
	public void ReadsAnAddedFileAsAdded()
	{
		GitFilePatch file = GitPatchParser.Parse(Fixture("patch-new-file.txt")).Files.Single();

		Assert.AreEqual(GitChangeKind.Added, file.Kind);
		Assert.AreEqual("added.txt", file.Path.WeakString);
		Assert.AreEqual(1, file.Hunks.Count);
		Assert.IsTrue(
			file.Hunks.Single().Lines.All(line => line.Kind == GitPatchLineKind.Added),
			"A new file's only hunk is every one of its lines added, with no context to anchor it.");
	}

	[TestMethod]
	public void ReadsADeletedFileAsDeleted()
	{
		GitFilePatch file = GitPatchParser.Parse(Fixture("patch-deleted-file.txt")).Files.Single();

		Assert.AreEqual(GitChangeKind.Deleted, file.Kind);
		Assert.AreEqual("gone.txt", file.Path.WeakString);
		Assert.AreEqual(1, file.Hunks.Count);
		Assert.IsTrue(
			file.Hunks.Single().Lines.All(line => line.Kind == GitPatchLineKind.Removed),
			"A deleted file's only hunk is every one of its lines removed.");
	}

	[TestMethod]
	public void ReadsAConflictedFileAsUnmerged() =>
		Assert.AreEqual(
			GitChangeKind.Unmerged,
			GitPatchParser.Parse(Fixture("patch-conflict.txt")).Files.Single().Kind,
			"GitDiffParser reports the same path as Unmerged, and a caller switching on one enum must not get two answers for it.");

	[TestMethod]
	public void StopsAtALineThatIsNotAHunkHeader()
	{
		// diff.suppressBlankEmpty writes an empty context line as a bare newline. The hunk body
		// ends there, and what follows must not reach the header parser, which would index past
		// the end of a short line.
		string output =
			"diff --git a/f.txt b/f.txt\nindex 111..222 100644\n--- a/f.txt\n+++ b/f.txt\n" +
			"@@ -1,3 +1,3 @@\n a\n\n-b\n+B\n";

		GitFilePatch file = GitPatchParser.Parse(output).Files.Single();

		Assert.AreEqual(1, file.Hunks.Count);
	}

	[TestMethod]
	public void ParsesAnEmptyDiffAsNoFiles() =>
		Assert.AreEqual(0, GitPatchParser.Parse(string.Empty).Files.Count);
}
