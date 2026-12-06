using Microsoft.AspNetCore.Mvc;
using Serilog;

namespace ShipRight.Modules.System;

public static class SystemRouter
{
    public static void MapSystemRoutes(this WebApplication app, bool includeShutdown = true)
    {
        app.MapGet("/api/system/stats", (IHostStatsProvider stats, CancellationToken ct) => stats.GetAsync(ct));

        // The request id a person sees on an error; it answers without logs or SSH.
        app.MapGet("/api/system/errors/{requestId}", ([FromServices] ErrorJournal journal, string requestId) =>
        {
            var entry = journal.Find(requestId);
            return entry is null
                ? Results.NotFound(new { isError = true, message = "That error is no longer held. Only the last 50 are kept." })
                : Results.Ok(entry);
        });

        if (includeShutdown)
        {
            // Desktop only: in cloud this machine runs every company's work, so one workspace cannot stop it.
            app.MapPost("/api/system/shutdown", async (IHostApplicationLifetime lifetime) =>
            {
                Log.Information("Shutdown requested via API");
                await Task.Delay(100);
                lifetime.StopApplication();
                return Results.Ok(new { status = "shutting_down" });
            });
        }
    }
}
