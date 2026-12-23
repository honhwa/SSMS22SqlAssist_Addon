using System;
using System.Collections.Generic;
using System.Linq;

namespace SqlAssist.Core.Sql
{
    /// <summary>Which database a script has switched to with <c>USE</c> by the caret, so completion can read that
    /// database's tables instead of the query window's.</summary>
    public static class SqlUseStatement
    {
        /// <summary>The database of the last <c>USE x</c> before the caret, without brackets or quotes; null when there is
        /// none. GO does not reset it: the connection stays in that database. A name still being typed at the caret does
        /// not count, and neither do the query hints <c>OPTION (USE HINT(...))</c> / <c>USE PLAN</c>.</summary>
        public static string LastDatabaseBefore(string text, int caret)
        {
            if (caret <= 0 || caret > text.Length) return null;
            var sig = SqlTokenizer.Tokenize(text.Substring(0, caret)).Where(t => t.Kind != TokenKind.Comment).ToList();
            string database = null;
            for (int i = 0; i + 1 < sig.Count; i++)
            {
                if (!sig[i].IsWord("USE")) continue;
                if (i > 0 && (sig[i - 1].IsSymbol('(') || sig[i - 1].IsSymbol(','))) continue;
                var name = sig[i + 1];
                if (name.Kind != TokenKind.Word && name.Kind != TokenKind.QuotedIdentifier) continue;
                if (name.IsWord("PLAN") || name.IsWord("HINT") || name.End >= caret) continue;
                database = name.Value;
            }
            return database;
        }

        /// <summary>Every database a script may touch by name: the targets of <c>USE</c>, and the leading parts of names with three
        /// parts or more (<c>Db.dbo.T</c>, <c>Db..T</c>). It says too much rather than too little (the schema of
        /// <c>dbo.T.Column</c> is in it too), for decisions that must err on the safe side. Names inside dynamic SQL are not seen.</summary>
        public static IReadOnlyCollection<string> DatabasesNamedIn(string text)
        {
            var sig = SqlTokenizer.Tokenize(text).Where(t => t.Kind != TokenKind.Comment).ToList();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool IsName(int i) => i < sig.Count && (sig[i].Kind == TokenKind.Word || sig[i].Kind == TokenKind.QuotedIdentifier);
            bool IsDot(int i) => i < sig.Count && sig[i].IsSymbol('.');
            for (int i = 0; i < sig.Count; i++)
            {
                if (!IsName(i)) continue;
                if (sig[i].IsWord("USE") && IsName(i + 1)) names.Add(sig[i + 1].Value);
                if (!IsDot(i + 1)) continue;
                var parts = new List<string> { sig[i].Value };
                int next = i + 1;
                while (IsDot(next))
                {
                    next++;
                    if (IsName(next)) parts.Add(sig[next++].Value);
                    else if (IsDot(next)) parts.Add(null);   // Db..T
                    else break;
                }
                for (int p = 0; p < parts.Count - 2; p++)
                    if (parts[p] != null) names.Add(parts[p]);
                i = next - 1;
            }
            return names;
        }

        /// <summary>Every linked server a script names, with the database when the name says it (else null): names with four parts,
        /// <c>OPENQUERY(server, …)</c> and <c>EXEC (…) AT server</c>. Like <see cref="DatabasesNamedIn"/> it rather says too much.</summary>
        public static IReadOnlyCollection<KeyValuePair<string, string>> LinkedServersNamedIn(string text)
        {
            var sig = SqlTokenizer.Tokenize(text).Where(t => t.Kind != TokenKind.Comment).ToList();
            var found = new HashSet<KeyValuePair<string, string>>();
            bool IsName(int i) => i < sig.Count && (sig[i].Kind == TokenKind.Word || sig[i].Kind == TokenKind.QuotedIdentifier);
            bool IsDot(int i) => i < sig.Count && sig[i].IsSymbol('.');
            void Add(string server, string database) => found.Add(new KeyValuePair<string, string>(server, database));
            for (int i = 0; i < sig.Count; i++)
            {
                if (!IsName(i)) continue;
                if (sig[i].IsWord("OPENQUERY") && i + 1 < sig.Count && sig[i + 1].IsSymbol('(') && IsName(i + 2)) Add(sig[i + 2].Value, null);
                if (sig[i].IsWord("AT") && IsName(i + 1) && !(sig[i + 1].IsWord("TIME") && i + 2 < sig.Count && sig[i + 2].IsWord("ZONE"))) Add(sig[i + 1].Value, null);
                if (!IsDot(i + 1)) continue;
                var parts = new List<string> { sig[i].Value };
                int next = i + 1;
                while (IsDot(next))
                {
                    next++;
                    if (IsName(next)) parts.Add(sig[next++].Value);
                    else if (IsDot(next)) parts.Add(null);
                    else break;
                }
                if (parts.Count >= 4) Add(parts[0], parts[1]);
                i = next - 1;
            }
            return found;
        }
    }
}
