#if RUST_HYBRID_UI
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace WindowScatter;

internal sealed unsafe class PersonalTrayIcon : IDisposable
{
    // Rust invokes this static entry point on the owning dispatcher. No managed object or delegate
    // address is held by the native window, including while its modal menu is unwinding.
    [ThreadStatic] private static PersonalTrayIcon? receiver;
    private readonly Action openSettings;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private nint owner;
    internal Forms.ContextMenuStrip ContextMenuStrip { get; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Row
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? Label;
        public int Disabled, Checked;
    }

    private const string Library = RustOverviewLibrary.Name;

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint amon_tray_create(nint icon, delegate* unmanaged[Cdecl]<nint, uint, uint, void> notify, out nint owner);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint amon_tray_popup(nint owner, [In] Row[] rows, int count, out int selected);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint amon_tray_close(nint owner);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint amon_tray_balloon(nint owner, uint timeout, uint flags, string title, int titleCount, string text, int textCount);

    internal PersonalTrayIcon(System.Drawing.Icon icon, Forms.ContextMenuStrip commands, Action openSettings)
    {
        ContextMenuStrip = commands;
        this.openSettings = openSettings;
        if (receiver != null) throw new InvalidOperationException("The dispatcher already owns a tray icon.");
        uint error = amon_tray_create(icon.Handle, &OnNativeEvent, out owner);
        GC.KeepAlive(icon);
        if (owner == 0) throw new Win32Exception((int)error, $"Could not create the tray receiver (0x{error:X8}).");
        try
        {
            receiver = this;
            if (error != 0) ReportRegistration(error);
        }
        catch { Dispose(); throw; }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnNativeEvent(nint hwnd, uint kind, uint status)
    {
        if (receiver is not { } tray || tray.owner != hwnd) return;
        try
        {
            switch (kind)
            {
                case 1: tray.Dispatch(tray.openSettings); break;
                case 2: tray.ShowPopup(); break;
                case 3: tray.ReportRegistration(status); break;
                case 4:
                    receiver = null;
                    tray.owner = 0;
                    Trace.TraceWarning($"Windows destroyed the tray receiver before shutdown (0x{status:X8}).");
                    break;
                default: throw new InvalidOperationException($"Unknown native tray event {kind}.");
            }
        }
        catch (Exception ex)
        {
            // No managed exception may escape a reverse P/Invoke, even during dispatcher shutdown.
            Trace.TraceError($"Tray callback: {ex}");
            if (!tray.dispatcher.HasShutdownStarted)
            {
                try { tray.Dispatch(() => Report(ex.Message)); }
                catch (InvalidOperationException failure) { Trace.TraceError($"Could not report tray error: {failure}"); }
            }
        }
    }

    private void Dispatch(Action command) => dispatcher.BeginInvoke(new Action(() => { if (owner != 0) command(); }));

    private void ReportRegistration(uint error)
    {
        string message = $"Windows could not register the tray icon (0x{error:X8}). Amon View will retry when Explorer restarts.";
        Trace.TraceError(message);
        Dispatch(() => Report(message));
    }

    private static void Report(string message) => System.Windows.MessageBox.Show(message, "Amon View",
        System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);

    private static Row SnapshotRow(Forms.ToolStripItem entry) => entry switch
    {
        Forms.ToolStripSeparator => default,
        Forms.ToolStripMenuItem item when !item.HasDropDownItems => new Row
        {
            Label = string.IsNullOrEmpty(item.ShortcutKeyDisplayString) ? item.Text :
                $"{item.Text}\t{item.ShortcutKeyDisplayString}",
            Disabled = item.Enabled ? 0 : 1, Checked = item.Checked ? 1 : 0
        },
        _ => throw new InvalidOperationException("Unsupported item in the tray menu.")
    };

    private void ShowPopup()
    {
        var commands = ContextMenuStrip.Items.Cast<Forms.ToolStripItem>().Where(i => i.Available).ToArray();
        var rows = Array.ConvertAll(commands, SnapshotRow);
        uint error = amon_tray_popup(owner, rows, rows.Length, out int selected);
        if (owner == 0) return;
        if (error != 0)
        {
            if (selected < 0) throw new Win32Exception((int)error, $"Could not open the tray menu (0x{error:X8}).");
            Trace.TraceWarning($"Tray menu closed with command {selected}, Windows status 0x{error:X8}.");
        }
        if (selected == 0) return;
        if (selected < 1 || selected > commands.Length || commands[selected - 1] is not Forms.ToolStripMenuItem item)
            throw new InvalidOperationException("The native tray menu returned an unknown command.");
        Dispatch(item.PerformClick);
    }

    internal void ShowBalloonTip(int timeout, string title, string message, Forms.ToolTipIcon kind)
    {
        dispatcher.VerifyAccess();
        uint error = amon_tray_balloon(owner, checked((uint)timeout), kind == Forms.ToolTipIcon.Info ? 1u : 0,
            title, title.Length, message, message.Length);
        if (error != 0) Trace.TraceWarning($"Windows could not display the topology notification (0x{error:X8}).");
    }

    public void Dispose()
    {
        dispatcher.VerifyAccess();
        nint hwnd = owner;
        if (hwnd == 0) return;
        owner = 0;
        receiver = null;
        uint error = amon_tray_close(hwnd);
        if (error != 0) Trace.TraceWarning($"Could not fully remove the tray icon (0x{error:X8}).");
    }
}
#endif
