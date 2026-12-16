using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace WindowScatter;

internal sealed class ExplorerDesktopMetadata : IOverviewDesktops
{
    private const string Explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
    private const string DesktopIds = "VirtualDesktopIDs";
    private const string CurrentId = "CurrentVirtualDesktop";
    private const int IdSize = 16, MaxListBytes = 128 * IdSize;
    private const int MissingValue = 2;
    internal const string Unavailable = "Windows did not report a consistent desktop list and active desktop.";

    public DesktopCapabilities Capabilities => DesktopCapabilities.List;
    public Task<DesktopRead> ReadAsync() => Task.Run(() =>
        OperatingSystem.IsWindows() ? Read() : new DesktopRead(null, Unavailable));
    public Task<DesktopChange> SwitchAsync(DesktopSnapshot snapshot, Guid target, CancellationToken cancellation,
        IntPtr expectedForeground = default) =>
        Task.FromResult(DesktopChange.Rejected);
    public Task<DesktopChange> MoveAsync(DesktopSnapshot snapshot, WindowActivationTarget window, Guid target) =>
        Task.FromResult(DesktopChange.Rejected);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static DesktopRead Read()
    {
#if RUST_HYBRID_UI
        return RustWindowActions.ReadDesktops();
#else
        using var desktops = Registry.CurrentUser.OpenSubKey($@"{Explorer}\VirtualDesktops", writable: false);
        return ReadStable(() => ReadBinary(desktops, DesktopIds, MaxListBytes, out _), () =>
        {
            var active = ReadBinary(desktops, CurrentId, IdSize, out int status);
            if (status != MissingValue) return active;
            using var process = Process.GetCurrentProcess();
            using var session = Registry.CurrentUser.OpenSubKey(
                $@"{Explorer}\SessionInfo\{process.SessionId}\VirtualDesktops", writable: false);
            return ReadBinary(session, CurrentId, IdSize, out _);
        });
#endif
    }

    internal static DesktopRead ReadStable(Func<byte[]?> readList, Func<byte[]?> readActive)
    {
        // Explorer stores these as separate values; discard a sample that changes during the read.
        var list = readList();
        var active = readActive();
        if (list is not { Length: > 0 and <= MaxListBytes } || list.Length % IdSize != 0 ||
            active is not { Length: IdSize } || !list.AsSpan().SequenceEqual(readList()) ||
            !active.AsSpan().SequenceEqual(readActive()))
            return new(null, Unavailable);

        var ordered = new Guid[list.Length / IdSize];
        var seen = new HashSet<Guid>();
        for (int i = 0; i < ordered.Length; i++)
        {
            var id = new Guid(list.AsSpan(i * IdSize, IdSize));
            if (id == Guid.Empty || !seen.Add(id)) return new(null, Unavailable);
            ordered[i] = id;
        }
        var current = new Guid(active);
        return seen.Contains(current) ? new(new DesktopSnapshot(ordered, current,
            $"{current:N}:{Convert.ToHexString(SHA256.HashData(list))}"), null)
            : new(null, Unavailable);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static byte[]? ReadBinary(RegistryKey? key, string value, int maxBytes, out int status)
    {
        status = MissingValue;
        if (key is null) return null;
        var data = new byte[maxBytes];
        uint length = (uint)data.Length;
        const uint BinaryOnly = 0x00000008;
        status = RegGetValueW(key.Handle, null, value, BinaryOnly, IntPtr.Zero, data, ref length);
        return status == 0 && length <= data.Length ? data.AsSpan(0, (int)length).ToArray() : null;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegGetValueW(SafeRegistryHandle key, string? subKey, string value,
        uint flags, IntPtr type, [Out] byte[] data, ref uint length);
}
