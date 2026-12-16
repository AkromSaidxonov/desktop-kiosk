using Microsoft.Extensions.Logging;

namespace Kiosk.Agent;

/// <summary>Oddiy kunlik log fayli: %ProgramData%\TimKiosk\logs\agent-YYYYMMDD.log, 14 kun saqlanadi.</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _dir;
    private readonly object _lock = new();
    private DateTime _lastCleanup = DateTime.MinValue;

    public FileLoggerProvider(string dir) => _dir = dir;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose()
    {
    }

    private void Write(string line)
    {
        try
        {
            lock (_lock)
            {
                Directory.CreateDirectory(_dir);
                File.AppendAllText(Path.Combine(_dir, $"agent-{DateTime.Now:yyyyMMdd}.log"), line + Environment.NewLine);
                if (DateTime.UtcNow - _lastCleanup > TimeSpan.FromHours(12))
                {
                    _lastCleanup = DateTime.UtcNow;
                    foreach (var file in Directory.GetFiles(_dir, "agent-*.log"))
                    {
                        if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-14)) File.Delete(file);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Log yozilmasa, agent ishini to'xtatmaydi.
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        private readonly string _category = category.Contains('.') ? category[(category.LastIndexOf('.') + 1)..] : category;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{logLevel}] {_category}: {formatter(state, exception)}";
            if (exception is not null) text += Environment.NewLine + exception;
            provider.Write(text);
        }
    }
}
