using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Serilog;
using ShipRight.Modules.Ai;
using ShipRight.Modules.Projects;
using ShipRight.Shared.Events;

namespace ShipRight.Modules.Builds;

public static class BuildRouter
{
    public static void MapBuildRoutes(this WebApplication app)
    {
        app.MapPost("/api/builds/start", async (StartBuildRequest request, BuildOrchestrator orchestrator, ClaimsPrincipal user) =>
        {
            try
            {
                var initiator = user?.FindFirst("display_name")?.Value ?? user?.FindFirst(ClaimTypes.Name)?.Value ?? user?.Identity?.Name;
                var req = request with { Initiator = initiator };
                var record = await orchestrator.StartAsync(req);
                Log.Information("Build {BuildId} started for project {ProjectId}", record.Id, request.ProjectId);
                return Results.Accepted($"/api/builds/{record.Id}", new
                {
                    buildId = record.Id,
                    status = record.Status.ToString(),
                    message = "Build pipeline started"
                });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { isError = true, message = ex.Message });
            }
        });

        app.MapGet("/api/builds", async (
            IBuildStore store,
            string? projectId, string? status, DateTime? from, DateTime? to,
            string? gitTag, int page = 1, int pageSize = 20) =>
        {
            pageSize = Math.Min(pageSize, 100);
            var items = await store.QueryAsync(projectId, status, from, to, gitTag, page, pageSize);
            var total = await store.CountQueryAsync(projectId, status, from, to, gitTag);
            return Results.Ok(new
            {
                items,
                totalCount = total,
                page,
                pageSize,
                totalPages = (int)Math.Ceiling(total / (double)pageSize)
            });
        });

        app.MapGet("/api/builds/{id}", async (string id, IBuildStore store) =>
        {
            var record = await store.GetByIdAsync(id);
            return record is null
                ? Results.NotFound(new { isError = true, message = $"Build '{id}' not found." })
                : Results.Ok(record);
        });

        app.MapGet("/api/builds/{id}/log", async (string id, IBuildStore store) =>
        {
            var record = await store.GetByIdAsync(id);
            if (record is null) return Results.NotFound();
            return Results.Text(record.LogOutput, "text/plain");
        });

        // Read-only: the model sees a redacted log tail and returns words. Nothing it says is executed.
        app.MapPost("/api/builds/{id}/explain", (string id, IBuildStore store, [FromServices] IAiSettings settings,
            IBuildExplainer explainer, CancellationToken ct) => HandleExplainAsync(id, store, settings, explainer, ct));

        app.MapPost("/api/builds/{id}/respond", async (string id, RespondRequest request,
            IBuildStore store, BuildOrchestrator orchestrator) =>
        {
            var record = await store.GetByIdAsync(id);
            if (record is null) return Results.NotFound(new { isError = true, message = $"Build '{id}' not found." });
            if (record.Status != BuildStatus.Paused)
                return Results.BadRequest(new { isError = true, message = "Build is not in a paused state." });

            var handled = await orchestrator.RespondAsync(id, request);
            if (!handled) return Results.BadRequest(new { isError = true, message = "No pause waiter found for this build." });

            return Results.Ok(new { status = "Running", message = "Response accepted. Pipeline resuming." });
        });

        // SSE stream — client connects here to receive real-time build events
        app.MapGet("/api/builds/{id}/stream", async (
            string id, IBuildStore store, BuildEventBus eventBus,
            HttpContext http, CancellationToken ct) =>
        {
            var record = await store.GetByIdAsync(id);
            if (record is null) { http.Response.StatusCode = 404; return; }

            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            http.Response.Headers.Connection = "keep-alive";

            var reader = eventBus.Subscribe(id);
            try
            {
                await foreach (var payload in reader.ReadAllAsync(ct))
                {
                    await http.Response.WriteAsync($"data: {payload}\n\n", ct);
                    await http.Response.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) { /* client disconnected */ }
            finally { eventBus.Unsubscribe(id, reader); }
        });

        app.MapPost("/api/builds/{id}/cancel", async (string id, IBuildStore store, BuildOrchestrator orchestrator) =>
        {
            var record = await store.GetByIdAsync(id);
            if (record is null) return Results.NotFound(new { isError = true, message = $"Build '{id}' not found." });
            if (record.Status != BuildStatus.Running && record.Status != BuildStatus.Paused)
                return Results.BadRequest(new { isError = true, message = "Build is not running." });

            var cancelled = orchestrator.CancelBuild(id);
            if (!cancelled)
                return Results.BadRequest(new { isError = true, message = "No active pipeline found for this build." });

            return Results.Ok(new { message = "Cancellation requested." });
        });

        app.MapPost("/api/builds/{id}/push", async (string id, IBuildStore store, BuildOrchestrator orchestrator, BuildEventBus bus) =>
        {
            var record = await store.GetByIdAsync(id);
            if (record is null) return Results.NotFound(new { isError = true, message = $"Build '{id}' not found." });
            if (record.Status != BuildStatus.ImageBuilt)
                return Results.BadRequest(new { isError = true, message = "Only an image-built record can be pushed." });

            bus.Register(id);
            _ = Task.Run(() => orchestrator.PushAsync(id));
            return Results.Accepted($"/api/builds/{id}", new
            {
                buildId = id,
                status = BuildStatus.Running.ToString(),
                message = "Push to registry started"
            });
        });

        app.MapPost("/api/builds/{id}/deploy", async (string id, DeployRequest? request,
            IBuildStore store, BuildOrchestrator orchestrator, BuildEventBus bus) =>
        {
            var record = await store.GetByIdAsync(id);
            if (record is null) return Results.NotFound(new { isError = true, message = $"Build '{id}' not found." });
            if (record.Status != BuildStatus.PushSucceeded)
                return Results.BadRequest(new { isError = true, message = "Only a pushed build can be deployed." });

            DeployMode? modeOverride = null;
            if (request?.DeployModeOverride is not null &&
                Enum.TryParse<DeployMode>(request.DeployModeOverride, ignoreCase: true, out var parsed))
                modeOverride = parsed;

            bus.Register(id);
            _ = Task.Run(() => orchestrator.DeployAsync(id, modeOverride));
            return Results.Accepted($"/api/builds/{id}", new
            {
                buildId = id,
                status = BuildStatus.Deploying.ToString(),
                message = "Deployment started"
            });
        });

        app.MapPost("/api/builds/{id}/rollback", async (
            string id, BuildOrchestrator orchestrator) =>
        {
            try
            {
                var opId = await orchestrator.RollbackAsync(id);
                return Results.Accepted($"/api/builds/{opId}/stream",
                    new { opId, message = "Rollback started." });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { isError = true, message = ex.Message });
            }
        });

        app.MapGet("/api/projects/{id}/deployments", async (
            string id, int page, int pageSize, IBuildStore store) =>
        {
            var records = await store.QueryAsync(
                projectId: id, status: "Deployed",
                from: null, to: null, gitTag: null,
                page: page == 0 ? 1 : page,
                pageSize: pageSize == 0 ? 10 : pageSize);
            return Results.Ok(records.Select(r => new
            {
                r.Id, r.GitTag, r.DeployedAt, r.Versions,
                r.IsRollback, r.RolledBackFromBuildId
            }));
        });
    }

    /// <summary>
    /// Explains a failed build. The log is redacted and cut to its tail before it leaves the process, and the answer
    /// is returned as text: it is never run, never stored as a plan, and never changes a deployment.
    /// </summary>
    internal static async Task<IResult> HandleExplainAsync(
        string id, IBuildStore store, [FromServices] ExplainSettings settings, IBuildExplainer explainer, CancellationToken ct)
        => await HandleExplainAsync(id, store, new EnvironmentAiSettings(settings), explainer, ct);

    /// <summary>The same guard, reading the company's runtime switch (the AI screen owns it in cloud).</summary>
    internal static async Task<IResult> HandleExplainAsync(
        string id, IBuildStore store, [FromServices] IAiSettings settings, IBuildExplainer explainer, CancellationToken ct)
    {
        if (!await settings.ExplainEnabledAsync(ct))
            return Results.Json(new { isError = true, message = AiSettingsText.OffMessage },
                statusCode: StatusCodes.Status409Conflict);

        var record = await store.GetByIdAsync(id);
        if (record is null)
            return Results.NotFound(new { isError = true, message = $"Build '{id}' not found." });

        if (record.Status is not (BuildStatus.BuildFailed or BuildStatus.DeployFailed))
            return Results.BadRequest(new
            {
                isError = true,
                message = "Only a failed build can be explained. Open the build that failed.",
            });

        var log = LogRedactor.Redact(record.GetLogOutput());
        var prompt = FailurePrompt.Build(record.ProjectName, record.Status.ToString(), record.FailedStep, log);

        try
        {
            var explanation = await explainer.ExplainAsync(prompt, ct);
            return Results.Ok(new { explanation = explanation.Text, tool = explanation.Tool });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;   // the caller went away; nothing to answer
        }
        catch (Exception ex)
        {
            // A broken or missing AI layer is never a 500 and never touches anything else in the app.
            return Results.Json(new { isError = true, message = ex.Message },
                statusCode: StatusCodes.Status502BadGateway);
        }
    }
}

