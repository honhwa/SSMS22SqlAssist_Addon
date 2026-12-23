using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace SqlAssist.Core.Environments
{
    /// <summary>Environment settings as JSON: what Export writes and Import reads, and how settings.xml keeps them.</summary>
    public static class EnvironmentJson
    {
        private const int CurrentVersion = 1;
        public const int MaxLength = 1024 * 1024;

        public static string Write(EnvironmentSettings settings)
        {
            var file = new FileDto
            {
                Version = CurrentVersion,
                Enabled = settings.Enabled, Position = settings.Position.ToString(), Style = settings.Style.ToString(), BarHeight = settings.BarHeight,
                ShowEnvironment = settings.ShowEnvironment, ShowServer = settings.ShowServer, ShowDatabase = settings.ShowDatabase, ShowStatus = settings.ShowStatus,
                Environments = settings.Profiles.Select(p => new ProfileDto { Name = p.Name, Label = p.Label, Color = p.Color, IsProduction = p.IsProduction, ShowIndicator = p.ShowIndicator }).ToArray(),
                Rules = settings.Rules.Select(r => new RuleDto
                {
                    Enabled = r.Enabled, ServerField = r.ServerField.ToString(), ServerMatch = r.ServerKind.ToString(), Server = r.ServerPattern,
                    DatabaseMatch = r.DatabaseKind.ToString(), Database = r.DatabasePattern, Environment = r.Environment,
                }).ToArray(),
            };
            using (var stream = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, new UTF8Encoding(false), ownsStream: false, indent: true, indentChars: "  "))
                    new DataContractJsonSerializer(typeof(FileDto)).WriteObject(writer, file);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        /// <summary>Reads settings strictly: anything that would not mean what the file says is an error, never a guess.</summary>
        /// <exception cref="FormatException">With a Thai message for the user.</exception>
        public static EnvironmentSettings Read(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) throw new FormatException("ไฟล์ว่าง");
            if (json.Length > MaxLength) throw new FormatException("ไฟล์ใหญ่เกิน 1 MB");
            FileDto file;
            try
            {
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json.TrimStart('\uFEFF'))))
                    file = (FileDto)new DataContractJsonSerializer(typeof(FileDto)).ReadObject(stream);
            }
            catch (Exception ex) when (ex is SerializationException || ex is System.Xml.XmlException || ex is FormatException || ex is InvalidCastException)
            {
                throw new FormatException("ไม่ใช่ไฟล์ JSON ของ Environment Colors", ex);
            }
            if (file?.Environments == null || file.Rules == null) throw new FormatException("ไฟล์ไม่มีรายการ environments หรือ rules");
            if (file.Version > CurrentVersion) throw new FormatException("ไฟล์มาจาก SqlAssist เวอร์ชันใหม่กว่า");

            var settings = new EnvironmentSettings
            {
                Enabled = file.Enabled ?? true,
                Position = Parse(file.Position, IndicatorPosition.Top),
                Style = Parse(file.Style, IndicatorStyle.ColorBarAndBadge),
                BarHeight = Math.Max(EnvironmentSettings.MinBarHeight, Math.Min(EnvironmentSettings.MaxBarHeight, file.BarHeight ?? 6)),
                ShowEnvironment = file.ShowEnvironment ?? true, ShowServer = file.ShowServer ?? true,
                ShowDatabase = file.ShowDatabase ?? true, ShowStatus = file.ShowStatus ?? true,
            };
            if (settings.Position == 0 || ((int)settings.Position & ~7) != 0) throw new FormatException("ตำแหน่งแสดงผลไม่ถูกต้อง: " + file.Position);
            settings.Profiles.AddRange(Items(file.Environments).Select(p => new EnvironmentProfile
            { Name = p.Name?.Trim(), Label = p.Label, Color = p.Color?.Trim(), IsProduction = p.IsProduction, ShowIndicator = p.ShowIndicator ?? true }));
            settings.Rules.AddRange(Items(file.Rules).Select(r => new EnvironmentRule
            {
                Enabled = r.Enabled ?? true, ServerField = Parse(r.ServerField, ServerField.ServerName),
                ServerKind = Parse(r.ServerMatch, PatternKind.Wildcard), ServerPattern = r.Server ?? "*",
                DatabaseKind = Parse(r.DatabaseMatch, PatternKind.Wildcard), DatabasePattern = r.Database ?? "*", Environment = r.Environment?.Trim(),
            }));
            settings.EnsureStates();
            var problems = settings.Validate();
            if (problems.Count > 0) throw new FormatException(string.Join(Environment.NewLine, problems.Take(10)));
            return settings;
        }

        private static IEnumerable<T> Items<T>(T[] items) where T : class => items.Select(i => i ?? throw new FormatException("มีรายการว่าง (null) ในไฟล์"));

        private static T Parse<T>(string text, T fallback) where T : struct
        {
            if (string.IsNullOrWhiteSpace(text)) return fallback;
            // Names only: Enum.TryParse would also take any number.
            if (!char.IsLetter(text.Trim()[0]) || !Enum.TryParse(text, true, out T value)) throw new FormatException("ค่าไม่ถูกต้อง: " + text);
            return value;
        }

        [DataContract]
        private sealed class FileDto
        {
            [DataMember(Name = "version", Order = 0)] public int Version;
            [DataMember(Name = "enabled", Order = 1)] public bool? Enabled;
            [DataMember(Name = "position", Order = 2)] public string Position;
            [DataMember(Name = "style", Order = 3)] public string Style;
            [DataMember(Name = "barHeight", Order = 4)] public int? BarHeight;
            [DataMember(Name = "showEnvironment", Order = 5)] public bool? ShowEnvironment;
            [DataMember(Name = "showServer", Order = 6)] public bool? ShowServer;
            [DataMember(Name = "showDatabase", Order = 7)] public bool? ShowDatabase;
            [DataMember(Name = "showStatus", Order = 8)] public bool? ShowStatus;
            [DataMember(Name = "environments", Order = 9)] public ProfileDto[] Environments;
            [DataMember(Name = "rules", Order = 10)] public RuleDto[] Rules;
        }

        [DataContract]
        private sealed class ProfileDto
        {
            [DataMember(Name = "name", Order = 0)] public string Name;
            [DataMember(Name = "label", Order = 1, EmitDefaultValue = false)] public string Label;
            [DataMember(Name = "color", Order = 2)] public string Color;
            [DataMember(Name = "isProduction", Order = 3)] public bool IsProduction;
            [DataMember(Name = "showIndicator", Order = 4)] public bool? ShowIndicator;
        }

        [DataContract]
        private sealed class RuleDto
        {
            [DataMember(Name = "enabled", Order = 0)] public bool? Enabled;
            [DataMember(Name = "serverField", Order = 1)] public string ServerField;
            [DataMember(Name = "serverMatch", Order = 2)] public string ServerMatch;
            [DataMember(Name = "server", Order = 3)] public string Server;
            [DataMember(Name = "databaseMatch", Order = 4)] public string DatabaseMatch;
            [DataMember(Name = "database", Order = 5)] public string Database;
            [DataMember(Name = "environment", Order = 6)] public string Environment;
        }
    }
}
