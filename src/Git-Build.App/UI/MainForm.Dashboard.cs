using System.Runtime.InteropServices;
using GitBuild.Core.Models;
using GitBuild.Infrastructure.Artifacts;
using GitBuild.Infrastructure.Build;
using GitBuild.Infrastructure.Dependencies;
using GitBuild.Infrastructure.Logging;

namespace GitBuild.App.UI;

public sealed partial class MainForm
{
    private readonly Panel _content = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Label _resources = new(), _stats = new();
    private readonly Dictionary<string, (Button Button, Control Page)> _pages = [];
    private readonly DataGridView _recent = new(), _runs = new(), _queue = new(), _doctor = new();
    private readonly TextBox _search = new();
    private readonly ComboBox _level = CreateOptionBox("All lines", "Errors", "Warnings", "Commands");
    private readonly CheckBox _parallel = new() { Text = "Parallel (2)", AutoSize = true };
    private readonly Button _startQueue = new();
    private readonly System.Windows.Forms.Timer _monitor = new() { Interval = 1000 };
    private readonly NotifyIcon _notify = new();
    private BuildRecord? _shown;
    private string _currentPage = "Dashboard";

    private static Button ActionButton(string text, Action action, Button? button = null)
    {
        button ??= new Button();
        ConfigureButton(button, text);
        button.AutoSize = true;
        button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        button.Font = UiFonts.Semibold(9);
        button.Padding = new Padding(9, 4, 9, 4);
        button.Dock = DockStyle.None;
        button.Anchor = AnchorStyles.Left;
        button.Margin = new Padding(3, 4, 3, 4);
        button.Click += (_, _) => action();
        return button;
    }

    private static Label Caption(string text, bool title = false) => new()
    {
        AutoSize = true, Text = text, ForeColor = title ? Theme.Text : Theme.MutedText, UseMnemonic = false,
        Anchor = AnchorStyles.Left, Font = title ? UiFonts.Semibold(12) : UiFonts.Regular(9),
        Margin = new Padding(4, 8, 4, 8)
    };

    private static TableLayoutPanel Rows(int flexible, params Control[] controls)
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = controls.Length, Margin = Padding.Empty };
        table.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < controls.Length; i++)
        {
            table.RowStyles.Add(i == flexible ? new(SizeType.Percent, 100) : new(SizeType.AutoSize));
            table.Controls.Add(controls[i], 0, i);
        }
        return table;
    }

    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var bar = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = Padding.Empty };
        bar.Controls.AddRange(controls);
        return bar;
    }

    private static void SetupGrid(DataGridView grid, params string[] headers)
    {
        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
        grid.RowHeadersVisible = grid.EnableHeadersVisualStyles = grid.MultiSelect = false;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.BorderStyle = BorderStyle.None;
        grid.RowTemplate.Height = Math.Max(32, TextRenderer.MeasureText("Sample", grid.Font).Height + 14);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 7, 4, 7);
        grid.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
        foreach (var name in headers)
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = name, MinimumWidth = 90, SortMode = DataGridViewColumnSortMode.NotSortable });
        StyleGrid(grid);
    }

    private static void StyleGrid(DataGridView grid)
    {
        grid.BackgroundColor = grid.DefaultCellStyle.BackColor = Theme.Surface;
        grid.DefaultCellStyle.ForeColor = grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        grid.DefaultCellStyle.SelectionBackColor = Theme.ButtonPressed;
        grid.GridColor = Theme.SubtleBorder;
        grid.ColumnHeadersDefaultCellStyle.BackColor = grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.SurfaceAlt;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.MutedText;
    }

    private void BuildLayout()
    {
        Font = UiFonts.Regular(9.5f);
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Padding = new Padding(12);
        var nav = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill,
            AutoScroll = true, BackColor = Theme.Surface, Padding = new Padding(6)
        };
        nav.Controls.Add(Caption("Git-Build", true));
        void Page(string name, Control page)
        {
            var button = ActionButton(name, () => Navigate(name));
            button.MinimumSize = new Size(TextRenderer.MeasureText("Dashboard", button.Font).Width + 40, button.PreferredSize.Height);
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.FlatAppearance.BorderSize = 0;
            nav.Controls.Add(button);
            _pages.Add(name, (button, page));
            page.Visible = false;
            _content.Controls.Add(page);
        }
        _urlBox.PlaceholderText = "Local project folder";
        _urlBox.ReadOnly = true;
        _urlBox.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _urlBox.BorderStyle = BorderStyle.FixedSingle;
        _urlBox.TextChanged += async (_, _) => await ScanAsync();
        var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, RowCount = 1 };
        header.ColumnStyles.Add(new(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) header.ColumnStyles.Add(new(SizeType.AutoSize));
        header.Controls.Add(_urlBox, 0, 0);
        header.Controls.Add(ActionButton("Browse", BrowseLocalFolder, _browseButton), 1, 0);
        header.Controls.Add(ActionButton("Review build", async () => await RunAsync([_urlBox.Text]), _buildButton), 2, 0);
        header.Controls.Add(ActionButton("Cancel", () => { _cancellation?.Cancel(); _scanCancel?.Cancel(); }, _cancelButton), 3, 0);
        _cancelButton.Enabled = false;
        _activityBar.Height = 2;
        _activityBar.Dock = DockStyle.Top;
        _activityBar.BackColor = Theme.Accent;
        foreach (var label in new[] { _statusLabel, _detectedLabel, _resources, _stats })
        {
            label.AutoSize = true;
            label.Margin = new Padding(5, 8, 12, 8);
            label.UseMnemonic = false;
        }
        _statusLabel.Text = "Ready";
        _statusLabel.Font = UiFonts.Semibold(9.5f);
        _detectedLabel.Text = "No project selected";
        SetupGrid(_recent, "Recent project", "System", "Last result", "Duration", "Last build");
        _recent.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) SelectProject(_recent); };
        _explanationBox.Multiline = _explanationBox.ReadOnly = true;
        _explanationBox.Dock = DockStyle.Fill;
        _explanationBox.ScrollBars = ScrollBars.Vertical;
        _explanationBox.BorderStyle = BorderStyle.None;
        _explanationBox.Text = "No project selected.";
        var dashboard = Rows(1, Bar(Caption("Build readiness", true), ActionButton("Recheck", async () => await ScanAsync()),
            ActionButton("Add to queue", () => AddProject(_urlBox.Text))), _explanationBox,
            Bar(Caption("Recent projects", true), ActionButton("Use project", () => SelectProject(_recent))), _recent);
        dashboard.RowStyles[1] = new(SizeType.Percent, 52);
        dashboard.RowStyles[3] = new(SizeType.Percent, 48);
        Page("Dashboard", dashboard);

        SetupGrid(_queue, "Project folder", "State");
        _queue.Columns[0].FillWeight = 250;
        Page("Queue", Rows(1, Bar(Caption("Build queue", true), ActionButton("Add current", () => AddProject(_urlBox.Text)),
            ActionButton("Remove", () => { if (_cancellation == null && _queue.CurrentRow != null) _queue.Rows.Remove(_queue.CurrentRow); }),
            _parallel, ActionButton("Run queue", async () => await RunAsync(_queue.Rows.Cast<DataGridViewRow>().Select(r => (string)r.Cells[0].Value).ToArray(), true), _startQueue)), _queue));

        _search.PlaceholderText = "Search output";
        _search.Width = 190;
        _search.Margin = new Padding(8, 7, 8, 4);
        _level.Width = 150;
        _search.TextChanged += (_, _) => RenderLogs();
        _level.SelectedIndexChanged += (_, _) => RenderLogs();
        _logBox.Dock = DockStyle.Fill;
        _logBox.ReadOnly = true;
        _logBox.DetectUrls = false;
        _logBox.Font = UiFonts.Mono(9.5f);
        _logBox.BorderStyle = BorderStyle.None;
        Page("Logs", Rows(1, Bar(Caption("Build logs", true), _search, _level), _logBox));

        SetupGrid(_artifactGrid, "Artifact", "Type", "Size", "Created", "Modified", "Location", "SHA-256");
        _artifactGrid.MultiSelect = true;
        foreach (DataGridViewColumn column in _artifactGrid.Columns) column.MinimumWidth = column.Index is 0 or 5 or 6 ? 190 : 115;
        _artifactGrid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) Reveal(); };
        Page("Artifacts", Rows(1, Bar(Caption("Artifacts", true), ActionButton("Reveal", Reveal),
            ActionButton("Export ZIP", async () => await ExportZipAsync()), ActionButton("Compare previous", Compare)), _artifactGrid));
        SetupGrid(_runs, "Started", "Project", "System", "Result", "Seconds", "Artifacts");
        _runs.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) ViewReport(); };
        Page("History", Rows(2, Bar(Caption("Build history", true), ActionButton("Details", ViewReport),
            ActionButton("View log", async () => await LoadLogAsync()), ActionButton("View files", () => { if (SelectedRun() is { } r) ShowFiles(r); }),
            ActionButton("Export report", async () => await ExportReportAsync()), ActionButton("Use project", () => SelectProject(_runs))), _stats, _runs));

        SetupGrid(_doctor, "Tool", "Availability", "Setup");
        _doctor.Columns[2].FillWeight = 235;
        Page("Tools", Rows(1, Bar(Caption("Dependency Doctor", true), ActionButton("Check tools", async () => await DoctorAsync())), _doctor));
        Page("Settings", SettingsPage());

        var shell = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 1, ColumnCount = 2 };
        shell.ColumnStyles.Add(new(SizeType.Absolute, nav.Controls.Cast<Control>().Max(c => c.PreferredSize.Width) + 52));
        shell.ColumnStyles.Add(new(SizeType.Percent, 100));
        shell.Controls.Add(nav, 0, 0);
        var main = Rows(3, header, _activityBar, Bar(_statusLabel, _detectedLabel), _content, _resources);
        main.Padding = new Padding(14, 0, 0, 0);
        shell.Controls.Add(main, 1, 0);
        Controls.Add(shell);
        ApplyColors(this);
        Navigate("Dashboard");
        AllowDrop = true;
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true && _cancellation == null ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) =>
        {
            if (_cancellation != null || e.Data?.GetData(DataFormats.FileDrop) is not string[] files) return;
            if (files.Length == 1 && Directory.Exists(files[0])) { _urlBox.Text = files[0]; Navigate("Dashboard"); }
            else foreach (var path in files.Where(Directory.Exists)) AddProject(path);
        };
        _notify.Icon = Icon;
        _monitor.Tick += (_, _) => RefreshMetrics();
        _flush.Tick += (_, _) => DrainLogs();
        _monitor.Start();
        RefreshMetrics();
    }

    private void Navigate(string name)
    {
        _currentPage = name;
        foreach (var (key, pair) in _pages)
        {
            pair.Page.Visible = key == name;
            pair.Button.BackColor = key == name ? Theme.ButtonPressed : Theme.Surface;
            pair.Button.ForeColor = key == name ? Theme.Accent : Theme.MutedText;
        }
        if (name == "Tools" && _doctor.Rows.Count == 0) _ = DoctorAsync();
    }

    private static void ApplyColors(Control root)
    {
        foreach (Control c in root.Controls)
        {
            c.ForeColor = Theme.Text;
            switch (c)
            {
                case DataGridView grid: StyleGrid(grid); continue;
                case Button button:
                    ApplyButtonTheme(button);
                    button.FlatAppearance.BorderColor = Theme.Border;
                    button.FlatAppearance.MouseOverBackColor = Theme.ButtonHover;
                    button.FlatAppearance.MouseDownBackColor = Theme.ButtonPressed;
                    break;
                case TextBoxBase: c.BackColor = Theme.LogSurface; break;
                case ComboBox: c.BackColor = Theme.SurfaceAlt; break;
                case Panel panel when panel.AutoScroll: c.BackColor = Theme.Surface; break;
                default: c.BackColor = root.BackColor; break;
            }
            ApplyColors(c);
        }
    }

    private Control SettingsPage()
    {
        var panel = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Padding = new Padding(18) };
        var options = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Top, ColumnCount = 1 };
        options.ColumnStyles.Add(new(SizeType.Percent, 100));
        void Toggle(string text, bool value, Action<bool> save)
        {
            var box = new CheckBox { Checked = value, Text = text, AutoSize = true, Margin = new Padding(5, 9, 5, 9), FlatStyle = FlatStyle.Flat };
            box.CheckedChanged += (_, _) => { save(box.Checked); SavePreferences(); };
            options.Controls.Add(box);
        }
        var theme = CreateOptionBox("Green Black", "Blue Black", "Purple");
        theme.Width = 170;
        theme.SelectedIndex = GetThemeIndex(_preferences.Theme);
        theme.SelectedIndexChanged += (_, _) =>
        {
            _preferences.Theme = theme.Text;
            ApplyThemeByName(theme.Text);
            BackColor = Theme.Background;
            ApplyColors(this);
            Navigate(_currentPage);
            RenderLogs();
            SavePreferences();
        };
        var configuration = CreateOptionBox("Release", "Debug");
        configuration.SelectedItem = _preferences.Configuration;
        configuration.SelectedIndexChanged += (_, _) => { _preferences.Configuration = configuration.Text; SavePreferences(); };
        options.Controls.Add(Caption("Appearance", true));
        options.Controls.Add(Bar(Caption("Theme"), theme));
        Toggle("Animations", _animationsEnabled, value =>
        {
            _preferences.AnimationsEnabled = _animationsEnabled = value;
            if (value) _ambientTimer.Start(); else StopAnimations();
        });
        options.Controls.Add(Caption("Build preferences", true));
        options.Controls.Add(Bar(Caption("Default configuration"), configuration));
        Toggle("Prefer incremental builds", _preferences.Incremental, value => _preferences.Incremental = value);
        Toggle("Reuse the last successful project plan", _preferences.Reuse, value => _preferences.Reuse = value);
        Toggle("Show artifacts after a successful build", _preferences.OpenArtifacts, value => _preferences.OpenArtifacts = value);
        Toggle("Desktop completion notifications", _preferences.Notifications, value => _preferences.Notifications = value);
        options.Controls.Add(Caption("Local storage", true));
        options.Controls.Add(Bar(ActionButton("Settings folder", () => OpenFolder(_paths.SettingsDirectory)),
            ActionButton("Logs folder", () => OpenFolder(_paths.LogsDirectory))));
        panel.Controls.Add(options);
        return Rows(1, Caption("Settings", true), panel);
    }

    private bool _checkingTools;
    private async Task DoctorAsync()
    {
        if (_checkingTools) return;
        _checkingTools = true;
        _doctor.Rows.Clear();
        try
        {
            foreach (var item in KnownToolChecks())
            {
                var ok = await Task.Run(() => DependencyService.ExistsOnPathAsync(item.Executable, default));
                if (IsDisposed) return;
                _doctor.Rows.Add(item.Name, ok ? "Available" : "Missing", ok ? "" : item.Hint);
            }
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Dependency Doctor"); }
        finally { _checkingTools = false; }
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, Page, PageAvailable, Virtual, VirtualAvailable, Extended;
    }

    private long _lastIdle, _lastTotal;
    private string _cpu = "";
    private DateTimeOffset? _started;
    private double? _estimate;
    private void RefreshMetrics()
    {
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var total = kernel + user;
            if (_lastTotal > 0 && total > _lastTotal)
                _cpu = $"CPU {Math.Clamp(100 - 100d * (idle - _lastIdle) / (total - _lastTotal), 0, 100):0}%     ";
            _lastTotal = total;
            _lastIdle = idle;
        }
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        var ram = GlobalMemoryStatusEx(ref memory) ? $"RAM {memory.Load}%   ({memory.Available / 1073741824d:0.0} GiB free)" : "";
        var elapsed = _started == null ? "" : $"     Elapsed {(DateTimeOffset.Now - _started.Value).TotalSeconds:0}s";
        _resources.Text = _cpu + ram + elapsed + (_estimate is double seconds && _started.HasValue ? $"     Estimated finish {_started.Value.AddSeconds(seconds):T}" : "");
    }
}
