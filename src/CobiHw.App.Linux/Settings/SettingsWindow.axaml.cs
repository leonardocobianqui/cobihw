using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using CobiHw.App.Linux.Dialogs;
using CobiHw.Presentation.Localization;
using CobiHw.Presentation.Resources;
using CobiHw.Presentation.Settings;

namespace CobiHw.App.Linux.Settings;

/// <summary>
/// Settings window. Logic lives in <see cref="SettingsViewModel"/>; this class handles the close confirmation and dragging
/// rows in the item list.
/// </summary>
/// <remarks>
/// Rows are reordered with the pointer inside the list, not with the system's drag and drop (XDND): the item never
/// leaves the window, and the rows move live while dragging, as on Windows.
/// </remarks>
public partial class SettingsWindow : Window
{
    // A press turns into a drag only after this much travel, so a click still reaches the checkbox.
    private const double DragThreshold = 4;

    // Row under the pointer when the button went down, and where it was in the list.
    private MetricRowViewModel? _pressedRow;
    private int _pressedIndex;
    private Point _pressPoint;
    private bool _dragging;
    // Set once the user answered the pending-changes question, so the second Close goes through.
    private bool _closeConfirmed;

    /// <summary>Creates the window; its DataContext is the view model.</summary>
    public SettingsWindow()
    {
        InitializeComponent();
        MetricList.AddHandler(PointerPressedEvent, OnMetricPressed, RoutingStrategies.Tunnel);
        MetricList.AddHandler(PointerMovedEvent, OnMetricMoved, RoutingStrategies.Tunnel);
        MetricList.AddHandler(PointerReleasedEvent, OnMetricReleased, RoutingStrategies.Tunnel);
        MetricList.AddHandler(PointerCaptureLostEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble);
    }

    /// <summary>The window is closing for good; its normal size, to open it the same next time.</summary>
    public event EventHandler<Size>? SizeToRemember;

    private SettingsViewModel ViewModel => (SettingsViewModel)DataContext!;

    // Pending changes: apply, discard or keep editing. Invalid changes can only be discarded. Closing doesn't wait for a
    // dialog, so the close is cancelled, the question asked, and the window closed again once it's answered.
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);

        if (!_closeConfirmed && e.CloseReason == WindowCloseReason.WindowClosing && ViewModel.HasPendingChanges)
        {
            e.Cancel = true;
            _ = ConfirmClose();
            return;
        }

        if (!e.Cancel && WindowState == WindowState.Normal)
        {
            SizeToRemember?.Invoke(this, ClientSize);
        }
    }

    private async Task ConfirmClose()
    {
        if (!ViewModel.CanApplyAll)
        {
            int discard = await MessageWindow.Show(this, Strings.Settings_UnappliedTitle, UnappliedMessage(Strings.Unapplied_Invalid), [Strings.Common_Ok, Strings.Common_Cancel]);

            if (discard != 0)
            {
                return;
            }
        }
        else
        {
            const int Apply = 0;
            const int Cancel = 2;
            int choice = await MessageWindow.Show(this, Strings.Settings_UnappliedTitle, UnappliedMessage(Strings.Unapplied_Apply), [Strings.Common_Yes, Strings.Common_No, Strings.Common_Cancel]);

            if (choice == Cancel)
            {
                return;
            }

            if (choice == Apply)
            {
                ViewModel.ApplyAll();
            }
        }

        _closeConfirmed = true;
        Close();
    }

    // "There are unapplied changes in:", the tabs as a list, and the question.
    private string UnappliedMessage(string question)
    {
        string tabs = string.Join(Environment.NewLine, ViewModel.PendingTabs.Select(tab => Localizer.Format(Strings.Format_ListItem, tab)));
        return string.Join(Environment.NewLine + Environment.NewLine, Strings.Unapplied_Tabs, tabs, question);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void OnMetricPressed(object? sender, PointerPressedEventArgs e)
    {
        // Clicking the checkbox toggles it instead of starting a drag.
        if (!e.GetCurrentPoint(MetricList).Properties.IsLeftButtonPressed || IsInside<CheckBox>(e.Source))
        {
            _pressedRow = null;
            return;
        }

        _pressedRow = RowOf(e.Source);
        _pressedIndex = _pressedRow is null ? -1 : ViewModel.Metrics.IndexOf(_pressedRow);
        _pressPoint = e.GetPosition(MetricList);
    }

    private void OnMetricMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedRow is not MetricRowViewModel dragged)
        {
            return;
        }

        Point position = e.GetPosition(MetricList);

        if (!_dragging)
        {
            Vector moved = position - _pressPoint;

            if (Math.Abs(moved.X) < DragThreshold && Math.Abs(moved.Y) < DragThreshold)
            {
                return;
            }

            _dragging = true;
            dragged.IsDragging = true;
            // Keeps the moves coming while the pointer is over another row or outside the list.
            e.Pointer.Capture(MetricList);
        }

        // Rows move live while dragging, so the list shows where the item will land.
        if (RowOf(MetricList.InputHitTest(position)) is MetricRowViewModel target && target != dragged)
        {
            ViewModel.MoveMetric(dragged, ViewModel.Metrics.IndexOf(target));
        }
    }

    private void OnMetricReleased(object? sender, PointerReleasedEventArgs e)
    {
        // Dropped outside the list: back to where it was.
        if (_dragging && _pressedRow is MetricRowViewModel dragged && !new Rect(MetricList.Bounds.Size).Contains(e.GetPosition(MetricList)))
        {
            ViewModel.MoveMetric(dragged, _pressedIndex);
        }

        e.Pointer.Capture(null);
        EndDrag();
    }

    private void EndDrag()
    {
        if (_pressedRow is MetricRowViewModel row)
        {
            row.IsDragging = false;
        }

        _pressedRow = null;
        _dragging = false;
    }

    // Row of the element under the pointer.
    private static MetricRowViewModel? RowOf(object? source) =>
        (source as StyledElement)?.DataContext as MetricRowViewModel;

    // True when the element is inside a control of type T.
    private static bool IsInside<T>(object? source)
        where T : Visual =>
        source is Visual visual && (visual is T || visual.FindAncestorOfType<T>() is not null);
}
