namespace Prism;

/// <summary>Appends to log.txt next to the exe. Skips exact repeats of the previous line and resets past ~500 KB.</summary>
public static class Log
{
    private static readonly string PathName = Path.Combine(AppContext.BaseDirectory, "log.txt");
    private static readonly object Gate = new();
    private static string _last = "";

    /// <summary>False for helper runs (--preview), so only the real app writes log.txt.</summary>
    public static bool Enabled { get; set; } = true;

    public static void Write(string msg)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            if (msg == _last) return;
            _last = msg;
            try
            {
                if (File.Exists(PathName) && new FileInfo(PathName).Length > 512_000) File.Delete(PathName);
                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}");
            }
            catch { /* logging must never take the app down */ }
        }
    }
}
