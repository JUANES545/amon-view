using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace WindowScatter;

// Windows ships SQLite. A short immediate transaction protects both the original revision
// and the duplicate-name check; it never replaces settings.json or an externally changed alias.
internal sealed class DesktopAliasStore(string directory)
{
    internal static DesktopAliasStore ForCurrentUser()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!Path.IsPathFullyQualified(root)) throw new IOException("Local application storage is unavailable.");
        return new(Path.Combine(root, "MissionView"));
    }

    internal Dictionary<Guid, DesktopLabel> Read(DesktopSnapshot snapshot, CancellationToken cancellation = default) =>
        Transaction(snapshot, null, null, null, cancellation);

    internal Dictionary<Guid, DesktopLabel> Save(DesktopSnapshot snapshot, Guid origin, DesktopLabel original, string draft,
        CancellationToken cancellation = default) => Transaction(snapshot, origin, original, draft, cancellation);

    private Dictionary<Guid, DesktopLabel> Transaction(DesktopSnapshot snapshot, Guid? origin, DesktopLabel? original, string? draft,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Desktop names cannot be stored in a redirected directory.");
        string path = Path.Combine(directory, "desktop-labels.sqlite");
        foreach (string suffix in new[] { "", "-journal", "-wal", "-shm" })
            if (new FileInfo(path + suffix).LinkTarget != null)
                throw new IOException("The desktop catalog cannot be a redirected file.");
        int status = sqlite3_open_v2(path, out nint db, 2 | 4 | 0x01000000, 0); // READWRITE, CREATE, NOFOLLOW
        try
        {
            Check(status);
            void Exec(string sql, Row? row = null) => Check(sqlite3_exec(db, sql, row, 0, 0));
            Exec("PRAGMA trusted_schema=OFF; BEGIN IMMEDIATE; CREATE TABLE IF NOT EXISTS desktop(id TEXT PRIMARY KEY,alias TEXT,scene INTEGER NOT NULL CHECK(scene BETWEEN 0 AND 5),rev INTEGER NOT NULL);");
            string Id(Guid id) => $"'{id:N}'";
            var labels = new Dictionary<Guid, DesktopLabel>();
            Exception? invalid = null;
            int rc = sqlite3_exec(db, $"SELECT id,alias,scene,rev FROM desktop WHERE id IN ({string.Join(",", snapshot.Ordered.Select(Id))});",
                (_, count, values, _) =>
                {
                    try
                    {
                        string? Value(int i) => Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values, i * IntPtr.Size));
                        if (count != 4 || !Guid.TryParseExact(Value(0), "N", out var id) ||
                            !int.TryParse(Value(2), out int scene) || scene is < 0 or > 5 ||
                            !long.TryParse(Value(3), out long revision) || revision < 0) throw new InvalidDataException("Invalid desktop catalog record.");
                        string? alias = Value(1);
                        if (alias != null && (DesktopLabel.Normalize(alias, out var canonical) != null || canonical != alias))
                            throw new InvalidDataException("Invalid stored desktop name.");
                        labels.Add(id, new(alias, scene, revision));
                        return 0;
                    }
                    catch (Exception error) { invalid = error; return 1; } // Never unwind through the native callback.
                }, 0, 0);
            if (invalid != null) throw new InvalidDataException("Could not read the desktop catalog.", invalid);
            Check(rc);
            int[] used = new int[6];
            foreach (var item in labels.Values) used[item.Scene]++;
            long[] assigned = new long[6];
            if (labels.Count != snapshot.Ordered.Length)
                Exec("SELECT scene,COUNT(*) FROM desktop GROUP BY scene;", (_, _, values, _) =>
                {
                    if (!int.TryParse(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values)), out int scene) || scene is < 0 or > 5 ||
                        !long.TryParse(Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(values, IntPtr.Size)), out long total)) return 1;
                    assigned[scene] = total; return 0;
                });
            foreach (Guid id in snapshot.Ordered)
            {
                if (labels.ContainsKey(id)) continue;
                int seed = DesktopLabel.SceneSeed(id);
                int scene = Enumerable.Range(0, 6).Select(i => (seed + i) % 6).OrderBy(i => assigned[i]).ThenBy(i => used[i]).First();
                Exec($"INSERT INTO desktop VALUES({Id(id)},NULL,{scene},0);");
                labels.Add(id, new(null, scene, 0));
                used[scene]++; assigned[scene]++;
            }
            if (origin is { } source)
            {
                if (!labels.TryGetValue(source, out var entry) || entry != original)
                    throw new InvalidOperationException("The desktop or its name changed. Reopen the name to edit it.");
                var error = DesktopLabel.Validate(draft!, source, snapshot, labels, out string name);
                if (error != null) throw new ArgumentException(error);
                if (entry.Name(Array.IndexOf(snapshot.Ordered, source)) != name)
                {
                    string utf8 = Convert.ToHexString(Encoding.UTF8.GetBytes(name));
                    Exec($"UPDATE desktop SET alias=CAST(X'{utf8}' AS TEXT),rev=rev+1 WHERE id={Id(source)};");
                    labels[source] = entry with { Alias = name, Revision = checked(entry.Revision + 1) };
                }
            }
            cancellation.ThrowIfCancellationRequested();
            Exec("COMMIT;");
            return labels;
        }
        finally { if (db != 0) sqlite3_close(db); } // Closing rolls back an unfinished transaction.
    }

    internal sealed class BusyException(int status) : IOException($"Desktop catalog is busy (SQLite {status}).") { }

    private static void Check(int status)
    {
        if ((status & 0xff) is 5 or 6) throw new BusyException(status);
        if (status != 0) throw new IOException($"Desktop catalog operation failed (SQLite {status}).");
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Row(nint state, int count, nint values, nint names);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, Row? row, nint state, nint error);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close(nint db);
}
