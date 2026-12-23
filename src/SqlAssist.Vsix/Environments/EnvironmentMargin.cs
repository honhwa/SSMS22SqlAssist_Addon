using System;
using System.ComponentModel.Composition;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using SqlAssist.Connection;
using SqlAssist.Core.Environments;
using SqlAssist.Editor;
using SqlAssist.History;
using SqlAssist.Settings;

namespace SqlAssist.Environments
{
    // One margin per edge: the editor lays them out itself, so nothing of SSMS's own window is touched.
    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name(EnvironmentMargin.TopName)]
    [MarginContainer(PredefinedMarginNames.Top)]
    [ContentType(SqlContentType.Name)]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class TopEnvironmentMarginProvider : IWpfTextViewMarginProvider
    {
        public IWpfTextViewMargin CreateMargin(IWpfTextViewHost host, IWpfTextViewMargin container) => EnvironmentMargin.Create(host, IndicatorPosition.Top, EnvironmentMargin.TopName);
    }

    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name(EnvironmentMargin.BottomName)]
    [MarginContainer(PredefinedMarginNames.Bottom)]
    [ContentType(SqlContentType.Name)]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class BottomEnvironmentMarginProvider : IWpfTextViewMarginProvider
    {
        public IWpfTextViewMargin CreateMargin(IWpfTextViewHost host, IWpfTextViewMargin container) => EnvironmentMargin.Create(host, IndicatorPosition.Bottom, EnvironmentMargin.BottomName);
    }

    [Export(typeof(IWpfTextViewMarginProvider))]
    [Name(EnvironmentMargin.LeftName)]
    [MarginContainer(PredefinedMarginNames.Left)]
    [ContentType(SqlContentType.Name)]
    [TextViewRole(PredefinedTextViewRoles.Document)]
    internal sealed class LeftEnvironmentMarginProvider : IWpfTextViewMarginProvider
    {
        public IWpfTextViewMargin CreateMargin(IWpfTextViewHost host, IWpfTextViewMargin container) => EnvironmentMargin.Create(host, IndicatorPosition.Left, EnvironmentMargin.LeftName);
    }

    /// <summary>The colour and the line of text at one edge of a query editor. It shows its own window's connection only, and UNKNOWN
    /// for as long as that cannot be read.</summary>
    internal sealed class EnvironmentMargin : Border, IWpfTextViewMargin
    {
        public const string TopName = "SqlAssist Environment Top", BottomName = "SqlAssist Environment Bottom", LeftName = "SqlAssist Environment Left";
        private const double LeftWidth = 4;

        private readonly IWpfTextView _view;
        private readonly IndicatorPosition _edge;
        private readonly string _name;
        private QueryWindow _window;
        private bool _disposed, _loggedMissing;

        public static IWpfTextViewMargin Create(IWpfTextViewHost host, IndicatorPosition edge, string name)
        {
            try { return new EnvironmentMargin(host.TextView, edge, name); }
            catch (Exception ex)
            {
                Log.Error("Environment indicator: creating the margin", ex);
                return null;   // the editor opens without it
            }
        }

        private EnvironmentMargin(IWpfTextView view, IndicatorPosition edge, string name)
        {
            _view = view; _edge = edge; _name = name;
            ClipToBounds = true;
            Focusable = false;
            SnapsToDevicePixels = true;
            Visibility = Visibility.Collapsed;
            _view.VisualElement.Loaded += OnShown;       // also each time its tab comes to the front
            _view.GotAggregateFocus += OnFocus;
            _view.Closed += OnViewClosed;
            SettingsProvider.Saved += Render;
            SystemParameters.StaticPropertyChanged += OnSystemChanged;
            if (_view.VisualElement.IsLoaded) Attach();
        }

        private void OnShown(object sender, RoutedEventArgs e) => Attach();
        private void OnFocus(object sender, EventArgs e) => Attach();
        private void OnViewClosed(object sender, EventArgs e) => Dispose();

        private void OnSystemChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SystemParameters.HighContrast)) Render();
        }

        private void Attach()
        {
            if (_disposed) return;
            try
            {
#pragma warning disable VSTHRD010 // WPF and editor events: always the UI thread.
                QueryHistoryService.Hook();
                if (_window != null) { _window.Refresh(); Render(); return; }
                _window = QueryWindow.Find(_view);
#pragma warning restore VSTHRD010
                if (_window != null)
                {
                    _window.StateChanged += Render;
                    _window.Closed += OnWindowClosed;
                }
                else if (!_loggedMissing && _edge == IndicatorPosition.Top)
                {
                    _loggedMissing = true;
                    Log.Info("Environment indicator: no SSMS query window found for this editor");
                }
                Render();
            }
            catch (Exception ex) { Log.Error("Environment indicator", ex); }
        }

        private void OnWindowClosed() => Detach();

        private void Detach()
        {
            if (_window == null) return;
            _window.StateChanged -= Render;
            _window.Closed -= OnWindowClosed;
            _window = null;
        }

        private void Render()
        {
            if (_disposed) return;
            try
            {
                var resolver = SettingsProvider.GetEnvironments(out var settings);
                bool bar = settings.ShowsBar(_edge), text = settings.ShowsText(_edge);
                var state = _window?.State;
                var match = state == null || !state.IsReadable ? resolver.Unknown
                    : !state.IsConnected ? resolver.Disconnected : resolver.ResolveAll(state.Servers, state.Database);
                if (!(bar || text) || !match.Profile.ShowIndicator)
                {
                    Child = null;
                    Visibility = Visibility.Collapsed;
                    return;
                }
                string status = state == null || !state.IsReadable ? "Connection unknown" : state.IsConnected ? "Connected" : "Disconnected";
                Child = Build(settings, match, _edge, bar, text, state, status);
                ToolTip = Describe(match, state, status);
                System.Windows.Automation.AutomationProperties.SetName(this, "Environment: " + match.Profile.DisplayName + ", " + status);
                Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                Log.Error("Environment indicator: drawing", ex);
                // No colour is better than the previous connection's colour.
                Child = null;
                Visibility = Visibility.Collapsed;
            }
        }

        internal static UIElement Build(EnvironmentSettings settings, EnvironmentMatch match, IndicatorPosition edge, bool bar, bool text, QueryWindowState state, string status)
        {
            var color = EnvironmentUi.Brush(match.Profile.Color);
            if (edge == IndicatorPosition.Left) return new Border { Width = LeftWidth, Background = color };
            var stack = new DockPanel();
            stack.SetResourceReference(Panel.BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
            if (bar)
            {
                var strip = new Border { Height = settings.BarHeight, Background = color };
                // At the outer edge, with the text between it and the SQL.
                DockPanel.SetDock(strip, edge == IndicatorPosition.Top ? Dock.Top : Dock.Bottom);
                stack.Children.Add(strip);
            }
            if (text)
            {
                var line = EnvironmentUi.Line(settings, match, state?.Server, state?.Database, status);
                line.Margin = new Thickness(6, 2, 6, 2);
                stack.Children.Add(line);
            }
            return stack;
        }

        private static string Describe(EnvironmentMatch match, QueryWindowState state, string status)
        {
            var text = new StringBuilder("Environment: ").Append(match.Name);
            if (state != null && state.IsConnected)
                text.Append("\nServer: ").Append(state.Server).Append("\nDatabase: ").Append(state.Database ?? "?");
            text.Append("\nสถานะ: ").Append(status);
            if (match.RuleIndex >= 0) text.Append("\nตรงกับ Rule ที่ ").Append(match.RuleIndex + 1);
            else if (match.IsUnknown && state != null && state.IsConnected && match.Problem == null)
                text.Append("\nไม่มี Rule ที่ตรงกัน กำหนดได้ที่ Tools › SqlAssist › Options… › Environment Colors");
            if (match.Conflicts.Count > 0) text.Append("\n⚠ มี Rule อื่นที่ตรงกันแต่ให้ผลต่าง: ").Append(string.Join(", ", match.Conflicts));
            if (match.Problem != null) text.Append("\n⚠ ").Append(match.Problem);
            return text.ToString();
        }

        public FrameworkElement VisualElement => this;
        public double MarginSize => _edge == IndicatorPosition.Left ? ActualWidth : ActualHeight;
        public bool Enabled => !_disposed;
        public ITextViewMargin GetTextViewMargin(string marginName) => string.Equals(marginName, _name, StringComparison.OrdinalIgnoreCase) ? this : null;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _view.VisualElement.Loaded -= OnShown;
            _view.GotAggregateFocus -= OnFocus;
            _view.Closed -= OnViewClosed;
            SettingsProvider.Saved -= Render;
            SystemParameters.StaticPropertyChanged -= OnSystemChanged;
            Detach();
            Child = null;
        }
    }
}
