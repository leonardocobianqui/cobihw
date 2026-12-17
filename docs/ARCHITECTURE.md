# Architecture

An overview of how cobihw is put together: the projects, where each reading comes from, and the non-obvious decisions behind the UI. Build and contribution steps live in [CONTRIBUTING.md](../CONTRIBUTING.md).

## Projects

| Project | Type | Role |
| --- | --- | --- |
| `src/CobiHw.Core` | Class library (`net10.0`) | What every platform shares: the snapshot types, network session, speed test, ping and public IP. No OS calls. |
| `src/CobiHw.Core.Windows` | Class library (`net10.0-windows`) | Windows hardware readers: P/Invoke, PDH, WMI and ETW. |
| `src/CobiHw.Core.Linux` | Class library (`net10.0`) | Linux hardware readers: /proc and /sys only, no native libraries. |
| `src/CobiHw.Presentation` | Class library (`net10.0`) | What every UI shares: `WidgetController` (the app's logic), view models (CommunityToolkit.Mvvm), settings and their file store, translations, text formatting and the widget's position and resize rules. No UI framework and no OS calls. |
| `src/CobiHw.App` | WPF app (`cobihw.exe`) | Windows UI: widget, tray icon, windows, themes, and the Windows-only parts (startup entry, FPS and its permission). |
| `src/CobiHw.App.Linux` | Avalonia app (`cobihw`) | Linux UI: widget, tray icon, settings, appearance editor, speed test, network devices and network usage windows, plus the X11 calls Avalonia lacks (keep below, lower, click-through). |
| `src/CobiHw.ConsoleTest` | Console app | Dumps one set of Core readings, handy for comparing against Task Manager. |
| `tests/CobiHw.Tests` | xUnit v3 | Covers the Windows projects and Presentation; internals are exposed through `InternalsVisibleTo`. |
| `tests/CobiHw.Core.Tests` | xUnit v3 | Covers Core and Core.Linux. No Windows dependency, so it runs on Linux too. |
| `tests/CobiHw.Presentation.Tests` | xUnit v3 | Covers `WidgetController` against a fake host, monitor and clock. Runs on Linux too. |

Dependencies point one way: App → Presentation and Core.Windows; App.Linux → Presentation and Core.Linux; all of them → Core. Each platform implements `IHardwareMonitor`. Code that calls an OS API or a UI framework never goes in Core or Presentation, which is what lets both apps share them.

## App logic

Both apps hand their work to `WidgetController`: it owns the settings and their saving, the view model the widget binds to, the loops below, and every change the tray menu, the widget and the settings window ask for. Each app implements `IWidgetHost`, the small interface through which the controller reaches the window, the tray, the theme and the startup entry. What's left in the apps is what only their platform has: creating windows and dialogs, and on Windows FPS and its permission, the startup entry and network change notifications. The controller reports each reading (`Sampled`) and each "Apply" (`SettingsApplied`) so the app can add those.

Each host also says what its platform offers (`PlatformFeatures`: FPS, monitor choice, interaction key, startup entry, speed test, the appearance editor) and which system it is. The settings window hides what's missing, and never changes a setting the platform can't act on: "Restore defaults" leaves those as they were, so a profile used on both systems keeps them. `HostSystem` picks the texts that name the system ("Windows disk", "System disk").

## Sampling

`WidgetController` runs three loops on `PeriodicTimer`s. They start and resume on the UI thread (WPF and Avalonia both install a synchronization context), so the view models are only touched there:

1. **Hardware, every second.** `IHardwareMonitor.Sample()` runs on the thread pool and returns a `HardwareSnapshot`; `MainViewModel.Apply()` formats it on the UI thread, and the network usage goes to the history. On Windows, the same tick feeds the network devices window and the FPS reading.
2. **Ping, every 5 seconds**, only when enabled. Results for a host that changed in the meantime are discarded.
3. **Save, every minute**, so the position, network totals and usage history survive the app being killed.

The timers take a `TimeProvider`, which is how the tests run them without waiting.

`HardwareMonitor` primes itself with one sample on construction, so the first snapshot already has rates.

## Data sources

### Windows

| Reading | Source | Code |
| --- | --- | --- |
| CPU usage | PDH `\Processor Information(_Total)\% Processor Utility`, the counter Task Manager uses | `CpuReader` |
| CPU clock | Base clock (`CallNtPowerInformation`) × PDH `% Processor Performance` | `CpuReader` |
| RAM | `GlobalMemoryStatusEx` | `MemoryReader` |
| GPU list and order | DXGI, ranked by `IDXGIFactory6::EnumAdapterByGpuPreference` (high performance); Direct3D 12 flags integrated GPUs | `GpuAdapter` |
| GPU usage | PDH `\GPU Engine(*)\Utilization Percentage`, summed per engine across processes; the busiest engine wins | `GpuReader` |
| GPU memory | PDH `\GPU Adapter Memory(*)\Dedicated Usage` / `Shared Usage` | `GpuReader` |
| GPU temperature | `D3DKMTQueryAdapterInfo`, when the driver reports it | `GpuSensor` |
| Disk | PDH `\PhysicalDisk(*)\% Idle Time`, `Disk Read Bytes/sec`, `Disk Write Bytes/sec`; "the Windows disk" is the one holding the system drive | `DiskReader` |
| Network traffic | `GetIfTable2` octet counters | `NetworkReader` |
| Network device details | `GetIfTable2` (list and type), `NetworkInterface` (addresses, gateway, DNS), WMI `MSFT_NetAdapter` (adapters Windows hides) | `NetworkDevices`, `NetAdapterQuery` |
| Wi-Fi | Native Wi-Fi API (`wlanapi.dll`) | `WifiReader` |
| Battery | `GetSystemPowerStatus` | `BatteryReader` |
| FPS | ETW present events from `Microsoft-Windows-DXGI` and `Microsoft-Windows-D3D9`, as PresentMon does | `FpsMonitor`, `FrameCounter` |
| Ping | `System.Net.NetworkInformation.Ping` | `LatencyProbe` |
| Speed test | `speed.cloudflare.com` download/upload endpoints | `CloudflareSpeedTest` |
| Public IP | Cloudflare `/cdn-cgi/trace` | `PublicAddress` |

All PDH counters share one `PdhQuery`, collected once per tick, so every value in a snapshot covers the same interval.

### Linux

| Reading | Source | Code |
| --- | --- | --- |
| CPU usage | `/proc/stat`, busy share of the interval with iowait counted as idle, as `top` does | `CpuReader` |
| CPU clock | Average of `scaling_cur_freq` (cpufreq) over the cores; `cpu MHz` in `/proc/cpuinfo` when cpufreq is missing | `CpuReader` |
| CPU name | `model name` in `/proc/cpuinfo`; on ARM, `Hardware` or the device tree model | `CpuReader` |
| RAM | `MemTotal − MemAvailable` from `/proc/meminfo`, as `free` reports it | `MemoryReader` |
| Disk | `/proc/diskstats`: active time from `io_ticks` (`%util` in `iostat`), speeds from sectors of 512 bytes. Disks are the entries of `/sys/block` with a `device` link; mount points come from `/proc/self/mountinfo`, followed through LUKS, LVM and RAID down to the disk; "the system disk" holds `/` | `DiskReader`, `BlockDevices` |
| Network traffic | `/sys/class/net/*/statistics`; only interfaces with a `device` link (hardware) count in the total. Ids are name-based UUIDs | `NetworkReader`, `InterfaceId` |
| Battery | `uevent` of each `/sys/class/power_supply` battery; device batteries (mice, gamepads) left out | `BatteryReader` |
| GPU list | `cardN` folders in `/sys/class/drm` with a PCI display device; identity is the PCI vendor and device, as on Windows. Non-PCI GPUs (most ARM boards) aren't listed | `GpuReader` |
| GPU name | `pci.ids` (hwdata or pciutils), the bracketed marketing name when there is one; vendor and device id without it | `PciNames` |
| GPU order | Dedicated before integrated, then PCI address. Integrated: Intel at `00:02.0`; amdgpu without `mem_info_vram_vendor` (an APU has no VRAM chips) | `GpuReader` |
| GPU usage and memory | amdgpu: `gpu_busy_percent`, `mem_info_vram_*`, `mem_info_gtt_used` (shared, integrated only). Other drivers: DRM client stats in `/proc/*/fdinfo`, busiest engine, each client counted once. NVIDIA's proprietary driver has neither | `GpuReader`, `DrmClients` |
| GPU temperature | The device's hwmon sensor, `edge` when there are several | `GpuReader` |

fdinfo only shows processes of the same user. Desktops, browsers and games run as the user, so nearly all GPU work is counted; reading root's processes would take a privilege (ptrace or a root service) far beyond what a widget should hold. A GPU whose runtime power status is `suspended` is reported idle without reading its power attributes, which could wake it.

The Linux readers take a root folder, `/` in production, so tests run them against a fake one (`FakeSystem`). The network session uses the boot time from `btime` in `/proc/stat`: Linux's uptime stops while suspended, so deriving the boot from it, as on Windows, would start a new session after every suspend. Speed and session math is shared by both platforms in `NetworkTraffic`.

## FPS permission

Real-time ETW sessions on the graphics providers need administrator rights or membership in the built-in Performance Log Users group (`S-1-5-32-559`); only the NT Kernel Logger needs an administrator, and FPS doesn't use it. The app always runs `asInvoker` and never elevated: the group is what lets it read FPS (`FpsPermission`).

1. Turning FPS on with no permission starts `cobihw.exe --fps-permission grant <SID>` through UAC. That instance adds the account to the group with `NetLocalGroupAddMembers` and exits; it loads no settings, opens no window and uses no network. The account goes as a SID because on a standard account an administrator approves the prompt and the step runs as the administrator. The group is found by SID, so it works in any Windows language.
2. Windows applies a group membership from the next sign-in, so until then FPS stays on and the settings window says to sign out and back in, or restart. `AddedToPerformanceLogUsers` records that the app added the account; if someone else did, the app doesn't take it out.
3. **Remove cobihw from Windows** runs `--fps-permission revoke <SID>`, only when the app added the account.

Versions up to 1.3.0 used a scheduled task that started the app elevated without a prompt; anything running as the user could replace the .exe and get administrator rights through it. This version never runs it (`LegacyFpsTask`): a start with its `--settings` argument exits at once, and while the task exists the app offers to delete it, along with granting the permission when FPS is on. Every elevated step deletes it first.

## Settings

`SettingsStore` keeps `cobihw.settings.json` next to the executable; the app stays portable.

- **Profiles:** one profile per computer and Windows user. A new machine inherits the personal choices (look, items, language) but not the hardware-bound ones (position, disk, GPU, network devices).
- **Atomic writes:** a `.lock` file serializes writers across instances; data goes to a `.tmp` file that then replaces the original.
- **Contention and corruption:** if another process holds the file, the app starts read-only with defaults and relaunches once it can read it. A file that isn't JSON is set aside as `.invalid`.
- **Damaged content:** reading is strict: no null where the type doesn't allow it, no missing constructor parameter, no enum as a number (`ProfileFile.JsonOptions`). `JsonRepair` first drops null items from lists and dictionaries, then reads this computer's profile section by section: a top-level property the strict reading rejects goes back to its default and the rest is kept. The file is copied to `.invalid` before the next save replaces it. At start the app names the reset sections by the settings tab they belong to, with their names in the file (`SettingsNotice`), and shows the copy's path with buttons to copy it and open its folder. The history drops damaged days and names one by one, the same way.
- **Newer format:** a file whose `Format` is newer than this version's is read but never written, and the history beside it isn't written either; the app says so at start, with the file's path.
- **Migration:** files from older versions are upgraded on load.

Settings are also flushed every minute and on exit, skipping unchanged state.

`ProfileFile` holds what's common to every file with profiles: the format, the lock, the atomic replace and setting aside a corrupt file. `SettingsStore` and `HistoryStore` add only their content.

## Network usage history

`NetworkHistory` keeps bytes received and sent per local day, for the widget total and for each device; weeks (ISO, Monday to Sunday), months and years are sums of days. The total is stored on its own rather than summed from the devices, so it counts exactly what the widget counts: physical adapters, without the VPN traffic that also goes through them.

- **Source:** `NetworkTraffic` keeps every byte it adds to the session until `TakeNetworkUsage()` hands it over. That includes the first sample, taken when the monitor is created, which covers the time the app was closed: within the same boot, since the counters saved last; after a reboot, since the interfaces came up. A session reset doesn't touch it.
- **Days:** usage goes to the day of the local clock when it's handed over, every second, so only the bytes from while the app was closed land on a later day.
- **Consistency:** on save, `CheckpointNetwork()` returns the session and the usage up to it under the monitor's lock, and the history is written only after the settings. A crash can lose the last minute, but never counts the same bytes twice.
- **File:** `cobihw.history.json`, next to the settings, with the same profiles. A file busy at start is read on the next save and added to what was recorded meanwhile. A profile whose history can't be read is copied to `.invalid` before it's overwritten.
- **Export:** `HistoryExport` writes CSV (one row per day for the total and per device, UTF-8 with BOM, the system's list separator, byte counts as whole numbers) and JSON (the history without the computer and user). The separator comes from `Localizer.RegionalFormat`, the regional format captured at startup, because the app replaces `CurrentCulture` with its own language.
- **Window:** `WidgetController.OpenNetworkUsage()` creates a `NetworkUsageViewModel` that follows every reading until `CloseNetworkUsage()`. Rows are updated in place, so the list keeps its scroll position; the received and sent bars share one scale, the largest value in the table. The app owns only the dialogs: where to save, and what to do before clearing.

## Widget window

`MainWindow` is borderless, transparent and sized to content.

- **Layouts:** three `ItemsControl`s over one item list; `MetricTemplateConverter` picks the template per item.
- **Zoom:** dragging the edges changes a `LayoutTransform` scale rather than the window size (`ResizeRule`).
- **Position:** persisted in physical pixels, which survive mixed-DPI setups (per-monitor DPI aware v2). `WindowFit` handles work-area clamping, edge snapping, monitor moves and monitor removal.
- **Window messages:** `WM_WINDOWPOSCHANGING`, `WM_MOVING` and `WM_DISPLAYCHANGE` hooks keep it on screen, snap it, and pin it to the bottom of the z-order in desktop mode.
- **Click-through:** `WS_EX_TRANSPARENT`, lifted while the interaction key is held.
- **Stable width:** speed fields reserve the width of their widest possible text, so the widget doesn't reflow every second. Values use three significant digits (`DisplayFormat`).

## Linux app

`CobiHw.App.Linux` runs the same view models as the Windows app on Avalonia 12, so the widget reads, formats and colors everything the same way; what differs is the window plumbing.

- **Display server:** Avalonia runs on X11, through XWayland on a Wayland session. That's deliberate: Wayland doesn't let a client place its own window, keep it below others or pass clicks through, and a widget needs all three.
- **Keep below and click-through:** Avalonia's `Topmost` covers "always on top"; desktop mode sends `_NET_WM_STATE_BELOW` to the window manager, and click-through sets an empty XShape input region (`Interop/X11`). The window manager forgets window states when a window is hidden, so both are sent again on every show.
- **Desktop mode on GNOME:** GNOME has no layer for desktop icons. Its icon extensions (DING and the forks Ubuntu and Zorin ship) draw a transparent full-screen window in the below layer, the one `_NET_WM_STATE_BELOW` uses, so the icons can cover the widget and take its clicks while it still shows through. On GNOME (`XDG_CURRENT_DESKTOP`, `DesktopEnvironment`) the widget stays in the normal layer instead and asks to go to its bottom (`XLowerWindow`) after every click, resize and move. Mutter accepts that only while the widget's app has the focus, which it has right after the user touched it. Unlike Windows, the widget comes to the front while it's being clicked or dragged, and when desktop mode is picked from the tray it may only go behind on the next click on any window. KDE, Xfce, Cinnamon and MATE keep their icons in a lower, desktop-type layer, so there the below state is used. There's no interaction key: X11 gives a window that takes no input no way to watch the keyboard, so the tray menu is how click-through is turned off.
- **Moving and snapping:** the move is the window manager's (`BeginMoveDrag`), which the app can't follow or correct while it runs. Snapping and the keep-on-screen rule run once `PositionChanged` has been quiet for 300 ms, through the same `WindowFit` rules as Windows. A press starts a move only after 4 px of travel, so a double-click still switches the layout.
- **Zoom:** edge drags change the scale, as on Windows; on `SizeChanged`, `ResizeRule.Anchor` keeps the opposite edge fixed and `WindowFit.Place` keeps the widget inside the work area.
- **Templates:** each layout's item template is a `MetricTemplates`, the counterpart of `MetricTemplateConverter`; it also hides the divider before the first item. Colors stay hex strings in the view models and go through `Converters`. The halo's `DropShadowEffect` is set from code: effects aren't in the logical tree, so a binding inside one never sees the DataContext.
- **Settings:** `~/.config/cobihw` (`$XDG_CONFIG_HOME` when set) instead of the executable's folder, since a Linux install puts binaries where users can't write. The profile is machine, user id and user name (`LinuxProfile`).
- **Single instance:** a Unix socket in `$XDG_RUNTIME_DIR`. A second launch connects, asks the first to show its widget, and exits; a socket left by a crash is detected (nobody answers) and replaced.
- **Tray:** Avalonia's `TrayIcon` exports a StatusNotifierItem over D-Bus, so the desktop draws the menu in its own style. GNOME needs the AppIndicator extension (Ubuntu and Zorin ship it on); its click on the icon always opens the menu, which is why "Show widget" is the first item. Where Windows shows a balloon (a speed test that ended with its window closed), `Tray/DesktopNotifications` calls the desktop's notification service (`org.freedesktop.Notifications`) over the same D-Bus library Avalonia uses; without one, nothing shows.
- **Windows:** the app's windows (settings, network usage, and the dialogs) keep the desktop's title bar, so moving, resizing and snapping work as in any app of that desktop; custom chrome would depend on a compositor for its corners and shadow. Inside, they use the design system: `Themes/Tokens.axaml` has the WPF colors per theme variant, which follows the theme setting, and also hands them to the Fluent controls under Fluent's resource names; `Themes/Controls.axaml` restyles only what Fluent draws differently (the pill tabs, the footer band, cards and the glows). Text uses the desktop's font. `Dialogs/MessageWindow` is the counterpart of the WPF one, and saving goes through Avalonia's file picker, which is the desktop's own through the XDG portal when there is one. The settings window reorders the widget items with the pointer inside the list rather than the system's drag and drop (XDND), so the rows move live as on Windows. The appearance editor picks colors with Avalonia's `ColorView` (`Avalonia.Controls.ColorPicker`, from the same project) in a flyout under each color's button, where Windows opens the system color dialog: the color changes while it's dragged, so the widget follows, and the editor's Cancel still undoes everything. The Fluent keys the picker draws with are in `Tokens.axaml` with the rest. The speed test gauge (`SpeedTest/SpeedGauge`) is drawn as in WPF; its needle always slides, since Linux has no common "reduce animations" setting outside each toolkit.
- **Network devices:** `Network/NetworkDevices` (Core.Linux) describes each interface from `/sys/class/net`: kind from the hardware type, the uevent DEVTYPE, `wireless` and `tun_flags`; adapter name from pci.ids or the driver; link speed only while connected. Addresses come from .NET's `NetworkInterface`. Ids are the same `InterfaceId` the reading uses, so the default device matches the widget and the history. Linux hides nothing the way Windows does, so "internal" means loopback, bridges, containers' veth pairs and IP-in-IP tunnels; VPNs stay visible. The network devices window reloads on .NET's `NetworkChange` events, which Linux raises from netlink. Wi-Fi details aren't read yet, so a Wi-Fi device says they're unavailable.

## Look

The app windows and the tray menu share one design system on Windows 10 and 11. The widget is excluded; its colors come from the Appearance tab.

- `Themes/Dark.xaml` and `Themes/Light.xaml` define the same color keys; `Themes/Controls.xaml` holds the control styles and reads colors through `DynamicResource`.
- `WindowTheme.Apply` merges both into each window's resources instead of `Application.Resources`, which keeps the widget out of it. A theme change (or Windows flipping light/dark in automatic mode) swaps only the color dictionary (`WindowTheme.ApplyAll`).
- `WindowFrame` provides the title bar, 12 px corners and shadow. Windows are borderless and transparent (`AllowsTransparency`), so `WM_NCHITTEST` is answered by hand: the empty title bar is `HTCAPTION` (drag, snap, double-click to maximize), a thin band around the visible edge resizes, and the maximize button reports `HTMAXBUTTON` so Windows 11 shows snap layouts. Hover and clicks on that button then arrive as non-client messages, which `WindowFrame` maps back to the button state. `WM_GETMINMAXINFO` constrains the maximized window to the monitor's work area.
- The shadow lives in a 16 px transparent margin (`WindowFrame.ShadowSize`), so XAML sizes include it. It's drawn on a separate layer behind the content; applying the effect to the content would turn off ClearType. `RenderOptions.ClearTypeHint` keeps ClearType on inside the layered window.
- `MessageWindow` replaces `MessageBox` with the same buttons and results, but in the app's theme and language (`MessageBox` labels its buttons in the OS language). It keeps the expected behavior: default and cancel buttons, system sounds, Ctrl+C to copy. Ownerless messages are topmost so the widget can't cover them. `MessageBox` remains only as the error window's last-resort fallback.

## Tray icon

The icon is a WinForms `NotifyIcon`; the menu is a WPF `ContextMenu` using the styles above. The popup grabs the foreground when it opens, otherwise it wouldn't dismiss on an outside click. The tooltip is a fixed summary (CPU, GPU, RAM, disk, network, battery), independent of what the widget shows. Windows caps it at 127 characters; every line fits in every language, and `TrayTooltip` drops whole lines from the end as a safeguard.

## Speed test

`CloudflareSpeedTest` runs the phases sequentially:

- **Latency:** median time to first byte over 20 empty downloads on a warm connection, minus server time. Server time comes from `Server-Timing`, parsed the way Cloudflare's own client does: `cfRequestDuration` if present, otherwise the sum of the `cfSpeed…` entries.
- **Download / upload:** Ookla-style, 4 parallel connections for 10 seconds, with back-to-back requests of up to 50 MB (the server rejects 100 MB and above). Bytes are counted as they move. At the end of a phase, downloads are aborted; uploads use chunked transfer (no `Content-Length`), so they simply stop sending and complete cleanly. The first 2 seconds are discarded as TCP ramp-up, and the result is the average over the rest, from two samples taken exactly when the ramp-up ends and when the phase ends; the regular 250 ms samples only feed the live value, the last second of traffic, so a late timer can't cut the measurement short.

Each phase's final progress report carries its result, so the window can fill in a card as soon as a phase ends.

Starting a test from anywhere (widget, tray, settings) opens `SpeedTestWindow`. Closing the window doesn't cancel the test: the tray item reopens it, "Cancel test" stops it, and a notification reports the result if the window is closed. `SpeedGauge` draws on `SpeedGaugeScale`, whose 0–1000 Mbps marks are evenly spaced, as in Ookla's Speedtest.

## x64 and x86

Both packages build from the same source; `publish.ps1` only switches the runtime identifier (`-r win-x86`).

- Interop structs use `nint`/`nuint` wherever the SDK has pointers, handles or `SIZE_T`. `InteropLayoutTests` and `User32Tests` assert their sizes against the SDK headers for both architectures, and CI runs the suite in a 32-bit process as well.
- `User32.GetWindowLongPtr` / `SetWindowLongPtr` fall back to `GetWindowLongW` / `SetWindowLongW` on x86, where the `…Ptr` exports don't exist.
- The update check only offers releases that ship a package for the running architecture (`UpdateChecker.IsUpdate`).

## Localization

- English lives in `Resources/Strings.resx`, with a translator comment per entry; Portuguese, Spanish and Russian in `Strings.pt.resx`, `Strings.es.resx` and `Strings.ru.resx`.
- XAML uses `{loc:Text Key}` (`TextExtension`), bound to `Localizer`, so a language change updates every open window immediately.
- Code goes through the generated `Strings` class and formats numbers with `Localizer.Format`, so decimal separators follow the app language rather than the OS.
- Tests enforce matching keys and placeholders across languages and verify that every key referenced from XAML exists.

## Folder map

```
src/CobiHw.Core/
  Network/      Speed test, ping, public IP, device and Wi-Fi records
  Fps/          FPS snapshot
src/CobiHw.Core.Windows/
  Readers/      CPU, RAM, GPU, disk, network and battery
  Network/      Network devices, Wi-Fi, adapter visibility (WMI)
  Fps/          ETW session and frame counting
  Interop/      Windows API declarations
src/CobiHw.Core.Linux/
  Readers/      CPU, RAM, GPU, disk, network and battery from /proc and /sys
  Network/      Network devices for the settings window
src/CobiHw.Presentation/
  Settings/     Settings model, file store and the settings view models
  History/      Network usage history, its file, export and window state
  Devices/      Network devices view models
  About/        About view model and update check
  Tray/         Tray tooltip
  Localization/ Language switching
  Resources/    Translations
src/CobiHw.App/
  Settings/     Settings and appearance windows, Windows user profile
  Devices/      Network devices window
  History/      Network usage window
  About/        About window
  Themes/       Colors and control styles
  Tray/         Tray icon and menu
  Localization/ The XAML text extension
  Converters/   XAML converters
  Interop/      App-side Windows API declarations
src/CobiHw.App.Linux/
  Themes/       Design system colors and control styles
  History/      Network usage window
  Settings/     Settings window and appearance editor
  SpeedTest/    Speed test window and gauge
  Devices/      Network devices window
  Dialogs/      Message window
  Tray/         Tray icon, menu and desktop notifications
  Localization/ The AXAML text extension
  Interop/      X11 and libc declarations
tests/CobiHw.Core.Tests/
  Core/, Linux/ Tests by project
  Support/      Fake /proc and /sys
tests/CobiHw.Presentation.Tests/
  Fakes/        Host, hardware monitor and settings folder
tests/CobiHw.Tests/
  Core/, Core.Windows/, App/
                Tests by project
  Fakes/        Simulated speed test server
  Support/      Shared fixtures and helpers
```
