using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace InformationBox.Config;

/// <summary>
/// Knows which settings exist and which values they accept. Read from the configuration types, so there is no second list to maintain.
/// </summary>
internal static class ConfigStructure
{
    internal static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Lists the settings of a configuration type by their JSON name.</summary>
    internal static IEnumerable<(string Name, PropertyInfo Property)> GetSettings(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => (property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name!, property))
            .Where(setting => setting.Item1 is not null);

    internal static Type? GetListItem(Type type) => GetArgument(type, typeof(IReadOnlyList<>), 0);

    internal static Type? GetMapValue(Type type) => GetArgument(type, typeof(IReadOnlyDictionary<,>), 1);

    internal static bool IsSection(Type type) => !type.IsValueType && type != typeof(string);

    /// <summary>Finds the type of a setting such as <c>branding.productName</c>, or null when it doesn't exist.</summary>
    internal static Type? FindSetting(string path)
    {
        var type = typeof(AppConfig);
        foreach (var part in path.Split('.'))
        {
            var match = IsSection(type)
                ? GetSettings(type).FirstOrDefault(s => s.Name.Equals(part, StringComparison.OrdinalIgnoreCase)).Property
                : null;
            if (match is null)
            {
                return null;
            }

            type = Nullable.GetUnderlyingType(match.PropertyType) ?? match.PropertyType;
        }

        return type;
    }

    /// <summary>
    /// Removes everything the application can't use and reports it. The remaining settings always load.
    /// A <c>null</c> means "not set" and is removed without a report.
    /// </summary>
    internal static void Clean(JsonObject node, Type type, string path, Action<string, string> report)
    {
        var settings = GetSettings(type).ToArray();
        foreach (var (name, value) in node.ToArray())
        {
            var setting = path.Length == 0 ? name : $"{path}.{name}";
            if (value is null)
            {
                node.Remove(name);
                continue;
            }

            if (path.Length == 0 && name == "$schema")
            {
                node.Remove(name);
                continue;
            }

            var property = settings.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Property;
            if (property is null)
            {
                var similar = settings.Select(s => s.Name).OrderBy(known => Distance(known, name)).FirstOrDefault();
                report(setting, "is not a known setting and is ignored." +
                    (similar is not null && Distance(similar, name) <= 2 ? $" Did you mean \"{similar}\"?" : string.Empty));
                node.Remove(name);
            }
            else if (!CleanValue(value, property.PropertyType, setting, report))
            {
                node.Remove(name);
            }
        }
    }

    private static bool CleanValue(JsonNode value, Type type, string path, Action<string, string> report)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (GetListItem(type) is { } item)
        {
            if (value is not JsonArray list)
            {
                report(path, "must be a list in square brackets and is ignored.");
                return false;
            }

            var unusable = new List<int>();
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] is not { } entry || !CleanValue(entry, item, $"{path}[{i}]", report))
                {
                    unusable.Add(i);
                }
            }

            foreach (var index in Enumerable.Reverse(unusable))
            {
                list.RemoveAt(index);
            }

            return true;
        }

        if (IsSection(type))
        {
            if (value is not JsonObject section)
            {
                report(path, "must be a section in curly brackets and is ignored.");
                return false;
            }

            if (GetMapValue(type) is not { } mapped)
            {
                Clean(section, type, path, report);
                return true;
            }

            foreach (var (name, entry) in section.ToArray())
            {
                if (entry is null || !CleanValue(entry, mapped, $"{path}.{name}", report))
                {
                    section.Remove(name);
                }
            }

            return true;
        }

        try
        {
            _ = value.Deserialize(type, SerializerOptions);
            return true;
        }
        catch (JsonException)
        {
            report(path, $"must be {DescribeType(type)} and is ignored.");
            return false;
        }
    }

    internal static string DescribeType(Type type) =>
        type.IsEnum ? $"one of {string.Join(", ", Enum.GetNames(type))}"
        : type == typeof(bool) ? "true or false"
        : type == typeof(int) ? "a whole number"
        : "text in quotes";

    private static Type? GetArgument(Type type, Type definition, int index) =>
        type.IsGenericType && type.GetGenericTypeDefinition() == definition ? type.GetGenericArguments()[index] : null;

    // Number of letters to add, remove or change.
    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                var cost = char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 1]) ? 0 : 1;
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + cost);
                diagonal = above;
            }
        }

        return row[b.Length];
    }
}
