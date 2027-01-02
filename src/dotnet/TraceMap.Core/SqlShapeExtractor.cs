using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TraceMap.Core;

public sealed record SqlQueryShape(
    string OperationName,
    IReadOnlyList<string> TableNames,
    IReadOnlyList<string> ColumnNames,
    string QueryShapeHash)
{
    public string? PrimaryTable => TableNames.Count == 0 ? null : TableNames[0];
}

public static class SqlShapeExtractor
{
    private static readonly HashSet<string> SqlVerbs = new(StringComparer.Ordinal)
    {
        "SELECT",
        "INSERT",
        "UPDATE",
        "DELETE",
        "MERGE",
        "CREATE",
        "ALTER",
        "DROP",
        "TRUNCATE",
        "CALL",
        "EXEC",
        "EXECUTE"
    };

    private static readonly HashSet<string> SqlStopWords = new(StringComparer.Ordinal)
    {
        "AND",
        "AS",
        "ASC",
        "BETWEEN",
        "BY",
        "CASE",
        "DESC",
        "DISTINCT",
        "ELSE",
        "END",
        "FALSE",
        "FROM",
        "GROUP",
        "HAVING",
        "IN",
        "IS",
        "JOIN",
        "LEFT",
        "LIKE",
        "LIMIT",
        "NOT",
        "NULL",
        "ON",
        "OR",
        "ORDER",
        "RIGHT",
        "SELECT",
        "SET",
        "THEN",
        "TRUE",
        "VALUES",
        "WHEN",
        "WHERE"
    };

    public static bool IsSqlLike(string value)
    {
        var first = FirstToken(value);
        return SqlVerbs.Contains(first) || first == "WITH";
    }

    public static string OperationName(string value)
    {
        var first = FirstToken(value);
        return SqlVerbs.Contains(first) ? first : string.Empty;
    }

    public static SqlQueryShape QueryShape(string value)
    {
        try
        {
            var normalized = NormalizeSql(value);
            var operation = ShapeOperation(normalized);
            var tables = TableNames(TableSql(value, normalized, operation), operation);
            var columns = ColumnNames(normalized, operation);
            return new SqlQueryShape(operation, tables, columns, FactFactory.Hash(normalized, 32));
        }
        catch (RegexMatchTimeoutException)
        {
            return new SqlQueryShape(string.Empty, [], [], string.Empty);
        }
    }

    public static bool TryPrimaryTableIdentity(string value, out string? tableIdentity)
    {
        tableIdentity = null;
        try
        {
            var normalized = NormalizeSql(value);
            var operation = ShapeOperation(normalized);
            var candidates = TableNameCandidates(TableSql(value, normalized, operation), operation);
            if (candidates.Count == 0)
                return false;
            var parts = candidates[0]
                .Trim()
                .Trim(',', ';')
                .Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length is not (1 or 2))
                return true;
            var safeParts = parts
                .Select(CleanUnqualifiedIdentifier)
                .ToArray();
            if (safeParts.Any(part => part.Length == 0))
                return true;
            tableIdentity = string.Join('.', safeParts);
            return true;
        }
        catch (RegexMatchTimeoutException)
        {
            return true;
        }
    }

    public static SortedDictionary<string, string> QueryShapeProperties(string value, string sourceKind)
    {
        var shape = QueryShape(value);
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["textHash"] = FactFactory.Hash(value, 32),
            ["sqlSourceKind"] = sourceKind
        };
        if (!string.IsNullOrWhiteSpace(shape.QueryShapeHash))
        {
            properties["queryShapeHash"] = shape.QueryShapeHash;
        }

        if (!string.IsNullOrWhiteSpace(shape.OperationName))
        {
            properties["operationName"] = shape.OperationName;
        }

        if (shape.PrimaryTable is { Length: > 0 } primary)
        {
            properties["tableName"] = primary;
        }

        if (shape.TableNames.Count > 0)
        {
            properties["tableNames"] = string.Join(';', shape.TableNames);
        }

        if (shape.ColumnNames.Count > 0)
        {
            var columns = string.Join(';', shape.ColumnNames);
            properties["columnNames"] = columns;
            properties["fieldNames"] = columns;
        }

        return properties;
    }

    internal static string NormalizeSql(string value)
    {
        value = Regex.Replace(value, "--[^\n\r]*", " ", RegexOptions.CultureInvariant, RegexBudget.LoadTolerant);
        value = Regex.Replace(value, @"/\*.*?\*/", " ", RegexOptions.CultureInvariant | RegexOptions.Singleline, RegexBudget.LoadTolerant);
        value = Regex.Replace(value, @"'(?:''|\\['""]|[^'])*'", "' '", RegexOptions.CultureInvariant, RegexBudget.LoadTolerant);
        value = Regex.Replace(value, @"""(?:""""|\\[""']|[^""])*""", "\" \"", RegexOptions.CultureInvariant, RegexBudget.LoadTolerant);
        value = Regex.Replace(value, @"\s+", " ", RegexOptions.CultureInvariant, RegexBudget.LoadTolerant);
        return value.Trim().TrimEnd(';');
    }

    private static string ShapeOperation(string value)
    {
        var first = FirstToken(value);
        return SqlVerbs.Contains(first) ? first : string.Empty;
    }

    private static string FirstToken(string value)
    {
        var trimmed = StripLeadingComments(value);
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        var end = 0;
        while (end < trimmed.Length && !char.IsWhiteSpace(trimmed[end]))
        {
            end++;
        }

        return trimmed[..end].ToUpperInvariant();
    }

    private static string StripLeadingComments(string value)
    {
        var offset = 0;
        while (offset < value.Length)
        {
            while (offset < value.Length && char.IsWhiteSpace(value[offset]))
            {
                offset++;
            }

            if (offset + 1 < value.Length && value[offset] == '-' && value[offset + 1] == '-')
            {
                offset += 2;
                while (offset < value.Length && value[offset] != '\n' && value[offset] != '\r')
                {
                    offset++;
                }

                continue;
            }

            if (offset + 1 < value.Length && value[offset] == '/' && value[offset + 1] == '*')
            {
                var end = value.IndexOf("*/", offset + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    return string.Empty;
                }

                offset = end + 2;
                continue;
            }

            break;
        }

        return offset >= value.Length ? string.Empty : value[offset..];
    }

    private enum HashContext { Comment, SelectList, Predicate }

    // Hash normalization is shared with the other adapters. A separate table-only
    // view can retain simple delimited components without exposing quoted literals
    // as column names or matching FROM/JOIN inside comments and string bodies.
    private static string TableSql(string text, string normalized, string operation)
    {
        if (operation is not ("SELECT" or "INSERT" or "UPDATE" or "DELETE"))
            return normalized;

        var result = new StringBuilder(text.Length);
        var arrayDepth = 0;
        var scopes = new Stack<(HashContext Context, bool InQuery)>();
        var hashContext = HashContext.Comment;
        var inQuery = false;
        // Retain one significant token across whitespace and comments instead
        // of rescanning the accumulated prefix for every operator.
        ReadOnlySpan<char> previous = default;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            // Treat hash comments conservatively. SQL Server #temp objects remain
            // unsupported and must not turn the next line into a table name.
            if ((c == '-' && next == '-') || (c == '#' && !IsHashOperator(hashContext, previous, text.AsSpan(i))))
            {
                while (i < text.Length && text[i] is not ('\r' or '\n')) i++;
                result.Append(c == '#' ? '?' : ' ');
            }
            else if (c == '/' && next == '*')
            {
                var length = BlockCommentLength(text.AsSpan(i));
                if (length == 0) return string.Empty;
                i += length - 1;
                result.Append(' ');
            }
            else if (c == '$')
            {
                var end = i + 1;
                var validTag = true;
                while (end < text.Length && text[end] != '$')
                {
                    var ch = text[end];
                    if (end == i + 1 ? !(char.IsLetter(ch) || ch == '_') : !(char.IsLetterOrDigit(ch) || ch == '_'))
                    {
                        validTag = false;
                        break;
                    }
                    end++;
                }
                if (!validTag || end == text.Length || text[end] != '$')
                {
                    result.Append(c);
                    previous = text.AsSpan(i, 1);
                    continue;
                }
                var tag = text[i..(end + 1)];
                var close = text.IndexOf(tag, end + 1, StringComparison.Ordinal);
                if (close < 0) return string.Empty;
                i = close + tag.Length - 1;
                result.Append('?');
                previous = "?";
            }
            else if (c == '[' && (arrayDepth > 0 || IsArrayExpression(previous, text.AsSpan(i + 1))))
            {
                // ARRAY constructors and subscripts can contain strings. Read
                // their contents normally, including brackets inside literals.
                // Mark the synthetic grouping so a bracketed alias cannot
                // look like the opening parenthesis of a function call.
                result.Append("?(");
                previous = "(";
                arrayDepth++;
            }
            else if (c == ']' && arrayDepth > 0)
            {
                result.Append(')');
                previous = ")";
                arrayDepth--;
            }
            else if (c is '\'' or '"' or '[' or '`')
            {
                var delimiter = c == '[' ? ']' : c;
                var start = ++i;
                for (; i < text.Length; i++)
                {
                    // A backslash before a quote may or may not escape it.
                    // Preserve already visible tables and stop before uncertain SQL.
                    if (c != '[' && text[i] == '\\' && i + 1 < text.Length)
                    {
                        if (text[i + 1] == delimiter) return result.Append('?').ToString();
                        if (text[i + 1] == '\\') i++;
                        continue;
                    }
                    if (c == '[' && text[i] is '\'' or '"') return result.Append('?').ToString();
                    if (text[i] != delimiter) continue;
                    if (i + 1 == text.Length || text[i + 1] != delimiter) break;
                    i++;
                }
                if (i >= text.Length) return string.Empty;
                var component = text.AsSpan(start, i - start);
                if (c != '\'' && Regex.IsMatch(component, @"^[A-Za-z_][A-Za-z0-9_]*\z", RegexOptions.CultureInvariant, RegexBudget.LoadTolerant))
                    result.Append('[').Append(component).Append(']');
                else
                    result.Append('?');
                previous = "?";
            }
            else if (IsWord(c))
            {
                var start = i;
                while (i + 1 < text.Length && IsWord(text[i + 1])) i++;
                var word = text.AsSpan(start, i - start + 1);
                // A path in a predicate may precede another JOIN or UNION.
                // Hash text immediately after a table still starts a comment.
                if (operation == "SELECT" && arrayDepth == 0 && word.Equals("SELECT", StringComparison.OrdinalIgnoreCase))
                {
                    inQuery = true;
                    hashContext = HashContext.SelectList;
                }
                else if (inQuery && arrayDepth == 0)
                {
                    if (word.Equals("JOIN", StringComparison.OrdinalIgnoreCase)
                        || (word.Equals("FROM", StringComparison.OrdinalIgnoreCase)
                            && !previous.Equals("DISTINCT", StringComparison.OrdinalIgnoreCase)))
                        hashContext = HashContext.Comment;
                    else if (word.Equals("ON", StringComparison.OrdinalIgnoreCase)
                        || word.Equals("WHERE", StringComparison.OrdinalIgnoreCase)
                        || word.Equals("HAVING", StringComparison.OrdinalIgnoreCase))
                        hashContext = HashContext.Predicate;
                }
                previous = word;
                result.Append(word);
            }
            else
            {
                result.Append(c);
                // Parenthesized expressions inherit the current operator rules.
                // Only a nested SELECT starts a new set of clauses at this depth.
                if (c == '(')
                {
                    scopes.Push((hashContext, inQuery));
                    inQuery = false;
                }
                else if (c == ')' && scopes.TryPop(out var outer))
                    (hashContext, inQuery) = outer;
                else if (c == ';')
                    (hashContext, inQuery) = (HashContext.Comment, false);
                if (!char.IsWhiteSpace(c)) previous = text.AsSpan(i, 1);
            }
        }
        return result.ToString();

        static int BlockCommentLength(ReadOnlySpan<char> comment)
        {
            var depth = 1;
            for (var i = 2; i + 1 < comment.Length; i++)
            {
                if (comment[i] == '/' && comment[i + 1] == '*') { depth++; i++; }
                else if (comment[i] == '*' && comment[i + 1] == '/')
                {
                    if (--depth == 0) return i + 2;
                    i++;
                }
            }
            return 0;
        }

        static bool IsHashOperator(HashContext context, ReadOnlySpan<char> before, ReadOnlySpan<char> remaining)
        {
            if (context == HashContext.Comment || remaining.Length < 2) return false;
            if (context == HashContext.Predicate && remaining[1] is not ('>' or '-')) return false;
            var jsonRead = remaining[1] == '>';
            if (!EndsExpression(before) && (jsonRead || !IsInteger(before)))
                return false;

            // #- can introduce JSON deletion or an adjacent negative XOR operand.
            var length = remaining.StartsWith("#>>", StringComparison.Ordinal) ? 3
                : jsonRead || remaining[1] == '-' ? 2 : 1;
            var operand = remaining[length..].TrimStart();
            // Check the first operand token only. The main pass still masks
            // literal contents and handles nested expressions and comments.
            while (!operand.IsEmpty && (operand[0] == '(' || operand.StartsWith("/*", StringComparison.Ordinal)))
            {
                var skip = operand[0] == '(' ? 1 : BlockCommentLength(operand);
                if (skip == 0) return false;
                operand = operand[skip..].TrimStart();
            }
            if (operand.IsEmpty) return false;
            if (operand[0] == '"') return operand.Length > 1 && operand[1] != '"';
            if (operand[0] == '\'') return length > 1 && operand.StartsWith("'{", StringComparison.Ordinal);
            if (operand[0] is '@' or ':' or '$') return operand.Length > 1 && IsWord(operand[1]);
            if (!jsonRead && operand[0] is '+' or '-') operand = operand[1..].TrimStart();
            var end = 0;
            while (end < operand.Length && IsWord(operand[end])) end++;
            if (!IsOperandName(operand[..end]) && (jsonRead || !IsInteger(operand[..end])))
                return false;

            // A plain XOR operand can have an alias, but an arbitrary run of
            // words is likely comment prose. Stop at punctuation or FROM.
            return length != 1 || Regex.IsMatch(operand[end..],
                @"^\s*(?:(?:AS\s+)?[A-Za-z_][A-Za-z0-9_$]*(?![\w$])\s*)?(?:FROM\b|[^\w\s]|\z)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexBudget.LoadTolerant);
        }

        static bool IsInteger(ReadOnlySpan<char> token) =>
            !token.IsEmpty && !token.ContainsAnyExceptInRange('0', '9');

        static bool IsArrayExpression(ReadOnlySpan<char> before, ReadOnlySpan<char> remaining)
        {
            if (before.Equals("ARRAY", StringComparison.OrdinalIgnoreCase))
                return true;

            // Numeric subscripts can use the same opaque token as numeric
            // SQL Server aliases. Strings need lexical handling for embedded ']'.
            var subscript = remaining.TrimStart();
            return !subscript.IsEmpty && subscript[0] == '\'' && EndsExpression(before);
        }

        static bool EndsExpression(ReadOnlySpan<char> token) =>
            token is ")" or "?" || IsOperandName(token);

        static bool IsOperandName(ReadOnlySpan<char> word)
        {
            if (word.IsEmpty || !(char.IsAsciiLetter(word[0]) || word[0] == '_')) return false;
            var token = word.ToString().ToUpperInvariant();
            return !SqlStopWords.Contains(token) && !SqlVerbs.Contains(token) && token is not ("ONLY" or "INTO");
        }

        static bool IsWord(char c) =>
            char.IsLetterOrDigit(c)
            || c is '_' or '$'
            || char.IsSurrogate(c)
            || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark;
    }

    private const string Component = @"(?:[A-Za-z_][A-Za-z0-9_]*|\[[A-Za-z_][A-Za-z0-9_]*\])";
    private const string MaskedComponent = @"(?:[A-Za-z_][A-Za-z0-9_]*|\[[A-Za-z_][A-Za-z0-9_]*\]|`[A-Za-z_][A-Za-z0-9_]*`|"" "")";
    private const string QualifiedTable = @"(?>(?:ONLY\s+)?)(?!ONLY\b)(" + Component + @"(?:\s*\.\s*" + Component + @")*)(?=\s|[,;()]|$)(?!\s*\.)";

    // A parenthesized suffix usually indicates a table-valued function. Accept
    // only a separate, complete, single SQL Server hint without WITH.
    // https://learn.microsoft.com/en-us/sql/t-sql/queries/hints-transact-sql-table
    private const string BareTableHint = "(?:NOLOCK|READUNCOMMITTED|UPDLOCK|REPEATABLEREAD|SERIALIZABLE|READCOMMITTED|"
        + "TABLOCK|TABLOCKX|PAGLOCK|ROWLOCK|NOWAIT|READPAST|XLOCK|SNAPSHOT|NOEXPAND)";
    private const string SelectTable = QualifiedTable
        + @"(?:(?!\s*\()|\s+\(\s*" + BareTableHint + @"\s*\)(?=\s|[,;]|$)(?!\s*[.()]))";

    private static IReadOnlyList<string> TableNames(string sql, string operation)
    {
        return Unique(TableNameCandidates(sql, operation).Select(CleanIdentifier));
    }

    private const string FromKeyword = @"(?<!\bIS\s+(?:NOT\s+)?DISTINCT\s+)\bFROM\b";

    // A MySQL hash comment may look like a PostgreSQL expression. Two
    // outer FROM clauses in one SELECT make either table attribution unsafe.
    private static bool HasAmbiguousHashSource(string sql)
    {
        // Only recognized infix operators keep a hash in the masked projection.
        if (!sql.Contains('#')) return false;
        const string tokens = @"\[[A-Za-z_][A-Za-z0-9_]*\]|[()]|\b(?:SELECT|JOIN)\b|" + FromKeyword;
        var depth = 0;
        var seenFrom = false;
        foreach (var match in Regex.EnumerateMatches(sql, tokens, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, RegexBudget.LoadTolerant))
        {
            var c = sql[match.Index];
            if (c == '(') depth++;
            else if (c == ')') depth = Math.Max(0, depth - 1);
            else if (depth == 0 && c != '[')
            {
                if (c is 'F' or 'f')
                {
                    if (seenFrom) return true;
                    seenFrom = true;
                }
                else if (c is 'J' or 'j')
                {
                    if (!seenFrom) return true;
                }
                else seenFrom = false;
            }
        }
        return false;
    }

    private static IReadOnlyList<string> TableNameCandidates(string sql, string operation)
    {
        var candidates = new List<string>();
        switch (operation)
        {
            case "SELECT":
                if (HasAmbiguousHashSource(sql)) return [];
                candidates.AddRange(TopLevelMatches(sql, FromKeyword + @"\s+" + SelectTable));
                candidates.AddRange(TopLevelMatches(sql, @"\bJOIN\s+" + SelectTable));
                break;
            case "INSERT":
                candidates.AddRange(Matches(sql, @"\bINSERT\s+INTO\s+" + QualifiedTable));
                break;
            case "UPDATE":
                candidates.AddRange(Matches(sql, @"\bUPDATE\s+" + QualifiedTable));
                break;
            case "DELETE":
                candidates.AddRange(Matches(sql, @"\bDELETE\s+FROM\s+" + QualifiedTable));
                break;
            case "CREATE":
                candidates.AddRange(Matches(sql, @"\bCREATE\s+(?:TEMP(?:ORARY)?\s+)?TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?([A-Za-z_][A-Za-z0-9_.$\[\]""`]*)"));
                break;
            case "DROP":
            case "TRUNCATE":
            case "ALTER":
                candidates.AddRange(Matches(sql, $@"\b{operation}\s+(?>(?:TABLE\s+)?(?:IF\s+EXISTS\s+)?(?:ONLY\s+)?)(?!ONLY\b)([A-Za-z_][A-Za-z0-9_.$\[\]""`]*)"));
                break;
        }

        // CALL/EXEC routine names are intentionally not table candidates in v1.
        return candidates;
    }

    private static IReadOnlyList<string> ColumnNames(string sql, string operation)
    {
        return operation switch
        {
            "SELECT" => SelectColumns(Between(sql, "SELECT", "FROM")),
            "INSERT" => SplitIdentifierList(MatchGroup(sql, @"\bINSERT\s+INTO\s+" + MaskedComponent + @"(?:\s*\.\s*" + MaskedComponent + @")*\s*\(([^)]*)\)")),
            "UPDATE" => Unique(SplitCsv(Between(sql, "SET", "WHERE")).Select(part => CleanIdentifier(part.Split('=', 2)[0]))),
            "CREATE" => CreateTableColumns(MatchGroup(sql, @"\bCREATE\s+(?:TEMP(?:ORARY)?\s+)?TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?[A-Za-z_][A-Za-z0-9_.$\[\]""`]*\s*\((.*)\)", RegexOptions.IgnoreCase | RegexOptions.Singleline)),
            _ => []
        };
    }

    private static IReadOnlyList<string> Matches(string sql, string pattern)
    {
        return Regex.Matches(sql, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexBudget.LoadTolerant)
            .Select(match => match.Groups[1].Value)
            .ToArray();
    }

    private static IReadOnlyList<string> TopLevelMatches(string sql, string pattern)
    {
        return Regex.Matches(sql, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexBudget.LoadTolerant)
            .Where(match => ParenthesisDepthBefore(sql, match.Index) == 0)
            .Select(match => match.Groups[1].Value)
            .ToArray();
    }

    private static int ParenthesisDepthBefore(string sql, int index)
    {
        var depth = 0;
        for (var offset = 0; offset < index && offset < sql.Length; offset++)
        {
            if (sql[offset] == '(')
            {
                depth++;
            }
            else if (sql[offset] == ')' && depth > 0)
            {
                depth--;
            }
        }

        return depth;
    }

    private static string MatchGroup(string sql, string pattern, RegexOptions options = RegexOptions.IgnoreCase)
    {
        var match = Regex.Match(sql, pattern, options | RegexOptions.CultureInvariant, RegexBudget.LoadTolerant);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static string Between(string sql, string start, string end)
    {
        var match = Regex.Match(sql, $@"\b{start}\b(.*?)(?:\b{end}\b|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, RegexBudget.LoadTolerant);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static IReadOnlyList<string> SelectColumns(string text)
    {
        var columns = new List<string>();
        foreach (var part in SplitCsv(text))
        {
            var cleaned = Regex.Replace(part.Trim(), @"\bAS\b\s+[A-Za-z_][A-Za-z0-9_]*$", string.Empty, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexBudget.LoadTolerant);
            var token = cleaned.Contains('.') ? cleaned[(cleaned.LastIndexOf('.') + 1)..].Trim() : cleaned.Trim();
            if (Regex.IsMatch(token, @"\s", RegexOptions.CultureInvariant, RegexBudget.LoadTolerant))
            {
                token = Regex.Split(token, @"\s+").Last();
            }

            var name = CleanIdentifier(token);
            if (!string.IsNullOrWhiteSpace(name)
                && name != "*"
                && !SqlStopWords.Contains(name.ToUpperInvariant())
                && Regex.IsMatch(name, @"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant, RegexBudget.LoadTolerant))
            {
                columns.Add(name);
            }
        }

        return Unique(columns);
    }

    private static IReadOnlyList<string> CreateTableColumns(string text)
    {
        var columns = new List<string>();
        foreach (var part in SplitCsv(text))
        {
            var trimmed = part.Trim();
            var first = trimmed.Length == 0 ? string.Empty : trimmed.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            var name = CleanIdentifier(first);
            if (!string.IsNullOrWhiteSpace(name)
                && !new[] { "CONSTRAINT", "PRIMARY", "FOREIGN", "UNIQUE", "CHECK", "KEY" }.Contains(name.ToUpperInvariant(), StringComparer.Ordinal))
            {
                columns.Add(name);
            }
        }

        return Unique(columns);
    }

    private static IReadOnlyList<string> SplitIdentifierList(string text)
    {
        return Unique(SplitCsv(text).Select(CleanIdentifier));
    }

    private static IReadOnlyList<string> SplitCsv(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            if (current == '(')
            {
                depth++;
            }
            else if (current == ')' && depth > 0)
            {
                depth--;
            }
            else if (current == ',' && depth == 0)
            {
                parts.Add(text[start..index].Trim());
                start = index + 1;
            }
        }

        var tail = text[start..].Trim();
        if (tail.Length > 0)
        {
            parts.Add(tail);
        }

        return parts;
    }

    private static string CleanIdentifier(string value)
    {
        value = value.Trim().Trim(',', ';').Trim('"', '`', '[', ']');
        if (value.Contains('.', StringComparison.Ordinal))
        {
            value = value[(value.LastIndexOf('.') + 1)..].Trim().Trim('"', '`', '[', ']');
        }

        if (value.Length == 0 || !Regex.IsMatch(value, @"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant, RegexBudget.LoadTolerant))
        {
            return string.Empty;
        }

        return value;
    }

    private static string CleanUnqualifiedIdentifier(string value)
    {
        value = value.Trim().Trim('"', '`', '[', ']');
        return value.Length > 0
            && Regex.IsMatch(value, @"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant, RegexBudget.LoadTolerant)
                ? value
                : string.Empty;
    }

    private static IReadOnlyList<string> Unique(IEnumerable<string> values)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value) && seen.Add(value))
            {
                result.Add(value);
            }
        }

        return result;
    }
}
