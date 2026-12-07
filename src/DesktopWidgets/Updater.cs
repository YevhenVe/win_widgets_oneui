using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// Updates from the GitHub releases: checks the latest release now and then, tells about a newer one in the
/// notification area, and on request downloads the zip for this build (with or without the bundled .NET runtime),
/// checks its SHA-256 against the one GitHub lists, swaps the files next to the exe and starts the new version.
/// A running exe can be renamed but not overwritten, so the old one is moved aside and deleted on the next start.
/// </summary>
public static class Updater
{
    private const string LatestUrl = "https://api.github.com/repos/YevhenVe/win_widgets_oneui/releases/latest";
    private const string ExeName = "DesktopWidgets.exe";
    private const string OldSuffix = ".old";
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(12);

#if SELF_CONTAINED
    private const bool SelfContained = true;
#else
    private const bool SelfContained = false;
#endif

    /// <summary>A newer release than this build.</summary>
    public sealed record Release(Version Version, string Notes, string AssetUrl, string? Sha256);

    private static readonly HttpClient Http = CreateClient();
    private static readonly DispatcherTimer Timer = new();

    /// <summary>The newer release found by the last check, shown at the top of the tray menu.</summary>
    public static Release? Available { get; private set; }

    /// <summary>True while a check, download or install runs.</summary>
    public static bool Busy { get; private set; }

    /// <summary>Dev aid: --update-feed=URL reads the release from that URL instead of GitHub.</summary>
    public static string? Feed { get; set; }

    public static Version Current => Version.TryParse(AboutWindow.Version, out var v) ? v : new Version(0, 0);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"PillsWidgets/{AboutWindow.Version}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>Removes the exe left behind by the last update and starts the periodic checks.</summary>
    public static void Start()
    {
        try
        {
            var old = ExePath + OldSuffix;
            if (File.Exists(old))
                File.Delete(old);
        }
        catch (Exception)
        {
            // Still in use or locked by an antivirus scan: try again next start.
        }

        Timer.Interval = FirstCheck;
        Timer.Tick += async (_, _) =>
        {
            Timer.Interval = CheckEvery;
            if (SettingsStore.Current.CheckUpdates)
                await CheckAsync(manual: false);
        };
        Timer.Start();
    }

    private static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, ExeName);

    /// <summary>Looks for a newer release. A manual check reports the result either way and offers to install; an automatic one only tells about a new version, once.</summary>
    public static async Task CheckAsync(bool manual)
    {
        if (Busy)
            return;
        Busy = true;
        try
        {
            Available = await FetchLatestAsync();
        }
        catch (Exception ex)
        {
            if (manual)
                Message(Strings.UpdateCheckError(ex.Message), MessageBoxImage.Warning);
            return;
        }
        finally
        {
            Busy = false;
        }

        if (Available is not { } release)
        {
            if (manual)
                Message(Strings.UpToDate(AboutWindow.Version), MessageBoxImage.Information);
            return;
        }

        if (manual)
        {
            await InstallAsync();
            return;
        }
        var shown = release.Version.ToString(3);
        if (SettingsStore.Current.NotifiedUpdate != shown)
        {
            SettingsStore.Current.NotifiedUpdate = shown;
            SettingsStore.Save();
            App.Instance.Tray?.Notify(Strings.UpdateAvailableTitle(shown), Strings.UpdateAvailableText);
        }
    }

    private static async Task<Release?> FetchLatestAsync()
    {
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(Feed ?? LatestUrl));
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean() ||
            root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean())
            return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version) || Normalize(version) <= Normalize(Current))
            return null;

        // DesktopWidgets-1.2.0-win-x64.zip bundles .NET; DesktopWidgets-1.2.0-win-x64-net10-runtime.zip needs it installed.
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || !name.Contains("-win-x64", StringComparison.OrdinalIgnoreCase))
                continue;
            if (name.Contains("-runtime", StringComparison.OrdinalIgnoreCase) == SelfContained)
                continue;
            var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null;
            var notes = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() ?? "" : "";
            return new Release(version, notes, asset.GetProperty("browser_download_url").GetString()!, sha);
        }
        return null; // a release without a zip for this build
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>Asks, then downloads and installs <see cref="Available"/> and restarts into it.</summary>
    public static async Task InstallAsync()
    {
        if (Busy || Available is not { } release)
            return;
        var version = release.Version.ToString(3);
        if (MessageBox.Show(Strings.InstallUpdatePrompt(version, Shorten(release.Notes, 900)), "PillsWidgets",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var folder = Path.GetDirectoryName(ExePath)!;
        if (!CanWrite(folder))
        {
            Message(Strings.UpdateNoAccess(folder), MessageBoxImage.Warning);
            OpenReleases();
            return;
        }

        Busy = true;
        App.Instance.Tray?.SetTip(Strings.UpdateDownloading(version));
        var work = Path.Combine(Path.GetTempPath(), "PillsWidgets-update");
        try
        {
            if (Directory.Exists(work))
                Directory.Delete(work, recursive: true);
            Directory.CreateDirectory(work);
            var zip = Path.Combine(work, "update.zip");
            await DownloadAsync(release, zip);
            var files = Path.Combine(work, "files");
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, files));
            if (!File.Exists(Path.Combine(files, ExeName)))
                throw new InvalidDataException(ExeName + " is missing in the update");

            Replace(files, folder);
            Process.Start(new ProcessStartInfo(Path.Combine(folder, ExeName)) { UseShellExecute = false, ArgumentList = { "--updated" }, WorkingDirectory = folder });
            App.Instance.Shutdown(); // the new copy waits for this one to let go of the single-instance lock
        }
        catch (Exception ex)
        {
            Busy = false;
            App.Instance.Tray?.SetTip(null);
            Message(Strings.UpdateError(ex.Message), MessageBoxImage.Warning);
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception)
            {
                // Temp files: Windows cleans them up eventually.
            }
        }
    }

    private static async Task DownloadAsync(Release release, string path)
    {
        using (var response = await Http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            await using var file = File.Create(path);
            await response.Content.CopyToAsync(file);
        }
        if (release.Sha256 is { } expected)
        {
            await using var file = File.OpenRead(path);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(file));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("the download is damaged (checksum mismatch)");
        }
    }

    /// <summary>
    /// Copies the new files over the old ones. The running exe is renamed first, which Windows allows; if anything
    /// fails the old exe is put back, so a failed update leaves a working program.
    /// </summary>
    internal static void Replace(string from, string to)
    {
        var exe = Path.Combine(to, ExeName);
        var old = exe + OldSuffix;
        if (File.Exists(old))
            File.Delete(old);
        File.Move(exe, old);
        try
        {
            foreach (var source in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(to, Path.GetRelativePath(from, source));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(source, target, overwrite: true);
            }
        }
        catch
        {
            try
            {
                if (File.Exists(exe))
                    File.Delete(exe);
                File.Move(old, exe);
            }
            catch (Exception)
            {
                // Nothing more to try; the old exe is still there as .old.
            }
            throw;
        }
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, ".update-probe");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string Shorten(string text, int max)
    {
        var lines = text.Replace("\r", "").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Length > 0);
        var joined = string.Join("\n", lines);
        return joined.Length <= max ? joined : joined[..max].TrimEnd() + "…";
    }

    public static void OpenReleases()
    {
        try
        {
            Process.Start(new ProcessStartInfo(AboutWindow.RepoUrl + "/releases/latest") { UseShellExecute = true });
        }
        catch (Exception)
        {
            // No browser: nothing to do.
        }
    }

    private static void Message(string text, MessageBoxImage icon) =>
        MessageBox.Show(text, "PillsWidgets", MessageBoxButton.OK, icon);
}
