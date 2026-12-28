# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Build Commands

```bash
# Restore, build, and test (standard workflow)
dotnet restore
dotnet build
dotnet test

# Run a single test
dotnet test --filter "FullyQualifiedName~TestName"

# Build specific configuration
dotnet build -c Release
```

**Do not add `--nologo` to `dotnet test`.** The test project uses Microsoft Testing Platform (via
`MSTest.Sdk`), and under that platform `dotnet test --nologo` silently runs zero tests and exits
with code 5 instead of failing loudly. Always invoke plain `dotnet test`.

## Project Structure

This is a .NET library (`ktsu.GitIntegration`) with two layers: a local layer that wraps the `git`
executable found on `PATH`, and a hosting layer that talks to remote Git providers (GitHub, via
Octokit, and Azure DevOps, over a raw `HttpClient`). The solution uses:

- **ktsu.Sdk** — custom SDK providing shared build configuration
- **MSTest.Sdk** — test project SDK with Microsoft Testing Platform
- `GitIntegration` targets `net10.0;net9.0`; `GitIntegration.Test` targets `net10.0` only

### Key Files

- `GitIntegration/IGitClient.cs`, `GitIntegration/GitClient.cs` — entry point to the local layer:
  `GetVersionAsync`, `IsRepositoryAsync`, `OpenAsync`, `DiscoverAsync`, plus the repository-creating
  `Init(AbsoluteDirectoryPath)` and the two `Clone(...)` overloads.
- `GitIntegration/GitRepository.cs` — carries an optional `LocalPath` plus optional hosting
  metadata, and exposes one builder factory per read-only verb (`Status()`, `Log()`, `Diff()`,
  `Branches()`, `Remotes()`, `Tags()`, `Submodules()`, `RevParse(...)`, `RevList(...)`,
  `Divergence(...)`) and per mutating verb (`Add()`, `Commit(...)`, `CreateBranch(...)`,
  `DeleteBranch(...)`, `CreateTag(...)`, `DeleteTag(...)`, `Checkout(...)`, `AddRemote(...)`,
  `RemoveRemote(...)`, `SetRemoteUrl(...)`, `Fetch()`, `Pull()`, `Push()`, `UpdateSubmodules()`),
  the patch verbs (`Patch()`, `Apply(...)`, `Unstage(...)`), the worktree verbs (`Worktrees()`,
  `AddWorktree(...)`, `RemoveWorktree(...)`, `PruneWorktrees()`), plus `IsClonedAsync` and
  `OpenWebClient`. Both `LocalPath` and `ProcessRunner` are nullable and
  separately guarded — `RequireLocalPath()` alongside `RequireRunner()` — because a repository a
  hosting provider enumerated carries neither, and the two properties are public `init` accessors so
  a caller can supply one without the other.
- `GitIntegration/Builders/` — public verb-builder interfaces and their internal implementations:
  `GitInitBuilder`, `GitCloneBuilder`, `GitAddBuilder`, `GitCommitBuilder`,
  `GitBranchCreateBuilder`, `GitBranchDeleteBuilder`, `GitCheckoutBuilder`, `GitRemoteAddBuilder`,
  `GitRemoteRemoveBuilder`, `GitRemoteSetUrlBuilder`, `GitFetchBuilder`, `GitPullBuilder`,
  `GitPushBuilder`, the tag builders (`GitTagListBuilder`, `GitTagCreateBuilder`,
  `GitTagDeleteBuilder`), the submodule builders (`GitSubmoduleListBuilder`,
  `GitSubmoduleUpdateBuilder`), the two `rev-list` builders (`GitRevListBuilder`,
  `GitRevListDivergenceBuilder`), the patch builders (`GitPatchBuilder`, `GitApplyBuilder`,
  `GitRestoreBuilder`), and the worktree builders (`GitWorktreeListBuilder`, `GitWorktreeAddBuilder`,
  and `GitWorktreeRemoveBuilder` and `GitWorktreePruneBuilder` in `GitWorktreeWriteBuilders.cs`). `IGitVersionBuilder` and every concrete `Git*Builder` class are
  `internal` — not part of the public API surface. Only the `IGit*Builder` interfaces are public.
- `GitIntegration/Models/` — result records and enums: `GitStatus`, `GitStatusEntry`, `GitCommit`,
  `GitSignature`, `GitBranch`, `GitTag`, `GitSubmodule`, `GitRemote`, `GitDiffEntry`,
  `GitDivergence`, `GitVersion`, `GitFileState`, `GitChangeKind`, `GitUntrackedFilesMode`,
  `GitSubmoduleState`, `GitSubmoduleRecursion`, `GitSubmodulePushCheck`, `GitPullConflictKind`, `GitInitResult`,
  `GitCompleted` — the shared "unit" result for mutating verbs whose only outcome is success (C# has
  no generic `void`) — and the remote-sync models `GitRefUpdate`, `GitRefUpdateKind`,
  `GitFetchResult` (`Updates`, `DetailAvailable`, `IsUpToDate`, `HasRejections`), and `GitPushResult` (`Updates`,
  `HasRejections`), `GitWorktree`, and the patch models in `GitPatch.cs` (`GitPatch`, `GitFilePatch`,
  `GitHunk`, `GitPatchLine`).
- `GitIntegration/Execution/` — `GitOptions`, `IGitProcessRunner`, `RunCommandGitProcessRunner`,
  `GitResult<T>`, and the exception hierarchy (`GitException` → `GitExecutableNotFoundException`,
  `GitTimeoutException`, `GitParseException`, `GitCommandException` → `GitRepositoryNotFoundException`,
  `GitNothingToCommitException`, `GitFetchRejectedException`, `GitPushRejectedException`, `GitPullConflictException`,
  `GitVersionNotSupportedException`). The last is how the minimum git version (2.24, for
  `--end-of-options`) is enforced: `GitCommandBuilder.CreateExceptionAsync` probes `git --version`
  only when a failed vector carried the marker and git's diagnostic names it, so a supported git never
  runs an extra process (#164). A builder that overrides `ExecuteAsync` and throws a failure itself
  must go through `CreateExceptionAsync`, not `CreateException`, or an old git reports `unknown option`.
- `GitIntegration/Parsing/` — internal parsers turning raw git output into the `Models/` records,
  including `GitFetchParser` and `GitPushParser` for the two porcelain formats `fetch --porcelain`
  and `push --porcelain` emit, `GitTagParser`, and `GitSubmoduleParser`.
- `GitIntegration/SemanticTypes/` — the `ktsu.Semantics` wrapper types for git identifiers, including
  `GitTagName`, `GitHostRepositoryId`, and the pull-request types (`GitPullRequestNumber`,
  `GitPullRequestTitle`, `GitPullRequestAuthor`, `GitPullRequestWebURI`) added in Phase 5b. Three
  validation attributes live here: `NotAnOptionAttribute`, which stops a value being reinterpreted by
  git as a flag, `IsSinglePathSegmentAttribute`, which stops a value being reinterpreted by a URL
  or a filesystem as more than one segment, and `IsGitBranchNameAttribute`, which rejects the branch
  names `git check-ref-format --branch` forbids. The branch-name rule must never be stricter than
  git's, because the parsers build `GitBranchName` from git's own output. For the same reason
  `NotAnOptionAttribute` sits on `GitRefName` and `GitRepositoryRemotePath` but not on
  `GitBranchName`, `GitTagName` or `GitRemoteName`: git lists dash-leading branches, tags and
  remotes that arrive through `update-ref`, a push or a hosting API (#327). `--end-of-options` is
  what keeps those names operands, so a verb that takes one must pass it through `AppendOperands`
  or as an option's value. The exceptions are verbs where git runs another git command itself and
  passes the name on with no marker: `worktree add -b` (`git branch <name>`), `pull`
  (`git fetch --update-head-ok <remote>`, where a remote of `--upload-pack=...` runs a command) and
  `push --recurse-submodules` (`git push <remote>` in each submodule). `GitWorktreeAddBuilder`,
  `GitPullBuilder.FromRemote` and `GitPushBuilder.ToRemote` refuse a dash-leading name through
  `OptionGuard`; a new verb that hands a name on like this must do the same.
- `GitIntegration/GitProvider.cs` — the abstract hosting base: credential resolution
  (`TryGetCredential`, `ResolveCredential`), the internal `HttpMessageHandler? Handler` transport
  seam, and `CreatePullRequest(GitRepositoryName)`.
- `GitIntegration/GitHubProvider.cs` — the GitHub implementation, over Octokit.
- `GitIntegration/Hosting/` — `IGitHostingProvider` and `IGitPullRequestCreateBuilder` (the public
  hosting contracts), `AzureDevOpsProvider` (the Azure DevOps implementation, over a raw
  `HttpClient`), `AzureDevOpsJson.cs` (its `JsonSerializerContext` and wire-format DTOs),
  `GitPullRequestCreateBuilder` (the one shared builder implementation both providers use),
  `GitHubDeviceFlow.cs` (`GitHubDeviceFlow` and `GitHubDeviceCode`, interactive sign-in through
  GitHub's OAuth device flow), `GitHostingExceptions.cs` (the `GitHostingException` hierarchy), and
  `HostingTransport.cs` (translates transport failures into that hierarchy).
- `GitIntegration/Models/GitPullRequest.cs` — `GitPullRequest` and `GitPullRequestState`.
- `GitIntegration/ServiceCollectionExtensions.cs` — `AddGitIntegration()` DI registration. Registers
  only the local layer — see the Hosting layer section below for why the hosting layer is not
  registered.

### Dependencies

- `ktsu.RunCommand` — runs the git executable without a shell, via an argument-vector overload.
- `ktsu.Semantics.Strings`, `ktsu.Semantics.Paths` — the semantic string/path base types.
- `ktsu.Essentials`, `ktsu.Essentials.FileSystemProviders.Native` — the filesystem abstraction
  `GitCloneBuilder` uses for its advisory destination pre-check (`Directory.Exists`,
  `Directory.GetFileSystemEntries`); discovery itself needs none, since
  `git rev-parse --show-toplevel` does its own upward walk.
- `Testably.Abstractions.FileSystem.Interface` (`PrivateAssets="all"`, `VersionOverride="10.4.0"`) —
  see the KTSU0006 note below.
- `ktsu.CredentialCache` — resolves hosting-provider credentials from the host's native keyring.
- `Octokit` — GitHub API client backing `GitHubProvider`.
- `System.Text.Json` (`PrivateAssets="all"`) — `AzureDevOpsProvider` and `AzureDevOpsJson` use
  `JsonSerializer`/`JsonSerializerContext` directly to build and parse Azure DevOps's REST payloads
  by hand; see the KTSU0006 note below for why this reference needs its own careful version pin even
  though the package ships in-box.
- `Microsoft.Extensions.DependencyInjection.Abstractions` — DI registration surface.
- `Polyfill` (`PrivateAssets="all"`) — backports newer BCL APIs to the older target frameworks.

### KTSU0006 and `VersionOverride` — a constraint that will recur

`ktsu.Essentials`'s `IFileSystemProvider` is a marker interface with no members of its own; it
inherits `System.IO.Abstractions.IFileSystem` straight from
`Testably.Abstractions.FileSystem.Interface`. `GitCloneBuilder`'s destination pre-check calls
members declared on that base interface directly, which the KTSU0006 analyzer treats as direct use
of a transitively-referenced package requiring its own `PackageReference`.

That reference must carry **both** `PrivateAssets="all"` (it exists only to satisfy the analyzer,
not as part of this library's public surface) **and** a `VersionOverride` pinning it to the lowest
version any consumer could resolve — here, `10.4.0`, because `ktsu.Essentials` 2.10.7's own nuspec
pins that version. The repo-wide central-package-management version is currently the same
(`10.4.0`), but it is free to float higher, and the override keeps it from taking the compiled
reference with it. Without the override, a higher central version means the library compiles
against that higher version, but a consumer resolves whatever `ktsu.Essentials` itself pins — the
lower one. CoreCLR rolls assembly binds forward but never backward, so a compiled reference to a
higher version than what's actually present throws `FileNotFoundException` for every consumer at
runtime. This is invisible in the package's own build
and even in its nuspec; it only surfaces when something actually consumes the packed artifact.
**Verifying the nuspec is not sufficient.** Any future `PackageReference` added solely to satisfy an
analyzer needs this same treatment, not just this one.

### A second KTSU0006 mechanism: the shared framework as the lower resolver

The `Testably.Abstractions.FileSystem.Interface` case above is one way a `VersionOverride`-shaped
hazard shows up: **another package** pins a lower version than central package management floats.
Phase 5b hit a **second** mechanism with the identical outcome, and it nearly shipped.

`AzureDevOpsProvider` and `AzureDevOpsJson` call `JsonSerializer`/`JsonSerializerContext` directly,
which KTSU0006 treats the same way it treats `GitCloneBuilder`'s filesystem calls: direct use of a
transitively-available package requiring its own `PackageReference`. Adding
`<PackageReference Include="System.Text.Json" PrivateAssets="all" />` with no version pin resolved
the package's real **10.0.2** assembly on **net9.0** — overriding the net9.0 shared framework's own
9.0.x `System.Text.Json` — while `PrivateAssets="all"` correctly kept the package out of the nupkg.
A net9.0 consumer would then run on a 9.0.x shared framework carrying `System.Text.Json` 9.0.0.0,
against a compiled reference to 10.0.0.0. CoreCLR rolls binds forward but never backward:
`FileNotFoundException` for every net9.0 consumer.

**The documented check does not catch this.** "Does another package pin a lower version?" answers
*no* here — nothing else in the graph pins `System.Text.Json` at all — and reads as safe. The
resolver forcing the low bound this time was not another package; it was **the target framework's
own shared framework**, which the first mechanism's check never looks at.

The check that does catch it: read `obj/<TargetFramework>/project.assets.json` and confirm what each
target framework actually resolves for the reference's `compile` asset.

- `"compile": { "lib/net9.0/_._": {} }` (an empty placeholder) means the framework wins — the
  package contributes nothing at compile time for that target, and the reference is safe as-is.
- A real assembly path (e.g. `"lib/net9.0/System.Text.Json.dll"`) means the package is overriding
  the framework, and the reference needs a version pinned to what the **lowest-supported** framework
  ships.

This repository's fix pins `System.Text.Json` centrally, in `Directory.Packages.props`, to `9.0.13`
— confirmed via `project.assets.json`'s `compile` asset resolving to the empty `lib/net9.0/_._`
placeholder for **both** `net9.0` and `net10.0`, and confirmed a second way by inspecting the built
assemblies' own references: `bin/Debug/net9.0/ktsu.GitIntegration.dll` references `System.Text.Json`
`9.0.0.0`, `bin/Debug/net10.0/ktsu.GitIntegration.dll` references `10.0.0.0` — each exactly matching
what that target framework's own shared framework ships. No `VersionOverride` was needed here,
unlike the `Testably.Abstractions` case: nothing else in the graph pins `System.Text.Json` to a
conflicting version, so a single central `PackageVersion` below both frameworks' floor is enough.

One consequence of pinning it centrally rather than on the one project: this repo sets
`CentralPackageTransitivePinningEnabled`, so `9.0.13` now applies to any future **transitive**
dependency on `System.Text.Json` too, repo-wide. That is a note rather than a hazard, because a
package needing a higher version would fail restore loudly rather than resolve to something
unexpected. Raising the pin is then the fix, subject to the same `project.assets.json` check above.

This fix also needs `NoWarn="NU1510"`, scoped to that one `PackageReference` item. Pinning to a
version the SDK's package-pruning feature recognises as already covered by the framework makes NuGet
warn "Remove this PackageReference" — the opposite of what KTSU0006 demands. Both diagnostics are
correct from where each analyzer sits; `NoWarn="NU1510"` on the item is what lets both be satisfied
at once without a project-wide suppression.

## Architecture

**Local layer.** `GitClient` implements `IGitClient` by running everything through an
`IGitProcessRunner`. Repository discovery is delegated to `git rev-parse --show-toplevel`, which
performs the upward directory walk itself — this is why `GitClient` needs no filesystem abstraction
of its own. A bare repository has no working tree for it to print, so when git answers "this
operation must be run in a work tree" discovery falls back to `rev-parse --is-bare-repository
--absolute-git-dir`, and `IsClonedAsync`'s probe likewise accepts a bare repository's root (#263). A
non-bare repository's `.git` directory is neither. Under `safe.bareRepository=explicit` git refuses a
bare repository reached through `-C` with the same exit code as "no repository", so discovery,
`IsClonedAsync` and the `Init` probe all go through `GitProbes.ThrowIfBareRepositoryRefused` and throw
git's message rather than answer "not there" (#323). The verbs themselves still use `-C`, so a bare
repository stays unusable on such a host until they can address it with `--git-dir`. Every verb builder (`GitStatusBuilder`, `GitLogBuilder`, `GitDiffBuilder`, etc.) derives
from `GitCommandBuilder<TResult>`, which owns argument assembly, execution, and failure translation.
A builder is single-use and not thread-safe; the underlying `IGitProcessRunner` is a shared,
thread-safe singleton.

Non-obvious, load-bearing design points:

1. **Every command is scoped with `git -C <path>`, never a process working directory.**
   `ktsu.RunCommand` has no notion of a working directory, and scoping this way means a failing
   command's exact argument vector — captured on `GitCommandException.Arguments` — can be copied out
   and rerun verbatim on a command line (`git` + the arguments) to reproduce the failure exactly.

2. **Every invocation runs with `GIT_TERMINAL_PROMPT=0` and `LC_ALL=C`.** The former stops git
   blocking forever on a credential prompt that output redirection makes impossible to answer. The
   latter forces English, machine-stable output — this is the whole reason the parsers in
   `Parsing/` can safely match on fixed English phrases (e.g. `"not a git repository"`); without it,
   every message-matching decision would silently degrade on a non-English host.

3. **`Commit` runs git twice.** `git commit` itself, then `git log -1` with this library's pinned
   format, because `commit`'s own output is a human summary — `[main (root-commit) 6b93c10] first
   commit` — carrying only an abbreviated object id, with no machine-readable alternative.

4. **`Init` probes before running, so `GitInitResult.AlreadyExisted` can tell a caller whether a
   repository was already there.** `git init` is idempotent and announces the difference only in
   prose, and it silently ignores `--initial-branch` when re-initialising — the probe (a
   `rev-parse --is-bare-repository --git-dir --show-cdup` check) is the only way to know either
   fact. `--git-dir` alone is not enough: it prints an absolute path both for an ancestor
   repository and for a submodule, linked worktree or `--separate-git-dir` repository rooted at the
   target, and only the empty `--show-cdup` tells the second apart. The same probe refuses
   `Init(path).Bare()` on a working-tree root (#278): `git init --bare` there writes a second
   repository's `HEAD`, `config`, `objects/` and the rest into the working tree and exits 0, so the
   builder fails with exit code -1 before git runs. The same goes for a plain `Init` on a bare
   repository, where git would nest a new empty repository in `<bare>/.git` rather than
   re-initialize it, and for any `Init` whose target is a working copy's `.git` directory, where git
   would nest a `.git/.git` or, with `Bare()`, set `core.bare=true` on the working copy (#318).
   `Init(path).Bare()` on a bare repository is re-initialized as git does.

5. **`Clone`'s destination check is advisory.** Git enforces the same rule itself; the pre-check
   exists only so a doomed clone fails before paying its network cost, and it is deliberately racy —
   a directory can appear between the check and the clone, so git's own refusal is the authority,
   not this check.

   A clone stopped by `GitOptions.Timeout` or a cancellation is killed, so git's own clean-up never
   runs and a partial `.git` would stay behind for `IsClonedAsync()` to report as a clone. The
   builder removes it before rethrowing: the whole destination if it did not exist, only its
   contents if it existed (and, having passed the check, was empty). It never touches a destination
   that held anything, and it retries briefly because the killed process may still be exiting
   (#253). `GitCloneInterruptedTests` stalls the clone with an `uploadpack.packObjectsHook` set
   through `GIT_CONFIG_GLOBAL`, since git ignores that key in repository config and drops `-c`
   config for a local transport.

6. **`Push` makes `ExecuteAsync` and `TryExecuteAsync` mean different things.** Every other verb's
   two entry points differ only in exception-versus-result; `push` is the one place they diverge in
   more than that. A rejected push exits non-zero *and* prints a complete porcelain record of every
   reference — git got far enough to talk about them and refused some. `ExecuteAsync` stays strict
   and throws `GitPushRejectedException`, which carries the parsed `GitPushResult` so nothing is
   lost. `TryExecuteAsync` returns that same result as a value and leaves the caller to check
   `GitPushResult.HasRejections` — git ran and said exactly what happened, which is what "try"
   should surface rather than forcing a caller to catch an exception for an outcome git already
   described in full. Only a record that *is* a rejection counts: with several `pushurl`s, git can
   print the updates for the URL it reached and then exit 128 on the next, and that partial push is
   an ordinary failure from both entry points, with git's stderr kept (#162).

   `Fetch` follows the same split for a refused reference, such as a tag the remote moved: git
   exits 1, updates everything else, and reports the refusal only as a `!` porcelain record on
   standard output, with standard error empty. `ExecuteAsync` throws `GitFetchRejectedException`
   carrying the parsed `GitFetchResult`, and `TryExecuteAsync` returns it as a value to check with
   `GitFetchResult.HasRejections`. Only a result that records a rejection is treated this way; a
   failure that merely listed some updates first stays an error. Fetch's `GetDiagnostic` falls
   back to standard output when standard error is empty, so no fetch failure has a blank message.

7. **`Fetch` degrades below git 2.41 rather than parsing human output, and degrades again when
   recursing into submodules.** `fetch --porcelain` exists
   only from that version onward, so the builder probes the installed git's version before building
   the command. Below the threshold the fetch still runs and still succeeds, but
   `GitFetchResult.DetailAvailable` is false and `Updates` is empty — so an empty list is never
   mistaken for "nothing changed"; `IsUpToDate` is gated on `DetailAvailable` for exactly that
   reason, rather than trusting an empty `Updates` on its own. The probe deliberately goes through
   the *result-based* `TryExecuteAsync` rather than the throwing `ExecuteAsync`, and the same way
   regardless of which of `Fetch`'s own two entry points is running: a failed probe means the
   version genuinely could not be established, and degrading to unsupported is the truthful answer,
   not a guess — `DetailAvailable` already exists to say exactly that. A genuinely broken git still
   fails loudly moments later, at the fetch itself, in whichever entry point's own idiom.

   The version threshold is **not the only** reason detail can be unavailable, and code reading
   `DetailAvailable` must not assume it is. `RecursingSubmodules(Yes)` and `RecursingSubmodules(OnDemand)`
   are the second: git refuses `--porcelain` with a `--recurse-submodules` mode that recurses —
   `fatal: options '--porcelain' and '--recurse-submodules' cannot be used together`, verified
   against git 2.43 — so emitting both would turn every recursing fetch into a failure.
   `RecursingSubmodules(No)` is accepted alongside `--porcelain` and keeps the detail, which is what
   a caller overriding a host's `submodule.recurse=true` needs. For the two that recurse,
   `--porcelain` is dropped instead and the caller's
   request wins, since they asked to fetch submodules rather than to be itemised. This degrades
   rather than throwing, unlike the `AllRemotes`/`FromRemote` guard, because the caller asked for
   nothing contradictory: the conflict is between their request and an internal implementation
   detail. `GitFetchBuilder.IsPorcelainAvailable` is the single place both causes are combined.

8. **`Pull` returns `GitCompleted`, not a parsed result.** Everything `git pull` prints is human
   prose with no porcelain form, and this design forbids parsing that prose for every other verb —
   so `pull` does not get a special exemption either. A caller who needs to know what changed uses
   `Status()` and `Log()` afterwards, both of which are precise. A conflict is the one outcome
   that gets its own type, `GitPullConflictException`, because it leaves the repository mid-merge or
   mid-rebase, which its `Kind` (`GitPullConflictKind`) tells apart from the sequencer's "could not
   apply" on stderr, since `pull.rebase` can pick a rebase the caller never asked for —
   `CreateException` is overridden to look for `CONFLICT` on standard *output*, the same trap
   `commit` sets with "nothing to commit" on stderr-vs-stdout, and `LC_ALL=C` is what makes matching
   the literal word dependable. Every pull passes `-c rebase.backend=merge` ahead of the verb,
   because a host's `rebase.backend=apply` stops without "could not apply" and would be reported as
   a merge (#326).

9. **`checkout` is the one verb that does not use `--end-of-options`, and that is a git bug rather
   than a choice here.** git ≤ 2.43 strips the marker only when `PARSE_OPT_KEEP_DASHDASH` is unset
   (`parse-options.c`), and `checkout` sets exactly that flag because it accepts both a revision and
   a pathspec — so the marker survived into checkout's own operand list and was read as a path:
   `error: pathspec '--end-of-options' did not match any file(s) known to git`. git 2.44 changed the
   condition to `PARSE_OPT_KEEP_UNKNOWN_OPT`, which checkout does not set, so it works from there on.
   CI never caught this because the runners ship newer git than Ubuntu 24.04 LTS's stock 2.43.
   `GitCheckoutBuilder` emits a trailing `--` instead, git's own documented disambiguator for this
   verb, which works on every version and additionally guarantees the operand is read as a revision
   rather than a path — so a branch or tag whose name also matches a file resolves to the ref.
   `GitRefName`'s `NotAnOptionAttribute` remains the layer that keeps a dash-leading target out of
   the vector. Every other verb still uses `AppendOperands`, and should.

10. **One diagnostic seam, so a verb's two entry points cannot describe the same failure
    differently.** `GitCommandBuilder<TResult>.GetDiagnostic` is virtual and is read by both
    `ExecuteAsync` (through `CreateException`) and `TryExecuteAsync`. It exists because standard
    error is not where git puts a diagnostic for every verb: `commit` announces "nothing to commit"
    on standard *output*, and `pull` announces a conflict there too, leaving standard error carrying
    only fetch progress or nothing at all. Both verbs previously overrode `TryExecuteAsync` alone, so
    the same non-conflict failure reached one entry point in full and the other as
    `git exited with code N: ` with nothing after the colon. A verb that relocates its diagnostic now
    states that once, in one override, and both paths follow.

11. **`Submodules()` runs git twice, and matches the second command's output against the first's.**
    Neither command answers the whole question. `ls-files --stage -z` is plumbing: NUL-terminated, so
    a path may contain anything, with a mode field (`160000`) that says outright which entries are
    gitlinks — but it reports only what the superproject *records*. `submodule status` reports what
    is actually checked out, but it is a shell wrapper with no `-z` form, and its path is **not** the
    last field, because an optional ` (describe)` may follow it. A path containing ` (` therefore
    cannot be split out of a status line at all.

    The parser never tries. The exact set of paths is already known from `ls-files` before a status
    line is read, so each line's remainder is matched against paths already in hand and the describe
    falls out as whatever is left over. Two consequences worth keeping: the status output must **not**
    be trimmed, because the marker for a synchronised submodule is a leading space (which is why that
    invocation has its own builder rather than reusing `GitTextBuilder`, whose contract is trimmed
    output); and the separator scan starts at index 1 for the same reason.

    `GitSubmodule` carries both object ids, since the two commands genuinely disagree when a
    submodule has moved: `Sha` is the recorded gitlink, `CheckedOutSha` is what the working directory
    holds. `CheckedOutSha` is null when uninitialised, because git prints the recorded gitlink again
    on that line and reporting it verbatim would make an uninitialised submodule indistinguishable
    from a synchronised one.

    **A failed whole-repository `submodule status` falls back to one call per gitlink.** git dies with
    exit 128 on the first gitlink that has no `.gitmodules` mapping (a nested repository committed
    directly), so one stray entry would otherwise leave every submodule `Unknown`. Each per-path call
    passes the path after `--` with `--literal-pathspecs`; only the entries git still cannot describe
    stay `Unknown` (#191). The fallback runs only after the single call fails, so a healthy repository
    still costs two invocations in total.

    **The stage field is the third thing `ls-files` says, and it decides how many records a path
    gets.** A merged path carries stage `0` once; an unmerged one — a submodule both sides of a merge
    moved to divergent commits — carries no stage `0` at all and appears once per stage present, each
    naming a different commit, while `submodule status` reports that path once with a `U` marker and
    the *null object id*. Filtering on the mode alone therefore reported one submodule three times
    with three contradictory `Sha` values, each carrying forty zeroes as its `CheckedOutSha`.
    `ParseGitlinks` collapses to one entry per path — stage `0` when present, otherwise `2` ("ours")
    then `3` then `1`, since a submodule deleted on one side produces `1` and `3` with no `2` — and
    `Apply` treats an all-zero object id the way it already treats `Uninitialized`. Two details worth
    keeping: the mode filter runs *before* the stage is validated, so an unmerged blob (most of any
    real conflict) is skipped rather than held to a gitlink's expectations; and the stages are a
    closed set where a fifth throws, unlike `submodule status`'s marker characters, because
    `ls-files` is plumbing and an unexpected stage means the record was misread rather than that git
    grew a state. The all-zero test is by digit rather than against a constant, since the id is 64
    characters under `--object-format=sha256`.

    Listing does not recurse: `ls-files` enumerates only the superproject's
    index, so nested paths could only come from the wrapper. A caller recurses by composition, opening
    each submodule as its own `GitRepository`.

12. **`Log()`'s `ExcludingRemoteTrackingRefs()` emits a *closed* `--not --remotes --not`.** Three
    behaviours of git make the argument order the whole correctness question here, all verified
    against git 2.43. `--not` negates everything that follows it, so `--all` must precede it or the
    query means the opposite — and reports an empty log rather than failing, so nothing else would
    catch it. `--not` stays in effect until the next `--not`, so without the closing one a revision
    from `ForRevision` or a pathspec from `ForPath` would fall inside the negation and be excluded
    rather than selected, which quietly answers zero and looks exactly like a correct "nothing
    unpushed". And `--not` must precede every non-option argument, so the negation cannot instead be
    deferred past the operands: `git log --end-of-options HEAD --not --remotes` dies with
    `fatal: option '--not' must come before non-option arguments`.

    `--all` rather than `--branches` is load-bearing too: `--branches` covers only `refs/heads` and
    misses a detached HEAD, which is the normal state of a submodule working directory.

13. **`Diff().WithLineCounts()` switches format rather than adding a flag.** `--name-status` and
    `--numstat` are both display formats and git lets the last one win, so asking for both silently
    produces only one section. `--raw` is the form that combines, and it carries everything
    `--name-status` does. Under `-z` the two sections run together with **no delimiter**: a raw
    record begins with `:` and a numstat record with a digit or `-`, and that test is safe only
    because it is applied at record boundaries, where a path can never appear. Correlation is
    positional, because a rename is spelled differently in each section. A binary file's counts are
    `-`, which is why they are nullable — a binary change is not a zero-line change.

14. **`Status()` emits `--untracked-files` whether or not the caller chose a mode.** Git resolves the
    flag from `status.showUntrackedFiles` when a command omits it, and a host — a minimal CI image, a
    developer's `~/.gitconfig` — can set that to `no` to keep `git status` fast in a large tree. The
    same working copy would then report `IsClean == true` with untracked files sitting in it, which is
    exactly the answer a caller deciding whether a directory is safe to discard must not get. So
    `GitStatusBuilder.DefaultUntrackedFiles` (git's own documented default, `normal`) is pinned into
    the argument vector alongside the `--no-pager`, `core.quotepath=false` and `color.ui=false` that
    `GitCommandBuilder.BuildArguments` already pins — same reasoning, and this was the one verb still
    leaving a host-configurable default unspecified. `WithUntrackedFiles(...)` replaces the default
    rather than joining it, so the vector never carries two `--untracked-files` values.
    `Status()` and `Diff()` likewise pin `--ignore-submodules=none`: a host's
    `diff.ignoreSubmodules=all` would otherwise hide a submodule's new commits and untracked files,
    and `Status()` would report clean over unpushed submodule work (#190). `Patch()` pins
    `--ignore-submodules=dirty`, which overrides the host the same way but leaves out a submodule
    that is only dirty: its `-dirty` gitlink hunk stages nothing, and `git apply` still exits 0 (#173).
    `Commit().StageTrackedFiles()`
    has no such flag, so it passes `-c diff.ignoreSubmodules=none` ahead of `commit --all` instead (#290).
    `Checkout()` pins `--no-recurse-submodules` unless `RecursingSubmodules()` was called: checkout
    honours a host's `submodule.recurse=true`, which would otherwise make `Force()` discard uncommitted
    work inside a submodule the caller never asked to touch (#285).
    `Status()` also passes `-c status.renames=true` ahead of `status`: a host's `status.renames` (or
    `diff.renames`) of `false` split a staged move into a delete plus an add with no `OriginalPath`,
    and `copies` reported an added file as `Copied`. `--find-renames` is not enough, because status
    still honours `copies` with it (#156).

15. **`Log()` passes `--no-show-signature`.** With `log.showSignature=true`, which is common among
    people who sign commits, git prints each signed commit's verification to standard output ahead
    of the record even under a custom `--format`, and the parser reads it as part of the commit id.
    `Commit()` reuses the `Log()` vector for its read-back, so without the flag a signed commit that
    git did make is reported to the caller as a failure, and a retry makes a duplicate.

16. **`Commit()` passes `--cleanup=whitespace`.** With `commit.cleanup=strip` (or `scissors`) in the
    host's config, git treats every `#`-leading line of a `--message` as a comment and drops it, so
    `#123 fixed the crash` silently vanishes from the body, and a `#42: fix login` subject aborts the
    commit as empty. `whitespace` is git's own default for a message that never opens an editor, so
    the stored message on an unconfigured host is unchanged.

17. **`Log()` passes `--encoding=UTF-8`, and `Commit()` passes `-c i18n.commitEncoding=UTF-8`.**
    The library writes argv and decodes standard output as UTF-8. With `i18n.logOutputEncoding` (or
    `i18n.commitEncoding`, which it defaults to) set to another charset, git re-encodes names and
    messages into it, and `Log()` and `Commit()`'s read-back report `Jos�`. With
    `i18n.commitEncoding` set, git records the UTF-8 argv bytes under that charset's `encoding`
    header, which is mojibake in history that only a rewrite can undo (#246).

**Hosting layer.** `GitProvider` is an abstract base with two implementations: `GitHubProvider` over
Octokit, and `AzureDevOpsProvider` over a raw `HttpClient` — Azure DevOps has no client library this
library uses (see the dependency note below). Both go through the same shape: every request-issuing
method resolves a credential via `TryGetCredential`/`ResolveCredential`, which reads a `Credential`
from `ktsu.CredentialCache` keyed by `PersonaGUID`, and every request goes through the provider's own
`HttpClient`-based transport — the two providers differ in how they build it, which the next point
covers.

**`IsAuthenticated` answers "would a request carry a credential", not "does the cache hold an
entry".** A resolved `CredentialWithNothing` is an entry that means "proceed unauthenticated", and a
subtype `ResolveCredential` does not recognise is one no request can ever carry. Both report `false`.
The unrecognised case is *reported* rather than thrown, because a property getter that throws makes a
plain `if (provider.IsAuthenticated)` a hazard, and CA1065 rightly objects. Both it and
`ResolveCredential` go through one private `ResolveRecognizedCredential`, whose only difference is
that it returns `null` for an unrecognised subtype where `ResolveCredential` throws — so the two
answers cannot drift apart as `Credential` subtypes are added.

**One shared `SocketsHttpHandler` per provider type, and a short-lived client or adapter per call.**
A handler owns a connection pool, so building and disposing one per call tears the pool down each
time and leaves its sockets in `TIME_WAIT` — the same socket-exhaustion antipattern as never
disposing anything, approached from the other side. `GitProvider.CreateDefaultHandler` builds both
instances so their settings cannot drift, and sets `PooledConnectionLifetime` (two minutes, matching
`IHttpClientFactory`) so a process-lifetime handler does not go on using a host's original address
after DNS moves it. Neither shared handler is ever disposed, and neither provider is `IDisposable`.

Each provider declares its own handler through `GitProvider`'s `private protected abstract
DefaultHandler`, rather than inheriting one static field from the base. That field used to exist, and
was equivalent to per-provider only by accident: `AzureDevOpsProvider` was its sole user because
`GitHubProvider` already had its own, so adding a third provider would have silently enrolled it in
Azure DevOps's connection pool with nothing in the code to notice. The abstract member makes the
compiler ask.

The two providers express "this transport is not mine to dispose" differently, and that asymmetry is
forced, not accidental. `GitProvider.CreateHttpClient` passes `disposeHandler: false` to
`HttpClient`'s own constructor. `GitHubProvider` cannot: Octokit's `HttpClientAdapter` disposes
whatever its factory produced and offers no equivalent flag, so it wraps in `NonOwningHandler`
instead. Wrapping on both sides was tried and rejected — CA2000 cannot see that `HttpClient` takes
ownership of a handler passed to it, so the uniform version needs a suppression, and this repository
allows none.

**One transport seam fakes both providers.** `GitProvider`'s `internal HttpMessageHandler? Handler`
init property is the only test seam this layer has. `AzureDevOpsProvider` uses it directly, building
an `HttpClient` over it. `GitHubProvider` hands the *same* handler to Octokit through
`HttpClientAdapter` (Octokit's own transport abstraction), so a test never has to fake two different
transports for two different vendor SDKs — one `FakeHttpMessageHandler` covers both providers'
tests.

**`GetPullRequestsAsync` returns open pull requests only, requested explicitly of each host.** Both
GitHub and Azure DevOps happen to default to open/active when a caller sends no filter, but
`IGitHostingProvider`'s contract is defined by this library, not by restating whatever a vendor
happens to default to today — GitHub gets `PullRequestRequest { State = ItemStateFilter.Open }`,
Azure DevOps gets `searchCriteria.status=active` on the query string, both sent unconditionally.

**Azure DevOps pull request listing pages; repository enumeration does not.**
`GET .../pullrequests` documents `$top`/`$skip` and no continuation-token header, so a short page is
the only end-of-results signal there is, and `$top` has to be sent on the first page too — without
it, a short page could equally mean the service applied its own default, and the provider could not
tell a last page from a truncated one. `GetPullRequestsAsync` therefore loops until a page comes back
holding fewer than `PullRequestPageSize` entries, advancing `$skip` by what actually arrived rather
than by the size asked for. `GET .../repositories` documents no pagination at all and issues exactly
one request. Octokit pages GitHub's listing itself, so both providers answer the same question the
same way under one interface.

**A plain 403 maps to `GitHostingAuthenticationException` on both hosts, and GitHub needs an explicit
arm to get there.** Octokit's `AuthorizationException` derives from `ApiException`, *not* from
`ForbiddenException` — verified by reflection against the Octokit 14 assembly, not assumed. Without
its own `ForbiddenException` arm, GitHub's most common auth failure ("resource not accessible by
personal access token") falls through to `GitHostingRequestException` while Azure DevOps maps the
same 403 to `GitHostingAuthenticationException`. `RateLimitExceededException`,
`SecondaryRateLimitExceededException`, and `AbuseException` all derive from `ForbiddenException`, so
**arm order is load-bearing**: the three specific ones must precede it. Only `AbuseException` carries
a relative delay (`RetryAfterSeconds`) rather than an absolute instant, so it is anchored to
`DateTimeOffset.UtcNow`. `SecondaryRateLimitExceededException` has no reset property of its own, so
its reset time is read the same way as the bare-429 arm below.

**A bare `429` needs a fourth arm, matched on status rather than on type.** Octokit has no dedicated
exception for it: a `429` surfaces as a plain `ApiException`, so it reached
`GitHostingRequestException` while Azure DevOps mapped the same status to
`GitHostingRateLimitException` — the same divergence as the 403, at the other rate-limit status.
The arm sits *below* the three `ForbiddenException`-derived ones, because a type test is the more
specific claim and a 429 carried by one of those subtypes should still be answered by its own arm.
Its reset time comes from the response's `Retry-After` header, read case-insensitively rather than by
key: HTTP header names are case-insensitive and Octokit's header dictionary compares ordinally, so a
keyed lookup would work only because `HttpResponseMessage` happens to canonicalise this header's
casing. A `Retry-After` carrying an HTTP date rather than seconds is not used, since an unset
`ResetsAt` is better than an invented one. Without a usable `Retry-After`, a response reporting its
quota spent (`X-RateLimit-Remaining: 0`) gives `X-RateLimit-Reset`, GitHub's documented fallback, read
case-insensitively and range-checked as Azure DevOps reads it. That is how a primary limit answered
with a `429` arrives, because Octokit builds `RateLimitExceededException` only for a `403`. With
neither header usable, `ResetsAt` is `null`.

**A repository from a hosting provider carries no `LocalPath`, and how it is addressed is the
provider's own decision.** `GitRepository.LocalPath` is nullable because a repository a provider enumerated has never been
cloned. Both providers used to invent one under `Environment.CurrentDirectory`, which made the same
remote repository yield a different record depending on when it was enumerated, and which forced a
containment guard to exist purely to keep a name from a remote response from escaping that
directory. That guard is gone with the reason for it, and `IGitClient.Clone(GitRepository)` now
reports a missing `LocalPath` rather than resurrecting the invented default — where a working copy
goes is the caller's decision.

`GitRepository.HostRepositoryId` carries what a host documents its own API in terms of — and the two
hosts disagree about what that is, which is why the preference is `GitProvider`'s
`private protected abstract bool PrefersHostRepositoryId` rather than one shared answer. Microsoft's
reference types Azure DevOps's `{repositoryId}` path parameter as `string (uuid)` and draws an
explicit id-or-name distinction for the sibling `project` parameter while withholding it here, so
substituting a name there is unconfirmed against the documented schema rather than sanctioned by it:
`AzureDevOpsProvider` prefers the id. GitHub's `{repo}` slot in `/repos/{owner}/{repo}` takes a
repository **name** only — its id-addressed form is the separate `/repositories/{id}` route — so
`GitHubProvider` prefers the name. A single shared preference for the id used to be applied to both,
which put GitHub's numeric id in a slot that only accepts a name and made
`GetPullRequestsAsync(GitRepository)` and `CreatePullRequest(GitRepository)` answer `404` on GitHub
for a repository just enumerated from the same provider — the overload `IGitHostingProvider`
documents as the one to prefer.

The preference only decides which form wins when a `GitRepository` carries both. Which form was
chosen travels with it, on the internal `GitRepositoryAddress` record struct both internal cores now
take, so a repository carrying only an id is still addressed correctly on GitHub — through Octokit's
`long repositoryId` overloads, which build the id-addressed route — rather than by dropping an id
into the name slot. A bare string could not carry that distinction and a provider cannot recover it
from the value's shape, since a repository may legitimately be *named* a number.
`AzureDevOpsProvider` has one slot for both forms and ignores the discriminator entirely. The
`GitRepositoryName`-taking overloads still pass a name, since that is all they are given, and both
overloads still route through one internal core, so the choice lives in exactly one place and the
two cannot answer the same question differently.

`FakeHttpMessageHandler.RespondToPath` exists because of this bug: the test that should have caught
it asserted the wrong URL against a handler that returned `[]` for every path, so the whole method
ran its success path around a request GitHub would have refused. A path-scoped response answers an
unexpected path with `404`, the way the host does, which makes a wrong route fail rather than pass
quietly. Prefer it over plain `Respond` for anything whose route is part of what the test claims.

**A field a host reported goes through `GitProvider.ToHostValue`, never through `As<T>()` directly.**
The hosting counterpart to `GitParseValues.ToSemantic`, and it exists for the same reason: a value
arriving from outside is data to be validated, not an argument a caller got wrong. `GitRepositoryName`
is validated as a single path segment (`IsSinglePathSegmentAttribute`), so a host reporting `/` or
`..` produces a value the semantic type refuses — and calling `As<T>()` on a response directly would
throw `ArgumentException` out of a public hosting method, whose documented failure surface is the
`GitHostingException` hierarchy. An omitted optional field stays null; only a field the host did
report and this library cannot represent is raised.

Both providers' pull-request mappers violated this for every field when the pull-request path was
first added, and the
`?? string.Empty` fallbacks they used made it worse rather than softer: `GitPullRequestTitle` and
`GitBranchName` both carry `HasNonWhitespaceContent`, so the fallback turned "the host omitted this"
into a *guaranteed* `ArgumentException` on data `AzureDevOpsPullRequest.Title` itself declares
optional — a null title, or a service-principal `IdentityRef` whose `uniqueName` is empty. Octokit's
side is the same shape for a different reason: its model types are mutable classes with unannotated
`string` members deserialized straight from the response, so a field GitHub omits arrives null
however non-nullable the property looks, and `PullRequest.Head`/`.Base` are dereferenced
conditionally for that reason.

**`GitPullRequest.Number`, `Title`, `SourceBranch` and `TargetBranch` stay `required`; a host that
omits one raises `GitHostingRequestException`.** The alternative — relaxing them to nullable for the
omitted-field case — was considered and rejected. Both hosts document all four as part of what a
pull request *is*, and neither has been observed to omit one; Azure DevOps's DTO declares them
`string?` only because it mirrors the wire shape defensively. Making them nullable would push a null
check onto every caller for a case no host produces, and would turn a host contract violation into a
half-populated record that reads as valid. `GitProvider.ToRequiredHostValue` is the wrapper that
keeps the distinction: `ToHostValue` for the genuinely optional fields (`Author`, `WebURI`, and
every `GitRepository` field), `ToRequiredHostValue` for these four.

**Azure DevOps pull request operations require `Project`; repository enumeration does not.** Azure
DevOps nests repositories under a project — GitHub has no equivalent — so
`AzureDevOpsProvider.Project` is optional: unset, `GetRepositoriesAsync` enumerates the whole
organisation; set, it scopes to that project. Pull requests have no project-less endpoint at all, so
`GetPullRequestsAsync` and pull-request creation both throw `InvalidOperationException` immediately
when `Project` is null, rather than guessing a project by re-enumerating and matching repository
names (rejected: an extra call, and ambiguous whenever two projects share a repository name).

**GitHub's `GetRepositoriesAsync` routes by owner type, and only two routes reveal private
repositories.** No single GitHub endpoint both honours `Owner` and reveals private repositories,
so `GitHubProvider` reads the owner's type from `GET /users/{login}` (not from
`GET /orgs/{login}/repos` answering `404`, which an SSO-enforcing organisation or a token without
`read:org` also produces) and picks a route: an organisation goes to `GET /orgs/{org}/repos`; a
user who is the credential's own account (confirmed by `GET /user`) goes to `GET /user/repos`; any
other user, or a GitHub App installation token whose `GET /user` answers `403`, falls back to the
public-only `GET /users/{login}/repos`. An unauthenticated provider skips both probes and calls the
public route directly, since every route gives the same public answer without a credential.
`GET /user/repos` must never be reached without that ownership check: it always describes the
token's own repositories, so using it for another owner would silently stop honouring `Owner`.
Azure DevOps's enumeration returns everything the supplied token can see, so the two
implementations of `IGitHostingProvider.GetRepositoriesAsync` still differ for a user owner who is
not the credential's own account. `GitIntegration.Test/Hosting/GitHubProviderTests.cs` pins each route.

**A success status code is not a promise the body is JSON.** A proxy interstitial, a captive portal,
or a single sign-on redirect page all arrive as HTML under a `200`. `AzureDevOpsProvider`'s three
success-path deserializations go through `DeserializeSuccessBody`, which turns a `JsonException` into
a `GitHostingRequestException` carrying the status and the original body — a public method whose
documented failure surface is the `GitHostingException` hierarchy must not leak
`System.Text.Json.JsonException`. Failure bodies already had this covered by `ExtractMessage`, which
treats an unparsable body as the message itself. Octokit wraps its own deserialization failures in
`ApiException`, so GitHub needs no equivalent.

**A request that never got an answer is a `GitHostingRequestException` too.** `HttpClient` reports
a DNS, TLS, proxy or connection failure as `HttpRequestException`, and its own timeout as a
`TaskCanceledException` while the caller's token is untouched, and Octokit wraps neither in
`ApiException`. Every `SendAsync` in `AzureDevOpsProvider` and `GitHubDeviceFlow` goes through
`HostingTransport.SendAsync`, and `GitHubProvider`'s three Octokit calls catch
`HostingTransport.IsTransportFailure`, so both become a `GitHostingRequestException` with the
transport exception as `InnerException`. Cancellation through the caller's own token still surfaces
as `OperationCanceledException` (#155). `Hosting/HostingTransportFailureTests.cs` covers each call.

**This layer has no integration tier.** Every other tier in this repository that talks to a real
external system (git itself) has one; the hosting layer does not, because hitting real GitHub and
real Azure DevOps needs credentials and network access CI does not have. Its tests — including the
captured-fixture tests — verify this layer's client code against *this project's understanding* of
each API's documented contract, not against the APIs themselves. Fixtures captured from real
responses (see `docs/superpowers/research/2026-08-21-azure-devops-rest-findings.md`) narrow the gap
between "matches our understanding" and "matches reality," but they do not close it: a fixture is a
snapshot, and a vendor can change undocumented behaviour a snapshot never captured. Treat every test
in `GitIntegration.Test/Hosting/` as handler-level verification, never as end-to-end assurance that
either host still behaves this way.

**No DI registration for the hosting layer, and that is deliberate — see
`ServiceCollectionExtensions`'s remarks.** Neither `GitHubProvider` nor `AzureDevOpsProvider` has a
constructor dependency a container could supply: `Owner` is a caller-supplied value with no
sensible default, credential resolution goes through the process-wide `CredentialCache.Instance`
rather than an injected service, and each provider builds its own `HttpClient`. A registered factory
would only wrap `new GitHubProvider { Owner = owner }` — no wiring, no value — so construct a
provider directly instead:

```csharp
GitHubProvider github = new() { Owner = "ktsu-dev".As<GitProviderOwner>() };
AzureDevOpsProvider azure = new() { Owner = "my-org".As<GitProviderOwner>(), Project = "my-project".As<AzureDevOpsProjectName>() };
```

Azure DevOps hosting support does **not** use `Microsoft.TeamFoundationServer.Client` or the other
official TFS/Azure DevOps client package — both were deliberately left off. They pull
`System.Data.SqlClient` (a package with a known high-severity advisory, GHSA-98g6-xh36-x2p7) into
the published package as a direct transitive dependency. `AzureDevOpsProvider` instead builds and
parses every request by hand against Azure DevOps's REST API (`api-version=7.1`), over the same raw
`HttpClient` seam `GitProvider` already provides — the package concern is resolved by not needing
the package, not by working around it.

**Deliberately out of scope for the hosting layer:** merging or completing a pull request, comments,
reviews, repository creation, and webhooks — none of these are implemented, and none should be
documented as present. Deliberately out of scope for the local layer, even later: `commit --amend`,
`add --force`, and `switch` (see `IGitCheckoutBuilder`'s remarks for why `checkout` was chosen
instead).

Submodule support **is** in scope and is implemented — `Submodules()`, `UpdateSubmodules()`, and
`--recurse-submodules` on the verbs that accept it. It used to be on the list above, which
contradicted the v2 design doc's own "deferred to a later version"; that discrepancy is resolved,
and the design doc carries a dated amendment saying so. `git submodule add` is not wrapped: the
verbs exist to inspect and update submodules, not to create them. Still out of scope from the design
doc's non-goals, and genuinely so: `merge`, `rebase`, `bisect`, `stash`.

Worktree support **is** in scope and is implemented: `Worktrees()`, `AddWorktree(...)`,
`RemoveWorktree(...)` and `PruneWorktrees()`. It used to be on the list above; the worktrees and
GitHub auth design (`docs/superpowers/specs/2026-09-21-worktrees-and-github-auth-design.md`) brought
it in.

`AddWorktree(...).CheckingOut(branch)` probes before it runs `worktree add`, because git checks out a
name that is neither a local branch nor a branch on exactly one remote (`origin/main`, a tag, an
abbreviated id) as a detached `HEAD` and exits 0. The probe is one `for-each-ref` for
`refs/heads/<name>` and `refs/remotes/*/<name>`, plus `git remote` only when a remote-tracking ref
matched, since a remote's name may contain a slash. Any other name is refused with exit code -1 and
no worktree is created (#249). If the probe itself fails, `worktree add` runs and reports git's own
error.

## Testing

Uses MSTest via `MSTest.Sdk`. Two fakes drive the builder and client tests without invoking a real
git binary:

- `Fakes/RecordingGitProcessRunner.cs` — captures the argument vector(s) passed to it, for asserting
  exactly what a builder sends to git.
- `Fakes/ScriptedGitProcessRunner.cs` — returns pre-scripted output/exit codes per call, for testing
  parsing and multi-invocation flows (e.g. `GitClient.DiscoverAsync` running `rev-parse` then
  `remote get-url origin`).

`GitRepositoryMetadataTests.TestPaths` provides a cross-platform `AbsoluteDirectoryPath` root used
across the builder and repository tests.

A third, slower tier lives under `GitIntegration.Test/Integration/` (e.g. `GitRoundTripTests`,
`GitRemoteSyncTests`), marked `[TestCategory("Integration")]`. These run a real git binary against
a throwaway repository per test rather than a fake runner, and self-skip with
`Assert.Inconclusive` when git is not found on `PATH`, so a contributor who has not installed git
still sees a green suite instead of a wall of failures. `GitRemoteSyncTests` exercises `fetch`,
`pull`, and `push` against a bare repository on the local filesystem standing in for a remote —
real push negotiation and real rejection behaviour with no network and no credentials, which is
what would otherwise make these tests flaky or unrunnable in CI. Run this tier alone with:

```bash
dotnet test --filter "TestCategory=Integration"
```

Self-skipping is right for a contributor and wrong for CI, where a runner missing git would report
success having exercised nothing. Setting `KTSU_GIT_INTEGRATION_TESTS_REQUIRED` reverses the
behaviour and makes an absent git a hard failure:

```bash
KTSU_GIT_INTEGRATION_TESTS_REQUIRED=1 dotnet test --filter "TestCategory=Integration"
```

Any value other than empty, `0`, or `false` counts as set.

### A green Windows run does not mean the POSIX runners will pass

Git for Windows ships a **system-level** config at `C:/Program Files/Git/etc/gitconfig` that stock
Linux and macOS git do not have — it sets `pull.rebase=false`, among other things. An integration
test that depends on such a default passes on Windows and fails on both POSIX runners. This has
already happened once: `git pull` refuses divergent branches outright unless a reconciliation
strategy is configured, so the conflicting-pull test merged on Windows and died with
`fatal: Need to specify how to reconcile divergent branches` everywhere else.

`GIT_CONFIG_NOSYSTEM=1` makes git ignore that system file, which reproduces the POSIX environment
closely enough to catch this class of bug from Windows before pushing:

```bash
KTSU_GIT_INTEGRATION_TESTS_REQUIRED=1 GIT_CONFIG_NOSYSTEM=1 dotnet test --filter "TestCategory=Integration"
```

The durable fix is for each test to pin whatever host config it depends on into the throwaway
repository itself, the way `GitRemoteSyncTests.CreateWorkingCopyAsync` pins `user.name`,
`user.email`, `commit.gpgsign`, and `pull.rebase`.

### If you mutation-check a fix, mutate by substitution, never by deletion

Breaking the production code to confirm a test fails is the only way to know a test is load-bearing,
and this repository's hosting tests were verified that way. The hazard is the revert, not the
mutation: a harness that removes a line reverts by replacing the empty string, which matches
everywhere and nowhere, so a guard on "exactly one occurrence" fails and the revert silently does
nothing. That already happened here once and left three `GitHubProvider.Translate` arms deleted. It
was caught only because the next build failed with `IDE0051: ToResetTime is unused`.

Two rules follow. **Express every mutation as a substitution**, so the revert has a real anchor to
match. **Re-verify the tree after each mutation run** rather than trusting the revert reported
success, especially when its output is being filtered or suppressed.

Some fixes cannot be mutation-checked at all, and that is a property of the code rather than a gap in
the test: removing an arm that is a member's only caller fails the build before any test can fail.
Substituting the arm's *result* instead of deleting the arm is usually the way through.

**Remember:** plain `dotnet test`, never `dotnet test --nologo` — see Build Commands above.

## CI/CD

Two workflows, deliberately separate:

- **`.github/workflows/dotnet.yml`** is **synced from a shared ktsu-dev template** — its history is
  a run of `Sync .github\workflows\dotnet.yml` commits. Editing it here is pointless: the next sync
  overwrites the change. It runs on `windows-latest` only and owns versioning, SonarCloud, releases,
  and NuGet publishing.
- **`.github/workflows/cross-platform-tests.yml`** is repo-local and not templated. It builds and
  tests on `ubuntu-latest` and `macos-latest` with `KTSU_GIT_INTEGRATION_TESTS_REQUIRED=1`, so the
  POSIX path is actually exercised. It releases nothing — duplicating the release steps per platform
  would publish more than once.

If a change belongs in the shared pipeline, it goes upstream to the template, not into this repo's
copy of `dotnet.yml`.

Version increments are controlled by commit message tags: `[major]`, `[minor]`, `[patch]`, `[pre]`.

## Code Quality

Do not add global suppressions for warnings. Use explicit suppression attributes with justifications
when needed, with preprocessor defines only as fallback. Make the smallest, most targeted
suppressions possible.

This repository currently has **zero** `[SuppressMessage]` attributes anywhere in `GitIntegration/`.
That is deliberate, not incidental — every analyzer complaint encountered so far has been fixable
by changing the code rather than suppressing the warning. Reach for a suppression only after
confirming the complaint genuinely cannot be addressed by a code change, and keep that bar high.

## Code Style

- `.cs` files use **LF** line endings, not the CRLF that is the general ktsu convention. The repo's
  `.gitattributes` sets `* text=auto eol=lf` for all text files, which overrides `core.autocrlf` so
  the working tree is byte-identical across Windows, Linux, and macOS.
- Tabs for indentation.
- File-scoped namespaces (`namespace ktsu.GitIntegration;`).
- `using` directives go **inside** the namespace, after the namespace declaration — see any file
  under `GitIntegration/` for the pattern.
