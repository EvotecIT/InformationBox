using System;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

namespace InformationBox.Services;

/// <summary>
/// Keeps one running copy per signed-in user and lets later starts open its window.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private readonly RegisteredWaitHandle _registration;

    /// <summary>Raised on a worker thread when another start asks for the window.</summary>
    internal event Action? ShowRequested;

    private SingleInstance(Mutex mutex, string name)
    {
        _mutex = mutex;
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Show");
        _registration = ThreadPool.RegisterWaitForSingleObject(
            _show, (_, _) => ShowRequested?.Invoke(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    // "Local" is the current session, so users on a shared server do not affect each other.
    private static string DefaultName => $@"Local\InformationBox.{WindowsIdentity.GetCurrent().User?.Value}";

    /// <summary>Returns <c>null</c> when another copy is already running.</summary>
    internal static SingleInstance? Acquire(string? name = null)
    {
        name ??= DefaultName;
        var mutex = new Mutex(false, name, out var created);
        if (created)
        {
            return new SingleInstance(mutex, name);
        }

        mutex.Dispose();
        return null;
    }

    /// <summary>Asks the running copy to show its window.</summary>
    internal static void ShowExisting(string? name = null)
    {
        if (EventWaitHandle.TryOpenExisting((name ?? DefaultName) + ".Show", out var show))
        {
            using (show)
            {
                // Windows only lets the program the user just started hand over the foreground.
                AllowSetForegroundWindow(-1);
                show.Set();
            }
        }
    }

    /// <summary>Lets Windows Installer close this copy during an upgrade and start the new one afterwards.</summary>
    internal static void RegisterForUpgradeRestart()
    {
        const int noCrash = 1, noHang = 2, noReboot = 8;
        _ = RegisterApplicationRestart("--minimized", noCrash | noHang | noReboot);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _registration.Unregister(null);
        _show.Dispose();
        _mutex.Dispose();
    }

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string commandLine, int flags);
}
