# Claude Code instructions

## One worktree per session

Several Claude Code sessions may work on this repository at the same time. So that they never step on each other, every session that changes files works in its own git worktree, on its own branch, and finishes by offering to merge into `develop`.

The **main checkout** is the first entry of `git worktree list` (`D:\Git\TitanVeiledTempest`). It always stays on `develop`, and nobody edits files there: it is only used to merge finished branches into `develop`. Never run `git switch` or `git checkout <branch>` in it.

### At the start of a session, before the first file edit or commit

1. If the session is already in a worktree of its own (the app started it in one, or `git rev-parse --git-dir` differs from `git rev-parse --git-common-dir`), use that worktree and its branch.
2. Otherwise, create a worktree from the latest `develop` and move the session into it. Name the topic after the task, in kebab-case:

   ```
   git -C D:/Git/TitanVeiledTempest worktree add .claude/worktrees/<topic> -b claude/<topic> develop
   ```

   Then call the `EnterWorktree` tool with `path` set to `D:/Git/TitanVeiledTempest/.claude/worktrees/<topic>`. (Don't use `EnterWorktree` with `name`: that branches from `origin/main`, not `develop`.)
3. From then on, run every command and make every edit inside the worktree.

Read-only sessions (questions, investigation with no edits) don't need a worktree.

### During the session

Commit only to the session's branch. Never commit directly to `develop` or `main`. Don't use bare `git stash`: the stash is shared by all worktrees.

### At the end of the session

1. Commit the work in the worktree.
2. Bring in what other sessions merged meanwhile: `git merge develop` in the worktree. If that conflicts, stop and report the conflicts to the user instead of resolving them on your own. They stay in this worktree and don't affect anyone else.
3. Ask the user whether to merge the branch into `develop`, naming the branch. Merge only on a clear yes. A session inside a worktree may not run git in the main checkout, so first leave the worktree: call `ExitWorktree` with `action: "keep"`. Then, back in the main checkout:

   ```
   git merge --no-ff claude/<topic>
   ```

   If the main checkout is not on `develop` or has uncommitted changes, stop and tell the user instead of merging.
4. After a successful merge, suggest removing the worktree and deleting the branch. Do it only on the user's yes, from the main checkout:

   ```
   git worktree remove .claude/worktrees/<topic>
   git branch -d claude/<topic>
   ```

   Always use `git branch -d`, never `-D`. Only remove the session's own worktree and branch, never ones the user or other sessions made.

A session the app started in its own worktree can't leave it with `ExitWorktree`. It does steps 1 and 2, then tells the user the branch is ready to merge. The user merges it from the main checkout (or asks another session there to). Archiving that session in the app removes its worktree, and the branch can then be deleted with `git branch -d`.

Don't push or merge into `main` unless the user asks.
