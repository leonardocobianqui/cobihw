using Avalonia.Controls;
using Avalonia.Interactivity;
using CobiHw.Presentation.Devices;

namespace CobiHw.App.Linux.Devices;

/// <summary>Network devices window. Logic lives in <see cref="NetworkDevicesViewModel"/>.</summary>
public partial class NetworkDevicesWindow : Window
{
    /// <summary>Creates the window; its DataContext is the view model.</summary>
    public NetworkDevicesWindow() => InitializeComponent();

    /// <summary>"Usage history" clicked.</summary>
    public event EventHandler? UsageRequested;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnUsageClick(object? sender, RoutedEventArgs e) => UsageRequested?.Invoke(this, EventArgs.Empty);
}
