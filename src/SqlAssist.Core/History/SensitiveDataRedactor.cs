using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using SqlAssist.Core.Sql;

namespace SqlAssist.Core.History
{
    public sealed class RedactionResult
    {
        /// <summary>The text that may be saved; null when it must not be saved at all.</summary>
        public string Text { get; internal set; }
        public bool FoundSecrets { get; internal set; }
        public bool MustSkip => Text == null;
    }

    /// <summary>Takes passwords, keys and tokens out of a script before anything is written to disk. Works on tokens, not a grammar:
    /// a value counts as secret when the name it is given to, compared with or listed under looks like one, when it is an argument of
    /// a statement or function that takes secrets, or when the text itself looks like a credential. It prefers hiding too much. A
    /// secret that nothing in the script names (a positional value in INSERT without columns) cannot be recognised.</summary>
    public static class SensitiveDataRedactor
    {
        public const string Mask = "'***'";

        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(500);
        private const string SecretWords = @"password|passwd|passphrase|pwd|secret|api[_ -]?key|access[_ -]?key|account[_ -]?key|private[_ -]?key|shared[_ -]?key|" +
            @"connection[_ -]?string|credential|access[_ -]?token|auth[_ -]?token|refresh[_ -]?token|sas[_ -]?token|key_source|identity_value";
        private static readonly Regex SecretName = Make(@"^[@#]*(?:pass|pw|pin|otp|cvv|cvc|sas|bearer|token)$|token$|" + SecretWords);
        private static readonly Regex MentionsSecret = Make(@"\b(?:pass|pw|token|bearer)\b|" + SecretWords);
        /// <summary>Inside a literal or an error message: connection strings, dynamic SQL, JSON, URLs, command lines, known key shapes.</summary>
        private static readonly Regex SecretContent = Make(
            @"(?:\b(?:pass|pw|token|sig|signature)\b|(?:" + SecretWords + @")\w*)[\s\]""'\\]*(?:[=:]|n?['""])|\bbearer\s+\S|://[^/\s:@]+:[^/\s@]+@|\beyJ[\w-]{8,}\.[\w-]+|" +
            @"\b(?:sk|pk|ghp|gho|xox[abp])[-_][\w-]{16,}|\bAKIA[0-9A-Z]{12,}|-----BEGIN |(?:^|\s)(?-i:-P)\s*\S|\s/user:");
        private static readonly Regex SqlCmdLine = new Regex(@"^[ \t]*(?::(?:connect|setvar|r)\b|!!)", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant, Timeout);

        private static readonly HashSet<string> SecretFunctions = Set("PWDENCRYPT", "PWDCOMPARE", "ENCRYPTBYPASSPHRASE", "DECRYPTBYPASSPHRASE", "HASHBYTES",
            "OPENROWSET", "OPENDATASOURCE", "DECRYPTBYKEYAUTOCERT", "DECRYPTBYCERT", "DECRYPTBYASYMKEY", "SIGNBYCERT", "SIGNBYASYMKEY", "DECRYPTBYKEYAUTOASYMKEY");
        private static readonly HashSet<string> SecretProcedures = Set("sp_addlogin", "sp_password", "sp_addlinkedsrvlogin", "sp_addlinkedserver", "sp_addremotelogin",
            "sp_setapprole", "sp_addapprole", "sp_approlepassword", "sp_control_dbmasterkey_password", "sp_invoke_external_rest_endpoint",
            "sp_oamethod", "sp_oasetproperty", "sysmail_add_account_sp", "sysmail_update_account_sp", "xp_cmdshell");
        private static readonly HashSet<string> Separators = Set("WHERE", "SET", "ON", "HAVING", "WITH", "WHEN", "UNION", "EXCEPT", "INTERSECT", "GROUP", "ORDER", "GO");

        /// <param name="replace">False: a script with secrets is skipped instead of masked.</param>
        public static RedactionResult Redact(string sql, bool replace = true)
        {
            try
            {
                return Run(sql ?? "", replace);
            }
            catch (RegexMatchTimeoutException)
            {
                return new RedactionResult { FoundSecrets = true };
            }
        }

        /// <summary>An error message, or null when it cannot be kept. The server quotes values in its messages, so nothing is kept
        /// for a script that had secrets.</summary>
        public static string RedactMessage(string message, bool scriptHadSecrets)
        {
            if (string.IsNullOrWhiteSpace(message)) return null;
            if (scriptHadSecrets) return "(ไม่เก็บข้อความ error เพราะ SQL มีข้อมูลลับ)";
            try { return SecretContent.IsMatch(message) ? "(ไม่เก็บข้อความ error เพราะอาจมีข้อมูลลับ)" : message; }
            catch (RegexMatchTimeoutException) { return null; }
        }

        /// <summary>Identifies "the same SQL": spacing, comments and letter case outside literals do not count. Give it redacted text only,
        /// or the hash would let a password be guessed.</summary>
        public static string Hash(string redactedSql)
        {
            var text = new StringBuilder();
            foreach (var token in SqlTokenizer.Tokenize(redactedSql ?? ""))
                if (token.Kind != TokenKind.Comment)
                    text.Append(token.Kind == TokenKind.String || token.Kind == TokenKind.QuotedIdentifier ? token.Text : token.Text.ToUpperInvariant()).Append(' ');
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())).Select(b => b.ToString("x2")));
        }

        private static RedactionResult Run(string sql, bool replace)
        {
            // SQLCMD directives are not T-SQL tokens, and ":connect -P" holds a password.
            if (SqlCmdLine.IsMatch(sql)) return new RedactionResult { FoundSecrets = true };

            var tokens = SqlTokenizer.Tokenize(sql);
            var secret = new bool[tokens.Count];
            var code = new List<int>();
            for (int i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (token.Kind == TokenKind.Comment) secret[i] = !IsMaskedComment(token.Text) && (MentionsSecret.IsMatch(token.Text) || SecretContent.IsMatch(token.Text));
                else
                {
                    if (IsText(token) && SecretContent.IsMatch(Content(token))) secret[i] = true;
                    code.Add(i);
                }
            }
            for (int start = 0; start < code.Count;)
            {
                // OPENROWSET separates its arguments with ";", so one inside parentheses ends nothing.
                int end = start, depth = 0;
                do
                {
                    if (tokens[code[end]].IsSymbol('(')) depth++;
                    else if (tokens[code[end]].IsSymbol(')') && depth > 0) depth--;
                    end++;
                }
                while (end < code.Count && !(StartsStatement(tokens, code, end) && (depth == 0 || !tokens[code[end - 1]].IsSymbol(';'))));
                MarkStatement(tokens, code, start, end, secret);
                start = end;
            }

            bool found = false;
            for (int i = 0; i < tokens.Count; i++) found |= secret[i] &= !IsMask(tokens[i]);
            if (!found) return new RedactionResult { Text = sql };
            // An open string or bracket means the tokens may not be what the server saw.
            if (!replace || tokens.Any(t => !t.Terminated && !(t.Kind == TokenKind.Comment && t.Text.StartsWith("--", StringComparison.Ordinal))))
                return new RedactionResult { FoundSecrets = true };

            var result = new StringBuilder(sql.Length);
            int copied = 0;
            for (int i = 0; i < tokens.Count; i++)
            {
                if (!secret[i]) continue;
                var token = tokens[i];
                result.Append(sql, copied, token.Start - copied);
                result.Append(token.Kind != TokenKind.Comment ? Mask : token.Text[0] == '-' ? "-- ***" : "/* *** */");
                copied = token.End;
            }
            result.Append(sql, copied, sql.Length - copied);
            return new RedactionResult { Text = result.ToString(), FoundSecrets = true };
        }

        private static void MarkStatement(List<SqlToken> tokens, List<int> code, int start, int end, bool[] secret)
        {
            bool named = false, listsValues = false;
            for (int i = start; i < end; i++)
            {
                var token = tokens[code[i]];
                named |= IsSecretName(token);
                listsValues |= token.IsWord("INSERT") || token.IsWord("MERGE") || token.IsWord("VALUES");
                // EXEC dbo.ResetPassword 'x' names the secret in the procedure only.
                if ((token.IsName && SecretProcedures.Contains(token.Value)) || ((token.IsWord("EXEC") || token.IsWord("EXECUTE")) && ProcedureIsSecret(tokens, code, i, end)))
                {
                    MarkAll(tokens, code, start, end, secret);
                    return;
                }
                if (token.Kind == TokenKind.Word && SecretFunctions.Contains(token.Text) && i + 1 < end && tokens[code[i + 1]].IsSymbol('('))
                    MarkAll(tokens, code, i + 1, ClosingParen(tokens, code, i + 1, end), secret);
            }
            if (!named) return;
            // Values are matched to columns by position there.
            if (listsValues)
            {
                MarkAll(tokens, code, start, end, secret);
                return;
            }
            MarkClauses(tokens, code, start, end, secret);
        }

        /// <summary>Splits a statement at WHERE, AND, commas… and marks every literal of a piece that has a secret name in it.</summary>
        private static void MarkClauses(List<SqlToken> tokens, List<int> code, int start, int end, bool[] secret)
        {
            int depth = 0, pieceStart = start, pieceDepth = 0;
            bool named = false, compared = false, between = false;
            var cases = new Stack<int>();
            for (int i = start; i <= end; i++)
            {
                bool last = i == end;
                var token = last ? default : tokens[code[i]];
                bool splits = last;
                if (!last)
                {
                    // Once "secret =" was seen, a parenthesis or CASE after it belongs to the value as a whole.
                    bool inValue = named && compared && depth > pieceDepth;
                    bool and = token.IsWord("AND") || token.IsWord("OR");
                    if (and && between && token.IsWord("AND")) between = false;
                    else if (!inValue)
                        splits = and || (token.Kind == TokenKind.Word && Separators.Contains(token.Text)) || token.IsSymbol(';')
                            || (depth == 0 && (token.IsSymbol(',') || token.IsWord("FROM") || token.IsWord("SELECT")));
                }
                if (splits)
                {
                    if (named) MarkPiece(tokens, code, pieceStart, i, secret);
                    pieceStart = i + 1; pieceDepth = depth;
                    named = compared = between = false;
                    continue;
                }
                if (token.IsSymbol('(')) depth++;
                else if (token.IsSymbol(')')) depth = Math.Max(0, depth - 1);
                else if (token.IsWord("CASE")) { cases.Push(depth); depth++; }
                else if (token.IsWord("END") && cases.Count > 0) depth = cases.Pop();
                else if (token.IsWord("BETWEEN")) between = true;
                if (IsSecretName(token)) { named = true; pieceDepth = depth; }
                if (IsComparison(token)) compared = true;
            }
        }

        private static void MarkPiece(List<SqlToken> tokens, List<int> code, int start, int end, bool[] secret)
        {
            bool compared = false;
            for (int i = start; i < end; i++)
            {
                var token = tokens[code[i]];
                // Before any comparison a number is a length or TOP, not a value.
                if (IsText(token) || (token.Kind == TokenKind.Number && (compared || IsHex(token)))) secret[code[i]] = true;
                compared |= IsComparison(token);
            }
        }

        private static void MarkAll(List<SqlToken> tokens, List<int> code, int start, int end, bool[] secret)
        {
            for (int i = start; i < end; i++)
                if (IsText(tokens[code[i]]) || tokens[code[i]].Kind == TokenKind.Number) secret[code[i]] = true;
        }

        private static bool StartsStatement(List<SqlToken> tokens, List<int> code, int i)
        {
            var previous = tokens[code[i - 1]];
            if (previous.IsSymbol(';') || previous.IsWord("GO")) return true;
            var token = tokens[code[i]];
            if (token.Kind != TokenKind.Word) return false;
            return (token.IsWord("INSERT") || token.IsWord("UPDATE") || token.IsWord("DELETE") || token.IsWord("MERGE") || token.IsWord("DECLARE") ||
                token.IsWord("CREATE") || token.IsWord("ALTER")) && !previous.IsWord("THEN") && !previous.IsWord("FOR") && !previous.IsSymbol(',') && !previous.IsWord("OR");
        }

        private static bool ProcedureIsSecret(List<SqlToken> tokens, List<int> code, int start, int end)
        {
            for (int i = start + 1; i < end && (tokens[code[i]].IsName || tokens[code[i]].IsSymbol('.') || tokens[code[i]].IsSymbol('=')); i++)
                if (IsSecretName(tokens[code[i]]) && !(i + 1 < end && tokens[code[i + 1]].IsSymbol('='))) return true;
            return false;
        }

        private static int ClosingParen(List<SqlToken> tokens, List<int> code, int open, int end)
        {
            int depth = 0;
            for (int i = open; i < end; i++)
            {
                if (tokens[code[i]].IsSymbol('(')) depth++;
                else if (tokens[code[i]].IsSymbol(')') && --depth == 0) return i;
            }
            return end;
        }

        // "x" may be a string when QUOTED_IDENTIFIER is off, so it counts as both a name and a text.
        private static bool IsText(SqlToken token) => token.Kind == TokenKind.String || (token.Kind == TokenKind.QuotedIdentifier && token.Text[0] == '"' && !IsSecretName(token));
        private static bool IsSecretName(SqlToken token) => token.IsName && SecretName.IsMatch(token.Value);
        private static bool IsHex(SqlToken token) => token.Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        private static bool IsComparison(SqlToken token) => token.IsSymbol('=') || token.IsSymbol('<') || token.IsSymbol('>') || token.IsWord("IN") || token.IsWord("LIKE") || token.IsWord("BETWEEN");
        private static bool IsMask(SqlToken token) => token.Kind == TokenKind.String && token.Text == Mask;
        private static bool IsMaskedComment(string text) => text == "-- ***" || text == "/* *** */";

        private static string Content(SqlToken token)
        {
            int from = token.Text.IndexOfAny(new[] { '\'', '"' }) + 1;
            int length = token.Text.Length - from - (token.Terminated ? 1 : 0);
            return token.Text.Substring(from, Math.Max(0, length));
        }

        private static Regex Make(string pattern) => new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, Timeout);
        private static HashSet<string> Set(params string[] names) => new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
    }
}
