# Production promotion — ShipRight 4.14.8

Target: `https://shipright.jaribio.biz` (`3.19.189.245`)
Prepared: 2026-12-02

## 4.35.0 - signed desktop self-update; ZestFileUpload contrast

Result - deployed 2026-12-27 10:12 UTC as `r69-f31f298` (commit `f31f298`). Includes `publish-release.ps1`'s final
message fix (`f31f298`); the feature commit is `6866eef`.

| Item | Value |
|---|---|
| Public health | `4.35.0` / `4.35.0`, `Cloud`, healthy (`startedAt` 10:10:34Z) |
| `version.json` | `4.35.0` |
| Container | `shipright/app:r69-f31f298`; previous `r68-c5d9653` |
| Migrations / data | unchanged |
| Release state | current `r69-f31f298`, previous `r68-c5d9653`, no attention |
| Rollback | `r68-c5d9653` |

What changed:

- **Desktop self-update** from signed GitHub releases (`latest.json` + `latest.json.sig`, ECDSA P-256). The server
  verifies the embedded public key, HTTPS official-release URL allow-list, size and SHA-256; refuses install while a
  build/deploy or database operation is running; runs the installer silently per-user and relaunches. Update routes
  (`/api/update/*`) are desktop-only and not mounted in cloud.
- **UI**: update banner (Update now / Later / Skip this version; notes, size, blockers, progress, Update and restart)
  and Utilities -> ShipRight updates (installed version, auto-check, Check now, skipped version).
- **Release tooling**: `scripts/sign-release.mjs` signs the manifest; `publish-release.ps1` signs and uploads
  `latest.json` + `latest.json.sig` with the installer and `.sha256`. Installer uses `PrivilegesRequired=lowest`.
- **ZestFileUpload contrast**: dark-theme token overrides in `globals.css` for the upload control's label, drop zone,
  hover/drag, progress, error and queue rows; design language updated.
- Published installer `ShipRight-Setup-4.35.0-win-x64.exe`
  (sha256 `7d07037b0efb3039c22d057a180f0f259045feeb1382af749829afba533f3118`), 4 release assets on `v4.35.0`.

Deploy notes: triggered from the local 4.35.0 desktop control plane (`http://127.0.0.1:5200`). Slow WSL
`git status` (~8.5 minutes on `/mnt/d`) made the HTTP client time out at 90 seconds, but the server kept running the
deploy; the build took 533.8 seconds and the swap passed app and caddy health checks. Verified live: `/api/health`
and `/version.json` report 4.35.0; `/api/update/status` returns the SPA HTML in cloud, confirming the updater routes
are desktop-only. No production data changed.

## 4.34.0 - SQL scripts upload in cloud; database work resolves the Server record

Result - deployed 2026-12-27 07:39 UTC as `r68-c5d9653` (commit `c5d9653`). Includes the 4.31.0-4.33.0 changes that
had not been shipped separately: the guided deploy card and stuck-build blocker, the Direct Deploy registry mode,
the shared `ZestFileUpload` control everywhere (and the backup error message with the database's own words).

| Item | Value |
|---|---|
| Public health | `4.34.0` / `4.34.0`, `Cloud`, healthy (`startedAt` 07:39:55Z) |
| `version.json` | `4.34.0` |
| Container | `shipright/app:r68-c5d9653`; previous `r66-2e725f6` |
| Migrations / data | unchanged |
| Release state | current `r68-c5d9653`, previous `r66-2e725f6`, no attention |
| Rollback | `r66-2e725f6` |

What changed:

- **SQL Script Runner "From file" works in cloud.** It uses `ZestFileUpload`, uploads to new company-scoped,
  Operator-only `…/db/scripts` routes (project and server), previews from the upload (over 512 KB asks before running
  blind), and runs by upload token. Uploads are capped at 1 GB, expire after two hours and are deleted after the run.
  Cloud refuses a raw server-side `localSqlPath`; `/api/fs/*` stays unmounted.
- **Database work resolves the linked Server record** (query, query-raw, restore, discovery, infer), fixing
  `No SSH key is configured for this server` when a project snapshot carried no key while the Server had one.
- **The Windows installer's AppVersion** was 4.30.0 in `shipright.iss`; now pinned by a release test to `version.txt`.

Deploy notes: the first attempt (from the local 4.25.0 control plane) built
`shipright/app:r67-c5d9653` and then hung waiting on the build SSH channel (the half-open client fix arrived in 4.28).
It was recovered; the retry from the 4.34.0 server built `r68-c5d9653` and passed its health gate (verified and
idle). Verified live: `/api/health` and `/version.json` report 4.34.0; `POST /api/projects/x/db/scripts` answers 401
JSON while `/api/fs/list` still answers the SPA HTML.

## 4.30.0 - one build at a time, and a Deploy button that cannot double-fire

Result - deployed 2026-12-13 16:28 UTC as `r65-c97d180` (commit `c97d180`). Includes the 4.29.0 changes, which were
built but not shipped separately.

| Item | Value |
|---|---|
| Public health | `4.30.0` / `4.30.0`, `Cloud`, healthy (`startedAt` 16:28:20Z) |
| Container | `shipright/app:r65-c97d180`; previous `r64-854dae4` |
| Migrations / data | unchanged |
| Release state | current `r65-c97d180`, previous `r64-854dae4`, no attention |
| Rollback | `r64-854dae4` |

What changed:

- Builds run under a server-side `flock` in the project state folder; a second deploy is refused with the holder PID, and
  the lock works across restarts and machines.
- The lock wrapper ignores `HUP`, so a dropped SSH client no longer releases the lock while the build continues.
  Cancel/TERM kills the build's process group; failure and timeout do the same best effort.
- The Deploy button starts disabled until the server reports no running build, names the blocking PID, and locks on the
  first click until the deploy ends or is cancelled.
- `Show server activity` lists the project's Compose/BuildKit processes and can stop an orphan (4.29.0).
- An “open DataReader” raised as `InvalidOperationException` is treated as a lost connection, so the next operation
  recovers instead of failing repeatedly.

Two attempts were interrupted when the local control plane was stopped mid-deploy. Recovery cleared the state each
time; the final deploy built and swapped in ~16 minutes.

## 4.28.0 - cancel a deploy, and recover from one whose task cannot be reached

Result - deployed 2026-12-13 13:38 UTC as `r64-854dae4` (commit `854dae4`):

| Item | Value |
|---|---|
| Public health | `4.28.0` / `4.28.0`, `Cloud`, healthy (`startedAt` 13:38:51Z) |
| Container | `shipright/app:r64-854dae4`; previous `r63-bbc1adb` |
| Migrations / data | unchanged |
| Release state | current `r64-854dae4`, previous `r63-bbc1adb`, no attention |
| Rollback | `r63-bbc1adb` |

What changed:

- **Cancel deploy** while a deploy runs: two clicks, stops at the next safe point, records the build as `Aborted`, leaves
  the running release untouched. A lease now carries a token, so the cancel reaches the exact task holding the lock.
- **Force recover** in the attention banner: cancels an abandoned task, drops its lease, then runs the normal recovery.
  Previously a half-open connection held the lock and `Recover` only answered “busy”.
- The SSH reader has a 20-minute idle limit, and a cancelled stream disconnects before `EndExecute`, so a half-open
  socket can neither hang a deploy nor keep it waiting after cancel.

Motivation: a Lucent deploy sat in `Deploying`/`building` with no remote process; the SSH channel was half-open and the
lock was held forever. Restarting the app cleared it (build marked `Interrupted`), and the redeploy worked after the
recovery.

## 4.27.0 - clear the build cache instead of refusing, and a quiet manual action

Result - deployed 2026-12-13 12:48 UTC as `r63-bbc1adb` (commit `bbc1adb`):

| Item | Value |
|---|---|
| Public health | `4.27.0` / `4.27.0`, `Cloud`, healthy (`startedAt` 12:48:21Z) |
| Container | `shipright/app:r63-bbc1adb`; previous `r62-bd684fb` |
| Migrations / data | unchanged |
| Release state | current `r63-bbc1adb`, previous `r62-bd684fb`, no attention |
| Rollback | `r62-bd684fb` |

What changed:

- When the free-space preflight would refuse a deploy, ShipRight runs `docker builder prune -f --keep-storage=2GB` once
  and checks again. No image is removed; recent layers are kept.
- If that is still not enough, the refusal names what is using the disk (`docker system df`). Dry runs explain the
  behaviour without pruning.
- Advanced settings has a small **Clean build cache** action with the same command and safety.
- This is the only prune ShipRight sends; image/system/volume/container prune stay forbidden. The safety test and the
  JIT design note record the single builder-cache exception.

The self-build took ~21 minutes on the 1 GB host. No startup errors in the new container's logs.

## 4.26.0 - take over a legacy deployment's ports, and give it back with one click

Result - deployed 2026-12-13 11:48 UTC as `r62-bd684fb` (commit `bd684fb`):

| Item | Value |
|---|---|
| Public health | `4.26.0` / `4.26.0`, `Cloud`, healthy (`startedAt` 11:48:07Z) |
| Container | `shipright/app:r62-bd684fb`; previous `r61-70f0004` |
| Migrations / data | unchanged |
| Release state | current `r62-bd684fb`, previous `r61-70f0004`, no attention |
| Rollback | `r61-70f0004` |

What changed:

- The Direct Deploy card lists running containers on the server that this project's releases do not own, with images and
  published ports. Ones whose ports the compose file needs are ticked; the rest are opt-in, with **Select all**.
- Chosen containers are stopped after every image is built and just before the new release starts; on any later
  failure they are started again before the failure is reported.
- Stops are recorded in the deploy state and shown on the project page with a one-click **Turn legacy back on**.
- Only names the server still sees as legacy containers are acted on; the browser cannot stop an arbitrary container.

## 4.25.1 - a running deploy's status and log survive a refresh

Result - deployed 2026-12-13 11:21 UTC as `r61-70f0004` (commit `70f0004`):

| Item | Value |
|---|---|
| Public health | `4.25.1` / `4.25.1`, `Cloud`, healthy (`startedAt` 11:21:36Z) |
| Container | `shipright/app:r61-70f0004`; previous `r60-77e6c58` |
| Migrations / data | unchanged |
| Release state | current `r61-70f0004`, previous `r60-77e6c58`, no attention |
| Rollback | `r60-77e6c58` |

What changed:

- The deploy record is saved while it runs (at most every two seconds or twenty lines, and at every step), so the log
  is readable after a reload instead of an empty box.
- The Direct Deploy card finds an active build for the project on load, reattaches to it, disables the deploy action
  and polls the persisted log every few seconds.
- A service that cannot start because a port is taken names the port and the next step; compose stderr is read for
  start/stop.

First attempt built the image but lost SSH at the final swap (`NewStarted`). `recover` rolled back to `r60`; the retry
built and swapped in ~8 minutes, and `recover` was not needed again.

## 4.25.0 - no user-written scripts, safer server commands, simpler navigation

Result - deployed 2026-12-12 10:31 UTC as `r60-77e6c58` (commit `77e6c58`):

| Item | Value |
|---|---|
| Public health | `4.25.0` / `4.25.0`, `Cloud`, healthy (`startedAt` 10:31:05Z) |
| Container | `shipright/app:r60-77e6c58`; previous `r58-c63d518` |
| Migrations / data | unchanged; 5 existing projects / 19 builds loaded |
| Release state | current `r60-77e6c58`, previous `r58-c63d518`, no attention |
| Rollback | `r58-c63d518` |

What changed:

- **User-written scripts are gone.** Script resources cannot be created, pipeline script steps are refused, and the
  script deploy mode points to GitCompose or EnvCompose. Saved scripts stay in storage, unused (BRS section 21).
- **Command values are allow-listed** (container, database user/name, deploy folder, branch, service) and database
  passwords are escaped before they reach a command.
- **The desktop app refuses cross-site API calls** using `Origin` and `Sec-Fetch-Site`.
- **Hosted paths are not trusted.** A request path is accepted only when ShipRight made the key for the caller's
  company or the company saved it; SQL files on the server cannot be run. Each company now has its own backup key;
  the old shared key only reads older backups and is never exported.
- **Navigation**: home checklist, command palette, projects page, shared UI pieces; inline styles moved to CSS modules.

Interruptions, for the record: two earlier attempts stopped when the local control plane was shut down through the
API mid-build (phase `Building`, around 8 minutes in). One image (`r59-77e6c58`) had already been built. `recover`
cleared the interrupted state both times; the final attempt built, started, verified and switched in ~6 minutes.
No `DataReader` or startup errors in the new container's logs.

## 4.24.0 - the database is proven, and env names can be re-read

Result - deployed 2026-12-08 12:58 UTC as `r58-c63d518` (commit `c63d518`):

| Item | Value |
|---|---|
| Public health | `4.24.0` / `4.24.0`, `Cloud`, healthy (`startedAt` 12:58:50Z) |
| Container | `shipright/app:r58-c63d518`; previous `r57-3fd626a` |
| Migrations / data | unchanged; 5 existing projects / 16 builds loaded |
| Release state | current `r58-c63d518`, previous `r57-3fd626a`, no attention |
| Rollback | `r57-3fd626a` |

What changed:

- **A bare `Server=…;Database=…` is no longer assumed to be SQL Server.** Only product-specific keys decide the
  type (`Initial Catalog`, `TrustServerCertificate`, `Uid`/`Pwd`, `Host`/`Username`, ports). An ambiguous string lists
  SQL Server / MySQL / MariaDB / PostgreSQL and generates nothing until the person picks. Evidence redacts passwords
  in key/value and URI forms.
- **MySQL can be generated as MariaDB** (`mariadb:11`, `/var/lib/mysql`, `MARIADB_ROOT_PASSWORD`).
- **Compose names can be re-read** from the project settings ("Add names from the compose file") and from the
  repository refresh. Existing values are never replaced; the refresh labels each name Kept / New / Optional and shows
  the exact blank additions before applying.

Build stage took ~10 minutes; the new container started and passed health on the first attempt. No `DataReader`
lines in the new container's logs.

## 4.23.2 - no more "open DataReader", and env names ready to fill

Result - deployed 2026-12-08 11:55 UTC as `r57-3fd626a` (commit `3fd626a`):

| Item | Value |
|---|---|
| Public health | `4.23.2` / `4.23.2`, `Cloud`, healthy (`startedAt` 11:55:52Z) |
| Container | `shipright/app:r57-3fd626a`; previous `r55-fffdd29` |
| Migrations / data | unchanged; 5 existing projects loaded at startup |
| Release state | current `r57-3fd626a`, previous `r55-fffdd29`, no attention |
| Rollback | `r55-fffdd29` |

What changed:

- **The `open DataReader` blocker is fixed.** Deploy endpoints return `202` and continue on a background task which
  inherited the request's `AsyncLocal` transaction ownership; after commit it bypassed the database gate while another
  request read. Phases: `/api/jit/...` no longer opens a request transaction; transaction ownership has a generation
  token so a leaked task cannot bypass after commit; an `open DataReader` is treated as a transient connection and the
  connection is replaced, retried once.
- **Environment names come from the compose file.** Every `${VAR}` is listed in the wizard's env box; variables with a
  compose default stay optional comments; generated support services add their password placeholders. Existing values
  are kept; only missing names are appended.

Two deploy attempts were interrupted by WSL/SSH timeouts (one image `r56` was built but the request stalled; a local
process restart marked it interrupted). Recovery cleared the state and the retry produced `r57`. No DataReader lines
appear in the new container's logs at startup.

## 4.23.1 - an existing project can ask its repository what changed

Result - deployed 2026-12-08 09:16 UTC as `r55-fffdd29` (commit `fffdd29`):

| Item | Value |
|---|---|
| Public health | `4.23.1` / `4.23.1`, `Cloud`, healthy (`startedAt` 09:16:44Z) |
| Container | `shipright/app:r55-fffdd29`; previous `r54-c2c4666` |
| Migrations / data | unchanged; 5 existing projects loaded at startup |
| Release state | current `r55-fffdd29`, previous `r54-c2c4666`, no attention |
| Rollback | `r54-c2c4666` |

What changed: the project Overview has **Check the repository**. It re-reads the deployed branch with the project's
saved credential and reports new buildable services, newly proven supporting services with their evidence, and either
a full compose file (no compose on the branch) or the missing service blocks (compose already exists). It never
replaces the project's compose or deploys anything.

## 4.23.0 - seed the generated compose, with the stack the manifests prove

Result — deployed 2026-12-08 08:44 UTC as `r54-c2c4666` (commit `c2c4666`):

| Item | Value |
|---|---|
| Public health | `4.23.0` / `4.23.0`, `Cloud`, healthy (`startedAt` 08:44:53Z) |
| Container | `shipright/app:r54-c2c4666`; previous `r53-a2890e0` |
| Migrations / data | unchanged; 5 existing projects loaded at startup |
| Release state | current `r54-c2c4666`, previous `r53-a2890e0`, no attention |
| Rollback | `r53-a2890e0` |

What changed:

- **Add the generated compose to the repository.** GitHub only, through the existing token/credential. A pull request on
  a new `shipright/add-…` branch is the default; a direct commit is a second, explicit choice. Existing files are never
  overwritten, branches are never force-updated, and read-only/protected/moved-branch failures are plain sentences.
- **Stack scan.** Explicit manifests only (`.env.example`, `appsettings*.json`, `package.json`, `*.csproj`,
  `requirements.txt`, `go.mod`, Gemfile, pom/Gradle, `schema.prisma`) are read during inspection for PostgreSQL, MySQL,
  SQL Server, Redis, MongoDB and RabbitMQ. Each result carries its evidence; the generated compose adds the service,
  a named volume, no published host port and password placeholders. Source files/README prose are ignored; an existing
  compose file is never duplicated.

Not exercised in production: a real write to a repository. The Qonsol token was used read-only for inspection; the
seeder is covered by request-sequence tests (commit, PR, existing file, read-only token). First live try should use a
scratch branch/repository with a token that has `Contents: write` (and `Pull requests: write`).

## 4.22.0 — the branch you choose is the branch it reads, and a managed HTTPS option

Result — deployed 2026-12-08 07:41 UTC as `r53-a2890e0` (commit `a2890e0`):

| Item | Value |
|---|---|
| Public health | `4.22.0` / `4.22.0`, `Cloud`, healthy (`startedAt` 07:41:41Z) |
| Container | `shipright/app:r53-a2890e0`; previous `r51-a1bae5a` |
| Migrations / data | unchanged; 4 existing projects loaded at startup |
| Release state | current `r53-a2890e0`, previous `r51-a1bae5a`, no attention |
| Rollback | `r51-a1bae5a` |

Two earlier attempts failed on lost SSH contact (`SocketError 10053`) and a local app shutdown mid-deploy; recover rolled
back to `r51` and removed the unfinished release, then a clean deploy produced `r53` (the unused `r52` tag was consumed
by the failed attempt).

What changed:

- **Inspection is branch-aware.** `/api/git/inspect` accepts a branch, the wizard re-reads when the branch changes, and
  “What we found” shows the default branch, the branch read, every Dockerfile path and the notes. Suffix names
  (`api.Dockerfile`, `app.dockerfile`) are found; `.devteam`, `node_modules`, `vendor`, `bin`, `obj` etc. are skipped
  with a note; duplicate leaf folders get unique compose service names; a truncated GitHub tree is reported.
- **Verified against Qonsol**: default `master` found `Dockerfile` and `frontend/Dockerfile`; `feature/docker-deployment`
  found `backend/Qonsol.Api/Dockerfile` plus `frontend/Dockerfile`; the `.devteam` pack template was skipped.
- **Managed public HTTPS (opt-in).** A server may carry a base domain; a web project then gets a suggested hostname and
  a checkbox that is **off unless enabled**. On deploy the chosen service is published on a stable loopback port via the
  generated compose override, and one shared Caddy per server is validated, started or reloaded with automatic TLS.
  Existing 80/443 listeners are never displaced; a failed config is restored; old edits keep their stored networking.

Not exercised in production yet: installing the shared Caddy on a server with free 80/443. The self project has its own
Caddy and no base domain, so the feature stayed dormant. First live use should be a staging project with a real domain
pointing at the server and ports 80/443 open.

## 4.21.1 — a terminal that says it is opening, and keeps itself alive

Result — deployed 2026-12-07 17:28 UTC as `r51-a1bae5a` (commit `a1bae5a`):

| Item | Value |
|---|---|
| Public health | `4.21.1` / `4.21.1`, `Cloud`, healthy (`startedAt` 17:27:58Z) |
| Container | `shipright/app:r51-a1bae5a`; previous `r50-8d557ed` |
| Migrations / data | unchanged; 4 existing projects loaded at startup |
| Release state | current `r51-a1bae5a`, previous `r50-8d557ed`, no attention |
| Rollback | `r50-8d557ed` |

What changed:

- **Opening is visible.** The terminal shows a spinner and “Opening a terminal on …” until the server has actually
  opened the shell and sent its ready frame (previously the socket opening alone looked like success). Reconnecting
  uses the same overlay with a countdown and “Reconnect now”.
- **Kept alive.** SSH keepalive every 30 s and a ping every 25 s; 70 s with no frame at all is treated as a dead
  (half-open) socket. Unexpected drops reconnect immediately, then at 2/5/10/20 s, five attempts, keeping scrollback.
  Disconnect stops it; Reconnect starts a fresh one. A server that states why it cannot start (no key/host) is not
  retried in a loop.
- **Quick commands are stack-agnostic.** What is running; logs from the newest container; logs from the last stopped
  container; why a container stopped (name, exit code, OOM); memory/disk; listening ports; and compose services/images
  when the folder is known. Containers are chosen with `docker ps -lq` / `status=exited`; no `shipright-db`/`-app`.

Verified on a local 4.21.1 build against the real server: a WebSocket answered the ping with `pong` and ran
`echo SHELL_ALIVE_$((2+2))` → `SHELL_ALIVE_4`; the loading overlay and the new quick-command labels were checked in the
in-app browser.

Remaining check: watch a real drop recover (the harness can close a socket but not the server's network), and use the
Terminal tab while signed in.

## 4.21.0 — a real terminal, and Direct Deploy first

Result — deployed 2026-12-07 16:48 UTC as `r50-8d557ed` (commit `8d557ed`):

| Item | Value |
|---|---|
| Public health | `4.21.0` / `4.21.0`, `Cloud`, healthy (`startedAt` 16:48:41Z) |
| Container | `shipright/app:r50-8d557ed`; previous `r49-2e21130` |
| Migrations / data | unchanged; 4 existing projects loaded at startup |
| Release state | current `r50-8d557ed`, previous `r49-2e21130`, no attention |
| Rollback | `r49-2e21130` |

What changed:

- **A real terminal.** Servers and projects now open an xterm.js screen over one SSH pseudo-terminal (WebSocket:
  binary frames for terminal bytes, a small text frame for resize). Prompts, colours, curses, Tab completion, Ctrl-C
  and resizing are the server's own; quick commands run in that same shell. Reconnect keeps the scrollback; Copy,
  Download and Clear work on the screen.
- **Direct Deploy first, nothing removed.** Server settings fold Tailscale until it is used and put Remote deploy
  (EC2) under an “Optional” disclosure. Project settings fold services/git/watch/timeouts under “Build settings”; a
  Direct Deploy project hides the legacy Build & Deploy tab behind one “Advanced” link. The legacy Deploy tab was
  already hidden in that case.
- **Fixes carried in this release:** group styles now live in the CSS module the page imports (with a guard test);
  group collapse is a drawn chevron on a full-row target; cloud project creation uses a GUID id (the "Unrecognized
  Guid format" 500); saving a project whose embedded server has no key fills it from the server record instead of
  refusing with "SSH key path is required".

Smoke before promotion, on a local 4.21.0 build against the real data: `/projects`, `/projects/new`,
`/servers/{id}` and `/terminal` rendered `200`; the shell route answered `400` without an upgrade; a WebSocket shell
to the production server ran `echo SHIPRIGHT_SHELL_$((1+1))` and returned `SHIPRIGHT_SHELL_2`.

Remaining check: open a Terminal tab while signed in (the harness cannot sign in), and retry saving the affected
database project.

## 4.20.1 — the key comes as a command you can paste, and cloud projects save

Result — deployed 2026-12-07 15:51 UTC as `r49-2e21130` (commit `2e21130`):

| Item | Value |
|---|---|
| Public health | `4.20.1` / `4.20.1`, `Cloud`, healthy (`startedAt` 15:51:20Z) |
| Container | `shipright/app:r49-2e21130`; previous `r48-621e606` |
| Migrations / data | unchanged; 3 existing projects loaded at startup |
| Release state | current `r49-2e21130`, previous `r48-621e606`, no attention |
| Rollback | `r48-621e606` |

What changed:

- **Cloud project creation no longer 500s.** The first project created in production failed with
  `System.FormatException: Unrecognized Guid format` in `CompanyScopedProjectStore.SaveAsync`. New projects were
  given readable slugs, but the cloud store keys `Project.Id` as a `CHAR(36)` and parses it. Cloud projects now get a
  GUID id; desktop keeps its slug. Two regression tests cover both, and the same payload was posted to a local 4.20.1
  build (201, then deleted).
- **The New server pane gives a paste-ready command**, not a bare key: one line that makes `~/.ssh`, adds the key
  once, fixes permissions, with **Copy the command**. The bare key remains under "Just the key". A component test
  covers the command, the copy and the disclosure.

Remaining check: retry the database project in the signed-in UI; the server error should be gone. The log also showed
`Permission denied (publickey)` for that server's container list until the generated key command is run on the server.

## 4.20.0 — add a server while setting up a database, and reuse it

Result — deployed 2026-12-07 14:58 UTC as `r48-621e606` (commit `621e606`):

| Item | Value |
|---|---|
| Public health | `4.20.0` / `4.20.0`, `Cloud`, healthy (`startedAt` 14:58:56Z) |
| Container | `shipright/app:r48-621e606`; previous `r47-79222f1` |
| Migrations / data | unchanged (no schema change in this release) |
| Release state | current `r48-621e606`, previous `r47-79222f1`, no attention |
| Rollback | `r47-79222f1` |

What changed:

- The Database flow can record a **new server in a side pane**: name, address, user and folder. It saves the server and
  makes ShipRight's own key — nothing is connected, installed or deployed — shows the public key to add later, then
  uses the server. No server has to exist first.
- The same pane is wired into the Direct Deploy target step ("Set up a new server"), so one server record serves both
  apps and databases.
- Setting up a second project against a server whose managed key is already authorized no longer clears that flag when
  the same key path is sent.

## 4.19.0 — project groups, and a home for a database

Result — deployed 2026-12-07 14:27 UTC as `r47-79222f1` (commit `79222f1`):

| Item | Value |
|---|---|
| Public health | `4.19.0` / `4.19.0`, `Cloud`, healthy (`startedAt` 14:27:11Z) |
| Container | `shipright/app:r47-79222f1`; previous `r46-97f7cfd` |
| Migrations | `0009_project_groups` applied at startup; additive only (one new table) |
| Data | unchanged; no project moved and no group created in production |
| Release state | current `r47-79222f1`, previous `r46-97f7cfd`, no attention |
| Smoke test | `/api/project-groups` answers 401 (route exists, sign-in required); an unknown `/api` route serves the SPA; create/list/delete of a group exercised on a local 4.19.0 build against the real data before promotion |
| Rollback | `r46-97f7cfd` |

The first attempt was interrupted when the local app was shut down mid-build. Production stayed on `r46-97f7cfd`
(healthy); `recover` cleaned the interrupted state and the retry deployed cleanly.

What changed:

- **Project groups**: one optional group per project, one level of nesting, collapsible sections with a count and a
  stable colour. Groups are navigation only. Deleting needs a destination; a dangling group id shows under Ungrouped;
  a save that omits the group keeps the one the project had.
- **New Project starts with the outcome**: deploy an app, or adopt a database already running on a server. The database
  flow records the container, provider and backup retention and creates a code-free project (no Direct Deploy tab).
- **Direct Deploy review** lists what the project gets, including a Database tab when the compose file has a database.

## 4.18.1 — the probe reads one line, not the whole advertisement

Result — deployed 2026-12-06 18:37 UTC as `r46-97f7cfd` (commit `97f7cfd`):

| Item | Value |
|---|---|
| Public health | `4.18.1` / `4.18.1`, `Cloud`, healthy (`startedAt` 18:37:05Z) |
| Container | `shipright/app:r46-97f7cfd`; previous `r45-f6ebf2c` |
| `/version.json`, `/sw.js` | `4.18.1`, `shipright-4.18.1` |
| Release state | current `r46-97f7cfd`, previous `r45-f6ebf2c`, no attention |
| Smoke test | a large public GitLab repository answers "This is a git repository, but ShipRight can only read GitHub and Azure DevOps today"; an unreachable host is named |

The probe from 4.18.0 buffered the whole ref advertisement, so `gitlab-org/gitlab` exceeded the 8s budget and a
reachable host was reported unreachable. It now reads only the first 64 bytes. A regression test uses a stream that
refuses a second read.

`4.18.0` (the probe and the honest messages) was deployed earlier the same evening as `r45-f6ebf2c` (health
`4.18.0`, `startedAt` 18:11:33Z) and is replaced by 4.18.1.

Rollback: `r45-f6ebf2c`. No schema change.

## 4.17.0 — Azure DevOps repositories in Direct Deploy

Result — deployed 2026-12-06 17:37 UTC as `r44-127eefc` (commit `127eefc`):

| Item | Value |
|---|---|
| Public health | `4.17.0` / `4.17.0`, `Cloud`, healthy (`startedAt` 17:37:29Z) |
| Container | `shipright/app:r44-127eefc`; previous `r43-c626321` |
| `/version.json`, `/sw.js` | `4.17.0`, `shipright-4.17.0` |
| Migrations / data | unchanged |
| Release state | current `r44-127eefc`, previous `r43-c626321`, no attention |
| Smoke test | an Azure clone address now answers "Azure DevOps asked for sign-in" without a token, instead of "That does not look like a repository address" |

What changed:

- Azure DevOps is a repository provider beside GitHub: `dev.azure.com/{org}/{project}/_git/{repo}`,
  `{org}.visualstudio.com/DefaultCollection/{project}/_git/{repo}` (collection optional) and
  `git@ssh.dev.azure.com:v3/{org}/{project}/{repo}` are understood.
- Repository, branches, tree and file are read through the Azure REST API; the PAT is sent as HTTP Basic with an
  empty user. Azure's 203 sign-in page is reported as a token problem instead of being parsed as JSON.
- Saved tokens are grouped by the address's own domain (`dev.azure.com` or `{org}.visualstudio.com`).

Rollback: `r43-c626321`. No schema change.

## 4.16.0 — Direct Deploy, and a cloud host that keeps its own files

Result — deployed 2026-12-06 11:25 UTC as `r43-c626321` (commit `c626321`):

| Item | Value |
|---|---|
| Public health | `4.16.0` / `4.16.0`, `Cloud`, healthy (`startedAt` 11:25:17Z) |
| Container | `shipright/app:r43-c626321`; previous `r42-2c75329` |
| `/version.json`, `/sw.js` | `4.16.0`, `shipright-4.16.0` |
| Migrations / data | unchanged (no schema change in this release) |
| Release state | current `r43-c626321`, previous `r42-2c75329`, no attention |
| Smoke test | `/` 200 · `/api/companies` 401 · bad login 401 · `/api/fs/list` answers the SPA, not JSON (route absent) |

What changed:

- **Host boundary.** `/api/fs/**`, `/api/setup/**`, adoption, path refresh, host maintenance, WSL disk, disk jobs,
  host swap, elevation and `/api/system/shutdown` are not mounted in cloud at all. The table is built by
  `ApplicationRoutes.Map` and pinned by `HostScopedRouteTests`, so the route the server serves and the route the test
  checks cannot drift. A cloud project cannot name a folder on the ShipRight machine; a server's file browser needs
  Operator.
- **Direct Deploy.** One full-page wizard (`/projects/new`) creates a project from a repository: what we found, where
  it runs (an existing server or a new one), review, create, then dry run and Deploy. Tokens can be saved to
  Resources by domain and account; the token never leaves the server.
- **Focus.** The Direct Deploy tab opens on the deploy action; settings fold into one line once the project is set up.
  Resources uses the shared tab bar and honours `?tab=`.

Rollback: `r42-2c75329` (image still on the server). Nothing in this release changes the database, so a rollback is
image-only.

## 4.15.0 — one place for each job

Result — deployed as `r40-afd78aa` (commit `afd78aa`):

| Item | Value |
|---|---|
| Public health | `4.15.0` / `4.15.0`, `Cloud`, healthy |
| Navigation | Projects · Servers · Deploy · Operate · Workspace · Settings |
| Project save | cloud no longer demands a WSL directory or a local `.git` checkout |
| Backups | one list, inside the project's Backup & Restore tab |
| Installer | `installer\ShipRight-Setup-4.15.0-win-x64.exe` |

This release folds 4.14.9, 4.14.10 and 4.14.11 into one change set; `docs/CHANGELOG.md` carries the summary.

## 4.14.10 — honest dry-run diagnostics

Result — deployed 2026-12-02 21:20 UTC as `r39-fdbe4d5`:

| Item | Value |
|---|---|
| Public health | `4.14.10` / `4.14.10`, `Cloud`, healthy |
| Container | `shipright/app:r39-fdbe4d5`, Up (healthy); previous `r38-c6874c0` |
| `/version.json`, `/sw.js` | `4.14.10`, `shipright-4.14.10` |
| Migrations / data | unchanged (0001–0008; 2 companies, 4 projects) |
| Installer | `installer\ShipRight-Setup-4.14.10-win-x64.exe`, SHA256 `EAB153C70C5017246CDF4B0AEFD4015A7B7A4FBD870552FB55899E28AA6DA8DB` |

A dry run against *Milele Forever (imported)* reported `Outcome: Planned`, `Problems: None`, yet its diagnostics said
"No network operations were recorded" and warned about `{ProjectRoot}`. The app logs showed five SSH commands over
Tailscale at that moment, all exit 0, so the run had not failed — the report was lying about its own work.

- A dry run now carries the same network trace as a deploy: environment, route, and every SSH command with duration
  and exit code.
- A repo path that still holds the portable `{ProjectRoot}` token means "no checkout on this machine"; the local guard
  skips it instead of running git against a folder that cannot exist. Such a project gets **no** unpushed-work
  protection until its repo path is set to a real checkout.
- When the local tip cannot be read, the plan says the server resolves the commit instead of showing
  `git checkout --detach '0000000'`. The provisional `r2-0000000` tag is still real: the counter is renumbered when
  the server resolves the SHA.

## 4.14.9 — service worker hotfix

Result — deployed 2026-12-02 16:58 UTC as `r38-c6874c0`:

| Item | Value |
|---|---|
| Public health | `4.14.9` / `4.14.9`, `Cloud`, `healthy` |
| Container | `shipright-app` → `shipright/app:r38-c6874c0`, Up (healthy) |
| Migrations | still `0001`–`0008`; nothing new ran |
| Data | unchanged: 2 companies, 4 projects |
| `/sw.js` | `const VERSION = 'shipright-4.14.9'`, no build token, no `_next/static` caching |
| `/version.json` | `4.14.9` |
| Shipped bundles | `hideLegacyDeploy` in `pages/projects-*.js`, update banner in `pages/_app-*.js` |
| Rollback target | `r37-ccdfd05` |
| Installer | `installer\ShipRight-Setup-4.14.9-win-x64.exe`, SHA256 `7E1C5DF46E23F4C06A9C705D3490B26876702578604F74D4A6B50A88D0C6E376` |

After 4.14.8 shipped, an open tab could be left asking for bundles the new build no longer had, and the installed shell
could keep serving them. 4.14.9 fixes the class of bug, not just that visit:

- The shell worker's cache name now follows the release (`shipright-4.14.9`), so `activate` clears the previous cache.
- Hashed `/_next/static` bundles are no longer cached by the worker at all; the browser's own immutable cache owns them.
- A cached shell file is only served when its body matches its `Content-Length`; a truncated copy is dropped and re-fetched.
- The worker announces a takeover, and a corner banner offers **Reload** when `/version.json` proves the server is ahead.
- The build fails if the worker loses its cache-name token, so this cannot regress silently.

Nothing in this release touches the database, the API or the environment. The rollback target stays `r37-ccdfd05`.

## Result — completed 2026-12-02

| Item | Value |
|---|---|
| Outcome | **Deployed** (`r37-ccdfd05`) |
| Build | ~9 min on the server, health check passed first time |
| Public health | `4.14.8` / `4.14.8`, `Cloud`, `healthy` |
| Container | `shipright-app` → `shipright/app:r37-ccdfd05`, Up (healthy) |
| Migrations | `0001`–`0008` applied at startup (`0006`, `0007`, `0008` new) |
| Data | unchanged: 2 companies, 1 user, 4 projects |
| Release state | current `r37-ccdfd05`, previous `r36-4c23df1` |
| Smoke test | `/` 200, `/api/health` 200, login with bad creds 401, `/api/companies` unauthenticated 401, no `ERR`/`FTL` lines after restart |
| Rollback target | image `shipright/app:r36-4c23df1` still present locally |
| Disk / memory after | 17 GB free; 654 MB used of 908 MB with 254 MB available |

## Pre-promotion state

`4.12.3`, release `r36-4c23df1`.

## Production stack

| Item | Value |
|---|---|
| Version before this promotion | 4.12.3 |
| Running release | `r36-4c23df1` |
| Running image | `shipright/app:r36-4c23df1` |
| Previous image | `shipright/app:r34-b901356` |
| Compose | `/home/ubuntu/ship-right/repo/docker-compose.yml` |
| Env file | `/home/ubuntu/ship-right/stack/.env` |
| App data volume | `shipright_shipright-app-data` |
| DB | `shipright` in `shipright-db` (MariaDB 11.8.9) |
| Data | 2 companies, 1 user, 4 projects, ~0.8 MB |
| Migrations | `0001`–`0005` only |

## Validation already done

- Full backend suite with MariaDB: **3315 passed, 0 failed, 0 skipped**.
- Frontend suite: **1013 passed**.
- 4.12.3 schema + migrations `0006`, `0007`, `0008` applied cleanly in a scratch database.
- Cloud 4.14.8 started against that upgraded database and reported healthy.
- **Real production dump upgraded in place on a scratch database on the production host** (`shipright_rehearsal`, MariaDB 11.8.9, same server): dump imported in 1 s, `0006`/`0007`/`0008` applied, row counts unchanged (2 companies, 1 user, 4 projects, 2 memberships), all four new tables and their Company foreign keys created, insert into `FeatureFlag` succeeded, scratch database dropped afterwards. Production data was never touched.
- Production JIT dry run: commit `ccdfd05387032bfb8fb7df00181046c91e13afad`, release **`r37-ccdfd05`**, service `app`, **no problems**.
- Release state reconciled so the rollback target is the actually-running release:

```json
"currentTag": "r36-4c23df1",
"previousTag": "r34-b901356"
```

## Backups made before promotion

Under `/home/ubuntu/ship-right/repo/backups/`:

- `pre-4.14.8-20261202-141728.sql.gz` — MariaDB dump (gzip checked)
- `app-data-pre-4.14.8-20261202-141728.tgz` — app data volume (gzip checked; 237 MB)
- `env-pre-4.14.8-20261202-141728` — production `.env`
- `stack-env-pre-4.14.8-20261202-141728` — `stack/.env`

Release-state backup:

- `/home/ubuntu/ship-right/.deploy-state/state.json.bak-20261202-171359`

Disk after cleanup: **19 GB free** (was 8.4 GB). Build cache was pruned; images and the running stack were not touched.

## Deploy

From the Windows desktop app, install **4.14.8** first (the Tailscale check/approval and network trace are in it). Then open the **ShipRight** project → **Fast Deploy** → **Deploy now**. The dry run already reported `r37-ccdfd05` with no problems. The JIT deploy builds on the server, writes `stack/`, health-checks, and rolls back to `r36-4c23df1` if the new release fails.

API alternative (desktop server on `127.0.0.1:5200`):

```bash
curl -sS -X POST http://127.0.0.1:5200/api/jit/shipright/deploy \
  -H 'Content-Type: application/json' \
  -d '{"force":false,"commit":null,"allowWithoutRollback":false,"rebuildAll":false}'
```

## After deploy

```bash
curl -sS https://shipright.jaribio.biz/api/health
# expect serverVersion/webVersion 4.14.8, mode Cloud, status healthy

docker ps --format '{{.Names}}\t{{.Image}}\t{{.Status}}'
# expect shipright-app  shipright/app:r37-ccdfd05  Up (healthy)

docker exec shipright-db sh -c \
  'mariadb -uroot -p"$MYSQL_ROOT_PASSWORD" -N -e "SELECT Id FROM shipright.SchemaMigration ORDER BY Id"'
# expect 0001 through 0008
```

Then sign in, switch company, open a project, open a server, use **Check network**, and check the error journal for new 500s.

## Rollback

The JIT deploy rolls back automatically on a failed health check. To do it deliberately:

- Fast Deploy → **Roll back** → choose `r36-4c23df1`.

API:

```bash
curl -sS -X POST http://127.0.0.1:5200/api/jit/shipright/rollback \
  -H 'Content-Type: application/json' \
  -d '{"tag":"r36-4c23df1"}'
```

Emergency manual rollback — this changes only the app image, never the database. `stack/dc` pins `APP_TAG` itself, so override it on the compose command line (an exported value beats `--env-file`):

```bash
cd /home/ubuntu/ship-right/repo
APP_TAG=shipright/app:r36-4c23df1 \
  docker compose -p shipright \
  --env-file /home/ubuntu/ship-right/.deploy-state/deploy.env \
  up -d --no-deps app
```

Restore the release state only if the deployer's state is wrong:

```bash
cp /home/ubuntu/ship-right/.deploy-state/state.json.bak-20261202-171359 \
   /home/ubuntu/ship-right/.deploy-state/state.json
```

Database restore is a last resort and is destructive. Stop the app first, then:

```bash
cd /home/ubuntu/ship-right
./stack/dc stop app
gunzip -c repo/backups/pre-4.14.8-20261202-141728.sql.gz |
  docker exec -i shipright-db sh -c 'mariadb -uroot -p"$MYSQL_ROOT_PASSWORD" shipright'
./stack/dc up -d app
```

Migrations `0007`/`0008` are additive; their down scripts drop the AI key and AI settings tables. Restoring the dump is the safe way back if AI data is involved.

If a dump is restored into a database that was created fresh, create it with `COLLATE utf8mb4_uca1400_ai_ci` — the production schema default. A different default collation makes `0006`–`0008` fail with `errno: 150 (Foreign key constraint is incorrectly formed)` because the new `CompanyId` columns would not match `Company.Id`.

## Known gaps

- Staging `18.220.152.161` was not rebuilt or exercised for 4.14.8: the workstation key is not authorized there. The production dry run and the 4.12.3-schema upgrade rehearsal are the cloud validation for this promotion.
- The site has never sent HSTS, CSP or `X-Frame-Options`; neither the app nor the Caddy layer sets them. That predates this release and is unchanged by it, but it is a standing gap against the security floor.
- The Windows desktop app used for the deploy was the freshly built 4.14.8 server binary; the installed desktop app is still 4.14.4, so the packaged installer `installer\ShipRight-Setup-4.14.8-win-x64.exe` still needs installing on the workstation.
- The production host has 908 MB RAM and 2 GB swap. The 4.14.8 image build already succeeded on this host at r36; disk is now 19 GB free.
- Do not print or copy the production env values. They contain the DB password, JWT key, SMTP and Google credentials.
