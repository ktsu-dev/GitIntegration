// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using ktsu.Semantics.Strings;

/// <summary>
/// A strongly-typed git branch name, such as <c>main</c> or <c>feature/git-v2</c>.
/// </summary>
/// <remarks>
/// <para>
/// Names git forbids, such as <c>a..b</c>, <c>x y</c> or <c>foo.lock</c>, are rejected at
/// construction. See <see cref="IsGitBranchNameAttribute"/>.
/// </para>
/// <para>
/// A leading dash is allowed. See <see cref="GitTagName"/> for why.
/// </para>
/// </remarks>
[HasNonWhitespaceContent]
[IsGitBranchName]
public sealed record GitBranchName : SemanticString<GitBranchName> { }

/// <summary>
/// A strongly-typed git remote name, such as <c>origin</c>.
/// </summary>
/// <remarks>
/// A leading dash is allowed (<c>git remote add -- -foo url</c> succeeds). See
/// <see cref="GitTagName"/> for why.
/// </remarks>
[HasNonWhitespaceContent]
public sealed record GitRemoteName : SemanticString<GitRemoteName> { }

/// <summary>
/// A strongly-typed git tag name, such as <c>v1.2.3</c>.
/// </summary>
/// <remarks>
/// <para>
/// The short name, without the <c>refs/tags/</c> prefix, matching how <see cref="GitBranchName"/>
/// carries a branch's short name.
/// </para>
/// <para>
/// Branch, remote and tag names carry no <see cref="NotAnOptionAttribute"/>. git accepts a
/// dash-leading name that arrives through <c>update-ref</c>, a push or a hosting API, and the
/// listing parsers build these types from git's own output, so rejecting one made <c>Tags()</c>,
/// <c>Branches()</c> and <c>Remotes()</c> throw for the whole repository (ktsu-dev/GitIntegration#327).
/// Every verb that takes one passes it after <c>--end-of-options</c>, or as the value of an option
/// such as <c>--branch</c>, so it cannot be read as a flag. <see cref="GitRefName"/> keeps the
/// check, because <c>checkout</c> cannot use <c>--end-of-options</c> on git 2.43 and earlier.
/// </para>
/// </remarks>
[HasNonWhitespaceContent]
public sealed record GitTagName : SemanticString<GitTagName> { }

/// <summary>
/// A strongly-typed git reference, which may be a branch, tag, SHA, or revision expression.
/// </summary>
[HasNonWhitespaceContent]
[NotAnOption]
public sealed record GitRefName : SemanticString<GitRefName> { }

/// <summary>
/// A strongly-typed git object identifier, either abbreviated or full length.
/// </summary>
/// <remarks>
/// <para>
/// Values are canonicalised to lowercase, because git emits lowercase but accepts either case as
/// input, and callers should be able to compare two SHAs for equality without normalizing first.
/// </para>
/// <para>
/// The upper bound is 64, not 40: a repository created with <c>--object-format=sha256</c> emits
/// 64-character object IDs, and rejecting those would make every parser throw against such a
/// repository.
/// </para>
/// </remarks>
[RegexMatch("^[0-9a-fA-F]{4,64}$")]
public sealed record GitCommitSha : SemanticString<GitCommitSha>
{
	/// <inheritdoc />
	protected override string MakeCanonical(string input)
	{
		Ensure.NotNull(input);
		return input.Trim().ToLowerInvariant();
	}
}
