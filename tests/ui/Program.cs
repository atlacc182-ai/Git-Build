using GitBuild.App.UI;
using GitBuild.Core.Services;

internal static class Program
{
    private static IEnumerable<Control> Children(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Children(c).Prepend(c));

    [STAThread]
    private static int Main()
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        var root = Directory.CreateTempSubdirectory("git-build-ui-").FullName;
        try
        {
            var form = new MainForm(new TestPaths(root)) { StartPosition = FormStartPosition.Manual, Location = new(-5000, -5000) };
            Control.CheckForIllegalCrossThreadCalls = true;
            Exception? failure = null;
            form.Shown += (_, _) => form.BeginInvoke(() =>
            {
                try { Exercise(form, root); }
                catch (Exception ex) { failure = ex; }
                finally { form.Close(); }
            });
            Application.Run(form);
            if (failure != null) throw new InvalidOperationException("Smoke test failed.", failure);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            foreach (var path in Directory.EnumerateFiles(root, "*.log")) Console.WriteLine(File.ReadAllText(path));
            return 1;
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Exercise(MainForm form, string root)
    {
        var controls = Children(form).ToArray();
        Button Button(string name) => controls.OfType<Button>().Single(b => b.Text == name);
        void Wait(Func<bool> ready)
        {
            var limit = DateTime.UtcNow.AddSeconds(90);
            while (!ready())
            {
                Application.DoEvents();
                Thread.Sleep(20);
                if (DateTime.UtcNow > limit) throw new TimeoutException("UI did not update: " +
                    string.Join(", ", controls.OfType<Label>().Where(l => l.Visible).Select(l => l.Text)) +
                    Environment.NewLine + controls.OfType<RichTextBox>().Single().Text);
            }
        }
        foreach (var size in new[] { new Size(860, 560), new Size(1280, 800) })
        {
            form.Size = size;
            foreach (var name in new[] { "Queue", "Logs", "Artifacts", "History", "Settings", "Dashboard" })
            {
                Button(name).PerformClick();
                Application.DoEvents();
                foreach (var b in controls.OfType<Button>().Where(b => b.Visible))
                    if (b.Height < b.Font.Height || b.Width < TextRenderer.MeasureText(b.Text, b.Font).Width)
                        throw new Exception("Clipped: " + b.Text);
                if (name == "Settings")
                {
                    var box = controls.OfType<CheckBox>().Single(b => b.Text == "Animations");
                    if (!box.Visible) throw new Exception("Settings missing");
                    box.Checked = false;
                }
                if (Environment.GetEnvironmentVariable("GIT_BUILD_CAPTURE") is { } output && size.Width == 1280)
                {
                    using var bitmap = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
                    bitmap.Save(Path.Combine(output, name + ".png"));
                }
            }
            Console.WriteLine("PASS navigation and button sizes " + size);
        }
        File.WriteAllText(Path.Combine(root, "Makefile"), "all:\n\techo ok");
        controls.OfType<TextBox>().Single(t => t.PlaceholderText == "Local project folder").Text = root;
        Wait(() => controls.OfType<Label>().Any(l => l.Text.StartsWith("Readiness ")));
        Button("Add to queue").PerformClick();
        if (!controls.OfType<DataGridView>().Any(g => g.Visible && g.Rows.Count == 1)) throw new Exception("Queue not updated");
        using var timer = new System.Windows.Forms.Timer { Interval = 100 };
        var reviewed = false;
        var limit = DateTime.UtcNow.AddSeconds(20);
        timer.Tick += (_, _) =>
        {
            if (DateTime.UtcNow > limit) throw new TimeoutException("No review dialog");
            if (Application.OpenForms.Cast<Form>().FirstOrDefault(f => f != form) is not { } dialog) return;
            if (!dialog.Text.StartsWith("Review build")) throw new Exception(dialog.Text);
            reviewed = Children(dialog).OfType<DataGridView>().Single().RowCount >= 1;
            dialog.DialogResult = DialogResult.Cancel;
        };
        timer.Start();
        Button("Run queue").PerformClick();
        Wait(() => reviewed && Button("Run queue").Enabled);
        timer.Stop();
        Console.WriteLine("PASS scan, queue, review and decline");
        File.Delete(Path.Combine(root, "Makefile"));
        File.WriteAllText(Path.Combine(root, "Sample.csproj"), """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><NuGetAudit>false</NuGetAudit></PropertyGroup></Project>""");
        File.WriteAllText(Path.Combine(root, "Sample.cs"), "public class Example { }");
        Button("Settings").PerformClick();
        controls.OfType<CheckBox>().Single(c => c.Text == "Desktop completion notifications").Checked = false;
        Button("Dashboard").PerformClick();
        using var approve = new System.Windows.Forms.Timer { Interval = 200 };
        var approved = false;
        approve.Tick += (_, _) =>
        {
            if (Application.OpenForms.Cast<Form>().FirstOrDefault(f => f != form) is not { } dialog) return;
            Console.WriteLine("Dialog: " + dialog.Text);
            var text = dialog.Text.StartsWith("Review build") ? "Check and review" :
                dialog.Text == "Authorize local build" ? "Approve commands and changes" : throw new Exception(dialog.Text);
            if (dialog.Text == "Authorize local build") approved = true;
            Children(dialog).OfType<Button>().Single(b => b.Text == text).PerformClick();
        };
        approve.Start();
        Button("Review build").PerformClick();
        Console.WriteLine("Build requested: " + string.Join(", ", controls.OfType<Label>().Where(l => l.Visible).Select(l => l.Text)));
        Wait(() => approved && Button("Review build").Enabled);
        approve.Stop();
        Console.WriteLine("Run returned");
        Button("History").PerformClick();
        if (!controls.OfType<DataGridView>().Any(g => g.Visible && g.Rows.Count == 1 && g.Rows[0].Cells[3].Value?.ToString() == "Success"))
            throw new Exception("No successful history row: " + controls.OfType<RichTextBox>().Single().Text);
        Button("View files").PerformClick();
        if (!controls.OfType<DataGridView>().Any(g => g.Visible && g.Rows.Cast<DataGridViewRow>().Any(r => r.Cells[0].Value?.ToString() == "Sample.dll")))
            throw new Exception("Sample.dll was not displayed.");
        Console.WriteLine("PASS approved .NET build, history and artifacts");
        Application.DoEvents();
    }

    private sealed class TestPaths(string root) : IAppPaths
    {
        public string LogsDirectory => root;
        public string SettingsDirectory => root;
        public string RepositoriesDirectory => root;
    }
}
