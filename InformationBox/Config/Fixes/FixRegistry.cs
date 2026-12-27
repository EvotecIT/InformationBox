using System;
using System.Collections.Generic;
using System.Linq;

namespace InformationBox.Config.Fixes;

/// <summary>
/// Provides the built-in fix catalog and merges it with tenant overrides.
/// </summary>
public static class FixRegistry
{
    // Only the current session: other people may be signed in to the same computer.
    private const string UserProcessHelper = """
        function Get-UserProcess([string[]]$Name) {
            $session = (Get-Process -Id $PID).SessionId
            Get-Process -Name $Name -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $session }
        }

        """;

    // Asks Outlook to close so it can offer to save drafts. Never force-closes it.
    private const string CloseOutlook = """
        function Close-Outlook {
            $running = @(Get-UserProcess outlook)
            if ($running.Count -eq 0) { return }
            $running | ForEach-Object { [void]$_.CloseMainWindow() }
            for ($i = 0; $i -lt 60 -and (Get-UserProcess outlook); $i++) { Start-Sleep -Seconds 1 }
            if (Get-UserProcess outlook) { throw 'Outlook is still open. Save your work, close Outlook and try again.' }
        }

        """;

    private const string CollectLogs = """
        $outDir = Join-Path $env:TEMP ('InfoBoxLogs_' + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $outDir | Out-Null
        function Save-Log($File, [scriptblock]$Collect) {
            try { & $Collect | Out-File (Join-Path $outDir $File) } catch { Write-Output "Could not collect ${File}: $_" }
        }
        try {
            Save-Log 'ipconfig.txt' { & "$env:SystemRoot\System32\ipconfig.exe" /all }
            Save-Log 'dsregcmd.txt' { & "$env:SystemRoot\System32\dsregcmd.exe" /status }
            Save-Log 'netconfig.txt' { Get-NetIPConfiguration }
            Save-Log 'adapters.txt' { Get-NetAdapter }
            Save-Log 'systeminfo.txt' { & "$env:SystemRoot\System32\systeminfo.exe" }
            Save-Log 'stamp.txt' { Get-Date }
            $zip = Join-Path ([Environment]::GetFolderPath('Desktop')) ('InfoBoxLogs_' + $env:COMPUTERNAME + '_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.zip')
            Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zip -Force
        } finally {
            Remove-Item -LiteralPath $outDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        # Individual collectors are reported above; their exit codes do not decide the result.
        $global:LASTEXITCODE = 0
        Write-Output "Logs saved to: $zip"
        Set-Clipboard -Value $zip -ErrorAction SilentlyContinue
        Start-Process "$env:SystemRoot\explorer.exe" -ArgumentList ('/select,"{0}"' -f $zip)
        """;

    private static readonly FixAction[] BuiltInFixes =
    {
        // User-level actions (no admin required).

        // OneDrive
        new()
        {
            Id = "restart-onedrive",
            Name = "Restart OneDrive",
            Description = "Close and start OneDrive to fix simple sync glitches.",
            Category = FixCategory.OneDrive,
            Command = UserProcessHelper + """
                $exe = @("$env:LOCALAPPDATA\Microsoft\OneDrive\OneDrive.exe", "C:\Program Files\Microsoft OneDrive\OneDrive.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
                if (-not $exe) { throw 'OneDrive is not installed in a known location.' }
                if (Get-UserProcess OneDrive) {
                    Start-Process $exe -ArgumentList '/shutdown'
                    for ($i = 0; $i -lt 30 -and (Get-UserProcess OneDrive); $i++) { Start-Sleep -Seconds 1 }
                    if (Get-UserProcess OneDrive) { throw 'OneDrive did not close. Try again in a few minutes.' }
                }
                Start-Process $exe
                Write-Output 'OneDrive restarted.'
                """,
            ConfirmText = "OneDrive will be restarted. Continue?",
            Visible = true,
            Order = 1
        },
        new()
        {
            Id = "reset-onedrive",
            Name = "Reset OneDrive",
            Description = "Full OneDrive reset (re-syncs files, no data loss).",
            Category = FixCategory.OneDrive,
            Command = """
                $exe = @("$env:LOCALAPPDATA\Microsoft\OneDrive\OneDrive.exe", "C:\Program Files\Microsoft OneDrive\OneDrive.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
                if (-not $exe) { throw 'OneDrive is not installed in a known location.' }
                Start-Process $exe -ArgumentList '/reset' -Wait
                Start-Sleep -Seconds 5
                Start-Process $exe
                Write-Output 'OneDrive reset started. Files will sync again in the background.'
                """,
            ConfirmText = "OneDrive will reset and re-sync. This may take a while. Continue?",
            Visible = true,
            Order = 2
        },

        // Teams
        new()
        {
            Id = "restart-teams",
            Name = "Restart Teams",
            Description = "Close and restart Microsoft Teams.",
            Category = FixCategory.Teams,
            Command = UserProcessHelper + """
                if (-not (Get-AppxPackage -Name MSTeams)) { throw 'Microsoft Teams is not installed for this user.' }
                Get-UserProcess ms-teams | Stop-Process -Force
                Start-Sleep -Seconds 2
                Start-Process 'shell:AppsFolder\MSTeams_8wekyb3d8bbwe!MSTeams'
                Write-Output 'Teams restarted.'
                """,
            ConfirmText = "Teams will be force-closed. Any active call or meeting will end. Continue?",
            Visible = true,
            Order = 1
        },
        new()
        {
            Id = "reset-teams-cache",
            Name = "Reset Teams cache",
            Description = "Clears Teams cache and local settings, then restarts Teams.",
            Category = FixCategory.Teams,
            Command = UserProcessHelper + """
                if (-not (Get-AppxPackage -Name MSTeams)) { throw 'Microsoft Teams is not installed for this user.' }
                Get-UserProcess ms-teams | Stop-Process -Force
                Start-Sleep -Seconds 2
                $skipped = 0
                foreach ($p in @("$env:LOCALAPPDATA\Packages\MSTeams_8wekyb3d8bbwe\LocalCache", "$env:APPDATA\Microsoft\Teams")) {
                    if (Test-Path $p) {
                        foreach ($item in Get-ChildItem -LiteralPath $p -Force) {
                            try { Remove-Item -LiteralPath $item.FullName -Recurse -Force } catch { $skipped++ }
                        }
                    }
                }
                Start-Process 'shell:AppsFolder\MSTeams_8wekyb3d8bbwe!MSTeams'
                if ($skipped -gt 0) { throw "Teams restarted, but $skipped cache item(s) were in use and could not be fully removed." }
                Write-Output 'Teams cache cleared. Teams restarted.'
                """,
            ConfirmText = "Teams will be force-closed. Any active call or meeting will end, and custom backgrounds and local settings may be lost. Continue?",
            Visible = true,
            Order = 2
        },

        // Browser
        new()
        {
            Id = "clear-edge-cache",
            Name = "Clear Edge cache",
            Description = "Opens Edge cache clear dialog.",
            Category = FixCategory.Browser,
            Command = """
                Start-Process msedge.exe 'edge://settings/clearBrowserData'
                """,
            ConfirmText = null,
            Visible = true,
            Order = 1
        },
        new()
        {
            Id = "clear-chrome-cache",
            Name = "Clear Chrome cache",
            Description = "Opens Chrome cache clear dialog.",
            Category = FixCategory.Browser,
            Command = """
                Start-Process chrome.exe 'chrome://settings/clearBrowserData'
                """,
            ConfirmText = null,
            Visible = true,
            Order = 2
        },
        new()
        {
            Id = "clear-firefox-cache",
            Name = "Clear Firefox cache",
            Description = "Opens Firefox cache clear dialog.",
            Category = FixCategory.Browser,
            Command = """
                Start-Process firefox.exe 'about:preferences#privacy'
                """,
            ConfirmText = null,
            Visible = true,
            Order = 3
        },

        // Office
        new()
        {
            Id = "restart-outlook",
            Name = "Restart Outlook",
            Description = "Close and restart Microsoft Outlook.",
            Category = FixCategory.Office,
            Command = UserProcessHelper + CloseOutlook + """
                Close-Outlook
                Start-Process outlook.exe
                Write-Output 'Outlook restarted.'
                """,
            ConfirmText = "Outlook will be asked to close. Save any open drafts if prompted. Continue?",
            Visible = true,
            Order = 1
        },
        new()
        {
            Id = "clear-outlook-cache",
            Name = "Clear Outlook cache",
            Description = "Clears Outlook autocomplete suggestions and cached settings.",
            Category = FixCategory.Office,
            Command = UserProcessHelper + CloseOutlook + """
                Close-Outlook
                $cache = "$env:LOCALAPPDATA\Microsoft\Outlook\RoamCache"
                try {
                    if (Test-Path $cache) { Remove-Item "$cache\*" -Recurse -Force }
                } finally {
                    Start-Process outlook.exe
                }
                Write-Output 'Outlook cache cleared. Outlook restarted.'
                """,
            ConfirmText = "Outlook will be asked to close and its saved autocomplete suggestions will be removed. Save any open drafts if prompted. Continue?",
            Visible = true,
            Order = 2
        },
        new()
        {
            Id = "repair-outlook-teams-addin",
            Name = "Repair Teams add-in",
            Description = "Re-registers the Teams meeting add-in for Outlook.",
            Category = FixCategory.Office,
            Command = UserProcessHelper + CloseOutlook + """
                $dll = Get-ChildItem -Path "$env:LOCALAPPDATA\Microsoft\TeamsMeetingAddin\*\Microsoft.Teams.AddinLoader.dll" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending | Select-Object -First 1
                if (-not $dll) { throw 'The Teams meeting add-in was not found. Nothing was changed.' }
                Close-Outlook
                try {
                    $reg = Start-Process "$env:SystemRoot\System32\regsvr32.exe" -ArgumentList '/s', ('"{0}"' -f $dll.FullName) -Wait -PassThru
                    if ($reg.ExitCode -ne 0) { throw "Registering the add-in failed with exit code $($reg.ExitCode)." }
                } finally {
                    Start-Process outlook.exe
                }
                Write-Output 'Teams add-in registered. Outlook restarted.'
                """,
            ConfirmText = "Outlook will be asked to close and the Teams add-in will be repaired. Save any open drafts if prompted. Continue?",
            Visible = true,
            Order = 3
        },
        new()
        {
            Id = "clear-office-cache",
            Name = "Clear Office cache",
            Description = "Resets the Office document cache. Keeps a backup and unsaved drafts.",
            Category = FixCategory.Office,
            Command = UserProcessHelper + """
                $open = Get-UserProcess winword, excel, powerpnt, outlook, onenote, msaccess, mspub, visio
                if ($open) { throw ('Close these Office apps first, then try again: ' + (($open.ProcessName | Sort-Object -Unique) -join ', ')) }
                $cache = "$env:LOCALAPPDATA\Microsoft\Office\16.0\OfficeFileCache"
                if (-not (Test-Path $cache)) { throw 'No Office document cache was found. Nothing was changed.' }
                $backup = 'OfficeFileCache.backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss')
                Rename-Item -LiteralPath $cache -NewName $backup
                Write-Output 'Office document cache reset. Office will create a new one.'
                Write-Output ('The old cache was kept in: ' + (Join-Path (Split-Path $cache) $backup))
                """,
            ConfirmText = "Office will start with a new document cache. The old cache is kept as a backup because it can contain changes that have not been uploaded yet. Continue?",
            Visible = true,
            Order = 4
        },

        // Network (User-level)
        new()
        {
            Id = "release-renew-ip",
            Name = "Release/Renew IP",
            Description = "Releases and renews IP address from DHCP.",
            Category = FixCategory.Network,
            Command = """
                if (-not (Get-NetIPInterface -AddressFamily IPv4 -Dhcp Enabled -ConnectionState Connected -ErrorAction SilentlyContinue)) { throw 'No connected network adapter uses DHCP. Nothing was changed.' }
                try {
                    Invoke-Tool "$env:SystemRoot\System32\ipconfig.exe" /release
                } finally {
                    Start-Sleep -Seconds 2
                    Invoke-Tool "$env:SystemRoot\System32\ipconfig.exe" /renew
                }
                if (-not (Get-NetIPAddress -AddressFamily IPv4 -PrefixOrigin Dhcp -ErrorAction SilentlyContinue)) { throw 'No address was received from DHCP. Check the network connection.' }
                Write-Output 'IP address renewed.'
                """,
            ConfirmText = "Network connection will briefly disconnect. Continue?",
            Visible = true,
            Order = 1
        },
        new()
        {
            Id = "reset-vpn-adapter",
            Name = "Reset VPN adapter",
            Description = "Disables/enables VPN adapters to clear stale tunnels (requires admin).",
            Category = FixCategory.Network,
            Command = """
                $adapters = @(Get-NetAdapter -Name '*vpn*', '*Cisco*', '*GlobalProtect*' -ErrorAction SilentlyContinue | Where-Object { $_.Status -ne 'Disabled' })
                if ($adapters.Count -eq 0) { throw 'No active VPN adapter was found. Nothing was changed.' }
                try {
                    $adapters | Disable-NetAdapter -Confirm:$false
                    Start-Sleep -Seconds 3
                } finally {
                    $adapters | Enable-NetAdapter -Confirm:$false
                }
                Write-Output ('VPN adapters reset: ' + ($adapters.Name -join ', '))
                """,
            ConfirmText = "VPN adapters will be toggled. Continue?",
            RequiresAdmin = true,
            Visible = true,
            Order = 2
        },
        new()
        {
            Id = "test-connectivity",
            Name = "Test connectivity",
            Description = "Tests network connectivity to common endpoints.",
            Category = FixCategory.Network,
            Command = @"Write-Output 'Testing network connectivity...';
$failed = 0;
$endpoints = @(
    @{ Name = 'Google DNS'; Target = '8.8.8.8' },
    @{ Name = 'Microsoft'; Target = 'microsoft.com' },
    @{ Name = 'Azure AD'; Target = 'login.microsoftonline.com' },
    @{ Name = 'Office 365'; Target = 'outlook.office365.com' }
);
foreach ($ep in $endpoints) {
    try {
        $ping = Test-Connection $ep.Target -Count 1 -ErrorAction Stop | Select-Object -First 1;
        Write-Output ('Testing {0} ({1})... OK - {2}ms' -f $ep.Name, $ep.Target, $ping.ResponseTime);
    } catch {
        Write-Output ('Testing {0} ({1})... FAILED' -f $ep.Name, $ep.Target);
        $failed++;
    }
};
if ($failed -gt 0) { throw ('{0} of {1} endpoints did not respond.' -f $failed, $endpoints.Count) };
Write-Output 'Connectivity test complete.'",
            ConfirmText = null,
            Visible = true,
            Order = 3
        },

        // Windows (User-level)
        new()
        {
            Id = "wsreset",
            Name = "Reset Microsoft Store",
            Description = "Runs wsreset to clear Store cache.",
            Category = FixCategory.Windows,
            Command = "Start-Process \"$env:SystemRoot\\System32\\wsreset.exe\"",
            ConfirmText = "Microsoft Store cache will be reset. Continue?",
            Visible = true,
            Order = 1
        },
        new()
        {
            Id = "restart-explorer",
            Name = "Restart Explorer",
            Description = "Restarts Windows Explorer (taskbar, desktop).",
            Category = FixCategory.Windows,
            Command = UserProcessHelper + """
                Get-UserProcess explorer | Stop-Process -Force
                Start-Sleep -Seconds 2
                if (-not (Get-UserProcess explorer)) { Start-Process "$env:SystemRoot\explorer.exe" }
                Write-Output 'Explorer restarted.'
                """,
            ConfirmText = "Explorer will restart. The taskbar will disappear briefly and open folder windows will close. Continue?",
            Visible = true,
            Order = 2
        },
        new()
        {
            Id = "clear-temp-files",
            Name = "Clear temp files",
            Description = "Removes temporary files from user profile.",
            Category = FixCategory.Windows,
            Command = """
                $paths = @($env:TEMP, "$env:LOCALAPPDATA\Temp") | Where-Object { Test-Path $_ } | ForEach-Object { (Get-Item -LiteralPath $_).FullName.TrimEnd('\') } | Sort-Object -Unique
                $freed = 0; $removed = 0; $skipped = 0
                foreach ($p in $paths) {
                    Write-Output "Cleaning: $p"
                    # .net holds the extracted files of running single-file apps, including this one.
                    foreach ($file in Get-ChildItem -LiteralPath $p -Recurse -File -ErrorAction SilentlyContinue | Where-Object { -not $_.FullName.StartsWith("$p\.net\", 'OrdinalIgnoreCase') }) {
                        $size = $file.Length
                        try { Remove-Item -LiteralPath $file.FullName -Force; $freed += $size; $removed++ } catch { $skipped++ }
                    }
                    foreach ($dir in Get-ChildItem -LiteralPath $p -Recurse -Directory -ErrorAction SilentlyContinue | Sort-Object { $_.FullName.Length } -Descending) {
                        # Only empty folders can be removed this way.
                        try { [IO.Directory]::Delete($dir.FullName) } catch { }
                    }
                }
                Write-Output "Files removed: $removed"
                Write-Output "Files in use, left in place: $skipped"
                Write-Output ('Space freed: {0} MB' -f [math]::Round($freed / 1MB, 2))
                """,
            ConfirmText = "Temporary files will be deleted. Continue?",
            Visible = true,
            Order = 3
        },

        // Support
        new()
        {
            Id = "collect-logs",
            Name = "Collect basic logs",
            Description = "Gather networking, device, and Azure AD status to a zip on Desktop.",
            Category = FixCategory.Support,
            Command = CollectLogs,
            ConfirmText = null,
            Visible = true,
            Order = 1
        },
        new()
        {
            Id = "email-logs",
            Name = "Collect & email logs",
            Description = "Collects logs to Desktop, copies path, and opens email to support.",
            Category = FixCategory.Support,
            Command = CollectLogs + "\n" + """
                Start-Process ('mailto:' + {{SUPPORT_EMAIL}} + '?subject=InfoBox%20logs%20for%20' + $env:COMPUTERNAME + '&body=Please%20attach%20the%20zip%20file%20shown%20in%20Explorer%20(path%20copied%20to%20clipboard).')
                """,
            ConfirmText = "Collect logs and open email? You'll need to attach the file manually.",
            Visible = true,
            Order = 2
        },

        // Admin-level actions (requires administrator privileges).

        // Network (Admin)
        new()
        {
            Id = "flush-dns",
            Name = "Flush DNS cache",
            Description = "Clears the DNS resolver cache (requires admin).",
            Category = FixCategory.Network,
            Command = """
                Invoke-Tool "$env:SystemRoot\System32\ipconfig.exe" /flushdns
                Write-Output 'DNS cache flushed successfully.'
                """,
            ConfirmText = "DNS cache will be flushed. Continue?",
            RequiresAdmin = true,
            Visible = true,
            Order = 10
        },
        new()
        {
            Id = "reset-winsock",
            Name = "Reset Winsock",
            Description = "Resets Winsock catalog (may require restart).",
            Category = FixCategory.Network,
            Command = """
                Invoke-Tool "$env:SystemRoot\System32\netsh.exe" winsock reset
                Write-Output 'Winsock reset complete. Restart your computer to apply changes.'
                """,
            ConfirmText = "Winsock will be reset. A computer restart may be required. Continue?",
            RequiresAdmin = true,
            Visible = true,
            Order = 11
        },
        new()
        {
            Id = "reset-network-stack",
            Name = "Reset network stack",
            Description = "Full TCP/IP and Winsock reset (requires restart).",
            Category = FixCategory.Network,
            Command = """
                Write-Output 'Step 1: Winsock reset'
                Invoke-Tool "$env:SystemRoot\System32\netsh.exe" winsock reset
                Write-Output 'Step 2: TCP/IP reset'
                try {
                    Invoke-Tool "$env:SystemRoot\System32\netsh.exe" int ip reset
                } finally {
                    Write-Output 'You MUST restart your computer to apply the changes.'
                }
                """,
            ConfirmText = "Network stack will be reset. You MUST restart your computer after. Continue?",
            RequiresAdmin = true,
            Visible = true,
            Order = 12
        },

        // Printing (Admin)
        new()
        {
            Id = "restart-print-spooler",
            Name = "Restart Print Spooler",
            Description = "Restarts the Windows Print Spooler service.",
            Category = FixCategory.Printing,
            Command = "Write-Output 'Restarting Print Spooler service...'; Restart-Service -Name Spooler -Force; Write-Output 'Print Spooler restarted successfully.'",
            ConfirmText = "Print Spooler service will be restarted. Continue?",
            RequiresAdmin = true,
            Visible = true,
            Order = 1
        },
        new()
        {
            Id = "clear-print-queue",
            Name = "Clear print queue",
            Description = "Clears all stuck print jobs.",
            Category = FixCategory.Printing,
            Command = """
                try {
                    Write-Output 'Stopping Print Spooler...'
                    Stop-Service -Name Spooler -Force
                    Start-Sleep -Seconds 2
                    Write-Output 'Removing queued jobs...'
                    Remove-Item -Path "$env:SystemRoot\System32\spool\PRINTERS\*" -Force
                } finally {
                    Write-Output 'Starting Print Spooler...'
                    Start-Service -Name Spooler
                }
                Write-Output 'Print queue cleared successfully.'
                """,
            ConfirmText = "All print jobs will be deleted. Continue?",
            RequiresAdmin = true,
            Visible = true,
            Order = 2
        },

        // Windows (Admin)
        new()
        {
            Id = "sfc-scan",
            Name = "System file check",
            Description = "Runs SFC /scannow to repair system files.",
            Category = FixCategory.Windows,
            Command = "& \"$env:SystemRoot\\System32\\sfc.exe\" /scannow",
            ConfirmText = "This will scan and repair system files. It may take 10-30 minutes. Continue?",
            RequiresAdmin = true,
            Visible = true,
            Order = 10
        },
        new()
        {
            Id = "dism-repair",
            Name = "DISM repair",
            Description = "Repairs Windows image using DISM.",
            Category = FixCategory.Windows,
            Command = "& \"$env:SystemRoot\\System32\\Dism.exe\" /Online /Cleanup-Image /RestoreHealth",
            ConfirmText = "This will repair the Windows image. It may take 15-45 minutes. Continue?",
            RequiresAdmin = true,
            Visible = true,
            Order = 11
        },
        new()
        {
            Id = "check-windows-update",
            Name = "Check Windows Update",
            Description = "Opens Windows Update settings to check for updates.",
            Category = FixCategory.Windows,
            Command = "Start-Process 'ms-settings:windowsupdate-action'",
            ConfirmText = null,
            RequiresAdmin = false,
            Visible = true,
            Order = 12
        },
        new()
        {
            Id = "gpupdate",
            Name = "Refresh Group Policy (User)",
            Description = "Forces a user policy refresh (no elevation).",
            Category = FixCategory.Windows,
            Command = """
                Invoke-Tool "$env:SystemRoot\System32\gpupdate.exe" /target:user /force
                Write-Output 'Group Policy refresh complete.'
                """,
            ConfirmText = "User Group Policy will be refreshed. Continue?",
            RequiresAdmin = false,
            Visible = true,
            Order = 13
        },
        new()
        {
            Id = "gpupdate-admin",
            Name = "Refresh Group Policy (Computer)",
            Description = "Refreshes computer policies (typically requires admin).",
            Category = FixCategory.Windows,
            Command = """
                Invoke-Tool "$env:SystemRoot\System32\gpupdate.exe" /target:computer /force
                Write-Output 'Group Policy refresh complete.'
                """,
            ConfirmText = "Computer Group Policy will be refreshed (admin may be required). Continue?",
            RequiresAdmin = true,
            Visible = true,
            Order = 14
        }
    };

    public static IReadOnlyList<FixAction> BuildFixes(IReadOnlyList<FixAction> configured)
    {
        var overrides = configured
            .Where(f => !string.IsNullOrWhiteSpace(f.Id))
            .GroupBy(f => f.Id!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var merged = new List<FixAction>();

        foreach (var built in BuiltInFixes)
        {
            if (overrides.TryGetValue(built.Id!, out var ov))
            {
                var effective = built with
                {
                    Name = built.RequiresAdmin || string.IsNullOrWhiteSpace(ov.Name) ? built.Name : ov.Name,
                    Description = built.RequiresAdmin || string.IsNullOrWhiteSpace(ov.Description) ? built.Description : ov.Description,
                    ConfirmText = built.RequiresAdmin ? built.ConfirmText : ov.ConfirmText ?? built.ConfirmText,
                    Visible = ov.Visible,
                    Order = ov.Order != 0 ? ov.Order : built.Order,
                    Category = !built.RequiresAdmin && ov.Category != FixCategory.Custom ? ov.Category : built.Category,
                };
                if (effective.Visible && !string.IsNullOrWhiteSpace(effective.Command))
                {
                    merged.Add(effective);
                }
            }
            else if (built.Visible && !string.IsNullOrWhiteSpace(built.Command))
            {
                merged.Add(built);
            }
        }

        return merged
            .OrderBy(f => f.Category)
            .ThenBy(f => f.Order)
            .ThenBy(f => f.Name)
            .ToArray();
    }
}
