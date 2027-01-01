using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TraceMap.Core;

public static partial class SqlExecutionContextExtractor
{
    public const string ContractVersion = "sql-execution-context/v1";
    public const string SidecarSuffix = ".tracemap-sql-context.json";

    private const string StaticLimitation = "Static intended-context evidence only; active connection, database state, authorization, execution, and safety are not proven.";
    private const string GapLimitation = "SQL execution context could not be established from supported checked-in evidence; the active connection and runtime state remain unknown.";

    private static readonly HashSet<string> EngineFamilies = new(StringComparer.Ordinal)
    {
        "postgresql", "unknown"
    };

    private static readonly HashSet<string> ServerRoles = new(StringComparer.Ordinal)
    {
        "source", "archive-target", "admin", "unknown"
    };

    private static readonly HashSet<string> DatabaseRoles = new(StringComparer.Ordinal)
    {
        "source-data", "archive-data", "admin", "validation-only", "unknown"
    };

    private static readonly HashSet<string> SchemaRoles = new(StringComparer.Ordinal)
    {
        "application", "archive", "extension", "unspecified", "unknown"
    };

    private static readonly HashSet<string> ExecutionModes = new(StringComparer.Ordinal)
    {
        "manual", "scheduled", "validation-only", "unknown"
    };

    private static readonly HashSet<string> StepKinds = new(StringComparer.Ordinal)
    {
        "extension-setup",
        "fdw-server-setup",
        "user-mapping",
        "schema-import",
        "foreign-table-setup",
        "grant-permission",
        "publication-setup",
        "subscription-setup",
        "scheduled-job",
        "validation-query",
        "destructive-operation",
        "unknown-sql-step"
    };

    private static readonly HashSet<string> CapabilityCodes = new(StringComparer.Ordinal)
    {
        "create-extension",
        "create-server",
        "create-user-mapping",
        "import-schema",
        "create-foreign-table",
        "grant-permission",
        "create-publication",
        "create-subscription",
        "schedule-job",
        "validate-state",
        "destructive-operation-review"
    };

    private static readonly HashSet<string> StopConditionCodes = new(StringComparer.Ordinal)
    {
        "verify-active-connection",
        "verify-database-context",
        "verify-server-role",
        "owner-review",
        "secret-owner-review"
    };

    private static readonly HashSet<string> DirectiveKeys = new(StringComparer.Ordinal)
    {
        "engine", "server", "database", "schema", "mode", "step", "capabilities", "stops"
    };

    private static readonly HashSet<string> SidecarRootKeys = new(StringComparer.Ordinal)
    {
        "schemaVersion", "steps"
    };

    private static readonly HashSet<string> SidecarStepKeys = new(StringComparer.Ordinal)
    {
        "statementOrdinal", "engineFamily", "serverRole", "databaseRole", "schemaRole",
        "executionMode", "stepKind", "requiredCapabilities", "stopConditions"
    };

    public static IReadOnlyList<CodeFact> Extract(
        string repoPath,
        ScanManifest manifest,
        IEnumerable<FileInventoryItem> inventory)
    {
        var facts = new List<CodeFact>();
        foreach (var file in inventory
            .Where(item => item.Kind == "Sql")
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal))
        {
            var fullPath = Path.Combine(repoPath, file.RelativePath);
            string text;
            try
            {
                text = File.ReadAllText(fullPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                facts.Add(CreateGap(
                    manifest,
                    file.RelativePath,
                    1,
                    1,
                    0,
                    "sql-file-read-failed",
                    "failed"));
                continue;
            }

            var statements = SplitStatements(text);
            var fileFactStart = facts.Count;
            // Declarations are read whether or not the file holds a statement, so an invalid
            // or unused one is reported the same way in a file that holds none.
            var (sidecarDeclarations, sidecarGaps) = LoadSidecar(repoPath, file.RelativePath, manifest);
            facts.AddRange(sidecarGaps);
            AddUnattachedSidecarStepGaps(manifest, file.RelativePath, sidecarDeclarations, statements.Count, facts);
            var directives = ParseDirectives(text, file.RelativePath, manifest, facts);
            var attachedDirectiveLines = new HashSet<int>();
            if (statements.Count == 0)
            {
                AddUnattachedDirectiveGaps(manifest, file.RelativePath, directives, attachedDirectiveLines, facts);
                continue;
            }

            var ambiguousSidecarOrdinals = FindAmbiguousSidecarOrdinals(text, statements, sidecarDeclarations);
            AddAmbiguousSidecarOrdinalGaps(manifest, file.RelativePath, sidecarDeclarations, ambiguousSidecarOrdinals, facts);

            // A dump or snapshot format control is file-level engine evidence for every statement.
            var fileFormat = PostgresSchemaMigrationExtractor.FileFormat(text);

            var previousEndLine = 0;
            foreach (var statement in statements)
            {
                // Statement-scoped context gaps carry the engine evidence that applied to the step.
                CodeFact StepGap(string gapKind, string coverage, ContextDeclaration engine) =>
                    CreateGap(
                        manifest,
                        file.RelativePath,
                        statement.StartLine,
                        statement.EndLine,
                        statement.Ordinal,
                        gapKind,
                        coverage,
                        engine);

                var rawStatement = statement.Slice(text);
                var secretAssessment = SqlSecretSafetyExtractor.Analyze(
                    rawStatement,
                    statement.StructuralText,
                    statement.LexicallyComplete);
                if (secretAssessment is not null)
                {
                    facts.Add(SqlSecretSafetyExtractor.CreateStatementFact(
                        manifest,
                        file.RelativePath,
                        statement,
                        secretAssessment));
                }
                // The recognized shape never proves the engine; engine evidence is resolved
                // from explicit declarations, the file format control and observed syntax.
                var markers = SqlEngineEvidence.Markers(statement.StructuralText, statement.DollarQuoted, statement.BatchSeparator);
                var inferred = Classify(
                    statement.StructuralText,
                    SqlEngineEvidence.Assess(explicitEngine: null, fileFormat, markers));
                var matchingDirective = MatchingDirective(directives, statement, previousEndLine);
                previousEndLine = statement.EndLine;
                if (matchingDirective is not null)
                {
                    attachedDirectiveLines.Add(matchingDirective.Line);
                }

                ContextDeclaration? directive = matchingDirective?.Declaration;
                var sidecar = TryGetEligibleSidecar(sidecarDeclarations, ambiguousSidecarOrdinals, statement.Ordinal);
                if (sidecar is not null && directive is not null && DeclarationLayersConflict(sidecar, directive))
                {
                    facts.Add(StepGap("conflicting-declarations", "reduced", inferred));
                }

                facts.Add(CreateContextFact(
                    manifest,
                    FactTypes.SqlExecutionContextCandidate,
                    RuleIds.DatabaseSqlContextSyntax,
                    inferred.IsRecognized ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier3SyntaxOrTextual,
                    file.RelativePath,
                    statement,
                    inferred,
                    "syntax",
                    inferred.IsRecognized ? "inferred" : "unknown",
                    protectedMaterial: secretAssessment is not null));

                var explicitEngine = ExplicitEngine(matchingDirective, sidecar);
                var declaration = (sidecar ?? directive) is null
                    ? null
                    : MergeDeclarations(MergeDeclarations(inferred, directive), sidecar);
                var declarationConflictsSyntax = (directive is not null && ExplicitFieldsConflict(directive, inferred))
                    || (sidecar is not null && ExplicitFieldsConflict(sidecar, inferred));
                if (declaration is not null)
                {
                    // A valid scoped declaration decides the engine; weaker hints never
                    // override it. A declaration without an engine keeps the inferred one.
                    var engine = SqlEngineEvidence.Assess(explicitEngine, fileFormat, markers);
                    declaration = declaration with
                    {
                        EngineFamily = engine.EngineFamily,
                        EngineEvidence = engine.Evidence,
                        DialectMarkers = markers
                    };
                    facts.Add(CreateContextFact(
                        manifest,
                        FactTypes.SqlExecutionContextDeclared,
                        RuleIds.DatabaseSqlContextDeclaration,
                        EvidenceTiers.Tier2Structural,
                        file.RelativePath,
                        statement,
                        declaration,
                        sidecar is not null ? "sidecar" : "directive",
                        declarationConflictsSyntax ? "conflicting" : "declared",
                        matchingDirective is not null && sidecar is null ? matchingDirective.Line : null,
                        sidecar?.EvidencePath,
                        sidecar?.EvidenceStartLine,
                        sidecar?.EvidenceEndLine,
                        protectedMaterial: secretAssessment is not null));

                    if (declarationConflictsSyntax)
                    {
                        facts.Add(StepGap("declared-syntax-context-conflict", "reduced", declaration));
                    }

                    // The declaration still wins over weaker syntax hints, but the
                    // disagreement needs review instead of passing silently.
                    if (engine.DeclaredEngineNeedsReview)
                    {
                        facts.Add(StepGap("declared-engine-syntax-conflict", "reduced", declaration));
                    }
                }

                var effective = declaration ?? inferred;
                if (!inferred.IsRecognized)
                {
                    facts.Add(StepGap("unknown-sql-step", "reduced", effective));
                }

                if (effective.EngineFamily == "unknown"
                    || (RequiresConcreteContext(effective.StepKind)
                        && (effective.ServerRole == "unknown" || effective.DatabaseRole == "unknown")))
                {
                    facts.Add(StepGap("missing-context-evidence", "reduced", effective));
                }
            }

            AddUnattachedDirectiveGaps(manifest, file.RelativePath, directives, attachedDirectiveLines, facts);

            facts.AddRange(PostgresArchiveLinkExtractor.ExtractFileSurfaces(
                manifest,
                file.RelativePath,
                statements,
                facts.Skip(fileFactStart).ToArray()));
            facts.AddRange(PostgresPermissionEvidenceExtractor.ExtractFilePermissions(
                manifest,
                file.RelativePath,
                statements,
                facts.Skip(fileFactStart).ToArray()));
        }

        facts.AddRange(PostgresArchiveLinkExtractor.Reduce(manifest, facts));
        facts.AddRange(PostgresPermissionEvidenceExtractor.Reduce(manifest, facts));

        return facts
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactType, StringComparer.Ordinal)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
    }

    private static CodeFact CreateContextFact(
        ScanManifest manifest,
        string factType,
        string ruleId,
        string tier,
        string relativePath,
        SqlStatement statement,
        ContextDeclaration context,
        string declarationSource,
        string classification,
        int? declarationLine = null,
        string? declarationPath = null,
        int? declarationStartLine = null,
        int? declarationEndLine = null,
        bool protectedMaterial = false)
    {
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["contextClassification"] = classification,
            ["coverage"] = classification is "conflicting" or "unknown"
                || context.EngineFamily == "unknown"
                || (RequiresConcreteContext(context.StepKind)
                    && (context.ServerRole == "unknown" || context.DatabaseRole == "unknown"))
                ? "reduced"
                : "complete",
            ["databaseRole"] = context.DatabaseRole,
            ["declarationSource"] = declarationSource,
            ["engineFamily"] = context.EngineFamily,
            ["engineEvidence"] = context.EngineEvidence,
            ["executionMode"] = context.ExecutionMode,
            ["limitation"] = StaticLimitation,
            ["schemaRole"] = context.SchemaRole,
            ["serverRole"] = context.ServerRole,
            ["statementOrdinal"] = statement.Ordinal.ToString(),
            ["stepKind"] = context.StepKind
        };
        if (context.DialectMarkers.Count > 0)
        {
            properties["dialectMarkers"] = string.Join(',', context.DialectMarkers);
        }
        if (protectedMaterial)
        {
            properties["identityPrecision"] = "span-only";
            properties["redactionReason"] = "protected-sql-material";
        }
        else
        {
            properties["statementShapeHash"] = FactFactory.Hash(statement.StructuralText, 32);
        }
        AddJoined(properties, "requiredCapabilities", context.RequiredCapabilities);
        AddJoined(properties, "stopConditions", context.StopConditions);

        var stepId = $"sql-step-{statement.Ordinal:D4}";
        return FactFactory.Create(
            manifest,
            factType,
            ruleId,
            tier,
            new EvidenceSpan(
                declarationPath ?? relativePath,
                declarationStartLine ?? declarationLine ?? statement.StartLine,
                declarationEndLine ?? declarationLine ?? statement.EndLine,
                protectedMaterial || declarationPath is not null ? null : FactFactory.Hash(statement.StructuralText, 32),
                nameof(SqlExecutionContextExtractor),
                ScannerVersions.SqlExecutionContextExtractor),
            targetSymbol: stepId,
            contractElement: context.StepKind,
            properties: properties);
    }

    private static CodeFact CreateGap(
        ScanManifest manifest,
        string relativePath,
        int startLine,
        int endLine,
        int statementOrdinal,
        string gapKind,
        string coverage,
        ContextDeclaration? engine = null)
    {
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["contextClassification"] = gapKind.Contains("conflict", StringComparison.Ordinal) ? "conflicting" : "missing-evidence",
            ["coverage"] = coverage,
            ["gapKind"] = gapKind,
            ["limitation"] = GapLimitation,
            ["statementOrdinal"] = statementOrdinal.ToString()
        };
        if (engine is not null)
        {
            properties["engineFamily"] = engine.EngineFamily;
            properties["engineEvidence"] = engine.EngineEvidence;
            if (engine.DialectMarkers.Count > 0)
            {
                properties["dialectMarkers"] = string.Join(',', engine.DialectMarkers);
            }
        }

        return FactFactory.Create(
            manifest,
            FactTypes.AnalysisGap,
            RuleIds.DatabaseSqlContextGap,
            EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(
                relativePath,
                Math.Max(1, startLine),
                Math.Max(Math.Max(1, startLine), endLine),
                null,
                nameof(SqlExecutionContextExtractor),
                ScannerVersions.SqlExecutionContextExtractor),
            targetSymbol: statementOrdinal > 0 ? $"sql-step-{statementOrdinal:D4}" : null,
            properties: properties);
    }

    private static (IReadOnlyDictionary<int, ContextDeclaration> Declarations, IReadOnlyList<CodeFact> Gaps) LoadSidecar(
        string repoPath,
        string sqlRelativePath,
        ScanManifest manifest)
    {
        var relativePath = sqlRelativePath + SidecarSuffix;
        var fullPath = Path.Combine(repoPath, relativePath);
        if (!File.Exists(fullPath))
        {
            return (new Dictionary<int, ContextDeclaration>(), []);
        }

        var declarations = new Dictionary<int, ContextDeclaration>();
        var gaps = new List<CodeFact>();
        try
        {
            var content = File.ReadAllText(fullPath);
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || HasUnknownProperties(root, SidecarRootKeys)
                || !root.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.String
                || version.GetString() != ContractVersion
                || !root.TryGetProperty("steps", out var steps)
                || steps.ValueKind != JsonValueKind.Array)
            {
                gaps.Add(CreateGap(manifest, relativePath, 1, CountLines(content), 0, "invalid-context-sidecar", "reduced"));
                return (declarations, gaps);
            }

            var lineCount = CountLines(content);
            foreach (var step in steps.EnumerateArray())
            {
                if (!TryParseSidecarDeclaration(step, out var ordinal, out var declaration)
                    || !declarations.TryAdd(ordinal, declaration! with
                    {
                        EvidencePath = relativePath,
                        EvidenceStartLine = 1,
                        EvidenceEndLine = lineCount
                    }))
                {
                    gaps.Add(CreateGap(manifest, relativePath, 1, 1, Math.Max(0, ordinal), "invalid-context-sidecar-step", "reduced"));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            gaps.Add(CreateGap(manifest, relativePath, 1, 1, 0, "context-sidecar-read-or-parse-failed", "failed"));
        }

        return (declarations, gaps);
    }

    private static bool TryParseSidecarDeclaration(JsonElement step, out int ordinal, out ContextDeclaration? declaration)
    {
        ordinal = 0;
        declaration = null;
        if (step.ValueKind != JsonValueKind.Object
            || HasUnknownProperties(step, SidecarStepKeys)
            || !step.TryGetProperty("statementOrdinal", out var ordinalElement)
            || !ordinalElement.TryGetInt32(out ordinal)
            || ordinal <= 0)
        {
            return false;
        }

        var engine = GetString(step, "engineFamily", "unknown");
        var server = GetString(step, "serverRole", "unknown");
        var database = GetString(step, "databaseRole", "unknown");
        var schema = GetString(step, "schemaRole", "unspecified");
        var mode = GetString(step, "executionMode", "unknown");
        var stepKind = GetString(step, "stepKind", "unknown-sql-step");
        var capabilities = GetStringArray(step, "requiredCapabilities");
        var stops = GetStringArray(step, "stopConditions");
        if (engine is null || server is null || database is null || schema is null || mode is null || stepKind is null
            || capabilities is null || stops is null
            || !IsValidContext(engine, server, database, schema, mode, stepKind, capabilities, stops))
        {
            return false;
        }

        var declaredFields = step.EnumerateObject()
            .Select(property => property.Name)
            .Where(name => name != "statementOrdinal")
            .ToHashSet(StringComparer.Ordinal);
        declaration = new ContextDeclaration(engine, server, database, schema, mode, stepKind, capabilities, stops, true, declaredFields, SqlEngineEvidence.Declared, []);
        return true;
    }

    private static IReadOnlyList<ContextDirective> ParseDirectives(
        string text,
        string relativePath,
        ScanManifest manifest,
        ICollection<CodeFact> facts)
    {
        var result = new List<ContextDirective>();
        foreach (var (line, comment) in EnumerateActiveLineComments(text))
        {
            var match = DirectiveRegex().Match(comment);
            if (!match.Success)
            {
                continue;
            }

            if (TryParseDirective(match.Groups["body"].Value, out var declaration))
            {
                result.Add(new ContextDirective(line, declaration!));
            }
            else
            {
                facts.Add(CreateGap(manifest, relativePath, line, line, 0, "invalid-context-directive", "reduced"));
            }
        }

        return result;
    }

    private static bool TryParseDirective(string body, out ContextDeclaration? declaration)
    {
        declaration = null;
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var token in body.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = token.IndexOf('=');
            if (separator <= 0 || separator == token.Length - 1)
            {
                return false;
            }

            var key = token[..separator];
            var value = token[(separator + 1)..];
            if (!DirectiveKeys.Contains(key) || !values.TryAdd(key, value))
            {
                return false;
            }
        }

        var engine = values.GetValueOrDefault("engine") ?? "unknown";
        var server = values.GetValueOrDefault("server") ?? "unknown";
        var database = values.GetValueOrDefault("database") ?? "unknown";
        var schema = values.GetValueOrDefault("schema") ?? "unspecified";
        var mode = values.GetValueOrDefault("mode") ?? "unknown";
        var stepKind = values.GetValueOrDefault("step") ?? "unknown-sql-step";
        var capabilities = SplitCodes(values.GetValueOrDefault("capabilities"));
        var stops = SplitCodes(values.GetValueOrDefault("stops"));
        if (!IsValidContext(engine, server, database, schema, mode, stepKind, capabilities, stops))
        {
            return false;
        }

        var declaredFields = values.Keys
            .Select(CanonicalDirectiveField)
            .ToHashSet(StringComparer.Ordinal);
        declaration = new ContextDeclaration(engine, server, database, schema, mode, stepKind, capabilities, stops, true, declaredFields, SqlEngineEvidence.Declared, []);
        return true;
    }

    /// <summary>
    /// Statement-scoped explicit engine declarations for one SQL file, resolved by the same
    /// directive and sidecar rules <see cref="Extract"/> applies. Statement ordinals come from
    /// the shared splitter, so producers that re-split the file address the same statements.
    /// </summary>
    internal static IReadOnlyDictionary<int, SqlEngineEvidence.ExplicitEngine> ResolveExplicitEngines(
        string repoPath,
        string relativePath,
        string text,
        ScanManifest manifest)
    {
        var (sidecarDeclarations, _) = LoadSidecar(repoPath, relativePath, manifest);
        var directives = ParseDirectives(text, relativePath, manifest, facts: []);
        var statements = SplitStatements(text);
        var ambiguousSidecarOrdinals = FindAmbiguousSidecarOrdinals(text, statements, sidecarDeclarations);
        var result = new Dictionary<int, SqlEngineEvidence.ExplicitEngine>();
        var previousEndLine = 0;
        foreach (var statement in statements)
        {
            var sidecar = TryGetEligibleSidecar(sidecarDeclarations, ambiguousSidecarOrdinals, statement.Ordinal);
            var explicitEngine = ExplicitEngine(MatchingDirective(directives, statement, previousEndLine), sidecar);
            previousEndLine = statement.EndLine;
            if (explicitEngine is not null)
            {
                result[statement.Ordinal] = explicitEngine;
            }
        }

        return result;
    }

    private static ContextDeclaration? TryGetEligibleSidecar(
        IReadOnlyDictionary<int, ContextDeclaration> sidecarDeclarations,
        IReadOnlySet<int> ambiguousSidecarOrdinals,
        int statementOrdinal)
    {
        return !ambiguousSidecarOrdinals.Contains(statementOrdinal)
            && sidecarDeclarations.TryGetValue(statementOrdinal, out var sidecar)
            ? sidecar
            : null;
    }

    private static void AddUnattachedSidecarStepGaps(
        ScanManifest manifest,
        string sqlRelativePath,
        IReadOnlyDictionary<int, ContextDeclaration> sidecarDeclarations,
        int statementCount,
        ICollection<CodeFact> facts)
    {
        foreach (var entry in sidecarDeclarations
            .Where(item => item.Key < 1 || item.Key > statementCount)
            .OrderBy(item => item.Key))
        {
            var sidecarPath = entry.Value.EvidencePath ?? (sqlRelativePath + SidecarSuffix);
            facts.Add(CreateGap(
                manifest,
                sidecarPath,
                entry.Value.EvidenceStartLine ?? 1,
                entry.Value.EvidenceEndLine ?? 1,
                entry.Key,
                "unattached-context-sidecar-step",
                "reduced"));
        }
    }

    // When standalone GO splitting changes statement boundaries relative to the legacy
    // semicolon-only splitter, a v1 sidecar binding by statementOrdinal cannot prove which
    // statement was intended unless the ordinal maps 1-to-1 to the same source span.
    private static HashSet<int> FindAmbiguousSidecarOrdinals(
        string text,
        IReadOnlyList<SqlStatement> statements,
        IReadOnlyDictionary<int, ContextDeclaration> sidecarDeclarations)
    {
        var ambiguous = new HashSet<int>();
        if (sidecarDeclarations.Count == 0 || !statements.Any(statement => statement.BatchSeparator))
        {
            return ambiguous;
        }

        var legacyStatements = SplitStatements(text, splitStandaloneGo: false);

        // Single linear O(N + L) sweep: both statement sequences are strictly ordered,
        // disjoint source spans, and standalone GO splitting strictly refines legacy spans.
        var containedCounts = new int[legacyStatements.Count];
        var legacyIndex = 0;
        foreach (var statement in statements)
        {
            while (legacyIndex < legacyStatements.Count
                && legacyStatements[legacyIndex].RawStart + legacyStatements[legacyIndex].RawLength <= statement.RawStart)
            {
                legacyIndex++;
            }

            if (legacyIndex < legacyStatements.Count && IsSpanContained(statement, legacyStatements[legacyIndex]))
            {
                containedCounts[legacyIndex]++;
            }
        }

        foreach (var ordinal in sidecarDeclarations.Keys)
        {
            if (ordinal < 1 || ordinal > statements.Count)
            {
                continue;
            }

            if (ordinal > legacyStatements.Count)
            {
                ambiguous.Add(ordinal);
                continue;
            }

            var current = statements[ordinal - 1];
            var legacy = legacyStatements[ordinal - 1];
            if (!IsSpanContained(current, legacy) || containedCounts[ordinal - 1] != 1)
            {
                ambiguous.Add(ordinal);
            }
        }

        return ambiguous;
    }

    private static void AddAmbiguousSidecarOrdinalGaps(
        ScanManifest manifest,
        string sqlRelativePath,
        IReadOnlyDictionary<int, ContextDeclaration> sidecarDeclarations,
        IReadOnlySet<int> ambiguousOrdinals,
        ICollection<CodeFact> facts)
    {
        foreach (var ordinal in ambiguousOrdinals.OrderBy(value => value))
        {
            var declaration = sidecarDeclarations[ordinal];
            var sidecarPath = declaration.EvidencePath ?? (sqlRelativePath + SidecarSuffix);
            facts.Add(CreateGap(
                manifest,
                sidecarPath,
                declaration.EvidenceStartLine ?? 1,
                declaration.EvidenceEndLine ?? 1,
                ordinal,
                "ambiguous-context-sidecar-ordinal",
                "reduced"));
        }
    }

    private static bool IsSpanContained(SqlStatement inner, SqlStatement outer) =>
        inner.RawStart >= outer.RawStart
        && inner.RawStart + inner.RawLength <= outer.RawStart + outer.RawLength;

    // The one directive a statement can have. Directive lines are unique, so at most the line
    // between the previous statement and this statement's first token can match: a directive
    // written after another statement's text does not reach the statement that follows it.
    private static ContextDirective? MatchingDirective(
        IReadOnlyList<ContextDirective> directives,
        SqlStatement statement,
        int previousEndLine) =>
        directives.FirstOrDefault(item => item.Line > previousEndLine && item.Line == statement.StartLine - 1);

    /// <summary>
    /// A directive scopes exactly one statement: the first that starts on the next line, and
    /// only when no earlier statement ends on the directive's own line. Any other directive,
    /// including the upper lines of a stack, declares intent that was not applied.
    /// </summary>
    private static void AddUnattachedDirectiveGaps(
        ScanManifest manifest,
        string relativePath,
        IReadOnlyList<ContextDirective> directives,
        IReadOnlySet<int> attachedDirectiveLines,
        ICollection<CodeFact> facts)
    {
        foreach (var directive in directives.Where(item => !attachedDirectiveLines.Contains(item.Line)))
        {
            facts.Add(CreateGap(
                manifest,
                relativePath,
                directive.Line,
                directive.Line,
                0,
                "unattached-context-directive",
                "reduced"));
        }
    }

    // The explicit engine of one statement: the sidecar's when it declares one, else the
    // directive's. Contradicting layers are not a valid declaration and stay unresolved.
    private static SqlEngineEvidence.ExplicitEngine? ExplicitEngine(ContextDirective? directive, ContextDeclaration? sidecar)
    {
        var directiveEngine = directive is not null && directive.Declaration.DeclaredFields.Contains("engineFamily")
            ? directive.Declaration.EngineFamily
            : null;
        var sidecarEngine = sidecar is not null && sidecar.DeclaredFields.Contains("engineFamily")
            ? sidecar.EngineFamily
            : null;
        if (directiveEngine is null && sidecarEngine is null)
        {
            return null;
        }

        var valid = directiveEngine is null
            || sidecarEngine is null
            || !FieldConflicts(directive!.Declaration, sidecar!, "engineFamily", directiveEngine, sidecarEngine);
        return new SqlEngineEvidence.ExplicitEngine(sidecarEngine ?? directiveEngine!, valid);
    }

    private static ContextDeclaration Classify(string structuralText, SqlEngineEvidence.Assessment engine)
    {
        var normalized = structuralText.ToUpperInvariant();
        if (normalized.StartsWith("CREATE EXTENSION ", StringComparison.Ordinal))
        {
            return Context(engine, "admin", "admin", "extension", "manual", "extension-setup", ["create-extension"]);
        }

        if (normalized.StartsWith("CREATE SERVER ", StringComparison.Ordinal))
        {
            return Context(engine, "unknown", "unknown", "unspecified", "manual", "fdw-server-setup", ["create-server"]);
        }

        if (normalized.StartsWith("CREATE USER MAPPING ", StringComparison.Ordinal))
        {
            return Context(engine, "unknown", "unknown", "unspecified", "manual", "user-mapping", ["create-user-mapping"], ["secret-owner-review"]);
        }

        if (normalized.StartsWith("IMPORT FOREIGN SCHEMA ", StringComparison.Ordinal))
        {
            return Context(engine, "unknown", "unknown", "archive", "manual", "schema-import", ["import-schema"]);
        }

        if (normalized.StartsWith("CREATE FOREIGN TABLE ", StringComparison.Ordinal))
        {
            return Context(engine, "unknown", "unknown", "archive", "manual", "foreign-table-setup", ["create-foreign-table"]);
        }

        if (normalized.StartsWith("GRANT ", StringComparison.Ordinal)
            || normalized.StartsWith("REVOKE ", StringComparison.Ordinal)
            || normalized.StartsWith("ALTER DEFAULT PRIVILEGES ", StringComparison.Ordinal)
            || normalized.StartsWith("ALTER ROLE ", StringComparison.Ordinal))
        {
            return Context(engine, "unknown", "unknown", "unspecified", "manual", "grant-permission", ["grant-permission"]);
        }

        if (normalized.StartsWith("CREATE PUBLICATION ", StringComparison.Ordinal))
        {
            return Context(engine, "source", "source-data", "application", "manual", "publication-setup", ["create-publication"]);
        }

        if (normalized.StartsWith("CREATE SUBSCRIPTION ", StringComparison.Ordinal))
        {
            return Context(engine, "archive-target", "archive-data", "archive", "manual", "subscription-setup", ["create-subscription"], ["secret-owner-review"]);
        }

        if (normalized.StartsWith("SELECT CRON.SCHEDULE", StringComparison.Ordinal)
            || normalized.StartsWith("SELECT CRON.SCHEDULE_IN_DATABASE", StringComparison.Ordinal)
            || normalized.StartsWith("SELECT CRON.UNSCHEDULE", StringComparison.Ordinal))
        {
            return Context(engine, "unknown", "unknown", "unspecified", "scheduled", "scheduled-job", ["schedule-job"]);
        }

        if (normalized.StartsWith("SELECT ", StringComparison.Ordinal)
            || normalized.StartsWith("SHOW ", StringComparison.Ordinal)
            || normalized.StartsWith("EXPLAIN ", StringComparison.Ordinal))
        {
            return Context(engine, "unknown", "unknown", "unspecified", "validation-only", "validation-query", ["validate-state"]);
        }

        if (normalized.StartsWith("DROP ", StringComparison.Ordinal)
            || normalized.StartsWith("TRUNCATE ", StringComparison.Ordinal)
            || normalized.StartsWith("DELETE ", StringComparison.Ordinal))
        {
            return Context(engine, "unknown", "unknown", "unspecified", "manual", "destructive-operation", ["destructive-operation-review"], ["owner-review"]);
        }

        // The step kind is unknown, but observed syntax is still engine evidence: an
        // unrecognized PostgreSQL-distinctive statement keeps its inferred engine.
        return new ContextDeclaration(engine.EngineFamily, "unknown", "unknown", "unspecified", "unknown", "unknown-sql-step", [], ["owner-review"], false, AllContextFields(), engine.Evidence, engine.Markers);
    }

    private static ContextDeclaration Context(
        SqlEngineEvidence.Assessment engine,
        string server,
        string database,
        string schema,
        string mode,
        string stepKind,
        IReadOnlyList<string> capabilities,
        IReadOnlyList<string>? stops = null)
    {
        var stopConditions = new HashSet<string>(stops ?? [], StringComparer.Ordinal)
        {
            "verify-active-connection"
        };
        if (server == "unknown")
        {
            stopConditions.Add("verify-server-role");
        }
        if (database == "unknown")
        {
            stopConditions.Add("verify-database-context");
        }

        return new ContextDeclaration(
            engine.EngineFamily,
            server,
            database,
            schema,
            mode,
            stepKind,
            capabilities,
            stopConditions.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            true,
            AllContextFields(),
            engine.Evidence,
            engine.Markers);
    }

    internal static IReadOnlyList<SqlStatement> SplitStatements(string text) =>
        SplitStatements(text, splitStandaloneGo: true);

    private static IReadOnlyList<SqlStatement> SplitStatements(string text, bool splitStandaloneGo)
    {
        var result = new List<SqlStatement>();
        var startIndex = 0;
        var startLine = 1;
        var line = 1;
        var state = LexState.Normal;
        var inIdentifier = false;
        var blockCommentDepth = 0;
        var brackets = new BracketIdentifierTracker();
        string? dollarTag = null;
        var pendingBatchSeparator = false;

        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            var next = index + 1 < text.Length ? text[index + 1] : '\0';
            if (current == '\n')
            {
                line++;
            }

            switch (state)
            {
                case LexState.LineComment:
                    if (current == '\n') state = LexState.Normal;
                    continue;
                case LexState.BlockComment:
                    if (current == '/' && next == '*')
                    {
                        blockCommentDepth++;
                        index++;
                    }
                    else if (current == '*' && next == '/')
                    {
                        blockCommentDepth--;
                        index++;
                        if (blockCommentDepth == 0)
                        {
                            state = LexState.Normal;
                        }
                    }
                    continue;
                case LexState.SingleQuote:
                    if (current == '\'' && next == '\'')
                    {
                        index++;
                    }
                    else if (current == '\'')
                    {
                        state = LexState.Normal;
                    }
                    continue;
                case LexState.DoubleQuote:
                    if (current == '"' && next == '"')
                    {
                        index++;
                    }
                    else if (current == '"')
                    {
                        state = LexState.Normal;
                    }
                    continue;
                case LexState.BracketIdentifier:
                    if (current == ']' && next == ']')
                    {
                        index++;
                    }
                    else if (current == ']')
                    {
                        state = LexState.Normal;
                    }
                    continue;
                case LexState.DollarQuote:
                    if (dollarTag is not null && text.AsSpan(index).StartsWith(dollarTag, StringComparison.Ordinal))
                    {
                        index += dollarTag.Length - 1;
                        state = LexState.Normal;
                        dollarTag = null;
                    }
                    continue;
            }

            if (splitStandaloneGo
                && (index == 0 || text[index - 1] == '\n')
                && TryMatchStandaloneGoLine(text, index, out var goLineEnd, out var nextLineStart))
            {
                var segmentEnd = index;
                if (segmentEnd > startIndex && text[segmentEnd - 1] == '\n')
                {
                    segmentEnd--;
                    if (segmentEnd > startIndex && text[segmentEnd - 1] == '\r')
                    {
                        segmentEnd--;
                    }
                }

                if (segmentEnd > startIndex)
                {
                    AddStatement(
                        result,
                        text,
                        startIndex,
                        segmentEnd - startIndex,
                        startLine,
                        segmentEndLine: null,
                        lexicallyComplete: true,
                        batchSeparator: true);
                }

                pendingBatchSeparator = true;
                brackets.Reset();
                inIdentifier = false;
                if (nextLineStart > goLineEnd)
                {
                    line++;
                }

                startIndex = nextLineStart;
                startLine = line;
                index = nextLineStart - 1;
                continue;
            }

            if (inIdentifier && IsIdentifierPart(current))
            {
                brackets.OnNormalChar(text, index, current);
                continue;
            }
            if (current == '-' && next == '-')
            {
                brackets.OnCommentStart(text, index);
                state = LexState.LineComment;
                inIdentifier = false;
                index++;
                continue;
            }
            if (current == '/' && next == '*')
            {
                brackets.OnCommentStart(text, index);
                state = LexState.BlockComment;
                inIdentifier = false;
                blockCommentDepth = 1;
                index++;
                continue;
            }
            if (current == '\'')
            {
                brackets.OnSingleOrDollarQuoteStart(text, index);
                state = LexState.SingleQuote;
                inIdentifier = false;
                continue;
            }
            if (current == '"')
            {
                brackets.OnDoubleQuoteStart(text, index);
                state = LexState.DoubleQuote;
                inIdentifier = false;
                continue;
            }
            if (current == '[')
            {
                inIdentifier = false;
                if (brackets.TryEnterBracketIdentifier(text, index))
                {
                    state = LexState.BracketIdentifier;
                }
                continue;
            }
            if (current == '$' && TryReadDollarTag(text, index, out var tag))
            {
                brackets.OnSingleOrDollarQuoteStart(text, index);
                state = LexState.DollarQuote;
                inIdentifier = false;
                dollarTag = tag;
                index += tag.Length - 1;
                continue;
            }
            if (current != ';')
            {
                brackets.OnNormalChar(text, index, current);
                inIdentifier = IsIdentifierStart(current);
                continue;
            }

            brackets.Reset();
            inIdentifier = false;
            if (AddStatement(result, text, startIndex, index + 1 - startIndex, startLine, line, lexicallyComplete: true, batchSeparator: pendingBatchSeparator))
            {
                pendingBatchSeparator = false;
            }
            startIndex = index + 1;
            startLine = line;
        }

        if (startIndex < text.Length)
        {
            if (AddStatement(result, text, startIndex, text.Length - startIndex, startLine, line, lexicallyComplete: state == LexState.Normal, batchSeparator: pendingBatchSeparator))
            {
                pendingBatchSeparator = false;
            }
        }

        if (pendingBatchSeparator && result.Count > 0 && !result[^1].BatchSeparator)
        {
            result[^1] = result[^1] with { BatchSeparator = true };
        }

        return result;
    }

    private static bool AddStatement(
        ICollection<SqlStatement> statements,
        string text,
        int rawStart,
        int rawLength,
        int segmentStartLine,
        int? segmentEndLine,
        bool lexicallyComplete,
        bool batchSeparator)
    {
        var raw = text.Substring(rawStart, rawLength);
        var structural = StructuralText(raw, out var dollarQuoted);
        if (string.IsNullOrWhiteSpace(structural))
        {
            return false;
        }

        var tokenStartLine = FindFirstSqlTokenLine(raw, segmentStartLine);
        var resolvedEndLine = segmentEndLine ?? FindLastSqlTokenLine(raw, segmentStartLine);
        statements.Add(new SqlStatement(
            statements.Count + 1,
            tokenStartLine,
            Math.Max(tokenStartLine, resolvedEndLine),
            CollapseWhitespace(structural),
            rawStart,
            rawLength,
            lexicallyComplete,
            dollarQuoted,
            batchSeparator || SqlEngineEvidence.IsBatchSeparator(structural)));
        return true;
    }

    private static bool TryMatchStandaloneGoLine(string text, int lineStart, out int lineEnd, out int nextLineStart)
    {
        lineEnd = lineStart;
        nextLineStart = lineStart;
        var cursor = SkipHorizontalTrivia(text, lineStart);
        if (cursor + 1 >= text.Length
            || (text[cursor] is not ('G' or 'g'))
            || (text[cursor + 1] is not ('O' or 'o')))
        {
            return false;
        }

        cursor += 2;
        if (cursor < text.Length && IsIdentifierChar(text[cursor]))
        {
            return false;
        }

        cursor = SkipHorizontalTrivia(text, cursor);
        if (cursor + 1 < text.Length && text[cursor] == '-' && text[cursor + 1] == '-')
        {
            cursor += 2;
            while (cursor < text.Length && text[cursor] is not '\r' and not '\n')
            {
                cursor++;
            }
        }

        if (cursor < text.Length && text[cursor] == '\r')
        {
            cursor++;
        }

        if (cursor < text.Length && text[cursor] != '\n')
        {
            return false;
        }

        lineEnd = cursor;
        nextLineStart = cursor < text.Length && text[cursor] == '\n' ? cursor + 1 : cursor;
        return true;
    }

    private static int SkipHorizontalTrivia(string text, int cursor)
    {
        while (cursor < text.Length)
        {
            if (text[cursor] is ' ' or '\t')
            {
                cursor++;
                continue;
            }

            if (cursor + 1 < text.Length && text[cursor] == '/' && text[cursor + 1] == '*')
            {
                var probe = cursor + 2;
                var depth = 1;
                var closed = false;
                while (probe < text.Length && text[probe] is not '\r' and not '\n')
                {
                    if (probe + 1 < text.Length && text[probe] == '/' && text[probe + 1] == '*')
                    {
                        depth++;
                        probe += 2;
                        continue;
                    }
                    if (probe + 1 < text.Length && text[probe] == '*' && text[probe + 1] == '/')
                    {
                        depth--;
                        probe += 2;
                        if (depth == 0)
                        {
                            cursor = probe;
                            closed = true;
                            break;
                        }
                        continue;
                    }
                    probe++;
                }
                if (closed)
                {
                    continue;
                }
            }

            break;
        }

        return cursor;
    }

    private static bool IsIdentifierChar(char ch) =>
        char.IsLetterOrDigit(ch) || ch is '_' or '$' or '#' or '@';

    /// <summary>
    /// Tracks preceding non-trivia tokens and non-identifier bracket depth so <c>[</c> enters
    /// <see cref="LexState.BracketIdentifier"/> for T-SQL delimited identifiers and spaced
    /// aliases (such as <c>SUM(Amount) [Customer's Total]</c>), while keeping PostgreSQL array
    /// constructors (<c>ARRAY [...]</c>, <c>ARRAY [[...]]</c>), adjacent subscripts
    /// (<c>matrix[idx[1]]</c>), empty array types (<c>text []</c>), and spaced nested or
    /// string-keyed subscripts (<c>matrix [idx[1]]</c>, <c>doc [']']</c>) in normal state.
    /// </summary>
    private struct BracketIdentifierTracker
    {
        private bool _allowBracketIdentifier;
        private bool _afterDot;
        private bool _hadTriviaSinceLastToken;
        private bool _lastTokenWasArray;
        private int _bracketExpressionDepth;
        private int _wordStart;
        private int _lastCloseBracketIndex;

        public BracketIdentifierTracker()
        {
            _allowBracketIdentifier = true;
            _afterDot = false;
            _hadTriviaSinceLastToken = false;
            _lastTokenWasArray = false;
            _bracketExpressionDepth = 0;
            _wordStart = -1;
            _lastCloseBracketIndex = -2;
        }

        public void Reset()
        {
            _allowBracketIdentifier = true;
            _afterDot = false;
            _hadTriviaSinceLastToken = false;
            _lastTokenWasArray = false;
            _bracketExpressionDepth = 0;
            _wordStart = -1;
        }

        public void OnCommentStart(string text, int index)
        {
            FlushWord(text, index);
            _hadTriviaSinceLastToken = true;
        }

        public void OnSingleOrDollarQuoteStart(string text, int index)
        {
            FlushWord(text, index);
            _allowBracketIdentifier = true;
            _afterDot = false;
            _hadTriviaSinceLastToken = false;
            _lastTokenWasArray = false;
        }

        public void OnDoubleQuoteStart(string text, int index)
        {
            FlushWord(text, index);
            _allowBracketIdentifier = false;
            _afterDot = false;
            _hadTriviaSinceLastToken = false;
            _lastTokenWasArray = false;
        }

        public bool TryEnterBracketIdentifier(string text, int index)
        {
            FlushWord(text, index);
            var isEmptyBrackets = index + 1 < text.Length && text[index + 1] == ']';
            if (_bracketExpressionDepth == 0
                && !isEmptyBrackets
                && (_allowBracketIdentifier
                    || (_hadTriviaSinceLastToken
                        && !_lastTokenWasArray
                        && IsSpacedBracketIdentifier(text, index))))
            {
                _allowBracketIdentifier = false;
                _afterDot = false;
                _hadTriviaSinceLastToken = false;
                _lastTokenWasArray = false;
                return true;
            }

            _bracketExpressionDepth++;
            _allowBracketIdentifier = false;
            _afterDot = false;
            _hadTriviaSinceLastToken = false;
            _lastTokenWasArray = false;
            return false;
        }

        public void OnNormalChar(string text, int index, char current)
        {
            if (IsIdentifierChar(current))
            {
                if (_wordStart < 0)
                {
                    _wordStart = index;
                }
                return;
            }

            FlushWord(text, index);
            if (char.IsWhiteSpace(current))
            {
                _hadTriviaSinceLastToken = true;
                return;
            }

            if (current == ';')
            {
                Reset();
                return;
            }

            if (current == ']')
            {
                if (_bracketExpressionDepth > 0)
                {
                    _bracketExpressionDepth--;
                }
                _allowBracketIdentifier = false;
                _afterDot = false;
                _hadTriviaSinceLastToken = false;
                _lastTokenWasArray = false;
                return;
            }

            if (current == ')')
            {
                _allowBracketIdentifier = false;
                _afterDot = false;
                _hadTriviaSinceLastToken = false;
                _lastTokenWasArray = false;
                return;
            }

            _allowBracketIdentifier = true;
            _afterDot = current == '.';
            _hadTriviaSinceLastToken = false;
            _lastTokenWasArray = false;
        }

        private void FlushWord(string text, int endIndex)
        {
            if (_wordStart < 0)
            {
                return;
            }

            var word = text.AsSpan(_wordStart, endIndex - _wordStart);
            _wordStart = -1;
            _hadTriviaSinceLastToken = false;
            _lastTokenWasArray = !_afterDot && word.Equals("ARRAY", StringComparison.OrdinalIgnoreCase);
            _allowBracketIdentifier = IsAllAsciiDigits(word)
                || (!_afterDot && SqlEngineEvidence.IsOperandIntroducingKeyword(word));
            _afterDot = false;
        }

        private bool IsSpacedBracketIdentifier(string text, int openIndex)
        {
            if (_lastCloseBracketIndex == -2)
            {
                _lastCloseBracketIndex = text.LastIndexOf(']');
            }

            if (openIndex >= _lastCloseBracketIndex)
            {
                return false;
            }

            var nestedOpen = 0;
            var inQuote = false;
            for (var i = openIndex + 1; i <= _lastCloseBracketIndex; i++)
            {
                var ch = text[i];
                var next = i + 1 < text.Length ? text[i + 1] : '\0';

                if (inQuote)
                {
                    if (ch == '\'' && next == '\'')
                    {
                        i++;
                        continue;
                    }
                    if (ch == '\'')
                    {
                        inQuote = false;
                        continue;
                    }
                    if (ch == ']')
                    {
                        if (HasClosingQuoteForSubscript(text, i + 1))
                        {
                            return false;
                        }

                        inQuote = false;
                    }
                    else
                    {
                        continue;
                    }
                }
                else if (ch == '\'' && CanOpenSubscriptStringLiteral(text, openIndex, i))
                {
                    inQuote = true;
                    continue;
                }

                if (ch == '[')
                {
                    nestedOpen++;
                    continue;
                }

                if (ch == ']')
                {
                    var runEnd = i + 1;
                    while (runEnd < text.Length && text[runEnd] == ']')
                    {
                        runEnd++;
                    }
                    var runLength = runEnd - i;

                    if (nestedOpen > 0)
                    {
                        if (runLength >= nestedOpen + 1)
                        {
                            return false;
                        }

                        nestedOpen -= runLength;
                        i = runEnd - 1;
                        continue;
                    }

                    if ((runLength & 1) == 1)
                    {
                        return true;
                    }

                    i = runEnd - 1;
                }
            }

            return false;
        }

        private static bool CanOpenSubscriptStringLiteral(string text, int openIndex, int quoteIndex)
        {
            if (quoteIndex == openIndex + 1)
            {
                return true;
            }

            var prev = text[quoteIndex - 1];
            if (!IsIdentifierChar(prev))
            {
                return true;
            }

            return prev is 'E' or 'e' or 'B' or 'b' or 'X' or 'x' or 'N' or 'n'
                && (quoteIndex - 2 == openIndex || !IsIdentifierChar(text[quoteIndex - 2]));
        }

        private static bool HasClosingQuoteForSubscript(string text, int startIndex)
        {
            for (var i = startIndex; i < text.Length; i++)
            {
                var ch = text[i];
                if (ch is '\n' or ';')
                {
                    return false;
                }

                if (ch != '\'')
                {
                    continue;
                }

                if (i + 1 < text.Length && text[i + 1] == '\'')
                {
                    i++;
                    continue;
                }

                var afterQuote = i + 1;
                while (afterQuote < text.Length && text[afterQuote] is ' ' or '\t')
                {
                    afterQuote++;
                }

                return afterQuote < text.Length && text[afterQuote] is ']' or ':' or ',' or ')' or '|';
            }

            return false;
        }

        private static bool IsAllAsciiDigits(ReadOnlySpan<char> word)
        {
            if (word.IsEmpty)
            {
                return false;
            }

            foreach (var ch in word)
            {
                if (ch is < '0' or > '9')
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static int FindLastSqlTokenLine(string text, int segmentStartLine)
    {
        var line = Math.Max(1, segmentStartLine);
        var lastTokenLine = line;
        var state = LexState.Normal;
        var inIdentifier = false;
        var blockCommentDepth = 0;
        var brackets = new BracketIdentifierTracker();
        string? dollarTag = null;

        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            var next = index + 1 < text.Length ? text[index + 1] : '\0';
            if (current == '\n')
            {
                line++;
            }

            switch (state)
            {
                case LexState.LineComment:
                    if (current == '\n') state = LexState.Normal;
                    continue;
                case LexState.BlockComment:
                    if (current == '/' && next == '*')
                    {
                        blockCommentDepth++;
                        index++;
                    }
                    else if (current == '*' && next == '/')
                    {
                        blockCommentDepth--;
                        index++;
                        if (blockCommentDepth == 0)
                        {
                            state = LexState.Normal;
                        }
                    }
                    continue;
                case LexState.SingleQuote:
                    if (current == '\'' && next == '\'')
                    {
                        index++;
                    }
                    else if (current == '\'')
                    {
                        lastTokenLine = line;
                        state = LexState.Normal;
                    }
                    continue;
                case LexState.DoubleQuote:
                    if (current == '"' && next == '"')
                    {
                        index++;
                    }
                    else if (current == '"')
                    {
                        lastTokenLine = line;
                        state = LexState.Normal;
                    }
                    continue;
                case LexState.BracketIdentifier:
                    if (current == ']' && next == ']')
                    {
                        index++;
                    }
                    else if (current == ']')
                    {
                        lastTokenLine = line;
                        state = LexState.Normal;
                    }
                    continue;
                case LexState.DollarQuote:
                    if (dollarTag is not null && text.AsSpan(index).StartsWith(dollarTag, StringComparison.Ordinal))
                    {
                        lastTokenLine = line;
                        index += dollarTag.Length - 1;
                        state = LexState.Normal;
                        dollarTag = null;
                    }
                    continue;
            }

            if (inIdentifier && IsIdentifierPart(current))
            {
                brackets.OnNormalChar(text, index, current);
                lastTokenLine = line;
                continue;
            }
            if (current == '-' && next == '-')
            {
                brackets.OnCommentStart(text, index);
                state = LexState.LineComment;
                inIdentifier = false;
                index++;
                continue;
            }
            if (current == '/' && next == '*')
            {
                brackets.OnCommentStart(text, index);
                state = LexState.BlockComment;
                inIdentifier = false;
                blockCommentDepth = 1;
                index++;
                continue;
            }
            if (current == '\'')
            {
                brackets.OnSingleOrDollarQuoteStart(text, index);
                lastTokenLine = line;
                state = LexState.SingleQuote;
                inIdentifier = false;
                continue;
            }
            if (current == '"')
            {
                brackets.OnDoubleQuoteStart(text, index);
                lastTokenLine = line;
                state = LexState.DoubleQuote;
                inIdentifier = false;
                continue;
            }
            if (current == '[')
            {
                lastTokenLine = line;
                inIdentifier = false;
                if (brackets.TryEnterBracketIdentifier(text, index))
                {
                    state = LexState.BracketIdentifier;
                }
                continue;
            }
            if (current == '$' && TryReadDollarTag(text, index, out var tag))
            {
                brackets.OnSingleOrDollarQuoteStart(text, index);
                lastTokenLine = line;
                state = LexState.DollarQuote;
                inIdentifier = false;
                dollarTag = tag;
                index += tag.Length - 1;
                continue;
            }
            brackets.OnNormalChar(text, index, current);
            inIdentifier = IsIdentifierStart(current);
            if (!char.IsWhiteSpace(current))
            {
                lastTokenLine = line;
            }
        }

        return lastTokenLine;
    }

    private static int FindFirstSqlTokenLine(string text, int segmentStartLine)
    {
        var line = Math.Max(1, segmentStartLine);
        var index = 0;
        while (index < text.Length)
        {
            if (char.IsWhiteSpace(text[index]))
            {
                if (text[index] == '\n') line++;
                index++;
                continue;
            }

            if (index + 1 < text.Length && text[index] == '-' && text[index + 1] == '-')
            {
                index += 2;
                while (index < text.Length && text[index] != '\n') index++;
                continue;
            }

            if (index + 1 < text.Length && text[index] == '/' && text[index + 1] == '*')
            {
                index += 2;
                var depth = 1;
                while (index < text.Length)
                {
                    if (text[index] == '\n') line++;
                    if (index + 1 < text.Length && text[index] == '/' && text[index + 1] == '*')
                    {
                        depth++;
                        index += 2;
                        continue;
                    }
                    if (index + 1 < text.Length && text[index] == '*' && text[index + 1] == '/')
                    {
                        depth--;
                        index += 2;
                        if (depth == 0)
                        {
                            break;
                        }
                        continue;
                    }
                    index++;
                }
                continue;
            }

            return line;
        }

        return line;
    }

    private static string StructuralText(string text, out bool dollarQuoted)
    {
        var builder = new StringBuilder(text.Length);
        var state = LexState.Normal;
        var inIdentifier = false;
        var blockCommentDepth = 0;
        var brackets = new BracketIdentifierTracker();
        string? dollarTag = null;
        dollarQuoted = false;
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            var next = index + 1 < text.Length ? text[index + 1] : '\0';
            if (state == LexState.LineComment)
            {
                if (current == '\n')
                {
                    state = LexState.Normal;
                    builder.Append('\n');
                }
                continue;
            }
            if (state == LexState.BlockComment)
            {
                if (current == '\n')
                {
                    builder.Append('\n');
                }
                if (current == '/' && next == '*')
                {
                    blockCommentDepth++;
                    index++;
                }
                else if (current == '*' && next == '/')
                {
                    blockCommentDepth--;
                    index++;
                    if (blockCommentDepth == 0)
                    {
                        state = LexState.Normal;
                        builder.Append(' ');
                    }
                }
                continue;
            }
            if (state == LexState.SingleQuote)
            {
                if (current == '\'' && next == '\'') index++;
                else if (current == '\'') state = LexState.Normal;
                continue;
            }
            if (state == LexState.DoubleQuote)
            {
                if (current == '"' && next == '"') index++;
                else if (current == '"') state = LexState.Normal;
                continue;
            }
            if (state == LexState.BracketIdentifier)
            {
                if (current == ']' && next == ']')
                {
                    builder.Append("]]");
                    index++;
                }
                else if (current == ']')
                {
                    builder.Append(']');
                    state = LexState.Normal;
                }
                else if (current is '\r' or '\n')
                {
                    builder.Append(' ');
                }
                else
                {
                    builder.Append(current);
                }
                continue;
            }
            if (state == LexState.DollarQuote)
            {
                if (dollarTag is not null && text.AsSpan(index).StartsWith(dollarTag, StringComparison.Ordinal))
                {
                    index += dollarTag.Length - 1;
                    state = LexState.Normal;
                    dollarTag = null;
                }
                continue;
            }

            if (inIdentifier && IsIdentifierPart(current))
            {
                brackets.OnNormalChar(text, index, current);
                builder.Append(current);
            }
            else if (current == '-' && next == '-')
            {
                brackets.OnCommentStart(text, index);
                state = LexState.LineComment;
                inIdentifier = false;
                index++;
            }
            else if (current == '/' && next == '*')
            {
                brackets.OnCommentStart(text, index);
                state = LexState.BlockComment;
                inIdentifier = false;
                blockCommentDepth = 1;
                builder.Append(' ');
                index++;
            }
            else if (current == '\'')
            {
                brackets.OnSingleOrDollarQuoteStart(text, index);
                state = LexState.SingleQuote;
                inIdentifier = false;
                builder.Append(" ? ");
            }
            else if (current == '"')
            {
                brackets.OnDoubleQuoteStart(text, index);
                state = LexState.DoubleQuote;
                inIdentifier = false;
                builder.Append(" ? ");
            }
            else if (current == '[')
            {
                inIdentifier = false;
                if (brackets.TryEnterBracketIdentifier(text, index))
                {
                    state = LexState.BracketIdentifier;
                }
                builder.Append(current);
            }
            else if (current == '$' && TryReadDollarTag(text, index, out var tag))
            {
                brackets.OnSingleOrDollarQuoteStart(text, index);
                state = LexState.DollarQuote;
                inIdentifier = false;
                dollarTag = tag;
                dollarQuoted = true;
                builder.Append(" ? ");
                index += tag.Length - 1;
            }
            else
            {
                brackets.OnNormalChar(text, index, current);
                inIdentifier = IsIdentifierStart(current);
                builder.Append(current);
            }
        }

        return builder.ToString();
    }

    private static bool IsIdentifierStart(char ch) =>
        char.IsLetter(ch) || ch == '_' || char.IsSurrogate(ch);

    private static bool IsIdentifierPart(char ch) =>
        char.IsLetterOrDigit(ch)
        || ch is '_' or '$'
        || char.IsSurrogate(ch)
        || CharUnicodeInfo.GetUnicodeCategory(ch) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.EnclosingMark;

    private static bool TryReadDollarTag(string text, int index, out string tag)
    {
        tag = string.Empty;
        var end = index + 1;
        while (end < text.Length && text[end] != '$')
        {
            var ch = text[end];
            if (end == index + 1 ? !(char.IsLetter(ch) || ch == '_') : !(char.IsLetterOrDigit(ch) || ch == '_'))
            {
                return false;
            }
            end++;
        }
        if (end >= text.Length || text[end] != '$')
        {
            return false;
        }

        tag = text[index..(end + 1)];
        return true;
    }

    private static bool ExplicitFieldsConflict(ContextDeclaration declaration, ContextDeclaration other)
    {
        return FieldConflicts(declaration, other, "engineFamily", declaration.EngineFamily, other.EngineFamily)
            || FieldConflicts(declaration, other, "serverRole", declaration.ServerRole, other.ServerRole)
            || FieldConflicts(declaration, other, "databaseRole", declaration.DatabaseRole, other.DatabaseRole)
            || FieldConflicts(declaration, other, "schemaRole", declaration.SchemaRole, other.SchemaRole)
            || FieldConflicts(declaration, other, "executionMode", declaration.ExecutionMode, other.ExecutionMode)
            || FieldConflicts(declaration, other, "stepKind", declaration.StepKind, other.StepKind);
    }

    private static bool DeclarationLayersConflict(ContextDeclaration declaration, ContextDeclaration other)
    {
        return ExplicitFieldsConflict(declaration, other)
            || CollectionFieldConflicts(declaration, other, "requiredCapabilities", declaration.RequiredCapabilities, other.RequiredCapabilities)
            || CollectionFieldConflicts(declaration, other, "stopConditions", declaration.StopConditions, other.StopConditions);
    }

    private static bool FieldConflicts(
        ContextDeclaration declaration,
        ContextDeclaration other,
        string field,
        string left,
        string right)
    {
        return declaration.DeclaredFields.Contains(field)
            && other.DeclaredFields.Contains(field)
            && left is not "unknown" and not "unspecified" and not "unknown-sql-step"
            && right is not "unknown" and not "unspecified"
            && right is not "unknown-sql-step"
            && !string.Equals(left, right, StringComparison.Ordinal);
    }

    private static bool CollectionFieldConflicts(
        ContextDeclaration declaration,
        ContextDeclaration other,
        string field,
        IReadOnlyList<string> left,
        IReadOnlyList<string> right)
    {
        return declaration.DeclaredFields.Contains(field)
            && other.DeclaredFields.Contains(field)
            && !left.OrderBy(value => value, StringComparer.Ordinal)
                .SequenceEqual(right.OrderBy(value => value, StringComparer.Ordinal), StringComparer.Ordinal);
    }

    private static ContextDeclaration MergeDeclarations(ContextDeclaration source, ContextDeclaration? overlay)
    {
        if (overlay is null)
        {
            return source;
        }

        return new ContextDeclaration(
            Overlay("engineFamily", source.EngineFamily, overlay),
            Overlay("serverRole", source.ServerRole, overlay),
            Overlay("databaseRole", source.DatabaseRole, overlay),
            Overlay("schemaRole", source.SchemaRole, overlay),
            Overlay("executionMode", source.ExecutionMode, overlay),
            Overlay("stepKind", source.StepKind, overlay),
            overlay.DeclaredFields.Contains("requiredCapabilities") ? overlay.RequiredCapabilities : source.RequiredCapabilities,
            overlay.DeclaredFields.Contains("stopConditions") ? overlay.StopConditions : source.StopConditions,
            source.IsRecognized || overlay.IsRecognized,
            source.DeclaredFields.Concat(overlay.DeclaredFields).ToHashSet(StringComparer.Ordinal),
            overlay.DeclaredFields.Contains("engineFamily") ? SqlEngineEvidence.Declared : source.EngineEvidence,
            overlay.DialectMarkers.Count > 0 ? overlay.DialectMarkers : source.DialectMarkers,
            overlay.EvidencePath ?? source.EvidencePath,
            overlay.EvidenceStartLine ?? source.EvidenceStartLine,
            overlay.EvidenceEndLine ?? source.EvidenceEndLine);
    }

    private static string Overlay(string field, string source, ContextDeclaration overlay)
    {
        if (!overlay.DeclaredFields.Contains(field))
        {
            return source;
        }

        return field switch
        {
            "engineFamily" => overlay.EngineFamily,
            "serverRole" => overlay.ServerRole,
            "databaseRole" => overlay.DatabaseRole,
            "schemaRole" => overlay.SchemaRole,
            "executionMode" => overlay.ExecutionMode,
            "stepKind" => overlay.StepKind,
            _ => source
        };
    }

    private static IReadOnlySet<string> AllContextFields()
    {
        return new HashSet<string>(
            ["engineFamily", "serverRole", "databaseRole", "schemaRole", "executionMode", "stepKind", "requiredCapabilities", "stopConditions"],
            StringComparer.Ordinal);
    }

    private static string CanonicalDirectiveField(string field)
    {
        return field switch
        {
            "engine" => "engineFamily",
            "server" => "serverRole",
            "database" => "databaseRole",
            "schema" => "schemaRole",
            "mode" => "executionMode",
            "step" => "stepKind",
            "capabilities" => "requiredCapabilities",
            "stops" => "stopConditions",
            _ => field
        };
    }

    internal static IReadOnlyList<(int Line, string Comment)> EnumerateActiveLineComments(string text)
    {
        var comments = new List<(int Line, string Comment)>();
        var state = LexState.Normal;
        var inIdentifier = false;
        var blockCommentDepth = 0;
        var brackets = new BracketIdentifierTracker();
        string? dollarTag = null;
        var line = 1;
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            var next = index + 1 < text.Length ? text[index + 1] : '\0';
            if (current == '\n')
            {
                line++;
            }

            if (state == LexState.BlockComment)
            {
                if (current == '/' && next == '*')
                {
                    blockCommentDepth++;
                    index++;
                }
                else if (current == '*' && next == '/')
                {
                    blockCommentDepth--;
                    index++;
                    if (blockCommentDepth == 0)
                    {
                        state = LexState.Normal;
                    }
                }
                continue;
            }
            if (state == LexState.SingleQuote)
            {
                if (current == '\'' && next == '\'') index++;
                else if (current == '\'') state = LexState.Normal;
                continue;
            }
            if (state == LexState.DoubleQuote)
            {
                if (current == '"' && next == '"') index++;
                else if (current == '"') state = LexState.Normal;
                continue;
            }
            if (state == LexState.BracketIdentifier)
            {
                if (current == ']' && next == ']') index++;
                else if (current == ']') state = LexState.Normal;
                continue;
            }
            if (state == LexState.DollarQuote)
            {
                if (dollarTag is not null && text.AsSpan(index).StartsWith(dollarTag, StringComparison.Ordinal))
                {
                    index += dollarTag.Length - 1;
                    state = LexState.Normal;
                    dollarTag = null;
                }
                continue;
            }

            if ((index == 0 || text[index - 1] == '\n')
                && TryMatchStandaloneGoLine(text, index, out _, out _))
            {
                brackets.Reset();
            }

            if (inIdentifier && IsIdentifierPart(current))
            {
                brackets.OnNormalChar(text, index, current);
            }
            else if (current == '/' && next == '*')
            {
                brackets.OnCommentStart(text, index);
                state = LexState.BlockComment;
                inIdentifier = false;
                blockCommentDepth = 1;
                index++;
            }
            else if (current == '\'')
            {
                brackets.OnSingleOrDollarQuoteStart(text, index);
                state = LexState.SingleQuote;
                inIdentifier = false;
            }
            else if (current == '"')
            {
                brackets.OnDoubleQuoteStart(text, index);
                state = LexState.DoubleQuote;
                inIdentifier = false;
            }
            else if (current == '[')
            {
                inIdentifier = false;
                if (brackets.TryEnterBracketIdentifier(text, index))
                {
                    state = LexState.BracketIdentifier;
                }
            }
            else if (current == '$' && TryReadDollarTag(text, index, out var tag))
            {
                brackets.OnSingleOrDollarQuoteStart(text, index);
                state = LexState.DollarQuote;
                inIdentifier = false;
                dollarTag = tag;
                index += tag.Length - 1;
            }
            else if (current == '-' && next == '-')
            {
                brackets.OnCommentStart(text, index);
                inIdentifier = false;
                var end = text.IndexOf('\n', index + 2);
                if (end < 0)
                {
                    end = text.Length;
                }
                comments.Add((line, text[index..end].TrimEnd('\r')));
                index = end - 1;
            }
            else
            {
                brackets.OnNormalChar(text, index, current);
                inIdentifier = IsIdentifierStart(current);
            }
        }

        return comments;
    }

    private static bool RequiresConcreteContext(string stepKind)
    {
        return stepKind is not "validation-query" and not "unknown-sql-step";
    }

    private static bool IsValidContext(
        string engine,
        string server,
        string database,
        string schema,
        string mode,
        string stepKind,
        IReadOnlyList<string> capabilities,
        IReadOnlyList<string> stops)
    {
        return EngineFamilies.Contains(engine)
            && ServerRoles.Contains(server)
            && DatabaseRoles.Contains(database)
            && SchemaRoles.Contains(schema)
            && ExecutionModes.Contains(mode)
            && StepKinds.Contains(stepKind)
            && capabilities.All(CapabilityCodes.Contains)
            && stops.All(StopConditionCodes.Contains);
    }

    private static bool HasUnknownProperties(JsonElement element, ISet<string> allowed)
    {
        return element.EnumerateObject().Any(property => !allowed.Contains(property.Name));
    }

    private static string? GetString(JsonElement element, string propertyName, string defaultValue)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return defaultValue;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static IReadOnlyList<string>? GetStringArray(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value))
        {
            return [];
        }
        if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String))
        {
            return null;
        }

        return value.EnumerateArray()
            .Select(item => item.GetString()!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<string> SplitCodes(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
    }

    private static void AddJoined(IDictionary<string, string> properties, string key, IReadOnlyList<string> values)
    {
        if (values.Count > 0)
        {
            properties[key] = string.Join(';', values.OrderBy(value => value, StringComparer.Ordinal));
        }
    }

    private static string CollapseWhitespace(string value)
    {
        return WhitespaceRegex().Replace(value, " ").Trim().TrimEnd(';').Trim();
    }

    private static int CountLines(string text)
    {
        return text.Length == 0 ? 1 : text.Count(ch => ch == '\n') + 1;
    }

    [GeneratedRegex(@"^\s*--\s*tracemap-sql-context:\s*(?<body>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex DirectiveRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    internal sealed record SqlStatement(
        int Ordinal,
        int StartLine,
        int EndLine,
        string StructuralText,
        int RawStart,
        int RawLength,
        bool LexicallyComplete,
        bool DollarQuoted,
        bool BatchSeparator)
    {
        internal string Slice(string text) => text.Substring(RawStart, RawLength);
    }
    private sealed record ContextDirective(int Line, ContextDeclaration Declaration);
    private sealed record ContextDeclaration(
        string EngineFamily,
        string ServerRole,
        string DatabaseRole,
        string SchemaRole,
        string ExecutionMode,
        string StepKind,
        IReadOnlyList<string> RequiredCapabilities,
        IReadOnlyList<string> StopConditions,
        bool IsRecognized,
        IReadOnlySet<string> DeclaredFields,
        string EngineEvidence,
        IReadOnlyList<string> DialectMarkers,
        string? EvidencePath = null,
        int? EvidenceStartLine = null,
        int? EvidenceEndLine = null);

    private enum LexState
    {
        Normal,
        SingleQuote,
        DoubleQuote,
        BracketIdentifier,
        DollarQuote,
        LineComment,
        BlockComment
    }
}
