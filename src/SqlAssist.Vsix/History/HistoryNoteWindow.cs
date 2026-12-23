using System;
using System.Windows;
using System.Windows.Controls;
using SqlAssist.Settings;

namespace SqlAssist.History
{
    /// <summary>Edits the note and the tags of one history entry.</summary>
    internal sealed class HistoryNoteWindow : Window
    {
        private readonly TextBox _note = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 110, MaxLength = 4000, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly TextBox _tags = new TextBox { MaxLength = 500 };

        public HistoryNoteWindow(string note, string tags)
        {
            Title = "SqlAssist: Note และ Tags";
            Width = 460;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 13;
            SettingsAppearance.Apply(this);
            _note.Text = note ?? "";
            _tags.Text = tags ?? "";

            var panel = new StackPanel { Margin = new Thickness(18) };
            panel.Children.Add(new TextBlock { Text = "Note", Margin = new Thickness(0, 0, 0, 4) });
            panel.Children.Add(_note);
            panel.Children.Add(new TextBlock { Text = "Tags (คั่นด้วย comma)", Margin = new Thickness(0, 12, 0, 4) });
            panel.Children.Add(_tags);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var save = new Button { Content = "บันทึก", Width = 90, Height = 32, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
            save.Click += (s, e) => DialogResult = true;
            buttons.Children.Add(save);
            buttons.Children.Add(new Button { Content = "ยกเลิก", Width = 90, Height = 32, IsCancel = true });
            panel.Children.Add(buttons);
            Content = panel;
            Loaded += (s, e) => _note.Focus();
        }

        public string Note => _note.Text.Trim();
        public string Tags => string.Join(", ", Array.FindAll(Array.ConvertAll(_tags.Text.Split(','), t => t.Trim()), t => t.Length > 0));
    }
}
