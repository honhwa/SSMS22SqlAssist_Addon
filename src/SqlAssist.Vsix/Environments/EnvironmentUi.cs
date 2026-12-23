using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;
using SqlAssist.Core.Environments;

namespace SqlAssist.Environments
{
    /// <summary>How an environment looks, the same in the editor, in Query History and in Options.</summary>
    internal static class EnvironmentUi
    {
        public static Brush Brush(string color)
        {
            if (!EnvironmentColor.TryParse(color, out byte r, out byte g, out byte b)) return Brushes.Gray;
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        public static Brush TextOn(string color) =>
            EnvironmentColor.TryParse(color, out byte r, out byte g, out byte b) && EnvironmentColor.PrefersBlackText(r, g, b) ? Brushes.Black : Brushes.White;

        /// <summary>The name on its colour. In High Contrast the system's colours carry the text and the environment's is the border.</summary>
        public static Border Badge(string text, string color)
        {
            var label = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            var badge = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 1, 6, 1), VerticalAlignment = VerticalAlignment.Center, Child = label };
            if (SystemParameters.HighContrast)
            {
                badge.BorderThickness = new Thickness(2);
                badge.BorderBrush = Brush(color);
                badge.SetResourceReference(Border.BackgroundProperty, SystemColors.WindowBrushKey);
                label.SetResourceReference(TextBlock.ForegroundProperty, SystemColors.WindowTextBrushKey);
            }
            else
            {
                badge.Background = Brush(color);
                label.Foreground = TextOn(color);
            }
            return badge;
        }

        /// <summary>The text line: badge, server, database, status.</summary>
        public static FrameworkElement Line(EnvironmentSettings settings, EnvironmentMatch match, string server, string database, string status)
        {
            var line = new DockPanel { LastChildFill = false };
            void Add(UIElement element)
            {
                DockPanel.SetDock(element, Dock.Left);
                line.Children.Add(element);
            }
            void Text(string text)
            {
                if (string.IsNullOrEmpty(text)) return;
                if (line.Children.Count > 0)
                {
                    var separator = new Border { Width = 1, Margin = new Thickness(8, 3, 8, 3) };
                    separator.SetResourceReference(Border.BackgroundProperty, EnvironmentColors.ToolWindowBorderBrushKey);
                    Add(separator);
                }
                var block = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                block.SetResourceReference(TextBlock.ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);
                Add(block);
            }
            bool doubtful = match.Conflicts.Count > 0 || match.Problem != null;
            if (settings.ShowsName) Add(Badge((doubtful ? "⚠ " : "") + match.Profile.DisplayName, match.Profile.Color));
            if (settings.Style != IndicatorStyle.ColorBar)
            {
                if (settings.ShowServer) Text(server);
                if (settings.ShowDatabase) Text(database);
                if (settings.ShowStatus) Text(status);
            }
            return line;
        }
    }
}
