using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CobiHw.Presentation.Settings;

namespace CobiHw.Presentation.History;

/// <summary>Column titles and the total's name in a CSV export, in the app's language.</summary>
/// <param name="Date">Date column.</param>
/// <param name="Device">Device column.</param>
/// <param name="Received">Received column; the values are bytes.</param>
/// <param name="Sent">Sent column; the values are bytes.</param>
/// <param name="Total">Device name of the widget total's rows.</param>
public sealed record CsvLabels(string Date, string Device, string Received, string Sent, string Total);

/// <summary>Writes the history to a file the user picked.</summary>
public static class HistoryExport
{
    // Versioned like cobihw.history.json, so the file says which layout it uses.
    private const int FormatVersion = 1;

    /// <summary>
    /// One row per day for the widget total, then one per device that moved bytes that day, oldest day first.
    /// Byte counts are whole numbers, so they never depend on the decimal separator.
    /// </summary>
    /// <param name="history">What to export.</param>
    /// <param name="stream">Where to write.</param>
    /// <param name="labels">Column titles in the app's language.</param>
    /// <param name="culture">
    /// The system's regional format: its list separator is what Excel expects (";" in Portuguese, "," in English),
    /// so the file opens in columns with a double-click.
    /// </param>
    public static void WriteCsv(NetworkHistory history, Stream stream, CsvLabels labels, CultureInfo culture)
    {
        string separator = culture.TextInfo.ListSeparator is { Length: > 0 } listSeparator ? listSeparator : ",";

        // The byte order mark is how Excel knows the file is UTF-8, so device names with accents show correctly.
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true);
        WriteRow(writer, separator, labels.Date, labels.Device, labels.Received, labels.Sent);

        foreach (DayUsage day in history.Days)
        {
            string date = day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            if (!day.Total.IsZero)
            {
                WriteRow(writer, separator, date, labels.Total, Bytes(day.Total.Received), Bytes(day.Total.Sent));
            }

            foreach ((string name, UsageBytes bytes) in day.Devices
                .Select(device => (Name: history.DeviceNames.GetValueOrDefault(device.Key) ?? device.Key.ToString(), Bytes: device.Value))
                .OrderBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                WriteRow(writer, separator, date, name, Bytes(bytes.Received), Bytes(bytes.Sent));
            }
        }
    }

    /// <summary>The history as saved, without the computer and user it belongs to.</summary>
    /// <param name="history">What to export.</param>
    /// <param name="stream">Where to write.</param>
    public static void WriteJson(NetworkHistory history, Stream stream)
    {
        var document = new JsonObject
        {
            ["Format"] = FormatVersion,
            ["History"] = HistoryJson.ToNode(history),
        };

        stream.Write(JsonSerializer.SerializeToUtf8Bytes(document, ProfileFile.JsonOptions));
    }

    private static string Bytes(ulong bytes) => bytes.ToString(CultureInfo.InvariantCulture);

    private static void WriteRow(StreamWriter writer, string separator, params string[] fields)
    {
        writer.Write(string.Join(separator, fields.Select(field => Quote(field, separator))));
        // RFC 4180 line ending, the same on every platform.
        writer.Write("\r\n");
    }

    // RFC 4180: a field with the separator, a quote or a line break goes in quotes, with its quotes doubled.
    private static string Quote(string field, string separator) =>
        field.Contains(separator, StringComparison.Ordinal) || field.AsSpan().IndexOfAny('"', '\r', '\n') >= 0
            ? $"\"{field.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : field;
}
