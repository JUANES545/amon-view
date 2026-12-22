using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace WindowScatter;

internal static class DesktopWallpaperImages
{
    private const uint ReparseOrOffline = 0x400 | 0x1000 | 0x40000 | 0x400000;
    private const int MaxFileSize = 8 * 1024 * 1024;

    internal static Dictionary<Guid, BitmapSource?> Read(Guid[] desktops, CancellationToken cancellation)
    {
        if (desktops.Length > AssignedWallpaperRefresh<BitmapSource>.MaxCards) throw new ArgumentOutOfRangeException(nameof(desktops));
        var images = new Dictionary<Guid, BitmapSource?>();
        var decoded = new Dictionary<string, BitmapSource?>(StringComparer.Ordinal);
        foreach (Guid id in desktops)
        {
            if (cancellation.IsCancellationRequested) break;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    $@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops\Desktops\{id:B}");
                if (key?.GetValue("Wallpaper", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path)
                { images[id] = null; continue; }
                if (!decoded.TryGetValue(path, out var image)) decoded[path] = image = TryRead(path);
                images[id] = image;
            }
            catch (IOException e) when (IsTransient(e))
            {
                System.Diagnostics.Trace.TraceInformation("An assigned wallpaper read was interrupted; retry is bounded.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or FormatException or System.Security.SecurityException or COMException)
            {
                // Paths are private, including paths in decoder errors.
                System.Diagnostics.Trace.TraceInformation($"An assigned desktop wallpaper was skipped ({e.GetType().Name}).");
                images[id] = null;
            }
        }
        return images;
    }

    internal static bool IsCandidatePath(string path)
    {
        if (path.Length is < 5 or > 259 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(2).Contains(':') || path.Contains('/') || path.Contains('\0') ||
            path[3..].Split('\\').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return false;
        return Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg";
    }

    private static BitmapSource? TryRead(string path)
    {
        if (!IsCandidatePath(path) || GetDriveTypeW(path[..3]) != 3) return null; // DRIVE_FIXED
        var device = new StringBuilder(512);
        if (QueryDosDeviceW(path[..2], device, device.Capacity) == 0 ||
            !device.ToString().StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase)) return null;
        var components = path[3..].Split('\\');
        if (components.Length > 16) return null;
        var directories = new List<SafeFileHandle>();
        try
        {
            // Hold each ordinary ancestor open without write/delete sharing until the file is read.
            string current = path[..3];
            for (int i = 0; i < components.Length - 1; i++)
            {
                current = Path.Combine(current, components[i]);
                var directory = Open(current, directory: true);
                directories.Add(directory);
                if (!IsPlain(directory, directory: true)) return null;
            }
            using var handle = Open(path, directory: false);
            if (!IsPlain(handle, directory: false)) return null;
            using var source = new FileStream(handle, FileAccess.Read, 4096, isAsync: false);
            long length = source.Length;
            if (length <= 0 || length > MaxFileSize) return null;
            var bytes = new byte[(int)length];
            source.ReadExactly(bytes);
            using var data = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(data, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
            if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder) || decoder.Frames.Count != 1) return null;
            var metadata = decoder.Frames[0];
            int width = metadata.PixelWidth, height = metadata.PixelHeight;
            if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || (long)width * height > 24_000_000) return null;
            using var decode = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = decode;
            if (width >= height) image.DecodePixelWidth = Math.Min(width, 288);
            else image.DecodePixelHeight = Math.Min(height, 288);
            image.EndInit();
            var scaled = new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0);
            if (scaled.PixelWidth is < 1 or > 288 || scaled.PixelHeight is < 1 or > 288) return null;
            int stride = scaled.PixelWidth * 4;
            var pixels = new byte[stride * scaled.PixelHeight];
            scaled.CopyPixels(pixels, stride, 0);
            var thumbnail = BitmapSource.Create(scaled.PixelWidth, scaled.PixelHeight, 96, 96,
                PixelFormats.Pbgra32, null, pixels, stride);
            thumbnail.Freeze();
            return thumbnail;
        }
        finally
        {
            foreach (var directory in directories) directory.Dispose();
        }
    }

    internal static bool IsTransient(IOException error) => error is EndOfStreamException ||
        error.HResult == unchecked((int)0x80131620) || // COR_E_IO, including interrupted registry reads
        ((uint)error.HResult >> 16 == 0x8007 && TransientWin32(error.HResult & 0xffff));

    private static bool TransientWin32(int code) => code is 21 or 32 or 33 or 121 or 1237; // not ready, sharing/lock, timeout, retry

    private static SafeFileHandle Open(string path, bool directory)
    {
        var handle = CreateFileW(path, directory ? 0x80u : 0x80000000u, 1, IntPtr.Zero, 3,
            0x00200000 | 0x00100000 | (directory ? 0x02000000u : 0u), IntPtr.Zero);
        int code = Marshal.GetLastWin32Error();
        if (handle.IsInvalid && TransientWin32(code))
        {
            handle.Dispose();
            throw new IOException("An assigned wallpaper handle was temporarily unavailable.", unchecked((int)0x80070000) | code);
        }
        return handle;
    }

    private static bool IsPlain(SafeFileHandle handle, bool directory)
    {
        if (handle.IsInvalid || GetFileType(handle) != 1) return false;
        if (!GetFileInformationByHandleEx(handle, 9, out var info, 8))
        {
            int code = Marshal.GetLastWin32Error();
            if (TransientWin32(code))
                throw new IOException("Wallpaper attributes were temporarily unavailable.", unchecked((int)0x80070000) | code);
            return false;
        }
        return (info.Attributes & ReparseOrOffline) == 0 && ((info.Attributes & 0x10) != 0) == directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag { public uint Attributes, Tag; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint QueryDosDeviceW(string name, StringBuilder path, int capacity);
    [DllImport("kernel32.dll")]
    private static extern uint GetFileType(SafeFileHandle handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int kind, out AttributeTag info, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint mode, uint flags, IntPtr template);
}
