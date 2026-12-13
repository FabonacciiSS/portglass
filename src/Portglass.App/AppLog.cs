using System.Text;

namespace Portglass.App;

/// <summary>
/// Minimal append-only log so a failure can be diagnosed after the fact. Writes to
/// <c>%APPDATA%\Portglass\portglass.log</c>, rotates at ~1 MB, never throws.
/// </summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static string? _path;
    private static bool _failed;

    public static string Path
    {
        get
        {
            if (_path is null)
            {
                string directory = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Portglass");
                Directory.CreateDirectory(directory);
                _path = System.IO.Path.Combine(directory, "portglass.log");
            }

            return _path;
        }
    }

    public static void Info(string message) => Write("INFO ", message);

    public static void Warn(string message) => Write("WARN ", message);

    public static void Error(string context, Exception exception)
        => Write("ERROR", $"{context}: {exception.GetType().Name}: {exception.Message}");

    private static void Write(string level, string message)
    {
        if (_failed)
        {
            return;
        }

        try
        {
            lock (Gate)
            {
                string path = Path;

                var info = new FileInfo(path);
                if (info.Exists && info.Length > 1_000_000)
                {
                    string backup = path + ".1";
                    File.Delete(backup);
                    File.Move(path, backup);
                }

                var line = new StringBuilder()
                    .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                    .Append(' ')
                    .Append(level)
                    .Append(' ')
                    .Append(message)
                    .AppendLine();

                File.AppendAllText(path, line.ToString(), Encoding.UTF8);
            }
        }
        catch
        {
            // Logging must never take the app down.
            _failed = true;
        }
    }
}
