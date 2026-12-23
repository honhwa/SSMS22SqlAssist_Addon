using System;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;
using SqlAssist.Core.Environments;
using SqlAssist.Core.Formatting;
using SqlAssist.Core.History;
using SqlAssist.Core.Results;
using SqlAssist.Core.Risk;

namespace SqlAssist.Core.Settings
{
    /// <summary>What the user can set, kept in %APPDATA%\SqlAssist\settings.xml. The file is read as leniently as it is
    /// written: whatever is missing, misspelled or out of range falls back to the default for that one value, and a file that is
    /// not XML at all is the same as no file.</summary>
    public sealed class SqlAssistSettings
    {
        public const string FileName = "settings.xml";

        public FormatOptions Format { get; } = new FormatOptions();
        public RiskOptions Risk { get; } = new RiskOptions();
        public EditorOptions Editor { get; } = new EditorOptions();
        public CrudSettings Crud { get; } = new CrudSettings();
        public ResultOptions Results { get; } = new ResultOptions();
        public SqlAssist.Core.Assistant.AssistantOptions Assistant { get; } = new SqlAssist.Core.Assistant.AssistantOptions();
        public QueryHistoryOptions History { get; } = new QueryHistoryOptions();
        /// <summary>Kept as the same JSON that Export writes. Replaced as a whole: rules only make sense together.</summary>
        public EnvironmentSettings Environments { get; set; } = EnvironmentSettings.CreateDefault();

        public static SqlAssistSettings Parse(string xml)
        {
            var settings = new SqlAssistSettings();
            XElement root;
            try
            {
                if (string.IsNullOrWhiteSpace(xml)) return settings;
                root = XDocument.Parse(xml).Root;
            }
            catch (System.Xml.XmlException)
            {
                return settings;
            }
            if (root == null || !Is(root, "SqlAssistSettings")) return settings;

            var format = Child(root, "Format");
            if (format != null)
            {
                if (Enum.TryParse(Attribute(format, "KeywordCase"), true, out KeywordCase keywordCase) && Enum.IsDefined(typeof(KeywordCase), keywordCase))
                    settings.Format.KeywordCase = keywordCase;
                if (Enum.TryParse(Attribute(format, "CommaStyle"), true, out CommaStyle commaStyle) && Enum.IsDefined(typeof(CommaStyle), commaStyle))
                    settings.Format.CommaStyle = commaStyle;
                if (int.TryParse(Attribute(format, "IndentSize"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int indent))
                    settings.Format.IndentSize = Math.Max(FormatOptions.MinIndentSize, Math.Min(FormatOptions.MaxIndentSize, indent));
            }

            var risk = Child(root, "RiskCheck");
            if (risk != null)
            {
                settings.Risk.UpdateWithoutWhere = Flag(risk, "UpdateWithoutWhere", settings.Risk.UpdateWithoutWhere);
                settings.Risk.DeleteWithoutWhere = Flag(risk, "DeleteWithoutWhere", settings.Risk.DeleteWithoutWhere);
                settings.Risk.TruncateTable = Flag(risk, "TruncateTable", settings.Risk.TruncateTable);
                settings.Risk.DropTable = Flag(risk, "DropTable", settings.Risk.DropTable);
                settings.Risk.SkipTempTables = Flag(risk, "SkipTempTables", settings.Risk.SkipTempTables);
                settings.Risk.WarnBeforeExecute = Flag(risk, "WarnBeforeExecute", settings.Risk.WarnBeforeExecute);
            }

            var editor = Child(root, "Editor");
            if (editor != null)
            {
                settings.Editor.HighlightInsertColumns = Flag(editor, "HighlightInsertColumns", settings.Editor.HighlightInsertColumns);
                settings.Editor.ShowParameterHints = Flag(editor, "ShowParameterHints", settings.Editor.ShowParameterHints);
                settings.Editor.LearnFromUsage = Flag(editor, "LearnFromUsage", settings.Editor.LearnFromUsage);
            }

            var crud = Child(root, "Crud");
            if (crud != null)
            {
                string pattern = Attribute(crud, "NamePattern");
                if (!string.IsNullOrWhiteSpace(pattern)) settings.Crud.NamePattern = pattern.Trim();
                settings.Crud.CreateOrAlter = Flag(crud, "CreateOrAlter", settings.Crud.CreateOrAlter);
            }

            var results = Child(root, "Results");
            if (results != null &&
                Enum.TryParse(Attribute(results, "InsertIdentity"), true, out InsertIdentityMode insertIdentity) && Enum.IsDefined(typeof(InsertIdentityMode), insertIdentity))
                settings.Results.InsertIdentity = insertIdentity;
            settings.Assistant.ReadXml(Child(root, "Assistant"));

            var history = Child(root, "QueryHistory");
            if (history != null)
            {
                var target = settings.History;
                target.Enabled = Flag(history, "Enabled", target.Enabled);
                target.MaxEntries = Number(history, "MaxEntries", target.MaxEntries, QueryHistoryOptions.MinEntries, QueryHistoryOptions.MaxEntriesLimit);
                target.RetentionDays = Number(history, "RetentionDays", target.RetentionDays, 1, QueryHistoryOptions.MaxRetentionDays);
                target.MaxSqlKilobytes = Number(history, "MaxSqlKilobytes", target.MaxSqlKilobytes, 1, QueryHistoryOptions.MaxSqlKilobytesLimit);
                target.SaveFailed = Flag(history, "SaveFailed", target.SaveFailed);
                target.SaveCancelled = Flag(history, "SaveCancelled", target.SaveCancelled);
                target.ExcludeProduction = Flag(history, "ExcludeProduction", target.ExcludeProduction);
                target.ProtectFavorites = Flag(history, "ProtectFavorites", target.ProtectFavorites);
                target.RedactSensitiveData = Flag(history, "RedactSensitiveData", target.RedactSensitiveData);
                foreach (var item in history.Elements())
                {
                    string value = item.Value.Trim();
                    if (value.Length == 0) continue;
                    if (Is(item, "ExcludeServer")) target.ExcludedServers.Add(value);
                    else if (Is(item, "ExcludeDatabase")) target.ExcludedDatabases.Add(value);
                }
            }

            var environments = Child(root, "Environments");
            if (environments != null)
            {
                try { settings.Environments = EnvironmentJson.Read(environments.Value); }
                catch (FormatException)
                {
                    // Damaged by hand, or from a newer version. Unlike the other values this decides what must not be recorded, so it is
                    // not quietly replaced by the defaults.
                    settings.Environments.UnreadableText = environments.Value;
                }
            }
            return settings;
        }

        public string ToXml()
        {
            var document = new XDocument(
                new XElement("SqlAssistSettings",
                    Assistant.ToXml(),
                    new XElement("Format",
                        new XAttribute("KeywordCase", Format.KeywordCase.ToString()),
                        new XAttribute("IndentSize", Format.IndentSize.ToString(CultureInfo.InvariantCulture)),
                        new XAttribute("CommaStyle", Format.CommaStyle.ToString())),
                    new XElement("Editor",
                        new XAttribute("HighlightInsertColumns", Editor.HighlightInsertColumns),
                        new XAttribute("ShowParameterHints", Editor.ShowParameterHints),
                        new XAttribute("LearnFromUsage", Editor.LearnFromUsage)),
                    new XElement("Crud",
                        new XAttribute("NamePattern", Crud.NamePattern),
                        new XAttribute("CreateOrAlter", Crud.CreateOrAlter)),
                    new XElement("Results",
                        new XAttribute("InsertIdentity", Results.InsertIdentity.ToString())),
                    new XElement("RiskCheck",
                        new XAttribute("UpdateWithoutWhere", Risk.UpdateWithoutWhere),
                        new XAttribute("DeleteWithoutWhere", Risk.DeleteWithoutWhere),
                        new XAttribute("TruncateTable", Risk.TruncateTable),
                        new XAttribute("DropTable", Risk.DropTable),
                        new XAttribute("SkipTempTables", Risk.SkipTempTables),
                        new XAttribute("WarnBeforeExecute", Risk.WarnBeforeExecute)),
                    new XElement("QueryHistory",
                        new XAttribute("Enabled", History.Enabled),
                        new XAttribute("MaxEntries", History.MaxEntries),
                        new XAttribute("RetentionDays", History.RetentionDays),
                        new XAttribute("MaxSqlKilobytes", History.MaxSqlKilobytes),
                        new XAttribute("SaveFailed", History.SaveFailed),
                        new XAttribute("SaveCancelled", History.SaveCancelled),
                        new XAttribute("ExcludeProduction", History.ExcludeProduction),
                        new XAttribute("ProtectFavorites", History.ProtectFavorites),
                        new XAttribute("RedactSensitiveData", History.RedactSensitiveData),
                        History.ExcludedServers.Select(name => new XElement("ExcludeServer", name)),
                        History.ExcludedDatabases.Select(name => new XElement("ExcludeDatabase", name))),
                    new XElement("Environments", Environments.UnreadableText ?? EnvironmentJson.Write(Environments))));
            return document.Declaration == null ? document.ToString() : document.Declaration + Environment.NewLine + document;
        }

        /// <summary>"true" or "false" in any case; anything else leaves the default.</summary>
        private static bool Flag(XElement element, string name, bool fallback)
        {
            string value = Attribute(element, name);
            if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return fallback;
        }

        private static int Number(XElement element, string name, int fallback, int min, int max) =>
            int.TryParse(Attribute(element, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value >= min ? Math.Min(value, max) : fallback;

        private static bool Is(XElement element, string name) => string.Equals(element.Name.LocalName, name, StringComparison.OrdinalIgnoreCase);

        private static XElement Child(XElement parent, string name)
        {
            foreach (var child in parent.Elements())
                if (Is(child, name)) return child;
            return null;
        }

        private static string Attribute(XElement element, string name)
        {
            foreach (var attribute in element.Attributes())
                if (string.Equals(attribute.Name.LocalName, name, StringComparison.OrdinalIgnoreCase)) return attribute.Value;
            return null;
        }
    }
}
