using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace SqlAssist.History
{
    /// <summary>The dockable "Query History" window (Tools > SqlAssist > Query History).</summary>
    [Guid("c2d7f0a4-6e58-4b1d-9a3f-51b7e8d24c60")]
    public sealed class QueryHistoryToolWindow : ToolWindowPane
    {
        private readonly QueryHistoryControl _control = new QueryHistoryControl();

        public QueryHistoryToolWindow() : base(null)
        {
            Caption = "SqlAssist Query History";
            Content = _control;
        }

        /// <summary>Called each time the window is shown from the menu: put the caret in the search box.</summary>
        public void FocusSearch()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _control.FocusSearch();
        }
    }
}
