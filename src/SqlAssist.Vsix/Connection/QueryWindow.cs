using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using SqlAssist.Core.History;

namespace SqlAssist.Connection
{
    /// <summary>Where one query window is connected, as SSMS itself holds it. No credentials and no connection string.</summary>
    internal sealed class QueryWindowState
    {
        /// <summary>False: SSMS could not be read, so neither "connected" nor "disconnected" can be said.</summary>
        public bool IsReadable { get; set; }
        public bool IsConnected { get; set; }
        /// <summary>More than one in a multi-server query window.</summary>
        public IReadOnlyList<string> Servers { get; set; } = new string[0];
        /// <summary>The connection's current database, so it follows an executed USE.</summary>
        public string Database { get; set; }

        public string Server => string.Join(", ", Servers);

        public bool SameAs(QueryWindowState other) => other != null && IsReadable == other.IsReadable && IsConnected == other.IsConnected
            && Database == other.Database && Servers.SequenceEqual(other.Servers);
    }

    /// <summary>One SSMS query window (SQLEditors' SqlScriptEditorControl): its connection and its executions, told by that window's own
    /// events. There is no public API for them, so everything goes by reflection (<see cref="SsmsMembers"/>). Nothing is polled, no
    /// connection is opened and no SQL is run. One object per window, however many views it is split into. UI thread only.</summary>
    internal sealed class QueryWindow
    {
        private const string ControlType = "Microsoft.SqlServer.Management.UI.VSIntegration.Editors.SqlScriptEditorControl";
        private static readonly ConditionalWeakTable<Control, QueryWindow> Known = new ConditionalWeakTable<Control, QueryWindow>();

        private readonly Control _control;
        private readonly List<Action> _unsubscribe = new List<Action>();
        private object _results;
        private bool _refreshing, _closed;

        private QueryWindow(Control control)
        {
            _control = control;
            State = Read();
            foreach (string name in new[] { "ConnectionChanged", "ConnectionDisconnected", "NewConnectionForScript" })
                Add(SsmsMembers.Subscribe(control, name, OnConnectionEvent));
            control.Disposed += OnDisposed;
            WatchExecutions();
        }

        /// <summary>The state last read; replaced, never changed.</summary>
        public QueryWindowState State { get; private set; }
        public event Action StateChanged;
        public event Action Closed;

        /// <summary>A script is about to run in some query window, after SSMS (and SQL Safety) let it through.</summary>
        public static event Action<QueryWindow> ExecutionStarted;
        /// <summary>It ended: SSMS's result flags, or null when unreadable.</summary>
        public static event Action<QueryWindow, int?> ExecutionCompleted;
        /// <summary>The window is gone, whether or not something was still running in it.</summary>
        public static event Action<QueryWindow> WindowClosed;

        /// <summary>The query window an editor view belongs to; null while the view is not on screen yet, or when it is not an SSMS query window.</summary>
        public static QueryWindow Find(IWpfTextView view)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if (view.IsClosed || !(PresentationSource.FromVisual(view.VisualElement) is HwndSource source)) return null;
                // The editor is hosted in SSMS's WinForms control: walk up from the view's own window.
                for (var control = Control.FromChildHandle(source.Handle); control != null; control = control.Parent)
                    if (SsmsMembers.Is(control, ControlType))
                        return control.IsDisposed ? null : Known.GetValue(control, c => new QueryWindow(c));
            }
            catch (Exception ex)
            {
                Log.Error("Finding the query window of an editor", ex);
            }
            return null;
        }

        /// <summary>Reads the connection again, for moments SSMS raises no event for (a connection lost while nothing ran).</summary>
        public void Refresh()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_closed) return;
            try
            {
                WatchExecutions();
                var next = Read();
                if (next.SameAs(State)) return;
                State = next;
                StateChanged?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error("Reading a query window's connection", ex);
            }
        }

        private QueryWindowState Read()
        {
            object connected = SsmsMembers.Property(_control, "IsConnected");
            if (!(connected is bool isConnected)) return new QueryWindowState();
            if (!isConnected) return new QueryWindowState { IsReadable = true };
            var servers = new List<string>();
            if (SsmsMembers.Field(_control, "m_connectionInfoList") is IEnumerable infos)
                foreach (object info in infos)
                {
                    // Several servers of which one cannot be named: what is known of the others says nothing about it.
                    if (!(SsmsMembers.Property(info, "ServerName") is string name) || name.Length == 0) return new QueryWindowState();
                    servers.Add(name);
                }
            string database = null;
            // The live connection knows where USE went; the connection info only knows where the window started.
            if (SsmsMembers.Field(_control, "m_connection") is System.Data.IDbConnection connection)
            {
                try { database = connection.Database; }
                catch (Exception ex) { Log.Info("Query window database not readable: " + ex.GetType().Name); }
            }
            return new QueryWindowState { IsReadable = true, IsConnected = true, Servers = servers, Database = string.IsNullOrEmpty(database) ? null : database };
        }

        /// <summary>What the last started execution runs, exactly as SSMS took it (the selection, or everything).</summary>
        public string ExecutedText()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            object span = SsmsMembers.Field(SsmsMembers.Field(_results, "m_sqlExec"), "textSpan") ?? SsmsMembers.Call(_control, "GetSelectedTextSpan");
            return SsmsMembers.Property(span, "Text") as string;
        }

        /// <summary>False for Parse, an estimated plan and SET PARSEONLY / NOEXEC: SSMS goes through the same steps, but nothing runs.</summary>
        public bool ReallyExecutes()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            object state = SsmsMembers.Property(SsmsMembers.Field(_control, "statusBarManager"), "CurrentState");
            if (state?.ToString() == "Parsing") return false;
            object options = SsmsMembers.Property(_results, "SqlExecutionOptions");
            return options == null || !new[] { "ParseOnly", "WithNoExec", "WithEstimatedShowPlan" }.Any(name => SsmsMembers.Property(options, name) is true);
        }

        public bool? HadErrors() => SsmsMembers.Field(_results, "m_hadErrorsDuringExecution") as bool?;

        /// <summary>SSMS's total over all batches; null when it has none.</summary>
        public long? Rows() => SsmsMembers.Property(_results, "RowsAffected") is long rows && rows >= 0 ? rows : (long?)null;

        /// <summary>The server's error messages from the Messages tab; null when there are none, or with Results to Text.</summary>
        public string Errors()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            object view = SsmsMembers.Field(SsmsMembers.Field(_results, "m_textMessagesPage"), "textView");
            object buffer = SsmsMembers.Property(view, "TextBuffer");
            if (!(SsmsMembers.Property(buffer, "TextLength") is int length) || length <= 0) return null;
            return ExecutionOutcome.Errors(SsmsMembers.Call(buffer, "GetText", 0, Math.Min(length, 64 * 1024)) as string);
        }

        public string DocumentName()
        {
            string moniker = SsmsMembers.Property(_control, "Moniker") as string;
            try { return string.IsNullOrEmpty(moniker) ? null : System.IO.Path.GetFileName(moniker); }
            catch (ArgumentException) { return moniker; }
        }

        // The results control may be made after the window, so this is tried again until it is there.
        private void WatchExecutions()
        {
            object results = SsmsMembers.Field(_control, "m_sqlResultsControl");
            if (results == null || ReferenceEquals(results, _results)) return;
            _results = results;
            Add(SsmsMembers.Subscribe(_results, "ScriptExecutionStarted", OnStarted));
            Add(SsmsMembers.Subscribe(_results, "ScriptExecutionCompleted", OnCompleted));
        }

        private void Add(Action unsubscribe)
        {
            if (unsubscribe != null) _unsubscribe.Add(unsubscribe);
        }

        // These run inside SSMS's own code: nothing may be thrown, and the state is read after SSMS has finished with its change.
        private void OnConnectionEvent(object sender, EventArgs e) => RefreshSoon();

        private void RefreshSoon()
        {
            if (_refreshing || _closed) return;
            _refreshing = true;
            try
            {
                // Fire and forget by design: Refresh catches everything itself.
#pragma warning disable VSSDK007
                ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
                {
                    try
                    {
                        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(alwaysYield: true);
                        _refreshing = false;
                        Refresh();
                    }
                    finally
                    {
                        _refreshing = false;
                    }
                }).FileAndForget("SqlAssist/QueryWindow");
#pragma warning restore VSSDK007
            }
            catch (Exception ex)
            {
                _refreshing = false;
                Log.Error("Query window: scheduling", ex);
            }
        }

        private void OnStarted(object sender, EventArgs e)
        {
            OnUiThread("Query window: execution started", () => ExecutionStarted?.Invoke(this));
        }

        private void OnCompleted(object sender, EventArgs e)
        {
            OnUiThread("Query window: execution completed", () =>
            {
                object result = SsmsMembers.Property(e, "ExecutionResult");
                ExecutionCompleted?.Invoke(this, result is Enum ? Convert.ToInt32(result) : (int?)null);
            });
            RefreshSoon();   // USE, or a connection lost while running
        }

        /// <summary>At once when already there, which is what SSMS seems to do; posted otherwise.</summary>
        private static void OnUiThread(string what, Action action)
        {
            void Guarded()
            {
                try { action(); }
                catch (Exception ex) { Log.Error(what, ex); }
            }
            if (ThreadHelper.CheckAccess()) { Guarded(); return; }
#pragma warning disable VSSDK007
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                Guarded();
            }).FileAndForget("SqlAssist/QueryWindow");
#pragma warning restore VSSDK007
        }

        private void OnDisposed(object sender, EventArgs e)
        {
            if (_closed) return;
            _closed = true;
            try
            {
                _control.Disposed -= OnDisposed;
                foreach (var unsubscribe in _unsubscribe)
                {
                    try { unsubscribe(); }
                    catch (Exception ex) { Log.Error("Query window: unsubscribing", ex); }
                }
                _unsubscribe.Clear();
                WindowClosed?.Invoke(this);
                Closed?.Invoke();
            }
            catch (Exception ex) { Log.Error("Query window: closing", ex); }
        }
    }
}
