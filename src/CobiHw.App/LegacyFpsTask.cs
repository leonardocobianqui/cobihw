using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace CobiHw.App;

/// <summary>
/// The scheduled task that versions up to 1.3.0 created to start the app as administrator for FPS. Anything running as
/// the user could replace the .exe in its folder and start the task, so this version never runs it: it only finds and
/// deletes it, through <see cref="FpsPermission"/>.
/// </summary>
internal static class LegacyFpsTask
{
    /// <summary>The task started the app with this argument; this version exits when it sees it.</summary>
    public const string LaunchArgument = "--settings";

    // Name used before the task included the user SID.
    private const string SharedName = "cobihw";
    // COM Task Scheduler, used only to look for the task.
    private const string TaskServiceProgId = "Schedule.Service";

    /// <summary>True when this run was started by the task.</summary>
    /// <param name="arguments">Command-line arguments.</param>
    public static bool IsItsLaunch(string[] arguments) => arguments.Contains(LaunchArgument);

    /// <summary>True when the account still has a task from an earlier version.</summary>
    /// <param name="user">SID of the account.</param>
    public static bool ExistsFor(string user) => Names(user).Any(Exists);

    /// <summary>Deletes the account's tasks; needs administrator rights.</summary>
    /// <param name="user">SID of the account.</param>
    /// <returns>True when none is left.</returns>
    public static bool Delete(string user) =>
        Names(user).Where(Exists).All(name => RunSchtasks("/Delete", "/TN", name, "/F")) && !ExistsFor(user);

    /// <summary>Names the task had: one per account, named by SID, and before that a single one.</summary>
    /// <param name="user">SID of the account.</param>
    internal static IReadOnlyList<string> Names(string user) => [$"cobihw-{user}", SharedName];

    // Looks the task up through COM; false when it doesn't exist or can't be read.
    private static bool Exists(string name)
    {
        if (Type.GetTypeFromProgID(TaskServiceProgId) is not Type serviceType)
        {
            return false;
        }

        try
        {
            dynamic service = Activator.CreateInstance(serviceType)!;
            service.Connect();
            _ = service.GetFolder(@"\").GetTask(name);
            return true;
        }
        catch (Exception exception) when (exception is COMException or FileNotFoundException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Runs schtasks.exe without a window and waits for it.
    private static bool RunSchtasks(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("schtasks.exe did not start.");
        process.WaitForExit();
        return process.ExitCode == 0;
    }
}
