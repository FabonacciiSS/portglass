namespace Portglass.Adb;

/// <summary>A file on the phone, newest first, as offered by the "pull a file" picker.</summary>
public sealed record RecentFile(string Path, long SizeBytes, DateTimeOffset Modified)
{
    public string Name => System.IO.Path.GetFileName(Path);
}
