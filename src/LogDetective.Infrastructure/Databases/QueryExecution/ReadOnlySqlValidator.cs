using System.Text;

namespace LogDetective.Infrastructure.Databases.QueryExecution;

/// <summary>
/// Defensive inspection of a custom SQL query (FR-021). It rejects anything that is not a single SELECT statement.
/// This is not a security boundary: read-only database permissions are (section 21.3). The query additionally runs
/// in a transaction that is read-only (PostgreSQL) or always rolled back (SQL Server).
/// </summary>
public static class ReadOnlySqlValidator
{
    private static readonly HashSet<string> Forbidden = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "UPSERT", "REPLACE", "DROP", "ALTER", "CREATE", "TRUNCATE", "RENAME",
        "EXEC", "EXECUTE", "CALL", "DO", "GRANT", "REVOKE", "DENY", "INTO", "COPY", "LOCK", "VACUUM", "ANALYZE",
        "REINDEX", "CLUSTER", "BACKUP", "RESTORE", "SHUTDOWN", "KILL", "DBCC", "BULK", "OPENROWSET", "OPENDATASOURCE",
        "OPENQUERY", "OPENXML", "SET", "DECLARE", "USE", "LOAD", "PREPARE", "DEALLOCATE", "REFRESH", "COMMENT",
        "IMPORT", "LISTEN", "NOTIFY", "RESET", "DISCARD", "CHECKPOINT", "RECONFIGURE", "WAITFOR", "BEGIN", "COMMIT",
        "ROLLBACK", "SAVEPOINT", "RELEASE",
    };

    public static IReadOnlyList<string> Validate(string? sql)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(sql))
        {
            errors.Add("The custom query is empty.");
            return errors;
        }

        string code;
        try
        {
            code = StripCommentsAndLiterals(sql);
        }
        catch (FormatException ex)
        {
            errors.Add(ex.Message);
            return errors;
        }

        var trimmed = code.Trim().TrimEnd(';').Trim();
        if (trimmed.Contains(';'))
        {
            errors.Add("Only one statement is allowed.");
        }

        var words = Tokenize(trimmed);
        if (words.Count == 0 || !(words[0].Word.Equals("SELECT", StringComparison.OrdinalIgnoreCase) ||
                                  words[0].Word.Equals("WITH", StringComparison.OrdinalIgnoreCase)))
        {
            errors.Add("The query must start with SELECT or WITH.");
        }

        foreach (var keyword in words.Select(w => w.Word).Where(Forbidden.Contains).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            errors.Add($"'{keyword.ToUpperInvariant()}' is not allowed in a read-only query.");
        }

        for (var i = 0; i + 1 < words.Count; i++)
        {
            if (words[i].Depth == 0 && words[i].Word.Equals("ORDER", StringComparison.OrdinalIgnoreCase) &&
                words[i + 1].Word.Equals("BY", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("Remove the outer ORDER BY: results are ordered by the mapped timestamp so they can be paged.");
                break;
            }
        }

        return errors;
    }

    /// <summary>Replaces comments, string literals and quoted identifiers with blanks so keywords inside them are ignored.</summary>
    internal static string StripCommentsAndLiterals(string sql)
    {
        var output = new StringBuilder(sql.Length);
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '-' && next == '-')
            {
                while (i < sql.Length && sql[i] != '\n')
                {
                    i++;
                }

                output.Append(' ');
            }
            else if (c == '/' && next == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    throw new FormatException("A /* comment is not closed.");
                }

                i = end + 2;
                output.Append(' ');
            }
            else if (c is '\'' or '"' or '[' or '`')
            {
                var close = c == '[' ? ']' : c;
                i++;
                while (true)
                {
                    if (i >= sql.Length)
                    {
                        throw new FormatException(c == '\'' ? "A string literal is not closed." : "A quoted identifier is not closed.");
                    }

                    if (sql[i] == close)
                    {
                        // Doubled quote is an escaped quote.
                        if (i + 1 < sql.Length && sql[i + 1] == close)
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                output.Append(c == '\'' ? " '' " : " q ");
            }
            else if (c == '$' && TryReadDollarTag(sql, i) is { } tag)
            {
                // PostgreSQL dollar-quoted string: $tag$ ... $tag$
                var end = sql.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                if (end < 0)
                {
                    throw new FormatException("A dollar-quoted string is not closed.");
                }

                i = end + tag.Length;
                output.Append(" '' ");
            }
            else
            {
                output.Append(c);
                i++;
            }
        }

        return output.ToString();
    }

    private static string? TryReadDollarTag(string sql, int start)
    {
        var end = start + 1;
        while (end < sql.Length && (char.IsLetterOrDigit(sql[end]) || sql[end] == '_'))
        {
            end++;
        }

        return end < sql.Length && sql[end] == '$' ? sql[start..(end + 1)] : null;
    }

    private static List<(string Word, int Depth)> Tokenize(string code)
    {
        var words = new List<(string, int)>();
        var depth = 0;
        var current = new StringBuilder();
        void Flush()
        {
            if (current.Length > 0)
            {
                words.Add((current.ToString(), depth));
                current.Clear();
            }
        }

        foreach (var c in code)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                current.Append(c);
                continue;
            }

            Flush();
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
        }

        Flush();
        return words;
    }
}
