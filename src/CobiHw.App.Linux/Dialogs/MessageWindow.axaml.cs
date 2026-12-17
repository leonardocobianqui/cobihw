using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using CobiHw.Presentation.Resources;

namespace CobiHw.App.Linux.Dialogs;

/// <summary>
/// The app's message box on Linux, with buttons named after what they do, like the Windows one.
/// Paragraphs of the text are separated by a blank line. A message about a file can show its full path, with buttons to copy
/// it and to open its folder.
/// </summary>
public partial class MessageWindow : Window
{
    // Index of the button pressed; null when the window closed by Esc or the title bar.
    private int? _chosen;

    /// <summary>For the XAML loader only; use <see cref="Show"/>.</summary>
    public MessageWindow() => InitializeComponent();

    private MessageWindow(string caption, string text, IReadOnlyList<string> choices, string? note, string? path) : this()
    {
        Title = caption;

        if (!string.IsNullOrEmpty(path))
        {
            PathText.Text = path;
            PathText.IsVisible = true;
            AddPathButton(Strings.Common_CopyPath, button => CopyPath(path, button));
            AddPathButton(Strings.Common_OpenFolder, _ => OpenFolder(path));
        }

        foreach (string paragraph in text.Split("\n\n"))
        {
            Paragraphs.Children.Add(new SelectableTextBlock { Text = paragraph, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        }

        if (!string.IsNullOrEmpty(note))
        {
            Note.Text = note;
            Note.IsVisible = true;
        }

        for (int i = 0; i < choices.Count; i++)
        {
            int index = i;
            var button = new Button
            {
                MinWidth = 80,
                Content = choices[i],
                IsDefault = i == 0,
                IsCancel = i == choices.Count - 1,
            };
            button.Click += (_, _) =>
            {
                _chosen = index;
                Close();
            };
            Buttons.Children.Add(button);
        }

        // The first button is the default; give it the focus so Enter and Space answer it.
        Opened += (_, _) => (Buttons.Children[0] as Button)?.Focus(NavigationMethod.Tab);
    }

    /// <summary>Shows the message and waits for the answer.</summary>
    /// <param name="owner">
    /// Window it belongs to and opens over. Null for a message without one, such as at start: it opens in the middle of the
    /// screen, above the widget, and on the taskbar, so it can't be lost behind other windows.
    /// </param>
    /// <param name="caption">Title bar text.</param>
    /// <param name="text">Message; a blank line separates paragraphs.</param>
    /// <param name="choices">Button texts, left to right. The first is the default (Enter); the last is what Esc and closing the window answer, so it should be the safe one.</param>
    /// <param name="note">Extra information under the message, in a smaller and muted text.</param>
    /// <param name="path">Full path of a file the message is about, shown with buttons to copy it and open its folder.</param>
    /// <returns>Index of the button pressed; the last one for Esc and closing the window.</returns>
    public static async Task<int> Show(Window? owner, string caption, string text, IReadOnlyList<string> choices, string? note = null, string? path = null)
    {
        var window = new MessageWindow(caption, text, choices, note, path);

        if (owner is not null)
        {
            await window.ShowDialog(owner);
        }
        else
        {
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            window.ShowInTaskbar = true;
            window.Topmost = true;
            window.Show();
            await closed.Task;
        }

        return window._chosen ?? choices.Count - 1;
    }

    // A button for the path; it does its job and leaves the window open.
    private void AddPathButton(string label, Action<Button> click)
    {
        var button = new Button { MinWidth = 80, Content = label };
        button.Click += (_, _) => click(button);
        PathButtons.Children.Add(button);
    }

    // Without a clipboard (no display server answering), nothing is copied and the button keeps its text.
    private async void CopyPath(string path, Button button)
    {
        if (Clipboard is IClipboard clipboard)
        {
            await clipboard.SetTextAsync(path);
            button.Content = Strings.Error_Copied;
        }
    }

    // Opens the file's folder in the file manager; the desktop decides which one.
    private async void OpenFolder(string path)
    {
        if (Launcher is ILauncher launcher && Path.GetDirectoryName(path) is string folder)
        {
            await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
        }
    }
}
