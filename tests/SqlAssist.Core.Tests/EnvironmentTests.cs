using System;
using System.Diagnostics;
using System.Linq;
using SqlAssist.Core.Environments;
using SqlAssist.Core.Settings;
using Xunit;

namespace SqlAssist.Core.Tests
{
    public class EnvironmentTests
    {
        private static EnvironmentRule Rule(string server, string database, string environment, PatternKind kind = PatternKind.Wildcard, PatternKind databaseKind = PatternKind.Wildcard) =>
            new EnvironmentRule { ServerPattern = server, ServerKind = kind, DatabasePattern = database, DatabaseKind = databaseKind, Environment = environment };

        private static EnvironmentResolver Resolver(params EnvironmentRule[] rules)
        {
            var settings = EnvironmentSettings.CreateDefault();
            settings.Rules.Clear();
            settings.Rules.AddRange(rules);
            return new EnvironmentResolver(settings, TimeSpan.FromMilliseconds(30));
        }

        [Theory]
        [InlineData(PatternKind.Exact, "sql-prod-01", "SQL-PROD-01", true)]
        [InlineData(PatternKind.Exact, "SQL-PROD-0", "SQL-PROD-01", false)]
        [InlineData(PatternKind.Contains, "prod", "SQL-PROD-01", true)]
        [InlineData(PatternKind.StartsWith, "sql-", "SQL-PROD-01", true)]
        [InlineData(PatternKind.StartsWith, "prod", "SQL-PROD-01", false)]
        [InlineData(PatternKind.EndsWith, "-01", "SQL-PROD-01", true)]
        [InlineData(PatternKind.Wildcard, "sql-*-0?", "SQL-PROD-01", true)]
        [InlineData(PatternKind.Wildcard, "sql-*-0?", "SQL-PROD-001", false)]
        [InlineData(PatternKind.Wildcard, "*a*b*c", "xaxbxbxc", true)]
        [InlineData(PatternKind.Regex, "^sql-(prod|dr)-\\d+$", "SQL-PROD-01", true)]
        [InlineData(PatternKind.Exact, "ฐานข้อมูล", "ฐานข้อมูล", true)]
        public void Each_pattern_kind_ignores_case(PatternKind kind, string pattern, string server, bool matches) =>
            Assert.Equal(matches ? "PROD" : "UNKNOWN", Resolver(Rule(pattern, "*", "PROD", kind)).Resolve(server, "db").Name);

        [Theory]
        [InlineData("tcp:SQL-PROD-01,1433")]
        [InlineData("SQL-PROD-01,1433")]
        [InlineData(" SQL-PROD-01 ")]
        public void Protocol_and_port_do_not_hide_a_server(string server) =>
            Assert.Equal("PROD", Resolver(Rule("SQL-PROD-01", "*", "PROD", PatternKind.Exact)).Resolve(server, "db").Name);

        [Theory]
        [InlineData(@"HOST\UAT", "UAT")]
        [InlineData("UAT", "UNKNOWN")]
        public void A_rule_can_look_at_the_instance_name(string server, string expected)
        {
            var rule = Rule("UAT", "*", "UAT", PatternKind.Exact);
            rule.ServerField = ServerField.InstanceName;
            Assert.Equal(expected, Resolver(rule).Resolve(server, "db").Name);
        }

        [Fact]
        public void Server_and_database_must_both_match()
        {
            var resolver = Resolver(Rule("S1", "Pay*", "PROD"));
            Assert.Equal("PROD", resolver.Resolve("s1", "payroll").Name);
            Assert.True(resolver.Resolve("s1", "other").IsUnknown);
            Assert.True(resolver.Resolve("s2", "payroll").IsUnknown);
        }

        [Fact]
        public void The_first_rule_wins_and_disagreeing_rules_are_reported()
        {
            var match = Resolver(Rule("S1", "*", "PROD"), Rule("*", "*_DEV", "DEV"), Rule("S*", "*", "PROD")).Resolve("S1", "App_DEV");
            Assert.Equal("PROD", match.Name);
            Assert.Equal(0, match.RuleIndex);
            Assert.Equal(new[] { "DEV" }, match.Conflicts);
            Assert.Empty(Resolver(Rule("S1", "*", "PROD"), Rule("S*", "*", "PROD")).Resolve("S1", "x").Conflicts);
        }

        [Fact]
        public void A_disabled_rule_does_nothing()
        {
            var off = Rule("S1", "*", "PROD");
            off.Enabled = false;
            Assert.True(Resolver(off).Resolve("S1", "x").IsUnknown);
        }

        [Fact]
        public void Sample_rules_never_apply_to_a_real_server()
        {
            var resolver = new EnvironmentResolver(EnvironmentSettings.CreateDefault());
            Assert.True(resolver.Resolve("SQL-PROD-01", "App_PROD").IsUnknown);
            Assert.True(resolver.Resolve("localhost", "x").IsUnknown);
        }

        [Fact]
        public void Nothing_known_is_unknown_and_disconnected_is_its_own_state()
        {
            var resolver = Resolver(Rule("S1", "*", "DEV"));
            Assert.True(resolver.Resolve(null, null).IsUnknown);
            Assert.True(resolver.Disconnected.IsDisconnected);
        }

        [Fact]
        public void An_invalid_regex_is_reported_and_never_falls_through_to_a_lower_rule()
        {
            var bad = Rule("(", "*", "PROD", PatternKind.Regex);
            Assert.NotNull(EnvironmentResolver.Validate(bad));
            var match = Resolver(bad, Rule("S*", "*", "DEV")).Resolve("S1", "x");
            Assert.True(match.IsUnknown);
            Assert.NotNull(match.Problem);
        }

        [Fact]
        public void A_slow_regex_times_out_once()
        {
            var resolver = Resolver(Rule("^(a+)+$", "*", "PROD", PatternKind.Regex));
            string slow = new string('a', 40) + "!";
            Assert.NotNull(resolver.Resolve(slow, "x").Problem);
            var clock = Stopwatch.StartNew();
            for (int i = 0; i < 100; i++) Assert.True(resolver.Resolve(slow, "x" + i).IsUnknown);
            Assert.True(clock.ElapsedMilliseconds < 1000, "Timed-out rule was tried again: " + clock.ElapsedMilliseconds + " ms");
        }

        [Fact]
        public void A_rule_for_every_connection_is_refused() => Assert.NotNull(EnvironmentResolver.Validate(Rule("*", "", "DEV")));

        [Fact]
        public void Several_servers_agree_or_are_unknown()
        {
            var resolver = Resolver(Rule("P*", "*", "PROD"), Rule("D*", "*", "DEV"));
            Assert.Equal("PROD", resolver.ResolveAll(new[] { "P1", "P2" }, null).Name);
            var mixed = resolver.ResolveAll(new[] { "P1", "D1" }, null);
            Assert.True(mixed.IsUnknown);
            Assert.Equal(new[] { "PROD", "DEV" }, mixed.Conflicts);
        }

        [Fact]
        public void Settings_survive_export_and_import()
        {
            var settings = EnvironmentSettings.CreateDefault();
            settings.Position = IndicatorPosition.Bottom | IndicatorPosition.Left;
            settings.Style = IndicatorStyle.Badge;
            settings.BarHeight = 9;
            settings.ShowServer = false;
            settings.Profiles.Add(new EnvironmentProfile { Name = "อบรม", Color = "#123ABC", ShowIndicator = false });
            settings.Rules.Add(Rule("^x\\d$", "a\"b", "อบรม", PatternKind.Regex, PatternKind.EndsWith));
            var read = EnvironmentJson.Read(EnvironmentJson.Write(settings));
            Assert.Equal(EnvironmentJson.Write(settings), EnvironmentJson.Write(read));
            Assert.Equal("อบรม", read.Rules.Last().Environment);
            Assert.False(read.ShowServer);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("{}")]
        [InlineData("{\"version\":99,\"environments\":[],\"rules\":[]}")]
        [InlineData("{\"version\":1,\"environments\":[null],\"rules\":[]}")]
        [InlineData("{\"version\":1,\"environments\":[{\"name\":\"A\",\"color\":\"red\"}],\"rules\":[]}")]
        [InlineData("{\"version\":1,\"environments\":[{\"name\":\"A\",\"color\":\"#112233\"},{\"name\":\"a\",\"color\":\"#112233\"}],\"rules\":[]}")]
        [InlineData("{\"version\":1,\"environments\":[],\"rules\":[{\"server\":\"x\",\"environment\":\"NOPE\"}]}")]
        [InlineData("{\"version\":1,\"environments\":[],\"rules\":[{\"serverMatch\":\"7\",\"server\":\"x\",\"environment\":\"UNKNOWN\"}]}")]
        [InlineData("{\"version\":1,\"environments\":[],\"rules\":[{\"serverMatch\":\"Regex\",\"server\":\"(\",\"environment\":\"UNKNOWN\"}]}")]
        public void An_invalid_file_is_refused(string json) => Assert.Throws<FormatException>(() => EnvironmentJson.Read(json));

        [Fact]
        public void Settings_xml_keeps_environments_and_history_and_ignores_damage()
        {
            var settings = new SqlAssistSettings();
            settings.Environments.Rules.Add(Rule("S1", "*", "PROD"));
            settings.History.Enabled = true;
            settings.History.ExcludedServers.Add("SQL-<X>*");
            settings.History.MaxEntries = 1234;
            var read = SqlAssistSettings.Parse(settings.ToXml());
            Assert.Equal("S1", read.Environments.Rules.Last().ServerPattern);
            Assert.True(read.History.Enabled);
            Assert.Equal("SQL-<X>*", read.History.ExcludedServers.Single());
            Assert.Equal(1234, read.History.MaxEntries);

            var damaged = SqlAssistSettings.Parse("<SqlAssistSettings><Environments>{oops</Environments><QueryHistory Enabled='maybe' MaxEntries='-5'/></SqlAssistSettings>");
            Assert.Equal(9, damaged.Environments.Profiles.Count);
            Assert.False(damaged.History.Enabled);
            Assert.True(damaged.History.MaxEntries > 0);
        }

        [Theory]
        [InlineData(IndicatorPosition.Top, IndicatorPosition.Top)]
        [InlineData(IndicatorPosition.Bottom, IndicatorPosition.Bottom)]
        [InlineData(IndicatorPosition.Left, IndicatorPosition.Top)]
        [InlineData(IndicatorPosition.Bottom | IndicatorPosition.Left, IndicatorPosition.Bottom)]
        [InlineData(IndicatorPosition.Top | IndicatorPosition.Bottom, IndicatorPosition.Top)]
        public void The_text_is_at_exactly_one_edge_and_never_left_out(IndicatorPosition position, IndicatorPosition expected)
        {
            foreach (IndicatorStyle style in Enum.GetValues(typeof(IndicatorStyle)))
            {
                var settings = EnvironmentSettings.CreateDefault();
                settings.Enabled = true;
                settings.Position = position;
                settings.Style = style;
                var edges = new[] { IndicatorPosition.Top, IndicatorPosition.Bottom, IndicatorPosition.Left };
                Assert.Equal(expected, edges.Single(settings.ShowsText));
                foreach (var edge in edges)
                    if ((position & edge) == 0) Assert.False(settings.ShowsBar(edge));
                settings.ShowEnvironment = settings.ShowServer = settings.ShowDatabase = settings.ShowStatus = false;
                Assert.True(settings.ShowsName);
                settings.Enabled = false;
                Assert.DoesNotContain(edges, e => settings.ShowsText(e) || settings.ShowsBar(e));
            }
        }

        [Fact]
        public void Servers_that_agree_on_a_name_still_report_a_possible_production()
        {
            var resolver = Resolver(Rule("DEV*", "*", "DEV"), Rule("DEV2", "*", "PROD"));
            var match = resolver.ResolveAll(new[] { "DEV1", "DEV2" }, "App");
            Assert.Equal("DEV", match.Name);
            Assert.True(match.MayBeProduction);
            Assert.Equal(new[] { "PROD" }, match.Conflicts);
            Assert.False(resolver.ResolveAll(new[] { "DEV1", "DEV3" }, "App").MayBeProduction);
        }

        [Fact]
        public void An_unknown_database_leaves_a_database_rule_undecided()
        {
            var settings = EnvironmentSettings.CreateDefault();
            settings.Rules.Clear();
            settings.Rules.Add(new EnvironmentRule { DatabasePattern = "*_PROD", Environment = "PROD" });
            settings.Rules.Add(new EnvironmentRule { ServerPattern = "SQL01", Environment = "DEV" });
            var resolver = new EnvironmentResolver(settings);
            Assert.Equal("DEV", resolver.Resolve("SQL01", "").Name);
            var match = resolver.Resolve("SQL01", null);
            Assert.True(match.IsUnknown);
            Assert.True(match.MayBeProduction);
            Assert.NotNull(match.Problem);
        }

        [Theory]
        [InlineData("{oops")]
        [InlineData("{\"version\": 999}")]
        public void Unreadable_settings_count_as_production_and_are_kept_on_save(string text)
        {
            var settings = SqlAssistSettings.Parse("<SqlAssistSettings><Environments>" + text + "</Environments><QueryHistory Enabled='true' ExcludeProduction='true'/></SqlAssistSettings>");
            var match = new EnvironmentResolver(settings.Environments).Resolve("DEV1", "App");
            Assert.True(match.IsUnknown);
            Assert.False(settings.History.Allows("DEV1", "App", match));
            Assert.Equal(text, SqlAssistSettings.Parse(settings.ToXml()).Environments.UnreadableText);
            settings.Environments = EnvironmentSettings.CreateDefault();
            Assert.Null(SqlAssistSettings.Parse(settings.ToXml()).Environments.UnreadableText);
        }

        [Theory]
        [InlineData("#EAB308", true)]
        [InlineData("#64748B", false)]
        public void Text_on_a_colour_stays_readable(string color, bool black)
        {
            Assert.True(EnvironmentColor.TryParse(color, out byte r, out byte g, out byte b));
            Assert.Equal(black, EnvironmentColor.PrefersBlackText(r, g, b));
        }
    }
}
