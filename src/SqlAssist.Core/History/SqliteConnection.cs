using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SqlAssist.Core.History
{
    internal sealed class SqliteException : Exception
    {
        public SqliteException(int code, string message) : base(message) => Code = code & 0xFF;

        public int Code { get; }
        /// <summary>The file is not a database, or its contents are damaged.</summary>
        public bool IsCorrupt => Code == 11 || Code == 26;
        public bool IsInterrupted => Code == 9;
    }

    /// <summary>The few SQLite calls Query History needs, on winsqlite3.dll: the copy of SQLite that is part of Windows 10 / Server 2016
    /// and later, so the extension stays one DLL with nothing native to ship and nothing that could clash with SSMS's own copies.
    /// One connection belongs to one thread at a time; only the cancellation token may interrupt it from another.</summary>
    internal sealed class SqliteConnection : IDisposable
    {
        private const string Library = "winsqlite3";
        private const int Ok = 0, Row = 100, Done = 101;
        private const int ReadWrite = 0x2, Create = 0x4, FullMutex = 0x10000;
        private static readonly IntPtr Transient = new IntPtr(-1);

        private IntPtr _handle;

        public SqliteConnection(string path)
        {
            int code = sqlite3_open_v2(Utf8(path), out _handle, ReadWrite | Create | FullMutex, IntPtr.Zero);
            if (code != Ok)
            {
                var error = Error(code);
                Dispose();
                throw error;
            }
            sqlite3_busy_timeout(_handle, 5000);
        }

        /// <param name="args">For ?1, ?2…: null, string, long, int or bool.</param>
        /// <returns>How many rows were changed.</returns>
        public int Execute(string sql, params object[] args)
        {
            Read(sql, args, _ => { }, CancellationToken.None);
            return sqlite3_changes(_handle);
        }

        public long Scalar(string sql, params object[] args)
        {
            long value = 0;
            Read(sql, args, row => value = row.Long(0) ?? 0, CancellationToken.None);
            return value;
        }

        public long LastInsertId => sqlite3_last_insert_rowid(_handle);

        /// <exception cref="OperationCanceledException">The token was cancelled while SQLite was working.</exception>
        public void Read(string sql, object[] args, Action<SqliteRow> onRow, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Check(sqlite3_prepare16_v2(_handle, sql, -1, out var statement, IntPtr.Zero));
            try
            {
                for (int i = 0; i < args.Length; i++) Bind(statement, i + 1, args[i]);
                // Disposing the registration waits for a running callback, so the handle outlives every interrupt.
                using (token.Register(() => sqlite3_interrupt(_handle)))
                {
                    int code;
                    while ((code = sqlite3_step(statement)) == Row)
                    {
                        token.ThrowIfCancellationRequested();
                        onRow(new SqliteRow(statement));
                    }
                    if (code == Done) return;
                    var error = Error(code);
                    if (error.IsInterrupted) throw new OperationCanceledException(token);
                    throw error;
                }
            }
            finally
            {
                sqlite3_finalize(statement);
            }
        }

        public void InTransaction(Action work)
        {
            // IMMEDIATE takes the write lock at the start, where waiting for another SSMS is safe.
            Execute("BEGIN IMMEDIATE");
            try
            {
                work();
                Execute("COMMIT");
            }
            catch
            {
                try { Execute("ROLLBACK"); }
                catch (SqliteException) { /* SQLite already rolled back; the first error is the one to report. */ }
                throw;
            }
        }

        public void Dispose()
        {
            if (_handle == IntPtr.Zero) return;
            sqlite3_close_v2(_handle);
            _handle = IntPtr.Zero;
        }

        private void Bind(IntPtr statement, int index, object value)
        {
            switch (value)
            {
                case null: Check(sqlite3_bind_null(statement, index)); break;
                case string text: Check(sqlite3_bind_text16(statement, index, text, text.Length * 2, Transient)); break;
                case bool flag: Check(sqlite3_bind_int64(statement, index, flag ? 1 : 0)); break;
                default: Check(sqlite3_bind_int64(statement, index, Convert.ToInt64(value))); break;
            }
        }

        private void Check(int code)
        {
            if (code != Ok) throw Error(code);
        }

        private SqliteException Error(int code) =>
            new SqliteException(code, "SQLite " + code + ": " + (_handle == IntPtr.Zero ? "cannot open" : Marshal.PtrToStringUni(sqlite3_errmsg16(_handle))));

        private static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text + "\0");

        internal readonly struct SqliteRow
        {
            private readonly IntPtr _statement;
            public SqliteRow(IntPtr statement) => _statement = statement;

            public long? Long(int column) => sqlite3_column_type(_statement, column) == 5 ? (long?)null : sqlite3_column_int64(_statement, column);
            public string Text(int column)
            {
                IntPtr text = sqlite3_column_text16(_statement, column);
                return text == IntPtr.Zero ? null : Marshal.PtrToStringUni(text, sqlite3_column_bytes16(_statement, column) / 2);
            }
        }

        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_close_v2(IntPtr db);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_changes(IntPtr db);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern long sqlite3_last_insert_rowid(IntPtr db);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern void sqlite3_interrupt(IntPtr db);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr sqlite3_errmsg16(IntPtr db);
        [DllImport(Library, CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int bytes, out IntPtr statement, IntPtr tail);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_step(IntPtr statement);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_finalize(IntPtr statement);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_bind_null(IntPtr statement, int index);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
        [DllImport(Library, CharSet = CharSet.Unicode), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_bind_text16(IntPtr statement, int index, string value, int bytes, IntPtr destructor);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_column_type(IntPtr statement, int column);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern long sqlite3_column_int64(IntPtr statement, int column);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr sqlite3_column_text16(IntPtr statement, int column);
        [DllImport(Library), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int sqlite3_column_bytes16(IntPtr statement, int column);
    }
}
