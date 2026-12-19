# Claude Code instructions

## Branch per session

Every Claude Code session works on its own branch and finishes by offering to merge it into `develop`.

**At the start of a session, before the first file edit or commit:**

- If the session already runs on a branch of its own (for example a worktree branch the app created, `claude/<name>`), use that branch.
- Otherwise, if the current branch is `develop`, `main` or a branch another session or the user made, create a new branch from the latest `develop`: `git switch -c claude/<short-topic> develop`. Name it after the task, in kebab-case.
- If there are uncommitted changes that are not yours, stop and ask the user before switching branches.
- Read-only sessions (questions, investigation with no edits) don't need a branch.

**During the session:** commit only to the session's branch. Never commit directly to `develop` or `main`.

**At the end of the session**, once the work is committed: ask the user whether to merge the branch into `develop`, naming the branch. Merge only on a clear yes:

```
git switch develop
git merge --no-ff claude/<short-topic>
git branch -d claude/<short-topic>
```

After a successful merge, always delete the session's branch with `git branch -d` (never `-D`). If it is checked out in a worktree, delete it once that worktree is gone, or tell the user it is left. Only delete the session's own branch, never branches the user or other sessions made.

If the merge has conflicts, stop and report them instead of resolving them on your own, and keep the branch. Don't push or merge into `main` unless the user asks.
