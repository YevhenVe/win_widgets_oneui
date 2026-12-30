using System;
using System.Diagnostics;

namespace DesktopWidgets;

/// <summary>Opens pages of Windows, web addresses and programs, as a double click would.</summary>
internal static class Shell
{
    /// <summary>False when there is nothing to open it with, or the user declined.</summary>
    public static bool Open(string target, string arguments = "")
    {
        try
        {
            Process.Start(new ProcessStartInfo(target, arguments) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
