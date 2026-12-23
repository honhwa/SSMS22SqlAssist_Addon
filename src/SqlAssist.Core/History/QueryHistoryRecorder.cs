using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using SqlAssist.Core.Environments;

namespace SqlAssist.Core.History
{
    /// <summary>What is known at the moment a script starts.</summary>
    public sealed class ExecutionStart
    {
        public string Sql { get; set; }
        public string Server { get; set; }
        public string Database { get; set; }
        public EnvironmentMatch Environment { get; set; }
        /// <summary>Every server the script runs on, when there are more than <see cref="Server"/>.</summary>
        public IReadOnlyList<string> Servers { get; set; }
        /// <summary>The environment of another database on the same connection, for scripts that go there by name; any thread.</summary>
        public Func<string, EnvironmentMatch> EnvironmentOf { get; set; }
        /// <summary>The environment of another server and database (null when not known), for linked servers the script names.</summary>
        public Func<string, string, EnvironmentMatch> EnvironmentOn { get; set; }
        public string Document { get; set; }
        /// <summary>Runs from the moment this object is made, so make it when the script starts.</summary>
        internal Stopwatch Clock { get; } = Stopwatch.StartNew();
        internal DateTime StartUtc { get; } = DateTime.UtcNow;
    }

    /// <summary>How it ended, as far as SSMS says.</summary>
    public sealed class ExecutionEnd
    {
        public ExecutionStatus Status { get; set; } = ExecutionStatus.Unknown;
        public long? Rows { get; set; }
        public string Error { get; set; }
    }

    /// <summary>Turns "started" and "completed" of query windows into history entries. Its members only take notes and return at once;
    /// redaction and all disk work happen on one background thread, and nothing that goes wrong there reaches the caller.</summary>
    public sealed class QueryHistoryRecorder : IDisposable
    {
        private const int MaxQueued = 500;
        /// <summary>Longer than this and even looking for secrets would take too long.</summary>
        public const int MaxSqlLength = 32 * 1024 * 1024;
        private const int CleanupEvery = 100;
        private static readonly TimeSpan DuplicateWindow = TimeSpan.FromMilliseconds(200);

        private readonly QueryHistoryStore _store;
        private readonly Func<QueryHistoryOptions> _options;
        private readonly Action<string, Exception> _log;
        private readonly Func<string, bool> _isAlive;
        private readonly string _owner;
        private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>(MaxQueued);
        private readonly Thread _worker;
        private readonly object _gate = new object();
        // One query window runs one script at a time, so its running execution is found by the window.
        private readonly Dictionary<object, Execution> _running = new Dictionary<object, Execution>();
        private int _addedSinceCleanup, _failures;
        private volatile bool _disposed;

        /// <summary>After entries changed; on the background thread.</summary>
        public event Action Changed;
        /// <summary>Why the last write failed; null while all is well.</summary>
        public string LastError { get; private set; }

        /// <param name="options">The current settings; called for every execution.</param>
        /// <param name="owner">Names this process in entries that are still running.</param>
        public QueryHistoryRecorder(QueryHistoryStore store, Func<QueryHistoryOptions> options, Action<string, Exception> log, string owner, Func<string, bool> isOwnerAlive)
        {
            _store = store; _options = options; _log = log; _owner = owner; _isAlive = isOwnerAlive;
            _worker = new Thread(Work) { IsBackground = true, Name = "SqlAssist Query History", Priority = ThreadPriority.BelowNormal };
            _worker.Start();
        }

        /// <summary>Call once when recording is on: closes what a crashed SSMS left running and applies the limits.</summary>
        public void Maintain() => Enqueue("Query History cleanup", () =>
        {
            int changed = _store.CloseOrphans(_isAlive) + _store.Cleanup(_options(), DateTime.UtcNow);
            if (changed > 0) Changed?.Invoke();
        });

        /// <param name="window">Identifies the query window.</param>
        /// <returns>False when this execution is not recorded.</returns>
        public bool Started(object window, ExecutionStart start)
        {
            if (_disposed || string.IsNullOrWhiteSpace(start.Sql)) return false;
            lock (_gate)
            {
                if (_running.TryGetValue(window, out var previous))
                {
                    // The same event delivered twice, not a second run: a window cannot start again before it ended.
                    if (previous.Clock.Elapsed < DuplicateWindow && previous.SqlLength == start.Sql.Length && previous.SqlHash == start.Sql.GetHashCode()) return false;
                    // Its end was never reported.
                    _running.Remove(window);
                    Finish(previous, new ExecutionEnd());
                }
                var options = _options();
                if (!options.Allows(start.Server, start.Database, start.Environment)) return false;
                if (start.Sql.Length > MaxSqlLength) { _log("Query History: script too long, not saved", null); return false; }
                var execution = new Execution { Start = start, StartUtc = start.StartUtc, Clock = start.Clock, SqlLength = start.Sql.Length, SqlHash = start.Sql.GetHashCode() };
                _running.Add(window, execution);
                Enqueue("Query History write", () => Write(execution, options));
                return true;
            }
        }

        /// <summary>Does nothing when the start was not recorded, or on a second report of the same end.</summary>
        public void Completed(object window, ExecutionEnd end)
        {
            lock (_gate)
            {
                if (!_running.TryGetValue(window, out var execution)) return;
                _running.Remove(window);
                Finish(execution, end);
            }
        }

        /// <summary>The window is gone; if something was still running there, its end is unknown.</summary>
        public void Closed(object window) => Completed(window, new ExecutionEnd());

        private void Finish(Execution execution, ExecutionEnd end)
        {
            long duration = execution.Clock.ElapsedMilliseconds;
            DateTime endUtc = execution.StartUtc.AddMilliseconds(duration);
            Enqueue("Query History write", () =>
            {
                if (execution.Id == 0) return;
                if (_options().Keeps(end.Status))
                    _store.Complete(execution.Id, endUtc, duration, end.Status, end.Rows, SensitiveDataRedactor.RedactMessage(end.Error, execution.HadSecrets));
                else _store.Discard(execution.Id);
                Changed?.Invoke();
            });
        }

        private void Write(Execution execution, QueryHistoryOptions options)
        {
            var start = execution.Start;
            if (GoesToExcludedPlace(start, options))
            {
                execution.Start = new ExecutionStart { Sql = "" };
                return;
            }
            var redacted = SensitiveDataRedactor.Redact(start.Sql, options.RedactSensitiveData);
            execution.HadSecrets = redacted.FoundSecrets;
            // The original must not stay in memory for as long as the query runs.
            execution.Start = new ExecutionStart { Sql = "" };
            if (redacted.MustSkip) { _log("Query History: a script with sensitive data was not saved", null); return; }

            string sql = redacted.Text;
            string hash = SensitiveDataRedactor.Hash(sql);
            int limit = options.MaxSqlKilobytes * 1024;
            bool truncated = sql.Length > limit;
            if (truncated) sql = sql.Substring(0, char.IsHighSurrogate(sql[limit - 1]) ? limit - 1 : limit);
            execution.Id = _store.Add(new QueryHistoryEntry
            {
                StartUtc = execution.StartUtc, Server = start.Server, Database = start.Database, Environment = start.Environment.Name,
                EnvironmentColor = start.Environment.Profile.Color, IsProduction = start.Environment.IsProduction, Document = start.Document,
                Status = ExecutionStatus.Running, Sql = sql, Hash = hash, IsRedacted = redacted.FoundSecrets, IsTruncated = truncated,
            }, _owner);
            if (++_addedSinceCleanup >= CleanupEvery)
            {
                _addedSinceCleanup = 0;
                _store.Cleanup(options, DateTime.UtcNow);
            }
            Changed?.Invoke();
        }

        /// <summary>The connection's database was checked before the script ran; <c>USE</c>, three-part names and
        /// linked servers lead elsewhere.</summary>
        private static bool GoesToExcludedPlace(ExecutionStart start, QueryHistoryOptions options)
        {
            if (!options.ExcludeProduction && options.ExcludedDatabases.Count == 0 && options.ExcludedServers.Count == 0) return false;
            var servers = start.Servers == null || start.Servers.Count == 0 ? new[] { start.Server } : start.Servers;
            foreach (string database in SqlAssist.Core.Sql.SqlUseStatement.DatabasesNamedIn(start.Sql))
            {
                var environment = start.EnvironmentOf?.Invoke(database) ?? start.Environment;
                foreach (string server in servers)
                    if (!options.Allows(server, database, environment)) return true;
            }
            foreach (var linked in SqlAssist.Core.Sql.SqlUseStatement.LinkedServersNamedIn(start.Sql))
                // An exclusion that cannot be checked counts as met.
                if ((linked.Value == null && options.ExcludedDatabases.Count > 0) || !options.Allows(linked.Key, linked.Value, start.EnvironmentOn?.Invoke(linked.Key, linked.Value) ?? start.Environment)) return true;
            return false;
        }

        private void Enqueue(string what, Action work)
        {
            Action guarded = () =>
            {
                try
                {
                    work();
                    LastError = null;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    // A full disk or a locked file fails for every query: say so, but do not fill the log.
                    if (_failures++ < 20) _log(what, ex);
                }
            };
            // Never waits: losing an entry is better than holding up SSMS.
            try
            {
                if (!_queue.TryAdd(guarded) && _failures++ < 20) _log("Query History: queue full, entry dropped", null);
            }
            catch (InvalidOperationException)
            {
                // Closing down.
            }
        }

        private void Work()
        {
            foreach (var work in _queue.GetConsumingEnumerable()) work();
        }

        /// <summary>Waits until everything queued so far is on disk.</summary>
        public bool Flush(TimeSpan timeout)
        {
            var done = new ManualResetEventSlim();
            Enqueue("Query History flush", done.Set);
            return done.Wait(timeout);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_gate)
            {
                foreach (var execution in _running.Values) Finish(execution, new ExecutionEnd());
                _running.Clear();
            }
            _queue.CompleteAdding();
            // SSMS is closing: finish quickly or leave the rest.
            _worker.Join(TimeSpan.FromSeconds(1));
        }

        private sealed class Execution
        {
            public ExecutionStart Start;
            public DateTime StartUtc;
            public Stopwatch Clock;
            // The text itself is dropped as soon as it is written.
            public int SqlLength, SqlHash;
            // Only touched by the background thread.
            public long Id;
            public bool HadSecrets;
        }
    }
}
