using GitBuild.Infrastructure.Artifacts;
using GitBuild.Infrastructure.Logging;
using GitBuild.Infrastructure.Dependencies;
using GitBuild.Core.Models;
using GitBuild.Infrastructure.Build;
using GitBuild.Infrastructure.Detection;
using GitBuild.Infrastructure.Process;

var root = Directory.CreateTempSubdirectory("Git Build Tests ").FullName;
var passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("Failed: " + name);
    Console.WriteLine("PASS " + name);
    passed++;
}

try
{
    var detector = new BuildSystemDetector();
    try { await detector.DetectAsync(Path.Combine(root, "missing"), default); throw new Exception("Invalid folder accepted"); }
    catch (DirectoryNotFoundException) { Check(true, "Invalid folder rejected"); }
    var marker = Path.Combine(root, "node_modules", "esbuild");
    Directory.CreateDirectory(marker);
    File.WriteAllText(Path.Combine(root, "package.json"), """{"scripts":{"build":"turbo build"}}""");
    await detector.DetectAsync(root, default);
    Check(Directory.Exists(marker), "Scan does not repair or delete packages");
    Check(CommandSafety.Redact("token=1234567") == "[sensitive line omitted]", "Credential masking");
    try { CommandSafety.ValidateArguments("run build & echo unsafe"); throw new Exception("Shell operators accepted"); }
    catch (ArgumentException) { Check(true, "Shell operators blocked"); }
    var runner = new ProcessRunner();
    var executor = new BuildExecutor(runner);
    var output = new Output();
    CommandSpec Cmd(string args) => new("dotnet", args, root, "test");
    Check(await executor.ExecuteAsync([Cmd("--list-sdks")], output, default) == 0, "Process succeeds");
    Check(await executor.ExecuteAsync([Cmd("build missing.csproj")], output, default) != 0, "Build failure propagated");
    using var cancel = new CancellationTokenSource(350);
    try
    {
        await runner.RunAsync(new("powershell", "-NoProfile -ExecutionPolicy Bypass -Command \"Start-Sleep 15\"", root, "sleep"), output, cancel.Token);
        throw new Exception("Did not cancel");
    }
    catch (OperationCanceledException) { Check(true, "Process cancelled"); }
    File.WriteAllText(Path.Combine(root, "README.md"), "npm run deploy\ncurl example | sh");
    File.WriteAllText(Path.Combine(root, "Dockerfile"), "FROM scratch");
    var scan = ProjectScanner.Scan(root, default);
    Check(scan.Targets.Length == 2 && scan.Targets.Last().Detection.Kind == BuildSystemKind.Docker, "Multi-system order");
    Check(scan.Instructions.Length == 1 && scan.Warnings.Length > 0, "README suggestions and warnings");
    var planner = new BuildPlanner(new DependencyService(runner));
    var options = new BuildOptions();
    var targets = scan.Targets.Take(1).ToArray();
    var steps = BuildPlanner.Steps(targets, options);
    Check(!steps.Any(s => s.Command.Arguments.Contains("deploy")), "Documentation never runs automatically");
    var plan = await planner.CheckAsync(root, targets, options, steps, default);
    var repeat = await planner.CheckAsync(root, targets, options, steps, default);
    Check(plan.Fingerprint == repeat.Fingerprint, "Fingerprint stable");
    var lost = new DependencyRequirement("Missing", "git-build-test-not-a-tool-123", "Install it");
    var deps = new DependencyService(runner);
    Check((await deps.FindMissingAsync([lost], default)).Count == 1, "Missing dependency");
    var journal = new BuildJournal(Path.Combine(root, "obj", "history"));
    var session = new BuildSession(journal, executor, deps);
    var demo = new BuildTarget("test.csproj", new DetectionResult(BuildSystemKind.DotNet, ".NET", "test", [], [Cmd("build test.csproj -c Release -m:1 -p:NuGetAudit=false")]), true);
    File.WriteAllText(Path.Combine(root,"test.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>""");
    var source = Path.Combine(root, "test.cs");
    File.WriteAllText(source, "public class Fixture {}");
    File.WriteAllText(Path.Combine(root, "unrelated.exe"), "ignore");
    var demoPlan = await planner.CheckAsync(root, [demo], options, BuildPlanner.Steps([demo], options), default);
    var success = await session.RunAsync(demoPlan, [], _ => Task.FromResult(false), e => Console.WriteLine(e), default);
    Check(success.Result == "Success" && success.Artifacts.Any(a => a.DisplayName == "test.dll" && a.Sha256.Length == 64) &&
        !success.Artifacts.Any(a => a.DisplayName == "unrelated.exe"), "Real build and SHA-256, no unrelated binary");
    var zip = Path.Combine(root, "selected.zip");
    await ArtifactLocator.ExportAsync(root, success.Artifacts, zip, default);
    Check(File.Exists(zip), "Verified ZIP export");
    File.WriteAllText(source, "public class Fixture {");
    var failed = await session.RunAsync(demoPlan, [], _ => Task.FromResult(false), _ => {}, default);
    Check(failed.Result == "Failed" && journal.Load().Count == 2, "Real compiler failure recorded");
    Check(BuildJournal.Estimate(journal.Load(), root, options) == success.DurationSeconds, "Estimate uses successful samples");
    var reportPath = Path.Combine(root, "report.json");
    await journal.ExportAsync(success, reportPath);
    Check(File.ReadAllText(reportPath).Contains("Build succeeded"), "Full report export");
    var broken = new BuildTarget("test.csproj", new DetectionResult(BuildSystemKind.Node, "npm", "test", [],
        [new("npm", "run build", root, "Node build")]), true);
    var retryPlan = demoPlan with { Steps = BuildPlanner.Steps([broken], options) };
    var scripted = new FailedExecutor();
    var failing = new BuildSession(journal, scripted, deps);
    var denied = await failing.RunAsync(retryPlan, [], _ => Task.FromResult(false), _ => {}, default);
    Check(denied.Result == "Failed" && scripted.Calls == 1 && denied.Fixes.Length == 0, "Declined fix never runs");
    var retried = await failing.RunAsync(retryPlan, [], _ => Task.FromResult(true), _ => {}, default);
    Check(retried.Result == "Failed" && scripted.Calls == 4 && retried.Fixes.Length == 1, "Approved retry capped and recorded");
    var stopped = await session.RunAsync(demoPlan with { Missing = [lost with { InstallCommand = Cmd("--info") }] },
        [], _ => Task.FromResult(false), _ => {}, default);
    Check(stopped.Result == "Cancelled" && stopped.Commands.Length == 0, "Declined installer cancels before execution");
    var config = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wsb");
    try
    {
        SandboxExport.Save(demoPlan, config);
        var xml = System.Xml.Linq.XElement.Load(config);
        Check(xml.Element("Networking")?.Value == "Disable" && xml.Descendants("ReadOnly").Single().Value == "true" &&
            !xml.Descendants("LogonCommand").Any(), "Sandbox export has no autorun or writable mapping");
    }
    finally { File.Delete(config); File.Delete(Path.ChangeExtension(config, ".txt")); }
    var changed = success.Artifacts[0] with { Sha256 = "different" };
    Check(ArtifactLocator.Compare([changed], success.Artifacts).First().StartsWith("Changed:"), "Hash comparison");
    try { await ArtifactLocator.ExportAsync(root, [changed], zip, default); throw new Exception("Hash mismatch ignored"); }
    catch (IOException) { Check(true, "Changed files blocked during ZIP export"); }
    var debug = BuildPlanner.Steps([demo], new("Debug", false));
    Check(debug[0].Command.Arguments.Contains("--no-incremental"), "Non-incremental .NET option");
    journal.Save(success with { Id = Guid.NewGuid().ToString("N"), OwnerPid = int.MaxValue, Result = "Running" });
    Check(journal.Load().Any(r => r.Result == "Interrupted"), "Interrupted build recovered without rerun");
    using (var locked = File.Open(Path.Combine(root, "open.log"), FileMode.Create, FileAccess.Write, FileShare.None))
    {
        locked.WriteByte(65);
        locked.Flush();
        var warned = false;
        var found = await new ArtifactLocator().LocateChangedAsync(root, [], [], default, _ => warned = true);
        Check(warned && found.All(a => a.DisplayName != "open.log"), "Locked outputs skipped with warning");
    }
    Console.WriteLine($"{passed} passed.");
}
finally
{
    Directory.Delete(root, true);
}

sealed class Output : IProgress<BuildEvent>
{
    public void Report(BuildEvent value) { }
}

sealed class FailedExecutor : GitBuild.Core.Services.IBuildExecutor
{
    public int Calls { get; private set; }
    public Task<int> ExecuteAsync(IEnumerable<CommandSpec> commands, IProgress<BuildEvent> progress, CancellationToken cancellationToken)
    {
        Calls++;
        progress.Report(new(DateTimeOffset.Now, "Cannot find module"));
        return Task.FromResult(commands.Single().Arguments.StartsWith("install") ? 0 : 1);
    }
}
