using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json;
using System.Text.Json.Nodes;
using InformationBox.Services;
using Microsoft.Win32;

namespace InformationBox.Config;

/// <summary>
/// One set of settings from a file or policy.
/// </summary>
/// <param name="Source">Name shown in reports.</param>
/// <param name="Settings">The settings.</param>
/// <param name="Trusted">Whether only administrators can change it.</param>
internal sealed record ConfigLayer(string Source, JsonObject Settings, bool Trusted);

/// <summary>
/// Settings enforced through Group Policy or Intune. Standard users can't change them.
/// </summary>
/// <param name="Layers">Settings in the order they apply. Later ones win.</param>
/// <param name="ReplacesUserFiles">Whether a complete configuration is delivered this way, so files chosen by the user are not used.</param>
/// <param name="Problems">Mistakes found while reading.</param>
internal sealed record ConfigPolicy(IReadOnlyList<ConfigLayer> Layers, bool ReplacesUserFiles, IReadOnlyList<ConfigProblem> Problems)
{
    internal const string KeyPath = @"SOFTWARE\Policies\Evotec\InformationBox";

    /// <summary>Name of the value that holds a complete configuration as JSON.</summary>
    internal const string ConfigurationValue = "Configuration";

    internal static ConfigPolicy None { get; } = new(Array.Empty<ConfigLayer>(), false, Array.Empty<ConfigProblem>());

    /// <summary>Reads the policies for the user, then those for the computer, which win.</summary>
    internal static ConfigPolicy Read()
    {
        using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var computer = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        return Read((user, KeyPath, "User policy", false), (computer, KeyPath, "Computer policy", true));
    }

    internal static ConfigPolicy Read(params (RegistryKey Root, string Path, string Source, bool Trusted)[] keys)
    {
        var layers = new List<ConfigLayer>();
        var problems = new List<ConfigProblem>();
        var complete = false;
        foreach (var (root, path, source, trusted) in keys)
        {
            try
            {
                using var key = root.OpenSubKey(path);
                if (key is null)
                {
                    continue;
                }

                if (ToText(key.GetValue(ConfigurationValue)) is { Length: > 0 } json)
                {
                    complete = true;
                    try
                    {
                        layers.Add(new ConfigLayer($"{source} (Configuration)", ConfigLoader.Parse(json), trusted));
                    }
                    catch (Exception ex) when (ex is JsonException or ArgumentException)
                    {
                        problems.Add(new ConfigProblem($"{source} (Configuration)", string.Empty, $"is not valid JSON and is ignored. {ex.Message}"));
                    }
                }

                var settings = ReadValues(key, source, problems);
                if (settings.Count > 0)
                {
                    layers.Add(new ConfigLayer(source, settings, trusted));
                }
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
            {
                problems.Add(new ConfigProblem(source, string.Empty, $"could not be read. {ex.Message}"));
            }
        }

        return new ConfigPolicy(layers, complete, problems);
    }

    // Every other value is named after one setting, such as "branding.productName".
    private static JsonObject ReadValues(RegistryKey key, string source, List<ConfigProblem> problems)
    {
        var settings = ConfigLoader.CreateObject();
        foreach (var name in key.GetValueNames().Where(name => name.Length > 0 && !name.Equals(ConfigurationValue, StringComparison.OrdinalIgnoreCase)))
        {
            var type = ConfigStructure.FindSetting(name);
            if (type is null || !name.Contains('.') || ConfigStructure.IsSection(type) || ConfigStructure.GetListItem(type) is not null)
            {
                problems.Add(new ConfigProblem(source, name, $"can't be set on its own. Use the {ConfigurationValue} policy for lists and sections."));
                continue;
            }

            if (ToJson(key.GetValue(name), type) is not { } value)
            {
                problems.Add(new ConfigProblem(source, name, $"must be {ConfigStructure.DescribeType(type)} and is ignored."));
                continue;
            }

            var parts = name.Split('.');
            var section = settings;
            foreach (var part in parts[..^1])
            {
                if (section[part] is not JsonObject child)
                {
                    section[part] = child = ConfigLoader.CreateObject();
                }

                section = child;
            }

            section[parts[^1]] = value;
        }

        // An enforced theme would mean nothing if users could still pick another one.
        if (settings["branding"]?["theme"] is not null)
        {
            settings["featureFlags"] ??= ConfigLoader.CreateObject();
            settings["featureFlags"]!["showThemePicker"] ??= false;
        }

        return settings;
    }

    private static JsonValue? ToJson(object? value, Type type)
    {
        var text = ToText(value)?.Trim();
        if (type == typeof(bool))
        {
            return text?.ToLowerInvariant() switch
            {
                "1" or "true" => JsonValue.Create(true),
                "0" or "false" => JsonValue.Create(false),
                _ => null
            };
        }

        if (type == typeof(int))
        {
            return int.TryParse(text, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var number)
                ? JsonValue.Create(number)
                : null;
        }

        if (type.IsEnum)
        {
            return Enum.GetNames(type).FirstOrDefault(name => name.Equals(text, StringComparison.OrdinalIgnoreCase)) is { } match
                ? JsonValue.Create(match)
                : null;
        }

        return text is null ? null : JsonValue.Create(text);
    }

    private static string? ToText(object? value) => value switch
    {
        string text => text,
        string[] lines => string.Join("\n", lines),
        int number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => null
    };
}
