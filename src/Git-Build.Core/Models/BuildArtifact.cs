namespace GitBuild.Core.Models;

public sealed record BuildArtifact(
    string Path,
    string DisplayName,
    string Category,
    bool IsRunnable,
    long SizeBytes,
    DateTimeOffset LastModified,
    DateTimeOffset Created = default,
    string Sha256 = "");
