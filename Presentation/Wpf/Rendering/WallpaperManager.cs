using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace WindowScatter
{
    internal class WallpaperManager
    {
        private readonly Image backgroundImage;
        private readonly Window parentWindow;

        public WallpaperManager(Image backgroundImage, Window parentWindow)
        {
            this.backgroundImage = backgroundImage;
            this.parentWindow = parentWindow;
        }

        internal static BitmapSource? LoadWallpaper()
        {
            try
            {
                string? wallpaperPath = GetWallpaperPath();
                if (!string.IsNullOrEmpty(wallpaperPath) && File.Exists(wallpaperPath))
                {
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.UriSource = new Uri(wallpaperPath);
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                System.Security.SecurityException or FormatException or NotSupportedException or ArgumentException)
            { System.Diagnostics.Trace.TraceWarning($"Could not load the overview wallpaper: {error.Message}"); }
            return null;
        }

        internal void SetWallpaperBackground(BitmapSource? bitmap)
        {
            backgroundImage.Source = bitmap;
            if (bitmap is null) return;
            double width = parentWindow.Width, height = parentWindow.Height;
            double scale = Math.Max(width / bitmap.PixelWidth, height / bitmap.PixelHeight);
            backgroundImage.Width = bitmap.PixelWidth * scale;
            backgroundImage.Height = bitmap.PixelHeight * scale;
            backgroundImage.Stretch = Stretch.Fill;
            Canvas.SetLeft(backgroundImage, (width - backgroundImage.Width) / 2);
            Canvas.SetTop(backgroundImage, (height - backgroundImage.Height) / 2);
        }

        private static string? GetWallpaperPath()
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            if (key?.GetValue("WallPaper") is string path && File.Exists(path)) return path;
            string themes = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes");
            string transcoded = Path.Combine(themes, "TranscodedWallpaper");
            if (File.Exists(transcoded)) return transcoded;
            string cached = Path.Combine(themes, "CachedFiles");
            if (Directory.Exists(cached)) return Directory.EnumerateFiles(cached).FirstOrDefault();
            return null;
        }
    }
}
