using System.Collections.Concurrent;
using CobiHw.Core;
using CobiHw.Presentation.History;
using CobiHw.Presentation.Settings;
using CobiHw.Presentation.Tests.Fakes;
using Microsoft.Extensions.Time.Testing;

namespace CobiHw.Presentation.Tests;

public sealed class WidgetControllerTests : IDisposable
{
    // Generous: only a broken loop gets anywhere near it.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);
    private const long RoundTrip = 12;
    // Fixed offset, no daylight saving: the day changes exactly at local midnight.
    private static readonly TimeZoneInfo SaoPaulo = TimeZoneInfo.CreateCustomTimeZone("BRT", TimeSpan.FromHours(-3), "BRT", "BRT");
    private static readonly Guid Wifi = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly TestSettings _files = new();
    private readonly FakeHost _host = new();
    private readonly FakeMonitor _monitor = new();
    private readonly FakeTimeProvider _time = new();
    private readonly ConcurrentQueue<string> _pings = new();
    private Func<string, Task<long?>> _reply = _ => Task.FromResult<long?>(RoundTrip);

    public void Dispose() => _files.Dispose();

    [Fact]
    public void ChangeMode_AppliesIt_RefreshesTheTray_AndSaves()
    {
        using WidgetController controller = Create();

        controller.ChangeMode(WidgetMode.Desktop);

        Assert.Equal(WidgetMode.Desktop, _host.Mode);
        Assert.Equal(1, _host.TrayRefreshes);
        Assert.Equal(WidgetMode.Desktop, _files.Saved().Mode);
    }

    [Fact]
    public void ChangeLayout_ShowsIt_AndSaves()
    {
        using WidgetController controller = Create();

        controller.ChangeLayout(ViewLayout.CompactVertical);

        Assert.Equal(ViewLayout.CompactVertical, controller.ViewModel.Layout);
        Assert.Equal(1, _host.TrayRefreshes);
        Assert.Equal(ViewLayout.CompactVertical, _files.Saved().Layout);
    }

    [Theory]
    [InlineData(ViewLayout.Full, ViewLayout.CompactHorizontal)]
    [InlineData(ViewLayout.CompactHorizontal, ViewLayout.CompactVertical)]
    [InlineData(ViewLayout.CompactVertical, ViewLayout.Full)]
    public void CycleLayout_GoesThroughTheThreeLayouts(ViewLayout current, ViewLayout next)
    {
        using WidgetController controller = Create(new AppSettings { Layout = current });

        controller.CycleLayout();

        Assert.Equal(next, controller.Settings.Layout);
    }

    [Fact]
    public void ChangeClickThrough_KeepsTheInteractionKey()
    {
        using WidgetController controller = Create(new AppSettings { InteractionKey = InteractionKey.Shift });

        controller.ChangeClickThrough(true);

        Assert.Equal((true, InteractionKey.Shift), _host.ClickThrough);
        Assert.True(_files.Saved().ClickThrough);
    }

    [Fact]
    public void ChangeScale_KeepsItInTheAppearance()
    {
        using WidgetController controller = Create();

        controller.ChangeScale(150);

        Assert.Equal(150, _files.Saved().Appearance.Scale);
    }

    [Fact]
    public void ResetNetworkSession_StartsTheChosenDeviceOver()
    {
        var device = Guid.NewGuid();
        using WidgetController controller = Create(new AppSettings { Network = new NetworkSettings { DefaultDevice = new NetworkDeviceRef(device, "eth0") } });

        controller.ResetNetworkSession();

        Assert.Equal(1, _monitor.Resets);
        Assert.Equal(device, _monitor.ResetDevice);
    }

    [Fact]
    public void Save_KeepsThePixelPosition_AndDropsTheOldDipPosition()
    {
        _host.Position = new WidgetPosition(300, 400);
        using WidgetController controller = Create(new AppSettings { WindowLeft = 10, WindowTop = 20 });

        controller.Save();

        AppSettings saved = _files.Saved();
        Assert.Equal((300, 400), (saved.WindowX, saved.WindowY));
        Assert.Null(saved.WindowLeft);
        Assert.Null(saved.WindowTop);
        Assert.Equal(_monitor.Session.ReceivedBytes, saved.NetworkSession?.ReceivedBytes);
    }

    [Fact]
    public void Save_WithoutAWindow_KeepsTheSavedPosition()
    {
        using WidgetController controller = Create(new AppSettings { WindowX = 5, WindowY = 6 });

        controller.Save();

        AppSettings saved = _files.Saved();
        Assert.Equal((5, 6), (saved.WindowX, saved.WindowY));
    }

    [Fact]
    public void ApplySavedSettings_SendsTheGeneralTabToTheHost_AndReportsTheChange()
    {
        using WidgetController controller = Create();
        SettingsChange? change = null;
        controller.SettingsApplied += (_, applied) => change = applied;
        var general = new GeneralSettings
        {
            Theme = AppTheme.Dark,
            Mode = WidgetMode.Desktop,
            SnapToEdges = false,
            PositionLocked = true,
            ClickThrough = true,
            InteractionKey = InteractionKey.Alt,
            StartWithWindows = true,
            Monitor = "DISPLAY2",
        };

        controller.ApplySavedSettings(new SavedSettings(new DisplaySettings { ShowFps = true }, new ColorSettings(), new NetworkSettings(), new AppearanceSettings { Scale = 125 }, general));

        Assert.Equal(AppTheme.Dark, _host.Theme);
        Assert.Equal(WidgetMode.Desktop, _host.Mode);
        Assert.False(_host.SnapToEdges);
        Assert.True(_host.PositionLocked);
        Assert.Equal((true, InteractionKey.Alt), _host.ClickThrough);
        Assert.True(_host.StartsWithSystem);
        Assert.Equal("DISPLAY2", _host.MovedTo);
        Assert.Equal(125, _host.Scale);
        Assert.NotNull(change);
        Assert.False(change.Before.Display.ShowFps);
        Assert.True(change.After.Display.ShowFps);
        Assert.Equal(125, _files.Saved().Appearance.Scale);
    }

    [Fact]
    public void ApplySavedSettings_WithTheSameMode_DoesNotSendItAgain()
    {
        using WidgetController controller = Create();

        controller.ApplySavedSettings(new SavedSettings(new DisplaySettings(), new ColorSettings(), new NetworkSettings(), new AppearanceSettings(), new GeneralSettings()));

        Assert.Equal(0, _host.ModeCalls);
    }

    [Fact]
    public void ClosingTheSettings_EndsTheAppearancePreview()
    {
        using WidgetController controller = Create();
        controller.OpenSettings([], []);

        controller.PreviewAppearance(new AppearancePreview(new AppearanceSettings { Scale = 150 }, new ColorSettings()));
        Assert.Equal(150, _host.Scale);
        Assert.Equal(1.5, controller.ViewModel.Scale);

        controller.CloseSettings();
        Assert.Equal(AppearanceSettings.DefaultScale, _host.Scale);
        Assert.Equal(1, controller.ViewModel.Scale);
        Assert.Null(controller.SettingsViewModel);
    }

    [Fact]
    public void CommitAppearance_SurvivesClosingTheSettings()
    {
        using WidgetController controller = Create();
        controller.OpenSettings([], []);

        controller.CommitAppearance(new AppearancePreview(new AppearanceSettings { Scale = 150 }, new ColorSettings()));
        controller.CloseSettings();

        Assert.Equal(150, _host.Scale);
        Assert.Equal(150, _files.Saved().Appearance.Scale);
    }

    [Fact]
    public void RejectFps_WithoutTheSettingsWindow_TurnsFpsOff_AndLeavesTheNoticeToTheApp()
    {
        using WidgetController controller = Create(new AppSettings { Display = new DisplaySettings { ShowFps = true } });

        bool explained = controller.RejectFps("Fps_Denied");

        Assert.False(explained);
        Assert.False(_files.Saved().Display.ShowFps);
    }

    [Fact]
    public void RejectFps_WithTheSettingsWindowOpen_ExplainsItThere()
    {
        using WidgetController controller = Create(new AppSettings { Display = new DisplaySettings { ShowFps = true } });
        controller.OpenSettings([], []);

        Assert.True(controller.RejectFps("Fps_Denied"));
    }

    [Fact]
    public void ExplainFps_WithoutTheSettingsWindow_KeepsFpsOn_AndLeavesTheNoticeToTheApp()
    {
        using WidgetController controller = Create(new AppSettings { Display = new DisplaySettings { ShowFps = true } });

        Assert.False(controller.ExplainFps("Fps_SignInPending"));
        Assert.True(controller.Settings.Display.ShowFps);
    }

    [Fact]
    public void ExplainFps_WithTheSettingsWindowOpen_KeepsFpsCheckedAndExplainsWhy()
    {
        using WidgetController controller = Create(new AppSettings { Display = new DisplaySettings { ShowFps = true } });
        controller.OpenSettings([], []);

        Assert.True(controller.ExplainFps("Fps_SignInPending"));
        Assert.True(controller.SettingsViewModel!.ShowFps);
        Assert.True(controller.SettingsViewModel.HasFpsNotice);
    }

    [Fact]
    public void AddedToPerformanceLogUsers_IsSavedAndReadBack()
    {
        using WidgetController controller = Create(new AppSettings { AddedToPerformanceLogUsers = true });
        controller.Save();

        Assert.True(_files.Saved().AddedToPerformanceLogUsers);
    }

    [Fact]
    public async Task Start_ReadsTheHardwareEverySecond_AndKeepsTheTrayTooltipCurrent()
    {
        using WidgetController controller = Create();
        var sampled = new TaskCompletionSource<HardwareSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        controller.Sampled += (_, snapshot) => sampled.TrySetResult(snapshot);

        controller.Start();
        Assert.Equal(0, _monitor.Samples);
        Assert.Equal(1, _host.TrayRefreshes);

        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Same(FakeMonitor.Reading, await sampled.Task.WaitAsync(Patience, TestContext.Current.CancellationToken));
        Assert.Equal(controller.ViewModel.TrayText, _host.TrayTooltip);
    }

    [Fact]
    public async Task Start_PingsRightAway_ThenEveryFiveSeconds()
    {
        using WidgetController controller = Create(Pinging("1.1.1.1"));

        controller.Start();
        Assert.Equal(["1.1.1.1"], _pings);
        Assert.Equal(DisplayFormat.Milliseconds(RoundTrip), controller.ViewModel.PingText);

        _time.Advance(TimeSpan.FromSeconds(5));

        await Eventually(() => _pings.Count == 2);
    }

    [Fact]
    public async Task PingReply_ForAHostChangedMeanwhile_IsDropped()
    {
        var firstReply = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _reply = host => host == "1.1.1.1" ? firstReply.Task : new TaskCompletionSource<long?>().Task;
        AppSettings settings = Pinging("1.1.1.1");
        using WidgetController controller = Create(settings);
        controller.Start();
        string before = controller.ViewModel.PingText;

        settings.Network = settings.Network with { PingHost = "8.8.8.8" };
        firstReply.SetResult(RoundTrip);
        _time.Advance(TimeSpan.FromSeconds(5));

        // The second ping only starts once the loop has finished with the first reply.
        await Eventually(() => _pings.Count == 2);
        Assert.Equal(before, controller.ViewModel.PingText);
    }

    [Fact]
    public async Task Start_SavesEveryMinute()
    {
        _host.Position = new WidgetPosition(40, 50);
        using WidgetController controller = Create();

        controller.Start();
        Assert.Null(_files.Saved().WindowX);

        _time.Advance(TimeSpan.FromMinutes(1));

        await Eventually(() => _files.Saved().WindowX == 40);
    }

    [Fact]
    public void Stop_EndsTheLoops_AndSaves()
    {
        _host.Position = new WidgetPosition(7, 8);
        using WidgetController controller = Create();
        controller.Start();

        controller.Stop(TimeSpan.Zero);
        _time.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(7, _files.Saved().WindowX);
        Assert.Equal(0, _monitor.Samples);
    }

    [Fact]
    public async Task Sampling_RecordsTheUsageOnTheLocalDay_AndTheNextDayStartsAtMidnight()
    {
        StartAt(new DateTimeOffset(2026, 12, 15, 23, 59, 58, TimeSpan.FromHours(-3)));
        using WidgetController controller = Create();
        controller.Start();

        _monitor.Move(Usage(100));
        await NextSample(controller);
        _monitor.Move(Usage(7));
        await NextSample(controller);

        Assert.Equal(100UL, controller.NetworkHistory.On(new DateOnly(2026, 12, 15), null).Received);
        Assert.Equal(7UL, controller.NetworkHistory.On(new DateOnly(2026, 12, 16), Wifi).Received);
    }

    [Fact]
    public void Save_WritesTheHistory_WithTheUsageNoSampleHandedOverYet()
    {
        StartAt(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.FromHours(-3)));
        using WidgetController controller = Create();
        _monitor.Move(Usage(300));

        controller.Save();

        Assert.Equal(300UL, SavedHistory().On(new DateOnly(2026, 12, 15), null).Received);
        Assert.Equal(_monitor.Session.ReceivedBytes, _files.Saved().NetworkSession?.ReceivedBytes);
    }

    [Fact]
    public void Save_WhenTheSettingsCannotBeWritten_LeavesTheHistoryForTheNextSave()
    {
        using WidgetController controller = Create();
        _monitor.Move(Usage(300));

        using (new FileStream(_files.Store.FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            controller.Save();
            Assert.False(File.Exists(HistoryFile));
        }

        controller.Save();
        Assert.Equal(300UL, SavedHistory().Days.Single().Total.Received);
    }

    [Fact]
    public void History_SavedBefore_KeepsGrowing()
    {
        using (WidgetController first = Create())
        {
            _monitor.Move(Usage(10));
            first.Save();
        }

        using WidgetController controller = Create();
        _monitor.Move(Usage(5));
        controller.Save();

        Assert.Equal(15UL, SavedHistory().Days.Single().Total.Received);
    }

    [Fact]
    public void ClearNetworkHistory_EmptiesItOnDiskToo()
    {
        using WidgetController controller = Create();
        _monitor.Move(Usage(10));
        controller.Save();

        Assert.True(controller.ClearNetworkHistory());

        Assert.True(controller.NetworkHistory.IsEmpty);
        Assert.True(SavedHistory().IsEmpty);
    }

    [Fact]
    public async Task NetworkUsage_FollowsEachReading_AndShowsTheClear()
    {
        StartAt(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.FromHours(-3)));
        using WidgetController controller = Create();
        controller.Start();
        NetworkUsageViewModel usage = controller.OpenNetworkUsage();
        Assert.False(usage.HasHistory);

        _monitor.Move(Usage(10));
        await NextSample(controller);
        Assert.True(usage.HasHistory);
        Assert.Same(usage, controller.OpenNetworkUsage());

        controller.ClearNetworkHistory();
        Assert.False(usage.HasHistory);

        controller.CloseNetworkUsage();
        Assert.Null(controller.NetworkUsageViewModel);
    }

    private string HistoryFile => Path.Combine(_files.Folder, "cobihw.history.json");

    private NetworkHistory SavedHistory() => HistoryStore.BesideSettings(_files.Store).Load();

    // FakeTimeProvider starts in 2000, in UTC; the loops aren't running yet, so moving the clock fires nothing.
    private void StartAt(DateTimeOffset moment)
    {
        _time.SetLocalTimeZone(SaoPaulo);
        _time.Advance(moment - _time.GetUtcNow());
    }

    // Moves the clock one sample ahead and waits for the controller to finish handling it.
    private async Task NextSample(WidgetController controller)
    {
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnSampled(object? sender, HardwareSnapshot snapshot) => sampled.TrySetResult();
        controller.Sampled += OnSampled;
        _time.Advance(TimeSpan.FromSeconds(1));
        await sampled.Task.WaitAsync(Patience, TestContext.Current.CancellationToken);
        controller.Sampled -= OnSampled;
    }

    private static NetworkUsage Usage(ulong received) => new(received, 0, [new DeviceUsage(Wifi, "Wi-Fi", received, 0)]);

    private WidgetController Create(AppSettings? settings = null) =>
        new(_host, _monitor, _files.Store, settings ?? new AppSettings(), TestSettings.SpeedTest(), _time, Ping);

    private static AppSettings Pinging(string host) => new() { Network = new NetworkSettings { PingEnabled = true, PingHost = host } };

    private Task<long?> Ping(string host, TimeSpan timeout, CancellationToken cancellationToken)
    {
        _pings.Enqueue(host);
        return _reply(host);
    }

    // For what a loop does on another thread after the clock moves: checks until it's true or patience runs out.
    private static async Task Eventually(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(Patience);

        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
