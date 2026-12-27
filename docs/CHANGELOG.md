# Changelog

## 4.35.0 - ShipRight Desktop updates itself from signed GitHub releases

**Update check, download, verify and restart, built on the lite-commander model.** ShipRight Desktop asks the signed
manifest published with each GitHub release (`latest.json` + `latest.json.sig`) once an hour and on demand from
**Utilities → ShipRight updates**; it shows the installed version, a "Check for updates automatically" switch and
**Check now**. When a newer version exists, a calm banner offers **Update now**, **Later** (this session) and **Skip
this version** (remembered). Update now opens the notes, download size and the SHA-256 promise before anything runs.

**Nothing installs or restarts on its own.** The dialog lists work that must finish first (a running build or deploy,
a database operation) and disables **Update and restart** until it clears; the server checks again before starting.
Downloading shows progress; the installer is accepted only if the manifest signature verifies against the public key
built into the app, the URL points into this project's GitHub releases over HTTPS, and the size and SHA-256 match.
The helper script then closes the desktop window, installs silently and opens the new version. The updater is
desktop-only and not mounted in cloud, where a release is a deploys-the-new-image decision.

**Release tooling.** `scripts/sign-release.mjs` signs the update manifest with the private key kept outside the repo
(`~/.shipright-update/update-signing.key`, created by `scripts/new-update-key.mjs`); `scripts/publish-release.ps1`
builds the installer, signs the manifest and publishes installer + `.sha256` + `latest.json` + `latest.json.sig`.
The installer now uses `PrivilegesRequired=lowest` (per-user install under `%LOCALAPPDATA%`, so a silent update
needs no elevation).

**ZestFileUpload contrast fixed.** The upload drop zone shipped a white background with light theme text and a #333
label, which vanished into the card in the dark theme and made foreground and background indistinguishable. Its
label, drop zone, drag/hover, progress, error and queue rows are re-pointed at ShipRight's theme tokens in
`globals.css`, following the design language's rule for third-party widgets.

## 4.34.0 - a SQL script runs in cloud from the upload control, and database work finds the server's key

**The SQL Script Runner uploads the script from the person's computer.** Cloud does not mount the host file browser
(`/api/fs/*` is absent there, by design), so "From file" used to sit disabled in cloud. It is now the shared
`ZestFileUpload` control: choose a `.sql` file, it uploads to the ShipRight server, previews from there, and runs by
an upload token (never a file path). The upload lives in a company-scoped temporary folder, is at most 1 GB, expires
after two hours, and is deleted after the run or when the person changes file. Operator role is needed to upload or
read it back; in cloud mode `db/query` refuses a raw server-side `localSqlPath`.

**Database work resolves the project's server from the server record.** A project keeps its own snapshot of its
server, which can be empty or stale (database-only and imported projects often carry no SSH key there while the
linked server record has it). Queries, raw SQL, restores, container/database discovery and inference now read the
server record first, fixing `The script could not be uploaded to …: No SSH key is configured for this server.` when
the key is configured on the Server.

**The Windows installer's version can no longer drift.** `shipright.iss` still declared 4.30.0; it is now checked
against `version.txt` by the release tests alongside the assembly, package and lockfile versions.

## 4.33.0 - a failed backup says why, and every upload uses the same control

**A refused backup shows the database's own message.** A failed dump ("Backup command exited with code 2.") has
been wrapped with the `mysqldump`/`sqlcmd` error line and, when the error is an access denial, the next step: "Save
the database's root password again in this project's Database settings, then back up again." An empty dump is still
deleted, never kept as a backup.

**Every file upload is the shared Zest upload control.** The decrypt tool, project import, server file upload and
the file picker used raw `<input type="file">` elements or buttons that clicked hidden ones; in the Windows desktop
window those clicks did nothing. They now use `ZestFileUpload`: a labelled drop zone that opens the picker on click,
accepts drag-and-drop and works from the keyboard. The design language records it as the only upload control.

## 4.32.0 - Direct Deploy with images built elsewhere

- **Registry mode for Direct Deploy.** A project can now pull images a pipeline already pushed instead of building on
  the server. ShipRight logs in to Amazon ECR using the target's instance role, pulls the configured tag, verifies the
  images, records each service's digest and OCI revision label, and pins the running release by digest.
- **Rollback re-pulls missing digests.** A registry-mode rollback checks out the previous commit, pulls any missing
  digest-pinned images, and restores the exact release; cleanup keeps registry images safe.
- **Dry run and UI.** The deploy card asks who builds the images, dry runs show pulls with no build, release history
  shows per-service digests/revisions, and existing build-on-server projects keep their current settings unchanged.

ShipRight releases, newest first. The production runbook lives in `docs/runbooks/production.md`.

## 4.31.0 - the deploy card says where you are and what to do next

**Three steps, one highlighted.** A project being set up showed its settings, its problems and its buttons at once, so
the first thing to do was not visible. The card now names the steps - Repository, Compose file, Deploy - ticks the ones
that are done, and marks the one that is not.

**One sentence, then one button.** Under the steps is the next action in plain words ("Start with the repository address
and branch"), and until the project is set up the only primary action is **Open setup**. Deploy is not offered greyed
out with no reason.

**The form moved below the outcome.** Settings were the first thing on the card and the deploy action was under them;
now the state and the Deploy button come first and the settings panel sits last. It still opens by itself while the
project is not set up, and stays closed once it is.

## 4.30.0 - one build at a time, even when a connection dies

**A server-side lock, not just an in-memory one.** The build runs under `flock` in the project's state folder. A second
deploy is refused before it starts, with the holder's PID; it no longer queues behind a build that ShipRight lost track
of. The lock also works across ShipRight restarts and other machines.

**The build survives a dropped client, and can still be stopped.** The lock wrapper ignores `HUP`, so losing the SSH
connection no longer releases the lock while the build continues. Cancel/`TERM` kills the build's own process group,
and a cancel now also stops the remote build, not only the control-plane task. A failure or timeout does the same,
best effort, before the deploy is reported failed.

**The Deploy button knows.** It starts disabled while ShipRight asks the server whether a build is still running, stays
disabled while one is (naming the PID), and locks on the first click until that deploy ends or is cancelled — no rage
clicks, no second build.

## 4.29.0 - see the builds running on the server, and stop an orphan

**Server activity is visible without SSH.** Advanced settings now has **Show server activity**: the Docker Compose and
BuildKit processes that belong to this project, with PID, age and the command, and an **orphan** mark when no tracked
deploy owns them. That is how an interrupted deploy’s build, still running on the server, becomes visible.

**An orphan can be stopped, two clicks.** The stop targets the process group from a fresh listing; a PID that is not in
that listing is refused, so the browser cannot name an arbitrary process. Running services are not touched.

**Why this exists:** an interrupted deploy left its remote build running; it competed with the next attempt for the same
1 GB machine, and stopping it by hand also killed the attempt that was waiting on the same BuildKit step.

## 4.28.0 - cancel a deploy, and recover from one that cannot be reached

**A deploy can be cancelled.** While it runs, **Cancel deploy** stops it at the next safe point; the running release is
left as it is, the log says it was cancelled, and the build is recorded as **Aborted** instead of lingering as
“Deploying”. The cancel asks the exact task that holds the project lock, not whatever happens to be running.

**A stuck deploy can be recovered.** When a connection dies and its task can no longer be reached, the old task held
the project lock forever and **Recover** only said “busy”. The attention banner now offers **Force recover** (two
clicks): it cancels the abandoned task, drops its lease, then runs the normal recovery.

**A half-open SSH connection can no longer hang a deploy.** Each read has a 20-minute idle limit; build output is
continuous, so that much silence means the socket is dead. The deploy fails with a clear message instead of waiting
forever.

## 4.27.0 - a refused deploy clears the build cache, and you can clear it yourself

**A deploy that would be refused for disk space now clears the Docker build cache first and checks again.** It keeps
recent layers (`--keep-storage=2GB`) so the next build stays fast, and it removes no images: nothing tagged, running or
rollback-able is touched. The log says how much was reclaimed.

**If that is not enough, the message says what is using the space** (`docker system df`) instead of only refusing. A dry
run explains the same thing without changing anything.

**A quiet way to do it yourself.** Advanced settings now has a small **Clean build cache** action — same command, same
safety, no card or banner.

This is the only prune ShipRight sends. Image, system, volume and container prune remain forbidden, and the safety test
now allows the builder cache only with a keep-storage budget. The design note records the exception.

## 4.26.0 - stop the old deployment just long enough to take its ports, and put it back with one click

**A new release can take over from a hand-made deployment.** The Direct Deploy card lists the running containers on the
server that this project's releases do not own, with their images and published ports. The ones whose ports the compose
file needs are ticked by default; every other one is a deliberate opt-in, and **Select all** is there when the whole
old stack should go.

**The stop happens at the last moment.** Only after every image is built, and just before the new release starts, so the
old app keeps serving through the build. If anything after that fails, ShipRight starts the old containers again before
reporting the failure.

**Nothing is deleted, and turning it back on is one action.** Every stop is recorded on the server with the container
name and image. The project page shows what was stopped and offers **Turn legacy back on**, which starts them all.

**Only containers the server still sees as legacy are touched.** A name that no longer exists, or that has become part
of this project's release, is ignored; the browser can never ask ShipRight to stop an arbitrary container.

## 4.25.1 - a deploy's status and log survive a refresh

**A running deploy is visible again after a reload.** Opening the project, or reloading the page mid-deploy, now finds
the deploy that is already running, shows its status and log, and keeps the Deploy button disabled instead of offering
a second attempt that the server refuses as busy.

**The log is written while the deploy runs**, not only when it ends: at most every two seconds or every twenty lines,
and a step change is saved at once. A hard refresh, a second tab or a dropped live connection can no longer leave the
log empty.

**A port clash says what to do.** When a service cannot start because a port is taken, the message names the port and
the next step ("stop that container or publish a different port") instead of an empty parenthesis.

## 4.25.0 - no user-written scripts, safer server commands, and a simpler app

**ShipRight no longer runs scripts a person wrote.** Script resources can no longer be created, pipeline script steps
are refused, and the script deploy mode is refused with a message to choose GitCompose or EnvCompose. Scripts already
in storage remain there, unused. The decision is recorded as BRS section 21.

**Values that reach a server command are allow-listed.** Container names, database user and name, deploy folder,
branch and service are checked against permitted shapes, and database passwords are escaped before they reach a
command.

**The desktop app refuses API calls from other websites**, using `Origin` and `Sec-Fetch-Site`.

**Hosted file paths from a request are not trusted.** A path is accepted only when ShipRight made the key for the
caller's company or the company already saved it; SQL files on the ShipRight server cannot be run. Each company now
has its own backup key. The earlier shared key only reads older backups and is never exported.

**Navigation is simpler.** A new home checklist, command palette, projects page and shared UI pieces; inline styles
moved into CSS modules.

Still open and recorded in the BRS: DNS-rebinding protection and desktop sign-in are deferred, and hosted build-path
restrictions block only system and ShipRight folders.

## 4.24.0 - the database is proven, not guessed; env names can be re-read any time

**A bare connection string no longer becomes SQL Server by itself.** A settings file that says
`Server=localhost;Database=shop;…` fits SQL Server, MySQL, MariaDB and PostgreSQL. ShipRight now trusts only keys a
product uses and the others do not (for example `Initial Catalog`, `TrustServerCertificate`, `Uid`, `Host`,
`Username`). When the string stays ambiguous, the screen lists the four products and asks; the compose block is
written only after a choice. Passwords are never echoed as evidence.

**MySQL can be generated as MariaDB.** A MySQL signal (package, URI or connection string) offers MySQL and MariaDB;
choosing MariaDB writes `mariadb:11`, a `/var/lib/mysql` volume and `MARIADB_ROOT_PASSWORD` instead of the MySQL
block.

**An existing project can re-read its compose file.** Project → build-on-the-server settings now has **Add names from
the compose file** beside *Variables for compose*: it reads the selected file from the repository again, lists the
names it needs, and appends only missing ones. A value already typed is never replaced.

**Existing values sit beside new names instead of being overwritten.** The repository refresh lists each compose name
as **Kept · value set**, **New · fill in** or **Optional · compose has a default**, summarises the counts, and shows the
exact blank lines that will be added before anything is saved. This follows the diff-and-apply pattern used by Railway
(staged changes with an old/new diff) and change summaries grouped by added/updated/unchanged.

Build-time names are labelled separately: a variable used only inside a service's `build:` block is read while the
image is built, not when the app runs.

## 4.23.2 - no more "open DataReader", and env names ready to fill

**The database stop is fixed.** Long-running deploy endpoints return `202` and continue on a background task. That
task inherited the request's transaction ownership, so after the request committed it could use the shared connection
while another request was reading - "There is already an open DataReader associated with this Connection".

- Deploy/operation endpoints (`/api/jit/…`) no longer open a request transaction; they do not need one.
- Transaction ownership now carries a generation token. Once a transaction commits or rolls back, a task that
  inherited it can no longer bypass the database gate.
- An `open DataReader` is treated as a transient connection failure: the connection is replaced and the operation
  retried once, instead of leaving every later request poisoned.

**The environment box is populated from the compose file.** When Direct Deploy reads a compose file, every `${VAR}` the
file expects is listed in **Values your app needs**, ready to fill. Variables with a compose default are shown as
optional comments so an empty value cannot override the default; the generated supporting services add their password
placeholders. Existing values are never replaced; only missing names are appended.

## 4.23.1 - an existing project can ask its repository what changed

The project Overview now has **Check the repository**. It re-reads the branch the project deploys, and reports:

- **New buildable services** that were added since setup (Dockerfile and context included).
- **Supporting services the manifests now prove** - PostgreSQL, MySQL, SQL Server, Redis, MongoDB, RabbitMQ - with
  the evidence that caused each one.
- **A full compose file** when the branch has none, ready to copy or download.
- **The missing service blocks** when a compose file already exists; the project's file is never replaced.

It uses the project's own repository address and saved credential. Nothing is deployed or written; the person copies
the suggested block, or seeds a full file through the existing Direct Deploy flow.

## 4.23.0 - add the generated compose to the repository, with the stack it needs

When a repository has nothing to build, the wizard no longer stops at copy and download. **“Add it to my
repository”** writes the generated compose file through GitHub, with a preview of the commit message and the file.

- A **pull request on a new branch** is the default; a direct commit to the deploy branch is a second, explicit choice.
- The token needs `Contents: write` (and `Pull requests: write` for the PR path). A read-only token is refused with
  that sentence, not a stack trace.
- It never overwrites an existing file, never touches another path, never force-updates a branch, and reports protected
  branches, moved branches and missing scopes plainly.
- After a direct commit the wizard re-reads the branch; after a PR it shows the pull-request address.

**A stack scan fills in the supporting services the manifests prove.** Only explicit files are read - `.env.example`,
`appsettings*.json`, `package.json`, `*.csproj`, `requirements.txt`, `go.mod`, Gemfile, `pom.xml`/Gradle,
`schema.prisma` - and every result carries its evidence (“.env.example mentions DATABASE_URL=postgres…”).

- PostgreSQL, MySQL, SQL Server, Redis, MongoDB and RabbitMQ are detected from common drivers, URLs and connection
  strings.
- The generated compose gains each selected service with a persistent named volume, no published host port, and a
  password placeholder from the project's environment - never a secret in the file. SQL Server carries the explicit
  `ACCEPT_EULA: "Y"` decision.
- Source files and README prose are not evidence. Existing compose files are never duplicated; the scan is shown as a
  hint only.

## 4.22.0 - the branch you choose is the branch it reads, and a public address you can trust

**Direct Deploy now reads the branch you actually chose.** `/api/git/inspect` takes a branch, and the wizard re-reads
the repository when the branch changes. It shows the default branch, the branch that was read, and a warning when the
two differ, with “Use default”. A branch chip list comes from the repository’s own branches.

- **Dockerfiles are visible.** The “What we found” screen lists every Dockerfile with its full path, and the notes from
  the read. Dockerfile detection also accepts `api.Dockerfile` and `app.dockerfile`, not only names starting with
  `Dockerfile`.
- **Template and tool folders are skipped** (`.devteam`, `node_modules`, `vendor`, `bin`, `obj`, …) with a note, so a
  pack template cannot be mistaken for the app.
- **Generated compose service names are unique** when two Dockerfiles share a last folder.
- **A truncated GitHub tree is reported**, never presented as a complete list.
- Empty results name the branch that was read instead of saying “this repository has no Dockerfile”.

**Public HTTPS is now a managed option.** A server can carry a **base domain** (`apps.example.com`). A Direct Deploy
of a web app then offers `project-name.apps.example.com`, with an override for the hostname, service and container
port, and stays **private unless the person turns it on**. When turned on:

- The deploy publishes the chosen service on a stable loopback port (`127.0.0.1:20xxx`), in the generated override,
  so the app’s own compose file still needs no proxy service.
- ShipRight installs one shared Caddy per server (host networking, persistent certificate/config volumes), writes the
  site list for every public project on that server, validates the Caddyfile, and reloads it. HTTP/3, automatic
  HTTP→HTTPS and WebSocket support come from Caddy.
- If anything already listens on 80/443, ShipRight refuses to fight it and reports that the existing front door was
  left alone. A failed config is restored to the previous one.
- Privacy is the default: no base domain, no hostname, no public port, no proxy.

Remaining deliberately not in this release: HSTS/preload, per-project proxy headers, immediate proxy removal when
networking is turned off without a deploy, and an access-log viewer.

## 4.21.1 — a terminal that says it is opening, and keeps itself alive

Opening a shell can take a few seconds while SSH signs in, so the terminal now shows a spinner and “Opening a terminal
on …” instead of a blank rectangle, then gets out of the way. A reconnect shows the same overlay with the countdown and
a “Reconnect now” button.

- **Kept alive, not quietly dropped.** SSH keepalives every 30 s, plus a small ping every 25 s. If nothing at all
  arrives for 70 s the socket is treated as dead, which catches half-open connections that never fire `onclose`.
- **Reconnects on its own**, immediately first and then 2 s, 5 s, 10 s and 20 s (five attempts), keeping the scrollback
  on screen. **Disconnect** is there when you want it to stop; **Reconnect** starts a fresh one.
- A server that explains why it cannot start (no key, no host) is not retried in a loop — the reason stays on screen.

**Quick commands no longer know what ShipRight runs.** They now describe what a server is doing: what is running, logs
from the newest container, logs from the last stopped container, why a container stopped (name, exit code, OOM),
memory and disk, listening ports, and — when a project folder is known — `docker compose ps` and the images to deploy.
Where a container is needed the shell picks it (`docker ps -lq`, `status=exited`) instead of naming `shipright-db` or
`shipright-app`.

## 4.21.0 — a real terminal, and Direct Deploy first

**Terminals are real terminals now.** The one-command-at-a-time box is replaced by an xterm.js screen over a single SSH
pseudo-terminal, on both servers and projects. Prompts, colours, curses, Tab completion, Ctrl-C and resizing behave as
they do in ssh; a `cd`, an exported variable or a running process is still there for the next thing typed. Quick
commands type into that same shell instead of starting a new one. A dropped connection keeps its scrollback and offers
Reconnect; Copy, Download and Clear work on what is on screen.

**Direct Deploy is the front door, without removing anything.**

- Server settings lead with what is needed to connect: name, address, user, folder and key. Tailscale appears only when
  a private network is in use. Remote deploy (EC2) is collapsed under an “Optional” disclosure.
- Project settings put the hand-written build surface — services, git, watch, timeouts — behind one “Build settings”
  disclosure. A project that uses Direct Deploy hides the legacy “Build & Deploy” tab behind a single “Advanced” link;
  the legacy Deploy tab was already hidden in that case. Every field and every screen is still there.
- The Projects page groups render correctly now: their styles live with the page instead of in an unimported copy,
  and the collapse control is a drawn chevron on a full-row target with a soft hover and a gentle reveal.

### Groups, and saving older projects

The group styles were written into a second, unimported `ProjectList.module.css`, so every group and its side pane
rendered with no classes at all. They live with the page now, and a test compares the classes the page asks for with
the ones its CSS module defines, so that cannot happen silently again.

The collapse control is rebuilt rather than restyled: one drawn chevron that turns a quarter turn, a full-row hit area
with a soft hover, the project count kept quiet on the right, and a gentle reveal when a group opens. Nested groups sit
behind a hairline. The group pane matches the other side panes — roomy fields, a real focus ring and actions that line
up.

Saving an older project no longer fails with "SSH key path is required" when the project points at a server whose record
already has the key. The project picks up the blank connection details from that record; details it already carries are
never overwritten.

## 4.20.1 — the key comes as a command you can paste, and cloud projects save

The New server pane used to show the public key and tell you to add it on the server. That assumes you know where
`authorized_keys` lives. It now shows the whole one-line command — makes `~/.ssh`, adds the key once, fixes permissions
— with a **Copy the command** button, so the next step is paste-into-a-terminal and Enter. The bare key is still there
under "Just the key".

Creating the first project in a cloud install failed with a server error. Project ids were readable slugs there, but
the company-scoped store keys on a GUID and threw "Unrecognized Guid format" while saving. Cloud projects now get a
GUID id; desktop keeps its readable slug.

## 4.20.0 — add a server while setting up a database, and reuse it

The Database flow no longer needs a server to exist first. A **New server** side pane records the server (name,
address, user, folder) and makes ShipRight's own key for it — nothing is connected, installed or deployed. It then
shows the public key to add to the server when the person is next on it, and uses the server.

- The same pane is available from the Direct Deploy target step ("Set up a new server"), so one server record serves
  both apps and databases instead of the app flow quietly creating its own.
- The pane is honest about the missing step: until the key is authorized, checks and deploys say the server is not
  reachable, and the server's own page offers the connection test.
- Setting up a second project against a server whose managed key is already authorized no longer clears that flag when
  the same key path is sent.

## 4.19.0 — project groups, and a home for a database

Projects can now be listed in **groups**: one optional group per project, one level of nesting in the model, shown as
collapsible sections with a count and a stable colour. Groups are navigation only — no settings, secrets or
permissions move with a project. Deleting a group needs a destination (move its projects, or ungroup them); a project
pointing at a group that no longer exists appears under Ungrouped rather than disappearing. A save that does not
mention a group keeps the one the project had, so the older edit screen cannot pull a project out by accident.

**New Project** starts with the outcome:

- **Deploy an app** — the Direct Deploy wizard as before, whose review now lists what the project gets (builds and
  rollback, logs and a terminal, a Database tab when the compose file has a database, monitoring).
- **Database** — adopts a database that is already running on one of your servers. It records the container, provider
  and backup retention, and creates a project with no code: no Direct Deploy tab, and an overview that says so. It
  does not install or change the database.

## 4.18.1 — the probe reads one line, not the whole advertisement

The probe from 4.18.0 buffered the entire ref advertisement before looking at it. A large repository
(`gitlab-org/gitlab` has thousands of refs) took longer than the 8-second budget, so a perfectly reachable host was
reported as "could not reach". It now opens the response with `ResponseHeadersRead` and reads only the first 64 bytes,
which is all it needs. A regression test uses a stream that refuses to give a second byte.

## 4.18.0 — probe an unknown repository instead of guessing

A GitLab, Bitbucket or self-hosted address got "That does not look like a repository address", which was both wrong
and a dead end. ShipRight now asks the address itself before saying anything.

- when ShipRight has no provider for an address, it makes **one read-only request** to git's smart-HTTP discovery
  endpoint (`/info/refs?service=git-upload-pack`), with the token if one was given. No clone, no `git` binary.
- the message now names what is actually true: *this is a git repository, but only GitHub and Azure DevOps can be
  read today* / *this is a private repository and the token could not read it* / *no git repository was found there* /
  *ShipRight could not reach `<host>`*.
- a string that is not an address at all still gets the plain "paste the address you use with git clone".
- an SSH address is never probed (there is nothing to ask over HTTP); the message says to use the https address.
- GitHub and Azure DevOps never probe: their provider call already answers, so a supported repository pays nothing.

## 4.17.0 — Azure DevOps repositories in Direct Deploy

The wizard refused a Visual Studio / Azure DevOps clone address with "That does not look like a repository address".
Azure is now a first-class repository provider beside GitHub, so an organisation's Azure repository can be set up the
same way as a GitHub one.

- understood addresses: `https://dev.azure.com/{org}/{project}/_git/{repo}`,
  `https://{org}.visualstudio.com/DefaultCollection/{project}/_git/{repo}` (the `DefaultCollection` part is optional)
  and `git@ssh.dev.azure.com:v3/{org}/{project}/{repo}`
- the repository, its branches, its file tree and a single file are read through the Azure DevOps REST API; the
  token is sent as HTTP Basic with an empty user, which is what Azure expects, and is never stored or returned
- Azure answers a missing or expired token with a sign-in page and **203**, which is a 2xx: that is now reported as
  "Azure DevOps asked for sign-in" instead of crashing while parsing HTML as JSON
- the saved-token domain is the address's own host (`dev.azure.com` or `{org}.visualstudio.com`), so an Azure PAT is
  offered only for Azure repositories
- the inspector's unsupported-address message now names both providers

## 4.16.0 — Direct Deploy, and a cloud host that keeps its own files to itself

**Security.** A signed-in workspace Admin could reach the machine running a hosted ShipRight and read any file it can
read (the session-signing keys and the database connection among them), write any file it can write, and open SSH to
any host with any key on it. Every route that acts on that machine is now mounted only in desktop mode: file-system
browse/read/upload, remote-folder creation, project-from-folder setup and adoption, path refresh, host shutdown,
system repair, Docker clean-up, disk jobs, WSL disk, host swap and elevation. The route table is pinned by a test that
builds it from the same function the server uses.

- a cloud project can no longer name a folder on the host (new or moved; an existing one is left as it is so it can
  still be renamed)
- a server's file browser now needs Operator, because `.env` and keys are secrets
- reading and cleaning build images on the host is desktop only

**Direct Deploy** is the name of the deploy method everywhere in the product; the internal id stays `jit`.

- **New project is one full-page wizard**: repository → what we found → server → review → create, then a dry run and
  Deploy now. It reads the repository without cloning and never asks for a folder.
- the warehouse of older doors is closed in the product: Smart Mode, the folder-based New Project pane and the
  Bootstrap menu entry. The side pane now edits an existing project only.
- a repository with Dockerfiles but no compose file is offered a generated one to copy in, instead of a dead end.
- the wizard picks an existing server or makes a new one, so a repeated setup no longer creates a duplicate server.
- the **Direct Deploy tab opens on the deploy action**, not on settings: once a project is set up its configuration folds
  into a one-line summary (`owner/repo · branch · compose file`) and opens only when asked; an unconfigured project
  opens it, because there is nothing to deploy yet.
- Resources uses the shared tab bar, and `?tab=credentials` (or any tab) now opens that tab instead of always landing on
  Docker Registries. Credentials are grouped by domain, so a saved token has a host and an account name.
- an access token can be **saved to Resources** from the wizard, with a name and the host it belongs to, so several
  repositories share one token instead of each project holding a copy. The pasted token leaves the page, the saved
  value is never returned, and a saved credential is refused on any other host. Reading a repository can use a saved
  credential (Admin only) without the value ever leaving the server.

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
