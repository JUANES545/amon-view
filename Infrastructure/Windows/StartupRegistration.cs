using System.IO;
using Microsoft.Win32;

namespace WindowScatter
{
    internal static class StartupRegistration
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "WindowScatter";

        internal static bool MatchesUserStartup(string local, string? path, string? location, string? icon, string? command)
        {
            if (!Path.IsPathFullyQualified(local)) return false;
            string folder = Path.Combine(local, "Programs", "MissionView");
            string executable = Path.Combine(folder, "MissionView.exe");
            return path == folder && location == folder + "\\" && icon == executable && command == "\"" + executable + "\"";
        }

#if AMON_PRODUCTION
        private static bool HasUserStartup(RegistryKey run)
        {
            static string? Read(RegistryKey key, string name) =>
                key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value &&
                key.GetValueKind(name) == RegistryValueKind.String ? value : null;

            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var registration = user.OpenSubKey(UpdateInstaller.UserRegistration);
            if (registration == null) return false;
            string? icon = Read(registration, "DisplayIcon");
            return MatchesUserStartup(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Read(registration, "Inno Setup: App Path"), Read(registration, "InstallLocation"),
                icon, Read(run, RunValueName)) && File.Exists(icon);
        }

        internal static Action? OfferTransfer(AppSettings settings)
        {
            if (!settings.RunOnStartup || AdministratorSession.Elevated || !ProtectedInstallation.IsRegistered()) return null;
            using var run = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            if (run == null || !HasUserStartup(run)) return null;

            return () =>
            {
                string executable = ProtectedInstallation.VerifiedExecutable();
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                if (AdministratorSession.Elevated || !settings.RunOnStartup || key == null || !HasUserStartup(key))
                    throw new IOException("The sign-in entry changed. Reopen Settings to check it again.");
                key.SetValue(RunValueName, "\"" + executable + "\"", RegistryValueKind.String);
            };
        }
#endif

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        internal static Action Capture()
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath);
            object? previous = key?.GetValue(RunValueName, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
            var kind = previous == null ? Microsoft.Win32.RegistryValueKind.String : key!.GetValueKind(RunValueName);
            return () =>
            {
                using var restoreKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                    ?? throw new IOException("Windows could not restore the startup registry key.");
                if (previous == null) restoreKey.DeleteValue(RunValueName, throwOnMissingValue: false);
                else restoreKey.SetValue(RunValueName, previous, kind);
            };
        }

        /// <summary>
        /// Makes the registry match <see cref="AppSettings.RunOnStartup"/> so the app (including
        /// the plain .exe release) survives restarts (#15).
        /// </summary>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        internal static void Apply(bool enabled, bool onLaunch = false)
        {
#if AMON_PRODUCTION
            if (!UpdateInstaller.IsInstalled()) return;
            // A shared preference is not permission to switch editions at sign-in.
            if (onLaunch && ProtectedInstallation.IsRegistered()) return;
#endif
            string exePath = Environment.ProcessPath
                ?? throw new InvalidOperationException("Windows did not provide the executable path.");
            using var key = enabled
                ? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                    ?? throw new IOException("Windows could not open the startup registry key.")
                : Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key == null) return;
#if AMON_PRODUCTION
            var previous = key.GetValue(RunValueName, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (previous != null && !(previous is string command && key.GetValueKind(RunValueName) == RegistryValueKind.String &&
                (string.Equals(command, exePath, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(command, "\"" + exePath + "\"", StringComparison.OrdinalIgnoreCase))))
            {
                if (!enabled) return;
                throw new IOException("The sign-in entry points to another command. It was not changed.");
            }
#endif
            if (enabled)
                key.SetValue(RunValueName, "\"" + exePath + "\"");
            else
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
        }
    }
}
