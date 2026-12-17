#if AMON_PRODUCTION
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using WindowScatter;

internal static class ProductionEngine
{
    // testhost.exe lacks the apphost's Common Controls v6 dependency (GetWindowSubclass).
    [ModuleInitializer]
    internal static void Load()
    {
        var context = new ActivationContext
        {
            Size = Marshal.SizeOf<ActivationContext>(),
            Source = Path.Combine(AppContext.BaseDirectory, "AmonView.manifest")
        };
        nint handle = CreateActCtxW(ref context);
        if (handle == -1) throw new Win32Exception();
        try
        {
            if (!ActivateActCtx(handle, out var cookie)) throw new Win32Exception();
            try { RustOverviewLibrary.EnsureLoaded(); }
            finally { if (!DeactivateActCtx(0, cookie)) throw new Win32Exception(); }
        }
        finally { ReleaseActCtx(handle); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ActivationContext
    {
        public int Size, Flags;
        public string Source;
        public ushort Architecture, Language;
        public nint Directory, Resource, Application, Module;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateActCtxW(ref ActivationContext context);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ActivateActCtx(nint handle, out nuint cookie);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeactivateActCtx(uint flags, nuint cookie);
    [DllImport("kernel32.dll")]
    private static extern void ReleaseActCtx(nint handle);
}
#endif
