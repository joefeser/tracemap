using Microsoft.Data.Sqlite;
using System.Text.Json;
using TraceMap.Core;

namespace TraceMap.Reporting;

public static partial class CombinedDependencyPathReporter
{
    // These types have no path semantics beyond providing symbol-node metadata.
    // Declared surfaces and legacy rules are excluded from compaction in SQL.
    // Unknown/new types retain their full payload until explicitly audited.
    private static readonly string[] SymbolWitnessFactTypes =
    [
        FactTypes.TypeDeclared, FactTypes.MethodDeclared, FactTypes.PropertyDeclared,
        FactTypes.FieldDeclared, FactTypes.ParameterDeclared, FactTypes.EnumDeclared,
        FactTypes.AttributeUsed, FactTypes.MemberAccessName, FactTypes.InvocationName,
        FactTypes.ArgumentPassed, FactTypes.PropertyAccessed, FactTypes.MethodInvoked
    ];

    internal static async Task<CombinedDependencyPathReport> BuildBoundedSingleIndexReportAsync(
        CombinedDependencyPathOptions options,
        ReportInputBudget budget,
        CancellationToken cancellationToken = default)
        => (await BuildBoundedSingleIndexReportWithTraversalAsync(options, budget, cancellationToken)).Report;

    internal static async Task<CombinedDependencyPathBuildResult> BuildBoundedSingleIndexReportWithTraversalAsync(
        CombinedDependencyPathOptions options,
        ReportInputBudget budget,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = options.IndexPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "pragma query_only=on; pragma temp_store=file; pragma cache_size=-8192;";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        if (await TableExistsAsync(connection, "index_sources", cancellationToken))
            throw new InvalidDataException("WebFormsModernizationIndexUnsupported");
        var (source, _) = await ReadSingleSourceAsync(connection, options.IndexPath, cancellationToken);
        try
        {
            var read = await ReadSingleIndexAsync(
                connection,
                options.IndexPath,
                cancellationToken,
                budget,
                options.StartingFactIds,
                options.MaxDepth,
                options.MaxFrontier,
                options.MaxTraversalWork);
            var endpoints = CombinedDependencyReporter.EnumerateEndpoints(read.Sources, read.Facts, expandAmbiguity: true);
            var surfaces = CombinedDependencyReporter.BuildSurfaces(read.Facts, read.Sources);
            var graph = BuildGraph(read, endpoints, surfaces, null, includeLegacyRoots: true, budget);
            return BuildReportWithTraversalObservations(options, read, graph, null);
        }
        catch (ReportInputLimitException exception)
        {
            // A partial graph could hide an overload/dispatch competitor. Never
            // classify any path from it, even if some roots had already loaded.
            var warnings = new List<string>();
            AddSingleCoverageWarnings(source, warnings);
            var read = new CombinedReadResult([source], [], warnings, [], [], new Dictionary<string, long>());
            var graph = new EvidenceGraph([source]);
            graph.Gaps.Add(new CombinedPathGap(
                "gap:webforms:graph-input:" + exception.Limit,
                "GraphInputLimitReached", CombinedDependencyPathClassifications.UnknownAnalysisGap,
                "Graph input exceeded a deterministic admission limit; no paths were classified from incomplete input.",
                source.SourceIndexId, source.Label, null, null, TruncationGapRuleId, EvidenceTiers.Tier4Unknown,
                null, null, exception.Limit));
            var report = BuildReport(options, read, graph, null);
            return new CombinedDependencyPathBuildResult(
                report with
                {
                    ReportCoverage = "ReducedCoverage",
                    Summary = report.Summary with { Truncated = true }
                },
                new Dictionary<string, CombinedDependencyTraversalObservation>(StringComparer.Ordinal));
        }
    }

    internal static async Task<CombinedDependencyPathBuildResult> BuildBoundedCombinedIndexReportWithTraversalAsync(
        CombinedDependencyPathOptions options,
        ReportInputBudget budget,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        var sourcePair = ParseSourcePair(options.SourcePair);
        IReadOnlyList<CombinedReportSource> sources = [];
        IndexedGraphStore? store = null;
        try
        {
            await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = options.IndexPath,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                Pooling = false
            }.ToString()))
            {
                await connection.OpenAsync(cancellationToken);
                if (!await TableExistsAsync(connection, "index_sources", cancellationToken)
                    || !await TableExistsAsync(connection, "combined_facts", cancellationToken))
                {
                    throw new InvalidDataException("WebFormsModernizationCombinedIndexUnsupported");
                }

                // Read only source metadata before admission checks, never reload
                // the fact graph to recover from a graph-input limit.
                sources = (await CombinedDependencyReporter.ReadSourcesAsync(connection, cancellationToken))
                    .Select(row => row.Source).ToArray();

                store = await CreateIndexedGraphStoreAsync(options.IndexPath, budget.MaxGraphStorageBytes, cancellationToken,
                    budget.GraphStageObserver);

                await AssertCombinedInputLimitAsync(connection, "combined_facts", budget.MaxFacts, "graph-facts", cancellationToken);
                if (await ViewExistsAsync(connection, "combined_dependency_edges", cancellationToken))
                {
                    await AssertCombinedInputLimitAsync(connection, "combined_dependency_edges", budget.MaxEdges, "graph-edges", cancellationToken);
                }
                await using var bytes = connection.CreateCommand();
                bytes.CommandText = "select coalesce(sum(length(cast(payload_json as blob))), 0) from combined_facts;";
                if (Convert.ToInt64(await bytes.ExecuteScalarAsync(cancellationToken)) > budget.MaxTextBytes)
                {
                    throw new ReportInputLimitException("graph-text-bytes");
                }
            }

            var (read, graph) = await BuildGraphAsync(
                options.IndexPath,
                sourcePair,
                options.IncludeLegacyRoots || IsLegacyView(options.View),
                allowSingleIndex: false,
                cancellationToken,
                budget,
                store);
            store.MarkObservationStage("report-traversal");
            var result = BuildReportWithTraversalObservations(options, read, graph, sourcePair);
            store.MarkObservationStage("input-rehash");
            await store.AssertInputUnchangedAsync(options.IndexPath, cancellationToken);
            return result with { GraphStorage = store.Observe(graph.Outgoing) };
        }
        catch (ReportInputLimitException exception)
        {
            // As with a single index, incomplete input cannot establish a path
            // or the absence of an overload/dispatch competitor.
            var read = new CombinedReadResult(sources, [], [], [], [], new Dictionary<string, long>());
            var graph = new EvidenceGraph(sources);
            graph.Gaps.Add(new CombinedPathGap(
                "gap:webforms:graph-input:" + exception.Limit,
                "GraphInputLimitReached", CombinedDependencyPathClassifications.UnknownAnalysisGap,
                "Graph input exceeded a deterministic admission limit; no paths were classified from incomplete input.",
                null, null, null, null, TruncationGapRuleId, EvidenceTiers.Tier4Unknown,
                null, null, exception.Limit));
            var report = BuildReport(options, read, graph, sourcePair);
            return new CombinedDependencyPathBuildResult(
                report with
                {
                    ReportCoverage = "ReducedCoverage",
                    Summary = report.Summary with { Truncated = true }
                },
                new Dictionary<string, CombinedDependencyTraversalObservation>(StringComparer.Ordinal))
                { RefusedGraphStorage = store?.ObserveRefused() };
        }
        finally { store?.Dispose(); }
    }

    private static async Task AssertCombinedInputLimitAsync(
        SqliteConnection connection,
        string objectName,
        int maximum,
        string limit,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"select count(*) from {objectName};";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) > maximum)
        {
            throw new ReportInputLimitException(limit);
        }
    }

    internal static string TextByteCountSql(params string[] columns) =>
        string.Join(" + ", columns.Select(column => $"coalesce(length(cast({column} as blob)), 0)"));

    private static string CompactFactQuery(bool hasExtractorVersion, bool hasExtractorId, string predicate = "1 = 1")
    {
        var types = string.Join(",", SymbolWitnessFactTypes.Select(type => $"'{type}'"));
        // Use SQLite to discard unconsumed large properties before a managed
        // string is allocated. Invalid JSON remains on the ordinary full path.
        return $$"""
            with checked_properties as (
                select *, case
                    when fact_type not in ({{types}}, '{{FactTypes.CallEdge}}') or rule_id like 'legacy.%' then 0
                    when length(cast(properties_json as blob)) > {{ReportInputBudget.MaxRowTextBytes}} then 0
                    when json_valid(properties_json) then
                        json_type(properties_json) = 'object'
                        and json_type(properties_json, '$.surfaceKind') is null
                        and not exists (select 1 from json_each(properties_json) entries
                            where entries.type not in ('text', 'null'))
                        and not exists (select 1 from json_each(properties_json) entries
                            group by entries.key having count(*) > 1)
                    else 0 end as projection_safe
                from facts where {{predicate}}
            ), projected as (
                select *,
                    fact_type in ({{types}}) and rule_id not like 'legacy.%'
                    and not (fact_type = 'MethodInvoked'
                        and rule_id = '{{RuleIds.CSharpSemanticMethodInvocation}}'
                        and (target_symbol like 'global::System.Data.Common.DbDataAdapter.Fill(%'
                            or target_symbol like 'System.Data.Common.DbDataAdapter.Fill(%'
                            or target_symbol like 'global::System.Data.SqlClient.SqlDataAdapter.Fill(%'
                            or target_symbol like 'System.Data.SqlClient.SqlDataAdapter.Fill(%'
                            or target_symbol like 'global::Microsoft.Data.SqlClient.SqlDataAdapter.Fill(%'
                            or target_symbol like 'Microsoft.Data.SqlClient.SqlDataAdapter.Fill(%'))
                    and case when projection_safe
                        then json_type(properties_json, '$.surfaceKind') is null
                        else 0 end as symbol_only
                from checked_properties
            ), input as (
                select fact_id, scan_id, repo, commit_sha, fact_type, rule_id, evidence_tier,
                       source_symbol, target_symbol, contract_element, file_path, start_line, end_line,
                       case when fact_type = '{{FactTypes.CallEdge}}' and projection_safe then
                           json_patch(json_patch(json_object(
                               'argumentCount', coalesce(cast(json_extract(properties_json, '$.argumentCount') as text), ''),
                               'argumentTypes', coalesce(cast(json_extract(properties_json, '$.argumentTypes') as text), ''),
                               'argumentTypeResolution', coalesce(cast(json_extract(properties_json, '$.argumentTypeResolution') as text), ''),
                               'assignedTo', coalesce(cast(json_extract(properties_json, '$.assignedTo') as text), ''),
                               'callKind', coalesce(cast(json_extract(properties_json, '$.callKind') as text), ''),
                               'dispatchKind', coalesce(cast(json_extract(properties_json, '$.dispatchKind') as text), ''),
                               'calleeContainingType', coalesce(cast(json_extract(properties_json, '$.calleeContainingType') as text), ''),
                               'calleeAssemblyName', coalesce(cast(json_extract(properties_json, '$.calleeAssemblyName') as text), ''),
                               'calleeName', coalesce(cast(json_extract(properties_json, '$.calleeName') as text), ''),
                               'callerAssemblyName', coalesce(cast(json_extract(properties_json, '$.callerAssemblyName') as text), ''),
                               'callerName', coalesce(cast(json_extract(properties_json, '$.callerName') as text), ''),
                               'coverageLabel', coalesce(cast(json_extract(properties_json, '$.coverageLabel') as text), ''),
                               'compilationContextKind', coalesce(cast(json_extract(properties_json, '$.compilationContextKind') as text), ''),
                               'compilationContextSha256', coalesce(cast(json_extract(properties_json, '$.compilationContextSha256') as text), ''),
                               'originalBuildCorrespondence', coalesce(cast(json_extract(properties_json, '$.originalBuildCorrespondence') as text), ''),
                               'explicitReferenceSha256', coalesce(cast(json_extract(properties_json, '$.explicitReferenceSha256') as text), ''),
                               'targetMetadataIdentity', coalesce(cast(json_extract(properties_json, '$.targetMetadataIdentity') as text), ''),
                               'referenceDispatch', coalesce(cast(json_extract(properties_json, '$.referenceDispatch') as text), ''),
                               'sourceSymbolId', coalesce(cast(json_extract(properties_json, '$.sourceSymbolId') as text), ''),
                               'sourceDeclarationSymbolId', coalesce(cast(json_extract(properties_json, '$.sourceDeclarationSymbolId') as text), ''),
                               'receiverName', coalesce(cast(json_extract(properties_json, '$.receiverName') as text), ''),
                               'receiverTypeResolution', coalesce(cast(json_extract(properties_json, '$.receiverTypeResolution') as text), ''),
                               'targetSymbolId', coalesce(cast(json_extract(properties_json, '$.targetSymbolId') as text), ''),
                               'targetDeclarationSymbolId', coalesce(cast(json_extract(properties_json, '$.targetDeclarationSymbolId') as text), ''),
                               'targetContainingSymbolId', coalesce(cast(json_extract(properties_json, '$.targetContainingSymbolId') as text), '')),
                               case when json_type(properties_json, '$.receiverType') is not null
                                    then json_object('receiverType', cast(json_extract(properties_json, '$.receiverType') as text))
                                    else json('{}') end),
                               case when json_type(properties_json, '$.lexicalScopeStartLine') is not null
                                      or json_type(properties_json, '$.lexicalScopeEndLine') is not null
                                    then json_object(
                                        'lexicalScopeStartLine', coalesce(cast(json_extract(properties_json, '$.lexicalScopeStartLine') as text), ''),
                                        'lexicalScopeEndLine', coalesce(cast(json_extract(properties_json, '$.lexicalScopeEndLine') as text), ''))
                                    else json('{}') end)
                            when fact_type = '{{FactTypes.MethodDeclared}}'
                                and rule_id = '{{RuleIds.VisualBasicSemanticDeclarations}}'
                                and projection_safe then
                            json_object(
                                'containingType', coalesce(cast(json_extract(properties_json, '$.containingType') as text), ''),
                                'methodName', coalesce(cast(json_extract(properties_json, '$.methodName') as text), ''),
                                'name', coalesce(cast(json_extract(properties_json, '$.name') as text), ''),
                                'memberIdentity', coalesce(cast(json_extract(properties_json, '$.memberIdentity') as text), ''),
                                'qualifiedContainingType', coalesce(cast(json_extract(properties_json, '$.qualifiedContainingType') as text), ''),
                                'bodyStartLine', coalesce(cast(json_extract(properties_json, '$.bodyStartLine') as text), ''),
                                'bodyEndLine', coalesce(cast(json_extract(properties_json, '$.bodyEndLine') as text), ''),
                                'parameterTypes', coalesce(cast(json_extract(properties_json, '$.parameterTypes') as text), ''),
                                'lexicalNamespace', coalesce(cast(json_extract(properties_json, '$.lexicalNamespace') as text), ''),
                                'importedNamespaces', coalesce(cast(json_extract(properties_json, '$.importedNamespaces') as text), ''),
                                'parameterCount', coalesce(cast(json_extract(properties_json, '$.parameterCount') as text), ''))
                            when fact_type = '{{FactTypes.MethodDeclared}}'
                                and rule_id = '{{RuleIds.VisualBasicSyntaxDeclarations}}'
                                and projection_safe then
                            json_patch(json_patch(json_patch(json_object(
                                'containingType', coalesce(cast(json_extract(properties_json, '$.containingType') as text), ''),
                                'qualifiedContainingType', coalesce(cast(json_extract(properties_json, '$.qualifiedContainingType') as text), ''),
                                'methodName', coalesce(cast(json_extract(properties_json, '$.methodName') as text), ''),
                                'name', coalesce(cast(json_extract(properties_json, '$.name') as text), ''),
                                'memberIdentity', coalesce(cast(json_extract(properties_json, '$.memberIdentity') as text), ''),
                                'bodyStartLine', coalesce(cast(json_extract(properties_json, '$.bodyStartLine') as text), ''),
                                'bodyEndLine', coalesce(cast(json_extract(properties_json, '$.bodyEndLine') as text), ''),
                                'importedNamespaces', coalesce(cast(json_extract(properties_json, '$.importedNamespaces') as text), ''),
                                'parameterCount', coalesce(cast(json_extract(properties_json, '$.parameterCount') as text), ''),
                                'configuredImportedNamespaces', coalesce(cast(json_extract(properties_json, '$.configuredImportedNamespaces') as text), ''),
                                'configuredImportsSource', coalesce(cast(json_extract(properties_json, '$.configuredImportsSource') as text), ''),
                                'configuredImportsSha256', coalesce(cast(json_extract(properties_json, '$.configuredImportsSha256') as text), ''),
                                'configuredImportsKind', coalesce(cast(json_extract(properties_json, '$.configuredImportsKind') as text), ''),
                                'configuredImportsLimitation', coalesce(cast(json_extract(properties_json, '$.configuredImportsLimitation') as text), ''),
                                'effectiveImportedNamespaces', coalesce(cast(json_extract(properties_json, '$.effectiveImportedNamespaces') as text), ''),
                                'effectiveImportsReceiptSha256', coalesce(cast(json_extract(properties_json, '$.effectiveImportsReceiptSha256') as text), ''),
                                'effectiveImportsGeneratorSha256', coalesce(cast(json_extract(properties_json, '$.effectiveImportsGeneratorSha256') as text), ''),
                                'effectiveImportsInputSha256', coalesce(cast(json_extract(properties_json, '$.effectiveImportsInputSha256') as text), ''),
                                'effectiveImportsKind', coalesce(cast(json_extract(properties_json, '$.effectiveImportsKind') as text), ''),
                                'effectiveImportsLimitation', coalesce(cast(json_extract(properties_json, '$.effectiveImportsLimitation') as text), ''),
                                'parameterTypes', coalesce(cast(json_extract(properties_json, '$.parameterTypes') as text), '')),
                                case when json_type(properties_json, '$.lexicalNamespace') is not null
                                     then json_object('lexicalNamespace', coalesce(cast(json_extract(properties_json, '$.lexicalNamespace') as text), '|invalid|'))
                                     else json('{}') end),
                                case when json_type(properties_json, '$.parameterPassingModes') is not null
                                     then json_object('parameterPassingModes', coalesce(cast(json_extract(properties_json, '$.parameterPassingModes') as text), 'invalid'))
                                     else json('{}') end),
                                case when json_type(properties_json, '$.methodTypeParameters') is not null
                                     then json_object('methodTypeParameters', coalesce(cast(json_extract(properties_json, '$.methodTypeParameters') as text), '|invalid|'))
                                     else json('{}') end)
                            when fact_type = '{{FactTypes.FieldDeclared}}'
                                and rule_id = '{{RuleIds.VisualBasicSyntaxDeclarations}}'
                                and projection_safe then
                            json_object(
                                'containingType', coalesce(cast(json_extract(properties_json, '$.containingType') as text), ''),
                                'qualifiedContainingType', coalesce(cast(json_extract(properties_json, '$.qualifiedContainingType') as text), ''),
                                'fieldName', coalesce(cast(json_extract(properties_json, '$.fieldName') as text), ''),
                                'fieldType', coalesce(cast(json_extract(properties_json, '$.fieldType') as text), ''))
                            when fact_type = '{{FactTypes.TypeDeclared}}'
                                and rule_id = '{{RuleIds.VisualBasicSyntaxDeclarations}}'
                                and projection_safe then
                            json_object(
                                'name', coalesce(cast(json_extract(properties_json, '$.name') as text), ''),
                                'qualifiedName', coalesce(cast(json_extract(properties_json, '$.qualifiedName') as text), ''),
                                'namespace', coalesce(cast(json_extract(properties_json, '$.namespace') as text), ''),
                                'importedNamespaces', coalesce(cast(json_extract(properties_json, '$.importedNamespaces') as text), ''),
                                'baseTypes', coalesce(cast(json_extract(properties_json, '$.baseTypes') as text), ''),
                                'implementedInterfaces', coalesce(cast(json_extract(properties_json, '$.implementedInterfaces') as text), ''))
                            when symbol_only then '{}'
                            else properties_json end as properties_json,
                       {{(hasExtractorVersion ? "extractor_version" : "null")}} as version, symbol_only,
                       {{(hasExtractorId ? "extractor_id" : "null")}} as extractor_id
                from projected
            )
            select *, {{TextByteCountSql("fact_id", "scan_id", "repo", "commit_sha", "fact_type", "rule_id", "evidence_tier", "source_symbol", "target_symbol", "contract_element", "file_path", "properties_json", "version", "extractor_id")}}
            from input order by case
                when {{TextByteCountSql("fact_id", "scan_id", "repo", "commit_sha", "fact_type", "rule_id", "evidence_tier", "source_symbol", "target_symbol", "contract_element", "file_path", "properties_json", "version", "extractor_id")}} > {{ReportInputBudget.MaxRowTextBytes}}
                    then ''
                else representative_evidence_key(fact_type,rule_id,evidence_tier,file_path,
                    start_line,end_line,source_symbol,target_symbol)
                end collate representative_ordinal, fact_id collate binary;
            """;
    }

    private static async Task<IReadOnlyList<CombinedFactRow>> ReadCompactSingleFactsAsync(
        SqliteConnection connection, CombinedReportSource source, bool hasExtractorVersion,
        bool hasExtractorId, ReportInputBudget budget, CancellationToken cancellationToken,
        IReadOnlySet<string>? selectedFactIds = null,
        IReadOnlySet<string>? selectedSymbols = null,
        int maxFrontier = 10000,
        int maxTraversalWork = 100_000)
    {
        // Compaction must choose the same display witness as the full reader
        // before dropping redundant symbol-only rows.
        RegisterRepresentativeEvidenceOrder(connection);
        var rows = new List<CombinedFactRow>();
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        var bodyEvidenceSourceSymbols = new HashSet<string>(StringComparer.Ordinal);
        var methodInvocationSourceSymbols = new HashSet<string>(StringComparer.Ordinal);
        var retainedIds = new HashSet<string>(StringComparer.Ordinal);
        var supportIds = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            var targeted = selectedFactIds is not null;
            command.CommandText = CompactFactQuery(hasExtractorVersion, hasExtractorId, targeted
                ? "fact_id in (select value from json_each($fact_ids)) "
                    + "or source_symbol in (select value from json_each($symbols)) "
                    + "or (fact_type = 'MethodDeclared' and target_symbol in (select value from json_each($symbols))) "
                    + "or (fact_type in ('SymbolRelationship', 'DependencyRegistered') "
                    + "and target_symbol in (select value from json_each($symbols))) "
                    + "or (fact_type = 'WebFormsEventFlowProjected' "
                    + "and length(cast(properties_json as blob)) <= " + ReportInputBudget.MaxRowTextBytes + " "
                    + "and json_valid(properties_json) "
                    + "and exists (select 1 from json_each($fact_ids) selected "
                    + "where instr(',' || replace(replace(coalesce(json_extract(properties_json, '$.supportingFactIds'), ''), ';', ','), '|', ',') || ',', "
                    + "',' || selected.value || ',') > 0))"
                : "1 = 1");
            if (targeted)
            {
                command.Parameters.AddWithValue("$fact_ids", JsonSerializer.Serialize(selectedFactIds!.Order(StringComparer.Ordinal)));
                command.Parameters.AddWithValue("$symbols", JsonSerializer.Serialize(
                    (selectedSymbols ?? new HashSet<string>(StringComparer.Ordinal)).Order(StringComparer.Ordinal)));
            }
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                budget.VisitFact();
                var bytes = reader.GetInt64(17);
                budget.CheckRow(bytes);
                var sourceSymbol = reader.IsDBNull(7) ? null : reader.GetString(7);
                var targetSymbol = reader.IsDBNull(8) ? null : reader.GetString(8);
                var factType = reader.GetString(4);
                var symbolOnly = reader.GetBoolean(15);
                var needsBodyWitness = !string.IsNullOrWhiteSpace(sourceSymbol)
                    && ((factType == FactTypes.MethodInvoked && !methodInvocationSourceSymbols.Contains(sourceSymbol))
                        || (IsCompactBodyEvidenceFactType(factType) && !bodyEvidenceSourceSymbols.Contains(sourceSymbol)));
                if (symbolOnly
                    && (!targeted || factType != FactTypes.MethodDeclared)
                    && !needsBodyWitness
                    && !NewSymbol(sourceSymbol)
                    && !NewSymbol(targetSymbol)) continue;
                budget.Retain(bytes);
                var row = ReadProjectedFact(reader, source);
                rows.Add(row);
                retainedIds.Add(row.OriginalFactId);
                RecordSymbols(row);
                RecordSupport(row);
            }
        }

        // Path provenance normalizes existing supporting IDs to single:<id>.
        // Keep referenced witnesses even when they add no new symbol metadata.
        foreach (var batch in supportIds.Except(retainedIds, StringComparer.Ordinal).Order(StringComparer.Ordinal).Chunk(256))
        {
            await using var command = connection.CreateCommand();
            var names = batch.Select((_, index) => "$id" + index).ToArray();
            // The interpolated SQL contains generated parameter names only;
            // every fact ID value is bound below.
            command.CommandText = CompactFactQuery(hasExtractorVersion, hasExtractorId, $"fact_id in ({string.Join(',', names)})"); // nosemgrep: csharp.lang.security.sqli.csharp-sqli
            for (var index = 0; index < batch.Length; index++) command.Parameters.AddWithValue(names[index], batch[index]);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!retainedIds.Add(reader.GetString(0))) continue;
                var bytes = reader.GetInt64(17);
                budget.Retain(bytes);
                rows.Add(ReadProjectedFact(reader, source));
            }
        }

        // A projectless VB handler call can name only a receiver and a method.
        // Admit semantic method candidates plus the compact syntax declaration
        // metadata needed to prove a typed field and its bounded base chain.
        // The graph rule still requires unique receiver and target identities.
        var inspectedContextCallIds = new HashSet<string>(StringComparer.Ordinal);
        var inspectedContextCallCreationIds = new HashSet<string>(StringComparer.Ordinal);
        var inspectedContextCreationIds = new HashSet<string>(StringComparer.Ordinal);
        var inspectedContextTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var syntaxClosureWork = 0;
        void CountSyntaxClosureWork()
        {
            if (++syntaxClosureWork > maxTraversalWork)
                throw new ReportInputLimitException("graph-syntax-closure-work");
        }
        // Type and field metadata is needed for typed receivers and inherited
        // fields, but unrelated declarations must not consume every hop's work
        // allowance. Follow only caller/receiver types and their base chain.
        async Task AdmitSyntaxTypeContextAsync(IReadOnlyList<CombinedFactRow> references)
        {
            var pendingTypes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddType(string? type)
            {
                var normalized = NormalizeVisualBasicTypeName(type);
                if (string.IsNullOrWhiteSpace(normalized)) return;
                pendingTypes.Add(normalized);
                pendingTypes.Add(SimpleVisualBasicTypeName(normalized));
            }
            foreach (var call in references)
            {
                AddType(VisualBasicQualifiedMemberKey(call.SourceSymbol)?.Type);
                AddType(call.Properties.GetValueOrDefault("receiverType"));
                AddType(call.Properties.GetValueOrDefault("calleeContainingType"));
                AddType(call.Properties.GetValueOrDefault("createdType"));
                foreach (var argType in SplitVisualBasicSignatureTypes(call.Properties.GetValueOrDefault("argumentTypes")))
                {
                    if (argType.Equals("unavailable", StringComparison.OrdinalIgnoreCase)) continue;
                    var elementType = argType.EndsWith("()", StringComparison.Ordinal) ? argType[..^2].Trim() : argType;
                    if (!elementType.Contains('(')) AddType(elementType);
                }
            }
            while (true)
            {
                var freshTypes = pendingTypes.Where(type => !inspectedContextTypes.Contains(type))
                    .OrderBy(type => type, StringComparer.OrdinalIgnoreCase).ToArray();
                if (freshTypes.Length == 0) break;
                if (freshTypes.Length > maxFrontier
                    || inspectedContextTypes.Count > budget.MaxFacts - freshTypes.Length)
                    throw new ReportInputLimitException("handler-call-target-frontier");
                inspectedContextTypes.UnionWith(freshTypes);
                foreach (var _ in freshTypes) CountSyntaxClosureWork();
                await using var contextCommand = connection.CreateCommand();
                contextCommand.CommandText = CompactFactQuery(hasExtractorVersion, hasExtractorId, $$"""
                    rule_id = '{{RuleIds.VisualBasicSyntaxDeclarations}}' and json_valid(properties_json) and (
                        (fact_type = '{{FactTypes.TypeDeclared}}' and (
                            cast(json_extract(properties_json, '$.qualifiedName') as text) collate nocase in (select value from json_each($type_names))
                            or cast(json_extract(properties_json, '$.name') as text) collate nocase in (select value from json_each($type_names))))
                        or (fact_type = '{{FactTypes.FieldDeclared}}' and (
                            cast(json_extract(properties_json, '$.qualifiedContainingType') as text) collate nocase in (select value from json_each($type_names))
                            or cast(json_extract(properties_json, '$.containingType') as text) collate nocase in (select value from json_each($type_names)))))
                    """);
                contextCommand.Parameters.AddWithValue("$type_names", JsonSerializer.Serialize(freshTypes));
                await using var contextReader = await contextCommand.ExecuteReaderAsync(cancellationToken);
                while (await contextReader.ReadAsync(cancellationToken))
                {
                    if (!retainedIds.Add(contextReader.GetString(0))) continue;
                    CountSyntaxClosureWork();
                    budget.VisitFact();
                    var bytes = contextReader.GetInt64(17);
                    budget.CheckRow(bytes);
                    var row = ReadProjectedFact(contextReader, source);
                    budget.Retain(bytes);
                    rows.Add(row);
                    if (row.FactType == FactTypes.FieldDeclared)
                    {
                        AddType(CombinedDependencyReporter.FirstValue(row.Properties, "fieldType", "declaredType"));
                    }
                    else if (row.FactType == FactTypes.TypeDeclared)
                    {
                        AddType(row.Properties.GetValueOrDefault("qualifiedName"));
                        AddType(row.Properties.GetValueOrDefault("name"));
                        var prefixes = CollectVisualBasicQualificationPrefixes([row]).ToArray();
                        foreach (var supertype in SplitVisualBasicBaseTypes(row.Properties.GetValueOrDefault("baseTypes"))
                            .Concat(SplitVisualBasicBaseTypes(row.Properties.GetValueOrDefault("implementedInterfaces"))))
                        {
                            AddType(supertype);
                            if (supertype.Contains('.'))
                            {
                                foreach (var prefix in prefixes)
                                {
                                    AddType($"{prefix}.{supertype}");
                                }
                            }
                        }
                    }
                }
            }
        }
        while (true)
        {
            var pendingCalls = rows
                .Where(row => row.FactType == FactTypes.CallEdge
                    && row.RuleId == RuleIds.VisualBasicSyntaxCallGraph
                    && string.Equals(row.Properties.GetValueOrDefault("callKind"), "SyntaxInvocation", StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(row.Properties.GetValueOrDefault("calleeName"))
                    && inspectedContextCallIds.Add(row.OriginalFactId))
                .ToArray();
            var pendingCallCreations = rows
                .Where(row => row.FactType == FactTypes.CallEdge
                    && IsSupportedVisualBasicReceiverCreation(row)
                    && inspectedContextCallCreationIds.Add(row.OriginalFactId))
                .ToArray();
            var pendingCreations = rows
                .Where(row => row.FactType == FactTypes.ObjectCreated
                    && row.RuleId == RuleIds.VisualBasicSyntaxObjectCreation
                    && string.Equals(row.ExtractorId, "VisualBasicSyntaxExtractor", StringComparison.Ordinal)
                    && !string.Equals(row.Properties.GetValueOrDefault("resolution"), "unresolved-constructor", StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(row.Properties.GetValueOrDefault("createdType"))
                    && inspectedContextCreationIds.Add(row.OriginalFactId))
                .ToArray();
            var bridgeMethodNames = pendingCalls
                .Select(row => row.Properties.GetValueOrDefault("calleeName"))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .Concat(pendingCreations.Select(_ => "New"))
                // A name seen in an earlier wave can belong to a newly
                // admitted receiver type. Deduplicate only this wave.
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (pendingCalls.Length == 0 && pendingCallCreations.Length == 0 && pendingCreations.Length == 0) break;
            await AdmitSyntaxTypeContextAsync([.. pendingCalls, .. pendingCallCreations, .. pendingCreations]);
            if (bridgeMethodNames.Length == 0) continue;
            if (bridgeMethodNames.Length > maxFrontier)
                throw new ReportInputLimitException("handler-call-target-frontier");
            foreach (var _ in bridgeMethodNames) CountSyntaxClosureWork();
            var waveArities = pendingCalls
                .Select(row => row.Properties.GetValueOrDefault("argumentCount"))
                .Concat(pendingCreations.Select(row => row.Properties.GetValueOrDefault("argumentCount")))
                .ToArray();
            var hasCompleteWaveArities = waveArities.All(value => int.TryParse(value, out _));
            var orderedContextTypes = inspectedContextTypes.OrderBy(type => type, StringComparer.OrdinalIgnoreCase).ToArray();
            var simpleContextTypes = orderedContextTypes
                .Where(type => !type.Contains('.') && !type.Contains('+'))
                .ToArray();
            await using var command = connection.CreateCommand();
            command.CommandText = CompactFactQuery(hasExtractorVersion, hasExtractorId, $$"""
                json_valid(properties_json) and (
                    (fact_type = '{{FactTypes.MethodDeclared}}'
                        and rule_id = '{{RuleIds.VisualBasicSemanticDeclarations}}'
                        and evidence_tier = '{{EvidenceTiers.Tier1Semantic}}'
                        and cast(json_extract(properties_json, '$.methodName') as text) collate nocase
                            in (select value from json_each($method_names))
                        and ($enforce_arities = 0
                            or cast(json_extract(properties_json, '$.parameterCount') as text)
                                in (select value from json_each($arities))))
                    or (rule_id = '{{RuleIds.VisualBasicSyntaxDeclarations}}'
                        and fact_type = '{{FactTypes.MethodDeclared}}'
                        and coalesce(
                            nullif(cast(json_extract(properties_json, '$.methodName') as text), ''),
                            cast(json_extract(properties_json, '$.name') as text)) collate nocase
                            in (select value from json_each($method_names))
                        and ($enforce_arities = 0
                            or coalesce(trim(cast(json_extract(properties_json, '$.parameterCount') as text)), '') = ''
                            or trim(cast(json_extract(properties_json, '$.parameterCount') as text))
                                in (select value from json_each($arities))))
                ) and (
                    nullif(cast(json_extract(properties_json, '$.qualifiedContainingType') as text), '') collate nocase
                        in (select value from json_each($context_types))
                    or nullif(cast(json_extract(properties_json, '$.containingType') as text), '') collate nocase
                        in (select value from json_each($context_types))
                    or exists (
                        select 1 from json_each($simple_context_types) simple
                        where lower(coalesce(
                            nullif(cast(json_extract(properties_json, '$.qualifiedContainingType') as text), ''),
                            cast(json_extract(properties_json, '$.containingType') as text), ''))
                            like '%.' || lower(cast(simple.value as text))
                           or lower(coalesce(
                            nullif(cast(json_extract(properties_json, '$.qualifiedContainingType') as text), ''),
                            cast(json_extract(properties_json, '$.containingType') as text), ''))
                            like '%+' || lower(cast(simple.value as text))))
                """);
            command.Parameters.AddWithValue("$method_names", JsonSerializer.Serialize(bridgeMethodNames));
            command.Parameters.AddWithValue("$context_types", JsonSerializer.Serialize(orderedContextTypes));
            command.Parameters.AddWithValue("$simple_context_types", JsonSerializer.Serialize(simpleContextTypes));
            command.Parameters.AddWithValue("$enforce_arities", hasCompleteWaveArities ? 1 : 0);
            command.Parameters.AddWithValue("$arities", JsonSerializer.Serialize(
                hasCompleteWaveArities
                    ? waveArities.Select(value => int.Parse(value!).ToString(System.Globalization.CultureInfo.InvariantCulture))
                        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()
                    : Array.Empty<string>()));
            var newMethodDeclarations = new List<CombinedFactRow>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!retainedIds.Add(reader.GetString(0))) continue;
                CountSyntaxClosureWork();
                budget.VisitFact();
                var bytes = reader.GetInt64(17);
                budget.CheckRow(bytes);
                var row = ReadProjectedFact(reader, source);
                budget.Retain(bytes);
                rows.Add(row);
                newMethodDeclarations.Add(row);
            }
            if (newMethodDeclarations.Count > 0)
            {
                var parameterTypeRefs = newMethodDeclarations
                    .SelectMany(decl => SplitVisualBasicSignatureTypes(decl.Properties.GetValueOrDefault("parameterTypes")))
                    .Where(paramType => !paramType.Equals("unavailable", StringComparison.OrdinalIgnoreCase) && !paramType.Contains('('))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(paramType => declWithReceiverType(paramType))
                    .ToArray();
                if (parameterTypeRefs.Length > 0)
                {
                    await AdmitSyntaxTypeContextAsync(parameterTypeRefs);
                }
            }

            // Bridged receiver targets need their member body facts in the
            // bounded graph, not just declaration metadata. Discover exact
            // type/name/arity body symbols from the retained bridged
            // declarations, then admit every fact owned by those symbols so
            // downstream calls, property-only body diagnostics, and terminals
            // remain connected without broad substring truncation.
            var bridgedDeclarations = rows
                .Where(row => row.FactType == FactTypes.MethodDeclared
                    && (row.RuleId == RuleIds.VisualBasicSyntaxDeclarations
                        || row.RuleId == RuleIds.VisualBasicSemanticDeclarations)
                    && bridgeMethodNames.Contains(
                        CombinedDependencyReporter.FirstValue(row.Properties, "methodName", "name"),
                        StringComparer.OrdinalIgnoreCase))
                .ToArray();
            var bridgedMembers = bridgedDeclarations
                .Select(row => new
                {
                    Type = VisualBasicContainingType(row),
                    Name = CombinedDependencyReporter.FirstValue(row.Properties, "methodName", "name"),
                    Arity = int.TryParse(CombinedDependencyReporter.FirstValue(row.Properties, "parameterCount"), out var parsedArity)
                        ? (int?)parsedArity
                        : null
                })
                .Where(member => !string.IsNullOrWhiteSpace(member.Type) && !string.IsNullOrWhiteSpace(member.Name))
                .Distinct()
                .ToArray();
            if (bridgedMembers.Length > 0)
            {
                var bodySymbols = new SortedSet<string>(StringComparer.Ordinal);
                var exactIdentitySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var legacyParenGlobSet = new HashSet<string>(StringComparer.Ordinal);
                foreach (var decl in bridgedDeclarations)
                {
                    var declIdentity = decl.RuleId == RuleIds.VisualBasicSyntaxDeclarations
                        ? CombinedDependencyReporter.FirstValue(decl.Properties, "memberIdentity")
                        : decl.TargetSymbol;
                    if (!string.IsNullOrWhiteSpace(declIdentity))
                    {
                        var trimmedIdentity = declIdentity.Trim();
                        exactIdentitySet.Add(trimmedIdentity);
                        if (!trimmedIdentity.StartsWith("Global::", StringComparison.OrdinalIgnoreCase))
                        {
                            exactIdentitySet.Add("Global::" + trimmedIdentity);
                        }
                    }

                    var declType = VisualBasicContainingType(decl);
                    var declSimpleType = SimpleVisualBasicTypeName(declType);
                    var declMethodName = CombinedDependencyReporter.FirstValue(decl.Properties, "methodName", "name");
                    if (string.IsNullOrWhiteSpace(declType) || string.IsNullOrWhiteSpace(declMethodName))
                    {
                        continue;
                    }

                    if (int.TryParse(CombinedDependencyReporter.FirstValue(decl.Properties, "parameterCount"), out var declArity))
                    {
                        foreach (var ownerCandidate in new[] { declType, declSimpleType }.Where(v => !string.IsNullOrWhiteSpace(v)))
                        {
                            var slashIdentity = $"{ownerCandidate}.{declMethodName}/{declArity}";
                            exactIdentitySet.Add(slashIdentity);
                            exactIdentitySet.Add("Global::" + slashIdentity);
                        }
                    }

                    if (string.IsNullOrWhiteSpace(declIdentity))
                    {
                        foreach (var ownerCandidate in new[] { declType, declSimpleType, "global::" + declType }
                            .Where(v => !string.IsNullOrWhiteSpace(v)))
                        {
                            legacyParenGlobSet.Add(EscapeSqliteGlob($"{ownerCandidate}.{declMethodName}".ToLowerInvariant()) + "(*)");
                        }
                    }
                }

                if (exactIdentitySet.Count > maxFrontier * 4 || legacyParenGlobSet.Count > maxFrontier * 3)
                    throw new ReportInputLimitException("handler-call-target-frontier");

                var declaredIdentities = exactIdentitySet
                    .OrderBy(identity => identity, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                var legacyParenGlobs = legacyParenGlobSet
                    .OrderBy(pattern => pattern, StringComparer.Ordinal)
                    .ToArray();
                var maxBodySymbolCandidates = Math.Min((long)budget.MaxFacts, maxFrontier);
                await using (var bodyCommand = connection.CreateCommand())
                {
                    bodyCommand.CommandText = "select distinct source_symbol from facts "
                        + "where source_symbol is not null and trim(source_symbol) <> '' and ("
                        + "lower(trim(source_symbol)) in (select lower(cast(value as text)) from json_each($member_identities))"
                        + (legacyParenGlobs.Length > 0
                            ? " or exists (select 1 from json_each($legacy_globs) pat where lower(trim(source_symbol)) glob cast(pat.value as text))"
                            : string.Empty)
                        + ") order by source_symbol collate binary limit $candidate_limit;";
                    bodyCommand.Parameters.AddWithValue("$member_identities", JsonSerializer.Serialize(declaredIdentities));
                    if (legacyParenGlobs.Length > 0)
                    {
                        bodyCommand.Parameters.AddWithValue("$legacy_globs", JsonSerializer.Serialize(legacyParenGlobs));
                    }
                    bodyCommand.Parameters.AddWithValue("$candidate_limit", maxBodySymbolCandidates + 1L);
                    var scannedCandidates = 0L;
                    await using var bodyReader = await bodyCommand.ExecuteReaderAsync(cancellationToken);
                    while (await bodyReader.ReadAsync(cancellationToken))
                    {
                        if (++scannedCandidates > maxBodySymbolCandidates)
                        {
                            throw new ReportInputLimitException("handler-call-target-frontier");
                        }
                        CountSyntaxClosureWork();
                        var symbol = bodyReader.GetString(0);
                        var member = VisualBasicQualifiedMemberKey(symbol);
                        if (member is not null && bridgedMembers.Any(candidate =>
                            (candidate.Arity is null || candidate.Arity.Value == member.Value.Arity)
                            && string.Equals(candidate.Name, member.Value.Name, StringComparison.OrdinalIgnoreCase)
                            && (VisualBasicTypeMatches(candidate.Type, member.Value.Type)
                                || VisualBasicTypeMatches(member.Value.Type, candidate.Type))))
                        {
                            bodySymbols.Add(symbol);
                            if (bodySymbols.Count > maxFrontier)
                                throw new ReportInputLimitException("handler-call-target-frontier");
                        }
                    }
                }

                if (bodySymbols.Count > 0)
                {
                    await using var bodyFactsCommand = connection.CreateCommand();
                    bodyFactsCommand.CommandText = CompactFactQuery(hasExtractorVersion, hasExtractorId,
                        "source_symbol in (select value from json_each($body_symbols))");
                    bodyFactsCommand.Parameters.AddWithValue("$body_symbols", JsonSerializer.Serialize(bodySymbols));
                    await using var bodyFactsReader = await bodyFactsCommand.ExecuteReaderAsync(cancellationToken);
                    while (await bodyFactsReader.ReadAsync(cancellationToken))
                    {
                        CountSyntaxClosureWork();
                        var factType = bodyFactsReader.GetString(4);
                        var symbolOnly = bodyFactsReader.GetBoolean(15);
                        if (symbolOnly && !IsCompactBodyEvidenceFactType(factType)) continue;
                        budget.VisitFact();
                        var bytes = bodyFactsReader.GetInt64(17);
                        budget.CheckRow(bytes);
                        var row = ReadProjectedFact(bodyFactsReader, source);
                        if (!retainedIds.Add(row.OriginalFactId)) continue;
                        budget.Retain(bytes);
                        rows.Add(row);
                        RecordSymbols(row);
                    }
                }
            }
        }
        return rows;

        bool NewSymbol(string? symbol) => !string.IsNullOrWhiteSpace(symbol) && !symbols.Contains(symbol);

        void RecordSymbols(CombinedFactRow row)
        {
            // Mirror BuildGraph's insertion order, including its handler early
            // continue and dependency-surface target exclusion.
            if (row.FactType is FactTypes.WebFormsHandlerResolved or FactTypes.WinFormsHandlerResolved) return;
            if (!string.IsNullOrWhiteSpace(row.SourceSymbol))
            {
                symbols.Add(row.SourceSymbol);
                if (row.FactType == FactTypes.MethodInvoked) methodInvocationSourceSymbols.Add(row.SourceSymbol);
                if (IsCompactBodyEvidenceFactType(row.FactType)) bodyEvidenceSourceSymbols.Add(row.SourceSymbol);
            }
            if (!IsDependencySurfaceFact(row) && !string.IsNullOrWhiteSpace(row.TargetSymbol)) symbols.Add(row.TargetSymbol);
        }

        CombinedFactRow declWithReceiverType(string receiverTypeName) => new(
            string.Empty, source.SourceIndexId, source.Label, string.Empty, string.Empty, string.Empty, string.Empty,
            FactTypes.CallEdge, string.Empty, string.Empty, null, null, null, string.Empty, 0, 0,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["receiverType"] = receiverTypeName });

        void RecordSupport(CombinedFactRow row)
        {
            foreach (var id in SplitList(row.Properties.GetValueOrDefault("supportingFactIds"))
                .Concat(SplitList(row.Properties.GetValueOrDefault("supportingEdgeIds"))))
            {
                supportIds.Add(id);
                if (supportIds.Count > budget.MaxFacts) throw new ReportInputLimitException("support-reference-rows");
            }
        }
    }

    private static async Task<IReadOnlySet<string>> ReadSelectedSymbolClosureAsync(
        SqliteConnection connection,
        IReadOnlySet<string> selectedFactIds,
        int maxDepth,
        int maxFrontier,
        int maxSupportingFactIds,
        CancellationToken cancellationToken)
    {
        if (selectedFactIds.Count == 0) return new HashSet<string>(StringComparer.Ordinal);

        var originalIds = selectedFactIds
            .Select(id => id.StartsWith("single:", StringComparison.Ordinal) ? id["single:".Length..] : id)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var symbols = new HashSet<string>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $$"""
                select target_symbol, fact_type,
                       case when length(cast(properties_json as blob)) <= {{ReportInputBudget.MaxRowTextBytes}} and json_valid(properties_json)
                            then properties_json else '{}' end
                from facts where fact_id in (select value from json_each($ids)) order by fact_id collate binary;
                """;
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(originalIds));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!reader.IsDBNull(0) && !string.IsNullOrWhiteSpace(reader.GetString(0))) symbols.Add(reader.GetString(0));
                if (reader.GetString(1) is FactTypes.WebFormsHandlerResolved or FactTypes.WinFormsHandlerResolved)
                {
                    var properties = ParseProperties(reader.GetString(2));
                    foreach (var value in new[]
                    {
                        properties.GetValueOrDefault("handlerSymbol"),
                        properties.GetValueOrDefault("handlerSymbolId")
                    }.Where(value => !string.IsNullOrWhiteSpace(value)))
                    {
                        symbols.Add(value!);
                    }
                }
            }
        }
        symbols.UnionWith(await ReadHandlerOwnedCallSymbolsAsync(
            connection, originalIds, maxFrontier, maxSupportingFactIds, cancellationToken));
        if (symbols.Count > maxFrontier) throw new ReportInputLimitException("graph-frontier");

        var traversalQueries = new List<string>();
        if (await TableExistsAsync(connection, "call_edges", cancellationToken))
            traversalQueries.Add("select callee_symbol as target_symbol from call_edges where caller_symbol in (select value from json_each($symbols))");
        // Retained Tier-1 CallEdge facts are authoritative evidence even when a
        // resumable or externally assembled index is missing the normalized
        // call_edges projection. UNION grouping below removes ordinary-table
        // duplicates without changing traversal order or bounds.
        traversalQueries.Add("select target_symbol from facts where fact_type='CallEdge' and evidence_tier='Tier1Semantic' and source_symbol in (select value from json_each($symbols))");
        if (await TableExistsAsync(connection, "object_creations", cancellationToken))
            traversalQueries.Add("select created_type as target_symbol from object_creations where caller_symbol in (select value from json_each($symbols))");
        if (await TableExistsAsync(connection, "parameter_forward_edges", cancellationToken))
            traversalQueries.Add("select target_method_symbol as target_symbol from parameter_forward_edges where source_method_symbol in (select value from json_each($symbols))");
        if (await TableExistsAsync(connection, "symbol_relationships", cancellationToken)
            && await TableExistsAsync(connection, "symbols", cancellationToken))
        {
            const string relationships = "from symbol_relationships relationships "
                + "left join facts relationship_fact on relationship_fact.scan_id = relationships.scan_id and relationship_fact.fact_id = relationships.relationship_id "
                + "left join symbols source_symbols on source_symbols.scan_id = relationships.scan_id and source_symbols.symbol_id = relationships.source_symbol_id "
                + "left join symbols target_symbols on target_symbols.scan_id = relationships.scan_id and target_symbols.symbol_id = relationships.target_symbol_id ";
            traversalQueries.Add("select coalesce(nullif(relationship_fact.target_symbol, ''), target_symbols.display_name, relationships.target_symbol_id) as target_symbol "
                + relationships
                + "where coalesce(nullif(relationship_fact.source_symbol, ''), source_symbols.display_name, relationships.source_symbol_id) in (select value from json_each($symbols))");
            traversalQueries.Add("select coalesce(nullif(relationship_fact.source_symbol, ''), source_symbols.display_name, relationships.source_symbol_id) as target_symbol "
                + relationships
                + "where coalesce(nullif(relationship_fact.target_symbol, ''), target_symbols.display_name, relationships.target_symbol_id) in (select value from json_each($symbols))");
        }
        if (traversalQueries.Count == 0) return symbols;

        var frontier = symbols.Order(StringComparer.Ordinal).ToArray();
        for (var depth = 0; depth < maxDepth && frontier.Length > 0; depth++)
        {
            var next = new SortedSet<string>(StringComparer.Ordinal);
            await using var command = connection.CreateCommand();
            // The SQL fragments above are fixed scanner-schema queries; only
            // the frontier values are supplied externally and they are bound
            // through one JSON parameter.
            command.CommandText = $"select target_symbol from ({string.Join(" union all ", traversalQueries)}) "
                + "where target_symbol is not null and trim(target_symbol) <> '' "
                + "group by target_symbol "
                + "order by target_symbol collate binary limit $candidate_limit;"; // nosemgrep: csharp.lang.security.sqli.csharp-sqli
            command.Parameters.AddWithValue("$symbols", JsonSerializer.Serialize(frontier));
            command.Parameters.AddWithValue("$candidate_limit", maxFrontier + 1L);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var symbol = reader.GetString(0);
                if (!symbols.Contains(symbol) && next.Add(symbol) && next.Count > maxFrontier)
                    throw new ReportInputLimitException("graph-frontier");
            }

            if (next.Count > maxFrontier
                || (long)symbols.Count + next.Count > (long)maxFrontier * Math.Max(1, maxDepth + 1))
                throw new ReportInputLimitException("graph-frontier");
            symbols.UnionWith(next);
            frontier = next.ToArray();
        }

        return symbols;
    }

    private static async Task<IReadOnlySet<string>> ReadHandlerOwnedCallSymbolsAsync(
        SqliteConnection connection,
        IReadOnlyList<string> selectedHandlerFactIds,
        int maxTargets,
        int maxSupportingFactIds,
        CancellationToken cancellationToken)
    {
        var supportingEdgeIds = new SortedSet<string>(StringComparer.Ordinal);
        var symbols = new SortedSet<string>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $$"""
                select source_symbol, properties_json
                from facts
                where fact_type = 'WebFormsEventFlowProjected'
                  and length(cast(properties_json as blob)) <= {{ReportInputBudget.MaxRowTextBytes}}
                  and json_valid(properties_json)
                  and exists (
                      select 1 from json_each($handler_ids) selected
                      where instr(',' || replace(replace(coalesce(json_extract(properties_json, '$.supportingFactIds'), ''), ';', ','), '|', ',') || ',',
                                  ',' || selected.value || ',') > 0)
                order by fact_id collate binary;
                """;
            command.Parameters.AddWithValue("$handler_ids", JsonSerializer.Serialize(selectedHandlerFactIds));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                if (!reader.IsDBNull(0) && !string.IsNullOrWhiteSpace(reader.GetString(0)))
                {
                    symbols.Add(reader.GetString(0));
                    if (symbols.Count > maxTargets) throw new ReportInputLimitException("handler-call-symbol-frontier");
                }
                var properties = ParseProperties(reader.GetString(1));
                foreach (var id in SplitList(properties.GetValueOrDefault("supportingEdgeIds")))
                {
                    supportingEdgeIds.Add(id);
                    // Supporting fact identities are an intermediate admission
                    // set, not graph-frontier symbols. Bound them by the fact
                    // budget; the distinct target symbols derived below remain
                    // independently bounded by maxTargets.
                    if (supportingEdgeIds.Count > maxSupportingFactIds)
                        throw new ReportInputLimitException("handler-call-support-facts");
                }
            }
        }

        if (supportingEdgeIds.Count == 0) return symbols;

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "select target_symbol from facts "
                + "where fact_type = 'CallEdge' and fact_id in (select value from json_each($edge_ids)) "
                + "and evidence_tier = 'Tier1Semantic' "
                + "and target_symbol is not null and trim(target_symbol) <> '' order by fact_id collate binary;";
            command.Parameters.AddWithValue("$edge_ids", JsonSerializer.Serialize(supportingEdgeIds));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                symbols.Add(reader.GetString(0));
                if (symbols.Count > maxTargets) throw new ReportInputLimitException("handler-call-target-frontier");
            }
        }

        var syntaxCalls = new List<(string SourceSymbol, string FilePath, int StartLine, int EndLine, string RuleId, string EvidenceTier, IReadOnlyDictionary<string, string> Properties)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "select source_symbol, file_path, start_line, end_line, rule_id, evidence_tier, properties_json from facts "
                + "where fact_type = 'CallEdge' and rule_id in ($syntax_rule_id, $semantic_rule_id) "
                + "and fact_id in (select value from json_each($edge_ids)) "
                + "and length(cast(properties_json as blob)) <= $max_row_bytes and json_valid(properties_json) "
                + "order by file_path collate binary, start_line, fact_id collate binary;";
            command.Parameters.AddWithValue("$syntax_rule_id", RuleIds.VisualBasicSyntaxCallGraph);
            command.Parameters.AddWithValue("$semantic_rule_id", RuleIds.VisualBasicSemanticCallGraph);
            command.Parameters.AddWithValue("$edge_ids", JsonSerializer.Serialize(supportingEdgeIds));
            command.Parameters.AddWithValue("$max_row_bytes", ReportInputBudget.MaxRowTextBytes);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                syntaxCalls.Add((
                    reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    ParseProperties(reader.GetString(6))));
            }
        }

        var bridgeRequests = syntaxCalls
            .Where(call => string.Equals(call.Properties.GetValueOrDefault("callKind"), "SyntaxInvocation", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(call.Properties.GetValueOrDefault("receiverName"))
                && !string.IsNullOrWhiteSpace(call.Properties.GetValueOrDefault("calleeName"))
                && int.TryParse(call.Properties.GetValueOrDefault("argumentCount"), out _))
            .Select(call =>
            {
                var receiver = call.Properties.GetValueOrDefault("receiverName")!;
                var explicitlyQualifiedField = receiver.StartsWith("Me.", StringComparison.OrdinalIgnoreCase)
                    || receiver.StartsWith("MyBase.", StringComparison.OrdinalIgnoreCase);
                var receiverLookupName = receiver.Split('.').Last();
                var creations = explicitlyQualifiedField
                    ? []
                    : syntaxCalls
                        .Where(creation => IsSupportedVisualBasicReceiverCreation(
                                creation.RuleId,
                                creation.EvidenceTier,
                                creation.Properties.GetValueOrDefault("callKind"))
                            && SameVisualBasicContainingMember(creation.SourceSymbol, creation.Properties, call.SourceSymbol, call.Properties)
                            && string.Equals(creation.FilePath, call.FilePath, StringComparison.OrdinalIgnoreCase)
                            && creation.StartLine <= call.StartLine
                            && IsVisualBasicReceiverCreationInScope(creation.Properties, call.StartLine, call.EndLine)
                            && string.Equals(creation.Properties.GetValueOrDefault("assignedTo"), receiverLookupName, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                var explicitReceiverType = creations.Length == 0
                    ? NormalizeVisualBasicTypeName(call.Properties.GetValueOrDefault("receiverType"))
                    : string.Empty;
                var resolvedType = creations.Length == 1
                    ? NormalizeVisualBasicTypeName(creations[0].Properties.GetValueOrDefault("calleeContainingType")
                        ?? creations[0].Properties.GetValueOrDefault("calleeName"))
                    : creations.Length == 0 && !string.IsNullOrWhiteSpace(explicitReceiverType)
                        ? explicitReceiverType
                        : string.Empty;
                return !string.IsNullOrWhiteSpace(resolvedType)
                    ? new
                    {
                        TypeName = resolvedType,
                        SimpleTypeName = SimpleVisualBasicTypeName(resolvedType),
                        MethodName = call.Properties.GetValueOrDefault("calleeName")!,
                        ArgumentCount = int.Parse(call.Properties.GetValueOrDefault("argumentCount")!)
                    }
                    : null;
            })
            .Where(request => request is not null && !string.IsNullOrWhiteSpace(request.TypeName))
            .Select(request => request!)
            .ToArray();
        if (bridgeRequests.Length == 0)
        {
            return symbols;
        }

        var requestedTypes = bridgeRequests.Select(request => request.TypeName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var requestedSimpleTypes = bridgeRequests
            .Where(request => !request.TypeName.Contains('.') && !request.TypeName.Contains('+'))
            .Select(request => request.SimpleTypeName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var requestedArities = bridgeRequests
            .Select(request => request.ArgumentCount.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var declarationCandidates = new List<(string TargetSymbol, IReadOnlyDictionary<string, string> Properties)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "select target_symbol, properties_json from facts "
                + "where fact_type = $fact_type and rule_id = $rule_id and evidence_tier = $evidence_tier "
                + "and target_symbol is not null and trim(target_symbol) <> '' "
                + "and length(cast(properties_json as blob)) <= $max_row_bytes and json_valid(properties_json) "
                + "and cast(json_extract(properties_json, '$.methodName') as text) collate nocase "
                + "in (select value from json_each($method_names)) "
                + "and cast(json_extract(properties_json, '$.parameterCount') as text) "
                + "in (select value from json_each($arities)) "
                + "and (cast(json_extract(properties_json, '$.containingType') as text) collate nocase "
                + "in (select value from json_each($type_names)) "
                + "or cast(json_extract(properties_json, '$.containingType') as text) collate nocase "
                + "in (select value from json_each($simple_type_names)) "
                + "or exists (select 1 from json_each($simple_type_names) simple "
                + "where lower(coalesce(cast(json_extract(properties_json, '$.containingType') as text), '')) "
                + "like '%.' || lower(cast(simple.value as text)) "
                + "or lower(coalesce(cast(json_extract(properties_json, '$.containingType') as text), '')) "
                + "like '%+' || lower(cast(simple.value as text)))) "
                + "order by target_symbol collate binary limit $candidate_limit;";
            command.Parameters.AddWithValue("$fact_type", FactTypes.MethodDeclared);
            command.Parameters.AddWithValue("$rule_id", RuleIds.VisualBasicSemanticDeclarations);
            command.Parameters.AddWithValue("$evidence_tier", EvidenceTiers.Tier1Semantic);
            command.Parameters.AddWithValue("$max_row_bytes", ReportInputBudget.MaxRowTextBytes);
            command.Parameters.AddWithValue("$method_names", JsonSerializer.Serialize(bridgeRequests.Select(request => request.MethodName).Distinct(StringComparer.OrdinalIgnoreCase)));
            command.Parameters.AddWithValue("$arities", JsonSerializer.Serialize(requestedArities));
            command.Parameters.AddWithValue("$type_names", JsonSerializer.Serialize(requestedTypes));
            command.Parameters.AddWithValue("$simple_type_names", JsonSerializer.Serialize(requestedSimpleTypes));
            command.Parameters.AddWithValue("$candidate_limit", maxTargets + 1L);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                declarationCandidates.Add((reader.GetString(0), ParseProperties(reader.GetString(1))));
                if (declarationCandidates.Count > maxTargets)
                {
                    throw new ReportInputLimitException("handler-call-target-frontier");
                }
            }
        }

        foreach (var request in bridgeRequests)
        {
            var matches = declarationCandidates
                .Where(candidate => VisualBasicTypeMatches(
                        CombinedDependencyReporter.FirstValue(candidate.Properties, "qualifiedContainingType", "containingType") ?? string.Empty,
                        request.TypeName)
                    && string.Equals(candidate.Properties.GetValueOrDefault("methodName"), request.MethodName, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(candidate.Properties.GetValueOrDefault("parameterCount"), out var parameterCount)
                    && parameterCount == request.ArgumentCount)
                .Select(candidate => candidate.TargetSymbol)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (matches.Length == 1)
            {
                symbols.Add(matches[0]);
                if (symbols.Count > maxTargets)
                {
                    throw new ReportInputLimitException("handler-call-target-frontier");
                }
            }
        }

        return symbols;

        static bool IsSupportedVisualBasicReceiverCreation(string? ruleId, string? evidenceTier, string? callKind) =>
            ruleId == RuleIds.VisualBasicSyntaxCallGraph
                && string.Equals(callKind, "SyntaxObjectCreation", StringComparison.Ordinal)
            || ruleId == RuleIds.VisualBasicSemanticCallGraph
                && evidenceTier == EvidenceTiers.Tier1Semantic
                && string.Equals(callKind, "SemanticObjectCreation", StringComparison.Ordinal);
    }

    private static CombinedFactRow ReadProjectedFact(SqliteDataReader reader, CombinedReportSource source, bool combinedParser = false) => new(
        $"{source.SourceIndexId}:{reader.GetString(0)}", source.SourceIndexId, source.Label,
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.GetString(4), reader.GetString(5), reader.GetString(6),
        reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8),
        reader.IsDBNull(9) ? null : reader.GetString(9), reader.GetString(10), reader.GetInt32(11), reader.GetInt32(12),
        combinedParser ? CombinedDependencyReporter.ParseProperties(reader.GetString(13)) : ParseProperties(reader.GetString(13)),
        reader.IsDBNull(14) ? null : reader.GetString(14),
        reader.IsDBNull(16) ? null : reader.GetString(16));

    private static bool IsCompactBodyEvidenceFactType(string factType) =>
        factType == FactTypes.MethodInvoked || IsSourceBodyEvidenceFactType(factType);

    private static string EscapeSqliteGlob(string literal)
    {
        var builder = new System.Text.StringBuilder(literal.Length + 8);
        foreach (var ch in literal)
        {
            if (ch is '*' or '?' or '[')
            {
                builder.Append('[').Append(ch).Append(']');
            }
            else
            {
                builder.Append(ch);
            }
        }
        return builder.ToString();
    }
}
