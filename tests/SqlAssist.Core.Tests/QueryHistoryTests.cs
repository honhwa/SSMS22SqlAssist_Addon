using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SqlAssist.Core.Environments;
using SqlAssist.Core.History;
using Xunit;
using Xunit.Abstractions;

namespace SqlAssist.Core.Tests
{
    public sealed class QueryHistoryTests : IDisposable
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "SqlAssist-History-" + Guid.NewGuid().ToString("N"));
        private readonly ITestOutputHelper _output;
        private readonly QueryHistoryStore _store;
        private readonly QueryHistoryOptions _options = new QueryHistoryOptions { Enabled = true };
        private readonly List<string> _log = new List<string>();
        private readonly EnvironmentResolver _environments;

        public QueryHistoryTests(ITestOutputHelper output)
        {
            _output = output;
            _store = new QueryHistoryStore(_directory);
            var settings = EnvironmentSettings.CreateDefault();
            settings.Rules.Insert(0, new EnvironmentRule { ServerPattern = "PROD*", Environment = "PROD" });
            settings.Rules.Insert(1, new EnvironmentRule { ServerPattern = "DEV*", Environment = "DEV" });
            _environments = new EnvironmentResolver(settings);
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
        }

        private QueryHistoryRecorder Recorder() => new QueryHistoryRecorder(_store, () => _options, (m, ex) => { lock (_log) _log.Add(m + " " + ex?.Message); }, "me", o => o == "me");

        private ExecutionStart Start(string sql, string server = "DEV1", string database = "App") => new ExecutionStart
        { Sql = sql, Server = server, Database = database, Document = "q.sql", Environment = _environments.Resolve(server, database) };

        private static ExecutionEnd End(ExecutionStatus status, long? rows = null, string error = null) => new ExecutionEnd { Status = status, Rows = rows, Error = error };

        private long Add(string sql, int minutesAgo = 0, Action<QueryHistoryEntry> change = null)
        {
            var entry = new QueryHistoryEntry
            {
                StartUtc = DateTime.UtcNow.AddMinutes(-minutesAgo), Server = "DEV1", Database = "App", Environment = "DEV", EnvironmentColor = "#22C55E",
                Status = ExecutionStatus.Success, DurationMs = 10, Sql = sql, Hash = SensitiveDataRedactor.Hash(sql),
            };
            change?.Invoke(entry);
            return _store.Add(entry, null);
        }

        private List<QueryHistoryEntry> Find(Action<QueryHistoryFilter> change = null)
        {
            var filter = new QueryHistoryFilter();
            change?.Invoke(filter);
            return _store.Search(filter, CancellationToken.None).Entries.ToList();
        }

        private SqliteConnection Raw()
        {
            Directory.CreateDirectory(_directory);
            return new SqliteConnection(_store.FilePath);
        }

        /// <summary>Many entries in one transaction; one by one is what the recorder does and is timed separately.</summary>
        private void Fill(int count, Func<int, string> sql)
        {
            Find();
            using (var db = Raw())
                db.InTransaction(() =>
                {
                    for (int i = 0; i < count; i++)
                        db.Execute(@"INSERT INTO entries(start_ms, duration_ms, server, database, environment, env_color, is_production, document, status, favorite, note, tags, hash,
                            redacted, truncated, sql) VALUES(?1, ?2, 'DEV1', 'App', 'DEV', '#22C55E', 0, 'q.sql', 1, 0, '', '', ?3, 0, 0, ?4)",
                            1700000000000L + i, i % 977, SensitiveDataRedactor.Hash(sql(i)), sql(i));
                });
        }

        [Fact]
        public void An_execution_is_saved_with_everything_known()
        {
            using (var recorder = Recorder())
            {
                var window = new object();
                Assert.True(recorder.Started(window, Start("SELECT N'สวัสดี 😀'")));
                Assert.True(recorder.Flush(Wait));
                Assert.Equal(ExecutionStatus.Running, Find().Single().Status);
                Thread.Sleep(60);
                recorder.Completed(window, End(ExecutionStatus.Failed, 3, "Invalid object name 'x'."));
                Assert.True(recorder.Flush(Wait));
            }
            var entry = _store.Get(Find().Single().Id);
            Assert.Equal("SELECT N'สวัสดี 😀'", entry.Sql);
            Assert.Equal(("DEV1", "App", "DEV", "#22C55E", "q.sql"), (entry.Server, entry.Database, entry.Environment, entry.EnvironmentColor, entry.Document));
            Assert.Equal(ExecutionStatus.Failed, entry.Status);
            Assert.Equal("Invalid object name 'x'.", entry.Error);
            Assert.Equal(3, entry.Rows);
            Assert.InRange(entry.DurationMs.Value, 50, 10000);
            Assert.InRange((entry.EndUtc.Value - entry.StartUtc).TotalMilliseconds, entry.DurationMs.Value - 1, entry.DurationMs.Value + 1);
            Assert.Empty(_log);
        }

        [Theory]
        [InlineData("USE HR; SELECT * FROM Salary", false)]
        [InlineData("SELECT 1\nGO\nuse [hr]\nGO\nUSE App", false)]
        [InlineData("SELECT * FROM HR.dbo.Salary", false)]
        [InlineData("SELECT * FROM [HR]..Salary", false)]
        [InlineData("SELECT * FROM Srv.HR.dbo.Salary", false)]
        [InlineData("USE Sales_PROD SELECT 1", false)]
        [InlineData("SELECT HR.Name, 'USE HR' FROM dbo.People HR -- USE HR", true)]
        [InlineData("USE Other SELECT 1 OPTION (USE HINT('x'))", true)]
        public void A_script_that_goes_to_an_excluded_database_is_not_saved(string sql, bool saved)
        {
            var settings = EnvironmentSettings.CreateDefault();
            settings.Rules.Clear();
            settings.Rules.Add(new EnvironmentRule { DatabasePattern = "*_PROD", Environment = "PROD" });
            var resolver = new EnvironmentResolver(settings);
            _options.ExcludeProduction = true;
            _options.ExcludedDatabases.Add("HR");
            using (var recorder = Recorder())
            {
                var start = Start(sql, database: "master");
                start.EnvironmentOf = database => resolver.Resolve("DEV1", database);
                recorder.Started(this, start);
                recorder.Completed(this, End(ExecutionStatus.Success));
                Assert.True(recorder.Flush(Wait));
            }
            Assert.Equal(saved ? 1 : 0, Find().Count);
            Assert.Empty(_log);
        }

        [Fact]
        public void A_repeated_start_is_recognised_after_the_text_was_written()
        {
            using (var recorder = Recorder())
            {
                Assert.True(recorder.Started(this, Start("SELECT 1")));
                Assert.True(recorder.Flush(Wait));
                Assert.False(recorder.Started(this, Start("SELECT 1")));
                Assert.True(recorder.Flush(Wait));
            }
            Assert.Single(Find());
        }

        [Fact]
        public void Running_the_same_sql_again_is_another_entry_but_a_repeated_event_is_not()
        {
            using (var recorder = Recorder())
            {
                var window = new object();
                for (int i = 0; i < 3; i++)
                {
                    Assert.True(recorder.Started(window, Start("SELECT 1")));
                    Assert.False(recorder.Started(window, Start("SELECT 1")));
                    recorder.Completed(window, End(ExecutionStatus.Success));
                    recorder.Completed(window, End(ExecutionStatus.Failed));
                }
                Assert.True(recorder.Flush(Wait));
            }
            Assert.Equal(3, Find().Count);
            Assert.All(Find(), e => Assert.Equal(ExecutionStatus.Success, e.Status));
        }

        [Fact]
        public void An_end_that_is_never_reported_is_unknown()
        {
            using (var recorder = Recorder())
            {
                object a = new object(), b = new object(), c = new object();
                recorder.Started(a, Start("SELECT 1"));
                recorder.Started(a, Start("SELECT 2"));
                recorder.Completed(a, End(ExecutionStatus.Success));
                recorder.Started(b, Start("SELECT 3"));
                recorder.Closed(b);
                recorder.Started(c, Start("SELECT 4"));
            }
            Assert.Equal(new[] { "SELECT 1", "SELECT 3", "SELECT 4" }, Find(f => f.Status = ExecutionStatus.Unknown).Select(e => e.Sql).OrderBy(s => s));
            Assert.Equal("SELECT 2", Find(f => f.Status = ExecutionStatus.Success).Single().Sql);
        }

        [Fact]
        public void Windows_running_at_once_keep_their_own_result()
        {
            using (var recorder = Recorder())
            {
                Parallel.For(0, 40, i =>
                {
                    var window = new object();
                    recorder.Started(window, Start("SELECT " + i, i % 2 == 0 ? "DEV1" : "PROD1"));
                    recorder.Completed(window, End(i % 2 == 0 ? ExecutionStatus.Success : ExecutionStatus.Cancelled, i));
                });
                Assert.True(recorder.Flush(Wait));
            }
            var all = Find();
            Assert.Equal(40, all.Count);
            Assert.All(all, e => Assert.Equal((e.Rows % 2 == 0 ? "DEV" : "PROD", "SELECT " + e.Rows), (e.Environment, e.Sql)));
        }

        [Fact]
        public void What_the_user_excluded_is_not_saved()
        {
            _options.ExcludedServers.Add("secret*");
            _options.ExcludedDatabases.Add("HR");
            using (var recorder = Recorder())
            {
                Assert.False(recorder.Started(new object(), Start("SELECT 1", "tcp:SECRET-01,1433")));
                Assert.False(recorder.Started(new object(), Start("SELECT 1", "DEV1", "hr")));
                Assert.True(recorder.Started(new object(), Start("SELECT 1", "PROD1")));
                _options.ExcludeProduction = true;
                Assert.False(recorder.Started(new object(), Start("SELECT 1", "PROD1")));
                _options.Enabled = false;
                Assert.False(recorder.Started(new object(), Start("SELECT 1")));
            }
            Assert.Single(Find());
        }

        [Theory]
        [InlineData("SELECT * FROM PROD1.App.dbo.T", false, true)]
        [InlineData("SELECT * FROM [PROD1].App..T", false, true)]
        [InlineData("SELECT * FROM OPENQUERY(PROD1, 'SELECT 1')", false, true)]
        [InlineData("EXEC ('SELECT 1') AT [PROD1]", false, true)]
        [InlineData("SELECT * FROM SECRET1.App.dbo.T", true, false)]
        [InlineData("SELECT * FROM OPENQUERY(SECRET1, 'SELECT 1')", true, false)]
        [InlineData("SELECT * FROM DEV2.App.dbo.T", true, true)]
        [InlineData("SELECT GETDATE() AT TIME ZONE 'UTC'", true, true)]
        public void A_linked_server_counts_as_a_server(string sql, bool savedWithoutProduction, bool savedWithoutSecretServers)
        {
            foreach (bool production in new[] { true, false })
            {
                _options.ExcludeProduction = production;
                _options.ExcludedServers.Clear();
                if (!production) _options.ExcludedServers.Add("secret*");
                int before = Find().Count;
                using (var recorder = Recorder())
                {
                    var start = Start(sql);
                    start.EnvironmentOn = _environments.Resolve;
                    var window = new object();
                    recorder.Started(window, start);
                    recorder.Completed(window, End(ExecutionStatus.Success));
                }
                Assert.Equal((production ? savedWithoutProduction : savedWithoutSecretServers) ? 1 : 0, Find().Count - before);
            }
        }

        [Theory]
        [InlineData("SELECT * FROM OPENQUERY(DEV2, 'SELECT * FROM HR.dbo.Salary')")]
        [InlineData("EXEC ('SELECT 1') AT DEV2")]
        [InlineData("SELECT * FROM DEV2...Salary")]
        public void An_unknown_database_on_a_linked_server_counts_as_excluded(string sql)
        {
            _options.ExcludedDatabases.Add("HR");
            using (var recorder = Recorder())
            {
                var start = Start(sql);
                start.EnvironmentOn = _environments.Resolve;
                recorder.Started(new object(), start);
            }
            Assert.Empty(Find());
        }

        [Fact]
        public void Failed_and_cancelled_executions_can_be_left_out()
        {
            _options.SaveFailed = _options.SaveCancelled = false;
            using (var recorder = Recorder())
                foreach (var status in new[] { ExecutionStatus.Failed, ExecutionStatus.Cancelled, ExecutionStatus.Success, ExecutionStatus.Unknown })
                {
                    var window = new object();
                    recorder.Started(window, Start("SELECT '" + status + "'"));
                    recorder.Completed(window, End(status));
                }
            Assert.Equal(new[] { ExecutionStatus.Success, ExecutionStatus.Unknown }, Find().Select(e => e.Status).OrderBy(s => s));
        }

        [Fact]
        public void Secrets_never_reach_the_disk_or_the_log()
        {
            using (var recorder = Recorder())
            {
                var window = new object();
                recorder.Started(window, Start("ALTER LOGIN bob WITH PASSWORD = 'Hunter2'"));
                recorder.Completed(window, End(ExecutionStatus.Failed, null, "near 'Hunter2'"));
                recorder.Started(window, Start(":connect x -P Hunter2"));
                recorder.Completed(window, End(ExecutionStatus.Success));
                _options.RedactSensitiveData = false;
                recorder.Started(window, Start("SET @pwd = 'Hunter2'"));
                recorder.Completed(window, End(ExecutionStatus.Success));
            }
            Assert.True(Find().Single().IsRedacted);
            foreach (string file in Directory.GetFiles(_directory))
            {
                string bytes = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file));
                Assert.DoesNotContain("Hunter2", bytes);
                Assert.DoesNotContain("H\0u\0n\0t\0e\0r\02", bytes);
            }
            Assert.DoesNotContain(_log, l => l.Contains("Hunter2") || l.Contains("connect"));
        }

        [Fact]
        public void A_long_script_keeps_its_beginning_and_says_so()
        {
            _options.MaxSqlKilobytes = 1;
            using (var recorder = Recorder()) recorder.Started(new object(), Start("SELECT '" + new string('ก', 1015) + "😀😀😀'"));
            var entry = _store.Get(Find().Single().Id);
            Assert.True(entry.IsTruncated);
            Assert.Equal(1023, entry.Sql.Length);
            Assert.False(char.IsHighSurrogate(entry.Sql.Last()));
        }

        [Fact]
        public void A_large_script_survives_whole_while_lists_carry_a_snippet()
        {
            string sql = "SELECT 1;" + new string('x', 900000) + " ปลายทาง";
            long id = Add(sql);
            Assert.Equal(sql, _store.Get(id).Sql);
            Assert.Equal(QueryHistoryStore.SnippetLength, Find(f => f.Text = "ปลายทาง").Single().Sql.Length);
        }

        [Fact]
        public void Search_and_filters()
        {
            Add("SELECT * FROM dbo.Employee", 1);
            Add("UPDATE [a%b_c] SET x = 1", 2, e => { e.Server = "PROD1"; e.Database = "Pay"; e.Environment = "PROD"; e.Status = ExecutionStatus.Failed; e.DurationMs = 5000; });
            long noted = Add("SELECT 'ลูกค้า'", 3, e => { e.Note = "รายงานสิ้นเดือน"; e.Tags = "month, เงินเดือน"; e.IsFavorite = true; });

            Assert.Single(Find(f => f.Text = "employee select"));
            Assert.Empty(Find(f => f.Text = "employee update"));
            Assert.Single(Find(f => f.Text = "a%b_c"));
            Assert.Empty(Find(f => f.Text = "a%c"));
            Assert.Equal(noted, Find(f => f.Text = "สิ้นเดือน").Single().Id);
            Assert.Equal(noted, Find(f => f.Text = "เงินเดือน").Single().Id);
            Assert.Single(Find(f => f.Text = "prod1"));
            Assert.Single(Find(f => f.Server = "prod1"));
            Assert.Single(Find(f => f.Database = "Pay"));
            Assert.Single(Find(f => f.Environment = "PROD"));
            Assert.Single(Find(f => f.Status = ExecutionStatus.Failed));
            Assert.Single(Find(f => f.MinDurationMs = 1000));
            Assert.Single(Find(f => f.FavoritesOnly = true));
            Assert.Equal(2, Find(f => f.FromUtc = DateTime.UtcNow.AddMinutes(-2.5)).Count);
            Assert.Single(Find(f => f.ToUtc = DateTime.UtcNow.AddMinutes(-2.5)));
            Assert.Equal("Pay", Find(f => f.Sort = HistorySort.Slowest).First().Database);
            Assert.Equal(noted, Find(f => f.Sort = HistorySort.Oldest).First().Id);
            Assert.Empty(Find(f => f.Text = "'; DROP TABLE entries; --"));
            Assert.Equal(3, Find().Count);
            Assert.Equal(new[] { "DEV1", "PROD1" }, _store.Names(default).Servers);
        }

        [Fact]
        public void Pages_do_not_overlap_and_know_the_total()
        {
            for (int i = 0; i < 25; i++) Add("SELECT " + i, i);
            var seen = new List<string>();
            for (int offset = 0; offset < 30; offset += 10)
            {
                var page = _store.Search(new QueryHistoryFilter { Offset = offset, Limit = 10 }, default);
                Assert.Equal(25, page.Total);
                seen.AddRange(page.Entries.Select(e => e.Sql));
            }
            Assert.Equal(Enumerable.Range(0, 25).Select(i => "SELECT " + i), seen);
        }

        [Fact]
        public void Identical_sql_is_grouped_under_its_latest_run()
        {
            Add("SELECT 1", 3); Add("select  1 -- again", 2); long latest = Add("SELECT 1", 1); Add("SELECT 2", 5);
            var groups = Find(f => f.GroupIdentical = true);
            Assert.Equal(new[] { 3, 1 }, groups.Select(g => g.RunCount));
            Assert.Equal(latest, groups[0].Id);
            _store.DeleteGroup(new[] { groups[0].Hash });
            Assert.Equal("SELECT 2", Find().Single().Sql);
        }

        [Fact]
        public void Favorite_note_tags_and_delete()
        {
            long a = Add("SELECT 1"), b = Add("SELECT 2");
            _store.SetFavorite(new[] { a, b }, true);
            _store.SetFavorite(new[] { b }, false);
            _store.SetNote(a, " หมายเหตุ ", "x; y,X, ,");
            var entry = _store.Get(a);
            Assert.True(entry.IsFavorite);
            Assert.Equal(("หมายเหตุ", "x, y"), (entry.Note, entry.Tags));
            Assert.False(_store.Get(b).IsFavorite);
            _store.Delete(new[] { a });
            Assert.Null(_store.Get(a));
            _store.Clear();
            Assert.Empty(Find());
        }

        [Fact]
        public void Cleanup_applies_age_and_count_and_spares_favorites_and_running()
        {
            const int day = 24 * 60;
            long oldFavorite = Add("SELECT 'f'", 200 * day, e => e.IsFavorite = true);
            long running = Add("SELECT 'r'", 200 * day, e => e.Status = ExecutionStatus.Running);
            Add("SELECT 'old'", 100 * day);
            for (int i = 0; i < 15; i++) Add("SELECT " + i, i);
            _options.MaxEntries = 10;
            Assert.Equal(6, _store.Cleanup(_options, DateTime.UtcNow));
            Assert.Equal(12, Find().Count);
            Assert.NotNull(_store.Get(oldFavorite));
            Assert.NotNull(_store.Get(running));
            Assert.Equal("SELECT 0", Find().First().Sql);
            _options.ProtectFavorites = false;
            _store.Cleanup(_options, DateTime.UtcNow);
            Assert.Null(_store.Get(oldFavorite));
        }

        [Fact]
        public void Entries_of_a_crashed_process_become_unknown()
        {
            var entry = new QueryHistoryEntry { StartUtc = DateTime.UtcNow, Sql = "SELECT 1", Status = ExecutionStatus.Running };
            _store.Add(entry, "dead");
            long mine = _store.Add(entry, "me");
            using (var recorder = Recorder())
            {
                recorder.Maintain();
                Assert.True(recorder.Flush(Wait));
            }
            Assert.Equal(mine, Find(f => f.Status = ExecutionStatus.Running).Single().Id);
            Assert.Single(Find(f => f.Status = ExecutionStatus.Unknown));
        }

        [Fact]
        public void Two_processes_can_write_at_the_same_time()
        {
            var other = new QueryHistoryStore(_directory);
            Parallel.For(0, 100, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
                (i % 2 == 0 ? _store : other).Add(new QueryHistoryEntry { StartUtc = DateTime.UtcNow, Sql = "SELECT " + i, Status = ExecutionStatus.Success }, null));
            Assert.Equal(100, Find().Count);
        }

        [Fact]
        public void A_damaged_file_is_set_aside_and_history_goes_on()
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(_store.FilePath, new string('?', 5000));
            Add("SELECT 1");
            Assert.Single(Find());
            Assert.True(File.Exists(_store.QuarantinedPath));
            _store.Clear();
            Assert.False(File.Exists(_store.QuarantinedPath));
        }

        [Fact]
        public void A_file_from_a_newer_version_is_left_alone()
        {
            using (var db = Raw()) db.Execute("PRAGMA user_version=99");
            Assert.Throws<InvalidOperationException>(() => Find());
            Assert.Null(_store.QuarantinedPath);
        }

        [Fact]
        public void Storage_that_cannot_be_written_never_throws_at_the_caller()
        {
            string blocked = Path.Combine(Path.GetTempPath(), "SqlAssist-blocked-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(blocked, "a file where the folder should be");
            try
            {
                using (var recorder = new QueryHistoryRecorder(new QueryHistoryStore(blocked), () => _options, (m, ex) => { lock (_log) _log.Add(m + ex); }, "me", _ => true))
                {
                    var window = new object();
                    recorder.Started(window, Start("SELECT 'private text'"));
                    recorder.Completed(window, End(ExecutionStatus.Success));
                    recorder.Flush(Wait);
                }
                Assert.NotEmpty(_log);
                Assert.DoesNotContain(_log, l => l.Contains("private text"));
            }
            finally { File.Delete(blocked); }
        }

        [Fact]
        public void A_search_can_be_cancelled() =>
            Assert.ThrowsAny<OperationCanceledException>(() => _store.Search(new QueryHistoryFilter(), new CancellationToken(true)));

        [Theory]
        [InlineData(HistoryPeriod.Today, 0, null)]
        [InlineData(HistoryPeriod.Yesterday, -1, 0)]
        [InlineData(HistoryPeriod.Last7Days, -6, null)]
        [InlineData(HistoryPeriod.Last30Days, -29, null)]
        [InlineData(HistoryPeriod.Custom, -3, -1)]
        [InlineData(HistoryPeriod.All, null, null)]
        public void Periods_are_whole_local_days(HistoryPeriod period, int? from, int? to)
        {
            var now = new DateTime(2026, 12, 22, 15, 30, 0);
            var filter = new QueryHistoryFilter();
            HistoryPeriods.Apply(filter, period, now, now.AddDays(-2), now.AddDays(-3));
            Assert.Equal(from == null ? (DateTime?)null : now.Date.AddDays(from.Value), filter.FromUtc?.ToLocalTime());
            Assert.Equal(to == null ? (DateTime?)null : now.Date.AddDays(to.Value), filter.ToUtc?.ToLocalTime());
        }

        [Fact]
        public void Opening_somewhere_else_warns_and_the_old_environment_is_kept()
        {
            var fromDev = new QueryHistoryEntry { Server = "DEV1", Database = "App", Environment = "DEV" };
            var fromProd = new QueryHistoryEntry { Server = "PROD1", Database = "App", Environment = "PROD", IsProduction = true };
            IReadOnlyList<string> To(QueryHistoryEntry e, string server) => HistoryOpenCheck.Warnings(e, server, "app", _environments.Resolve(server, "app"));
            Assert.Empty(To(fromDev, "dev1"));
            Assert.Contains(To(fromDev, "PROD1"), w => w.Contains("PRODUCTION"));
            Assert.Contains(To(fromProd, "DEV1"), w => w.Contains("มาจาก Production"));
            Assert.Single(HistoryOpenCheck.Warnings(fromDev, null, null, _environments.Disconnected));

            long id = Add("SELECT 1");
            Assert.Equal("UNKNOWN", new EnvironmentResolver(EnvironmentSettings.CreateDefault()).Resolve("DEV1", "App").Name);
            Assert.Equal("DEV", _store.Get(id).Environment);
        }

        [Fact]
        public void Export_formats()
        {
            var entry = new QueryHistoryEntry { StartUtc = DateTime.UtcNow, Server = "S", Database = "D", Status = ExecutionStatus.Success, Note = "a\nDROP TABLE x", Sql = "--\"ไทย\"\r\nSELECT 1", Hash = "h" };
            string Write(HistoryExportFormat format) { var text = new StringWriter(); QueryHistoryExport.Write(text, new[] { entry, entry }, format); return text.ToString(); }
            Assert.Contains("-- Note: a DROP TABLE x", Write(HistoryExportFormat.Sql));
            Assert.Contains("\"'--\"\"ไทย\"\"\r\nSELECT 1\"", Write(HistoryExportFormat.Csv));
            var json = System.Text.Json.JsonDocument.Parse(Write(HistoryExportFormat.Json)).RootElement;
            Assert.Equal(2, json.GetArrayLength());
            Assert.Equal(entry.Sql, json[0].GetProperty("sql").GetString());
            Assert.Equal(HistoryExportFormat.Csv, QueryHistoryExport.FormatOf("a.CSV"));
        }

        [Fact]
        public void Ten_thousand_entries_stay_fast()
        {
            var clock = Stopwatch.StartNew();
            using (var recorder = Recorder())
            {
                recorder.Started(new object(), Start("SELECT 0"));
                _output.WriteLine("Started() returns after {0} ms", clock.Elapsed.TotalMilliseconds);
            }
            clock.Restart();
            string filler = string.Concat(Enumerable.Repeat("  AND Employee.Name <> N'ชื่อพนักงาน' -- filler\r\n", 40));
            Fill(10000, i => "SELECT * FROM dbo.T" + (i % 500) + "\r\nWHERE Id = " + i + "\r\n" + filler);
            _output.WriteLine("Insert 10,000: {0} ms, file {1:N0} bytes", clock.ElapsedMilliseconds, _store.SizeInBytes());

            void Time(string name, QueryHistoryFilter filter, int total)
            {
                clock.Restart();
                var page = _store.Search(filter, default);
                _output.WriteLine("{0}: {1} ms, {2} rows", name, clock.ElapsedMilliseconds, page.Total);
                Assert.Equal(total, page.Total);
                Assert.True(clock.ElapsedMilliseconds < 3000, name + " took " + clock.ElapsedMilliseconds + " ms");
            }
            Time("First page", new QueryHistoryFilter(), 10001);
            Time("Last page", new QueryHistoryFilter { Offset = 9900 }, 10001);
            Time("Text, rare", new QueryHistoryFilter { Text = "Id 7777" }, 1);
            Time("Text, none", new QueryHistoryFilter { Text = "ไม่มีแน่นอน" }, 0);
            Time("Grouped", new QueryHistoryFilter { GroupIdentical = true }, 10001);
            Time("Slowest", new QueryHistoryFilter { Sort = HistorySort.Slowest }, 10001);
            clock.Restart();
            _options.MaxEntries = 5000;
            _store.Cleanup(_options, DateTime.UtcNow);
            _output.WriteLine("Cleanup to 5,000: {0} ms", clock.ElapsedMilliseconds);
            clock.Restart();
            Add("SELECT 1");
            _output.WriteLine("One insert: {0} ms", clock.Elapsed.TotalMilliseconds);
        }
    }
}

namespace SqlAssist.Core.Tests
{
    public class ExecutionOutcomeTests
    {
        [Theory]
        [InlineData(1, false, ExecutionStatus.Success)]
        [InlineData(1, true, ExecutionStatus.Failed)]
        [InlineData(1, null, ExecutionStatus.Unknown)]
        [InlineData(2, false, ExecutionStatus.Failed)]
        [InlineData(4, true, ExecutionStatus.Cancelled)]
        [InlineData(6, false, ExecutionStatus.Cancelled)]
        [InlineData(8, false, ExecutionStatus.Failed)]
        [InlineData(16, false, ExecutionStatus.Failed)]
        [InlineData(0, false, ExecutionStatus.Unknown)]
        [InlineData(null, false, ExecutionStatus.Unknown)]
        public void Status_NeverGuessesSuccess(int? result, bool? hadErrors, ExecutionStatus expected) =>
            Assert.Equal(expected, ExecutionOutcome.Status(result, hadErrors));

        [Fact]
        public void Errors_KeepsServerErrorsOnly()
        {
            string text = "printed customer data\r\n(3 rows affected)\r\nMsg 208, Level 16, State 1, Line 4\r\nInvalid object name 'dbo.x'.\r\nmore printed data\r\n\r\nMsg 102, Level 15, State 1, Procedure p, Line 1\r\nIncorrect syntax.\r\n\r\nCompletion time: 2026-01-01";
            Assert.Equal("Msg 208, Level 16, State 1, Line 4\nInvalid object name 'dbo.x'.\nMsg 102, Level 15, State 1, Procedure p, Line 1\nIncorrect syntax.", ExecutionOutcome.Errors(text));
            Assert.Null(ExecutionOutcome.Errors("(1 row affected)"));
            Assert.Null(ExecutionOutcome.Errors(null));
        }
    }
}
