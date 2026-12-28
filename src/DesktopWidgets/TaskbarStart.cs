using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace DesktopWidgets;

/// <summary>A right click on Start: what Windows has in the menu of its own Start button, in a panel like the others.</summary>
internal sealed partial class TaskbarWindow
{
    private StartPanel? _startPanel;

    private void ToggleStartPanel()
    {
        if (_startPanel is not null)
        {
            _startPanel.Dismiss();
            return;
        }
        ClosePreview();
        _startPanel = new StartPanel(this);
        _startPanel.Closed += (_, _) =>
        {
            _startPanel = null;
            MemoryTrim.Schedule();
        };
        _startPanel.Show();
        if (!_startPanel.Activate())
            Native.SetForegroundWindow(new WindowInteropHelper(_startPanel).Handle);
    }

    private sealed class StartPanel : CardWindow
    {
        private readonly StackPanel _power = new() { Visibility = Visibility.Collapsed };
        private readonly TextBlock _arrow = new() { Text = "\uE70D", FontFamily = Glyphs, FontSize = 10, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(0.5, 0.5) };

        public StartPanel(TaskbarWindow owner) : base(owner, () => owner.ScreenRect(owner._start), 1)
        {
            Title = "Start menu tools";
            FontFamily = owner.FontFamily;
            BodyPadding = new Thickness(8);
            var list = new StackPanel { MinWidth = 230 };
            void Add(string text, Action run) => list.Children.Add(Entry(text, run));

            Add(Strings.StartApps, () => Run("ms-settings:appsfeatures"));
            var mobility = Path.Combine(Environment.SystemDirectory, "mblctr.exe");
            if (owner._charge is not null && File.Exists(mobility)) // Windows has it on laptops only
                Add(Strings.StartMobility, () => Run(mobility));
            Add(Strings.StartPower, () => Run("ms-settings:powersleep"));
            Add(Strings.StartEvents, () => Run("eventvwr.msc"));
            Add(Strings.StartSystem, () => Run("ms-settings:about"));
            Add(Strings.StartDevices, () => Run("devmgmt.msc"));
            Add(Strings.StartNetwork, () => Run("ms-settings:network-status"));
            Add(Strings.StartDisks, () => Run("diskmgmt.msc"));
            Add(Strings.StartComputer, () => Run("compmgmt.msc"));
            Add(Strings.StartTerminal, () => Terminal(false));
            Add(Strings.StartTerminalAdmin, () => Terminal(true));
            list.Children.Add(CardLine());
            Add(Strings.TaskManager, OpenTaskManager);
            Add(Strings.StartSettings, () => Run("ms-settings:"));
            Add(Strings.StartExplorer, () => Run("explorer.exe"));
            Add(Strings.TaskbarSearch, () => Keys(VK_LWIN, 'S'));
            Add(Strings.StartRun, () => Keys(VK_LWIN, 'R'));
            list.Children.Add(CardLine());

            var head = new DockPanel { Margin = new Thickness(10, 0, 10, 0), Children = { _arrow, Label(Strings.StartShutDown) } };
            DockPanel.SetDock(_arrow, Dock.Right);
            var turn = new RotateTransform();
            _arrow.RenderTransform = turn;
            var open = CardButton(head, () => Unfold(_power, share => turn.Angle = 180 * share));
            open.Height = RowHeight;
            list.Children.Add(open);
            list.Children.Add(_power);
            foreach (var (text, run) in PowerItems())
                _power.Children.Add(Entry(text, run, 26));
            Add(Strings.StartDesktop, () => Keys(VK_LWIN, 'D'));
            Spare = _power.Children.Count * RowHeight;
            Body = list;
        }

        /// <summary>What this PC can do to end or pause its work.</summary>
        internal static IEnumerable<(string Text, Action Run)> PowerItems(bool lockToo = false)
        {
            var (sleep, hibernate) = Power.Allowed();
            if (lockToo)
                yield return (Strings.PowerLock, () => LockWorkStation());
            yield return (Strings.PowerSignOut, () => Run("shutdown.exe", "/l"));
            if (sleep)
                yield return (Strings.PowerSleep, () => Power.Suspend(false));
            if (hibernate)
                yield return (Strings.PowerHibernate, () => Power.Suspend(true));
            yield return (Strings.PowerShutDown, () => Run("shutdown.exe", "/s /hybrid /t 0"));
            yield return (Strings.PowerRestart, () => Run("shutdown.exe", "/r /t 0"));
        }

        [DllImport("user32.dll")]
        private static extern bool LockWorkStation();

        private const double RowHeight = 30;

        private static TextBlock Label(string text) => new() { Text = text, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };

        /// <summary>A line that closes the panel and then does its thing.</summary>
        private Border Entry(string text, Action run, double indent = 10)
        {
            var label = Label(text);
            label.Margin = new Thickness(indent, 0, 10, 0);
            var entry = CardButton(label, () =>
            {
                Dismiss();
                run();
            });
            entry.Height = RowHeight;
            return entry;
        }

        private static bool Run(string file, string arguments = "", bool admin = false)
        {
            try
            {
                Process.Start(new ProcessStartInfo(file, arguments)
                {
                    UseShellExecute = true,
                    CreateNoWindow = true,
                    WindowStyle = file == "shutdown.exe" ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
                    WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Verb = admin ? "runas" : "",
                })?.Dispose();
                return true;
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                return e.NativeErrorCode == 1223; // declined by the user: nothing else to try
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static void Terminal(bool admin)
        {
            if (!Run("wt.exe", "", admin))
                Run("powershell.exe", "", admin);
        }
    }

    /// <summary>Sleep and hibernation.</summary>
    private static class Power
    {
        public static (bool Sleep, bool Hibernate) Allowed()
        {
            var can = new byte[76]; // SYSTEM_POWER_CAPABILITIES
            if (!GetPwrCapabilities(can))
                return (true, false);
            return (can[3] != 0 || can[4] != 0 || can[5] != 0 || can[StandbyWhileOn] != 0, IsPwrHibernateAllowed());
        }

        private const int StandbyWhileOn = 18; // AoAc: modern standby

        public static void Suspend(bool hibernate)
        {
            EnablePrivilege();
            if (!SetSuspendState(hibernate, false, false) && !hibernate)
                PostMessage(new IntPtr(0xFFFF), 0x0112, new IntPtr(0xF170), new IntPtr(2)); // screens off, which is where modern standby starts
        }

        /// <summary>Windows only lets a program do this that has asked for the right to it.</summary>
        private static void EnablePrivilege()
        {
            if (!OpenProcessToken(new IntPtr(-1), 0x28, out var token)) // TOKEN_ADJUST_PRIVILEGES, TOKEN_QUERY
                return;
            var right = new Privilege { Count = 1, Attributes = 2 }; // SE_PRIVILEGE_ENABLED
            if (LookupPrivilegeValue(null, "SeShutdownPrivilege", out right.Id))
                AdjustTokenPrivileges(token, false, ref right, 0, IntPtr.Zero, IntPtr.Zero);
            CloseHandle(token);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct Privilege
        {
            public int Count;
            public long Id;
            public int Attributes;
        }

        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool GetPwrCapabilities([Out] byte[] capabilities);

        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool IsPwrHibernateAllowed();

        [DllImport("powrprof.dll")]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool noWake);

        [DllImport("advapi32.dll")]
        private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "LookupPrivilegeValueW")]
        private static extern bool LookupPrivilegeValue(string? system, string name, out long id);

        [DllImport("advapi32.dll")]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool none, ref Privilege state, int length, IntPtr before, IntPtr size);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
