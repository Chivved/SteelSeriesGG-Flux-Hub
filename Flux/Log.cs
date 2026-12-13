using System;
using System.IO;

namespace Flux;

/// <summary>log.txt next to the exe: one timestamped line per event, duplicates skipped, reset past ~500 KB.</summary>
static class Log
{
    static readonly object Gate = new();
    static string? _last;

    public static string FilePath => Path.Combine(AppContext.BaseDirectory, "log.txt");

    public static void Write(string message)
    {
        lock (Gate)
        {
            if (message == _last) return;
            _last = message;
            try
            {
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 500_000) fi.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
            catch { /* logging must never take the hub down */ }
        }
    }
}
