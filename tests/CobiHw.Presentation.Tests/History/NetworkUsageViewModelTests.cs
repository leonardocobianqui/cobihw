using CobiHw.Core;
using CobiHw.Presentation.History;
using CobiHw.Presentation.Localization;
using Microsoft.Extensions.Time.Testing;

namespace CobiHw.Presentation.Tests.History;

/// <summary>Tests that set the app language, which is global: they never run alongside other tests.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LanguageCollection
{
    public const string Name = "Language";
}

[Collection(LanguageCollection.Name)]
public sealed class NetworkUsageViewModelTests : IDisposable
{
    private static readonly Guid Ethernet = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Vpn = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly DateOnly Monday = new(2026, 12, 14);
    private static readonly DateOnly Tuesday = new(2026, 12, 15);

    private readonly NetworkHistory _history = new();
    private readonly FakeTimeProvider _time = new();

    public NetworkUsageViewModelTests()
    {
        Localizer.Instance.SetLanguage("pt-BR");
        _time.Advance(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero) - _time.GetUtcNow());
    }

    public void Dispose() => Localizer.Instance.SetLanguage("pt-BR");

    [Fact]
    public void Rows_NewestFirst_WithBothBarsOnTheScaleOfTheLargestValue()
    {
        Record(Monday, 3_800, 640);
        Record(Tuesday, 1_000, 950);

        using NetworkUsageViewModel usage = Create();

        Assert.Equal([Tuesday, Monday], usage.Rows.Select(row => row.Start));
        Assert.Equal(1_000 / 3_800.0, usage.Rows[0].ReceivedShare, 6);
        Assert.Equal(950 / 3_800.0, usage.Rows[0].SentShare, 6);
        Assert.Equal(1.0, usage.Rows[1].ReceivedShare, 6);
        Assert.Equal(640 / 3_800.0, usage.Rows[1].SentShare, 6);
        Assert.True(usage.Rows[0].IsCurrent);
        Assert.False(usage.Rows[1].IsCurrent);
    }

    [Fact]
    public void Labels_FollowTheAppLanguage()
    {
        Record(Monday, 1, 0);
        using NetworkUsageViewModel usage = Create();

        Assert.Equal("seg, 14/12/2026", usage.Rows[0].Label);
        usage.PeriodIndex = 1;
        Assert.Equal("Semana 51 · 14/12/2026 – 20/12/2026", usage.Rows[0].Label);
        usage.PeriodIndex = 2;
        Assert.Equal("Dezembro de 2026", usage.Rows[0].Label);
        usage.PeriodIndex = 3;
        Assert.Equal("2026", usage.Rows[0].Label);

        Localizer.Instance.SetLanguage("en-US");
        usage.PeriodIndex = 0;
        Assert.Equal("Mon, 12/14/2026", usage.Rows[0].Label);
        Assert.Equal("Total (physical adapters)", usage.Devices[0].Name);
    }

    [Fact]
    public void Update_KeepsTheRowsOnScreen_AndPutsANewDayOnTop()
    {
        Record(Tuesday, 100, 0);
        using NetworkUsageViewModel usage = Create();
        UsageRowViewModel tuesday = usage.Rows[0];

        Record(Tuesday, 50, 0);
        usage.Update(Network());
        Assert.Same(tuesday, Assert.Single(usage.Rows));
        Assert.Equal(DisplayFormat.Size(150), tuesday.Received);

        _time.Advance(TimeSpan.FromDays(1));
        Record(Tuesday.AddDays(1), 7, 0);
        usage.Update(Network());

        Assert.Equal(2, usage.Rows.Count);
        Assert.Same(tuesday, usage.Rows[1]);
        Assert.False(tuesday.IsCurrent);
        Assert.True(usage.Rows[0].IsCurrent);
    }

    [Fact]
    public void Devices_TotalFirst_ThenEveryRecordedDeviceByName_AlsoOnesNotConnectedNow()
    {
        _history.Record(Monday, new NetworkUsage(10, 0, [new DeviceUsage(Vpn, "VPN", 3, 0), new DeviceUsage(Ethernet, "Ethernet", 10, 0)]));
        using NetworkUsageViewModel usage = Create(Network(sessionReceived: 99, ethernetSessionReceived: 42));

        Assert.Equal([null, Ethernet, Vpn], usage.Devices.Select(device => device.Id));
        Assert.Equal(DisplayFormat.Size(99), usage.SessionReceived);

        usage.SelectedDevice = usage.Devices[1];
        Assert.Equal(DisplayFormat.Size(42), usage.SessionReceived);
        Assert.Equal(DisplayFormat.Size(10), usage.Rows[0].Received);

        usage.SelectedDevice = usage.Devices[2];
        Assert.Equal(DisplayFormat.Unavailable, usage.SessionReceived);
        Assert.Equal(DisplayFormat.Size(3), usage.Rows[0].Received);
    }

    [Fact]
    public void Today_AndSince_ComeFromTheHistory()
    {
        Record(Monday, 1, 0);
        Record(Tuesday, 300, 20);

        using NetworkUsageViewModel usage = Create();

        Assert.Equal(DisplayFormat.Size(300), usage.TodayReceived);
        Assert.Equal(DisplayFormat.Size(320), usage.TodayTotal);
        Assert.Equal("Desde 14/12/2026 · conta enquanto o cobihw está aberto", usage.Since);
        Assert.True(usage.HasHistory);
    }

    [Fact]
    public void Refresh_AfterTheHistoryIsCleared_EmptiesTheTable_AndGoesBackToTheTotal()
    {
        _history.Record(Monday, new NetworkUsage(10, 0, [new DeviceUsage(Ethernet, "Ethernet", 10, 0)]));
        using NetworkUsageViewModel usage = Create();
        usage.SelectedDevice = usage.Devices[1];

        _history.Clear();
        usage.Refresh();

        Assert.Empty(usage.Rows);
        Assert.False(usage.HasHistory);
        Assert.Null(Assert.Single(usage.Devices).Id);
        Assert.Same(usage.Devices[0], usage.SelectedDevice);
    }

    [Fact]
    public void Export_WritesEverything_WhateverIsChosen()
    {
        _history.Record(Monday, new NetworkUsage(10, 0, [new DeviceUsage(Ethernet, "Ethernet", 10, 0), new DeviceUsage(Vpn, "VPN", 3, 0)]));
        using NetworkUsageViewModel usage = Create();
        usage.SelectedDevice = usage.Devices[2];
        usage.PeriodIndex = 3;

        using var stream = new MemoryStream();
        usage.Export(stream, HistoryFileType.Csv);
        string csv = System.Text.Encoding.UTF8.GetString(stream.ToArray());

        // The app is in Portuguese, but the separator follows the system's regional format, as Excel does.
        string separator = Localizer.RegionalFormat.TextInfo.ListSeparator;
        Assert.StartsWith(string.Join(separator, "\uFEFFData", "Dispositivo", "Recebido (bytes)", "Enviado (bytes)"), csv);
        Assert.Contains("Total (adaptadores físicos)", csv);
        Assert.Contains("Ethernet", csv);
        Assert.Contains("VPN", csv);
        Assert.Equal("cobihw-uso-de-rede-2026-12-15", usage.SuggestedFileName);
    }

    private NetworkUsageViewModel Create(NetworkSnapshot? network = null) => new(_history, _time, network);

    private void Record(DateOnly date, ulong received, ulong sent) =>
        _history.Record(date, new NetworkUsage(received, sent, [new DeviceUsage(Ethernet, "Ethernet", received, sent)]));

    private static NetworkSnapshot Network(ulong sessionReceived = 0, ulong ethernetSessionReceived = 0) =>
        new(null, null, sessionReceived, 0, [new DeviceTraffic(Ethernet, "Ethernet", true, null, null, ethernetSessionReceived, 0, 0, 0)]);
}
