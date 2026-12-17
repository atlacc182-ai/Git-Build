using System.Text.RegularExpressions;

namespace GitBuild.Infrastructure.Process;

public static partial class CommandSafety
{
    [GeneratedRegex(@"(?i)(?:(?:authorization|bearer|password|passwd|secret|token|api[-_]?key|credential|private[-_]?key|connectionstring|signature|sig|access[-_]?key|_auth)\b[""']*\s*[:= ]+\s*.+|(?:https?|ssh)://[^/\s]+@|(?:gh[pousr]_|github_pat_|AKIA|sk-|npm_)[\w-]{12,}|-----BEGIN .*PRIVATE KEY-----)", RegexOptions.NonBacktracking)]
    private static partial Regex Sensitive();

    public static string Redact(string line) => Sensitive().IsMatch(line) ? "[sensitive line omitted]" : line;

    public static string? Resolve(string name)
    {
        if (Path.IsPathFullyQualified(name)) return File.Exists(name) ? name : null;
        if (Path.GetFileName(name) != name || string.IsNullOrWhiteSpace(name)) return null;
        if (OperatingSystem.IsWindows() && name is "powershell" or "powershell.exe" or "cmd.exe")
            return Path.Combine(Environment.SystemDirectory, name == "cmd.exe" ? "cmd.exe" : @"WindowsPowerShell\v1.0\powershell.exe");
        var extensions = OperatingSystem.IsWindows() && !Path.HasExtension(name) ? new[] { ".exe", ".cmd", ".bat" } : [""];
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var dir = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir) || dir.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            foreach (var ext in extensions)
            {
                var file = Path.Combine(dir, name + ext);
                if (File.Exists(file)) return file;
            }
        }
        return null;
    }

    public static void ValidateArguments(string args)
    {
        if (args.Length > 8192 || args.Any(char.IsControl) || args.Count(c => c == '"') % 2 != 0 ||
            args.IndexOfAny(['&', '|', '<', '>', '^', '%', '!', '\u0060', ';']) >= 0 ||
            Redact(args) != args)
            throw new ArgumentException("Use plain arguments without shell operators, credentials or unbalanced quotes.");
    }
}
