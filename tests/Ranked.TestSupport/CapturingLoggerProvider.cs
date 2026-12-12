using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace PrecisionArena.Ranked.TestSupport;

/// <summary>
/// Keeps every log line of every category and level down to Trace: the formatted message, then the exception's text
/// when it has one. The host's filters must let Trace through to it (see <see cref="TestServer"/>).
/// </summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<string> _lines = new();

    /// <summary>What has been logged so far, oldest first.</summary>
    public IReadOnlyList<string> Lines => [.. _lines];

    public ILogger CreateLogger(string categoryName) => new Capture(categoryName, _lines);

    public void Dispose()
    {
    }

    private sealed class Capture(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            string text = $"[{logLevel}] {category}: {formatter(state, exception)}";
            lines.Enqueue(exception is null ? text : text + Environment.NewLine + exception);
        }
    }
}
