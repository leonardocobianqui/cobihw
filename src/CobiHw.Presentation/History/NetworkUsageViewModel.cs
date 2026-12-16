using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CobiHw.Core;
using CobiHw.Presentation.Localization;
using CobiHw.Presentation.Resources;

namespace CobiHw.Presentation.History;

/// <summary>Format of an exported history file.</summary>
public enum HistoryFileType
{
    /// <summary>One row per day and device, for spreadsheets.</summary>
    Csv,
    /// <summary>The history as saved, without the computer and user.</summary>
    Json,
}

/// <summary>One choice in the device list: the widget total or a device.</summary>
public sealed partial class UsageDeviceChoice(Guid? id, string name) : ObservableObject
{
    /// <summary>The device, or null for the widget total.</summary>
    public Guid? Id { get; } = id;

    /// <summary>Name shown in the list.</summary>
    [ObservableProperty] private string _name = name;
}

/// <summary>One row of the usage table.</summary>
public sealed partial class UsageRowViewModel(DateOnly start) : ObservableObject
{
    /// <summary>First day of the period; identifies the row while the window is open.</summary>
    public DateOnly Start { get; } = start;

    /// <summary>The period, e.g. "Tue, 12/15/2026" or "December 2026".</summary>
    [ObservableProperty] private string _label = string.Empty;

    [ObservableProperty] private string _received = string.Empty;

    [ObservableProperty] private string _sent = string.Empty;

    [ObservableProperty] private string _total = string.Empty;

    /// <summary>Length of the received bar, 0 to 1. Both bars share one scale: the largest value in the table.</summary>
    [ObservableProperty] private double _receivedShare;

    /// <summary>Length of the sent bar, 0 to 1, on the same scale as <see cref="ReceivedShare"/>.</summary>
    [ObservableProperty] private double _sentShare;

    /// <summary>True for the period that contains today.</summary>
    [ObservableProperty] private bool _isCurrent;
}

/// <summary>
/// State of the network usage window: the device and period chosen, the session and today summary, and the table.
/// </summary>
/// <remarks>
/// Updated after every reading while the window is open. Rows are updated in place and new periods are added at the
/// top, so the list keeps its scroll position and selection.
/// </remarks>
public sealed partial class NetworkUsageViewModel : ObservableObject, IDisposable
{
    private static readonly HistoryPeriod[] Periods = [HistoryPeriod.Day, HistoryPeriod.Week, HistoryPeriod.Month, HistoryPeriod.Year];

    private readonly NetworkHistory _history;
    private readonly TimeProvider _time;
    private NetworkSnapshot? _network;

    /// <summary>Creates the state from the history recorded so far.</summary>
    /// <param name="history">The app's history; this view model only reads it.</param>
    /// <param name="time">Clock that decides what "today" is.</param>
    /// <param name="network">Latest network reading, for the session totals; null before the first one.</param>
    public NetworkUsageViewModel(NetworkHistory history, TimeProvider time, NetworkSnapshot? network)
    {
        _history = history;
        _time = time;
        _network = network;
        Devices = [new UsageDeviceChoice(null, Strings.NetworkUsage_Total)];
        _selectedDevice = Devices[0];
        Localizer.Instance.CultureChanged += OnCultureChanged;
        Refresh();
    }

    /// <summary>The widget total first, then every device in the history, also those not connected now.</summary>
    public ObservableCollection<UsageDeviceChoice> Devices { get; }

    /// <summary>Periods, newest first; only those with usage.</summary>
    public ObservableCollection<UsageRowViewModel> Rows { get; } = [];

    /// <summary>Chosen device; the list may set it to null while it changes, which means the total.</summary>
    [ObservableProperty] private UsageDeviceChoice? _selectedDevice;

    /// <summary>Chosen tab: 0 day, 1 week, 2 month, 3 year.</summary>
    [ObservableProperty] private int _periodIndex;

    [ObservableProperty] private string _sessionReceived = DisplayFormat.Unavailable;

    [ObservableProperty] private string _sessionSent = DisplayFormat.Unavailable;

    [ObservableProperty] private string _todayReceived = string.Empty;

    [ObservableProperty] private string _todaySent = string.Empty;

    [ObservableProperty] private string _todayTotal = string.Empty;

    /// <summary>First day recorded and what the history counts, for the footer.</summary>
    [ObservableProperty] private string _since = string.Empty;

    /// <summary>False until something is recorded; the window then explains instead of showing an empty table.</summary>
    [ObservableProperty] private bool _hasHistory;

    /// <summary>File name offered when exporting, without the extension.</summary>
    public string SuggestedFileName =>
        Localizer.Format(Strings.NetworkUsage_FileName, Today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    private HistoryPeriod Period => Periods[Math.Clamp(PeriodIndex, 0, Periods.Length - 1)];

    /// <summary>Shows a new reading and what the history holds now.</summary>
    /// <param name="network">Latest network reading.</param>
    public void Update(NetworkSnapshot network)
    {
        _network = network;
        Refresh();
    }

    /// <summary>Shows what the history holds now, e.g. after it was cleared.</summary>
    public void Refresh()
    {
        SyncDevices();
        UpdateSummary();
        SyncRows();
    }

    /// <summary>Writes the whole history, every day and every device, whatever is chosen in the window.</summary>
    /// <param name="stream">Where to write.</param>
    /// <param name="type">File format.</param>
    public void Export(Stream stream, HistoryFileType type)
    {
        if (type == HistoryFileType.Json)
        {
            HistoryExport.WriteJson(_history, stream);
            return;
        }

        var labels = new CsvLabels(Strings.Csv_Date, Strings.Csv_Device, Strings.Csv_Received, Strings.Csv_Sent, Strings.NetworkUsage_Total);
        HistoryExport.WriteCsv(_history, stream, labels, Localizer.RegionalFormat);
    }

    public void Dispose() => Localizer.Instance.CultureChanged -= OnCultureChanged;

    partial void OnSelectedDeviceChanged(UsageDeviceChoice? value) => Rebuild();

    partial void OnPeriodIndexChanged(int value) => Rebuild();

    // Another device or period: the rows describe something else, so they start over.
    private void Rebuild()
    {
        Rows.Clear();
        UpdateSummary();
        SyncRows();
    }

    private void OnCultureChanged(object? sender, EventArgs e)
    {
        Devices[0].Name = Strings.NetworkUsage_Total;
        OnPropertyChanged(nameof(SuggestedFileName));
        Refresh();
    }

    // Adds devices as they appear in the history, in name order, and drops them once the history is cleared.
    private void SyncDevices()
    {
        for (int i = Devices.Count - 1; i > 0; i--)
        {
            if (!_history.DeviceNames.ContainsKey(Devices[i].Id!.Value))
            {
                Devices.RemoveAt(i);
            }
        }

        foreach ((Guid id, string name) in _history.DeviceNames)
        {
            if (Devices.Skip(1).FirstOrDefault(device => device.Id == id) is UsageDeviceChoice existing)
            {
                existing.Name = name;
                continue;
            }

            int index = 1;

            while (index < Devices.Count && string.Compare(Devices[index].Name, name, Localizer.Instance.Culture, CompareOptions.IgnoreCase) <= 0)
            {
                index++;
            }

            Devices.Insert(index, new UsageDeviceChoice(id, name));
        }

        if (SelectedDevice is null || !Devices.Contains(SelectedDevice))
        {
            SelectedDevice = Devices[0];
        }
    }

    private void UpdateSummary()
    {
        Guid? device = SelectedDevice?.Id;

        // A device that isn't connected now has no session to show.
        DeviceTraffic? traffic = device is Guid id ? _network?.Find(id) : null;
        (ulong Received, ulong Sent)? session = _network is null ? null
            : device is null ? (_network.SessionReceivedBytes, _network.SessionSentBytes)
            : traffic is null ? null
            : (traffic.SessionReceivedBytes, traffic.SessionSentBytes);
        SessionReceived = session is null ? DisplayFormat.Unavailable : DisplayFormat.Size(session.Value.Received);
        SessionSent = session is null ? DisplayFormat.Unavailable : DisplayFormat.Size(session.Value.Sent);

        UsageBytes today = _history.On(Today(), device);
        TodayReceived = DisplayFormat.Size(today.Received);
        TodaySent = DisplayFormat.Size(today.Sent);
        TodayTotal = DisplayFormat.Size(today.Total);

        DayUsage? first = _history.Days.FirstOrDefault();
        HasHistory = first is not null;
        Since = first is null ? string.Empty : Localizer.Format(Strings.NetworkUsage_Since, first.Date.ToString("d", Localizer.Instance.Culture));
    }

    // Rows already shown are updated in place; a new period goes in at its position (the top, as time goes by).
    private void SyncRows()
    {
        HistoryPeriod period = Period;
        IReadOnlyList<PeriodUsage> periods = _history.Summarize(period, SelectedDevice?.Id);
        ulong scale = periods.Count == 0 ? 0 : periods.Max(usage => Math.Max(usage.Bytes.Received, usage.Bytes.Sent));
        DateOnly today = Today();

        for (int i = 0; i < periods.Count; i++)
        {
            PeriodUsage usage = periods[i];
            int index = IndexOfRow(usage.Start, i);

            if (index < 0)
            {
                Rows.Insert(i, new UsageRowViewModel(usage.Start));
            }
            else if (index > i)
            {
                Rows.Move(index, i);
            }

            UsageRowViewModel row = Rows[i];
            row.Label = Label(period, usage.Start, usage.End);
            row.Received = DisplayFormat.Size(usage.Bytes.Received);
            row.Sent = DisplayFormat.Size(usage.Bytes.Sent);
            row.Total = DisplayFormat.Size(usage.Bytes.Total);
            row.ReceivedShare = Share(usage.Bytes.Received, scale);
            row.SentShare = Share(usage.Bytes.Sent, scale);
            row.IsCurrent = usage.Start <= today && today <= usage.End;
        }

        while (Rows.Count > periods.Count)
        {
            Rows.RemoveAt(Rows.Count - 1);
        }
    }

    private int IndexOfRow(DateOnly start, int from)
    {
        for (int i = from; i < Rows.Count; i++)
        {
            if (Rows[i].Start == start)
            {
                return i;
            }
        }

        return -1;
    }

    private DateOnly Today() => DateOnly.FromDateTime(_time.GetLocalNow().DateTime);

    private static double Share(ulong bytes, ulong scale) => scale == 0 ? 0 : (double)bytes / scale;

    private static string Label(HistoryPeriod period, DateOnly start, DateOnly end)
    {
        CultureInfo culture = Localizer.Instance.Culture;

        return period switch
        {
            // Abbreviated day names end in a period in some languages ("ter."); the comma after it would read badly.
            HistoryPeriod.Day => Localizer.Format(
                Strings.NetworkUsage_DayLabel,
                culture.DateTimeFormat.GetAbbreviatedDayName(start.DayOfWeek).TrimEnd('.'),
                start.ToString("d", culture)),
            HistoryPeriod.Week => Localizer.Format(
                Strings.NetworkUsage_WeekLabel,
                ISOWeek.GetWeekOfYear(start.ToDateTime(TimeOnly.MinValue)),
                start.ToString("d", culture),
                end.ToString("d", culture)),
            HistoryPeriod.Month => Capitalize(start.ToString("Y", culture), culture),
            _ => start.Year.ToString(culture),
        };
    }

    // Month names are lowercase in Portuguese, Spanish and Russian ("dezembro de 2026"); as a row title they start capitalized.
    private static string Capitalize(string text, CultureInfo culture) =>
        text.Length == 0 ? text : culture.TextInfo.ToUpper(text[0]) + text[1..];
}
