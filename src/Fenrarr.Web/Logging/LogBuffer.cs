using Serilog.Core;
using Serilog.Events;

namespace Fenrarr.Web.Logging;

public sealed record LogLine(long Id, DateTimeOffset At, LogEventLevel Level, string Text);

/// <summary>Keeps the latest log lines in memory for the Logs page.</summary>
public sealed class LogBuffer : ILogEventSink
{
    public const int Capacity = 2000;

    private readonly Queue<LogLine> _lines = new(Capacity);
    private readonly Lock _lock = new();
    private long _nextId = 1;

    public void Emit(LogEvent logEvent)
    {
        var text = logEvent.RenderMessage();
        if (logEvent.Exception is { } exception)
        {
            text += Environment.NewLine + exception;
        }

        lock (_lock)
        {
            if (_lines.Count == Capacity)
            {
                _lines.Dequeue();
            }

            _lines.Enqueue(new(_nextId++, logEvent.Timestamp, logEvent.Level, text));
        }
    }

    /// <summary>Lines newer than the given one, oldest first.</summary>
    public List<LogLine> After(long id)
    {
        lock (_lock)
        {
            return [.. _lines.Where(l => l.Id > id)];
        }
    }
}
