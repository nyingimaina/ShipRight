using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Serilog;
using ShipRight.Modules.Builds;
using ShipRight.Modules.Identity;
using ShipRight.Modules.Servers;
using ShipRight.Modules.Transfer;
using ShipRight.Modules.VersionFiles;

namespace ShipRight.Modules.Projects;

public static class ProjectRouter
{
    private static readonly Regex DockerImageRegex =
        new(@"^[a-z0-9._\-\/]+$", RegexOptions.Compiled);

    public static void MapProjectRoutes(this WebApplication app, bool cloudMode = false)
    {
        app.MapGet("/api/projects", async (IProjectStore store, ClaimsPrincipal user) =>
            Results.Ok((await store.GetAllAsync()).Select(p => RedactCredentialsFor(user, p))));

        app.MapPost("/api/projects/detect", (DetectRequest req) =>
        {
            // Reading a folder on the machine running ShipRight is a desktop-only ability: in cloud that machine
            // holds every company's data. A cloud project reads its files through /api/git instead.
            if (cloudMode)
                return Results.NotFound(new { isError = true, message = "Detecting a folder on the ShipRight machine is not available here. Connect a repository instead." });

            if (string.IsNullOrWhiteSpace(req.RootPath))
                return Results.BadRequest(new { isError = true, message = "rootPath is required." });
            if (req.RootPath.Contains("..") || req.RootPath.Contains('\0'))
                return Results.BadRequest(new { isError = true, message = "Invalid path." });
            if (!Directory.Exists(req.RootPath))
                return Results.NotFound(new { isError = true, message = $"Directory not found: {req.RootPath}" });

            Log.Information("Detecting project config from {RootPath}", req.RootPath);
            var result = ProjectDetector.Detect(req.RootPath);
            return Results.Ok(result);
        });

        app.MapGet("/api/projects/{id}", async (string id, IProjectStore store, ClaimsPrincipal user) =>
        {
            var project = await store.GetByIdAsync(id);
            return project is null
                ? Results.NotFound(Error($"Project '{id}' not found."))
                : Results.Ok(RedactCredentialsFor(user, project));
        });

        app.MapPost("/api/projects", async (ProjectConfig input, IProjectStore store, IProjectGroupStore groups,
            IServerStore servers) =>
        {
            var prepared = await WithServerFromStoreAsync(input, servers);

            if (await GroupProblemAsync(prepared.GroupId, groups) is { } groupProblem)
                return Results.BadRequest(Error(groupProblem, "groupId"));

            var errors = await ValidateAsync(prepared, store, isNew: true, serverSide: cloudMode);
            if (errors.Count > 0)
            {
                Log.Warning("Project creation validation failed for '{ProjectName}': {Errors}",
                    prepared.Name, Newtonsoft.Json.JsonConvert.SerializeObject(errors));
                return Results.BadRequest(errors);
            }

            var id = await NewProjectIdAsync(cloudMode, prepared.Name, store);
            var project = prepared with { Id = id, CreatedAt = DateTime.UtcNow, ModifiedAt = DateTime.UtcNow };
            await store.SaveAsync(project);
            Log.Information("Project created: {ProjectId} ({ProjectName})", project.Id, project.Name);
            return Results.Created($"/api/projects/{project.Id}", project);
        });

        app.MapPut("/api/projects/{id}", async (string id, ProjectConfig input, IProjectStore store,
            IProjectGroupStore groups, IServerStore servers) =>
        {
            var prepared = await WithServerFromStoreAsync(input, servers);

            if (await GroupProblemAsync(prepared.GroupId, groups) is { } groupProblem)
                return Results.BadRequest(Error(groupProblem, "groupId"));

            var existing = await store.GetByIdAsync(id);
            if (existing is null)
                return Results.NotFound(Error($"Project '{id}' not found."));

            var errors = await ValidateAsync(prepared with { Id = id }, store, isNew: false, serverSide: cloudMode);
            if (errors.Count > 0)
            {
                Log.Warning("Project update validation failed for '{ProjectId}': {Errors}",
                    id, Newtonsoft.Json.JsonConvert.SerializeObject(errors));
                return Results.BadRequest(errors);
            }

            var updated = prepared with { Id = id, CreatedAt = existing.CreatedAt, ModifiedAt = DateTime.UtcNow };
            await store.SaveAsync(updated);
            Log.Information("Project updated: {ProjectId}", id);
            return Results.Ok(updated);
        });

        app.MapDelete("/api/projects/{id}", async (string id, IProjectStore store) =>
        {
            var existing = await store.GetByIdAsync(id);
            if (existing is null)
                return Results.NotFound(Error($"Project '{id}' not found."));

            await store.DeleteAsync(id);
            Log.Information("Project deleted: {ProjectId}", id);
            return Results.NoContent();
        });

        app.MapGet("/api/projects/{id}/current-versions", async (string id, IProjectStore store, IBuildStore buildStore) =>
        {
            var project = await store.GetByIdAsync(id);
            if (project is null) return Results.NotFound(Error($"Project '{id}' not found."));

            // If the last build failed, suggest the same versions it attempted so the user
            // can retry without a spurious increment.
            var lastBuilds = await buildStore.QueryAsync(id, null, null, null, null, 1, 1);
            var lastBuild = lastBuilds.FirstOrDefault();
            var lastFailedVersions = lastBuild?.Status is
                BuildStatus.BuildFailed or BuildStatus.PushFailed or BuildStatus.DeployFailed
                ? lastBuild.Versions.ToDictionary(v => v.ServiceName, v => v.NewVersion)
                : null;

            var results = new List<object>();
            foreach (var svc in project.Services)
            {
                try
                {
                    var v = await VersionFileService.ReadAsync(svc);
                    // Suggest the same version as the failed build when it matches the file —
                    // the file was already updated to that version, no further bump is needed.
                    var suggestedNext =
                        lastFailedVersions != null &&
                        lastFailedVersions.TryGetValue(svc.Name, out var failed) &&
                        failed == v.Version
                            ? v.Version
                            : VersionFileService.SuggestNext(v.Version);
                    results.Add(new
                    {
                        serviceName = v.ServiceName,
                        version = v.Version,
                        suggestedNext,
                        versionFilePath = v.VersionFilePath,
                        error = (string?)null
                    });
                }
                catch (Exception ex)
                {
                    results.Add(new
                    {
                        serviceName = svc.Name,
                        version = (string?)null,
                        suggestedNext = (string?)null,
                        versionFilePath = svc.VersionFilePath,
                        error = ex.Message
                    });
                }
            }
            return Results.Ok(results);
        });

        app.MapPost("/api/projects/{id}/create-version-file", async (string id, CreateVersionFileRequest request, IProjectStore store) =>
        {
            var project = await store.GetByIdAsync(id);
            if (project is null) return Results.NotFound(Error($"Project '{id}' not found."));

            var svc = project.Services.FirstOrDefault(s => s.Name == request.ServiceName);
            if (svc is null) return Results.NotFound(Error($"Service '{request.ServiceName}' not found in project '{id}'."));

            try
            {
                await VersionFileService.WriteAsync(svc.VersionFilePath, request.Version);
                Log.Information("Version file created for service '{Service}' in project '{Project}': {Path} → {Version}",
                    request.ServiceName, id, svc.VersionFilePath, request.Version);
                return Results.Ok(new { message = $"version.txt created for '{request.ServiceName}' with version {request.Version}." });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { isError = true, message = ex.Message });
            }
        });
    }

    record CreateVersionFileRequest(string ServiceName, string Version);

    // API-004 / SEC-10: a non-Admin may still list and open projects (R5), but the stored credentials are
    // blanked before the response. Desktop/local mode has no sign-in and no roles, so the local owner
    // (unauthenticated) keeps everything; the company-scoped store is left untouched for internal use.
    internal static ProjectConfig RedactCredentialsFor(ClaimsPrincipal user, ProjectConfig project)
    {
        if (user.Identity?.IsAuthenticated != true) return project;
        if (user.IsInRole(AppRoles.Admin)) return project;
        return project with
        {
            Services = project.Services
                .Select(s => s with { DockerPassword = string.Empty })
                .ToList(),
            Database = project.Database is null ? null : project.Database with { RootPassword = string.Empty },
        };
    }

    internal static object Error(string message, string? field = null) =>
        field is null
            ? new { isError = true, message }
            : new { isError = true, message, field };

    /// <summary>A project may point at a group that exists in this company, or at nothing. Never at a stranger's group.</summary>
    internal static async Task<string?> GroupProblemAsync(string? groupId, IProjectGroupStore groups)
    {
        if (string.IsNullOrWhiteSpace(groupId)) return null;
        return await groups.GetByIdAsync(groupId.Trim()) is null
            ? "That group no longer exists. Pick another one, or leave this project ungrouped."
            : null;
    }

    /// <summary>
    /// Fills the connection details a project leaves blank from the server record it points at. Older projects (and
    /// database-only ones) kept no SSH key of their own; the key lives on the server record. Without this, editing
    /// such a project is refused with "SSH key path is required" even though the key is one lookup away. Details the
    /// project already carries are never overwritten.
    /// </summary>
    internal static async Task<ProjectConfig> WithServerFromStoreAsync(ProjectConfig project, IServerStore? servers)
    {
        if (servers is null) return project;

        var serverId = string.IsNullOrWhiteSpace(project.Server.Id) ? project.ServerId : project.Server.Id;
        if (string.IsNullOrWhiteSpace(serverId)) return project;

        if (await servers.GetByIdAsync(serverId) is not { } stored) return project;

        var local = project.Server;
        static string Pick(string localValue, string storedValue) =>
            string.IsNullOrWhiteSpace(localValue) ? storedValue : localValue;

        return project with
        {
            ServerId = string.IsNullOrWhiteSpace(project.ServerId) ? serverId : project.ServerId,
            Server = local with
            {
                Id = string.IsNullOrWhiteSpace(local.Id) ? serverId : local.Id,
                Name = Pick(local.Name, stored.Name),
                Host = Pick(local.Host, stored.Host),
                Username = Pick(local.Username, stored.Username),
                SshKeyPath = Pick(local.SshKeyPath, stored.SshKeyPath),
                TailnetId = Pick(local.TailnetId, stored.TailnetId),
                RemoteWorkingDir = Pick(local.RemoteWorkingDir, stored.RemoteWorkingDir),
                RebuildScript = Pick(local.RebuildScript, stored.RebuildScript),
                ManagedSshKey = local.ManagedSshKey || stored.ManagedSshKey,
                ManagedSshKeyAuthorized = local.ManagedSshKeyAuthorized || stored.ManagedSshKeyAuthorized,
            },
        };
    }

    /// <summary>
    /// A new project's id. Cloud projects are keyed by GUID because the company-scoped store writes Project.Id as a
    /// CHAR(36) and parses it; a readable slug there fails project creation with "Unrecognized Guid format". Desktop
    /// keeps the readable slug, which is friendlier in folders and links.
    /// </summary>
    internal static async Task<string> NewProjectIdAsync(bool cloudMode, string name, IProjectStore store) =>
        cloudMode ? Guid.NewGuid().ToString("N") : await GenerateUniqueIdAsync(name, store);

    internal static async Task<string> GenerateUniqueIdAsync(string name, IProjectStore store)
    {
        var slug = new string(name.ToLowerInvariant()
            .Replace(' ', '-')
            .Where(c => char.IsLetterOrDigit(c) || c == '-')
            .ToArray());
        if (string.IsNullOrEmpty(slug)) return Guid.NewGuid().ToString("N")[..8];

        if (await store.GetByIdAsync(slug) is null) return slug;
        for (int i = 2; i < 100; i++)
        {
            var candidate = $"{slug}-{i}";
            if (await store.GetByIdAsync(candidate) is null) return candidate;
        }
        return Guid.NewGuid().ToString("N")[..8];
    }

    internal static async Task<List<object>> ValidateAsync(ProjectConfig p, IProjectStore store, bool isNew, bool serverSide = false)    {
        var errors = new List<object>();
        void Err(string field, string msg) => errors.Add(Error(msg, field));
        bool IsLinux() => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
        bool freeform = p.Type == ProjectType.Freeform;

        // A cloud project reads its code from a repository. A path on the machine running ShipRight belongs to no
        // single company, so a project may not name one - not a checkout, not a WSL folder. A project that already
        // had one keeps it untouched (so people can still rename or retarget it), but the paths cannot change and
        // no new project can introduce one. Desktop keeps both, because there the machine is the person's own.
        if (serverSide)
        {
            var stored = isNew ? null : await store.GetByIdAsync(p.Id);
            var sameCheckout = stored is not null
                && p.GitRepos.Select(g => g.RepoPath.Trim())
                    .SequenceEqual(stored.GitRepos.Select(g => g.RepoPath.Trim()), StringComparer.Ordinal)
                && string.Equals(p.Wsl.WorkingDir ?? string.Empty, stored.Wsl.WorkingDir ?? string.Empty, StringComparison.Ordinal);

            if (!sameCheckout && p.GitRepos.Count > 0)
                Err("gitRepos", "A cloud project builds from a repository address, not a folder on the ShipRight machine. Remove the folder and connect the repository instead.");
            if (!sameCheckout && !string.IsNullOrWhiteSpace(p.Wsl.WorkingDir))
                Err("wsl.workingDir", "A cloud project has no WSL folder. Remove it and connect the repository instead.");
        }

        // For freeform projects, only require what the user opted into.
        // A deployment server is needed when Deploy is selected or a database is configured.
        bool needServer = !freeform || p.Features.Deploy || p.Database != null;
        // Git repos are only forced for freeform when the Git component is selected.
        bool needGit = (p.Services.Count > 0 && !freeform) || (freeform && p.Features.Git);
        // A WSL build directory is a workstation concept: a project that builds on the server has no WSL to point at.
        bool needWsl = !serverSide && (p.Services.Count > 0 || (freeform && p.Features.Docker));

        // Name
        if (string.IsNullOrWhiteSpace(p.Name))
            Err("name", "Project name is required.");
        else if (p.Name.Length > 100)
            Err("name", "Project name must be 100 characters or fewer.");
        else
        {
            var dup = await store.GetByNameAsync(p.Name);
            if (dup is not null && dup.Id != p.Id)
                Err("name", $"A project named '{p.Name}' already exists.");
        }

        // Services (optional for freeform projects; validated when present)
        if (p.Services.Count > 10)
            Err("services", "A project can have at most 10 services.");
        else if (p.Services.Count > 0)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < p.Services.Count; i++)
            {
                var s = p.Services[i];
                string F(string f) => $"services[{i}].{f}";

                if (string.IsNullOrWhiteSpace(s.Name)) Err(F("name"), "Service name is required.");
                else if (s.Name.Length > 100) Err(F("name"), "Service name must be 100 characters or fewer.");
                else if (!names.Add(s.Name)) Err(F("name"), $"Duplicate service name '{s.Name}'.");

                ValidatePath(s.VersionFilePath, F("versionFilePath"), errors, mustExistAsFile: IsLinux() && !serverSide);
                ValidatePath(s.BuildContextPath, F("buildContextPath"), errors, mustExistAsDir: IsLinux() && !serverSide);

                if (string.IsNullOrWhiteSpace(s.DockerImageName))
                    Err(F("dockerImageName"), "Docker image name is required.");
                else if (s.DockerImageName.Contains(':'))
                    Err(F("dockerImageName"), "Docker image name must not include a tag (remove the colon and tag).");
                else if (!DockerImageRegex.IsMatch(s.DockerImageName))
                    Err(F("dockerImageName"), "Docker image name contains invalid characters (use lowercase letters, digits, '.', '-', '/', '_' only).");
            }
        }

        // GitRepos (required only when the project needs them)
        if (p.GitRepos.Count == 0 && needGit)
            Err("gitRepos", "At least one git repository is required.");
        for (int i = 0; i < p.GitRepos.Count; i++)
        {
            var g = p.GitRepos[i];
            string GF(string f) => $"gitRepos[{i}].{f}";

            if (string.IsNullOrWhiteSpace(g.RepoPath))
                Err(GF("repoPath"), "Git repository path is required.");
            else
            {
                // A bundle imported without a local root keeps the portable token. That is not a broken checkout:
                // it means this machine has no copy, which is normal for a project that builds on its server.
                var portable = g.RepoPath.Contains(BundlePathRelocator.RootToken, StringComparison.OrdinalIgnoreCase);
                ValidatePath(g.RepoPath, GF("repoPath"), errors);
                if (!portable && !serverSide && IsLinux() && !Directory.Exists(Path.Combine(g.RepoPath, ".git")))
                    Err(GF("repoPath"), $"No .git directory found at '{g.RepoPath}'.");
            }

            if (string.IsNullOrWhiteSpace(g.DeployBranch))
                Err(GF("deployBranch"), "Deploy branch is required.");
            else if (g.DeployBranch.Length > 100)
                Err(GF("deployBranch"), "Deploy branch must be 100 characters or fewer.");
        }

        // WSL (required only when services are present)
        if (needWsl)
        {
            if (string.IsNullOrWhiteSpace(p.Wsl.WorkingDir))
                Err("wsl.workingDir", "WSL working directory is required.");
            else if (!p.Wsl.WorkingDir.StartsWith('/'))
                Err("wsl.workingDir", "WSL working directory must be an absolute Linux path starting with '/'.");
        }

        // Server
        if (needServer)
        {
            if (string.IsNullOrWhiteSpace(p.Server.Host)) Err("server.host", "Host is required.");
            else if (p.Server.Host.Length > 253) Err("server.host", "Host must be 253 characters or fewer.");

            if (string.IsNullOrWhiteSpace(p.Server.Username)) Err("server.username", "Username is required.");
            else if (p.Server.Username.Contains(' ')) Err("server.username", "Username must not contain spaces.");
            else if (p.Server.Username.Length > 100) Err("server.username", "Username must be 100 characters or fewer.");

            if (string.IsNullOrWhiteSpace(p.Server.SshKeyPath))
                Err("server.sshKeyPath", "SSH key path is required.");
            else
            {
                ValidatePath(p.Server.SshKeyPath, "server.sshKeyPath", errors, mustExistAsFile: IsLinux());
                if (IsLinux() && File.Exists(p.Server.SshKeyPath))
                {
                    try
                    {
                        var mode = File.GetUnixFileMode(p.Server.SshKeyPath);
                        if ((mode & (UnixFileMode.GroupRead | UnixFileMode.OtherRead)) != 0)
                            errors.Add(new { isError = false, field = "server.sshKeyPath",
                                message = $"SSH key has insecure permissions. Run: chmod 600 {p.Server.SshKeyPath}" });
                    }
                    catch { /* Permissions check unavailable */ }
                }
            }

            if (string.IsNullOrWhiteSpace(p.Server.RemoteWorkingDir))
                Err("server.remoteWorkingDir", "Remote working directory is required.");
            else if (!p.Server.RemoteWorkingDir.StartsWith('/'))
                Err("server.remoteWorkingDir", "Remote working directory must start with '/'.");

            if (!string.IsNullOrWhiteSpace(p.Server.RebuildScript))
            {
                if (p.Server.RebuildScript.Contains('/') || p.Server.RebuildScript.Contains('\\'))
                    Err("server.rebuildScript", "Rebuild script name must not contain path separators.");
                else if (p.Server.RebuildScript.Length > 100)
                    Err("server.rebuildScript", "Rebuild script name must be 100 characters or fewer.");
            }
        }

        // Retention settings (registry image count + local cache) — independent, additive
        errors.AddRange(ProjectRetentionValidator.Validate(p));

        return errors;
    }

    private static void ValidatePath(string path, string field, List<object> errors,
        bool mustExistAsFile = false, bool mustExistAsDir = false)
    {
        void Err(string msg) => errors.Add(Error(msg, field));
        if (string.IsNullOrWhiteSpace(path)) { Err("Path is required."); return; }
        if (path.Length > 4096) { Err("Path exceeds 4096 characters."); return; }
        if (path.Contains('\0')) { Err("Path contains invalid null characters."); return; }
        if (path.Contains("..")) { Err("Path traversal ('..') is not allowed."); return; }

        if (mustExistAsFile && !File.Exists(path)) Err($"File not found: {path}");
        if (mustExistAsDir && !Directory.Exists(path)) Err($"Directory not found: {path}");
    }
}
