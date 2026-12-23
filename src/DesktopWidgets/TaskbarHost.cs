using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DesktopWidgets;

/// <summary>
/// The widgets' side of the demo taskbar: runs it as a second process of the same exe, so a fault there can't
/// take the widgets down. Settings go to it as JSON lines on its standard input; when that closes, because the
/// demo was switched off or this process ended in any way, the taskbar closes too.
/// </summary>
internal static class TaskbarHost
{
    public const string Argument = "--taskbar";

    private static readonly object Gate = new();
    private static Process? _process;
    private static string? _pending;
    private static bool _writing;

    static TaskbarHost() => SettingsStore.Saved += Send;

    public static void Start()
    {
        if (_process is not null)
            return;
        try
        {
            var process = new Process
            {
                StartInfo = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    ArgumentList = { Argument },
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    StandardInputEncoding = new UTF8Encoding(false),
                },
                EnableRaisingEvents = true,
            };
            process.Exited += (_, _) => App.Instance.Dispatcher.InvokeAsync(() =>
            {
                if (_process != process)
                    return; // stopped from here
                // Closed from its own menu, or crashed: leave it off rather than start it again and again.
                _process = null;
                WindowsTaskbar.Restore(); // it could not do so itself if it was killed
                SettingsStore.Current.TaskbarDemo = false;
                SettingsStore.Save();
            });
            process.Start();
            _process = process;
            Send(SettingsStore.ToLine());
        }
        catch (Exception)
        {
            _process = null;
            SettingsStore.Current.TaskbarDemo = false;
        }
    }

    /// <summary>Closes the taskbar and waits a moment for it, as an update replaces the exe it runs from.</summary>
    public static void Stop()
    {
        var process = _process;
        _process = null;
        if (process is null)
            return;
        try
        {
            // Closing can block behind a write if the other side hangs, so not on this thread.
            Task.Run(() => process.StandardInput.Close());
            if (!process.WaitForExit(2000))
                process.Kill();
        }
        catch (Exception)
        {
            // Already gone.
        }
        WindowsTaskbar.Restore();
    }

    /// <summary>Sends the newest settings from a background thread, skipping ones a slider has already replaced.</summary>
    private static void Send(string line)
    {
        lock (Gate)
        {
            if (_process is null)
                return;
            _pending = line;
            if (_writing)
                return;
            _writing = true;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            while (true)
            {
                string next;
                lock (Gate)
                {
                    if (_pending is null)
                    {
                        _writing = false;
                        return;
                    }
                    (next, _pending) = (_pending, null);
                }
                try
                {
                    var input = _process?.StandardInput;
                    input?.WriteLine(next);
                    input?.Flush();
                }
                catch (Exception)
                {
                    // The taskbar is closing; Exited deals with it.
                }
            }
        });
    }
}
