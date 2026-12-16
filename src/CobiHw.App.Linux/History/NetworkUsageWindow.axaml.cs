using Avalonia.Controls;
using Avalonia.Interactivity;
using CobiHw.Presentation.History;

namespace CobiHw.App.Linux.History;

/// <summary>Network usage window. Logic lives in <see cref="NetworkUsageViewModel"/>; export and clear go to the app, which owns the dialogs.</summary>
public partial class NetworkUsageWindow : Window
{
    /// <summary>Creates the window; its DataContext is the view model.</summary>
    public NetworkUsageWindow() => InitializeComponent();

    /// <summary>"Export…" clicked.</summary>
    public event EventHandler? ExportRequested;

    /// <summary>"Clear history…" clicked.</summary>
    public event EventHandler? ClearRequested;

    private void OnExportClick(object? sender, RoutedEventArgs e) => ExportRequested?.Invoke(this, EventArgs.Empty);

    private void OnClearClick(object? sender, RoutedEventArgs e) => ClearRequested?.Invoke(this, EventArgs.Empty);

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
