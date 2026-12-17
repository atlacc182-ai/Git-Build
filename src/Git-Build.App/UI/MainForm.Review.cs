using GitBuild.Core.Models;
using GitBuild.Infrastructure.Build;
using GitBuild.Infrastructure.Detection;
using GitBuild.Infrastructure.Logging;
using GitBuild.Infrastructure.Process;

namespace GitBuild.App.UI;

public sealed partial class MainForm
{
    private CancellationTokenSource? _scanCancel;

    private BuildRecord? Previous(string root) => _history.FirstOrDefault(r =>
        r.Result == "Success" && r.ProjectFolder.Equals(root, StringComparison.OrdinalIgnoreCase) && r.Profile != null);

    private BuildOptions Defaults => new(_preferences.Configuration, _preferences.Incremental);

    private async Task<(ProjectScan Scan, BuildPlan Plan)> InspectAsync(string folder, CancellationToken token)
    {
        var previous = _preferences.Reuse ? Previous(folder)?.Profile : null;
        return await Task.Run(async () =>
        {
            var scan = ProjectScanner.Scan(folder, token);
            var options = previous?.Options ?? Defaults;
            var targets = previous?.Manifests.Select(m => scan.Targets.FirstOrDefault(t => t.Manifest == m))
                .OfType<BuildTarget>().ToArray() ?? [];
            if (targets.Length == 0) targets = scan.Targets.Where(t => t.Recommended).ToArray();
            var steps = BuildPlanner.Steps(targets, options, previous);
            var plan = await new BuildPlanner(_dependencyService).CheckAsync(scan.Root, targets, options, steps, token);
            return (scan, plan);
        }, token);
    }

    private string Overview(ProjectScan scan, BuildPlan plan)
    {
        var lines = new List<string> { plan.Summary };
        if (Previous(scan.Root) is { } last)
        {
            var changed = last.EnvironmentInfo.Keys.Union(plan.EnvironmentInfo.Keys)
                .Where(k => last.EnvironmentInfo.GetValueOrDefault(k) != plan.EnvironmentInfo.GetValueOrDefault(k)).ToArray();
            if (changed.Length > 0) lines.Insert(0, "Environment changed: " + string.Join(", ", changed));
            if (last.Fingerprint != plan.Fingerprint) lines.Add("Inputs or plan differ from the last successful build.");
        }
        if (BuildJournal.Estimate(_history, plan.Root, plan.Options) is double seconds)
            lines.Add($"Average of up to 5 successful builds: {seconds:0.0}s");
        lines.AddRange(scan.Warnings.Select(w => "Warning: " + w));
        if (scan.Instructions.Length > 0)
        {
            lines.Add("\r\nDocumentation only (not executed):");
            lines.AddRange(scan.Instructions);
        }
        return string.Join(Environment.NewLine, lines);
    }

    private async Task ScanAsync()
    {
        if (_cancellation != null) return;
        if (!Directory.Exists(_urlBox.Text)) { _explanationBox.Text = "Choose an existing project folder."; return; }
        _scanCancel?.Cancel();
        using var source = new CancellationTokenSource();
        _scanCancel = source;
        _cancelButton.Enabled = true;
        _statusLabel.Text = "Checking project";
        _detectedLabel.Text = "";
        try
        {
            var (scan, plan) = await InspectAsync(_urlBox.Text, source.Token);
            source.Token.ThrowIfCancellationRequested();
            _statusLabel.Text = $"Readiness {plan.Readiness}/100";
            _statusLabel.ForeColor = plan.Readiness == 100 ? Theme.Success : Color.Goldenrod;
            _detectedLabel.Text = $"{scan.Targets.Length} targets   |   {plan.Options.Configuration}";
            _explanationBox.Text = Overview(scan, plan);
        }
        catch (OperationCanceledException) { if (!IsDisposed && _scanCancel == source && _cancellation == null) _statusLabel.Text = "Cancelled"; }
        catch (Exception ex) { if (!source.IsCancellationRequested) { _statusLabel.Text = "Check failed"; _explanationBox.Text = ex.Message; } }
        finally
        {
            if (_scanCancel == source)
            {
                _scanCancel = null;
                if (!IsDisposed) _cancelButton.Enabled = _cancellation != null;
            }
        }
    }

    private Form Dialog(string title)
    {
        var area = Screen.FromControl(this).WorkingArea;
        var dialog = new Form
        {
            Text = title, Font = Font, Icon = Icon, StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false, BackColor = Theme.Background, ForeColor = Theme.Text,
            Size = new Size(Math.Min(1060, area.Width), Math.Min(800, area.Height)),
            MinimumSize = new Size(Math.Min(700, area.Width), Math.Min(500, area.Height)),
            Padding = new Padding(14), AutoScaleMode = AutoScaleMode.Dpi
        };
        dialog.HandleCreated += (_, _) => ApplyModernWindowEffects(dialog.Handle);
        return dialog;
    }

    private static TextBox Details(string text) => new()
    {
        Text = text, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
        Dock = DockStyle.Fill, BackColor = Theme.LogSurface, ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle
    };

    private bool Confirm(string heading, string text, string? approve = null, Form? owner = null)
    {
        using var dialog = Dialog(heading);
        var close = ActionButton(approve == null ? "Done" : "Cancel", () => dialog.DialogResult = DialogResult.Cancel);
        dialog.CancelButton = close;
        var actions = Bar(close);
        if (approve != null) actions.Controls.Add(ActionButton(approve, () => dialog.DialogResult = DialogResult.OK));
        dialog.Controls.Add(Rows(1, Caption(heading, true), Details(text), actions));
        return dialog.ShowDialog(owner ?? this) == DialogResult.OK;
    }

    private async Task<BuildPlan?> ReviewAsync(string folder, CancellationToken token)
    {
        var (scan, initial) = await InspectAsync(folder, token);
        token.ThrowIfCancellationRequested();
        if (scan.Targets.Length == 0) { Confirm("No build targets", folder + "\r\n" + initial.Summary); return null; }
        using var dialog = Dialog("Review build | " + folder);
        var list = new CheckedListBox
        {
            Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, BackColor = Theme.Surface,
            ForeColor = Theme.Text, HorizontalScrollbar = true, BorderStyle = BorderStyle.None
        };
        var targets = initial.Targets.Concat(scan.Targets.Except(initial.Targets)).ToList();
        foreach (var t in targets) list.Items.Add(t.Manifest, initial.Targets.Contains(t));
        var config = CreateOptionBox("Release", "Debug");
        config.SelectedItem = initial.Options.Configuration;
        var incremental = new CheckBox { AutoSize = true, Text = "Incremental", Checked = initial.Options.Incremental };
        var grid = new DataGridView();
        SetupGrid(grid, "Step", "Tool", "Arguments");
        grid.ReadOnly = false;
        grid.SelectionMode = DataGridViewSelectionMode.CellSelect;
        grid.Columns[0].ReadOnly = grid.Columns[1].ReadOnly = true;
        grid.Columns[2].FillWeight = 240;
        grid.Columns.Insert(0, new DataGridViewCheckBoxColumn { HeaderText = "Run", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 60 });
        var edits = new Dictionary<string, PlannedStep>();
        void Capture()
        {
            grid.EndEdit();
            foreach (DataGridViewRow row in grid.Rows)
            {
                var step = (PlannedStep)row.Tag!;
                edits[step.Id] = step with
                {
                    Enabled = row.Cells[0].Value is true,
                    Command = step.Command with { Arguments = row.Cells[3].Value?.ToString() ?? "" }
                };
            }
        }
        BuildTarget[] Selected() => list.CheckedIndices.Cast<int>().Select(i => targets[i]).ToArray();
        BuildOptions Options() => new(config.Text, incremental.Checked);
        void Populate(bool reset = false)
        {
            if (dialog.IsDisposed) return;
            if (reset) edits.Clear(); else Capture();
            grid.Rows.Clear();
            foreach (var step in BuildPlanner.Steps(Selected(), Options(), initial.Profile))
            {
                var item = edits.GetValueOrDefault(step.Id, step);
                var command = item.Command;
                var row = grid.Rows[grid.Rows.Add(item.Enabled, command.DisplayName, Path.GetFileName(command.FileName), command.Arguments)];
                row.Tag = item;
                row.Cells[3].ReadOnly = !BuildPlanner.Editable(command);
                row.Cells[1].ToolTipText = command.WorkingDirectory;
            }
        }
        Populate();
        list.ItemCheck += (_, _) => dialog.BeginInvoke(() => Populate());
        config.SelectedIndexChanged += (_, _) => Populate(true);
        incremental.CheckedChanged += (_, _) => Populate(true);
        void MoveTarget(int offset)
        {
            var from = list.SelectedIndex;
            var to = from + offset;
            if (from < 0 || to < 0 || to >= targets.Count) return;
            var item = targets[from];
            var on = list.GetItemChecked(from);
            targets.RemoveAt(from);
            targets.Insert(to, item);
            list.Items.RemoveAt(from);
            list.Items.Insert(to, item.Manifest);
            list.SetItemChecked(to, on);
            list.SelectedIndex = to;
            Populate();
        }
        var details = Details(Overview(scan, initial));
        var review = ActionButton("Check and review", () => dialog.DialogResult = DialogResult.OK);
        var isolated = ActionButton("Export Sandbox", () => dialog.DialogResult = DialogResult.Retry);
        var cancel = ActionButton("Cancel", () => dialog.DialogResult = DialogResult.Cancel);
        dialog.CancelButton = cancel;
        var layout = Rows(1, Bar(Caption("Build order", true), ActionButton("Move up", () => MoveTarget(-1)),
            ActionButton("Move down", () => MoveTarget(1)), config, incremental), list,
            Caption("Commands", true), grid, details, Bar(review, isolated, cancel));
        layout.RowStyles[1] = new(SizeType.Percent, 22);
        layout.RowStyles[3] = new(SizeType.Percent, 42);
        layout.RowStyles[4] = new(SizeType.Percent, 36);
        dialog.Controls.Add(layout);
        while (true)
        {
            var choice = dialog.ShowDialog(this);
            if (choice is not (DialogResult.OK or DialogResult.Retry)) return null;
            token.ThrowIfCancellationRequested();
            try
            {
                Capture();
                var steps = grid.Rows.Cast<DataGridViewRow>().Select(row => edits[((PlannedStep)row.Tag!).Id]).ToArray();
                if (!steps.Any(s => s.Enabled)) throw new InvalidOperationException("Select a target and at least one command.");
                var chosen = Selected();
                var options = Options();
                var final = await Task.Run(() => new BuildPlanner(_dependencyService).CheckAsync(scan.Root, chosen, options, steps, token), token);
                var summary = Overview(scan, final);
                details.Text = summary;
                if (choice == DialogResult.Retry)
                {
                    using var save = new SaveFileDialog { Filter = "Windows Sandbox|*.wsb", FileName = "Git-Build.wsb" };
                    if (save.ShowDialog(this) == DialogResult.OK)
                    {
                        SandboxExport.Save(final, save.FileName);
                        MessageBox.Show(this, "Sandbox configuration and manual build instructions exported. No commands ran locally.", "Windows Sandbox");
                        return null;
                    }
                    continue;
                }
                var warnings = steps.Where(s => s.Enabled && BuildPlanner.Editable(s.Command) && ProjectScanner.IsSuspicious(s.Command.Arguments))
                    .Select(s => "Suspicious instruction: " + s.Command.DisplayName);
                var commands = string.Join("\r\n\r\n", steps.Where(s => s.Enabled).Select(s => BuildSession.Describe(s.Command)));
                var text = "Only approve projects you trust. These commands and project scripts run as you. They may install dependencies, use the network and modify source or project files. This is not isolated.\r\n" +
                    string.Join("\r\n", scan.Warnings.Concat(warnings)) + "\r\n" + summary + "\r\n\r\n" + commands;
                token.ThrowIfCancellationRequested();
                if (Confirm("Authorize local build", text, "Approve commands and changes")) return final;
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { MessageBox.Show(this, ex.Message, "Review required"); }
        }
    }
}
