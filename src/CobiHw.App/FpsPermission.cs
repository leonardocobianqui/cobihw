using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Security.Principal;
using CobiHw.App.Interop;

namespace CobiHw.App;

/// <summary>What the elevated step does.</summary>
internal enum FpsPermissionStep
{
    /// <summary>Adds the account to Performance Log Users and deletes the earlier versions' task.</summary>
    Grant,

    /// <summary>Only deletes the earlier versions' task.</summary>
    Clean,

    /// <summary>Removes the account from Performance Log Users and deletes the earlier versions' task.</summary>
    Revoke,
}

/// <summary>How a request for the elevated step ended.</summary>
internal enum FpsPermissionResult
{
    /// <summary>The account was added to the group; it applies from the next sign-in.</summary>
    Granted,

    /// <summary>The account was already in the group, by the app or by someone else.</summary>
    AlreadyGranted,

    /// <summary>The cleanup or the removal is done.</summary>
    Done,

    /// <summary>The UAC prompt was declined.</summary>
    Declined,

    /// <summary>The step ran and failed, or couldn't start.</summary>
    Failed,
}

/// <summary>
/// Permission to read FPS. Windows lets members of the Performance Log Users group run event trace sessions, the kind
/// FPS uses, so the app never needs administrator rights to measure it: one elevated step adds the account to the group,
/// and the membership applies from the next sign-in.
/// </summary>
/// <remarks>
/// The elevated step is this .exe started with <see cref="Argument"/>. It changes the group membership, deletes the
/// scheduled task earlier versions created, and exits: it loads no settings, opens no window and uses no network.
/// The account goes on the command line as a SID, because an administrator may approve the prompt for a standard
/// account, and the step then runs as the administrator.
/// </remarks>
internal static class FpsPermission
{
    /// <summary>Starts the elevated step; followed by the step and the account's SID.</summary>
    public const string Argument = "--fps-permission";

    // Exit codes of the elevated step.
    private const int StepDone = 0;
    private const int StepFailed = 1;
    private const int StepAlreadyMember = 2;

    // ERROR_CANCELLED: the UAC prompt was declined.
    private const int ErrorCancelled = 1223;

    private static readonly SecurityIdentifier PerformanceLogUsers = new(WellKnownSidType.BuiltinPerformanceLoggingUsersSid, null);

    /// <summary>True when this sign-in already carries the group, so FPS can start.</summary>
    public static bool InCurrentSignIn()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(PerformanceLogUsers);
    }

    /// <summary>SID of the account running the app.</summary>
    public static string CurrentUser()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException("The current account has no SID.");
    }

    /// <summary>Command line of the elevated step.</summary>
    /// <param name="step">What it does.</param>
    /// <param name="user">SID of the account it applies to.</param>
    public static string Arguments(FpsPermissionStep step, string user) =>
        $"{Argument} {step.ToString().ToLowerInvariant()} {user}";

    /// <summary>Runs the elevated step through a UAC prompt and waits for it.</summary>
    /// <param name="step">What it does, for the account running the app.</param>
    public static async Task<FpsPermissionResult> RequestAsync(FpsPermissionStep step)
    {
        var startInfo = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException("The executable path is not available."))
        {
            Arguments = Arguments(step, CurrentUser()),
            UseShellExecute = true,
            Verb = "runas",
        };

        try
        {
            using Process? process = Process.Start(startInfo);

            if (process is null)
            {
                return FpsPermissionResult.Failed;
            }

            await process.WaitForExitAsync();

            return process.ExitCode switch
            {
                StepDone => step == FpsPermissionStep.Grant ? FpsPermissionResult.Granted : FpsPermissionResult.Done,
                StepAlreadyMember => FpsPermissionResult.AlreadyGranted,
                _ => FpsPermissionResult.Failed,
            };
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == ErrorCancelled)
        {
            return FpsPermissionResult.Declined;
        }
    }

    /// <summary>Runs the elevated step when the command line asks for it.</summary>
    /// <param name="arguments">Command-line arguments.</param>
    /// <param name="exitCode">The step's result, for the process exit code.</param>
    /// <returns>True when this run is the elevated step, so the app must exit with <paramref name="exitCode"/>.</returns>
    public static bool TryRunStep(string[] arguments, out int exitCode)
    {
        exitCode = StepFailed;

        if (!TryParseStep(arguments, out bool requested, out FpsPermissionStep step, out SecurityIdentifier? user))
        {
            return requested;
        }

        exitCode = RunStep(step, user);
        return true;
    }

    /// <summary>Reads the step and the account from the command line.</summary>
    /// <param name="arguments">Command-line arguments.</param>
    /// <param name="requested">True when <see cref="Argument"/> is present, even if what follows is invalid.</param>
    /// <param name="step">The step.</param>
    /// <param name="user">The account.</param>
    /// <returns>True when both are valid.</returns>
    internal static bool TryParseStep(string[] arguments, out bool requested, out FpsPermissionStep step, [NotNullWhen(true)] out SecurityIdentifier? user)
    {
        int index = Array.IndexOf(arguments, Argument);
        requested = index >= 0;
        step = default;
        user = null;

        return requested
            && index + 2 < arguments.Length
            && Enum.TryParse(arguments[index + 1], ignoreCase: true, out step)
            && Enum.IsDefined(step)
            && !int.TryParse(arguments[index + 1], out _)
            && TryParseSid(arguments[index + 2], out user);
    }

    // Only an account SID passes: a group or a service account would be the wrong target, and a rejected one never
    // leaves the method.
    private static bool TryParseSid(string text, [NotNullWhen(true)] out SecurityIdentifier? sid)
    {
        sid = null;
        SecurityIdentifier parsed;

        try
        {
            parsed = new SecurityIdentifier(text);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (!parsed.IsAccountSid())
        {
            return false;
        }

        sid = parsed;
        return true;
    }

    // The task goes first: it's what makes the earlier versions unsafe, whatever happens to the group.
    private static int RunStep(FpsPermissionStep step, SecurityIdentifier user)
    {
        if (!LegacyFpsTask.Delete(user.Value))
        {
            return StepFailed;
        }

        return step switch
        {
            FpsPermissionStep.Grant => ChangeMembership(user, add: true) switch
            {
                Netapi32.Success => StepDone,
                Netapi32.MemberInGroup => StepAlreadyMember,
                _ => StepFailed,
            },
            FpsPermissionStep.Revoke => ChangeMembership(user, add: false) is Netapi32.Success or Netapi32.MemberNotInGroup ? StepDone : StepFailed,
            _ => StepDone,
        };
    }

    // The group is named in the Windows display language ("Performance Log Users", "Usuários de log de desempenho"…),
    // so its name comes from its well-known SID. Each entry of LOCALGROUP_MEMBERS_INFO_0 is a pointer to a SID.
    private static int ChangeMembership(SecurityIdentifier user, bool add)
    {
        string qualified = ((NTAccount)PerformanceLogUsers.Translate(typeof(NTAccount))).Value;
        string group = qualified[(qualified.IndexOf('\\') + 1)..];

        byte[] sid = new byte[user.BinaryLength];
        user.GetBinaryForm(sid, 0);
        GCHandle sidHandle = GCHandle.Alloc(sid, GCHandleType.Pinned);

        try
        {
            nint[] entries = [sidHandle.AddrOfPinnedObject()];
            GCHandle entriesHandle = GCHandle.Alloc(entries, GCHandleType.Pinned);

            try
            {
                return add
                    ? Netapi32.NetLocalGroupAddMembers(null, group, 0, entriesHandle.AddrOfPinnedObject(), 1)
                    : Netapi32.NetLocalGroupDelMembers(null, group, 0, entriesHandle.AddrOfPinnedObject(), 1);
            }
            finally
            {
                entriesHandle.Free();
            }
        }
        finally
        {
            sidHandle.Free();
        }
    }
}
