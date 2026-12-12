using System.Diagnostics;
using System.Runtime.InteropServices;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

internal sealed class ShortcutDesktopSwitch(
    IOverviewDesktops metadata,
    Func<IntPtr> foreground,
    Func<int, short> keyState,
    KeyboardMenuMask.SendInputEvents? send) : IOverviewDesktops
{
    private const ushort Left = 0x25, Right = 0x27;
    private const int Disabled = 0, Enabled = 1, Dispatching = 2;
    private int permission;
    private int cleanupFailed;

    internal ShortcutDesktopSwitch(IOverviewDesktops metadata)
#if RUST_HYBRID_UI
        : this(metadata, GetForegroundWindow, GetAsyncKeyState, null) { }
#else
        : this(metadata, GetForegroundWindow, GetAsyncKeyState, SendInput) { }
#endif

    public DesktopCapabilities Capabilities => Volatile.Read(ref permission) == Disabled || Volatile.Read(ref cleanupFailed) != 0
        ? DesktopCapabilities.List : DesktopCapabilities.List | DesktopCapabilities.Switch | DesktopCapabilities.Create;

    internal void SetEnabled(bool value)
    {
        if (value)
        {
            Interlocked.CompareExchange(ref permission, Enabled, Disabled);
            return;
        }

        // Never block the dispatcher on SendInput: the native keyboard hook runs there.
        if (Interlocked.CompareExchange(ref permission, Disabled, Enabled) == Dispatching)
            throw new InvalidOperationException("A desktop switch is sending input. Wait a moment, then turn switching off again.");
    }

    public async Task<DesktopRead> ReadAsync() =>
        await ReadWithinAsync(TimeSpan.FromMilliseconds(250), CancellationToken.None).ConfigureAwait(false)
        ?? new(null, "Windows did not return desktop metadata in time.");
    public bool CanSwitchTo(DesktopSnapshot snapshot, Guid target) =>
        Volatile.Read(ref permission) == Enabled && Volatile.Read(ref cleanupFailed) == 0 &&
        AdjacentDesktopHop.Plan(snapshot, snapshot, target) is not null;
    public Task<DesktopChange> MoveAsync(DesktopSnapshot snapshot, WindowActivationTarget window, Guid target) =>
        Task.FromResult(DesktopChange.Rejected);

    public Task<DesktopChange> SwitchAsync(DesktopSnapshot snapshot, Guid target, CancellationToken cancellation,
        IntPtr expectedForeground = default) => DispatchAsync(snapshot, target, cancellation, expectedForeground);

    public Task<DesktopChange> CreateAsync(DesktopSnapshot snapshot, CancellationToken cancellation, IntPtr expectedForeground)
        => DispatchAsync(snapshot, null, cancellation, expectedForeground);

    private Task<DesktopChange> DispatchAsync(DesktopSnapshot snapshot, Guid? target, CancellationToken cancellation,
        IntPtr expectedForeground) => Task.Run(async () =>
    {
        if (expectedForeground == IntPtr.Zero || foreground() != expectedForeground ||
            Volatile.Read(ref permission) != Enabled || Volatile.Read(ref cleanupFailed) != 0 ||
            (target is { } requested && !CanSwitchTo(snapshot, requested)))
            return DesktopChange.Rejected;
#if RUST_HYBRID_UI
        var foregroundId = send is null ? RustWindowActions.amon_window_identity(expectedForeground) : default;
#endif
        var before = (await ReadWithinAsync(TimeSpan.FromMilliseconds(250), cancellation).ConfigureAwait(false))?.Snapshot;
        if (before is null || !snapshot.Matches(before))
            return DesktopChange.StaleSelection;

        int step = 0;
        if (target is { } destination)
        {
            if (AdjacentDesktopHop.Plan(snapshot, before, destination) is not { } direction)
                return DesktopChange.Rejected;
            step = direction == DesktopHopDirection.Left ? -1 : 1;
        }
        for (int key = 0x08; key <= 0xFE; key++)
            if (keyState(key) < 0) return DesktopChange.Rejected;
        cancellation.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref permission, Dispatching, Enabled) != Enabled)
            return DesktopChange.Rejected;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (foreground() != expectedForeground) return DesktopChange.Rejected;
#if RUST_HYBRID_UI
            if (send is null)
            {
                var result = RustWindowActions.DispatchDesktop(foregroundId, step, cancellation);
                if (result.CleanupError != 0)
                {
                    Volatile.Write(ref cleanupFailed, 1);
                    Trace.TraceError($"Desktop shortcut key release was incomplete; error {result.CleanupError}.");
                }
                if (result.Sent != 6)
                {
                    if (result.Error != 0) Trace.TraceError($"Desktop shortcut inserted {result.Sent}/6 events; error {result.Error}.");
                    return result.Sent == 0 ? DesktopChange.Rejected : DesktopChange.Unconfirmed;
                }
            }
            else
#endif
            {
                var inputs = step switch { -1 => BuildChord(DesktopHopDirection.Left), 1 => BuildChord(DesktopHopDirection.Right),
                    _ => BuildChord(0x44, 0) };
                int size = Marshal.SizeOf<INPUT>();
                var insert = send ?? throw new InvalidOperationException("The desktop input adapter is unavailable.");
                uint sent = insert((uint)inputs.Length, inputs, size);
                if (sent != inputs.Length)
                {
                    Trace.TraceError($"Desktop shortcut inserted {sent}/{inputs.Length} events; error {Marshal.GetLastWin32Error()}.");
                    // Only release downs whose matching ups were outside the accepted prefix.
                    var releases = UnreleasedKeys(inputs, sent);
                    if (releases.Length != 0 && insert((uint)releases.Length, releases, size) != releases.Length)
                    {
                        Volatile.Write(ref cleanupFailed, 1);
                        Trace.TraceError($"Desktop shortcut key release was incomplete; error {Marshal.GetLastWin32Error()}.");
                    }
                    return sent == 0 ? DesktopChange.Rejected : DesktopChange.Unconfirmed;
                }
            }
        }
        finally { Volatile.Write(ref permission, Enabled); }

        var deadline = TimeSpan.FromMilliseconds(650);
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < deadline)
        {
            var remaining = deadline - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            var observed = (await ReadWithinAsync(remaining, cancellation).ConfigureAwait(false))?.Snapshot;
            if (observed is not null)
            {
                if (target is { } id)
                {
                    if (!before.Ordered.SequenceEqual(observed.Ordered)) break;
                    if (observed.Active != before.Active) return AdjacentDesktopHop.Confirm(before, id, observed);
                }
                else if (before.ConfirmsCreation(observed))
                    return DesktopChange.Confirmed;
                else if (!before.Ordered.SequenceEqual(observed.Ordered) || observed.Active != before.Active)
                    break;
                if (observed.Epoch != before.Epoch) break;
            }
            remaining = deadline - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            await Task.Delay(remaining < TimeSpan.FromMilliseconds(30) ? remaining : TimeSpan.FromMilliseconds(30),
                cancellation).ConfigureAwait(false);
        }
        return DesktopChange.Unconfirmed;
    }, cancellation);

    private async Task<DesktopRead?> ReadWithinAsync(TimeSpan timeout, CancellationToken cancellation)
    {
        try { return await metadata.ReadAsync().WaitAsync(timeout, cancellation).ConfigureAwait(false); }
        catch (TimeoutException error)
        {
            Trace.TraceWarning($"Desktop shortcut metadata read timed out: {error.Message}");
            return null;
        }
    }

    internal static INPUT[] BuildChord(DesktopHopDirection direction) =>
        BuildChord(direction == DesktopHopDirection.Left ? Left : Right, 1);

    private static INPUT[] BuildChord(ushort key, uint keyFlags)
    {
        const uint extended = 1;
        static INPUT Key(ushort key, uint flags) => new()
        {
            type = 1, data = new INPUTUNION { keyboard = new KEYBDINPUT { virtualKey = key, flags = flags } }
        };
        return [Key(VK_LCONTROL, 0), Key(VK_LWIN, extended), Key(key, keyFlags),
            Key(key, keyFlags | KEYEVENTF_KEYUP), Key(VK_LWIN, extended | KEYEVENTF_KEYUP), Key(VK_LCONTROL, KEYEVENTF_KEYUP)];
    }

    internal static INPUT[] UnreleasedKeys(INPUT[] chord, uint accepted)
    {
        if (accepted >= chord.Length) return [];
        int outstanding = (int)Math.Min(accepted, (uint)chord.Length - accepted);
        return chord[^outstanding..];
    }
}
