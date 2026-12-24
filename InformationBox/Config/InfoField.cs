using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace InformationBox.Config;

/// <summary>
/// A labelled value defined by the organization and read on each computer.
/// The first of registry, environment variable and fixed value that isn't empty is used.
/// </summary>
public sealed record InfoField
{
    /// <summary>
    /// Gets the caption shown next to the value.
    /// </summary>
    [JsonPropertyName("label")]
    public string Label { get; init; } = string.Empty;

    /// <summary>
    /// Gets the registry key to read, starting with <c>HKLM\</c> or <c>HKCU\</c>.
    /// </summary>
    [JsonPropertyName("registryKey")]
    public string? RegistryKey { get; init; }

    /// <summary>
    /// Gets the name of the registry value. Leave empty for the key's default value.
    /// </summary>
    [JsonPropertyName("registryValue")]
    public string? RegistryValue { get; init; }

    /// <summary>
    /// Gets the name of the environment variable to read.
    /// </summary>
    [JsonPropertyName("environmentVariable")]
    public string? EnvironmentVariable { get; init; }

    /// <summary>
    /// Gets a fixed value.
    /// </summary>
    [JsonPropertyName("value")]
    public string? Value { get; init; }

    /// <summary>
    /// Gets friendly texts for raw values. A value that isn't listed is shown as it is.
    /// </summary>
    [JsonPropertyName("map")]
    public IReadOnlyDictionary<string, string> Map { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gets the text used when nothing was found. Without it, the row is hidden.
    /// </summary>
    [JsonPropertyName("fallback")]
    public string? Fallback { get; init; }
}
