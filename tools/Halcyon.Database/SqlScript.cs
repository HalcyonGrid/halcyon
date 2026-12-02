using System;
using System.Collections.Generic;
using System.Text;

namespace Halcyon.Database
{
    /// <summary>
    /// Splits a SQL dump into the statements to send one at a time. MySQL's own client understands the
    /// <c>DELIMITER</c> command the dumps wrap around triggers; a server connection does not, so the split happens here.
    /// Quoted text and comments are not searched for delimiters; versioned comments (<c>/*!40101 ... */</c>) are
    /// kept because the server executes them.
    /// </summary>
    public static class SqlScript
    {
        public static List<string> Split(string sql)
        {
            List<string> statements = new List<string>();
            StringBuilder current = new StringBuilder();
            bool hasContent = false;
            string delimiter = ";";
            int i = 0;

            while (i < sql.Length)
            {
                char c = sql[i];

                // "DELIMITER x" on a line of its own, between statements.
                if (!hasContent && AtLineStart(sql, i) && StartsWithWord(sql, i, "DELIMITER"))
                {
                    int end = sql.IndexOf('\n', i);
                    if (end < 0)
                        end = sql.Length;
                    string argument = sql.Substring(i + "DELIMITER".Length, end - i - "DELIMITER".Length).Trim();
                    if (argument.Length == 0)
                        throw new FormatException("DELIMITER without a delimiter near: " + Context(sql, i));
                    delimiter = argument;
                    current.Clear();
                    i = end;
                    continue;
                }

                if (string.CompareOrdinal(sql, i, delimiter, 0, delimiter.Length) == 0)
                {
                    Emit(statements, current, ref hasContent);
                    i += delimiter.Length;
                    continue;
                }

                if (c == '\'' || c == '"' || c == '`')
                {
                    int end = EndOfQuoted(sql, i);
                    current.Append(sql, i, end - i);
                    hasContent = true;
                    i = end;
                    continue;
                }

                if (IsLineComment(sql, i))
                {
                    int end = sql.IndexOf('\n', i);
                    i = end < 0 ? sql.Length : end;
                    continue;
                }

                if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
                {
                    int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? sql.Length : end + 2;
                    bool executable = i + 2 < sql.Length && (sql[i + 2] == '!' || sql[i + 2] == '+');
                    if (executable)
                    {
                        current.Append(sql, i, end - i);
                        hasContent = true;
                    }
                    i = end;
                    continue;
                }

                current.Append(c);
                if (!char.IsWhiteSpace(c))
                    hasContent = true;
                i++;
            }

            Emit(statements, current, ref hasContent);
            return statements;
        }

        private static void Emit(List<string> statements, StringBuilder current, ref bool hasContent)
        {
            if (hasContent)
                statements.Add(current.ToString().Trim());
            current.Clear();
            hasContent = false;
        }

        private static bool AtLineStart(string sql, int i)
        {
            for (int k = i - 1; k >= 0 && sql[k] != '\n'; k--)
            {
                if (!char.IsWhiteSpace(sql[k]))
                    return false;
            }
            return true;
        }

        private static bool StartsWithWord(string sql, int i, string word)
        {
            return string.Compare(sql, i, word, 0, word.Length, StringComparison.OrdinalIgnoreCase) == 0
                && i + word.Length < sql.Length && char.IsWhiteSpace(sql[i + word.Length]);
        }

        private static bool IsLineComment(string sql, int i)
        {
            if (sql[i] == '#')
                return true;
            // "-- " (two dashes and white space or the end), as MySQL requires.
            return sql[i] == '-' && i + 1 < sql.Length && sql[i + 1] == '-'
                && (i + 2 >= sql.Length || char.IsWhiteSpace(sql[i + 2]));
        }

        /// <summary>The index just past the closing quote of the quoted text that starts at <paramref name="start"/>.</summary>
        private static int EndOfQuoted(string sql, int start)
        {
            char quote = sql[start];
            int i = start + 1;
            while (i < sql.Length)
            {
                if (sql[i] == '\\' && quote != '`')
                {
                    i += 2;
                    continue;
                }
                if (sql[i] == quote)
                {
                    // A doubled quote is a quote inside the text.
                    if (i + 1 < sql.Length && sql[i + 1] == quote)
                    {
                        i += 2;
                        continue;
                    }
                    return i + 1;
                }
                i++;
            }
            throw new FormatException("Unterminated " + quote + " quote near: " + Context(sql, start));
        }

        private static string Context(string sql, int at)
        {
            int length = Math.Min(60, sql.Length - at);
            return sql.Substring(at, length).Replace('\n', ' ');
        }
    }
}
