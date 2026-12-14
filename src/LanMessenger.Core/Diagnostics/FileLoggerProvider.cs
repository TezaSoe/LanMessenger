using System.Text;
using Microsoft.Extensions.Logging;

namespace LanMessenger.Core.Diagnostics;

/// <summary>Small rolling file logger so a packaged GUI app still leaves diagnostics.</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    /// <summary>10 MB per file before it is rolled and a fresh one starts.</summary>
    public const long DefaultMaxFileBytes = 10 * 1024 * 1024;

    /// <summary>Newest files kept on disk; older ones are deleted on every roll.</summary>
    public const int DefaultMaxFiles = 7;

    private readonly string _directory;
    private readonly long _maxFileBytes;
    private readonly int _maxFiles;
    private readonly object _gate = new();
    private StreamWriter? _writer;
    private DateOnly _day;
    private bool _disposed;

    public FileLoggerProvider(string directory, long maxFileBytes = DefaultMaxFileBytes,
        int maxFiles = DefaultMaxFiles)
    {
        _directory = directory;
        _maxFileBytes = maxFileBytes > 0 ? maxFileBytes : DefaultMaxFileBytes;
        _maxFiles = maxFiles > 0 ? maxFiles : DefaultMaxFiles;
        Directory.CreateDirectory(directory);
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    private void Write(string line)
    {
        lock (_gate)
        {
            // The host disposes its logging providers while quitting; a late message must not
            // reopen a file and leave an unflushed handle behind.
            if (_disposed)
                return;
            var today = DateOnly.FromDateTime(DateTime.Now);
            var rolled = false;
            if (_writer is not null && (today != _day || _writer.BaseStream.Length >= _maxFileBytes))
            {
                Roll();
                rolled = true;
            }
            if (_writer is null)
            {
                _day = today;
                var path = Path.Combine(_directory, CurrentName(today));
                _writer = new StreamWriter(
                    new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                    Encoding.UTF8)
                {
                    AutoFlush = true
                };
            }
            _writer.WriteLine(line);
            if (rolled)
                Prune();
        }
    }

    /// <summary>Closes the active file, moves it aside under a numbered name and prunes old files.</summary>
    private void Roll()
    {
        _writer?.Dispose();
        _writer = null;

        var current = Path.Combine(_directory, CurrentName(_day));
        if (File.Exists(current))
        {
            var index = 1;
            string target;
            do
            {
                target = Path.Combine(_directory, $"messenger-{_day:yyyyMMdd}-{index:00}.log");
                index++;
            } while (File.Exists(target));

            try
            {
                File.Move(current, target);
            }
            catch (IOException)
            {
                // Another instance (or a handle) kept the file; the next roll tries again.
            }
        }

        Prune();
    }

    private void Prune()
    {
        try
        {
            var files = Directory.EnumerateFiles(_directory, "messenger-*.log")
                .Select(path => new FileInfo(path))
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .ToList();
            foreach (var file in files.Skip(_maxFiles))
            {
                try
                {
                    file.Delete();
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string CurrentName(DateOnly day) => $"messenger-{day:yyyyMMdd}.log";

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }

    private sealed class FileLogger(FileLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
                return;
            var message = $" {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [{logLevel}] {category}: {formatter(state, exception)}";
            if (exception is not null)
                message += Environment.NewLine + exception;
            owner.Write(message);
        }
    }
}
