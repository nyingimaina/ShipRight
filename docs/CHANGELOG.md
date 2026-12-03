# Changelog

ShipRight releases, newest first. The production runbook lives in `docs/runbooks/production.md`.

## 4.15.2 — a file picker that can accept a file

The cloud app can only see its own filesystem. Picking `C:\Users\…\002_sync.sql` there found nothing, and the SQL
runner went on to watch an operation that was never created — which looked like a timeout.

- the shared file picker now offers **Upload** wherever it browses the app's own filesystem: the file is written into
  the folder being viewed and selected immediately, so it flows into the SQL runner, Dockerfile pickers and every
  other caller
- the upload takes only the last segment of a name, refuses a folder that does not exist, a path that climbs out, an
  empty name and anything over 64 MB
- it is hidden for directory-only picks and for SSH browsing, where the file would land in the wrong place

## 4.15.1 — upload the script the same way SSH reaches the server

Running a `.sql` file against a tailnet server timed out before a single statement ran, with
`Connection failed to establish within 30000 milliseconds`. The upload resolved its route from the
project's embedded copy of the server, which predates the tailnet assignment, so it dialled the
`100.x` address directly — an address the app container cannot reach. SSH commands were unaffected
because they resolve the host through the server store.

- SFTP now resolves the host through the server store first, exactly like SSH, and only falls back
  to the copy's own tailnet id when the store has no record for the host
- a failed upload says `The script could not be uploaded to <host>: <reason>`, so a transport
  timeout is no longer mistaken for a SQL error; backup restores share the same message

## 4.15.0 — one place for each job

Navigation was six destinations that mixed verbs and nouns, with the same job in two or three places. This release
settles the structure and folds in the fixes that had been shipping one at a time.

**Navigation.** Six destinations, each owning one question:

| Destination | Children | Question it answers |
|---|---|---|
| Projects | — | What am I building? |
| Servers | — | What is it running on? |
| Deploy | Pipelines · Watch Branch · History · Bootstrap | How does code get built and released? |
| Operate | Monitoring · Terminal · Backups · Databases | What is happening now, and how do I fix it? |
| Workspace | Team · Tailscale · Resources | Who and what do I share? |
| Settings | Preferences · AI · Utilities (desktop only) | How is ShipRight itself set up? |

AI, shared resources and the Windows utilities are no longer top-level entries; they are settings or shared assets.
The menu is a data model (`front-end/src/modules/AppShell/menu.tsx`) with tests, so this cannot drift silently.

**One backups list.** The Database tab showed backups twice: inside *Backup & Restore* and again below every sub-tab,
burying the SQL script runner. The project's full backups panel (back up now, policy, schedule, history, files) now
lives only inside *Backup & Restore*.

**A project that builds on its server can be saved.** Validation demanded a local `.git` checkout and a WSL directory,
which a server-side project does not have, so saving failed with `No .git directory found at '{ProjectRoot}'` and
`WSL working directory is required`. Cloud no longer asks for either; a path still holding `{ProjectRoot}` means
"no checkout on this machine".

**Deleted projects stop reserving names.** `GetByNameAsync` ignored the soft-delete flag and the company, so a deleted
project blocked its name and forced imports to be renamed to "(imported)".

**The shell no longer serves yesterday's build.** The service worker's cache name follows the release, hashed bundles
are left to the browser cache, a truncated cached file is discarded instead of replayed, and a corner banner offers a
reload when `/version.json` proves the server is ahead.

**A dry run shows what it did.** Dry-run diagnostics said "No network operations were recorded" right after five SSH
commands; the trace is now attached, and the plan says the server resolves the commit instead of printing
`git checkout --detach '0000000'`.

**Fast Deploy owns deploying.** Once a project's Fast Deploy is configured, the legacy Deploy tab steps aside and an
open tab is moved somewhere valid.

## 4.14.10 — honest dry-run diagnostics

Dry runs attach the network trace, `{ProjectRoot}` paths are skipped by the local guard, and the plan no longer shows a
fake checkout commit.

## 4.14.9 — service worker hotfix

Release-scoped shell cache, no worker caching of hashed bundles, completeness check on cached shell files, and a
reload banner when the server is ahead. See `docs/runbooks/production.md` for the evidence.

## 4.14.8 — production cutover

Deployed to production from 4.12.3: migrations 0001–0008, Fast Deploy, Tailscale SSH approval flow, per-company AI
keys, and network diagnostics on every deploy.
