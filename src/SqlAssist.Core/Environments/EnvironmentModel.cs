using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SqlAssist.Core.Environments
{
    /// <summary>One environment the user tells apart: its name, its colour, and what other features may ask about it.</summary>
    public sealed class EnvironmentProfile
    {
        public string Name { get; set; }
        /// <summary>What the badge says; blank means <see cref="Name"/>.</summary>
        public string Label { get; set; }
        /// <summary>#RRGGBB.</summary>
        public string Color { get; set; }
        /// <summary>Counts as Production: Query History can leave it out, and opening SQL into it warns.</summary>
        public bool IsProduction { get; set; }
        /// <summary>Whether the editor indicator is shown for it.</summary>
        public bool ShowIndicator { get; set; } = true;

        public string DisplayName => string.IsNullOrWhiteSpace(Label) ? Name : Label;

        public EnvironmentProfile Clone() => (EnvironmentProfile)MemberwiseClone();
    }

    public enum PatternKind { Wildcard, Exact, Contains, StartsWith, EndsWith, Regex }

    /// <summary>Which part of "HOST\INSTANCE" a rule's server pattern is compared with.</summary>
    public enum ServerField { ServerName, InstanceName }

    /// <summary>"When the server and the database look like this, it is that environment". Rules are tried in list order: the
    /// first one that matches wins. A blank pattern or * matches anything.</summary>
    public sealed class EnvironmentRule
    {
        public bool Enabled { get; set; } = true;
        public ServerField ServerField { get; set; }
        public PatternKind ServerKind { get; set; }
        public string ServerPattern { get; set; } = "*";
        public PatternKind DatabaseKind { get; set; }
        public string DatabasePattern { get; set; } = "*";
        public string Environment { get; set; }

        public EnvironmentRule Clone() => (EnvironmentRule)MemberwiseClone();
    }

    [Flags]
    public enum IndicatorPosition { Top = 1, Bottom = 2, Left = 4 }

    public enum IndicatorStyle { ColorBarAndBadge, ColorBar, Badge }

    /// <summary>Everything on Options › Environment Colors.</summary>
    public sealed class EnvironmentSettings
    {
        public const string Unknown = "UNKNOWN";
        public const string Disconnected = "DISCONNECTED";
        /// <summary>The stored text when it could not be read; null when all is well. These settings are then only a stand-in: the
        /// resolver answers "may be production" for everything, and saving keeps the text instead of replacing the user's rules.</summary>
        public string UnreadableText { get; internal set; }

        public const int MinBarHeight = 2, MaxBarHeight = 20;

        public bool Enabled { get; set; } = true;
        public IndicatorPosition Position { get; set; } = IndicatorPosition.Top;
        public IndicatorStyle Style { get; set; } = IndicatorStyle.ColorBarAndBadge;
        public int BarHeight { get; set; } = 6;
        public bool ShowEnvironment { get; set; } = true;
        public bool ShowServer { get; set; } = true;
        public bool ShowDatabase { get; set; } = true;
        public bool ShowStatus { get; set; } = true;
        public List<EnvironmentProfile> Profiles { get; } = new List<EnvironmentProfile>();
        public List<EnvironmentRule> Rules { get; } = new List<EnvironmentRule>();

        /// <summary>The built-in environments, and sample rules that are all switched off: a sample must never decide what a real
        /// server is.</summary>
        public static EnvironmentSettings CreateDefault()
        {
            var settings = new EnvironmentSettings();
            settings.Profiles.AddRange(DefaultProfiles());
            void Rule(string server, string database, string environment) => settings.Rules.Add(new EnvironmentRule
            { Enabled = false, ServerPattern = server, DatabasePattern = database, Environment = environment });
            Rule("SQL-PROD-01", "*", "PROD");
            Rule("*", "*_PROD", "PROD");
            Rule("SQL-UAT-*", "*", "UAT");
            Rule("*", "*_UAT", "UAT");
            Rule("SQL-DEV-*", "*", "DEV");
            Rule("*", "*_DEV", "DEV");
            Rule("localhost", "*", "LOCAL");
            Rule(@".\SQLEXPRESS", "*", "LOCAL");
            return settings;
        }

        private static IEnumerable<EnvironmentProfile> DefaultProfiles()
        {
            yield return new EnvironmentProfile { Name = "LOCAL", Color = "#8B5CF6" };
            yield return new EnvironmentProfile { Name = "DEV", Color = "#22C55E" };
            yield return new EnvironmentProfile { Name = "TEST", Color = "#3B82F6" };
            yield return new EnvironmentProfile { Name = "SIT", Color = "#06B6D4" };
            yield return new EnvironmentProfile { Name = "UAT", Color = "#F59E0B" };
            yield return new EnvironmentProfile { Name = "STAGING", Color = "#EAB308" };
            yield return new EnvironmentProfile { Name = "PROD", Label = "PRODUCTION", Color = "#EF4444", IsProduction = true };
            yield return new EnvironmentProfile { Name = Unknown, Color = "#6B7280" };
            yield return new EnvironmentProfile { Name = Disconnected, Color = "#64748B" };
        }

        /// <summary>Whether the bar is drawn at this edge.</summary>
        public bool ShowsBar(IndicatorPosition edge) =>
            Enabled && (Position & edge) != 0 && (Style != IndicatorStyle.Badge || edge == IndicatorPosition.Left);

        /// <summary>Whether the line of text is at this edge. It is always at exactly one: a colour alone would say nothing to somebody
        /// who cannot tell the colours apart, and the thin left line has no room for text.</summary>
        public bool ShowsText(IndicatorPosition edge) =>
            Enabled && edge == ((Position & IndicatorPosition.Top) == 0 && (Position & IndicatorPosition.Bottom) != 0 ? IndicatorPosition.Bottom : IndicatorPosition.Top);

        /// <summary>The name is in the text line when the user asked for it, and also when only the colour would be left.</summary>
        public bool ShowsName => ShowEnvironment || Style == IndicatorStyle.ColorBar || !(ShowServer || ShowDatabase || ShowStatus);

        public static bool IsBuiltInState(string name) => Same(name, Unknown) || Same(name, Disconnected);

        public EnvironmentProfile Find(string name) => Profiles.FirstOrDefault(p => Same(p.Name, name));

        /// <summary>UNKNOWN and DISCONNECTED always exist, whatever an edited or imported file left out.</summary>
        public void EnsureStates()
        {
            foreach (var profile in DefaultProfiles())
                if (IsBuiltInState(profile.Name) && Find(profile.Name) == null) Profiles.Add(profile);
        }

        /// <summary>What is wrong with these settings, one message each (Thai, for the user); empty when they can be saved.</summary>
        public IReadOnlyList<string> Validate()
        {
            var problems = new List<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var profile in Profiles)
            {
                if (string.IsNullOrWhiteSpace(profile.Name)) problems.Add("มี Environment ที่ไม่มีชื่อ");
                else if (!names.Add(profile.Name)) problems.Add("ชื่อ Environment ซ้ำ: " + profile.Name);
                if (!EnvironmentColor.TryParse(profile.Color, out _, out _, out _)) problems.Add("สีของ " + profile.Name + " ไม่ใช่รูปแบบ #RRGGBB: " + profile.Color);
            }
            for (int i = 0; i < Rules.Count; i++)
            {
                string problem = EnvironmentResolver.Validate(Rules[i]);
                if (problem == null && !names.Contains(Rules[i].Environment ?? "")) problem = "ไม่มี Environment ชื่อ " + Rules[i].Environment;
                if (problem != null) problems.Add("Rule ที่ " + (i + 1).ToString(CultureInfo.InvariantCulture) + ": " + problem);
            }
            return problems;
        }

        internal static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public static class EnvironmentColor
    {
        public static bool TryParse(string text, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            text = text?.Trim();
            if (text == null || text.Length != 7 || text[0] != '#' ||
                !int.TryParse(text.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value)) return false;
            r = (byte)(value >> 16); g = (byte)(value >> 8); b = (byte)value;
            return true;
        }

        /// <summary>Whether black text reads better than white on this colour (WCAG contrast ratio).</summary>
        public static bool PrefersBlackText(byte r, byte g, byte b)
        {
            double Channel(byte c) { double s = c / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            double luminance = 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
            return (luminance + 0.05) / 0.05 >= 1.05 / (luminance + 0.05);
        }
    }
}
