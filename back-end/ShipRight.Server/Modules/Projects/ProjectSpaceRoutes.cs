using Serilog;
using ShipRight.Modules.Resources;

namespace ShipRight.Modules.Projects;

public record PolicyRequest(bool? DeleteAfterPush);

public static class ProjectSpaceRoutes
{
    public static void MapProjectSpaceRoutes(this WebApplication app, bool cloudMode = false)
    {
        // Measuring is read-only and explains itself when Docker is not on this machine, so it is always mounted.
        app.MapGet("/api/projects/{id}/space", async (string id, ProjectSpaceService space, CancellationToken ct) =>
            await space.ReportOrExplainAsync(id, ct) is { } report ? Results.Ok(report) : Results.NotFound(ProjectRouter.Error($"Project '{id}' not found.")));

        if (cloudMode)
        {
            // Cleaning deletes images and build copies on the machine running ShipRight, which in cloud belongs to
            // every company. The image clean-up lives on the project's own server instead.
            return;
        }

        app.MapPost("/api/projects/{id}/space/clean", async (string id, ProjectSpaceService space, CancellationToken ct) =>
        {
            if (await space.ReportAsync(id, ct) is null) return Results.NotFound(ProjectRouter.Error($"Project '{id}' not found."));
            var result = await space.CleanAsync(id, ct);
            Log.Information("Project {ProjectId} space clean-up freed {Bytes} bytes", id, result.FreedBytes);
            return Results.Ok(result);
        });

        app.MapPost("/api/projects/{id}/local-cleanup-policy", (string id, PolicyRequest req, IProjectStore store) =>
            HandleSetPolicyAsync(id, req, store));
    }

    /// <summary>
    /// "Delete images as soon as they are pushed" for the whole project in one switch: every service gets a keep
    /// count of 0 (and is switched back on if it had opted out). Off returns to the default of keeping the newest two.
    /// </summary>
    internal static async Task<IResult> HandleSetPolicyAsync(string id, PolicyRequest req, IProjectStore store)
    {
        if (req.DeleteAfterPush is null)
            return Results.BadRequest(ProjectRouter.Error("Say whether images should be deleted after they are pushed.", "deleteAfterPush"));

        var project = await store.GetByIdAsync(id);
        if (project is null)
            return Results.NotFound(ProjectRouter.Error($"Project '{id}' not found."));

        var on = req.DeleteAfterPush.Value;
        var services = project.Services
            .Select(s => s with
            {
                LocalImageKeepCount = on ? 0 : BuildMachineImagePruner.DefaultLocalImageKeepCount,
                SkipLocalCleanup = on ? false : s.SkipLocalCleanup,
            })
            .ToList();
        await store.SaveAsync(project with { Services = services, ModifiedAt = DateTime.UtcNow });
        Log.Information("Project {ProjectId}: delete images after push = {On}", id, on);
        return Results.Ok(new { deleteAfterPush = on });
    }
}
