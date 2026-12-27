using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using InformationBox.Services;
using System.Threading;
using System.Threading.Tasks;

namespace InformationBox.Config;

/// <summary>
/// Loads the built-in defaults, then the first usable configuration file, then policies. Each step changes only the settings it contains.
/// </summary>
public sealed class ConfigLoader
{
    // Settings that are combined one by one. Everything else, such as "links", is replaced as a whole.
    private static readonly string[] MergedSections =
        { "branding", "layout", "featureFlags", "passwordPolicy", "health", "supportInfo", "auth" };

    private readonly IReadOnlyList<ConfigCandidate> _candidates;
    private readonly ConfigPolicy _policy;
    private readonly Func<string, bool> _isProtected;
    private readonly bool _isAdministrator;

    /// <summary>
    /// Initializes a new loader with the ordered list of override paths to probe.
    /// </summary>
    /// <param name="candidatePaths">Files to check after loading embedded defaults.</param>
    public ConfigLoader(IEnumerable<string> candidatePaths)
        : this(candidatePaths.Select(path => new ConfigCandidate(path, ProtectedMachineConfig.IsMachineConfigPath(path))))
    {
    }

    internal ConfigLoader(IEnumerable<ConfigCandidate> candidates, ConfigPolicy? policy = null,
        Func<string, bool>? isProtected = null, bool isAdministrator = false)
    {
        _candidates = candidates.Where(candidate => !string.IsNullOrWhiteSpace(candidate.Path)).ToArray();
        _policy = policy ?? ConfigPolicy.None;
        _isProtected = isProtected ?? ProtectedMachineConfig.HasProtectedAcl;
        _isAdministrator = isAdministrator;
    }

    /// <summary>
    /// Creates the loader for this computer: standard file locations and policies.
    /// </summary>
    /// <param name="explicitPath">A file named on the command line.</param>
    internal static ConfigLoader ForThisComputer(string? explicitPath) => new(
        DefaultCandidatePaths(explicitPath).Select((path, index) => new ConfigCandidate(
            path, ProtectedMachineConfig.IsMachineConfigPath(path), IsExplicit: index == 0 && !string.IsNullOrWhiteSpace(explicitPath))),
        ConfigPolicy.Read(),
        isAdministrator: Environment.IsPrivilegedProcess);

    /// <summary>
    /// Creates a loader that checks one file as if it were installed for everyone.
    /// </summary>
    internal static ConfigLoader ForCheck(string path) => new(new[] { new ConfigCandidate(path, false) }, isProtected: _ => true);

    /// <summary>
    /// Loads the configuration. A mistake costs only the setting it is in, and every mistake is reported.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel disk or JSON IO.</param>
    /// <returns>The effective configuration along with the source it was loaded from.</returns>
    public async Task<ConfigResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        var root = await ReadEmbeddedAsync(cancellationToken).ConfigureAwait(false);
        var embedded = Deserialize(root);
        var problems = new List<ConfigProblem>();
        var (file, source, skipped) = await ReadFileAsync(problems, cancellationToken).ConfigureAwait(false);
        if (file is not null)
        {
            Apply(root, file, enforced: false, problems);
        }

        problems.AddRange(_policy.Problems);
        foreach (var layer in _policy.Layers)
        {
            Apply(root, layer, enforced: true, problems);
        }

        if (root["tenantOverrides"] is JsonObject tenants)
        {
            foreach (var tenant in tenants.Select(entry => entry.Value).OfType<JsonObject>())
            {
                foreach (var section in MergedSections)
                {
                    InheritFrom(root[section] as JsonObject, tenant[section] as JsonObject);
                }
            }
        }

        foreach (var problem in problems)
        {
            Logger.Error($"Configuration: {problem}");
        }

        // Untrusted action settings were already removed from their own source.
        return new ConfigResult(RestrictExecutionConfig(Deserialize(root), embedded, protectedMachineConfig: true), source)
        {
            SkippedCandidate = skipped,
            Problems = problems,
            HasPolicy = _policy.Layers.Count > 0
        };
    }

    private async Task<(ConfigLayer? Layer, string Source, bool Skipped)> ReadFileAsync(List<ConfigProblem> problems, CancellationToken cancellationToken)
    {
        // Once the company provides a configuration, only an administrator can try another file.
        var companyOnly =
            (_policy.ReplacesUserFiles || _candidates.Any(candidate => candidate.RequiresProtectedAcl && _isProtected(candidate.Path)));
        var skipped = false;
        foreach (var candidate in _candidates)
        {
            var path = candidate.Path;
            if (companyOnly && !candidate.RequiresProtectedAcl && !(candidate.IsExplicit && _isAdministrator))
            {
                if (File.Exists(path))
                {
                    Logger.Info($"Configuration not used: {path}. This computer has a company configuration.");
                }

                continue;
            }

            try
            {
                // Shared configuration must be trusted before any of its fields are read.
                var isProtected = _isProtected(path);
                if (candidate.RequiresProtectedAcl && !isProtected)
                {
                    if (File.Exists(path))
                    {
                        skipped = true;
                        problems.Add(new ConfigProblem(path, string.Empty,
                            "is ignored because standard users can change it or its folder. Only administrators and SYSTEM may have write access."));
                    }

                    continue;
                }

                if (!File.Exists(path))
                {
                    continue;
                }

                // Read the same canonical file whose ACL was checked, even if the
                // caller supplied a Windows device-path alias.
                var json = await File.ReadAllTextAsync(
                    ProtectedMachineConfig.IsMachineConfigPath(path) ? ProtectedMachineConfig.MachineConfigPath : path,
                    cancellationToken).ConfigureAwait(false);
                return (new ConfigLayer(path, Parse(json), isProtected), path, skipped);
            }
            catch (Exception ex) when (IsRecoverableConfigIssue(ex))
            {
                // Try the next candidate, but tell the administrator why this one was not used.
                skipped = true;
                problems.Add(new ConfigProblem(path, string.Empty, $"could not be read and is ignored. {ex.Message}"));
            }
        }

        return (null, "embedded-default", skipped);
    }

    internal static JsonObject CreateObject() => new(new JsonNodeOptions { PropertyNameCaseInsensitive = true });

    /// <summary>Reads a configuration as JSON. Comments and trailing commas are allowed.</summary>
    internal static JsonObject Parse(string json)
    {
        var node = JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
            ?? throw new JsonException("The configuration must be one section in curly brackets.");
        TouchAll(node);
        return node;
    }

    // Duplicate settings are only found when a section is first used.
    private static void TouchAll(JsonNode? node)
    {
        foreach (var child in node switch
        {
            JsonObject section => section.Select(entry => entry.Value).ToArray(),
            JsonArray list => list.ToArray(),
            _ => Array.Empty<JsonNode?>()
        })
        {
            TouchAll(child);
        }
    }

    private static void Apply(JsonObject root, ConfigLayer layer, bool enforced, List<ConfigProblem> problems)
    {
        var settings = layer.Settings.DeepClone().AsObject();
        void Report(string setting, string message) => problems.Add(new ConfigProblem(layer.Source, setting, message));

        ConfigStructure.Clean(settings, typeof(AppConfig), string.Empty, Report);
        RemoveBuiltInOnly(settings, layer.Trusted, Report);
        ConfigRules.Check(Deserialize(settings), Report);

        if (enforced && root["tenantOverrides"] is JsonObject tenants)
        {
            foreach (var tenant in tenants.Select(entry => entry.Value).OfType<JsonObject>())
            {
                RemoveOverridden(tenant, settings);
            }
        }

        Overlay(root, settings);
    }

    // What the actions run and whether they may ask for administrator rights is part of the application.
    private static void RemoveBuiltInOnly(JsonObject settings, bool trusted, Action<string, string> report)
    {
        if (settings.Remove("security"))
        {
            report("security", "is fixed in the application and is ignored.");
        }

        if (settings["tenantOverrides"] is JsonObject tenants)
        {
            foreach (var (name, tenant) in tenants)
            {
                if (tenant is JsonObject overrides && overrides.Remove("security"))
                {
                    report($"tenantOverrides.{name}.security", "is fixed in the application and is ignored.");
                }
            }
        }

        if (settings["fixes"] is not JsonArray fixes)
        {
            return;
        }

        if (!trusted)
        {
            settings.Remove("fixes");
            report("fixes", "is only used from the protected configuration for all users or a computer policy.");
            return;
        }

        for (var i = 0; i < fixes.Count; i++)
        {
            foreach (var name in BuiltInFixSettings)
            {
                if (fixes[i] is JsonObject fix && fix.Remove(name))
                {
                    report($"fixes[{i}].{name}", "is fixed in the application and is ignored.");
                }
            }
        }
    }

    /// <summary>Properties of an action that a configuration can't change.</summary>
    internal static readonly string[] BuiltInFixSettings = { "command", "requiresAdmin" };

    private static void Overlay(JsonObject target, JsonObject settings)
    {
        foreach (var (name, value) in settings)
        {
            if (value is not JsonObject section || target[name] is not JsonObject existing)
            {
                target[name] = value?.DeepClone();
            }
            else if (name.Equals("tenantOverrides", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var (tenant, overrides) in section)
                {
                    if (existing[tenant] is JsonObject current && overrides is JsonObject changes)
                    {
                        Overlay(current, changes);
                    }
                    else
                    {
                        existing[tenant] = overrides?.DeepClone();
                    }
                }
            }
            else if (IsMerged(name))
            {
                foreach (var (setting, item) in section)
                {
                    existing[setting] = item?.DeepClone();
                }
            }
            else
            {
                target[name] = section.DeepClone();
            }
        }
    }

    // A tenant override must not bring back what a policy sets.
    private static void RemoveOverridden(JsonObject tenant, JsonObject enforced)
    {
        foreach (var (name, value) in enforced)
        {
            if (IsMerged(name) && value is JsonObject section && tenant[name] is JsonObject existing)
            {
                foreach (var (setting, _) in section)
                {
                    existing.Remove(setting);
                }
            }
            else
            {
                tenant.Remove(name);
            }
        }
    }

    private static bool IsMerged(string section) => MergedSections.Contains(section, StringComparer.OrdinalIgnoreCase);

    // A tenant override that sets one of these sections keeps every property it does not mention.
    private static void InheritFrom(JsonObject? shared, JsonObject? tenant)
    {
        if (shared is null || tenant is null)
        {
            return;
        }

        foreach (var (name, value) in shared)
        {
            if (!tenant.ContainsKey(name))
            {
                tenant[name] = value?.DeepClone();
            }
        }
    }

    private static AppConfig Deserialize(JsonObject settings) => settings.Deserialize<AppConfig>(ConfigStructure.SerializerOptions) ?? new AppConfig();

    private static bool IsRecoverableConfigIssue(Exception ex) =>
        ex is JsonException or NotSupportedException or ArgumentException or IOException or UnauthorizedAccessException;

    internal static AppConfig RestrictExecutionConfig(AppConfig config, AppConfig embedded, bool protectedMachineConfig)
    {
        // Current ACLs cannot prove who last wrote a file. Executable fix definitions
        // and elevation policy therefore come only from the embedded application.
        var tenantOverrides = config.TenantOverrides?
            .Where(entry => entry.Value is not null)
            .ToDictionary(entry => entry.Key, entry => entry.Value with { Security = null },
                StringComparer.OrdinalIgnoreCase)
            ?? new Dictionary<string, TenantOverride>(StringComparer.OrdinalIgnoreCase);
        return config with
        {
            Fixes = protectedMachineConfig
                ? config.Fixes?.Where(fix => fix is not null).ToArray() ?? Array.Empty<Fixes.FixAction>()
                : Array.Empty<Fixes.FixAction>(),
            Security = embedded.Security,
            TenantOverrides = tenantOverrides
        };
    }

    private static async Task<JsonObject> ReadEmbeddedAsync(CancellationToken cancellationToken)
    {
        const string resourceName = "InformationBox.Assets.config.default.json";
        await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException("Embedded config not found", resourceName);
        using var reader = new StreamReader(stream);
        return Parse(await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Returns the default config override search order, optionally prefixed with an explicit path.
    /// </summary>
    /// <param name="explicitPath">A user-specified config file to consider first.</param>
    public static IEnumerable<string> DefaultCandidatePaths(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            yield return explicitPath!;
        }

        yield return ProtectedMachineConfig.MachineConfigPath;

        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "InformationBox", "config.json");
        yield return appData;
    }
}

/// <summary>
/// Result of loading configuration.
/// </summary>
/// <param name="Config">The parsed application configuration.</param>
/// <param name="Source">Where the configuration was loaded from (path or identifier).</param>
public sealed record ConfigResult(AppConfig Config, string Source)
{
    /// <summary>
    /// Gets whether a configuration file with higher priority exists but could not be used.
    /// </summary>
    public bool SkippedCandidate { get; init; }

    /// <summary>
    /// Gets every mistake found in the files and policies that were read.
    /// </summary>
    public IReadOnlyList<ConfigProblem> Problems { get; init; } = Array.Empty<ConfigProblem>();

    /// <summary>
    /// Gets whether Group Policy or Intune sets part of the configuration.
    /// </summary>
    public bool HasPolicy { get; init; }
}
