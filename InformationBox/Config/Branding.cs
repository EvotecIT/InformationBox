using System.Text.Json.Serialization;

namespace InformationBox.Config;

/// <summary>
/// Branding and white-label options.
/// </summary>
public sealed record Branding
{
    /// <summary>
    /// Gets the product title displayed across the window.
    /// </summary>
    [JsonPropertyName("productName")]
    public string ProductName { get; init; } = "Information Box";

    /// <summary>
    /// Gets an optional accent color (hex) that replaces the accent of every theme.
    /// </summary>
    [JsonPropertyName("primaryColor")]
    public string? PrimaryColor { get; init; }

    /// <summary>
    /// Gets the optional logo asset path or URL displayed in header.
    /// Supports: relative path, absolute path, URL, or pack URI.
    /// </summary>
    [JsonPropertyName("logo")]
    public string? Logo { get; init; } = null;

    /// <summary>
    /// Gets the logo width in pixels. Use 0 for auto-sizing.
    /// </summary>
    [JsonPropertyName("logoWidth")]
    public int LogoWidth { get; init; } = 0;

    /// <summary>
    /// Gets the logo height in pixels. Use a larger value for full logos.
    /// </summary>
    [JsonPropertyName("logoHeight")]
    public int LogoHeight { get; init; } = 40;

    /// <summary>
    /// Gets the application icon path (used for window icon and taskbar).
    /// </summary>
    [JsonPropertyName("icon")]
    public string? Icon { get; init; } = "Assets/app.ico";

    /// <summary>
    /// Gets the company/vendor name shown in about or footer.
    /// </summary>
    [JsonPropertyName("companyName")]
    public string CompanyName { get; init; } = string.Empty;

    /// <summary>
    /// Gets the support email address used for log collection actions.
    /// </summary>
    [JsonPropertyName("supportEmail")]
    public string SupportEmail { get; init; } = string.Empty;

    /// <summary>
    /// Gets the UI theme. Valid values: "Light", "Dark", "Classic", "Ocean", "Forest", "Sunset", "Auto".
    /// </summary>
    [JsonPropertyName("theme")]
    public string Theme { get; init; } = "Auto";
}
