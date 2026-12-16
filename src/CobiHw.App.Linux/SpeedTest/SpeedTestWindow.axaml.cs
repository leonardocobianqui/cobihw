using Avalonia.Controls;
using CobiHw.Presentation;

namespace CobiHw.App.Linux.SpeedTest;

/// <summary>Speed test window. Logic lives in <see cref="SpeedTestViewModel"/>; the phase colors come from the theme.</summary>
public partial class SpeedTestWindow : Window
{
    /// <summary>Creates the window; its DataContext is the app's <see cref="SpeedTestViewModel"/>.</summary>
    public SpeedTestWindow() => InitializeComponent();
}
