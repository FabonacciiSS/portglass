namespace PortholeWin.Media;

/// <summary>Finds the FFmpeg shared libraries without hard-coded absolute paths.</summary>
public static class FfmpegRuntime
{
    /// <summary>
    /// Resolution order: <c>PORTHOLE_FFMPEG</c> env var, then <c>vendor/ffmpeg/bin</c> walking
    /// up from the executable, then the directory of an <c>ffmpeg.exe</c> on PATH.
    /// </summary>
    public static string? LocateRoot()
    {
        string? env = Environment.GetEnvironmentVariable("PORTHOLE_FFMPEG");
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env))
        {
            return Path.GetFullPath(env);
        }

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "vendor", "ffmpeg", "bin");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        string? path = Environment.GetEnvironmentVariable("PATH");
        if (path != null)
        {
            foreach (string folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (File.Exists(Path.Combine(folder.Trim(), "avcodec-62.dll")))
                {
                    return Path.GetFullPath(folder.Trim());
                }
            }
        }

        return null;
    }
}
