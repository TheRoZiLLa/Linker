using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;

namespace MouseBridge;

/// <summary>Starts the program at sign-in through Task Scheduler, the only way to start elevated without a UAC prompt.</summary>
internal static class Autostart
{
    private const string TaskName = "MouseBridge";

    // Program Files is writable only by administrators. Elsewhere, any program could swap the file and gain admin rights.
    private static readonly string InstallFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MouseBridge");

    public static bool IsEnabled() => RunSchtasks("/query", "/tn", TaskName).ExitCode == 0;

    public static void Enable()
    {
        string source = Environment.ProcessPath!;
        string target = Path.Combine(InstallFolder, "MouseBridge.exe");
        Directory.CreateDirectory(InstallFolder);
        if (!source.Equals(target, StringComparison.OrdinalIgnoreCase)) File.Copy(source, target, overwrite: true);

        string definition = Path.Combine(InstallFolder, "task.xml");
        File.WriteAllText(definition, TaskXml(target, WindowsIdentity.GetCurrent().User!.Value), Encoding.Unicode);
        Check(RunSchtasks("/create", "/tn", TaskName, "/xml", definition, "/f"));
        File.Delete(definition);
    }

    public static void Disable()
    {
        if (IsEnabled()) Check(RunSchtasks("/delete", "/tn", TaskName, "/f"));
    }

    internal static string TaskXml(string program, string user)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        // The defaults would stop the program on battery power and after three days.
        return new XElement(ns + "Task", new XAttribute("version", "1.2"),
            new XElement(ns + "Triggers", new XElement(ns + "LogonTrigger", new XElement(ns + "UserId", user))),
            new XElement(ns + "Principals", new XElement(ns + "Principal", new XAttribute("id", "Author"),
                new XElement(ns + "UserId", user),
                new XElement(ns + "LogonType", "InteractiveToken"),
                new XElement(ns + "RunLevel", "HighestAvailable"))),
            new XElement(ns + "Settings",
                new XElement(ns + "DisallowStartIfOnBatteries", false),
                new XElement(ns + "StopIfGoingOnBatteries", false),
                new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                new XElement(ns + "Priority", 4)), // Normal priority: the default of 7 makes the mouse lag.
            new XElement(ns + "Actions", new XAttribute("Context", "Author"),
                new XElement(ns + "Exec", new XElement(ns + "Command", program)))).ToString();
    }

    private static void Check((int ExitCode, string Error) result)
    {
        if (result.ExitCode != 0) throw new Win32Exception(result.ExitCode, result.Error);
    }

    private static (int ExitCode, string Error) RunSchtasks(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
        {
            CreateNoWindow = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start)!;
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, error.Trim());
    }
}
