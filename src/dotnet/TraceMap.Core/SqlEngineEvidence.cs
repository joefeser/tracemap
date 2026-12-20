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
    /// declaration layers contradict each other or several directives claim one statement.</summary>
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

        /// <summary>A valid declaration wins over weaker hints but still needs review.</summary>
        public bool DeclaredEngineNeedsReview => Evidence == Declared && ConflictMarkers.Count > 0;
    }

    /// <summary>
    /// Resolves the engine of one statement. A valid explicit declaration wins over every
    /// weaker hint. Without one, a file format control attributes the statement unless its own
    /// syntax conflicts with PostgreSQL; otherwise PostgreSQL-distinctive syntax is recorded as an
    /// inference and never as attribution.
    /// </summary>
    internal static Assessment Assess(ExplicitEngine? explicitEngine, string? fileFormat, IReadOnlyList<string> markers)
    {
        var conflicts = markers.Where(IsConflictMarker).ToArray();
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
    /// PostgreSQL rejects, and their absence proves nothing about the engine.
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
        Add(markers, structural, BracketIdentifier(), "bracket-identifier");
        Add(markers, structural, IdentityColumn(), "identity-column");
        Add(markers, structural, TopClause(), "top-clause");
        Add(markers, structural, TableHint(), "table-hint");
        Add(markers, structural, AutoIncrement(), "auto-increment");
        Add(markers, structural, EngineTableOption(), "engine-table-option");
        Add(markers, structural, WithoutRowid(), "without-rowid");
        Add(markers, structural, PragmaCall(), "pragma-call");
        Add(markers, structural, TSqlTypeToken(), "tsql-type-token");
        Add(markers, structural, OracleTypeToken(), "oracle-type-token");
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

    private static void Add(ISet<string> markers, string structural, Regex pattern, string marker)
    {
        if (pattern.IsMatch(structural)) markers.Add(marker);
    }

    [GeneratedRegex(@"\bAS\s+ENUM\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgEnumType();
    [GeneratedRegex(@"\b(?:CREATE|ALTER|DROP)\s+EXTENSION\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgExtension();
    [GeneratedRegex(@"\bFOREIGN\s+DATA\s+WRAPPER\b|\bFOREIGN\s+SERVER\b|\bCREATE\s+USER\s+MAPPING\b|\bIMPORT\s+FOREIGN\s+SCHEMA\b|\bCREATE\s+FOREIGN\s+TABLE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgForeignData();
    [GeneratedRegex(@"\b(?:CREATE|ALTER|DROP)\s+(?:PUBLICATION|SUBSCRIPTION)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgReplication();
    [GeneratedRegex(@"\bcron\.(?:schedule|schedule_in_database|unschedule)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgCron();
    [GeneratedRegex(@"\bdblink(?:_exec)?\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgDblink();
    [GeneratedRegex(@"\bLANGUAGE\s+plpgsql\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgPlpgsql();
    [GeneratedRegex(@"\bILIKE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PgIlike();
    // A bracket that directly follows an identifier, ")" or "]" is an array subscript,
    // not a delimited identifier; numeric or empty contents are never identifier names.
    [GeneratedRegex(@"(?<![\w$@\])\]])\[[A-Za-z_#@~][^\[\]]*\]", RegexOptions.CultureInvariant)] private static partial Regex BracketIdentifier();
    // SQL-standard GENERATED ... AS IDENTITY also precedes IDENTITY with a parenthesis;
    // only the bare seed/increment form is the column property PostgreSQL rejects.
    [GeneratedRegex(@"(?<!\bAS\s+)\bIDENTITY\s*\(\s*\d+\s*,\s*\d+\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex IdentityColumn();
    [GeneratedRegex(@"\b(?:SELECT|UPDATE|DELETE)\s+(?:(?:ALL|DISTINCT)\s+)?TOP\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TopClause();
    [GeneratedRegex(@"\bWITH\s*\(\s*(?:NOLOCK|READUNCOMMITTED|UPDLOCK|REPEATABLEREAD|SERIALIZABLE|READCOMMITTED|TABLOCKX|TABLOCK|PAGLOCK|ROWLOCK|NOWAIT|READPAST|XLOCK|SNAPSHOT|NOEXPAND|HOLDLOCK)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TableHint();
    [GeneratedRegex(@"^[ \t]*GO[ \t]*\r?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)] private static partial Regex GoBatchSeparator();
    [GeneratedRegex(@"\bAUTO_INCREMENT\b|\bAUTOINCREMENT\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AutoIncrement();
    [GeneratedRegex(@"\bENGINE\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex EngineTableOption();
    [GeneratedRegex(@"\bWITHOUT\s+ROWID\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex WithoutRowid();
    [GeneratedRegex(@"\bPRAGMA\b|\bpragma_\w+\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex PragmaCall();
    // Type tokens PostgreSQL does not accept. Common tokens such as int, varchar, text,
    // timestamp or bigint are deliberately absent: they assume no vendor.
    [GeneratedRegex(@"\b(?:NVARCHAR|NCHAR|NTEXT|DATETIME2|DATETIMEOFFSET|SMALLDATETIME|UNIQUEIDENTIFIER|ROWVERSION|SQL_VARIANT)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex TSqlTypeToken();
    [GeneratedRegex(@"\b(?:VARCHAR2|NVARCHAR2)\b|\bNUMBER\s*\(|\bSYSDATE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex OracleTypeToken();
}
