using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using InformationBox.Config;
using InformationBox.Config.Fixes;
using InformationBox.Services;
using InformationBox.UI.ViewModels;
using Xunit;

namespace InformationBox.Tests;

public sealed class FixSafetyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("InformationBox-fixes-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static FixAction Fix(string id) =>
        FixRegistry.BuildFixes(Array.Empty<FixAction>()).Single(f => f.Id == id);

    // Runs a real built-in script against a throwaway profile. Nothing outside it can be started, stopped or closed.
    private Task<CommandResult> RunIsolatedAsync(string id, string runningProcess = "")
    {
        var root = PowerShellLiteral.Quote(_root);
        var stubs = $$"""
            $env:LOCALAPPDATA = {{root}}
            $env:TEMP = Join-Path {{root}} 'Temp'
            $fakeName = '{{runningProcess}}'
            function Start-Sleep { }
            function Start-Process { Write-Output "STARTED $args" }
            function Stop-Process { Write-Output 'KILLED' }
            function Get-Process {
                [CmdletBinding()] param($Id, [string[]]$Name)
                if ($Id) { return Microsoft.PowerShell.Management\Get-Process -Id $Id }
                if ($fakeName -and $Name -contains $fakeName) {
                    $fake = [pscustomobject]@{ ProcessName = $fakeName; SessionId = (Microsoft.PowerShell.Management\Get-Process -Id $PID).SessionId }
                    $fake | Add-Member -MemberType ScriptMethod -Name CloseMainWindow -Value { $true } -PassThru
                }
            }

            """;
        return CommandRunner.RunAsync(stubs + Fix(id).Command);
    }

    private string CreateFile(params string[] parts)
    {
        var path = Path.Combine(parts.Prepend(_root).ToArray());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "content");
        return path;
    }

    [Theory]
    [InlineData("Get-Item 'Z:\\missing-item'; Write-Output 'done'", 1)]
    [InlineData("Invoke-Tool \"$env:SystemRoot\\System32\\cmd.exe\" /c 'exit 5'; Write-Output 'done'", 1)]
    [InlineData("& \"$env:SystemRoot\\System32\\cmd.exe\" /c 'exit 5'", 5)]
    public async Task FailedStep_IsNotReportedAsSuccess(string command, int exitCode)
    {
        var result = await CommandRunner.RunAsync(command);

        Assert.False(result.Success);
        Assert.Equal(exitCode, result.ExitCode);
        Assert.DoesNotContain("done", result.Output);
        Assert.DoesNotContain("CLIXML", result.Error);
        if (exitCode == 1) Assert.NotEmpty(result.Error);
    }

    [Fact]
    public async Task Output_KeepsNonAsciiCharacters()
    {
        var result = await CommandRunner.RunAsync("Write-Output 'zażółć gęślą'; throw 'błąd'");

        Assert.Equal("zażółć gęślą", result.Output);
        Assert.Equal("błąd", result.Error);
    }

    [Fact]
    public async Task AllBuiltInScripts_ParseInWindowsPowerShell()
    {
        var scripts = FixRegistry.BuildFixes(Array.Empty<FixAction>())
            .Select(f => (f.Id, Script: FixCommandTemplate.Expand(f.Command, new Branding())))
            .ToArray();
        for (var i = 0; i < scripts.Length; i++)
            File.WriteAllText(Path.Combine(_root, scripts[i].Id + ".ps1"), scripts[i].Script, new UTF8Encoding(true));

        var result = await CommandRunner.RunAsync($$"""
            Get-ChildItem {{PowerShellLiteral.Quote(_root)}} -Filter *.ps1 | ForEach-Object {
                $errors = $null
                [void][System.Management.Automation.Language.Parser]::ParseFile($_.FullName, [ref]$null, [ref]$errors)
                foreach ($e in $errors) { Write-Output "$($_.Name): $($e.Message)" }
            }
            """);

        Assert.True(result.Success, result.Error);
        Assert.Empty(result.Output);
    }

    [Fact]
    public async Task ClearOfficeCache_KeepsDraftsAndPendingUploads()
    {
        var draft = CreateFile("Microsoft", "Office", "UnsavedFiles", "draft.asd");
        CreateFile("Microsoft", "Office", "16.0", "OfficeFileCache", "pending.fsd");

        var result = await RunIsolatedAsync("clear-office-cache");

        Assert.True(result.Success, result.Error);
        Assert.True(File.Exists(draft));
        var office = Path.Combine(_root, "Microsoft", "Office", "16.0");
        Assert.False(Directory.Exists(Path.Combine(office, "OfficeFileCache")));
        var backup = Assert.Single(Directory.GetDirectories(office));
        Assert.True(File.Exists(Path.Combine(backup, "pending.fsd")));
    }

    [Fact]
    public async Task ClearOfficeCache_WithOfficeOpen_ChangesNothing()
    {
        var pending = CreateFile("Microsoft", "Office", "16.0", "OfficeFileCache", "pending.fsd");

        var result = await RunIsolatedAsync("clear-office-cache", runningProcess: "winword");

        Assert.False(result.Success);
        Assert.Contains("winword", result.Error);
        Assert.True(File.Exists(pending));
    }

    [Theory]
    [InlineData("restart-outlook")]
    [InlineData("clear-outlook-cache")]
    public async Task OutlookThatStaysOpen_IsNeverForceClosed(string id)
    {
        var cached = CreateFile("Microsoft", "Outlook", "RoamCache", "Stream_Autocomplete.dat");

        var result = await RunIsolatedAsync(id, runningProcess: "outlook");

        Assert.False(result.Success);
        Assert.Contains("Outlook is still open", result.Error);
        Assert.DoesNotContain("KILLED", result.Output);
        Assert.DoesNotContain("STARTED", result.Output);
        Assert.True(File.Exists(cached));
    }

    [Fact]
    public async Task ClearTempFiles_ReportsOnlyWhatWasRemoved()
    {
        var removable = CreateFile("Temp", "old", "a.tmp");
        var extractedApp = CreateFile("Temp", ".net", "App", "native.dll");
        var locked = CreateFile("Temp", "locked.tmp");
        CommandResult result;
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = await RunIsolatedAsync("clear-temp-files");
        }

        Assert.True(result.Success, result.Error);
        Assert.False(File.Exists(removable));
        Assert.False(Directory.Exists(Path.GetDirectoryName(removable)));
        Assert.True(File.Exists(locked));
        Assert.True(File.Exists(extractedApp));
        Assert.Contains("Files removed: 1", result.Output);
        Assert.Contains("left in place: 1", result.Output);
    }

    [Theory]
    [InlineData("flush-dns", false, false, false)]
    [InlineData("reset-vpn-adapter", false, false, false)]
    [InlineData("flush-dns", true, false, true)]
    [InlineData("flush-dns", false, true, true)]
    [InlineData("restart-outlook", false, false, true)]
    public void AdminFix_RunsOnlyWhenRightsAreAvailable(string id, bool allowElevation, bool processElevated, bool canRun)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            try
            {
                var settings = UserSettings.Load(Path.Combine(_root, "settings.json"));
                settings.OtpVaultPath = Path.Combine(_root, "vault.authimo");
                var config = new AppConfig { Security = new SecurityOptions { AllowElevation = allowElevation } };
                using var vm = new MainViewModel(config, "test", settings, processElevated);

                vm.SelectedFix = vm.Fixes.Single(f => f.Id == id);

                Assert.Equal(canRun, vm.CanRunFix);
                Assert.Equal(canRun, vm.ToggleFixCommand.CanExecute(null));
                Assert.Equal(canRun, vm.RunSelectedFixCommand.CanExecute(null));
                Assert.Equal(!canRun, vm.SelectedFixAdminText.Contains("Contact IT support"));
            }
            catch (Exception ex) { error = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        Assert.Null(error);
    }
}
