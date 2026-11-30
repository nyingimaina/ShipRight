using System.Collections.Concurrent;
using ShipRight.Modules.Ai;

namespace ShipRight.Modules.System;

/// <summary>What the server can tell a person about a failed request without exposing the logs or a secret.</summary>
public sealed record ServerError(string RequestId, string Path, string Type, string Message, DateTime At);

/// <summary>
/// A small, bounded memory of recent unhandled errors, keyed by the request id the person already sees. It exists so
/// someone without SSH can find out what failed. Messages are redacted; stacks, tokens and request bodies are not kept.
/// </summary>
public sealed class ErrorJournal
{
    public const int Capacity = 50;

    private readonly ConcurrentDictionary<string, ServerError> _entries = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _order = new();

    public void Record(string requestId, string path, Exception error)
    {
        if (string.IsNullOrWhiteSpace(requestId)) return;

        _entries[requestId] = new ServerError(
            requestId,
            path,
            error.GetType().Name,
            Truncate(LogRedactor.Redact(error.Message)),
            DateTime.UtcNow);

        _order.Enqueue(requestId);
        while (_order.Count > Capacity && _order.TryDequeue(out var oldest))
            _entries.TryRemove(oldest, out _);
    }

    public ServerError? Find(string requestId) =>
        _entries.TryGetValue(requestId, out var entry) ? entry : null;

    private static string Truncate(string message) =>
        message.Length <= 600 ? message : message[..599] + "…";
}
