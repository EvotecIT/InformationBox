using System.Text.Json.Serialization;

namespace InformationBox.Config;

/// <summary>
/// Free text from IT shown at the top of the Support tab.
/// </summary>
public sealed record SupportInfo
{
    /// <summary>
    /// Gets the heading above the text.
    /// </summary>
    [JsonPropertyName("title")]
    public string Title { get; init; } = "Good to know";

    /// <summary>
    /// Gets the text. Nothing is shown while it is empty.
    /// </summary>
    [JsonPropertyName("text")]
    public string Text { get; init; } = string.Empty;
}
