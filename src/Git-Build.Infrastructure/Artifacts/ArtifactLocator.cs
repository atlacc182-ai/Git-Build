using System.IO.Compression;
using System.Security.Cryptography;
using GitBuild.Infrastructure.Paths;
using GitBuild.Core.Models;
using GitBuild.Core.Services;

namespace GitBuild.Infrastructure.Artifacts;

public sealed class ArtifactLocator : IArtifactLocator
{
    private static readonly string[] ArtifactExtensions =
    [
        ".exe", ".dll", ".msi", ".zip", ".tar", ".gz", ".jar", ".war", ".nupkg",
        ".apk", ".aab", ".ipa", ".deb", ".rpm", ".appimage", ".dmg", ".cmd", ".bat", ".ps1",
        ".log", ".html", ".gem", ".pyd", ".rlib", ".whl", ".lib", ".so", ".dylib", ".a", ".ear"
    ];

    public static Dictionary<string, (long, long)> Snapshot(string root, CancellationToken token)
    {
        var result = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in ProjectFiles.Walk(ProjectFiles.Root(root), token, outputs: true))
        {
            var info = new FileInfo(path);
            if (info.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase) && info.Name.StartsWith("run-") &&
                Guid.TryParseExact(Path.GetFileNameWithoutExtension(info.Name)[4..], "N", out _)) continue;
            if (ArtifactExtensions.Contains(info.Extension, StringComparer.OrdinalIgnoreCase) && info.Exists && info.Length > 0)
                result[path] = (info.Length, info.LastWriteTimeUtc.Ticks);
        }
        return result;
    }

    public Task<IReadOnlyList<BuildArtifact>> LocateAsync(string repositoryPath, CancellationToken cancellationToken) =>
        LocateChangedAsync(repositoryPath, [], [], cancellationToken);

    public async Task<IReadOnlyList<BuildArtifact>> LocateChangedAsync(string root, Dictionary<string, (long, long)> before,
        BuildArtifact[] prior, CancellationToken token, Action<string>? warning = null)
    {
        var known = prior.ToDictionary(a => a.Path, StringComparer.OrdinalIgnoreCase);
        var files = Snapshot(root, token).Where(pair => !before.TryGetValue(pair.Key, out var stamp) || stamp != pair.Value || known.ContainsKey(pair.Key))
            .OrderBy(p => ArtifactPriority(p.Key)).ThenByDescending(p => p.Value.Item2);
        var result = new List<BuildArtifact>();
        foreach (var pair in files)
        {
            token.ThrowIfCancellationRequested();
            var info = new FileInfo(pair.Key);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            try
            {
                await using var stream = info.OpenRead();
                var digest = Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false));
                if (before.TryGetValue(pair.Key, out var stamp) && stamp == pair.Value && known[pair.Key].Sha256 != digest) continue;
                result.Add(new(info.FullName, info.Name, ArtifactCategory(info.FullName), IsRunnable(info.FullName), info.Length,
                    info.LastWriteTime, info.CreationTime, digest));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warning?.Invoke($"Warning: skipped unreadable artifact {info.Name}: {ex.Message}");
            }
        }
        return result;
    }

    public static IEnumerable<string> Compare(BuildArtifact[] current, BuildArtifact[] previous)
    {
        var old = previous.ToDictionary(a => a.Path, StringComparer.OrdinalIgnoreCase);
        foreach (var item in current)
        {
            if (!old.Remove(item.Path, out var last)) yield return "Added: " + item.Path;
            else if (item.Sha256 != last.Sha256) yield return "Changed: " + item.Path;
        }
        foreach (var item in old.Values) yield return "Removed: " + item.Path;
    }

    public static async Task ExportAsync(string root, BuildArtifact[] files, string destination, CancellationToken token)
    {
        root = ProjectFiles.Root(root);
        if (files.Length == 0 || files.Any(f => string.Equals(f.Path, destination, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose artifacts and a different output file.");
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            foreach (var file in files)
            {
                if (!ProjectFiles.Inside(root, file.Path) || File.GetAttributes(file.Path).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Cannot export files outside the project or links.");
                ProjectFiles.Root(Path.GetDirectoryName(file.Path)!);
                await using var input = File.OpenRead(file.Path);
                if (Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != file.Sha256)
                    throw new IOException(file.DisplayName + " changed after the build. Rebuild before exporting.");
                input.Position = 0;
                var entry = zip.CreateEntry(Path.GetRelativePath(root, file.Path).Replace('\\', '/'));
                await using var output = entry.Open();
                await input.CopyToAsync(output, token);
            }
            File.Move(temp, destination, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static int ArtifactPriority(string path) =>
        ArtifactCategory(path) switch
        {
            "Executable" => 0,
            "Installer" => 1,
            "Android package" => 2,
            "Web bundle" => 3,
            "Archive" => 4,
            "Script" => 5,
            "Library" => 6,
            _ => 9
        };

    private static string ArtifactCategory(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var lowerPath = path.ToLowerInvariant();

        if (extension is ".exe") return Path.GetFileName(lowerPath).Contains("setup") ? "Installer" : "Executable";
        if (extension is ".log") return "Log";
        if (extension is ".html") return "Web bundle";
        if (extension is ".gem" or ".whl" or ".ipa") return "Package";
        if (extension is ".msi") return "Installer";
        if (extension is ".apk" or ".aab") return "Android package";
        if (extension is ".zip" or ".tar" or ".gz" or ".dmg" or ".deb" or ".rpm" or ".appimage") return "Archive";
        if (extension is ".cmd" or ".bat" or ".ps1") return "Script";
        if (extension is ".dll" or ".pyd" or ".rlib" or ".lib" or ".so" or ".dylib" or ".a") return "Library";
        if (extension is ".jar" or ".war" or ".ear") return "Java package";
        if (extension is ".nupkg") return "NuGet package";
        if (lowerPath.Contains($"{Path.DirectorySeparatorChar}dist{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
            lowerPath.Contains($"{Path.DirectorySeparatorChar}build{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) ||
            lowerPath.Contains($"{Path.DirectorySeparatorChar}public{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
        {
            return "Web bundle";
        }

        return "Artifact";
    }

    private static bool IsRunnable(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension is ".exe" or ".msi" or ".cmd" or ".bat";
    }
}
