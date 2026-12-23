using System.Text;
using System.Windows;
using System.Windows.Documents;
using Microsoft.VisualStudio.PlatformUI;
using SqlAssist.Core.Sql;

namespace SqlAssist.History
{
    /// <summary>SQL with keywords, strings and comments told apart, by the same tokenizer the editor features use. The colours are the
    /// theme's and the weight and slant say the same, so it reads in Light, Dark and High Contrast.</summary>
    internal static class SqlHighlighter
    {
        public static void Append(InlineCollection inlines, string sql)
        {
            var plain = new StringBuilder();
            void Flush()
            {
                if (plain.Length == 0) return;
                inlines.Add(new Run(plain.ToString()));
                plain.Clear();
            }
            int position = 0;
            foreach (var token in SqlTokenizer.Tokenize(sql))
            {
                plain.Append(sql, position, token.Start - position);
                bool keyword = token.Kind == TokenKind.Word && SqlKeywords.IsReserved(token.Text);
                if (keyword || token.Kind == TokenKind.Comment || token.Kind == TokenKind.String)
                {
                    Flush();
                    var run = new Run(sql.Substring(token.Start, token.Length));
                    if (keyword) { run.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.ControlLinkTextBrushKey); run.FontWeight = FontWeights.SemiBold; }
                    else if (token.Kind == TokenKind.Comment) { run.SetResourceReference(TextElement.ForegroundProperty, EnvironmentColors.SystemGrayTextBrushKey); run.FontStyle = FontStyles.Italic; }
                    else run.FontStyle = FontStyles.Italic;
                    inlines.Add(run);
                }
                else plain.Append(sql, token.Start, token.Length);
                position = token.End;
            }
            plain.Append(sql, position, sql.Length - position);
            Flush();
        }
    }
}
