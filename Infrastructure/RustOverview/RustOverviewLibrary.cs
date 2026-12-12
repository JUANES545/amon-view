using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace WindowScatter;

internal static class RustOverviewLibrary
{
#if AMON_PRODUCTION
    internal const string Name = "amon_engine.dll";
    private const string Fingerprint = "AmonView.ProductionEngine.Sha256";
    [DllImport(Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern uint amon_engine_contract();
#else
    internal const string Name = "amon_navigation.dll";
    private const string Fingerprint = "RustOverview.Sha256";
#endif
    private static readonly Lazy<nint> Handle = new(Load);

    [ModuleInitializer]
    internal static void Register() => NativeLibrary.SetDllImportResolver(typeof(RustOverviewLibrary).Assembly,
        (name, _, _) => name == Name ? Handle.Value : 0);

#if RUST_HYBRID_UI
    [DllImport(Name, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void amon_discovery_prepare();
#endif

    internal static void EnsureLoaded()
    {
        _ = Handle.Value;
#if AMON_PRODUCTION
        if (amon_engine_contract() != 2) throw new InvalidDataException("This engine does not match the Amon View application contract.");
#endif
#if RUST_HYBRID_UI
        amon_discovery_prepare();
#endif
    }

    private static nint Load()
    {
        var assembly = typeof(RustOverviewLibrary).Assembly;
        using var resource = assembly.GetManifestResourceStream(Fingerprint)
            ?? throw new InvalidDataException("The build has no Rust overview fingerprint.");
        using var reader = new StreamReader(resource);
        string path = Path.Combine(AppContext.BaseDirectory, Name);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        string actual = Convert.ToHexString(SHA256.HashData(file));
        if (!actual.Equals(reader.ReadToEnd().Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Rust engine does not match this build of Amon View.");
        return NativeLibrary.Load(path, assembly, DllImportSearchPath.System32);
    }
}
