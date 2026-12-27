using Microsoft.AspNetCore.Http.Features;
using ShipRight.Modules.Projects;
using ShipRight.Modules.Servers;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Modules.Database;

/// <summary>
/// Upload, preview and discard of SQL scripts for the SQL script runner. The browser sends the file from the person's
/// computer, so this works in cloud where the host-file routes (/api/fs) are not mounted. A script belongs to the
/// company that uploaded it and is reached only through its random token; the token lives under the project or
/// server the person is working in, so the company-scoped store decides whether they may use it at all.
/// </summary>
public static class DbScriptRouter
{
    public static void MapDbScriptRoutes(this WebApplication app)
    {
        app.MapPost("/api/projects/{id}/db/scripts", async (
            string id, string? name, HttpRequest http, IProjectStore store, DbScriptStore scripts,
            ICompanyContext company, CancellationToken ct) =>
        {
            if (await store.GetByIdAsync(id) is null)
                return Results.NotFound(new { isError = true, message = $"Project '{id}' not found." });
            return await UploadAsync(name, http, scripts, company, ct);
        });

        app.MapGet("/api/projects/{id}/db/scripts/{token}/preview", async (
            string id, string token, IProjectStore store, DbScriptStore scripts,
            ICompanyContext company, CancellationToken ct) =>
        {
            if (await store.GetByIdAsync(id) is null)
                return Results.NotFound(new { isError = true, message = $"Project '{id}' not found." });
            return await PreviewAsync(token, scripts, company, ct);
        });

        app.MapDelete("/api/projects/{id}/db/scripts/{token}", async (
            string id, string token, IProjectStore store, DbScriptStore scripts, ICompanyContext company) =>
        {
            if (await store.GetByIdAsync(id) is null)
                return Results.NotFound(new { isError = true, message = $"Project '{id}' not found." });
            scripts.Delete(DbScriptStore.Scope(company.CompanyId), token);
            return Results.NoContent();
        });

        app.MapPost("/api/servers/{serverId}/db/scripts", async (
            string serverId, string? name, HttpRequest http, IServerStore store, DbScriptStore scripts,
            ICompanyContext company, CancellationToken ct) =>
        {
            if (await store.GetByIdAsync(serverId) is null)
                return Results.NotFound(new { isError = true, message = $"Server '{serverId}' not found." });
            return await UploadAsync(name, http, scripts, company, ct);
        });

        app.MapGet("/api/servers/{serverId}/db/scripts/{token}/preview", async (
            string serverId, string token, IServerStore store, DbScriptStore scripts,
            ICompanyContext company, CancellationToken ct) =>
        {
            if (await store.GetByIdAsync(serverId) is null)
                return Results.NotFound(new { isError = true, message = $"Server '{serverId}' not found." });
            return await PreviewAsync(token, scripts, company, ct);
        });

        app.MapDelete("/api/servers/{serverId}/db/scripts/{token}", async (
            string serverId, string token, IServerStore store, DbScriptStore scripts, ICompanyContext company) =>
        {
            if (await store.GetByIdAsync(serverId) is null)
                return Results.NotFound(new { isError = true, message = $"Server '{serverId}' not found." });
            scripts.Delete(DbScriptStore.Scope(company.CompanyId), token);
            return Results.NoContent();
        });
    }

    /// <summary>Lets one upload reach the store's size limit: Kestrel's default is 30 MB, the store refuses above 1 GB itself.</summary>
    internal static void RaiseUploadLimit(HttpRequest request)
    {
        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            feature.MaxRequestBodySize = DbScriptStore.MaxBytes + 1024 * 1024;
    }

    internal static async Task<IResult> UploadAsync(string? name, HttpRequest http, DbScriptStore scripts,
        ICompanyContext company, CancellationToken ct)
    {
        RaiseUploadLimit(http);
        var result = await scripts.SaveAsync(DbScriptStore.Scope(company.CompanyId), name, http.Body, ct);
        if (result.Problem is { } problem)
            return Results.Json(new { isError = true, message = problem.Message }, statusCode: problem.Status);

        var saved = result.Saved!;
        return Results.Ok(new { token = saved.Token, fileName = saved.FileName, sizeBytes = saved.SizeBytes });
    }

    internal static async Task<IResult> PreviewAsync(string token, DbScriptStore scripts, ICompanyContext company,
        CancellationToken ct)
    {
        var preview = await scripts.PreviewAsync(DbScriptStore.Scope(company.CompanyId), token, ct);
        if (!preview.Found)
            return Results.Json(new { isError = true, message = "That script has expired or was already run. Choose the file again." },
                statusCode: 404);

        if (preview.TooLarge)
            return Results.Json(new
            {
                isError = true,
                message = DbScriptStore.TooLargeMessage(preview.SizeBytes),
                tooLarge = true,
                sizeBytes = preview.SizeBytes,
                limitBytes = DbScriptStore.MaxPreviewBytes,
            }, statusCode: 400);

        return Results.Text(preview.Text ?? string.Empty, "text/plain");
    }
}
