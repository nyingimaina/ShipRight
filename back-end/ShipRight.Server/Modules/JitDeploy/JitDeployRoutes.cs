using System.Security.Claims;
using Serilog;
using ShipRight.Modules.Projects;
using ShipRight.Shared.Diagnostics;

namespace ShipRight.Modules.JitDeploy;

public record RollbackRequest(string? Tag);

/// <summary>Force recovering drops a deploy whose task can no longer be reached, then recovers normally.</summary>
public record JitRecoverOptions(bool Force = false);

/// <summary>Endpoints for build-on-server deploys. They live under their own path, so no existing endpoint changes.</summary>
public static class JitDeployRoutes
{
    public static void MapJitDeployRoutes(this WebApplication app)
    {
        static string? Who(ClaimsPrincipal? u) => u?.FindFirst("display_name")?.Value ?? u?.FindFirst(ClaimTypes.Name)?.Value ?? u?.Identity?.Name;

        app.MapGet("/api/jit/{id}/config", (string id, IProjectStore projects, IJitConfigStore configs) =>
            HandleGetConfigAsync(id, projects, configs));
        app.MapPut("/api/jit/{id}/config", (string id, JitDeployConfig body, IProjectStore projects, IJitConfigStore configs) =>
            HandleSaveConfigAsync(id, body, projects, configs));
        app.MapPost("/api/jit/{id}/deploy", (string id, JitDeployOptions? options, ClaimsPrincipal user, JitDeployService svc, JitDryRunService dry) =>
            options?.DryRun == true
                ? HandleDryRunAsync(id, options, Who(user), dry)
                : HandleDeployAsync(id, options, Who(user), svc));
        app.MapPost("/api/jit/{id}/dry-run", (string id, JitDeployOptions? options, ClaimsPrincipal user, JitDryRunService svc) =>
            HandleDryRunAsync(id, options, Who(user), svc));
        app.MapGet("/api/jit/{id}/deploy-attempts/{attemptId}/download", (string id, string attemptId, IProjectStore projects, JitDeployAttemptStore store) =>
            HandleDownloadAttemptAsync(id, attemptId, projects, store));
        app.MapGet("/api/jit/{id}/deploy-attempts/{attemptId}", (string id, string attemptId, IProjectStore projects, JitDeployAttemptStore store) =>
            HandleViewAttemptAsync(id, attemptId, projects, store));
        app.MapGet("/api/jit/{id}/network-check", (string id, IProjectStore projects, NetworkSnapshot snapshot, CancellationToken ct) =>
            HandleNetworkCheckAsync(id, projects, snapshot, ct));
        app.MapPost("/api/jit/{id}/recover", (string id, JitRecoverOptions? options, ClaimsPrincipal user, JitDeployService svc) =>
            HandleRecoverAsync(id, options ?? new JitRecoverOptions(), Who(user), svc));
        app.MapPost("/api/jit/{id}/cancel", (string id, JitDeployService svc) => HandleCancelAsync(id, svc));
        app.MapGet("/api/jit/{id}/processes", (string id, JitDeployService svc) => HandleProcessesAsync(id, svc));
        app.MapPost("/api/jit/{id}/processes/stop", (string id, JitProcessStopRequest request, JitDeployService svc) =>
            HandleStopProcessAsync(id, request, svc));
        app.MapPost("/api/jit/{id}/restart-all", (string id, ClaimsPrincipal user, JitDeployService svc) =>
            HandleRestartAllAsync(id, Who(user), svc));
        app.MapPost("/api/jit/{id}/rollback", (string id, RollbackRequest req, ClaimsPrincipal user, JitDeployService svc) =>
            HandleRollbackAsync(id, req, Who(user), svc));
        app.MapGet("/api/jit/{id}/releases", (string id, JitDeployService svc) => HandleReleasesAsync(id, svc));
        app.MapGet("/api/jit/{id}/dependents", (string id, JitDeployService svc) => HandleDependentsAsync(id, svc));
        app.MapGet("/api/jit/{id}/legacy", (string id, JitDeployService svc) => HandleLegacyAsync(id, svc));
        app.MapPost("/api/jit/{id}/legacy/start", (string id, JitDeployService svc) => HandleStartLegacyAsync(id, svc));
        app.MapPost("/api/jit/{id}/clean-cache", (string id, JitDeployService svc) => HandleCleanCacheAsync(id, svc));
    }

    private static object Err(string message, string? field = null) => ProjectRouter.Error(message, field);

    internal static async Task<IResult> HandleGetConfigAsync(string id, IProjectStore projects, IJitConfigStore configs)
    {
        var project = await projects.GetByIdAsync(id);
        if (project is null) return Results.NotFound(Err($"Project '{id}' not found."));

        JitDeployConfig cfg;
        try { cfg = await configs.GetAsync(id) ?? new JitDeployConfig(); }
        catch (InvalidDataException ex) { return Results.Problem(ex.Message); }

        var services = JitDeployMapper.Services(project, cfg).Select(s => new
        {
            name = s.Name,
            tagVariable = s.TagVariable,
            imageRef = s.ImageRef,
            composeImageLine = $"${{{s.TagVariable}:-{s.ImageRef}:latest}}",
        }).ToList();

        var problems = cfg.Enabled ? JitDeployMapper.Map(project, cfg).Problems : [];
        // A saved address may predate the rule against secrets in addresses: never send one to the screen.
        var shown = cfg with { RepoUrl = GitAddressForms.Analyse(cfg.RepoUrl).Original };
        var help = cfg.Enabled ? JitServiceHelp.For(project, cfg, problems) : null;
        return Results.Ok(new
        {
            config = shown, services, problems,
            serviceHelp = help is null ? null : new { explanation = help.Explanation, steps = help.Steps, found = help.Found },
        });
    }

    internal static async Task<IResult> HandleSaveConfigAsync(string id, JitDeployConfig body, IProjectStore projects, IJitConfigStore configs)
    {
        if (await projects.GetByIdAsync(id) is null) return Results.NotFound(Err($"Project '{id}' not found."));

        var problems = JitEnvConfigValidator.Validate(body);
        if (problems.Count > 0)
            return Results.BadRequest(new { isError = true, message = problems[0].Message, errors = problems.Select(p => Err(p.Message, p.Field)).ToList() });

        try { await configs.SaveAsync(id, body); }
        catch (InvalidDataException ex) { return Results.Problem(ex.Message); }
        Log.Information("Project {ProjectId}: build-on-server settings saved (enabled={Enabled})", id, body.Enabled);
        return Results.Ok(new { config = body });
    }

    internal static async Task<IResult> HandleDeployAsync(string id, JitDeployOptions? options, string? initiator, JitDeployService svc) =>
        Started(await svc.StartDeployAsync(id, options, initiator), "Deploy started");

    internal static async Task<IResult> HandleDryRunAsync(string id, JitDeployOptions? options, string? initiator, JitDryRunService svc)
    {
        var result = await svc.PlanAsync(id, options, initiator);
        return result.NotFound
            ? Results.NotFound(Err(result.Error ?? "Project not found."))
            : Results.Ok(result);
    }

    internal static async Task<IResult> HandleDownloadAttemptAsync(
        string id, string attemptId, IProjectStore projects, JitDeployAttemptStore store)
    {
        if (await projects.GetByIdAsync(id) is null) return Results.NotFound(Err($"Project '{id}' not found."));
        var text = await store.ReadAsync(id, attemptId);
        if (text is null)
            return Results.NotFound(Err("That diagnostics file is no longer available. ShipRight keeps the newest 100 attempts for each project."));
        return Results.File(global::System.Text.Encoding.UTF8.GetBytes(text), "text/plain; charset=utf-8",
            $"shipright-deploy-{attemptId}.log");
    }

    /// <summary>The same file, displayed in the browser so it can be read without downloading it first.</summary>
    internal static async Task<IResult> HandleViewAttemptAsync(
        string id, string attemptId, IProjectStore projects, JitDeployAttemptStore store)
    {
        if (await projects.GetByIdAsync(id) is null) return Results.NotFound(Err($"Project '{id}' not found."));
        var text = await store.ReadAsync(id, attemptId);
        if (text is null)
            return Results.NotFound(Err("That diagnostics file is no longer available. ShipRight keeps the newest 100 attempts for each project."));
        return Results.Text(text, "text/plain; charset=utf-8");
    }

    /// <summary>Legacy containers on the server, and those a deploy stopped, for the project page.</summary>
    internal static async Task<IResult> HandleLegacyAsync(string id, JitDeployService svc)
    {
        var view = await svc.GetLegacyAsync(id);
        return view.Error is null ? Results.Ok(view) : Results.BadRequest(Err(view.Error));
    }

    /// <summary>One click: starts every legacy container a deploy stopped.</summary>
    internal static async Task<IResult> HandleStartLegacyAsync(string id, JitDeployService svc)
    {
        var (ok, message) = await svc.StartLegacyAsync(id);
        return ok ? Results.Ok(new { message }) : Results.BadRequest(Err(message));
    }

    /// <summary>Frees disk space on demand; the same reclaim a refused deploy runs.</summary>
    internal static async Task<IResult> HandleCleanCacheAsync(string id, JitDeployService svc)
    {
        var (ok, message) = await svc.CleanCacheAsync(id);
        return ok ? Results.Ok(new { message }) : Results.BadRequest(Err(message));
    }

    /// <summary>Stops the deploy that is running, at its next safe point.</summary>
    internal static async Task<IResult> HandleCancelAsync(string id, JitDeployService svc)
    {
        var (ok, message) = await svc.CancelDeployAsync(id);
        return ok ? Results.Ok(new { message }) : Results.BadRequest(Err(message));
    }

    /// <summary>Build processes on the server, so an orphan can be seen without an SSH session.</summary>
    internal static async Task<IResult> HandleProcessesAsync(string id, JitDeployService svc)
    {
        var view = await svc.GetProcessesAsync(id);
        return view.Error is null ? Results.Ok(view) : Results.BadRequest(Err(view.Error));
    }

    /// <summary>Stops one process from a fresh listing for this project.</summary>
    internal static async Task<IResult> HandleStopProcessAsync(string id, JitProcessStopRequest request, JitDeployService svc)
    {
        var (ok, message) = await svc.StopProcessAsync(id, request.Pid);
        return ok ? Results.Ok(new { message }) : Results.BadRequest(Err(message));
    }

    /// <summary>The same checks a deploy runs, on demand, without starting a build or changing the server.</summary>
    internal static async Task<IResult> HandleNetworkCheckAsync(
        string id, IProjectStore projects, NetworkSnapshot snapshot, CancellationToken ct)
    {
        var project = await projects.GetByIdAsync(id);
        if (project is null) return Results.NotFound(Err($"Project '{id}' not found."));
        var target = JitDeployMapper.TargetOf(project);
        if (target is null) return Results.BadRequest(Err("Choose the server this project deploys to first."));

        var trace = new NetworkTrace();
        trace.AddEnvironment();
        await snapshot.CaptureAsync(target.Host, target.Username, target.SshKeyPath, trace, ct);
        return Results.Text(trace.Render(), "text/plain; charset=utf-8");
    }

    internal static async Task<IResult> HandleRecoverAsync(string id, JitRecoverOptions options, string? initiator, JitDeployService svc) =>
        Started(options.Force ? await svc.ForceRecoverAsync(id, initiator) : await svc.StartRecoverAsync(id, initiator), "Recovery started");

    internal static async Task<IResult> HandleRestartAllAsync(string id, string? initiator, JitDeployService svc) =>
        Started(await svc.StartRestartAllAsync(id, initiator), "Restart started");

    internal static async Task<IResult> HandleRollbackAsync(string id, RollbackRequest req, string? initiator, JitDeployService svc)
    {
        if (string.IsNullOrWhiteSpace(req.Tag))
            return Results.BadRequest(Err("Choose which release to go back to.", "tag"));
        return Started(await svc.StartRollbackAsync(id, req.Tag.Trim(), initiator), "Rollback started");
    }

    internal static async Task<IResult> HandleReleasesAsync(string id, JitDeployService svc) =>
        Results.Ok(await svc.GetReleasesAsync(id));

    internal static async Task<IResult> HandleDependentsAsync(string id, JitDeployService svc)
    {
        var view = await svc.GetDependentsAsync(id);
        return view.NotFound ? Results.NotFound(Err(view.Note ?? "Project not found.")) : Results.Ok(view);
    }

    private static IResult Started(JitStartResult r, string message)
    {
        if (r.NotFound) return Results.NotFound(Err(r.Error!));
        if (r.Error is not null)
            return Results.BadRequest(new
            {
                isError = true, message = r.Error, attemptId = r.AttemptId, diagnosticsUrl = r.DiagnosticsUrl,
            });
        return Results.Accepted($"/api/builds/{r.Record!.Id}", new
        {
            buildId = r.Record.Id, status = r.Record.Status.ToString(), message,
            attemptId = r.AttemptId, diagnosticsUrl = r.DiagnosticsUrl,
        });
    }
}
