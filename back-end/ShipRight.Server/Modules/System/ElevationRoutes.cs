using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Serilog;

namespace ShipRight.Modules.System;

/// <summary>
/// Whether the desktop app has the rights Tailscale needs on Windows, and the one action that can fix it:
/// restart the desktop elevated, wait for the old process to leave the port, then start it again.
/// </summary>
public static class ElevationRoutes
{
    public static void MapElevationRoutes(this WebApplication app)
    {
        app.MapGet("/api/system/elevation", () => Results.Ok(new
        {
            windows = OperatingSystem.IsWindows(),
            isAdmin = IsAdministrator(),
            canRestart = OperatingSystem.IsWindows() && !IsAdministrator(),
        }));

        app.MapPost("/api/system/restart-elevated", () =>
        {
            if (!OperatingSystem.IsWindows())
                return Results.BadRequest(new { isError = true, message = "Elevation is only needed on Windows." });

            if (IsAdministrator())
                return Results.Ok(new { restarting = false, message = "ShipRight is already running as administrator." });

            var desktop = Path.Combine(AppContext.BaseDirectory, "ShipRight.Desktop.exe");
            if (!File.Exists(desktop))
                return Results.BadRequest(new
                {
                    isError = true,
                    message = "The desktop app was not found beside the server, so it cannot be restarted from here.",
                });

            var desktopPid = int.TryParse(Environment.GetEnvironmentVariable("SHIPRIGHT_DESKTOP_PID"), out var pid) ? pid : 0;
            var script =
                "$ErrorActionPreference='SilentlyContinue'\n" +
                $"foreach ($p in @({Environment.ProcessId},{desktopPid})) {{ if ($p -gt 0) {{ Wait-Process -Id $p -Timeout 20 }} }}\n" +
                "Start-Sleep -Milliseconds 700\n" +
                $"Start-Process -FilePath '{Escape(desktop)}'\n";
            var encoded = Convert.ToBase64String(global::System.Text.Encoding.Unicode.GetBytes(script));

            try
            {
                Process.Start(new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    Arguments = $"-NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}",
                });
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return Results.BadRequest(new { isError = true, message = "Administrator permission was cancelled." });
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Could not start the elevated restart helper");
                return Results.BadRequest(new { isError = true, message = $"ShipRight could not restart: {ex.Message}" });
            }

            _ = Task.Run(async () =>
            {
                await Task.Delay(1000);
                try
                {
                    if (desktopPid > 0) Process.GetProcessById(desktopPid).Kill(entireProcessTree: false);
                }
                catch (Exception ex)
                {
                    Log.Debug(ex, "Old desktop process was already gone");
                }
                Environment.Exit(0);
            });

            return Results.Ok(new { restarting = true });
        });
    }

    internal static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string Escape(string path) => path.Replace("'", "''");
}
