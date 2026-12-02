using System.Text.Json;

namespace Krevu.Api.Logging;

/// <summary>Where finished, redacted log lines go.</summary>
public interface ILogSink
{
    void Write(string line);
}

public sealed class ConsoleLogSink : ILogSink
{
    public void Write(string line) => Console.Out.WriteLine(line);
}

/// <summary>logs/api-yyyyMMdd.jsonl in the data folder.</summary>
public sealed class FileLogSink(KrevuOptions options) : ILogSink
{
    private readonly Lock _lock = new();

    public void Write(string line)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(options.LogDir);
                File.AppendAllText(Path.Combine(options.LogDir, $"api-{DateTime.UtcNow:yyyyMMdd}.jsonl"), line + Environment.NewLine);
            }
            catch (IOException)
            {
                // A log line is not worth failing a request over.
            }
        }
    }
}

/// <summary>Kept in memory; tests read it to check that nothing secret was logged.</summary>
public sealed class MemoryLogSink : ILogSink
{
    private readonly Lock _lock = new();
    private readonly List<string> _lines = [];

    public void Write(string line)
    {
        lock (_lock) _lines.Add(line);
    }

    public IReadOnlyList<string> Lines
    {
        get { lock (_lock) return [.. _lines]; }
    }
}

/// <summary>One JSON object per line: time, level, category, message, the structured fields, and the exception. All redacted.</summary>
public sealed class JsonLoggerProvider(IEnumerable<ILogSink> sinks) : ILoggerProvider
{
    private readonly ILogSink[] _sinks = [.. sinks];

    public ILogger CreateLogger(string categoryName) => new JsonLogger(categoryName, _sinks);

    public void Dispose() { }

    private sealed class JsonLogger(string category, ILogSink[] sinks) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var message = formatter(state, exception);
            var fields = new Dictionary<string, object?>();
            if (state is IReadOnlyList<KeyValuePair<string, object?>> kv)
                foreach (var (name, value) in kv)
                {
                    if (name == "{OriginalFormat}") continue;
                    // A secret-named field's value is masked in the message too.
                    if (Redactor.IsSensitiveName(name) && value?.ToString() is { Length: > 0 } raw)
                        message = message.Replace(raw, Redactor.Mask, StringComparison.Ordinal);
                    fields[name] = Redactor.Value(name, value is string or bool or int or long or double or null ? value : value.ToString());
                }

            var line = new Dictionary<string, object?>
            {
                ["at"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                ["level"] = logLevel.ToString(),
                ["category"] = category,
                ["message"] = Redactor.Text(message),
            };
            if (fields.Count > 0) line["fields"] = fields;
            if (exception is not null) line["exception"] = Redactor.Text(exception.ToString());
            var text = JsonSerializer.Serialize(line);
            foreach (var s in sinks) s.Write(text);
        }
    }
}
