using System;

namespace InformationBox.Services;

/// <summary>
/// Command line options.
/// </summary>
/// <param name="Minimized">Start in the tray, used by the sign-in entry of the installer.</param>
/// <param name="ConfigPath">Configuration file to try before the standard locations.</param>
internal sealed record StartupOptions(bool Minimized, string? ConfigPath)
{
    internal static StartupOptions Parse(string[] args)
    {
        var minimized = false;
        string? config = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--minimized", StringComparison.OrdinalIgnoreCase))
            {
                minimized = true;
            }
            else if (string.Equals(args[i], "--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                config = args[++i];
            }
        }

        return new StartupOptions(minimized, config);
    }
}
