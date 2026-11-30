namespace ShipRight.Modules.Ai;

/// <summary>
/// Wraps the AI explainer so nothing about it can break the rest of the app. The real explainer is created on first
/// use (so a missing or broken Hakiri assembly only affects that one request), a hung request is capped by a
/// timeout, and every failure becomes a plain sentence the endpoint can return.
/// </summary>
public sealed class SafeBuildExplainer : IBuildExplainer
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    private readonly Lazy<IBuildExplainer> _inner;
    private readonly TimeSpan _timeout;

    public SafeBuildExplainer(Func<IBuildExplainer> factory, TimeSpan? timeout = null)
    {
        _inner = new Lazy<IBuildExplainer>(factory, LazyThreadSafetyMode.ExecutionAndPublication);
        _timeout = timeout ?? DefaultTimeout;
    }

    public async Task<BuildExplanation> ExplainAsync(string prompt, CancellationToken ct)
    {
        IBuildExplainer inner;
        try
        {
            inner = _inner.Value;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "The AI helper is unavailable in this build. Everything else keeps working; deploys are unaffected.", ex);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(_timeout);

        try
        {
            return await inner.ExplainAsync(prompt, limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("The AI helper did not answer in time. Try again.");
        }
        catch (InvalidOperationException)
        {
            throw;   // already a plain, user-facing sentence
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                "The AI helper failed. Everything else keeps working; try again later.", ex);
        }
    }
}
