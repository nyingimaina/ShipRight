using Hakiri.Ai;
using Hakiri.Toolkit;

namespace ShipRight.Modules.Ai;

/// <summary>
/// Asks Hakiri (the AI interop layer) to explain a failure. Hakiri detects which tool is ready, sends one read-only
/// prompt and returns text. The answer is never executed and never becomes a plan.
/// </summary>
public sealed class HakiriLibraryExplainer : IBuildExplainer
{
    private const string SystemPrompt =
        "You are a careful deployment assistant. You explain what happened and what to do next. " +
        "You never claim an action was taken, and you never tell anyone to run a command without approval.";

    private readonly Func<HakiriSetupOptions, CancellationToken, Task<HakiriSetupResult>> _setup;
    private readonly Func<CancellationToken, Task<ResolvedAiKey?>>? _storedKey;
    private readonly Func<ResolvedAiKey, IAiRuntime>? _runtimeFactory;

    public HakiriLibraryExplainer() : this(HakiriBootstrap.SetupAsync, null, null)
    {
    }

    // Test seam: a scripted setup that returns a ScriptedRuntime-backed client.
    internal HakiriLibraryExplainer(Func<HakiriSetupOptions, CancellationToken, Task<HakiriSetupResult>> setup)
        : this(setup, null, null)
    {
    }

    // Production seam: a stored key for the caller's company/person beats the environment, and a runtime factory
    // keeps the HTTP call out of tests.
    internal HakiriLibraryExplainer(
        Func<HakiriSetupOptions, CancellationToken, Task<HakiriSetupResult>> setup,
        Func<CancellationToken, Task<ResolvedAiKey?>>? storedKey,
        Func<ResolvedAiKey, IAiRuntime>? runtimeFactory)
    {
        _setup = setup;
        _storedKey = storedKey;
        _runtimeFactory = runtimeFactory;
    }

    public async Task<BuildExplanation> ExplainAsync(string prompt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidOperationException("There is nothing to explain.");

        if (_storedKey is not null)
        {
            var stored = await StoredAnswerAsync(prompt, ct);
            if (stored is not null) return stored;
        }

        HakiriSetupResult setup;
        try
        {
            setup = await _setup(new HakiriSetupOptions(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException("The AI layer could not start. Check its configuration and try again.", ex);
        }

        if (!setup.Ready || setup.Client is null)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(setup.Summary)
                ? "No AI tool is ready. Install and sign in to one, or set an API key for the OpenAI-compatible provider."
                : setup.Summary);

        try
        {
            var result = await setup.Client.AskAsync(prompt, SystemPrompt, ct);
            if (string.IsNullOrWhiteSpace(result.Text))
                throw new InvalidOperationException("The AI returned an empty answer. Try again.");

            return new BuildExplanation(result.Text.Trim(), result.Models.FirstOrDefault());
        }
        catch (AiException ex)
        {
            throw new InvalidOperationException(HumanError(ex), ex);
        }
    }

    /// <summary>The caller's own stored key, when there is one. Null means: fall back to detection.</summary>
    private async Task<BuildExplanation?> StoredAnswerAsync(string prompt, CancellationToken ct)
    {
        ResolvedAiKey? key;
        try
        {
            key = await _storedKey!(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(ex.Message, ex);
        }

        if (key is null) return null;

        var runtime = _runtimeFactory?.Invoke(key);
        if (runtime is null)
        {
            var url = AiEndpointGuard.Validate(key.Key.BaseUrl ?? "https://api.openai.com/v1");
            await AiEndpointGuard.ValidateResolvedAsync(url.Host, ct);
            runtime = new Hakiri.Ai.OpenAiCompatible.OpenAiCompatibleRuntime(
                new Hakiri.Ai.OpenAiCompatible.OpenAiCompatibleOptions
                {
                    BaseUrl = url.ToString().TrimEnd('/'),
                    ApiKey = key.Secret,
                    Model = key.Key.Model,
                });
        }

        try
        {
            var result = await runtime.RunAsync(new AiTask
            {
                SystemPrompt = SystemPrompt,
                Messages = [new AiMessage(AiRole.User, prompt)],
            }, ct);

            if (string.IsNullOrWhiteSpace(result.Text))
                throw new InvalidOperationException("The AI returned an empty answer. Try again.");

            return new BuildExplanation(result.Text.Trim(), key.Key.Model ?? result.Models.FirstOrDefault());
        }
        catch (AiException ex)
        {
            throw new InvalidOperationException(HumanError(ex), ex);
        }
    }

    private static string HumanError(AiException ex) => ex.Code switch
    {
        AiErrorCode.Unauthorized or AiErrorCode.Forbidden => "The AI tool refused the request. Sign in to it again.",
        AiErrorCode.RateLimited => "The AI provider is rate limiting. Try again in a minute.",
        AiErrorCode.Timeout => "The AI helper timed out. Try again.",
        AiErrorCode.BudgetExceeded => "The request exceeded the configured budget.",
        _ => string.IsNullOrWhiteSpace(ex.Message) ? "The AI helper failed. Try again." : ex.Message,
    };
}
