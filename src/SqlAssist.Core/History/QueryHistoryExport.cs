using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace SqlAssist.Core.History
{
    public enum HistoryExportFormat { Sql, Json, Csv }

    /// <summary>Selected history entries as a file. Written one by one, so exporting many long scripts does not hold them all.</summary>
    public static class QueryHistoryExport
    {
        public static HistoryExportFormat FormatOf(string path)
        {
            string extension = Path.GetExtension(path);
            if (string.Equals(extension, ".json", StringComparison.OrdinalIgnoreCase)) return HistoryExportFormat.Json;
            return string.Equals(extension, ".csv", StringComparison.OrdinalIgnoreCase) ? HistoryExportFormat.Csv : HistoryExportFormat.Sql;
        }

        public static void Write(TextWriter output, IEnumerable<QueryHistoryEntry> entries, HistoryExportFormat format)
        {
            switch (format)
            {
                case HistoryExportFormat.Json: WriteJson(output, entries); break;
                case HistoryExportFormat.Csv: WriteCsv(output, entries); break;
                default: WriteSql(output, entries); break;
            }
        }

        private static void WriteSql(TextWriter output, IEnumerable<QueryHistoryEntry> entries)
        {
            foreach (var entry in entries)
            {
                output.WriteLine("-- " + Local(entry.StartUtc) + "  " + entry.Status + (entry.DurationMs == null ? "" : "  " + entry.DurationMs + " ms"));
                output.WriteLine("-- Server: " + OneLine(entry.Server) + "  Database: " + OneLine(entry.Database) + "  Environment: " + OneLine(entry.Environment));
                if (!string.IsNullOrEmpty(entry.Note)) output.WriteLine("-- Note: " + OneLine(entry.Note));
                if (!string.IsNullOrEmpty(entry.Tags)) output.WriteLine("-- Tags: " + OneLine(entry.Tags));
                if (entry.IsTruncated) output.WriteLine("-- WARNING: only the beginning of this script was saved");
                output.WriteLine(entry.Sql);
                output.WriteLine("GO");
                output.WriteLine();
            }
        }

        private static void WriteCsv(TextWriter output, IEnumerable<QueryHistoryEntry> entries)
        {
            output.WriteLine("Id,Start,End,DurationMs,Status,Server,Database,Environment,Document,Rows,Error,Favorite,Note,Tags,Truncated,Redacted,Hash,Sql");
            foreach (var e in entries)
                output.WriteLine(string.Join(",", new[]
                {
                    Text(e.Id), Local(e.StartUtc), e.EndUtc == null ? "" : Local(e.EndUtc.Value), Text(e.DurationMs), e.Status.ToString(), e.Server, e.Database,
                    e.Environment, e.Document, Text(e.Rows), e.Error, e.IsFavorite.ToString(), e.Note, e.Tags, e.IsTruncated.ToString(), e.IsRedacted.ToString(), e.Hash, e.Sql,
                }.Select(Cell)));
        }

        /// <summary>Quoted, and with an apostrophe in front of anything a spreadsheet would run as a formula.</summary>
        private static string Cell(string value)
        {
            value = value ?? "";
            if (value.Length > 0 && "=+-@\t\r".IndexOf(value[0]) >= 0) value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        private static void WriteJson(TextWriter output, IEnumerable<QueryHistoryEntry> entries)
        {
            var serializer = new DataContractJsonSerializer(typeof(Item));
            output.Write("[");
            string separator = Environment.NewLine;
            foreach (var e in entries)
            {
                using (var stream = new MemoryStream())
                {
                    serializer.WriteObject(stream, new Item
                    {
                        Id = e.Id, Start = Iso(e.StartUtc), End = e.EndUtc == null ? null : Iso(e.EndUtc.Value), DurationMs = e.DurationMs, Status = e.Status.ToString(),
                        Server = e.Server, Database = e.Database, Environment = e.Environment, Document = e.Document, Rows = e.Rows, Error = e.Error,
                        Favorite = e.IsFavorite, Note = e.Note, Tags = e.Tags, Truncated = e.IsTruncated, Redacted = e.IsRedacted, Hash = e.Hash, Sql = e.Sql,
                    });
                    output.Write(separator + Encoding.UTF8.GetString(stream.ToArray()));
                }
                separator = "," + Environment.NewLine;
            }
            output.WriteLine(Environment.NewLine + "]");
        }

        private static string OneLine(string text) => string.Join(" ", (text ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
        private static string Text(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";
        private static string Local(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

        [DataContract]
        private sealed class Item
        {
            [DataMember(Name = "id", Order = 0)] public long Id;
            [DataMember(Name = "start", Order = 1)] public string Start;
            [DataMember(Name = "end", Order = 2)] public string End;
            [DataMember(Name = "durationMs", Order = 3)] public long? DurationMs;
            [DataMember(Name = "status", Order = 4)] public string Status;
            [DataMember(Name = "server", Order = 5)] public string Server;
            [DataMember(Name = "database", Order = 6)] public string Database;
            [DataMember(Name = "environment", Order = 7)] public string Environment;
            [DataMember(Name = "document", Order = 8)] public string Document;
            [DataMember(Name = "rows", Order = 9)] public long? Rows;
            [DataMember(Name = "error", Order = 10)] public string Error;
            [DataMember(Name = "favorite", Order = 11)] public bool Favorite;
            [DataMember(Name = "note", Order = 12)] public string Note;
            [DataMember(Name = "tags", Order = 13)] public string Tags;
            [DataMember(Name = "truncated", Order = 14)] public bool Truncated;
            [DataMember(Name = "redacted", Order = 15)] public bool Redacted;
            [DataMember(Name = "hash", Order = 16)] public string Hash;
            [DataMember(Name = "sql", Order = 17)] public string Sql;
        }
    }
}
