namespace GitBuild.Core.Models;

public sealed record BuildTarget(string Manifest, DetectionResult Detection, bool Recommended);
public sealed record ProjectScan(string Root, BuildTarget[] Targets, string[] Instructions, string[] Warnings);
public sealed record BuildOptions(string Configuration = "Release", bool Incremental = true);
public sealed record CheckResult(string Name, bool Passed, string Advice);
public sealed record PlannedStep(string Id, CommandSpec Command, string OriginalArguments, bool Enabled = true);
public sealed record BuildProfile(BuildOptions Options, string[] Manifests, Dictionary<string, string> Edits, string[] Skipped);
public sealed record BuildPlan(string Root, BuildTarget[] Targets, BuildOptions Options, PlannedStep[] Steps,
    CheckResult[] Checks, DependencyRequirement[] Missing, SortedDictionary<string, string> EnvironmentInfo, string Fingerprint)
{
    public int Readiness => Checks.Length == 0 ? 0 : (int)Math.Round(100.0 * Checks.Count(c => c.Passed) / Checks.Length);
    public string SystemName => string.Join(", ", Targets.Select(t => t.Detection.DisplayName).Distinct());
    public BuildProfile Profile => new(Options, Targets.Select(t => t.Manifest).ToArray(),
        Steps.Where(s => s.Command.Arguments != s.OriginalArguments).ToDictionary(s => s.Id, s => s.Command.Arguments),
        Steps.Where(s => !s.Enabled).Select(s => s.Id).ToArray());
    public string Summary => $"Readiness {Readiness}/100   |   {Checks.Count(c => c.Passed)} of {Checks.Length} checks passed" +
        Environment.NewLine + string.Join(Environment.NewLine, Checks.Select(c => c.Passed ? $"OK   {c.Name}" : $"CHECK   {c.Name}: {c.Advice}"));
}

public sealed record BuildRecord(DateTimeOffset StartedAt, string ProjectFolder, string BuildSystem,
    string Result, double DurationSeconds, int ArtifactCount, string LogPreview)
{
    public string Id { get; init; } = "";
    public int OwnerPid { get; init; }
    public string Fingerprint { get; init; } = "";
    public BuildProfile? Profile { get; init; }
    public Dictionary<string, string> EnvironmentInfo { get; init; } = [];
    public string[] Commands { get; init; } = [];
    public string[] Fixes { get; init; } = [];
    public BuildArtifact[] Artifacts { get; init; } = [];
    public string Report { get; init; } = "";
}
