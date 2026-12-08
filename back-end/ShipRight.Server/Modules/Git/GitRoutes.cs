using Microsoft.Extensions.DependencyInjection;
using System.Net;
using ShipRight.Modules.Resources.Stores;

namespace ShipRight.Modules.Git;

public sealed record GitInspectRequest(
    string? Url, string? Branch = null, string? Token = null, Guid? CredentialResourceId = null);

public sealed record GitComposeRequest(
    string? Url, string? Path, string? Branch = null, string? Token = null, Guid? CredentialResourceId = null);

public static class GitRoutes
{
    public static void MapGitRoutes(this WebApplication app)
    {
        app.MapPost("/api/git/inspect", async (
            GitInspectRequest body, IGitInspector inspector, ICredentialResourceStore credentials, CancellationToken ct) =>
            await HandleInspectAsync(body, inspector, credentials, ct));

        app.MapPost("/api/git/compose", async (
            GitComposeRequest body, IGitInspector inspector, ICredentialResourceStore credentials, CancellationToken ct) =>
            await HandleComposeAsync(body, inspector, credentials, ct));

        app.MapPost("/api/git/seed", async (
            GitSeedRequest body, IEnumerable<IGitSeeder> seeders, ICredentialResourceStore credentials, CancellationToken ct) =>
            await HandleSeedAsync(body, seeders, credentials, ct));
    }

    internal static async Task<IResult> HandleInspectAsync(
        GitInspectRequest body, IGitInspector inspector, ICredentialResourceStore? credentials, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(body.Url))
            return Results.BadRequest(new { isError = true, message = "Paste the repository address first." });

        var (token, error) = await ResolveTokenAsync(body.Url, body.Token, body.CredentialResourceId, credentials);
        if (error is not null) return Results.BadRequest(new { isError = true, message = error });

        try
        {
            return Results.Ok(await inspector.InspectAsync(body.Url, body.Branch, token, ct));
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { isError = true, message = ex.Message });
        }
        catch (NotSupportedException ex)
        {
            return Results.BadRequest(new { isError = true, message = ex.Message });
        }
        catch (GitProviderException ex)
        {
            return Results.BadRequest(new { isError = true, message = ex.Message });
        }
    }

    internal static async Task<IResult> HandleComposeAsync(
        GitComposeRequest body, IGitInspector inspector, ICredentialResourceStore? credentials, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(body.Url) || string.IsNullOrWhiteSpace(body.Path))
            return Results.BadRequest(new { isError = true, message = "Choose a repository and a compose file." });

        var (token, error) = await ResolveTokenAsync(body.Url, body.Token, body.CredentialResourceId, credentials);
        if (error is not null) return Results.BadRequest(new { isError = true, message = error });

        try
        {
            return Results.Ok(await inspector.AnalyseComposeAsync(body.Url, body.Path, body.Branch, token, ct));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or GitProviderException or FileNotFoundException)
        {
            return Results.BadRequest(new { isError = true, message = ex.Message });
        }
    }

    internal static async Task<IResult> HandleSeedAsync(
        GitSeedRequest body, IEnumerable<IGitSeeder> seeders, ICredentialResourceStore? credentials,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(body.Url))
            return Results.BadRequest(new { isError = true, message = "Choose a repository first." });
        if (string.IsNullOrWhiteSpace(body.Token) && body.CredentialResourceId is null)
            return Results.BadRequest(new { isError = true, message = "A token with write access is needed to add the file." });

        var parsed = GitUrl.Parse(body.Url);
        if (parsed is null)
            return Results.BadRequest(new { isError = true, message = "That repository address cannot be written to." });
        var seeder = seeders.FirstOrDefault(candidate => candidate.CanHandle(parsed));
        if (seeder is null)
            return Results.BadRequest(new { isError = true, message = "Adding a file is available for GitHub repositories today. Copy the file instead." });

        var (token, error) = await ResolveTokenAsync(body.Url, body.Token, body.CredentialResourceId, credentials);
        if (error is not null) return Results.BadRequest(new { isError = true, message = error });
        if (string.IsNullOrWhiteSpace(token))
            return Results.BadRequest(new { isError = true, message = "A token with write access is needed to add the file." });

        var mode = string.Equals(body.Mode, "Commit", StringComparison.OrdinalIgnoreCase)
            ? GitSeedMode.Commit
            : GitSeedMode.PullRequest;
        var path = (body.Path ?? "docker-compose.yml").Trim();
        var branch = string.IsNullOrWhiteSpace(body.Branch) ? string.Empty : body.Branch.Trim();

        try
        {
            var result = await seeder.SeedAsync(parsed, token, path, body.Content ?? string.Empty, branch, mode,
                body.CommitMessage ?? string.Empty, ct);
            return Results.Ok(result);
        }
        catch (GitProviderException ex)
        {
            var status = ex.Status == HttpStatusCode.Conflict ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
            return Results.Json(new { isError = true, message = ex.Message }, statusCode: status);
        }
    }

    /// <summary>
    /// A pasted token is used once and never stored. A saved credential is the shared one: it may be scoped to no
    /// project (so several repositories can use it) and it must belong to the same host. The value is never echoed.
    /// </summary>
    internal static async Task<(string? Token, string? Error)> ResolveTokenAsync(
        string url, string? token, Guid? credentialResourceId, ICredentialResourceStore? credentials)
    {
        if (!string.IsNullOrWhiteSpace(token)) return (token.Trim(), null);
        if (credentialResourceId is not { } id) return (null, null);

        if (!url.Trim().StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return (null, "A saved credential only works with an https address. For an SSH address use a deploy key.");

        var credential = credentials is null ? null : await credentials.GetByIdAsync(id);

        // A credential tied to one project is not available before that project exists.
        if (credential is null || credential.ProjectId is not null)
            return (null, "That saved credential is not available here. Pick another, or paste a token for this one.");

        if (!string.IsNullOrWhiteSpace(credential.HostPattern))
        {
            var host = HostOf(url);
            if (!host.Contains(credential.HostPattern.Trim(), StringComparison.OrdinalIgnoreCase))
                return (null, $"That saved credential is for {credential.HostPattern}. Use it with that host, or paste a token for this one.");
        }

        var value = credential.Value?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length < 8 || value.Length > 512 ||
            value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            return (null, "That saved credential cannot be used as a token. Update it under Resources, then try again.");

        return (value, null);
    }

    /// <summary>The host part of an https address, without user info or path.</summary>
    internal static string HostOf(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return string.Empty;
        return uri.Host;
    }
}

public static class GitRegistration
{
    public static IServiceCollection AddGitProviders(this IServiceCollection services)
    {
        services.AddHttpClient<GitHubProvider>(client =>
        {
            client.BaseAddress = new Uri("https://api.github.com/");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ShipRight");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.Timeout = TimeSpan.FromSeconds(20);
        });

        services.AddSingleton<IGitProvider>(sp => sp.GetRequiredService<GitHubProvider>());

        services.AddHttpClient<GitHubSeeder>(client =>
        {
            client.BaseAddress = new Uri("https://api.github.com/");
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ShipRight");
            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddSingleton<IGitSeeder>(sp => sp.GetRequiredService<GitHubSeeder>());

        services.AddHttpClient<AzureDevOpsProvider>(client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ShipRight");
            client.Timeout = TimeSpan.FromSeconds(20);
        });
        services.AddSingleton<IGitProvider>(sp => sp.GetRequiredService<AzureDevOpsProvider>());

        services.AddHttpClient<IGitProbe, GitProbe>(client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ShipRight");
            // A probe answers a person standing in front of a screen; it must not hang the wizard.
            client.Timeout = TimeSpan.FromSeconds(8);
        });

        services.AddSingleton<IGitInspector, GitInspector>();
        return services;
    }
}
