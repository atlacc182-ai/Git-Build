using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using GitBuild.Core.Models;
using GitBuild.Core.Services;
using GitBuild.Infrastructure.Artifacts;
using GitBuild.Infrastructure.Build;
using GitBuild.Infrastructure.Dependencies;
using GitBuild.Infrastructure.Detection;
using GitBuild.Infrastructure.Failures;
using GitBuild.Infrastructure.Git;
using GitBuild.Infrastructure.Logging;
using GitBuild.Infrastructure.Paths;
using GitBuild.Infrastructure.Process;

namespace GitBuild.App.UI;

public sealed partial class MainForm : Form
{
    private readonly IAppPaths _paths;
    private readonly IDependencyService _dependencyService;
    private readonly IBuildExecutor _buildExecutor;
    private readonly TextBox _urlBox = new();
    private readonly Button _buildButton = new();
    private readonly Button _cancelButton = new();
    private readonly Button _browseButton = new();
    private readonly Label _statusLabel = new();
    private readonly Label _detectedLabel = new();
    private readonly RichTextBox _logBox = new();
    private readonly DataGridView _artifactGrid = new();
    private readonly TextBox _explanationBox = new();
    private readonly Panel _activityBar = new();
    private readonly System.Windows.Forms.Timer _pulseTimer = new();
    private readonly System.Windows.Forms.Timer _ambientTimer = new();
    private readonly System.Windows.Forms.Timer _startupFadeTimer = new();
    private readonly System.Windows.Forms.Timer _buildDotsTimer = new();
    private readonly System.Windows.Forms.Timer _logFlashTimer = new();
    private int _pulseStep;
    private int _ambientStep;
    private int _buildDotsStep;
    private int _logFlashStep;
    private bool _animationsEnabled = true;
    private UserPreferences _preferences = new();
    private readonly BuildJournal _journal;
    private CancellationTokenSource? _cancellation;
    private List<BuildRecord> _history = [];

    private sealed class UserPreferences
    {
        public string Theme { get; set; } = "Green Black";
        public bool AnimationsEnabled { get; set; } = true;
        public bool Notifications { get; set; } = true;
        public bool OpenArtifacts { get; set; }
        public bool Reuse { get; set; } = true;
        public bool Incremental { get; set; } = true;
        public string Configuration { get; set; } = "Release";
        public string LastProjectFolder { get; set; } = "";
        public int WindowWidth { get; set; } = 1280;
        public int WindowHeight { get; set; } = 820;
    }

    private sealed record ToolCheck(string Name, string Executable, string Hint, bool CanInstall);

    private static class Theme
    {
        public static Color Background = Color.FromArgb(8, 13, 24);
        public static Color Surface = Color.FromArgb(11, 19, 32);
        public static Color SurfaceAlt = Color.FromArgb(15, 25, 40);
        public static Color LogSurface = Color.FromArgb(5, 10, 18);
        public static Color Header = Color.FromArgb(9, 17, 30);
        public static Color Button = Color.FromArgb(20, 34, 56);
        public static Color DisabledButton = Color.FromArgb(18, 26, 39);
        public static Color ButtonHover = Color.FromArgb(28, 48, 78);
        public static Color ButtonPressed = Color.FromArgb(36, 62, 98);
        public static Color Border = Color.FromArgb(31, 57, 93);
        public static Color SubtleBorder = Color.FromArgb(24, 43, 70);
        public static Color Text = Color.FromArgb(239, 246, 255);
        public static Color MutedText = Color.FromArgb(151, 165, 188);
        public static Color Accent = Color.FromArgb(56, 189, 248);
        public static Color Success = Color.FromArgb(74, 222, 128);
        public static Color ErrorText = Color.FromArgb(251, 113, 133);

        public static void UseBlueBlack()
        {
            Background = Color.FromArgb(8, 13, 24);
            Surface = Color.FromArgb(11, 19, 32);
            SurfaceAlt = Color.FromArgb(15, 25, 40);
            LogSurface = Color.FromArgb(5, 10, 18);
            Header = Color.FromArgb(9, 17, 30);
            Button = Color.FromArgb(20, 34, 56);
            DisabledButton = Color.FromArgb(18, 26, 39);
            ButtonHover = Color.FromArgb(28, 48, 78);
            ButtonPressed = Color.FromArgb(36, 62, 98);
            Border = Color.FromArgb(31, 57, 93);
            SubtleBorder = Color.FromArgb(24, 43, 70);
            Text = Color.FromArgb(239, 246, 255);
            MutedText = Color.FromArgb(151, 165, 188);
            Accent = Color.FromArgb(56, 189, 248);
            Success = Color.FromArgb(74, 222, 128);
            ErrorText = Color.FromArgb(251, 113, 133);
        }

        public static void UseGreenBlack()
        {
            Background = Color.FromArgb(3, 10, 6);
            Surface = Color.FromArgb(8, 21, 14);
            SurfaceAlt = Color.FromArgb(12, 31, 20);
            LogSurface = Color.FromArgb(1, 7, 4);
            Header = Color.FromArgb(7, 18, 12);
            Button = Color.FromArgb(13, 43, 25);
            DisabledButton = Color.FromArgb(12, 24, 16);
            ButtonHover = Color.FromArgb(20, 68, 39);
            ButtonPressed = Color.FromArgb(27, 93, 52);
            Border = Color.FromArgb(39, 112, 66);
            SubtleBorder = Color.FromArgb(22, 58, 36);
            Text = Color.FromArgb(239, 255, 244);
            MutedText = Color.FromArgb(159, 196, 170);
            Accent = Color.FromArgb(78, 238, 132);
            Success = Color.FromArgb(78, 238, 132);
            ErrorText = Color.FromArgb(255, 111, 111);
        }

        public static void UseLight()
        {
            Background = Color.FromArgb(244, 247, 251);
            Surface = Color.FromArgb(255, 255, 255);
            SurfaceAlt = Color.FromArgb(236, 242, 249);
            LogSurface = Color.FromArgb(248, 250, 252);
            Header = Color.FromArgb(255, 255, 255);
            Button = Color.FromArgb(232, 240, 250);
            DisabledButton = Color.FromArgb(229, 233, 240);
            ButtonHover = Color.FromArgb(219, 234, 254);
            ButtonPressed = Color.FromArgb(191, 219, 254);
            Border = Color.FromArgb(190, 205, 224);
            SubtleBorder = Color.FromArgb(219, 228, 239);
            Text = Color.FromArgb(15, 23, 42);
            MutedText = Color.FromArgb(91, 107, 129);
            Accent = Color.FromArgb(37, 99, 235);
            Success = Color.FromArgb(22, 163, 74);
            ErrorText = Color.FromArgb(220, 38, 38);
        }

        public static void UsePurple()
        {
            Background = Color.FromArgb(13, 10, 25);
            Surface = Color.FromArgb(25, 19, 43);
            SurfaceAlt = Color.FromArgb(33, 25, 55);
            LogSurface = Color.FromArgb(10, 7, 19);
            Header = Color.FromArgb(21, 15, 38);
            Button = Color.FromArgb(46, 34, 78);
            DisabledButton = Color.FromArgb(30, 25, 43);
            ButtonHover = Color.FromArgb(67, 50, 112);
            ButtonPressed = Color.FromArgb(84, 64, 139);
            Border = Color.FromArgb(91, 74, 142);
            SubtleBorder = Color.FromArgb(55, 43, 88);
            Text = Color.FromArgb(248, 245, 255);
            MutedText = Color.FromArgb(178, 164, 204);
            Accent = Color.FromArgb(196, 125, 255);
            Success = Color.FromArgb(74, 222, 128);
            ErrorText = Color.FromArgb(251, 113, 133);
        }
    }

    private static class UiFonts
    {
        public static readonly string Family = FontFamily.Families.Any(family => family.Name.Equals("Segoe UI Variable Text", StringComparison.OrdinalIgnoreCase))
            ? "Segoe UI Variable Text"
            : "Segoe UI";

        public static Font Regular(float size) => new(Family, size, FontStyle.Regular);

        public static Font Semibold(float size) => new(Family, size, FontStyle.Bold);

        public static Font Mono(float size)
        {
            var family = FontFamily.Families.Any(item => item.Name.Equals("Cascadia Mono", StringComparison.OrdinalIgnoreCase))
                ? "Cascadia Mono"
                : "Consolas";
            return new Font(family, size, FontStyle.Regular);
        }
    }

    public MainForm() : this(new AppPaths()) { }

    public MainForm(IAppPaths paths)
    {
        Text = "Git-Build";
        ApplyWindowIcon();
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        var bounds = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min(820, bounds.Width), Math.Min(540, bounds.Height));
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        Opacity = 1.0;

        var runner = new ProcessRunner();
        _paths = paths;
        LoadPreferences();
        _journal = new BuildJournal(_paths.LogsDirectory);
        Width = Math.Clamp(_preferences.WindowWidth, MinimumSize.Width, bounds.Width);
        Height = Math.Clamp(_preferences.WindowHeight, MinimumSize.Height, bounds.Height);
        _dependencyService = new DependencyService(runner);
        _buildExecutor = new BuildExecutor(runner);
        ApplyThemeByName(_preferences.Theme);
        _pulseTimer.Interval = 60;
        _pulseTimer.Tick += (_, _) => PulseActiveSurfaces();
        _ambientTimer.Interval = 45;
        _ambientTimer.Tick += (_, _) => AnimateAmbientGlow();
        _startupFadeTimer.Interval = 15;
        _startupFadeTimer.Tick += (_, _) => AnimateStartupFade();
        _buildDotsTimer.Interval = 420;
        _buildDotsTimer.Tick += (_, _) => AnimateBuildDots();
        _logFlashTimer.Interval = 35;
        _logFlashTimer.Tick += (_, _) => AnimateLogFlash();

        BuildLayout();
        Shown += async (_, _) =>
        {
            try
            {
                await Task.Run(() => DependencyService.RefreshProcessPath(new Progress<BuildEvent>()));
                if (IsDisposed) return;
                await ReloadHistoryAsync();
                if (!IsDisposed && _urlBox.Text.Length == 0) RestoreLastProjectFolder();
            }
            catch (Exception ex)
            {
                if (!IsDisposed) _explanationBox.Text = "Could not load history: " + ex.Message;
            }
        };
    }

    private string PreferencesPath => Path.Combine(_paths.SettingsDirectory, "preferences.json");
    private void LoadPreferences()
    {
        try
        {
            if (!File.Exists(PreferencesPath))
            {
                ApplyThemeByName(_preferences.Theme);
                _animationsEnabled = _preferences.AnimationsEnabled;
                return;
            }

            var loaded = JsonSerializer.Deserialize<UserPreferences>(File.ReadAllText(PreferencesPath));
            if (loaded is not null)
            {
                _preferences = loaded;
            }
        }
        catch
        {
            _preferences = new UserPreferences();
        }

        _animationsEnabled = _preferences.AnimationsEnabled;
    }

    private void SavePreferences()
    {
        try
        {
            Directory.CreateDirectory(_paths.SettingsDirectory);
            var json = JsonSerializer.Serialize(_preferences, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(PreferencesPath, json);
        }
        catch
        {
            // Preferences should never block the app from building projects.
        }
    }

    private void RestoreLastProjectFolder()
    {
        if (!string.IsNullOrWhiteSpace(_preferences.LastProjectFolder) && Directory.Exists(_preferences.LastProjectFolder))
        {
            _urlBox.Text = _preferences.LastProjectFolder;
        }
    }

    private void ApplyWindowIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Git-Build.ico");
        if (File.Exists(iconPath))
        {
            Icon = new Icon(iconPath);
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _preferences.AnimationsEnabled = _animationsEnabled;
        _preferences.LastProjectFolder = _urlBox.Text.Trim();
        var size = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
        _preferences.WindowWidth = size.Width;
        _preferences.WindowHeight = size.Height;
        _monitor.Dispose();
        _flush.Dispose();
        _scanCancel?.Cancel();
        _notify.Dispose();
        _ambientTimer.Stop();
        SavePreferences();
        _startupFadeTimer.Stop();
        _buildDotsTimer.Stop();
        _logFlashTimer.Stop();
        _pulseTimer.Stop();
        base.OnFormClosed(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyModernWindowEffects();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_animationsEnabled)
        {
            Opacity = 0;
            _startupFadeTimer.Start();
            _ambientTimer.Start();
        }
        else
        {
            Opacity = 1.0;
        }
    }

    private void ApplyModernWindowEffects()
    {
        ApplyModernWindowEffects(Handle);
    }

    private static void ApplyModernWindowEffects(IntPtr handle)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            return;
        }

        try
        {
            var darkMode = 1;
            NativeMethods.DwmSetWindowAttribute(handle, 20, ref darkMode, sizeof(int));

            var rounded = 2;
            NativeMethods.DwmSetWindowAttribute(handle, 33, ref rounded, sizeof(int));

            var backdrop = 2;
            NativeMethods.DwmSetWindowAttribute(handle, 38, ref backdrop, sizeof(int));
        }
        catch
        {
            // Older Windows builds simply ignore the modern backdrop attributes.
        }
    }

    private static void PaintDarkButton(object? sender, PaintEventArgs e)
    {
        if (sender is not Button button || button.Enabled)
        {
            return;
        }

        using var background = new SolidBrush(Theme.DisabledButton);
            using var border = new Pen(Theme.SubtleBorder);
        using var text = new SolidBrush(Theme.Text);
        e.Graphics.FillRectangle(background, button.ClientRectangle);
        e.Graphics.DrawRectangle(border, 0, 0, button.Width - 1, button.Height - 1);
        TextRenderer.DrawText(e.Graphics, button.Text, button.Font, button.ClientRectangle, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    private static void ApplyButtonTheme(Button button)
    {
        button.BackColor = button.Enabled ? Theme.Button : Theme.DisabledButton;
        button.ForeColor = Theme.Text;
    }

    private static int GetThemeIndex(string themeName)
    {
        return themeName switch
        {
            "Blue Black" => 1,
            "Purple" => 2,
            _ => 0
        };
    }

    private static void ApplyThemeByName(string themeName)
    {
        switch (themeName)
        {
            case "Blue Black":
                Theme.UseBlueBlack();
                break;
            case "Purple":
                Theme.UsePurple();
                break;
            default:
                Theme.UseGreenBlack();
                break;
        }
    }

    private void PulseActiveSurfaces()
    {
        _pulseStep = (_pulseStep + 1) % 80;
        var wave = Math.Abs(40 - _pulseStep);
        var intensity = 18 + (40 - wave);
        var pulse = Blend(Theme.Header, Theme.Accent, intensity / 255f);
        _activityBar.BackColor = pulse;
    }

    private void AnimateStartupFade()
    {
        Opacity = Math.Min(1.0, Opacity + 0.08);
        if (Opacity >= 1.0)
        {
            _startupFadeTimer.Stop();
            Opacity = 1.0;
        }
    }

    private void AnimateBuildDots()
    {
        _buildDotsStep = (_buildDotsStep + 1) % 4;
        _statusLabel.Text = "Building" + new string('.', _buildDotsStep);
    }

    private void AnimateAmbientGlow()
    {
        _ambientStep = (_ambientStep + 1) % 120;
        var wave = Math.Abs(60 - _ambientStep);
        var amount = 0.18f + ((60 - wave) / 60f) * 0.62f;
        _activityBar.BackColor = Blend(Theme.SurfaceAlt, Theme.Accent, amount);
        _buildButton.FlatAppearance.BorderColor = Blend(Theme.Border, Theme.Accent, amount);
        _cancelButton.FlatAppearance.BorderColor = _pulseTimer.Enabled ? Blend(Theme.Border, Theme.ErrorText, amount) : Theme.Border;

        if (_pulseTimer.Enabled)
        {
            _statusLabel.ForeColor = Blend(Theme.Text, Theme.Accent, amount);
            _detectedLabel.ForeColor = Blend(Theme.MutedText, Theme.Accent, amount);
        }
    }

    private void AnimateLogFlash()
    {
        _logFlashStep++;
        var amount = Math.Max(0f, 0.55f - (_logFlashStep * 0.07f));
        _logBox.BackColor = Blend(Theme.LogSurface, Theme.Accent, amount);
        if (_logFlashStep >= 8)
        {
            _logFlashTimer.Stop();
            _logBox.BackColor = Theme.LogSurface;
        }
    }

    private static Color Blend(Color baseColor, Color accent, float amount)
    {
        amount = Math.Clamp(amount, 0f, 1f);
        return Color.FromArgb(
            baseColor.R + (int)((accent.R - baseColor.R) * amount),
            baseColor.G + (int)((accent.G - baseColor.G) * amount),
            baseColor.B + (int)((accent.B - baseColor.B) * amount));
    }

    private void StopAnimations()
    {
        _startupFadeTimer.Stop();
        _ambientTimer.Stop();
        _buildDotsTimer.Stop();
        _logFlashTimer.Stop();
        _pulseTimer.Stop();

        Opacity = 1.0;
        _activityBar.BackColor = Theme.SurfaceAlt;
        _buildButton.FlatAppearance.BorderColor = Theme.Border;
        _statusLabel.ForeColor = Theme.Text;
        _detectedLabel.ForeColor = Theme.MutedText;
        _logBox.BackColor = Theme.LogSurface;

    }

    private static ComboBox CreateOptionBox(params string[] options)
    {
        var box = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 5, 0, 5),
            Font = UiFonts.Regular(8.5f),
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            FlatStyle = FlatStyle.Flat
        };
        box.Items.AddRange(options);
        if (box.Items.Count > 0)
        {
            box.SelectedIndex = 0;
        }

        return box;
    }

    private static void ConfigureButton(Button button, string text)
    {
        button.Text = text;
            button.Dock = DockStyle.Fill;
            button.Height = 34;
            button.Margin = new Padding(8, 5, 0, 5);
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = Theme.Button;
            button.ForeColor = Theme.Text;
            button.Font = new Font("Segoe UI Semibold", 8.25f);
            button.Cursor = Cursors.Hand;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = Theme.Border;
        button.FlatAppearance.MouseOverBackColor = Theme.ButtonHover;
        button.FlatAppearance.MouseDownBackColor = Theme.ButtonPressed;
        button.EnabledChanged += (_, _) => ApplyButtonTheme(button);
        button.Paint += PaintDarkButton;
        ApplyButtonTheme(button);
    }




    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int attributeValue, int attributeSize);
    }

    private void BrowseLocalFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Choose a local project folder for Git-Build",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _urlBox.Text = dialog.SelectedPath;
            _preferences.LastProjectFolder = dialog.SelectedPath;
            SavePreferences();
        }
    }

    private static IReadOnlyList<ToolCheck> KnownToolChecks() =>
    [
        new("Git", "git", "Install Git for Windows.", true),
        new("Node.js", "node", "Install Node.js LTS.", true),
        new("npm", "npm", "Install Node.js LTS; npm ships with it.", true),
        new(".NET 8 SDK", "dotnet-sdk-8", "Install the .NET 8 SDK.", true),
        new(".NET 9 SDK", "dotnet-sdk-9", "Install the .NET 9 SDK for projects targeting net9.0.", true),
        new("Python", "python", "Install Python 3.12+ and enable PATH.", true),
        new("Java JDK", "java", "Install a JDK such as Temurin 21.", true),
        new("Maven", "mvn", "Install Apache Maven.", true),
        new("Gradle", "gradle", "Use the wrapper if present, or let Git-Build install Gradle locally.", true),
        new("Rust Cargo", "cargo", "Install Rust through rustup.", true),
        new("Go", "go", "Install Go.", true),
        new("CMake", "cmake", "Install CMake.", true),
        new("Docker", "docker", "Install Docker Desktop.", true),
        new("Ruby", "ruby", "Install Ruby with DevKit.", true),
        new("Bundler", "bundle", "Install Ruby Bundler.", true),
        new("MSVC C++ tools", "link.exe", "Install Visual Studio Build Tools with Desktop development with C++.", true),
        new("Android SDK", "android-sdk", "Install Android Studio or Android command-line tools and set ANDROID_HOME.", false)
    ];

    private void SetStatus(BuildStatus status, string message)
    {
        _statusLabel.Text = status switch
        {
            BuildStatus.Succeeded => "Success",
            BuildStatus.Failed => "Failed",
            BuildStatus.Cancelled => "Cancelled",
            _ => $"{status}: {message}"
        };

        _statusLabel.ForeColor = status switch
        {
            BuildStatus.Succeeded => Theme.Success,
            BuildStatus.Failed => Theme.ErrorText,
            BuildStatus.Cancelled => Theme.MutedText,
            BuildStatus.Building => Theme.Accent,
            BuildStatus.InstallingDependencies => Theme.Accent,
            BuildStatus.Detecting => Theme.Accent,
            _ => Theme.Text
        };
    }

    private static void OpenFolder(string folderPath)
    {
        var target = File.Exists(folderPath) ? $"/select,\"{folderPath}\"" : $"\"{folderPath}\"";
        Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = true });
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return $"{size:0.#} {units[unit]}";
    }
}


