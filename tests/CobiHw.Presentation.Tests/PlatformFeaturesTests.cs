using CobiHw.Presentation.Resources;
using CobiHw.Presentation.Settings;
using CobiHw.Presentation.Tests.Fakes;
using CobiHw.Presentation.Tests.History;
using Microsoft.Extensions.Time.Testing;

namespace CobiHw.Presentation.Tests;

/// <summary>
/// The settings window on a platform without some features: it shows what's there and leaves the rest of a shared
/// profile as it was.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class PlatformFeaturesTests : IDisposable
{
    private static readonly PlatformFeatures Linux = new(HostSystem.Linux);

    private readonly TestSettings _files = new();
    private readonly FakeHost _host = new() { Features = Linux, StartsWithSystem = true };
    private readonly FakeMonitor _monitor = new();

    public PlatformFeaturesTests() => Localization.Localizer.Instance.SetLanguage("en-US");

    public void Dispose() => _files.Dispose();

    [Fact]
    public void RestoreDefaults_ResetsWhatTheWindowShows_AndKeepsWhatItDoesNot()
    {
        using WidgetController controller = Create(new AppSettings
        {
            Mode = WidgetMode.Desktop,
            InteractionKey = InteractionKey.Alt,
            Display = new DisplaySettings { ShowFps = true, DetailedTooltip = false },
        });
        SettingsViewModel settings = controller.OpenSettings([], []);

        settings.SelectedTab = SettingsTab.General;
        settings.RestoreDefaultsCommand.Execute(null);
        settings.SelectedTab = SettingsTab.Display;
        settings.RestoreDefaultsCommand.Execute(null);
        settings.ApplyAll();

        Assert.Equal(WidgetMode.AlwaysOnTop, controller.Settings.Mode);
        Assert.True(controller.Settings.Display.DetailedTooltip);
        Assert.Equal(InteractionKey.Alt, controller.Settings.InteractionKey);
        Assert.True(controller.Settings.Display.ShowFps);
        Assert.True(_host.StartsWithSystem);
    }

    [Fact]
    public void Windows_RestoreDefaults_ResetsEverything()
    {
        _host.Features = PlatformFeatures.Windows;
        using WidgetController controller = Create(new AppSettings { InteractionKey = InteractionKey.Alt, Display = new DisplaySettings { ShowFps = true } });
        SettingsViewModel settings = controller.OpenSettings([], []);

        settings.SelectedTab = SettingsTab.General;
        settings.RestoreDefaultsCommand.Execute(null);
        settings.SelectedTab = SettingsTab.Display;
        settings.RestoreDefaultsCommand.Execute(null);

        Assert.Equal(InteractionKey.Ctrl, settings.InteractionKey);
        Assert.False(settings.StartWithWindows);
        Assert.False(settings.ShowFps);
    }

    [Fact]
    public void Opening_WithoutAMonitorChoice_KeepsTheSavedMonitor()
    {
        _host.CurrentMonitor = @"\\.\DISPLAY2";
        using WidgetController controller = Create(new AppSettings());
        SettingsViewModel settings = controller.OpenSettings([], []);

        Assert.Equal(@"\\.\DISPLAY2", settings.Monitor);
        Assert.False(settings.HasPendingChanges);
        Assert.Same(Linux, settings.Features);
    }

    [Fact]
    public void Texts_NameTheSystem_AndLeaveOutTheMissingKey()
    {
        using WidgetController linux = Create(new AppSettings());
        SettingsViewModel onLinux = linux.OpenSettings([], []);

        Assert.Equal(Strings.Disk_SystemLinux, onLinux.DiskOptions[0].Label);
        Assert.Equal(Strings.General_ThemeHintLinux, onLinux.ThemeHint);
        Assert.Equal(Strings.General_ClickThroughHintNoKey, onLinux.ClickThroughHint);
        Assert.Equal(Strings.Display_GpuHintLinux, onLinux.GpuHint);
        Assert.Equal(Strings.Network_PingHintLinux, onLinux.PingHint);
        Assert.Equal(HostSystem.Linux, linux.ViewModel.System);
        linux.CloseSettings();

        _host.Features = PlatformFeatures.Windows;
        using WidgetController windows = Create(new AppSettings());
        SettingsViewModel onWindows = windows.OpenSettings([], []);

        Assert.Equal(Strings.Disk_Windows, onWindows.DiskOptions[0].Label);
        Assert.Equal(Strings.General_ClickThroughHint, onWindows.ClickThroughHint);
        Assert.Equal(Strings.Network_ShowInternal, onWindows.ShowInternalLabel);
    }

    private WidgetController Create(AppSettings settings) =>
        new(_host, _monitor, _files.Store, settings, TestSettings.SpeedTest(), new FakeTimeProvider(), (_, _, _) => Task.FromResult<long?>(null));
}
