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

    public HakiriLibraryExplainer() : this(HakiriBootstrap.SetupAsync)
    {
    }

    // Test seam: a scripted setup that returns a ScriptedRuntime-backed client.
    internal HakiriLibraryExplainer(Func<HakiriSetupOptions, CancellationToken, Task<HakiriSetupResult>> setup) =>
        _setup = setup;

    public async Task<BuildExplanation> ExplainAsync(string prompt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidOperationException("There is nothing to explain.");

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

    private static string HumanError(AiException ex) => ex.Code switch
    {
        AiErrorCode.Unauthorized or AiErrorCode.Forbidden => "The AI tool refused the request. Sign in to it again.",
        AiErrorCode.RateLimited => "The AI provider is rate limiting. Try again in a minute.",
        AiErrorCode.Timeout => "The AI helper timed out. Try again.",
        AiErrorCode.BudgetExceeded => "The request exceeded the configured budget.",
        _ => string.IsNullOrWhiteSpace(ex.Message) ? "The AI helper failed. Try again." : ex.Message,
    };
}
