using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DesktopWidgets;

/// <summary>
/// The phone as Phone Link shows it beside Windows' own Start: Phone Link writes that as an Adaptive Card to a file,
/// again whenever something changes. This takes out what the dock's Start menu shows, by the kind of element rather
/// than by its texts, which are in the user's language.
/// </summary>
internal sealed class PhoneCard
{
    public static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"Packages\Microsoft.YourPhone_8wekyb3d8bbwe\LocalState\StartMenu\StartMenuCompanion.json");

    /// <summary>A line: a picture, one or two texts, and what a click opens.</summary>
    public sealed record Row(ImageSource? Picture, bool Large, string Title, string? Detail, string? Link);

    public ImageSource? Wallpaper { get; private set; }
    public string? Name { get; private set; }
    public string? Link { get; private set; } // for a click on the phone itself
    public List<(ImageSource? Picture, string? Text, string? Tip)> Status { get; } = new();
    public List<object> Lines { get; } = new(); // Row, or a string for a heading
    public List<(string Title, string Link)> More { get; } = new();

    /// <summary>Null when there is no Phone Link, no phone, or the file can't be read just now.</summary>
    public static PhoneCard? Read() => Source();

    /// <summary>Replaced in tests.</summary>
    internal static Func<PhoneCard?> Source = ReadFile;

    private static PhoneCard? ReadFile()
    {
        try
        {
            using var stream = new FileStream(File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Parse(stream);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static PhoneCard? Parse(Stream json)
    {
        using var document = JsonDocument.Parse(json);
        var card = new PhoneCard();
        if (document.RootElement.TryGetProperty("body", out var body))
            card.Walk(body);
        foreach (var name in new[] { "companionActions", "actions" })
        {
            if (document.RootElement.TryGetProperty(name, out var actions))
                card.Walk(actions);
        }
        return card.Name is null && card.Lines.Count == 0 ? null : card;
    }

    private void Walk(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
                Walk(child);
            return;
        }
        if (element.ValueKind != JsonValueKind.Object || element.TryGetProperty("isVisible", out var visible) && visible.ValueKind == JsonValueKind.False)
            return;
        var type = String(element, "type");
        var link = element.TryGetProperty("selectAction", out var action) ? LinkOf(action) : null;
        if (link is null && action.ValueKind == JsonValueKind.Object && Name is not null)
            return; // leads somewhere else
        switch (type)
        {
            case "ImageSet" when Wallpaper is null && Name is null:
                Wallpaper = Descend(element).Where(e => String(e, "type") == "Image").Select(Picture).FirstOrDefault();
                Link ??= link;
                return;
            case "TextBlock" when String(element, "text") is { Length: > 0 } text:
                if (Name is null)
                    Name = text;
                else
                    Lines.Add(text);
                return;
            case "Action.OpenUrl":
                if (LinkOf(element) is { } url && String(element, "title") is { Length: > 0 } title)
                    More.Add((title, url));
                return;
            case "ColumnSet" or "Container" when Name is not null && (link is not null || Lines.Count == 0 && Status.Count == 0 && Actions(element) == 0 && Descend(element).Any(e => String(e, "type") == "Image")):
                var parts = Descend(element).ToList();
                var pictures = parts.Where(e => String(e, "type") == "Image").ToList();
                var texts = parts.Where(e => String(e, "type") == "TextBlock").Select(e => String(e, "text")).OfType<string>().Where(t => t.Length > 0).ToList();
                if (link is null)
                {
                    foreach (var part in parts)
                    {
                        if (String(part, "type") == "Image")
                            Status.Add((Picture(part), null, String(part, "tooltip") ?? String(part, "altText")));
                        else if (String(part, "type") == "TextBlock" && String(part, "text") is { Length: > 0 } state)
                            Status.Add((null, state, null));
                    }
                    return;
                }
                if (texts.Count > 0)
                    Lines.Add(new Row(pictures.Select(Picture).FirstOrDefault(), pictures.Select(p => Pixels(String(p, "width"))).FirstOrDefault() >= 28, texts[0], texts.Count > 1 ? string.Join(" ", texts.Skip(1)) : null, link));
                return;
        }
        foreach (var property in element.EnumerateObject())
        {
            if (property.Name == "selectAction")
                Link ??= Name is null ? link : null;
            else if (property.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)
                Walk(property.Value);
        }
    }

    private static int Actions(JsonElement element) => Descend(element).Count(e => String(e, "type")?.StartsWith("Action.") == true);

    /// <summary>The element and everything in it, in order.</summary>
    private static IEnumerable<JsonElement> Descend(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
            yield return element;
        var children = element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().Select(p => p.Value),
            JsonValueKind.Array => element.EnumerateArray().AsEnumerable(),
            _ => Enumerable.Empty<JsonElement>(),
        };
        foreach (var child in children)
        foreach (var inner in Descend(child))
            yield return inner;
    }

    /// <summary>Only into Phone Link: the file could have been written by another program.</summary>
    private static string? LinkOf(JsonElement action) =>
        String(action, "url") is { } url && url.StartsWith("ms-phone:", StringComparison.OrdinalIgnoreCase) ? url : null;

    private static string? String(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int Pixels(string? size) => int.TryParse(size?.Replace("px", ""), out var value) ? value : 0;

    private static ImageSource? Picture(JsonElement image)
    {
        if (String(image, "url") is not { } url || !url.StartsWith("data:image/") || url.IndexOf(";base64,") is not (> 0 and var at))
            return null;
        try
        {
            using var data = new MemoryStream(Convert.FromBase64String(url[(at + 8)..]));
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = data;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The phone's background, enlarged: BGR32, and where its file is. Without pixels it is still being made.</summary>
    private sealed record Large(string File, int Width, int Height)
    {
        public byte[]? Pixels;
        public Action? Ready;
    }

    private const double NetworkShare = 0.4;

    private static Large? _large;

    /// <summary>
    /// The background at exactly that size in screen pixels, so that nothing is left to be scaled as it is drawn, which
    /// makes steps in it. Phone Link gives it only 60 pixels wide: it is enlarged once and kept in a file until the phone
    /// has another one. Until that is done the small one is shown, and then becomes clear by itself.
    /// </summary>
    public ImageSource? Background(int width, int height)
    {
        if (Wallpaper is not BitmapSource small)
            return Wallpaper;
        int w = small.PixelWidth, h = small.PixelHeight;
        var pixels = PixelsOf(small);
        var shown = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
        void Show(byte[] from, int fromWidth, int fromHeight)
        {
            var result = Enlarger.Fit(from, fromWidth, fromHeight, width, height);
            if (from != pixels)
            {
                // The network makes the edges clear but invents hard shadows in faces, so most of it stays as it was sent.
                var sent = Enlarger.Fit(pixels, w, h, width, height);
                for (var i = 0; i < result.Length; i++)
                    result[i] = (byte)(sent[i] + (result[i] - sent[i]) * NetworkShare);
            }
            shown.WritePixels(new Int32Rect(0, 0, width, height), result, width * 4, 0);
        }
        if (w * h > 20000) // large enough as it is
        {
            Show(pixels, w, h);
            return shown;
        }

        const int times = Enlarger.Times;
        var file = Path.Combine(SettingsStore.Dir, $"phone-{Convert.ToHexString(SHA256.HashData(pixels))[..16]}.png");
        if (_large?.File != file)
        {
            var made = _large = new Large(file, w * times, h * times);
            if (Kept(file) is { } kept && (kept.PixelWidth, kept.PixelHeight) == (made.Width, made.Height))
                made.Pixels = PixelsOf(kept);
            else
                Make(made, pixels, w, h);
        }
        var large = _large;
        if (large.Pixels is { } ready)
            Show(ready, large.Width, large.Height);
        else
        {
            Show(pixels, w, h);
            large.Ready += () => Show(large.Pixels!, large.Width, large.Height);
        }
        return shown;
    }

    private static void Make(Large large, byte[] small, int w, int h)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        new Thread(() =>
        {
            try
            {
                var result = Enlarger.Enlarge(small, w, h);
                Keep(BitmapSource.Create(large.Width, large.Height, 96, 96, PixelFormats.Bgr32, null, result, large.Width * 4), large.File);
                dispatcher.InvokeAsync(() =>
                {
                    large.Pixels = result;
                    large.Ready?.Invoke();
                    large.Ready = null;
                }, DispatcherPriority.Background);
            }
            catch (Exception)
            {
                // The small one stays.
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Phone background" }.Start();
    }

    private static byte[] PixelsOf(BitmapSource picture)
    {
        var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
        new FormatConvertedBitmap(picture, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, picture.PixelWidth * 4, 0);
        return pixels;
    }

    private static BitmapSource? Kept(string file)
    {
        try
        {
            if (!System.IO.File.Exists(file))
                return null;
            using var stream = System.IO.File.OpenRead(file);
            var picture = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            picture.Freeze();
            return picture;
        }
        catch (Exception)
        {
            return null; // made anew
        }
    }

    /// <summary>Saves it, and deletes the one of the background before.</summary>
    private static void Keep(BitmapSource picture, string file)
    {
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using (var stream = System.IO.File.Create(file + ".new"))
                encoder.Save(stream);
            System.IO.File.Move(file + ".new", file, overwrite: true);
            foreach (var old in Directory.GetFiles(SettingsStore.Dir, "phone-*.png"))
            {
                if (!string.Equals(old, file, StringComparison.OrdinalIgnoreCase))
                    System.IO.File.Delete(old);
            }
        }
        catch (Exception)
        {
            // Made again at the next start.
        }
    }

    /// <summary>A one-colour symbol, which then takes the colour of the text around it: Phone Link draws them for its own background.</summary>
    public static bool IsSymbol(ImageSource? picture)
    {
        if (picture is not BitmapSource source)
            return false;
        var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        var clear = false;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            clear |= pixels[i + 3] == 0;
            if (pixels[i + 3] > 60 && Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) - Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) > 40)
                return false;
        }
        return clear;
    }
}
