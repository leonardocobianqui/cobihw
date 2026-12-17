using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using CobiHw.App.Interop;
using CobiHw.Presentation.Resources;

namespace CobiHw.App;

/// <summary>
/// The app's message box: the same buttons and results as the Windows one (<see cref="MessageBox"/>), with the app's look, theme and language,
/// or buttons with texts of their own when Yes and No would be vague.
/// Paragraphs of the text are separated by a blank line; lines inside a paragraph (a list) stay together.
/// A message about a file can show its full path, with buttons to copy it and to open its folder.
/// </summary>
public partial class MessageWindow : Window
{
    private static readonly string[] ParagraphBreaks = ["\r\n\r\n", "\n\n"];

    private readonly MessageBoxImage _image;
    private readonly string _copyText;
    // Index of the button pressed; null when the window closed by Esc or the X.
    private int? _chosen;

    // The first button is the default; the last answers Esc and the X.
    private MessageWindow(Window? owner, string caption, string text, IReadOnlyList<string> labels, MessageBoxImage image, string? note, string? path)
    {
        WindowTheme.Apply(this, WindowTheme.Current);
        InitializeComponent();
        Title = caption;
        _image = image;

        // Over its window, like the Windows message box. Without one, it has nothing to stay above, and the widget, always on top
        // and often in the middle of the screen, would cover it while the message blocks the app's windows (the widget can't be
        // dragged away): so it stays on top of everything, like the error window, in the middle of the screen and on the taskbar.
        if (owner is not null)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
        }

        foreach (string paragraph in text.Split(ParagraphBreaks, StringSplitOptions.RemoveEmptyEntries))
        {
            Body.Children.Add(new TextBlock
            {
                Style = (Style)Resources["Paragraph"],
                Margin = new Thickness(0, Body.Children.Count == 0 ? 0 : 12, 0, 0),
                Text = paragraph.Trim('\r', '\n'),
            });
        }

        if (!string.IsNullOrEmpty(path))
        {
            Body.Children.Add(new TextBlock { Style = (Style)Resources["Path"], Text = path });
            AddPathButton(Strings.Common_CopyPath, button => CopyPath(path, button));
            AddPathButton(Strings.Common_OpenFolder, _ => OpenFolder(path));
        }

        if (!string.IsNullOrEmpty(note))
        {
            Body.Children.Add(new TextBlock { Style = (Style)Resources["Note"], Text = note });
        }

        for (int i = 0; i < labels.Count; i++)
        {
            int index = i;
            var button = new Button
            {
                MinWidth = 80,
                Padding = new Thickness(10, 4, 10, 4),
                Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                Content = labels[i],
                IsDefault = i == 0,
                IsCancel = i == labels.Count - 1,
            };

            // The first button is the primary one: Enter presses it, it has the focus, and a screen reader reads the message with it.
            if (i == 0)
            {
                button.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
                AutomationProperties.SetHelpText(button, string.Join(Environment.NewLine, new[] { text, path, note }.Where(part => !string.IsNullOrEmpty(part))));
                Loaded += (_, _) => button.Focus();
            }

            button.Click += (_, _) =>
            {
                _chosen = index;
                Close();
            };
            ButtonPanel.Children.Add(button);
        }

        _copyText = string.Join(Environment.NewLine + Environment.NewLine, new[] { caption, text, path, note }.Where(part => !string.IsNullOrEmpty(part)));
        Loaded += (_, _) => PlaySound();
    }

    /// <summary>Shows the message and waits for the answer, like <see cref="MessageBox.Show(Window, string, string, MessageBoxButton, MessageBoxImage)"/>.</summary>
    /// <param name="owner">Window it belongs to and opens over; null for messages without one, which open in the middle of the screen, on top of every window.</param>
    /// <param name="caption">Title bar text.</param>
    /// <param name="text">Message; a blank line separates paragraphs.</param>
    /// <param name="buttons">Buttons, with the texts the Windows message box uses, in the app's language.</param>
    /// <param name="image">Kind of message; it picks the Windows sound, as the Windows message box does.</param>
    /// <param name="note">Extra information under the message, in a smaller and muted text.</param>
    /// <param name="path">Full path of a file the message is about, shown with buttons to copy it and open its folder.</param>
    /// <returns>The button pressed; Esc and the X give Cancel, otherwise No, otherwise OK.</returns>
    public static MessageBoxResult Show(Window? owner, string caption, string text, MessageBoxButton buttons, MessageBoxImage image, string? note = null, string? path = null)
    {
        // Esc and the X answer like the Windows message box: Cancel when there is one, otherwise No, otherwise OK.
        (MessageBoxResult Result, string Label)[] choices = buttons switch
        {
            MessageBoxButton.OKCancel => [(MessageBoxResult.OK, Strings.Common_Ok), (MessageBoxResult.Cancel, Strings.Common_Cancel)],
            MessageBoxButton.YesNo => [(MessageBoxResult.Yes, Strings.Common_Yes), (MessageBoxResult.No, Strings.Common_No)],
            MessageBoxButton.YesNoCancel => [(MessageBoxResult.Yes, Strings.Common_Yes), (MessageBoxResult.No, Strings.Common_No), (MessageBoxResult.Cancel, Strings.Common_Cancel)],
            _ => [(MessageBoxResult.OK, Strings.Common_Ok)],
        };

        return choices[Show(owner, caption, text, [.. choices.Select(choice => choice.Label)], image, note, path)].Result;
    }

    /// <summary>Shows the message with buttons named after what they do, and waits for the answer.</summary>
    /// <param name="owner">Window it belongs to and opens over; null for messages without one.</param>
    /// <param name="caption">Title bar text.</param>
    /// <param name="text">Message; a blank line separates paragraphs.</param>
    /// <param name="choices">Button texts, left to right. The first is the default (Enter); the last is what Esc and the X answer, so it should be the safe one.</param>
    /// <param name="image">Kind of message; it picks the Windows sound.</param>
    /// <param name="note">Extra information under the message, in a smaller and muted text.</param>
    /// <param name="path">Full path of a file the message is about, shown with buttons to copy it and open its folder.</param>
    /// <returns>Index of the button pressed; the last one for Esc and the X.</returns>
    public static int Show(Window? owner, string caption, string text, IReadOnlyList<string> choices, MessageBoxImage image, string? note = null, string? path = null)
    {
        var window = new MessageWindow(owner, caption, text, choices, image, note, path);
        window.ShowDialog();
        return window._chosen ?? choices.Count - 1;
    }

    // Ctrl+C copies the title and the text, as in the Windows message box. Another app may be holding the clipboard; then nothing is copied.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            try
            {
                Clipboard.SetText(_copyText);
            }
            catch (ExternalException)
            {
            }

            e.Handled = true;
        }
    }

    // A button for the path; it does its job and leaves the window open.
    private void AddPathButton(string label, Action<Button> click)
    {
        var button = new Button
        {
            MinWidth = 80,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 8, 0),
            Content = label,
        };
        button.Click += (_, _) => click(button);
        PathPanel.Children.Add(button);
    }

    // Another app may be holding the clipboard; then nothing is copied and the button keeps its text.
    private static void CopyPath(string path, Button button)
    {
        try
        {
            Clipboard.SetText(path);
            button.Content = Strings.Error_Copied;
        }
        catch (ExternalException)
        {
        }
    }

    // Opens the folder in File Explorer with the file selected; for a file that's gone, Explorer opens its default folder.
    private static void OpenFolder(string path)
    {
        try
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();
        }
        catch (Win32Exception)
        {
        }
    }

    // The Windows sound of the message kind; the MessageBoxImage values are the MB_ICON flags MessageBeep takes.
    private void PlaySound()
    {
        if (_image != MessageBoxImage.None)
        {
            _ = User32.MessageBeep((uint)_image);
        }
    }
}
