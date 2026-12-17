using System.ComponentModel;
using CobiHw.Core;
using CobiHw.Core.Network;
using CobiHw.Presentation.History;
using CobiHw.Presentation.Localization;
using CobiHw.Presentation.Settings;

namespace CobiHw.Presentation;

/// <summary>
/// Everything the widget app does besides drawing: keeps the settings and saves them, samples the hardware, pings,
/// records the network usage history, and applies what the tray menu, the widget and the settings window ask for. The platform comes in through
/// <see cref="IWidgetHost"/>, so the Windows and Linux apps share all of it.
/// </summary>
/// <remarks>
/// Lives on the UI thread. The loops start there and resume there, because WPF and Avalonia both install a
/// synchronization context, so the view models are never touched from another thread.
/// Change* methods carry out a user's choice and save it; the private Set* methods only apply a value.
/// </remarks>
public sealed class WidgetController : IDisposable
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(2);
    // Keeps the window position, network totals and usage history on disk in case the app is killed rather than closed.
    private static readonly TimeSpan AutoSaveInterval = TimeSpan.FromMinutes(1);

    private readonly IWidgetHost _host;
    private readonly IHardwareMonitor _monitor;
    private readonly SettingsStore _store;
    private readonly HistoryStore _historyStore;
    private readonly TimeProvider _time;
    private readonly Func<string, TimeSpan, CancellationToken, Task<long?>> _ping;
    private readonly CancellationTokenSource _stop = new();
    private bool _started;
    // Latest network reading, so the usage window shows the session as soon as it opens.
    private NetworkSnapshot? _lastNetwork;

    /// <summary>Creates the widget's state from loaded settings; nothing runs until <see cref="Start"/>.</summary>
    /// <param name="host">The app's window, tray and system integration.</param>
    /// <param name="monitor">Hardware readings of this platform.</param>
    /// <param name="store">Where the settings were loaded from and are saved to.</param>
    /// <param name="settings">Loaded settings; the controller changes this object in place, so the app can keep reading it.</param>
    /// <param name="speedTest">Speed test shown by the widget and the settings window.</param>
    public WidgetController(IWidgetHost host, IHardwareMonitor monitor, SettingsStore store, AppSettings settings, SpeedTestViewModel speedTest)
        : this(host, monitor, store, settings, speedTest, TimeProvider.System, LatencyProbe.PingAsync)
    {
    }

    // Tests replace the clock and the ping, the two things that would otherwise make them slow or need a network.
    internal WidgetController(
        IWidgetHost host,
        IHardwareMonitor monitor,
        SettingsStore store,
        AppSettings settings,
        SpeedTestViewModel speedTest,
        TimeProvider time,
        Func<string, TimeSpan, CancellationToken, Task<long?>> ping)
    {
        _host = host;
        _monitor = monitor;
        _store = store;
        _time = time;
        _ping = ping;
        Settings = settings;
        _historyStore = HistoryStore.BesideSettings(store);
        NetworkHistory = _historyStore.Load();
        SpeedTest = speedTest;
        ViewModel = new MainViewModel(CurrentSettings(), speedTest) { Layout = settings.Layout, System = host.Features.System };
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        speedTest.Completed += OnSpeedTestCompleted;
    }

    /// <summary>Raised on the UI thread after each reading, once the widget shows it and the history holds it.</summary>
    public event EventHandler<HardwareSnapshot>? Sampled;

    /// <summary>Raised after "Apply" in the settings window, before the settings are saved.</summary>
    public event EventHandler<SettingsChange>? SettingsApplied;

    /// <summary>The settings in effect; the same object the app loaded.</summary>
    public AppSettings Settings { get; }

    /// <summary>What the widget shows.</summary>
    public MainViewModel ViewModel { get; }

    /// <summary>Network usage per day, up to the latest reading.</summary>
    public NetworkHistory NetworkHistory { get; }

    /// <summary>The speed test, shared by the widget and the settings window.</summary>
    public SpeedTestViewModel SpeedTest { get; }

    /// <summary>State of the open settings window; null while it's closed.</summary>
    public SettingsViewModel? SettingsViewModel { get; private set; }

    /// <summary>State of the open network usage window; null while it's closed.</summary>
    public NetworkUsageViewModel? NetworkUsageViewModel { get; private set; }

    /// <summary>Starts sampling, pinging and saving periodically. Call once, from the UI thread, after the tray exists.</summary>
    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _host.RefreshTray(Settings);
        _host.SetTrayTooltip(ViewModel.TrayText);
        RunSamplingLoop(_stop.Token);
        RunPingLoop(_stop.Token);
        RunAutoSaveLoop(_stop.Token);
    }

    /// <summary>Stops the loops and any running speed test, then saves.</summary>
    /// <param name="savePatience">How long to wait for a settings file another process is writing.</param>
    public void Stop(TimeSpan savePatience)
    {
        SpeedTest.RunCancelCommand.Execute(null);
        _stop.Cancel();
        Save(savePatience);
    }

    /// <summary>Ends the loops if <see cref="Stop"/> didn't, and releases the settings window state.</summary>
    public void Dispose()
    {
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        SpeedTest.Completed -= OnSpeedTestCompleted;
        SettingsViewModel?.Dispose();
        NetworkUsageViewModel?.Dispose();
        _stop.Cancel();
        _stop.Dispose();
    }

    /// <summary>Saves now, without waiting for a busy settings file.</summary>
    public void Save() => Save(TimeSpan.Zero);

    /// <summary>Saves the settings together with the live window position and network totals, then the usage history.</summary>
    /// <param name="patience">How long to wait for a settings or history file another process is writing.</param>
    public void Save(TimeSpan patience)
    {
        CaptureLiveState();

        if (_store.Save(Settings, patience))
        {
            SaveHistory(patience);
        }
    }

    /// <summary>Puts the widget above or under other windows.</summary>
    /// <param name="mode">Mode picked by the user.</param>
    public void ChangeMode(WidgetMode mode)
    {
        SetMode(mode);
        AfterGeneralChange();
    }

    /// <summary>Switches the widget layout.</summary>
    /// <param name="layout">Layout picked by the user.</param>
    public void ChangeLayout(ViewLayout layout)
    {
        Settings.Layout = layout;
        ViewModel.Layout = layout;
        _host.RefreshTray(Settings);
        Save();
    }

    /// <summary>Double-click on the widget: full, then compact horizontal, then compact vertical, then full again.</summary>
    public void CycleLayout() => ChangeLayout(Settings.Layout switch
    {
        ViewLayout.Full => ViewLayout.CompactHorizontal,
        ViewLayout.CompactHorizontal => ViewLayout.CompactVertical,
        _ => ViewLayout.Full,
    });

    /// <summary>Turns snapping to the screen edges on or off.</summary>
    /// <param name="enabled">Snapping is on.</param>
    public void ChangeSnapToEdges(bool enabled)
    {
        SetSnapToEdges(enabled);
        AfterGeneralChange();
    }

    /// <summary>Locks or unlocks the widget's position.</summary>
    /// <param name="locked">The widget can't be moved or resized.</param>
    public void ChangePositionLock(bool locked)
    {
        SetPositionLock(locked);
        AfterGeneralChange();
    }

    /// <summary>Turns click-through on or off, keeping the interaction key.</summary>
    /// <param name="enabled">Clicks pass through the widget.</param>
    public void ChangeClickThrough(bool enabled)
    {
        SetClickThrough(enabled, Settings.InteractionKey);
        AfterGeneralChange();
    }

    /// <summary>Shows a zoom while the user drags a widget edge, without saving it.</summary>
    /// <param name="percent">Zoom in percent.</param>
    public void PreviewScale(int percent) => ViewModel.ApplyScale(percent);

    /// <summary>Keeps the zoom a resize ended with.</summary>
    /// <param name="percent">Zoom in percent.</param>
    public void ChangeScale(int percent)
    {
        Settings.Appearance = Settings.Appearance with { Scale = percent };
        SettingsViewModel?.SyncScale(percent);
        Save();
    }

    /// <summary>Erases the network usage history, on disk too, and shows it empty in the usage window.</summary>
    /// <returns>False when the file couldn't be written now; it's written empty on the next save.</returns>
    public bool ClearNetworkHistory()
    {
        bool saved = _historyStore.Clear(NetworkHistory);
        NetworkUsageViewModel?.Refresh();
        return saved;
    }

    /// <summary>Creates the network usage window's state, which then follows every reading until <see cref="CloseNetworkUsage"/>.</summary>
    /// <returns>The state the window binds to, also kept in <see cref="NetworkUsageViewModel"/>.</returns>
    public NetworkUsageViewModel OpenNetworkUsage()
    {
        NetworkUsageViewModel ??= new NetworkUsageViewModel(NetworkHistory, _time, _lastNetwork);
        return NetworkUsageViewModel;
    }

    /// <summary>The network usage window closed: drops its state.</summary>
    public void CloseNetworkUsage()
    {
        NetworkUsageViewModel?.Dispose();
        NetworkUsageViewModel = null;
    }

    /// <summary>Starts the network session totals over.</summary>
    public void ResetNetworkSession()
    {
        _monitor.ResetNetworkSession(Settings.Network.DefaultDevice?.Id);
        Save();
    }

    /// <summary>Saves the position the user moved the widget to; the settings window may show another monitor now.</summary>
    public void AfterWidgetMoved()
    {
        Save();
        SyncSettingsGeneral();
    }

    /// <summary>Creates the settings window's state from the settings in effect.</summary>
    /// <param name="monitors">Monitors the user can put the widget on; empty where the app can't choose.</param>
    /// <param name="networkDevices">Network devices the user can pick from.</param>
    /// <returns>The state the window binds to, also kept in <see cref="SettingsViewModel"/> until <see cref="CloseSettings"/>.</returns>
    public SettingsViewModel OpenSettings(IReadOnlyList<DisplayMonitor> monitors, IReadOnlyList<NetworkDeviceInfo> networkDevices)
    {
        if (SettingsViewModel is SettingsViewModel open)
        {
            return open;
        }

        var settingsViewModel = new SettingsViewModel(
            CurrentSettings(),
            ViewModel.AvailableDisks,
            ViewModel.AvailableGpus,
            ViewModel.HasBattery,
            monitors,
            networkDevices,
            SpeedTest,
            _host.Features);
        settingsViewModel.Applied += (_, saved) => ApplySavedSettings(saved);
        settingsViewModel.AppearancePreviewed += (_, preview) => PreviewAppearance(preview);
        settingsViewModel.HasOtherProfiles = OtherProfiles().Count > 0;
        SettingsViewModel = settingsViewModel;
        return settingsViewModel;
    }

    /// <summary>The settings window closed: drops its state and its appearance preview.</summary>
    public void CloseSettings()
    {
        if (SettingsViewModel is null)
        {
            return;
        }

        SettingsViewModel.Dispose();
        SettingsViewModel = null;
        EndAppearancePreview();
    }

    /// <summary>Remembers the settings window's normal size for the next time it opens.</summary>
    /// <param name="width">Width in device-independent units.</param>
    /// <param name="height">Height in device-independent units.</param>
    public void RememberSettingsSize(double width, double height)
    {
        Settings.SettingsWidth = width;
        Settings.SettingsHeight = height;
        Save();
    }

    /// <summary>Applies everything "Apply" in the settings window confirmed, then saves.</summary>
    /// <param name="saved">The settings window's tabs as applied.</param>
    public void ApplySavedSettings(SavedSettings saved)
    {
        SavedSettings before = CurrentSettings();
        Settings.Display = saved.Display;
        Settings.Colors = saved.Colors;
        Settings.Network = saved.Network;
        Settings.Appearance = saved.Appearance;
        ApplyGeneral(saved.General);
        ViewModel.UpdateSettings(saved);
        _host.ApplyScale(ResizeRule.ClampPercent(saved.Appearance.Scale));
        _host.RefreshTray(Settings);
        ShowPendingAppearance();
        SettingsApplied?.Invoke(this, new SettingsChange(before, saved));
        Save();
    }

    /// <summary>Shows an appearance on the widget without keeping it.</summary>
    /// <param name="preview">Appearance being edited.</param>
    public void PreviewAppearance(AppearancePreview preview)
    {
        ViewModel.PreviewAppearance(preview.Appearance, preview.Colors);
        _host.ApplyScale(ResizeRule.ClampPercent(preview.Appearance.Scale));
    }

    /// <summary>"Apply" in the appearance editor: keeps the appearance and saves right away.</summary>
    /// <param name="preview">Appearance to keep.</param>
    public void CommitAppearance(AppearancePreview preview)
    {
        Settings.Appearance = preview.Appearance;
        Settings.Colors = preview.Colors;
        SettingsViewModel?.SyncAppearance(preview.Appearance, preview.Colors);
        Save();
    }

    /// <summary>Keeps showing what the settings window has pending, or goes back to the saved appearance.</summary>
    public void ShowPendingAppearance()
    {
        if (SettingsViewModel?.PendingAppearance is AppearancePreview pending)
        {
            PreviewAppearance(pending);
        }
        else
        {
            EndAppearancePreview();
        }
    }

    /// <summary>Back to the saved appearance.</summary>
    public void EndAppearancePreview()
    {
        ViewModel.UpdateSettings(CurrentSettings());
        _host.ApplyScale(ResizeRule.ClampPercent(Settings.Appearance.Scale));
    }

    /// <summary>Turns FPS off because it couldn't start, and saves.</summary>
    /// <param name="noticeKey">Text key explaining why.</param>
    /// <returns>False when no settings window is open to explain it, so the app has to tell the user another way.</returns>
    public bool RejectFps(string noticeKey)
    {
        Settings.Display = Settings.Display with { ShowFps = false };
        ViewModel.UpdateSettings(CurrentSettings());
        ShowPendingAppearance();
        bool explained = SettingsViewModel is not null;
        SettingsViewModel?.RejectFps(noticeKey);
        Save();
        return explained;
    }

    /// <summary>Shows why FPS isn't measured yet, keeping it on.</summary>
    /// <param name="noticeKey">Text key explaining why.</param>
    /// <returns>False when no settings window is open to explain it, so the app has to tell the user another way.</returns>
    public bool ExplainFps(string noticeKey)
    {
        SettingsViewModel?.ShowFpsNotice(noticeKey);
        return SettingsViewModel is not null;
    }

    /// <summary>Turns FPS off without a notice (the user removed what it needs); the caller saves.</summary>
    public void ClearFps()
    {
        Settings.Display = Settings.Display with { ShowFps = false };
        ViewModel.UpdateSettings(CurrentSettings());
        SettingsViewModel?.SyncFpsOff();
    }

    /// <summary>Shows the settings in effect in the settings window's General tab, after a change made elsewhere.</summary>
    public void SyncSettingsGeneral() => SettingsViewModel?.SyncGeneral(CurrentGeneral());

    /// <summary>Profiles of other computers and users in the settings file.</summary>
    public IReadOnlyList<StoredProfile> OtherProfiles() => _store.ListOtherProfiles();

    /// <summary>Removes the other profiles from the settings file, keeping this one as it is now.</summary>
    /// <returns>False when the file couldn't be written.</returns>
    public bool RemoveOtherProfiles()
    {
        CaptureLiveState();

        if (!_store.RemoveOtherProfiles(Settings))
        {
            return false;
        }

        SaveHistory(TimeSpan.Zero);
        return true;
    }

    private SavedSettings CurrentSettings() => new(Settings.Display, Settings.Colors, Settings.Network, Settings.Appearance, CurrentGeneral());

    // Start with the system and the monitor come from the system and the window, not from the settings file.
    private GeneralSettings CurrentGeneral() => new()
    {
        Language = Settings.Language,
        Theme = Settings.Theme,
        Mode = Settings.Mode,
        SnapToEdges = Settings.SnapToEdges,
        PositionLocked = Settings.PositionLocked,
        ClickThrough = Settings.ClickThrough,
        InteractionKey = Settings.InteractionKey,
        StartWithWindows = _host.StartsWithSystem,
        Monitor = _host.CurrentMonitor,
    };

    // A change from the tray menu: the menu and an open settings window show it, then it's saved.
    private void AfterGeneralChange()
    {
        _host.RefreshTray(Settings);
        SyncSettingsGeneral();
        Save();
    }

    // The General tab. The mode is only sent when it changes; sending it again would restack the widget for nothing.
    private void ApplyGeneral(GeneralSettings general)
    {
        Settings.Language = general.Language;
        Localizer.Instance.SetLanguage(general.Language);
        Settings.Theme = general.Theme;
        _host.ApplyTheme(general.Theme);

        if (general.Mode != Settings.Mode)
        {
            SetMode(general.Mode);
        }

        SetSnapToEdges(general.SnapToEdges);
        SetPositionLock(general.PositionLocked);
        SetClickThrough(general.ClickThrough, general.InteractionKey);

        if (general.StartWithWindows != _host.StartsWithSystem)
        {
            _host.StartsWithSystem = general.StartWithWindows;
        }

        if (general.Monitor is string monitor)
        {
            _host.MoveToMonitor(monitor);
        }
    }

    private void SetMode(WidgetMode mode)
    {
        Settings.Mode = mode;
        _host.ApplyMode(mode);
    }

    private void SetSnapToEdges(bool enabled)
    {
        Settings.SnapToEdges = enabled;
        _host.ApplySnapToEdges(enabled);
    }

    private void SetPositionLock(bool locked)
    {
        Settings.PositionLocked = locked;
        _host.ApplyPositionLock(locked);
    }

    private void SetClickThrough(bool enabled, InteractionKey interactionKey)
    {
        Settings.ClickThrough = enabled;
        Settings.InteractionKey = interactionKey;
        _host.ApplyClickThrough(enabled, interactionKey);
    }

    // The position is saved in pixels, so the DIP fields older versions wrote are cleared.
    private void CaptureLiveState()
    {
        if (_host.Position is WidgetPosition position)
        {
            Settings.WindowX = position.X;
            Settings.WindowY = position.Y;
            Settings.WindowLeft = null;
            Settings.WindowTop = null;
        }

        // The session and the usage up to it come in one step, so the history saved next matches the saved counters.
        NetworkCheckpoint checkpoint = _monitor.CheckpointNetwork();
        RecordNetworkUsage(checkpoint.Usage);
        Settings.NetworkSession = checkpoint.Session;
    }

    // Written only after the settings: if the network counters didn't reach the disk, the next start counts those bytes
    // again from the older counters, and a history already holding them would count them twice.
    private void SaveHistory(TimeSpan patience) => _ = _historyStore.Save(NetworkHistory, patience);

    // Usage goes to the day of the local clock when it's handed over; the bytes from while the app was closed go to the
    // day it starts.
    private void RecordNetworkUsage(NetworkUsage usage) =>
        NetworkHistory.Record(DateOnly.FromDateTime(_time.GetLocalNow().DateTime), usage);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.TrayText))
        {
            _host.SetTrayTooltip(ViewModel.TrayText);
        }
    }

    // Wherever the test ran from, its result is kept for the next start.
    private void OnSpeedTestCompleted(object? sender, SpeedTestResult result)
    {
        Settings.LastSpeedTest = result;
        Save();
    }

    // Reads once per second on a pool thread; the widget is updated back on the UI thread.
    private async void RunSamplingLoop(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(SampleInterval, _time);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                HardwareSnapshot snapshot = await Task.Run(() => _monitor.Sample(), cancellationToken);
                ViewModel.Apply(snapshot);
                RecordNetworkUsage(_monitor.TakeNetworkUsage());
                _lastNetwork = snapshot.Network;
                NetworkUsageViewModel?.Update(snapshot.Network);
                Sampled?.Invoke(this, snapshot);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    // Pings right away, then every 5 seconds. A reply for a host the user has since changed is dropped.
    private async void RunPingLoop(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PingInterval, _time);

        try
        {
            do
            {
                if (!Settings.Network.PingEnabled)
                {
                    continue;
                }

                string host = Settings.Network.PingHost;
                long? roundTrip = await _ping(host, PingTimeout, cancellationToken);

                if (Settings.Network.PingEnabled && host == Settings.Network.PingHost)
                {
                    ViewModel.ApplyPing(roundTrip);
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async void RunAutoSaveLoop(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(AutoSaveInterval, _time);

        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                Save();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }
}
