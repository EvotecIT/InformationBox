using System.Text.Json.Serialization;

namespace InformationBox.Config;

/// <summary>
/// Toggle individual feature areas in the UI.
/// </summary>
public sealed record FeatureFlags
{
    /// <summary>
    /// Gets a value indicating whether the Local Sites card is displayed.
    /// </summary>
    [JsonPropertyName("showLocalSites")]
    public bool ShowLocalSites { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether links in the Help section are shown.
    /// </summary>
    [JsonPropertyName("showHelp")]
    public bool ShowHelp { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the contacts panel is visible.
    /// </summary>
    [JsonPropertyName("showContacts")]
    public bool ShowContacts { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether health checks and the problems they find are shown.
    /// </summary>
    [JsonPropertyName("showHealth")]
    public bool ShowHealth { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether problems found while the window is closed are announced from the notification area.
    /// </summary>
    [JsonPropertyName("notifyProblems")]
    public bool NotifyProblems { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether users can choose a theme. When off, everyone gets the configured one.
    /// </summary>
    [JsonPropertyName("showThemePicker")]
    public bool ShowThemePicker { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether the one-time password tab is shown. When off, no vault is created.
    /// </summary>
    [JsonPropertyName("showOtp")]
    public bool ShowOtp { get; init; } = true;
}
