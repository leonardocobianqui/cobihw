using System.Text.Json;
using System.Text.Json.Nodes;
using CobiHw.Presentation.Settings;

namespace CobiHw.Presentation.History;

/// <summary>How the history is written in cobihw.history.json and in a JSON export.</summary>
/// <remarks>
/// <code>
/// { "Devices": { "&lt;id&gt;": "Wi-Fi" },
///   "Days": [ { "Date": "2026-12-15", "Received": 0, "Sent": 0, "Devices": { "&lt;id&gt;": { "Received": 0, "Sent": 0 } } } ] }
/// </code>
/// Kept apart from <see cref="NetworkHistory"/>, so the model can change without changing the file.
/// </remarks>
internal static class HistoryJson
{
    /// <summary>The history as JSON.</summary>
    public static JsonNode? ToNode(NetworkHistory history) =>
        JsonSerializer.SerializeToNode(ToData(history), ProfileFile.JsonOptions);

    /// <summary>The history as UTF-8 JSON bytes.</summary>
    public static byte[] ToBytes(NetworkHistory history) =>
        JsonSerializer.SerializeToUtf8Bytes(ToData(history), ProfileFile.JsonOptions);

    /// <summary>A history read from JSON, item by item: a damaged day or device name is dropped and the rest is kept.</summary>
    /// <param name="node">The saved history.</param>
    /// <param name="repaired">True when anything was dropped.</param>
    public static NetworkHistory FromNode(JsonNode? node, out bool repaired)
    {
        var history = new NetworkHistory();
        repaired = false;

        if (node is null)
        {
            return history;
        }

        if (node is not JsonObject data)
        {
            repaired = true;
            return history;
        }

        if (data["Days"] is JsonArray days)
        {
            foreach (JsonNode? item in days)
            {
                DayData? day = JsonRepair.ReadItem<DayData>(item, out bool dayRepaired);
                repaired |= dayRepaired;

                if (day is not null)
                {
                    history.Add(new DayUsage(
                        day.Date,
                        new UsageBytes(day.Received, day.Sent),
                        (day.Devices ?? []).ToDictionary(device => device.Key, device => new UsageBytes(device.Value.Received, device.Value.Sent))));
                }
            }
        }
        else
        {
            repaired |= data["Days"] is not null;
        }

        if (data["Devices"] is JsonObject names)
        {
            foreach ((string key, JsonNode? value) in names)
            {
                if (Guid.TryParse(key, out Guid id) && value is JsonValue text && text.TryGetValue(out string? name))
                {
                    history.NameDevice(id, name);
                }
                else
                {
                    repaired = true;
                }
            }
        }
        else
        {
            repaired |= data["Devices"] is not null;
        }

        return history;
    }

    private static HistoryData ToData(NetworkHistory history) => new(
        history.DeviceNames.ToDictionary(device => device.Key, string? (device) => device.Value),
        [.. history.Days.Select(day => new DayData(
            day.Date,
            day.Total.Received,
            day.Total.Sent,
            day.Devices.ToDictionary(device => device.Key, device => new BytesData(device.Value.Received, device.Value.Sent))))]);

    private sealed record HistoryData(Dictionary<Guid, string?>? Devices, List<DayData>? Days);

    private sealed record DayData(DateOnly Date, ulong Received, ulong Sent, Dictionary<Guid, BytesData>? Devices);

    private sealed record BytesData(ulong Received, ulong Sent);
}
