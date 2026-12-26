using System.Runtime.InteropServices;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Benchmarks.History;

/// <summary>Stores one JSON payload and one literal-search projection per clip using system SQLite.</summary>
internal sealed class SqliteHistory : IDisposable
{
    private const int ReadOnly = 1;
    private const int ReadWriteCreate = 2 | 4;
    private const int Row = 100;
    private const int Done = 101;
    private static readonly nint CopyText = new(-1);
    private readonly nint _db;

    /// <summary>Opens the private database and configures the writer before any measured transaction.</summary>
    public SqliteHistory(string path, bool readOnly = false)
    {
        var result = Native.Open(path, out _db, readOnly ? ReadOnly : ReadWriteCreate, 0);
        try
        {
            Check(result);
            if (!readOnly)
            {
                using (var journal = Prepare("PRAGMA journal_mode=WAL;"))
                {
                    Benchmark.Require(journal.Read() && journal.Text(0) == "wal", "SQLite WAL is unavailable.");
                }
                Execute("PRAGMA synchronous=FULL; PRAGMA wal_autocheckpoint=1000;");
                using (var synchronous = Prepare("PRAGMA synchronous;"))
                {
                    Benchmark.Require(synchronous.Read() && synchronous.Text(0) == "2",
                        "SQLite synchronous=FULL is unavailable.");
                }
                Execute("""
                    CREATE TABLE IF NOT EXISTS clips (
                        position INTEGER PRIMARY KEY,
                        clip_id TEXT NOT NULL UNIQUE,
                        payload TEXT NOT NULL,
                        literal_fields TEXT NOT NULL
                    );
                    """);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static string Version => Marshal.PtrToStringUTF8(Native.Version())
        ?? throw new BenchmarkFailure("Missing SQLite version.");

    /// <summary>Atomically replaces every row with the supplied ordered snapshot.</summary>
    public void Replace(IReadOnlyList<ClipItem> items)
    {
        Execute("BEGIN IMMEDIATE;");
        try
        {
            Execute("DELETE FROM clips;");
            using (var insert = Prepare("INSERT INTO clips VALUES (?1, ?2, ?3, ?4);"))
            {
                for (var index = 0; index < items.Count; index++)
                {
                    var item = items[index];
                    insert.Bind(1, index);
                    insert.Bind(2, item.Id.ToString("D"));
                    insert.Bind(3, Fixture.Serialize(item));
                    insert.Bind(4, Fixture.SerializeSearchFields(item));
                    insert.Write();
                    insert.Reset();
                }
            }
            Execute("COMMIT;");
        }
        catch
        {
            if (Native.GetAutocommit(_db) == 0)
            {
                Execute("ROLLBACK;");
            }
            throw;
        }
    }

    /// <summary>Commits the replacement payload and search fields of one existing row.</summary>
    public void Update(ClipItem item)
    {
        using var update = Prepare("UPDATE clips SET payload = ?1, literal_fields = ?2 WHERE clip_id = ?3;");
        update.Bind(1, Fixture.Serialize(item));
        update.Bind(2, Fixture.SerializeSearchFields(item));
        update.Bind(3, item.Id.ToString("D"));
        update.Write();
        Benchmark.Require(Native.Changes(_db) == 1, "SQLite updated an unexpected number of rows.");
    }

    /// <summary>Materializes all clip models in the original snapshot order.</summary>
    public IReadOnlyList<ClipItem> Load()
    {
        using var select = Prepare("SELECT payload FROM clips ORDER BY position;");
        var items = new List<ClipItem>();
        while (select.Read())
        {
            items.Add(Fixture.Deserialize(select.Text(0)));
        }
        return items;
    }

    /// <summary>Finds ordered matches for the benchmark's folded literal substring queries.</summary>
    public Guid[] FindLiteral(string query)
    {
        using var select = Prepare("""
            SELECT clip_id FROM clips
            WHERE EXISTS (
                SELECT 1 FROM json_each(literal_fields)
                WHERE length(value) > 0 AND instr(value, ?1) > 0
            )
            ORDER BY position;
            """);
        select.Bind(1, query.ToUpperInvariant());
        var matches = new List<Guid>();
        while (select.Read())
        {
            matches.Add(Guid.Parse(select.Text(0)));
        }
        return matches.ToArray();
    }

    /// <summary>Checks database consistency after reopening the file.</summary>
    public void VerifyIntegrity()
    {
        using var check = Prepare("PRAGMA integrity_check;");
        Benchmark.Require(check.Read() && check.Text(0) == "ok" && !check.Read(),
            "SQLite integrity check failed.");
    }

    /// <summary>Closes this connection after its statements have been disposed.</summary>
    public void Dispose() => Native.Close(_db);

    /// <summary>Executes fixed SQL that returns no rows used by the benchmark.</summary>
    private void Execute(string sql) => Check(Native.Exec(_db, sql, 0, 0, 0));

    /// <summary>Prepares a statement owned by the current connection.</summary>
    private Statement Prepare(string sql)
    {
        Check(Native.Prepare(_db, sql, -1, out var statement, 0));
        return new Statement(statement);
    }

    /// <summary>Reports only the native result code, without paths or payloads.</summary>
    private static void Check(int result)
    {
        if (result != 0)
        {
            throw new BenchmarkFailure($"SQLite returned code {result}.");
        }
    }

    /// <summary>Owns a compiled native statement until the caller finishes reading or writing it.</summary>
    /// <param name="handle">The native statement owned by this wrapper.</param>
    private sealed class Statement(nint handle) : IDisposable
    {
        /// <summary>Binds a zero-based position as a SQLite integer.</summary>
        public void Bind(int parameter, int value) => Check(Native.BindInt(handle, parameter, value));

        /// <summary>Binds UTF-8 data with a copy owned by the SQLite statement.</summary>
        public void Bind(int parameter, string value) =>
            Check(Native.BindText(handle, parameter, value, -1, CopyText));

        /// <summary>Advances the cursor and requires a row or successful completion.</summary>
        public bool Read()
        {
            var result = Native.Step(handle);
            if (result is not (Row or Done))
            {
                throw new BenchmarkFailure($"SQLite read returned code {result}.");
            }
            return result == Row;
        }

        /// <summary>Copies a non-null SQLite text value before stepping or releasing the statement.</summary>
        public string Text(int index) => Marshal.PtrToStringUTF8(Native.ColumnText(handle, index))
            ?? throw new BenchmarkFailure("Missing SQLite column.");

        /// <summary>Executes one data change and checks that SQLite completed it.</summary>
        public void Write()
        {
            var result = Native.Step(handle);
            if (result != Done)
            {
                throw new BenchmarkFailure($"SQLite write returned code {result}.");
            }
        }

        /// <summary>Rewinds an insert statement before overwriting every binding.</summary>
        public void Reset() => Check(Native.Reset(handle));

        /// <summary>Releases the compiled native statement.</summary>
        public void Dispose() => Native.Finalize(handle);
    }

    private static class Native
    {
        private const string Library = "sqlite3";

        /// <summary>Opens a database using the specified SQLite access flags.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);

        /// <summary>Releases a database connection.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Close(nint db);

        /// <summary>Returns the loaded library's version string.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_libversion", CallingConvention = CallingConvention.Cdecl)]
        internal static extern nint Version();

        /// <summary>Executes SQL without collecting results or allocating an error message.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
            nint callback, nint userData, nint error);

        /// <summary>Compiles the first statement in the supplied SQL string.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Prepare(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql,
            int byteCount, out nint statement, nint tail);

        /// <summary>Executes or advances a compiled SQLite statement.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Step(nint statement);

        /// <summary>Rewinds a compiled SQLite statement.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_reset", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Reset(nint statement);

        /// <summary>Disposes a compiled SQLite statement.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Finalize(nint statement);

        /// <summary>Binds an integer to a statement parameter.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_bind_int", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int BindInt(nint statement, int parameter, int value);

        /// <summary>Binds UTF-8 text to a statement parameter.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_bind_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int BindText(nint statement, int parameter,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int byteCount, nint destructor);

        /// <summary>Returns the text pointer for the current column.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
        internal static extern nint ColumnText(nint statement, int index);

        /// <summary>Returns the affected row count for the last update.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_changes", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int Changes(nint db);

        /// <summary>Reports whether a transaction is still active after an exception.</summary>
        [DllImport(Library, EntryPoint = "sqlite3_get_autocommit", CallingConvention = CallingConvention.Cdecl)]
        internal static extern int GetAutocommit(nint db);
    }
}
