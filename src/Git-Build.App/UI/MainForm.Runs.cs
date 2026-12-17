using System.Collections.Concurrent;
using GitBuild.Core.Models;
using GitBuild.Infrastructure.Artifacts;
using GitBuild.Infrastructure.Build;
using GitBuild.Infrastructure.Logging;
using GitBuild.Infrastructure.Paths;

namespace GitBuild.App.UI;

public sealed partial class MainForm
{
    private readonly List<string> _lines = [];
    private readonly ConcurrentQueue<string> _pending = new();
    private readonly SemaphoreSlim _approval = new(1);
    private readonly System.Windows.Forms.Timer _flush = new() { Interval = 100 };

    private void AddProject(string folder)
    {
        if (_cancellation != null) return;
        if (!Directory.Exists(folder)) { MessageBox.Show(this, "Choose a project first."); return; }
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (_queue.Rows.Cast<DataGridViewRow>().Any(row => string.Equals((string)row.Cells[0].Value, folder, StringComparison.OrdinalIgnoreCase))) return;
        _queue.Rows.Add(folder, "Pending");
        Navigate("Queue");
    }

    private async Task<bool> ApproveAsync(string request, CancellationToken token)
    {
        await _approval.WaitAsync(token);
        try
        {
            var response = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            BeginInvoke(() =>
            {
                try { response.TrySetResult(!token.IsCancellationRequested && Confirm("Approve repair", request, "Apply and continue")); }
                catch (Exception ex) { response.TrySetException(ex); }
            });
            return await response.Task.WaitAsync(token);
        }
        finally { _approval.Release(); }
    }

    private async Task RunAsync(string[] folders, bool queue = false)
    {
        if (_cancellation != null) return;
        if (folders.Length == 0 || folders.Any(f => !Directory.Exists(f)))
        {
            MessageBox.Show(this, "Select existing project folders before building.", "Git-Build");
            return;
        }
        var parallel = queue && _parallel.Checked;
        if (parallel && folders.Any(f => folders.Any(other => other != f && ProjectFiles.Inside(f, other))))
        {
            MessageBox.Show(this, "Overlapping projects must run sequentially.", "Build queue");
            return;
        }
        _scanCancel?.Cancel();
        using var source = new CancellationTokenSource();
        _cancellation = source;
        var token = source.Token;
        _buildButton.Enabled = _startQueue.Enabled = _browseButton.Enabled = _parallel.Enabled = false;
        _cancelButton.Enabled = true;
        try
        {
            var plans = new List<BuildPlan>();
            foreach (var folder in folders)
            {
                SetStatus(BuildStatus.Detecting, "Planning");
                var plan = await ReviewAsync(folder, token);
                if (plan == null) throw new OperationCanceledException();
                plans.Add(plan);
            }
            if (parallel && plans.Any(plan => plan.Missing.Length > 0 || plan.Targets.Any(t => t.Detection.Kind is BuildSystemKind.Python or BuildSystemKind.Ruby or BuildSystemKind.Docker)))
                throw new InvalidOperationException("Use sequential mode for missing tools, global Python or Ruby installs, or shared Docker tags.");
            _started = DateTimeOffset.Now;
            var estimates = plans.Select(p => BuildJournal.Estimate(_history, p.Root, p.Options)).ToArray();
            _estimate = !parallel && estimates.All(e => e.HasValue) ? estimates.Sum() : null;
            _detectedLabel.Text = plans.Count > 1 ? $"{plans.Count} projects" : $"{plans[0].SystemName}   |   {plans[0].Options.Configuration}";
            _lines.Clear();
            _logBox.Clear();
            _search.Clear();
            _level.SelectedIndex = 0;
            _artifactGrid.Rows.Clear();
            _shown = null;
            Navigate("Logs");
            SetStatus(BuildStatus.Building, "Running");
            _flush.Start();
            if (_animationsEnabled) { _pulseTimer.Start(); _buildDotsTimer.Start(); }
            if (queue) foreach (DataGridViewRow row in _queue.Rows) row.Cells[1].Value = "Waiting";
            using var limit = new SemaphoreSlim(parallel ? 2 : 1);
            async Task<BuildRecord?> RunOne(BuildPlan plan, int index)
            {
                var row = queue ? _queue.Rows[index] : null;
                var prefix = queue ? $"[{index + 1}: {Path.GetFileName(plan.Root)}] " : "";
                var acquired = false;
                try
                {
                    await limit.WaitAsync(token);
                    acquired = true;
                    if (row != null) row.Cells[1].Value = "Running";
                    var prior = Previous(plan.Root)?.Artifacts ?? [];
                    var session = new BuildSession(_journal, _buildExecutor, _dependencyService);
                    var record = await Task.Run(() => session.RunAsync(plan, prior,
                        request => ApproveAsync(plan.Root + "\r\n" + request, token), e => _pending.Enqueue(prefix + e), token), token);
                    if (row != null) row.Cells[1].Value = record.Result;
                    return record;
                }
                catch (OperationCanceledException) { if (row != null) row.Cells[1].Value = "Cancelled"; return null; }
                catch (Exception ex)
                {
                    if (row != null) row.Cells[1].Value = "Failed";
                    _pending.Enqueue(prefix + "Error: " + ex.Message);
                    return null;
                }
                finally { if (acquired) limit.Release(); }
            }
            var results = await Task.WhenAll(plans.Select(RunOne));
            DrainLogs(true);
            var ok = results.Count(r => r?.Result == "Success");
            var status = token.IsCancellationRequested || results.Any(r => r?.Result == "Cancelled") ? BuildStatus.Cancelled :
                ok == results.Length ? BuildStatus.Succeeded : BuildStatus.Failed;
            SetStatus(status, "");
            await ReloadHistoryAsync();
            _detectedLabel.Text = $"{ok} of {results.Length} succeeded";
            if (results.Length == 1 && results[0] is { } single)
            {
                _explanationBox.Text = single.Report;
                ShowFiles(single, _preferences.OpenArtifacts && single.Artifacts.Length > 0);
                if (single.Result == "Failed") Navigate("Dashboard");
            }
            else if (queue) Navigate("Queue");
            if (_preferences.Notifications)
            {
                _notify.Visible = true;
                _notify.ShowBalloonTip(3500, "Git-Build: " + _statusLabel.Text, _detectedLabel.Text,
                    status == BuildStatus.Succeeded ? ToolTipIcon.Info : ToolTipIcon.Warning);
            }
        }
        catch (OperationCanceledException) { SetStatus(BuildStatus.Cancelled, ""); }
        catch (Exception ex) { SetStatus(BuildStatus.Failed, ""); MessageBox.Show(this, ex.Message, "Git-Build"); }
        finally
        {
            _flush.Stop();
            _pulseTimer.Stop();
            _buildDotsTimer.Stop();
            _buildButton.Enabled = _browseButton.Enabled = _startQueue.Enabled = _parallel.Enabled = true;
            _cancelButton.Enabled = false;
            _cancellation = null;
            _started = null;
            RefreshMetrics();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_cancellation != null)
        {
            _cancellation.Cancel();
            e.Cancel = true;
            _statusLabel.Text = "Stopping builds";
        }
        base.OnFormClosing(e);
    }

    private async Task ReloadHistoryAsync()
    {
        _history = await Task.Run(_journal.Load);
        if (IsDisposed) return;
        _recent.Rows.Clear();
        _runs.Rows.Clear();
        foreach (var r in _history)
        {
            var name = Path.GetFileName(r.ProjectFolder);
            var row = _runs.Rows[_runs.Rows.Add(r.StartedAt.LocalDateTime.ToString("g"), name, r.BuildSystem, r.Result, r.DurationSeconds.ToString("0.0"), r.ArtifactCount)];
            row.Tag = r;
            row.Cells[1].ToolTipText = r.ProjectFolder;
            row.Cells[3].Style.ForeColor = r.Result == "Success" ? Theme.Success : r.Result == "Failed" ? Theme.ErrorText : Theme.MutedText;
        }
        foreach (var r in _history.DistinctBy(r => r.ProjectFolder, StringComparer.OrdinalIgnoreCase).Take(20))
        {
            var row = _recent.Rows[_recent.Rows.Add(Path.GetFileName(r.ProjectFolder), r.BuildSystem, r.Result, $"{r.DurationSeconds:0.0}s", r.StartedAt.LocalDateTime.ToString("g"))];
            row.Tag = r;
            row.Cells[0].ToolTipText = r.ProjectFolder;
        }
        var completed = _history.Where(r => r.Result is "Success" or "Failed").ToArray();
        _stats.Text = completed.Length == 0 ? "No completed builds" :
            $"{completed.Length} completed   |   {completed.Count(r => r.Result == "Success")} successful   |   Mean {completed.Average(r => r.DurationSeconds):0.0}s   |   Fastest {completed.Min(r => r.DurationSeconds):0.0}s";
    }

    private void SelectProject(DataGridView grid)
    {
        if (_cancellation != null || grid.CurrentRow?.Tag is not BuildRecord record) return;
        if (!Directory.Exists(record.ProjectFolder)) { MessageBox.Show(this, "This project folder no longer exists."); return; }
        _urlBox.Text = record.ProjectFolder;
        Navigate("Dashboard");
    }

    private BuildRecord? SelectedRun() => _runs.CurrentRow?.Tag as BuildRecord;

    private void ViewReport()
    {
        if (SelectedRun() is not { } r) return;
        Confirm("Build details", string.Join("\r\n", new[] { r.ProjectFolder, $"{r.StartedAt:g}   {r.Result}   {r.DurationSeconds:0.0}s",
            r.Profile?.Options.ToString(), r.Fingerprint, r.Report, r.LogPreview, "Environment" }
            .Concat(r.EnvironmentInfo.Select(p => p.Key + ": " + p.Value)).Append("Commands").Concat(r.Commands).Append("Fixes").Concat(r.Fixes)));
    }

    private async Task ExportReportAsync()
    {
        if (SelectedRun() is not { } r) return;
        using var dialog = new SaveFileDialog { Filter = "JSON report|*.json", FileName = $"build-{r.StartedAt:yyyyMMdd-HHmmss}.json" };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            await Task.Run(() => _journal.ExportAsync(r, dialog.FileName));
    }

    private async Task LoadLogAsync()
    {
        if (_cancellation != null) { Navigate("Logs"); return; }
        if (SelectedRun() is not { } r) return;
        var lines = r.Id == "" ? r.LogPreview.Split('\n') : await File.ReadAllLinesAsync(_journal.LogPath(r.Id));
        if (_cancellation != null) return;
        _lines.Clear();
        _lines.AddRange(lines);
        _search.Clear();
        _level.SelectedIndex = 0;
        RenderLogs();
        Navigate("Logs");
    }

    private void DrainLogs(bool all = false)
    {
        var start = _lines.Count;
        while ((all || _lines.Count - start < 500) && _pending.TryDequeue(out var line)) _lines.Add(line);
        if (start == _lines.Count) return;
        if (_lines.Count > 30000)
        {
            _lines.RemoveRange(0, _lines.Count - 25000);
            RenderLogs();
        }
        else RenderLogs(start);
    }

    private void RenderLogs(int start = 0)
    {
        if (start == 0) _logBox.Clear();
        var mode = _level.SelectedIndex;
        var term = _search.Text;
        var buffer = new System.Text.StringBuilder();
        Color last = Theme.Text;
        void Flush()
        {
            if (buffer.Length == 0) return;
            _logBox.SelectionStart = _logBox.TextLength;
            _logBox.SelectionLength = 0;
            _logBox.SelectionColor = last;
            _logBox.AppendText(buffer.ToString());
            buffer.Clear();
        }
        for (var i = start; i < _lines.Count; i++)
        {
            var line = _lines[i];
            if (!line.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
            var lower = line.ToLowerInvariant();
            var category = lower.Contains("] > ") ? 3 : lower.Contains("warn") ? 2 :
                lower.Contains("error") && !lower.Contains(" 0 error") || lower.Contains("failed") || lower.Contains("fatal:") ? 1 : 0;
            if (mode > 0 && mode != category) continue;
            var color = category switch
            {
                1 => Theme.ErrorText, 2 => Color.Goldenrod, 3 => Theme.Accent,
                _ => lower.Contains("success") || lower.Contains("succeeded") ? Theme.Success : Theme.Text
            };
            if (last != color) Flush();
            last = color;
            buffer.AppendLine(line);
        }
        Flush();
        _logBox.ScrollToCaret();
        if (start == 0 && _started != null && _animationsEnabled && !_logFlashTimer.Enabled)
        {
            _logFlashStep = 0;
            _logFlashTimer.Start();
        }
    }

    private void ShowFiles(BuildRecord record, bool navigate = true)
    {
        _shown = record;
        _artifactGrid.Rows.Clear();
        foreach (var a in record.Artifacts)
        {
            var index = _artifactGrid.Rows.Add(a.DisplayName, a.Category, FormatSize(a.SizeBytes), a.Created.LocalDateTime.ToString("g"),
                a.LastModified.LocalDateTime.ToString("g"), a.Path, a.Sha256);
            _artifactGrid.Rows[index].Tag = a;
        }
        if (navigate) Navigate("Artifacts");
    }

    private void Reveal()
    {
        if (_artifactGrid.CurrentRow?.Tag is not BuildArtifact a) return;
        if (File.Exists(a.Path)) OpenFolder(a.Path);
        else MessageBox.Show(this, "File no longer present: " + a.Path);
    }

    private void Compare()
    {
        if (_shown is not { } current) return;
        var previous = _history.FirstOrDefault(r => r.StartedAt < current.StartedAt && r.Result == "Success" &&
            r.ProjectFolder.Equals(current.ProjectFolder, StringComparison.OrdinalIgnoreCase) && r.Profile != null);
        Confirm("Artifact changes", previous == null ? "No previous successful snapshot." :
            string.Join("\r\n", ArtifactLocator.Compare(current.Artifacts, previous.Artifacts).DefaultIfEmpty("No differences.")));
    }

    private async Task ExportZipAsync()
    {
        if (_shown is not { } r || _artifactGrid.SelectedRows.Count == 0) return;
        var files = _artifactGrid.SelectedRows.Cast<DataGridViewRow>().Select(row => (BuildArtifact)row.Tag!).ToArray();
        using var dialog = new SaveFileDialog { Filter = "ZIP archive|*.zip", FileName = "artifacts.zip" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { await Task.Run(() => ArtifactLocator.ExportAsync(r.ProjectFolder, files, dialog.FileName, default)); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "ZIP export"); }
    }
}
