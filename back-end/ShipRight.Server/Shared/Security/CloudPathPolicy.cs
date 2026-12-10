using System.Text.Json;
using ShipRight.Modules.Projects;
using ShipRight.Modules.Servers;

namespace ShipRight.Shared.Security;

/// <summary>
/// In the hosted version the machine running ShipRight holds every company's keys, so a path typed into a request
/// must never choose which of its files gets read. Only a key ShipRight made for this company, or one this company
/// had already saved, is accepted.
/// </summary>
public sealed class CloudPathPolicy(string dataDir, string appDir)
{
    private static readonly string[] BuildPathNames = ["versionFilePath", "buildContextPath", "repoPath", "workingDir", "dockerfilePath"];
    private static readonly string[] SystemFolders = ["/etc", "/proc", "/sys", "/root", "/var/run", "/run"];

    public async Task<string?> RefusalAsync(JsonElement body, Func<string, Task<bool>> ownsKey,
        Func<Task<IReadOnlyCollection<string>>> savedKeyPaths)
    {
        foreach (var (name, value) in Strings(body))
        {
            if (string.IsNullOrWhiteSpace(value)) continue;

            if (Is(name, "sshKeyPath") || Is(name, "keyPath"))
            {
                if (await IsOwnedManagedKey(value, ownsKey) || (await savedKeyPaths()).Contains(value)) continue;
                return "That SSH key cannot be used here. Use 'Generate key' so ShipRight creates one for this server.";
            }

            if (Is(name, "localSqlPath"))
                return "The hosted version cannot run a SQL file from the ShipRight server. Paste the SQL instead.";

            if (BuildPathNames.Any(n => Is(name, n)) && IsProtected(value))
                return $"'{value}' is a system folder or one of ShipRight's own, and cannot be used by a project.";
        }
        return null;
    }

    private async Task<bool> IsOwnedManagedKey(string value, Func<string, Task<bool>> ownsKey)
    {
        var full = Path.GetFullPath(value);
        return string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(Path.Combine(dataDir, "ssh")), StringComparison.Ordinal)
               && full.EndsWith(".pem", StringComparison.Ordinal)
               && await ownsKey(Path.GetFileNameWithoutExtension(full));
    }

    private bool IsProtected(string value)
    {
        if (value.Contains("..", StringComparison.Ordinal)) return true;
        if (SystemFolders.Any(f => value == f || value.StartsWith(f + "/", StringComparison.Ordinal))) return true;
        var full = Path.GetFullPath(value);
        return new[] { dataDir, appDir }.Select(Path.GetFullPath).Any(root =>
            full.Equals(root, StringComparison.OrdinalIgnoreCase)
            || full.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
    }

    private static bool Is(string name, string expected) => name.Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(string Name, string? Value)> Strings(JsonElement element, string name = "")
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                return element.EnumerateObject().SelectMany(p => Strings(p.Value, p.Name));
            case JsonValueKind.Array:
                return element.EnumerateArray().SelectMany(e => Strings(e, name));
            case JsonValueKind.String:
                return [(name, element.GetString())];
            default:
                return [];
        }
    }
}

public static class CloudPathGuardExtensions
{
    /// <summary>Must run after sign-in and company selection, so the stores below see only the caller's company.</summary>
    public static void UseCloudPathGuard(this IApplicationBuilder app, CloudPathPolicy policy) =>
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (!(HttpMethods.IsPost(request.Method) || HttpMethods.IsPut(request.Method) || HttpMethods.IsPatch(request.Method))
                || !request.HasJsonContentType() || context.User.Identity?.IsAuthenticated != true)
            {
                await next();
                return;
            }

            request.EnableBuffering();
            JsonDocument? document = null;
            try { document = await JsonDocument.ParseAsync(request.Body, cancellationToken: context.RequestAborted); }
            catch (JsonException) { /* the route reports a malformed body itself */ }
            request.Body.Position = 0;

            if (document is not null)
            {
                using (document)
                {
                    var servers = context.RequestServices.GetRequiredService<IServerStore>();
                    var projects = context.RequestServices.GetRequiredService<IProjectStore>();
                    var refusal = await policy.RefusalAsync(document.RootElement,
                        async id => id.StartsWith("server-", StringComparison.Ordinal)
                            ? await servers.GetByIdAsync(id["server-".Length..]) is not null
                            : await projects.GetByIdAsync(id) is not null,
                        async () => (await servers.GetAllAsync()).Select(s => s.SshKeyPath)
                            .Concat((await projects.GetAllAsync()).Select(p => p.Server.SshKeyPath))
                            .Where(p => !string.IsNullOrEmpty(p)).ToHashSet());
                    if (refusal is not null)
                    {
                        context.Response.StatusCode = StatusCodes.Status400BadRequest;
                        await context.Response.WriteAsJsonAsync(new { isError = true, message = refusal });
                        return;
                    }
                }
            }

            await next();
        });
}
