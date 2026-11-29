using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Serilog;

namespace ShipRight.Modules.Ai;

/// <summary>
/// Asks the local <c>hakiri</c> sidecar (JSON-RPC over stdin/stdout) to explain a failure. One request, one answer,
/// streaming off. A model output is text: it is returned to the screen and never executed or written into a plan.
/// </summary>
public sealed class HakiriCliExplainer(ExplainSettings settings, TimeSpan? timeout = null) : IBuildExplainer
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(120);

    public async Task<BuildExplanation> ExplainAsync(string prompt, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(prompt)) throw new InvalidOperationException("There is nothing to explain.");

        var start = StartInfo(settings.CliPath);
        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Exception ex) when (ex is global::System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new InvalidOperationException(
                "The hakiri CLI could not be started. Install it (docs/install.md in the Hakiri repository) or set " +
                $"{ExplainSettings.CommandSetting} to its full path.", ex);
        }

        using (process)
        {
            if (process is null)
                throw new InvalidOperationException("The hakiri CLI could not be started.");

            var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout ?? DefaultTimeout);

            try
            {
                await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = "1",
                    method = "ask",
                    @params = new
                    {
                        prompt,
                        stream = false,
                        timeoutSeconds = (int)(timeout ?? DefaultTimeout).TotalSeconds,
                    },
                }));
                await process.StandardInput.FlushAsync(limit.Token);

                while (true)
                {
                    var line = await process.StandardOutput.ReadLineAsync(limit.Token);
                    if (line is null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var answer = Read(line);
                    if (answer is null) continue;   // an event or another notification: not our answer
                    return answer;
                }

                var noise = (await stderr).Trim();
                Log.Warning("hakiri exited without an answer: {Noise}", noise.Length > 400 ? noise[..400] : noise);
                throw new InvalidOperationException(
                    "The AI helper stopped before answering. Check that a tool is installed and signed in (hakiri --models).");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                throw new InvalidOperationException("The AI helper did not answer in time. Try again, or ask for a smaller log.");
            }
            finally
            {
                try { process.StandardInput.Close(); } catch { /* already closed */ }
            }
        }
    }

    private static ProcessStartInfo StartInfo(string cliPath)
    {
        var start = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };

        if (cliPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            start.FileName = "dotnet";
            start.ArgumentList.Add(cliPath);
        }
        else
        {
            start.FileName = cliPath;
        }

        start.ArgumentList.Add("--stdio");
        start.ArgumentList.Add("--log-level");
        start.ArgumentList.Add("error");
        return start;
    }

    /// <summary>The ask result, or null for an event. An error becomes a plain sentence, never a stack trace.</summary>
    private static BuildExplanation? Read(string line)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(line); }
        catch (JsonException) { return null; }

        using (document)
        {
            var root = document.RootElement;
            if (root.TryGetProperty("id", out var id) && id.ToString() != "1") return null;
            if (!root.TryGetProperty("result", out var result) && !root.TryGetProperty("error", out _)) return null;

            if (root.TryGetProperty("error", out var error))
            {
                var code = error.TryGetProperty("data", out var data) && data.TryGetProperty("code", out var c)
                    ? c.GetString()
                    : null;
                var message = error.TryGetProperty("message", out var m) ? m.GetString() : null;
                throw new InvalidOperationException(HumanError(code, message));
            }

            var text = result.TryGetProperty("text", out var t) ? t.GetString() : null;
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidOperationException("The AI helper returned an empty answer. Try again.");

            var model = result.TryGetProperty("models", out var models) && models.ValueKind == JsonValueKind.Array
                ? models.EnumerateArray().Select(x => x.GetString()).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))
                : null;
            return new BuildExplanation(text.Trim(), model);
        }
    }

    private static string HumanError(string? code, string? message) => code switch
    {
        "NoTool" => "No AI tool is ready. Run `hakiri --models` to see what is available, or install and sign in to one.",
        "Unauthorized" or "Forbidden" => "The AI tool refused the request. Sign in to it again.",
        "RateLimited" => "The AI provider is rate limiting. Try again in a minute.",
        "Timeout" => "The AI helper timed out. Try again.",
        "PromptTooLarge" => "That log is too large to explain. Try an earlier failure or a shorter log.",
        "BudgetExceeded" => "The request exceeded the configured budget.",
        _ => string.IsNullOrWhiteSpace(message) ? "The AI helper failed. Try again." : message!,
    };
}
