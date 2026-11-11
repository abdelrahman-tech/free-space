using System.Text.Json;

namespace FreeSpace.Web.Tests.Support;

public sealed record SseEvent(string Name, JsonElement Data);

/// <summary>Reads server-sent events from an open response, skipping keep-alive comments.</summary>
public sealed class SseReader : IDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly StreamReader _reader;
    private readonly CancellationTokenSource _lifetime = new();

    private SseReader(HttpResponseMessage response, StreamReader reader)
    {
        _response = response;
        _reader = reader;
    }

    public HttpResponseMessage Response => _response;

    public static async Task<SseReader> OpenAsync(ApiClient client, string path = "/api/stream/rooms")
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        HttpResponseMessage response = await client.OpenStreamAsync(path, timeout.Token);
        Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        return new SseReader(response, new StreamReader(stream));
    }

    /// <summary>Waits up to <paramref name="timeout"/> for the next event; returns null when nothing arrives in time.</summary>
    public async Task<SseEvent?> NextAsync(TimeSpan? timeout = null)
    {
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        cancellation.CancelAfter(timeout ?? TimeSpan.FromSeconds(5));
        string name = "message";
        string? data = null;
        try
        {
            while (true)
            {
                string? line = await _reader.ReadLineAsync(cancellation.Token);
                if (line is null) return null;                                   // stream ended
                if (line.Length == 0)
                {
                    if (data is not null) return new SseEvent(name, JsonDocument.Parse(data).RootElement.Clone());
                    name = "message";
                    continue;
                }
                if (line.StartsWith(':')) continue;                               // comment / heartbeat
                if (line.StartsWith("event:", StringComparison.Ordinal)) name = line[6..].Trim();
                else if (line.StartsWith("data:", StringComparison.Ordinal)) data = line[5..].Trim();
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;                                                          // the server dropped the connection (shutdown): the stream is over
        }
    }

    /// <summary>Reads events until one satisfies <paramref name="match"/> or the timeout passes.</summary>
    public async Task<SseEvent?> WaitForAsync(Func<SseEvent, bool> match, TimeSpan? timeout = null)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTimeOffset.UtcNow < deadline)
        {
            SseEvent? next = await NextAsync(deadline - DateTimeOffset.UtcNow);
            if (next is null) return null;
            if (match(next)) return next;
        }
        return null;
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _reader.Dispose();
        _response.Dispose();
        _lifetime.Dispose();
    }
}
