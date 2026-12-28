using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace DesktopWidgets;

/// <summary>The user's name and picture for the Start menu: a picture of their choice, or the one of their Windows account.</summary>
internal static class Avatar
{
    private static readonly string Own = Path.Combine(SettingsStore.Dir, "avatar.png");

    public static bool IsOwn => File.Exists(Own);

    public static ImageSource? Picture() => (IsOwn ? Load(Own) : null) ?? (AccountPicture() is { } file ? Load(file) : null);

    /// <summary>Keeps a copy, small enough to load at once; false when it isn't a picture.</summary>
    public static bool Choose(string file)
    {
        if (Load(file) is not { } picture)
            return false;
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            Directory.CreateDirectory(SettingsStore.Dir);
            using (var stream = File.Create(Own + ".new"))
                encoder.Save(stream);
            File.Move(Own + ".new", Own, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static void Reset()
    {
        try
        {
            File.Delete(Own);
        }
        catch (Exception)
        {
            // Stays as it is.
        }
    }

    public static string UserName()
    {
        if (NetUserGetInfo(null, Environment.UserName, 10, out var info) == 0)
        {
            var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(info, 3 * IntPtr.Size)); // USER_INFO_10.usri10_full_name
            NetApiBufferFree(info);
            if (!string.IsNullOrWhiteSpace(name))
                return name;
        }
        return Environment.UserName;
    }

    private static string? AccountPicture()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\{WindowsIdentity.GetCurrent().User}");
            return new[] { "Image448", "Image240", "Image192", "Image96" }.Select(n => key?.GetValue(n) as string).FirstOrDefault(File.Exists);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static BitmapSource? Load(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            var upright = frame.PixelWidth <= frame.PixelHeight;
            stream.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (Math.Min(frame.PixelWidth, frame.PixelHeight) > 320)
            {
                if (upright)
                    bitmap.DecodePixelWidth = 320;
                else
                    bitmap.DecodePixelHeight = 320;
            }
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetUserGetInfo(string? server, string user, int level, out IntPtr info);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
