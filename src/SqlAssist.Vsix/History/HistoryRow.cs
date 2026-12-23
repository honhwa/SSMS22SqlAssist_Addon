using System;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Windows.Media;
using SqlAssist.Core.History;
using SqlAssist.Environments;

namespace SqlAssist.History
{
    /// <summary>One line of the history grid.</summary>
    internal sealed class HistoryRow : INotifyPropertyChanged
    {
        private static readonly Brush FavoriteBrush = EnvironmentUi.Brush("#EAB308");

        public HistoryRow(QueryHistoryEntry entry) { Entry = entry; }

        public QueryHistoryEntry Entry { get; }
        public event PropertyChangedEventHandler PropertyChanged;

        public string Star => Entry.IsFavorite ? "★" : "☆";
        public string StarHint => Entry.IsFavorite ? "เอาออกจากรายการโปรด" : "เพิ่มเป็นรายการโปรด";
        public Brush StarBrush => Entry.IsFavorite ? FavoriteBrush : Brushes.Gray;
        public string Time => LocalTime(Entry.StartUtc);
        public string Environment => Entry.Environment;
        public Brush EnvironmentBrush => EnvironmentUi.Brush(Entry.EnvironmentColor);
        public Brush EnvironmentText => EnvironmentUi.TextOn(Entry.EnvironmentColor);
        public string Server => Entry.Server;
        public string Database => Entry.Database;
        public string Duration => DurationText(Entry.DurationMs);
        public string Status => StatusText(Entry.Status);
        public string Rows => Entry.Rows?.ToString("N0", CultureInfo.CurrentCulture);
        public string Runs => Entry.RunCount.ToString("N0", CultureInfo.CurrentCulture);
        public string Note => string.IsNullOrEmpty(Entry.Tags) ? OneLine(Entry.Note) : "[" + Entry.Tags + "] " + OneLine(Entry.Note);
        public string Sql => OneLine(Entry.Sql);

        public void SetFavorite(bool favorite)
        {
            Entry.IsFavorite = favorite;
            foreach (string name in new[] { nameof(Star), nameof(StarHint), nameof(StarBrush) })
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public static string StatusText(ExecutionStatus status)
        {
            switch (status)
            {
                case ExecutionStatus.Running: return "▶ Running";
                case ExecutionStatus.Success: return "✔ OK";
                case ExecutionStatus.Failed: return "✖ Error";
                case ExecutionStatus.Cancelled: return "■ Cancelled";
                default: return "? Unknown";
            }
        }

        public static string LocalTime(DateTime utc)
        {
            var local = utc.ToLocalTime();
            return local.ToString(local.Date == DateTime.Today ? "HH:mm:ss" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        public static string DurationText(long? ms)
        {
            if (ms == null) return "";
            if (ms < 1000) return ms + " ms";
            var span = TimeSpan.FromMilliseconds(ms.Value);
            if (ms < 60000) return span.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s";
            return (span.TotalHours >= 1 ? (int)span.TotalHours + "h " : "") + span.Minutes + "m " + span.Seconds.ToString("00", CultureInfo.InvariantCulture) + "s";
        }

        private static string OneLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var line = new StringBuilder(text.Length);
            foreach (char c in text)
                if (!char.IsWhiteSpace(c)) line.Append(c);
                else if (line.Length > 0 && line[line.Length - 1] != ' ') line.Append(' ');
            return line.ToString();
        }
    }
}
