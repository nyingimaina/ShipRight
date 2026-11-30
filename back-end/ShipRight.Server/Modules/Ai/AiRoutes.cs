using System.Net.Http.Headers;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Hakiri.Ai;
using Hakiri.Ai.OpenAiCompatible;
using Hakiri.Toolkit;
using ShipRight.Modules.Platform;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Modules.Ai;

public sealed record AiKeyCreateRequest(
    string? Scope, string? ScopeId, string? Provider, string? Label, string? BaseUrl, string? Model, string? Secret);

public sealed record AiKeyRotateRequest(string? Secret);

public sealed record AiSettingsRequest(bool? Explain);

public sealed record AiModelDiscoveryRequest(string? BaseUrl, string? Secret, string? Provider = null);

/// <summary>
/// The AI settings API: what the AI layer can do, which keys are stored (metadata only), and a test call. Every
/// route is Admin in cloud; the secret is accepted once and never returned.
/// </summary>
public static class AiRoutes
{
    public static void MapAiRoutes(this WebApplication app)
    {
        var group = app.MapGroup("/api/ai");

        group.MapGet("/status", async ([FromServices] IAiSettings settings, [FromServices] SecretProtectorProvider secrets,
            IAiProviderKeyStore keys, CancellationToken ct) =>
        {
            IReadOnlyList<AiKeyMetadata> stored;
            try { stored = await keys.ListAsync(ct); }
            catch (Exception) { stored = []; }

            bool enabled;
            try { enabled = await settings.ExplainEnabledAsync(ct); }
            catch (Exception) { enabled = false; }

            var tools = new List<object>();
            string? summary = null;
            var ready = false;

            try
            {
                var setup = await HakiriBootstrap.SetupAsync(new HakiriSetupOptions(), ct);
                summary = setup.Summary;
                ready = setup.Ready;
                tools.AddRange(setup.Tools.Select(tool => new
                {
                    id = tool.Descriptor.Id,
                    title = tool.Descriptor.Title,
                    found = tool.Found,
                    ready = tool.Ready,
                    auth = tool.Auth.ToString(),
                    version = tool.Version,
                    install = tool.Descriptor.InstallSteps.Select(step => new { step.Title, step.Command, step.Url, step.CanRun }),
                    signIn = tool.Descriptor.SignInSteps.Select(step => new { step.Title, step.Command, step.Url }),
                }));
            }
            catch (Exception ex)
            {
                summary = ex.Message;
            }

            return Results.Ok(new
            {
                enabled,
                encryptionConfigured = secrets.IsConfigured,
                encryptionSource = secrets.Source,
                encryptionProblem = secrets.Problem,
                ready,
                summary,
                storedKeys = stored.Count,
                tools,
            });
        });

        group.MapGet("/models", async (CancellationToken ct) =>
        {
            try
            {
                var setup = await HakiriBootstrap.SetupAsync(new HakiriSetupOptions(), ct);
                var tools = new List<object>();
                foreach (var tool in setup.Tools)
                {
                    IReadOnlyList<string> models = [];
                    string? error = null;
                    if (tool.Found && tool.Descriptor.ListModels is { } list)
                    {
                        try { models = await list(new AiRuntimeOptions(), ct); }
                        catch (Exception ex) when (ex is AiException or HttpRequestException or TaskCanceledException)
                        {
                            error = ex.Message;
                        }
                    }

                    tools.Add(new
                    {
                        id = tool.Descriptor.Id,
                        title = tool.Descriptor.Title,
                        found = tool.Found,
                        listsModels = tool.Descriptor.ListModels is not null,
                        models,
                        error,
                    });
                }

                return Results.Ok(new { tools });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { tools = Array.Empty<object>(), error = ex.Message });
            }
        });

        // Reads the model list from the provider with the key that is being typed. Nothing is saved.
        group.MapPost("/models/discover", async (AiModelDiscoveryRequest body, CancellationToken ct) =>
        {
            try
            {
                var url = AiEndpointGuard.Validate(body.BaseUrl);
                await AiEndpointGuard.ValidateResolvedAsync(url.Host, ct);
                var address = url.ToString().TrimEnd('/');
                var key = string.IsNullOrWhiteSpace(body.Secret) ? null : body.Secret!.Trim();

                try
                {
                    var found = await ReadModelsAsync(address, key, body.Provider, ct);
                    return Results.Ok(new { ok = true, models = found, warning = (string?)null });
                }
                catch (AiException ex) when (key is not null && ex.Code is AiErrorCode.Unauthorized or AiErrorCode.Forbidden)
                {
                    // Some providers (OpenCode Go is one) publish the catalogue without a key and reject a bad one
                    // for it. The list is still useful, and the key is checked when it is saved or tested.
                    var found = await ReadModelsAsync(address, null, body.Provider, ct);
                    return Results.Ok(new
                    {
                        ok = true,
                        models = found,
                        warning = "The provider rejected this key for the model list, so its public list was used. Test the key before saving.",
                    });
                }
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { isError = true, message = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { ok = false, message = DescribeModelError(ex, body.BaseUrl) });
            }
        });

        // The switches the AI screen owns: no deployment edit, no shell.
        group.MapPut("/settings", async (AiSettingsRequest body, IAiSettings settings, CancellationToken ct) =>
        {
            if (body.Explain is null)
                return Results.BadRequest(new { isError = true, message = "Say whether explanations should be on." });
            await settings.SetExplainAsync(body.Explain.Value, ct);
            return Results.Ok(new { explain = body.Explain.Value });
        });

        // A button, for the first key and for a server whose file was removed. It never replaces an existing key.
        group.MapPost("/encryption/ensure", ([FromServices] SecretProtectorProvider secrets) =>
        {
            var generated = secrets.EnsureManagedKey();
            return Results.Ok(new
            {
                configured = secrets.IsConfigured,
                source = secrets.Source,
                problem = secrets.Problem,
                generated,
            });
        });

        group.MapPost("/test", async (AiTestRequest? body, HttpContext http,
            [FromServices] AiKeyResolver resolver, [FromServices] IAiSettings settings, CancellationToken ct) =>
        {
            var prompt = string.IsNullOrWhiteSpace(body?.Prompt) ? "Reply with the single word: ok." : body!.Prompt!;
            try
            {
                var resolved = await resolver.ResolveAsync(http.ToContext(), ct);
                if (resolved is not null)
                {
                    var runtime = await RuntimeFor(resolved, ct);
                    var result = await runtime.RunAsync(new AiTask
                    {
                        SystemPrompt = "You are a careful assistant. Answer in one short sentence.",
                        Messages = [new AiMessage(AiRole.User, prompt)],
                    }, ct);
                    return Results.Ok(new { ok = true, text = result.Text, via = $"{resolved.Key.Provider}:{resolved.Key.Model ?? "default"}", scope = resolved.Key.Scope.ToString() });
                }

                if (!await settings.ExplainEnabledAsync(ct))
                    return Results.Ok(new { ok = false, message = "No AI key is stored and AI explanations are off." });

                var setup = await HakiriBootstrap.SetupAsync(new HakiriSetupOptions(), ct);
                if (!setup.Ready || setup.Client is null)
                    return Results.Ok(new { ok = false, message = setup.Summary });

                var answer = await setup.Client.AskAsync(prompt, "Answer in one short sentence.", ct);
                return Results.Ok(new { ok = true, text = answer.Text, via = setup.Selected?.Descriptor.Id });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { ok = false, message = ex.Message });
            }
        });

        group.MapGet("/keys", async (IAiProviderKeyStore keys, CancellationToken ct) =>
            Results.Ok(await keys.ListAsync(ct)));

        group.MapPost("/keys", async (AiKeyCreateRequest body, IAiProviderKeyStore keys,
            [FromServices] SecretProtectorProvider secrets, ClaimsPrincipal user, CancellationToken ct) =>
        {
            if (!secrets.IsConfigured) secrets.EnsureManagedKey();
            if (!secrets.IsConfigured)
                return Results.Json(new { isError = true, message = secrets.Problem ?? "ShipRight could not prepare its encryption key. Open the AI screen and try again." },
                    statusCode: StatusCodes.Status409Conflict);

            var (error, write) = BuildWrite(body);
            if (error is not null) return Results.BadRequest(new { isError = true, message = error });

            var saved = await keys.SaveAsync(write!, user.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? string.Empty, ct);
            return Results.Ok(saved);
        });

        group.MapPost("/keys/{id}/rotate", async (string id, AiKeyRotateRequest body,
            IAiProviderKeyStore keys, [FromServices] SecretProtectorProvider secrets, CancellationToken ct) =>
        {
            if (!secrets.IsConfigured) secrets.EnsureManagedKey();
            if (!secrets.IsConfigured)
                return Results.Json(new { isError = true, message = secrets.Problem ?? "ShipRight could not prepare its encryption key. Open the AI screen and try again." },
                    statusCode: StatusCodes.Status409Conflict);
            if (string.IsNullOrWhiteSpace(body.Secret)) return Results.BadRequest(new { isError = true, message = "Paste the new key." });

            var rotated = await keys.RotateAsync(id, body.Secret!.Trim(), ct);
            return rotated is null ? Results.NotFound(new { isError = true, message = "That key does not exist." }) : Results.Ok(rotated);
        });

        group.MapDelete("/keys/{id}", async (string id, IAiProviderKeyStore keys, CancellationToken ct) =>
            await keys.DisableAsync(id, ct)
                ? Results.Ok(new { disabled = true })
                : Results.NotFound(new { isError = true, message = "That key does not exist." }));

        group.MapPost("/keys/{id}/test", async (string id, IAiProviderKeyStore keys, CancellationToken ct) =>
        {
            var secret = await keys.GetSecretAsync(id, ct);
            if (secret is null) return Results.Ok(new { ok = false, message = "That key is missing or switched off." });

            var metadata = (await keys.ListAsync(ct)).FirstOrDefault(key => key.Id == id);
            if (metadata is null) return Results.Ok(new { ok = false, message = "That key does not exist." });
            if (string.IsNullOrWhiteSpace(metadata.BaseUrl))
                return Results.Ok(new { ok = false, message = "This key has no provider address." });

            try
            {
                var runtime = new OpenAiCompatibleRuntime(new OpenAiCompatibleOptions
                {
                    BaseUrl = metadata.BaseUrl!,
                    ApiKey = secret,
                    Model = metadata.Model,
                    Headers = HeadersFor(metadata.Provider, id),
                });
                var models = await runtime.ListModelsAsync(ct);
                return Results.Ok(new { ok = true, models = models.Count, sample = models.FirstOrDefault(), address = metadata.BaseUrl });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { ok = false, message = DescribeModelError(ex, metadata.BaseUrl), address = metadata.BaseUrl });
            }
        });
    }

    public sealed record AiTestRequest(string? Prompt);

    private static Task<IReadOnlyList<string>> ReadModelsAsync(string address, string? key, string? provider, CancellationToken ct) =>
        new OpenAiCompatibleRuntime(new OpenAiCompatibleOptions
        {
            BaseUrl = address,
            ApiKey = key,
            Headers = HeadersFor(provider, "models"),
        }).ListModelsAsync(ct);

    /// <summary>OpenCode Go asks clients to identify a stable session; other providers need nothing extra.</summary>
    private static IReadOnlyDictionary<string, string> HeadersFor(string? provider, string session) =>
        string.Equals(provider, "opencode-go", StringComparison.OrdinalIgnoreCase)
            ? new Dictionary<string, string>
            {
                ["x-opencode-session"] = session,
                ["User-Agent"] = "ShipRight/1.0",
            }
            : new Dictionary<string, string>();

    /// <summary>A 401/403 is almost always the wrong kind of key for the address, so say both.</summary>
    internal static string DescribeModelError(Exception ex, string? address)
    {
        var where = string.IsNullOrWhiteSpace(address) ? "the provider" : address.Trim();
        return ex is AiException { Code: AiErrorCode.Unauthorized or AiErrorCode.Forbidden }
            ? $"The provider rejected this key at {where}. Use an API key created for that address, then test it again."
            : ex.Message;
    }

    private static async Task<OpenAiCompatibleRuntime> RuntimeFor(ResolvedAiKey resolved, CancellationToken ct)
    {
        var url = AiEndpointGuard.Validate(resolved.Key.BaseUrl ?? "https://api.openai.com/v1");
        await AiEndpointGuard.ValidateResolvedAsync(url.Host, ct);
        return new OpenAiCompatibleRuntime(new OpenAiCompatibleOptions
        {
            BaseUrl = url.ToString().TrimEnd('/'),
            ApiKey = resolved.Secret,
            Model = resolved.Key.Model,
            Headers = HeadersFor(resolved.Key.Provider, resolved.Key.Id),
        });
    }

    private static (string? Error, AiKeyWrite? Write) BuildWrite(AiKeyCreateRequest body)
    {
        var scope = (body.Scope ?? "company").Trim().ToLowerInvariant() switch
        {
            "company" => FlagScope.Company,
            "project" => FlagScope.Project,
            "user" => FlagScope.User,
            _ => (FlagScope?)null,
        };
        if (scope is null) return ("Choose company, project or user for the key.", null);
        if (!Guid.TryParse(body.ScopeId, out _)) return ("Choose who this key belongs to.", null);
        if (string.IsNullOrWhiteSpace(body.Secret)) return ("Paste the key.", null);

        var provider = string.IsNullOrWhiteSpace(body.Provider) ? "openai-compatible" : body.Provider!.Trim();
        var baseUrl = string.IsNullOrWhiteSpace(body.BaseUrl) ? "https://api.openai.com/v1" : body.BaseUrl!.Trim();
        try { AiEndpointGuard.Validate(baseUrl); }
        catch (InvalidOperationException ex) { return (ex.Message, null); }

        return (null, new AiKeyWrite(scope.Value, body.ScopeId!, provider,
            string.IsNullOrWhiteSpace(body.Label) ? provider : body.Label!.Trim(),
            baseUrl, body.Model?.Trim(), body.Secret!.Trim()));
    }
}

/// <summary>Builds the key context from the signed-in person's claims.</summary>
public static class AiContextClaims
{
    public static AiKeyContext ToContext(this HttpContext http)
    {
        var user = http.User;
        return new AiKeyContext(
            user.FindFirst(AppClaims.CompanyId)?.Value ?? user.FindFirst("company_id")?.Value ?? string.Empty,
            user.FindFirst(ClaimTypes.NameIdentifier)?.Value);
    }
}
