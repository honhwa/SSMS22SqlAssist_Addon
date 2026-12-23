using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace SqlAssist.Core.Environments
{
    /// <summary>Which environment a connection is, and how sure that is. A value to keep: Query History stores its name and colour
    /// as they were when the query ran, so later rule changes do not rewrite history.</summary>
    public sealed class EnvironmentMatch
    {
        internal EnvironmentMatch(EnvironmentProfile profile, int ruleIndex, IReadOnlyList<string> conflicts, string problem, bool mayBeProduction = false)
        {
            MayBeProduction = mayBeProduction || profile.IsProduction;
            Profile = profile; RuleIndex = ruleIndex; Conflicts = conflicts ?? new string[0]; Problem = problem;
        }

        public EnvironmentProfile Profile { get; }
        public string Name => Profile.Name;
        public bool IsProduction => Profile.IsProduction;
        /// <summary>Production, or a rule that says production also matched or could not be evaluated. For decisions that must err on
        /// the safe side.</summary>
        public bool MayBeProduction { get; }
        public bool IsUnknown => EnvironmentSettings.Same(Name, EnvironmentSettings.Unknown);
        public bool IsDisconnected => EnvironmentSettings.Same(Name, EnvironmentSettings.Disconnected);
        /// <summary>Position of the rule that decided, or -1.</summary>
        public int RuleIndex { get; }
        /// <summary>Other environments that later rules would have given.</summary>
        public IReadOnlyList<string> Conflicts { get; }
        /// <summary>A rule that could not be evaluated (bad or slow regular expression); null when all was well.</summary>
        public string Problem { get; }
    }

    /// <summary>The one place that decides what environment a server and database are; the editor indicator and Query History
    /// share it. Built from one version of the settings and immutable from then on, so it can be used from any thread.</summary>
    public sealed class EnvironmentResolver
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);
        private const int CacheLimit = 500;

        private readonly EnvironmentSettings _settings;
        private readonly EnvironmentProfile _unknown, _disconnected;
        private readonly Rule[] _rules;
        private readonly Dictionary<string, EnvironmentMatch> _cache = new Dictionary<string, EnvironmentMatch>(StringComparer.OrdinalIgnoreCase);

        public EnvironmentResolver(EnvironmentSettings settings, TimeSpan? regexTimeout = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            var fallback = EnvironmentSettings.CreateDefault();
            _unknown = settings.Find(EnvironmentSettings.Unknown) ?? fallback.Find(EnvironmentSettings.Unknown);
            _disconnected = settings.Find(EnvironmentSettings.Disconnected) ?? fallback.Find(EnvironmentSettings.Disconnected);
            _rules = settings.Rules.Select((r, i) => new Rule(r, i, regexTimeout ?? RegexTimeout)).ToArray();
        }

        public EnvironmentMatch Disconnected => new EnvironmentMatch(_disconnected, -1, null, null);
        public EnvironmentMatch Unknown => new EnvironmentMatch(_unknown, -1, null, null);

        /// <param name="database">Null when it is not known: a rule about databases then cannot be decided, which is not the same as
        /// not matching.</param>
        public EnvironmentMatch Resolve(string server, string database)
        {
            if (_settings.UnreadableText != null)
                return new EnvironmentMatch(_unknown, -1, null, "อ่านการตั้งค่า Environment ไม่ได้ แก้ได้ที่ Options › Environment Colors", mayBeProduction: true);
            if (string.IsNullOrWhiteSpace(server)) return Unknown;
            string key = server + (database == null ? "\n\n" : "\n" + database);
            lock (_cache)
            {
                if (_cache.TryGetValue(key, out var known)) return known;
                var match = Evaluate(server.Trim(), database?.Trim());
                if (_cache.Count >= CacheLimit) _cache.Clear();
                _cache[key] = match;
                return match;
            }
        }

        /// <summary>For a query window connected to several servers at once: one answer only when all of them agree.</summary>
        public EnvironmentMatch ResolveAll(IEnumerable<string> servers, string database)
        {
            var matches = servers.Select(s => Resolve(s, database)).ToList();
            if (matches.Count == 0) return Unknown;
            if (matches.All(m => EnvironmentSettings.Same(m.Name, matches[0].Name)))
                // The same name can hide a doubt that only one of the servers has.
                return new EnvironmentMatch(matches[0].Profile, matches[0].RuleIndex, matches.SelectMany(m => m.Conflicts).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                    matches.Select(m => m.Problem).FirstOrDefault(p => p != null), matches.Any(m => m.MayBeProduction));
            return new EnvironmentMatch(_unknown, -1, matches.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), null,
                matches.Any(m => m.MayBeProduction));
        }

        private EnvironmentMatch Evaluate(string server, string database)
        {
            EnvironmentProfile winner = null;
            int winnerIndex = -1;
            string problem = null;
            var conflicts = new List<string>();
            foreach (var rule in _rules)
            {
                if (!rule.Source.Enabled) continue;
                var answer = rule.Matches(server, database, out string failure);
                if (answer == null)
                {
                    problem = problem ?? "Rule ที่ " + (rule.Index + 1) + ": " + failure;
                    // What it would have said is not known, and it outranks every rule below: a lower rule must not turn a
                    // possible PROD into DEV.
                    if (winner == null) return new EnvironmentMatch(_unknown, -1, null, problem, mayBeProduction: true);
                    continue;
                }
                if (answer == false) continue;
                var profile = _settings.Find(rule.Source.Environment);
                if (winner == null)
                {
                    if (profile == null) return new EnvironmentMatch(_unknown, -1, null, "Rule ที่ " + (rule.Index + 1) + ": ไม่มี Environment ชื่อ " + rule.Source.Environment, mayBeProduction: true);
                    winner = profile;
                    winnerIndex = rule.Index;
                }
                else if (!EnvironmentSettings.Same(winner.Name, rule.Source.Environment) && !conflicts.Contains(rule.Source.Environment, StringComparer.OrdinalIgnoreCase))
                    conflicts.Add(rule.Source.Environment);
            }
            return new EnvironmentMatch(winner ?? _unknown, winnerIndex, conflicts, problem,
                problem != null || conflicts.Any(name => _settings.Find(name)?.IsProduction == true));
        }

        /// <summary>Why a rule cannot be used (Thai), or null when it can.</summary>
        public static string Validate(EnvironmentRule rule)
        {
            if (string.IsNullOrWhiteSpace(rule.Environment)) return "ยังไม่ได้เลือก Environment";
            if (Pattern.IsAny(rule.ServerPattern, rule.ServerKind) && Pattern.IsAny(rule.DatabasePattern, rule.DatabaseKind))
                return "ต้องระบุ Server หรือ Database อย่างน้อยหนึ่งอย่าง (ห้ามตรงกับทุก connection)";
            return new Pattern(rule.ServerPattern, rule.ServerKind, RegexTimeout).Error ?? new Pattern(rule.DatabasePattern, rule.DatabaseKind, RegexTimeout).Error;
        }

        /// <summary>Whether a name matches a list entry such as SQL-PROD-* (the exclusion lists of Query History).</summary>
        public static bool WildcardMatches(string pattern, string text) =>
            new Pattern(pattern, PatternKind.Wildcard, RegexTimeout).IsMatch(text ?? "", out _) == true;

        /// <summary>The ways a data source may be written in a rule: as SSMS has it, and without "tcp:" and ",port".</summary>
        public static IReadOnlyList<string> ServerForms(string server)
        {
            string plain = server.Trim();
            int colon = plain.IndexOf(':');
            if (colon > 0 && colon <= 5 && new[] { "tcp", "np", "lpc", "admin" }.Contains(plain.Substring(0, colon), StringComparer.OrdinalIgnoreCase)) plain = plain.Substring(colon + 1);
            int comma = plain.IndexOf(',');
            if (comma > 0) plain = plain.Substring(0, comma);
            plain = plain.Trim();
            return plain == server || plain.Length == 0 ? new[] { server } : new[] { server, plain };
        }

        private sealed class Rule
        {
            private readonly Pattern _server, _database;

            public Rule(EnvironmentRule source, int index, TimeSpan timeout)
            {
                Source = source; Index = index;
                _server = new Pattern(source.ServerPattern, source.ServerKind, timeout);
                _database = new Pattern(source.DatabasePattern, source.DatabaseKind, timeout);
            }

            public EnvironmentRule Source { get; }
            public int Index { get; }

            /// <summary>Null when it could not be decided.</summary>
            public bool? Matches(string server, string database, out string failure)
            {
                bool? byDatabase = _database.IsMatch(database, out failure);
                if (byDatabase == false) return false;
                bool? byServer = false;
                foreach (string form in ServerForms(server))
                {
                    string text = form;
                    if (Source.ServerField == ServerField.InstanceName)
                    {
                        int slash = form.IndexOf('\\');
                        text = slash < 0 ? "" : form.Substring(slash + 1);
                    }
                    byServer = _server.IsMatch(text, out string serverFailure);
                    failure = failure ?? serverFailure;
                    if (byServer != false) break;
                }
                if (byServer == false) return false;
                return byDatabase == null || byServer == null ? (bool?)null : true;
            }
        }

        private sealed class Pattern
        {
            private readonly string _text;
            private readonly PatternKind _kind;
            private readonly Regex _regex;
            private volatile string _failed;

            public Pattern(string text, PatternKind kind, TimeSpan timeout)
            {
                _kind = kind;
                _text = kind == PatternKind.Regex ? text ?? "" : (text ?? "").Trim();
                if (kind != PatternKind.Regex || IsAny(_text, kind)) return;
                try { _regex = new Regex(_text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, timeout); }
                catch (ArgumentException ex) { Error = "Regular Expression ไม่ถูกต้อง: " + ex.Message; }
            }

            public string Error { get; }

            public static bool IsAny(string text, PatternKind kind) => string.IsNullOrWhiteSpace(text) || (text.Trim() == "*" && kind != PatternKind.Regex);

            /// <param name="value">Null when not known.</param>
            public bool? IsMatch(string value, out string failure)
            {
                failure = Error ?? _failed;
                if (failure != null) return null;
                if (IsAny(_text, _kind)) return true;
                if (value == null) { failure = "ไม่ทราบชื่อ Database"; return null; }
                switch (_kind)
                {
                    case PatternKind.Exact: return EnvironmentSettings.Same(value, _text);
                    case PatternKind.Contains: return value.IndexOf(_text, StringComparison.OrdinalIgnoreCase) >= 0;
                    case PatternKind.StartsWith: return value.StartsWith(_text, StringComparison.OrdinalIgnoreCase);
                    case PatternKind.EndsWith: return value.EndsWith(_text, StringComparison.OrdinalIgnoreCase);
                    case PatternKind.Wildcard: return Wildcard(_text, value);
                }
                try { return _regex.IsMatch(value); }
                catch (RegexMatchTimeoutException)
                {
                    // Not tried again until the settings change: it runs on the UI thread.
                    failure = _failed = "Regular Expression ใช้เวลานานเกินไป";
                    return null;
                }
            }

            /// <summary>* any run, ? one character. Linear backtracking, so no pattern can make it slow.</summary>
            private static bool Wildcard(string pattern, string text)
            {
                int p = 0, t = 0, star = -1, mark = 0;
                while (t < text.Length)
                {
                    if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
                    else if (p < pattern.Length && (pattern[p] == '?' || char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))) { p++; t++; }
                    else if (star >= 0) { p = star + 1; t = ++mark; }
                    else return false;
                }
                while (p < pattern.Length && pattern[p] == '*') p++;
                return p == pattern.Length;
            }
        }
    }
}
