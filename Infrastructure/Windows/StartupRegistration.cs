using System.IO;
using Microsoft.Win32;

namespace WindowScatter
{
    internal static class StartupRegistration
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "WindowScatter";

        internal enum Repair { None, Missing, RemovedCopy, RegisteredCopy }

        internal static Repair ClassifyRepair(string local, object? command, RegistryValueKind? kind,
            bool registered = false, bool present = false, string? path = null, string? location = null, string? icon = null)
        {
            if (command == null && kind == null) return Repair.Missing;
            if (kind != RegistryValueKind.String || !Path.IsPathFullyQualified(local)) return Repair.None;
            string folder = Path.Combine(local, "Programs", "MissionView");
            string executable = Path.Combine(folder, "MissionView.exe");
            if (command is not string text || text != "\"" + executable + "\"") return Repair.None;
            if (!registered && !present) return Repair.RemovedCopy;
            return registered && present && path == folder && location == folder + "\\" && icon == executable
                ? Repair.RegisteredCopy : Repair.None;
        }

#if AMON_PRODUCTION
        private static Repair ReadRepair(RegistryKey? run)
        {
            static string? Read(RegistryKey? key, string name) =>
                key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value &&
                key.GetValueKind(name) == RegistryValueKind.String ? value : null;

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (run == null || !run.GetValueNames().Contains(RunValueName, StringComparer.OrdinalIgnoreCase))
                return ClassifyRepair(local, null, null);
            if (!Path.IsPathFullyQualified(local)) return Repair.None;
            string legacy = Path.Combine(local, "Programs", "MissionView", "MissionView.exe");
            if (Read(run, RunValueName) != "\"" + legacy + "\"") return Repair.None;
            bool present;
            try
            {
                if ((File.GetAttributes(legacy) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    return Repair.None;
                present = true;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { present = false; }
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var registration = user.OpenSubKey(UpdateInstaller.UserRegistration);
            return ClassifyRepair(local, run.GetValue(RunValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames),
                run.GetValueKind(RunValueName), registration != null, present,
                Read(registration, "Inno Setup: App Path"), Read(registration, "InstallLocation"),
                Read(registration, "DisplayIcon"));
        }

        internal static Action? OfferTransfer(AppSettings settings)
        {
            if (!settings.RunOnStartup || AdministratorSession.Elevated || !ProtectedInstallation.IsRegistered()) return null;
            using var run = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            var repair = ReadRepair(run);
            if (repair == Repair.None) return null;

            return () =>
            {
                string executable = ProtectedInstallation.VerifiedExecutable();
                if (AdministratorSession.Elevated || !settings.RunOnStartup)
                    throw new InvalidOperationException("Restore startup from General in standard mode.");
                using var key = repair == Repair.Missing
                    ? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                    : Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                if (key == null || ReadRepair(key) != repair)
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

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        internal static void Apply(bool enabled)
        {
#if AMON_PRODUCTION
            if (!UpdateInstaller.IsInstalled()) throw new InvalidOperationException("Open the installed app in standard mode.");
            string exePath = ProtectedInstallation.VerifiedExecutable();
#else
            string exePath = Environment.ProcessPath
                ?? throw new InvalidOperationException("Windows did not provide the executable path.");
#endif
            using var key = enabled
                ? Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
                    ?? throw new IOException("Windows could not open the startup registry key.")
                : Microsoft.Win32.Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
            if (key == null) return;
#if AMON_PRODUCTION
            var previous = key.GetValue(RunValueName, null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
            if ((previous != null || key.GetValueNames().Contains(RunValueName, StringComparer.OrdinalIgnoreCase)) &&
                !(previous is string command && key.GetValueKind(RunValueName) == RegistryValueKind.String &&
                (string.Equals(command, exePath, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(command, "\"" + exePath + "\"", StringComparison.OrdinalIgnoreCase))))
            {
                if (!enabled) return;
                if (ReadRepair(key) != Repair.RemovedCopy)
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
