namespace CsharpBackend.Startup;

internal sealed class FileLog : ILoggerProvider
{
    private readonly object gate = new();
    private readonly StreamWriter writer;
    private bool failed;
    private bool disposed;

    internal FileLog(string directory)
    {
        Directory.CreateDirectory(directory);
        writer = new StreamWriter(new FileStream(Path.Combine(directory, "app.log"), FileMode.Append,
            FileAccess.Write, FileShare.Read)) { AutoFlush = true };
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    internal void Write(LogLevel level, string category, string message, Exception? exception = null)
    {
        lock (gate)
        {
            if (disposed || failed)
                return;

            try
            {
                writer.WriteLine($"{DateTimeOffset.Now:O} [{level}] {category}: {message}");
                if (exception != null)
                    writer.WriteLine(exception);
            }
            catch (IOException ex)
            {
                failed = true;
                Console.Error.WriteLine($"Cannot write logs/app.log: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            writer.Dispose();
        }
    }

    private sealed class FileLogger(FileLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            log.Write(logLevel, category, formatter(state, exception), exception);
    }
}
