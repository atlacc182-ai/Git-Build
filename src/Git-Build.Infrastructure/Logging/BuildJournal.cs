using System.Text.Json;
using GitBuild.Core.Models;
using GitBuild.Infrastructure.Process;

namespace GitBuild.Infrastructure.Logging;

public sealed class BuildJournal(string directory)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _session = Guid.NewGuid().ToString("N");
    public string LogPath(string id) => Path.Combine(directory, $"run-{Guid.ParseExact(id, "N"):N}.log");

    public void Save(BuildRecord record)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(directory);
            var path = Path.ChangeExtension(LogPath(record.Id), ".json");
            var temp = path + "." + _session + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(record, Json));
            File.Move(temp, path, true);
        }
    }

    public List<BuildRecord> Load()
    {
        lock (_gate)
        {
            Directory.CreateDirectory(directory);
            var entries = new List<BuildRecord>();
            foreach (var path in Directory.EnumerateFiles(directory, "run-*.json"))
            {
                try
                {
                    var record = JsonSerializer.Deserialize<BuildRecord>(File.ReadAllText(path));
                    if (record == null || !Guid.TryParseExact(record.Id, "N", out _)) continue;
                    if (record.Result == "Running" && !IsRunning(record)) record = record with { Result = "Interrupted" };
                    entries.Add(record);
                }
                catch (Exception ex) when (ex is IOException or JsonException) { }
            }
            var legacy = Path.Combine(directory, "build-history.json");
            if (File.Exists(legacy))
            {
                try
                {
                    var old = JsonSerializer.Deserialize<List<BuildRecord>>(File.ReadAllText(legacy)) ?? [];
                    entries.AddRange(old.Select(r => r with { LogPreview = string.Join(Environment.NewLine, r.LogPreview.Split('\n').Select(CommandSafety.Redact)) }));
                }
                catch (Exception ex) when (ex is IOException or JsonException) { }
            }
            return entries.OrderByDescending(e => e.StartedAt).ToList();
        }
    }

    private static bool IsRunning(BuildRecord record)
    {
        try { return System.Diagnostics.Process.GetProcessById(record.OwnerPid).StartTime <= record.StartedAt.LocalDateTime; }
        catch { return false; }
    }

    public static double? Estimate(IEnumerable<BuildRecord> history, string root, BuildOptions options)
    {
        var samples = history.Where(r => r.ProjectFolder.Equals(root, StringComparison.OrdinalIgnoreCase) &&
            r.Result == "Success" && r.Profile?.Options == options).Take(5).ToArray();
        return samples.Length == 0 ? null : samples.Average(r => r.DurationSeconds);
    }

    public async Task ExportAsync(BuildRecord record, string path)
    {
        var log = record.Id != "" && File.Exists(LogPath(record.Id)) ? await File.ReadAllTextAsync(LogPath(record.Id)) : record.LogPreview;
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new { Build = record, Log = log }, Json));
    }
}
