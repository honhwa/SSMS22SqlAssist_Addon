using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.Shell;
using SqlAssist.Connection;
using SqlAssist.Core.History;
using SqlAssist.Settings;

namespace SqlAssist.History
{
    /// <summary>Connects the query windows' executions to Core's recorder. Does nothing at all until the user turns Query History on.
    /// The entries stay in a file on this computer; nothing here or in the History window sends them anywhere.</summary>
    internal static class QueryHistoryService
    {
        private static readonly ConditionalWeakTable<QueryWindow, Pending> Starting = new ConditionalWeakTable<QueryWindow, Pending>();
        private static readonly object Gate = new object();
        private static QueryHistoryRecorder _recorder;
        private static bool _stopped, _hooked;

        /// <summary>Not readonly for the standalone UI test, which must never touch the user's own history.</summary>
        public static QueryHistoryStore Store { get; private set; } = new QueryHistoryStore(Log.Directory);

        /// <summary>Entries changed; may come on any thread.</summary>
        public static event Action Changed;

        /// <summary>Why the last entry could not be saved; null while all is well.</summary>
        public static string LastError => _recorder?.LastError;

        /// <summary>Follow the query windows from now on. Called once from each of the places that can be first; UI thread.</summary>
        public static void Hook()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_hooked) return;
            _hooked = true;
            QueryWindow.ExecutionStarted += OnStarted;
            QueryWindow.ExecutionCompleted += OnCompleted;
            QueryWindow.WindowClosed += OnClosed;
            SettingsProvider.Saved += Apply;
            Apply();
        }

        /// <summary>Starts the background writer once history is on; it stays for the session and simply gets nothing to do when it is off.</summary>
        private static void Apply()
        {
            try { if (SettingsProvider.History.Enabled) Recorder()?.Maintain(); }
            catch (Exception ex) { Log.Error("Query History", ex); }
        }

        public static void NotifyChanged() => Changed?.Invoke();

        /// <summary>SSMS is closing: finish what is queued, briefly.</summary>
        public static void Stop()
        {
            QueryHistoryRecorder recorder;
            lock (Gate)
            {
                _stopped = true;
                recorder = _recorder;
                _recorder = null;
            }
            try { recorder?.Dispose(); }
            catch (Exception ex) { Log.Error("Query History: closing", ex); }
        }

        private static QueryHistoryRecorder Recorder()
        {
            lock (Gate)
            {
                if (_recorder == null && !_stopped)
                {
                    string owner;
                    using (var process = Process.GetCurrentProcess()) owner = OwnerOf(process);
                    // The messages here name the step that failed, never the SQL.
                    _recorder = new QueryHistoryRecorder(Store, () => SettingsProvider.History,
                        (message, ex) => { if (ex == null) Log.Info(message); else Log.Error(message, ex); }, owner, IsAlive);
                    _recorder.Changed += NotifyChanged;
                    _recorder.Maintain();
                }
                return _recorder;
            }
        }

        private static string OwnerOf(Process process) =>
            process.Id.ToString(CultureInfo.InvariantCulture) + ":" + process.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);

        /// <summary>Whether the SSMS that wrote a still-running entry is there. In doubt it is: its entry must not be closed under it.</summary>
        private static bool IsAlive(string owner)
        {
            if (owner == null || !int.TryParse(owner.Split(':')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int id)) return false;
            try
            {
                using (var process = Process.GetProcessById(id)) return OwnerOf(process) == owner;
            }
            catch (ArgumentException) { return false; }           // no such process
            catch (InvalidOperationException) { return false; }   // it just ended
            catch (System.ComponentModel.Win32Exception) { return true; }
        }

        private static void OnStarted(QueryWindow window)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var options = SettingsProvider.History;
            if (!options.Enabled || Starting.TryGetValue(window, out _) || !window.ReallyExecutes()) return;
            window.Refresh();
            var state = window.State;
            var resolver = SettingsProvider.GetEnvironments(out _);
            var environment = state.IsReadable && state.IsConnected ? resolver.ResolveAll(state.Servers, state.Database) : resolver.Unknown;
            // An exclusion that cannot be checked counts as met.
            if (state.Servers.Count == 0 && (options.ExcludeProduction || options.ExcludedServers.Count > 0)) return;
            if (state.Database == null && options.ExcludedDatabases.Count > 0) return;
            // One excluded server is enough to leave out a multi-server query.
            if (state.Servers.Any(server => !options.Allows(server, state.Database, environment))) return;
            var pending = new Pending
            {
                Start = new ExecutionStart
                {
                    Server = state.Server,
                    Database = state.Database,
                    Environment = environment,
                    Servers = state.Servers,
                    EnvironmentOf = database => resolver.ResolveAll(state.Servers, database),
                    EnvironmentOn = resolver.Resolve,
                    Document = window.DocumentName(),
                },
            };
            Starting.Add(window, pending);
            // SSMS hands the text to its execution right after this event, so it is read one step later, or at the end if that comes first.
#pragma warning disable VSSDK007
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(alwaysYield: true);
                try { Submit(window); }
                catch (Exception ex) { Log.Error("Query History: start", ex); }
            }).FileAndForget("SqlAssist/QueryHistory");
#pragma warning restore VSSDK007
        }

        private static void Submit(QueryWindow window)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!Starting.TryGetValue(window, out var pending)) return;
            Starting.Remove(window);
            pending.Start.Sql = window.ExecutedText();
            Recorder()?.Started(window, pending.Start);
        }

        private static void OnCompleted(QueryWindow window, int? result)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Submit(window);   // first: it is what makes the recorder when this is the first query recorded
            if (_recorder == null) return;
            var status = ExecutionOutcome.Status(result, window.HadErrors());
            _recorder.Completed(window, new ExecutionEnd
            {
                Status = status,
                Rows = window.Rows(),
                Error = status == ExecutionStatus.Failed ? window.Errors() : null,
            });
        }

        private static void OnClosed(QueryWindow window)
        {
            Starting.Remove(window);
            _recorder?.Closed(window);
        }

        private sealed class Pending { public ExecutionStart Start; }
    }
}
