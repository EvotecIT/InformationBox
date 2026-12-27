namespace InformationBox.Config;

/// <summary>
/// A mistake found in a configuration.
/// </summary>
/// <param name="Source">File or policy that contains it.</param>
/// <param name="Setting">Path of the setting, such as <c>links[0].url</c>. Empty when the whole source is affected.</param>
/// <param name="Message">What is wrong, in plain words.</param>
public sealed record ConfigProblem(string Source, string Setting, string Message)
{
    /// <inheritdoc />
    public override string ToString() => Setting.Length == 0 ? $"{Source}: {Message}" : $"{Source}: {Setting}: {Message}";
}
