using System.Diagnostics;
using System.Text.Json;

namespace ShipRight.Modules.Tailscale;

/// <summary>
/// The Tailscale app the person already installed and signed in to. On Windows a private headless tailscaled cannot
/// keep its profile state, so ShipRight uses this connection instead: the machine is already on the tailnet and the
/// operating system routes 100.x and MagicDNS names. Nothing here changes or stops the person's Tailscale.
/// </summary>
public static class SystemTailscale
{
    public sealed record Status(bool Available, bool Online, string? Tailnet, string? Error);

    public static async Task<Status> ReadAsync(CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows())
            return new Status(false, false, null, null);

        var cli = ResolveCli();
        var start = new ProcessStartInfo
        {
            FileName = cli,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("status");
        start.ArgumentList.Add("--json");

        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return new Status(false, false, null, "The installed Tailscale app could not be started.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0)
                return new Status(false, false, null, $"Tailscale says: {(await error).Trim()}");

            using var doc = JsonDocument.Parse(await output);
            var root = doc.RootElement;
            var backend = root.TryGetProperty("BackendState", out var b) ? b.GetString() : null;
            var online = root.TryGetProperty("Self", out var self) &&
                         self.TryGetProperty("Online", out var o) && o.ValueKind == JsonValueKind.True;
            var tailnet = root.TryGetProperty("CurrentTailnet", out var t) &&
                          t.TryGetProperty("Name", out var n) ? n.GetString() : null;

            if (!string.Equals(backend, "Running", StringComparison.OrdinalIgnoreCase) || !online)
                return new Status(true, false, tailnet,
                    "The installed Tailscale app is not connected. Open Tailscale, connect it, then try again.");

            return new Status(true, true, tailnet, null);
        }
        catch (Exception ex) when (ex is global::System.ComponentModel.Win32Exception or JsonException or OperationCanceledException)
        {
            return new Status(false, false, null,
                "The installed Tailscale app could not be read. Install it from tailscale.com/download and sign in.");
        }
    }

    internal static string ResolveCli()
    {
        var configured = Environment.GetEnvironmentVariable("TAILSCALE_PATH");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var candidate = Path.Combine(programFiles, "Tailscale", "tailscale.exe");
        return File.Exists(candidate) ? candidate : "tailscale";
    }
}
