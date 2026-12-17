using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using GitBuild.Core.Models;
using GitBuild.Core.Services;
using GitBuild.Infrastructure.Paths;
using GitBuild.Infrastructure.Process;

namespace GitBuild.Infrastructure.Build;

public sealed class BuildPlanner(IDependencyService dependencies)
{
    public static bool Editable(CommandSpec command) => command.FileName is not ("powershell" or "cmd.exe");

    public static PlannedStep[] Steps(BuildTarget[] targets, BuildOptions options, BuildProfile? previous = null)
    {
        var steps = new List<PlannedStep>();
        foreach (var target in targets)
        foreach (var command in target.Detection.BuildCommands)
        {
            var args = command.Arguments;
            if (options.Configuration == "Debug")
            {
                args = args.Replace("--configuration Release", "--configuration Debug")
                    .Replace("--config Release", "--config Debug").Replace("/p:Configuration=Release", "/p:Configuration=Debug")
                    .Replace("cargo build --release", "cargo build").Replace("cargo run --release", "cargo run");
                if (command.FileName == "go" && args.StartsWith("build ")) args = "build \"-gcflags=all=-N -l\" " + args[6..];
                if (command.FileName == "cmake" && args.StartsWith("-S ")) args += " -DCMAKE_BUILD_TYPE=Debug";
            }
            else if (command.FileName == "cmake" && args.StartsWith("-S ")) args += " -DCMAKE_BUILD_TYPE=Release";

            if (options.Incremental && target.Detection.Kind == BuildSystemKind.Gradle) args = args.Replace("--refresh-dependencies ", "");
            if (!options.Incremental)
            {
                if (command.FileName == "dotnet" && args.StartsWith("build ")) args += " --no-incremental";
                if (command.FileName == "cmake" && args.StartsWith("--build ")) args += " --clean-first";
                if (command.FileName == "make") args += " -B";
                if (command.FileName == "docker") args += " --no-cache";
                if (command.FileName == "mvn" && args.StartsWith("package")) args = "clean " + args;
                if (command.FileName == "go" && args.StartsWith("build ")) args = "build -a " + args[6..];
            }
            var id = $"{target.Manifest}|{command.DisplayName}";
            if (command.FileName == "go") id += "|" + command.WorkingDirectory;
            var original = args;
            if (previous?.Options == options && Editable(command) && previous.Edits.TryGetValue(id, out var saved))
            {
                CommandSafety.ValidateArguments(saved);
                args = saved;
            }
            var enabled = previous?.Options != options || !previous.Skipped.Contains(id);
            var label = command.DisplayName == "Cargo release build" && options.Configuration == "Debug"
                ? "Cargo debug build" : command.DisplayName;
            steps.Add(new(id, command with { Arguments = args, DisplayName = label }, original, enabled));
        }
        return steps.ToArray();
    }

    public async Task<BuildPlan> CheckAsync(string root, BuildTarget[] targets, BuildOptions options, PlannedStep[] steps, CancellationToken token)
    {
        root = ProjectFiles.Root(root);
        var checks = new List<CheckResult>
        {
            new("Build system", targets.Length > 0, "Choose a folder containing a supported build manifest."),
            new("Commands selected", steps.Any(s => s.Enabled), "Enable at least one build command.")
        };
        var env = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["OS"] = Environment.OSVersion.VersionString,
            ["Architecture"] = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString()
        };
        foreach (var variable in new[] { "JAVA_HOME", "ANDROID_HOME", "DOTNET_ROOT", "PATH", "CARGO_HOME", "CC", "CXX", "RUSTUP_TOOLCHAIN" })
            if (Environment.GetEnvironmentVariable(variable) is { } value) env[variable] = Hash(value);
        var inputs = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            token.ThrowIfCancellationRequested();
            var path = Path.Combine(root, target.Manifest);
            var folder = Path.GetDirectoryName(path)!;
            var content = ProjectFiles.Read(path);
            inputs[target.Manifest] = Hash(content);
            foreach (var name in new[] { "global.json", "Directory.Build.props", "packages.lock.json", "package-lock.json", "yarn.lock", "pnpm-lock.yaml", "Cargo.lock", "go.sum", "Gemfile.lock" })
            {
                var file = Path.Combine(folder, name);
                if (File.Exists(file) && new FileInfo(file).Length < 4_000_000)
                    inputs[Path.GetRelativePath(root, file)] = Hash(ProjectFiles.Read(file));
            }
            try
            {
                var valid = !string.IsNullOrWhiteSpace(content) || Path.GetFileName(path) == "requirements.txt";
                if (target.Detection.Kind == BuildSystemKind.Node)
                {
                    using var json = JsonDocument.Parse(content);
                    valid = json.RootElement.ValueKind == JsonValueKind.Object;
                    var build = valid && json.RootElement.TryGetProperty("scripts", out var scripts) &&
                        scripts.ValueKind == JsonValueKind.Object && scripts.TryGetProperty("build", out _);
                    checks.Add(new($"{target.Manifest}: build script", build, "No scripts.build. Review the command; npm --if-present may produce no output."));
                    if (valid && (json.RootElement.TryGetProperty("dependencies", out _) || json.RootElement.TryGetProperty("devDependencies", out _)))
                        checks.Add(new($"{target.Manifest}: local packages", Directory.Exists(Path.Combine(folder, "node_modules")) || File.Exists(Path.Combine(folder, ".pnp.cjs")), "Approve the package restore or install dependencies manually."));
                }
                if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || path.EndsWith("pom.xml", StringComparison.OrdinalIgnoreCase))
                    valid = XDocument.Parse(content).Root != null;
                if (path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
                    valid = content.Contains("Solution File", StringComparison.OrdinalIgnoreCase);
                checks.Add(new($"Manifest: {target.Manifest}", valid, "Check the manifest format and contents."));
            }
            catch (Exception ex) when (ex is JsonException or System.Xml.XmlException)
            {
                checks.Add(new($"Manifest: {target.Manifest}", false, "Fix the invalid JSON or XML before building."));
            }
        }
        var needed = targets.SelectMany(t => t.Detection.RequiredDependencies).DistinctBy(d => d.Executable).ToArray();
        var missing = await dependencies.FindMissingAsync(needed, token).ConfigureAwait(false);
        foreach (var item in needed)
        {
            var present = !missing.Contains(item);
            checks.Add(new(item.Name, present, item.InstallHint));
            var exe = item.Executable.StartsWith("dotnet-sdk-") ? "dotnet" : item.Executable;
            var tool = CommandSafety.Resolve(exe);
            env[exe] = !present ? "missing" : tool == null ? "detected" : VersionOf(tool);
            if (tool != null && exe == "dotnet")
            {
                var installed = await SdksAsync(tool, token).ConfigureAwait(false);
                env[".NET SDKs"] = string.Join(", ", installed);
                var pin = Path.Combine(root, "global.json");
                if (File.Exists(pin))
                {
                    try
                    {
                        using var json = JsonDocument.Parse(ProjectFiles.Read(pin), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                        if (json.RootElement.TryGetProperty("sdk", out var sdk) && sdk.TryGetProperty("version", out var version))
                            checks.Add(new("global.json SDK", installed.Contains(version.GetString()), "Check the pinned version and rollForward policy; the exact SDK is not installed."));
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException)
                    { checks.Add(new("global.json", false, "Fix the SDK configuration.")); }
                }
            }
        }
        foreach (var step in steps.Where(s => s.Enabled))
        {
            var dir = ProjectFiles.Root(step.Command.WorkingDirectory);
            if (!ProjectFiles.Inside(root, dir)) throw new IOException("Working directory escaped the project.");
            if (step.OriginalArguments != step.Command.Arguments)
            {
                if (!Editable(step.Command)) throw new IOException("Internal script cannot be modified.");
                CommandSafety.ValidateArguments(step.Command.Arguments);
            }
        }
        if (targets.Length > 0)
        {
            var free = new DriveInfo(Path.GetPathRoot(root)!).AvailableFreeSpace;
            checks.Add(new("Disk space", free >= 512L * 1024 * 1024, $"Only {free / 1048576} MiB free. Free at least 512 MiB before starting."));
            var memory = GC.GetGCMemoryInfo();
            if (memory.HighMemoryLoadThresholdBytes > 0 && memory.MemoryLoadBytes > 0)
                checks.Add(new("Memory pressure", memory.MemoryLoadBytes < memory.HighMemoryLoadThresholdBytes, "Windows reports high memory pressure. Close applications or build sequentially."));
        }
        var fingerprint = Hash(JsonSerializer.Serialize(new
        {
            options, inputs, env,
            Commands = steps.Where(s => s.Enabled).Select(s => new { s.Command.FileName, s.Command.Arguments, Folder = Path.GetRelativePath(root, s.Command.WorkingDirectory), s.Command.EnableCgo })
        }));
        return new(root, targets, options, steps, checks.ToArray(), missing.ToArray(), env, fingerprint);
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static string VersionOf(string path)
    {
        var version = FileVersionInfo.GetVersionInfo(path).ProductVersion;
        return (version == null ? "file:" + File.GetLastWriteTimeUtc(path).Ticks : CommandSafety.Redact(version)) + " @" + Hash(path)[..12];
    }

    public static async Task<string[]> SdksAsync(string tool, CancellationToken token)
    {
        using var process = System.Diagnostics.Process.Start(new ProcessStartInfo(tool, "--list-sdks")
        {
            UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(tool)!
        })!;
        var output = await process.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false);
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split(' ')[0]).Where(version => Version.TryParse(version.Split('-')[0], out _)).ToArray();
    }
}
