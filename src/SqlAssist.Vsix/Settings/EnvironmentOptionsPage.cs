using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using SqlAssist.Core.Environments;
using SqlAssist.Environments;
using static SqlAssist.Settings.HistoryOptionsPage;

namespace SqlAssist.Settings
{
    /// <summary>Options › Environment Colors. Works on its own copy, which <see cref="Result"/> hands over when the user saves.</summary>
    internal sealed class EnvironmentOptionsPage : UserControl
    {
        private const string Caption = "SqlAssist: Environment Colors";

        private static readonly (string Label, IndicatorPosition Value)[] Positions =
        {
            ("Top — ด้านบน", IndicatorPosition.Top), ("Bottom — ด้านล่าง", IndicatorPosition.Bottom), ("Left — เส้นด้านซ้าย + ชื่อด้านบน", IndicatorPosition.Left),
            ("Top + Left", IndicatorPosition.Top | IndicatorPosition.Left), ("Bottom + Left", IndicatorPosition.Bottom | IndicatorPosition.Left),
            ("Top + Bottom", IndicatorPosition.Top | IndicatorPosition.Bottom), ("Top + Bottom + Left", IndicatorPosition.Top | IndicatorPosition.Bottom | IndicatorPosition.Left),
        };
        private static readonly (string Label, IndicatorStyle Value)[] Styles =
        {
            ("Color Bar + Badge", IndicatorStyle.ColorBarAndBadge), ("Color Bar + ชื่อ Environment", IndicatorStyle.ColorBar), ("Badge", IndicatorStyle.Badge),
        };

        private EnvironmentSettings _settings;
        private bool _loading;
        private readonly StackPanel _body = new StackPanel();
        private readonly TextBlock _unreadable = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12),
            Text = "⚠ อ่านการตั้งค่า Environment ที่บันทึกไว้ไม่ได้ ของเดิมจะถูกเก็บไว้ตามเดิมจนกว่าจะกด Import หรือ Restore Defaults ระหว่างนี้ทุก Server เป็น UNKNOWN และถ้าเปิด Exclude Production ไว้จะไม่บันทึกประวัติเลย" };
        private readonly CheckBox _enabled = Check("เปิดใช้งาน Environment Indicator"), _name = Check("แสดงชื่อ Environment"), _server = Check("แสดงชื่อ Server"),
            _database = Check("แสดงชื่อ Database"), _status = Check("แสดงสถานะการเชื่อมต่อ");
        private readonly ComboBox _position = new ComboBox { Width = 250 }, _style = new ComboBox { Width = 250 };
        private readonly Slider _height = new Slider { Minimum = EnvironmentSettings.MinBarHeight, Maximum = EnvironmentSettings.MaxBarHeight, TickFrequency = 1, IsSnapToTickEnabled = true, Width = 190, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _heightText = new TextBlock { Width = 50, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        private readonly ObservableCollection<ProfileRow> _profiles = new ObservableCollection<ProfileRow>();
        private readonly ObservableCollection<RuleRow> _rules = new ObservableCollection<RuleRow>();
        private readonly DataGrid _profileGrid, _ruleGrid;
        private readonly TextBox _testServer = new TextBox { Width = 190 }, _testDatabase = new TextBox { Width = 150 };
        private readonly TextBlock _testResult = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        private readonly Border _preview = new Border { BorderThickness = new Thickness(1), Margin = new Thickness(0, 4, 0, 10) };

        public EnvironmentOptionsPage(EnvironmentSettings settings)
        {
            _profileGrid = Grid(_profiles);
            _profileGrid.Columns.Add(Badge());
            _profileGrid.Columns.Add(Text("ชื่อ", nameof(ProfileRow.Name), 130));
            _profileGrid.Columns.Add(Text("สี", nameof(ProfileRow.Color), 80));
            _profileGrid.Columns.Add(Text("Production", nameof(ProfileRow.Production), 80));
            _profileGrid.Columns.Add(Text("แสดงแถบสี", nameof(ProfileRow.Shown), 80));
            _profileGrid.MouseDoubleClick += (s, e) => { if (OnRow(_profileGrid, e)) Guard("environment", EditProfile); };
            _ruleGrid = Grid(_rules);
            _ruleGrid.Columns.Add(Text("#", nameof(RuleRow.Priority), 32));
            _ruleGrid.Columns.Add(Badge());
            _ruleGrid.Columns.Add(Text("Server", nameof(RuleRow.Server), 190));
            _ruleGrid.Columns.Add(Text("Database", nameof(RuleRow.Database), 170));
            _ruleGrid.Columns.Add(Text("สถานะ", nameof(RuleRow.State), 80));
            _ruleGrid.MouseDoubleClick += (s, e) => { if (OnRow(_ruleGrid, e)) Guard("rule", EditRule); };

            foreach (var (label, _) in Positions) _position.Items.Add(label);
            foreach (var (label, _) in Styles) _style.Items.Add(label);

            var page = new StackPanel { Margin = new Thickness(12) };
            page.Children.Add(_unreadable);
            page.Children.Add(_body);
            var panel = _body;
            _enabled.FontWeight = FontWeights.SemiBold;
            panel.Children.Add(_enabled);
            panel.Children.Add(Note("แถบสีในหน้า query แต่ละหน้า อ่านจาก connection จริงของหน้านั้น ไม่เปิด connection เพิ่มและไม่รัน SQL"));
            panel.Children.Add(Field("ตำแหน่ง (Display Position)", Left(_position)));
            panel.Children.Add(Field("รูปแบบ (Indicator Style)", Left(_style)));
            var height = new StackPanel { Orientation = Orientation.Horizontal };
            height.Children.Add(_height);
            height.Children.Add(_heightText);
            panel.Children.Add(Field("ความหนาของแถบสี (Bar Height)", height));
            var shown = new WrapPanel();
            foreach (var box in new[] { _name, _server, _database, _status }) { box.Margin = new Thickness(0, 0, 18, 6); shown.Children.Add(box); }
            panel.Children.Add(shown);
            panel.Children.Add(Note("ชื่อ Environment แสดงเสมอเมื่อไม่มีข้อความอื่น เพื่อไม่ให้ต้องแยกด้วยสีอย่างเดียว ส่วนสีของแท็บ query ไม่รองรับ เพราะ SSMS 22 ไม่มี API ที่ปลอดภัยให้ใช้"));
            panel.Children.Add(new TextBlock { Text = "ตัวอย่าง", FontWeight = FontWeights.SemiBold });
            _preview.SetResourceReference(Border.BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
            panel.Children.Add(_preview);
            panel.Children.Add(Line());

            panel.Children.Add(new TextBlock { Text = "Environments", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
            panel.Children.Add(_profileGrid);
            panel.Children.Add(Buttons(("เพิ่ม", AddProfile), ("แก้ไข", EditProfile), ("ลบ", DeleteProfile)));
            panel.Children.Add(Line());

            panel.Children.Add(new TextBlock { Text = "Environment Rules", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
            panel.Children.Add(Note("ตรวจจากบนลงล่าง ใช้ Rule แรกที่ตรง ไม่พบให้เป็น UNKNOWN ตัวอย่างที่ให้มาปิดอยู่ทั้งหมด แก้ให้ตรงกับ Server จริงแล้วจึงเปิดใช้"));
            panel.Children.Add(_ruleGrid);
            panel.Children.Add(Buttons(("เพิ่ม", AddRule), ("แก้ไข", EditRule), ("ลบ", DeleteRule), ("เลื่อนขึ้น", () => Move(-1)), ("เลื่อนลง", () => Move(1)), ("เปิด / ปิด", ToggleRule)));
            var test = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            test.Children.Add(new TextBlock { Text = "ทดสอบ: Server", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            test.Children.Add(_testServer);
            test.Children.Add(new TextBlock { Text = "Database", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 6, 0) });
            test.Children.Add(_testDatabase);
            var run = HistoryOptionsPage.Button("Test", Test);
            run.Margin = new Thickness(8, 0, 0, 0);
            test.Children.Add(run);
            System.Windows.Automation.AutomationProperties.SetName(_testServer, "Server ที่จะทดสอบ");
            System.Windows.Automation.AutomationProperties.SetName(_testDatabase, "Database ที่จะทดสอบ");
            panel.Children.Add(test);
            panel.Children.Add(_testResult);
            panel.Children.Add(Line());
            page.Children.Add(Buttons(("Import…", Import), ("Export…", Export), ("Restore Defaults", RestoreDefaults)));
            Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

            foreach (var box in new[] { _enabled, _name, _server, _database, _status }) box.Click += (s, e) => Changed();
            _position.SelectionChanged += (s, e) => Changed();
            _style.SelectionChanged += (s, e) => Changed();
            _height.ValueChanged += (s, e) => Changed();
            _profileGrid.SelectionChanged += (s, e) => ShowPreview();
            Show(settings);
        }

        /// <summary>The settings as edited; <paramref name="problem"/> says what must be corrected first.</summary>
        public EnvironmentSettings Result(out string problem)
        {
            var problems = _settings.Validate();
            problem = problems.Count == 0 ? null : string.Join("\n", problems);
            return _settings;
        }

        private void Show(EnvironmentSettings settings)
        {
            _loading = true;
            _settings = settings;
            _settings.EnsureStates();
            // The stand-in must not be edited: saving it would not keep the edits, and replacing the original is the user's decision.
            _body.IsEnabled = settings.UnreadableText == null;
            _unreadable.Visibility = settings.UnreadableText == null ? Visibility.Collapsed : Visibility.Visible;
            _enabled.IsChecked = settings.Enabled;
            _name.IsChecked = settings.ShowEnvironment;
            _server.IsChecked = settings.ShowServer;
            _database.IsChecked = settings.ShowDatabase;
            _status.IsChecked = settings.ShowStatus;
            _position.SelectedIndex = Math.Max(0, Array.FindIndex(Positions, p => p.Value == settings.Position));
            _style.SelectedIndex = Math.Max(0, Array.FindIndex(Styles, p => p.Value == settings.Style));
            _height.Value = settings.BarHeight;
            FillLists();
            _loading = false;
            Changed();
        }

        private void Changed()
        {
            if (!_loading) Guard("environment display", ApplyDisplay);
        }

        private void ApplyDisplay()
        {
            _settings.Enabled = _enabled.IsChecked == true;
            _settings.ShowEnvironment = _name.IsChecked == true;
            _settings.ShowServer = _server.IsChecked == true;
            _settings.ShowDatabase = _database.IsChecked == true;
            _settings.ShowStatus = _status.IsChecked == true;
            _settings.Position = Positions[Math.Max(0, _position.SelectedIndex)].Value;
            _settings.Style = Styles[Math.Max(0, _style.SelectedIndex)].Value;
            _settings.BarHeight = (int)_height.Value;
            _heightText.Text = _settings.BarHeight + " px";
            ShowPreview();
        }

        private void FillLists(int profile = -1, int rule = -1)
        {
            _profiles.Clear();
            foreach (var p in _settings.Profiles) _profiles.Add(new ProfileRow(p));
            _rules.Clear();
            for (int i = 0; i < _settings.Rules.Count; i++) _rules.Add(new RuleRow(_settings.Rules[i], i + 1, _settings.Find(_settings.Rules[i].Environment)));
            if (profile < 0) profile = _settings.Profiles.FindIndex(p => p.IsProduction);
            _profileGrid.SelectedIndex = Math.Min(Math.Max(0, profile), _profiles.Count - 1);
            _ruleGrid.SelectedIndex = Math.Min(rule, _rules.Count - 1);
            ShowPreview();
        }

        private void ShowPreview()
        {
            if (_settings == null) return;
            var profile = (_profileGrid.SelectedItem as ProfileRow)?.Profile ?? _settings.Profiles.First();
            // The real drawing code, for a made-up match with the selected environment.
            var sample = new EnvironmentSettings { Enabled = true, Position = _settings.Position, Style = _settings.Style, BarHeight = _settings.BarHeight,
                ShowEnvironment = _settings.ShowEnvironment, ShowServer = _settings.ShowServer, ShowDatabase = _settings.ShowDatabase, ShowStatus = _settings.ShowStatus };
            sample.Profiles.Add(profile);
            sample.Rules.Add(new EnvironmentRule { Environment = profile.Name });
            bool connected = !string.Equals(profile.Name, EnvironmentSettings.Disconnected, StringComparison.OrdinalIgnoreCase);
            var match = new EnvironmentResolver(sample).Resolve("SAMPLE-SERVER", "SampleDb");
            var state = new Connection.QueryWindowState { IsReadable = true, IsConnected = connected, Servers = connected ? new[] { "SAMPLE-SERVER" } : new string[0], Database = connected ? "SampleDb" : null };
            var view = new DockPanel { Height = 110, Opacity = _settings.Enabled && profile.ShowIndicator ? 1 : 0.35 };
            foreach (var (edge, dock) in new[] { (IndicatorPosition.Top, Dock.Top), (IndicatorPosition.Bottom, Dock.Bottom), (IndicatorPosition.Left, Dock.Left) })
            {
                bool bar = sample.ShowsBar(edge), text = sample.ShowsText(edge);
                if (!bar && !text) continue;
                var part = EnvironmentMargin.Build(sample, match, edge, bar, text, state, connected ? "Connected" : "Disconnected");
                DockPanel.SetDock(part, dock);
                view.Children.Add(part);
            }
            view.Children.Add(new TextBlock { Text = "SELECT *\nFROM dbo.Employee", FontFamily = new FontFamily("Consolas"), Margin = new Thickness(10, 6, 6, 6) });
            _preview.Child = view;
        }

        // ----- Environments -----

        private void AddProfile()
        {
            var profile = new EnvironmentProfile { Name = "", Color = "#8B5CF6" };
            if (!EditProfile(profile, null)) return;
            _settings.Profiles.Add(profile);
            FillLists(_settings.Profiles.Count - 1, _ruleGrid.SelectedIndex);
        }

        private void EditProfile()
        {
            int index = _profileGrid.SelectedIndex;
            if (index < 0) return;
            var edited = _settings.Profiles[index].Clone();
            string oldName = edited.Name;
            if (!EditProfile(edited, oldName)) return;
            _settings.Profiles[index] = edited;
            foreach (var rule in _settings.Rules.Where(r => Same(r.Environment, oldName))) rule.Environment = edited.Name;
            FillLists(index, _ruleGrid.SelectedIndex);
        }

        private bool EditProfile(EnvironmentProfile profile, string oldName)
        {
            var window = new EnvironmentProfileWindow(profile, name => _settings.Profiles.Any(p => Same(p.Name, name) && !Same(p.Name, oldName))) { Owner = Window.GetWindow(this) };
            return window.ShowDialog() == true;
        }

        private void DeleteProfile()
        {
            int index = _profileGrid.SelectedIndex;
            if (index < 0) return;
            string name = _settings.Profiles[index].Name;
            if (EnvironmentSettings.IsBuiltInState(name)) { Tell(name + " ลบไม่ได้ เพราะใช้แสดงเมื่อระบุ Environment ไม่ได้หรือไม่ได้เชื่อมต่อ"); return; }
            int used = _settings.Rules.Count(r => Same(r.Environment, name));
            if (used > 0 && !Ask("มี " + used + " Rule ที่ใช้ " + name + " จะถูกลบไปด้วย ต่อหรือไม่?")) return;
            _settings.Profiles.RemoveAt(index);
            _settings.Rules.RemoveAll(r => Same(r.Environment, name));
            FillLists(index);
        }

        // ----- Rules -----

        private void AddRule()
        {
            var rule = new EnvironmentRule { ServerPattern = _testServer.Text.Trim().Length > 0 ? _testServer.Text.Trim() : "*", Environment = (_profileGrid.SelectedItem as ProfileRow)?.Name };
            if (!EditRule(rule)) return;
            _settings.Rules.Add(rule);
            FillLists(_profileGrid.SelectedIndex, _settings.Rules.Count - 1);
        }

        private void EditRule()
        {
            int index = _ruleGrid.SelectedIndex;
            if (index < 0) return;
            var edited = _settings.Rules[index].Clone();
            if (!EditRule(edited)) return;
            _settings.Rules[index] = edited;
            FillLists(_profileGrid.SelectedIndex, index);
        }

        private bool EditRule(EnvironmentRule rule) =>
            new EnvironmentRuleWindow(rule, _settings.Profiles.Select(p => p.Name).Where(n => !EnvironmentSettings.IsBuiltInState(n)).ToList(), _testServer.Text, _testDatabase.Text)
            { Owner = Window.GetWindow(this) }.ShowDialog() == true;

        private void DeleteRule()
        {
            int index = _ruleGrid.SelectedIndex;
            if (index < 0) return;
            _settings.Rules.RemoveAt(index);
            FillLists(_profileGrid.SelectedIndex, index);
        }

        private void ToggleRule()
        {
            int index = _ruleGrid.SelectedIndex;
            if (index < 0) return;
            _settings.Rules[index].Enabled = !_settings.Rules[index].Enabled;
            FillLists(_profileGrid.SelectedIndex, index);
        }

        private void Move(int step)
        {
            int index = _ruleGrid.SelectedIndex, target = index + step;
            if (index < 0 || target < 0 || target >= _settings.Rules.Count) return;
            var rule = _settings.Rules[index];
            _settings.Rules.RemoveAt(index);
            _settings.Rules.Insert(target, rule);
            FillLists(_profileGrid.SelectedIndex, target);
        }

        private void Test()
        {
            string server = _testServer.Text.Trim();
            if (server.Length == 0) { _testResult.Text = "ใส่ชื่อ Server ก่อน"; return; }
            _testResult.Text = Describe(new EnvironmentResolver(_settings).Resolve(server, _testDatabase.Text.Trim()));
        }

        internal static string Describe(EnvironmentMatch match)
        {
            var text = new StringBuilder("ผล: ").Append(match.Name);
            text.Append(match.RuleIndex >= 0 ? " (Rule ที่ " + (match.RuleIndex + 1) + ")" : match.Problem == null ? " (ไม่มี Rule ที่เปิดใช้และตรงกัน)" : "");
            if (match.Conflicts.Count > 0) text.Append("\n⚠ Rule ขัดแย้งกัน: Rule ลำดับถัดไปให้ผลเป็น ").Append(string.Join(", ", match.Conflicts));
            if (match.Problem != null) text.Append("\n⚠ ").Append(match.Problem);
            return text.ToString();
        }

        // ----- Files -----

        private void Import()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Import Environment Rules", Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try
            {
                if (new FileInfo(dialog.FileName).Length > EnvironmentJson.MaxLength) throw new FormatException("ไฟล์ใหญ่เกินไป");
                var imported = EnvironmentJson.Read(File.ReadAllText(dialog.FileName));
                if (!Ask("แทนที่การตั้งค่า Environment ปัจจุบันด้วยไฟล์นี้ (" + imported.Profiles.Count + " Environments, " + imported.Rules.Count + " Rules)?\n\nมีผลเมื่อกดบันทึก")) return;
                Show(imported);
            }
            catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Error("Environment import", ex);
                Tell("Import ไม่สำเร็จ การตั้งค่าเดิมไม่เปลี่ยน:\n" + ex.Message);
            }
        }

        private void Export()
        {
            if (_settings.UnreadableText != null) { Tell("ยังไม่มีการตั้งค่าที่อ่านได้ให้ Export"); return; }
            var dialog = new Microsoft.Win32.SaveFileDialog { Title = "Export Environment Rules", Filter = "JSON files (*.json)|*.json", DefaultExt = ".json", FileName = "sqlassist-environments" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try { File.WriteAllText(dialog.FileName, EnvironmentJson.Write(_settings), new UTF8Encoding(false)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Error("Environment export", ex); Tell("Export ไม่สำเร็จ:\n" + ex.Message); }
        }

        private void RestoreDefaults()
        {
            if (Ask("กลับไปใช้ค่าเริ่มต้น? Environments และ Rules ที่แก้ไว้จะหายไปเมื่อกดบันทึก")) Show(EnvironmentSettings.CreateDefault());
        }

        // ----- Building blocks -----

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        private bool Ask(string text) => MessageBox.Show(Window.GetWindow(this), text, Caption, MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
        private void Tell(string text) => MessageBox.Show(Window.GetWindow(this), text, Caption, MessageBoxButton.OK, MessageBoxImage.Warning);
        private static T Left<T>(T element) where T : FrameworkElement { element.HorizontalAlignment = HorizontalAlignment.Left; return element; }
        private static bool OnRow(DataGrid grid, System.Windows.Input.MouseButtonEventArgs e) => e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(grid, source) != null;

        private static UIElement Buttons(params (string Text, Action Action)[] buttons)
        {
            var panel = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var (text, action) in buttons) panel.Children.Add(HistoryOptionsPage.Button(text, action));
            return panel;
        }

        private static DataGrid Grid(System.Collections.IEnumerable items)
        {
            var grid = new DataGrid
            {
                ItemsSource = items, AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false, CanUserDeleteRows = false, CanUserSortColumns = false,
                CanUserReorderColumns = false, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.None, BorderThickness = new Thickness(1), RowBackground = Brushes.Transparent, MaxHeight = 230,
            };
            grid.SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            grid.SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
            grid.SetResourceReference(BorderBrushProperty, EnvironmentColors.ToolWindowBorderBrushKey);
            var header = new Style(typeof(DataGridColumnHeader));
            header.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowBackgroundBrushKey)));
            header.Setters.Add(new Setter(ForegroundProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowTextBrushKey)));
            header.Setters.Add(new Setter(BorderBrushProperty, new DynamicResourceExtension(EnvironmentColors.ToolWindowBorderBrushKey)));
            header.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0, 0, 1, 1)));
            header.Setters.Add(new Setter(PaddingProperty, new Thickness(6, 2, 6, 2)));
            grid.ColumnHeaderStyle = header;
            // The page scrolls, not a list that cannot scroll any further.
            grid.PreviewMouseWheel += (s, e) =>
            {
                if (!(VisualTreeHelper.GetChildrenCount(grid) > 0 && Find<ScrollViewer>(grid) is ScrollViewer own) || own.ScrollableHeight > 0) return;
                e.Handled = true;
                (grid.Parent as UIElement)?.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
            };
            return grid;
        }

        private static T Find<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T found) return found;
                var deeper = Find<T>(child);
                if (deeper != null) return deeper;
            }
            return null;
        }

        private static DataGridColumn Text(string title, string path, double width) => new DataGridTextColumn { Header = title, Binding = new Binding(path) { Mode = BindingMode.OneWay }, Width = width };

        private static DataGridColumn Badge()
        {
            var badge = new FrameworkElementFactory(typeof(ContentPresenter));
            badge.SetBinding(ContentPresenter.ContentProperty, new Binding("Badge") { Mode = BindingMode.OneWay });
            badge.SetValue(MarginProperty, new Thickness(3, 1, 3, 1));
            badge.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Left);
            return new DataGridTemplateColumn { Header = "Environment", Width = 125, CellTemplate = new DataTemplate { VisualTree = badge } };
        }

        private sealed class ProfileRow
        {
            public ProfileRow(EnvironmentProfile profile) { Profile = profile; Badge = EnvironmentUi.Badge(profile.DisplayName, profile.Color); }
            public EnvironmentProfile Profile { get; }
            public object Badge { get; }
            public string Name => Profile.Name;
            public string Color => Profile.Color;
            public string Production => Profile.IsProduction ? "✔" : "";
            public string Shown => Profile.ShowIndicator ? "✔" : "";
        }

        private sealed class RuleRow
        {
            private readonly EnvironmentRule _rule;
            public RuleRow(EnvironmentRule rule, int priority, EnvironmentProfile profile)
            {
                _rule = rule; Priority = priority;
                Badge = EnvironmentUi.Badge(profile?.DisplayName ?? rule.Environment ?? "?", profile?.Color);
            }
            public int Priority { get; }
            public object Badge { get; }
            public string Server => (_rule.ServerField == ServerField.InstanceName ? "Instance " : "") + Pattern(_rule.ServerKind, _rule.ServerPattern);
            public string Database => Pattern(_rule.DatabaseKind, _rule.DatabasePattern);
            public string State => _rule.Enabled ? "✔ Enabled" : "Disabled";
            private static string Pattern(PatternKind kind, string pattern) => string.IsNullOrWhiteSpace(pattern) ? "*" : kind == PatternKind.Wildcard ? pattern : kind + ": " + pattern;
        }
    }
}
