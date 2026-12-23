using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SqlAssist.Core.History
{
    /// <summary>query-history.db: every execution that was saved, in one SQLite file that several SSMS processes share (WAL). Opens a
    /// connection per call, so any thread may use it, but never the UI thread: every member does disk I/O and may wait for another
    /// process.</summary>
    public sealed class QueryHistoryStore
    {
        public const string FileName = "query-history.db";
        private const int SchemaVersion = 1;
        /// <summary>How much of each SQL text a list page carries.</summary>
        public const int SnippetLength = 300;

        private readonly string _path;
        private readonly object _openGate = new object();
        private bool _prepared;

        public QueryHistoryStore(string directory)
        {
            _path = Path.Combine(directory, FileName);
        }

        public string FilePath => _path;
        /// <summary>Set when a damaged file was moved aside and a new one started.</summary>
        public string QuarantinedPath { get; private set; }

        public long Add(QueryHistoryEntry entry, string owner)
        {
            using (var db = Open())
            {
                db.Execute(@"INSERT INTO entries(start_ms, end_ms, duration_ms, server, database, environment, env_color, is_production, document, status, error, rows,
                    favorite, note, tags, hash, redacted, truncated, owner, sql) VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9,?10,?11,?12,?13,?14,?15,?16,?17,?18,?19,?20)",
                    Milliseconds(entry.StartUtc), entry.EndUtc == null ? (object)null : Milliseconds(entry.EndUtc.Value), entry.DurationMs,
                    entry.Server ?? "", entry.Database ?? "", entry.Environment ?? "", entry.EnvironmentColor ?? "", entry.IsProduction, entry.Document ?? "",
                    (int)entry.Status, entry.Error, entry.Rows, entry.IsFavorite, entry.Note ?? "", entry.Tags ?? "", entry.Hash ?? "",
                    entry.IsRedacted, entry.IsTruncated, owner, entry.Sql ?? "");
                return db.LastInsertId;
            }
        }

        public void Complete(long id, DateTime endUtc, long durationMs, ExecutionStatus status, long? rows, string error)
        {
            using (var db = Open())
                db.Execute("UPDATE entries SET end_ms=?2, duration_ms=?3, status=?4, rows=?5, error=?6, owner=NULL WHERE id=?1",
                    id, Milliseconds(endUtc), durationMs, (int)status, rows, error);
        }

        /// <summary>Takes out an execution that ended in a way the user does not keep, unless it was marked favorite meanwhile.</summary>
        public void Discard(long id)
        {
            using (var db = Open()) db.Execute("DELETE FROM entries WHERE id=?1 AND favorite=0", id);
        }

        /// <summary>Entries still "Running" whose SSMS is gone: how they ended will never be known.</summary>
        public int CloseOrphans(Func<string, bool> isAlive)
        {
            using (var db = Open())
            {
                var owners = new List<string>();
                db.Read("SELECT DISTINCT owner FROM entries WHERE status=0", new object[0], row => owners.Add(row.Text(0)), CancellationToken.None);
                return owners.Where(o => o == null || !isAlive(o)).Sum(o => db.Execute("UPDATE entries SET status=4, owner=NULL WHERE status=0 AND owner IS ?1", o));
            }
        }

        public QueryHistoryPage Search(QueryHistoryFilter filter, CancellationToken token)
        {
            var args = new List<object>();
            string where = Where(filter, args);
            string filtered = "SELECT id, hash, start_ms, duration_ms FROM entries" + where;
            string rows = filter.GroupIdentical
                ? "SELECT MAX(id) AS id, COUNT(*) AS runs, MAX(start_ms) AS start_ms, MAX(duration_ms) AS duration_ms FROM (" + filtered + ") GROUP BY hash"
                : "SELECT id, 1 AS runs, start_ms, duration_ms FROM (" + filtered + ")";
            var page = new List<QueryHistoryEntry>();
            int total = 0;
            using (var db = Open())
            {
                db.Read("SELECT COUNT(*) FROM (" + rows + ")", args.ToArray(), row => total = (int)(row.Long(0) ?? 0), token);
                string limit = " LIMIT " + Math.Max(1, filter.Limit) + " OFFSET " + Math.Max(0, filter.Offset);
                // The page is chosen first, so only its rows have their text read.
                db.Read("SELECT " + Columns("substr(e.sql, 1, " + SnippetLength + ")") + ", p.runs FROM (" + rows + Order(filter.Sort, "") + limit +
                    ") p JOIN entries e ON e.id = p.id" + Order(filter.Sort, "p."), args.ToArray(), row =>
                    {
                        var entry = Read(row);
                        entry.RunCount = (int)(row.Long(ColumnCount) ?? 1);
                        page.Add(entry);
                    }, token);
            }
            return new QueryHistoryPage { Entries = page, Total = total };
        }

        /// <summary>One entry with its whole SQL text, or null when it is gone.</summary>
        public QueryHistoryEntry Get(long id, CancellationToken token = default)
        {
            QueryHistoryEntry entry = null;
            using (var db = Open())
                db.Read("SELECT " + Columns("e.sql") + " FROM entries e WHERE e.id=?1", new object[] { id }, row => entry = Read(row), token);
            return entry;
        }

        public void SetFavorite(IEnumerable<long> ids, bool favorite) => ForEach(ids, "UPDATE entries SET favorite=" + (favorite ? "1" : "0") + " WHERE id=?1");

        public void SetNote(long id, string note, string tags)
        {
            using (var db = Open()) db.Execute("UPDATE entries SET note=?2, tags=?3 WHERE id=?1", id, note?.Trim() ?? "", NormalizeTags(tags));
        }

        public void Delete(IEnumerable<long> ids) => ForEach(ids, "DELETE FROM entries WHERE id=?1");

        /// <summary>Deletes every execution of the same SQL as this one.</summary>
        public void DeleteGroup(IEnumerable<string> hashes)
        {
            using (var db = Open()) db.InTransaction(() => { foreach (string hash in hashes) db.Execute("DELETE FROM entries WHERE hash=?1", hash); });
        }

        /// <summary>Deletes everything, favorites too, and gives the space back; also removes damaged files that were set aside.</summary>
        public void Clear()
        {
            using (var db = Open())
            {
                db.Execute("DELETE FROM entries");
                db.Execute("VACUUM");
                db.Execute("PRAGMA wal_checkpoint(TRUNCATE)");
            }
            foreach (string old in Directory.GetFiles(Path.GetDirectoryName(_path), FileName + ".damaged-*")) File.Delete(old);
        }

        /// <summary>Applies the retention period and the entry limit. Running entries stay, and so do favorites when they are protected;
        /// the limit then counts the others only.</summary>
        public int Cleanup(QueryHistoryOptions options, DateTime utcNow)
        {
            string candidates = "status<>0" + (options.ProtectFavorites ? " AND favorite=0" : "");
            using (var db = Open())
                return db.Execute("DELETE FROM entries WHERE " + candidates + " AND start_ms < ?1", Milliseconds(utcNow.AddDays(-options.RetentionDays)))
                    + db.Execute("DELETE FROM entries WHERE id IN (SELECT id FROM entries WHERE " + candidates + " ORDER BY start_ms DESC, id DESC LIMIT -1 OFFSET ?1)", options.MaxEntries);
        }

        /// <summary>The names in use, for the filter lists.</summary>
        public (IReadOnlyList<string> Servers, IReadOnlyList<string> Databases, IReadOnlyList<string> Environments) Names(CancellationToken token)
        {
            using (var db = Open())
            {
                IReadOnlyList<string> Distinct(string column)
                {
                    var names = new List<string>();
                    db.Read("SELECT DISTINCT " + column + " COLLATE NOCASE FROM entries WHERE " + column + "<>'' ORDER BY 1", new object[0], row => names.Add(row.Text(0)), token);
                    return names;
                }
                return (Distinct("server"), Distinct("database"), Distinct("environment"));
            }
        }

        public long SizeInBytes() =>
            new[] { _path, _path + "-wal", _path + "-shm" }.Where(File.Exists).Sum(p => new FileInfo(p).Length);

        private void ForEach(IEnumerable<long> ids, string sql)
        {
            using (var db = Open()) db.InTransaction(() => { foreach (long id in ids) db.Execute(sql, id); });
        }

        private SqliteConnection Open()
        {
            lock (_openGate)
            {
                if (_prepared && File.Exists(_path)) return Connect();
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                try
                {
                    return Prepare();
                }
                catch (SqliteException ex) when (ex.IsCorrupt)
                {
                    // Kept, not deleted: it is the user's data. Move fails (and history stays off) while another SSMS has it open.
                    string aside = _path + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                    File.Move(_path, aside);
                    foreach (string rest in new[] { "-wal", "-shm" }) if (File.Exists(_path + rest)) File.Delete(_path + rest);
                    QuarantinedPath = aside;
                    return Prepare();
                }
            }
        }

        private SqliteConnection Connect()
        {
            var db = new SqliteConnection(_path);
            try
            {
                // Deleted SQL is overwritten, not just unlinked. LIKE must not treat a huge text as an error.
                db.Scalar("PRAGMA secure_delete=ON");
                db.Execute("PRAGMA synchronous=NORMAL");
                return db;
            }
            catch
            {
                db.Dispose();
                throw;
            }
        }

        private SqliteConnection Prepare()
        {
            var db = Connect();
            try
            {
                db.Execute("PRAGMA journal_mode=WAL");
                if (db.Scalar("PRAGMA user_version") != SchemaVersion) db.InTransaction(() => Migrate(db));
                _prepared = true;
                return db;
            }
            catch
            {
                db.Dispose();
                throw;
            }
        }

        /// <summary>Brings the file to <see cref="SchemaVersion"/>, one version after the other. Runs inside a transaction and reads the
        /// version again there: another SSMS may have been first.</summary>
        private static void Migrate(SqliteConnection db)
        {
            long version = db.Scalar("PRAGMA user_version");
            if (version > SchemaVersion) throw new InvalidOperationException("ไฟล์ประวัติถูกสร้างโดย SqlAssist เวอร์ชันใหม่กว่า");
            if (version < 1)
            {
                // sql is the last column: long texts then never slow down reading the others.
                db.Execute(@"CREATE TABLE entries(id INTEGER PRIMARY KEY AUTOINCREMENT, start_ms INTEGER NOT NULL, end_ms INTEGER, duration_ms INTEGER,
                    server TEXT NOT NULL, database TEXT NOT NULL, environment TEXT NOT NULL, env_color TEXT NOT NULL, is_production INTEGER NOT NULL,
                    document TEXT NOT NULL, status INTEGER NOT NULL, error TEXT, rows INTEGER, favorite INTEGER NOT NULL, note TEXT NOT NULL, tags TEXT NOT NULL,
                    hash TEXT NOT NULL, redacted INTEGER NOT NULL, truncated INTEGER NOT NULL, owner TEXT, sql TEXT NOT NULL)");
                db.Execute("CREATE INDEX entries_start ON entries(start_ms)");
                db.Execute("CREATE INDEX entries_hash ON entries(hash)");
            }
            db.Execute("PRAGMA user_version=" + SchemaVersion);
        }

        private static string Where(QueryHistoryFilter filter, List<object> args)
        {
            var terms = new List<string>();
            string Arg(object value) { args.Add(value); return "?" + args.Count; }
            if (filter.FromUtc != null) terms.Add("start_ms >= " + Arg(Milliseconds(filter.FromUtc.Value)));
            if (filter.ToUtc != null) terms.Add("start_ms < " + Arg(Milliseconds(filter.ToUtc.Value)));
            if (!string.IsNullOrEmpty(filter.Server)) terms.Add("server = " + Arg(filter.Server) + " COLLATE NOCASE");
            if (!string.IsNullOrEmpty(filter.Database)) terms.Add("database = " + Arg(filter.Database) + " COLLATE NOCASE");
            if (!string.IsNullOrEmpty(filter.Environment)) terms.Add("environment = " + Arg(filter.Environment) + " COLLATE NOCASE");
            if (filter.Status != null) terms.Add("status = " + Arg((int)filter.Status.Value));
            if (filter.MinDurationMs != null) terms.Add("duration_ms >= " + Arg(filter.MinDurationMs.Value));
            if (filter.FavoritesOnly) terms.Add("favorite = 1");
            foreach (string word in (filter.Text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Take(20))
            {
                string like = " LIKE " + Arg("%" + word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%") + " ESCAPE '\\'";
                terms.Add("(" + string.Join(" OR ", new[] { "server", "database", "document", "note", "tags", "sql" }.Select(c => c + like)) + ")");
            }
            return terms.Count == 0 ? "" : " WHERE " + string.Join(" AND ", terms);
        }

        private static string Order(HistorySort sort, string prefix)
        {
            string id = prefix + "id", start = prefix + "start_ms", duration = prefix + "duration_ms";
            switch (sort)
            {
                case HistorySort.Oldest: return " ORDER BY " + start + ", " + id;
                case HistorySort.Slowest: return " ORDER BY " + duration + " DESC, " + id + " DESC";
                // A running query has no duration yet; it goes last either way.
                case HistorySort.Fastest: return " ORDER BY " + duration + " IS NULL, " + duration + ", " + id + " DESC";
                default: return " ORDER BY " + start + " DESC, " + id + " DESC";
            }
        }

        private const int ColumnCount = 20;
        private static string Columns(string sql) => "e.id, e.start_ms, e.end_ms, e.duration_ms, e.server, e.database, e.environment, e.env_color, e.is_production, e.document, " +
            "e.status, e.error, e.rows, e.favorite, e.note, e.tags, e.hash, e.redacted, e.truncated, " + sql;

        private static QueryHistoryEntry Read(SqliteConnection.SqliteRow row) => new QueryHistoryEntry
        {
            Id = row.Long(0) ?? 0, StartUtc = Time(row.Long(1) ?? 0), EndUtc = row.Long(2) is long end ? Time(end) : (DateTime?)null, DurationMs = row.Long(3),
            Server = row.Text(4), Database = row.Text(5), Environment = row.Text(6), EnvironmentColor = row.Text(7), IsProduction = row.Long(8) == 1,
            Document = row.Text(9), Status = row.Long(10) is long s && s >= 0 && s <= 4 ? (ExecutionStatus)s : ExecutionStatus.Unknown,
            Error = row.Text(11), Rows = row.Long(12), IsFavorite = row.Long(13) == 1, Note = row.Text(14), Tags = row.Text(15), Hash = row.Text(16),
            IsRedacted = row.Long(17) == 1, IsTruncated = row.Long(18) == 1, Sql = row.Text(19),
        };

        /// <summary>"a, b;a" → "a, b".</summary>
        private static string NormalizeTags(string tags) => string.Join(", ", (tags ?? "").Split(',', ';').Select(t => t.Trim()).Where(t => t.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase));

        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static long Milliseconds(DateTime utc) => (long)(utc - Epoch).TotalMilliseconds;
        private static DateTime Time(long milliseconds) => Epoch.AddMilliseconds(milliseconds);
    }
}
