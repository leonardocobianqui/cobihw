using CobiHw.Core;
using CobiHw.Presentation.History;

namespace CobiHw.Presentation.Tests.History;

public sealed class NetworkHistoryTests
{
    private static readonly Guid Wifi = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Vpn = Guid.Parse("00000000-0000-0000-0000-000000000002");

    [Fact]
    public void Record_AddsToTheTotalAndToEachDevice_AndKeepsTheLatestName()
    {
        var history = new NetworkHistory();
        var day = new DateOnly(2026, 12, 15);

        history.Record(day, new NetworkUsage(100, 10, [new DeviceUsage(Wifi, "Wi-Fi", 100, 10), new DeviceUsage(Vpn, "VPN", 40, 4)]));
        history.Record(day, new NetworkUsage(5, 1, [new DeviceUsage(Wifi, "Wi-Fi 2", 5, 1)]));

        Assert.Equal(new UsageBytes(105, 11), history.On(day, null));
        Assert.Equal(new UsageBytes(105, 11), history.On(day, Wifi));
        Assert.Equal(new UsageBytes(40, 4), history.On(day, Vpn));
        Assert.Equal("Wi-Fi 2", history.DeviceNames[Wifi]);
    }

    [Fact]
    public void Record_NothingMoved_AddsNoDay()
    {
        var history = new NetworkHistory();

        history.Record(new DateOnly(2026, 12, 15), NetworkUsage.None);

        Assert.True(history.IsEmpty);
    }

    [Fact]
    public void Summarize_Week_IsIsoMondayToSunday_AcrossTheNewYear()
    {
        NetworkHistory history = WithTotals(
            (new DateOnly(2026, 12, 27), 1),
            (new DateOnly(2026, 12, 28), 2),
            (new DateOnly(2027, 1, 3), 4),
            (new DateOnly(2027, 1, 4), 8));

        IReadOnlyList<PeriodUsage> weeks = history.Summarize(HistoryPeriod.Week, null);

        Assert.Equal(
            [
                (new DateOnly(2027, 1, 4), new DateOnly(2027, 1, 10), 8UL),
                (new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 3), 6UL),
                (new DateOnly(2026, 12, 21), new DateOnly(2026, 12, 27), 1UL),
            ],
            weeks.Select(week => (week.Start, week.End, week.Bytes.Received)));
    }

    [Fact]
    public void Summarize_MonthAndYear_NewestFirst_WithTheirLastDay()
    {
        NetworkHistory history = WithTotals(
            (new DateOnly(2027, 1, 31), 1),
            (new DateOnly(2028, 2, 1), 2),
            (new DateOnly(2028, 2, 29), 4));

        Assert.Equal(
            [(new DateOnly(2028, 2, 1), new DateOnly(2028, 2, 29), 6UL), (new DateOnly(2027, 1, 1), new DateOnly(2027, 1, 31), 1UL)],
            history.Summarize(HistoryPeriod.Month, null).Select(month => (month.Start, month.End, month.Bytes.Received)));
        Assert.Equal(
            [(new DateOnly(2028, 1, 1), new DateOnly(2028, 12, 31), 6UL), (new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31), 1UL)],
            history.Summarize(HistoryPeriod.Year, null).Select(year => (year.Start, year.End, year.Bytes.Received)));
    }

    [Fact]
    public void Summarize_LeavesOutPeriodsWithoutUsage_ForTheChosenDevice()
    {
        var history = new NetworkHistory();
        history.Record(new DateOnly(2026, 12, 14), new NetworkUsage(0, 0, [new DeviceUsage(Vpn, "VPN", 7, 0)]));
        history.Record(new DateOnly(2026, 12, 15), new NetworkUsage(9, 0, [new DeviceUsage(Wifi, "Wi-Fi", 9, 0)]));

        PeriodUsage total = Assert.Single(history.Summarize(HistoryPeriod.Day, null));
        PeriodUsage vpn = Assert.Single(history.Summarize(HistoryPeriod.Day, Vpn));

        Assert.Equal(new DateOnly(2026, 12, 15), total.Start);
        Assert.Equal(new DateOnly(2026, 12, 14), vpn.Start);
    }

    [Fact]
    public void Merge_AddsTheDays_AndNamesAlreadyHereWin()
    {
        var day = new DateOnly(2026, 12, 15);
        var current = new NetworkHistory();
        current.Record(day, new NetworkUsage(1, 0, [new DeviceUsage(Wifi, "Wi-Fi new", 1, 0)]));
        var saved = new NetworkHistory();
        saved.Record(day, new NetworkUsage(10, 0, [new DeviceUsage(Wifi, "Wi-Fi old", 10, 0), new DeviceUsage(Vpn, "VPN", 3, 0)]));

        current.Merge(saved);

        Assert.Equal(11UL, current.On(day, null).Received);
        Assert.Equal(11UL, current.On(day, Wifi).Received);
        Assert.Equal("Wi-Fi new", current.DeviceNames[Wifi]);
        Assert.Equal("VPN", current.DeviceNames[Vpn]);
    }

    [Fact]
    public void Clear_ForgetsDaysAndDevices()
    {
        NetworkHistory history = WithTotals((new DateOnly(2026, 12, 15), 1));
        history.NameDevice(Wifi, "Wi-Fi");

        history.Clear();

        Assert.True(history.IsEmpty);
        Assert.Empty(history.DeviceNames);
    }

    private static NetworkHistory WithTotals(params (DateOnly Date, ulong Received)[] days)
    {
        var history = new NetworkHistory();

        foreach ((DateOnly date, ulong received) in days)
        {
            history.Record(date, new NetworkUsage(received, 0, []));
        }

        return history;
    }
}
