using static WindowScatter.Win32Interop;

namespace WindowScatter
{
    internal static class WindowStacking
    {
        internal static IReadOnlyList<IntPtr> ForOverview(IEnumerable<List<WindowInfo>> groups, Func<List<IntPtr>> capture) =>
            groups.Any(windows => windows.Any(w => !w.WasMinimized)) ? capture() : [];

        // One refresh, not a cache across desktop or window changes.
        internal sealed class CardOrder(Func<List<IntPtr>>? capture = null)
        {
            private IReadOnlyList<IntPtr>? order;
            private Dictionary<IntPtr, int>? rank;
            internal IReadOnlyList<IntPtr> FrontToBack => order ??= (capture ?? Capture)();
            internal IEnumerable<WindowInfo> Sort(WindowInfo[] windows) =>
                BackToFront(windows, w => w.Handle, rank ??= Rank(FrontToBack));
        }

        public static List<IntPtr> Capture()
        {
#if RUST_HYBRID_UI
            return RustDiscovery.Stacking();
#else
            var result = new List<IntPtr>();
            var visited = new HashSet<IntPtr>();
            for (IntPtr h = GetTopWindow(IntPtr.Zero); h != IntPtr.Zero; h = GetWindow(h, GW_HWNDNEXT))
            {
                if (!visited.Add(h) || result.Count >= 8192)
                    throw new InvalidOperationException("The native window stacking order changed during capture.");
                result.Add(h);
            }
            return result;
#endif
        }

        internal static IEnumerable<T> BackToFront<T>(IEnumerable<T> items, Func<T, IntPtr> handle,
            IReadOnlyList<IntPtr> frontToBack, IntPtr raised = default) =>
            BackToFront(items, handle, Rank(frontToBack), raised);

        internal static Dictionary<IntPtr, int> Rank(IReadOnlyList<IntPtr> frontToBack) =>
            frontToBack.Select((h, i) => (h, i)).ToDictionary(x => x.h, x => x.i);

        internal static IEnumerable<T> BackToFront<T>(IEnumerable<T> items, Func<T, IntPtr> handle,
            IReadOnlyDictionary<IntPtr, int> rank, IntPtr raised = default) =>
            items.OrderBy(x => handle(x) == raised && raised != IntPtr.Zero ? 1 : 0)
                .ThenByDescending(x => rank.GetValueOrDefault(handle(x), int.MaxValue)).ToArray();
    }
}
