using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace CobiHw.Presentation.Settings;

/// <summary>
/// Reads saved JSON strictly and repairs what the strict reading rejects, so a damaged or hand-edited file costs only
/// the damaged part and never stops the app.
/// </summary>
/// <remarks>
/// Strict means <see cref="ProfileFile.JsonOptions"/>: no null where the type doesn't allow it, no missing constructor
/// parameter, enums only by name. Collections never hold null either, but the serializer can't check that, so null items
/// are removed first, by walking the JSON with the type's own metadata.
/// </remarks>
internal static class JsonRepair
{
    /// <summary>Stands for the whole object in the damaged sections, when it isn't an object at all.</summary>
    public const string WholeObject = "$";

    /// <summary>
    /// Reads an object section by section: a top-level property the strict reading rejects goes back to its default, and
    /// the rest is kept.
    /// </summary>
    /// <param name="node">The saved object.</param>
    /// <param name="damaged">
    /// Top-level properties that lost something, by their names in the file, in the order found; empty when nothing was
    /// repaired, and <see cref="WholeObject"/> when <paramref name="node"/> isn't an object.
    /// </param>
    /// <returns>The object; all defaults when <paramref name="node"/> isn't an object.</returns>
    public static T ReadBySection<T>(JsonNode? node, out IReadOnlyList<string> damaged)
        where T : new()
    {
        if (node is not JsonObject source)
        {
            damaged = [WholeObject];
            return new T();
        }

        JsonObject content = source.DeepClone().AsObject();
        List<string> sections = [];

        foreach (JsonPropertyInfo property in ProfileFile.JsonOptions.GetTypeInfo(typeof(T)).Properties)
        {
            if (DropNulls(content[property.Name], property.PropertyType))
            {
                sections.Add(property.Name);
            }
        }

        // Each pass removes one section, so this ends after at most one pass per property.
        while (true)
        {
            try
            {
                T value = content.Deserialize<T>(ProfileFile.JsonOptions) ?? new T();
                damaged = sections;
                return value;
            }
            catch (JsonException exception)
            {
                if (SectionOf(exception.Path) is not string section || !content.Remove(section))
                {
                    damaged = [WholeObject];
                    return new T();
                }

                if (!sections.Contains(section))
                {
                    sections.Add(section);
                }
            }
        }
    }

    /// <summary>Reads one item of a list strictly.</summary>
    /// <param name="node">The saved item.</param>
    /// <param name="repaired">True when the item was dropped or null entries were removed from it.</param>
    /// <returns>The item; null when it can't be read and has to be dropped.</returns>
    public static T? ReadItem<T>(JsonNode? node, out bool repaired)
        where T : class
    {
        if (node is null)
        {
            repaired = true;
            return null;
        }

        JsonNode content = node.DeepClone();
        repaired = DropNulls(content, typeof(T));

        try
        {
            return content.Deserialize<T>(ProfileFile.JsonOptions);
        }
        catch (JsonException)
        {
            repaired = true;
            return null;
        }
    }

    /// <summary>The top-level property a serializer error points to, from its JSON path ("$.Network.Devices" → "Network").</summary>
    internal static string? SectionOf(string? path)
    {
        if (path is null || !path.StartsWith('$'))
        {
            return null;
        }

        ReadOnlySpan<char> rest = path.AsSpan(1);

        if (rest.StartsWith("['"))
        {
            int end = rest.IndexOf("']");
            return end > 2 ? rest[2..end].ToString() : null;
        }

        if (rest.StartsWith("."))
        {
            rest = rest[1..];
            int end = rest.IndexOfAny('.', '[');
            ReadOnlySpan<char> name = end < 0 ? rest : rest[..end];
            return name.IsEmpty ? null : name.ToString();
        }

        return null;
    }

    // Removes null items from lists and null values from dictionaries, at any depth, following the type's metadata so a
    // null property (an optional value) is left alone.
    private static bool DropNulls(JsonNode? node, Type type)
    {
        JsonTypeInfo info = ProfileFile.JsonOptions.GetTypeInfo(type);
        bool dropped = false;

        switch (info.Kind)
        {
            case JsonTypeInfoKind.Object when node is JsonObject properties:
                foreach (JsonPropertyInfo property in info.Properties)
                {
                    dropped |= DropNulls(properties[property.Name], property.PropertyType);
                }

                break;

            case JsonTypeInfoKind.Enumerable when node is JsonArray items:
                for (int i = items.Count - 1; i >= 0; i--)
                {
                    if (items[i] is null)
                    {
                        items.RemoveAt(i);
                        dropped = true;
                    }
                    else
                    {
                        dropped |= DropNulls(items[i], info.ElementType!);
                    }
                }

                break;

            case JsonTypeInfoKind.Dictionary when node is JsonObject entries:
                foreach (string key in entries.Where(entry => entry.Value is null).Select(entry => entry.Key).ToList())
                {
                    entries.Remove(key);
                    dropped = true;
                }

                foreach (KeyValuePair<string, JsonNode?> entry in entries)
                {
                    dropped |= DropNulls(entry.Value, info.ElementType!);
                }

                break;
        }

        return dropped;
    }
}
