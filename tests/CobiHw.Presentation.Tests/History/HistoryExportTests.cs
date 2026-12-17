using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using CobiHw.Core;
using CobiHw.Presentation.History;

namespace CobiHw.Presentation.Tests.History;

public sealed class HistoryExportTests
{
    private static readonly Guid Wifi = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Vpn = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly CsvLabels Labels = new("Data", "Dispositivo", "Recebido (bytes)", "Enviado (bytes)", "Total");

    [Fact]
    public void Csv_InPortuguese_UsesTheSemicolonExcelExpects_WithTheTotalFirstEachDay()
    {
        byte[] csv = Csv(new CultureInfo("pt-BR"));

        Assert.Equal(Encoding.UTF8.Preamble.ToArray(), csv[..3]);
        Assert.Equal(
            "Data;Dispositivo;Recebido (bytes);Enviado (bytes)\r\n" +
            "2026-12-14;Total;1500000000;20\r\n" +
            "2026-12-14;\"VPN; trabalho\";300;3\r\n" +
            "2026-12-14;\"Wi-Fi \"\"casa\"\"\";1500000000;20\r\n" +
            "2026-12-15;Total;9;0\r\n" +
            "2026-12-15;\"Wi-Fi \"\"casa\"\"\";9;0\r\n",
            Encoding.UTF8.GetString(csv[3..]));
    }

    [Fact]
    public void Csv_InEnglish_UsesTheComma()
    {
        string csv = Encoding.UTF8.GetString(Csv(new CultureInfo("en-US"))[3..]);

        Assert.StartsWith("Data,Dispositivo,Recebido (bytes),Enviado (bytes)\r\n2026-12-14,Total,1500000000,20\r\n", csv);
        Assert.Contains("2026-12-14,VPN; trabalho,300,3\r\n", csv);
    }

    [Fact]
    public void Json_HasTheHistoryWithoutTheComputer_AndReadsBack()
    {
        using var stream = new MemoryStream();
        HistoryExport.WriteJson(History(), stream);

        JsonObject document = JsonNode.Parse(stream.ToArray())!.AsObject();
        NetworkHistory exported = HistoryJson.FromNode(document["History"], out bool repaired);
        Assert.False(repaired);

        Assert.Equal(1, (int)document["Format"]!);
        Assert.Null(document["Computer"]);
        Assert.Equal(new UsageBytes(1_500_000_009, 20), exported.Days.Aggregate(default(UsageBytes), (sum, day) => sum + day.Total));
        Assert.Equal("VPN; trabalho", exported.DeviceNames[Vpn]);
    }

    private static byte[] Csv(CultureInfo culture)
    {
        using var stream = new MemoryStream();
        HistoryExport.WriteCsv(History(), stream, Labels, culture);
        return stream.ToArray();
    }

    // Names with the separator and with quotes, to check the quoting.
    private static NetworkHistory History()
    {
        var history = new NetworkHistory();
        history.Record(new DateOnly(2026, 12, 14), new NetworkUsage(1_500_000_000, 20,
        [
            new DeviceUsage(Wifi, "Wi-Fi \"casa\"", 1_500_000_000, 20),
            new DeviceUsage(Vpn, "VPN; trabalho", 300, 3),
        ]));
        history.Record(new DateOnly(2026, 12, 15), new NetworkUsage(9, 0, [new DeviceUsage(Wifi, "Wi-Fi \"casa\"", 9, 0)]));
        return history;
    }
}
