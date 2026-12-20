## v4.4.0 (minor)

Changes since v4.3.0:

- Add RemoveWorktree().IncludingLocked() to remove a locked worktree [minor] (Claude)
- Clear inherited pathspec and quarantine variables before running git [patch] (Claude)
- Refuse a dash-leading remote in Pull and Push, which git hands on unmarked (Claude)
- List and remove dash-leading tag, branch and remote names [patch] (Claude)
- [patch] Fail Unstage for a path neither the index nor HEAD knows (Claude)
- [patch] Report a deleted repository directory as GitRepositoryNotFoundException (Claude)
- Report a push that updated one pushurl and failed another as a failure [patch] (Claude)
- [patch] Report a bare repository refused by safe.bareRepository instead of none (Claude)
- [patch] Pin the merge rebase backend so a conflicting pull reports a rebase (Claude)
- Report an unreachable or timed-out host as GitHostingRequestException [patch] (Claude)
- Report a staged move as a rename whatever the host's status.renames [patch] (Claude)
- Report paths with \<, \> or | and paths over 256 characters on POSIX [patch] (Claude)
- ci: call the shared Update SDKs workflow instead of the inline script (#325) (matt-edmondson)

