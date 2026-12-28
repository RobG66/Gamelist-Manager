using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System;
using System.Diagnostics;

namespace Gamelist_Manager.Classes.Helpers;

internal static class SystemLogoLoader
{
    public static Bitmap? Load(string systemName, int? width = null, string? theme = null)
    {
        try
        {
            var folder = theme == null ? string.Empty : $"{theme}/";
            var uri = new Uri($"avares://Gamelist_Manager/Assets/Systems/{folder}{systemName}.png");
            if (!AssetLoader.Exists(uri)) return null;

            using var stream = AssetLoader.Open(uri);
            return width is int pixels ? Bitmap.DecodeToWidth(stream, pixels) : new Bitmap(stream);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not load system logo for {systemName}: {ex.Message}");
            return null;
        }
    }
}
