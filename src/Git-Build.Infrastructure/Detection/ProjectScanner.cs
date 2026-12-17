using System.Text.RegularExpressions;
using GitBuild.Core.Models;
using GitBuild.Infrastructure.Paths;
using GitBuild.Infrastructure.Process;

namespace GitBuild.Infrastructure.Detection;

public static partial class ProjectScanner
{
    [GeneratedRegex(@"(?i)^(?:\$\s*)?(?:npm|npx|corepack|yarn|pnpm|bun|dotnet|msbuild|python3?|pip|cargo|go|make|cmake|mvn|gradle|docker|bundle|[.\\/]*gradlew(?:\.bat)?|[.\\/]*mvnw(?:\.cmd)?)\b")]
    private static partial Regex Tool();

    [GeneratedRegex(@"(?i)(?:\b(?:iex|invoke-expression|invoke-webrequest|curl|wget|certutil|rmdir|remove-item|start-process|sudo|regedit|mshta|powershell|pwsh|eval)\b|rm\s+-rf|-(?:enc|encodedcommand)\b|[|&]{1,2}\s*(?:sh|bash|cmd))")]
    private static partial Regex Suspicious();

    public static bool IsSuspicious(string text) => Suspicious().IsMatch(text);

    private static string Group(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".sln" => "solution",
        ".csproj" => "project",
        _ => Path.GetFileName(file).ToLowerInvariant() switch
        {
            "package.json" => "node",
            "pyproject.toml" or "requirements.txt" => "python",
            "build.gradle" or "build.gradle.kts" => "gradle",
            "pom.xml" or "cmakelists.txt" or "cargo.toml" or "go.mod" or "gemfile" or "makefile" or "dockerfile" => Path.GetFileName(file).ToLowerInvariant(),
            _ => ""
        }
    };

    public static ProjectScan Scan(string path, CancellationToken token)
    {
        var root = ProjectFiles.Root(path);
        var files = ProjectFiles.Walk(root, token).Take(25001).ToArray();
        var warnings = new List<string>();
        var notes = new List<string>();
        if (files.Length > 25000) warnings.Add("Scan limited to 25,000 files. Select a smaller folder for full coverage.");
        var manifests = files.Where(f => Group(f) != "").OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .DistinctBy(f => Group(f) is "project" or "solution" ? f : Path.GetDirectoryName(f) + "|" + Group(f), StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var targets = new List<BuildTarget>();
        foreach (var file in manifests)
        {
            token.ThrowIfCancellationRequested();
            var folder = Path.GetDirectoryName(file)!;
            var relative = Path.GetRelativePath(root, file);
            if (Group(file) == "project" && manifests.Any(s => Group(s) == "solution" &&
                ProjectFiles.Inside(Path.GetDirectoryName(s)!, file) &&
                ProjectFiles.Read(s).Replace('/', '\\').Contains("\"" + Path.GetRelativePath(Path.GetDirectoryName(s)!, file).Replace('/', '\\') + "\"", StringComparison.OrdinalIgnoreCase))) continue;
            if (targets.Count >= 80) { warnings.Add("Limited to 80 targets. Select a subfolder for additional projects."); break; }
            var child = manifests.Any(f => f != file && Group(f) == Group(file) &&
                Path.GetDirectoryName(f) != folder && ProjectFiles.Inside(Path.GetDirectoryName(f)!, file));
            var ancillary = relative.Split(Path.DirectorySeparatorChar).Any(part =>
                part.ToLowerInvariant() is "docs" or "doc" or "test" or "tests" or "examples" or "samples" or "installer" or "tools" or "scripts");
            var detection = BuildSystemDetector.Detect(root, [file]);
            if (Group(file) == "node" && IsSuspicious(ProjectFiles.Read(file)))
                warnings.Add($"Review scripts in {relative}: possible shell, download or deletion instructions.");
            targets.Add(new(relative, detection, !ancillary && !child &&
                (detection.Kind is not (BuildSystemKind.Make or BuildSystemKind.Docker) || manifests.Length == 1)));
        }
        // Let native tools resolve internal graphs. Build nested modules and web assets before consumers and packaging.
        var ordered = targets.OrderBy(t => t.Detection.Kind switch
        {
            BuildSystemKind.Docker => 4, BuildSystemKind.Make => 3, BuildSystemKind.Node => 0,
            BuildSystemKind.DotNet or BuildSystemKind.VisualStudioCpp => 2, _ => 1
        }).ThenByDescending(t => t.Manifest.Count(c => c == Path.DirectorySeparatorChar)).ToArray();
        if (ordered.Length > 0 && !ordered.Any(t => t.Recommended)) ordered[0] = ordered[0] with { Recommended = true };
        foreach (var file in files.Where(f => Regex.IsMatch(Path.GetFileName(f), @"(?i)^(readme|build|building|install|contributing)(\.(md|rst|txt))?$")).Take(24))
        {
            if (new FileInfo(file).Length > 512000) continue;
            var number = 0;
            foreach (var line in File.ReadLines(file).Take(3000))
            {
                token.ThrowIfCancellationRequested();
                number++;
                var text = line.Trim().Trim((char)96);
                if (text.Length > 600) continue;
                var source = $"{Path.GetRelativePath(root, file)}:{number}";
                if (IsSuspicious(text) && warnings.Count < 32) warnings.Add($"Review {source}: {CommandSafety.Redact(text)}");
                if (Tool().IsMatch(text) && notes.Count < 50) notes.Add($"{source}   {CommandSafety.Redact(text)}");
            }
        }
        return new(root, ordered, notes.ToArray(), warnings.ToArray());
    }
}
