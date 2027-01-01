using System.IO;
using Microsoft.Extensions.Logging;

namespace YuzuSoftSoundsForWindows.Logging;

internal sealed class FileErrorLoggerProvider : ILoggerProvider
{
    private readonly string _path = Path.Combine(AppContext.BaseDirectory, "app.crash.log");
    public ILogger CreateLogger(string categoryName) => new FileLogger(_path, categoryName);
    public void Dispose() { }

    private sealed class FileLogger(string path, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            try
            {
                File.AppendAllText(path, "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + logLevel + " " + category + ": " + formatter(state, exception) + Environment.NewLine + exception + Environment.NewLine + Environment.NewLine);
            }
            catch { }
        }
    }
}
