using System.Diagnostics;
using System.Text;
using Hisa.App.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Hisa.App;

public interface IAppLogFileService
{
    string LogsDirectoryPath { get; }
    Task<string> ExportSnapshotAsync(IReadOnlyList<AppLogEntry> entries, CancellationToken cancellationToken = default);
    void OpenLogsFolder();
}

public sealed class AppLogFileService : IAppLogFileService, IDisposable
{
    private readonly object _sync = new();
    private readonly AppLogStore _store;
    private readonly string _logsDirectory;
    private readonly LogLevel _persistedFileLogLevel;
    private StreamWriter? _dayWriter;
    private StreamWriter? _latestWriter;
    private string? _currentDay;
    private bool _disposed;

    public AppLogFileService(AppLogStore store, IConfiguration configuration)
    {
        _store = store;
        _logsDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hisa", "logs");
        _persistedFileLogLevel = ResolvePersistedFileLogLevel(configuration);
        Directory.CreateDirectory(_logsDirectory);
        _store.EntryAdded += OnEntryAdded;
    }

    public string LogsDirectoryPath => _logsDirectory;

    public async Task<string> ExportSnapshotAsync(IReadOnlyList<AppLogEntry> entries, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_logsDirectory);
        var fileName = $"hisa-debug-export-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.log";
        var path = Path.Combine(_logsDirectory, fileName);
        var sb = new StringBuilder(entries.Count * 80);
        foreach (var e in entries)
        {
            sb.Append(FormatLine(e));
            sb.AppendLine();
        }

        await File.WriteAllTextAsync(path, sb.ToString(), cancellationToken);
        return path;
    }

    public void OpenLogsFolder()
    {
        Directory.CreateDirectory(_logsDirectory);
        Process.Start(new ProcessStartInfo
        {
            FileName = _logsDirectory,
            UseShellExecute = true
        });
    }

    private void OnEntryAdded(object? sender, AppLogEntry entry)
    {
        if (entry.Level < _persistedFileLogLevel)
        {
            return;
        }

        try
        {
            var line = FormatLine(entry);
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                EnsureWriters();
                _dayWriter!.WriteLine(line);
                _dayWriter.Flush();
                _latestWriter!.WriteLine(line);
                _latestWriter.Flush();
            }
        }
        catch
        {
            // Never throw from log sink. Reopen on the next entry.
            lock (_sync)
            {
                CloseWriters();
            }
        }
    }

    private void EnsureWriters()
    {
        var day = DateTimeOffset.Now.ToString("yyyyMMdd");
        if (_dayWriter is not null && _latestWriter is not null && day == _currentDay)
        {
            return;
        }

        CloseWriters();
        Directory.CreateDirectory(_logsDirectory);
        _dayWriter = OpenAppend(Path.Combine(_logsDirectory, $"hisa-{day}.log"));
        _latestWriter = OpenAppend(Path.Combine(_logsDirectory, "hisa-latest.log"));
        _currentDay = day;
    }

    private static StreamWriter OpenAppend(string path)
    {
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        // Match File.AppendAllText(..., Encoding.UTF8): BOM only on a new, empty file.
        return new StreamWriter(stream, stream.Length == 0 ? new UTF8Encoding(true) : new UTF8Encoding(false))
        {
            NewLine = Environment.NewLine
        };
    }

    private void CloseWriters()
    {
        try { _dayWriter?.Dispose(); } catch { }
        try { _latestWriter?.Dispose(); } catch { }
        _dayWriter = null;
        _latestWriter = null;
        _currentDay = null;
    }

    private static string FormatLine(AppLogEntry e)
    {
        var ex = string.IsNullOrWhiteSpace(e.Exception) ? string.Empty : $" | {e.Exception}";
        return $"{e.TimestampUtc:O} [{e.Level}] [{e.SourceTag}] {e.Category}: {e.Message}{ex}";
    }

    public void Dispose()
    {
        _store.EntryAdded -= OnEntryAdded;
        lock (_sync)
        {
            _disposed = true;
            CloseWriters();
        }
    }

    private static LogLevel ResolvePersistedFileLogLevel(IConfiguration configuration)
    {
        var configured = configuration["Hisa:Diagnostics:PersistedFileLogLevel"];
        if (!string.IsNullOrWhiteSpace(configured) && Enum.TryParse<LogLevel>(configured, true, out var parsed))
        {
            return parsed < LogLevel.Warning ? LogLevel.Warning : parsed;
        }

        return LogLevel.Warning;
    }
}
