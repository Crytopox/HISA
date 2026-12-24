namespace Hisa.Logs;

public sealed class LogReadFailedEventArgs(string path, Exception exception) : EventArgs
{
    /// <summary>The log file, or its folder when that could not be listed or watched.</summary>
    public string Path { get; } = path;
    public Exception Exception { get; } = exception;
}
