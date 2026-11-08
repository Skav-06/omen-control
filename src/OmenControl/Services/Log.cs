using System.IO;

namespace OmenControl.Services;

/// <summary>Small rolling log at %AppData%\OmenControl\log.txt.</summary>
public static class Log
{
    static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OmenControl", "log.txt");
    static readonly object Gate = new();
    static readonly HashSet<string> Once = new();

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                if (File.Exists(Path) && new FileInfo(Path).Length > 512 * 1024) File.Delete(Path);
                File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
            catch { }
        }
    }

    /// <summary>Logs a message only the first time a given key is seen (for errors inside polling loops).</summary>
    public static void WriteOnce(string key, string message)
    {
        lock (Gate) { if (!Once.Add(key)) return; }
        Write(message);
    }
}
