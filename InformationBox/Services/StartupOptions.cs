using System;

namespace InformationBox.Services;

/// <summary>
/// Command line options.
/// </summary>
/// <param name="Minimized">Start in the tray, used by the sign-in entry of the installer.</param>
/// <param name="ConfigPath">Configuration file to try before the standard locations.</param>
/// <param name="CheckConfig">Report mistakes in the configuration and exit without opening a window.</param>
internal sealed record StartupOptions(bool Minimized, string? ConfigPath, bool CheckConfig = false)
{
    internal static StartupOptions Parse(string[] args)
    {
        var minimized = false;
        string? config = null;
        var check = false;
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
            else if (string.Equals(args[i], "--check-config", StringComparison.OrdinalIgnoreCase))
            {
                check = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    config = args[++i];
                }
            }
        }

        return new StartupOptions(minimized, config, check);
    }
}
