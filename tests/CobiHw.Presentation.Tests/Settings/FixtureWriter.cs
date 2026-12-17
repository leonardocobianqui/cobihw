using System.Collections;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CobiHw.Core;
using CobiHw.Presentation.History;
using CobiHw.Presentation.Settings;

namespace CobiHw.Presentation.Tests.Settings;

/// <summary>
/// Writes the files <see cref="SettingsLoadTests"/> loads, for the version being built, with every saved field filled.
/// Run it once for each release that changes what goes into the settings or history file (see CONTRIBUTING).
/// </summary>
public sealed class FixtureWriter
{
    [Fact(Explicit = true)]
    public void WriteFixturesForThisVersion()
    {
        Version assembly = typeof(AppSettings).Assembly.GetName().Version!;
        string version = $"{assembly.Major}.{assembly.Minor}.{assembly.Build}";
        string folder = SourceFixtures();

        var history = new NetworkHistory();
        history.Record(new DateOnly(2026, 12, 1), new NetworkUsage(1500, 300, [new DeviceUsage(SampleId, "Wi-Fi", 1500, 300)]));

        File.WriteAllText(Path.Combine(folder, $"settings-{version}.json"), Document(2, "Settings", JsonSerializer.SerializeToNode(Filled(typeof(AppSettings), 0), ProfileFile.JsonOptions)));
        File.WriteAllText(Path.Combine(folder, $"history-{version}.json"), Document(1, "History", HistoryJson.ToNode(history)));
    }

    private static readonly Guid SampleId = new("7f0c2a51-3c1e-4c55-9a2b-1d2e3f405162");

    private static string Document(int format, string contentName, JsonNode? content) => new JsonObject
    {
        ["Format"] = format,
        ["Profiles"] = new JsonArray(new JsonObject
        {
            ["Computer"] = "TEST-PC",
            ["UserId"] = "S-1-5-21-1000-1000-1000-1001",
            ["UserName"] = "tester",
            ["LastUsed"] = "2026-12-01T12:00:00+00:00",
            [contentName] = content,
        }),
    }.ToJsonString(ProfileFile.JsonOptions) + "\n";

    // Every property and constructor parameter gets a non-default value, and every optional object, list and dictionary one
    // entry, so a later version that makes any of them required breaks the load test.
    private static object? Filled(Type type, int depth)
    {
        if (Nullable.GetUnderlyingType(type) is Type inner)
        {
            return Filled(inner, depth);
        }

        if (type == typeof(string)) return "sample";
        if (type == typeof(bool)) return true;
        if (type.IsEnum) return Enum.GetValues(type).Cast<object>().Last();
        if (type == typeof(Guid)) return SampleId;
        if (type == typeof(DateTime)) return new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        if (type == typeof(DateTimeOffset)) return new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        if (type == typeof(DateOnly)) return new DateOnly(2026, 12, 1);
        if (type == typeof(TimeSpan)) return TimeSpan.FromSeconds(1);
        if (type.IsPrimitive || type == typeof(decimal)) return Convert.ChangeType(1, type);

        if (depth > 8)
        {
            return null;
        }

        if (type.IsGenericType && type.GetGenericArguments() is [Type key, Type value] && typeof(IEnumerable).IsAssignableFrom(type))
        {
            var dictionary = (IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(key, value))!;
            dictionary[Filled(key, depth + 1)!] = Filled(value, depth + 1);
            return dictionary;
        }

        if (type.IsGenericType && type.GetGenericArguments() is [Type item] && typeof(IEnumerable).IsAssignableFrom(type))
        {
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(item))!;
            list.Add(Filled(item, depth + 1));
            return list;
        }

        object instance = type.GetConstructor(Type.EmptyTypes) is ConstructorInfo empty
            ? empty.Invoke(null)
            : type.GetConstructors().OrderByDescending(constructor => constructor.GetParameters().Length).First() is var constructor
                ? constructor.Invoke([.. constructor.GetParameters().Select(parameter => Filled(parameter.ParameterType, depth + 1))])
                : throw new InvalidOperationException(type.Name);

        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.SetMethod is { IsPublic: true } && property.GetIndexParameters().Length == 0 && property.GetCustomAttribute<JsonIgnoreAttribute>() is null)
            {
                property.SetValue(instance, Filled(property.PropertyType, depth + 1));
            }
        }

        return instance;
    }

    // The project folder, found from the build output, so the files land in the repository and not in bin.
    private static string SourceFixtures()
    {
        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "CobiHw.Presentation.Tests.csproj")))
            {
                return Path.Combine(folder.FullName, "Fixtures");
            }
        }

        throw new DirectoryNotFoundException("CobiHw.Presentation.Tests project folder");
    }
}
