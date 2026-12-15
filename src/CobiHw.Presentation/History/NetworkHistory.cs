using CobiHw.Core;

namespace CobiHw.Presentation.History;

/// <summary>Bytes received and sent.</summary>
/// <param name="Received">Bytes received.</param>
/// <param name="Sent">Bytes sent.</param>
public readonly record struct UsageBytes(ulong Received, ulong Sent)
{
    /// <summary>Received plus sent.</summary>
    public ulong Total => Received + Sent;

    /// <summary>True when nothing moved.</summary>
    public bool IsZero => Received == 0 && Sent == 0;

    public static UsageBytes operator +(UsageBytes left, UsageBytes right) =>
        new(left.Received + right.Received, left.Sent + right.Sent);
}

/// <summary>How the history is grouped.</summary>
public enum HistoryPeriod
{
    Day,
    /// <summary>ISO 8601 week: Monday to Sunday, whatever the language.</summary>
    Week,
    Month,
    Year,
}

/// <summary>Usage of one period.</summary>
/// <param name="Period">How it's grouped.</param>
/// <param name="Start">First day of the period.</param>
/// <param name="End">Last day of the period.</param>
/// <param name="Bytes">Bytes in the period.</param>
public sealed record PeriodUsage(HistoryPeriod Period, DateOnly Start, DateOnly End, UsageBytes Bytes);

/// <summary>Usage of one day, as saved.</summary>
/// <param name="Date">Local date.</param>
/// <param name="Total">The widget total: physical adapters only.</param>
/// <param name="Devices">Each device that moved bytes that day, by id.</param>
public sealed record DayUsage(DateOnly Date, UsageBytes Total, IReadOnlyDictionary<Guid, UsageBytes> Devices);

/// <summary>
/// Network usage per local day, for the widget total and for each device; weeks, months and years are sums of days.
/// </summary>
/// <remarks>
/// The total is kept on its own rather than summed from the devices, so it counts exactly what the widget counts:
/// physical adapters, without the VPN traffic that also goes through them.
/// Not thread-safe; the app uses it from the UI thread.
/// </remarks>
public sealed class NetworkHistory
{
    private readonly SortedDictionary<DateOnly, Day> _days = [];
    private readonly Dictionary<Guid, string> _deviceNames = [];

    /// <summary>Every device that has usage, with the name it had last.</summary>
    public IReadOnlyDictionary<Guid, string> DeviceNames => _deviceNames;

    /// <summary>True when nothing was recorded.</summary>
    public bool IsEmpty => _days.Count == 0;

    /// <summary>Every day with usage, oldest first.</summary>
    public IEnumerable<DayUsage> Days =>
        _days.Select(day => new DayUsage(day.Key, day.Value.Total, day.Value.Devices.AsReadOnly()));

    /// <summary>Adds usage to a day.</summary>
    /// <param name="date">Local date the usage belongs to.</param>
    /// <param name="usage">Usage handed over by the monitor.</param>
    public void Record(DateOnly date, NetworkUsage usage)
    {
        if (usage.IsEmpty)
        {
            return;
        }

        Day day = DayAt(date);
        day.Total += new UsageBytes(usage.ReceivedBytes, usage.SentBytes);

        foreach (DeviceUsage device in usage.Devices)
        {
            day.Add(device.Id, new UsageBytes(device.ReceivedBytes, device.SentBytes));
            _deviceNames[device.Id] = device.Name;
        }
    }

    /// <summary>Adds a saved day, as read from a file.</summary>
    public void Add(DayUsage saved)
    {
        Day day = DayAt(saved.Date);
        day.Total += saved.Total;

        foreach ((Guid id, UsageBytes bytes) in saved.Devices)
        {
            day.Add(id, bytes);
        }
    }

    /// <summary>Names a device, unless it already has a name.</summary>
    public void NameDevice(Guid id, string name) => _deviceNames.TryAdd(id, name);

    /// <summary>Adds everything in <paramref name="other"/>; names already here win, since they're newer.</summary>
    public void Merge(NetworkHistory other)
    {
        foreach (DayUsage day in other.Days)
        {
            Add(day);
        }

        foreach ((Guid id, string name) in other._deviceNames)
        {
            NameDevice(id, name);
        }
    }

    /// <summary>Forgets everything.</summary>
    public void Clear()
    {
        _days.Clear();
        _deviceNames.Clear();
    }

    /// <summary>Usage of one day.</summary>
    /// <param name="date">Local date.</param>
    /// <param name="device">A device, or null for the widget total.</param>
    public UsageBytes On(DateOnly date, Guid? device) =>
        _days.TryGetValue(date, out Day? day) ? day.Of(device) : default;

    /// <summary>Usage grouped by period, newest first; periods without usage are left out.</summary>
    /// <param name="period">How to group.</param>
    /// <param name="device">A device, or null for the widget total.</param>
    public IReadOnlyList<PeriodUsage> Summarize(HistoryPeriod period, Guid? device)
    {
        var periods = new List<PeriodUsage>();

        foreach ((DateOnly date, Day day) in _days.Reverse())
        {
            UsageBytes bytes = day.Of(device);

            if (bytes.IsZero)
            {
                continue;
            }

            DateOnly start = StartOf(period, date);

            if (periods.Count > 0 && periods[^1].Start == start)
            {
                periods[^1] = periods[^1] with { Bytes = periods[^1].Bytes + bytes };
            }
            else
            {
                periods.Add(new PeriodUsage(period, start, EndOf(period, start), bytes));
            }
        }

        return periods;
    }

    /// <summary>First day of the period that contains <paramref name="date"/>.</summary>
    public static DateOnly StartOf(HistoryPeriod period, DateOnly date) => period switch
    {
        HistoryPeriod.Day => date,
        // DayOfWeek counts from Sunday; ISO weeks start on Monday.
        HistoryPeriod.Week => date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
        HistoryPeriod.Month => new DateOnly(date.Year, date.Month, 1),
        HistoryPeriod.Year => new DateOnly(date.Year, 1, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(period), period, null),
    };

    /// <summary>Last day of the period that starts on <paramref name="start"/>.</summary>
    public static DateOnly EndOf(HistoryPeriod period, DateOnly start) => period switch
    {
        HistoryPeriod.Day => start,
        HistoryPeriod.Week => start.AddDays(6),
        HistoryPeriod.Month => start.AddMonths(1).AddDays(-1),
        HistoryPeriod.Year => new DateOnly(start.Year, 12, 31),
        _ => throw new ArgumentOutOfRangeException(nameof(period), period, null),
    };

    private Day DayAt(DateOnly date)
    {
        if (!_days.TryGetValue(date, out Day? day))
        {
            day = new Day();
            _days[date] = day;
        }

        return day;
    }

    private sealed class Day
    {
        public UsageBytes Total { get; set; }

        public Dictionary<Guid, UsageBytes> Devices { get; } = [];

        public void Add(Guid id, UsageBytes bytes) => Devices[id] = Devices.GetValueOrDefault(id) + bytes;

        public UsageBytes Of(Guid? device) => device is Guid id ? Devices.GetValueOrDefault(id) : Total;
    }
}
