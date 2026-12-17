using System.Xml.Linq;
using GitBuild.Core.Models;
using GitBuild.Infrastructure.Paths;

namespace GitBuild.Infrastructure.Build;

public static class SandboxExport
{
    // Export only. Nothing is executed on the host or automatically on Sandbox startup.
    public static void Save(BuildPlan plan, string destination)
    {
        var root = ProjectFiles.Root(plan.Root);
        if (root.Contains('%') || ProjectFiles.Inside(root, destination)) throw new IOException("Choose a destination outside the project. Variable paths are not supported.");
        var instructions = Path.ChangeExtension(destination, ".txt");
        if (File.Exists(instructions)) throw new IOException("Choose a new filename; the companion instructions already exist.");
        var config = new XElement("Configuration",
            new XElement("Networking", "Disable"), new XElement("VGpu", "Disable"),
            new XElement("ClipboardRedirection", "Disable"), new XElement("AudioInput", "Disable"),
            new XElement("MappedFolders", new XElement("MappedFolder", new XElement("HostFolder", root),
                new XElement("SandboxFolder", @"C:\ProjectSource"), new XElement("ReadOnly", "true"))));
        File.WriteAllLines(instructions, new[] {
            "Inside Windows Sandbox, copy C:\\ProjectSource to C:\\Work. Review the commands and run manually from the indicated folders.",
            "No network, clipboard or host tools are shared. Supply offline tools in the project if needed. Results disappear when the guest closes."
        }.Concat(plan.Steps.Where(s => s.Enabled).Select(s => BuildSession.Describe(s.Command).Replace(root, @"C:\Work", StringComparison.OrdinalIgnoreCase))));
        config.Save(destination);
    }
}
