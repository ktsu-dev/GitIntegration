// Copyright (c) 2023-2026 ktsu-dev contributors

namespace ktsu.GitIntegration;

using System;

/// <summary>
/// Refuses a dash-leading name where git hands it on to a command of its own without
/// <c>--end-of-options</c>.
/// </summary>
/// <remarks>
/// Branch, tag and remote names may begin with a dash, because git reports such names
/// (ktsu-dev/GitIntegration#327), and <c>--end-of-options</c> keeps them operands for the verb this
/// library runs. A few verbs run another git command themselves and pass the name through with no
/// marker: <c>worktree add -b</c> runs <c>git branch &lt;name&gt; &lt;commit-ish&gt;</c>,
/// <c>pull</c> runs <c>git fetch --update-head-ok &lt;remote&gt;</c>, and
/// <c>push --recurse-submodules</c> runs <c>git push &lt;remote&gt;</c> in each submodule. There the
/// inner command reads the name as an option (a remote of <c>--upload-pack=...</c> runs a command),
/// so those verbs refuse it.
/// </remarks>
internal static class OptionGuard
{
	/// <summary>
	/// Returns <paramref name="name"/>, or throws if it begins with a dash.
	/// </summary>
	/// <param name="name">The name to check.</param>
	/// <param name="what">What the name is, for the message, such as "A pulled remote".</param>
	/// <param name="paramName">The caller's parameter name.</param>
	/// <returns><paramref name="name"/>.</returns>
	/// <exception cref="ArgumentException"><paramref name="name"/> begins with <c>-</c>.</exception>
	internal static string NotAnOption(string name, string what, string paramName)
	{
		if (name.StartsWith('-'))
		{
			throw new ArgumentException(
				$"{what} cannot be named '{name}': git passes it on to another git command, which reads a name beginning with '-' as an option.",
				paramName);
		}

		return name;
	}
}
