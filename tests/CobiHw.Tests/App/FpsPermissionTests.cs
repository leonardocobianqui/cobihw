using System.Security.Principal;
using CobiHw.App;

namespace CobiHw.Tests.App;

/// <summary>Command line of the elevated step that changes the FPS permission, and the names of the earlier versions' task.</summary>
[Collection(AppState.Name)]
public sealed class FpsPermissionTests
{
    private const string User = "S-1-5-21-1004336348-1177238915-682003330-1001";

    // The step enum is internal to the app, so the theories take its name.
    [Theory]
    [InlineData(nameof(FpsPermissionStep.Grant), "--fps-permission grant " + User)]
    [InlineData(nameof(FpsPermissionStep.Clean), "--fps-permission clean " + User)]
    [InlineData(nameof(FpsPermissionStep.Revoke), "--fps-permission revoke " + User)]
    public void Arguments_NameTheStepAndTheAccount(string step, string expected) =>
        Assert.Equal(expected, FpsPermission.Arguments(Enum.Parse<FpsPermissionStep>(step), User));

    [Theory]
    [InlineData(nameof(FpsPermissionStep.Grant))]
    [InlineData(nameof(FpsPermissionStep.Clean))]
    [InlineData(nameof(FpsPermissionStep.Revoke))]
    public void TryParseStep_ReadsWhatArgumentsWrote(string stepName)
    {
        FpsPermissionStep step = Enum.Parse<FpsPermissionStep>(stepName);
        string[] arguments = FpsPermission.Arguments(step, User).Split(' ');

        Assert.True(FpsPermission.TryParseStep(arguments, out bool requested, out FpsPermissionStep parsed, out SecurityIdentifier? user));
        Assert.True(requested);
        Assert.Equal(step, parsed);
        Assert.Equal(User, user.Value);
    }

    [Fact]
    public void TryParseStep_NormalLaunch_IsNotARequest()
    {
        Assert.False(FpsPermission.TryParseStep([], out bool requested, out _, out _));
        Assert.False(requested);
        Assert.False(FpsPermission.TryRunStep([], out _));
    }

    // Requested but invalid: the elevated run has to exit without touching anything, never go on to open the widget.
    [Theory]
    [InlineData("--fps-permission")]
    [InlineData("--fps-permission grant")]
    [InlineData("--fps-permission add " + User)]
    [InlineData("--fps-permission 0 " + User)]
    [InlineData("--fps-permission 7 " + User)]
    [InlineData("--fps-permission grant not-a-sid")]
    [InlineData("--fps-permission grant S-1-5-32-559")]
    [InlineData("--fps-permission grant S-1-5-18")]
    public void TryParseStep_InvalidRequest_IsRequestedButRejected(string commandLine)
    {
        string[] arguments = commandLine.Split(' ');

        Assert.False(FpsPermission.TryParseStep(arguments, out bool requested, out _, out SecurityIdentifier? user));
        Assert.True(requested);
        Assert.Null(user);

        Assert.True(FpsPermission.TryRunStep(arguments, out int exitCode));
        Assert.Equal(1, exitCode);
    }

    [Fact]
    public void LegacyTaskNames_PerAccountAndShared() =>
        Assert.Equal(["cobihw-" + User, "cobihw"], LegacyFpsTask.Names(User));

    [Fact]
    public void LegacyTaskLaunch_IsRecognizedByItsArgument()
    {
        Assert.True(LegacyFpsTask.IsItsLaunch(["--settings", @"C:\cobihw\cobihw.settings.json"]));
        Assert.False(LegacyFpsTask.IsItsLaunch([]));
    }
}
