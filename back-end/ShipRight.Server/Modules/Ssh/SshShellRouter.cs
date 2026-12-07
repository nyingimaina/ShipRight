using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Renci.SshNet;
using Serilog;
using ShipRight.Modules.Projects;
using ShipRight.Modules.Servers;
using ShipRight.Shared.SshRunner;
using ShipRight.Shared.Store;

namespace ShipRight.Modules.Ssh;

/// <summary>
/// A real terminal: one SSH shell channel (a pseudo-terminal) bridged to a WebSocket. Binary frames are terminal
/// bytes in both directions; text frames from the browser are small control messages (resize). The result behaves
/// like an ssh session — prompt, colours, curses, Tab completion — rather than one command at a time.
/// </summary>
public static class SshShellRouter
{
    private const int BufferSize = 16 * 1024;

    public static void MapSshShellRoutes(this WebApplication app)
    {
        app.MapGet("/api/servers/{serverId}/ssh/shell", async (
            HttpContext ctx, string serverId, IServerStore store, KnownHostsStore knownHosts) =>
        {
            if (!SshShellProtocol.SameOrigin(ctx.Request.Headers.Origin.ToString(), ctx.Request.Host.Value))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!ctx.WebSockets.IsWebSocketRequest)
                return Results.BadRequest(new { isError = true, message = "A WebSocket connection is required." });

            var server = await store.GetByIdAsync(serverId);
            if (server is null)
                return Results.NotFound(new { isError = true, message = $"Server '{serverId}' not found." });
            if (string.IsNullOrWhiteSpace(server.SshKeyPath))
                return Results.BadRequest(new { isError = true, message = "This server has no SSH key yet. Generate one first." });

            await RunAsync(ctx, server.Host, server.Username, server.SshKeyPath, server.RemoteWorkingDir,
                $"server:{serverId}", knownHosts);
            return Results.Empty;
        });

        app.MapGet("/api/projects/{id}/ssh/shell", async (
            HttpContext ctx, string id, IProjectStore store, IServerStore servers, KnownHostsStore knownHosts) =>
        {
            if (!SshShellProtocol.SameOrigin(ctx.Request.Headers.Origin.ToString(), ctx.Request.Host.Value))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!ctx.WebSockets.IsWebSocketRequest)
                return Results.BadRequest(new { isError = true, message = "A WebSocket connection is required." });

            var project = await store.GetByIdAsync(id);
            if (project is null)
                return Results.NotFound(new { isError = true, message = $"Project '{id}' not found." });

            project = await ProjectRouter.WithServerFromStoreAsync(project, servers);
            if (string.IsNullOrWhiteSpace(project.Server.Host))
                return Results.BadRequest(new { isError = true, message = "This project has no server yet." });
            if (string.IsNullOrWhiteSpace(project.Server.SshKeyPath))
                return Results.BadRequest(new { isError = true, message = "ShipRight has no key for this project's server yet." });

            await RunAsync(ctx, project.Server.Host, project.Server.Username, project.Server.SshKeyPath,
                project.Server.RemoteWorkingDir, $"project:{id}", knownHosts);
            return Results.Empty;
        });
    }

    private static async Task RunAsync(
        HttpContext ctx, string host, string username, string keyPath, string folder, string sessionKey,
        KnownHostsStore knownHosts)
    {
        using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);

        SshClient? client = null;
        ShellStream? shell = null;
        try
        {
            using var keyFile = await SshKeyLoader.LoadAsync(keyPath);
            client = new SshClient(host, username, keyFile);
            client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(30);
            client.KeepAliveInterval = TimeSpan.FromSeconds(30);
            client.HostKeyReceived += (_, e) =>
            {
                var fingerprint = BitConverter.ToString(e.FingerPrint).Replace("-", ":").ToLowerInvariant();
                if (!knownHosts.IsKnown(host, fingerprint)) knownHosts.Add(host, fingerprint);
                e.CanTrust = true;
            };

            client.Connect();
            shell = client.CreateShellStream("xterm-256color", 100, 30, 0, 0, BufferSize);

            if (SshShellProtocol.ChangeDirectory(folder) is { } cd)
                shell.WriteLine(cd);

            await SendTextAsync(socket, """{"type":"ready"}""", cts.Token);

            using var sendLock = new SemaphoreSlim(1, 1);
            // ShellStream.Read blocks, so both pumps run on their own work item; awaiting the first one inline would
            // never reach the input pump.
            var output = Task.Run(() => PumpOutputAsync(socket, shell, sendLock, sessionKey, cts.Token), cts.Token);
            var input = Task.Run(() => PumpInputAsync(socket, shell, sendLock, cts.Token), cts.Token);
            await Task.WhenAny(output, input);

            cts.Cancel();
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None);
            }
            catch { /* the socket may already be gone */ }

            // Closing the shell unblocks Read; the receive loop has already been cancelled.
            shell?.Dispose();
            shell = null;
            client?.Dispose();
            client = null;

            try { await Task.WhenAll(output, input); } catch { /* cancelled pumps */ }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "SSH shell ended for {SessionKey}", sessionKey);
            try { await SendTextAsync(socket, JsonSerializer.Serialize(new { type = "error", message = ex.Message }), CancellationToken.None); }
            catch { /* the socket may already be closed */ }
        }
        finally
        {
            shell?.Dispose();
            client?.Dispose();
        }
    }

    private static async Task PumpOutputAsync(
        WebSocket socket, ShellStream shell, SemaphoreSlim sendLock, string sessionKey, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        try
        {
            while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                var read = shell.Read(buffer, 0, buffer.Length);
                if (read <= 0) break;

                await sendLock.WaitAsync(ct);
                try
                {
                    await socket.SendAsync(new ArraySegment<byte>(buffer, 0, read),
                        WebSocketMessageType.Binary, endOfMessage: true, ct);
                }
                finally { sendLock.Release(); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Information(ex, "SSH shell output closed for {SessionKey}", sessionKey);
        }
    }

    private static async Task PumpInputAsync(WebSocket socket, ShellStream shell, SemaphoreSlim sendLock, CancellationToken ct)
    {
        var buffer = new byte[BufferSize];
        using var message = new MemoryStream();

        try
        {
            while (!ct.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
                if (result.MessageType == WebSocketMessageType.Close) break;

                message.Write(buffer, 0, result.Count);
                if (!result.EndOfMessage) continue;

                var payload = message.ToArray();
                message.SetLength(0);

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    if (payload.Length > 0) { shell.Write(payload, 0, payload.Length); shell.Flush(); }
                }
                else
                {
                    var text = Encoding.UTF8.GetString(payload);
                    if (SshShellProtocol.IsPing(text))
                    {
                        await sendLock.WaitAsync(ct);
                        try { await SendTextAsync(socket, """{"type":"pong"}""", ct); }
                        finally { sendLock.Release(); }
                    }
                    else if (SshShellProtocol.TryParseControl(text, out var resize))
                    {
                        shell.ChangeWindowSize((uint)resize.Columns, (uint)resize.Rows, 0, 0);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Warning(ex, "SSH shell input pump ended");
            throw;
        }
    }

    private static Task SendTextAsync(WebSocket socket, string text, CancellationToken ct) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, ct);
}
