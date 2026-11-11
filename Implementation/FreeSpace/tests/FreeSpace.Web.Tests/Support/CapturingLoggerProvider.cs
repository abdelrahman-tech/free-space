using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace FreeSpace.Web.Tests.Support;

public sealed record CapturedLog(string Category, LogLevel Level, string Message);

/// <summary>Keeps every formatted log line the running server writes, so tests can assert on what an operator would see.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<CapturedLog> _records = new();

    public IReadOnlyList<CapturedLog> Records => _records.ToArray();

    public IReadOnlyList<CapturedLog> Audit => Records.Where(record => record.Category == "FreeSpace.Audit").ToList();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _records);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(string category, ConcurrentQueue<CapturedLog> records) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => records.Enqueue(new CapturedLog(category, logLevel, formatter(state, exception)));
    }
}
