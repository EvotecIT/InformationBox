using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Clipboard = System.Windows.Clipboard;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;

namespace InformationBox.Services;

/// <summary>
/// Copies short-lived codes without leaving them on the clipboard, in its history or in cloud sync.
/// </summary>
internal static class SecretClipboard
{
    internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    private static DispatcherTimer? _timer;
    private static string? _pending;

    /// <summary>Copies a code and removes it again after <see cref="Lifetime"/>.</summary>
    internal static void Copy(string code)
    {
        Clipboard.SetDataObject(CreateData(code), copy: true);
        _pending = code;
        _timer?.Stop();
        _timer = new DispatcherTimer { Interval = Lifetime };
        _timer.Tick += (_, _) => Clear();
        _timer.Start();
    }

    /// <summary>Clears the clipboard if it still holds the copied code.</summary>
    internal static void Clear()
    {
        _timer?.Stop();
        try
        {
            if (_pending is not null && Clipboard.ContainsText() && Clipboard.GetText() == _pending)
            {
                Clipboard.Clear();
            }

            _pending = null;
        }
        catch (ExternalException)
        {
            // Another program has the clipboard open; try again on the next tick.
            _timer?.Start();
        }
    }

    internal static DataObject CreateData(string code)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, code);
        foreach (var format in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
        {
            data.SetData(format, new MemoryStream(new byte[4]));
        }

        return data;
    }
}
