using System;
using System.Collections.Generic;
using System.Linq;
using SqlAssist.Core.Environments;

namespace SqlAssist.Core.History
{
    /// <summary>Stored as numbers: never renumber.</summary>
    public enum ExecutionStatus { Running = 0, Success = 1, Failed = 2, Cancelled = 3, Unknown = 4 }

    /// <summary>One execution of one script.</summary>
    public sealed class QueryHistoryEntry
    {
        public long Id { get; set; }
        public DateTime StartUtc { get; set; }
        public DateTime? EndUtc { get; set; }
        public long? DurationMs { get; set; }
        public string Server { get; set; }
        public string Database { get; set; }
        /// <summary>The environment's name, colour and kind as they were when the query ran.</summary>
        public string Environment { get; set; }
        public string EnvironmentColor { get; set; }
        public bool IsProduction { get; set; }
        public string Document { get; set; }
        public ExecutionStatus Status { get; set; }
        public string Error { get; set; }
        /// <summary>SSMS's total over all batches. It does not say whether rows were changed or returned.</summary>
        public long? Rows { get; set; }
        public bool IsFavorite { get; set; }
        public string Note { get; set; }
        public string Tags { get; set; }
        public string Hash { get; set; }
        /// <summary>Secrets were replaced before saving.</summary>
        public bool IsRedacted { get; set; }
        /// <summary>Only the beginning was kept (Maximum SQL Text Size).</summary>
        public bool IsTruncated { get; set; }
        /// <summary>The whole text, or only its beginning in a list page.</summary>
        public string Sql { get; set; }
        /// <summary>How many executions this row stands for when identical SQL is grouped; otherwise 1.</summary>
        public int RunCount { get; set; } = 1;
    }

    public sealed class QueryHistoryOptions
    {
        public const int MinEntries = 10, MaxEntriesLimit = 1000000, MaxRetentionDays = 3650, MaxSqlKilobytesLimit = 16 * 1024;

        /// <summary>Off until the user turns it on, having been told what is kept and where.</summary>
        public bool Enabled { get; set; }
        public int MaxEntries { get; set; } = 10000;
        public int RetentionDays { get; set; } = 90;
        public int MaxSqlKilobytes { get; set; } = 1024;
        public bool SaveFailed { get; set; } = true;
        public bool SaveCancelled { get; set; } = true;
        public bool ExcludeProduction { get; set; }
        public bool ProtectFavorites { get; set; } = true;
        /// <summary>On: secrets are replaced and the rest is saved. Off: a script with secrets is not saved at all.</summary>
        public bool RedactSensitiveData { get; set; } = true;
        /// <summary>Names, * and ? allowed.</summary>
        public List<string> ExcludedServers { get; } = new List<string>();
        public List<string> ExcludedDatabases { get; } = new List<string>();

        /// <summary>Whether a query about to run on this connection may be saved at all.</summary>
        public bool Allows(string server, string database, EnvironmentMatch environment) =>
            Enabled
            && !(ExcludeProduction && environment.MayBeProduction)
            && !ExcludedServers.Any(p => EnvironmentResolver.ServerForms(server ?? "").Any(form => EnvironmentResolver.WildcardMatches(p, form)))
            && !ExcludedDatabases.Any(p => EnvironmentResolver.WildcardMatches(p, database ?? ""));

        /// <summary>Whether an execution that ended like this stays.</summary>
        public bool Keeps(ExecutionStatus status) =>
            status == ExecutionStatus.Failed ? SaveFailed : status != ExecutionStatus.Cancelled || SaveCancelled;
    }

    public enum HistorySort { Newest, Oldest, Slowest, Fastest }

    public sealed class QueryHistoryFilter
    {
        /// <summary>Every word must appear in the SQL, server, database, document, note or tags.</summary>
        public string Text { get; set; }
        public string Server { get; set; }
        public string Database { get; set; }
        public string Environment { get; set; }
        public ExecutionStatus? Status { get; set; }
        public DateTime? FromUtc { get; set; }
        /// <summary>Exclusive.</summary>
        public DateTime? ToUtc { get; set; }
        public long? MinDurationMs { get; set; }
        public bool FavoritesOnly { get; set; }
        public bool GroupIdentical { get; set; }
        public HistorySort Sort { get; set; }
        public int Offset { get; set; }
        public int Limit { get; set; } = 200;
    }

    public sealed class QueryHistoryPage
    {
        /// <summary>With only the beginning of each SQL text.</summary>
        public IReadOnlyList<QueryHistoryEntry> Entries { get; set; }
        /// <summary>How many rows the filter gives in all.</summary>
        public int Total { get; set; }
    }

    public enum HistoryPeriod { Today, Yesterday, Last7Days, Last30Days, Custom, All }

    public static class HistoryPeriods
    {
        /// <summary>The UTC range of whole local days; <paramref name="from"/> and <paramref name="to"/> (inclusive) only count for Custom.</summary>
        public static void Apply(QueryHistoryFilter filter, HistoryPeriod period, DateTime localNow, DateTime? from = null, DateTime? to = null)
        {
            DateTime today = localNow.Date;
            DateTime? start = null, end = null;
            switch (period)
            {
                case HistoryPeriod.Today: start = today; break;
                case HistoryPeriod.Yesterday: start = today.AddDays(-1); end = today; break;
                case HistoryPeriod.Last7Days: start = today.AddDays(-6); break;
                case HistoryPeriod.Last30Days: start = today.AddDays(-29); break;
                case HistoryPeriod.Custom:
                    if (from > to) (from, to) = (to, from);
                    start = from?.Date;
                    end = to?.Date.AddDays(1);
                    break;
            }
            filter.FromUtc = ToUtc(start);
            filter.ToUtc = ToUtc(end);
        }

        private static DateTime? ToUtc(DateTime? local) => local == null ? (DateTime?)null : DateTime.SpecifyKind(local.Value, DateTimeKind.Local).ToUniversalTime();
    }

    public static class HistoryOpenCheck
    {
        /// <summary>What to tell the user before SQL from the history goes to another place than it ran on (Thai); empty when nothing
        /// differs. The connection is never switched for them.</summary>
        /// <param name="server">Where the SQL is about to go; null when that window has no connection.</param>
        public static IReadOnlyList<string> Warnings(QueryHistoryEntry entry, string server, string database, EnvironmentMatch target)
        {
            var warnings = new List<string>();
            if (string.IsNullOrEmpty(server))
                warnings.Add("Query นี้เคยรันที่ " + Place(entry.Server, entry.Database) + " แต่ปลายทางยังไม่ได้เชื่อมต่อ");
            else
            {
                if (!Same(entry.Server, server) || !Same(entry.Database, database))
                    warnings.Add("Query นี้เคยรันที่ " + Place(entry.Server, entry.Database) + " แต่ปลายทางคือ " + Place(server, database));
                if (entry.IsProduction && !target.IsProduction)
                    warnings.Add("ประวัติมาจาก Production (" + entry.Environment + ") แต่ปลายทางเป็น " + target.Name);
                else if (!entry.IsProduction && target.MayBeProduction)
                    warnings.Add(target.IsProduction ? "⚠ ปลายทางเป็น PRODUCTION (" + target.Name + ") แต่ประวัติมาจาก " + entry.Environment
                        : "⚠ ปลายทางอาจเป็น PRODUCTION: Environment Rules ให้ผลไม่ตรงกันหรือตรวจไม่ได้");
                else if (!Same(entry.Environment, target.Name))
                    warnings.Add("Environment ต่างกัน: " + entry.Environment + " → " + target.Name);
            }
            if (entry.IsTruncated) warnings.Add("SQL ถูกเก็บไว้ไม่ครบเพราะยาวเกินขนาดที่กำหนด ห้ามรันโดยไม่ตรวจ");
            if (entry.IsRedacted) warnings.Add("ข้อมูลลับใน SQL ถูกแทนด้วย '***' ต้องใส่ค่าใหม่ก่อนรัน");
            return warnings;
        }

        private static string Place(string server, string database) => (server ?? "?") + " / " + (string.IsNullOrEmpty(database) ? "?" : database);
        private static bool Same(string a, string b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);
    }
}
