using System.Text.RegularExpressions;

namespace TraceMap.Core;

public static partial class PostgresSchemaMigrationExtractor
{
    private const string Limitation = "Bounded static PostgreSQL DDL evidence only; dialect validity, execution order, applied migrations, live schema, data, permissions, compatibility, rollback, and production state are not proven.";
    private const string NeutralLimitation = "Bounded static DDL evidence with no explicit database-engine evidence; recognizing SQL syntax does not establish the engine, dialect validity, execution order, applied migrations, live schema, data, permissions, compatibility, rollback, or production state.";

    // Recognizing the bounded grammar never proves the engine. The same projection is emitted
    // through the PostgreSQL surface only when a scoped declaration or a dump/snapshot format
    // control attributes the statement; otherwise it stays engine-unknown under neutral types.
    private readonly record struct Projection(
        string RuleId,
        string GapRuleId,
        string OperationFactType,
        string TableFactType,
        string ColumnFactType,
        string ConstraintFactType,
        string IndexFactType,
        string EnumFactType,
        string RoutineFactType,
        string FileFactType,
        string Limitation)
    {
        public static readonly Projection PostgreSQL = new(
            RuleIds.DatabasePostgresSchemaMigration,
            RuleIds.DatabasePostgresSchemaMigrationGap,
            FactTypes.PostgresMigrationOperation,
            FactTypes.PostgresSchemaTableDeclared,
            FactTypes.PostgresSchemaColumnDeclared,
            FactTypes.PostgresSchemaConstraintDeclared,
            FactTypes.PostgresSchemaIndexDeclared,
            FactTypes.PostgresSchemaEnumDeclared,
            FactTypes.PostgresSchemaRoutineDeclared,
            FactTypes.PostgresMigrationFileDeclared,
            PostgresSchemaMigrationExtractor.Limitation);

        public static readonly Projection Neutral = new(
            RuleIds.DatabaseSqlSchemaMigration,
            RuleIds.DatabaseSqlSchemaMigrationGap,
            FactTypes.SqlMigrationOperation,
            FactTypes.SqlSchemaTableDeclared,
            FactTypes.SqlSchemaColumnDeclared,
            FactTypes.SqlSchemaConstraintDeclared,
            FactTypes.SqlSchemaIndexDeclared,
            FactTypes.SqlSchemaEnumDeclared,
            FactTypes.SqlSchemaRoutineDeclared,
            FactTypes.SqlMigrationFileDeclared,
            NeutralLimitation);
    }

    public static IReadOnlyList<CodeFact> Extract(string repoPath, ScanManifest manifest, IEnumerable<FileInventoryItem> inventory)
    {
        var facts = new List<CodeFact>();
        foreach (var file in inventory.Where(item => item.Kind == "Sql").OrderBy(item => item.RelativePath, StringComparer.Ordinal))
        {
            string text;
            try { text = File.ReadAllText(Path.Combine(repoPath, file.RelativePath)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                facts.Add(Gap(manifest, Projection.Neutral.GapRuleId, file.RelativePath, 1, 1, 0, "SqlFileUnavailable"));
                continue;
            }
            var snapshotFormat = FileFormat(text);
            if (snapshotFormat is null && !MightContainSupportedFamily(text)) continue;

            IReadOnlyDictionary<int, SqlEngineEvidence.ExplicitEngine>? explicitEngines = null;
            var fileFacts = new List<CodeFact>();
            var recognizedStatementHashes = new List<string>();
            var recognizedEngines = new List<SqlEngineEvidence.Assessment>();
            var unsupportedSnapshotDdlFamilies = new List<string>();
            foreach (var statement in SqlExecutionContextExtractor.SplitStatements(text))
            {
                var structural = statement.StructuralText;
                if (!StartsSupportedFamily(structural))
                {
                    if (snapshotFormat is not null && TryUnsupportedSnapshotDdlFamily(structural, out var unsupportedFamily))
                        unsupportedSnapshotDdlFamilies.Add(unsupportedFamily);
                    continue;
                }
                var statementHash = FactFactory.Hash(structural, 32);
                // Engine evidence precedes recognition: a declaration cannot rescue a failed
                // parse, and a recognized statement without evidence is not PostgreSQL.
                explicitEngines ??= SqlExecutionContextExtractor.ResolveExplicitEngines(repoPath, file.RelativePath, text, manifest);
                explicitEngines.TryGetValue(statement.Ordinal, out var explicitEngine);
                var engine = SqlEngineEvidence.Assess(
                    explicitEngine,
                    snapshotFormat,
                    SqlEngineEvidence.Markers(structural, statement.DollarQuoted, statement.BatchSeparator));
                var projection = engine.IsAttributed ? Projection.PostgreSQL : Projection.Neutral;
                if (!statement.LexicallyComplete || !HasBalancedParentheses(structural))
                {
                    fileFacts.Add(Gap(manifest, projection.GapRuleId, file.RelativePath, statement.StartLine, statement.EndLine, statement.Ordinal, "IncompleteDdlStatement", statementHash, engine));
                    AddUnsupportedSnapshotDdlFamily(snapshotFormat, structural, unsupportedSnapshotDdlFamilies);
                    continue;
                }

                // PostgreSQL evidence and syntax PostgreSQL rejects disagree; keep the
                // disagreement visible instead of letting either side pass silently. A declared
                // wildcard engine names nothing, so it cannot disagree with any syntax.
                if (engine.ConflictMarkers.Count > 0
                    && (engine.DeclaredEngineNeedsReview || engine.Evidence == SqlEngineEvidence.Conflicting))
                {
                    fileFacts.Add(Gap(manifest, projection.GapRuleId, file.RelativePath, statement.StartLine, statement.EndLine, statement.Ordinal, "EngineSyntaxConflict", statementHash, engine));
                }

                // StructuralText already masks quoted identifiers and literals.
                // Keep original statement hashes and spans, fold only the parser input.
                // Mask non-ASCII code units in place so an unsupported column
                // neither hides adjacent declarations nor folds into an ASCII name.
                structural = string.Create(structural.Length, structural, static (output, input) =>
                {
                    for (var i = 0; i < input.Length; i++)
                        output[i] = char.IsAscii(input[i]) ? char.ToLowerInvariant(input[i]) : '?';
                });

                if (TryCreateTable(structural, out var schema, out var table, out var columns, out var constraints, out var hasUnsupportedClauses, out var clauseKinds))
                {
                    fileFacts.Add(Surface(manifest, projection, projection.OperationFactType, file.RelativePath, statement, schema, table, null, "create-table", "migration-operation", engine));
                    fileFacts.Add(Surface(manifest, projection, projection.TableFactType, file.RelativePath, statement, schema, table, null, "create-table", "table", engine));
                    foreach (var declaredColumn in columns)
                        fileFacts.Add(Surface(manifest, projection, projection.ColumnFactType, file.RelativePath, statement, schema, table, declaredColumn, "create-table", "column", engine));
                    foreach (var tableConstraint in constraints)
                        fileFacts.Add(ConstraintSurface(manifest, projection, projection.ConstraintFactType, file.RelativePath, statement, schema, table, tableConstraint, "create-table-constraint", "constraint", engine));
                    if (hasUnsupportedClauses || clauseKinds.Count > 0)
                        fileFacts.Add(Gap(manifest, projection.GapRuleId, file.RelativePath, statement.StartLine, statement.EndLine, statement.Ordinal, "CreateTableClauseUnsupported", statementHash, engine, clauseKinds));
                    else if (columns.Count == 0)
                        fileFacts.Add(Gap(manifest, projection.GapRuleId, file.RelativePath, statement.StartLine, statement.EndLine, statement.Ordinal, "CreateTableColumnsUnavailable", statementHash, engine));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                if (AlterTablePrefix().IsMatch(structural) && HasTopLevelComma(structural))
                {
                    fileFacts.Add(Gap(manifest, projection.GapRuleId, file.RelativePath, statement.StartLine, statement.EndLine, statement.Ordinal, "AlterTableMultipleSubcommandsUnsupported", statementHash, engine));
                    AddUnsupportedSnapshotDdlFamily(snapshotFormat, structural, unsupportedSnapshotDdlFamilies);
                    continue;
                }

                if (TryAlterAddColumn(structural, out schema, out table, out var column))
                {
                    fileFacts.Add(Surface(manifest, projection, projection.OperationFactType, file.RelativePath, statement, schema, table, column, "add-column", "migration-operation", engine));
                    fileFacts.Add(Surface(manifest, projection, projection.ColumnFactType, file.RelativePath, statement, schema, table, column, "add-column", "column", engine));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                if (TryAlterAddConstraint(structural, out schema, out table, out var alterConstraint))
                {
                    fileFacts.Add(ConstraintSurface(manifest, projection, projection.OperationFactType, file.RelativePath, statement, schema, table, alterConstraint, "add-constraint", "migration-operation", engine));
                    fileFacts.Add(ConstraintSurface(manifest, projection, projection.ConstraintFactType, file.RelativePath, statement, schema, table, alterConstraint, "add-constraint", "constraint", engine));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                if (TryAlterDropColumn(structural, out schema, out table, out column, out var dropBehavior))
                {
                    fileFacts.Add(ChangeSurface(manifest, projection, file.RelativePath, statement, schema, table, column, null, "drop-column", engine, dropBehavior));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                if (TryAlterRenameColumn(structural, out schema, out table, out column, out var newColumn))
                {
                    fileFacts.Add(ChangeSurface(manifest, projection, file.RelativePath, statement, schema, table, column, newColumn, "rename-column", engine));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                if (TryAlterRenameTable(structural, out schema, out table, out var newTable))
                {
                    fileFacts.Add(ChangeSurface(manifest, projection, file.RelativePath, statement, schema, table, null, newTable, "rename-table", engine));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                if (TryDropTable(structural, out schema, out table, out dropBehavior))
                {
                    fileFacts.Add(ChangeSurface(manifest, projection, file.RelativePath, statement, schema, table, null, null, "drop-table", engine, dropBehavior));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                if (TryCreateIndex(structural, out schema, out table, out var index))
                {
                    fileFacts.Add(IndexSurface(manifest, projection, projection.OperationFactType, file.RelativePath, statement, schema, table, index, "migration-operation", engine));
                    fileFacts.Add(IndexSurface(manifest, projection, projection.IndexFactType, file.RelativePath, statement, schema, table, index, "index", engine));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                if (TryCreateEnum(structural, out schema, out var enumName))
                {
                    fileFacts.Add(EnumSurface(manifest, projection, projection.OperationFactType, file.RelativePath, statement, schema, enumName, "migration-operation", engine));
                    fileFacts.Add(EnumSurface(manifest, projection, projection.EnumFactType, file.RelativePath, statement, schema, enumName, "enum", engine));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                if (CreateRoutinePrefix().IsMatch(structural) && !HasCompleteRoutineBody(structural))
                {
                    fileFacts.Add(Gap(manifest, projection.GapRuleId, file.RelativePath, statement.StartLine, statement.EndLine, statement.Ordinal, "IncompleteDdlStatement", statementHash, engine));
                    AddUnsupportedSnapshotDdlFamily(snapshotFormat, structural, unsupportedSnapshotDdlFamilies);
                    continue;
                }

                if (TryCreateRoutine(structural, out schema, out var routineName, out var routineKind))
                {
                    fileFacts.Add(RoutineSurface(manifest, projection, projection.OperationFactType, file.RelativePath, statement, schema, routineName, routineKind, "migration-operation", engine));
                    fileFacts.Add(RoutineSurface(manifest, projection, projection.RoutineFactType, file.RelativePath, statement, schema, routineName, routineKind, "routine", engine));
                    Recognized(recognizedStatementHashes, recognizedEngines, statementHash, engine);
                    continue;
                }

                fileFacts.Add(Gap(manifest, projection.GapRuleId, file.RelativePath, statement.StartLine, statement.EndLine, statement.Ordinal, "UnsupportedSchemaDdlShape", statementHash, engine));
                AddUnsupportedSnapshotDdlFamily(snapshotFormat, structural, unsupportedSnapshotDdlFamilies);
            }

            if (snapshotFormat is not null)
            {
                var classification = recognizedStatementHashes.Count == 0
                    ? "SnapshotRecognizedDdlUnavailable"
                    : unsupportedSnapshotDdlFamilies.Count > 0
                        ? "SnapshotDdlCoverageReduced"
                        : null;
                if (classification is not null)
                    fileFacts.Add(SnapshotGap(
                        manifest,
                        file.RelativePath,
                        CountLines(text),
                        classification,
                        unsupportedSnapshotDdlFamilies));
            }

            if (recognizedStatementHashes.Count > 0)
            {
                // The file is a PostgreSQL migration file only when every recognized
                // statement is attributed; one engine-unknown statement keeps it neutral.
                var (engineFamily, engineEvidence) = SqlEngineEvidence.Aggregate(recognizedEngines);
                var fileProjection = recognizedEngines.All(item => item.IsAttributed)
                    ? Projection.PostgreSQL
                    : Projection.Neutral;
                facts.Add(FactFactory.Create(manifest, fileProjection.FileFactType, fileProjection.RuleId,
                    EvidenceTiers.Tier2Structural,
                    new EvidenceSpan(file.RelativePath, 1, CountLines(text), FactFactory.Hash(string.Join(";", recognizedStatementHashes), 32), nameof(PostgresSchemaMigrationExtractor), ScannerVersions.PostgresSchemaMigrationExtractor),
                    targetSymbol: Path.GetFileName(file.RelativePath),
                    properties: WithEngine(
                        Properties(("objectKind", "migration-file"), ("coverageLabel", "bounded-static-evidence"), ("limitations", fileProjection.Limitation)),
                        engineFamily,
                        engineEvidence,
                        [])));
            }
            if (snapshotFormat is not null)
                facts.Add(SnapshotSurface(
                    manifest,
                    file.RelativePath,
                    CountLines(text),
                    snapshotFormat,
                    recognizedStatementHashes,
                    unsupportedSnapshotDdlFamilies,
                    fileFacts.Any(fact => fact.RuleId == RuleIds.DatabasePostgresSchemaMigrationGap
                        || fact.RuleId == RuleIds.DatabaseSqlSchemaMigrationGap)));
            facts.AddRange(fileFacts);
        }
        return facts;

        static void Recognized(ICollection<string> hashes, ICollection<SqlEngineEvidence.Assessment> engines, string statementHash, SqlEngineEvidence.Assessment engine)
        {
            hashes.Add(statementHash);
            engines.Add(engine);
        }
    }

    /// <summary>A dump or snapshot format control. It is file-level PostgreSQL format evidence,
    /// so a filename such as <c>schema.sql</c> is not enough.</summary>
    internal static string? FileFormat(string text)
    {
        var traceMapDirectiveObserved = false;
        foreach (var (_, comment) in SqlExecutionContextExtractor.EnumerateActiveLineComments(text))
        {
            if (comment.Trim().Equals("-- PostgreSQL database dump", StringComparison.OrdinalIgnoreCase))
                return "pg-dump";
            if (SnapshotDirective().IsMatch(comment))
                traceMapDirectiveObserved = true;
        }
        return traceMapDirectiveObserved ? "tracemap-directive-v1" : null;
    }

    private static bool TryUnsupportedSnapshotDdlFamily(string sql, out string family)
    {
        family = string.Empty;
        var match = SnapshotDdlPrefix().Match(sql);
        if (!match.Success) return false;
        var verb = match.Groups["verb"].Value.ToLowerInvariant();
        var subject = match.Groups["subject"].Success
            ? match.Groups["subject"].Value.ToLowerInvariant().Replace(' ', '-')
            : "other";
        family = $"{verb}-{subject}";
        return true;
    }

    private static void AddUnsupportedSnapshotDdlFamily(string? snapshotFormat, string sql, ICollection<string> families)
    {
        if (snapshotFormat is not null && TryUnsupportedSnapshotDdlFamily(sql, out var family))
            families.Add(family);
    }

    private static bool StartsSupportedFamily(string sql) =>
        CreateTablePrefix().IsMatch(sql)
        || AlterTablePrefix().IsMatch(sql)
        || DropTablePrefix().IsMatch(sql)
        || UnsupportedDestructiveDdlPrefix().IsMatch(sql)
        || CreateIndexPrefix().IsMatch(sql)
        || CreateEnumPrefix().IsMatch(sql)
        || CreateRoutinePrefix().IsMatch(sql);

    private static bool MightContainSupportedFamily(string sql) =>
        (sql.Contains("TABLE", StringComparison.OrdinalIgnoreCase)
            && (sql.Contains("CREATE", StringComparison.OrdinalIgnoreCase)
                || sql.Contains("ALTER", StringComparison.OrdinalIgnoreCase)
                || sql.Contains("DROP", StringComparison.OrdinalIgnoreCase)))
        || (sql.Contains("CREATE", StringComparison.OrdinalIgnoreCase)
            && (sql.Contains("INDEX", StringComparison.OrdinalIgnoreCase)
                || sql.Contains("TYPE", StringComparison.OrdinalIgnoreCase)
                || sql.Contains("FUNCTION", StringComparison.OrdinalIgnoreCase)
                || sql.Contains("PROCEDURE", StringComparison.OrdinalIgnoreCase)))
        || sql.Contains("DROP", StringComparison.OrdinalIgnoreCase)
        || sql.Contains("TRUNCATE", StringComparison.OrdinalIgnoreCase);

    private static bool TryCreateTable(
        string sql,
        out string schema,
        out string table,
        out IReadOnlyList<string> columns,
        out IReadOnlyList<ConstraintProjection> constraints,
        out bool hasUnsupportedClauses,
        out SortedSet<string> clauseKinds)
    {
        schema = table = string.Empty;
        columns = [];
        constraints = [];
        hasUnsupportedClauses = false;
        clauseKinds = new(StringComparer.Ordinal);
        var match = CreateTable().Match(sql);
        if (!match.Success) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        table = match.Groups["table"].Value;
        var declaredColumns = new List<string>();
        var declaredConstraints = new List<ConstraintProjection>();
        var seenColumns = new HashSet<string>(StringComparer.Ordinal);
        var seenConstraints = new HashSet<string>(StringComparer.Ordinal);
        // A greedy final ')' can swallow option lists and invent columns from their commas.
        var close = ClosingParenthesis(sql, match.Length);
        if (close < 0 || !ReadTableOptions(sql, close + 1, clauseKinds)) return false;
        foreach (var part in SplitTopLevel(sql[match.Length..close], includeArrays: true))
        {
            var trimmed = part.Trim();
            var candidate = trimmed.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
            if (SafeIdentifier().IsMatch(candidate) && !ConstraintPrefixes.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            {
                if (seenColumns.Add(candidate)) declaredColumns.Add(candidate);
                var definition = trimmed[candidate.Length..];
                ReadColumnAttributes(definition, clauseKinds);
                if (InlineConstraintSignal().IsMatch(definition))
                    hasUnsupportedClauses = true;
            }
            else if (TryNamedConstraint(trimmed, out var constraint))
            {
                if (seenConstraints.Add(constraint.Name))
                    declaredConstraints.Add(constraint);
                else
                    hasUnsupportedClauses = true;
            }
            else
            {
                hasUnsupportedClauses = true;
            }
        }
        columns = declaredColumns;
        constraints = declaredConstraints;
        return true;
    }

    // The shared lexer has already masked comments, quoted identifiers and literals.
    private static int ClosingParenthesis(string text, int afterOpen)
    {
        var depth = 1;
        for (var i = afterOpen; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')' && --depth == 0) return i;
        }
        return -1;
    }

    private static bool ReadTableOptions(string sql, int start, SortedSet<string> kinds)
    {
        while (start < sql.Length)
        {
            while (start < sql.Length && char.IsWhiteSpace(sql[start])) start++;
            if (start == sql.Length || (sql[start] == ';' && sql.AsSpan(start + 1).Trim().IsEmpty)) break;
            var option = TableOption().Match(sql, start);
            if (!option.Success) return false;
            var close = ClosingParenthesis(sql, start + option.Length);
            if (close < 0) return false;
            kinds.Add(option.Groups["partition"].Success ? "partition-by"
                : option.Groups["inherits"].Success ? "inherits" : "with-options");
            start = close + 1;
        }
        return true;
    }

    private static void ReadColumnAttributes(string definition, SortedSet<string> kinds)
    {
        // Inspect top-level tokens only. Never copy a value or classify words in expressions.
        var previous = "";
        var inReference = false;
        var arrayDepth = 0;
        var hasType = false;
        for (var i = 0; i < definition.Length;)
        {
            if (char.IsWhiteSpace(definition[i])) { i++; continue; }
            if (definition[i] == '[') { arrayDepth++; i++; continue; }
            if (definition[i] == ']' && arrayDepth > 0) { arrayDepth--; i++; continue; }
            if (arrayDepth > 0) { i++; continue; }
            if (definition[i] == '(')
            {
                var close = ClosingParenthesis(definition, i + 1);
                if (close < 0) return;
                // Shorthand computed columns omit GENERATED and can omit the type
                // and storage modifier too. Nested CAST(... AS ...) is skipped as a unit.
                if (previous == "as") kinds.Add("generated-column");
                i = close + 1;
                previous = "";
                continue;
            }
            var start = i++;
            if (char.IsAsciiLetterOrDigit(definition[start]) || definition[start] is '_' or '$')
                while (i < definition.Length && (char.IsAsciiLetterOrDigit(definition[i]) || definition[i] is '_' or '$')) i++;
            var token = definition[start..i];
            // A type or qualified name can itself be spelled like a clause.
            if (hasType && previous != ".")
            {
                switch (token)
                {
                    case "references": inReference = true; break;
                    case "generated": kinds.Add("generated-column"); break;
                    case "default" when previous is not ("by" or "set"): kinds.Add("column-default"); break;
                    case "collate": kinds.Add("collation"); break;
                    case "update" when previous == "on" && !inReference: kinds.Add("on-update"); break;
                    case "auto_increment": kinds.Add("auto-increment"); break;
                }
            }
            hasType = true;
            previous = token;
        }
    }

    private static bool TryAlterAddColumn(string sql, out string schema, out string table, out string column)
    {
        schema = table = column = string.Empty;
        var match = AlterAddColumn().Match(sql);
        if (!match.Success) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        table = match.Groups["table"].Value;
        column = match.Groups["column"].Value;
        return true;
    }

    private static bool TryAlterAddConstraint(string sql, out string schema, out string table, out ConstraintProjection constraint)
    {
        schema = table = string.Empty;
        constraint = ConstraintProjection.Empty;
        var match = AlterAddConstraint().Match(sql);
        if (!match.Success || !TryNamedConstraint(match.Groups["constraint"].Value, out constraint)) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        table = match.Groups["table"].Value;
        return true;
    }

    private static bool TryAlterDropColumn(
        string sql,
        out string schema,
        out string table,
        out string column,
        out string dropBehavior)
    {
        schema = table = column = dropBehavior = string.Empty;
        var match = AlterDropColumn().Match(sql);
        if (!match.Success) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        table = match.Groups["table"].Value;
        column = match.Groups["column"].Value;
        dropBehavior = DropBehavior(match);
        return true;
    }

    private static bool TryAlterRenameColumn(
        string sql,
        out string schema,
        out string table,
        out string column,
        out string newColumn)
    {
        schema = table = column = newColumn = string.Empty;
        var match = AlterRenameColumn().Match(sql);
        if (!match.Success) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        table = match.Groups["table"].Value;
        column = match.Groups["column"].Value;
        newColumn = match.Groups["newColumn"].Value;
        return true;
    }

    private static bool TryAlterRenameTable(
        string sql,
        out string schema,
        out string table,
        out string newTable)
    {
        schema = table = newTable = string.Empty;
        var match = AlterRenameTable().Match(sql);
        if (!match.Success) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        table = match.Groups["table"].Value;
        newTable = match.Groups["newTable"].Value;
        return true;
    }

    private static bool TryDropTable(
        string sql,
        out string schema,
        out string table,
        out string dropBehavior)
    {
        schema = table = dropBehavior = string.Empty;
        var match = DropTable().Match(sql);
        if (!match.Success) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        table = match.Groups["table"].Value;
        dropBehavior = DropBehavior(match);
        return true;
    }

    private static string DropBehavior(Match match) =>
        match.Groups["cascade"].Success
            ? "cascade"
            : match.Groups["restrict"].Success
                ? "restrict"
                : "unspecified";

    private static bool TryCreateIndex(string sql, out string schema, out string table, out IndexProjection index)
    {
        schema = table = string.Empty;
        index = IndexProjection.Empty;
        var match = CreateIndex().Match(sql);
        if (!match.Success || !TryIdentifierList(match.Groups["columns"].Value, allowOrdering: true, out var columns)) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        table = match.Groups["table"].Value;
        index = new IndexProjection(
            match.Groups["index"].Value,
            match.Groups["unique"].Success,
            match.Groups["method"].Success ? match.Groups["method"].Value : "btree",
            columns);
        return true;
    }

    private static bool TryCreateEnum(string sql, out string schema, out string enumName)
    {
        schema = enumName = string.Empty;
        var match = CreateEnum().Match(sql);
        if (!match.Success) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        enumName = match.Groups["enum"].Value;
        return true;
    }

    private static bool TryCreateRoutine(string sql, out string schema, out string routineName, out string routineKind)
    {
        schema = routineName = routineKind = string.Empty;
        var match = CreateRoutine().Match(sql);
        if (!match.Success) return false;
        schema = match.Groups["schema"].Success ? match.Groups["schema"].Value : string.Empty;
        routineName = match.Groups["routine"].Value;
        routineKind = match.Groups["kind"].Value.Equals("PROCEDURE", StringComparison.OrdinalIgnoreCase)
            ? "procedure"
            : "function";
        return true;
    }

    private static bool TryNamedConstraint(string value, out ConstraintProjection constraint)
    {
        constraint = ConstraintProjection.Empty;
        var match = NamedConstraint().Match(value);
        if (!match.Success || !TryIdentifierList(match.Groups["columns"].Value, allowOrdering: false, out var columns)) return false;

        if (match.Groups["primary"].Success)
        {
            constraint = new ConstraintProjection(match.Groups["name"].Value, "primary-key", columns, string.Empty, string.Empty, []);
            return true;
        }
        if (match.Groups["unique"].Success)
        {
            constraint = new ConstraintProjection(match.Groups["name"].Value, "unique", columns, string.Empty, string.Empty, []);
            return true;
        }
        if (!match.Groups["foreign"].Success
            || !TryIdentifierList(match.Groups["referencedColumns"].Value, allowOrdering: false, out var referencedColumns))
            return false;

        constraint = new ConstraintProjection(
            match.Groups["name"].Value,
            "foreign-key",
            columns,
            match.Groups["referencedSchema"].Success ? match.Groups["referencedSchema"].Value : string.Empty,
            match.Groups["referencedTable"].Value,
            referencedColumns);
        return true;
    }

    private static bool TryIdentifierList(string value, bool allowOrdering, out IReadOnlyList<string> identifiers)
    {
        var result = new List<string>();
        foreach (var part in SplitTopLevel(value))
        {
            var match = (allowOrdering ? OrderedIdentifier() : PlainIdentifier()).Match(part.Trim());
            if (!match.Success)
            {
                identifiers = [];
                return false;
            }
            result.Add(match.Groups["identifier"].Value);
        }
        identifiers = result;
        return result.Count > 0;
    }

    private static readonly string[] ConstraintPrefixes = ["CONSTRAINT", "PRIMARY", "FOREIGN", "UNIQUE", "CHECK", "EXCLUDE", "LIKE"];

    private static bool HasBalancedParentheses(string value)
    {
        var depth = 0;
        foreach (var character in value)
        {
            if (character == '(') depth++;
            else if (character == ')' && --depth < 0) return false;
        }
        return depth == 0;
    }

    private static bool HasCompleteRoutineBody(string value)
    {
        var beginAtomic = value.IndexOf("BEGIN ATOMIC", StringComparison.OrdinalIgnoreCase);
        return beginAtomic < 0 || value[(beginAtomic + "BEGIN ATOMIC".Length)..].TrimEnd().EndsWith("END", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasTopLevelComma(string value)
    {
        var depth = 0;
        foreach (var character in value)
        {
            if (character == '(') depth++;
            else if (character == ')' && depth > 0) depth--;
            else if (character == ',' && depth == 0) return true;
        }
        return false;
    }

    private static IReadOnlyList<string> SplitTopLevel(string value, bool includeArrays = false)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var index = 0; index < value.Length; index++)
        {
            if (value[index] == '(' || (includeArrays && value[index] == '[')) depth++;
            else if ((value[index] == ')' || (includeArrays && value[index] == ']')) && depth > 0) depth--;
            else if (value[index] == ',' && depth == 0) { parts.Add(value[start..index]); start = index + 1; }
        }
        if (start < value.Length) parts.Add(value[start..]);
        return parts;
    }

    private static CodeFact Surface(ScanManifest manifest, Projection projection, string factType, string path, SqlExecutionContextExtractor.SqlStatement statement,
        string schema, string table, string? column, string operation, string objectKind, SqlEngineEvidence.Assessment engine)
    {
        var target = string.IsNullOrEmpty(schema) ? table : $"{schema}.{table}";
        if (!string.IsNullOrEmpty(column)) target += $".{column}";
        var properties = Properties(
            ("objectKind", objectKind), ("operationKind", operation), ("tableName", table),
            ("statementOrdinal", statement.Ordinal.ToString()), ("coverageLabel", "bounded-static-evidence"), ("limitations", projection.Limitation));
        if (!string.IsNullOrEmpty(schema)) properties["schemaName"] = schema;
        if (!string.IsNullOrEmpty(column)) properties["columnName"] = column;
        return FactFactory.Create(manifest, factType, projection.RuleId, EvidenceTiers.Tier2Structural,
            new EvidenceSpan(path, statement.StartLine, statement.EndLine, FactFactory.Hash(statement.StructuralText, 32), nameof(PostgresSchemaMigrationExtractor), ScannerVersions.PostgresSchemaMigrationExtractor),
            targetSymbol: target, contractElement: target, properties: WithEngine(properties, engine));
    }

    private static CodeFact ConstraintSurface(
        ScanManifest manifest,
        Projection projection,
        string factType,
        string path,
        SqlExecutionContextExtractor.SqlStatement statement,
        string schema,
        string table,
        ConstraintProjection constraint,
        string operation,
        string objectKind,
        SqlEngineEvidence.Assessment engine)
    {
        var target = string.IsNullOrEmpty(schema) ? table : $"{schema}.{table}";
        target += $".{constraint.Name}";
        var properties = Properties(
            ("objectKind", objectKind),
            ("operationKind", operation),
            ("tableName", table),
            ("constraintName", constraint.Name),
            ("constraintKind", constraint.Kind),
            ("columnNames", string.Join(',', constraint.Columns)),
            ("statementOrdinal", statement.Ordinal.ToString()),
            ("coverageLabel", "bounded-static-evidence"),
            ("limitations", projection.Limitation));
        if (!string.IsNullOrEmpty(schema)) properties["schemaName"] = schema;
        if (!string.IsNullOrEmpty(constraint.ReferencedTable))
        {
            properties["referencedTableName"] = constraint.ReferencedTable;
            properties["referencedColumnNames"] = string.Join(',', constraint.ReferencedColumns);
        }
        if (!string.IsNullOrEmpty(constraint.ReferencedSchema))
            properties["referencedSchemaName"] = constraint.ReferencedSchema;
        return FactFactory.Create(manifest, factType, projection.RuleId, EvidenceTiers.Tier2Structural,
            new EvidenceSpan(path, statement.StartLine, statement.EndLine, FactFactory.Hash(statement.StructuralText, 32), nameof(PostgresSchemaMigrationExtractor), ScannerVersions.PostgresSchemaMigrationExtractor),
            targetSymbol: target, contractElement: target, properties: WithEngine(properties, engine));
    }

    private static CodeFact IndexSurface(
        ScanManifest manifest,
        Projection projection,
        string factType,
        string path,
        SqlExecutionContextExtractor.SqlStatement statement,
        string schema,
        string table,
        IndexProjection index,
        string objectKind,
        SqlEngineEvidence.Assessment engine)
    {
        var target = string.IsNullOrEmpty(schema) ? table : $"{schema}.{table}";
        target += $".{index.Name}";
        var properties = Properties(
            ("objectKind", objectKind),
            ("operationKind", "create-index"),
            ("tableName", table),
            ("indexName", index.Name),
            ("indexKind", index.Unique ? "unique" : "non-unique"),
            ("accessMethod", index.AccessMethod),
            ("columnNames", string.Join(',', index.Columns)),
            ("statementOrdinal", statement.Ordinal.ToString()),
            ("coverageLabel", "bounded-static-evidence"),
            ("limitations", projection.Limitation));
        if (!string.IsNullOrEmpty(schema)) properties["schemaName"] = schema;
        return FactFactory.Create(manifest, factType, projection.RuleId, EvidenceTiers.Tier2Structural,
            new EvidenceSpan(path, statement.StartLine, statement.EndLine, FactFactory.Hash(statement.StructuralText, 32), nameof(PostgresSchemaMigrationExtractor), ScannerVersions.PostgresSchemaMigrationExtractor),
            targetSymbol: target, contractElement: target, properties: WithEngine(properties, engine));
    }

    private static CodeFact ChangeSurface(
        ScanManifest manifest,
        Projection projection,
        string path,
        SqlExecutionContextExtractor.SqlStatement statement,
        string schema,
        string table,
        string? column,
        string? newName,
        string operation,
        SqlEngineEvidence.Assessment engine,
        string? dropBehavior = null)
    {
        var target = string.IsNullOrEmpty(schema) ? table : $"{schema}.{table}";
        if (!string.IsNullOrEmpty(column)) target += $".{column}";
        var properties = Properties(
            ("objectKind", "migration-operation"),
            ("operationKind", operation),
            ("tableName", table),
            ("statementOrdinal", statement.Ordinal.ToString()),
            ("coverageLabel", "bounded-static-evidence"),
            ("limitations", projection.Limitation));
        if (!string.IsNullOrEmpty(schema)) properties["schemaName"] = schema;
        if (!string.IsNullOrEmpty(column)) properties["columnName"] = column;
        if (!string.IsNullOrEmpty(newName))
            properties[operation == "rename-column" ? "newColumnName" : "newTableName"] = newName;
        if (!string.IsNullOrEmpty(dropBehavior)) properties["dropBehavior"] = dropBehavior;
        return FactFactory.Create(manifest, projection.OperationFactType, projection.RuleId, EvidenceTiers.Tier2Structural,
            new EvidenceSpan(path, statement.StartLine, statement.EndLine, FactFactory.Hash(statement.StructuralText, 32), nameof(PostgresSchemaMigrationExtractor), ScannerVersions.PostgresSchemaMigrationExtractor),
            targetSymbol: target, contractElement: target, properties: WithEngine(properties, engine));
    }

    // A snapshot fact exists only under a dump or snapshot format control, which is
    // itself the PostgreSQL format evidence for the file.
    private static CodeFact SnapshotSurface(
        ScanManifest manifest,
        string path,
        int lineCount,
        string snapshotFormat,
        IReadOnlyList<string> recognizedStatementHashes,
        IReadOnlyList<string> unsupportedDdlFamilies,
        bool hasGaps)
    {
        var properties = Properties(
            ("objectKind", "schema-snapshot"),
            ("snapshotFormat", snapshotFormat),
            ("recognizedDdlStatementCount", recognizedStatementHashes.Count.ToString()),
            ("unsupportedDdlStatementCount", unsupportedDdlFamilies.Count.ToString()),
            ("sourceDatabaseIdentityOmitted", "true"),
            ("coverageLabel", hasGaps ? "reduced-static-evidence" : "bounded-static-evidence"),
            ("limitations", Limitation));
        var evidenceHash = FactFactory.Hash(
            $"{snapshotFormat};{string.Join(';', recognizedStatementHashes)};{string.Join(',', unsupportedDdlFamilies.Order(StringComparer.Ordinal))}",
            32);
        return FactFactory.Create(manifest, FactTypes.PostgresSchemaSnapshotDeclared, RuleIds.DatabasePostgresSchemaMigration, EvidenceTiers.Tier2Structural,
            new EvidenceSpan(path, 1, lineCount, evidenceHash, nameof(PostgresSchemaMigrationExtractor), ScannerVersions.PostgresSchemaMigrationExtractor),
            targetSymbol: Path.GetFileName(path), properties: WithEngine(properties, SqlEngineEvidence.PostgreSQL, SqlEngineEvidence.FormatControl, []));
    }

    private static CodeFact EnumSurface(
        ScanManifest manifest,
        Projection projection,
        string factType,
        string path,
        SqlExecutionContextExtractor.SqlStatement statement,
        string schema,
        string enumName,
        string objectKind,
        SqlEngineEvidence.Assessment engine)
    {
        var target = string.IsNullOrEmpty(schema) ? enumName : $"{schema}.{enumName}";
        var properties = Properties(
            ("objectKind", objectKind),
            ("operationKind", "create-enum"),
            ("enumName", enumName),
            ("enumLabelsOmitted", "true"),
            ("statementOrdinal", statement.Ordinal.ToString()),
            ("coverageLabel", "bounded-static-evidence"),
            ("limitations", projection.Limitation));
        if (!string.IsNullOrEmpty(schema)) properties["schemaName"] = schema;
        return FactFactory.Create(manifest, factType, projection.RuleId, EvidenceTiers.Tier2Structural,
            new EvidenceSpan(path, statement.StartLine, statement.EndLine, FactFactory.Hash(statement.StructuralText, 32), nameof(PostgresSchemaMigrationExtractor), ScannerVersions.PostgresSchemaMigrationExtractor),
            targetSymbol: target, contractElement: target, properties: WithEngine(properties, engine));
    }

    private static CodeFact RoutineSurface(
        ScanManifest manifest,
        Projection projection,
        string factType,
        string path,
        SqlExecutionContextExtractor.SqlStatement statement,
        string schema,
        string routineName,
        string routineKind,
        string objectKind,
        SqlEngineEvidence.Assessment engine)
    {
        var target = string.IsNullOrEmpty(schema) ? routineName : $"{schema}.{routineName}";
        var properties = Properties(
            ("objectKind", objectKind),
            ("operationKind", $"create-{routineKind}"),
            ("routineName", routineName),
            ("routineKind", routineKind),
            ("routineSignatureOmitted", "true"),
            ("routineBodyOmitted", "true"),
            ("statementOrdinal", statement.Ordinal.ToString()),
            ("coverageLabel", "bounded-static-evidence"),
            ("limitations", projection.Limitation));
        if (!string.IsNullOrEmpty(schema)) properties["schemaName"] = schema;
        return FactFactory.Create(manifest, factType, projection.RuleId, EvidenceTiers.Tier2Structural,
            new EvidenceSpan(path, statement.StartLine, statement.EndLine, FactFactory.Hash(statement.StructuralText, 32), nameof(PostgresSchemaMigrationExtractor), ScannerVersions.PostgresSchemaMigrationExtractor),
            targetSymbol: target, contractElement: target, properties: WithEngine(properties, engine));
    }

    private static CodeFact Gap(
        ScanManifest manifest,
        string gapRuleId,
        string path,
        int start,
        int end,
        int ordinal,
        string classification,
        string? snippetHash = null,
        SqlEngineEvidence.Assessment? engine = null,
        SortedSet<string>? clauseKinds = null)
    {
        var properties = Properties(
            ("classification", classification),
            ("statementOrdinal", ordinal.ToString()),
            ("coverageLabel", "reduced-static-evidence"),
            // The limitation names the surface the gap belongs to, also when no engine was assessed.
            ("limitations", gapRuleId == RuleIds.DatabaseSqlSchemaMigrationGap ? NeutralLimitation : Limitation));
        if (clauseKinds is { Count: > 0 }) properties["clauseKinds"] = string.Join(",", clauseKinds);
        return FactFactory.Create(manifest, FactTypes.AnalysisGap, gapRuleId, EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(path, start, end, snippetHash, nameof(PostgresSchemaMigrationExtractor), ScannerVersions.PostgresSchemaMigrationExtractor),
            properties: engine is null
                ? properties
                : WithEngine(properties, engine));
    }

    private static CodeFact SnapshotGap(
        ScanManifest manifest,
        string path,
        int lineCount,
        string classification,
        IReadOnlyList<string> unsupportedDdlFamilies)
    {
        var properties = Properties(
            ("classification", classification),
            ("statementOrdinal", "0"),
            ("unsupportedDdlStatementCount", unsupportedDdlFamilies.Count.ToString()),
            ("coverageLabel", "reduced-static-evidence"),
            ("limitations", Limitation));
        if (unsupportedDdlFamilies.Count > 0)
            properties["unsupportedDdlFamilies"] = string.Join(',', unsupportedDdlFamilies.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        return FactFactory.Create(manifest, FactTypes.AnalysisGap, RuleIds.DatabasePostgresSchemaMigrationGap, EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(
                path,
                1,
                lineCount,
                FactFactory.Hash($"{classification};{string.Join(',', unsupportedDdlFamilies.Order(StringComparer.Ordinal))}", 32),
                nameof(PostgresSchemaMigrationExtractor),
                ScannerVersions.PostgresSchemaMigrationExtractor),
            properties: properties);
    }

    private static SortedDictionary<string, string> WithEngine(SortedDictionary<string, string> properties, SqlEngineEvidence.Assessment engine) =>
        WithEngine(properties, engine.EngineFamily, engine.Evidence, engine.Markers);

    private static SortedDictionary<string, string> WithEngine(
        SortedDictionary<string, string> properties,
        string engineFamily,
        string engineEvidence,
        IReadOnlyList<string> markers)
    {
        properties["engineFamily"] = engineFamily;
        properties["engineEvidence"] = engineEvidence;
        if (markers.Count > 0) properties["dialectMarkers"] = string.Join(',', markers);
        return properties;
    }

    private static SortedDictionary<string, string> Properties(params (string Key, string Value)[] values) =>
        new(values.ToDictionary(value => value.Key, value => value.Value, StringComparer.Ordinal), StringComparer.Ordinal);

    private static int CountLines(string text) => text.Length == 0 ? 1 : 1 + text.Count(character => character == '\n');

    private sealed record ConstraintProjection(
        string Name,
        string Kind,
        IReadOnlyList<string> Columns,
        string ReferencedSchema,
        string ReferencedTable,
        IReadOnlyList<string> ReferencedColumns)
    {
        public static ConstraintProjection Empty { get; } = new(string.Empty, string.Empty, [], string.Empty, string.Empty, []);
    }

    private sealed record IndexProjection(string Name, bool Unique, string AccessMethod, IReadOnlyList<string> Columns)
    {
        public static IndexProjection Empty { get; } = new(string.Empty, false, string.Empty, []);
    }

    [GeneratedRegex(@"^CREATE\s+(?:UNLOGGED\s+|TEMP(?:ORARY)?\s+)?TABLE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex CreateTablePrefix();
    [GeneratedRegex(@"^ALTER\s+TABLE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AlterTablePrefix();
    [GeneratedRegex(@"^DROP\s+TABLE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DropTablePrefix();
    [GeneratedRegex(@"^(?:DROP\b|TRUNCATE\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex UnsupportedDestructiveDdlPrefix();
    [GeneratedRegex(@"^\s*--\s*tracemap-postgres-schema-snapshot:\s*v1\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SnapshotDirective();
    [GeneratedRegex(@"^(?<verb>CREATE|ALTER|DROP|TRUNCATE)\s+(?:OR\s+REPLACE\s+)?(?<subject>MATERIALIZED\s+VIEW|TABLE|INDEX|TYPE|SCHEMA|SEQUENCE|VIEW|TRIGGER|EXTENSION|DOMAIN|COLLATION|PUBLICATION|SUBSCRIPTION|POLICY|RULE|OTHER)?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SnapshotDdlPrefix();
    [GeneratedRegex(@"^CREATE\s+(?:UNIQUE\s+)?INDEX\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex CreateIndexPrefix();
    [GeneratedRegex(@"^CREATE\s+TYPE\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex CreateEnumPrefix();
    [GeneratedRegex(@"^CREATE\s+(?:OR\s+REPLACE\s+)?(?:FUNCTION|PROCEDURE)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex CreateRoutinePrefix();
    [GeneratedRegex(@"^CREATE\s+(?:UNLOGGED\s+|TEMP(?:ORARY)?\s+)?TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<table>[A-Za-z_][A-Za-z0-9_$]*)\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex CreateTable();
    [GeneratedRegex(@"\G\s*(?:(?<partition>partition\s+by\s+(?:range|list|hash))|(?<inherits>inherits)|with)\s*\(")] private static partial Regex TableOption();
    // Commit to optional keywords. Masked identifiers become "?" and must never
    // cause the matcher to reinterpret COLUMN or IF as the column name.
    [GeneratedRegex(@"^ALTER\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:ONLY\s+)?(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<table>[A-Za-z_][A-Za-z0-9_$]*)\s+ADD\s+(?>(?:COLUMN\s+)?(?:IF\s+NOT\s+EXISTS\s+)?)(?!(?:COLUMN|IF|CONSTRAINT|PRIMARY|FOREIGN|UNIQUE|CHECK|EXCLUDE)\s)(?<column>[A-Za-z_][A-Za-z0-9_$]*)\s+(?!(?:NOT|NULL|DEFAULT|GENERATED|CONSTRAINT|PRIMARY|UNIQUE|CHECK|REFERENCES|COLLATE)\b)[A-Za-z_][A-Za-z0-9_$]*(?=\s|[.(\[]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AlterAddColumn();
    [GeneratedRegex(@"^ALTER\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:ONLY\s+)?(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<table>[A-Za-z_][A-Za-z0-9_$]*)\s+ADD\s+(?<constraint>CONSTRAINT\s+.*)\s*;?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)] private static partial Regex AlterAddConstraint();
    [GeneratedRegex(@"^ALTER\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:ONLY\s+)?(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<table>[A-Za-z_][A-Za-z0-9_$]*)\s+DROP\s+(?:COLUMN\s+)?(?:IF\s+EXISTS\s+)?(?<column>[A-Za-z_][A-Za-z0-9_$]*)(?:\s+(?:(?<cascade>CASCADE)|(?<restrict>RESTRICT)))?\s*;?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AlterDropColumn();
    [GeneratedRegex(@"^ALTER\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:ONLY\s+)?(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<table>[A-Za-z_][A-Za-z0-9_$]*)\s+RENAME\s+(?:COLUMN\s+)?(?<column>[A-Za-z_][A-Za-z0-9_$]*)\s+TO\s+(?<newColumn>[A-Za-z_][A-Za-z0-9_$]*)\s*;?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AlterRenameColumn();
    [GeneratedRegex(@"^ALTER\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:ONLY\s+)?(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<table>[A-Za-z_][A-Za-z0-9_$]*)\s+RENAME\s+TO\s+(?<newTable>[A-Za-z_][A-Za-z0-9_$]*)\s*;?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex AlterRenameTable();
    [GeneratedRegex(@"^DROP\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<table>[A-Za-z_][A-Za-z0-9_$]*)(?:\s+(?:(?<cascade>CASCADE)|(?<restrict>RESTRICT)))?\s*;?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DropTable();
    [GeneratedRegex(@"^CONSTRAINT\s+(?<name>[A-Za-z_][A-Za-z0-9_$]*)\s+(?:(?<primary>PRIMARY\s+KEY)\s*\((?<columns>[^()]*)\)|(?<unique>UNIQUE)\s*\((?<columns>[^()]*)\)|(?<foreign>FOREIGN\s+KEY)\s*\((?<columns>[^()]*)\)\s+REFERENCES\s+(?:(?<referencedSchema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<referencedTable>[A-Za-z_][A-Za-z0-9_$]*)\s*\((?<referencedColumns>[^()]*)\))\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)] private static partial Regex NamedConstraint();
    [GeneratedRegex(@"^CREATE\s+(?<unique>UNIQUE\s+)?INDEX\s+(?:CONCURRENTLY\s+)?(?:IF\s+NOT\s+EXISTS\s+)?(?<index>[A-Za-z_][A-Za-z0-9_$]*)\s+ON\s+(?:ONLY\s+)?(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<table>[A-Za-z_][A-Za-z0-9_$]*)(?:\s+USING\s+(?<method>[A-Za-z_][A-Za-z0-9_$]*))?\s*\((?<columns>[^()]*)\)\s*;?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)] private static partial Regex CreateIndex();
    [GeneratedRegex(@"^CREATE\s+TYPE\s+(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<enum>[A-Za-z_][A-Za-z0-9_$]*)\s+AS\s+ENUM\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)] private static partial Regex CreateEnum();
    [GeneratedRegex(@"^CREATE\s+(?:OR\s+REPLACE\s+)?(?<kind>FUNCTION|PROCEDURE)\s+(?:(?<schema>[A-Za-z_][A-Za-z0-9_$]*)\.)?(?<routine>[A-Za-z_][A-Za-z0-9_$]*)\s*\(", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline)] private static partial Regex CreateRoutine();
    [GeneratedRegex(@"\b(?:PRIMARY\s+KEY|UNIQUE|REFERENCES|CHECK|CONSTRAINT|NOT\s+NULL)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex InlineConstraintSignal();
    [GeneratedRegex(@"^(?<identifier>[A-Za-z_][A-Za-z0-9_$]*)$", RegexOptions.CultureInvariant)] private static partial Regex PlainIdentifier();
    [GeneratedRegex(@"^(?<identifier>[A-Za-z_][A-Za-z0-9_$]*)(?:\s+(?:ASC|DESC))?(?:\s+NULLS\s+(?:FIRST|LAST))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex OrderedIdentifier();
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_$]*$", RegexOptions.CultureInvariant)] private static partial Regex SafeIdentifier();
}
