using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceMap.Core;

namespace TraceMap.Reporting;

public static class WebFormsVisualBasicReceiverBridgeAudit
{
    private sealed record Fact(string SourceId, string SourceLabel, string? ProjectPath, string Id,
        string? SourceSymbol, string FilePath, int Line, string RuleId, string Tier,
        IReadOnlyDictionary<string, string> Properties);

    private sealed record SurfaceReachabilityResult(
        HashSet<string> ReachableNodeIds,
        bool Truncated,
        IReadOnlyList<string> LimitReasons);

    public static IReadOnlyList<string> Run(string indexPath, string packetPath, string surfaceId,
        bool includePrivateIdentities = false, string? focusHandlerName = null, string? focusCreatedTypeName = null,
        bool includeWholeIndexDiagnostics = false,
        int maxSurfaceTraversalDepth = 32, int maxSurfaceTraversalVisitedNodes = 20_000)
    {
        if (maxSurfaceTraversalDepth <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxSurfaceTraversalDepth));
        if (maxSurfaceTraversalVisitedNodes <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxSurfaceTraversalVisitedNodes));
        if (new FileInfo(packetPath).Length is <= 0 or > 512 * 1024 * 1024)
            throw new InvalidDataException("ReceiverBridgeAuditInputLimit");
        using var packet = JsonDocument.Parse(File.ReadAllText(packetPath));
        var root = packet.RootElement;
        if (root.GetProperty("schemaVersion").GetString() != "webforms-modernization-packet.v1")
            throw new InvalidDataException("ReceiverBridgeAuditSchemaMismatch");
        var primary = root.GetProperty("sources")[0];
        var scan = primary.GetProperty("scanId").GetString();
        var commit = primary.GetProperty("commitSha").GetString();
        var selectedChains = root.GetProperty("eventChains").EnumerateArray()
            .Where(chain => chain.GetProperty("surfaceId").GetString() == surfaceId)
            .ToArray();
        var selectedHandlerSymbols = selectedChains
            .Where(chain => chain.TryGetProperty("handlerSymbol", out var symbol)
                && !string.IsNullOrWhiteSpace(symbol.GetString()))
            .Select(chain => chain.GetProperty("handlerSymbol").GetString()!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var ids = selectedChains
            .SelectMany(chain => chain.GetProperty("supportingEdgeIds").EnumerateArray().Select(id => id.GetString())
                .Concat(chain.TryGetProperty("callEvidence", out var evidence)
                    ? evidence.EnumerateArray().Select(item => item.GetProperty("callEvidenceId").GetString())
                    : []))
            .Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = indexPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        db.Open();
        using var transaction = db.BeginTransaction(deferred: true);
        var facts = new List<Fact>();
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                select source_index_id,
                       coalesce((select label from index_sources where index_sources.source_index_id=combined_facts.source_index_id), source_index_id),
                       project_path, combined_fact_id, source_symbol, file_path, start_line,
                       rule_id, evidence_tier, properties_json
                from combined_facts
                where scan_id=$scan and commit_sha=$commit and fact_type='CallEdge'
                  and (original_fact_id in (select value from json_each($ids))
                       or combined_fact_id in (select value from json_each($ids)))
                order by file_path, start_line, combined_fact_id;
                """;
            command.Parameters.AddWithValue("$scan", scan!);
            command.Parameters.AddWithValue("$commit", commit!);
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(ids));
            using var reader = command.ExecuteReader();
            while (reader.Read()) facts.Add(ReadFact(reader));
        }
        if (facts.Count > 10_000) throw new InvalidDataException("ReceiverBridgeAuditInputLimit");

        var calls = facts.Where(fact => fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph
            && Value(fact, "callKind") == "SyntaxInvocation"
            && !string.IsNullOrWhiteSpace(Value(fact, "receiverName"))
            && !IsExplicitSelfReceiver(Value(fact, "receiverName")))
            .ToArray();
        var creations = facts.Where(IsCreation).ToArray();
        var methodNames = calls.Select(call => Value(call, "calleeName"))
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var declarations = new List<Fact>();
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                select source_index_id,
                       coalesce((select label from index_sources where index_sources.source_index_id=combined_facts.source_index_id), source_index_id),
                       project_path, combined_fact_id, source_symbol, file_path, start_line,
                       rule_id, evidence_tier, properties_json
                from combined_facts
                where fact_type='MethodDeclared'
                  and ((rule_id=$semantic_rule and evidence_tier=$semantic_tier)
                       or (rule_id=$syntax_rule and evidence_tier=$syntax_tier))
                  and json_valid(properties_json)
                  and coalesce(cast(json_extract(properties_json,'$.methodName') as text),
                               cast(json_extract(properties_json,'$.name') as text)) collate nocase
                      in (select value from json_each($names))
                order by combined_fact_id limit 10001;
                """;
            command.Parameters.AddWithValue("$semantic_rule", RuleIds.VisualBasicSemanticDeclarations);
            command.Parameters.AddWithValue("$semantic_tier", EvidenceTiers.Tier1Semantic);
            command.Parameters.AddWithValue("$syntax_rule", RuleIds.VisualBasicSyntaxDeclarations);
            command.Parameters.AddWithValue("$syntax_tier", EvidenceTiers.Tier3SyntaxOrTextual);
            command.Parameters.AddWithValue("$names", JsonSerializer.Serialize(methodNames));
            using var reader = command.ExecuteReader();
            while (reader.Read()) declarations.Add(ReadFact(reader));
        }
        if (declarations.Count > 10_000) throw new InvalidDataException("ReceiverBridgeAuditInputLimit");

        var bodySymbols = new List<(string SourceId, string Symbol, string FilePath, int Line)>();
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "select source_index_id, source_symbol, file_path, start_line from combined_facts "
                + "where source_symbol is not null and trim(source_symbol)<>'' and ("
                + "(fact_type='CallEdge' and (rule_id=$syntax_call_rule or (rule_id=$semantic_call_rule and evidence_tier=$semantic_tier))) "
                + "or (fact_type='MethodInvoked' and rule_id=$semantic_invocation_rule and evidence_tier=$semantic_tier) "
                + "or (fact_type='ObjectCreated' and (rule_id=$syntax_creation_rule or (rule_id=$semantic_creation_rule and evidence_tier=$semantic_tier)))) "
                + "and exists (select 1 from json_each($method_names) names "
                + "where instr(lower(source_symbol), lower(cast(names.value as text))) > 0) "
                + "order by source_index_id, source_symbol, file_path, start_line, combined_fact_id limit 10001;";
            command.Parameters.AddWithValue("$syntax_call_rule", RuleIds.VisualBasicSyntaxCallGraph);
            command.Parameters.AddWithValue("$semantic_call_rule", RuleIds.VisualBasicSemanticCallGraph);
            command.Parameters.AddWithValue("$semantic_invocation_rule", RuleIds.VisualBasicSemanticMethodInvocation);
            command.Parameters.AddWithValue("$syntax_creation_rule", RuleIds.VisualBasicSyntaxObjectCreation);
            command.Parameters.AddWithValue("$semantic_creation_rule", RuleIds.VisualBasicSemanticObjectCreation);
            command.Parameters.AddWithValue("$semantic_tier", EvidenceTiers.Tier1Semantic);
            command.Parameters.AddWithValue("$method_names", JsonSerializer.Serialize(methodNames));
            using var reader = command.ExecuteReader();
            while (reader.Read()) bodySymbols.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3)));
        }
        if (bodySymbols.Count > 10_000) throw new InvalidDataException("ReceiverBridgeAuditInputLimit");

        var results = new Dictionary<string, int>(StringComparer.Ordinal);
        void Hit(string value) => results[value] = results.GetValueOrDefault(value) + 1;
        void Add(string value, int count)
        {
            if (count > 0) results[value] = results.GetValueOrDefault(value) + count;
        }
        foreach (var call in calls)
        {
            if (!int.TryParse(Value(call, "argumentCount"), out var arity) || string.IsNullOrWhiteSpace(Value(call, "calleeName")))
            { Hit("invocation-metadata-unavailable"); continue; }
            var receiver = Value(call, "receiverName");
            var matches = creations.Where(creation => creation.SourceId == call.SourceId
                && creation.FilePath.Equals(call.FilePath, StringComparison.OrdinalIgnoreCase)
                && creation.Line <= call.Line
                && SameMember(creation, call)
                && string.Equals(Value(creation, "assignedTo"), receiver, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 1) { Hit("receiver-creation-ambiguous"); continue; }
            var retainedReceiverType = SimpleType(Value(call, "receiverType"));
            if (matches.Length == 0 && string.IsNullOrWhiteSpace(retainedReceiverType))
            { Hit("receiver-creation-unavailable"); continue; }
            var type = matches.Length == 1
                ? SimpleType(Value(matches[0], "calleeContainingType") ?? Value(matches[0], "calleeName"))
                : retainedReceiverType;
            if (string.IsNullOrWhiteSpace(type)) { Hit("receiver-type-unavailable"); continue; }
            var targets = declarations.Where(declaration => declaration.RuleId == RuleIds.VisualBasicSemanticDeclarations &&
                SimpleType(Value(declaration, "containingType")).Equals(type, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Value(declaration, "methodName"), Value(call, "calleeName"), StringComparison.OrdinalIgnoreCase)
                && int.TryParse(Value(declaration, "parameterCount"), out var count) && count == arity).ToArray();
            if (targets.Length != 0)
            {
                Hit(targets.Length == 1 ? "ready-semantic" : "semantic-target-ambiguous");
                continue;
            }
            var callName = Value(call, "calleeName")!;
            var syntaxNameTargets = declarations.Where(declaration => declaration.RuleId == RuleIds.VisualBasicSyntaxDeclarations
                    && string.Equals(Value(declaration, "methodName") ?? Value(declaration, "name"), callName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var syntaxTypeTargets = syntaxNameTargets.Where(declaration =>
                    SimpleType(Value(declaration, "containingType")).Equals(type, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var bodyMembers = bodySymbols
                .Select(body => new { body.SourceId, Member = QualifiedMemberKey(body.Symbol) })
                .Where(body => body.Member is not null)
                .Select(body => new { body.SourceId, Member = body.Member!.Value })
                .ToArray();
            var bodyNameArity = bodyMembers.Where(body => body.Member.Name.Equals(callName, StringComparison.OrdinalIgnoreCase)
                    && body.Member.Arity == arity).ToArray();
            var bodyTypeName = bodyMembers.Where(body => body.Member.Type.Equals(type, StringComparison.OrdinalIgnoreCase)
                    && body.Member.Name.Equals(callName, StringComparison.OrdinalIgnoreCase)).ToArray();
            var bodyExact = bodyNameArity.Where(body => body.Member.Type.Equals(type, StringComparison.OrdinalIgnoreCase)).ToArray();
            Add("candidate.syntax-name", syntaxNameTargets.Length);
            Add("candidate.syntax-type-name", syntaxTypeTargets.Length);
            Add("candidate.body-name-arity", bodyNameArity.Length);
            Add("candidate.body-type-name", bodyTypeName.Length);
            Add("candidate.body-exact", bodyExact.Length);
            var syntaxTargets = syntaxTypeTargets.Where(declaration => bodyExact.Any(body => body.SourceId == declaration.SourceId)).ToArray();
            if (syntaxTargets.Length == 0)
            {
                if (syntaxTypeTargets.Length == 0 && syntaxNameTargets.Length > 0) Hit("syntax-declaration-type-mismatch");
                else if (bodyExact.Length == 0 && bodyNameArity.Length > 0) Hit("body-type-mismatch");
                else if (bodyExact.Length == 0 && bodyTypeName.Length > 0) Hit("body-arity-mismatch");
                else if (bodyExact.Length == 0) Hit("body-member-unavailable");
                else Hit("declaration-body-source-mismatch");
                continue;
            }
            var syntaxDestinations = syntaxTargets
                .SelectMany(declaration => bodyExact
                    .Where(body => body.SourceId == declaration.SourceId)
                    .Select(body => $"{body.SourceId}\0{body.Member.Type}\0{body.Member.Name}\0{body.Member.Arity}"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            Hit(syntaxDestinations switch { 0 => "target-unavailable", 1 => "ready-syntax", _ => "syntax-target-ambiguous" });
        }

        var semanticDeclarations = declarations.Count(fact => fact.RuleId == RuleIds.VisualBasicSemanticDeclarations);
        var syntaxDeclarations = declarations.Count(fact => fact.RuleId == RuleIds.VisualBasicSyntaxDeclarations);
        var graphInventory = CombinedDependencyPathReporter.BuildGraphInventoryAsync(indexPath)
            .GetAwaiter().GetResult();
        var graphReceiverGaps = graphInventory.Gaps
            .Where(gap => gap.RuleId == "combined.paths.projectless-vb-receiver-bridge.v1")
            .ToArray();
        var graphGapCalls = new Dictionary<string, Fact>(StringComparer.Ordinal);
        var graphGapFactIds = graphReceiverGaps
            .Select(gap => gap.CombinedFactId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (graphGapFactIds.Length > 0)
        {
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "select source_index_id, coalesce((select label from index_sources where index_sources.source_index_id=combined_facts.source_index_id), source_index_id), "
                + "project_path, combined_fact_id, source_symbol, file_path, start_line, rule_id, evidence_tier, properties_json "
                + "from combined_facts where combined_fact_id in (select value from json_each($ids)) order by combined_fact_id limit 10001;";
            command.Parameters.AddWithValue("$ids", JsonSerializer.Serialize(graphGapFactIds));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var fact = ReadFact(reader);
                graphGapCalls[fact.Id] = fact;
            }
            if (graphGapCalls.Count > 10_000) throw new InvalidDataException("ReceiverBridgeAuditInputLimit");
        }
        var selectedHandlerFactIds = selectedChains
            .Where(chain => chain.TryGetProperty("handlerFactId", out var handlerFactId)
                && !string.IsNullOrWhiteSpace(handlerFactId.GetString()))
            .Select(chain => chain.GetProperty("handlerFactId").GetString()!)
            .Distinct(StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);
        var selectedCallFactIds = calls.Select(selected => selected.Id).ToHashSet(StringComparer.Ordinal);
        var surfaceReachability = CollectReachableSurfaceNodeIds(
            graphInventory,
            selectedHandlerFactIds,
            selectedHandlerSymbols,
            selectedCallFactIds,
            maxSurfaceTraversalDepth,
            maxSurfaceTraversalVisitedNodes);
        var reachableSurfaceNodeIds = surfaceReachability.ReachableNodeIds;
        var relevantGraphReceiverGaps = graphReceiverGaps
            .Where(gap => gap.CombinedFactId is not null
                && graphGapCalls.TryGetValue(gap.CombinedFactId, out var call)
                && (selectedCallFactIds.Contains(gap.CombinedFactId)
                    || (gap.NodeId is not null && reachableSurfaceNodeIds.Contains(gap.NodeId))
                    || (!string.IsNullOrWhiteSpace(call.SourceSymbol)
                        && selectedHandlerSymbols.Any(handler => SameQualifiedMember(handler, call.SourceSymbol)))))
            .ToArray();
        var output = new List<string>
        {
            surfaceReachability.Truncated ? "receiverBridgeAudit=partial" : "receiverBridgeAudit=valid",
            $"receiverBridgeSurfaceReachability={(surfaceReachability.Truncated ? "partial" : "complete")}",
            $"receiverBridgeSurfaceReachabilityTruncated={(surfaceReachability.Truncated ? "true" : "false")}",
            $"supportingCallFacts={facts.Count}",
            $"syntaxReceiverInvocations={calls.Length}",
            $"receiverCreations={creations.Length}",
            $"semanticMethodCandidates={semanticDeclarations}",
            $"syntaxMethodCandidates={syntaxDeclarations}",
            $"receiverBodySymbols={bodySymbols.Select(body => $"{body.SourceId}\0{body.Symbol}").Distinct(StringComparer.OrdinalIgnoreCase).Count()}"
        };
        if (surfaceReachability.Truncated)
        {
            output.Add($"receiverBridgeSurfaceReachabilityLimitReasons={string.Join(',', surfaceReachability.LimitReasons)}");
        }
        output.AddRange(results.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"receiverBridgeStatus.{pair.Key}={pair.Value}"));
        if (includeWholeIndexDiagnostics)
        {
            output.AddRange(graphReceiverGaps
                .GroupBy(gap => gap.GapKind, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"receiverBridgeWholeIndexGraphGap.{group.Key}={group.Count()}"));
        }
        output.AddRange(relevantGraphReceiverGaps
            .GroupBy(gap => gap.GapKind, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => $"receiverBridgeRelevantGraphGap.{group.Key}={group.Count()}"));
        output.AddRange(relevantGraphReceiverGaps
            .GroupBy(gap => gap.Reason ?? "unavailable", StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => $"receiverBridgeRelevantGraphGapReason.{group.Key}={group.Count()}"));
        if (surfaceReachability.Truncated)
        {
            var matchedGapIds = relevantGraphReceiverGaps.Select(gap => gap.GapId).ToHashSet(StringComparer.Ordinal);
            output.AddRange(graphReceiverGaps
                .Where(gap => !matchedGapIds.Contains(gap.GapId))
                .GroupBy(gap => gap.GapKind, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"receiverBridgeUnclassifiedTruncatedGraphGap.{group.Key}={group.Count()}"));
        }
        if (focusHandlerName is not null)
            AddFocusedConstructorAudit(output, db, transaction, graphInventory, selectedHandlerSymbols,
                focusHandlerName, focusCreatedTypeName);
        if (includePrivateIdentities)
        {
            output.Add("receiverBridgePrivate=enabled");
            AddPrivateExecProcDownstreamLeaves(output, graphInventory);
            var privateGapIndex = 0;
            foreach (var gap in relevantGraphReceiverGaps
                .OrderBy(gap => gap.FilePath, StringComparer.Ordinal)
                .ThenBy(gap => gap.StartLine)
                .ThenBy(gap => gap.GapKind, StringComparer.Ordinal)
                .Take(100))
            {
                privateGapIndex++;
                var call = graphGapCalls[gap.CombinedFactId!];
                output.Add($"receiverBridgePrivate.graphGap-{privateGapIndex:D2}.kind={gap.GapKind};sourceIndex={call.SourceLabel};project={call.ProjectPath ?? "unavailable"};file={gap.FilePath};line={gap.StartLine};source={call.SourceSymbol};callee={Value(call, "calleeName") ?? "unavailable"};receiver={Value(call, "receiverName") ?? "unavailable"};receiverType={Value(call, "receiverType") ?? "unavailable"};arity={Value(call, "argumentCount") ?? "unavailable"};argumentTypes={Value(call, "argumentTypes") ?? "unavailable"};reason={gap.Reason};candidates={gap.CandidateCount ?? 0}");
                if (gap.Reason == "receiver-provenance-unavailable")
                {
                    output.Add($"receiverBridgePrivate.graphGap-{privateGapIndex:D2}.provenance={ReadReceiverProvenanceFacts(db, transaction, call)}");
                }
                else
                {
                    output.Add($"receiverBridgePrivate.graphGap-{privateGapIndex:D2}.targets={ReadReceiverTargetFacts(db, transaction, call)}");
                }
            }
            output.Add($"receiverBridgePrivate.graphGaps={graphReceiverGaps.Length}");
            output.Add($"receiverBridgePrivate.relevantGraphGaps={privateGapIndex}");
            var privateIndex = 0;
            var callStatusIndex = 0;
            foreach (var call in calls)
            {
                var matches = creations.Where(creation => creation.SourceId == call.SourceId
                    && creation.FilePath.Equals(call.FilePath, StringComparison.OrdinalIgnoreCase)
                    && creation.Line <= call.Line && SameMember(creation, call)
                    && string.Equals(Value(creation, "assignedTo"), Value(call, "receiverName"), StringComparison.OrdinalIgnoreCase)).ToArray();
                var sameMemberCreations = creations.Where(creation => creation.SourceId == call.SourceId
                        && creation.FilePath.Equals(call.FilePath, StringComparison.OrdinalIgnoreCase)
                        && creation.Line <= call.Line && SameMember(creation, call))
                    .OrderBy(creation => creation.Line).ThenBy(creation => creation.Id, StringComparer.Ordinal)
                    .Take(20)
                    .Select(creation => $"line={creation.Line},assignedTo={Value(creation, "assignedTo") ?? "unavailable"},type={SimpleType(Value(creation, "calleeContainingType") ?? Value(creation, "calleeName"))}")
                    .ToArray();
                callStatusIndex++;
                output.Add($"receiverBridgePrivate.callStatus-{callStatusIndex:D2}.line={call.Line};source={call.SourceSymbol ?? "unavailable"};callee={Value(call, "calleeName") ?? "unavailable"};arity={Value(call, "argumentCount") ?? "unavailable"};receiver={Value(call, "receiverName") ?? "unavailable"};matchingCreations={matches.Length};sameMemberCreations={string.Join('|', sameMemberCreations)}");
                if (matches.Length != 1 || !int.TryParse(Value(call, "argumentCount"), out var arity)) continue;
                privateIndex++;
                var name = Value(call, "calleeName") ?? "unavailable";
                var type = SimpleType(Value(matches[0], "calleeContainingType") ?? Value(matches[0], "calleeName"));
                var declarationTypes = declarations
                    .Where(declaration => string.Equals(Value(declaration, "methodName") ?? Value(declaration, "name"), name, StringComparison.OrdinalIgnoreCase))
                    .Select(declaration => Value(declaration, "containingType") ?? "unavailable")
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
                var declarationSources = declarations
                    .Where(declaration => string.Equals(Value(declaration, "methodName") ?? Value(declaration, "name"), name, StringComparison.OrdinalIgnoreCase))
                    .Select(declaration => declaration.SourceId).ToHashSet(StringComparer.Ordinal);
                var nearbyBodies = bodySymbols
                    .Where(body => declarationSources.Contains(body.SourceId)
                        && body.Symbol.Contains(name, StringComparison.OrdinalIgnoreCase))
                    .Select(body => body.Symbol).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
                var declarationSites = declarations
                    .Where(declaration => string.Equals(Value(declaration, "methodName") ?? Value(declaration, "name"), name, StringComparison.OrdinalIgnoreCase))
                    .Select(declaration => $"source={declaration.SourceLabel};project={declaration.ProjectPath ?? "unavailable"};type={Value(declaration, "containingType") ?? "unavailable"};site={declaration.FilePath}:{declaration.Line};rule={declaration.RuleId};tier={declaration.Tier}")
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(20).ToArray();
                var sameFileBodies = declarations
                    .Where(declaration => string.Equals(Value(declaration, "methodName") ?? Value(declaration, "name"), name, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(declaration => bodySymbols.Where(body => body.SourceId == declaration.SourceId
                            && body.FilePath.Equals(declaration.FilePath, StringComparison.OrdinalIgnoreCase))
                        .Select(body => $"{body.Symbol}@{body.Line}"))
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Take(30).ToArray();
                output.Add($"receiverBridgePrivate.call-{privateIndex:D2}.line={call.Line};callee={name};arity={arity};receiverType={type}");
                output.Add($"receiverBridgePrivate.call-{privateIndex:D2}.declarationTypes={string.Join('|', declarationTypes)}");
                output.Add($"receiverBridgePrivate.call-{privateIndex:D2}.declarationSites={string.Join('|', declarationSites)}");
                output.Add($"receiverBridgePrivate.call-{privateIndex:D2}.receiverTypeMethods={string.Join('|', ReadReceiverTypeMethods(db, transaction, type))}");
                output.Add($"receiverBridgePrivate.call-{privateIndex:D2}.nearbyBodySymbols={string.Join('|', nearbyBodies)}");
                output.Add($"receiverBridgePrivate.call-{privateIndex:D2}.sameFileBodySymbols={string.Join('|', sameFileBodies)}");
            }
            output.Add($"receiverBridgePrivate.calls={privateIndex}");
            output.Add($"receiverBridgePrivate.callStatuses={callStatusIndex}");
        }
        return output;
    }

    private static void AddFocusedConstructorAudit(List<string> output, SqliteConnection db,
        SqliteTransaction transaction, CombinedPathGraphInventory graph,
        IReadOnlyList<string> selectedHandlerSymbols, string handlerName, string? createdTypeName)
    {
        static bool SafeName(string value) => value.Length is > 0 and <= 128
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.');
        static string SafeReason(string? reason) => reason is { Length: > 0 and <= 128 }
            && reason.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.')
                ? reason : "unavailable";
        if (!SafeName(handlerName) || createdTypeName is not null && !SafeName(createdTypeName))
            throw new InvalidDataException("ReceiverBridgeAuditFocusInvalid");
        var handlers = selectedHandlerSymbols
            .Where(symbol => symbol.Contains(handlerName, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        output.Add("constructorHopAudit=valid");
        output.Add($"constructorHopHandlerMatches={handlers.Length}");
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "select count(*) from combined_facts where rule_id=$rule;";
            command.Parameters.AddWithValue("$rule", RuleIds.DotNetIlCall);
            output.Add($"constructorHopCompiledIlCallFactsInIndex={Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture)}");
        }
        if (handlers.Length != 1) return;

        var creations = new List<Fact>();
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "select source_index_id, source_index_id, project_path, combined_fact_id, "
                + "source_symbol, file_path, start_line, rule_id, evidence_tier, properties_json "
                + "from combined_facts where fact_type='ObjectCreated' and rule_id=$rule "
                + "and source_symbol=$handler collate nocase order by combined_fact_id limit 10001;";
            command.Parameters.AddWithValue("$rule", RuleIds.VisualBasicSyntaxObjectCreation);
            command.Parameters.AddWithValue("$handler", handlers[0]);
            using var reader = command.ExecuteReader();
            while (reader.Read()) creations.Add(ReadFact(reader));
        }
        if (creations.Count > 10_000) throw new InvalidDataException("ReceiverBridgeAuditInputLimit");
        var selectedCreations = creations.Where(creation => createdTypeName is null
                || string.Equals(SimpleType(Value(creation, "createdType")), createdTypeName,
                    StringComparison.OrdinalIgnoreCase))
            .ToArray();
        output.Add($"constructorHopCreationFacts={selectedCreations.Length}");
        var declarations = new List<Fact>();
        if (selectedCreations.Length > 0)
        {
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "select source_index_id, source_index_id, project_path, combined_fact_id, "
                + "source_symbol, file_path, start_line, rule_id, evidence_tier, properties_json "
                + "from combined_facts where fact_type='MethodDeclared' and rule_id=$rule "
                + "and json_valid(properties_json) and "
                + "coalesce(cast(json_extract(properties_json,'$.methodName') as text), "
                + "cast(json_extract(properties_json,'$.name') as text), '')='New' "
                + "order by combined_fact_id limit 10001;";
            command.Parameters.AddWithValue("$rule", RuleIds.VisualBasicSyntaxDeclarations);
            using var reader = command.ExecuteReader();
            while (reader.Read()) declarations.Add(ReadFact(reader));
            if (declarations.Count > 10_000) throw new InvalidDataException("ReceiverBridgeAuditInputLimit");
        }
        foreach (var (creation, index) in selectedCreations.Take(20).Select((item, index) => (item, index + 1)))
        {
            var bridges = graph.Edges.Where(edge => edge.EdgeKind == "projectless-vb-constructor-bridge"
                    && edge.SupportingFactIds.Contains(creation.Id, StringComparer.Ordinal)).ToArray();
            var gaps = graph.Gaps.Where(gap => gap.RuleId == "combined.paths.projectless-vb-constructor-bridge.v1"
                    && gap.CombinedFactId == creation.Id).ToArray();
            var imported = (Value(creation, "importedNamespaces") ?? string.Empty)
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var type = Value(creation, "createdType") ?? string.Empty;
            var arity = Value(creation, "argumentCount");
            static string DeclaringType(Fact declaration) =>
                Value(declaration, "qualifiedContainingType") ?? Value(declaration, "containingType") ?? string.Empty;
            var simpleCandidates = declarations.Where(declaration =>
                string.Equals(SimpleType(DeclaringType(declaration)), SimpleType(type), StringComparison.OrdinalIgnoreCase)
                && string.Equals(Value(declaration, "parameterCount"), arity, StringComparison.Ordinal)).ToArray();
            var qualifiedNames = imported.Append(Value(creation, "lexicalNamespace") ?? string.Empty)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => $"{name}.{type}")
                .Append(type).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var qualifiedCandidates = simpleCandidates.Count(declaration => qualifiedNames.Contains(DeclaringType(declaration)));
            var prefix = $"constructorHopCreation-{index:D2}";
            output.Add($"{prefix}.qualifiedCreatedType={Value(creation, "createdType")?.Contains('.') == true}");
            output.Add($"{prefix}.importedNamespaceCount={imported.Length}");
            output.Add($"{prefix}.lexicalNamespaceAvailable={!string.IsNullOrWhiteSpace(Value(creation, "lexicalNamespace"))}");
            output.Add($"{prefix}.simpleConstructorCandidates={simpleCandidates.Length}");
            output.Add($"{prefix}.qualifiedConstructorCandidates={qualifiedCandidates}");
            output.Add($"{prefix}.bridgeEdges={bridges.Length}");
            output.Add($"{prefix}.bridgeGapCount={gaps.Length}");
            foreach (var group in gaps.GroupBy(gap => SafeReason(gap.Reason), StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal))
                output.Add($"{prefix}.bridgeGapReason.{group.Key}={group.Count()}");
            var receiverEdges = graph.Edges.Count(edge => edge.EdgeKind == "projectless-vb-receiver-bridge"
                && bridges.Any(bridge => bridge.ToNodeId == edge.FromNodeId));
            output.Add($"{prefix}.constructorReceiverEdges={receiverEdges}");
            var receiverGaps = graph.Gaps.Where(gap => gap.RuleId == "combined.paths.projectless-vb-receiver-bridge.v1"
                && bridges.Any(bridge => bridge.ToNodeId == gap.NodeId)).ToArray();
            foreach (var group in receiverGaps.GroupBy(gap => SafeReason(gap.Reason), StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal))
                output.Add($"{prefix}.constructorReceiverGapReason.{group.Key}={group.Count()}");
            if (bridges.Length == 1)
                AddFocusedConstructorAdjacency(output, graph, bridges[0].ToNodeId, prefix);
        }
        if (selectedCreations.Length > 20) output.Add("constructorHopCreationsTruncated=True");
    }

    private static void AddFocusedConstructorAdjacency(List<string> output,
        CombinedPathGraphInventory graph, string startNodeId, string prefix)
    {
        const int maxDepth = 12;
        const int maxNodes = 1_000;
        const int maxEdgesPerDepth = 10_000;
        static string SafeCategory(string? value) => value is { Length: > 0 and <= 128 }
            && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '.')
                ? value : "unavailable";
        var nodesById = graph.Nodes.ToDictionary(node => node.NodeId, StringComparer.Ordinal);
        var edgesBySource = graph.Edges.GroupBy(edge => edge.FromNodeId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var gapsByNode = graph.Gaps.Where(gap => gap.NodeId is not null)
            .GroupBy(gap => gap.NodeId!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal) { startNodeId };
        var frontier = new List<string> { startNodeId };
        for (var depth = 0; depth <= maxDepth && frontier.Count > 0; depth++)
        {
            var depthPrefix = $"{prefix}.adjacencyDepth-{depth:D2}";
            output.Add($"{depthPrefix}.nodes={frontier.Count}");
            foreach (var group in frontier.SelectMany(nodeId => nodesById.TryGetValue(nodeId, out var node)
                    && node.SurfaceKind is not null ? new[] { SafeCategory(node.SurfaceKind) } : [])
                .GroupBy(value => value, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
                output.Add($"{depthPrefix}.surfaceKind.{group.Key}={group.Count()}");
            foreach (var group in frontier.SelectMany(nodeId => gapsByNode.GetValueOrDefault(nodeId, []))
                .Select(gap => SafeCategory(gap.Reason))
                .GroupBy(value => value, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
                output.Add($"{depthPrefix}.gapReason.{group.Key}={group.Count()}");
            var outgoing = frontier.SelectMany(nodeId => edgesBySource.GetValueOrDefault(nodeId, []))
                .OrderBy(edge => edge.EdgeId, StringComparer.Ordinal).Take(maxEdgesPerDepth + 1).ToArray();
            if (outgoing.Length > maxEdgesPerDepth)
            {
                output.Add($"{prefix}.adjacencyLimit=edges");
                return;
            }
            output.Add($"{depthPrefix}.outgoingEdges={outgoing.Length}");
            foreach (var group in outgoing.Select(edge => SafeCategory(edge.EdgeKind))
                .GroupBy(value => value, StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal))
                output.Add($"{depthPrefix}.edgeKind.{group.Key}={group.Count()}");
            if (depth == maxDepth)
            {
                if (outgoing.Length > 0) output.Add($"{prefix}.adjacencyLimit=depth");
                break;
            }
            var next = new List<string>();
            foreach (var edge in outgoing)
            {
                if (!visited.Add(edge.ToNodeId)) continue;
                if (visited.Count > maxNodes)
                {
                    output.Add($"{prefix}.adjacencyLimit=nodes");
                    return;
                }
                next.Add(edge.ToNodeId);
            }
            frontier = next;
        }
        output.Add($"{prefix}.adjacencyLimit=none");
    }

    private static string ReadReceiverProvenanceFacts(
        SqliteConnection db,
        SqliteTransaction transaction,
        Fact call)
    {
        var caller = QualifiedMemberKey(call.SourceSymbol);
        var receiver = Value(call, "receiverName");
        if (caller is null || string.IsNullOrWhiteSpace(receiver)) return "caller-or-receiver-unavailable";

        var roots = new List<string>();
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "select coalesce((select label from index_sources where index_sources.source_index_id=combined_facts.source_index_id), source_index_id), properties_json "
                + "from combined_facts where fact_type='TypeDeclared' and rule_id=$rule and evidence_tier=$tier "
                + "and json_valid(properties_json) and lower(coalesce(cast(json_extract(properties_json,'$.name') as text),''))=$name "
                + "order by combined_fact_id limit 21;";
            command.Parameters.AddWithValue("$rule", RuleIds.VisualBasicSyntaxDeclarations);
            command.Parameters.AddWithValue("$tier", EvidenceTiers.Tier3SyntaxOrTextual);
            command.Parameters.AddWithValue("$name", SimpleType(caller.Value.Type).ToLowerInvariant());
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var properties = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(1)) ?? [];
                roots.Add($"source={reader.GetString(0)},qualified={Value(properties, "qualifiedName") ?? Value(properties, "name") ?? "unavailable"},bases={Value(properties, "baseTypes") ?? "unavailable"}");
            }
        }

        var fields = new List<string>();
        using (var command = db.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "select coalesce((select label from index_sources where index_sources.source_index_id=combined_facts.source_index_id), source_index_id), properties_json "
                + "from combined_facts where fact_type='FieldDeclared' and rule_id=$rule "
                + "and json_valid(properties_json) and lower(coalesce(cast(json_extract(properties_json,'$.fieldName') as text),''))=$receiver "
                + "order by combined_fact_id limit 21;";
            command.Parameters.AddWithValue("$rule", RuleIds.VisualBasicSyntaxDeclarations);
            command.Parameters.AddWithValue("$receiver", receiver.ToLowerInvariant());
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var properties = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(1)) ?? [];
                fields.Add($"source={reader.GetString(0)},owner={Value(properties, "qualifiedContainingType") ?? Value(properties, "containingType") ?? "unavailable"},type={Value(properties, "fieldType") ?? Value(properties, "declaredType") ?? "unavailable"}");
            }
        }

        return $"callerType={caller.Value.Type};roots={string.Join('|', roots)};fields={string.Join('|', fields)}";
    }

    private static string ReadReceiverTargetFacts(
        SqliteConnection db,
        SqliteTransaction transaction,
        Fact call)
    {
        var methodName = Value(call, "calleeName");
        if (string.IsNullOrWhiteSpace(methodName)) return "callee-unavailable";

        var targets = new List<string>();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "select coalesce((select label from index_sources where index_sources.source_index_id=combined_facts.source_index_id), source_index_id), "
            + "project_path, file_path, start_line, rule_id, evidence_tier, properties_json "
            + "from combined_facts where fact_type='MethodDeclared' and json_valid(properties_json) "
            + "and lower(coalesce(cast(json_extract(properties_json,'$.methodName') as text), cast(json_extract(properties_json,'$.name') as text),''))=$name "
            + "order by combined_fact_id limit 21;";
        command.Parameters.AddWithValue("$name", methodName.ToLowerInvariant());
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var properties = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(6)) ?? [];
            targets.Add($"source={reader.GetString(0)},project={(reader.IsDBNull(1) ? "unavailable" : reader.GetString(1))},type={Value(properties, "qualifiedContainingType") ?? Value(properties, "containingType") ?? "unavailable"},arity={Value(properties, "parameterCount") ?? "unavailable"},member={Value(properties, "memberIdentity") ?? "unavailable"},site={reader.GetString(2)}:{reader.GetInt32(3)},rule={reader.GetString(4)},tier={reader.GetString(5)}");
        }

        return targets.Count == 0 ? "none" : string.Join('|', targets);
    }

    private static string? Value(IReadOnlyDictionary<string, string> properties, string key) =>
        properties.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
    private static bool IsExplicitSelfReceiver(string? receiverName) =>
        string.Equals(receiverName?.Trim(), "Me", StringComparison.OrdinalIgnoreCase)
        || string.Equals(receiverName?.Trim(), "MyClass", StringComparison.OrdinalIgnoreCase);

    private static SurfaceReachabilityResult CollectReachableSurfaceNodeIds(
        CombinedPathGraphInventory inventory,
        IReadOnlySet<string> selectedHandlerFactIds,
        IReadOnlyList<string> selectedHandlerSymbols,
        IReadOnlySet<string> selectedCallFactIds,
        int maxDepth,
        int maxVisited)
    {
        var outgoing = inventory.Edges
            .GroupBy(edge => edge.FromNodeId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<(string NodeId, int Depth)>();
        var truncatedByDepth = false;
        var truncatedByVisitedNodes = false;
        foreach (var node in inventory.Nodes)
        {
            var isSeed = (node.CombinedFactId is not null
                    && (selectedCallFactIds.Contains(node.CombinedFactId)
                        || selectedHandlerFactIds.Any(handlerId =>
                            string.Equals(node.CombinedFactId, handlerId, StringComparison.Ordinal)
                            || node.CombinedFactId.EndsWith(":" + handlerId, StringComparison.Ordinal))))
                || (!string.IsNullOrWhiteSpace(node.SymbolId)
                    && selectedHandlerSymbols.Any(handler => SameQualifiedMember(handler, node.SymbolId)))
                || (!string.IsNullOrWhiteSpace(node.DisplayName)
                    && selectedHandlerSymbols.Any(handler => SameQualifiedMember(handler, node.DisplayName)));
            if (!isSeed || visited.Contains(node.NodeId))
            {
                continue;
            }
            if (visited.Count >= maxVisited)
            {
                truncatedByVisitedNodes = true;
                continue;
            }
            visited.Add(node.NodeId);
            queue.Enqueue((node.NodeId, 0));
        }

        while (queue.Count > 0)
        {
            var (nodeId, depth) = queue.Dequeue();
            if (!outgoing.TryGetValue(nodeId, out var edges) || edges.Length == 0)
            {
                continue;
            }
            if (depth >= maxDepth)
            {
                if (edges.Any(edge => !visited.Contains(edge.ToNodeId)))
                {
                    truncatedByDepth = true;
                }
                continue;
            }

            foreach (var edge in edges)
            {
                if (visited.Contains(edge.ToNodeId))
                {
                    continue;
                }
                if (visited.Count >= maxVisited)
                {
                    truncatedByVisitedNodes = true;
                    break;
                }
                visited.Add(edge.ToNodeId);
                queue.Enqueue((edge.ToNodeId, depth + 1));
            }
        }

        var reasons = new List<string>(2);
        if (truncatedByDepth) reasons.Add("depth");
        if (truncatedByVisitedNodes) reasons.Add("visited-nodes");
        return new SurfaceReachabilityResult(visited, reasons.Count > 0, reasons);
    }

    private static void AddPrivateExecProcDownstreamLeaves(
        List<string> output,
        CombinedPathGraphInventory inventory)
    {
        var nodes = inventory.Nodes.ToDictionary(node => node.NodeId, StringComparer.Ordinal);
        var outgoing = inventory.Edges
            .GroupBy(edge => edge.FromNodeId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(edge => edge.EdgeId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var starts = inventory.Nodes
            .Where(node => QualifiedMemberKey(node.SymbolId ?? node.DisplayName) is { } member
                && member.Name.Equals("ExecProc_Scalar", StringComparison.OrdinalIgnoreCase)
                && member.Arity == 2)
            .OrderBy(node => node.NodeId, StringComparer.Ordinal)
            .ToArray();
        var queue = new Queue<(string NodeId, int Depth)>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var globalTruncated = false;
        foreach (var start in starts)
        {
            queue.Enqueue((start.NodeId, 0));
            visited.Add(start.NodeId);
        }
        var leaves = new List<CombinedPathNode>();
        while (queue.Count > 0)
        {
            if (visited.Count > 2_000)
            {
                globalTruncated = true;
                break;
            }
            var current = queue.Dequeue();
            var hasOutgoing = outgoing.TryGetValue(current.NodeId, out var edges) && edges.Length > 0;
            if (current.Depth >= 12 || !hasOutgoing)
            {
                if (current.Depth >= 12 && hasOutgoing) globalTruncated = true;
                if (nodes.TryGetValue(current.NodeId, out var leaf)) leaves.Add(leaf);
                continue;
            }
            foreach (var edge in edges!)
            {
                if (visited.Add(edge.ToNodeId)) queue.Enqueue((edge.ToNodeId, current.Depth + 1));
            }
        }
        output.Add($"receiverBridgePrivate.execProcStarts={starts.Length}");
        output.Add($"receiverBridgePrivate.execProcReachableNodes={visited.Count}");
        output.Add($"receiverBridgePrivate.execProcStatus={(globalTruncated ? "partial" : "complete")}");
        var startIndex = 0;
        foreach (var start in starts)
        {
            startIndex++;
            var startQueue = new Queue<(string NodeId, int Depth)>();
            var startVisited = new HashSet<string>(StringComparer.Ordinal) { start.NodeId };
            var startTruncated = false;
            startQueue.Enqueue((start.NodeId, 0));
            while (startQueue.Count > 0)
            {
                if (startVisited.Count > 2_000)
                {
                    startTruncated = true;
                    break;
                }
                var current = startQueue.Dequeue();
                var hasOutgoing = outgoing.TryGetValue(current.NodeId, out var edges) && edges.Length > 0;
                if (current.Depth >= 12 || !hasOutgoing)
                {
                    if (current.Depth >= 12 && hasOutgoing) startTruncated = true;
                    continue;
                }
                foreach (var edge in edges!)
                {
                    if (startVisited.Add(edge.ToNodeId)) startQueue.Enqueue((edge.ToNodeId, current.Depth + 1));
                }
            }

            var sqlSurfaces = startVisited
                .Select(nodeId => nodes.GetValueOrDefault(nodeId))
                .OfType<CombinedPathNode>()
                .Where(node => node.SurfaceKind is "sql-query" or "sql-persistence")
                .OrderBy(node => node.FilePath, StringComparer.Ordinal)
                .ThenBy(node => node.StartLine ?? 0)
                .ThenBy(node => node.DisplayName, StringComparer.Ordinal)
                .Take(20)
                .ToArray();
            output.Add($"receiverBridgePrivate.execProcStart-{startIndex:D2}.name={start.SymbolId ?? start.DisplayName};file={start.FilePath ?? "unavailable"};line={start.StartLine ?? 0};reachableNodes={startVisited.Count};sqlSurfaces={sqlSurfaces.Length};status={(startTruncated ? "partial" : "complete")}");
            var surfaceIndex = 0;
            foreach (var surface in sqlSurfaces)
            {
                surfaceIndex++;
                output.Add($"receiverBridgePrivate.execProcStart-{startIndex:D2}.sqlSurface-{surfaceIndex:D2}.name={surface.DisplayName};surface={surface.SurfaceKind};file={surface.FilePath ?? "unavailable"};line={surface.StartLine ?? 0};rule={surface.RuleId ?? "unavailable"};tier={surface.EvidenceTier ?? "unavailable"}");
            }
        }
        var index = 0;
        foreach (var leaf in leaves
            .DistinctBy(node => node.NodeId, StringComparer.Ordinal)
            .OrderBy(node => node.FilePath, StringComparer.Ordinal)
            .ThenBy(node => node.StartLine ?? 0)
            .ThenBy(node => node.DisplayName, StringComparer.Ordinal)
            .Take(20))
        {
            index++;
            output.Add($"receiverBridgePrivate.execProcLeaf-{index:D2}.name={leaf.DisplayName};kind={leaf.NodeKind};surface={leaf.SurfaceKind ?? "none"};file={leaf.FilePath ?? "unavailable"};line={leaf.StartLine ?? 0};rule={leaf.RuleId ?? "unavailable"};tier={leaf.EvidenceTier ?? "unavailable"}");
        }
        output.Add($"receiverBridgePrivate.execProcLeaves={index}");
    }

    private static IReadOnlyList<string> ReadReceiverTypeMethods(SqliteConnection db, SqliteTransaction transaction, string receiverType)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "select coalesce(s.label, f.source_index_id), f.project_path, f.file_path, f.start_line, f.rule_id, f.evidence_tier, "
            + "coalesce(cast(json_extract(f.properties_json,'$.containingType') as text),''), "
            + "coalesce(cast(json_extract(f.properties_json,'$.methodName') as text),cast(json_extract(f.properties_json,'$.name') as text),''), "
            + "coalesce(cast(json_extract(f.properties_json,'$.parameterCount') as text),'unavailable') "
            + "from combined_facts f left join index_sources s on s.source_index_id=f.source_index_id "
            + "where f.fact_type='MethodDeclared' and json_valid(f.properties_json) and ("
            + "lower(coalesce(cast(json_extract(f.properties_json,'$.containingType') as text),''))=lower($type) or "
            + "lower(coalesce(cast(json_extract(f.properties_json,'$.containingType') as text),'')) like '%.'||lower($type)) "
            + "order by s.label, f.project_path, f.file_path, f.start_line, f.combined_fact_id limit 101;";
        command.Parameters.AddWithValue("$type", receiverType);
        var values = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (values.Count == 100) throw new InvalidDataException("ReceiverBridgeAuditInputLimit");
            values.Add($"source={reader.GetString(0)};project={(reader.IsDBNull(1) ? "unavailable" : reader.GetString(1))};member={reader.GetString(6)}.{reader.GetString(7)}/{reader.GetString(8)};site={reader.GetString(2)}:{reader.GetInt32(3)};rule={reader.GetString(4)};tier={reader.GetString(5)}");
        }
        return values;
    }

    private static Fact ReadFact(SqliteDataReader reader) => new(reader.GetString(0), reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.GetString(5), reader.GetInt32(6), reader.GetString(7), reader.GetString(8),
        JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(9)) ?? []);
    private static string? Value(Fact fact, string key) => fact.Properties.GetValueOrDefault(key);
    private static bool IsCreation(Fact fact) =>
        fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph && Value(fact, "callKind") == "SyntaxObjectCreation"
        || fact.RuleId == RuleIds.VisualBasicSemanticCallGraph && fact.Tier == EvidenceTiers.Tier1Semantic && Value(fact, "callKind") == "SemanticObjectCreation";
    private static bool SameMember(Fact left, Fact right)
    {
        if (!string.IsNullOrWhiteSpace(left.SourceSymbol) && string.Equals(left.SourceSymbol.Trim(), right.SourceSymbol?.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        var l = MemberKey(left.SourceSymbol ?? Value(left, "callerName"));
        var r = MemberKey(right.SourceSymbol ?? Value(right, "callerName"));
        return l is not null && r is not null && l.Value.Arity == r.Value.Arity && l.Value.Name.Equals(r.Value.Name, StringComparison.OrdinalIgnoreCase);
    }
    private static bool SameQualifiedMember(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        if (string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        var l = QualifiedMemberKey(left);
        var r = QualifiedMemberKey(right);
        return l is not null && r is not null
            && l.Value.Arity == r.Value.Arity
            && l.Value.Name.Equals(r.Value.Name, StringComparison.OrdinalIgnoreCase)
            && l.Value.Type.Equals(r.Value.Type, StringComparison.OrdinalIgnoreCase);
    }
    private static (string Name, int Arity)? MemberKey(string? value)
    {
        var qualified = QualifiedMemberKey(value);
        return qualified is null ? null : (qualified.Value.Name, qualified.Value.Arity);
    }
    private static (string Type, string Name, int Arity)? QualifiedMemberKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim().Replace("Global::", string.Empty, StringComparison.OrdinalIgnoreCase);
        var slash = text.LastIndexOf('/');
        if (slash > 0 && int.TryParse(text[(slash + 1)..], out var slashArity))
        {
            var member = text[..slash];
            var dot = member.LastIndexOf('.');
            return dot <= 0 ? null : (SimpleType(member[..dot]), member[(dot + 1)..], slashArity);
        }
        var open = text.IndexOf('(');
        if (open <= 0 || !text.EndsWith(')')) return null;
        var qualifiedMember = text[..open];
        var memberDot = qualifiedMember.LastIndexOf('.');
        if (memberDot <= 0) return null;
        var parameters = text[(open + 1)..^1];
        var depth = 0; var arity = parameters.Length == 0 ? 0 : 1;
        foreach (var character in parameters) { if (character == '(') depth++; else if (character == ')' && depth > 0) depth--; else if (character == ',' && depth == 0) arity++; }
        return (SimpleType(qualifiedMember[..memberDot]), qualifiedMember[(memberDot + 1)..], arity);
    }
    private static string SimpleType(string? value) => string.IsNullOrWhiteSpace(value) ? string.Empty
        : value.Trim().Replace("Global::", string.Empty, StringComparison.OrdinalIgnoreCase).Split('.').Last();
}
