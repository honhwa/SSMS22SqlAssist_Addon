using System;
using System.Text;
using System.Text.RegularExpressions;

namespace SqlAssist.Core.History
{
    /// <summary>Reads what SSMS says about a finished execution. Anything it does not say clearly is Unknown, never Success.</summary>
    public static class ExecutionOutcome
    {
        // SSMS's ScriptExecutionResult flags.
        private const int Success = 1, Failure = 2, Cancel = 4, Timeout = 8, Halted = 16;
        private const int MaxErrorLength = 4000;

        // "Msg 208, Level 16, State 1, Procedure p, Line 1": five numbers and names in a row, whatever language the server uses for them.
        private static readonly Regex Header = new Regex(@"^\S+ \d+, \S+ \d+, \S+ \d+(, .*)?$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

        /// <param name="result">SSMS's result flags; null when they could not be read.</param>
        /// <param name="hadErrors">Whether SSMS wrote an error message; a script can end in success after a batch that failed. Null when
        /// that could not be read.</param>
        public static ExecutionStatus Status(int? result, bool? hadErrors)
        {
            if (result == null) return ExecutionStatus.Unknown;
            if ((result & Cancel) != 0) return ExecutionStatus.Cancelled;
            if ((result & (Failure | Timeout | Halted)) != 0 || hadErrors == true) return ExecutionStatus.Failed;
            return result == Success && hadErrors == false ? ExecutionStatus.Success : ExecutionStatus.Unknown;
        }

        /// <summary>Only the server's error messages from the text of the Messages tab: what PRINT wrote and row counts are left out.
        /// Null when there is none.</summary>
        public static string Errors(string messages)
        {
            if (string.IsNullOrWhiteSpace(messages)) return null;
            var found = new StringBuilder();
            bool inError = false;
            foreach (string raw in messages.Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                bool header = line.Length < 1000 && Header.IsMatch(line);
                if (header) inError = true;
                else if (string.IsNullOrWhiteSpace(line) || line[0] == '(') inError = false;
                if (!inError) continue;
                if (found.Length > 0) found.Append('\n');
                found.Append(line);
                // One line of text per header: what follows a message without a blank line may be PRINT output.
                if (!header) inError = false;
                if (found.Length >= MaxErrorLength) { found.Length = MaxErrorLength; break; }
            }
            return found.Length == 0 ? null : found.ToString();
        }
    }
}
