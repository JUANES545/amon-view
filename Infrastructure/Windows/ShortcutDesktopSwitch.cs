using System.Diagnostics;
using System.Runtime.InteropServices;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

internal sealed class ShortcutDesktopSwitch(
    IOverviewDesktops metadata,
    Func<IntPtr> foreground,
    Func<int, short> keyState,
    KeyboardMenuMask.SendInputEvents? send, TimeProvider? clock = null,
    Func<IntPtr, DesktopSurfaceLocation>? locateForeground = null) : IOverviewDesktops
{
    private const ushort Left = 0x25, Right = 0x27;
    private const int Disabled = 0, Enabled = 1, Dispatching = 2;
    private int permission;
    private int cleanupFailed;
    private readonly object readLock = new();
    private Task<DesktopRead>? nativeRead;
    private Task<DesktopSurfaceLocation>? nativeOrigin;
    private long readStarted;
    private readonly TimeProvider readClock = clock ?? TimeProvider.System;
    private static readonly TimeSpan MetadataTimeout = TimeSpan.FromMilliseconds(DesktopRead.TimeoutMs);

    internal ShortcutDesktopSwitch(IOverviewDesktops metadata)
#if RUST_HYBRID_UI
        : this(metadata, GetForegroundWindow, GetAsyncKeyState, null, locateForeground: hwnd => CurrentVirtualDesktop.ReadId(hwnd)) { }
#else
        : this(metadata, GetForegroundWindow, GetAsyncKeyState, SendInput, locateForeground: hwnd => CurrentVirtualDesktop.ReadId(hwnd)) { }
#endif

    private volatile DesktopCapabilities verifiedActions;

    // WPF can deliver button-up before the async bit clears, and a menu click on Enter-down.
    // Only wait for the initiating input. Dispatch still checks every key and button.
    internal static async Task<bool> WaitForMoveReleaseAsync(Func<int, short> state, int primary, bool menu, Func<bool> current)
    {
        int key = menu && state(13) < 0 ? 13 : menu && state(32) < 0 ? 32 : primary;
        int attempts = key == primary ? 3 : 25;
        while (state(key) < 0)
        {
            if (attempts-- == 0) return false;
            await Task.Delay(16);
            if (!current()) return false;
        }
        return true;
    }

    // The hook owns the initiating arrow until its physical key-up, even on a quick mouse release.
    internal static bool CarryKeysClear(Func<int, short> state, int primary, bool released, OverviewShortcutInput input)
    {
        for (int key = 1; key <= 0xFE; key++)
        {
            if (key is VK_CONTROL or VK_LCONTROL or VK_RCONTROL or VK_LWIN or VK_RWIN ||
                !released && key == primary || key is Left or Right && key == input.CarryArrow)
                continue;
            if (state(key) >= 0) continue;
            // WH_KEYBOARD_LL runs before Windows updates the async bit. Wait only on the worker,
            // only for the owned key-up, and never accept a still-down or newly pressed key.
            if (!input.ReleasingCarryArrow(key)) return false;
            for (int i = 0; ; i++)
            {
                if (i == 4 || !input.ReleasingCarryArrow(key)) return false;
                Thread.Sleep(1);
                if (state(key) >= 0) break;
            }
        }
        return true;
    }

#if AMON_PRODUCTION
    private readonly VerifiedDesktopActions shell = new();
    private readonly SemaphoreSlim pinning = new(1, 1);
    internal async Task<VerifiedDesktopActions.MoveProof> PinAsync(DesktopSnapshot snapshot, WindowActivationTarget window,
        CancellationToken cancellation)
    {
        if (!await pinning.WaitAsync(300, cancellation).ConfigureAwait(false)) return new(null, DesktopMoveBlock.Busy);
        try
        {
            return await Task.Run(() => Capabilities.HasFlag(DesktopCapabilities.Move) ? shell.Pin(snapshot, window) :
                new VerifiedDesktopActions.MoveProof(null, DesktopMoveBlock.Desktop),
                cancellation).ConfigureAwait(false);
        }
        finally { pinning.Release(); }
    }

    internal async Task<(DesktopChange Status, DesktopSnapshot? After)> CarryAsync(VerifiedDesktopActions.CarrySource pin,
        DesktopSnapshot before, Guid? neighbor, nint expectedForeground, Func<Guid, bool> verifySurfaces,
        OverviewShortcutInput input, Action switching, CancellationToken cancellation)
    {
        if (expectedForeground == 0 || cancellation.IsCancellationRequested || send != null ||
            !Capabilities.HasFlag(DesktopCapabilities.Move) || foreground() != expectedForeground ||
            Interlocked.CompareExchange(ref permission, Dispatching, Enabled) != Enabled)
            return (DesktopChange.Rejected, null);
        var work = Task.Run(() =>
        {
            try
            {
                var identity = RustWindowActions.amon_window_identity(expectedForeground);
                int primary = System.Windows.Forms.SystemInformation.MouseButtonsSwapped ? 2 : 1;
                bool Origin(Guid active)
                {
                    if (identity.ProcessId != Environment.ProcessId || identity.ThreadId == 0 || !verifySurfaces(active)) return false;
                    return CarryKeysClear(keyState, primary, !neighbor.HasValue, input) &&
                        Volatile.Read(ref permission) == Dispatching && Volatile.Read(ref cleanupFailed) == 0 &&
                        foreground() == expectedForeground && RustWindowActions.amon_window_identity(expectedForeground) == identity;
                }
                return VerifiedDesktopActions.Carry(pin, before, neighbor, Origin, switching, cancellation);
            }
            finally { Volatile.Write(ref permission, Enabled); }
        });
        try { return await work.WaitAsync(cancellation).ConfigureAwait(false); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return (DesktopChange.Unconfirmed, null); }
    }
#endif
    public DesktopCapabilities Capabilities => Volatile.Read(ref permission) == Disabled || Volatile.Read(ref cleanupFailed) != 0
        ? DesktopCapabilities.List : DesktopCapabilities.List | DesktopCapabilities.Switch | DesktopCapabilities.Create | verifiedActions;

    internal void SetEnabled(bool value)
    {
        if (value)
        {
            Interlocked.CompareExchange(ref permission, Enabled, Disabled);
            return;
        }

        // Never block the dispatcher on SendInput: the native keyboard hook runs there.
        if (Interlocked.CompareExchange(ref permission, Disabled, Enabled) == Dispatching)
            throw new InvalidOperationException("A desktop action is in progress. Wait a moment, then turn switching off again.");
    }

    public async Task<DesktopRead> ReadAsync()
    {
        var read = await ReadWithinAsync(MetadataTimeout, CancellationToken.None).ConfigureAwait(false);
#if AMON_PRODUCTION
        if (read?.Snapshot is { } snapshot && Volatile.Read(ref permission) == Enabled && send == null)
        {
            await shell.CheckAsync(snapshot).ConfigureAwait(false);
            verifiedActions = !shell.AvailableFor(snapshot) ? 0 :
                (snapshot.Ordered.Length < 128 ? DesktopCapabilities.Prepend : 0) |
                (snapshot.Ordered.Length > 1 ? DesktopCapabilities.Close | DesktopCapabilities.Move | DesktopCapabilities.Reorder : 0);
        }
#endif
        return read ?? new(null, "Windows did not return desktop metadata in time.");
    }
    public bool CanSwitchTo(DesktopSnapshot snapshot, Guid target) =>
        Volatile.Read(ref permission) == Enabled && Volatile.Read(ref cleanupFailed) == 0 &&
        AdjacentDesktopHop.Plan(snapshot, snapshot, target) is not null;

    public Task<DesktopChange> SwitchAsync(DesktopSnapshot snapshot, Guid target, CancellationToken cancellation,
        IntPtr expectedForeground = default) => DispatchAsync(snapshot, target, cancellation, expectedForeground);

    public Task<DesktopChange> CreateAsync(DesktopSnapshot snapshot, CancellationToken cancellation, IntPtr expectedForeground)
        => DispatchAsync(snapshot, null, cancellation, expectedForeground);

#if AMON_PRODUCTION
    public Task<DesktopChange> MoveAsync(DesktopSnapshot snapshot, WindowActivationTarget window, Guid target,
        CancellationToken cancellation, IntPtr expectedForeground) =>
        DispatchVerifiedAsync(snapshot, target, cancellation, expectedForeground, window);

    internal Task<DesktopChange> MovePressedAsync(DesktopSnapshot snapshot, VerifiedDesktopActions.CarrySource pin,
        Guid target, CancellationToken cancellation, IntPtr expectedForeground, Action<DesktopMoveBlock> blocked) =>
        DispatchVerifiedAsync(snapshot, target, cancellation, expectedForeground, pin.Window, pin: pin, blocked: blocked);

    public Task<DesktopChange> PrependAsync(DesktopSnapshot snapshot, CancellationToken cancellation, IntPtr expectedForeground) =>
        DispatchVerifiedAsync(snapshot, null, cancellation, expectedForeground);

    public Task<DesktopChange> CloseDesktopAsync(DesktopSnapshot snapshot, Guid target, CancellationToken cancellation, IntPtr expectedForeground) =>
        DispatchVerifiedAsync(snapshot, target, cancellation, expectedForeground);

    public Task<DesktopChange> ReorderAsync(DesktopSnapshot snapshot, DesktopReorder move, CancellationToken cancellation, IntPtr expectedForeground) =>
        DispatchVerifiedAsync(snapshot, move.Source, cancellation, expectedForeground, reorder: move);

    private async Task<DesktopChange> DispatchVerifiedAsync(DesktopSnapshot snapshot, Guid? target, CancellationToken cancellation,
        IntPtr expectedForeground, WindowActivationTarget? window = null, DesktopReorder? reorder = null,
        VerifiedDesktopActions.CarrySource? pin = null, Action<DesktopMoveBlock>? blocked = null)
    {
        var action = reorder != null ? DesktopCapabilities.Reorder : window != null ? DesktopCapabilities.Move :
            target == null ? DesktopCapabilities.Prepend : DesktopCapabilities.Close;
        if (cancellation.IsCancellationRequested || !Capabilities.HasFlag(action) || expectedForeground == 0 ||
            Interlocked.CompareExchange(ref permission, Dispatching, Enabled) != Enabled)
        {
            blocked?.Invoke(DesktopMoveBlock.Busy);
            return DesktopChange.Rejected;
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        var token = deadline.Token;
        var work = Task.Run(() =>
        {
            try
            {
                var identity = RustWindowActions.amon_window_identity(expectedForeground);
                bool Block(DesktopMoveBlock reason)
                {
                    blocked?.Invoke(reason);
                    return false;
                }
                bool Origin()
                {
                    if (identity.ProcessId != Environment.ProcessId || identity.ThreadId == 0 ||
                        !CurrentVirtualDesktop.ReadId(expectedForeground).Corroborates(snapshot.Active)) return Block(DesktopMoveBlock.Focus);
                    for (int key = window != null || reorder != null ? 1 : 0x08; key <= 0xFE; key++)
                        if (keyState(key) < 0) return Block(DesktopMoveBlock.Input);
                    if (Volatile.Read(ref permission) != Dispatching || Volatile.Read(ref cleanupFailed) != 0)
                        return Block(DesktopMoveBlock.Busy);
                    if (foreground() != expectedForeground || RustWindowActions.amon_window_identity(expectedForeground) != identity)
                        return Block(DesktopMoveBlock.Focus);
                    return true;
                }
                return shell.Dispatch(snapshot, target, Origin, token, window, reorder, pin, blocked);
            }
            finally { Volatile.Write(ref permission, Enabled); }
        });
        // A timed-out RPC still owns the dispatch slot until it drains.
        try { return await work.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return DesktopChange.Unconfirmed; }
    }
#endif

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
        if (locateForeground != null && !await VerifyForegroundAsync(expectedForeground, snapshot.Active, cancellation).ConfigureAwait(false))
            return DesktopChange.StaleSelection;
        var preflight = await ReadWithinAsync(MetadataTimeout, cancellation).ConfigureAwait(false);
        if (preflight?.Deferred == true) return DesktopChange.Rejected;
        var before = preflight?.Snapshot;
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

    private async Task<bool> VerifyForegroundAsync(IntPtr hwnd, Guid active, CancellationToken cancellation)
    {
        Task<DesktopSurfaceLocation> read;
        lock (readLock)
        {
            if (nativeOrigin is { IsCompleted: false }) return false;
            read = nativeOrigin = Task.Run(() =>
            {
                try { return locateForeground!(hwnd); }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Could not verify shortcut origin ({ex.GetType().Name}).");
                    return default;
                }
            });
        }
        try { return (await read.WaitAsync(MetadataTimeout, cancellation).ConfigureAwait(false)).Corroborates(active); }
        catch (TimeoutException) { Trace.TraceWarning("Desktop shortcut origin verification timed out."); return false; }
    }

    private async Task<DesktopRead?> ReadWithinAsync(TimeSpan timeout, CancellationToken cancellation)
    {
        Task<DesktopRead> read;
        lock (readLock)
        {
            // A timed-out native read still owns its slot. Never use its sample for a later preflight.
            if (nativeRead is { IsCompleted: false })
                return readClock.GetElapsedTime(readStarted) < MetadataTimeout ? DesktopRead.ReaderBusy : null;
            readStarted = readClock.GetTimestamp();
            read = nativeRead = metadata.ReadAsync();
        }
        try { return await read.WaitAsync(timeout, readClock, cancellation).ConfigureAwait(false); }
        catch (TimeoutException error)
        {
            Trace.TraceWarning($"Desktop shortcut metadata read timed out: {error.Message}");
            return null;
        }
        finally
        {
            if (!read.IsCompletedSuccessfully)
                _ = read.ContinueWith(t => Trace.TraceWarning($"Desktop metadata worker failed: {t.Exception!.GetBaseException().GetType().Name}."),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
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
