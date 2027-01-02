using System.Text.RegularExpressions;

namespace TraceMap.Core;

/// <summary>
/// Separates SQL statement recognition from database-engine attribution.
/// Recognizing a statement shape, even one distinctive to PostgreSQL, never proves
/// the engine. Only explicit checked-in evidence attributes a statement to
/// PostgreSQL: a scoped execution-context declaration, or a dump/snapshot format
/// control. Everything else stays engine-unknown.
/// </summary>
internal static partial class SqlEngineEvidence
{
    public const string PostgreSQL = "postgresql";
    public const string Unknown = "unknown";

    // Evidence layers, weakest to strongest.
    public const string UnknownEvidence = "unknown";
    public const string InferredDistinctiveSyntax = "inferred-distinctive-syntax";
    public const string Conflicting = "conflicting";
    public const string FormatControl = "format-control";
    public const string Declared = "declared";

    /// <summary>A scoped explicit engine declaration. <see cref="Valid"/> is false when the
    /// declaration layers contradict each other.</summary>
    internal sealed record ExplicitEngine(string EngineFamily, bool Valid);

    internal sealed record Assessment(
        string EngineFamily,
        string Evidence,
        IReadOnlyList<string> Markers,
        IReadOnlyList<string> ConflictMarkers)
    {
        /// <summary>Explicit evidence attributes this statement to PostgreSQL.</summary>
        public bool IsAttributed => EngineFamily == PostgreSQL
            && (Evidence == Declared || Evidence == FormatControl);

        /// <summary>A declaration names an engine the observed syntax rejects. A valid declaration
        /// of PostgreSQL wins over weaker hints but still needs review; a declared wildcard such as
        /// <c>unknown</c> names nothing and cannot conflict with any syntax.</summary>
        public bool DeclaredEngineNeedsReview => EngineFamily == PostgreSQL
            && Evidence == Declared
            && ConflictMarkers.Count > 0;
    }

    /// <summary>
    /// Resolves the engine of one statement. A valid explicit declaration wins over every
    /// weaker hint. Contradicting declarations leave the engine unknown and conflicting. Without a
    /// declaration, a file format control attributes the statement unless its own syntax conflicts
    /// with PostgreSQL; otherwise PostgreSQL-distinctive syntax is recorded as an inference and
    /// never as attribution.
    /// </summary>
    internal static Assessment Assess(ExplicitEngine? explicitEngine, string? fileFormat, IReadOnlyList<string> markers)
    {
        var conflicts = markers.Where(IsConflictMarker).ToArray();
        if (explicitEngine is { Valid: false })
        {
            return new Assessment(Unknown, Conflicting, markers, conflicts);
        }

        if (explicitEngine is { Valid: true })
        {
            return new Assessment(explicitEngine.EngineFamily, Declared, markers, conflicts);
        }

        if (fileFormat is not null)
        {
            return conflicts.Length == 0
                ? new Assessment(PostgreSQL, FormatControl, markers, conflicts)
                : new Assessment(Unknown, Conflicting, markers, conflicts);
        }

        if (conflicts.Length > 0)
        {
            return new Assessment(Unknown, markers.Any(IsPostgreSqlMarker) ? Conflicting : UnknownEvidence, markers, conflicts);
        }

        return markers.Any(IsPostgreSqlMarker)
            ? new Assessment(PostgreSQL, InferredDistinctiveSyntax, markers, conflicts)
            : new Assessment(Unknown, UnknownEvidence, markers, conflicts);
    }

    /// <summary>File-level engine state across the recognized statements of one file.</summary>
    internal static (string EngineFamily, string Evidence) Aggregate(IReadOnlyList<Assessment> assessments)
    {
        if (assessments.Count == 0) return (Unknown, UnknownEvidence);
        var engineFamily = assessments.All(assessment => assessment.EngineFamily == PostgreSQL) ? PostgreSQL : Unknown;
        var evidence = string.Join(',', assessments.Select(assessment => assessment.Evidence).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return (engineFamily, evidence);
    }

    /// <summary>
    /// Copies the engine evidence of a context, candidate or surface fact onto another fact, so
    /// every downstream projection keeps the declared-versus-inferred basis of its statement.
    /// </summary>
    internal static void CopyTo(SortedDictionary<string, string> properties, CodeFact? evidence)
    {
        properties["engineFamily"] = evidence?.Properties.GetValueOrDefault("engineFamily") ?? Unknown;
        properties["engineEvidence"] = evidence?.Properties.GetValueOrDefault("engineEvidence") ?? UnknownEvidence;
        if (evidence?.Properties.GetValueOrDefault("dialectMarkers") is { Length: > 0 } markers)
        {
            properties["dialectMarkers"] = markers;
        }
    }

    /// <summary>Explicit evidence attributes this fact's statement to PostgreSQL.</summary>
    internal static bool IsAttributedToPostgreSql(CodeFact? fact) =>
        fact is not null
        && fact.Properties.GetValueOrDefault("engineFamily") == PostgreSQL
        && fact.Properties.GetValueOrDefault("engineEvidence") is Declared or FormatControl;

    /// <summary>
    /// Categorical dialect markers observed in one statement. Structural text has comments,
    /// string literals, quoted identifiers and dollar-quoted bodies removed, so markers can only
    /// arise from SQL structure. Markers never name an engine; conflict markers are syntax that
    /// PostgreSQL rejects, and their absence proves nothing about the engine. A conflict marker
    /// never comes from an identifier alone: a type token counts only in a type position, a bracket
    /// is a delimited identifier only where an array subscript cannot stand, and a TOP clause, a
    /// table option or a PRAGMA call is anchored to the syntax that defines it.
    /// </summary>
    internal static IReadOnlyList<string> Markers(string structural, bool dollarQuoted, bool batchSeparator)
    {
        var markers = new SortedSet<string>(StringComparer.Ordinal);
        if (dollarQuoted) markers.Add("pg-dollar-quote");
        if (structural.Contains("::", StringComparison.Ordinal)) markers.Add("pg-cast-operator");
        if (structural.Contains('`')) markers.Add("backtick-identifier");
        if (batchSeparator) markers.Add("go-batch-separator");
        Add(markers, structural, PgEnumType(), "pg-enum-type");
        Add(markers, structural, PgExtension(), "pg-extension");
        Add(markers, structural, PgForeignData(), "pg-foreign-data");
        Add(markers, structural, PgReplication(), "pg-replication");
        Add(markers, structural, PgCron(), "pg-cron");
        Add(markers, structural, PgDblink(), "pg-dblink");
        Add(markers, structural, PgPlpgsql(), "pg-plpgsql");
        Add(markers, structural, PgIlike(), "pg-ilike");
        Add(markers, structural, BracketIdentifier(), "bracket-identifier", IsDelimitedIdentifier);
        Add(markers, structural, IdentityColumn(), "identity-column");
        Add(markers, structural, TopClause(), "top-clause");
        Add(markers, structural, TableHint(), "table-hint");
        Add(markers, structural, AutoIncrement(), "auto-increment", InAutoIncrementPosition);
        Add(markers, structural, EngineTableOption(), "engine-table-option");
        Add(markers, structural, WithoutRowid(), "without-rowid");
        Add(markers, structural, PragmaCall(), "pragma-call");
        Add(markers, structural, TSqlTypeToken(), "tsql-type-token", InTypePosition);
        Add(markers, structural, OracleTypeToken(), "oracle-type-token", InOracleTypePosition);
        return markers.ToArray();
    }

    /// <summary>
    /// A batch separator is a line that holds nothing but GO. It is tested on the masked text of a
    /// statement before whitespace is collapsed, where comments and literals are already removed
    /// and line breaks are kept, so a GO inside a comment or a literal is not a separator.
    /// </summary>
    internal static bool IsBatchSeparator(string maskedLinePreservingText) => GoBatchSeparator().IsMatch(maskedLinePreservingText);

    internal static bool IsPostgreSqlMarker(string marker) => marker.StartsWith("pg-", StringComparison.Ordinal);

    internal static bool IsConflictMarker(string marker) => !IsPostgreSqlMarker(marker);

    private static void Add(ISet<string> markers, string structural, Regex pattern, string marker, Func<Match, string, bool>? inPosition = null)
    {
        if (inPosition is null)
        {
            if (pattern.IsMatch(structural)) markers.Add(marker);
            return;
        }

        if (pattern.Matches(structural).Any(match => inPosition(match, structural))) markers.Add(marker);
    }

    // Words after which a token or a bracket is a name or an operand, never a type or a subscript.
    private static readonly HashSet<string> OperandIntroducingKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "SELECT", "FROM", "WHERE", "AND", "OR", "NOT", "ON", "USING", "JOIN", "INNER", "LEFT", "RIGHT", "FULL",
        "OUTER", "CROSS", "NATURAL", "SET", "BY", "WHEN", "THEN", "ELSE", "LIKE", "ILIKE", "IN", "IS", "EXISTS",
        "DISTINCT", "ALL", "ANY", "SOME", "BETWEEN", "INTO", "UPDATE", "DELETE", "INSERT", "TABLE", "UNION",
        "EXCEPT", "INTERSECT", "HAVING", "GROUP", "ORDER", "WINDOW", "OVER", "PARTITION", "LIMIT", "OFFSET",
        "RETURNING", "VALUES", "CASE", "DEFAULT", "REFERENCES", "CONSTRAINT", "PRIMARY", "UNIQUE", "CHECK",
        "FOREIGN", "COLLATE", "ADD", "COLUMN", "ALTER", "DROP", "CREATE", "INDEX", "VIEW", "RENAME", "TO",
        "OWNER", "SCHEMA", "DATABASE", "EXTENSION", "SERVER", "FUNCTION", "PROCEDURE", "SEQUENCE", "TRIGGER",
        "GRANT", "REVOKE", "DENY", "AS", "EXEC", "EXECUTE", "USE", "MERGE", "TYPE", "TRUNCATE", "PRINT",
        "WITH", "IF", "WHILE", "RETURN", "DECLARE", "OPTION", "APPLY", "PIVOT", "UNPIVOT", "BEGIN", "END",
        "GOTO", "WAITFOR", "FOR", "NULL", "ASC", "DESC", "FETCH", "OPEN", "BACKUP", "RESTORE",
        "DOMAIN", "AGGREGATE", "OPERATOR", "COLLATION", "POLICY", "RULE", "CAST", "LANGUAGE", "ROUTINE",
        "PUBLICATION", "SUBSCRIPTION", "MATERIALIZED", "UNLOGGED", "TEMP", "TEMPORARY", "REPLACE", "ONLY",
        "INHERITS", "TABLESPACE", "RETURNS"
    };

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> OperandIntroducingKeywordsLookup =
        OperandIntroducingKeywords.GetAlternateLookup<ReadOnlySpan<char>>();

    internal static bool IsOperandIntroducingKeyword(ReadOnlySpan<char> word) =>
        OperandIntroducingKeywordsLookup.Contains(word);

    /// <summary>
    /// A bracket is a delimited identifier unless something that can be subscripted ends right
    /// before it, whitespace allowed: a closing parenthesis or bracket, or a column or variable
    /// name, qualified or not. A word that introduces an operand, such as FROM, and a numeric
    /// literal cannot be subscripted, so <c>nums [idx]</c> and <c>t.nums [i]</c> are array
    /// subscripts while <c>SELECT TOP 10 [Id]</c> is a column. A bracketed alias that directly
    /// follows a closing parenthesis or bracket, <c>COUNT(*) [Total]</c>, is read as a subscript.
    /// </summary>
    private static bool IsDelimitedIdentifier(Match match, string structural)
    {
        var end = PrecedingTokenEnd(match.Index, structural);
        if (end < 0) return true;
        var previous = structural[end];
        if (previous is ')' or ']') return false;
        if (!IsIdentifierCharacter(previous)) return true;
        var word = PrecedingWord(end, structural);
        return word.All(char.IsDigit) || OperandIntroducingKeywords.Contains(word);
    }

    /// <summary>
    /// A type token counts only where a type can stand: directly inside <c>CONVERT(</c>, after
    /// the AS of a <c>CAST(</c> or <c>PARSE(</c> call, or before the first SELECT of a statement
    /// that declares structure (CREATE, ALTER, DECLARE), after a name, a variable, a bracketed or
    /// a masked quoted identifier, and ending where a type ends. A column called
    /// <c>rowversion</c>, an alias called <c>varchar2</c> and an object called <c>number</c> keep
    /// their valid PostgreSQL statements intact. A declaration that follows a subquery is not
    /// read as a type.
    /// </summary>
    private static bool InTypePosition(Match match, string structural)
    {
        var end = PrecedingTokenEnd(match.Index, structural);
        if (end < 0) return false;
        var previous = structural[end];
        if (previous == '(')
        {
            var call = PrecedingTokenEnd(end, structural);
            return call >= 0 && PrecedingWord(call, structural) is "CONVERT" or "TRY_CONVERT";
        }

        if (previous is ']' or '?') return DeclaresTypeBefore(structural, match.Index) && FollowsTypeEnd(match, structural);
        if (!IsIdentifierCharacter(previous)) return false;
        var word = PrecedingWord(end, structural);
        if (word == "AS")
        {
            // CAST(expression AS type) names a type with or without a size; a bare token after an
            // AS outside a cast call is an alias.
            return (FollowedByOpenParenthesis(match, structural) || InsideCastCall(end, structural))
                && FollowsTypeEnd(match, structural);
        }

        return DeclaresTypeBefore(structural, match.Index)
            && (word == "RETURNS" || !OperandIntroducingKeywords.Contains(word))
            && FollowsTypeEnd(match, structural);
    }

    private static bool InAutoIncrementPosition(Match match, string structural)
    {
        // A column option follows its type or another option, never the opening
        // parenthesis or comma introducing a column named auto_increment.
        var end = PrecedingTokenEnd(match.Index, structural);
        if (end < 0 || !DeclaresTypeBefore(structural, match.Index)) return false;
        if (match.Value.Equals("AUTOINCREMENT", StringComparison.OrdinalIgnoreCase))
            return SqlitePrimaryKeySuffix().IsMatch(structural.AsSpan(0, match.Index));
        if (structural[end] == ')') return true;
        if (!IsIdentifierCharacter(structural[end])) return false;
        var word = PrecedingWord(end, structural);
        return word == "NULL" || !OperandIntroducingKeywords.Contains(word);
    }

    /// <summary>
    /// Whether the AS keyword that ends at <paramref name="asEnd"/> belongs to a cast call, found
    /// by matching parentheses back to the call that encloses it. <c>CAST(x AS type)</c> and
    /// <c>TRY_CAST(f(a) AS type)</c> do; <c>(SELECT max(y) AS type)</c> does not.
    /// </summary>
    private static bool InsideCastCall(int asEnd, string structural)
    {
        var depth = 0;
        for (var index = asEnd - 1; index >= 0; index--)
        {
            if (structural[index] == ')')
            {
                depth++;
            }
            else if (structural[index] == '(' && depth-- == 0)
            {
                var call = PrecedingTokenEnd(index, structural);
                if (call < 0) return false;
                var name = PrecedingWord(call, structural);
                return name.EndsWith("CAST", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith("PARSE", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="index"/> is in the declaration part of a CREATE, ALTER or DECLARE
    /// statement. Past a query the statement ends in aliases, so a bare token after a column is a
    /// name whatever it is called: <c>CREATE VIEW v AS SELECT id nvarchar FROM t</c>.
    /// </summary>
    private static bool DeclaresTypeBefore(string structural, int index)
    {
        var lead = structural.AsSpan().TrimStart();
        var declares = lead.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase)
            || lead.StartsWith("ALTER", StringComparison.OrdinalIgnoreCase)
            || lead.StartsWith("DECLARE", StringComparison.OrdinalIgnoreCase);
        return declares && !SelectKeyword().IsMatch(structural.AsSpan(0, index));
    }

    // Words that may close a declaration after its type.
    private static readonly HashSet<string> TypeTrailingKeywords = new(StringComparer.Ordinal)
    {
        "NOT", "NULL", "DEFAULT", "PRIMARY", "UNIQUE", "REFERENCES", "CHECK", "CONSTRAINT", "IDENTITY",
        "COLLATE", "GENERATED", "SPARSE", "FILESTREAM", "OUTPUT", "READONLY", "WITH", "ENCRYPTED", "MASKED"
    };

    /// <summary>
    /// A type ends at a size, an initializer, a separator, the end of the declaration or a column
    /// option. A name is followed by the clause it belongs to, so <c>ONLY rowversion ADD</c> and
    /// <c>DOMAIN rowversion AS</c> are names.
    /// </summary>
    private static bool FollowsTypeEnd(Match match, string structural)
    {
        // The NUMBER( pattern consumes the parenthesis that opens its own size.
        var index = match.Index + match.Length;
        while (index > match.Index && (structural[index - 1] == '(' || char.IsWhiteSpace(structural[index - 1]))) index--;
        while (index < structural.Length && char.IsWhiteSpace(structural[index])) index++;
        if (index >= structural.Length || structural[index] is '(' or ',' or ')' or '=') return true;
        var end = index;
        while (end + 1 < structural.Length && IsIdentifierCharacter(structural[end + 1])) end++;
        return TypeTrailingKeywords.Contains(structural[index..(end + 1)].ToUpperInvariant());
    }

    private static bool InOracleTypePosition(Match match, string structural)
    {
        if (InTypePosition(match, structural)) return true;
        // SYSDATE is a value as well as a type in Oracle: a column default may name it bare. A
        // called function of that name is not the value.
        return match.Value.StartsWith("SYSDATE", StringComparison.OrdinalIgnoreCase)
            && PrecedingTokenEnd(match.Index, structural) is var end
            && end >= 0
            && PrecedingWord(end, structural) == "DEFAULT"
            && !FollowedByOpenParenthesis(match, structural)
            && FollowsTypeEnd(match, structural);
    }

    private static bool IsIdentifierCharacter(char value) =>
        char.IsLetterOrDigit(value) || value is '_' or '$' or '@' or '#';

    /// <summary>Index of the last non-whitespace character before <paramref name="start"/>, or -1.</summary>
    private static int PrecedingTokenEnd(int start, string structural)
    {
        var index = start - 1;
        while (index >= 0 && char.IsWhiteSpace(structural[index])) index--;
        return index;
    }

    /// <summary>The uppercased identifier that ends at <paramref name="end"/> (inclusive).</summary>
    private static string PrecedingWord(int end, string structural)
    {
        var start = end;
        while (start > 0 && IsIdentifierCharacter(structural[start - 1])) start--;
        return structural[start..(end + 1)].ToUpperInvariant();
    }

    private static bool FollowedByOpenParenthesis(Match match, string structural)
    {
        var index = match.Index + match.Length;
        while (index < structural.Length && char.IsWhiteSpace(structural[index])) index++;
        return index < structural.Length && structural[index] == '(';
    }

    [GeneratedRegex(@"\bAS\s+ENUM\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgEnumType();
    [GeneratedRegex(@"\b(?:CREATE|ALTER|DROP)\s+EXTENSION\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgExtension();
    [GeneratedRegex(@"\bFOREIGN\s+DATA\s+WRAPPER\b|\bFOREIGN\s+SERVER\b|\bCREATE\s+USER\s+MAPPING\b|\bIMPORT\s+FOREIGN\s+SCHEMA\b|\bCREATE\s+FOREIGN\s+TABLE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgForeignData();
    [GeneratedRegex(@"\b(?:CREATE|ALTER|DROP)\s+(?:PUBLICATION|SUBSCRIPTION)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgReplication();
    [GeneratedRegex(@"\bcron\.(?:schedule|schedule_in_database|unschedule)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgCron();
    [GeneratedRegex(@"\bdblink(?:_exec)?\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgDblink();
    [GeneratedRegex(@"\bLANGUAGE\s+plpgsql\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgPlpgsql();
    [GeneratedRegex(@"\bILIKE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgIlike();
    // Whether a bracket is a delimited identifier or an array subscript is decided by what
    // precedes it; numeric or empty contents are never identifier names.
    [GeneratedRegex(@"\[[A-Za-z_#@~][^\[\]]*\]", RegexOptions.CultureInvariant)] private static partial Regex BracketIdentifier();
    // SQL-standard GENERATED ... AS IDENTITY also precedes IDENTITY with a parenthesis;
    // only the bare seed/increment form is the column property PostgreSQL rejects.
    [GeneratedRegex(@"(?<!\bAS\s+)\bIDENTITY\s*\(\s*\d+\s*,\s*\d+\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex IdentityColumn();
    // T-SQL TOP is followed, with or without whitespace, by a count, a variable or a
    // parenthesized expression; top alone is an ordinary name.
    [GeneratedRegex(@"\b(?:SELECT|UPDATE|DELETE)\s+(?:(?:ALL|DISTINCT)\s+)?TOP\b\s*(?:\d+|\(|@)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TopClause();
    [GeneratedRegex(@"\bWITH\s*\(\s*(?:NOLOCK|READUNCOMMITTED|UPDLOCK|REPEATABLEREAD|SERIALIZABLE|READCOMMITTED|TABLOCKX|TABLOCK|PAGLOCK|ROWLOCK|NOWAIT|READPAST|XLOCK|SNAPSHOT|NOEXPAND|HOLDLOCK)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TableHint();
    [GeneratedRegex(@"^[ \t]*GO[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)] private static partial Regex GoBatchSeparator();
    [GeneratedRegex(@"\bAUTO_INCREMENT\b|\bAUTOINCREMENT\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AutoIncrement();
    // A MySQL table option follows the closing parenthesis of a table element list or the table
    // name of an ALTER TABLE; a column named engine does not.
    [GeneratedRegex(@"(?:\)|\bTABLE\s+[^\s()]+?)\s*ENGINE\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex EngineTableOption();
    [GeneratedRegex(@"\bWITHOUT\s+ROWID\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex WithoutRowid();
    // A PRAGMA statement starts with the keyword; a column named pragma does not.
    [GeneratedRegex(@"^\s*PRAGMA\b|\bpragma_\w+\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PragmaCall();
    // Type tokens PostgreSQL does not accept, in a type position only. Common tokens such as
    // int, varchar, text, timestamp or bigint are deliberately absent: they assume no vendor.
    [GeneratedRegex(@"\bPRIMARY\s+KEY(?:\s+ASC)?(?:\s+ON\s+CONFLICT\s+(?:ROLLBACK|ABORT|FAIL|IGNORE|REPLACE))?\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SqlitePrimaryKeySuffix();
    // NCHAR is also a PostgreSQL character type, not exclusive T-SQL evidence.
    [GeneratedRegex(@"\b(?:NVARCHAR|NTEXT|DATETIME2|DATETIMEOFFSET|SMALLDATETIME|UNIQUEIDENTIFIER|ROWVERSION|SQL_VARIANT)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TSqlTypeToken();
    [GeneratedRegex(@"\b(?:VARCHAR2|NVARCHAR2)\b|\bNUMBER\s*\(|\bSYSDATE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex OracleTypeToken();
    [GeneratedRegex(@"\bSELECT\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SelectKeyword();
}
