using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using TerraFX.Interop.Windows;
using Shell = TerraFX.Interop.Windows.Windows;
using ServiceProvider = TerraFX.Interop.Windows.IServiceProvider;

namespace WindowScatter;

internal sealed record DesktopIconSource(nint View, nint List, uint Process, uint Thread, Guid Desktop,
    IconPoint Origin, IconPoint Extent, IconPoint Spacing, int Size, bool DoubleClick, bool AutoArrange, bool Snap)
{
    internal bool IsVisible => Win32Interop.IsWindowVisible(View) && Win32Interop.IsWindowVisible(List) &&
        Win32Interop.GetWindowThreadProcessId(List, out uint process) == Thread && process == Process;
}
internal sealed record DesktopIconItem(string Id, IconPoint Position, string Name, BitmapSource Image)
{
    internal Rect NativeBounds { get; init; } = Rect.Empty;
}
internal readonly record struct DesktopIconSlot(string Id, IconPoint? Position);
internal sealed record DesktopIconMap(DesktopIconSource Source, DesktopIconSlot[] Layout, DesktopIconItem[] Items)
{
    internal bool Matches(DesktopIconSource source, DesktopIconSlot[] positions) =>
        Source == source && Layout.AsSpan().SequenceEqual(positions);

    internal IconPoint? Destination(DesktopIconItem icon, IconPoint delta, Win32Interop.RECT work)
    {
        if (Source.AutoArrange || Layout.Any(i => i.Position == null)) return null;
        var cell = Source.Spacing;
        var point = icon.Position + delta;
        if (Source.Snap)
        {
            var anchor = Items.FirstOrDefault(i => i.Position.X >= work.Left && i.Position.X < work.Right &&
                i.Position.Y >= work.Top && i.Position.Y < work.Bottom)?.Position ?? new IconPoint(work.Left, work.Top);
            point = point.Snap(anchor, cell);
        }
        if (point == icon.Position || point.X < work.Left || point.Y < work.Top ||
            point.X + cell.X > work.Right || point.Y + cell.Y > work.Bottom ||
            Layout.Any(i => i.Id != icon.Id && i.Position is { } occupied &&
                Math.Abs(occupied.X - point.X) < cell.X && Math.Abs(occupied.Y - point.Y) < cell.Y)) return null;
        return point;
    }
}

internal sealed record DesktopIconRequest(DesktopIconItem Item, IconPoint? Destination, nint Foreground);

// Only frozen images and value data leave the apartment. A command always reacquires
// the desktop and the child PIDL; a label, path or Explorer selection is never a target.
internal static unsafe class ExplorerDesktopIcons
{
    internal static Task<DesktopIconMap?> RunAsync(nint host, DesktopIconMap? previous,
        DesktopIconRequest? request, CancellationToken token)
    {
        var completion = new TaskCompletionSource<DesktopIconMap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                token.ThrowIfCancellationRequested();
                Marshal.ThrowExceptionForHR(Shell.CoInitializeEx(null, 2));
                DesktopIconMap? result;
                try { result = Visit(host, previous, request, token); }
                finally { Shell.CoUninitialize(); }
                completion.SetResult(result);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { completion.TrySetCanceled(token); }
            catch (Exception error) { completion.TrySetException(error); }
        }) { IsBackground = true, Name = "Explorer desktop view" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return completion.Task;
    }

    private static DesktopIconMap? Visit(nint host, DesktopIconMap? previous, DesktopIconRequest? request, CancellationToken token)
    {
        IShellWindows* windows = null;
        IDispatch* desktop = null;
        ServiceProvider* services = null;
        IShellBrowser* browser = null;
        IShellView* view = null;
        IFolderView2* folder = null;
        try
        {
            Guid clsid = typeof(ShellWindows).GUID, iid = typeof(IShellWindows).GUID;
            VARIANT location = default, root = default;
            location.vt = 3; // VT_I4, CSIDL_DESKTOP
            int hwnd = 0;
            if (Shell.CoCreateInstance(&clsid, null, 4, &iid, (void**)&windows) != 0 || windows == null ||
                windows->FindWindowSW(&location, &root, 8, &hwnd, 1, &desktop) != 0 || desktop == null) return null;
            iid = typeof(ServiceProvider).GUID;
            if (desktop->QueryInterface(&iid, (void**)&services) != 0 || services == null) return null;
            Guid service = SID.SID_STopLevelBrowser;
            iid = typeof(IShellBrowser).GUID;
            if (services->QueryService(&service, &iid, (void**)&browser) != 0 || browser == null ||
                browser->QueryActiveShellView(&view) != 0 || view == null) return null;
            iid = typeof(IFolderView2).GUID;
            if (view->QueryInterface(&iid, (void**)&folder) != 0 || folder == null) return null;
            var source = ReadSource(host, view, folder);
            if (source == null || request != null && source != previous?.Source) return null;
            var positions = Positions(folder, source, token);
            if (positions == null) return null;
            bool unchanged = previous?.Matches(source, positions) == true;
            if (request != null)
            {
                if (previous == null) return null;
                int index = Array.IndexOf(positions, new DesktopIconSlot(request.Item.Id, request.Item.Position));
                if (!unchanged || index < 0 || !previous.Items.Contains(request.Item) ||
                    request.Destination.HasValue && positions.Any(i => i.Position == null)) return null;
                if (!request.Item.NativeBounds.IsEmpty)
                {
                    DesktopIconItem[] current = [request.Item with { NativeBounds = Rect.Empty }];
                    ReadNativeBounds(source, current, token);
                    if (current[0].NativeBounds != request.Item.NativeBounds) return null;
                }
                if (!Apply(host, view, folder, source, index, request, token)) return null;
                if (request.Destination == null) return previous;
                positions = Positions(folder, source, token);
                if (positions == null || !positions.Any(i => i.Id == request.Item.Id && i.Position is { } actual && actual != request.Item.Position))
                    return null;
            }
            var cache = previous?.Source == source ? previous.Items.ToDictionary(i => i.Id) : null;
            var items = new List<DesktopIconItem>(positions.Length);
            for (int i = 0; i < positions.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (positions[i].Position is not { } point) continue;
                string id = positions[i].Id;
                if (cache != null && cache.TryGetValue(id, out var item))
                    items.Add(item with { Position = point, NativeBounds = Rect.Empty });
                else if (LoadIcon(folder, i, id, point) is { } loaded) items.Add(loaded);
            }
            var icons = items.ToArray();
            ReadNativeBounds(source, icons, token);
            if (Positions(folder, source, token) is not { } check || !positions.SequenceEqual(check) ||
                ReadSource(host, view, folder) != source) return null;
            if (unchanged && previous!.Items.AsSpan().SequenceEqual(icons)) return previous;
            if (items.Count != positions.Length)
                System.Diagnostics.Trace.TraceWarning("Some desktop icons have no verified position or image.");
            return new(source, positions, icons);
        }
        finally
        {
            if (folder != null) folder->Release();
            if (view != null) view->Release();
            if (browser != null) browser->Release();
            if (services != null) services->Release();
            if (desktop != null) desktop->Release();
            if (windows != null) windows->Release();
        }
    }

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint window, uint objectId, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out Accessibility.IAccessible accessible);

    // List-view child indexes need not match the folder enumeration. Only accept
    // one physical item rectangle around each independently verified Shell position.
    private static void ReadNativeBounds(DesktopIconSource source, DesktopIconItem[] icons, CancellationToken token)
    {
        const uint client = 0xfffffffc;
        if (icons.Length == 0 || AccessibleObjectFromWindow(source.List, client,
            typeof(Accessibility.IAccessible).GUID, out var list) != 0 || list == null) return;
        try
        {
            int count = list.accChildCount;
            if (count is < 1 or > 4097) return;
            var matches = new HashSet<int>();
            for (int child = 1; child <= count; child++)
            {
                token.ThrowIfCancellationRequested();
                int x, y, width, height;
                try { list.accLocation(out x, out y, out width, out height, child); }
                catch (ArgumentException) { continue; } // The list may include a non-item child.
                if (width <= 0 || height <= 0 || width > source.Spacing.X + 2 || height > source.Spacing.Y + 2) continue;
                Rect bounds = new(x, y, width, height);
                int index = MatchBounds(source, icons, bounds);
                if (index >= 0)
                    icons[index] = icons[index] with { NativeBounds = matches.Add(index) ? bounds : Rect.Empty };
            }
        }
        catch (COMException error)
        {
            System.Diagnostics.Trace.TraceWarning($"Explorer icon bounds unavailable: 0x{error.HResult:X8}.");
            for (int i = 0; i < icons.Length; i++) icons[i] = icons[i] with { NativeBounds = Rect.Empty };
        }
        finally { if (Marshal.IsComObject(list)) Marshal.ReleaseComObject(list); }
    }

    internal static int MatchBounds(DesktopIconSource source, DesktopIconItem[] icons, Rect bounds)
    {
        int match = -1;
        for (int i = 0; i < icons.Length; i++)
        {
            var p = icons[i].Position;
            if (!bounds.Contains(p.X + source.Size / 2d, p.Y + source.Size / 2d)) continue;
            if (match >= 0) return -1;
            match = i;
        }
        return match;
    }

    private static DesktopIconSource? ReadSource(nint host, IShellView* view, IFolderView2* folder)
    {
        HWND def = default;
        if (view->GetWindow(&def) != 0 || (nint)def == 0 || !Shell.IsWindowVisible(def)) return null;
        HWND list;
        fixed (char* name = "SysListView32") list = Shell.FindWindowExW(def, default, (ushort*)name, null);
        uint thread = Win32Interop.GetWindowThreadProcessId(list, out var process);
        if (thread == 0 || !Shell.IsWindowVisible(list) || !Shell.IsWindowEnabled(list) ||
            Win32Interop.GetWindowThreadProcessId(Shell.GetShellWindow(), out var shellPid) == 0 || process != shellPid ||
            Win32Interop.GetWindowThreadProcessId(def, out var viewPid) == 0 || viewPid != process) return null;
        var nameBuffer = new System.Text.StringBuilder(64);
        if (Win32Interop.GetClassName(def, nameBuffer, nameBuffer.Capacity) == 0 || nameBuffer.ToString() != "SHELLDLL_DefView")
            return null;
        var root = Win32Interop.GetAncestor(def, Win32Interop.GA_ROOT);
        if (Win32Interop.DwmGetWindowAttributeInt(root, Win32Interop.DWMWA_CLOAKED, out int cloaked, sizeof(int)) != 0 ||
            cloaked != 0 || !CurrentVirtualDesktop.Contains(host)) return null;
        var location = CurrentVirtualDesktop.ReadId(host);
        var active = ExplorerDesktopMetadata.Read().Snapshot?.Active ?? location.Assigned;
        if (active == null || !location.Corroborates(active.Value)) return null;

        SHELLFLAGSTATE settings = new() { fHideIcons = true };
        Shell.SHGetSettings(&settings, SSF.SSF_DOUBLECLICKINWEBVIEW | SSF.SSF_HIDEICONS);
        uint flags = 0;
        POINT origin = default, spacing = default;
        RECT bounds = default;
        FOLDERVIEWMODE mode = default;
        int size = 0;
        if (settings.fHideIcons || folder->GetCurrentFolderFlags(&flags) != 0 ||
            (flags & (uint)FOLDERFLAGS.FWF_NOICONS) != 0 ||
            folder->GetViewModeAndIconSize(&mode, &size) != 0 || mode is not (FOLDERVIEWMODE.FVM_ICON or FOLDERVIEWMODE.FVM_SMALLICON) ||
            folder->GetSpacing(&spacing) != 0 || size <= 0 || spacing.x < size || spacing.y <= size ||
            !Shell.ClientToScreen(list, &origin) || !Shell.GetClientRect(list, &bounds) || bounds.right <= 0 || bounds.bottom <= 0)
            return null;
        return new(def, list, process, thread, active.Value, new(origin.x, origin.y), new(bounds.right, bounds.bottom),
            new(spacing.x, spacing.y), size, settings.fDoubleClickInWebView && (flags & (uint)FOLDERFLAGS.FWF_SINGLECLICKACTIVATE) == 0,
            (flags & (uint)FOLDERFLAGS.FWF_AUTOARRANGE) != 0 || folder->GetAutoArrange() != 1,
            (flags & (uint)FOLDERFLAGS.FWF_SNAPTOGRID) != 0);
    }

    private static string? Identity(ITEMIDLIST* child)
    {
        uint length = Shell.ILGetSize(child);
        return length is > 2 and <= 65537 ? Convert.ToHexString(SHA256.HashData(new ReadOnlySpan<byte>(child, (int)length))) : null;
    }

    private static DesktopIconSlot[]? Positions(IFolderView2* folder, DesktopIconSource source, CancellationToken token)
    {
        int count = 0;
        if (folder->ItemCount((uint)SVGIO.SVGIO_ALLVIEW, &count) != 0 || count is < 0 or > 4096) return null;
        var items = new DesktopIconSlot[count];
        var ids = new HashSet<string>();
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            ITEMIDLIST* child = null;
            try
            {
                POINT point = default;
                if (folder->Item(i, &child) != 0 || child == null || Identity(child) is not { } id || !ids.Add(id)) return null;
                bool located = folder->GetItemPosition(child, &point) == 0 && point.x >= 0 && point.y >= 0 &&
                    point.x < source.Extent.X && point.y < source.Extent.Y;
                items[i] = new(id, located ? source.Origin + new IconPoint(point.x, point.y) : null);
            }
            finally { Shell.CoTaskMemFree(child); }
        }
        return items;
    }

    private static DesktopIconItem? LoadIcon(IFolderView2* folder, int index, string id, IconPoint point)
    {
        ITEMIDLIST* child = null;
        SHFILEINFOW info = default;
        try
        {
            // The desktop is the Shell namespace root, so its child PIDLs are also absolute.
            if (folder->Item(index, &child) != 0 || child == null || Identity(child) != id ||
                Shell.SHGetFileInfoW((ushort*)child, 0, &info, (uint)sizeof(SHFILEINFOW),
                    SHGFI.SHGFI_PIDL | SHGFI.SHGFI_ICON | SHGFI.SHGFI_ADDOVERLAYS | SHGFI.SHGFI_DISPLAYNAME) == 0 ||
                (nint)info.hIcon == 0) return null;
            var name = DisplayName(&info);
            if (name == null) return null;
            var image = Imaging.CreateBitmapSourceFromHIcon(info.hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return new(id, point, name, image);
        }
        catch (Exception error) when (error is ExternalException or ArgumentException or InvalidOperationException or
            System.IO.IOException or NotSupportedException)
        {
            System.Diagnostics.Trace.TraceWarning($"Desktop icon image unavailable: 0x{error.HResult:X8}.");
            return null;
        }
        finally
        {
            if ((nint)info.hIcon != 0) Shell.DestroyIcon(info.hIcon);
            Shell.CoTaskMemFree(child);
        }
    }

    internal static string? DisplayName(SHFILEINFOW* info)
    {
        // TerraFX 10.0.20348's architecture-neutral accessor exposes a one-element span.
        var chars = new ReadOnlySpan<char>(Environment.Is64BitProcess
            ? (char*)((SHFILEINFO64W*)info)->szDisplayName : (char*)((SHFILEINFO32W*)info)->szDisplayName, 260);
        int end = chars.IndexOf('\0');
        return end > 0 ? new string(chars[..end]) : null;
    }

    private static bool Apply(nint host, IShellView* view, IFolderView2* folder, DesktopIconSource source,
        int index, DesktopIconRequest request, CancellationToken token)
    {
        ITEMIDLIST* child = null;
        try
        {
            POINT actual = default;
            if (folder->Item(index, &child) != 0 || child == null || Identity(child) != request.Item.Id ||
                ReadSource(host, view, folder) != source || folder->GetItemPosition(child, &actual) != 0 ||
                source.Origin + new IconPoint(actual.x, actual.y) != request.Item.Position ||
                request.Foreground == 0 || Win32Interop.GetForegroundWindow() != request.Foreground ||
                token.IsCancellationRequested) return false;
            if (request.Destination is { } target)
            {
                var local = target - source.Origin;
                if (source.AutoArrange || local.X < 0 || local.Y < 0 || local.X + source.Spacing.X > source.Extent.X ||
                    local.Y + source.Spacing.Y > source.Extent.Y) return false;
                POINT position = new() { x = local.X, y = local.Y };
                if (folder->SelectAndPositionItems(1, &child, &position, (uint)SVSIF.SVSI_POSITIONITEM) != 0 ||
                    folder->GetItemPosition(child, &actual) != 0) return false;
                return source.Origin + new IconPoint(actual.x, actual.y) != request.Item.Position;
            }
            SHELLEXECUTEINFOW execute = default;
            execute.cbSize = (uint)sizeof(SHELLEXECUTEINFOW);
            execute.fMask = SEE.SEE_MASK_INVOKEIDLIST | SEE.SEE_MASK_NOASYNC | SEE.SEE_MASK_FLAG_NO_UI;
            execute.lpIDList = child;
            execute.nShow = 1;
            return Shell.ShellExecuteExW(&execute);
        }
        finally { Shell.CoTaskMemFree(child); }
    }
}
