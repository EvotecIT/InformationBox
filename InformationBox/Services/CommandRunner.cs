using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace InformationBox.Services;

/// <summary>
/// Result from executing a troubleshooting command.
/// PURPOSE:
///   Executes PowerShell commands for the Troubleshoot tab and captures output
///   in real-time for display in the application UI.
///
/// EXECUTION MODES:
///   1. Standard execution (RunAsync)
///      - Runs PowerShell as the current user
///      - Captures stdout and stderr
///      - Supports real-time output streaming via callback
///      - Supports cancellation and timeout
///
///   2. Elevated execution (RunAsAdminAsync)
///      - Runs PowerShell with "runas" verb (triggers UAC prompt)
///      - Returns an exit code without writing output to a user-writable file
///
/// SECURITY CONSIDERATIONS:
///   - Commands are executed with current user privileges (or elevated if requested)
///   - Script text comes from built-ins or trusted machine configuration
///   - ExecutionPolicy is set to Bypass for script execution
///   - Commands are logged for audit purposes
///
/// PROCESS MANAGEMENT:
///   - Uses async WaitForExitAsync for non-blocking execution
///   - Implements proper cancellation with process tree termination
///   - 5-minute default timeout prevents hung processes
///   - Output streams are read asynchronously to prevent deadlocks
///
/// COMMAND EXECUTION FLOW (Standard):
///   ┌─────────────────────────────────────────────────────────────────┐
///   │  1. Create ProcessStartInfo for PowerShell                      │
///   │     - FileName: system WindowsPowerShell path                   │
///   │     - Arguments: -NoLogo -NoProfile -ExecutionPolicy Bypass     │
///   │     - Redirect stdout/stderr, create no window                  │
///   └─────────────────────────────────────────────────────────────────┘
///                                  │
///                                  ▼
///   ┌─────────────────────────────────────────────────────────────────┐
///   │  2. Start process and begin async output reading                │
///   │     - BeginOutputReadLine() for stdout                          │
///   │     - BeginErrorReadLine() for stderr                           │
///   │     - Output callback invoked for each line (real-time UI)      │
///   └─────────────────────────────────────────────────────────────────┘
///                                  │
///                                  ▼
///   ┌─────────────────────────────────────────────────────────────────┐
///   │  3. Wait for process exit with timeout/cancellation             │
///   │     - Combined CancellationTokenSource for timeout + user cancel│
///   │     - WaitForExitAsync with cancellation support                │
///   └─────────────────────────────────────────────────────────────────┘
///                                  │
///                                  ▼
///   ┌─────────────────────────────────────────────────────────────────┐
///   │  4. Wait for output streams to complete                         │
///   │     - TaskCompletionSource signals when stdout/stderr are done  │
///   │     - Short timeout ensures we don't hang                       │
///   └─────────────────────────────────────────────────────────────────┘
///                                  │
///                                  ▼
///   ┌─────────────────────────────────────────────────────────────────┐
///   │  5. Return CommandResult with output and exit code              │
///   │     - Success = ExitCode == 0                                   │
///   │     - Duration measured for display                             │
///   └─────────────────────────────────────────────────────────────────┘
/// </summary>
/// <param name="Success">True if command completed with exit code 0.</param>
/// <param name="ExitCode">Process exit code (-1 for errors/cancellation).</param>
/// <param name="Output">Standard output captured from the process.</param>
/// <param name="Error">Standard error or error message if execution failed.</param>
/// <param name="Duration">Time taken for the command to execute.</param>
public sealed record CommandResult(
    bool Success,
    int ExitCode,
    string Output,
    string Error,
    TimeSpan Duration);

/// <summary>
/// Executes PowerShell commands and captures output for the Troubleshoot tab.
/// </summary>
/// <remarks>
/// <para><b>Security:</b></para>
/// Uses <c>-EncodedCommand</c> with UTF-16 Base64 plus a trusted environment preamble to neutralize PowerShell metacharacters and hostile env overrides.
/// Elevated runs report their exit status without writing into the invoking user's temp directory.
///
/// <para><b>Entry points:</b></para>
/// <list type="bullet">
///   <item><see cref="RunAsync"/> - Execute with current user privileges</item>
///   <item><see cref="RunAsAdminAsync"/> - Execute with elevation (UAC prompt)</item>
/// </list>
///
/// <para><b>Output streaming:</b></para>
/// The <c>onOutput</c> callback enables real-time display of command output in the UI. Each line is delivered as it's produced by the command.
///
/// <para><b>Cancellation:</b></para>
/// Pass a <see cref="CancellationToken"/> to allow users to cancel long-running commands. The entire process tree is terminated on cancellation.
/// </remarks>
public static class CommandRunner
{
    /// <summary>
    /// Default timeout for command execution (5 minutes).
    /// </summary>
    private static readonly TimeSpan DefaultTimeout = ExecutionTimeouts.CommandDefault;

    /// <summary>
    /// Timeout for waiting on stdout/stderr completion after process exit.
    /// </summary>
    private static readonly TimeSpan StreamReadTimeout = ExecutionTimeouts.StreamRead;

    /// <summary>
    /// Runs a PowerShell command asynchronously with output capture.
    /// </summary>
    /// <remarks>
    /// <para><b>Execution details:</b></para>
    /// <list type="bullet">
    ///   <item>Uses <c>powershell.exe</c> with <c>-NoLogo -NoProfile -ExecutionPolicy Bypass</c></item>
    ///   <item>Output is captured in real-time via async event handlers</item>
    ///   <item>Process runs with current user privileges (no elevation)</item>
    /// </list>
    ///
    /// <para><b>Output callback:</b></para>
    /// The <paramref name="onOutput"/> callback is invoked on each line of output,
    /// enabling real-time display in the UI. Errors are prefixed with "[ERROR] ".
    ///
    /// <para><b>Process completion detection:</b></para>
    /// Uses <see cref="TaskCompletionSource{TResult}"/> to detect when output
    /// streams are complete (not just when the process exits). This ensures all
    /// output is captured before returning.
    ///
    /// <para><b>Security:</b></para>
    /// The command text is passed via <c>-EncodedCommand</c> to avoid injection by PowerShell metacharacters. Environment variables are normalized to trusted values ahead of execution.
    /// </remarks>
    /// <param name="command">The PowerShell command or script to execute.</param>
    /// <param name="onOutput">
    /// Optional callback invoked for each line of output (stdout and stderr).
    /// Use this to update UI in real-time.
    /// </param>
    /// <param name="cancellation">
    /// Cancellation token to allow user-initiated cancellation.
    /// The process tree is killed if cancelled.
    /// </param>
    /// <param name="timeout">Optional action-specific timeout; defaults to five minutes.</param>
    /// <returns>
    /// <see cref="CommandResult"/> containing success status, output, and duration.
    /// </returns>
    public static async Task<CommandResult> RunAsync(
        string command,
        Action<string>? onOutput = null,
        CancellationToken cancellation = default,
        TimeSpan? timeout = null)
    {
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var startTime = DateTime.UtcNow;

        try
        {
            // Step 1: Configure process start info.
            // PowerShell arguments:
            //   -NoLogo: Skip PowerShell logo/banner
            //   -NoProfile: Don't load user profile (faster, more consistent)
            //   -ExecutionPolicy Bypass: Allow script execution without prompts
            //   -Command: Execute the provided command string
            //
            var normalizedCommand = BuildStandardScript(command);

            var psi = new ProcessStartInfo
            {
                FileName = GetWindowsPowerShellPath(),
                Arguments = BuildEncodedArguments(normalizedCommand),
                UseShellExecute = false,          // Required for output redirection
                RedirectStandardOutput = true,    // Capture stdout
                RedirectStandardError = true,     // Capture stderr
                CreateNoWindow = true,            // Run silently (no console window)
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

            // Step 2: Set up output stream completion detection.
            // We use TaskCompletionSource to know when all output has been read.
            // This is important because WaitForExitAsync can return before all
            // output is flushed to our event handlers.
            var outputComplete = new TaskCompletionSource<bool>();
            var errorComplete = new TaskCompletionSource<bool>();
            var clixmlSync = new object();
            var inClixml = false;

            // Handle stdout - invoked for each line of output
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    stdout.AppendLine(e.Data);
                    onOutput?.Invoke(e.Data); // Real-time callback for UI
                }
                else
                {
                    // e.Data is null when stream is closed
                    outputComplete.TrySetResult(true);
                }
            };

            // Handle stderr - invoked for each line of error output
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    // PowerShell can emit progress/information as serialized CLIXML on stderr when no console host is attached.
                    // This is noisy and not user-actionable, so keep it for diagnostics but don't surface it as "[ERROR]" output.
                    lock (clixmlSync)
                    {
                        if (inClixml)
                        {
                            stderr.AppendLine(e.Data);
                            if (e.Data.Contains("</Objs>", StringComparison.Ordinal))
                            {
                                inClixml = false;
                            }
                            return;
                        }

                        if (e.Data.StartsWith("#< CLIXML", StringComparison.Ordinal))
                        {
                            stderr.AppendLine(e.Data);
                            inClixml = true;
                            return;
                        }
                    }

                    stderr.AppendLine(e.Data);
                    onOutput?.Invoke($"[ERROR] {e.Data}"); // Prefix errors for UI
                }
                else
                {
                    // e.Data is null when stream is closed
                    errorComplete.TrySetResult(true);
                }
            };

            // Step 3: Start process and begin async output reading.
            process.Start();
            process.BeginOutputReadLine(); // Start async stdout reading
            process.BeginErrorReadLine();  // Start async stderr reading

            // Step 4: Wait for process exit with timeout and cancellation.
            // Create linked cancellation token that fires on:
            //   - User cancellation (cancellation parameter)
            //   - Timeout (DefaultTimeout)
            using var timeoutCts = new CancellationTokenSource(timeout ?? DefaultTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeoutCts.Token);

            try
            {
                // Wait for process to exit
                await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);

                // Step 5: Wait for output streams to complete.
                // Even after process exits, there may be buffered output.
                // Wait a short time for streams to flush completely.
                var streamTimeout = Task.Delay(StreamReadTimeout, CancellationToken.None);
                await Task.WhenAny(
                    Task.WhenAll(outputComplete.Task, errorComplete.Task),
                    streamTimeout).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Handle cancellation or timeout.
                // Kill the entire process tree to clean up child processes
                // (e.g., if PowerShell spawned other processes)
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Process already exited
                }
                catch
                {
                    // Ignore other kill errors
                }

                var reason = cancellation.IsCancellationRequested ? "Cancelled" : "Timed out";
                return new CommandResult(false, -1, stdout.ToString().Trim(), reason, DateTime.UtcNow - startTime);
            }

            // Step 6: Return result.
            var duration = DateTime.UtcNow - startTime;
            var exitCode = process.ExitCode;
            var success = exitCode == 0;

            var result = new CommandResult(success, exitCode, stdout.ToString().Trim(), stderr.ToString().Trim(), duration);
            Logger.Info($"CommandRunner (user): exit={exitCode} success={success} durationMs={duration.TotalMilliseconds:F0}");
            return result;
        }
        catch (Exception ex)
        {
            Logger.Error($"Command execution failed: {ex.Message}");
            return new CommandResult(false, -1, stdout.ToString(), ex.Message, DateTime.UtcNow - startTime);
        }
    }

    /// <summary>
    /// Runs a command with administrator elevation (triggers UAC prompt).
    /// </summary>
    /// <remarks>
    /// <para><b>Elevation mechanism:</b></para>
    /// Uses <c>Verb = "runas"</c> to trigger Windows UAC elevation prompt.
    /// User must approve elevation for the command to execute.
    ///
    /// <para><b>Security:</b></para>
    /// The command is Base64-encoded. Elevated output stays in the separate visible
    /// PowerShell window because the invoking user's temp directory is not a trustworthy output channel.
    ///
    /// <para><b>UAC cancellation:</b></para>
    /// If the user cancels the UAC prompt, a <see cref="System.ComponentModel.Win32Exception"/>
    /// with error code 1223 is thrown. This is handled gracefully.
    /// </remarks>
    /// <param name="command">The PowerShell command to execute with elevation.</param>
    /// <returns>
    /// <see cref="CommandResult"/> containing exit status and duration.
    /// Elevated command output is shown in the separate PowerShell window.
    /// </returns>
    public static async Task<CommandResult> RunAsAdminAsync(string command)
    {
        var startTime = DateTime.UtcNow;

        try
        {
            var psi = CreateElevatedStartInfo(command);

            using var process = Process.Start(psi);
            if (process == null)
            {
                return new CommandResult(false, -1, "", "Failed to start elevated process", DateTime.UtcNow - startTime);
            }

            await process.WaitForExitAsync().ConfigureAwait(false);

            var duration = DateTime.UtcNow - startTime;
            var result = new CommandResult(process.ExitCode == 0, process.ExitCode, "",
                process.ExitCode == 0 ? "" : $"Elevated command failed (exit code {process.ExitCode}).", duration);
            Logger.Info($"CommandRunner (admin): exit={process.ExitCode} success={process.ExitCode == 0} durationMs={duration.TotalMilliseconds:F0}");
            return result;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // Handle UAC cancellation.
            // Error 1223 = "The operation was canceled by the user"
            // This happens when user clicks "No" on UAC prompt
            Logger.Info("Admin command cancelled by user (UAC declined)");
            return new CommandResult(false, -1, "", "User cancelled elevation prompt", DateTime.UtcNow - startTime);
        }
        catch (Exception ex)
        {
            Logger.Error($"Admin command execution failed: {ex.Message}");
            return new CommandResult(false, -1, "", ex.Message, DateTime.UtcNow - startTime);
        }
    }

    internal static ProcessStartInfo CreateElevatedStartInfo(string command)
    {
        var wrappedCommand = WrapWithResult(command) + @"
[Console]::WriteLine(""Information Box action finished (exit code: $exitCode)."")
[Console]::Write(""Press Enter to close this window..."")
[Console]::ReadLine() | Out-Null
exit $exitCode
";
        return new ProcessStartInfo
        {
            FileName = GetWindowsPowerShellPath(),
            Arguments = BuildEncodedArguments(wrappedCommand),
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Normal
        };
    }

    private static string BuildStandardScript(string command) =>
        "$ProgressPreference = 'SilentlyContinue'\ntry { [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false) } catch { }\n" +
        WrapWithResult(command) + "\nexit $exitCode\n";

    // A failed cmdlet or native tool must not be reported as success just because a later statement ran.
    private static string WrapWithResult(string command) => $@"
$ErrorActionPreference = 'Stop'
$exitCode = 0
try {{
    {AddSafeEnvPreamble(command)}
    if ($null -ne $LASTEXITCODE) {{ $exitCode = [int]$LASTEXITCODE }}
}} catch {{
    [Console]::Error.WriteLine($_.ToString())
    $exitCode = 1
}}";

    internal static string GetWindowsPowerShellPath() => Path.Combine(
        Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    // Builds PowerShell arguments using -EncodedCommand to avoid injection via special characters.
    private static string BuildEncodedArguments(string script)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        return $"-NoLogo -NoProfile -ExecutionPolicy Bypass -EncodedCommand {encoded}";
    }

    // Normalizes environment variables to trusted values before executing user-provided script fragments.
    private static string AddSafeEnvPreamble(string script)
    {
        var localAppData = PowerShellLiteral.Quote(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        var appData = PowerShellLiteral.Quote(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        var temp = PowerShellLiteral.Quote(System.IO.Path.GetTempPath());
        var systemRoot = PowerShellLiteral.Quote(Environment.GetFolderPath(Environment.SpecialFolder.Windows) ??
                           Environment.GetEnvironmentVariable("SystemRoot") ??
                           "C:\\Windows");

        // Suppress noisy progress / host output that can show up as CLIXML when PowerShell runs without a console host.
        // We also shim Write-Host into Write-Output so scripts that use host output still show readable text.
        const string prefs =
            "$ProgressPreference='SilentlyContinue';" +
            "$InformationPreference='SilentlyContinue';" +
            "function Write-Host { param([Parameter(ValueFromRemainingArguments=$true)][object[]]$Object,[ConsoleColor]$ForegroundColor,[ConsoleColor]$BackgroundColor,[switch]$NoNewline) Write-Output ($Object -join ' ') };" +
            "function Write-Progress { param([Parameter(ValueFromRemainingArguments=$true)][object[]]$args) };" +
            // Runs a console tool and stops the action when the tool reports a failure.
            "function Invoke-Tool { $exe=$args[0]; $rest=@($args | Select-Object -Skip 1); & $exe @rest; " +
            "if ($LASTEXITCODE -ne 0) { throw ('{0} failed with exit code {1}.' -f (Split-Path $exe -Leaf), $LASTEXITCODE) } };";

        return $"$env:LOCALAPPDATA={localAppData};$env:APPDATA={appData};$env:TEMP={temp};$env:SystemRoot={systemRoot};{prefs}{script}";
    }
}
