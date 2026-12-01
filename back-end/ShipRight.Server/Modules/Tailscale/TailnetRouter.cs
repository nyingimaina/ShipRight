using Serilog;
using ShipRight.Modules.ServerNetwork;
using System.Text.Json.Serialization;

namespace ShipRight.Modules.Tailscale;

public static class TailnetRouter
{
    public static void MapTailnetRoutes(this WebApplication app)
    {
        app.MapGet("/api/tailnets", async (ITailnetStore store, ITailnetManager manager) =>
        {
            var items = new List<TailnetView>();
            foreach (var connection in await store.GetAllAsync())
            {
                TailnetRuntime? runtime = null;
                try { runtime = await manager.GetStatusAsync(connection.Id); }
                catch (Exception ex) { Log.Debug(ex, "Tailnet status unavailable for {TailnetId}", connection.Id); }
                items.Add(View(connection, runtime));
            }
            return Results.Ok(items);
        });

        app.MapPost("/api/tailnets", async (TailnetRequest request, ITailnetStore store) =>
        {
            var existing = string.IsNullOrWhiteSpace(request.Id) ? null : await store.GetByIdAsync(request.Id);
            if (string.IsNullOrWhiteSpace(request.Name))
                return Results.BadRequest(new { isError = true, message = "A name is required." });

            // A blank secret means "keep the stored one"; an explicit clear removes it when nothing new is entered.
            var authKey = request.ClearAuthKey && string.IsNullOrWhiteSpace(request.AuthKey)
                ? string.Empty
                : Keep(request.AuthKey, existing?.AuthKey);
            var oauthId = request.ClearOAuthClient && string.IsNullOrWhiteSpace(request.OAuthClientId)
                ? string.Empty
                : Keep(request.OAuthClientId, existing?.OAuthClientId);
            var oauthSecret = request.ClearOAuthClient && string.IsNullOrWhiteSpace(request.OAuthClientSecret)
                ? string.Empty
                : Keep(request.OAuthClientSecret, existing?.OAuthClientSecret);

            // Windows uses the Tailscale app already installed and signed in on this computer, so no key is needed.
            if (!OperatingSystem.IsWindows() && string.IsNullOrWhiteSpace(authKey) &&
                (string.IsNullOrWhiteSpace(oauthId) || string.IsNullOrWhiteSpace(oauthSecret)))
                return Results.BadRequest(new
                {
                    isError = true,
                    message = "Add a Tailscale auth key, or an OAuth client id and secret.",
                });

            if (SecretProblem(authKey, oauthId, oauthSecret) is { } secretProblem)
                return Results.BadRequest(new { isError = true, message = secretProblem });

            var connection = new TailnetConnection
            {
                Id = string.IsNullOrWhiteSpace(request.Id) ? Guid.NewGuid().ToString("N") : request.Id,
                Name = request.Name.Trim(),
                Tailnet = string.IsNullOrWhiteSpace(request.Tailnet) ? "-" : request.Tailnet.Trim(),
                AuthKey = authKey,
                OAuthClientId = oauthId,
                OAuthClientSecret = oauthSecret,
                Tags = string.IsNullOrWhiteSpace(request.Tags) ? "tag:shipright" : request.Tags.Trim(),
            };
            await store.SaveAsync(connection);
            return Results.Ok(View(connection, null));
        });

        app.MapPost("/api/tailnets/{id}/start", async (string id, ITailnetManager manager) =>
        {
            try
            {
                var runtime = await manager.EnsureRunningAsync(id);
                return Results.Ok(new { running = true, online = runtime.Online, socksPort = runtime.SocksPort });
            }
            catch (NetworkUnavailableException ex)
            {
                return Results.BadRequest(new { isError = true, message = ex.Message });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Tailscale network {TailnetId} could not start", id);
                return Results.BadRequest(new { isError = true, message = $"Tailscale could not start: {ex.Message}" });
            }
        });

        app.MapPost("/api/tailnets/{id}/stop", async (string id, ITailnetManager manager) =>
        {
            await manager.StopAsync(id);
            return Results.Ok(new { running = false });
        });

        app.MapPost("/api/tailnets/{id}/test", async (string id, ITailnetManager manager) =>
        {
            try
            {
                // Test means "connect it and tell me": leaving it at a status check made a saved network look
                // broken until someone found the separate Start button.
                var runtime = await manager.EnsureRunningAsync(id);
                return Results.Ok(new { running = true, online = runtime.Online, socksPort = runtime.SocksPort });
            }
            catch (NetworkUnavailableException ex)
            {
                return Results.BadRequest(new { isError = true, message = ex.Message });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Tailscale network {TailnetId} could not be tested", id);
                return Results.BadRequest(new { isError = true, message = $"Tailscale could not start: {ex.Message}" });
            }
        });

        app.MapDelete("/api/tailnets/{id}", async (string id, ITailnetStore store, ITailnetManager manager) =>
        {
            await manager.RemoveAsync(id);
            await store.DeleteAsync(id);
            return Results.Ok(new { message = "Tailscale network removed." });
        });
    }

    private static string Keep(string? incoming, string? stored) =>
        string.IsNullOrWhiteSpace(incoming) ? stored ?? string.Empty : incoming.Trim();

    /// <summary>
    /// A Tailscale OAuth client secret starts with tskey-client-, not tskey-auth-. Pasting it into the auth key
    /// field is the most common setup mistake; the node then fails at `tailscale up` with a confusing error.
    /// </summary>
    internal static string? SecretProblem(string? authKey, string? oauthClientId, string? oauthClientSecret) =>
        (authKey ?? string.Empty).TrimStart().StartsWith("tskey-client-", StringComparison.OrdinalIgnoreCase)
            ? "That value is an OAuth client secret, not an auth key. Put it in OAuth client secret, and the client ID in OAuth client ID."
            : null;

    private static TailnetView View(TailnetConnection connection, TailnetRuntime? runtime) =>
        new(
            connection.Id,
            connection.Name,
            connection.Tailnet,
            connection.Tags,
            !string.IsNullOrWhiteSpace(connection.AuthKey),
            !string.IsNullOrWhiteSpace(connection.OAuthClientId),
            connection.OAuthClientId,
            Mask(connection.AuthKey),
            Mask(connection.OAuthClientSecret),
            OperatingSystem.IsWindows(),
            runtime?.Online ?? false,
            runtime?.Online == true ? "online" : "offline",
            runtime?.SocksPort ?? 0,
            connection.ModifiedAt);

    /// <summary>Enough of a secret to tell which one is stored, never enough to use it.</summary>
    internal static string? Mask(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (trimmed.Length <= 12) return "…" + trimmed[^Math.Min(4, trimmed.Length)..];
        return trimmed[..Math.Min(12, trimmed.Length)] + "…" + trimmed[^4..];
    }

    public sealed record TailnetView(
        string Id,
        string Name,
        string Tailnet,
        string Tags,
        bool HasAuthKey,
        bool HasOAuthClient,
        [property: JsonPropertyName("oauthClientId")] string? OAuthClientId,
        string? AuthKeyMasked,
        [property: JsonPropertyName("oauthClientSecretMasked")] string? OAuthClientSecretMasked,
        bool UsesSystem,
        bool Online,
        string Status,
        int SocksPort,
        DateTimeOffset ModifiedAt);

    public sealed record TailnetRequest(
        string? Id,
        string Name,
        string? Tailnet,
        string? AuthKey,
        string? OAuthClientId,
        string? OAuthClientSecret,
        string? Tags,
        bool ClearAuthKey = false,
        bool ClearOAuthClient = false);
}
