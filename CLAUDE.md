# Claude Code instructions

## One worktree per session

Several Claude Code sessions may work on this repository at the same time. So that they never step on each other, every session that changes files works in its own git worktree, on its own branch, and finishes by offering to merge into `main`, after which its worktree and branch are removed.

The **main checkout** is the first entry of `git worktree list` (`D:\Git\TitanVeiledTempest`). It always stays on `main`, and nobody edits files there: it is only used to merge finished branches into `main` and to remove their worktrees and branches afterwards. Never run `git switch` or `git checkout <branch>` in it.

### At the start of a session, before the first file edit or commit

1. If the session is already in a worktree of its own (the app started it in one, or `git rev-parse --git-dir` differs from `git rev-parse --git-common-dir`), use that worktree and its branch.
2. Otherwise, create a worktree from the latest `main` and move the session into it. Name the topic after the task, in kebab-case:

   ```
   git -C D:/Git/TitanVeiledTempest worktree add .claude/worktrees/<topic> -b claude/<topic> main
   ```

   Then call the `EnterWorktree` tool with `path` set to `D:/Git/TitanVeiledTempest/.claude/worktrees/<topic>`. (Don't use `EnterWorktree` with `name`: that branches from the remote's `main`, not the local one.)
3. From then on, run every command and make every edit inside the worktree.

Read-only sessions (questions, investigation with no edits) don't need a worktree.

### During the session

Commit only to the session's branch. Never commit directly to `main`. Don't use bare `git stash`: the stash is shared by all worktrees.

### At the end of the session

1. Commit the work in the worktree.
2. Bring in what other sessions merged meanwhile: `git merge main` in the worktree. If that conflicts, stop and report the conflicts to the user instead of resolving them on your own. They stay in this worktree and don't affect anyone else.
3. Ask the user whether to merge the branch into `main`, naming the branch. Merge only on a clear yes. The session merges it itself, wherever its worktree came from (the app or step 2 above): it runs git in the main checkout with `git -C`, which is the one thing it may do there. First check that the main checkout is on `main` and has no uncommitted changes (`git -C D:/Git/TitanVeiledTempest status --short --branch`); if not, stop and tell the user instead of merging. Then:

   ```
   git -C D:/Git/TitanVeiledTempest merge --no-ff claude/<topic>
   ```

4. A yes to the merge is also a yes to cleaning up: once the merge succeeded, remove the session's worktree and delete its branch, so nothing of the session is left. From the worktree, detach it from the branch first (a branch checked out in a worktree can't be deleted), then delete the branch and remove the worktree through the main checkout:

   ```
   git switch --detach
   git -C D:/Git/TitanVeiledTempest branch -d claude/<topic>
   git -C D:/Git/TitanVeiledTempest worktree remove <worktree path>
   ```

   Removing the worktree is the last command of the session: the session's folder is gone after it. If Windows refuses because the folder is in use, the branch is still gone; tell the user that archiving the session in the app (or `git worktree prune` once the folder is deleted) clears the rest. A session that entered its worktree with `EnterWorktree` may instead call `ExitWorktree` with `action: "remove"` after deleting the branch.

   Always use `git branch -d`, never `-D`: it refuses a branch that is not merged. Only remove the session's own worktree and branch, never ones the user or other sessions made.

Don't push unless the user asks.

## Deploying

Building `TitanVeiledTempest.csproj` copies the mod (DLL, `About`, `GameData`) into the Stationeers mods folder, so every build is a deploy. The plugin-free version (`TitanVTV`) is separate: only `dotnet run -c Release --project Tools/VanillaPackage -- deploy` (also the last step of the default VS Code build task) deploys it, to `TitanVeiledTempestVanilla`. Whenever a change was deployed, say so plainly in the final message: that it is deployed, which build/branch it came from, and that a running game must be restarted to load it. If a change was not deployed (only committed, or the build failed), say that too.
