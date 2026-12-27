using System;
using System.IO;
using System.Linq;
using System.Security;
using InformationBox.Config;
using Microsoft.Win32;

namespace InformationBox.Services;

/// <summary>
/// Reads the values an organization defines in its configuration.
/// </summary>
internal static class InfoFieldReader
{
    /// <summary>
    /// Returns the text to show, or null when nothing was found. The fallback is not applied here.
    /// </summary>
    internal static string? Read(InfoField field)
    {
        var raw = new[] { ReadRegistry(field.RegistryKey, field.RegistryValue), ReadEnvironment(field.EnvironmentVariable), field.Value }
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();
        if (raw is null)
        {
            return null;
        }

        var mapped = field.Map.FirstOrDefault(entry => string.Equals(entry.Key.Trim(), raw, StringComparison.OrdinalIgnoreCase)).Value;
        return string.IsNullOrWhiteSpace(mapped) ? raw : mapped.Trim();
    }

    internal static bool IsSupportedKey(string path) => Split(path) is ({ }, { });

    private static (RegistryKey? Hive, string? SubKey) Split(string path)
    {
        var parts = path.Trim().Split('\\', 2);
        var hive = parts[0].ToUpperInvariant() switch
        {
            "HKLM" or "HKLM:" or "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
            "HKCU" or "HKCU:" or "HKEY_CURRENT_USER" => Registry.CurrentUser,
            _ => null
        };
        return (hive, parts.Length < 2 ? null : parts[1]);
    }

    private static string? ReadEnvironment(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : Environment.GetEnvironmentVariable(name.Trim());

    private static string? ReadRegistry(string? path, string? valueName)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var (hive, subKey) = Split(path);
        if (hive is null || subKey is null)
        {
            Logger.Error($"Registry key ignored: {path} must start with HKLM\\ or HKCU\\");
            return null;
        }

        try
        {
            using var key = hive.OpenSubKey(subKey);
            return key?.GetValue(valueName ?? string.Empty) switch
            {
                string text => text,
                int number => unchecked((uint)number).ToString(System.Globalization.CultureInfo.InvariantCulture),
                long number => unchecked((ulong)number).ToString(System.Globalization.CultureInfo.InvariantCulture),
                string[] lines => string.Join(", ", lines),
                _ => null
            };
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            Logger.Error($"Registry key {path} could not be read: {ex.Message}");
            return null;
        }
    }
}
