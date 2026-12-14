namespace Ambient;

/// <summary>Appends to log.txt next to the exe. Skips exact repeats of the previous line; past ~500 KB it becomes log.old.txt.</summary>
public static class Log
{
    private static readonly string PathName = Path.Combine(AppContext.BaseDirectory, "log.txt");
    private static readonly object Gate = new();
    private static string _last = "";

    public static void Write(string msg)
    {
        lock (Gate)
        {
            if (msg == _last) return;
            _last = msg;
            try
            {
                if (File.Exists(PathName) && new FileInfo(PathName).Length > 512_000)
                    File.Move(PathName, Path.Combine(AppContext.BaseDirectory, "log.old.txt"), overwrite: true);   // keep the last stretch of history
                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg}{Environment.NewLine}");
            }
            catch { /* logging must never take the app down */ }
        }
    }
}
