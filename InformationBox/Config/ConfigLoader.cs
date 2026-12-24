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
/// Loads configuration from embedded defaults and optional override files.
/// </summary>
public sealed class ConfigLoader
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    private readonly IReadOnlyList<ConfigCandidate> _candidates;

    /// <summary>
    /// Initializes a new loader with the ordered list of override paths to probe.
    /// </summary>
    /// <param name="candidatePaths">Files to check after loading embedded defaults.</param>
    public ConfigLoader(IEnumerable<string> candidatePaths)
        : this(candidatePaths.Select(path => new ConfigCandidate(path, ProtectedMachineConfig.IsMachineConfigPath(path))))
    {
    }

    internal ConfigLoader(IEnumerable<ConfigCandidate> candidates)
    {
        _candidates = candidates.ToArray();
    }

    /// <summary>
    /// Attempts to load configuration, applying the first readable override file if present.
    /// </summary>
    /// <param name="cancellationToken">Token used to cancel disk or JSON IO.</param>
    /// <returns>The effective configuration along with the source it was loaded from.</returns>
    public async Task<ConfigResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        var embedded = await ReadEmbeddedAsync(cancellationToken).ConfigureAwait(false);
        var skipped = false;
        foreach (var candidate in _candidates)
        {
            var path = candidate.Path;
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            try
            {
                // Shared configuration must be trusted before any of its fields are read.
                var protectedMachineConfig = ProtectedMachineConfig.HasProtectedAcl(path);
                if (candidate.RequiresProtectedAcl && !protectedMachineConfig)
                {
                    if (File.Exists(path))
                    {
                        skipped = true;
                        Logger.Error($"Configuration ignored: {path} or its folder can be changed by standard users. Only administrators and SYSTEM may have write access.");
                    }

                    continue;
                }

                if (!File.Exists(path))
                {
                    continue;
                }

                // Read the same canonical file whose ACL was checked, even if the
                // caller supplied a Windows device-path alias.
                await using var stream = File.OpenRead(protectedMachineConfig
                    ? ProtectedMachineConfig.MachineConfigPath
                    : path);
                var config = await ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                if (config is not null)
                {
                    return new ConfigResult(
                        RestrictExecutionConfig(config, embedded, protectedMachineConfig),
                        path) { SkippedCandidate = skipped };
                }
            }
            catch (Exception ex) when (IsRecoverableConfigIssue(ex))
            {
                // Try the next candidate, but tell the administrator why this one was not used.
                skipped = true;
                Logger.Error($"Configuration ignored: {path} could not be read: {ex.Message}");
            }
        }

        return new ConfigResult(embedded, "embedded-default") { SkippedCandidate = skipped };
    }

    private static async Task<AppConfig?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var root = await JsonNode.ParseAsync(stream, new JsonNodeOptions { PropertyNameCaseInsensitive = true },
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }, cancellationToken)
            .ConfigureAwait(false);
        RemoveNulls(root);
        if (root is JsonObject config && config["tenantOverrides"] is JsonObject tenants)
        {
            foreach (var tenant in tenants.Select(entry => entry.Value).OfType<JsonObject>())
            {
                foreach (var section in MergedSections)
                {
                    InheritFrom(config[section] as JsonObject, tenant[section] as JsonObject);
                }
            }
        }

        return root.Deserialize<AppConfig>(SerializerOptions);
    }

    // A tenant override that sets one of these sections keeps every property it does not mention.
    private static readonly string[] MergedSections = { "branding", "layout", "featureFlags", "passwordPolicy", "health" };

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

    // "links": null means "not set", the same as leaving the property out.
    private static void RemoveNulls(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var name in obj.Where(entry => entry.Value is null).Select(entry => entry.Key).ToArray())
            {
                obj.Remove(name);
            }

            foreach (var entry in obj)
            {
                RemoveNulls(entry.Value);
            }
        }
        else if (node is JsonArray array)
        {
            for (var i = array.Count - 1; i >= 0; i--)
            {
                if (array[i] is null)
                {
                    array.RemoveAt(i);
                }
                else
                {
                    RemoveNulls(array[i]);
                }
            }
        }
    }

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

    private static async Task<AppConfig> ReadEmbeddedAsync(CancellationToken cancellationToken)
    {
        var assembly = Assembly.GetExecutingAssembly();
        const string resourceName = "InformationBox.Assets.config.default.json";
        await using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException("Embedded config not found", resourceName);
        var config = await JsonSerializer.DeserializeAsync<AppConfig>(stream, SerializerOptions, cancellationToken)
            .ConfigureAwait(false);
        return config ?? new AppConfig();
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
}
