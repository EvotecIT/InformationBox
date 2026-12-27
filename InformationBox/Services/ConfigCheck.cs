using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using InformationBox.Config;

namespace InformationBox.Services;

/// <summary>
/// Checks a configuration from the command line before it is rolled out.
/// </summary>
internal static class ConfigCheck
{
    private const int StandardOutput = -11;
    private const int ParentProcess = -1;

    /// <summary>
    /// Returns the report and the exit code: 0 when everything can be used, otherwise 1.
    /// Without a path, the configuration in use on this computer is checked.
    /// </summary>
    internal static async Task<(string Report, int ExitCode)> RunAsync(string? path)
    {
        if (path is not null)
        {
            path = Path.GetFullPath(path);
            if (!File.Exists(path))
            {
                return ($"{path} was not found.", 1);
            }
        }

        var loader = path is null ? ConfigLoader.ForThisComputer(null) : ConfigLoader.ForCheck(path);
        return Describe(await loader.LoadAsync().ConfigureAwait(false));
    }

    internal static (string Report, int ExitCode) Describe(ConfigResult result)
    {
        var text = new StringBuilder();
        text.AppendLine($"Configuration: {(result.Source == "embedded-default" ? "built-in defaults" : result.Source)}{(result.HasPolicy ? " and policies" : string.Empty)}");
        if (result.Problems.Count == 0)
        {
            text.Append("No problems found.");
            return (text.ToString(), 0);
        }

        text.AppendLine(result.Problems.Count == 1 ? "1 problem found:" : $"{result.Problems.Count} problems found:");
        text.AppendJoin(Environment.NewLine, result.Problems.Select(problem =>
            // The file is already named above.
            $"- {(problem.Source == result.Source ? problem with { Source = "File" } : problem)}"));
        return (text.ToString(), 1);
    }

    /// <summary>Writes to the console or file the application was started from. A windowed application has none of its own.</summary>
    internal static void Write(string text)
    {
        var output = GetStdHandle(StandardOutput);
        if (output == IntPtr.Zero || output == new IntPtr(-1))
        {
            _ = AttachConsole(ParentProcess);
        }

        Console.Out.WriteLine(text);
        Console.Out.Flush();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(int processId);
}
