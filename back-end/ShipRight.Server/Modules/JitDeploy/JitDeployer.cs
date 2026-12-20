using ShipRight.Shared.SshRunner;

namespace ShipRight.Modules.JitDeploy;

/// <summary>
/// Deploys a project by building its images on the server it runs on, all or nothing:
/// preflight, sync to one exact commit, build every image, and only then stop the old services (dependents first),
/// start the new ones (dependencies first) and health-check each. A failure before the old release is touched changes
/// nothing. A failure after it rolls back at once. A rollback that fails is retried once, then reported with the
/// commands to fix it by hand. Where the deploy is, is saved on the server before every step, so an interrupted
/// deploy can be recovered. One deploy at a time per project.
/// </summary>
public sealed class JitDeployer(ISshRunner ssh, IJitClock clock, JitDeployLock? locks = null)
{
    private readonly JitDeployLock _locks = locks ?? JitDeployLock.Shared;

    public async Task<JitDeployResult> DeployAsync(JitDeployRequest request, Func<string, Task> onLine, CancellationToken ct = default) =>
        Scrub(await DeployScrubbedAsync(request, Scrubbed(onLine, request), ct), request);

    private async Task<JitDeployResult> DeployScrubbedAsync(JitDeployRequest request, Func<string, Task> onLine, CancellationToken ct)
    {
        try { Validate(request); }
        catch (ArgumentException ex) { return new(JitOutcome.FailedBeforeChange, $"The deploy settings are not valid: {ex.Message}"); }

        using var held = _locks.TryAcquire(JitDeployLock.KeyFor(request.Target));
        if (held is null)
            return new(JitOutcome.Busy, "Another deploy of this project is already running. Wait for it to finish.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, held.Token);
        var run = new Run(ssh, clock, request, onLine);
        var result = await run.DeployAsync(linked.Token);
        if (linked.IsCancellationRequested && result.Outcome == JitOutcome.FailedBeforeChange)
        {
            await run.RestoreLegacyAsync(CancellationToken.None);
            return new(JitOutcome.Cancelled, "The deploy was cancelled.", result.Tag, result.Sha);
        }
        // Whatever happened after the legacy containers were stopped, put them back before reporting a failure.
        // This must not depend on the deploy's token: it is often cancelled exactly when this is needed.
        if (!result.Success) await run.RestoreLegacyAsync(CancellationToken.None);
        return result;
    }

    /// <summary>Finishes or undoes whatever a crashed or failed deploy left behind. Safe to run on a healthy server.</summary>
    public async Task<JitDeployResult> RecoverAsync(JitDeployRequest request, Func<string, Task> onLine, CancellationToken ct = default) =>
        Scrub(await RecoverScrubbedAsync(request, Scrubbed(onLine, request), ct), request);

    private async Task<JitDeployResult> RecoverScrubbedAsync(JitDeployRequest request, Func<string, Task> onLine, CancellationToken ct)
    {
        try { Validate(request); }
        catch (ArgumentException ex) { return new(JitOutcome.FailedBeforeChange, $"The deploy settings are not valid: {ex.Message}"); }

        using var held = _locks.TryAcquire(JitDeployLock.KeyFor(request.Target));
        if (held is null)
            return new(JitOutcome.Busy, "A deploy of this project is running, so there is nothing to recover right now.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, held.Token);
        return await new Run(ssh, clock, request, onLine).RecoverAsync(linked.Token);
    }

    /// <summary>
    /// Goes back to a release still kept on the server, on purpose: the same all-or-nothing swap as a deploy, with no
    /// build. If it fails, the release that was running is put back and the one you tried is kept.
    /// </summary>
    public async Task<JitDeployResult> RollbackToAsync(JitDeployRequest request, string targetTag, Func<string, Task> onLine, CancellationToken ct = default) =>
        Scrub(await RollbackToScrubbedAsync(request, targetTag, Scrubbed(onLine, request), ct), request);

    /// <summary>
    /// Stops every service of the release that is running and starts them all again (compose down, then up), after refreshing
    /// the saved variables. It is not a release: nothing is built or recorded, and nothing is rolled back if it goes wrong.
    /// </summary>
    public async Task<JitDeployResult> RestartAllAsync(JitDeployRequest request, Func<string, Task> onLine, CancellationToken ct = default) =>
        Scrub(await RestartAllScrubbedAsync(request, Scrubbed(onLine, request), ct), request);

    private async Task<JitDeployResult> RestartAllScrubbedAsync(JitDeployRequest request, Func<string, Task> onLine, CancellationToken ct)
    {
        try { Validate(request); }
        catch (ArgumentException ex) { return new(JitOutcome.FailedBeforeChange, $"The deploy settings are not valid: {ex.Message}"); }

        using var held = _locks.TryAcquire(JitDeployLock.KeyFor(request.Target));
        if (held is null)
            return new(JitOutcome.Busy, "Another deploy of this project is already running. Wait for it to finish.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, held.Token);
        return await new Run(ssh, clock, request, onLine).RestartAllAsync(linked.Token);
    }

    /// <summary>Whatever a server or a library says can contain a password or token; none of it may reach the log or the history.</summary>
    private static Func<string, Task> Scrubbed(Func<string, Task> sink, JitDeployRequest request) =>
        line => sink(GitAddressForms.Redact(line, SecretsOf(request)));

    private static JitDeployResult Scrub(JitDeployResult r, JitDeployRequest request) =>
        r with { Message = GitAddressForms.Redact(r.Message, SecretsOf(request)) };

    /// <summary>Anything the deploy was given that must never be shown, whatever shape it has.</summary>
    private static IReadOnlyCollection<string> SecretsOf(JitDeployRequest request) =>
        request.GitCredential is { } g ? [g.Token] : [];

    private async Task<JitDeployResult> RollbackToScrubbedAsync(JitDeployRequest request, string targetTag, Func<string, Task> onLine, CancellationToken ct)
    {
        try { Validate(request); }
        catch (ArgumentException ex) { return new(JitOutcome.FailedBeforeChange, $"The deploy settings are not valid: {ex.Message}"); }
        if (!ReleaseTag.TryParse(targetTag, out _, out _))
            return new(JitOutcome.FailedBeforeChange, $"'{targetTag}' is not a release tag.");

        using var held = _locks.TryAcquire(JitDeployLock.KeyFor(request.Target));
        if (held is null)
            return new(JitOutcome.Busy, "Another deploy of this project is already running. Wait for it to finish.");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, held.Token);
        return await new Run(ssh, clock, request, onLine).RollbackToAsync(targetTag, linked.Token);
    }

    /// <summary>Builds every command once, so any unsafe or malformed value is refused before a single byte is sent.</summary>
    private static void Validate(JitDeployRequest r)
    {
        if (r.Services.Count == 0) throw new ArgumentException("There are no services to deploy.");
        var s = r.Settings;
        if (s.StopGraceSeconds < 0 || s.HealthTimeoutSeconds <= 0 || s.SettleSeconds < 0 || s.MinFreeDiskMb <= 0 || s.PollSeconds <= 0 || s.ReleasesToKeep < 0)
            throw new ArgumentException("A timeout or count in the settings is out of range.");
        if (r.Commit is null) JitNames.Branch(r.Branch); else JitNames.Sha(r.Commit);

        if (r.Services.Any(s => s.Recipe is not null))
        {
            if (r.ComposeFile is null) throw new ArgumentException("Pick the compose file so ShipRight can add the build instructions to it.");
            ComposeOverride.Render(r.ComposeFile, r.Services, r.Proxy);
        }
        if (r.ImageSource == JitImageSource.Registry) JitNames.ImageTag(r.RegistryTag);
        var ctx = new ComposeContext(r.Target, r.Project, r.EnvFile, r.ComposeFile, OverrideFor(r));
        var bindings = Bind(r);
        const string dummy = "r1-0000000";
        JitCommands.CheckDisk(r.Target, s.MinFreeDiskMb);
        JitCommands.CheckGit(r.RepoUrl);
        JitCommands.SyncRepo(r.Target, r.RepoUrl);
        if (r.DeployKeyName is { } deployKey) JitDeployKey.GitSshPrefix(deployKey);
        if (r.GitCredential is { } credential)
        {
            if (r.DeployKeyName is not null) throw new ArgumentException("Choose either a deploy key or a saved credential, not both.");
            JitGitCredential.Wrap("true", credential);
        }
        if (r.ImageSource == JitImageSource.Registry)
        {
            var names = r.Services.Select(x => x.Name).ToList();
            JitCommands.PullServices(ctx, bindings, dummy, names);
            JitCommands.PullExactImages(r.Services.Select(x => $"{x.ImageRef}@sha256:{new string('0', 64)}"));
            JitCommands.ImageMetadata(r.Services.Select(x => $"{x.ImageRef}:{r.RegistryTag}"));
            JitCommands.RemoveRegistryImages(r.Services.Select(x => $"{x.ImageRef}@sha256:{new string('0', 64)}"));
            var host = RegistryHostOf(r.Services[0].ImageRef);
            if (host is not null && EcrRegionOf(host) is { } region) JitCommands.EcrLogin(host, region);
        }
        else
        {
            JitCommands.Build(ctx, r.Services.Select(x => x.Name).ToList(), bindings, dummy, s.BuildNice);
            JitCommands.RemoveImages(r.Services.Select(x => $"{x.ImageRef}:{dummy}"));
        }
        JitCommands.StopService(ctx, r.Services[0].Name, s.StopGraceSeconds, bindings, dummy);
    }

    /// <summary>Where the generated build instructions live, when any service has a recipe.</summary>
    private static string? OverrideFor(JitDeployRequest r) =>
        r.Services.Any(s => s.Recipe is not null) || r.Proxy is not null ? ComposeOverride.Path(r.Target) : null;

    private static IReadOnlyList<TagBinding> Bind(IEnumerable<JitService> services) =>
        services.Select(s => new TagBinding(s.TagVariable, s.ImageRef)).ToList();

    private static IReadOnlyList<TagBinding> Bind(JitDeployRequest r) =>
        r.ImageSource == JitImageSource.Registry
            ? r.Services.Select(s => new TagBinding(s.TagVariable, s.ImageRef, $"{s.ImageRef}:{r.RegistryTag}")).ToList()
            : Bind(r.Services);

    private static string? RegistryHostOf(string imageRef)
    {
        var slash = imageRef.IndexOf('/');
        if (slash <= 0) return null;
        var host = imageRef[..slash];
        return host.Contains('.', StringComparison.Ordinal) ? host : null;
    }

    private static string? EcrRegionOf(string registryHost)
    {
        if (!registryHost.EndsWith(".amazonaws.com", StringComparison.OrdinalIgnoreCase)
            && !registryHost.EndsWith(".amazonaws.com.cn", StringComparison.OrdinalIgnoreCase)) return null;
        const string marker = ".dkr.ecr.";
        var i = registryHost.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var rest = registryHost[(i + marker.Length)..];
        var dot = rest.IndexOf('.');
        return dot > 0 ? rest[..dot] : null;
    }

    // ═════════════════════════════════════════════════════════════════════════

    private sealed class Run
    {
        private readonly ISshRunner _ssh;
        private readonly IJitClock _clock;
        private readonly JitDeployRequest _req;
        private readonly Func<string, Task> _log;
        private readonly JitTarget _t;
        private readonly ComposeContext _ctx;
        private IReadOnlyList<TagBinding> _bindings;
        private readonly ReleaseStateStore _store;
        private readonly JitDeploySettings _s;
        private ReleaseState _state = ReleaseState.Empty;
        private bool Registry => _req.ImageSource == JitImageSource.Registry;

        public Run(ISshRunner ssh, IJitClock clock, JitDeployRequest req, Func<string, Task> log)
        {
            _ssh = ssh; _clock = clock; _req = req; _log = log;
            _t = req.Target;
            _ctx = new ComposeContext(req.Target, req.Project, req.EnvFile, req.ComposeFile, OverrideFor(req));
            _bindings = Bind(req);
            _store = new ReleaseStateStore(ssh);
            _s = req.Settings;
        }


        private Task Say(string message) => _log("[deploy] " + message);

        /// <summary>Announces that a step has finished ("[step] ✓ what (seconds)"), so the screen can show progress as it happens.</summary>
        private Task Step(string what, global::System.Diagnostics.Stopwatch? clock = null)
        {
            var line = $"[step] ✓ {what}";
            if (clock is not null) { line += $" ({clock.Elapsed.TotalSeconds.ToString("0.0", global::System.Globalization.CultureInfo.InvariantCulture)} s)"; clock.Restart(); }
            return _log(line);
        }

        /// <summary>
        /// Reports which images could have been reused (see <see cref="JitFingerprintShadow"/>). It only reads and reports, and
        /// whatever goes wrong here is logged and ignored: it must never fail or slow down a deploy.
        /// </summary>
        private async Task ShadowFingerprintAsync(IReadOnlyList<string> configLines, string sha, string tag, TimeSpan buildTime, CancellationToken ct)
        {
            try
            {
                var prev = _state.CurrentTag is { } current ? _state.Releases.FirstOrDefault(r => r.Tag == current) : null;
                await JitFingerprintShadow.ReportAsync(
                    async cmd => { var r = await Exec(cmd, false, ct); return (r.Exit, (IReadOnlyList<string>)r.Lines); },
                    line => _log(line),
                    _t, string.Join("\n", configLines), _req.ComposeFile ?? "docker-compose.yml",
                    _req.Services.Select(s => (s.Name, s.ImageRef)).ToList(),
                    sha, tag, prev?.Sha, prev?.Tag, buildTime, _req.RebuildAll);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Serilog.Log.Warning(ex, "Build fingerprint report failed; the deploy carries on."); }
        }


        /// <summary>Commands that reach the git host use the deploy key when one is set; nothing else is touched.</summary>
        private string WithKey(string command) =>
            _req.GitCredential is { } secret ? JitGitCredential.Wrap(command, secret)
            : _req.DeployKeyName is { } key ? JitDeployKey.GitSshPrefix(key) + command
            : command;

        private static JitDeployResult Failed(string message) => new(JitOutcome.FailedBeforeChange, message);

        // ── plumbing ─────────────────────────────────────────────────────────

        private async Task<(int Exit, List<string> Lines)> Exec(string command, bool forward, CancellationToken ct, bool mergeStderr = false)
        {
            var lines = new List<string>();
            Task Out(string l) { lock (lines) lines.Add(l); return forward ? _log(l) : Task.CompletedTask; }
            Task Err(string l) => mergeStderr ? Out(l) : (forward ? _log(l) : Task.CompletedTask);
            var exit = await _ssh.RunAsync(_t.Host, _t.Username, _t.SshKeyPath, command, Out, Err, ct);
            lock (lines) return (exit, lines.ToList());
        }

        /// <summary>
        /// Like <see cref="Exec"/>, but keeps stderr too: docker writes compose errors there. The two streams stay
        /// separate so a warning on stderr cannot corrupt the JSON that is parsed when the check succeeds.
        /// </summary>
        private async Task<(int Exit, List<string> Output, List<string> Errors)> ExecWithStderr(string command, CancellationToken ct)
        {
            var output = new List<string>();
            var errors = new List<string>();
            Task Out(string l) { lock (output) output.Add(l); return Task.CompletedTask; }
            Task Err(string l) { lock (errors) errors.Add(l); return Task.CompletedTask; }
            var exit = await _ssh.RunAsync(_t.Host, _t.Username, _t.SshKeyPath, command, Out, Err, ct);
            lock (output) return (exit, output.ToList(), errors.ToList());
        }

        /// <summary>Shows the real reason in the live log and in the server log, before the deploy finishes.</summary>
        private async Task<string> ComposeFailureAsync(string sha, string tag,
            (int Exit, List<string> Output, List<string> Errors) config)
        {
            var message = DeployDiagnostics.ComposeFailure(_ctx.ComposeFile, tag, sha, config.Output, config.Errors);
            await Say(message);
            Serilog.Log.Warning("Compose check failed for {Project} at {Sha} ({Tag}): {Reason}", _req.Project, sha, tag, message);
            return message;
        }

        private async Task Save(ReleaseState next, CancellationToken ct = default)
        {
            await _store.WriteAsync(_t, next with { UpdatedUtc = _clock.UtcNow }, ct);
            _state = next with { UpdatedUtc = _clock.UtcNow };
        }

        private Task Move(DeployPhase to, Func<ReleaseState, ReleaseState>? change = null, CancellationToken ct = default)
        {
            var next = _state.MoveTo(to, _clock.UtcNow);
            return Save(change is null ? next : change(next), ct);
        }

        private static string Tail(IEnumerable<string> lines, int n = 3) =>
            string.Join(" | ", lines.Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(n));

        /// <summary>Stops the build the lock wrapper started, best effort, after a cancel or a lost connection.</summary>
        private async Task StopRemoteBuildAsync()
        {
            try
            {
                var lines = new List<string>();
                await _ssh.RunAsync(_t.Host, _t.Username, _t.SshKeyPath, JitCommands.StopRemoteBuild(_t),
                    line => { lock (lines) lines.Add(line); return Task.CompletedTask; },
                    _ => Task.CompletedTask, CancellationToken.None);
                await Say("Stopped the build that was left running on the server.");
            }
            catch { /* the next deploy refuses on the lock instead */ }
        }

        /// <summary>
        /// Checks free space. If a deploy would be refused, clears the Docker build cache once and checks again;
        /// running services and tagged images are never touched. Null when the deploy may continue.
        /// </summary>
        private async Task<string?> EnsureDiskAsync(CancellationToken ct)
        {
            var (exit, _) = await Exec(JitCommands.CheckDisk(_t, _s.MinFreeDiskMb), true, ct);
            if (exit == 0) return null;

            await Say("Not enough free disk space. Clearing the Docker build cache (running services are not touched)…");
            var (_, pruneLines) = await Exec(JitCommands.ReclaimBuildCache(), true, ct);
            var reclaimed = pruneLines.FirstOrDefault(line =>
                line.Contains("Total reclaimed space", StringComparison.OrdinalIgnoreCase));
            await Say(reclaimed?.Trim() ?? "Build cache cleared.");

            var (again, againLines) = await Exec(JitCommands.CheckDisk(_t, _s.MinFreeDiskMb), true, ct);
            if (again == 0)
            {
                await Step("Freed disk space by clearing the build cache");
                return null;
            }

            var (_, usage) = await Exec(JitCommands.DiskUsage(), true, ct);
            var detail = string.Join(" | ", usage.Select(line => line.Trim())
                .Where(line => line.Length > 0).Take(6));
            var reason = PreflightMessage(againLines, "The server is still low on disk space.");
            return "Not enough free disk space after clearing the build cache. " + reason
                   + (detail.Length > 0 ? $" What is using it: {detail}" : "");
        }

        /// <summary>A start failure in words a person can act on; a port clash names the port, not the daemon.</summary>
        private static string StartFailure(IEnumerable<string> lines)
        {
            var all = lines.Select(line => line.Trim()).Where(line => line.Length > 0).ToList();
            var clash = all.FirstOrDefault(line =>
                line.Contains("port is already allocated", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Bind for", StringComparison.OrdinalIgnoreCase));
            if (clash is null) return $"it failed to start ({Tail(all, 1)})";

            var match = global::System.Text.RegularExpressions.Regex.Match(clash, @"(?:Bind for\s+)?[0-9.:]*:(?<port>\d+)");
            var port = match.Success ? $"port {match.Groups["port"].Value}" : "a port";
            return $"it failed to start: {port} on the server is already used by another container. " +
                   $"Stop that container or publish a different port, then deploy again ({Tail(all, 1)}).";
        }

        private static string PreflightMessage(IEnumerable<string> lines, string fallback)
        {
            var p = lines.Where(l => l.StartsWith("[preflight]", StringComparison.Ordinal)).Select(l => l["[preflight]".Length..].Trim()).ToList();
            return p.Count > 0 ? string.Join(" ", p) : fallback;
        }

        private string ExpectedRef(JitService s, string tag)
        {
            var binding = _bindings.FirstOrDefault(b => b.TagVariable == s.TagVariable);
            return binding?.Ref ?? $"{s.ImageRef}:{tag}";
        }
        private IReadOnlyList<string> ExpectedRefs(string tag) => _req.Services.Select(s => ExpectedRef(s, tag)).ToList();

        private IReadOnlyList<TagBinding> BindingsFor(ReleaseRecord? record, string tag)
        {
            var stored = record?.ImageBindings;
            if (stored is null || stored.Count == 0) return Bind(_req.Services);
            return _req.Services.Select(s =>
            {
                var b = stored.FirstOrDefault(x => x.Service == s.Name) ?? stored.FirstOrDefault(x => x.TagVariable == s.TagVariable);
                return b is null ? new TagBinding(s.TagVariable, s.ImageRef, $"{s.ImageRef}:{tag}") : new TagBinding(b.TagVariable, s.ImageRef, b.Ref);
            }).ToList();
        }

        private async Task<string?> RegistryLoginAsync(CancellationToken ct, bool forward = true)
        {
            foreach (var host in _req.Services.Select(s => RegistryHostOf(s.ImageRef)).Where(h => h is not null).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (host is null) continue;
                var region = EcrRegionOf(host);
                if (region is null) continue;
                await Say($"Logging in to Amazon ECR at {host} using the server's instance role.");
                var (exit, lines) = await Exec(JitCommands.EcrLogin(host, region), forward, ct, mergeStderr: true);
                if (exit != 0) return PreflightMessage(lines, $"Could not log in to Amazon ECR at {host}.");
            }
            return null;
        }

        private async Task<string?> EnsureRegistryImagesAvailableAsync(IReadOnlyList<string> refs, bool forward, CancellationToken ct)
        {
            if (refs.Count == 0) return null;
            var missing = await Exec(JitCommands.MissingImages(refs), false, ct);
            var absent = JitCommands.ParseMissingImages(missing.Lines);
            if (absent.Count == 0) return null;
            await Say($"Pulling the missing release images: {string.Join(", ", absent)}.");
            if (await RegistryLoginAsync(ct, forward) is { } loginProblem) return loginProblem;
            var pull = await Exec(JitCommands.PullExactImages(absent), forward, ct, mergeStderr: true);
            return pull.Exit == 0 ? null : $"Could not pull the missing images ({Tail(pull.Lines)}).";
        }

        // ── entry points ─────────────────────────────────────────────────────

        public async Task<JitDeployResult> DeployAsync(CancellationToken ct)
        {
            try
            {
                _state = await _store.ReadAsync(_t, ct);

                switch (ReleaseStateMachine.Recovery(_state.Phase))
                {
                    case RecoveryAction.None: break;
                    case RecoveryAction.Reset: await ResetAsync(); break;
                    case RecoveryAction.Commit:
                        await Say($"A previous deploy had finished verifying release {_state.InProgressTag} but was not recorded; recording it now.");
                        await CommitAsync(CancellationToken.None);
                        break;
                    case RecoveryAction.Rollback:
                    {
                        await Say("A previous deploy was interrupted. Undoing it before anything new is deployed.");
                        var r = await RollbackAsync(null, "the deploy was interrupted");
                        return r with { Message = "A previous deploy was interrupted, so it was undone first. " + r.Message + " Deploy again to continue." };
                    }
                    default:
                        return new(JitOutcome.Blocked, BlockedMessage());
                }

                return await DeployCoreAsync(ct);
            }
            catch (StateCorruptException ex) { return new(JitOutcome.Blocked, ex.Message); }
            catch (OperationCanceledException) { return await HandleCancellationAsync(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return LostConnection(ex); }
        }

        public async Task<JitDeployResult> RecoverAsync(CancellationToken ct)
        {
            try
            {
                _state = await _store.ReadAsync(_t, ct);
                switch (ReleaseStateMachine.Recovery(_state.Phase))
                {
                    case RecoveryAction.None:
                        return new(JitOutcome.NothingToDeploy, "Nothing to recover: no deploy was interrupted.");
                    case RecoveryAction.Reset:
                        await ResetAsync();
                        return new(JitOutcome.NothingToDeploy, "A deploy that had not changed anything was interrupted; the saved state was cleaned up.");
                    case RecoveryAction.Commit:
                        await CommitAsync(CancellationToken.None);
                        return new(JitOutcome.Deployed, $"Release {_state.CurrentTag} had been verified; it is now recorded as the current release.", _state.CurrentTag);
                    default:
                        await Say("Recovering: undoing the interrupted deploy.");
                        return await RollbackAsync(null, "the deploy was interrupted");
                }
            }
            catch (StateCorruptException ex) { return new(JitOutcome.Blocked, ex.Message); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return LostConnection(ex); }
        }

        public async Task<JitDeployResult> RollbackToAsync(string target, CancellationToken ct)
        {
            try
            {
                _state = await _store.ReadAsync(_t, ct);
                switch (ReleaseStateMachine.Recovery(_state.Phase))
                {
                    case RecoveryAction.None: break;
                    case RecoveryAction.Reset: await ResetAsync(); break;
                    case RecoveryAction.Commit: await CommitAsync(CancellationToken.None); break;
                    case RecoveryAction.Rollback:
                    {
                        await Say("A previous deploy was interrupted. Undoing it first.");
                        var r = await RollbackAsync(null, "the deploy was interrupted");
                        return r with { Message = "A previous deploy was interrupted, so it was undone first. " + r.Message + " Roll back again if you still want to." };
                    }
                    default:
                        return new(JitOutcome.Blocked, BlockedMessage());
                }

                if (_state.CurrentTag == target)
                    return new(JitOutcome.NothingToDeploy, $"Release {target} is already the one running.", target);
                var rec = _state.Releases.FirstOrDefault(r => r.Tag == target);
                if (rec is null)
                    return Failed($"Release {target} is not on this server (it may have been removed to save space), so it cannot be rolled back to.");

                await Say($"Checking that release {target} can still be started (docker, its images)...");
                var docker = await Exec(JitCommands.CheckDocker(), true, ct);
                if (docker.Exit != 0) return Failed(PreflightMessage(docker.Lines, "Docker is not available."));
                if (Registry)
                {
                    if (await EnsureRegistryImagesAvailableAsync(rec.Images, true, ct) is { } targetProblem)
                        return Failed(targetProblem);
                }
                else
                {
                    var imgs = await Exec(JitCommands.EnsureImagesExist(rec.Images), true, ct);
                    if (imgs.Exit != 0) return Failed(PreflightMessage(imgs.Lines, $"The images of release {target} are no longer on this server."));
                }
                var running = _state.Releases.FirstOrDefault(r => r.Tag == _state.CurrentTag);
                if (running is not null)
                {
                    if (Registry)
                    {
                        if (await EnsureRegistryImagesAvailableAsync(running.Images, true, ct) is { } runningProblem && !_req.AllowWithoutRollback)
                            return Failed("The images of the release that is running now are missing, so if this went wrong it could not be undone. " + runningProblem);
                    }
                    else
                    {
                        var cur = await Exec(JitCommands.EnsureImagesExist(running.Images), true, ct);
                        if (cur.Exit != 0 && !_req.AllowWithoutRollback)
                            return Failed("The images of the release that is running now are missing, so if this went wrong it could not be undone. " + PreflightMessage(cur.Lines, ""));
                    }
                }

                _bindings = BindingsFor(rec, target);
                await Move(DeployPhase.Syncing, ct: ct);
                await Move(Registry ? DeployPhase.Pulling : DeployPhase.Building, s => s with { InProgressTag = target }, ct);

                async Task<JitDeployResult> Abort(string message)
                {
                    await Move(DeployPhase.FailedBuild, ct: CancellationToken.None);
                    await Move(DeployPhase.Idle, s => s with { InProgressTag = null }, CancellationToken.None);
                    return Failed(message);
                }

                await Say($"Restoring the compose file of release {target} (commit {rec.Sha[..7]})...");
                var checkout = await Exec(JitCommands.CheckoutKeepingData(_t, rec.Sha), true, ct);
                if (checkout.Exit != 0) return await Abort($"Could not check out commit {rec.Sha[..7]}: {Tail(checkout.Lines)}");
                if (await WriteOverrideAsync(ct) is { } overrideError) return await Abort(overrideError);
                if (await WriteEnvAsync(ct) is { } envError) return await Abort(envError);
                var config = await ExecWithStderr(JitCommands.ComposeConfig(_ctx, _bindings, target), ct);
                if (config.Exit != 0) return await Abort(await ComposeFailureAsync(rec.Sha, target, config));

                IReadOnlyList<string> startOrder;
                try
                {
                    var graph = ComposeConfig.Graph(ComposeConfig.Parse(string.Join("\n", config.Output)));
                    var managed = _req.Services.Select(s => s.Name).Where(graph.ContainsKey).ToList();
                    var affected = AffectedSet.Compute(graph, managed, _req.DependentChoices);
                    startOrder = DependencyOrderer.StartOrder(graph, affected.Select(a => a.Name));
                }
                catch (Exception ex) when (ex is ComposeConfigException or DependencyCycleException or UnknownDependencyException or ArgumentException)
                {
                    return await Abort(ex.Message);
                }

                await Move(DeployPhase.OldStopped, s => s with { InProgressTag = target, InProgressAffected = startOrder, InProgressReusesRelease = true }, ct);
                var swap = await SwapAsync(target, startOrder, ct);
                if (swap is not null) return swap;

                await Move(DeployPhase.Verified, ct: ct);
                await CommitAsync(CancellationToken.None);
                await Say($"Release {target} is live again.");
                await StackAsync(target, ct);
                await PruneAsync();
                return new(JitOutcome.Deployed, $"Rolled back on purpose: release {target} (commit {rec.Sha[..7]}) is live again.", target, rec.Sha);
            }
            catch (StateCorruptException ex) { return new(JitOutcome.Blocked, ex.Message); }
            catch (OperationCanceledException) { return await HandleCancellationAsync(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return LostConnection(ex); }
        }

        private static JitDeployResult LostConnection(Exception ex) =>
            new(JitOutcome.ConnectionLost,
                $"Lost contact with the server ({ex.Message}). The server's saved state records where the deploy got to; run recover (or deploy again, which recovers first) to finish or undo it safely.");

        public async Task<JitDeployResult> RestartAllAsync(CancellationToken ct)
        {
            try
            {
                _state = await _store.ReadAsync(_t, ct);
                if (ReleaseStateMachine.Recovery(_state.Phase) != RecoveryAction.None)
                    return new(JitOutcome.Blocked, $"A deploy or rollback needs attention first (it is {_state.Phase}). Run recover, then restart the services.");

                var current = _state.CurrentTag is { } t ? _state.Releases.FirstOrDefault(r => r.Tag == t) : null;
                if (current is null)
                    return Failed("There is no release on this server yet, so there is nothing to restart. Deploy first.");

                await Say($"Restarting every service of release {current.Tag} (commit {current.Sha[..7]}).");
                var docker = await Exec(JitCommands.CheckDocker(), true, ct);
                if (docker.Exit != 0) return Failed(PreflightMessage(docker.Lines, "Docker is not available."));
                if (Registry)
                {
                    if (await EnsureRegistryImagesAvailableAsync(current.Images, true, ct) is { } pullProblem)
                        return Failed(pullProblem + " The release could not be started again.");
                }
                else
                {
                    var imgs = await Exec(JitCommands.EnsureImagesExist(current.Images), true, ct);
                    if (imgs.Exit != 0) return Failed(PreflightMessage(imgs.Lines, $"The images of release {current.Tag} are no longer on this server, so it could not be started again."));
                }
                _bindings = BindingsFor(current, current.Tag);

                await Say("Restoring the compose file and variables of the running release…");
                var checkout = await Exec(JitCommands.CheckoutKeepingData(_t, current.Sha), true, ct);
                if (checkout.Exit != 0) return Failed($"Could not check out commit {current.Sha[..7]}: {Tail(checkout.Lines)}");
                if (await WriteOverrideAsync(ct) is { } overrideError) return Failed(overrideError);
                if (await WriteEnvAsync(ct) is { } envError) return Failed(envError);
                var config = await ExecWithStderr(JitCommands.ComposeConfig(_ctx, _bindings, current.Tag), ct);
                if (config.Exit != 0) return Failed(await ComposeFailureAsync(current.Sha, current.Tag, config));

                IReadOnlyList<string> order;
                IReadOnlyList<ComposeService> allServices;
                try
                {
                    allServices = ComposeConfig.Parse(string.Join("\n", config.Output));
                    var graph = ComposeConfig.Graph(allServices);
                    order = DependencyOrderer.StartOrder(graph, graph.Keys);
                }
                catch (Exception ex) when (ex is ComposeConfigException or DependencyCycleException or UnknownDependencyException or ArgumentException)
                {
                    return Failed(ex.Message);
                }

                var restartClock = global::System.Diagnostics.Stopwatch.StartNew();
                if (await EnsureOtherImagesAsync(allServices, current.Tag, ct) is { } imageProblem)
                    return Failed(imageProblem + " Nothing was stopped.");
                await Step("Third-party images are ready", restartClock);

                await Say("Stopping all services (their data volumes are kept)…");
                var down = await Exec(JitCommands.DownAll(_ctx, _s.StopGraceSeconds, _bindings, current.Tag), true, ct);
                if (down.Exit != 0)
                    return new(JitOutcome.RestartFailed, $"Stopping the services failed: {Tail(down.Lines)} Some may still be running. Restart again, or run recover.", current.Tag, current.Sha);

                await Step("All services stopped", restartClock);
                await Say("Starting all services…");
                var up = await Exec(JitCommands.UpAll(_ctx, _bindings, current.Tag), true, ct);
                if (up.Exit != 0)
                    return new(JitOutcome.RestartFailed, $"The services were stopped but could not be started again: {Tail(up.Lines)} Restart again, or roll back from the Releases list.", current.Tag, current.Sha);

                await Step("All services started", restartClock);
                foreach (var svc in order)
                {
                    var gate = await GateAsync(svc, current.Tag, ct);
                    if (gate.Verdict != GateVerdict.Pass)
                        return new(JitOutcome.RestartFailed,
                            $"{svc} did not come back healthy: {gate.Reason}. Nothing was rolled back. Check its log, then restart again, or deploy or roll back from the Releases list.",
                            current.Tag, current.Sha, svc);
                    await Say($"{svc} is back: {gate.Reason}.");
                }

                await Step("Every service is healthy", restartClock);
                await Say("Every service is running again.");
                await StackAsync(current.Tag, ct);
                return new(JitOutcome.Restarted, $"Restarted every service of release {current.Tag} (commit {current.Sha[..7]}).", current.Tag, current.Sha);
            }
            catch (StateCorruptException ex) { return new(JitOutcome.Blocked, ex.Message); }
            catch (OperationCanceledException) { return new(JitOutcome.RestartFailed, "The restart was cancelled. Some services may be stopped; restart again."); }
            catch (Exception ex) when (ex is not OperationCanceledException) { return LostConnection(ex); }
        }

        /// <summary>
        /// Writes the stack folder (see <see cref="JitStack"/>) for the release that is running and checks it renders exactly like
        /// ShipRight's own commands. A shortcut that does not is removed again, leaving only the dc helper. It only ever runs after
        /// a release is live, and whatever goes wrong here is logged and ignored: it must never fail or undo a deploy.
        /// </summary>
        private async Task StackAsync(string tag, CancellationToken ct)
        {
            try
            {
                var file = _req.ComposeFile;
                if (file is null)
                {
                    var found = await Exec(JitStack.DetectComposeFileCommand(_t), false, ct);
                    file = found.Lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
                    if (file is null) { await _log("[stack] No compose file was found in the repository, so no shortcut folder was made."); return; }
                }

                var dir = JitStack.Dir(_t);
                var write = await Exec(JitStack.WriteCommand(_t,
                    JitStack.ComposeYaml(_t, _req.Project, file, _ctx.OverrideFile),
                    JitStack.EnvText(_req.EnvContent, _bindings, tag),
                    JitStack.Script(_ctx, _bindings, tag)), false, ct);
                if (write.Exit != 0)
                {
                    var notes = write.Lines.Select(l => l.Trim()).Where(l => l.StartsWith("[stack]", StringComparison.Ordinal)).ToList();
                    if (notes.Count == 0) notes.Add("[stack] The shortcut folder could not be written.");
                    foreach (var n in notes) await _log(n);
                    return;
                }

                var viaShip = await Exec(JitCommands.ComposeConfig(_ctx, _bindings, tag), false, ct);
                var viaStack = await Exec(JitStack.ConfigViaStackCommand(_t), false, ct);

                if (viaStack.Exit != 0)
                {
                    var ver = await Exec(JitStack.VersionCommand, false, ct);
                    var v = ver.Lines.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
                    await Exec(JitStack.RemoveShortcutCommand(_t), false, ct);
                    await _log($"[stack] The shortcut folder does not work with this server's Docker Compose{(v is null ? "" : " " + v)}; it needs 2.20 or newer. " +
                               $"Use {dir}/dc instead, for example: {dir}/dc ps");
                    return;
                }
                if (viaShip.Exit != 0) { await _log("[stack] The shortcut folder was written but could not be checked against ShipRight's own commands, so use dc to be safe."); return; }

                var same = JitStack.Compare(string.Join("\n", viaShip.Lines), string.Join("\n", viaStack.Lines));
                if (!same.Same)
                {
                    await Exec(JitStack.RemoveShortcutCommand(_t), false, ct);
                    await _log($"[stack] The shortcut folder does not render exactly like ShipRight's own commands (it differs in: {string.Join(", ", same.Differences)}), so it was removed. " +
                               $"Use {dir}/dc instead, for example: {dir}/dc ps");
                    return;
                }

                await _log($"[stack] You can manage this project by hand with no extra options: cd {dir} && docker compose ps (also logs, down, up -d). " +
                           "The dc helper there does the same on any Compose version.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { Serilog.Log.Warning(ex, "The stack folder could not be refreshed; the deploy carries on."); }
        }

        /// <summary>
        /// Makes sure the images of services ShipRight does not build are on the server: downloads the ones with no build section and
        /// builds the ones that have one. Nothing is stopped or changed. Null when everything is there, else a plain-words problem.
        /// </summary>
        private async Task<string?> EnsureOtherImagesAsync(IReadOnlyList<ComposeService> services, string tag, CancellationToken ct)
        {
            var managed = _req.Services.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            var others = services.Where(s => !managed.Contains(s.Name) && s.Image is not null).ToList();
            if (others.Count == 0) return null;

            IReadOnlyList<string> missing;
            try
            {
                var check = await Exec(JitCommands.MissingImages(others.Select(s => s.Image!)), false, ct);
                missing = JitCommands.ParseMissingImages(check.Lines);
            }
            catch (ArgumentException) { return null; }
            if (missing.Count == 0) return null;

            var toPull = others.Where(s => !s.HasBuild && missing.Contains(s.Image!)).ToList();
            var toBuild = others.Where(s => s.HasBuild && missing.Contains(s.Image!)).ToList();

            if (toPull.Count > 0)
            {
                await Say($"Downloading images this server does not have yet: {string.Join(", ", toPull.Select(s => s.Image))}…");
                var pull = await Exec(JitCommands.PullServices(_ctx, _bindings, tag, toPull.Select(s => s.Name)), true, ct, mergeStderr: true);
                if (pull.Exit != 0)
                    return $"Could not download {string.Join(", ", toPull.Select(s => s.Image))}: {Tail(pull.Lines)}";
                await Step($"Downloaded {string.Join(", ", toPull.Select(s => s.Image))}");
            }
            if (toBuild.Count > 0)
            {
                await Say($"Building images this server does not have yet: {string.Join(", ", toBuild.Select(s => s.Name))}…");
                var build = await Exec(JitCommands.Build(_ctx, toBuild.Select(s => s.Name).ToList(), _bindings, tag, _s.BuildNice), true, ct, mergeStderr: true);
                if (build.Exit != 0)
                    return $"Could not build {string.Join(", ", toBuild.Select(s => s.Name))}: {Tail(build.Lines)}";
                await Step($"Built {string.Join(", ", toBuild.Select(s => s.Name))}");
            }
            return null;
        }

        /// <summary>
        /// The services ShipRight does not build, split into those that can start before the app (nothing they need is built by
        /// ShipRight) and those that need the app and so start after it. Each list is in dependency order.
        /// </summary>
        private (IReadOnlyList<string> Early, IReadOnlyList<string> Late) SupportingServices(IReadOnlyList<ComposeService> services)
        {
            var managed = _req.Services.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
            var graph = ComposeConfig.Graph(services);
            var supporting = services.Select(s => s.Name).Where(n => !managed.Contains(n)).ToHashSet(StringComparer.Ordinal);
            if (supporting.Count == 0) return ([], []);

            bool NeedsManaged(string name)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var stack = new Stack<string>(graph.TryGetValue(name, out var d) ? d : []);
                while (stack.Count > 0)
                {
                    var n = stack.Pop();
                    if (!seen.Add(n)) continue;
                    if (managed.Contains(n)) return true;
                    if (graph.TryGetValue(n, out var more)) foreach (var m in more) stack.Push(m);
                }
                return false;
            }

            var ordered = DependencyOrderer.StartOrder(graph, supporting).Where(supporting.Contains).ToList();
            return (ordered.Where(n => !NeedsManaged(n)).ToList(), ordered.Where(NeedsManaged).ToList());
        }

        /// <summary>
        /// Starts services ShipRight does not build, from images already on the server. When <paramref name="mustStart"/> a service that
        /// cannot start stops the deploy (the app needs it); either way one that is not healthy is only reported, because a one-off job
        /// that exits on purpose looks the same. Null on success, else a plain-words problem.
        /// </summary>
        private async Task<string?> StartSupportingAsync(IReadOnlyList<string> names, string tag, bool mustStart, CancellationToken ct)
        {
            foreach (var svc in names)
            {
                await Say($"Starting {svc} (a supporting service)…");
                var start = await Exec(JitCommands.StartService(_ctx, svc, _bindings, tag), true, ct);
                if (start.Exit != 0)
                {
                    var problem = $"The supporting service {svc} failed to start: {Tail(start.Lines, 1)}";
                    if (mustStart) return problem + " Nothing of your app was started.";
                    await Say("Warning: " + problem);
                    continue;
                }
                var gate = await GateAsync(svc, tag, ct);
                if (gate.Verdict != GateVerdict.Pass) await Say($"Warning: the supporting service {svc} is not healthy: {gate.Reason}. Continuing.");
                else await Say($"{svc} is running: {gate.Reason}.");
            }
            return null;
        }

        private string BlockedMessage() =>
            $"A rollback failed earlier and the server needs attention before anything new is deployed. The previous release is {_state.CurrentTag ?? "(none)"}. " +
            "Fix the cause and run recover to retry the rollback, or restore it by hand.";

        private async Task ResetAsync()
        {
            await Say($"Cleaning up the leftover state of an earlier deploy that never changed anything ({_state.Phase}).");
            if (_state.Phase == DeployPhase.Syncing) await Move(DeployPhase.Idle, s => s with { InProgressTag = null });
            else if (_state.Phase is DeployPhase.Building or DeployPhase.Pulling)
            {
                await Move(DeployPhase.FailedBuild);
                await Move(DeployPhase.Idle, s => s with { InProgressTag = null });
            }
            else await Move(DeployPhase.Idle, s => s with { InProgressTag = null });
        }

        private async Task<JitDeployResult> HandleCancellationAsync()
        {
            var none = CancellationToken.None;
            try
            {
                switch (_state.Phase)
                {
                    case DeployPhase.Syncing:
                        await Move(DeployPhase.Idle, s => s with { InProgressTag = null }, none);
                        break;
                    case DeployPhase.Building:
                    case DeployPhase.Pulling:
                        await CleanupFailedBuildAsync(_state.InProgressTag);
                        break;
                    case DeployPhase.OldStopped or DeployPhase.NewStarted:
                        await Say("Cancelled after the old release was stopped: rolling back so the previous release keeps running.");
                        return await RollbackAsync(null, "the deploy was cancelled");
                }
                return Failed("The deploy was cancelled. Nothing was changed; the running release is untouched.");
            }
            catch (Exception ex) { return LostConnection(ex); }
        }

        // ── the deploy ───────────────────────────────────────────────────────

        /// <summary>
        /// Makes sure git, Docker and Docker Compose are on the server, installing only what is missing. Returns null
        /// when the server is ready, or the failure to report. Changes nothing but the installed tools, never the saved state.
        /// </summary>
        private async Task<JitDeployResult?> EnsureServerReadyAsync(CancellationToken ct)
        {
            await Say("[prepare] Checking what this server has (git, Docker, Docker Compose)…");
            var detect = await Exec(JitServerPrep.Detect(), false, ct);
            var missing = JitServerPrep.ParseMissing(detect.Lines);
            if (missing.Count == 0)
            {
                await Say("[prepare] Git, Docker and Docker Compose are already set up. Nothing to install.");
                return null;
            }

            var plan = JitServerPrep.Plan(missing);
            await Say("[prepare] This server is missing: " + string.Join(", ", missing.OrderBy(m => m).Select(JitServerPrep.Describe)) +
                      ". Installing it now. This is safe to repeat and only installs what is missing.");
            for (var i = 0; i < plan.Count; i++)
            {
                var step = plan[i];
                var label = $"Step {i + 1} of {plan.Count}";
                await Say($"[prepare] {label}: {step.Title}…");
                var (exit, lines) = await Exec(step.Command, true, ct, mergeStderr: true);
                if (exit != 0)
                {
                    await Say($"[prepare] {label} FAILED: {step.Title}.");
                    return Failed($"Could not prepare the server: '{step.Title}' failed ({Tail(lines)}). " +
                                  "Installing needs internet access and passwordless sudo on the server. Fix that, or install git, Docker and Docker Compose by hand, then deploy again.");
                }
                await Say($"[prepare] {label} done.");
            }

            var recheck = JitServerPrep.ParseMissing((await Exec(JitServerPrep.Detect(), false, ct)).Lines);
            if (recheck.Count > 0)
                return Failed("Could not prepare the server: after installing, these are still missing: " +
                              string.Join(", ", recheck.OrderBy(m => m).Select(JitServerPrep.Describe)) +
                              ". Install them by hand, then deploy again.");

            await Say("[prepare] The server is ready. Carrying on with the deploy.");
            return null;
        }

        /// <summary>Writes the generated build instructions beside the deploy state. Returns a message when that fails, or null.</summary>
        private async Task<string?> WriteOverrideAsync(CancellationToken ct)
        {
            var yaml = ComposeOverride.Render(_req.ComposeFile ?? string.Empty, _req.Services, _req.Proxy);
            if (yaml is null) return null;
            await Say("Writing the build instructions that compose will use…");
            var write = await Exec(ComposeOverride.WriteCommand(_t, yaml), false, ct);
            return write.Exit == 0 ? null : $"Could not write the build instructions on the server: {Tail(write.Lines)}";
        }

        /// <summary>Writes the merged variables beside the deploy state. Returns a message when that fails, or null.</summary>
        private async Task<string?> WriteEnvAsync(CancellationToken ct)
        {
            if (_req.EnvContent is null) return null;
            await Say("Writing the variables compose will use" + (string.IsNullOrWhiteSpace(_req.EnvNote) ? "…" : ": " + _req.EnvNote));
            var write = await Exec(JitEnvFile.WriteCommand(_t, _req.EnvContent), false, ct);
            return write.Exit == 0 ? null : $"Could not write the variables on the server: {Tail(write.Lines)}";
        }

        private async Task<JitDeployResult> DeployCoreAsync(CancellationToken ct)
        {
            var stepClock = global::System.Diagnostics.Stopwatch.StartNew();
            if (await EnsureServerReadyAsync(ct) is { } notReady) return notReady;
            await Step("Server ready", stepClock);

            // 1. Preflight: nothing is changed, not even the saved state.
            await Say("Checking the server (docker, free disk space, access to git)…");
            foreach (var (name, cmd) in new[]
            {
                ("docker", JitCommands.CheckDocker()),
                ("build lock", JitCommands.CheckBuildLock(_t)),
                ("git access", WithKey(JitCommands.CheckGit(_req.RepoUrl))),
            })
            {
                var (exit, lines) = await Exec(cmd, true, ct);
                if (exit != 0) return Failed(PreflightMessage(lines, $"The server check for {name} failed."));
            }
            if (await EnsureDiskAsync(ct) is { } diskProblem) return Failed(diskProblem);

            await Step("Server checked: Docker, disk space and git access", stepClock);

            if (_state.CurrentTag is { } currentTag)
            {
                var rec = _state.Releases.FirstOrDefault(r => r.Tag == currentTag);
                if (Registry)
                {
                    var pullProblem = rec is null ? null : await EnsureRegistryImagesAvailableAsync(rec.Images, true, ct);
                    if (rec is null || pullProblem is not null)
                    {
                        var why = rec is null
                            ? $"The current release {currentTag} is not in the server's saved state, so a rollback would not be possible."
                            : pullProblem!;
                        if (!_req.AllowWithoutRollback) return Failed(why + " Deploy anyway only if you accept that there will be no rollback.");
                        await Say("Warning: " + why + " Continuing as requested.");
                    }
                }
                else
                {
                    var (exit, lines) = rec is null ? (1, new List<string>()) : await Exec(JitCommands.EnsureImagesExist(rec.Images), true, ct);
                    if (exit != 0)
                    {
                        var why = PreflightMessage(lines, $"The images of the current release {currentTag} are not on this server, so a rollback would not be possible.");
                        if (!_req.AllowWithoutRollback) return Failed(why + " Deploy anyway only if you accept that there will be no rollback.");
                        await Say("Warning: " + why + " Continuing as requested.");
                    }
                }
            }
            else await Say(Registry
                ? "No previous release is available on this server yet, so a rollback will not be available for this deploy."
                : "No previous release was built on this server, so a rollback will not be available for this deploy.");

            // 2. Sync to one exact commit.
            await Move(DeployPhase.Syncing, ct: ct);
            async Task<JitDeployResult> AbortSync(string message)
            {
                await Move(DeployPhase.Idle, s => s with { InProgressTag = null });
                return Failed(message);
            }

            await Say("Fetching the code from git…");
            var sync = await Exec(WithKey(JitCommands.SyncRepo(_t, _req.RepoUrl)), true, ct);
            if (sync.Exit != 0) return await AbortSync($"Could not fetch the code from git: {Tail(sync.Lines)}");
            await Step("Code fetched from git", stepClock);

            var what = _req.Commit is null ? $"branch '{_req.Branch}'" : $"commit {_req.Commit}";
            var resolve = await Exec(_req.Commit is null ? JitCommands.ResolveBranch(_t, _req.Branch) : JitCommands.ResolveCommit(_t, _req.Commit), false, ct);
            var shaLine = resolve.Lines.Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
            if (resolve.Exit != 0 || shaLine is null) return await AbortSync($"The {what} was not found in the repository.");
            string sha;
            try { sha = JitNames.Sha(shaLine); }
            catch (ArgumentException) { return await AbortSync($"The {what} did not resolve to a commit."); }

            if (!_req.Force && _state.CurrentTag is { } cur && _state.Releases.FirstOrDefault(r => r.Tag == cur)?.Sha == sha)
            {
                await Move(DeployPhase.Idle, s => s with { InProgressTag = null });
                return new(JitOutcome.NothingToDeploy, $"Release {cur} already is commit {sha[..7]}; there is nothing new to deploy.", cur, sha);
            }

            var images = await Exec(JitCommands.ListImages(), false, ct);
            var onDisk = ImageListParser.ReleasesFrom(ImageListParser.Parse(images.Lines), _req.Services.Select(s => s.ImageRef).Distinct().ToList());
            var counter = ReleaseTag.NextCounter(_state.Releases.Select(r => r.Tag).Concat(onDisk.Select(r => r.Tag)));
            var tag = ReleaseTag.Format(counter, sha);
            await Say($"Commit {sha[..7]} will be release {tag}.");

            var checkout = await Exec(JitCommands.CheckoutKeepingData(_t, sha), true, ct);
            if (checkout.Exit != 0) return await AbortSync($"Could not check out commit {sha[..7]}: {Tail(checkout.Lines)}");

            if (await WriteOverrideAsync(ct) is { } overrideError) return await AbortSync(overrideError);
            if (await WriteEnvAsync(ct) is { } envError) return await AbortSync(envError);

            // 3. Understand the compose file before building anything.
            var config = await ExecWithStderr(JitCommands.ComposeConfig(_ctx, _bindings, tag), ct);
            if (config.Exit != 0) return await AbortSync(await ComposeFailureAsync(sha, tag, config));

            IReadOnlyList<ComposeService> services;
            IReadOnlyList<AffectedService> affected;
            IReadOnlyList<string> startOrder;
            try
            {
                services = ComposeConfig.Parse(string.Join("\n", config.Output));
                var graph = ComposeConfig.Graph(services);
                DependencyOrderer.StartOrder(graph);
                var expectations = _req.Services.Select(s => new BuildExpectation(s.Name, s.TagVariable,
                    Registry ? $"{s.ImageRef}:{JitNames.ImageTag(_req.RegistryTag)}" : ExpectedRef(s, tag)));
                var problems = Registry ? ComposeConfig.CheckRegistry(services, expectations) : ComposeConfig.CheckBuilds(services, expectations);
                if (problems.Count > 0)
                    return await AbortSync(string.Join(" ", problems) + (!Registry && problems.Any(p => p.Contains("has no build: section"))
                        ? " Pick this service's Dockerfile with Browse for Dockerfile in the Build on the server card and ShipRight adds the build instructions for you, or add a build: section to your compose file."
                        : ""));

                affected = AffectedSet.Compute(graph, _req.Services.Select(s => s.Name), _req.DependentChoices);
                startOrder = DependencyOrderer.StartOrder(graph, affected.Select(a => a.Name));
            }
            catch (Exception ex) when (ex is ComposeConfigException or DependencyCycleException or UnknownDependencyException or ArgumentException)
            {
                return await AbortSync(ex.Message);
            }

            await Step($"Compose file read: {services.Count} service{(services.Count == 1 ? "" : "s")}", stepClock);
            await Say("Services that will be restarted:");
            foreach (var a in affected) await Say($"  {a.Name}: {a.Reason}");

            // 4. Build (or pull) everything while the old release keeps serving.
            var buildNames = _req.Services.Select(s => s.Name).ToList();
            var buildClock = global::System.Diagnostics.Stopwatch.StartNew();
            IReadOnlyList<ReleaseImageBinding>? releaseImageBindings = null;
            if (Registry)
            {
                await Move(DeployPhase.Pulling, s => s with { InProgressTag = tag }, ct);
                await Say($"Pulling {string.Join(", ", buildNames)} (the running release keeps serving until every image has been downloaded).");
                if (await RegistryLoginAsync(ct) is { } loginProblem) return await FailBuildAsync(tag, loginProblem);
                var pullBindings = Bind(_req);
                var pull = await Exec(JitCommands.PullServices(_ctx, pullBindings, tag, buildNames), true, ct, mergeStderr: true);
                if (pull.Exit != 0) return await FailBuildAsync(tag, $"The image pull failed, so nothing was changed: {Tail(pull.Lines)}");

                var pullRefs = _req.Services.Select(s => $"{s.ImageRef}:{JitNames.ImageTag(_req.RegistryTag)}").ToList();
                var checkPull = await Exec(JitCommands.EnsureImagesExist(pullRefs), false, ct);
                if (checkPull.Exit != 0) return await FailBuildAsync(tag, "The pull finished but its images are missing, so nothing was changed.");

                var metadata = await Exec(JitCommands.ImageMetadata(pullRefs), false, ct);
                if (metadata.Exit != 0) return await FailBuildAsync(tag, $"Could not read the pulled images' digests ({Tail(metadata.Lines)}).");
                var resolved = JitCommands.ParseImageMetadata(metadata.Lines);
                var activeBindings = new List<TagBinding>();
                var releaseBindings = new List<ReleaseImageBinding>();
                foreach (var svc in _req.Services)
                {
                    var pullRef = $"{svc.ImageRef}:{JitNames.ImageTag(_req.RegistryTag)}";
                    var meta = resolved.FirstOrDefault(m => m.PullRef == pullRef);
                    if (meta is null) return await FailBuildAsync(tag, $"Could not resolve the pulled image for '{svc.Name}', so nothing was changed.");
                    activeBindings.Add(new TagBinding(svc.TagVariable, svc.ImageRef, meta.Ref));
                    releaseBindings.Add(new ReleaseImageBinding(svc.Name, svc.TagVariable, meta.Ref, meta.Digest, string.IsNullOrWhiteSpace(meta.Revision) ? null : meta.Revision));
                }
                _bindings = activeBindings;
                releaseImageBindings = releaseBindings;
                buildClock.Stop();
                await Say($"All images for {tag} are pulled and pinned by digest.");
                await Step($"Pulled {string.Join(", ", buildNames)}", buildClock);
            }
            else
            {
            await Move(DeployPhase.Building, s => s with { InProgressTag = tag }, ct);
            await Say($"Building {string.Join(", ", buildNames)} (the running release keeps serving until every build has finished)…");
            (int Exit, List<string> Lines) build;
            try
            {
                build = await Exec(JitCommands.WithBuildLock(_t,
                    JitCommands.Build(_ctx, buildNames, _bindings, tag, _s.BuildNice)), true, ct, mergeStderr: true);
            }
            catch (OperationCanceledException)
            {
                await StopRemoteBuildAsync();
                throw;
            }
            catch (Exception)
            {
                // A dropped or half-open connection must not leave the build running behind the next attempt.
                await StopRemoteBuildAsync();
                throw;
            }
            buildClock.Stop();
            var lockMessage = build.Lines.FirstOrDefault(line =>
                line.Contains("[build-lock]", StringComparison.Ordinal));
            if (lockMessage is not null) return await FailBuildAsync(tag, lockMessage.Trim());
            if (build.Exit != 0) return await FailBuildAsync(tag, $"The build failed, so nothing was changed: {Tail(build.Lines)}{JitBuildAdvice.For(build.Lines)}");

            var check = await Exec(JitCommands.EnsureImagesExist(ExpectedRefs(tag)), false, ct);
            if (check.Exit != 0) return await FailBuildAsync(tag, "The build finished but its images are missing, so nothing was changed.");
            await Say($"All images for {tag} are built.");
            await Step($"Built {string.Join(", ", buildNames)}", buildClock);
            }

            // A first deploy on a fresh server also gets the images and the supporting services (database, proxy, ...) the app needs.
            IReadOnlyList<string> lateSupporting = [];
            if (_state.CurrentTag is null)
            {
                stepClock.Restart();
                if (await EnsureOtherImagesAsync(services, tag, ct) is { } otherImages)
                    await Say(otherImages + " The deploy carries on; use Restart all services once that is fixed to bring up everything else.");
                var (early, late) = SupportingServices(services);
                lateSupporting = late.Where(n => !startOrder.Contains(n)).ToList();   // dependents that restart with the app are started by the swap itself
                if (early.Count > 0)
                {
                    if (await StartSupportingAsync(early, tag, mustStart: true, ct) is { } supportFailure)
                        return await FailBuildAsync(tag, supportFailure);
                    await Step($"Supporting services started: {string.Join(", ", early)}", stepClock);
                }
            }
            if (!Registry) await ShadowFingerprintAsync(config.Output, sha, tag, buildClock.Elapsed, ct);

            // 4b. Stop the legacy containers the person chose, only now: seconds of downtime, not the build's minutes.
            if (await StopLegacyAsync(ct) is { } legacyProblem) return Failed(legacyProblem);

            // 5. The point of no return. The state is saved first, so a crash from here on can be undone.
            var record = new ReleaseRecord(tag, sha, ExpectedRefs(tag), _clock.UtcNow) { ImageBindings = releaseImageBindings };
            await Move(DeployPhase.OldStopped, s => s with { InProgressTag = tag, InProgressAffected = startOrder, Releases = [.. s.Releases, record] }, ct);

            var swap = await SwapAsync(tag, startOrder, ct);
            if (swap is not null) return swap;
            if (lateSupporting.Count > 0)
            {
                stepClock.Restart();
                await StartSupportingAsync(lateSupporting, tag, mustStart: false, ct);
                await Step($"Supporting services started: {string.Join(", ", lateSupporting)}", stepClock);
            }

            // 6. Success.
            await Move(DeployPhase.Verified, ct: ct);
            await CommitAsync(CancellationToken.None);
            await Say($"Release {tag} is live (commit {sha[..7]}).");
            await Step($"Release {tag} is live");
            await StackAsync(tag, ct);
            await PruneAsync();
            return new(JitOutcome.Deployed, $"Release {tag} (commit {sha[..7]}) is live.", tag, sha);
        }

        /// <summary>
        /// Stops the legacy containers the person chose, after every image is built and before the new release starts.
        /// Only containers that are still legacy containers on this server are touched; a failure puts back any that
        /// did stop and returns a message, so the deploy stops before anything else changes.
        /// </summary>
        private async Task<string?> StopLegacyAsync(CancellationToken ct)
        {
            if (_req.LegacyToStop.Count == 0) return null;

            var legacy = await JitLegacy.ListAsync(_ssh, _t, _req.Project, ct);
            var byName = legacy.ToDictionary(container => container.Name, StringComparer.Ordinal);
            var names = _req.LegacyToStop.Where(byName.ContainsKey).Distinct(StringComparer.Ordinal).ToList();
            if (names.Count == 0) return null;

            await Say($"Stopping {names.Count} legacy container{(names.Count == 1 ? "" : "s")} so this release can take the ports: {string.Join(", ", names)}…");
            var stopped = names.Select(name => new LegacyStoppedRecord(name, byName[name].Image, _clock.UtcNow)).ToList();
            // Record first, then stop: a crash between the two still leaves a list the one-click action can restore.
            await Save(_state with
            {
                LegacyStopped = _state.LegacyStopped.Where(item => !names.Contains(item.Name)).Concat(stopped).ToList(),
            }, ct);
            var (ok, error) = await JitLegacy.StopAsync(_ssh, _t, names, ct);
            if (!ok)
            {
                await JitLegacy.StartAsync(_ssh, _t, names, ct);
                await Save(_state with { LegacyStopped = _state.LegacyStopped.Where(item => !names.Contains(item.Name)).ToList() }, ct);
                await Say($"[WARN] Could not stop the legacy containers: {error}");
                return $"The legacy containers could not be stopped, so nothing was changed: {error}";
            }
            return null;
        }

        /// <summary>Starts the legacy containers this deploy stopped, after a failure. Safe to call when none were stopped.</summary>
        public async Task RestoreLegacyAsync(CancellationToken ct)
        {
            var stopped = _state.LegacyStopped;
            if (stopped.Count == 0) return;

            var names = stopped.Select(item => item.Name).Distinct(StringComparer.Ordinal).ToList();
            await Say($"Starting the legacy container{(names.Count == 1 ? "" : "s")} again: {string.Join(", ", names)}…");
            var (ok, error) = await JitLegacy.StartAsync(_ssh, _t, names, ct);
            if (!ok)
            {
                await Say($"[WARN] Could not start the legacy containers again: {error}. Start them by hand from the project page.");
                return;
            }
            await Save(_state with { LegacyStopped = [] }, ct);
        }

        /// <summary>Stops the affected services (dependents first) and starts them from the given tag (dependencies first), checking each. Null on success, else the rolled-back result.</summary>
        private async Task<JitDeployResult?> SwapAsync(string tag, IReadOnlyList<string> startOrder, CancellationToken ct)        {
            foreach (var svc in startOrder.Reverse())
            {
                await Say($"Stopping {svc}…");
                var stop = await Exec(JitCommands.StopService(_ctx, svc, _s.StopGraceSeconds, _bindings, tag), true, ct, mergeStderr: true);
                if (stop.Exit != 0) return await RollbackAsync(svc, $"it could not be stopped ({Tail(stop.Lines, 1)})");
            }

            await Move(DeployPhase.NewStarted, ct: ct);
            foreach (var svc in startOrder)
            {
                var svcClock = global::System.Diagnostics.Stopwatch.StartNew();
                await Say($"Starting {svc}…");
                var start = await Exec(JitCommands.StartService(_ctx, svc, _bindings, tag), true, ct, mergeStderr: true);
                if (start.Exit != 0) return await RollbackAsync(svc, StartFailure(start.Lines));

                var gate = await GateAsync(svc, tag, ct);
                if (gate.Verdict != GateVerdict.Pass) return await RollbackAsync(svc, gate.Reason);
                await Say($"{svc} passed its health check: {gate.Reason}.");
                await Step($"{svc} is running and healthy", svcClock);
            }

            return null;
        }

        // ── building ─────────────────────────────────────────────────────────

        private async Task<JitDeployResult> FailBuildAsync(string tag, string message)
        {
            await CleanupFailedBuildAsync(tag);
            return Failed(message);
        }

        private async Task CleanupFailedBuildAsync(string? tag)
        {
            var none = CancellationToken.None;
            if (tag is not null && _req.ImageSource == JitImageSource.BuildOnServer)
            {
                await Say($"Removing the partly built images of {tag}.");
                await Exec(JitCommands.RemoveImages(ExpectedRefs(tag)), true, none);
            }
            if (_state.Phase is DeployPhase.Building or DeployPhase.Pulling) await Move(DeployPhase.FailedBuild, ct: none);
            await Move(DeployPhase.Idle, s => s with { InProgressTag = null }, none);
        }

        // ── health gate ──────────────────────────────────────────────────────

        private async Task<GateDecision> GateAsync(string service, string tag, CancellationToken ct)
        {
            var options = new GateOptions(TimeSpan.FromSeconds(_s.HealthTimeoutSeconds), TimeSpan.FromSeconds(_s.SettleSeconds));
            var poll = TimeSpan.FromSeconds(_s.PollSeconds);
            var cap = (options.HealthTimeout > options.SettleTime ? options.HealthTimeout : options.SettleTime) + poll * 4;
            var began = _clock.UtcNow;
            var baseline = new Dictionary<int, int>();

            while (true)
            {
                var probe = await Exec(JitCommands.ProbeService(_ctx, service, _bindings, tag), false, ct);
                if (probe.Exit != 0) return new(GateVerdict.Fail, "its status could not be checked");

                IReadOnlyList<ProbeResult> results;
                try { results = ProbeParser.Parse(string.Join("\n", probe.Lines)); }
                catch (FormatException ex) { return new(GateVerdict.Fail, ex.Message); }
                if (results.Count == 0) return new(GateVerdict.Fail, "no container was created for it");

                var elapsed = _clock.UtcNow - began;
                var decisions = results.Select((p, i) =>
                {
                    baseline.TryAdd(i, p.RestartCount);
                    return HealthGate.Decide(new GateObservation(p.State, p.Health, p.RestartCount, baseline[i], elapsed), options);
                }).ToList();

                var bad = decisions.FirstOrDefault(d => d.Verdict == GateVerdict.Fail);
                if (bad is not null) return bad;
                if (decisions.All(d => d.Verdict == GateVerdict.Pass)) return decisions[0];
                if (elapsed > cap) return new(GateVerdict.Fail, $"it did not settle within {(int)cap.TotalSeconds} seconds");

                await _clock.DelayAsync(poll, ct);
            }
        }

        // ── commit and retention ─────────────────────────────────────────────

        private Task CommitAsync(CancellationToken ct) =>
            Move(DeployPhase.Idle, s => s with
            {
                PreviousTag = s.CurrentTag,
                CurrentTag = s.InProgressTag,
                InProgressTag = null,
                InProgressAffected = [],
                InProgressReusesRelease = false,
            }, ct);

        /// <summary>Removes releases beyond the keep count. It can never fail the deploy.</summary>
        private async Task PruneAsync()
        {
            try
            {
                var none = CancellationToken.None;
                var repos = _req.Services.Select(s => s.ImageRef).Distinct().ToList();
                var all = await Exec(JitCommands.ListImages(), false, none);
                var running = await Exec(JitCommands.ListContainerImages(), false, none);
                if (all.Exit != 0 || running.Exit != 0) { await Say("Skipping cleanup of old releases: the image list could not be read."); return; }

                var onDisk = ImageListParser.ReleasesFrom(ImageListParser.Parse(all.Lines), repos);
                var known = _state.Releases.Select(r => new ReleaseInfo(r.Tag, r.Images)).ToList();
                foreach (var d in onDisk)
                {
                    var i = known.FindIndex(k => k.Tag == d.Tag);
                    if (i < 0) known.Add(d); else known[i] = new ReleaseInfo(d.Tag, known[i].Images.Union(d.Images).ToList());
                }

                var prune = ReleaseRetention.SelectToPrune(known, _s.ReleasesToKeep, _state.CurrentTag, _state.PreviousTag,
                    ImageListParser.Parse(running.Lines).ToHashSet(StringComparer.Ordinal));
                if (prune.Count == 0) return;

                await Say($"Removing old releases beyond the {Math.Max(_s.ReleasesToKeep, ReleaseRetention.MinimumToKeep)} kept: {string.Join(", ", prune)}.");
                await RemoveReleaseImagesAsync(prune.SelectMany(t => known.First(k => k.Tag == t).Images), true, none);
                await Save(_state with { Releases = _state.Releases.Where(r => !prune.Contains(r.Tag)).ToList() }, none);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await Say($"Warning: cleaning up old releases failed ({ex.Message}). The deploy itself succeeded.");
            }
        }

        // ── rollback ─────────────────────────────────────────────────────────

        private async Task RemoveReleaseImagesAsync(IEnumerable<string> refs, bool forward, CancellationToken ct)
        {
            var list = refs.Distinct(StringComparer.Ordinal).ToList();
            if (list.Count == 0) return;
            if (list.All(r => r.Contains("@sha256:", StringComparison.Ordinal)))
                await Exec(JitCommands.RemoveRegistryImages(list), forward, ct);
            else
                await Exec(JitCommands.RemoveImages(list), forward, ct);
        }

        private async Task<JitDeployResult> RollbackAsync(string? failedService, string reason)
        {
            var none = CancellationToken.None;
            var failedTag = _state.InProgressTag;
            var startOrder = _state.InProgressAffected;
            var prevTag = _state.CurrentTag;
            var because = failedService is null ? $"The deploy stopped because {reason}." : $"{failedService} {reason}.";

            await Say($"{(failedService is null ? "Stopping" : $"{failedService} failed ({reason}). Stopping")} the new release and rolling back…");
            await Move(DeployPhase.RollingBack, ct: none);

            if (failedTag is null)
            {
                await Move(DeployPhase.RolledBack, ct: none);
                await Move(DeployPhase.Idle, ct: none);
                return new(JitOutcome.RolledBack, "There was no release in progress to roll back.");
            }

            async Task StopAll()
            {
                foreach (var svc in startOrder.Reverse())
                {
                    await Say($"Stopping {svc}…");
                    var r = await Exec(JitCommands.StopService(_ctx, svc, _s.StopGraceSeconds, _bindings, failedTag), true, none);
                    if (r.Exit != 0) await Say($"Warning: {svc} did not stop cleanly; continuing.");
                }
            }

            await StopAll();

            var reused = _state.InProgressReusesRelease;
            async Task ForgetFailedRelease()
            {
                if (reused) await Say($"Release {failedTag} is kept: it was an older release you chose to go back to.");
                else if (!Registry)
                {
                    await Say($"Removing the images of the failed release {failedTag}.");
                    await Exec(JitCommands.RemoveImages(ExpectedRefs(failedTag)), true, none);
                }
                await Move(DeployPhase.RolledBack, s => s with
                {
                    InProgressTag = null,
                    InProgressAffected = [],
                    InProgressReusesRelease = false,
                    Releases = reused ? s.Releases : s.Releases.Where(r => r.Tag != failedTag).ToList(),
                }, none);
                await Move(DeployPhase.Idle, ct: none);
            }

            if (prevTag is null)
            {
                await ForgetFailedRelease();
                return new(JitOutcome.FailedNoPreviousRelease,
                    $"{because} There is no previous release on this server to restore, so the services that were stopped stay stopped. Fix the problem and deploy again.",
                    failedTag, null, failedService);
            }

            var prev = _state.Releases.FirstOrDefault(r => r.Tag == prevTag);
            if (prev is not null)
                for (var attempt = 1; attempt <= 2; attempt++)
                {
                    await Say($"Restoring release {prevTag} (attempt {attempt} of 2)…");
                    if (await RestoreAsync(prev, startOrder)) goto restored;
                    await Say($"Restoring {prevTag} did not work on attempt {attempt}.");
                    if (attempt == 1) await StopAll();
                }

            await Move(DeployPhase.RollbackFailed, ct: none);
            return new(JitOutcome.RollbackFailed,
                $"{because} Rolling back to {prevTag} did not work either, and the server may be partly stopped. " +
                "To restore it by hand, run these on the server, in order:\n" + ManualCommands(prev, prevTag, startOrder),
                failedTag, null, failedService);

            restored:
            await ForgetFailedRelease();
            await Say($"Release {prevTag} is running again.");
            await StackAsync(prevTag, CancellationToken.None);
            return new(JitOutcome.RolledBack,
                reused
                    ? $"{because} Rolled back: release {prevTag} is running again, and release {failedTag} is still kept."
                    : $"{because} Rolled back: release {prevTag} is running again and the failed release {failedTag} was removed.",
                prevTag, prev.Sha, failedService);
        }

        private async Task<bool> RestoreAsync(ReleaseRecord prev, IReadOnlyList<string> startOrder)
        {
            var none = CancellationToken.None;
            _bindings = BindingsFor(prev, prev.Tag);
            if (Registry && await EnsureRegistryImagesAvailableAsync(prev.Images, true, none) is not null) return false;
            var checkout = await Exec(JitCommands.CheckoutKeepingData(_t, prev.Sha), true, none);
            if (checkout.Exit != 0) return false;

            var order = startOrder;
            var config = await Exec(JitCommands.ComposeConfig(_ctx, _bindings, prev.Tag), false, none);
            if (config.Exit == 0)
            {
                try
                {
                    var existing = ComposeConfig.Parse(string.Join("\n", config.Lines)).Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
                    order = startOrder.Where(existing.Contains).ToList();   // a service added by the failed release has nothing to restore
                }
                catch (ComposeConfigException) { }
            }

            foreach (var svc in order)
            {
                await Say($"Starting {svc} from release {prev.Tag}…");
                var start = await Exec(JitCommands.StartService(_ctx, svc, _bindings, prev.Tag), true, none);
                if (start.Exit != 0) return false;
                var gate = await GateAsync(svc, prev.Tag, none);
                if (gate.Verdict != GateVerdict.Pass) { await Say($"{svc} is not healthy after the restore: {gate.Reason}."); return false; }
            }
            return true;
        }

        private string ManualCommands(ReleaseRecord? prev, string prevTag, IReadOnlyList<string> startOrder)
        {
            var steps = new List<string>();
            if (prev is not null) steps.Add(JitCommands.CheckoutKeepingData(_t, prev.Sha));
            steps.AddRange(startOrder.Select(s => JitCommands.StartService(_ctx, s, _bindings, prevTag)));
            return string.Join("\n", steps.Select((s, i) => $"  {i + 1}. {s}"));
        }
    }
}
