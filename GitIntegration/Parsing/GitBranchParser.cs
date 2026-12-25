// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;
using System.Collections.Generic;

/// <summary>
/// Reads <c>git for-each-ref</c> emitted with <see cref="GitOutputFormats.ForEachRefFormat"/>.
/// </summary>
/// <remarks>
/// Records are newline-separated rather than NUL-separated, which is safe here and only here: git
/// forbids control characters in a reference name, so a line break can never occur inside a record.
/// </remarks>
internal static class GitBranchParser
{
	private const string RemotePrefix = "refs/remotes/";
	private const int FieldCount = 7;

	/// <summary>
	/// Parses unit-separated reference records.
	/// </summary>
	/// <param name="output">Everything git wrote to standard output.</param>
	/// <param name="localOnly">
	/// Whether to return only local branches. The remote-tracking records are still read, because an
	/// upstream is gone exactly when its reference is missing from the listing.
	/// </param>
	/// <returns>The branches, in the order git listed them.</returns>
	/// <exception cref="GitParseException">A record did not have the expected shape.</exception>
	internal static IReadOnlyList<GitBranch> Parse(string output, bool localOnly = false)
	{
		Ensure.NotNull(output);

		List<string[]> records = [];
		HashSet<string> listedRefNames = new(StringComparer.Ordinal);

		foreach (string line in output.Split('\n'))
		{
			string record = line.TrimEnd('\r');

			if (record.Length == 0)
			{
				continue;
			}

			string[] fields = record.Split(GitOutputFormats.UnitSeparator);

			if (fields.Length < FieldCount)
			{
				throw new GitParseException($"Malformed for-each-ref record: '{record}'.");
			}

			records.Add(fields);
			_ = listedRefNames.Add(fields[0]);
		}

		List<GitBranch> branches = [];

		foreach (string[] fields in records)
		{
			string fullRefName = fields[0];
			bool isRemote = fullRefName.StartsWith(RemotePrefix, StringComparison.Ordinal);

			if (isRemote && localOnly)
			{
				continue;
			}

			// refs/remotes/<remote>/HEAD is a symbolic reference naming the remote's default
			// branch, not a branch of its own, so leaving it in reports a branch called
			// "origin/HEAD" in every clone. It is recognised by %(symref) rather than by its name:
			// "release/HEAD" is a legal branch name, and its remote-tracking copy is a real branch.
			if (isRemote && fields[5].Length != 0)
			{
				continue;
			}

			branches.Add(new GitBranch
			{
				Name = GitParseValues.ToSemantic<GitBranchName>(fields[1], "branch name"),
				Sha = GitParseValues.ToSemantic<GitCommitSha>(fields[2], "branch object id"),

				// %(upstream:lstrip=2) is empty when the branch tracks nothing.
				Upstream = fields[3].Length == 0
					? null
					: GitParseValues.ToSemantic<GitBranchName>(fields[3], "upstream branch name"),

				// %(HEAD) is "*" for the checked-out branch and a single space otherwise, never an
				// empty field.
				IsCurrent = string.Equals(fields[4], "*", StringComparison.Ordinal),
				IsRemote = isRemote,

				// %(upstream) names the configured upstream's reference, which no longer exists when
				// it is missing from a listing that covers refs/heads and refs/remotes. That is the
				// same state Status() reports for the checked-out branch.
				IsUpstreamGone = fields[6].Length != 0 && !listedRefNames.Contains(fields[6]),
			});
		}

		return branches;
	}
}
