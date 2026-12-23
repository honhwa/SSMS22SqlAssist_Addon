using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SqlAssist.Core.Environments;
using SqlAssist.Core.History;
using SqlAssist.Core.Settings;

// A stand-in with the names SSMS uses, so the reflection and the event plumbing run for real. It says nothing about SSMS's own timing.
namespace Microsoft.SqlServer.Management.UI.VSIntegration.Editors
{
    internal sealed class ConnectionInfo { public string ServerName { get; set; } }
    internal sealed class TextSpan { public string Text { get; set; } }
    internal sealed class Exec { internal TextSpan textSpan; }
    [Flags] internal enum ExecResult { Success = 1, Failure = 2, Cancel = 4 }
    internal sealed class CompletedArgs : EventArgs { public ExecResult ExecutionResult { get; set; } }
    internal delegate void CompletedHandler(object sender, CompletedArgs e);
    internal enum States { Connected, Executing, Parsing }
    internal sealed class Status { public States CurrentState { get; set; } }
    internal sealed class Options { public bool ParseOnly { get; set; } public bool WithNoExec { get; set; } public bool WithEstimatedShowPlan { get; set; } }
    internal sealed class Buffer { public string Text = ""; public int TextLength => Text.Length; public string GetText(int start, int length) => Text.Substring(start, length); }
    internal sealed class MessagesView { public Buffer TextBuffer { get; } = new Buffer(); }
    internal sealed class MessagesPage { internal MessagesView textView = new MessagesView(); }

    internal sealed class Results
    {
        internal Exec m_sqlExec = new Exec();
        internal bool m_hadErrorsDuringExecution;
        internal MessagesPage m_textMessagesPage = new MessagesPage();
        public long RowsAffected { get; set; }
        public Options SqlExecutionOptions { get; } = new Options();
        public event EventHandler ScriptExecutionStarted;
        public event CompletedHandler ScriptExecutionCompleted;
        public void Start(string sql) { ScriptExecutionStarted?.Invoke(this, EventArgs.Empty); m_sqlExec.textSpan = new TextSpan { Text = sql }; }
        public void Complete(ExecResult result) => ScriptExecutionCompleted?.Invoke(this, new CompletedArgs { ExecutionResult = result });
        public int Listeners => (ScriptExecutionStarted?.GetInvocationList().Length ?? 0) + (ScriptExecutionCompleted?.GetInvocationList().Length ?? 0);
    }

    internal sealed class FakeConnection : IDbConnection
    {
        public string Database { get; set; }
        public string ConnectionString { get => throw new InvalidOperationException("The connection string must never be read"); set { } }
        public int ConnectionTimeout => 0;
        public ConnectionState State => ConnectionState.Open;
        public IDbTransaction BeginTransaction() => throw new NotSupportedException();
        public IDbTransaction BeginTransaction(IsolationLevel il) => throw new NotSupportedException();
        public void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public void Close() { }
        public IDbCommand CreateCommand() => throw new InvalidOperationException("The indicator must not run SQL");
        public void Dispose() { }
        public void Open() => throw new InvalidOperationException("The indicator must not open a connection");
    }

    internal class ScriptAndResultsEditorControl : System.Windows.Forms.Control
    {
        protected List<ConnectionInfo> m_connectionInfoList = new List<ConnectionInfo>();
        protected IDbConnection m_connection;
        protected Status statusBarManager = new Status();
        public bool IsConnected => m_connection != null;
        public string Moniker { get; set; }
        public event EventHandler<EventArgs> ConnectionChanged;
        public event EventHandler ConnectionDisconnected;
        public event EventHandler NewConnectionForScript;
        public Status Status => statusBarManager;
        public void Connect(string server, string database)
        {
            m_connectionInfoList = new List<ConnectionInfo> { new ConnectionInfo { ServerName = server } };
            m_connection = new FakeConnection { Database = database };
            NewConnectionForScript?.Invoke(this, EventArgs.Empty);
        }
        public void UseDatabase(string database) { ((FakeConnection)m_connection).Database = database; ConnectionChanged?.Invoke(this, EventArgs.Empty); }
        public void Disconnect() { m_connection = null; ConnectionDisconnected?.Invoke(this, EventArgs.Empty); }
        public int Listeners => (ConnectionChanged?.GetInvocationList().Length ?? 0) + (ConnectionDisconnected?.GetInvocationList().Length ?? 0) + (NewConnectionForScript?.GetInvocationList().Length ?? 0);
    }

    internal sealed class SqlScriptEditorControl : ScriptAndResultsEditorControl
    {
        internal Results m_sqlResultsControl = new Results();
    }
}

internal static class HistoryAndEnvironmentChecks
{
    private static readonly Assembly Extension = typeof(SqlAssist.SqlAssistPackage).Assembly;
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static QueryHistoryStore _store;

    public static void Run(Application app, string temporary, Action<Func<bool>> pumpUntil, Action<bool> setTheme)
    {
        var service = Extension.GetType("SqlAssist.History.QueryHistoryService");
        _store = new QueryHistoryStore(Path.Combine(temporary, "history"));
        service.GetProperty("Store", Any).SetValue(null, _store);   // never the user's own history
        service.GetMethod("Hook", Any).Invoke(null, null);
        try
        {
            CheckQueryWindows(pumpUntil);
            CheckHistoryWindow(pumpUntil, setTheme);
            CheckOptions(pumpUntil, setTheme);
        }
        finally { service.GetMethod("Stop", Any).Invoke(null, null); }
    }

    private static SqlAssistSettings Load() => (SqlAssistSettings)Extension.GetType("SqlAssist.Settings.SettingsProvider").GetMethod("Load", Any).Invoke(null, null);
    private static void Save(SqlAssistSettings settings) => Extension.GetType("SqlAssist.Settings.SettingsProvider").GetMethod("Save", Any).Invoke(null, new object[] { settings });
    private static void Require(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); }
    private static T Field<T>(object target, string name) => (T)target.GetType().GetField(name, Any).GetValue(target);
    private static int Count() => _store.Search(new QueryHistoryFilter(), default).Total;

    private static void CheckQueryWindows(Action<Func<bool>> pumpUntil)
    {
        var type = Extension.GetType("SqlAssist.Connection.QueryWindow");
        object Watch(Microsoft.SqlServer.Management.UI.VSIntegration.Editors.SqlScriptEditorControl control) =>
            type.GetConstructors(Any).Single(c => !c.IsStatic).Invoke(new object[] { control });
        object State(object window) => type.GetProperty("State", Any).GetValue(window);
        T Of<T>(object window, string name) => (T)State(window).GetType().GetProperty(name, Any).GetValue(State(window));

        var first = new Microsoft.SqlServer.Management.UI.VSIntegration.Editors.SqlScriptEditorControl { Moniker = @"C:\work\first.sql" };
        var second = new Microsoft.SqlServer.Management.UI.VSIntegration.Editors.SqlScriptEditorControl();
        object a = Watch(first), b = Watch(second);
        Require(!Of<bool>(a, "IsConnected") && Of<bool>(a, "IsReadable"), "A new query window is disconnected, not unknown");
        first.Connect("SQL-DEV-01", "Emp_DEV");
        second.Connect("SQL-PROD-01", "Emp");
        pumpUntil(() => Of<string>(a, "Server") == "SQL-DEV-01" && Of<string>(b, "Server") == "SQL-PROD-01");
        first.UseDatabase("Other");
        pumpUntil(() => Of<string>(a, "Database") == "Other");
        Require(Of<string>(b, "Database") == "Emp", "Another window's USE does not change this one");

        // Off by default.
        first.m_sqlResultsControl.Start("SELECT 'off'"); first.m_sqlResultsControl.Complete(Microsoft.SqlServer.Management.UI.VSIntegration.Editors.ExecResult.Success);
        Require(Count() == 0, "Nothing is recorded before the user turns history on");

        var settings = Load();
        settings.History.Enabled = true;
        settings.History.ExcludeProduction = true;
        settings.Environments.Rules.Insert(0, new EnvironmentRule { ServerPattern = "SQL-PROD-*", Environment = "PROD" });
        settings.Environments.Rules.Insert(1, new EnvironmentRule { ServerPattern = "SQL-DEV-*", Environment = "DEV" });
        Save(settings);

        var success = Microsoft.SqlServer.Management.UI.VSIntegration.Editors.ExecResult.Success;
        first.m_sqlResultsControl.RowsAffected = 3;
        first.m_sqlResultsControl.Start("SELECT 'recorded'"); first.m_sqlResultsControl.Complete(success);
        pumpUntil(() => Count() == 1 && _store.Search(new QueryHistoryFilter(), default).Entries[0].Status == ExecutionStatus.Success);
        var entry = _store.Search(new QueryHistoryFilter(), default).Entries[0];
        Require(entry.Sql == "SELECT 'recorded'" && entry.Server == "SQL-DEV-01" && entry.Database == "Other" && entry.Environment == "DEV" && entry.Rows == 3 && entry.Document == "first.sql",
            "An execution is recorded with its own window's text, connection and environment");

        second.m_sqlResultsControl.Start("SELECT 'production'"); second.m_sqlResultsControl.Complete(success);
        first.Status.CurrentState = Microsoft.SqlServer.Management.UI.VSIntegration.Editors.States.Parsing;
        first.m_sqlResultsControl.Start("SELECT 'parse'"); first.m_sqlResultsControl.Complete(success);
        first.Status.CurrentState = Microsoft.SqlServer.Management.UI.VSIntegration.Editors.States.Executing;
        first.m_sqlResultsControl.SqlExecutionOptions.WithEstimatedShowPlan = true;
        first.m_sqlResultsControl.Start("SELECT 'plan'"); first.m_sqlResultsControl.Complete(success);
        first.m_sqlResultsControl.SqlExecutionOptions.WithEstimatedShowPlan = false;
        first.m_sqlResultsControl.m_hadErrorsDuringExecution = true;
        first.m_sqlResultsControl.m_textMessagesPage.textView.TextBuffer.Text = "printed\r\nMsg 208, Level 16, State 1, Line 1\r\nInvalid object name 'x'.\r\n";
        first.m_sqlResultsControl.Start("SELECT * FROM x"); first.m_sqlResultsControl.Complete(success);
        pumpUntil(() => _store.Search(new QueryHistoryFilter { Status = ExecutionStatus.Failed }, default).Total == 1);
        Require(Count() == 2, "Excluded production, Parse and an estimated plan are not recorded");
        var failed = _store.Search(new QueryHistoryFilter { Status = ExecutionStatus.Failed }, default).Entries[0];
        Require(_store.Get(failed.Id).Error == "Msg 208, Level 16, State 1, Line 1\nInvalid object name 'x'.", "A failed run keeps the server's message only");

        // The file changed by hand or by another SSMS: noticed in the background, without a Save here.
        string path = (string)Extension.GetType("SqlAssist.Settings.SettingsProvider").GetField("FilePath", Any).GetValue(null);
        string original = File.ReadAllText(path);
        var history = Extension.GetType("SqlAssist.Settings.SettingsProvider").GetProperty("History", Any);
        File.WriteAllText(path, original.Replace("MaxEntries=\"10000\"", "MaxEntries=\"777\""));
        pumpUntil(() => ((QueryHistoryOptions)history.GetValue(null)).MaxEntries == 777);
        File.WriteAllText(path, original);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        pumpUntil(() => ((QueryHistoryOptions)history.GetValue(null)).MaxEntries == 10000);

        first.Disconnect();
        pumpUntil(() => !Of<bool>(a, "IsConnected"));
        Require(first.Listeners == 3 && first.m_sqlResultsControl.Listeners == 2, "Each event has one listener");
        first.Dispose(); second.Dispose();
        Require(first.Listeners == 0 && first.m_sqlResultsControl.Listeners == 0, "A closed query window has no listeners left");
    }

    private static void Seed()
    {
        _store.Clear();
        var random = new Random(1);
        var places = new[] { ("SQL-DEV-01", "EMP_DEV", "DEV", "#22C55E", false), ("SQL-UAT-01", "EMP_UAT", "UAT", "#F59E0B", false), ("SQL-PROD-01", "Employee", "PROD", "#EF4444", true) };
        for (int i = 0; i < 450; i++)
        {
            var (server, database, environment, color, production) = places[i % 3];
            string sql = i % 5 == 0 ? "UPDATE dbo.Employee SET Active = 1 -- เปิดใช้\nWHERE EmployeeId = " + i : "SELECT EmployeeId, EmployeeName\nFROM dbo.Employee\nWHERE Name = N'สมชาย' AND EmployeeId = " + i % 7;
            var start = DateTime.UtcNow.AddSeconds(-i);
            long id = _store.Add(new QueryHistoryEntry { StartUtc = start, Server = server, Database = database, Environment = environment, EnvironmentColor = color, IsProduction = production, Document = "SQLQuery" + i % 4 + ".sql", Sql = sql, Hash = SensitiveDataRedactor.Hash(sql) }, "test");
            long duration = random.Next(5, 4000);
            _store.Complete(id, start.AddMilliseconds(duration), duration, i % 11 == 0 ? ExecutionStatus.Failed : ExecutionStatus.Success, i % 50, i % 11 == 0 ? "Msg 208, Level 16, State 1, Line 1\nInvalid object name 'x'." : null);
            if (i % 9 == 1) _store.SetFavorite(new[] { id }, true);
            if (i % 13 == 1) _store.SetNote(id, "ใช้ตรวจข้อมูลพนักงาน", "report, hr");
        }
    }

    private static void CheckHistoryWindow(Action<Func<bool>> pumpUntil, Action<bool> setTheme)
    {
        Seed();
        var control = (FrameworkElement)Activator.CreateInstance(Extension.GetType("SqlAssist.History.QueryHistoryControl"), true);
        var window = new Window { Title = "SqlAssist Query History — standalone UI test", Width = 1200, Height = 460, Content = control };
        setTheme(true);
        window.Show();
        var rows = Field<System.Collections.IList>(control, "_rows");
        var grid = Field<DataGrid>(control, "_grid");
        // Entries of the first minutes after midnight belong to yesterday: ask for all of them.
        Field<ComboBox>(control, "_period").SelectedIndex = (int)HistoryPeriod.All;
        pumpUntil(() => rows.Count == 200);
        var preview = Field<RichTextBox>(control, "_preview");
        string PreviewText() => new System.Windows.Documents.TextRange(preview.Document.ContentStart, preview.Document.ContentEnd).Text;
        pumpUntil(() => PreviewText().Contains("dbo.Employee"));
        Require(Field<TextBlock>(control, "_summary").Text.Contains("450"), "The pager tells how many entries there are");
        Require(preview.IsReadOnly, "The SQL preview is read-only");
        window.UpdateLayout();
        Require(Grid.GetColumn(Field<DockPanel>(control, "_previewPane")) == 2, "Wide and low: the preview is beside the list");
        Capture(control, "history-wide-dark");

        window.Width = 420; window.Height = 760;
        pumpUntil(() => Math.Abs(window.ActualWidth - 420) < 2);
        window.UpdateLayout();
        setTheme(false);
        Require(Grid.GetRow(Field<DockPanel>(control, "_previewPane")) == 2, "Narrow: the preview is below the list");
        Require(grid.ActualHeight >= 60 && Field<DockPanel>(control, "_previewPane").ActualHeight >= 40, "List and preview both stay usable at the side");
        Capture(control, "history-narrow-light");

        Field<TextBox>(control, "_search").Text = "UPDATE เปิดใช้";
        pumpUntil(() => rows.Count == 90);
        Field<CheckBox>(control, "_group").IsChecked = true;
        Field<TextBox>(control, "_search").Text = "สมชาย";
        pumpUntil(() => rows.Count == 7);
        Require(Field<DataGridColumn>(control, "_runsColumn").Visibility == Visibility.Visible, "Grouping shows the number of runs");

        // Opened and closed again and again: one subscription at most, none while closed.
        var changed = Extension.GetType("SqlAssist.History.QueryHistoryService").GetField("Changed", Any);
        for (int i = 0; i < 5; i++)
        {
            window.Content = null; Pump();
            Require(changed.GetValue(null) == null, "A closed history window listens to nothing");
            window.Content = control; Pump();
            Require(((Delegate)changed.GetValue(null)).GetInvocationList().Length == 1, "An open history window listens once");
        }
        window.Close();
        Pump();
    }

    private static void CheckOptions(Action<Func<bool>> pumpUntil, Action<bool> setTheme)
    {
        var before = Load();
        var options = (Window)Activator.CreateInstance(Extension.GetType("SqlAssist.Settings.OptionsWindow"), Any, null, new object[] { "Environment Colors" }, null);
        options.Height = 900;
        options.Show();
        options.UpdateLayout();
        var page = Field<object>(options, "_environmentPage");
        Require(((FrameworkElement)page).IsVisible, "Options opens on the page asked for");
        RequireRealLabels(options, "Environment Colors");
        Capture((FrameworkElement)options.Content, "options-environment-light");
        setTheme(true); options.UpdateLayout();
        Capture((FrameworkElement)options.Content, "options-environment-dark");
        Field<TextBox>(page, "_testServer").Text = "SQL-PROD-07";
        page.GetType().GetMethod("Test", Any).Invoke(page, null);
        Require(Field<TextBlock>(page, "_testResult").Text.Contains("PROD (Rule ที่ 1)"), "Test uses the rules on the page");
        foreach (ComboBox box in new[] { Field<ComboBox>(page, "_position"), Field<ComboBox>(page, "_style") })
            for (int i = 0; i < box.Items.Count; i++)
            {
                box.SelectedIndex = i; options.UpdateLayout();
                Require(Texts(Field<Border>(page, "_preview")).Any(t => t.Text.Contains("PRODUCTION")), "Every position and style names the environment in words");
            }
        var history = Field<object>(options, "_historyPage");
        var tabs = (TabControl)LogicalTreeHelper.GetParent(LogicalTreeHelper.GetParent((DependencyObject)LogicalTreeHelper.GetParent((DependencyObject)history)));
        tabs.SelectedIndex = 5; options.UpdateLayout();
        pumpUntil(() => Field<TextBlock>(history, "_size").Text.Contains("KB") || Field<TextBlock>(history, "_size").Text.Contains("MB"));
        RequireRealLabels(options, "Query History options");
        Capture((FrameworkElement)options.Content, "options-history-dark");
        Field<TextBox>(history, "_retention").Text = "0";
        Require(history.GetType().GetMethod("Apply", Any).Invoke(history, new object[] { Load().History }) != null, "A retention of 0 days is refused");
        options.Close();
        Require(Load().ToXml() == before.ToXml(), "Closing Options without saving changes nothing");

        foreach (var (name, arguments) in new[]
        {
            ("EnvironmentRuleWindow", new object[] { new EnvironmentRule { ServerPattern = "SQL-DEV-*", Environment = "DEV" }, new List<string> { "DEV", "PROD" }, "SQL-DEV-01", "x" }),
            ("EnvironmentProfileWindow", new object[] { new EnvironmentProfile { Name = "DEV", Color = "#22C55E" }, new Func<string, bool>(n => false) }),
        })
        {
            var dialog = (Window)Activator.CreateInstance(Extension.GetType("SqlAssist.Settings." + name), Any, null, arguments, null);
            dialog.Show(); dialog.UpdateLayout();
            if (name == "EnvironmentRuleWindow")
            {
                dialog.GetType().GetMethod("Test", Any).Invoke(dialog, null);
                Require(Field<TextBlock>(dialog, "_testResult").Text.StartsWith("✔"), "Test Rule tries the rule being edited");
            }
            dialog.UpdateLayout();
            RequireRealLabels(dialog, name);
            Capture((FrameworkElement)dialog.Content, name + "-dark");
            dialog.Close();
        }
    }

    /// <summary>A control handed to a template made for text shows its type name; no page may do that.</summary>
    private static void RequireRealLabels(DependencyObject root, string where) =>
        Require(!Texts(root).Any(t => t.Text.Contains("System.Windows.")), where + ": a label shows a type name instead of its text");

    private static IEnumerable<TextBlock> Texts(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock text) yield return text;
            foreach (var deeper in Texts(child)) yield return deeper;
        }
    }

    private static void Pump()
    {
        var frame = new DispatcherFrame();
#pragma warning disable VSTHRD001, VSTHRD110 // Test-only WPF message pump.
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
#pragma warning restore VSTHRD001, VSTHRD110
        Dispatcher.PushFrame(frame);
    }

    /// <summary>With SQLASSIST_TEST_CAPTURE set to a folder, writes what was drawn there for a person to look at.</summary>
    internal static void Capture(FrameworkElement element, string name)
    {
        string folder = Environment.GetEnvironmentVariable("SQLASSIST_TEST_CAPTURE");
        if (string.IsNullOrEmpty(folder)) return;
        Pump();
        var size = new Size(element.ActualWidth, element.ActualHeight);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle((Brush)Application.Current.Resources[Microsoft.VisualStudio.PlatformUI.EnvironmentColors.ToolWindowBackgroundBrushKey], null, new Rect(size));
            drawing.DrawRectangle(new VisualBrush(element) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(size));
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(size.Width * 1.25), (int)Math.Ceiling(size.Height * 1.25), 120, 120, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(Path.Combine(folder, name + ".png"))) encoder.Save(file);
    }
}
