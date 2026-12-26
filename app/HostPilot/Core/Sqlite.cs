using System.Reflection;
using System.Runtime.InteropServices;

namespace HostPilot.Core;

/// <summary>
/// Asks questions of SQLite files that add-ons keep (who broke which block), with the copy of SQLite that is part of
/// Windows, so nothing has to be shipped or downloaded. It never writes to them: the add-on may have the file open.
/// </summary>
public sealed class Sqlite : IDisposable
{
    const string Lib = "winsqlite3";
    const int Row = 100, Done = 101, ReadWrite = 2, FullMutex = 0x10000;
    static readonly nint Copy = -1; // SQLite makes its own copy of a value handed to it

    static Sqlite() => NativeLibrary.SetDllImportResolver(typeof(Sqlite).Assembly, (name, assembly, path) =>
        name == Lib && !OperatingSystem.IsWindows() ? NativeLibrary.Load("libsqlite3.so.0", assembly, path) : 0);

    [DllImport(Lib)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out nint db, int flags, nint vfs);
    [DllImport(Lib)] static extern int sqlite3_close_v2(nint db);
    [DllImport(Lib)] static extern int sqlite3_busy_timeout(nint db, int ms);
    [DllImport(Lib)] static extern nint sqlite3_errmsg(nint db);
    [DllImport(Lib)] static extern int sqlite3_prepare_v2(nint db, byte[] sql, int bytes, out nint st, nint tail);
    [DllImport(Lib)] static extern int sqlite3_step(nint st);
    [DllImport(Lib)] static extern int sqlite3_finalize(nint st);
    [DllImport(Lib)] static extern int sqlite3_bind_int64(nint st, int i, long value);
    [DllImport(Lib)] static extern int sqlite3_bind_text(nint st, int i, byte[] value, int bytes, nint copy);
    [DllImport(Lib)] static extern int sqlite3_column_count(nint st);
    [DllImport(Lib)] static extern int sqlite3_column_type(nint st, int i);
    [DllImport(Lib)] static extern long sqlite3_column_int64(nint st, int i);
    [DllImport(Lib)] static extern double sqlite3_column_double(nint st, int i);
    [DllImport(Lib)] static extern nint sqlite3_column_text(nint st, int i);

    nint _db;

    /// <param name="file">A file that exists: one is never made here.</param>
    public Sqlite(string file)
    {
        if (!File.Exists(file)) throw new FileNotFoundException("The file isn't there yet.", file);
        // Opened for writing although nothing is written: a file in use keeps its newest rows beside it, and reading
        // those needs a share in that. PRAGMA query_only makes sure.
        var code = sqlite3_open_v2(file, out _db, ReadWrite | FullMutex, 0);
        if (code != 0)
        {
            var why = Error();
            Dispose();
            throw new IOException($"The history file can't be opened: {why}");
        }
        sqlite3_busy_timeout(_db, 2000);
        try { Rows("PRAGMA query_only = 1").Count(); }
        catch { Dispose(); throw; }
    }

    string Error() => Marshal.PtrToStringUTF8(sqlite3_errmsg(_db)) ?? "unknown error";

    /// <summary>The rows of a question, read one at a time, so a caller that has seen enough can stop. Values are long, double, string or null.</summary>
    public IEnumerable<object?[]> Rows(string sql, params object[] values)
    {
        ObjectDisposedException.ThrowIf(_db == 0, this);
        var text = System.Text.Encoding.UTF8.GetBytes(sql);
        if (sqlite3_prepare_v2(_db, text, text.Length, out var st, 0) != 0) throw new IOException($"The history file can't be read: {Error()}");
        try
        {
            for (var i = 0; i < values.Length; i++)
                if (values[i] is string s)
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(s);
                    sqlite3_bind_text(st, i + 1, bytes, bytes.Length, Copy);
                }
                else sqlite3_bind_int64(st, i + 1, Convert.ToInt64(values[i], System.Globalization.CultureInfo.InvariantCulture));
            int code;
            while ((code = sqlite3_step(st)) == Row)
            {
                var row = new object?[sqlite3_column_count(st)];
                for (var i = 0; i < row.Length; i++)
                    row[i] = sqlite3_column_type(st, i) switch
                    {
                        1 => sqlite3_column_int64(st, i),
                        2 => sqlite3_column_double(st, i),
                        3 => Marshal.PtrToStringUTF8(sqlite3_column_text(st, i)),
                        _ => null,
                    };
                yield return row;
            }
            if (code != Done) throw new IOException($"The history file can't be read: {Error()}");
        }
        finally { sqlite3_finalize(st); }
    }

    public void Dispose()
    {
        if (_db != 0) sqlite3_close_v2(_db);
        _db = 0;
    }
}
