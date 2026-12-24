using System.IO;
using System.Text.Json;
using System.Text.Encodings.Web;
#if RUST_HYBRID_UI
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
#endif

namespace WindowScatter
{
    internal sealed class JsonSettingsStore
    {
#if RUST_HYBRID_UI
        private readonly string localAppData;
        private readonly bool readOnly;
        internal JsonSettingsStore(string localAppData, bool readOnly = false) =>
            (this.localAppData, this.readOnly) = (localAppData, readOnly);
#if AMON_PRODUCTION
        internal static JsonSettingsStore ForCurrentUser() => new(LocalAppData(), AdministratorSession.Elevated);
#else
        internal static JsonSettingsStore ForCurrentUser() => new(LocalAppData());
#endif

        [DllImport(RustOverviewLibrary.Name, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint amon_preferences_open(string directory, int length, out SafeFileHandle handle, out int seed);
        [DllImport(RustOverviewLibrary.Name, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint amon_preferences_write(string directory, int length, byte[] bytes, int size, int overwrite);

        internal AppSettings Load()
        {
            uint error = amon_preferences_open(localAppData, localAppData.Length, out var file, out int seed);
            AppSettings settings;
            using (file)
            {
                if (error != 0) throw new IOException($"Could not open Amon View preferences (Windows error {error}).");
                if (readOnly && seed != 0)
                {
                    if (file.IsInvalid) return new AppSettings();
                    throw new IOException("Open Amon View normally to import your previous settings first.");
                }
                if (file.IsInvalid) settings = new AppSettings();
                else
                {
                    using var stream = new FileStream(file, FileAccess.Read);
                    using var reader = new StreamReader(stream);
                    settings = Parse(reader.ReadToEnd(), "Amon View profile");
#if AMON_PRODUCTION
                    // Only a seeded file is a preview import. A missing file means a new profile.
                    if (seed != 0)
                    {
                        settings.RunOnStartup = false;
                        settings.InstallUpdatesAutomatically = false;
                        settings.InteractiveDesktopIcons = false;
                        settings.ShowOtherDesktopPreviews = false;
                    }
#endif
                }
            }
            if (seed != 0) Write(settings, overwrite: false);
            return settings;
        }
#else
        private readonly string path, legacyPath;

        internal JsonSettingsStore(string path, string legacyPath)
        {
            this.path = path;
            this.legacyPath = legacyPath;
        }

        internal static JsonSettingsStore ForCurrentUser() => new(Path.Combine(LocalAppData(), "MissionView", "settings.json"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json"));

        internal AppSettings Load()
        {
            var settings = Read(path);
            if (settings != null) return settings;

            settings = Read(legacyPath) ?? new AppSettings();
            Write(settings, overwrite: false);
            return settings;
        }

        private static AppSettings? Read(string path)
        {
            string json;
            try { json = File.ReadAllText(path); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }

            return Parse(json, path);
        }
#endif
        private static string LocalAppData()
        {
            string directory = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(directory))
                throw new IOException("Windows did not provide a local application data directory.");
            return directory;
        }

        private static AppSettings Parse(string json, string path)
        {
            using var document = JsonDocument.Parse(json);
            var profile = document.RootElement;
            var settings = profile.Deserialize<AppSettings>()
                ?? throw new InvalidDataException($"Settings must be a JSON object: {path}");
            // Missing fields keep the old behavior. File drag switching was already on.
            if (!profile.TryGetProperty(nameof(AppSettings.Hotkey), out _)) settings.Hotkey = "Win+W";
            if (!profile.TryGetProperty(nameof(AppSettings.EnableVirtualDesktopStrip), out _)) settings.EnableVirtualDesktopStrip = false;
            if (!profile.TryGetProperty(nameof(AppSettings.ShowLiveDesktopCardPreviews), out _)) settings.ShowLiveDesktopCardPreviews = false;
            if (!profile.TryGetProperty(nameof(AppSettings.ShowOtherDesktopPreviews), out _)) settings.ShowOtherDesktopPreviews = false;
            if (!profile.TryGetProperty(nameof(AppSettings.ShowAssignedDesktopWallpapers), out _)) settings.ShowAssignedDesktopWallpapers = false;
            if (!profile.TryGetProperty(nameof(AppSettings.InteractiveDesktopIcons), out _)) settings.InteractiveDesktopIcons = false;
            settings.Validate();
            return settings;
        }

        internal static bool IsPersistenceError(Exception error)
            => error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException;

        internal void Save(AppSettings settings) => Write(settings, overwrite: true);

        private void Write(AppSettings settings, bool overwrite)
        {
#if RUST_HYBRID_UI
            if (readOnly) throw new UnauthorizedAccessException("Settings are read-only in an administrator session.");
#endif
            settings.Validate();
            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
#if RUST_HYBRID_UI
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(settings, options);
            uint error = amon_preferences_write(localAppData, localAppData.Length, bytes, bytes.Length, overwrite ? 1 : 0);
            if (error != 0) throw new IOException($"Could not write Amon View preferences (Windows error {error}).");
#else
            string? temporaryPath = null;
            try
            {
                string json = JsonSerializer.Serialize(settings, options);
                string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
                Directory.CreateDirectory(directory);
                temporaryPath = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using var writer = new StreamWriter(stream, leaveOpen: true);
                    writer.Write(json);
                    writer.Flush();
                    stream.Flush(flushToDisk: true);
                }
                if (overwrite && File.Exists(path))
                    File.Replace(temporaryPath, path, null);
                else
                    File.Move(temporaryPath, path);
                temporaryPath = null;
            }
            finally
            {
                if (temporaryPath != null)
                {
                    try { File.Delete(temporaryPath); }
                    catch (Exception ex) when (IsPersistenceError(ex))
                    {
                        System.Diagnostics.Trace.TraceError($"Could not remove temporary settings file: {ex.Message}");
                    }
                }
            }
#endif
        }

    }
}
