using System.Reflection;

namespace Portglass.Core;

/// <summary>
/// Ships adb, scrcpy-server and the FFmpeg DLLs inside the executable and unpacks them on
/// first run, so a released build is a single file instead of a folder the user has to keep
/// together.
/// </summary>
/// <remarks>
/// In a development tree the same files sit in <c>vendor/</c>, which is checked first; the
/// embedded copy only matters for the published single-file build. Extraction goes to
/// <c>%LOCALAPPDATA%\Portglass\runtime</c> and is stamped with a version so an upgrade
/// replaces stale binaries.
/// </remarks>
public static class RuntimeAssets
{
    private const string RuntimeVersion = "1";
    private const string ResourcePrefix = "vendor/";

    private static readonly object Gate = new();
    private static string? _root;

    /// <summary>True when this build carries the runtime binaries inside the assembly.</summary>
    public static bool IsBundled { get; } = Assembly.GetExecutingAssembly()
        .GetManifestResourceNames()
        .Any(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal));

    public static string Root
    {
        get
        {
            lock (Gate)
            {
                return _root ??= EnsureExtracted();
            }
        }
    }

    /// <summary>Extracts the bundled assets. Safe to call from a background thread.</summary>
    public static void EnsureReady() => _ = Root;

    /// <summary>
    /// Resolves a vendor-relative path: the dev tree first, then the extracted runtime.
    /// Returns null when neither exists.
    /// </summary>
    public static string? Find(string relativePath)
    {
        string normalised = relativePath.Replace('\\', '/');

        foreach (string? candidate in EnumerateDevCandidates(normalised))
        {
            if (candidate is not null && (File.Exists(candidate) || Directory.Exists(candidate)))
            {
                return candidate;
            }
        }

        if (!IsBundled)
        {
            return null;
        }

        string extracted = Path.Combine(Root, normalised.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(extracted) || Directory.Exists(extracted) ? extracted : null;
    }

    private static IEnumerable<string?> EnumerateDevCandidates(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            yield return Path.Combine(dir.FullName, "vendor", relativePath.Replace('/', Path.DirectorySeparatorChar));
            dir = dir.Parent;
        }

        yield return null;
    }

    private static string EnsureExtracted()
    {
        string directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Portglass",
            "runtime");

        Assembly assembly = Assembly.GetExecutingAssembly();
        string[] resources = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        if (resources.Length == 0)
        {
            Directory.CreateDirectory(directory);
            return directory;
        }

        string stamp = RuntimeVersion + ":" + assembly.ManifestModule.ModuleVersionId;

        string marker = Path.Combine(directory, "stamp.txt");
        if (File.Exists(marker) &&
            Directory.Exists(directory) &&
            File.ReadAllText(marker).Trim() == stamp)
        {
            return directory;
        }

        Directory.CreateDirectory(directory);

        foreach (string resource in resources)
        {
            string relative = resource[ResourcePrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
            string target = Path.Combine(directory, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            using Stream? source = assembly.GetManifestResourceStream(resource);
            if (source is null)
            {
                continue;
            }

            using var destination = File.Create(target);
            source.CopyTo(destination);
        }

        File.WriteAllText(marker, stamp);
        return directory;
    }
}
