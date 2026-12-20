# Deploying images that CI built

Status: implemented in 4.32.0 (digest pinning, Direct Deploy registry mode and private ECR pulls using the target's
instance role). Written 14 December 2026.

## The problem

Direct Deploy builds every service on the project's own server. For Lucent Ledger that server has ~950 MB of RAM, and
`next build` peaks above 2 GB: every attempt ended in `FATAL ERROR: Reached heap limit`, `ENOSPC`, or an SSH session
that dropped mid-build. The 1 GB host is the wrong place to compile a Next.js app, and it always will be.

The images are now built by a pipeline (`docs/ci-images.md` in CompanyMan) on a hosted agent and pushed to Docker Hub
with two immutable tags: the version in `version.txt` and the short commit SHA. What is missing is a deploy that pulls
those tags instead of compiling them.

## The decision

Direct Deploy gains one more mode: **images built elsewhere**. A project in this mode:

- has no build step at all: the deploy starts with `docker compose pull`, not `docker compose build`;
- pins each service to the tag CI published for the commit being deployed;
- keeps everything else: the health gate, the release history, rollback, legacy takeover, cancel and recover.

The deployer stays ShipRight. CI builds; ShipRight judges, proves and can roll back. CI never gets SSH access to the
server.

## How it fits the existing shape

The deployer already knows how to pull: services in a compose file with no `build:` section are pulled when the image is
missing (`JitDeployer.EnsureOtherImagesAsync`). The tag plumbing already exists too: `ComposeOverride` writes
`image: ${LUCENT_LEDGER_FRONTEND_TAG:-nyingi/lucent-ledger-frontend:latest}` for every service, and the bindings hold the
value. What changes is the *value* and the *step*:

| | build on the server | images built elsewhere |
|---|---|---|
| release tag | `r12-ab8b4a9` (ShipRight numbers it) | `r12-ab8b4a9`, kept for display |
| image tag passed to compose | `r12-ab8b4a9` | `ab8b4a9` (the tag CI published) |
| phase before the swap | `Building` → `docker compose build` | `Pulling` → `docker compose pull` |
| verification | `docker image inspect` each ref | the same, after the pull |
| rollback | previous `rN-sha` images, already on disk | previous SHA tag, pulled if pruned |

`ReleaseRecord.Images` already stores the exact image references of a release, so rollback needs no new state: it
restarts the previous record's refs. A pruned image is pulled again, which is the point of immutable registry tags.

## What has to change

1. **Config** (`JitDeployConfig`, `JitDeployMapper`): `ImageSource: BuildOnServer | Registry`, and per service the image
   reference (already `JitService.ImageRef`) plus, optionally, the registry credential.
2. **Preflight** (`ComposeConfig.CheckBuilds`): for a registry service, require the compose `image:` line to use the
   service's tag variable and require **no** `build:` section; the message names the line to change.
3. **Deploy** (`JitDeployer.DeployCoreAsync`): when `ImageSource == Registry`, skip the build, run
   `docker compose pull <services>` under the same server-side lock (a pull is fast but not free), verify the images,
   then continue to the existing swap and health gate. Phase `Pulling` is a new `DeployPhase` value, so the card can say
   "Downloading the images CI built" instead of "Building".
4. **Rollback/prune**: keep the last N releases' refs; never delete an image the current or previous release needs. The
   existing retention already reasons in releases, so this is mostly a check that pruning does not assume local builds.
5. **UI**: the setup form asks one extra question, in plain words: *Who builds the images?* — **ShipRight, on the
   server** (default, the current behaviour) or **My pipeline** (then a repository tag rule, default: the commit SHA).
   Nothing else on the card changes; the steps become Repository → Compose file → Images → Deploy.
6. **Dry run** (`JitDryRun`): in registry mode the plan lists the exact image tags it would pull and says it will not
   build.

## Safety rules that stay locked

- A dry run changes nothing: in registry mode it resolves the tags and reports them without pulling.
- The security floor is unchanged: the images are built from the same commit by a pipeline that ran the tests first;
  the deploy still records the exact commit SHA and the image digests.
- No automatic production deploy of security fixes. The pipeline publishes; a human presses Deploy.
- The health gate, the settle time and the rollback path are identical in both modes. A mode that could not roll back
  would not be offered.

## Tests to write first

- A registry-mode deploy runs no build command, and pulls exactly the services it will replace (`JitCommands` text).
- The image tag passed to compose is the commit SHA, while the release tag stays `rN-sha`.
- A compose file whose `image:` line ignores the tag variable is refused before anything is pulled, with the line named.
- Rollback to a previous registry release pulls the previous tag if it is not on disk, and starts it.
- A pull failure leaves the running release untouched and reports the registry's message.

## Not in this change

- Other private registries beyond Amazon ECR instance-role login.
- Signing or SBOM attestation of the pulled images. The security monitor is SBOM-first; image digests are the first step.
- A deploy webhook: a human still presses Deploy.
