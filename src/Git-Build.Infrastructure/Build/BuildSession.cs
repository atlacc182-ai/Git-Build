using System.Diagnostics;
using System.Text;
using GitBuild.Core.Models;
using GitBuild.Core.Services;
using GitBuild.Infrastructure.Artifacts;
using GitBuild.Infrastructure.Detection;
using GitBuild.Infrastructure.Failures;
using GitBuild.Infrastructure.Logging;
using GitBuild.Infrastructure.Paths;
using GitBuild.Infrastructure.Process;

namespace GitBuild.Infrastructure.Build;

public sealed class BuildSession(BuildJournal journal, IBuildExecutor executor, IDependencyService dependencies)
{
    private static readonly SemaphoreSlim InstallGate = new(1);

    public async Task<BuildRecord> RunAsync(BuildPlan plan, BuildArtifact[] prior,
        Func<string, Task<bool>> approve, Action<BuildEvent> show, CancellationToken token)
    {
        var watch = Stopwatch.StartNew();
        var id = Guid.NewGuid().ToString("N");
        var record = new BuildRecord(DateTimeOffset.Now, plan.Root, plan.SystemName, "Running", 0, 0, "")
        {
            Id = id, OwnerPid = Environment.ProcessId, Profile = plan.Profile,
            Fingerprint = plan.Fingerprint, EnvironmentInfo = new(plan.EnvironmentInfo), Report = plan.Summary
        };
        journal.Save(record);
        using var log = new StreamWriter(journal.LogPath(id)) { AutoFlush = true };
        var output = new SessionOutput(log, show);
        var fixes = new List<string>();
        var commands = new List<string>();
        var result = "Failed";
        var report = "";
        BuildArtifact[] artifacts = [];
        try
        {
            token.ThrowIfCancellationRequested();
            if (plan.Targets.Length == 0 || !plan.Steps.Any(s => s.Enabled))
                throw new InvalidOperationException("No build steps selected.");
            if (plan.Missing.Length > 0)
            {
                var installs = plan.Missing.Where(d => d.InstallCommand != null).ToArray();
                var details = string.Join("\r\n", plan.Missing.Select(d => d.Name + ": " + d.InstallHint));
                if (installs.Length == 0) throw new InvalidOperationException(details);
                var request = details + "\r\n\r\nInstall these tools on this PC and recheck?\r\n" +
                    string.Join("\r\n", installs.Select(d => Describe(d.InstallCommand!)));
                if (!await approve(request)) throw new OperationCanceledException();
                await InstallGate.WaitAsync(token);
                try
                {
                    var pending = await dependencies.FindMissingAsync(installs, token);
                    foreach (var item in pending)
                    {
                        fixes.Add("Install " + item.Name);
                        commands.Add(Describe(item.InstallCommand!));
                        journal.Save(record with { Fixes = fixes.ToArray(), Commands = commands.ToArray() });
                        await dependencies.InstallAsync([item], output, token);
                    }
                }
                finally { InstallGate.Release(); }
                plan = await new BuildPlanner(dependencies).CheckAsync(plan.Root, plan.Targets, plan.Options, plan.Steps, token);
                record = record with { EnvironmentInfo = new(plan.EnvironmentInfo), Fingerprint = plan.Fingerprint, Report = plan.Summary };
                if (plan.Missing.Length > 0) throw new InvalidOperationException(plan.Summary);
            }

            var before = ArtifactLocator.Snapshot(plan.Root, token);
            var retried = false;
            foreach (var step in plan.Steps.Where(s => s.Enabled))
            {
                token.ThrowIfCancellationRequested();
                var command = step.Command;
                var folder = ProjectFiles.Root(command.WorkingDirectory);
                if (!ProjectFiles.Inside(plan.Root, folder)) throw new IOException("Step outside project.");
                var outputPath = Path.Combine(folder, "Git-Build-Artifacts");
                if (Directory.Exists(outputPath))
                {
                    ProjectFiles.Root(outputPath);
                    if (Directory.EnumerateFileSystemEntries(outputPath).Any(path => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
                        throw new IOException("Linked output detected in Git-Build-Artifacts. Choose a clean project folder.");
                }
                if (command.FileName == "go" && command.Arguments.StartsWith("build ") && command.Arguments.Contains(" -o "))
                {
                    var targetFolder = plan.Targets.First(t => t.Detection.Kind == BuildSystemKind.Go &&
                        step.Id.StartsWith(t.Manifest + "|")).Manifest;
                    var dir = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(Path.Combine(plan.Root, targetFolder))!, "Git-Build-Artifacts"));
                    ProjectFiles.Root(dir.FullName);
                }
                output.Reset();
                commands.Add(Describe(command));
                journal.Save(record with { Commands = commands.ToArray(), Fixes = fixes.ToArray() });
                if (await executor.ExecuteAsync([command], output, token) == 0) continue;
                var reason = Explain(output.Text);
                var fix = retried ? null : Repair(command, output.Text);
                if (fix == null || !await approve(reason + "\r\n\r\nApply this fix and retry this step once?\r\n" + Describe(fix)))
                    throw new InvalidOperationException(reason);
                retried = true;
                fixes.Add(Describe(fix));
                commands.Add(Describe(fix));
                journal.Save(record with { Commands = commands.ToArray(), Fixes = fixes.ToArray() });
                output.Reset();
                if (await executor.ExecuteAsync([fix], output, token) != 0) throw new InvalidOperationException("Fix failed. " + Explain(output.Text));
                if (command.FileName == "npm" && command.Arguments.StartsWith("install")) continue;
                commands.Add(Describe(command));
                output.Reset();
                if (await executor.ExecuteAsync([command], output, token) != 0) throw new InvalidOperationException("Retry failed. " + Explain(output.Text));
            }
            artifacts = (await new ArtifactLocator().LocateChangedAsync(plan.Root, before, prior, token,
                message => output.Report(new(DateTimeOffset.Now, message)))).ToArray();
            report = artifacts.Length == 0 ? "Commands succeeded. No new or verified prior artifacts found." :
                string.Join(Environment.NewLine, artifacts.GroupBy(a => a.Category).Select(g => $"{g.Key}: {g.Count()}"));
            result = "Success";
        }
        catch (OperationCanceledException) { result = "Cancelled"; report = "Build cancelled."; }
        catch (Exception ex) { report = string.Join(Environment.NewLine, ex.Message.Split('\n').Select(CommandSafety.Redact)); }
        output.Report(new(DateTimeOffset.Now, result + ": " + report, result == "Failed"));
        record = record with
        {
            Result = result, DurationSeconds = watch.Elapsed.TotalSeconds, Commands = commands.ToArray(),
            Fixes = fixes.ToArray(), Artifacts = artifacts, ArtifactCount = artifacts.Length,
            Report = report + Environment.NewLine + Environment.NewLine + record.Report
        };
        journal.Save(record);
        return record;
    }

    public static string Describe(CommandSpec command) =>
        $"[{command.WorkingDirectory}] {(command.EnableCgo ? "CGO_ENABLED=1 " : "")}{command.FileName} {command.Arguments}";

    private static string Explain(string text)
    {
        var failure = new FailureExplainer().Explain(text);
        return string.Join(Environment.NewLine, failure.LikelyCauses.Concat(failure.SuggestedFixes));
    }

    private static CommandSpec? Repair(CommandSpec command, string text)
    {
        var log = text.ToLowerInvariant();
        if (command.FileName == "npm" && (log.Contains("eresolve") || log.Contains("cannot find module")))
            return new("npm", "install --legacy-peer-deps --no-audit --no-fund", command.WorkingDirectory, "Retry npm packages with legacy peer resolution", true);
        if (command.FileName == "dotnet" && log.Contains("netsdk1045") && log.Contains(".net 9.0"))
            return new("winget", "install --id Microsoft.DotNet.SDK.9 --exact", AppContext.BaseDirectory, "Install .NET 9 SDK", true);
        if (log.Contains("microsoft.cpp.default.props") || log.Contains("gyp err! find vs"))
            return BuildSystemDetector.NeedMsvcBuildTools().InstallCommand;
        if (log.Contains("local.properties") && log.Contains("android") && !File.Exists(Path.Combine(command.WorkingDirectory, "local.properties")))
            return new("powershell", BuildSystemDetector.EnsureAndroidLocalPropertiesCommand(), command.WorkingDirectory, "Create local.properties", true);
        return null;
    }

    private sealed class SessionOutput(StreamWriter writer, Action<BuildEvent> show) : IProgress<BuildEvent>
    {
        private readonly StringBuilder _tail = new();
        public string Text => _tail.ToString();
        public void Reset() => _tail.Clear();
        public void Report(BuildEvent value)
        {
            lock (_tail)
            {
                value = value with { Message = CommandSafety.Redact(value.Message) };
                writer.WriteLine(value);
                _tail.AppendLine(value.Message);
                if (_tail.Length > 64000) _tail.Remove(0, _tail.Length - 64000);
                show(value);
            }
        }
    }
}
