using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SqlAssist.Core.Environments;
using SqlAssist.Environments;
using static SqlAssist.Settings.HistoryOptionsPage;

namespace SqlAssist.Settings
{
    /// <summary>A small modal form: OK only closes it once <see cref="Accept"/> finds nothing to correct.</summary>
    internal abstract class EnvironmentEditWindow : Window
    {
        private readonly TextBlock _problem = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0) };
        protected readonly StackPanel Form = new StackPanel { Margin = new Thickness(18) };

        protected EnvironmentEditWindow(string title)
        {
            Title = title;
            Width = 480;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            SettingsAppearance.Apply(this);
            Content = Form;
        }

        protected void Finish()
        {
            Form.Children.Add(_problem);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var ok = new Button { Content = "ตกลง", Width = 90, Height = 32, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            ok.Click += (s, e) => Guard(Title, () =>
            {
                string problem = Accept();
                if (problem == null) DialogResult = true; else _problem.Text = "⚠ " + problem;
            });
            buttons.Children.Add(ok);
            buttons.Children.Add(new Button { Content = "ยกเลิก", Width = 90, Height = 32, IsCancel = true });
            Form.Children.Add(buttons);
            SettingsAppearance.NormalizeDescriptions(this);
        }

        protected abstract string Accept();
    }

    /// <summary>Adds or edits one environment.</summary>
    internal sealed class EnvironmentProfileWindow : EnvironmentEditWindow
    {
        private readonly EnvironmentProfile _profile;
        private readonly Func<string, bool> _isTaken;
        private readonly TextBox _name = new TextBox { MaxLength = 40 }, _label = new TextBox { MaxLength = 40 }, _color = new TextBox { Width = 110, MaxLength = 7 };
        private readonly CheckBox _production = Check("เป็น Production (ใช้กับ Exclude Production และคำเตือนตอนเปิด SQL จากประวัติ)"), _shown = Check("แสดงแถบสีในหน้า query");
        private readonly Border _sample = new Border { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };

        public EnvironmentProfileWindow(EnvironmentProfile profile, Func<string, bool> isTaken) : base("SqlAssist: Environment")
        {
            _profile = profile;
            _isTaken = isTaken;
            bool state = EnvironmentSettings.IsBuiltInState(profile.Name);
            _name.Text = profile.Name;
            _name.IsEnabled = !state;
            _label.Text = profile.Label ?? "";
            _color.Text = profile.Color;
            _production.IsChecked = profile.IsProduction;
            _production.IsEnabled = !state;
            _shown.IsChecked = profile.ShowIndicator;
            Form.Children.Add(Field("ชื่อ", _name));
            Form.Children.Add(Field("ข้อความบน badge (ว่าง = ใช้ชื่อ)", _label));
            var color = new StackPanel { Orientation = Orientation.Horizontal };
            color.Children.Add(_color);
            var pick = HistoryOptionsPage.Button("เลือกสี…", PickColor);
            pick.Margin = new Thickness(8, 0, 0, 0);
            color.Children.Add(pick);
            color.Children.Add(_sample);
            Form.Children.Add(Field("สี (#RRGGBB)", color));
            Form.Children.Add(_production);
            Form.Children.Add(_shown);
            _color.TextChanged += (s, e) => ShowSample();
            _label.TextChanged += (s, e) => ShowSample();
            _name.TextChanged += (s, e) => ShowSample();
            ShowSample();
            Finish();
        }

        private void ShowSample() => _sample.Child = EnvironmentUi.Badge(_label.Text.Trim().Length > 0 ? _label.Text.Trim() : _name.Text, _color.Text);

        private void PickColor()
        {
            using (var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true })
            {
                if (EnvironmentColor.TryParse(_color.Text, out byte r, out byte g, out byte b)) dialog.Color = System.Drawing.Color.FromArgb(r, g, b);
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    _color.Text = "#" + dialog.Color.R.ToString("X2") + dialog.Color.G.ToString("X2") + dialog.Color.B.ToString("X2");
            }
        }

        protected override string Accept()
        {
            string name = _name.Text.Trim(), color = _color.Text.Trim().ToUpperInvariant();
            if (name.Length == 0) return "ใส่ชื่อ Environment";
            if (_isTaken(name)) return "มี Environment ชื่อนี้แล้ว";
            if (!EnvironmentColor.TryParse(color, out _, out _, out _)) return "สีต้องอยู่ในรูปแบบ #RRGGBB เช่น #EF4444";
            _profile.Name = name;
            _profile.Label = _label.Text.Trim().Length == 0 ? null : _label.Text.Trim();
            _profile.Color = color;
            _profile.IsProduction = _production.IsChecked == true;
            _profile.ShowIndicator = _shown.IsChecked == true;
            return null;
        }
    }

    /// <summary>Adds or edits one rule, with a test of just that rule before it is accepted.</summary>
    internal sealed class EnvironmentRuleWindow : EnvironmentEditWindow
    {
        private static readonly PatternKind[] Kinds = { PatternKind.Wildcard, PatternKind.Exact, PatternKind.Contains, PatternKind.StartsWith, PatternKind.EndsWith, PatternKind.Regex };
        private readonly EnvironmentRule _rule;
        private readonly ComboBox _environment = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
        private readonly ComboBox _field = new ComboBox { Width = 150 }, _serverKind = KindBox(), _databaseKind = KindBox();
        private readonly TextBox _server = new TextBox { MaxLength = 400 }, _database = new TextBox { MaxLength = 400 };
        private readonly CheckBox _enabled = Check("เปิดใช้งาน Rule นี้");
        private readonly TextBox _testServer = new TextBox { Width = 150 }, _testDatabase = new TextBox { Width = 130 };
        private readonly TextBlock _testResult = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

        public EnvironmentRuleWindow(EnvironmentRule rule, IReadOnlyList<string> environments, string testServer, string testDatabase) : base("SqlAssist: Environment Rule")
        {
            _rule = rule;
            foreach (string name in environments) _environment.Items.Add(name);
            _environment.SelectedItem = rule.Environment;
            _field.Items.Add("Server Name");
            _field.Items.Add("Instance Name");
            _field.SelectedIndex = (int)rule.ServerField;
            _serverKind.SelectedIndex = Array.IndexOf(Kinds, rule.ServerKind);
            _databaseKind.SelectedIndex = Array.IndexOf(Kinds, rule.DatabaseKind);
            _server.Text = rule.ServerPattern ?? "";
            _database.Text = rule.DatabasePattern ?? "";
            _enabled.IsChecked = rule.Enabled;
            _testServer.Text = testServer;
            _testDatabase.Text = testDatabase;

            Form.Children.Add(Field("Environment", _environment));
            var kinds = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            _field.Margin = new Thickness(0, 0, 8, 0);
            kinds.Children.Add(_field);
            kinds.Children.Add(_serverKind);
            var server = new StackPanel();
            server.Children.Add(kinds);
            server.Children.Add(_server);
            Form.Children.Add(Field("Server", server));
            var database = new StackPanel();
            _databaseKind.Margin = new Thickness(0, 0, 0, 4);
            database.Children.Add(_databaseKind);
            database.Children.Add(_database);
            Form.Children.Add(Field("Database", database));
            Form.Children.Add(Note("ต้องตรงทั้ง Server และ Database ใส่ * หรือเว้นว่างเมื่อไม่สนใจค่านั้น ไม่แยกตัวพิมพ์ใหญ่เล็ก Wildcard ใช้ * และ ? ได้"));
            Form.Children.Add(_enabled);
            var test = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            test.Children.Add(_testServer);
            _testDatabase.Margin = new Thickness(6, 0, 6, 0);
            test.Children.Add(_testDatabase);
            var run = HistoryOptionsPage.Button("Test Rule", Test);
            run.Margin = new Thickness(0);
            test.Children.Add(run);
            Form.Children.Add(Field("ทดสอบกับ Server / Database", test));
            Form.Children.Add(_testResult);
            Finish();
        }

        private static ComboBox KindBox()
        {
            var box = new ComboBox { Width = 170, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (string label in new[] { "Wildcard (*, ?)", "Exact Match", "Contains", "Starts With", "Ends With", "Regular Expression" }) box.Items.Add(label);
            return box;
        }

        private void Read(EnvironmentRule rule)
        {
            rule.Environment = _environment.SelectedItem as string;
            rule.ServerField = (ServerField)Math.Max(0, _field.SelectedIndex);
            rule.ServerKind = Kinds[Math.Max(0, _serverKind.SelectedIndex)];
            rule.DatabaseKind = Kinds[Math.Max(0, _databaseKind.SelectedIndex)];
            rule.ServerPattern = _server.Text.Trim();
            rule.DatabasePattern = _database.Text.Trim();
            rule.Enabled = _enabled.IsChecked == true;
        }

        private void Test()
        {
            var rule = new EnvironmentRule();
            Read(rule);
            string problem = EnvironmentResolver.Validate(rule);
            if (problem != null) { _testResult.Text = "⚠ " + problem; return; }
            if (_testServer.Text.Trim().Length == 0) { _testResult.Text = "ใส่ชื่อ Server ที่จะทดสอบก่อน"; return; }
            rule.Enabled = true;   // a switched-off rule can be tried before it is switched on
            var alone = EnvironmentSettings.CreateDefault();
            alone.Rules.Clear();
            if (alone.Find(rule.Environment) == null) alone.Profiles.Add(new EnvironmentProfile { Name = rule.Environment ?? "?", Color = "#6B7280" });
            alone.Rules.Add(rule);
            var match = new EnvironmentResolver(alone).Resolve(_testServer.Text.Trim(), _testDatabase.Text.Trim());
            _testResult.Text = match.Problem != null ? "⚠ " + match.Problem : match.RuleIndex == 0 ? "✔ ตรงกับ Rule นี้ → " + rule.Environment : "✖ ไม่ตรงกับ Rule นี้";
        }

        protected override string Accept()
        {
            var edited = new EnvironmentRule();
            Read(edited);
            if (edited.Environment == null) return "เลือก Environment";
            string problem = EnvironmentResolver.Validate(edited);
            if (problem != null) return problem;
            Read(_rule);
            return null;
        }
    }
}
