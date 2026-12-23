using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using SqlAssist.Assistant;
using SqlAssist.Connection;
using SqlAssist.Core.Environments;
using SqlAssist.Core.History;
using SqlAssist.Core.Sql;
using SqlAssist.Editor;
using SqlAssist.Environments;
using SqlAssist.Results;
using SqlAssist.Search;
using SqlAssist.Settings;
using Task = System.Threading.Tasks.Task;

namespace SqlAssist.History
{
    /// <summary>The Query History window: search, look at and reuse what was run. All reading and writing of the history file happens
    /// off the UI thread, one page at a time. Nothing here executes SQL or changes a connection.</summary>
    internal sealed class QueryHistoryControl : DockPanel
    {
        private const string Caption = "SqlAssist: Query History";
        private const int PageSize = 200;
        /// <summary>A longer script is shown up to here; copying and opening always use all of it.</summary>
        private const int PreviewLimit = 60000;
        private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);
        private const string All = "ทั้งหมด";

        private readonly ObservableCollection<HistoryRow> _rows = new ObservableCollection<HistoryRow>();
        private readonly DispatcherTimer _timer;
        private readonly TextBox _search = new TextBox { MinWidth = 140, Padding = new Thickness(8, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "ค้นหาใน SQL, Server, Database, ชื่อเอกสาร, Note และ Tags (ต้องพบทุกคำ)" };
        private readonly ComboBox _server = Filter(130), _database = Filter(130), _environment = Filter(110), _status = Filter(100), _duration = Filter(100), _period = Filter(110);
        private readonly DatePicker _from = new DatePicker { Width = 115, Margin = new Thickness(0, 0, 6, 4) }, _to = new DatePicker { Width = 115, Margin = new Thickness(0, 0, 6, 4) };
        private readonly StackPanel _customRange;
        private readonly CheckBox _favorites = new CheckBox { Content = "Favorites Only", Margin = new Thickness(0, 0, 12, 4), VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox _group = new CheckBox { Content = "Group Similar", Margin = new Thickness(0, 0, 6, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = "รวม SQL ที่เหมือนกันเป็นแถวเดียว พร้อมจำนวนครั้งที่รัน" };
        private readonly Border _notice;
        private readonly TextBlock _noticeText = new TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _enable;
        private readonly DataGrid _grid;
        private readonly DataGridColumn _timeColumn, _durationColumn, _runsColumn;
        private readonly DockPanel _source = new DockPanel { Margin = new Thickness(8, 4, 8, 4), LastChildFill = true };
        private readonly RichTextBox _preview;
        private readonly Grid _split = new Grid();
        private readonly GridSplitter _splitter = new GridSplitter();
        private readonly DockPanel _previewPane = new DockPanel();
        private readonly TextBlock _summary = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Button _previous, _next;
        private readonly List<Button> _selectionButtons = new List<Button>();

        private HistorySort _sort = HistorySort.Newest;
        private int _offset, _total;
        private bool _filling = true, _wide, _stale;
        private CancellationTokenSource _loading, _previewing;

        public QueryHistoryControl()
        {
            Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/SqlAssist;component/Settings/SettingsTheme.xaml", UriKind.Relative) });
            SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            TextElement.SetFontFamily(this, new FontFamily("Segoe UI"));
            LastChildFill = true;

            _timer = new DispatcherTimer { Interval = Debounce };
            _timer.Tick += (s, e) => { _timer.Stop(); Reload(); };

            // Search row
            var searchRow = new DockPanel { Margin = new Thickness(6, 6, 6, 4) };
            foreach (var button in new[] { Command("Options", "เปิดหน้าตั้งค่า Query History", ShowOptions), Command("Refresh", "โหลดรายการใหม่", Reload), Command("Clear", "ล้างคำค้นและตัวกรอง", ClearFilters) })
            {
                button.Margin = new Thickness(4, 0, 0, 0);
                SetDock(button, Dock.Right);
                searchRow.Children.Add(button);
            }
            _search.Height = 26;
            _search.MinHeight = 26;
            _search.TextChanged += (s, e) => Schedule();
            _search.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Down && _rows.Count > 0) { _grid.Focus(); _grid.SelectedIndex = Math.Max(0, _grid.SelectedIndex); e.Handled = true; }
                else if (e.Key == Key.Escape && _search.Text.Length > 0) { _search.Clear(); e.Handled = true; }
            };
            var hint = new TextBlock { Text = "Search SQL…", Opacity = 0.6, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
            _search.TextChanged += (s, e) => hint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetName(_search, "Search SQL");
            var searchBox = new Grid();
            searchBox.Children.Add(_search);
            searchBox.Children.Add(hint);
            searchRow.Children.Add(searchBox);

            // Filters wrap, so the window also works docked at the side.
            var filters = new WrapPanel { Margin = new Thickness(6, 0, 6, 0) };
            void AddFilter(string label, ComboBox box)
            {
                var pair = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 4) };
                pair.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), FontSize = 12 });
                pair.Children.Add(box);
                System.Windows.Automation.AutomationProperties.SetName(box, label);
                box.SelectionChanged += (s, e) => { if (box == _period) _customRange.Visibility = Period == HistoryPeriod.Custom ? Visibility.Visible : Visibility.Collapsed; Schedule(); };
                filters.Children.Add(pair);
            }
            _customRange = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
            Fill(_period, new[] { "Today", "Yesterday", "Last 7 Days", "Last 30 Days", "Custom Range", "All" }, "Today");
            Fill(_status, new[] { All, "OK", "Error", "Cancelled", "Unknown", "Running" }, All);
            Fill(_duration, new[] { All, "≥ 1 s", "≥ 5 s", "≥ 30 s", "≥ 1 min", "≥ 10 min" }, All);
            foreach (var box in new[] { _server, _database, _environment }) Fill(box, new[] { All }, All);
            AddFilter("Server", _server);
            AddFilter("Database", _database);
            AddFilter("Env", _environment);
            AddFilter("Status", _status);
            AddFilter("Duration", _duration);
            AddFilter("Date", _period);
            _from.SelectedDate = DateTime.Today.AddDays(-7);
            _to.SelectedDate = DateTime.Today;
            _from.SelectedDateChanged += (s, e) => Schedule();
            _to.SelectedDateChanged += (s, e) => Schedule();
            _customRange.Children.Add(_from);
            _customRange.Children.Add(_to);
            filters.Children.Add(_customRange);
            _favorites.Click += (s, e) => Schedule();
            _group.Click += (s, e) => Schedule();
            filters.Children.Add(_favorites);
            filters.Children.Add(_group);

            // Off, or not able to save: said here, where the user looks for the missing entries.
            _enable = Command("เปิดใช้งาน", null, Enable);
            _enable.Margin = new Thickness(10, 0, 0, 0);
            var notice = new DockPanel();
            SetDock(_enable, Dock.Right);
            notice.Children.Add(_enable);
            notice.Children.Add(_noticeText);
            _notice = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(6, 2, 6, 6), Child = notice };
            _notice.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);

            // Commands
            var commands = new WrapPanel { Margin = new Thickness(6, 4, 6, 4) };
            void AddCommand(string text, string hint, Action action)
            {
                var button = Command(text, hint, action);
                button.Margin = new Thickness(0, 0, 4, 2);
                commands.Children.Add(button);
                _selectionButtons.Add(button);
            }
            AddCommand("Copy SQL", "Copy SQL ทั้งหมดของรายการที่เลือก (Ctrl+C)", Copy);
            AddCommand("Open New Query", "เปิดในหน้า query ใหม่โดยไม่รัน (ดับเบิลคลิก / Enter)", OpenNewQuery);
            AddCommand("Insert", "แทรกที่ตำแหน่ง cursor ของหน้า query ปัจจุบัน", InsertAtCursor);
            AddCommand("Favorite", "เพิ่ม / เอาออกจากรายการโปรด", ToggleFavorite);
            AddCommand("Note / Tags", "แก้ไข Note และ Tags ของรายการที่เลือก", EditNote);
            AddCommand("Export", "บันทึกรายการที่เลือกเป็น .sql, .json หรือ .csv", Export);
            AddCommand("Delete", "ลบรายการที่เลือก (Delete)", Delete);
            var clearHistory = Command("Clear History", "ลบประวัติทั้งหมด", ClearHistory);
            clearHistory.Margin = new Thickness(0, 0, 4, 2);
            commands.Children.Add(clearHistory);

            var pager = new DockPanel { Margin = new Thickness(0, 0, 6, 4) };
            _next = Command("ถัดไป ›", null, () => Page(PageSize));
            _previous = Command("‹ ก่อนหน้า", null, () => Page(-PageSize));
            foreach (var button in new[] { _next, _previous })
            {
                button.Margin = new Thickness(4, 0, 0, 0);
                SetDock(button, Dock.Right);
                pager.Children.Add(button);
            }
            pager.Children.Add(_summary);

            _grid = BuildGrid(out _timeColumn, out _durationColumn, out _runsColumn);
            _preview = new RichTextBox
            {
                IsReadOnly = true, IsReadOnlyCaretVisible = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, BorderThickness = new Thickness(0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            };
            _preview.SetResourceReference(Control.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            _preview.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            System.Windows.Automation.AutomationProperties.SetName(_preview, "SQL Preview");
            _splitter.SetResourceReference(Control.BackgroundProperty, EnvironmentColors.ToolWindowBorderBrushKey);
            SetDock(_source, Dock.Top);
            _previewPane.Children.Add(_source);
            _previewPane.Children.Add(_preview);
            _split.Children.Add(_grid);
            _split.Children.Add(_splitter);
            _split.Children.Add(_previewPane);
            Arrange(false);
            SizeChanged += (s, e) => Arrange(ActualWidth >= 900 && ActualWidth > ActualHeight * 1.8);

            foreach (var top in new UIElement[] { searchRow, filters, _notice }) { SetDock(top, Dock.Top); Children.Add(top); }
            foreach (var bottom in new UIElement[] { commands, pager }) { SetDock(bottom, Dock.Bottom); Children.Add(bottom); }
            Children.Add(_split);

            ShowPreview(null, null);
            UpdateButtons();
            _filling = false;
            // Subscribed only while on screen: closing and reopening the window must not add up.
            Loaded += (s, e) =>
            {
                QueryHistoryService.Changed -= OnHistoryChanged;
                QueryHistoryService.Changed += OnHistoryChanged;
                SettingsProvider.Saved -= UpdateNotice;
                SettingsProvider.Saved += UpdateNotice;
                UpdateNotice();
                Reload();
            };
            Unloaded += (s, e) =>
            {
                QueryHistoryService.Changed -= OnHistoryChanged;
                SettingsProvider.Saved -= UpdateNotice;
                _timer.Stop();
                _loading?.Cancel();
                _previewing?.Cancel();
            };
            IsVisibleChanged += (s, e) => { if (IsVisible && _stale) Schedule(); };
        }

        public void FocusSearch() => _search.Focus();

        // ----- Filters and loading -----

        private HistoryPeriod Period => (HistoryPeriod)Math.Max(0, _period.SelectedIndex);

        private QueryHistoryFilter CurrentFilter()
        {
            string Name(ComboBox box) => box.SelectedIndex <= 0 ? null : (string)box.SelectedItem;
            var filter = new QueryHistoryFilter
            {
                Text = _search.Text,
                Server = Name(_server), Database = Name(_database), Environment = Name(_environment),
                Status = new ExecutionStatus?[] { null, ExecutionStatus.Success, ExecutionStatus.Failed, ExecutionStatus.Cancelled, ExecutionStatus.Unknown, ExecutionStatus.Running }[Math.Max(0, _status.SelectedIndex)],
                MinDurationMs = new long?[] { null, 1000, 5000, 30000, 60000, 600000 }[Math.Max(0, _duration.SelectedIndex)],
                FavoritesOnly = _favorites.IsChecked == true,
                GroupIdentical = _group.IsChecked == true,
                Sort = _sort, Offset = _offset, Limit = PageSize,
            };
            HistoryPeriods.Apply(filter, Period, DateTime.Now, _from.SelectedDate, _to.SelectedDate);
            return filter;
        }

        /// <summary>A filter changed: back to the first page, shortly after the last change.</summary>
        private void Schedule()
        {
            if (_filling) return;
            _offset = 0;
            _loading?.Cancel();
            _timer.Stop();
            _timer.Start();
        }

        private void ClearFilters()
        {
            _filling = true;
            _search.Clear();
            foreach (var box in new[] { _server, _database, _environment, _status, _duration }) box.SelectedIndex = 0;
            _period.SelectedIndex = (int)HistoryPeriod.Today;
            _favorites.IsChecked = _group.IsChecked = false;
            _filling = false;
            _offset = 0;
            Reload();
        }

        private void Page(int step)
        {
            _offset = Math.Max(0, _offset + step);
            Reload();
        }

        // From the history's background thread.
        private void OnHistoryChanged()
        {
#pragma warning disable VSTHRD001, VSTHRD110 // Fire and forget to the control's own dispatcher; nothing waits for it.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                UpdateNotice();
                _stale = true;
                // Not while the user is on a later page or has rows selected to work on: those would move under the mouse.
                if (IsVisible && _offset == 0 && _grid.SelectedItems.Count <= 1 && !_timer.IsEnabled) _timer.Start();
            }));
#pragma warning restore VSTHRD001, VSTHRD110
        }

        private void Reload() => Run("Query History: load", LoadAsync);

        private async Task LoadAsync()
        {
            _timer.Stop();
            _loading?.Cancel();
            var loading = _loading = new CancellationTokenSource();
            var token = loading.Token;
            var filter = CurrentFilter();
            var store = QueryHistoryService.Store;
            long? selected = Selected.FirstOrDefault()?.Entry.Id;
            try
            {
                var (page, names) = await Task.Run(() =>
                {
                    var result = store.Search(filter, token);
                    // The last page can disappear while it is open (deleted, cleaned up).
                    if (result.Entries.Count == 0 && result.Total > 0)
                    {
                        filter.Offset = (result.Total - 1) / PageSize * PageSize;
                        result = store.Search(filter, token);
                    }
                    return (result, store.Names(token));
                }, token);
                if (token.IsCancellationRequested) return;
                _stale = false;
                _offset = filter.Offset;
                _total = page.Total;
                _filling = true;
                Fill(_server, names.Servers);
                Fill(_database, names.Databases);
                Fill(_environment, names.Environments);
                _filling = false;
                _runsColumn.Visibility = filter.GroupIdentical ? Visibility.Visible : Visibility.Collapsed;
                _rows.Clear();
                foreach (var entry in page.Entries) _rows.Add(new HistoryRow(entry));
                _grid.SelectedItem = _rows.FirstOrDefault(r => r.Entry.Id == selected) ?? _rows.FirstOrDefault();
                _summary.Text = _total == 0 ? "ไม่พบรายการ" : (_offset + 1).ToString("N0") + "–" + (_offset + _rows.Count).ToString("N0") + " จาก " + _total.ToString("N0") + (filter.GroupIdentical ? " กลุ่ม" : " รายการ");
                _previous.IsEnabled = _offset > 0;
                _next.IsEnabled = _offset + _rows.Count < _total;
                UpdateButtons();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Log.Error("Query History: load", ex);
                _summary.Text = "อ่านประวัติไม่สำเร็จ: " + ex.Message;
            }
            catch (Exception) { }   // superseded by a newer load, which reports for itself
            finally
            {
                _filling = false;
                if (_loading == loading) _loading = null;
                loading.Dispose();
            }
        }

        private void UpdateNotice()
        {
            try
            {
                bool enabled = SettingsProvider.History.Enabled;
                string error = QueryHistoryService.LastError, damaged = QueryHistoryService.Store.QuarantinedPath;
                _enable.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
                _noticeText.Text = !enabled
                    ? "Query History ปิดอยู่ ถ้าเปิด SqlAssist จะเก็บ SQL ที่คุณรัน พร้อมเวลา Server Database และผลลัพธ์ว่าสำเร็จหรือไม่ " +
                      "ไว้ในเครื่องนี้เท่านั้น ที่ " + QueryHistoryService.Store.FilePath + " ไม่ส่งออกไปที่ใด รหัสผ่านที่ตรวจพบใน SQL จะถูกปกปิดก่อนบันทึก " +
                      "ปิดหรือล้างได้ทุกเมื่อใน Options"
                    : error != null ? "⚠ บันทึกประวัติไม่สำเร็จ: " + error + " (SSMS และการรัน SQL ไม่ได้รับผลกระทบ)"
                    : damaged != null ? "⚠ ไฟล์ประวัติเดิมเสียหาย จึงเริ่มไฟล์ใหม่ ไฟล์เดิมเก็บไว้ที่ " + damaged : "";
                _notice.Visibility = _noticeText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) { Log.Error("Query History: notice", ex); }
        }

        private void Enable() => Run("Query History: enable", () => Task.Run(() =>
        {
            var settings = SettingsProvider.Load();
            settings.History.Enabled = true;
            SettingsProvider.Save(settings);
        }));

        private void ShowOptions()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            SqlAssistPackage.ShowOptions(OptionsWindow.HistoryPageName);
        }

        // ----- Selection and preview -----

        private List<HistoryRow> Selected => _grid.SelectedItems.OfType<HistoryRow>().ToList();

        private void OnSelectionChanged()
        {
            UpdateButtons();
            Run("Query History: preview", PreviewAsync);
        }

        private async Task PreviewAsync()
        {
            _previewing?.Cancel();
            var row = _grid.SelectedItem as HistoryRow;
            if (row == null) { ShowPreview(null, null); return; }
            var previewing = _previewing = new CancellationTokenSource();
            var token = previewing.Token;
            try
            {
                var entry = await FullAsync(row, token);
                if (!token.IsCancellationRequested) ShowPreview(entry, entry == null ? "-- รายการนี้ถูกลบไปแล้ว" : entry.Sql);
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (_previewing == previewing) _previewing = null;
                previewing.Dispose();
            }
        }

        private static Task<QueryHistoryEntry> FullAsync(HistoryRow row, CancellationToken token = default)
        {
            var store = QueryHistoryService.Store;
            return Task.Run(() => store.Get(row.Entry.Id, token), token);
        }

        private void ShowPreview(QueryHistoryEntry entry, string sql)
        {
            _source.Children.Clear();
            if (entry != null)
            {
                var badge = EnvironmentUi.Badge(entry.Environment ?? EnvironmentSettings.Unknown, entry.EnvironmentColor);
                badge.VerticalAlignment = VerticalAlignment.Top;
                SetDock(badge, Dock.Left);
                _source.Children.Add(badge);
                var text = new StringBuilder(entry.Server ?? "?").Append(" / ").Append(entry.Database ?? "?").Append("  ·  ").Append(entry.StartUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
                if (!string.IsNullOrEmpty(entry.Document)) text.Append("  ·  ").Append(entry.Document);
                if (entry.IsTruncated) text.Append("\n⚠ SQL ยาวเกินขนาดที่กำหนด จึงเก็บไว้เฉพาะส่วนต้น");
                if (entry.IsRedacted) text.Append("\n⚠ ข้อมูลลับถูกแทนด้วย '***'");
                if (!string.IsNullOrEmpty(entry.Error)) text.Append("\n✖ ").Append(entry.Error);
                if (!string.IsNullOrEmpty(entry.Note)) text.Append("\nNote: ").Append(entry.Note);
                _source.Children.Add(new ScrollViewer
                {
                    MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(8, 0, 0, 0),
                    Content = new TextBlock { Text = text.ToString(), TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                });
            }
            var paragraph = new Paragraph { Margin = new Thickness(0) };
            if (sql != null)
            {
                bool cut = sql.Length > PreviewLimit;
                SqlHighlighter.Append(paragraph.Inlines, cut ? sql.Substring(0, PreviewLimit) : sql);
                if (cut) paragraph.Inlines.Add(new Run("\n\n… แสดงเฉพาะส่วนต้น (Copy และ Open New Query ได้ SQL ครบ)") { FontStyle = FontStyles.Italic });
            }
            _preview.Document = new FlowDocument(paragraph) { PagePadding = new Thickness(6), PageWidth = 4000 };
        }

        private void UpdateButtons()
        {
            bool any = _grid.SelectedItems.Count > 0;
            foreach (var button in _selectionButtons) button.IsEnabled = any;
        }

        // ----- Commands -----

        private void Copy() => Run("Query History: copy", async () =>
        {
            var parts = new List<string>();
            foreach (var row in InGridOrder())
            {
                var entry = await FullAsync(row);
                if (entry != null) parts.Add(entry.Sql);
            }
            if (parts.Count == 0) return;
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            ScriptDelivery.Send(string.Join("\r\nGO\r\n\r\n", parts), ScriptTarget.Clipboard, "SQL from Query History", Caption);
        });

        private void OpenNewQuery() => Run("Query History: open", async () =>
        {
            if (!(_grid.SelectedItem is HistoryRow row)) return;
            var entry = await FullAsync(row);
            if (entry == null) { Reload(); return; }
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            // The new window gets the connection of the query window in use, never the one the entry came from.
            var active = ActiveConnection.TryGet();
            var target = active ?? ActiveConnection.TryGetForToolWindow();
            string server = target?.Server, database = target?.Database, note = null;
            IReadOnlyList<string> servers = target == null ? null : new[] { target.Server };
            if (target == null)
            {
                // Not a connection SqlAssist can pass on (Entra ID), or none: SSMS decides, most likely the window in use.
                var view = ActiveSqlEditor.Find();
                var window = view == null ? null : QueryWindow.Find(view);
                window?.Refresh();
                if (window?.State.IsConnected == true)
                {
                    server = window.State.Server; database = window.State.Database; servers = window.State.Servers;
                    note = "SqlAssist ส่งต่อ connection ของหน้าปัจจุบันให้ไม่ได้ SSMS จะเป็นผู้เลือก connection ตรวจดูก่อนรัน";
                }
            }
            else if (active == null)
                note = "ไม่มีหน้า query ที่เชื่อมต่ออยู่ จะใช้ connection ล่าสุดที่เคยใช้: " + target.Server + " / " + (target.Database ?? "?");
            if (!Confirm(entry, server, database, servers, "เปิดในหน้า query ใหม่ (ไม่รัน) ต่อหรือไม่?", note)) return;
            string error = SsmsNavigator.OpenQueryWindow(target?.UiConnectionInfo, entry.Sql);
            if (error != null) Tell("เปิดหน้า query ใหม่ไม่สำเร็จ: " + error, MessageBoxImage.Warning);
        });

        private void InsertAtCursor() => Run("Query History: insert", async () =>
        {
            if (!(_grid.SelectedItem is HistoryRow row)) return;
            var entry = await FullAsync(row);
            if (entry == null) { Reload(); return; }
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var view = ActiveSqlEditor.Find();
            if (view == null) { Tell("เปิดหน้า SQL query ที่ต้องการแทรกก่อน", MessageBoxImage.Information); return; }
            var window = QueryWindow.Find(view);
            window?.Refresh();
            var state = window?.State;
            bool connected = state != null && state.IsConnected;
            if (!Confirm(entry, connected ? state.Server : null, connected ? state.Database : null, state?.Servers, "แทรกที่ตำแหน่ง cursor (ไม่รัน) ต่อหรือไม่?")) return;
            try { AssistantEditorBridge.Insert(entry.Sql, "Insert SQL from Query History"); }
            catch (ArgumentException ex) { Tell(ex.Message, MessageBoxImage.Information); }
        });

        private bool Confirm(QueryHistoryEntry entry, string server, string database, IReadOnlyList<string> servers, string question, string note = null)
        {
            var resolver = SettingsProvider.GetEnvironments(out _);
            var environment = string.IsNullOrEmpty(server) ? resolver.Disconnected : resolver.ResolveAll(servers, database);
            var warnings = HistoryOpenCheck.Warnings(entry, server, database, environment).ToList();
            if (note != null) warnings.Add(note);
            return warnings.Count == 0 || Ask(string.Join("\n\n", warnings) + "\n\nSqlAssist จะไม่สลับ connection ให้\n" + question);
        }

        private void ToggleFavorite() => Run("Query History: favorite", async () =>
        {
            var rows = Selected;
            if (rows.Count == 0) return;
            await SetFavoriteAsync(rows, rows.Any(r => !r.Entry.IsFavorite));
        });

        private static async Task SetFavoriteAsync(IReadOnlyList<HistoryRow> rows, bool favorite)
        {
            var store = QueryHistoryService.Store;
            var ids = rows.Select(r => r.Entry.Id).ToList();
            await Task.Run(() => store.SetFavorite(ids, favorite));
            foreach (var row in rows) row.SetFavorite(favorite);
        }

        private void EditNote() => Run("Query History: note", async () =>
        {
            if (!(_grid.SelectedItem is HistoryRow row)) return;
            var entry = await FullAsync(row);
            if (entry == null) { Reload(); return; }
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            var window = new HistoryNoteWindow(entry.Note, entry.Tags);
            if (DialogHost.ShowDialog(window) != true) return;
            string note = window.Note, tags = window.Tags;
            var store = QueryHistoryService.Store;
            await Task.Run(() => store.SetNote(entry.Id, note, tags));
            Reload();
        });

        private void Delete() => Run("Query History: delete", async () =>
        {
            var rows = Selected;
            if (rows.Count == 0) return;
            bool grouped = _runsColumn.Visibility == Visibility.Visible;
            int runs = grouped ? rows.Sum(r => r.Entry.RunCount) : rows.Count;
            string favorites = rows.Any(r => r.Entry.IsFavorite) ? "\nมีรายการโปรดรวมอยู่ด้วย" : "";
            if (!Ask("ลบประวัติ " + runs.ToString("N0") + " รายการที่เลือก?" + (grouped ? " (ทุกครั้งที่รัน SQL ในกลุ่ม รวมที่อยู่นอกตัวกรอง)" : "") + favorites + "\n\nลบแล้วเรียกคืนไม่ได้")) return;
            var store = QueryHistoryService.Store;
            var ids = rows.Select(r => r.Entry.Id).ToList();
            var hashes = rows.Select(r => r.Entry.Hash).ToList();
            await Task.Run(() => { if (grouped) store.DeleteGroup(hashes); else store.Delete(ids); });
            Reload();
        });

        private void ClearHistory() => Run("Query History: clear", async () =>
        {
            if (!Ask("ลบประวัติทั้งหมด รวมรายการโปรด Note และ Tags?\n\nลบแล้วเรียกคืนไม่ได้")) return;
            var store = QueryHistoryService.Store;
            await Task.Run(() => store.Clear());
            _offset = 0;
            Reload();
        });

        private void Export() => Run("Query History: export", async () =>
        {
            var ids = InGridOrder().Select(r => r.Entry.Id).ToList();
            if (ids.Count == 0) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export Query History (" + ids.Count + ")", FileName = "query-history-" + DateTime.Now.ToString("yyyyMMdd-HHmm"),
                Filter = "SQL files (*.sql)|*.sql|JSON files (*.json)|*.json|CSV files (*.csv)|*.csv", DefaultExt = ".sql", AddExtension = true, OverwritePrompt = true,
            };
            if (dialog.ShowDialog() != true) return;
            string path = dialog.FileName;
            var store = QueryHistoryService.Store;
            await Task.Run(() =>
            {
                // The byte order mark lets Excel and SSMS read Thai correctly; JSON must not have one.
                var format = QueryHistoryExport.FormatOf(path);
                using (var writer = new StreamWriter(path, false, new UTF8Encoding(format != HistoryExportFormat.Json)))
                    QueryHistoryExport.Write(writer, ids.Select(id => store.Get(id)).Where(e => e != null), format);
            });
            _summary.Text = "Export แล้ว: " + path;
        });

        private IEnumerable<HistoryRow> InGridOrder()
        {
            var selected = new HashSet<HistoryRow>(Selected);
            return _rows.Where(selected.Contains).ToList();
        }

        /// <summary>Runs one command from a click: failures are logged and shown, never thrown into SSMS.</summary>
        private void Run(string what, Func<Task> action)
        {
#pragma warning disable VSSDK007
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try { await action(); }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Log.Error(what, ex);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    _summary.Text = "ทำรายการไม่สำเร็จ: " + ex.Message;
                }
            }).FileAndForget("SqlAssist/QueryHistory");
#pragma warning restore VSSDK007
        }

        private bool Ask(string question) => Show(question, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
        private void Tell(string message, MessageBoxImage image) => Show(message, MessageBoxButton.OK, image);

        private MessageBoxResult Show(string text, MessageBoxButton buttons, MessageBoxImage image)
        {
            var safe = buttons == MessageBoxButton.OKCancel ? MessageBoxResult.Cancel : MessageBoxResult.OK;
            var owner = Window.GetWindow(this);
            return owner == null ? MessageBox.Show(text, Caption, buttons, image, safe) : MessageBox.Show(owner, text, Caption, buttons, image, safe);
        }

        // ----- Building blocks -----

        private static ComboBox Filter(double width) => new ComboBox { Width = width, Height = 26, MinHeight = 26, FontSize = 12, VerticalContentAlignment = VerticalAlignment.Center };

        private static Button Command(string text, string hint, Action action)
        {
            var button = new Button { Content = text, ToolTip = hint, Height = 26, MinHeight = 26, FontSize = 12, Padding = new Thickness(10, 0, 10, 0) };
            button.Click += (s, e) => action();
            return button;
        }

        private static void Fill(ComboBox box, IEnumerable<string> items, string selected)
        {
            box.Items.Clear();
            foreach (string item in items) box.Items.Add(item);
            box.SelectedItem = selected;
        }

        /// <summary>New names from the history; the choice stays even when its last entry is gone, so the filter never changes by itself.</summary>
        private static void Fill(ComboBox box, IReadOnlyList<string> names)
        {
            string selected = box.SelectedIndex <= 0 ? null : (string)box.SelectedItem;
            var items = new List<string> { All };
            items.AddRange(names);
            if (selected != null && !items.Contains(selected)) items.Add(selected);
            if (!items.SequenceEqual(box.Items.Cast<string>())) Fill(box, items, selected ?? All);
        }

        /// <summary>Beside each other when the window is wide and low (docked at the bottom), otherwise below each other.</summary>
        private void Arrange(bool wide)
        {
            if (_split.RowDefinitions.Count + _split.ColumnDefinitions.Count > 0 && wide == _wide) return;
            _wide = wide;
            _split.RowDefinitions.Clear();
            _split.ColumnDefinitions.Clear();
            if (wide)
            {
                _split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 200 });
                _split.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 150 });
            }
            else
            {
                _split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 60 });
                _split.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _split.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 40 });
            }
            _splitter.ResizeDirection = wide ? GridResizeDirection.Columns : GridResizeDirection.Rows;
            _splitter.Width = wide ? 4 : double.NaN;
            _splitter.Height = wide ? double.NaN : 4;
            _splitter.HorizontalAlignment = wide ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            _splitter.VerticalAlignment = wide ? VerticalAlignment.Stretch : VerticalAlignment.Center;
            var parts = new UIElement[] { _grid, _splitter, _previewPane };
            for (int i = 0; i < parts.Length; i++)
            {
                Grid.SetColumn(parts[i], wide ? i : 0);
                Grid.SetRow(parts[i], wide ? 0 : i);
            }
        }

        private DataGrid BuildGrid(out DataGridColumn time, out DataGridColumn duration, out DataGridColumn runs)
        {
            var grid = new DataGrid
            {
                ItemsSource = _rows, AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false,
                SelectionMode = DataGridSelectionMode.Extended, SelectionUnit = DataGridSelectionUnit.FullRow,
                HeadersVisibility = DataGridHeadersVisibility.Column, GridLinesVisibility = DataGridGridLinesVisibility.None,
                BorderThickness = new Thickness(0), RowBackground = Brushes.Transparent, EnableRowVirtualization = true,
            };
            VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
            grid.SetResourceReference(Control.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            grid.SetResourceReference(Control.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            var header = new Style(typeof(DataGridColumnHeader));
            header.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowBackgroundBrushKey)));
            header.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowTextBrushKey)));
            header.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowBorderBrushKey)));
            header.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            header.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 2, 6, 2)));
            grid.ColumnHeaderStyle = header;

            var star = new FrameworkElementFactory(typeof(TextBlock));
            star.SetBinding(TextBlock.TextProperty, new Binding(nameof(HistoryRow.Star)));
            star.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(HistoryRow.StarBrush)));
            star.SetBinding(ToolTipProperty, new Binding(nameof(HistoryRow.StarHint)));
            star.SetValue(TextBlock.FontSizeProperty, 15.0);
            star.SetValue(TextBlock.PaddingProperty, new Thickness(5, 0, 5, 0));
            star.SetValue(CursorProperty, Cursors.Hand);
            star.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler((s, e) =>
            {
                e.Handled = true;   // the star is not a double-click target and does not change the selection
                if ((s as FrameworkElement)?.DataContext is HistoryRow row)
                    Run("Query History: favorite", () => SetFavoriteAsync(new[] { row }, !row.Entry.IsFavorite));
            }));
            grid.Columns.Add(new DataGridTemplateColumn { Header = "★", Width = 30, CellTemplate = new DataTemplate { VisualTree = star }, CanUserSort = false, CanUserResize = false });

            DataGridTextColumn Text(string title, string path, double width, bool sort = false)
            {
                var column = new DataGridTextColumn { Header = title, Binding = new Binding(path) { Mode = BindingMode.OneWay }, Width = width, CanUserSort = sort, SortMemberPath = path };
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(MarginProperty, new Thickness(4, 1, 4, 1)));
                column.ElementStyle = style;
                grid.Columns.Add(column);
                return column;
            }
            time = Text("Time", nameof(HistoryRow.Time), 125, sort: true);
            time.SortDirection = System.ComponentModel.ListSortDirection.Descending;

            var badge = new FrameworkElementFactory(typeof(Border));
            badge.SetBinding(Border.BackgroundProperty, new Binding(nameof(HistoryRow.EnvironmentBrush)));
            badge.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            badge.SetValue(Border.PaddingProperty, new Thickness(5, 0, 5, 0));
            badge.SetValue(MarginProperty, new Thickness(3, 1, 3, 1));
            badge.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
            badge.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            var badgeText = new FrameworkElementFactory(typeof(TextBlock));
            badgeText.SetBinding(TextBlock.TextProperty, new Binding(nameof(HistoryRow.Environment)));
            badgeText.SetBinding(TextBlock.ForegroundProperty, new Binding(nameof(HistoryRow.EnvironmentText)));
            badgeText.SetValue(TextBlock.FontSizeProperty, 11.0);
            badgeText.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            badge.AppendChild(badgeText);
            grid.Columns.Add(new DataGridTemplateColumn { Header = "Env", Width = 80, CellTemplate = new DataTemplate { VisualTree = badge }, CanUserSort = false });

            Text("Database", nameof(HistoryRow.Database), 110);
            duration = Text("Duration", nameof(HistoryRow.Duration), 75, sort: true);
            Text("Status", nameof(HistoryRow.Status), 85);
            runs = Text("Runs", nameof(HistoryRow.Runs), 45);
            runs.Visibility = Visibility.Collapsed;
            Text("SQL", nameof(HistoryRow.Sql), 420);
            Text("Server", nameof(HistoryRow.Server), 110);
            Text("Rows", nameof(HistoryRow.Rows), 60).HeaderStyle = Hint(header, "จำนวนแถวรวมทุก batch ตามที่ SSMS แจ้ง ไม่แยกว่าเป็นแถวที่แก้ไขหรือแถวที่คืนมา");
            Text("Note / Tags", nameof(HistoryRow.Note), 160);

            grid.Sorting += (s, e) =>
            {
                // The order is the database's over all pages, not of the rows on this page.
                e.Handled = true;
                _sort = e.Column == _durationColumn ? (_sort == HistorySort.Slowest ? HistorySort.Fastest : HistorySort.Slowest)
                    : (_sort == HistorySort.Newest ? HistorySort.Oldest : HistorySort.Newest);
                bool down = _sort == HistorySort.Newest || _sort == HistorySort.Slowest;
                _timeColumn.SortDirection = _durationColumn.SortDirection = null;
                e.Column.SortDirection = down ? System.ComponentModel.ListSortDirection.Descending : System.ComponentModel.ListSortDirection.Ascending;
                _offset = 0;
                Reload();
            };
            grid.SelectionChanged += (s, e) => OnSelectionChanged();
            grid.MouseDoubleClick += (s, e) =>
            {
                if (!(e.OriginalSource is DependencyObject source) || ItemsControl.ContainerFromElement(grid, source) == null) return;
                e.Handled = true;
                OpenNewQuery();
            };
            grid.PreviewKeyDown += (s, e) =>
            {
                if (_grid.SelectedItems.Count == 0) return;
                if (e.Key == Key.Enter) { OpenNewQuery(); e.Handled = true; }
                else if (e.Key == Key.Delete) { Delete(); e.Handled = true; }
            };
            grid.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (s, e) => Copy()));
            return grid;
        }

        private static Style Hint(Style basedOn, string hint)
        {
            var style = new Style(typeof(DataGridColumnHeader), basedOn);
            style.Setters.Add(new Setter(ToolTipProperty, hint));
            return style;
        }
    }
}
