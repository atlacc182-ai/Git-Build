using System.Diagnostics;
using GitBuild.Core.Models;

namespace GitBuild.Infrastructure.Process;

public sealed class ProcessRunner
{
    public async Task<int> RunAsync(CommandSpec command, IProgress<BuildEvent> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(new BuildEvent(DateTimeOffset.Now, $"> {command.DisplayName}: {FormatCommandForLog(command)}"));
        try
        {
            using var process = new System.Diagnostics.Process { StartInfo = CreateStartInfo(command) };
            process.Start();
            using var registration = cancellationToken.Register(() =>
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Exception ex) { progress.Report(new(DateTimeOffset.Now, "Could not stop all child processes: " + ex.Message, true)); }
            });
            async Task Pump(StreamReader reader)
            {
                while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
                {
                    var error = line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
                        line.Contains("fatal:", StringComparison.OrdinalIgnoreCase) || line.StartsWith("FAILURE:");
                    progress.Report(new(DateTimeOffset.Now, CommandSafety.Redact(line), error));
                }
            }

            await Task.WhenAll(Pump(process.StandardOutput), Pump(process.StandardError),
                process.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            progress.Report(new(DateTimeOffset.Now, $"Command exited with code {process.ExitCode}.", process.ExitCode != 0));
            return process.ExitCode;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            progress.Report(new(DateTimeOffset.Now, CommandSafety.Redact($"Cannot run {command.FileName}: {ex.Message}"), true));
            return -1;
        }
    }

    private static ProcessStartInfo CreateStartInfo(CommandSpec command)
    {
        var tool = CommandSafety.Resolve(command.FileName) ?? throw new FileNotFoundException($"{command.FileName} not found on PATH.");
        var info = new ProcessStartInfo(tool, command.Arguments)
        {
            WorkingDirectory = command.WorkingDirectory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true
        };
        if (command.EnableCgo) info.Environment["CGO_ENABLED"] = "1";
        if (OperatingSystem.IsWindows() && Path.GetExtension(tool).ToLowerInvariant() is ".bat" or ".cmd")
        {
            CommandSafety.ValidateArguments(command.Arguments);
            if (tool.IndexOfAny(['%', '!', '"', '\r', '\n']) >= 0) throw new ArgumentException("Unsafe batch file path.");
            info.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            info.Arguments = $"/d /v:off /s /c \"\"{tool}\" {command.Arguments}\"";
        }
        else if (IsPowerShell(tool))
        {
            const string prefix = "-NoProfile -ExecutionPolicy Bypass -Command \"";
            if (!command.Arguments.StartsWith(prefix, StringComparison.Ordinal) || !command.Arguments.EndsWith('"'))
                throw new InvalidDataException("Unsupported PowerShell task.");
            info.Arguments = "";
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-Command", command.Arguments[prefix.Length..^1] })
                info.ArgumentList.Add(arg);
        }
        return info;
    }

    private static bool IsPowerShell(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        return name.Equals("powershell", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("pwsh", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatCommandForLog(CommandSpec command)
    {
        if (IsPowerShell(command.FileName) && command.Arguments.Contains("-Command", StringComparison.OrdinalIgnoreCase))
        {
            return "PowerShell task";
        }

        var text = string.IsNullOrWhiteSpace(command.Arguments)
            ? command.FileName
            : $"{command.FileName} {command.Arguments}";

        return CommandSafety.Redact(text);
    }
}
