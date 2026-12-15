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

    /// <summary>A history read from JSON.</summary>
    /// <exception cref="JsonException">The JSON isn't a history.</exception>
    public static NetworkHistory FromNode(JsonNode? node)
    {
        var history = new NetworkHistory();

        if (node?.Deserialize<HistoryData>(ProfileFile.JsonOptions) is not HistoryData data)
        {
            return history;
        }

        foreach (DayData day in data.Days ?? [])
        {
            history.Add(new DayUsage(
                day.Date,
                new UsageBytes(day.Received, day.Sent),
                (day.Devices ?? []).ToDictionary(device => device.Key, device => new UsageBytes(device.Value.Received, device.Value.Sent))));
        }

        foreach ((Guid id, string? name) in data.Devices ?? [])
        {
            if (name is not null)
            {
                history.NameDevice(id, name);
            }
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
