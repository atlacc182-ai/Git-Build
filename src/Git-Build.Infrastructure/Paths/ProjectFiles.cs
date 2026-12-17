namespace GitBuild.Infrastructure.Paths;

public static class ProjectFiles
{
    private static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", ".gradle", ".yarn", ".venv", "venv", "__pycache__",
        "node_modules", "vendor", "obj", ".nuget", ".next", ".cache"
    };

    public static string Root(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new DirectoryNotFoundException("Choose an existing local project folder.");
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (root.StartsWith(@"\\") || root == Path.GetPathRoot(root))
            throw new IOException("Choose a local project, not a share or drive root.");
        for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Choose the real folder, not a symbolic link or junction.");
        return root;
    }

    public static bool Inside(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar);
    }

    public static IEnumerable<string> Walk(string root, CancellationToken token, bool outputs = false)
    {
        var pending = new Queue<string>();
        pending.Enqueue(root);
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        while (pending.TryDequeue(out var dir))
        {
            token.ThrowIfCancellationRequested();
            foreach (var file in Directory.EnumerateFiles(dir, "*", options))
            {
                token.ThrowIfCancellationRequested();
                yield return file;
            }
            foreach (var subdir in Directory.EnumerateDirectories(dir, "*", options))
            {
                var name = Path.GetFileName(subdir);
                if (Ignored.Contains(name)) continue;
                if (!outputs && name.ToLowerInvariant() is "bin" or "target" or "dist" or "out" or "build" or "git-build-artifacts") continue;
                pending.Enqueue(subdir);
            }
        }
    }

    public static string Read(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length > 4_000_000)
            throw new InvalidDataException($"Missing, linked or oversized manifest: {info.Name}");
        return File.ReadAllText(path);
    }
}
