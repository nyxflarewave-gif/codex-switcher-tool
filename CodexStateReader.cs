using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SwitcherTool;

// Read-only access to the user's local Codex state; never creates or migrates a database.
internal static class CodexStateReader
{
    internal static IReadOnlyList<Dictionary<string, string?>> Read(string path, string sql, params string[] parameters)
    {
        if (!File.Exists(path)) return [];
        IntPtr db = IntPtr.Zero, statement = IntPtr.Zero;
        try
        {
            Check(sqlite3_open_v2(Utf8(Path.GetFullPath(path)), out db, 1, IntPtr.Zero));
            sqlite3_busy_timeout(db, 200);
            Check(sqlite3_prepare_v2(db, Utf8(sql), -1, out statement, IntPtr.Zero));
            for (int i = 0; i < parameters.Length; i++)
            {
                var bytes = Utf8(parameters[i]);
                Check(sqlite3_bind_text(statement, i + 1, bytes, bytes.Length - 1, new IntPtr(-1)));
            }
            var rows = new List<Dictionary<string, string?>>();
            int status;
            while ((status = sqlite3_step(statement)) == 100)
            {
                if (rows.Count >= 200) break;
                var row = new Dictionary<string, string?>();
                for (int i = 0; i < sqlite3_column_count(statement); i++)
                    row[Marshal.PtrToStringUTF8(sqlite3_column_name(statement, i))!] = Marshal.PtrToStringUTF8(sqlite3_column_text(statement, i));
                rows.Add(row);
            }
            if (status is not (100 or 101)) Check(status);
            return rows;
        }
        finally
        {
            if (statement != IntPtr.Zero) sqlite3_finalize(statement);
            if (db != IntPtr.Zero) sqlite3_close(db);
        }
    }

    private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");
    private static void Check(int status) { if (status != 0) throw new IOException($"Codex state unavailable ({status})."); }
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] path, out IntPtr database, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr database, byte[] sql, int length, out IntPtr statement, IntPtr tail);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(IntPtr statement, int index, byte[] text, int length, IntPtr destructor);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_count(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_name(IntPtr statement, int column);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_busy_timeout(IntPtr database, int milliseconds);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr database);
}
