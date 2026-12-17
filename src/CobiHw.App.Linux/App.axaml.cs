using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using System.ComponentModel;
using System.Net.NetworkInformation;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using CobiHw.App.Linux.Devices;
using CobiHw.App.Linux.Dialogs;
using CobiHw.App.Linux.History;
using CobiHw.App.Linux.Settings;
using CobiHw.App.Linux.SpeedTest;
using CobiHw.App.Linux.Tray;
using CobiHw.Core;
using CobiHw.Core.Linux;
using CobiHw.Core.Linux.Network;
using CobiHw.Core.Network;
using CobiHw.Presentation;
using CobiHw.Presentation.Devices;
using CobiHw.Presentation.History;
using CobiHw.Presentation.Localization;
using CobiHw.Presentation.Resources;
using CobiHw.Presentation.Settings;
using CobiHw.Presentation.Tray;

namespace CobiHw.App.Linux;

/// <summary>
/// Starts the Linux app: loads the settings, creates the widget and the tray icon, and hands both to the shared
/// <see cref="WidgetController"/>, which samples, pings, saves and applies every change.
/// </summary>
/// <remarks>
/// This class is the controller's <see cref="IWidgetHost"/> on Linux, and it opens the app's other windows (settings,
/// appearance editor, speed test, network devices and network usage).
/// What Linux doesn't have yet (About, autostart, monitor choice, FPS, Wi-Fi details) stays out of its
/// <see cref="PlatformFeatures"/> and answers as absent rather than pretending to work.
/// </remarks>
public partial class App : Application, IWidgetHost
{
    // How long to wait for a settings file another process is writing.
    private static readonly TimeSpan SettingsLoadPatience = TimeSpan.FromSeconds(5);
    // Exiting must not hang on a busy file; the periodic save has kept the file recent anyway.
    private static readonly TimeSpan ExitSavePatience = TimeSpan.FromSeconds(2);
    // The speed test downloads for several seconds; the default 100 s would hide a stalled one.
    private static readonly TimeSpan HttpRequestTimeout = TimeSpan.FromSeconds(60);

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private HardwareMonitor? _monitor;
    private HttpClient? _http;
    private WidgetController? _controller;
    private WidgetWindow? _window;
    private NetworkUsageWindow? _networkUsageWindow;
    private SettingsWindow? _settingsWindow;
    private SpeedTestWindow? _speedTestWindow;
    private NetworkDevicesWindow? _networkDevicesWindow;
    private NetworkDevicesViewModel? _networkDevicesViewModel;
    private bool _openingSettings;
    private TrayMenu? _tray;
    private bool _exiting;

    /// <summary>The single-instance lock taken in <see cref="Program.Main"/>; it hears the show requests of later launches.</summary>
    internal static SingleInstance? Instance { get; set; }

    // What the Linux app has so far; each feature turns on here as it arrives (autostart comes with the .desktop entry).
    PlatformFeatures IWidgetHost.Features { get; } = new(HostSystem.Linux)
    {
        SpeedTest = true,
        AppearanceEditor = true,
    };

    WidgetPosition? IWidgetHost.Position =>
        _window?.PixelPosition is PixelPoint position ? new WidgetPosition(position.X, position.Y) : null;

    // Linux can't move the widget between monitors yet (no MonitorChoice), so the settings never name one.
    string? IWidgetHost.CurrentMonitor => null;

    // Autostart comes with the .desktop entry; until then nothing on Linux offers it, so there's nothing to turn off either.
    bool IWidgetHost.StartsWithSystem
    {
        get => false;
        set { }
    }

    /// <inheritdoc />
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <inheritdoc />
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            // A shutdown the session asks for (logout) closes the widget too; its Closed must not start a second one.
            desktop.ShutdownRequested += (_, _) => _exiting = true;
            desktop.Exit += (_, _) => OnExit();
            Start();
        }

        base.OnFrameworkInitializationCompleted();
    }

    void IWidgetHost.ApplyMode(WidgetMode mode) => _window?.ApplyMode(mode);

    // X11 can't watch the keyboard for a window that takes no input, so the interaction key has no effect here.
    void IWidgetHost.ApplyClickThrough(bool enabled, InteractionKey key) => _window?.ApplyClickThrough(enabled);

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

    // Never asked for: CurrentMonitor is null, so the settings never name a monitor to move to.
    void IWidgetHost.MoveToMonitor(string monitor)
    {
    }

    void IWidgetHost.ApplyTheme(AppTheme theme) => RequestedThemeVariant = ThemeFor(theme);

    void IWidgetHost.RefreshTray(AppSettings settings) => RefreshTrayMenu();

    void IWidgetHost.SetTrayTooltip(string text) => _tray?.SetTooltip(text);

    private void Start()
    {
        SettingsStore store = SettingsStore.InFolder(LinuxProfile.SettingsFolder, LinuxProfile.Current());
        AppSettings settings = store.Load(SettingsLoadPatience);

        Localizer.Instance.SetLanguage(settings.Language);
        Localizer.Instance.CultureChanged += (_, _) => _tray?.ApplyTexts();
        RequestedThemeVariant = ThemeFor(settings.Theme);

        _monitor = new HardwareMonitor(settings.NetworkSession);
        _http = CreateHttpClient();
        var speedTest = new SpeedTestViewModel(new CloudflareSpeedTest(_http), settings.LastSpeedTest);
        speedTest.Completed += (_, _) => OnSpeedTestCompleted(speedTest);
        speedTest.Failed += (_, message) => OnSpeedTestFailed(message);
        speedTest.RunCommand.PropertyChanged += (_, e) => OnSpeedTestCommandChanged(speedTest, e);
        WidgetController controller = _controller = new WidgetController(this, _monitor, store, settings, speedTest);
        controller.Sampled += (_, snapshot) => UpdateNetworkDevices(snapshot.Network);
        controller.SettingsApplied += (_, change) => _networkDevicesViewModel?.UpdateSettings(change.After.Network);

        _window = new WidgetWindow
        {
            DataContext = controller.ViewModel,
            IsPositionLocked = settings.PositionLocked,
            SnapToEdges = settings.SnapToEdges,
            ScalePercent = ResizeRule.ClampPercent(settings.Appearance.Scale),
        };
        _window.RestorePosition(settings.WindowX, settings.WindowY);
        _window.ApplyMode(settings.Mode);
        _window.ApplyClickThrough(settings.ClickThrough);
        _window.DragCompleted += (_, _) => controller.AfterWidgetMoved();
        _window.LayoutCycleRequested += (_, _) => controller.CycleLayout();
        _window.ScaleDragged += (_, percent) => controller.PreviewScale(percent);
        _window.ScaleCompleted += (_, percent) => controller.ChangeScale(percent);
        // The window manager can close any window (Alt+F4, a panel's close action); the widget is the app, so that's an exit.
        _window.Closed += (_, _) => RequestExit();
        _window.Show();

        // Toggles send no value: the menu's own check mark may not have flipped yet, the settings have.
        _tray = new TrayMenu(this);
        _tray.ShowWidgetToggled += (_, _) => ToggleWindowVisibility();
        _tray.ModeSelected += (_, mode) => controller.ChangeMode(mode);
        _tray.LayoutSelected += (_, layout) => controller.ChangeLayout(layout);
        _tray.SnapToEdgesToggled += (_, _) => controller.ChangeSnapToEdges(!settings.SnapToEdges);
        _tray.LockPositionToggled += (_, _) => controller.ChangePositionLock(!settings.PositionLocked);
        _tray.ClickThroughToggled += (_, _) => controller.ChangeClickThrough(!settings.ClickThrough);
        _tray.SettingsRequested += (_, _) => OpenSettingsWindow();
        _tray.NetworkDevicesRequested += (_, _) => OpenNetworkDevicesWindow();
        _tray.NetworkUsageRequested += (_, _) => OpenNetworkUsageWindow();
        _tray.SpeedTestRequested += (_, _) => StartSpeedTest(speedTest);
        _tray.ResetNetworkRequested += (_, _) => controller.ResetNetworkSession();
        _tray.ExitRequested += (_, _) => RequestExit();

        Instance?.ListenForShowRequests(() => Dispatcher.UIThread.Post(ShowWindow));
        controller.Start();

        // The Windows message says to move the app's folder, which doesn't help here: the settings live in ~/.config. Until
        // Linux has its own text, a terminal launch shows the folder and why nothing is saved.
        if (store.Access == SettingsAccess.FolderNotWritable)
        {
            Console.Error.WriteLine($"{LinuxProfile.SettingsFolder}: {Strings.Settings_FolderReadOnly}");
        }
        else if (store.Access == SettingsAccess.NewerFormat)
        {
            ShowSettingsNotice(Strings.Settings_NewerFormat, store.FilePath);
        }
        else if (store.RepairedOnLoad)
        {
            ShowSettingsNotice(SettingsNotice.Repaired(store.RepairedSections), store.InvalidCopyPath);
        }
    }

    // A notice about the settings file, with its path; the widget keeps working while it's open.
    private static async void ShowSettingsNotice(string text, string path) =>
        await MessageWindow.Show(null, TrayTooltip.Title, text, [Strings.Common_Ok], path: path);

    // Network devices are listed on a background thread (their addresses come from the kernel); the window opens when they
    // arrive. One window at a time.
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
            networkDevices = await Task.Run(() => new NetworkDevices().List());
        }
        finally
        {
            _openingSettings = false;
        }

        if (_settingsWindow is not null || _controller is not WidgetController controller)
        {
            return;
        }

        // No monitor list: Linux can't move the widget between monitors yet, and the window hides that choice.
        SettingsViewModel settingsViewModel = controller.OpenSettings([], networkDevices);
        settingsViewModel.AppearanceEditRequested += async (_, group) => await EditAppearance(group);
        settingsViewModel.RemoveOtherProfilesRequested += async (_, _) => await RemoveOtherProfiles();

        var window = new SettingsWindow { DataContext = settingsViewModel };

        if (controller.Settings.SettingsWidth is double width && width > 0)
        {
            window.Width = width;
        }

        if (controller.Settings.SettingsHeight is double height && height > 0)
        {
            window.Height = height;
        }

        window.SizeToRemember += (_, size) => controller.RememberSettingsSize(size.Width, size.Height);
        window.Closed += (_, _) =>
        {
            _settingsWindow = null;
            controller.CloseSettings();
        };
        _settingsWindow = window;
        window.Show();
        window.Activate();
    }

    // Opens the editor over the settings window and waits for it; afterwards the widget shows what the settings window
    // still has pending.
    private async Task EditAppearance(AppearanceGroup group)
    {
        if (_settingsWindow is not SettingsWindow owner || _controller?.SettingsViewModel is not SettingsViewModel settingsViewModel)
        {
            return;
        }

        WidgetController controller = _controller;
        AppearancePreview shown = settingsViewModel.ShownAppearance;
        var editor = new AppearanceEditorViewModel(group, shown.Appearance, shown.Colors);
        var window = new AppearanceEditorWindow { DataContext = editor };

        editor.Previewed += (_, preview) => controller.PreviewAppearance(preview);
        editor.Applied += (_, preview) =>
        {
            controller.CommitAppearance(preview);
            window.Close();
        };

        await window.ShowDialogOver(owner);
        controller.ShowPendingAppearance();
    }

    // Lists the other computers' sections and asks before removing them.
    private async Task RemoveOtherProfiles()
    {
        if (_settingsWindow is not SettingsWindow owner || _controller?.SettingsViewModel is not SettingsViewModel settingsViewModel)
        {
            return;
        }

        IReadOnlyList<StoredProfile> others = _controller.OtherProfiles();

        if (others.Count > 0)
        {
            string list = string.Join(Environment.NewLine, others.Select(profile =>
                Localizer.Format(Strings.Format_StoredProfile, profile.Computer, profile.UserName, profile.LastUsed?.LocalDateTime.ToString("d", Localizer.Instance.Culture) ?? DisplayFormat.Unavailable)));
            string question = string.Join(Environment.NewLine + Environment.NewLine, Strings.RemoveProfiles_Question, list);

            if (await MessageWindow.Show(owner, Strings.Settings_Title, question, [Strings.Common_Yes, Strings.Common_No], Strings.RemoveProfiles_Keep) != 0)
            {
                return;
            }

            if (!_controller.RemoveOtherProfiles())
            {
                await MessageWindow.Show(owner, Strings.Settings_Title, Strings.RemoveProfiles_Failed, [Strings.Common_Ok]);
            }
        }

        settingsViewModel.HasOtherProfiles = _controller.OtherProfiles().Count > 0;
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

        var window = new NetworkUsageWindow { DataContext = controller.OpenNetworkUsage() };
        window.ExportRequested += async (_, _) => await ExportNetworkUsage(window);
        window.ClearRequested += async (_, _) => await ClearNetworkUsage(window);
        window.Closed += (_, _) =>
        {
            controller.CloseNetworkUsage();
            _networkUsageWindow = null;
        };
        _networkUsageWindow = window;
        window.Show();
        window.Activate();
    }

    // Saves the whole history where the user picks, as CSV or JSON by the file's extension. The picker is the desktop's
    // own when it offers one (through the XDG portal), Avalonia's otherwise.
    // False when the user cancels or the file can't be written, so "Export and clear" never clears without a copy.
    private async Task<bool> ExportNetworkUsage(Window owner)
    {
        if (_controller?.NetworkUsageViewModel is not NetworkUsageViewModel usage)
        {
            return false;
        }

        IStorageFile? file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Strings.NetworkUsage_Title,
            SuggestedFileName = usage.SuggestedFileName,
            DefaultExtension = "csv",
            ShowOverwritePrompt = true,
            FileTypeChoices =
            [
                new FilePickerFileType(Strings.NetworkUsage_FilterCsv) { Patterns = ["*.csv"], MimeTypes = ["text/csv"] },
                new FilePickerFileType(Strings.NetworkUsage_FilterJson) { Patterns = ["*.json"], MimeTypes = ["application/json"] },
            ],
        });

        if (file is null)
        {
            return false;
        }

        HistoryFileType type = string.Equals(Path.GetExtension(file.Name), ".json", StringComparison.OrdinalIgnoreCase)
            ? HistoryFileType.Json
            : HistoryFileType.Csv;

        try
        {
            await using Stream stream = await file.OpenWriteAsync();

            // An existing file may be longer than the export; what's left of it must not stay at the end.
            if (stream.CanSeek)
            {
                stream.SetLength(0);
            }

            usage.Export(stream, type);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            string path = file.TryGetLocalPath() ?? file.Name;
            await MessageWindow.Show(owner, Strings.NetworkUsage_Title, Localizer.Format(Strings.NetworkUsage_ExportFailed, path), [Strings.Common_Ok]);
            return false;
        }
    }

    // "Export and clear" clears only once the copy is saved; Cancel, Esc and closing the dialog leave the history as it is.
    private async Task ClearNetworkUsage(Window owner)
    {
        const int ExportAndClear = 0;
        const int Cancel = 2;

        int choice = await MessageWindow.Show(
            owner,
            Strings.NetworkUsage_Title,
            Strings.NetworkUsage_ClearQuestion,
            [Strings.NetworkUsage_ExportAndClear, Strings.NetworkUsage_ClearWithoutExport, Strings.Common_Cancel],
            Strings.NetworkUsage_ClearNote);

        if (choice == Cancel || (choice == ExportAndClear && !await ExportNetworkUsage(owner)))
        {
            return;
        }

        _controller?.ClearNetworkHistory();
    }

    // The list reloads whenever the kernel reports an address or connectivity change, and the traffic follows each reading.
    // Wi-Fi details aren't read on Linux yet, so a Wi-Fi device says they're unavailable.
    private void OpenNetworkDevicesWindow()
    {
        if (_networkDevicesWindow is not null)
        {
            _networkDevicesWindow.Activate();
            return;
        }

        if (_http is not HttpClient http || _controller is not WidgetController controller)
        {
            return;
        }

        var viewModel = new NetworkDevicesViewModel(
            controller.Settings.Network,
            () => new NetworkDevices().List(),
            _ => WifiStatus.Unavailable,
            cancellationToken => PublicAddress.FetchAsync(http, cancellationToken));
        var window = new NetworkDevicesWindow { DataContext = viewModel };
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
            _networkDevicesViewModel = null;
            _networkDevicesWindow = null;
        };
        window.Show();
        window.Activate();
        ReloadNetworkDevices();
    }

    // .NET raises these on a thread of its own.
    private void OnNetworkAddressChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(ReloadNetworkDevices);

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => Dispatcher.UIThread.Post(ReloadNetworkDevices);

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

    // From the tray: starts a test, or shows the one already running (its window may have been closed).
    private void StartSpeedTest(SpeedTestViewModel speedTest)
    {
        if (speedTest.RunCommand.IsRunning)
        {
            OpenSpeedTestWindow(speedTest);
        }
        else if (speedTest.RunCommand.CanExecute(null))
        {
            speedTest.RunCommand.Execute(null);
        }
    }

    // Updates the tray item while a test runs, and opens the speed test window when one starts, wherever it was started
    // (widget, tray or settings).
    private void OnSpeedTestCommandChanged(SpeedTestViewModel speedTest, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(IAsyncRelayCommand.IsRunning))
        {
            return;
        }

        _tray?.SetSpeedTestRunning(speedTest.RunCommand.IsRunning);

        if (speedTest.RunCommand.IsRunning)
        {
            OpenSpeedTestWindow(speedTest);
        }
    }

    // Closing the window only hides the test, which keeps running; "Cancel test" is what stops it.
    private void OpenSpeedTestWindow(SpeedTestViewModel speedTest)
    {
        if (_speedTestWindow is not null)
        {
            _speedTestWindow.Activate();
            return;
        }

        var window = new SpeedTestWindow { DataContext = speedTest };
        _speedTestWindow = window;
        window.Closed += (_, _) => _speedTestWindow = null;
        window.Show();
        window.Activate();
    }

    // The controller saves the result; a notification shows only when the speed test window was closed and can't show it.
    private async void OnSpeedTestCompleted(SpeedTestViewModel speedTest)
    {
        if (_speedTestWindow is null)
        {
            await DesktopNotifications.ShowAsync(Strings.SpeedTest_Title, $"{speedTest.ResultText}\n{speedTest.LatencyText}", isError: false);
        }
    }

    private async void OnSpeedTestFailed(string message)
    {
        if (_speedTestWindow is null)
        {
            await DesktopNotifications.ShowAsync(Strings.SpeedTest_Title, message, isError: true);
        }
    }

    // Stops the loops, saves the settings and releases resources.
    private void OnExit()
    {
        _exiting = true;
        _controller?.Stop(ExitSavePatience);
        _tray?.Dispose();
        _controller?.Dispose();
        _monitor?.Dispose();
        _http?.Dispose();
    }

    private void RequestExit()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _desktop?.Shutdown();
    }

    // One shared client for the speed test, the update check and the public IP.
    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = HttpRequestTimeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("cobihw");
        return http;
    }

    private static ThemeVariant ThemeFor(AppTheme theme) => theme switch
    {
        AppTheme.Light => ThemeVariant.Light,
        AppTheme.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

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

        RefreshTrayMenu();
    }

    private void ShowWindow()
    {
        if (_window is null || _window.IsVisible)
        {
            return;
        }

        _window.Show();
        _window.ReapplyState();
        RefreshTrayMenu();
    }

    // The Linux menu also shows whether the widget is visible, which isn't a setting.
    private void RefreshTrayMenu()
    {
        if (_controller is not null)
        {
            _tray?.Update(_controller.Settings, _window?.IsVisible == true);
        }
    }
}
