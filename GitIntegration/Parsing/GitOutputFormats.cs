// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

/// <summary>
/// The machine-readable output formats this library asks git for.
/// </summary>
/// <remarks>
/// Shared between the builder that requests a format and the parser that reads it, so the two
/// cannot drift apart. A builder test asserts the exact string reaches the argument vector, and a
/// parser test asserts the shape it produces, which together pin the format from both ends.
/// </remarks>
internal static class GitOutputFormats
{
	/// <summary>
	/// The ASCII unit separator, used between fields within one record.
	/// </summary>
	/// <remarks>
	/// Chosen because git forbids it in a reference name and no filesystem permits it in a path, so
	/// it can never appear inside those fields and be mistaken for a separator. A commit message,
	/// however, is free-form text and legally can contain it, and so can a commit's signature names.
	/// <see cref="LogFormat"/> therefore separates only its machine fields with it.
	/// </remarks>
	internal const char UnitSeparator = '\u001f';

	/// <summary>
	/// The <c>log</c> format: sha, tree, parents, author date, committer date, then author
	/// name/email, committer name/email, subject and body.
	/// </summary>
	/// <remarks>
	/// Used with <c>-z</c>, which NUL-terminates each commit, so a multi-line body cannot be
	/// mistaken for the start of a new record. <c>%x1f</c> is git's escape for a literal byte.
	/// <para>
	/// Only the five machine fields are separated by <see cref="UnitSeparator"/>. Names, emails and
	/// the subject are free text in which git keeps a literal 0x1F (ktsu-dev/GitIntegration#196), so
	/// they are delimited by characters that git's own ident parsing guarantees they cannot hold:
	/// git reads a name as the text before the first <c>&lt;</c> of the ident line and an email as
	/// the text up to the next <c>&gt;</c>, so <c>%an&lt;%ae&gt;</c> splits unambiguously, and
	/// <c>%s</c> joins the subject paragraph's lines with spaces, so it ends at the first newline.
	/// Everything after that newline is <c>%b</c>, which is last and may contain anything.
	/// </para>
	/// </remarks>
	internal const string LogFormat = "%H%x1f%T%x1f%P%x1f%aI%x1f%cI%x1f%an<%ae>%cn<%ce>%s%n%b";

	/// <summary>
	/// The <c>for-each-ref</c> format: full reference name, name, object id, upstream, and the
	/// current-branch marker.
	/// </summary>
	/// <remarks>
	/// The full reference name leads, and is the reason this format differs from the one sketched
	/// in the design document. A short name cannot say whether a branch is local or
	/// remote-tracking — a local branch may be called <c>origin/main</c>. The trailing
	/// <c>%(symref)</c> names the target of a symbolic reference and is empty for every other one.
	/// <c>refs/remotes/origin/HEAD</c>, present in every clone, is symbolic: it shortens to
	/// <c>origin/HEAD</c> and would otherwise be reported as a branch of that name, so the parser
	/// drops it on that field rather than on its name, because <c>release/HEAD</c> is a legal
	/// branch name and its remote-tracking copy ends the same way. <c>%1f</c> is
	/// <c>for-each-ref</c>'s own hex escape, which differs in spelling from <c>log</c>'s
	/// <c>%x1f</c> but means the same byte.
	/// <para>
	/// Names come from <c>:lstrip=2</c>, never <c>:short</c>. <c>:short</c> keeps part of the prefix
	/// whenever the shortest name would be ambiguous, so a branch and a tag both called <c>v1</c>
	/// come back as <c>heads/v1</c> and <c>tags/v1</c>, names git itself then refuses. Stripping
	/// <c>refs/heads/</c>, <c>refs/remotes/</c> or <c>refs/tags/</c> outright always yields the name
	/// the reference was created with.
	/// </para>
	/// <para>
	/// The last field, <c>%(upstream)</c>, is the upstream's full reference name, and is empty when the
	/// branch tracks nothing. The parser reports the upstream as gone when that reference is not in the
	/// same listing, which is why a listing of local branches still names <c>refs/remotes</c>.
	/// <c>%(upstream:track)</c> would say <c>gone</c> directly, but for every upstream that does exist it
	/// counts how far the branch is ahead and behind, walking history once per branch: about 700 ms
	/// rather than 3 ms for 200 diverged branches, for counts nothing here reads (#319).
	/// </para>
	/// </remarks>
	internal const string ForEachRefFormat =
		"%(refname)%1f%(refname:lstrip=2)%1f%(objectname)%1f%(upstream:lstrip=2)%1f%(HEAD)%1f%(symref)%1f%(upstream)";

	/// <summary>
	/// The <c>for-each-ref</c> format for tags: name, the reference's own object id, the
	/// object type, the dereferenced object id, and the message subject.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A separate format from <see cref="ForEachRefFormat"/> rather than a widening of it, because
	/// the two share only the name. A tag has no upstream and no current-branch marker, and a branch
	/// has no dereferenced target — a single format carrying both sets would leave half its fields
	/// empty on every record and invite a parser to guess which half it was reading.
	/// </para>
	/// <para>
	/// <c>%(objecttype)</c> is what distinguishes the two kinds of tag: <c>tag</c> for an annotated
	/// tag, whose reference points at a tag object, and <c>commit</c> for a lightweight one, whose
	/// reference points straight at the commit. <c>%(*objectname)</c> dereferences a tag object to
	/// the commit beneath it and is empty for a lightweight tag, so the commit id is the starred
	/// field when it is populated and the plain one otherwise.
	/// </para>
	/// <para>
	/// <c>%(contents:subject)</c> is the trap in this format. For an annotated tag it is the tag
	/// message's subject, which is what it looks like it means. For a lightweight tag there is no tag
	/// object to read, and git falls through to the <em>commit's</em> subject instead of leaving the
	/// field empty — so a parser that reported it verbatim would present a commit message as the
	/// tagger's words. <see cref="GitTagParser"/> gates it on the object type for that reason.
	/// Verified against git 2.43.
	/// </para>
	/// <para>
	/// The name is <c>:lstrip=2</c> rather than <c>:short</c> for the reason
	/// <see cref="ForEachRefFormat"/> gives.
	/// </para>
	/// </remarks>
	internal const string ForEachTagFormat =
		"%(refname:lstrip=2)%1f%(objectname)%1f%(objecttype)%1f%(*objectname)%1f%(contents:subject)";
}
