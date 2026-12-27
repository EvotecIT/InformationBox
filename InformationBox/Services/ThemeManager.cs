using System;
using System.Collections.Generic;
using System.Windows;
using Microsoft.Win32;
using Application = System.Windows.Application;

namespace InformationBox.Services;

/// <summary>
/// Manages application theme loading and switching.
/// </summary>
public static class ThemeManager
{
    private const string ThemeResourceKey = "CurrentTheme";

    /// <summary>
    /// Raised after a theme is applied to the application resources.
    /// </summary>
    public static event EventHandler? ThemeApplied;

    /// <summary>
    /// Gets the list of available theme names.
    /// </summary>
    public static IReadOnlyList<string> AvailableThemes { get; } = new[]
    {
        "Auto",
        "Light",
        "Dark",
        "Classic",
        "Ocean",
        "Forest",
        "Sunset"
    };

    /// <summary>
    /// Gets the currently applied theme name (Light, Dark, etc. - never "Auto").
    /// </summary>
    public static string CurrentTheme { get; private set; } = "Light";

    /// <summary>
    /// Gets whether auto theme mode is active.
    /// </summary>
    public static bool IsAutoMode { get; private set; }

    /// <summary>
    /// Gets whether a Windows contrast theme is in use.
    /// </summary>
    internal static bool IsHighContrast { get; private set; }

    private static string _requestedTheme = "Auto";

    /// <summary>
    /// Applies the chosen theme again after a Windows contrast theme was turned on, off or changed.
    /// </summary>
    internal static void Reapply() => ApplyTheme(_requestedTheme);

    /// <summary>
    /// Applies the specified theme to the application.
    /// </summary>
    /// <param name="themeName">Theme name (can be "Auto" to follow Windows).</param>
    public static void ApplyTheme(string themeName)
    {
        _requestedTheme = themeName;

        // Handle "Auto" mode - detect Windows theme
        if (string.Equals(themeName, "Auto", StringComparison.OrdinalIgnoreCase))
        {
            IsAutoMode = true;
            themeName = GetWindowsTheme();
        }
        else
        {
            IsAutoMode = false;
        }

        // Windows' own contrast colors always win, whatever theme is chosen.
        IsHighContrast = SystemParameters.HighContrast;
        var normalizedName = IsHighContrast ? "HighContrast" : NormalizeThemeName(themeName);
        var themeUri = new Uri($"pack://application:,,,/Themes/{normalizedName}.xaml", UriKind.Absolute);

        ResourceDictionary themeDictionary;
        try
        {
            themeDictionary = new ResourceDictionary { Source = themeUri };
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to load theme '{normalizedName}': {ex.Message}. Falling back to Light.");
            themeDictionary = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/Themes/Light.xaml", UriKind.Absolute)
            };
            normalizedName = "Light";
        }

        var appResources = Application.Current.Resources;

        // Remove any existing theme dictionary
        ResourceDictionary? existingTheme = null;
        foreach (var dict in appResources.MergedDictionaries)
        {
            if (dict.Contains(ThemeResourceKey) || dict.Source?.ToString().Contains("/Themes/") == true)
            {
                existingTheme = dict;
                break;
            }
        }

        if (existingTheme != null)
        {
            appResources.MergedDictionaries.Remove(existingTheme);
        }

        // Mark this dictionary as a theme dictionary for easy identification
        themeDictionary[ThemeResourceKey] = normalizedName;

        appResources.MergedDictionaries.Add(themeDictionary);
        ApplyAccent(appResources);
        CurrentTheme = normalizedName;

        Logger.Info($"Applied theme: {normalizedName}");
        ThemeApplied?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>
    /// Gets or sets the configured accent color that replaces the accent of every theme.
    /// </summary>
    internal static string? AccentColor { get; set; }

    private static void ApplyAccent(ResourceDictionary resources)
    {
        resources.Remove("AccentBrush");
        resources.Remove("AccentForegroundBrush");
        if (IsHighContrast || string.IsNullOrWhiteSpace(AccentColor))
            return;

        try
        {
            var accent = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(AccentColor);
            resources["AccentBrush"] = new System.Windows.Media.SolidColorBrush(accent);
            resources["AccentForegroundBrush"] = GetLuminance(accent) > 0.18
                ? System.Windows.Media.Brushes.Black
                : System.Windows.Media.Brushes.White;
        }
        catch (FormatException)
        {
            Logger.Error($"Ignoring branding.primaryColor '{AccentColor}': not a valid color.");
        }
    }

    /// <summary>Calculates WCAG relative luminance.</summary>
    internal static double GetLuminance(System.Windows.Media.Color color)
    {
        static double Channel(byte value)
        {
            var c = value / 255d;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    /// <summary>
    /// Normalizes the theme name to a valid value.
    /// </summary>
    private static string NormalizeThemeName(string? themeName)
    {
        if (string.IsNullOrWhiteSpace(themeName))
            return "Light";

        // Skip "Auto" - it's not an actual theme file
        if (string.Equals(themeName, "Auto", StringComparison.OrdinalIgnoreCase))
            return "Light";

        // Check if it's a known theme (case-insensitive)
        foreach (var theme in AvailableThemes)
        {
            if (theme.Equals(themeName, StringComparison.OrdinalIgnoreCase))
                return theme;
        }

        return "Light";
    }

    /// <summary>
    /// Detects the Windows theme preference (Light or Dark).
    /// </summary>
    public static string GetWindowsTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int intValue)
            {
                return intValue == 0 ? "Dark" : "Light";
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Failed to detect Windows theme: {ex.Message}");
        }

        return "Light";
    }
}
