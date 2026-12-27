using Microsoft.Extensions.Hosting;
using ShipRight.Modules.Builds;
using ShipRight.Modules.Database;
using ShipRight.Modules.Projects;

namespace ShipRight.Modules.Updates;

/// <summary>
/// Self-update routes for the Windows desktop app: status, check now, download, settings and install. Not mapped in
/// cloud, where a release is a new image deployed on purpose, never a process replacing itself.
/// </summary>
public static class UpdateRouter
{
    public static void MapUpdateRoutes(this WebApplication app)
    {
        app.MapGet("/api/update/status", async (
            ShipRightUpdater updater, IProjectStore projects, IBuildStore builds, DatabaseOrchestrator db, CancellationToken ct) =>
        {
            updater.EnsureCheckedInBackground();
            return Results.Ok(await WithBlockersAsync(updater.Status(), projects, builds, db, ct));
        });

        app.MapPost("/api/update/check", async (
            ShipRightUpdater updater, IProjectStore projects, IBuildStore builds, DatabaseOrchestrator db, CancellationToken ct) =>
        {
            var status = await updater.CheckAsync(force: true, ct);
            return Results.Ok(await WithBlockersAsync(status, projects, builds, db, ct));
        });

        app.MapPut("/api/update/settings", async (
            UpdateSettings settings, ShipRightUpdater updater, IProjectStore projects, IBuildStore builds,
            DatabaseOrchestrator db, CancellationToken ct) =>
        {
            updater.SaveSettings(settings);
            return Results.Ok(await WithBlockersAsync(updater.Status(), projects, builds, db, ct));
        });

        app.MapPost("/api/update/download", async (
            ShipRightUpdater updater, IProjectStore projects, IBuildStore builds, DatabaseOrchestrator db, CancellationToken ct) =>
        {
            var (started, error) = updater.StartDownload();
            if (!started)
                return Results.Json(new { isError = true, message = error ?? "Could not start the download." }, statusCode: 400);
            return Results.Ok(await WithBlockersAsync(updater.Status(), projects, builds, db, ct));
        });

        app.MapPost("/api/update/install", async (
            ShipRightUpdater updater, IProjectStore projects, IBuildStore builds, DatabaseOrchestrator db,
            IHostApplicationLifetime lifetime, CancellationToken ct) =>
        {
            var blockers = await BlockersAsync(projects, builds, db, ct);
            if (blockers.Count > 0)
            {
                var message = $"Finish or cancel these first: {string.Join("; ", blockers)}. " +
                              "Updating closes ShipRight and restarts it in the background, so nothing may still be running.";
                return Results.Json(new { isError = true, message, blockers }, statusCode: 409);
            }

            var (started, error) = updater.StartInstall();
            if (!started)
                return Results.Json(new { isError = true, message = error ?? "Could not start the update." }, statusCode: 400);

            // Give this response time to reach the browser before the server it belongs to shuts down.
            _ = Task.Run(async () =>
            {
                await Task.Delay(700);
                lifetime.StopApplication();
            });
            return Results.Ok(updater.Status());
        });
    }

    private static async Task<UpdateStatusView> WithBlockersAsync(
        UpdateStatusView status, IProjectStore projects, IBuildStore builds, DatabaseOrchestrator db, CancellationToken ct)
        => status with { Blockers = await BlockersAsync(projects, builds, db, ct) };

    /// <summary>Work that is still changing things; a self-update closes the app and restarts it, so it waits for none of it.</summary>
    internal static async Task<List<string>> BlockersAsync(
        IProjectStore projects, IBuildStore builds, DatabaseOrchestrator db, CancellationToken ct)
    {
        var blockers = new List<string>();
        try
        {
            var recent = await builds.QueryAsync(null, null, null, null, null, 1, 30);
            var active = recent
                .Where(b => b.Status is BuildStatus.Running or BuildStatus.Paused or BuildStatus.Deploying or BuildStatus.Pending)
                .ToList();
            foreach (var build in active.Take(3))
                blockers.Add($"a build or deploy is running for {build.ProjectName ?? build.ProjectId}");
        }
        catch
        {
            // The check must not stop the update card from loading.
        }

        try
        {
            foreach (var project in await projects.GetAllAsync())
            {
                if (db.IsRunning(project.Id))
                    blockers.Add($"a database operation is running for {project.Name}");
            }
        }
        catch
        {
        }

        return blockers;
    }
}
