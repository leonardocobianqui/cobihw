using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform;
using CobiHw.Presentation.Settings;

namespace CobiHw.App.Linux.Settings;

/// <summary>
/// Appearance editor window; logic lives in <see cref="AppearanceEditorViewModel"/>. It opens over the settings window and
/// stays inside that window's screen.
/// </summary>
public partial class AppearanceEditorWindow : Window
{
    // Space kept between the window and the screen edges.
    private const double ScreenMargin = 24;

    // The owner's screen; its work area excludes the desktop's panels.
    private Screen? _screen;

    /// <summary>Creates the window; its DataContext is the view model.</summary>
    public AppearanceEditorWindow() => InitializeComponent();

    /// <summary>Shows the editor over <paramref name="owner"/> and waits until it closes.</summary>
    /// <param name="owner">The settings window.</param>
    /// <remarks>
    /// The height is limited before the window is laid out, so on a small screen the content scrolls and the buttons stay
    /// visible, instead of the window growing past the screen.
    /// </remarks>
    public Task ShowDialogOver(Window owner)
    {
        _screen = owner.Screens.ScreenFromWindow(owner);

        if (_screen is not null)
        {
            MaxHeight = _screen.WorkingArea.Height / _screen.Scaling - 2 * ScreenMargin;
        }

        return ShowDialog(owner);
    }

    // The window opens centered on its owner; this pulls it back inside the work area if it went past an edge.
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (_screen is null)
        {
            return;
        }

        PixelRect area = _screen.WorkingArea;
        PixelSize size = PixelSize.FromSize(Bounds.Size, _screen.Scaling);
        int margin = (int)Math.Ceiling(ScreenMargin * _screen.Scaling);
        var inside = new PixelPoint(
            Math.Max(area.X, Math.Min(Position.X, area.Right - size.Width)),
            Math.Max(area.Y + margin, Math.Min(Position.Y, area.Bottom - margin - size.Height)));

        if (inside != Position)
        {
            Position = inside;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}
