#if RUST_HYBRID_UI
using System.ComponentModel;
using System.Runtime.InteropServices;
using static WindowScatter.Win32Interop;

namespace WindowScatter;

internal partial class WindowEnumerator
{
    private void ReadPersonalWindows(List<(nint Monitor, WindowInfo Window)> windows,
        IReadOnlyList<MonitorHelper.MonitorBounds> monitors, AppExposeRequest? request, bool includeMinimized,
        WindowEnumerationDiagnostics? diagnostics)
    {
        var rows = RustDiscovery.Windows(includeMinimized, diagnostics != null);
        var titles = new string[rows.Length];
        int count = 0;
        foreach (var row in rows)
        {
            try
            {
                if (isOwnWindow(row.Handle) || !Usable(row, request)) continue;
                // HWNDs can be recycled between the initial batch and the desktop/title reads.
                if (GetWindowThreadProcessId(row.Handle, out uint pid) != row.Thread || pid != row.Process)
                { LastScanComplete = false; continue; }
                if (ReadOverviewTitle(row.Handle, row.Minimized != 0, request) is not { } title) continue;
                rows[count] = row;
                titles[count++] = title;
            }
            catch (Exception ex) { RecordWindowFailure(row.Handle, ex, request); }
            finally { diagnostics?.Capture(row.Handle); }
        }

        RustDiscovery.ReadGeometry(rows.AsSpan(0, count));
        for (int i = 0; i < count; i++)
        {
            ref readonly var row = ref rows[i];
            try
            {
                if (!Usable(row, request)) continue;
                if (row.FrameResult < 0) WarnFrameFallback(row.Handle, row.FrameResult);
                AddDiscoveredWindow(windows, monitors, new(row.Handle, row.Thread, row.Process), titles[i],
                    row.Minimized != 0, row.Monitor, row.Rect, row.Maximized != 0, row.Style);
            }
            catch (Exception ex) { RecordWindowFailure(row.Handle, ex, request); }
        }
    }

    private bool Usable(in RustDiscovery.Window row, AppExposeRequest? request)
    {
        switch (row.State)
        {
            case RustDiscovery.WindowState.Candidate: return true;
            case RustDiscovery.WindowState.Excluded: return false;
            case RustDiscovery.WindowState.Uncertain:
                LastScanComplete = false;
                request?.RecordUnavailableWindow();
                return false;
            case RustDiscovery.WindowState.StyleError:
                LastScanComplete = false;
                System.Diagnostics.Trace.TraceWarning("Could not read a window's extended styles during enumeration.");
                request?.RecordUnavailableWindow();
                return false;
            case RustDiscovery.WindowState.CloakError: throw new COMException("Could not read window cloaking state.", row.Error);
            case RustDiscovery.WindowState.PlacementError: throw new Win32Exception(row.Error, "GetWindowPlacement failed.");
            case RustDiscovery.WindowState.RectError: throw new Win32Exception(row.Error, "GetWindowRect failed.");
            default: throw new InvalidOperationException("Unknown discovery window status.");
        }
    }
}
#endif
