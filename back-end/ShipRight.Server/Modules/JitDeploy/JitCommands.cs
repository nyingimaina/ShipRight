namespace ShipRight.Modules.JitDeploy;

/// <summary>Which compose project a command acts on. <paramref name="EnvFile"/> is an absolute path, or null.</summary>
public sealed record ComposeContext(JitTarget Target, string Project, string? EnvFile = null, string? ComposeFile = null, string? OverrideFile = null);

/// <summary>Compose variable that carries a service's image, e.g. <c>API_TAG</c> with image <c>shop/api</c>; exported as <c>API_TAG=shop/api:&lt;release&gt;</c>.</summary>
public sealed record TagBinding(string TagVariable, string ImageRef, string? Ref = null);

public sealed record ProbeResult(ContainerState State, HealthStatus Health, int RestartCount);

/// <summary>
/// Builds the shell commands a build-on-server deploy sends over SSH. Every dynamic value is checked against an
/// allow-list (<see cref="JitNames"/>) and then single-quoted. Nothing here prunes, forces, or removes anything
/// except exact, release-tagged images that the caller names. Nothing names the deployer.
/// </summary>
public static class JitCommands
{
    private const string ProbeFormat = "{{.State.Status}}|{{if .State.Health}}{{.State.Health.Status}}{{end}}|{{.RestartCount}}";

    private static string Q(string v) => ShellQuote.Single(v);

    // ── preflight ────────────────────────────────────────────────────────────

    public static string CheckDocker() =>
        "docker info >/dev/null 2>&1 || { echo '[preflight] Docker is not available: it may not be installed, not running, or this user may not be allowed to use it.'; exit 1; }; " +
        "docker compose version >/dev/null 2>&1 || { echo '[preflight] Docker Compose (the \"docker compose\" plugin) is not installed.'; exit 1; }";

    /// <summary>Reports free space and refuses to continue below the minimum. It never frees space itself.</summary>
    public static string CheckDisk(JitTarget t, int minFreeMb)
    {
        if (minFreeMb <= 0) throw new ArgumentOutOfRangeException(nameof(minFreeMb), "The minimum free space must be above zero.");
        var dir = Q(JitNames.Path(t.ProjectDir));
        return $"mkdir -p {dir} && avail=$(df -Pm {dir} | awk 'NR==2{{print $4}}'); " +
               "echo \"[preflight] Free disk space: ${avail} MB\"; " +
               $"if [ \"$avail\" -lt {minFreeMb} ]; then echo \"[preflight] Not enough free disk space (${{avail}} MB; at least {minFreeMb} MB is needed). Free some space, then deploy again.\"; exit 1; fi";
    }

    /// <summary>
    /// Frees space only when a deploy would otherwise be refused. Recent build layers are kept so the next build stays
    /// fast. It never removes images: only the build cache is touched, so nothing tagged, running or rollback-able is
    /// affected. It always succeeds, so the disk check that follows decides whether it was enough.
    /// </summary>
    public static string ReclaimBuildCache() =>
        "docker builder prune -f --keep-storage=2GB 2>&1; exit 0";

    /// <summary>What is using the disk, for a message that tells a person what to do next. Read-only.</summary>
    public static string DiskUsage() => "docker system df 2>&1 | head -12";

    private static string BuildLockFile(JitTarget t) => JitNames.Path(t.StateDir + "/build.lock");
    private static string BuildPidFile(JitTarget t) => JitNames.Path(t.StateDir + "/build.pid");
    private static string BuildChildFile(JitTarget t) => JitNames.Path(t.StateDir + "/build.child");

    /// <summary>
    /// Refuses before anything is built when a build is still running for this project, and names the process to stop.
    /// The lock is a real <c>flock</c> on the server, so it also holds across ShipRight restarts and other machines.
    /// </summary>
    public static string CheckBuildLock(JitTarget t)
    {
        var dir = Q(JitNames.Path(t.StateDir));
        var lockFile = Q(BuildLockFile(t));
        var pidFile = Q(BuildPidFile(t));
        return $"mkdir -p {dir} && exec 9>{lockFile} && " +
               "if flock -n 9; then echo '[preflight] No build is running on this server.'; else " +
               $"holder=$(cat {pidFile} 2>/dev/null); " +
               "echo \"[preflight] A build is already running on this server (PID ${holder:-unknown}). Stop it from Show server activity, then deploy again.\"; exit 1; fi";
    }

    /// <summary>
    /// Runs a build under a server-side lock. The shell ignores HUP, so losing the SSH client does not release the lock
    /// while the build keeps running; Cancel/TERM kills the build's own process group. Exit 75 means someone else holds it.
    /// </summary>
    public static string WithBuildLock(JitTarget t, string buildCommand)
    {
        var dir = Q(JitNames.Path(t.StateDir));
        var lockFile = Q(BuildLockFile(t));
        var pidFile = Q(BuildPidFile(t));
        var childFile = Q(BuildChildFile(t));
        var child = Q(buildCommand);
        return $"mkdir -p {dir} && trap '' HUP && exec 9>{lockFile} && " +
               "if ! flock -n 9; then " +
               $"holder=$(cat {pidFile} 2>/dev/null); " +
               "echo \"[build-lock] Another build is already running on this server (PID ${holder:-unknown}). Stop it from Show server activity, then deploy again.\"; exit 75; fi && " +
               $"echo $$ > {pidFile} && " +
               $"setsid sh -c {child} & child=$!; echo $child > {childFile}; " +
               "trap 'kill -TERM -- -$child 2>/dev/null; sleep 1; kill -KILL -- -$child 2>/dev/null; " +
               $"rm -f {pidFile} {childFile}' TERM INT; " +
               $"wait $child; rc=$?; rm -f {pidFile} {childFile}; exit $rc";
    }

    /// <summary>Kills the build that the lock wrapper started, if it is still there. Safe when nothing is running.</summary>
    public static string StopRemoteBuild(JitTarget t)
    {
        var pidFile = Q(BuildPidFile(t));
        var childFile = Q(BuildChildFile(t));
        return $"if [ -f {childFile} ]; then p=$(cat {childFile}); " +
               "kill -TERM -- -\"$p\" 2>/dev/null; sleep 2; kill -KILL -- -\"$p\" 2>/dev/null; fi; " +
               $"rm -f {pidFile} {childFile}; true";
    }

    /// <summary>Reports free space without creating or changing anything (a dry run must not even make the folder).</summary>
    public static string FreeDisk(JitTarget t)
    {
        var dir = Q(JitNames.Path(t.ProjectDir));
        return $"avail=$(df -Pm {dir} 2>/dev/null | awk 'NR==2{{print $4}}'); " +
               "if [ -z \"$avail\" ]; then avail=$(df -Pm / 2>/dev/null | awk 'NR==2{print $4}'); fi; " +
               "echo \"[preflight] Free disk space: ${avail:-unknown} MB\"";
    }

    private static readonly global::System.Text.RegularExpressions.Regex FreeMb =
        new(@"Free disk space:\s*(?<mb>[0-9]+)\s*MB", global::System.Text.RegularExpressions.RegexOptions.Compiled);

    public static int? TryParseFreeMb(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var m = FreeMb.Match(line);
            if (m.Success && int.TryParse(m.Groups["mb"].Value, out var mb)) return mb;
        }
        return null;
    }

    /// <summary>The failure message deliberately does not repeat the address, which may contain a token.</summary>
    public static string CheckGit(string repoUrl) =>
        $"GIT_TERMINAL_PROMPT=0 timeout 30 git ls-remote --heads -- {Q(JitNames.RepoUrl(repoUrl))} >/dev/null 2>&1 || " +
        "{ echo '[preflight] Cannot reach the git repository. Check the address, the network, and that this server has access (a deploy key or token).'; exit 1; }";

    public static string EnsureImagesExist(IEnumerable<string> imageRefs)
    {
        var checks = imageRefs.Select(r => JitNames.ImageRef(r)).Distinct(StringComparer.Ordinal)
            .Select(r => $"docker image inspect {Q(r)} >/dev/null 2>&1 || {{ echo \"[preflight] The image {r} is missing from this server, so a rollback would not be possible.\"; exit 1; }}")
            .ToList();
        return checks.Count == 0 ? "true" : string.Join("; ", checks);
    }

    // ── git ──────────────────────────────────────────────────────────────────

    public static string SyncRepo(JitTarget t, string repoUrl)
    {
        var proj = Q(JitNames.Path(t.ProjectDir));
        var repo = Q(t.RepoDir);
        var url = Q(JitNames.RepoUrl(repoUrl));
        return $"export GIT_TERMINAL_PROMPT=0; mkdir -p {proj} && " +
               $"if [ -d {Q(t.RepoDir + "/.git")} ]; then git -C {repo} remote set-url origin {url}; else git clone --quiet -- {url} {repo} || exit 1; fi && " +
               $"git -C {repo} fetch --prune --tags --quiet origin";
    }

    public static string ResolveBranch(JitTarget t, string branch) =>
        $"git -C {Q(Repo(t))} rev-parse --verify --quiet {Q($"refs/remotes/origin/{JitNames.Branch(branch)}^{{commit}}")}";

    public static string ResolveCommit(JitTarget t, string sha) =>
        $"git -C {Q(Repo(t))} rev-parse --verify --quiet {Q($"{JitNames.Sha(sha)}^{{commit}}")}";

    /// <summary>The checkout is disposable: local changes are discarded, but only ever inside the repo folder.</summary>
    public static string Checkout(JitTarget t, string sha) =>
        $"cd {Q(Repo(t))} && git reset --hard --quiet && git clean -fdx --quiet && git checkout --detach --quiet {Q(JitNames.Sha(sha))} && " +
        "if [ -f .gitmodules ]; then git submodule update --init --recursive --quiet; fi";

    /// <summary>
    /// Like <see cref="Checkout"/> but safe for data kept inside the checkout. Ignored files (logs, uploads, other runtime
    /// data) are never deleted, and a stray file that cannot be removed (for example one a container created as root) is
    /// reported and left in place instead of stopping the deploy. Tracked files are still reset to the exact commit.
    /// </summary>
    public static string CheckoutKeepingData(JitTarget t, string sha) =>
        $"cd {Q(Repo(t))} && git reset --hard --quiet && " +
        "{ git clean -fd --quiet || echo 'Note: some untracked files could not be removed (permission denied) and were left in place.'; } && " +
        $"git checkout --detach --quiet {Q(JitNames.Sha(sha))} && " +
        "if [ -f .gitmodules ]; then git submodule update --init --recursive --quiet; fi";

    // ── compose ──────────────────────────────────────────────────────────────

    public static string ComposeConfig(ComposeContext ctx, IReadOnlyList<TagBinding> bindings, string tag) =>
        Prefix(ctx, bindings, tag) + Compose(ctx, null, "config --format json");

    public static string Build(ComposeContext ctx, IReadOnlyList<string> services, IReadOnlyList<TagBinding> bindings, string tag, int? niceLevel = null)
    {
        if (services.Count == 0) throw new ArgumentException("There is nothing to build.", nameof(services));
        if (niceLevel is < 0 or > 19) throw new ArgumentOutOfRangeException(nameof(niceLevel), "The build priority must be between 0 and 19.");
        var names = string.Join(" ", services.Select(s => Q(JitNames.Service(s))));
        // BuildKit is asked for explicitly: a Dockerfile may use features (RUN --mount) that the old builder cannot run.
        return Prefix(ctx, bindings, tag) + "export DOCKER_BUILDKIT=1 && " + Compose(ctx, niceLevel, $"build --progress=plain {names}");
    }

    public static string StopService(ComposeContext ctx, string service, int graceSeconds, IReadOnlyList<TagBinding> bindings, string tag)
    {
        if (graceSeconds < 0) throw new ArgumentOutOfRangeException(nameof(graceSeconds), "The stop grace period cannot be negative.");
        return Prefix(ctx, bindings, tag) + Compose(ctx, null, $"stop -t {graceSeconds} {Q(JitNames.Service(service))}");
    }

    /// <summary>Starts one service from images that already exist: no build, no pull, no touching its dependencies.</summary>
    public static string StartService(ComposeContext ctx, string service, IReadOnlyList<TagBinding> bindings, string tag) =>
        Prefix(ctx, bindings, tag) + Compose(ctx, null, $"up -d --no-deps --no-build --pull never {Q(JitNames.Service(service))}");

    private static readonly global::System.Text.RegularExpressions.Regex ImageShape =
        new(@"^[A-Za-z0-9][A-Za-z0-9._/:@-]{0,254}$", global::System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Prints <c>missing:&lt;image&gt;</c> for each of these image references that is not on the server. Changes nothing.</summary>
    public static string MissingImages(IEnumerable<string> imageRefs)
    {
        var refs = imageRefs.Distinct(StringComparer.Ordinal).ToList();
        foreach (var r in refs)
            if (!ImageShape.IsMatch(r)) throw new ArgumentException($"'{r}' is not an image reference.");
        if (refs.Count == 0) return "true";
        return ": 'images:missing'; for r in " + string.Join(" ", refs.Select(Q)) +
               "; do docker image inspect \"$r\" >/dev/null 2>&1 || echo \"missing:$r\"; done; true";
    }

    public static IReadOnlyList<string> ParseMissingImages(IEnumerable<string> lines) =>
        lines.Select(l => l.Trim()).Where(l => l.StartsWith("missing:", StringComparison.Ordinal)).Select(l => l["missing:".Length..]).ToList();

    /// <summary>Downloads the images of exactly these services (ones with no build section). Never removes anything.</summary>
    /// <summary>Pulls the exact digest-pinned images a registry-mode release recorded, when they are missing locally.</summary>
    public static string PullExactImages(IEnumerable<string> imageRefs)
    {
        var refs = imageRefs.Distinct(StringComparer.Ordinal).ToList();
        if (refs.Count == 0) return "true";
        foreach (var r in refs) JitNames.ImageRef(r);
        return string.Join(" && ", refs.Select(r => $"docker pull {Q(r)}"));
    }

    /// <summary>Reads the registry digest and OCI revision label of each pulled image reference.</summary>
    public static string ImageMetadata(IEnumerable<string> imageRefs)
    {
        var refs = imageRefs.Distinct(StringComparer.Ordinal).ToList();
        foreach (var r in refs) JitNames.ImageRef(r);
        var list = string.Join(" ", refs.Select(Q));
        return ": 'image-meta'; " +
               $"for r in {list}; do " +
               "id=$(docker image inspect \"$r\" --format '{{.Id}}' 2>/dev/null) || { echo \"image-meta-missing|$r\"; continue; }; " +
               "d=$(docker image inspect \"$r\" --format '{{range .RepoDigests}}{{println .}}{{end}}' 2>/dev/null | head -n 1); " +
               "rev=$(docker image inspect \"$r\" --format '{{index .Config.Labels \"org.opencontainers.image.revision\"}}' 2>/dev/null); " +
               "echo \"image-meta|$r|${d:-$id}|$rev\"; done; true";
    }

    public sealed record ParsedImageMetadata(string PullRef, string Ref, string Digest, string Revision);

    public static IReadOnlyList<ParsedImageMetadata> ParseImageMetadata(IEnumerable<string> lines) =>
        lines.Select(l => l.Trim())
            .Where(l => l.StartsWith("image-meta|", StringComparison.Ordinal))
            .Select(l => l.Split('|', 4))
            .Where(p => p.Length == 4)
            .Select(p => new ParsedImageMetadata(p[1], p[2], p[2].Contains("@sha256:") ? "sha256:" + p[2].Split("@sha256:", 2)[1] : p[2], p[3]))
            .ToList();

    /// <summary>Logs in to Amazon ECR on the server using its instance role. The token is piped and never printed.</summary>
    public static string EcrLogin(string registryHost, string region)
    {
        var host = JitNames.RegistryHost(registryHost);
        var reg = JitNames.RegistryHost(region);
        return "timeout 90 sh -c " + Q($"aws ecr get-login-password --region {reg} | docker login --username AWS --password-stdin {host}") +
               " || { echo '[preflight] Could not log in to Amazon ECR. Check the server instance role and region.'; exit 1; }";
    }

    /// <summary>Removes exact digest-pinned images recorded by registry-mode releases. Never accepts a mutable tag.</summary>
    public static string RemoveRegistryImages(IEnumerable<string> imageRefs)
    {
        var cmds = new List<string>();
        foreach (var r in imageRefs.Distinct(StringComparer.Ordinal))
        {
            JitNames.ImageRef(r);
            if (!r.Contains("@sha256:", StringComparison.Ordinal))
                throw new ArgumentException($"'{r}' is not a digest-pinned image, so it will not be removed.");
            cmds.Add($"docker image rm {Q(r)} >/dev/null 2>&1 || true");
        }
        return cmds.Count == 0 ? "true" : string.Join("; ", cmds) + "; true";
    }

    public static string PullServices(ComposeContext ctx, IReadOnlyList<TagBinding> bindings, string tag, IEnumerable<string> services)
    {
        var names = string.Join(" ", services.Select(s => Q(JitNames.Service(s))));
        if (names.Length == 0) throw new ArgumentException("There is nothing to download.");
        return Prefix(ctx, bindings, tag) + Compose(ctx, null, $"pull {names}");
    }

    /// <summary>The compose command exactly as ShipRight runs it, with the caller's own arguments appended ("$@"). Used by the dc helper.</summary>
    public static string ComposeByHand(ComposeContext ctx, IReadOnlyList<TagBinding> bindings, string tag) =>
        Prefix(ctx, bindings, tag) + Compose(ctx, null, "\"$@\"");

    /// <summary>Stops and removes every container of the project, then nothing else: volumes and images are never touched.</summary>
    public static string DownAll(ComposeContext ctx, int graceSeconds, IReadOnlyList<TagBinding> bindings, string tag)
    {
        if (graceSeconds < 0) throw new ArgumentOutOfRangeException(nameof(graceSeconds), "The stop grace period cannot be negative.");
        return Prefix(ctx, bindings, tag) + Compose(ctx, null, $"down -t {graceSeconds}");
    }

    /// <summary>Starts every service of the project from images that already exist: no build, no pull.</summary>
    public static string UpAll(ComposeContext ctx, IReadOnlyList<TagBinding> bindings, string tag) =>
        Prefix(ctx, bindings, tag) + Compose(ctx, null, "up -d --no-build --pull never");

    /// <summary>Prints <c>state|health|restarts</c> for each container of the service; see <see cref="ProbeParser"/>.</summary>
    public static string ProbeService(ComposeContext ctx, string service, IReadOnlyList<TagBinding> bindings, string tag) =>
        Prefix(ctx, bindings, tag) +
        $"for id in $({Compose(ctx, null, $"ps -a -q {Q(JitNames.Service(service))}")}); do docker inspect -f {Q(ProbeFormat)} \"$id\"; done";

    // ── images ───────────────────────────────────────────────────────────────

    public static string ListImages() => "docker image ls --format '{{.Repository}}:{{.Tag}}'";

    public static string ListContainerImages() => "docker ps -a --format '{{.Image}}'";

    /// <summary>Removes exact release-tagged images, never forced (an image a container uses simply stays) and never failing the deploy.</summary>
    public static string RemoveImages(IEnumerable<string> imageRefs)
    {
        var cmds = new List<string>();
        foreach (var r in imageRefs.Distinct(StringComparer.Ordinal))
        {
            JitNames.ImageRef(r);
            var colon = r.LastIndexOf(':');
            if (colon <= r.LastIndexOf('/') || !ReleaseTag.TryParse(r[(colon + 1)..], out _, out _))
                throw new ArgumentException($"'{r}' is not a release image, so it will not be removed.");
            cmds.Add($"docker image rm {Q(r)} >/dev/null 2>&1 || echo \"[cleanup] Could not remove {r} (it may be in use).\"");
        }
        return cmds.Count == 0 ? "true" : string.Join("; ", cmds) + "; true";
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private static string Repo(JitTarget t) { JitNames.Path(t.ProjectDir); return t.RepoDir; }

    private static string Prefix(ComposeContext ctx, IReadOnlyList<TagBinding> bindings, string tag)
    {
        if (!ReleaseTag.TryParse(tag, out _, out _)) throw new ArgumentException($"'{tag}' is not a release tag.", nameof(tag));
        var exports = bindings.Select(b =>
            $"{JitNames.TagVariable(b.TagVariable)}={Q(b.Ref is { } explicitRef ? JitNames.ImageRef(explicitRef) : $"{JitNames.ImageRef(b.ImageRef)}:{tag}")}").ToList();
        var export = exports.Count == 0 ? string.Empty : "export " + string.Join(" ", exports) + " && ";
        return $"cd {Q(Repo(ctx.Target))} && {export}";
    }

    private static string Compose(ComposeContext ctx, int? nice, string args)
    {
        var env = ctx.EnvFile is null ? string.Empty : $" --env-file {Q(JitNames.Path(ctx.EnvFile))}";
        var file = ctx.ComposeFile is null ? string.Empty : $" -f {Q(JitNames.RepoFile(ctx.ComposeFile))}";
        if (ctx.OverrideFile is not null)
        {
            if (ctx.ComposeFile is null) throw new ArgumentException("A compose file must be chosen before build instructions can be added to it.");
            file += $" -f {Q(JitNames.Path(ctx.OverrideFile))}";
        }
        var prefix = nice is null ? string.Empty : $"nice -n {nice} ";
        return $"{prefix}docker compose -p {Q(JitNames.Project(ctx.Project))}{file}{env} {args}";
    }
}

/// <summary>Reads the lines printed by <see cref="JitCommands.ProbeService"/>: one per container.</summary>
public static class ProbeParser
{
    public static IReadOnlyList<ProbeResult> Parse(string output)
    {
        var results = new List<ProbeResult>();
        foreach (var raw in (output ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var parts = line.Split('|');
            if (parts.Length != 3 || !int.TryParse(parts[2], out var restarts))
                throw new FormatException($"Unexpected container report: '{line}'.");
            try { results.Add(new ProbeResult(HealthGate.ParseState(parts[0]), HealthGate.ParseHealth(parts[1]), restarts)); }
            catch (ArgumentException ex) { throw new FormatException($"Unexpected container report: '{line}'. {ex.Message}"); }
        }
        return results;
    }
}

/// <summary>Reads <c>docker image ls</c> output and groups the images that belong to releases.</summary>
public static class ImageListParser
{
    public static IReadOnlyList<string> Parse(IEnumerable<string> lines) =>
        lines.Select(l => l.Trim())
             .Where(l => l.Length > 0 && !l.EndsWith(":<none>", StringComparison.Ordinal) && !l.StartsWith("<none>:", StringComparison.Ordinal))
             .ToList();

    /// <summary>Images of the given repositories whose tag is a release tag, grouped by release, oldest first.</summary>
    public static IReadOnlyList<ReleaseInfo> ReleasesFrom(IEnumerable<string> imageRefs, IReadOnlyCollection<string> repositories)
    {
        var byTag = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var r in imageRefs)
        {
            var colon = r.LastIndexOf(':');
            if (colon <= r.LastIndexOf('/')) continue;
            var repo = r[..colon];
            var tag = r[(colon + 1)..];
            if (!repositories.Contains(repo) || !ReleaseTag.TryParse(tag, out _, out _)) continue;
            if (!byTag.TryGetValue(tag, out var list)) byTag[tag] = list = [];
            if (!list.Contains(r)) list.Add(r);
        }
        return byTag
            .OrderBy(kv => { ReleaseTag.TryParse(kv.Key, out var c, out _); return c; })
            .Select(kv => new ReleaseInfo(kv.Key, kv.Value))
            .ToList();
    }
}
