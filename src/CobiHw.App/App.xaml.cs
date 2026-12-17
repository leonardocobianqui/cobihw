using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using CobiHw.App.About;
using CobiHw.App.Devices;
using CobiHw.App.History;
using CobiHw.App.Settings;
using CobiHw.App.Tray;
using CobiHw.Core;
using CobiHw.Core.Network;
using CobiHw.Core.Windows;
using CobiHw.Core.Windows.Fps;
using CobiHw.Core.Windows.Network;
using CobiHw.Presentation;
using CobiHw.Presentation.About;
using CobiHw.Presentation.Devices;
using CobiHw.Presentation.History;
using CobiHw.Presentation.Localization;
using CobiHw.Presentation.Resources;
using CobiHw.Presentation.Settings;
using CobiHw.Presentation.Tray;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace CobiHw.App;

/// <summary>
/// Application entry: loads the settings, creates the widget and the tray icon, hands both to the shared
/// <see cref="WidgetController"/>, and opens every other window.
/// Runs as a single instance per user session; launching it again just shows the widget.
/// </summary>
/// <remarks>
/// This class is the controller's <see cref="IWidgetHost"/> on Windows. What stays here is what only Windows has: FPS and
/// the elevation it needs, the startup entry, network change notifications, the dialogs and the settings file retry.
/// </remarks>
public partial class App : Application, IWidgetHost
{
    // How long to wait for a settings file another process is writing.
    private static readonly TimeSpan SettingsLoadPatience = TimeSpan.FromSeconds(5);
    // While the file stays busy, checks it again at this interval.
    private static readonly TimeSpan SettingsRetryInterval = TimeSpan.FromSeconds(5);
    // The last save on exit waits at most this long for a busy file.
    private static readonly TimeSpan ExitSavePatience = TimeSpan.FromSeconds(2);
    // Long enough for the speed test transfers.
    private static readonly TimeSpan HttpRequestTimeout = TimeSpan.FromSeconds(60);
    /// <summary>App icon inside the resources: tray, About and the title bar of the windows.</summary>
    internal static readonly Uri IconResource = new("pack://application:,,,/Assets/app.ico");
    private SingleInstance? _singleInstance;
    private SettingsStore? _settingsStore;
    private AppSettings _settings = new();
    private HardwareMonitor? _monitor;
    private HttpClient? _http;
    private SpeedTestViewModel? _speedTest;
    private WidgetController? _controller;
    private MainWindow? _window;
    private TrayIcon? _trayIcon;
    private SettingsWindow? _settingsWindow;
    private NetworkDevicesWindow? _networkDevicesWindow;
    private NetworkUsageWindow? _networkUsageWindow;
    private AboutWindow? _aboutWindow;
    private SpeedTestWindow? _speedTestWindow;
    private NetworkDevicesViewModel? _networkDevicesViewModel;
    // Blocks a second open while the device list is loading.
    private bool _openingSettings;
    // Only the first unhandled error is shown.
    private bool _showingError;
    private FpsMonitor? _fps;
    // True while the UAC prompt is open.
    private bool _fpsPermissionPending;
    // Read by OnExit: restart to load a settings file that was busy.
    private bool _relaunchAfterLoad;
    private string[] _startupArguments = [];
    private DispatcherTimer? _settingsRetryTimer;

    // Path of the running .exe; the scheduled task and the startup entry point to it.
    private static string ExecutablePath => Environment.ProcessPath
        ?? throw new InvalidOperationException("The executable path is not available.");

    PlatformFeatures IWidgetHost.Features => PlatformFeatures.Windows;

    WidgetPosition? IWidgetHost.Position =>
        _window?.PixelPosition is Interop.User32.Point position ? new WidgetPosition(position.X, position.Y) : null;

    string? IWidgetHost.CurrentMonitor => _window?.CurrentMonitor;

    // Read from the registry, not from the settings file, so it stays right when the user removes the entry by hand.
    bool IWidgetHost.StartsWithSystem
    {
        get => StartupRegistration.IsEnabled();
        set => SetStartWithWindows(value);
    }

    /// <summary>Starts the app: settings, widget, tray icon, and the controller that runs them.</summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;

        _startupArguments = e.Args;

        // Elevated step: only changes the FPS permission, then exits with the result.
        if (FpsPermission.TryRunStep(e.Args, out int exitCode))
        {
            Shutdown(exitCode);
            return;
        }

        // Started by an earlier version's scheduled task, which would run the app as administrator.
        if (LegacyFpsTask.IsItsLaunch(e.Args))
        {
            Shutdown();
            return;
        }

        ProfileIdentity identity = WindowsProfile.Current();
        _settingsStore = SettingsStore.CreateBesideExecutable(identity);
        _settings = _settingsStore.Load(SettingsLoadPatience);

        // Another instance is running and was asked to show its widget.
        _singleInstance = SingleInstance.TryAcquire();
        if (_singleInstance is null)
        {
            Shutdown();
            return;
        }

        Localizer.Instance.SetLanguage(_settings.Language);
        WindowTheme.ApplyAll(_settings.Theme);
        Localizer.Instance.CultureChanged += (_, _) => _trayIcon?.ApplyTexts();
        StartupRegistration.RepairIfMoved();

        _monitor = new HardwareMonitor(_settings.NetworkSession);
        _http = CreateHttpClient();
        _speedTest = new SpeedTestViewModel(new CloudflareSpeedTest(_http), _settings.LastSpeedTest);
        _speedTest.Completed += (_, _) => OnSpeedTestCompleted();
        _speedTest.Failed += (_, message) => OnSpeedTestFailed(message);
        _speedTest.RunCommand.PropertyChanged += OnSpeedTestCommandPropertyChanged;
        WidgetController controller = _controller = new WidgetController(this, _monitor, _settingsStore, _settings, _speedTest);
        controller.Sampled += (_, snapshot) => OnSampled(snapshot);
        controller.SettingsApplied += (_, change) => OnSettingsApplied(change);

        _window = new MainWindow
        {
            DataContext = controller.ViewModel,
            IsPositionLocked = _settings.PositionLocked,
            SnapToEdges = _settings.SnapToEdges,
            ScalePercent = ResizeRule.ClampPercent(_settings.Appearance.Scale),
        };
        _window.RestorePosition(_settings.WindowX, _settings.WindowY, _settings.WindowLeft, _settings.WindowTop);
        _window.ApplyMode(_settings.Mode);
        _window.ApplyClickThrough(_settings.ClickThrough, _settings.InteractionKey);
        _window.DragCompleted += (_, _) => controller.AfterWidgetMoved();
        _window.LayoutCycleRequested += (_, _) => controller.CycleLayout();
        _window.ScaleDragged += (_, percent) => controller.PreviewScale(percent);
        _window.ScaleCompleted += (_, percent) => controller.ChangeScale(percent);
        MainWindow = _window;
        _window.Show();

        _trayIcon = new TrayIcon(IconResource);
        _trayIcon.ToggleVisibilityRequested += (_, _) => ToggleWindowVisibility();
        _trayIcon.ModeSelected += (_, mode) => controller.ChangeMode(mode);
        _trayIcon.LayoutSelected += (_, layout) => controller.ChangeLayout(layout);
        _trayIcon.SnapToEdgesToggled += (_, enabled) => controller.ChangeSnapToEdges(enabled);
        _trayIcon.LockPositionToggled += (_, locked) => controller.ChangePositionLock(locked);
        _trayIcon.ClickThroughToggled += (_, enabled) => controller.ChangeClickThrough(enabled);
        _trayIcon.SettingsRequested += (_, _) => OpenSettingsWindow();
        _trayIcon.AboutRequested += (_, _) => OpenAboutWindow();
        _trayIcon.NetworkDevicesRequested += (_, _) => OpenNetworkDevicesWindow();
        _trayIcon.NetworkUsageRequested += (_, _) => OpenNetworkUsageWindow();
        _trayIcon.SpeedTestRequested += (_, _) => StartSpeedTest();
        _trayIcon.ResetNetworkRequested += (_, _) => controller.ResetNetworkSession();
        _trayIcon.ExitRequested += (_, _) => RequestExit();
        ApplyTrayTheme();
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        _singleInstance.ListenForShowRequests(() => Dispatcher.InvokeAsync(ShowWindow));

        // The file is busy: runs with defaults and relaunches once it can be read.
        if (_settingsStore.Access == SettingsAccess.FileInUse)
        {
            WatchSettingsFile();
        }

        if (_settings.Display.ShowFps)
        {
            EnableFps(requestedNow: false);
        }

        controller.Start();
        OfferLegacyTaskRemoval();

        if (_settingsStore.Access == SettingsAccess.FolderNotWritable)
        {
            MessageWindow.Show(null, TrayTooltip.Title, Strings.Settings_FolderReadOnly, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        else if (_settingsStore.Access == SettingsAccess.NewerFormat)
        {
            MessageWindow.Show(null, TrayTooltip.Title, Strings.Settings_NewerFormat, MessageBoxButton.OK, MessageBoxImage.Warning, path: _settingsStore.FilePath);
        }
        else if (_settingsStore.RepairedOnLoad)
        {
            MessageWindow.Show(null, TrayTooltip.Title, SettingsNotice.Repaired(_settingsStore.RepairedSections), MessageBoxButton.OK, MessageBoxImage.Warning, path: _settingsStore.InvalidCopyPath);
        }
    }

    void IWidgetHost.ApplyMode(WidgetMode mode) => _window?.ApplyMode(mode);

    void IWidgetHost.ApplyClickThrough(bool enabled, InteractionKey key) => _window?.ApplyClickThrough(enabled, key);

    void IWidgetHost.ApplyPositionLock(bool locked)
    {
        if (_window is not null)
        {
            _window.IsPositionLocked = locked;
        }
    }

    void IWidgetHost.ApplySnapToEdges(bool enabled)
    {
        if (_window is not null)
        {
            _window.SnapToEdges = enabled;
        }
    }

    void IWidgetHost.ApplyScale(int percent)
    {
        if (_window is not null)
        {
            _window.ScalePercent = percent;
        }
    }

    void IWidgetHost.MoveToMonitor(string monitor) => _window?.MoveToMonitor(monitor);

    void IWidgetHost.ApplyTheme(AppTheme theme)
    {
        WindowTheme.ApplyAll(theme);
        ApplyTrayTheme();
    }

    void IWidgetHost.RefreshTray(AppSettings settings) => _trayIcon?.UpdateMenu(settings);

    void IWidgetHost.SetTrayTooltip(string text) => _trayIcon?.SetTooltip(text);

    /// <summary>Stops the loops, saves the settings, releases resources and relaunches if requested.</summary>
    protected override void OnExit(ExitEventArgs e)
    {
        _settingsRetryTimer?.Stop();
        _controller?.Stop(ExitSavePatience);
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _trayIcon?.Dispose();
        _fps?.Dispose();
        _controller?.Dispose();
        _monitor?.Dispose();
        _http?.Dispose();
        _singleInstance?.Dispose();

        // Runs after the single-instance lock is released, so the new process can take it.
        if (_relaunchAfterLoad)
        {
            Relaunch();
        }

        base.OnExit(e);
    }

    private void WatchSettingsFile()
    {
        _settingsRetryTimer = new DispatcherTimer { Interval = SettingsRetryInterval };
        _settingsRetryTimer.Tick += (_, _) => RetrySettingsFile();
        _settingsRetryTimer.Start();
    }

    // Waits for the settings window to close, so pending edits aren't lost.
    private void RetrySettingsFile()
    {
        if (_settingsStore is null || _settingsWindow is not null || !_settingsStore.CanRead())
        {
            return;
        }

        _settingsRetryTimer?.Stop();
        _relaunchAfterLoad = true;
        RequestExit();
    }

    // Starts a new copy with the same arguments.
    private void Relaunch()
    {
        var startInfo = new ProcessStartInfo(ExecutablePath);

        foreach (string argument in _startupArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process.Start(startInfo)?.Dispose();
    }

    // One shared client for the speed test, the update check and the public IP.
    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = HttpRequestTimeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("cobihw");
        return http;
    }

    private void ToggleWindowVisibility()
    {
        if (_window is null)
        {
            return;
        }

        if (_window.IsVisible)
        {
            _window.Hide();
        }
        else
        {
            ShowWindow();
        }
    }

    private void ShowWindow() => _window?.Show();

    // Closes the other windows first; if the settings window cancels its close (pending changes), the app keeps running.
    // While a message waits for an answer, such as the pending-changes question of a settings window that is closing, exiting would
    // close that window in the middle of its own close, which WPF refuses: the message comes to the front instead, to be answered first.
    private void RequestExit()
    {
        if (Windows.OfType<MessageWindow>().FirstOrDefault() is MessageWindow question)
        {
            question.Activate();
            return;
        }

        _networkDevicesWindow?.Close();
        _aboutWindow?.Close();
        _speedTestWindow?.Close();
        _settingsWindow?.Close();

        if (_settingsWindow is null)
        {
            Shutdown();
        }
    }

    private static void SetStartWithWindows(bool enabled)
    {
        if (enabled == StartupRegistration.IsEnabled())
        {
            return;
        }

        if (enabled)
        {
            StartupRegistration.Enable();
        }
        else
        {
            StartupRegistration.Disable();
        }
    }

    // Network devices are listed on a background thread; the window opens when they arrive.
    private async void OpenSettingsWindow()
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Activate();
            return;
        }

        if (_openingSettings || _controller is null)
        {
            return;
        }

        IReadOnlyList<NetworkDeviceInfo> networkDevices;
        _openingSettings = true;

        try
        {
            networkDevices = await Task.Run(ListNetworkDevices);
        }
        finally
        {
            _openingSettings = false;
        }

        if (_settingsWindow is not null || _controller is null)
        {
            return;
        }

        WidgetController controller = _controller;
        SettingsViewModel settingsViewModel = controller.OpenSettings(ListMonitors(), networkDevices);
        settingsViewModel.AppearanceEditRequested += (_, group) => EditAppearance(group);
        settingsViewModel.RemoveOtherProfilesRequested += (_, _) => RemoveOtherProfiles();
        settingsViewModel.RemoveFromWindowsRequested += (_, _) => RemoveFromWindows();

        var settingsWindow = new SettingsWindow(_settings.Theme) { DataContext = settingsViewModel };
        _settingsWindow = settingsWindow;

        if (_settings.SettingsWidth is double width && width > 0)
        {
            settingsWindow.Width = width;
        }

        if (_settings.SettingsHeight is double height && height > 0)
        {
            settingsWindow.Height = height;
        }

        // RestoreBounds keeps the normal size even when the window is maximized.
        settingsWindow.Closing += (_, e) =>
        {
            if (!e.Cancel && !settingsWindow.RestoreBounds.IsEmpty)
            {
                controller.RememberSettingsSize(settingsWindow.RestoreBounds.Width, settingsWindow.RestoreBounds.Height);
            }
        };
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            controller.CloseSettings();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    // Opens the editor as a dialog; afterwards the widget shows what the settings window still has pending.
    private void EditAppearance(AppearanceGroup group)
    {
        if (_settingsWindow is null || _controller?.SettingsViewModel is not SettingsViewModel settingsViewModel)
        {
            return;
        }

        WidgetController controller = _controller;
        AppearancePreview shown = settingsViewModel.ShownAppearance;
        var editor = new AppearanceEditorViewModel(group, shown.Appearance, shown.Colors);
        var window = new AppearanceEditorWindow(_settings.Theme) { DataContext = editor, Owner = _settingsWindow };

        editor.Previewed += (_, preview) => controller.PreviewAppearance(preview);
        editor.Applied += (_, preview) =>
        {
            controller.CommitAppearance(preview);
            window.Close();
        };

        window.ShowDialog();
        controller.ShowPendingAppearance();
    }

    // The list reloads whenever Windows reports an address or connectivity change.
    private void OpenNetworkDevicesWindow()
    {
        if (_networkDevicesWindow is not null)
        {
            _networkDevicesWindow.Activate();
            return;
        }

        if (_http is null)
        {
            return;
        }

        HttpClient http = _http;
        var wifiReader = new WifiReader();
        var viewModel = new NetworkDevicesViewModel(
            _settings.Network,
            ListNetworkDevices,
            wifiReader.Read,
            cancellationToken => PublicAddress.FetchAsync(http, cancellationToken));
        var window = new NetworkDevicesWindow(_settings.Theme) { DataContext = viewModel };
        window.UsageRequested += (_, _) => OpenNetworkUsageWindow();

        _networkDevicesViewModel = viewModel;
        _networkDevicesWindow = window;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        window.Closed += (_, _) =>
        {
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
            viewModel.Dispose();
            wifiReader.Dispose();
            _networkDevicesViewModel = null;
            _networkDevicesWindow = null;
        };
        window.Show();
        window.Activate();
        ReloadNetworkDevices();
    }

    private void OpenAboutWindow()
    {
        if (_aboutWindow is not null)
        {
            _aboutWindow.Activate();
            return;
        }

        if (_http is null)
        {
            return;
        }

        var checker = new UpdateChecker(_http);
        var viewModel = new AboutViewModel(checker.LatestAsync, OpenExternal);
        var window = new AboutWindow(_settings.Theme, IconResource) { DataContext = viewModel };

        _aboutWindow = window;
        window.Closed += (_, _) =>
        {
            viewModel.Dispose();
            _aboutWindow = null;
        };
        window.Show();
        window.Activate();
    }

    // Opens a link or folder with its default app.
    private void OpenExternal(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            // Over the window whose link was clicked (About, Settings).
            Window? owner = Windows.OfType<Window>().FirstOrDefault(window => window.IsActive);
            MessageWindow.Show(owner, AppInfo.Name, Localizer.Format(Strings.Format_OpenFailed, target), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => Dispatcher.InvokeAsync(ReloadNetworkDevices);

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => Dispatcher.InvokeAsync(ReloadNetworkDevices);

    private async void ReloadNetworkDevices()
    {
        if (_networkDevicesViewModel is NetworkDevicesViewModel viewModel)
        {
            await viewModel.ReloadAsync();
        }
    }

    private async void UpdateNetworkDevices(NetworkSnapshot traffic)
    {
        if (_networkDevicesViewModel is NetworkDevicesViewModel viewModel)
        {
            await viewModel.UpdateAsync(traffic);
        }
    }

    // A listing error just shows an empty list.
    private static IReadOnlyList<NetworkDeviceInfo> ListNetworkDevices()
    {
        try
        {
            return NetworkDevices.List();
        }
        catch (Exception exception) when (exception is NetworkInformationException or Win32Exception)
        {
            return [];
        }
    }

    // Starts the FPS reading. Without the permission, it's asked for when the user just turned FPS on; at startup the
    // app only explains, since an unexpected UAC prompt would come out of nowhere.
    private void EnableFps(bool requestedNow)
    {
        if (_fps is not null)
        {
            return;
        }

        try
        {
            _fps = FpsMonitor.Start();
            return;
        }
        catch (UnauthorizedAccessException) when (!FpsPermission.InCurrentSignIn())
        {
        }
        catch (Exception exception)
        {
            _trayIcon?.ShowNotification(Strings.Metric_Fps, Localizer.Format(Strings.Format_FpsUnavailable, exception.Message), isError: true);
            return;
        }

        if (_settings.AddedToPerformanceLogUsers)
        {
            // Granted earlier; it applies from the next sign-in.
            if (requestedNow)
            {
                ExplainFps(nameof(Strings.Fps_SignInPending));
            }
        }
        else if (requestedNow)
        {
            RequestFpsPermission();
        }
        else if (!LegacyFpsTask.ExistsFor(FpsPermission.CurrentUser()))
        {
            // With an earlier version's task, OfferLegacyTaskRemoval asks for the permission instead.
            RejectFps(nameof(Strings.Fps_PermissionMissing));
        }
    }

    private void DisableFps()
    {
        _fps?.Dispose();
        _fps = null;
        _controller?.ViewModel.ApplyFps(null);
    }

    // One UAC prompt adds this account to Performance Log Users; FPS starts from the next sign-in.
    private async void RequestFpsPermission()
    {
        if (_fpsPermissionPending)
        {
            return;
        }

        _fpsPermissionPending = true;
        FpsPermissionResult result;

        try
        {
            result = await FpsPermission.RequestAsync(FpsPermissionStep.Grant);
        }
        finally
        {
            _fpsPermissionPending = false;
        }

        AfterFpsGrant(result);
    }

    // Keeps FPS on while the permission waits for the next sign-in, and turns it off when there's none.
    private void AfterFpsGrant(FpsPermissionResult result)
    {
        switch (result)
        {
            case FpsPermissionResult.Granted:
                _settings.AddedToPerformanceLogUsers = true;
                _controller?.Save();
                ExplainFps(nameof(Strings.Fps_SignInPending));
                break;

            // Someone put the account in the group before; this sign-in may already carry it.
            case FpsPermissionResult.AlreadyGranted when FpsPermission.InCurrentSignIn():
                EnableFps(requestedNow: false);
                break;

            case FpsPermissionResult.AlreadyGranted:
                ExplainFps(nameof(Strings.Fps_SignInPending));
                break;

            case FpsPermissionResult.Declined:
                RejectFps(nameof(Strings.Fps_Denied));
                break;

            default:
                RejectFps(nameof(Strings.Fps_Failed));
                break;
        }
    }

    // Versions up to 1.3.0 left a scheduled task that starts the app as administrator. One UAC prompt deletes it and,
    // with FPS on, grants the permission that replaces it. Declined, it's offered again at the next start.
    private async void OfferLegacyTaskRemoval()
    {
        if (!LegacyFpsTask.ExistsFor(FpsPermission.CurrentUser()))
        {
            return;
        }

        int choice = MessageWindow.Show(
            null,
            TrayTooltip.Title,
            Strings.Fps_LegacyTask,
            [Strings.Common_Continue, Strings.Common_NotNow],
            MessageBoxImage.Information);

        // FPS on but not measured: the task was all it had, so the permission comes in the same prompt.
        bool needsPermission = _settings.Display.ShowFps && _fps is null;

        if (choice != 0)
        {
            if (needsPermission)
            {
                RejectFps(nameof(Strings.Fps_PermissionMissing));
            }

            return;
        }

        FpsPermissionResult result = await FpsPermission.RequestAsync(needsPermission ? FpsPermissionStep.Grant : FpsPermissionStep.Clean);

        if (needsPermission)
        {
            AfterFpsGrant(result);
        }
    }

    // FPS stays on and the reason shows: in the settings window if it's open, otherwise in a notification.
    private void ExplainFps(string noticeKey)
    {
        if (_controller is not null && !_controller.ExplainFps(noticeKey))
        {
            _trayIcon?.ShowNotification(Strings.Metric_Fps, Localizer.Instance[noticeKey], isError: false);
        }
    }

    // Turns FPS off and explains why: in the settings window if it's open, otherwise in a notification.
    private void RejectFps(string noticeKey)
    {
        if (_controller is not null && !_controller.RejectFps(noticeKey))
        {
            _trayIcon?.ShowNotification(Strings.Metric_Fps, Localizer.Instance[noticeKey], isError: true);
        }
    }

    private static List<DisplayMonitor> ListMonitors() =>
        DisplayMonitor.ByPosition(Forms.Screen.AllScreens.Select(screen => new ScreenInfo(
            screen.DeviceName,
            screen.Bounds.Left,
            screen.Bounds.Top,
            screen.Bounds.Width,
            screen.Bounds.Height,
            screen.Primary)));

    // From the tray: starts a test, or shows the one already running (its window may have been closed).
    private void StartSpeedTest()
    {
        if (_speedTest is null)
        {
            return;
        }

        if (_speedTest.RunCommand.IsRunning)
        {
            OpenSpeedTestWindow();
        }
        else if (_speedTest.RunCommand.CanExecute(null))
        {
            _speedTest.RunCommand.Execute(null);
        }
    }

    // Updates the tray menu item while a test runs, and opens the speed test window when one starts,
    // wherever it was started (widget, tray or settings).
    private void OnSpeedTestCommandPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IAsyncRelayCommand.IsRunning) && _speedTest is not null)
        {
            _trayIcon?.SetSpeedTestRunning(_speedTest.RunCommand.IsRunning);
            if (_speedTest.RunCommand.IsRunning)
            {
                OpenSpeedTestWindow();
            }
        }
    }

    // Closing the window only hides the test, which keeps running; "Cancel test" is what stops it.
    private void OpenSpeedTestWindow()
    {
        if (_speedTestWindow is not null)
        {
            _speedTestWindow.Activate();
            return;
        }

        var window = new SpeedTestWindow(_settings.Theme) { DataContext = _speedTest };
        _speedTestWindow = window;
        window.Closed += (_, _) => _speedTestWindow = null;
        window.Show();
        window.Activate();
    }

    // The controller saves the result; a notification shows only when the speed test window was closed and can't show it.
    private void OnSpeedTestCompleted()
    {
        if (_speedTestWindow is null && _speedTest is not null)
        {
            _trayIcon?.ShowNotification(Strings.SpeedTest_Title, $"{_speedTest.ResultText}\n{_speedTest.LatencyText}", isError: false);
        }
    }

    private void OnSpeedTestFailed(string message)
    {
        if (_speedTestWindow is null)
        {
            _trayIcon?.ShowNotification(Strings.SpeedTest_Title, message, isError: true);
        }
    }

    private void ApplyTrayTheme() =>
        _trayIcon?.ApplyTheme(WindowsTheme.IsDark(_settings.Theme, WindowsTheme.AppsUseDarkTheme()));

    // Follows the Windows light/dark switch when the theme is "System".
    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General && _settings.Theme == AppTheme.System)
        {
            Dispatcher.InvokeAsync(() =>
            {
                WindowTheme.ApplyAll(_settings.Theme);
                ApplyTrayTheme();
            });
        }
    }

    // Lists the other profiles and deletes them after confirmation.
    private void RemoveOtherProfiles()
    {
        if (_controller?.SettingsViewModel is not SettingsViewModel settingsViewModel)
        {
            return;
        }

        IReadOnlyList<StoredProfile> others = _controller.OtherProfiles();

        if (others.Count > 0)
        {
            string list = string.Join(Environment.NewLine, others.Select(profile =>
                Localizer.Format(Strings.Format_StoredProfile, profile.Computer, profile.UserName, profile.LastUsed?.LocalDateTime.ToString("d", Localizer.Instance.Culture) ?? DisplayFormat.Unavailable)));
            string question = string.Join(Environment.NewLine + Environment.NewLine, Strings.RemoveProfiles_Question, list);

            if (MessageWindow.Show(_settingsWindow!, Strings.Settings_Title, question, MessageBoxButton.YesNo, MessageBoxImage.Question, Strings.RemoveProfiles_Keep) != MessageBoxResult.Yes)
            {
                return;
            }

            if (!_controller.RemoveOtherProfiles())
            {
                MessageWindow.Show(_settingsWindow!, Strings.Settings_Title, Strings.RemoveProfiles_Failed, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        settingsViewModel.HasOtherProfiles = _controller.OtherProfiles().Count > 0;
    }

    // Removes what the app registered in Windows: the startup entry, the FPS permission it added and the scheduled task
    // earlier versions created. The last two take one UAC prompt.
    private async void RemoveFromWindows()
    {
        if (_settingsWindow is null || _controller is null)
        {
            return;
        }

        bool startup = StartupRegistration.IsEnabled();
        bool permission = _settings.AddedToPerformanceLogUsers;
        bool task = LegacyFpsTask.ExistsFor(FpsPermission.CurrentUser());

        if (!startup && !permission && !task)
        {
            MessageWindow.Show(_settingsWindow, Strings.Settings_Title, Strings.RemoveFromWindows_Nothing, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        IEnumerable<string> items = new[]
            {
                (startup, Strings.RemoveFromWindows_Startup),
                (permission, Strings.RemoveFromWindows_FpsPermission),
                (task, Strings.RemoveFromWindows_FpsTask),
            }
            .Where(item => item.Item1)
            .Select(item => Localizer.Format(Strings.Format_ListItem, item.Item2));
        string question = string.Join(Environment.NewLine + Environment.NewLine, Strings.RemoveFromWindows_Question, string.Join(Environment.NewLine, items));

        if (MessageWindow.Show(_settingsWindow, Strings.Settings_Title, question, MessageBoxButton.YesNo, MessageBoxImage.Question, Strings.RemoveFromWindows_Note) != MessageBoxResult.Yes)
        {
            return;
        }

        SetStartWithWindows(false);
        _controller.SyncSettingsGeneral();

        if (_settings.Display.ShowFps)
        {
            _controller.ClearFps();
            DisableFps();
        }

        bool removed = true;

        if (permission || task)
        {
            removed = await FpsPermission.RequestAsync(permission ? FpsPermissionStep.Revoke : FpsPermissionStep.Clean) == FpsPermissionResult.Done;

            if (removed)
            {
                _settings.AddedToPerformanceLogUsers = false;
            }
        }

        _controller.Save();

        if (_settingsWindow is not null)
        {
            MessageWindow.Show(
                _settingsWindow,
                Strings.Settings_Title,
                removed ? Strings.RemoveFromWindows_Done : Strings.RemoveFromWindows_Failed,
                MessageBoxButton.OK,
                removed ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
    }

    // One window at a time. Its state follows each reading through the controller until the window closes.
    private void OpenNetworkUsageWindow()
    {
        if (_networkUsageWindow is not null)
        {
            _networkUsageWindow.Activate();
            return;
        }

        if (_controller is not WidgetController controller)
        {
            return;
        }

        var window = new NetworkUsageWindow(_settings.Theme) { DataContext = controller.OpenNetworkUsage() };
        window.ExportRequested += (_, _) => ExportNetworkUsage(window);
        window.ClearRequested += (_, _) => ClearNetworkUsage(window);
        window.Closed += (_, _) =>
        {
            controller.CloseNetworkUsage();
            _networkUsageWindow = null;
        };
        _networkUsageWindow = window;
        window.Show();
        window.Activate();
    }

    // Saves the whole history where the user picks, as CSV or JSON by the file's extension.
    // False when the user cancels or the file can't be written, so "Export and clear" never clears without a copy.
    private bool ExportNetworkUsage(Window owner)
    {
        if (_controller?.NetworkUsageViewModel is not NetworkUsageViewModel usage)
        {
            return false;
        }

        var dialog = new SaveFileDialog
        {
            FileName = usage.SuggestedFileName,
            Filter = $"{Strings.NetworkUsage_FilterCsv}|*.csv|{Strings.NetworkUsage_FilterJson}|*.json",
            DefaultExt = ".csv",
            AddExtension = true,
            OverwritePrompt = true,
        };

        if (dialog.ShowDialog(owner) != true)
        {
            return false;
        }

        HistoryFileType type = string.Equals(Path.GetExtension(dialog.FileName), ".json", StringComparison.OrdinalIgnoreCase)
            ? HistoryFileType.Json
            : HistoryFileType.Csv;

        try
        {
            using FileStream stream = File.Create(dialog.FileName);
            usage.Export(stream, type);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            MessageWindow.Show(owner, Strings.NetworkUsage_Title, Localizer.Format(Strings.NetworkUsage_ExportFailed, dialog.FileName), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    // "Export and clear" clears only once the copy is saved; Cancel, Esc and the X leave the history as it is.
    private void ClearNetworkUsage(Window owner)
    {
        const int ExportAndClear = 0;
        const int Cancel = 2;

        int choice = MessageWindow.Show(
            owner,
            Strings.NetworkUsage_Title,
            Strings.NetworkUsage_ClearQuestion,
            [Strings.NetworkUsage_ExportAndClear, Strings.NetworkUsage_ClearWithoutExport, Strings.Common_Cancel],
            MessageBoxImage.Warning,
            Strings.NetworkUsage_ClearNote);

        if (choice == Cancel || (choice == ExportAndClear && !ExportNetworkUsage(owner)))
        {
            return;
        }

        _controller?.ClearNetworkHistory();
    }

    // FPS and the network devices window follow each reading; the controller has already updated the widget.
    private void OnSampled(HardwareSnapshot snapshot)
    {
        UpdateNetworkDevices(snapshot.Network);
        _controller?.ViewModel.ApplyFps(_fps?.Sample());
    }

    // What "Apply" changed that only Windows handles: the devices window and turning FPS on or off.
    private void OnSettingsApplied(SettingsChange change)
    {
        _networkDevicesViewModel?.UpdateSettings(change.After.Network);

        if (change.After.Display.ShowFps == change.Before.Display.ShowFps)
        {
            return;
        }

        if (change.After.Display.ShowFps)
        {
            EnableFps(requestedNow: true);
        }
        else
        {
            DisableFps();
        }
    }

    // Any unhandled UI error shows the error window and closes the app.
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;

        if (!_showingError)
        {
            _showingError = true;
            ShowError(e.Exception);
        }

        Shutdown(1);
    }

    // Falls back to a message box if the error window itself fails.
    private void ShowError(Exception exception)
    {
        try
        {
            new ErrorWindow(exception, _settings.Theme).ShowDialog();
        }
        catch (Exception windowException)
        {
            MessageBox.Show(
                $"{AppInfo.DiagnosticHeader}{Environment.NewLine}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}{windowException}",
                Strings.App_UnexpectedError,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
