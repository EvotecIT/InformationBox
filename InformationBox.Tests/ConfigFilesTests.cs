using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using InformationBox.Config;
using InformationBox.Config.Fixes;
using InformationBox.Services;
using Xunit;

namespace InformationBox.Tests;

/// <summary>
/// Keeps the files shipped for administrators in step with the settings the application reads.
/// </summary>
public class ConfigFilesTests
{
    private static readonly string Assets = Path.Combine(AppContext.BaseDirectory, "Assets");

    /// <summary>
    /// The editor schema is generated from the configuration types and their documentation.
    /// Set INFORMATIONBOX_UPDATE_SCHEMA=1 and run this test to write it again.
    /// </summary>
    [Fact]
    public void Schema_MatchesTheSettings()
    {
        var docs = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "InformationBox.xml")).Descendants("member")
            .ToDictionary(m => m.Attribute("name")!.Value, m => Regex.Replace(m.Element("summary")?.Value ?? string.Empty, @"\s+", " ").Trim());
        var schema = Describe(typeof(AppConfig), docs);
        schema["properties"]!["$schema"] = new JsonObject { ["type"] = "string" };
        schema["properties"]!["branding"]!["properties"]!["theme"]!["enum"] = new JsonArray(ThemeManager.AvailableThemes.Select(t => (JsonNode)t).ToArray());
        schema["properties"]!["fixes"]!["items"]!["properties"]!["id"]!["enum"] =
            new JsonArray(FixRegistry.BuildFixes(Array.Empty<FixAction>()).Select(f => (JsonNode)f.Id!).ToArray());
        schema.Insert(0, "$schema", "http://json-schema.org/draft-07/schema#");
        schema.Insert(1, "title", "Information Box configuration");
        var expected = schema.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";

        if (Environment.GetEnvironmentVariable("INFORMATIONBOX_UPDATE_SCHEMA") == "1")
        {
            File.WriteAllText(Path.Combine(SourceFolder(), "..", "InformationBox", "Assets", "config.schema.json"), expected);
            return;
        }

        Assert.Equal(expected.ReplaceLineEndings(), File.ReadAllText(Path.Combine(Assets, "config.schema.json")).ReplaceLineEndings());
    }

    [Fact]
    public void PolicyTemplates_SetRealSettings()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "PolicyDefinitions");
        XNamespace ns = "http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions";
        var template = XDocument.Load(Path.Combine(folder, "InformationBox.admx"));
        var text = XDocument.Load(Path.Combine(folder, "en-US", "InformationBox.adml"));
        var strings = text.Descendants(ns + "string").Select(s => s.Attribute("id")!.Value).ToHashSet();
        var presentations = text.Descendants(ns + "presentation").ToDictionary(p => p.Attribute("id")!.Value);

        foreach (Match use in Regex.Matches(template.ToString(), @"\$\(string\.(\w+)\)"))
        {
            Assert.Contains(use.Groups[1].Value, strings);
        }

        foreach (var policy in template.Descendants(ns + "policy"))
        {
            Assert.Equal(ConfigPolicy.KeyPath, policy.Attribute("key")!.Value);
            var element = policy.Element(ns + "elements")?.Elements().Single();
            if (element is not null)
            {
                var controls = presentations[policy.Attribute("name")!.Value].Descendants().Attributes("refId").Select(a => a.Value);
                Assert.Equal(element.Attribute("id")!.Value, Assert.Single(controls));
            }

            var setting = (element ?? policy).Attribute("valueName")!.Value;
            if (setting == ConfigPolicy.ConfigurationValue)
            {
                continue;
            }

            var type = ConfigStructure.FindSetting(setting);
            var expected = element?.Name.LocalName switch
            {
                null => type == typeof(bool),
                "decimal" => type == typeof(int),
                "text" or "multiText" => type == typeof(string),
                "enum" => type == typeof(string) || element.Descendants(ns + "string").All(v => Enum.IsDefined(type!, v.Value)),
                _ => false
            };
            Assert.True(expected, $"{setting} has the wrong kind of input");
        }
    }

    [Fact]
    public async Task BuiltInDefaults_AreTheSameInCodeAndFile()
    {
        var file = (await new ConfigLoader(Array.Empty<string>()).LoadAsync()).Config;
        Assert.Equal(JsonSerializer.Serialize(new AppConfig()), JsonSerializer.Serialize(file));
    }

    internal static string SourceFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    private static JsonObject Describe(Type type, IReadOnlyDictionary<string, string> docs)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (ConfigStructure.GetListItem(type) is { } item)
        {
            return new JsonObject { ["type"] = "array", ["items"] = Describe(item, docs) };
        }

        if (ConfigStructure.GetMapValue(type) is { } value)
        {
            return new JsonObject { ["type"] = "object", ["additionalProperties"] = Describe(value, docs) };
        }

        if (type.IsEnum)
        {
            return new JsonObject { ["enum"] = new JsonArray(Enum.GetNames(type).Select(name => (JsonNode)name).ToArray()) };
        }

        if (!ConfigStructure.IsSection(type))
        {
            return new JsonObject { ["type"] = type == typeof(bool) ? "boolean" : type == typeof(int) ? "integer" : "string" };
        }

        var properties = new JsonObject();
        foreach (var (name, property) in ConfigStructure.GetSettings(type))
        {
            // Not configurable: what actions run and whether they may ask for administrator rights.
            if (property.PropertyType == typeof(SecurityOptions) ||
                (type == typeof(FixAction) && ConfigLoader.BuiltInFixSettings.Contains(name)))
            {
                continue;
            }

            var setting = Describe(property.PropertyType, docs);
            if (docs.TryGetValue($"P:{type.FullName}.{property.Name}", out var summary) && summary.Length > 0)
            {
                summary = Regex.Replace(summary, "^Gets (a value indicating )?", string.Empty);
                setting.Insert(0, "description", char.ToUpperInvariant(summary[0]) + summary[1..]);
            }

            // Leaving a setting out and null mean the same.
            if (setting["type"] is JsonValue kind)
            {
                setting["type"] = new JsonArray(kind.GetValue<string>(), "null");
            }

            properties[name] = setting;
        }

        return new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = properties };
    }
}
