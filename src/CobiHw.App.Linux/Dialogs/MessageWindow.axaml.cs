using Avalonia.Controls;
using Avalonia.Input;

namespace CobiHw.App.Linux.Dialogs;

/// <summary>
/// The app's message box on Linux, with buttons named after what they do, like the Windows one.
/// Paragraphs of the text are separated by a blank line.
/// </summary>
public partial class MessageWindow : Window
{
    // Index of the button pressed; null when the window closed by Esc or the title bar.
    private int? _chosen;

    /// <summary>For the XAML loader only; use <see cref="Show"/>.</summary>
    public MessageWindow() => InitializeComponent();

    private MessageWindow(string caption, string text, IReadOnlyList<string> choices, string? note) : this()
    {
        Title = caption;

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

    /// <summary>Shows the message over <paramref name="owner"/> and waits for the answer.</summary>
    /// <param name="owner">Window it belongs to and opens over.</param>
    /// <param name="caption">Title bar text.</param>
    /// <param name="text">Message; a blank line separates paragraphs.</param>
    /// <param name="choices">Button texts, left to right. The first is the default (Enter); the last is what Esc and closing the window answer, so it should be the safe one.</param>
    /// <param name="note">Extra information under the message, in a smaller and muted text.</param>
    /// <returns>Index of the button pressed; the last one for Esc and closing the window.</returns>
    public static async Task<int> Show(Window owner, string caption, string text, IReadOnlyList<string> choices, string? note = null)
    {
        var window = new MessageWindow(caption, text, choices, note);
        await window.ShowDialog(owner);
        return window._chosen ?? choices.Count - 1;
    }
}
