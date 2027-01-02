using TraceMap.Core;

namespace TraceMap.Reporting;

public static class MarkdownReportWriter
{
    private const int CompiledMetadataFactLimit = 50;

    public static async Task WriteAsync(string path, ScanResult result, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllTextAsync(path, Build(result), cancellationToken);
    }

    public static async Task WriteAsync(string path, ScanResult result, SqlRunbookPacket? sqlRunbookPacket, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllTextAsync(path, Build(result, sqlRunbookPacket), cancellationToken);
    }

    public static string Build(ScanResult result) => Build(result, null);

    private static void AddCSharpCoverage(List<string> lines, ScanResult result)
    {
        var projects = result.Facts.Where(f => f.FactType == "CSharpProjectCoverage").ToArray();
        var unassigned = result.Facts.Where(f => f.FactType == "CompilationMembership" && f.ProjectPath == null)
            .Select(f => f.Evidence.FilePath).ToHashSet(StringComparer.Ordinal);
        if (projects.Length == 0 && unassigned.Count == 0) return;
        lines.AddRange(["", "## C# project coverage", "",
            "Counts describe retained sites in observed inputs. Unknown denominators and partial loads leave absence unproved.",
            "Syntax and Roslyn can see different conditional branches. Shared files can appear in multiple projects.",
            "", "| Project | Target | Configuration | Load | Eligible | Analyzed | Syntax | Semantic | Unresolved | Unassessed | First diagnostic |",
            "|---|---|---|---|---:|---:|---:|---:|---:|---:|---|"]);
        foreach (var project in projects)
        {
            var path = project.Evidence.FilePath.Replace("|", "&#124;").Replace("\r", "").Replace("\n", "").Replace("`", "&#96;");
            var values = new[] { "targetFramework", "configuration", "load", "eligible", "analyzed", "syntaxSites",
                "semanticSites", "unknownSites", "unassessed", "diagnostic" };
            lines.Add($"| `{path}` | {string.Join(" | ", values.Select(key => project.Properties[key]))} |");
        }
        var sites = result.Facts.Count(f => f.FactType == FactTypes.InvocationName && unassigned.Contains(f.Evidence.FilePath));
        lines.Add("");
        if (unassigned.Count > 0) lines.Add($"Unassigned inventory has {unassigned.Count} files and {sites} syntax sites. Membership is unknown.");
        lines.Add($"First workspace diagnostic is `{projects.FirstOrDefault()?.Properties["workspaceDiagnostic"] ?? "unavailable"}`.");
    }

    private static void AddDatabaseOperationCandidates(List<string> lines, ScanResult result)
    {
        var candidates = result.Facts.Where(f => f.FactType == FactTypes.DatabaseOperationCandidate)
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.Evidence.StartLine).ThenBy(f => f.FactId, StringComparer.Ordinal).ToArray();
        lines.AddRange(["", "## Database Operation Candidates", "",
            "Static candidates only; tiers and rules identify the available evidence. Syntax-only coverage does not establish compiler/provider identity. Runtime use, database identity and effects are not proven.",
            "Wrapper calls without a retained target-to-database path remain unresolved; this section is not a complete database inventory. SQL/procedure text, parameters and connection association require separate witnesses.", ""]);
        if (candidates.Length == 0)
        {
            lines.Add("No operation candidates detected in the available evidence; partial or unsupported coverage does not establish absence of database calls.");
            return;
        }
        lines.Add($"Showing {Math.Min(candidates.Length, 50)} of {candidates.Length} candidates; {Math.Max(0, candidates.Length - 50)} omitted from this display. Full retained facts remain in facts.ndjson and index.sqlite.");
        foreach (var fact in candidates.Take(50))
            lines.Add($"- `{fact.Properties.GetValueOrDefault("methodName", "unavailable")}` on `{fact.Properties.GetValueOrDefault("receiverType", "unavailable")}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`; operation `{fact.Properties.GetValueOrDefault("operationKind", "unavailable")}`, SQL text `{fact.Properties.GetValueOrDefault("commandTextAvailability", "unavailable")}`, coverage `{fact.Properties.GetValueOrDefault("coverageLabel", "unavailable")}`");
    }

    public static string Build(ScanResult result, SqlRunbookPacket? sqlRunbookPacket)
    {
        var manifest = result.Manifest;
        var factsByType = result.Facts
            .GroupBy(
                fact => DeclarativeDatabaseSettingsContract.IsDeclarativeDbRule(fact.RuleId)
                    && !DeclarativeDatabaseSettingsContract.HasCompatibleProvenance(manifest, fact)
                    ? DeclarativeDatabaseSettingsContract.SafeDisplayValue(fact.FactType)
                    : fact.FactType,
                StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => (FactType: group.Key, Count: group.Count()))
            .ToArray();

        var lines = new List<string>
        {
            "# TraceMap Scan Report",
            "",
            "## Repository",
            "",
            $"- Repo: `{manifest.RepoName}`",
            $"- Commit SHA: `{manifest.CommitSha}`",
            $"- Branch: `{manifest.Branch ?? "unknown"}`",
            $"- Remote: `{manifest.RemoteUrl ?? "unknown"}`",
            $"- Scan ID: `{manifest.ScanId}`",
            $"- Scanner version: `{manifest.ScannerVersion}`",
            "",
            "## Analysis Coverage",
            "",
            $"- Analysis level: `{manifest.AnalysisLevel}`",
            $"- Build status: `{manifest.BuildStatus}`",
            "",
            "This report is an evidence inventory and syntax map only. It does not classify contract impact.",
            "",
            "## Inventory",
            "",
            $"- Solutions: `{manifest.Solutions.Count}`",
            $"- Projects: `{manifest.Projects.Count}`",
            $"- Target frameworks: `{manifest.TargetFrameworks.Count}`",
            $"- Inventoried files: `{result.Inventory.Count}`",
            "",
            "## Known Gaps",
            ""
        };

        if (manifest.KnownGaps.Count == 0)
        {
            lines.Add("- None recorded.");
        }
        else
        {
            lines.AddRange(manifest.KnownGaps.Select(gap => $"- {gap}"));
        }

        AddCSharpCoverage(lines, result);
        AddBuildEnvironmentDiagnostics(lines, result);
        if (manifest.CompiledAttachment is { } attachment)
        {
            lines.AddRange([
                "", "## Compiled-only Parent Attachment", "",
                "LOCAL ONLY. Source analysis and builds were not rerun; parent facts were not copied or relabeled. Static review-only evidence, not runtime execution or SQL proof.", "",
                $"- Parent scan: `{attachment.ParentScanId}`",
                $"- Parent manifest SHA-256: `{attachment.ParentManifestSha256}`",
                $"- Parent index SHA-256: `{attachment.ParentIndexSha256}`",
                $"- Retained source snapshot SHA-256: `{attachment.ParentSourceSnapshotDigest}`",
                $"- Verified source files/bytes: `{attachment.SourceFiles}` / `{attachment.SourceBytes}`",
                $"- Generator SHA-256: `{attachment.GeneratorSha256}`",
                $"- Bounded input SHA-256: `{attachment.BoundedInputSha256}`", "",
                attachment.Limitation
            ]);
        }
        AddAnalyzerCapabilityDiagnostics(lines, result);
        AddCompiledMetadataEvidence(lines, result);
        AddWebFormsPublishEvidence(lines, result);

        lines.Add("");
        lines.Add("## Facts By Type");
        lines.Add("");

        foreach (var item in factsByType)
        {
            lines.Add($"- `{item.FactType}`: `{item.Count}`");
        }

        lines.Add("");
        lines.Add("## Solutions");
        lines.Add("");
        lines.AddRange(manifest.Solutions.Count == 0 ? ["- None found."] : manifest.Solutions.Select(path => $"- `{path}`"));

        lines.Add("");
        lines.Add("## Projects");
        lines.Add("");
        lines.AddRange(manifest.Projects.Count == 0 ? ["- None found."] : manifest.Projects.Select(path => $"- `{path}`"));

        lines.AddRange(["", "## Outbound HTTP coverage limits", "",
            "C#/VB semantic coverage is bounded to resolved signed framework APIs. Name-only C# fallback rows are unresolved candidates, including possible same-named fakes. VB projectless fallback provides bounded explicit-receiver syntax candidates, not resolved framework calls. Compiled-only inputs retain IL call evidence, not HTTP operation or destination classification.",
            "Dynamic destinations, request variables, wrapper specialization, WebRequest mutable verbs and WebClient address protocols remain unresolved. Content-only JSON reads are not outbound calls. Missing references, unavailable target-framework overloads and calls outside retained query scope may be absent. Absence never means unused; static evidence never proves runtime execution."]);

        AddFactSection(
            lines,
            "HTTP analysis gaps",
            result.Facts.Where(fact => fact.RuleId == RuleIds.VisualBasicHttpCoverageGap),
            fact => fact.Properties.GetValueOrDefault("gapKind") == "VisualBasicHttpAnalysisUnsupportedWithoutSemantics"
                ? $"- `VisualBasicHttpAnalysisUnsupportedWithoutSemantics` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`: this retained scan did not support VB HTTP candidates. Zero HTTP facts does not establish absence or non-use."
                : $"- `VisualBasicHttpAnalysisPartialWithoutSemantics` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`: bounded syntax candidates only; framework identity and completeness are unproven. Zero HTTP facts does not establish absence or non-use.");

        AddFactSection(
            lines,
            "HTTP Calls",
            result.Facts.Where(fact => fact.FactType is FactTypes.HttpCallDetected or FactTypes.HttpClientCreated),
            fact => $"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`; family `{fact.Properties.GetValueOrDefault("methodFamily", "unavailable")}`, verb `{fact.Properties.GetValueOrDefault("httpMethod", "UNKNOWN")}`, destination `{fact.Properties.GetValueOrDefault("urlKind", "unavailable")}`, coverage `{fact.Properties.GetValueOrDefault("coverageLabel", "unavailable")}`");

        AddFactSection(
            lines,
            "Database Calls",
            result.Facts.Where(fact => fact.FactType is FactTypes.DbContextDeclared
                or FactTypes.DbSetDeclared
                or FactTypes.DbChangeSaved
                or FactTypes.DapperCallDetected
                or FactTypes.SqlCommandDetected
                or FactTypes.SqlTextUsed),
            fact => $"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        lines.Add("The Database Calls section lists selected fact families, not all operation candidates. Empty results do not prove absence; see Database Operation Candidates below and Analysis Coverage above.");
        AddDatabaseOperationCandidates(lines, result);
        var sqlArguments = result.Facts.Where(f => f.FactType == FactTypes.SqlTextArgumentCandidate)
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal).ThenBy(f => f.Evidence.StartLine).ThenBy(f => f.FactId, StringComparer.Ordinal).ToArray();
        if (sqlArguments.Length > 0)
        {
            lines.AddRange(["", "## VB SQL text passed to wrapper calls", "",
                $"Showing {Math.Min(50, sqlArguments.Length)} of {sqlArguments.Length} source candidates. Command instance binding is unverified by this rule.", ""]);
            foreach (var fact in sqlArguments.Take(50))
                lines.Add($"- Candidate {fact.Properties["sqlOperation"]} constructed at `{fact.Evidence.FilePath}:{fact.Properties["constructionStartLine"]}–{fact.Properties["constructionEndLine"]}` and passed to `{fact.TargetSymbol}` as argument 1 at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}` ({fact.EvidenceTier}, `{fact.RuleId}`).");
        }
        IntegratedMigrationReport.Append(lines, result);
        var parameterCandidates = result.Facts.Where(f => f.FactType == FactTypes.DatabaseParameterCandidate)
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal).ThenBy(f => f.Evidence.StartLine)
            .ThenBy(f => f.FactId, StringComparer.Ordinal).ToArray();
        lines.AddRange(["", "## Database Parameter Candidates", "",
            "Constructor or explicit command.Parameters.Add syntax evidence only, not procedure contracts. Optional straight-line local command associations are syntax candidates, not verified instance or procedure bindings. Direction remains unknown; absence of candidates does not prove absence of parameters.",
            $"Showing {Math.Min(50, parameterCandidates.Length)} of {parameterCandidates.Length}; remaining evidence stays in facts.ndjson and index.sqlite."]);
        foreach (var parameter in parameterCandidates.Take(50))
        {
            lines.Add($"- Command-text trace: `{parameter.Properties.GetValueOrDefault("commandTextTraceEvidence", "unavailable")}`; reason `{parameter.Properties.GetValueOrDefault("commandTextTraceReason", "unavailable")}`; start line `{parameter.Properties.GetValueOrDefault("commandTextTraceStartLine", "unavailable")}`. Hash-only syntax candidate, not verified SQL semantics or a procedure contract.");
            lines.Add($"- Value-expression observations: `{parameter.Properties.GetValueOrDefault("parameterValueObservationCount", "0")}`; command-text origin: `{parameter.Properties.GetValueOrDefault("commandTextOriginEvidence", "unavailable")}` at line `{parameter.Properties.GetValueOrDefault("commandTextOriginStartLine", "unavailable")}`. Expression hashes/kinds and source locations remain in the fact. Review each observation locally: [ ] value semantics; [ ] command text/overload; [ ] schema/directions; [ ] transaction/error behavior. All checks pending; constructor argument syntax is not recovered SQL or a procedure contract.");
            lines.Add($"- Later same-receiver syntax: `{parameter.Properties.GetValueOrDefault("laterExecutionSyntax", "unavailable-in-source-fact")}`; line `{parameter.Properties.GetValueOrDefault("laterExecutionSyntaxStartLine", "unavailable")}`; reason `{parameter.Properties.GetValueOrDefault("laterExecutionSyntaxReason", "unavailable")}`. Lexical observation only, not command instance continuity or execution reachability.");
            lines.Add($"- {parameter.EvidenceTier}; rule `{parameter.RuleId}`; `{parameter.Evidence.FilePath}:{parameter.Evidence.StartLine}`; name evidence `{parameter.Properties.GetValueOrDefault("parameterNameEvidence")}`; type `{parameter.Properties.GetValueOrDefault("parameterTypeName", "unavailable")}`; direction unknown; command association `{parameter.Properties.GetValueOrDefault("commandAssociation", "unresolved")}`; execution line `{parameter.Properties.GetValueOrDefault("commandExecutionStartLine", "unavailable")}`; fact `{parameter.FactId}`.");
            lines.Add($"  Receiver evidence: `{parameter.Properties.GetValueOrDefault("commandReceiverAssociation", "unavailable-in-source-fact")}`; declaration line `{parameter.Properties.GetValueOrDefault("commandDeclarationStartLine", "unavailable")}`; execution evidence: `{parameter.Properties.GetValueOrDefault("commandExecutionEvidence", "unavailable-in-source-fact")}`. Association reason: `{parameter.Properties.GetValueOrDefault("commandAssociationReason", "unavailable-in-source-fact")}`. Parameter extraction, receiver association and execution are separate coverage checks; no runtime reachability or verified procedure contract is established.");
        }
        AddSqlExecutionContext(lines, result);
        AddProjectOwnershipAndAttribution(lines, result);
        AddEfCoreMigrationProviderLinkage(lines, result);
        AddDeclarativeDatabaseSettings(lines, result);
        AddSqlProtectedMaterial(lines, result);
        AddPostgresArchiveLinks(lines, result);
        AddPostgresPermissionPrerequisites(lines, result);
        AddSqlRunbookPacketSummary(lines, result, sqlRunbookPacket);

        AddFactSection(
            lines,
            "Config Keys",
            result.Facts.Where(fact => fact.FactType is FactTypes.ConfigKeyDeclared or FactTypes.ConnectionStringDeclared),
            fact => $"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Legacy Data Metadata",
            result.Facts.Where(fact => fact.FactType is FactTypes.LegacyDataMetadataDeclared
                or FactTypes.LegacyDataEntityDeclared
                or FactTypes.LegacyDataStorageObjectDeclared
                or FactTypes.LegacyDataColumnDeclared
                or FactTypes.LegacyDataMappingDeclared
                or FactTypes.LegacyDataProviderConfigDeclared
                or FactTypes.LegacyDataGeneratedCodeLinked),
            FormatLegacyDataMetadataFact);

        AddFactSection(
            lines,
            "Legacy Remoting Static Evidence",
            result.Facts.Where(fact => fact.FactType is FactTypes.RemotingApiUsageDeclared
                or FactTypes.RemotingMarshalByRefObjectDeclared
                or FactTypes.RemotingChannelDeclared
                or FactTypes.RemotingChannelRegistered
                or FactTypes.RemotingServiceTypeRegistered
                or FactTypes.RemotingClientTypeRegistered
                or FactTypes.RemotingClientActivationDeclared
                or FactTypes.RemotingConfigSectionDeclared
                or FactTypes.RemotingConfigChannelDeclared
                or FactTypes.RemotingConfigServiceDeclared
                or FactTypes.RemotingConfigClientDeclared
                or FactTypes.RemotingConfigProviderDeclared),
            FormatLegacyRemotingFact);

        AddFactSection(
            lines,
            "Legacy ASMX/SOAP Static Evidence",
            result.Facts.Where(fact => fact.FactType is FactTypes.AsmxHostDeclared
                or FactTypes.AsmxServiceClassDeclared
                or FactTypes.AsmxOperationDeclared
                or FactTypes.AsmxSoapOperationDeclared
                or FactTypes.AsmxGeneratedClientDeclared
                or FactTypes.AsmxClientOperationDeclared
                or FactTypes.AsmxProxyMetadataDeclared
                or FactTypes.AsmxConfigDeclared
                or FactTypes.AsmxServiceReferenceMapping),
            FormatLegacyAsmxFact);

        AddFactSection(
            lines,
            "Call Flow",
            result.Facts.Where(fact => fact.FactType == FactTypes.CallEdge),
            fact => $"- `{DisplaySource(fact)}` -> `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Object Creations",
            result.Facts.Where(fact => fact.FactType == FactTypes.ObjectCreated),
            fact => $"- `{DisplaySource(fact)}` creates `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Argument Flow",
            result.Facts.Where(fact => fact.FactType == FactTypes.ArgumentPassed),
            fact => $"- `{DisplaySource(fact)}` passes argument `{fact.Properties.GetValueOrDefault("argumentOrdinal") ?? "?"}` to `{fact.Properties.GetValueOrDefault("parameterName") ?? "unknown"}` on `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Local Aliases",
            result.Facts.Where(fact => fact.FactType == FactTypes.LocalAlias),
            fact => $"- `{fact.Properties.GetValueOrDefault("aliasSymbol") ?? DisplayFactName(fact)}` aliases `{fact.Properties.GetValueOrDefault("originSymbol") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Field Aliases",
            result.Facts.Where(fact => fact.FactType == FactTypes.FieldAlias),
            fact => $"- `{fact.Properties.GetValueOrDefault("fieldSymbol") ?? DisplayFactName(fact)}` aliases `{fact.Properties.GetValueOrDefault("originSymbol") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Logic Hotspots",
            result.Facts.Where(fact => fact.FactType is FactTypes.CalculationExpression
                or FactTypes.BranchingLogic
                or FactTypes.RetryPolicyLogic
                or FactTypes.SerializationLogic),
            fact => $"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Query Patterns",
            result.Facts.Where(fact => fact.FactType == FactTypes.QueryPatternDetected),
            FormatQueryPattern);

        AddFactSection(
            lines,
            "Object Shapes",
            result.Facts.Where(fact => fact.FactType == FactTypes.ObjectShapeInferred),
            fact => $"- `{fact.Properties.GetValueOrDefault("objectKind") ?? DisplayFactName(fact)}` fields `{fact.Properties.GetValueOrDefault("fieldNames") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Flow Boundaries",
            result.Facts.Where(fact => fact.FactType is FactTypes.DependencyResolved
                or FactTypes.DeserializedObject
                or FactTypes.ReflectionUsage
                or FactTypes.DynamicInvocation
                or FactTypes.CollectionMutation
                or FactTypes.ObjectMutation
                or FactTypes.BranchCondition
                or FactTypes.CallbackBoundary
                or FactTypes.AsyncBoundary),
            fact => $"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Runtime Evidence",
            result.Facts.Where(fact => fact.FactType is FactTypes.DependencyRegistered
                or FactTypes.SerializerContractMember
                or FactTypes.ReflectionTarget
                or FactTypes.DynamicDispatchCandidate
                or FactTypes.CollectionElementFlow
                or FactTypes.MutationSemantics
                or FactTypes.BranchFeasibility),
            fact => $"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Contract Mappings",
            result.Facts.Where(fact => fact.FactType is FactTypes.HttpRouteBinding
                or FactTypes.DatabaseColumnMapping
                or FactTypes.ConfigBinding
                or FactTypes.SerializerContractMember),
            fact => $"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Symbol Relationships",
            result.Facts.Where(fact => fact.FactType == FactTypes.SymbolRelationship),
            fact => $"- `{DisplaySource(fact)}` `{fact.Properties.GetValueOrDefault("relationshipKind") ?? DisplayFactName(fact)}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddWebFormsEntrySection(lines, result.Facts);

        AddFactSection(
            lines,
            "WebForms Events",
            result.Facts.Where(fact => fact.FactType is FactTypes.WebFormsPageDeclared
                or FactTypes.WebFormsControlDeclared
                or FactTypes.WebFormsUserControlRegistered
                or FactTypes.WebFormsCompositionDeclared
                or FactTypes.WebFormsEventBindingDeclared
                or FactTypes.WebFormsDesignerControlDeclared
                or FactTypes.WebFormsHandlerResolved
                or FactTypes.WebFormsLifecycleBranchCandidate
                or FactTypes.WebFormsClientScriptRegistrationCandidate
                or FactTypes.WebFormsPostBackTargetCandidate
                or FactTypes.WebFormsDataBindingCandidate),
            FormatWebFormsEventFact);

        AddFactSection(
            lines,
            "Visual Basic Event Evidence",
            result.Facts.Where(fact => fact.FactType is FactTypes.VisualBasicEventBindingDeclared
                or FactTypes.VisualBasicEventRaised),
            fact => $"- `{fact.Properties.GetValueOrDefault("wiringKind") ?? fact.FactType}` `{DisplaySource(fact)}` -> `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "WebForms Event Flow",
            result.Facts.Where(fact => fact.FactType == FactTypes.WebFormsEventFlowProjected),
            fact => $"- `{fact.Properties.GetValueOrDefault("flowClassification") ?? "UnknownAnalysisGap"}` `{fact.Properties.GetValueOrDefault("handlerName") ?? DisplayFactName(fact)}` -> `{fact.Properties.GetValueOrDefault("terminalSurfaceKind") ?? "none"}` ({fact.EvidenceTier}, coverage `{fact.Properties.GetValueOrDefault("coverage") ?? "unknown"}`) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "WebForms Static Logic Signals",
            result.Facts.Where(fact => fact.FactType == FactTypes.WebFormsLogicSignalDetected),
            fact => $"- `{fact.Properties.GetValueOrDefault("signalKind") ?? "unknown"}` for `{fact.Properties.GetValueOrDefault("handlerName") ?? DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "WebForms Server Behavior",
            result.Facts.Where(fact => fact.FactType is FactTypes.WebFormsServerNavigationCandidate
                or FactTypes.WebFormsRequestLifecycleCandidate
                or FactTypes.WebFormsServerControlStateMutationCandidate
                or FactTypes.WebFormsInlineServerExpressionReferenceCandidate),
            fact => $"- `{fact.Properties.GetValueOrDefault("behaviorKind") ?? "unknown"}` in `{fact.Properties.GetValueOrDefault("handlerName") ?? "markup-expression"}` for `{fact.Properties.GetValueOrDefault("controlId") ?? fact.Properties.GetValueOrDefault("navigationKind") ?? fact.Properties.GetValueOrDefault("lifecycleOperation") ?? fact.Properties.GetValueOrDefault("referencedTypeName") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}-{fact.Evidence.EndLine}`");

        AddFactSection(
            lines,
            "WinForms Static Evidence",
            result.Facts.Where(fact => fact.FactType is FactTypes.WinFormsSurfaceDeclared
                or FactTypes.WinFormsControlDeclared
                or FactTypes.WinFormsResourceMetadataDeclared),
            FormatWinFormsFact);

        AddFactSection(
            lines,
            "WinForms Events",
            result.Facts.Where(fact => fact.FactType is FactTypes.WinFormsEventBindingDeclared
                or FactTypes.WinFormsHandlerResolved),
            FormatWinFormsFact);

        AddFactSection(
            lines,
            "WinForms Navigation And Callbacks",
            result.Facts.Where(fact => fact.FactType is FactTypes.WinFormsNavigationEdgeDeclared
                or FactTypes.WinFormsCallbackBoundaryDeclared),
            FormatWinFormsFact);

        AddFactSection(
            lines,
            "WinForms Handler Flow",
            result.Facts.Where(fact => fact.FactType == FactTypes.WinFormsHandlerFlowProjected),
            fact => $"- `{fact.Properties.GetValueOrDefault("flowClassification") ?? "UnknownAnalysisGap"}` `{fact.Properties.GetValueOrDefault("handlerName") ?? DisplayFactName(fact)}` -> `{fact.Properties.GetValueOrDefault("terminalSurfaceKind") ?? "none"}` ({fact.EvidenceTier}, coverage `{fact.Properties.GetValueOrDefault("coverage") ?? "unknown"}`) at `{CombinedReportHelpers.SafePath(fact.Evidence.FilePath)}:{fact.Evidence.StartLine}`");

        AddFactSection(
            lines,
            "Legacy ASP.NET Static Surface Evidence",
            result.Facts.Where(fact => fact.FactType is FactTypes.AspNetSurfaceDeclared
                or FactTypes.AspNetRouteDeclared
                or FactTypes.AspNetConfigSurfaceDeclared
                or FactTypes.AspNetHandlerDeclared
                or FactTypes.AspNetPageMethodDeclared
                or FactTypes.AspNetNavigationReferenceDeclared
                or FactTypes.AspNetNavigationEdgeDeclared
                or FactTypes.AspNetIdentityStateDeclared),
            FormatLegacyAspNetFact);

        AddFactSection(
            lines,
            "Web Forms Batch And Data-Movement Evidence",
            result.Facts.Where(fact => fact.FactType == FactTypes.LegacyBatchDataMovementDeclared),
            FormatLegacyBatchDataMovementFact);

        AddFactSection(
            lines,
            "Boilerplate Signals",
            result.Facts.Where(fact => fact.FactType == FactTypes.InfrastructureBoilerplate),
            fact => $"- `{fact.Properties.GetValueOrDefault("category") ?? "unknown"}` at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`");

        if (result.Facts.Any(fact => fact.FactType == FactTypes.QueryPatternDetected))
        {
            lines.Add("");
            lines.Add("## Query Pattern Limitations");
            lines.Add("");
            lines.Add("- Query-pattern rows are static shape evidence. They do not prove runtime execution, database schema existence, SQL dialect validity, generated SQL equivalence, or branch feasibility.");
        }

        if (result.Facts.Any(fact => fact.FactType.StartsWith("LegacyData", StringComparison.Ordinal)))
        {
            lines.Add("");
            lines.Add("## Legacy Data Metadata Limitations");
            lines.Add("");
            lines.Add("- Legacy data metadata rows are static design-time metadata evidence from checked-in DBML, EDMX, typed DataSet, TableAdapter, config, or generated-code descriptors.");
            lines.Add("- They do not prove runtime data access, SQL execution, database existence, provider compatibility, config transform selection, generated-code freshness, deployment, or production usage.");
            lines.Add("- Raw SQL, connection strings, config values, URLs, local paths, remotes, source snippets, and secret-looking values are hashed or omitted.");
        }

        if (result.Facts.Any(fact => fact.FactType.StartsWith("Remoting", StringComparison.Ordinal)))
        {
            lines.Add("");
            lines.Add("## Legacy Remoting Limitations");
            lines.Add("");
            lines.Add("- Remoting rows are deterministic static evidence from C# syntax, compiler-resolved symbols when available, and checked-in XML config.");
            lines.Add("- They identify API usage and service-boundary candidates only; they do not prove host activation, runtime reachability, service availability, deployment, exploitability, security posture, or production usage.");
            lines.Add("- URLs, object URIs, ports, channel/provider values, config values, local paths, remotes, source snippets, and secret-looking values are hashed or omitted.");
        }

        if (result.Facts.Any(fact => fact.FactType.StartsWith("Asmx", StringComparison.Ordinal)))
        {
            lines.Add("");
            lines.Add("## Legacy ASMX/SOAP Limitations");
            lines.Add("");
            lines.Add("- ASMX/SOAP rows are deterministic static evidence from checked-in directives, C# attributes, generated proxy shapes, local metadata, and config.");
            lines.Add("- They identify service-boundary and SOAP proxy candidates only; they do not prove runtime service activation, SOAP request execution, endpoint reachability, deployment, authentication, authorization, generated-proxy freshness, or impact.");
            lines.Add("- Raw endpoint values, SOAP actions, config values, namespaces, local paths, remotes, source snippets, and secret-looking values are hashed or omitted; credential-like values are omitted.");
        }

        if (result.Facts.Any(fact => fact.FactType.StartsWith("WebForms", StringComparison.Ordinal)))
        {
            lines.Add("");
            lines.Add("## WebForms Limitations");
            lines.Add("");
            lines.Add("- WebForms event evidence is static markup, code-behind, designer, and direct backend evidence. It does not prove runtime event firing, page lifecycle execution, event bubbling, deployment, service reachability, SQL execution, branch feasibility, or production usage.");
            lines.Add("- Static logic signals and UI-boilerplate signals are deterministic heuristics, not proof of business logic or code quality.");
        }

        if (result.Facts.Any(fact => fact.FactType.StartsWith("WinForms", StringComparison.Ordinal)
            || fact.RuleId.StartsWith("legacy.winforms", StringComparison.Ordinal)))
        {
            lines.Add("");
            lines.Add("## WinForms Limitations");
            lines.Add("");
            lines.Add("- WinForms evidence is deterministic static repository evidence from C# designer/code files and safe resource metadata.");
            lines.Add("- It does not prove runtime event firing, form visibility, user reachability, layout, localization results, auth/role outcome, branch feasibility, scheduling, service reachability, SQL execution, database existence, deployment, or production usage.");
            lines.Add("- Raw snippets, resource values, SQL, config values, endpoint addresses, URLs, remotes, local absolute paths, and secrets are omitted or hashed.");
        }

        if (result.Facts.Any(fact => fact.FactType.StartsWith("AspNet", StringComparison.Ordinal)))
        {
            lines.Add("");
            lines.Add("## Legacy ASP.NET Surface Limitations");
            lines.Add("");
            lines.Add("- ASP.NET surface, route, config, handler, PageMethod, navigation, and identity/session rows are deterministic static evidence from checked-in files only.");
            lines.Add("- Each route candidate or navigation reference candidate does not prove runtime route matching, IIS deployment, URL rewriting, authorization, browser behavior, JavaScript execution, page rendering, request handling, user reachability, or runtime impact.");
            lines.Add("- Identity/session declarations do not prove authentication, authorization, effective identity, session behavior, credential handling, runtime assignment, or production use.");
            lines.Add("- Raw URLs, hostnames, config values, local absolute paths, remotes, endpoint values, snippets, credentials, and secret-looking values are hashed or omitted.");
        }

        if (result.Facts.Any(fact => fact.RuleId == RuleIds.LegacyWebFormsBatchDataMovement))
        {
            lines.Add("");
            lines.Add("## Web Forms Batch And Data-Movement Limitations");
            lines.Add("");
            lines.Add("- Batch/data-movement rows are deterministic static candidates from compiler-resolved calls, bounded syntax, checked-in configuration keys, message evidence, and package inventory.");
            lines.Add("- They do not prove scheduling, execution, successful or complete data movement, retries, idempotency, checkpoint effectiveness, transaction outcome, monitoring, target state, production use, or target architecture suitability.");
            lines.Add("- Raw schedules, paths, destinations, SQL, connection material, configuration values, source values, snippets, credentials, local absolute paths, and remotes are omitted or represented only by bounded hashes and categories.");
        }

        lines.Add("");
        return string.Join(Environment.NewLine, lines);
    }

    private static void AddWebFormsPublishEvidence(List<string> lines, ScanResult result)
    {
        if (result.Manifest.WebFormsPublishProvenance is not { } publish)
            return;
        var publishFacts = result.Facts.Where(fact => fact.RuleId == RuleIds.LegacyWebFormsPublishMap).ToArray();
        lines.Add("");
        lines.Add("## Web Forms Published-Site Evidence");
        lines.Add("");
        lines.Add($"- Status: `{publish.Status}`; source files: `{publish.SourceFileCount}`; published files: `{publish.PublishedFileCount}`; pages: `{publish.PageCount}`.");
        lines.Add($"- Generator SHA-256: `{publish.GeneratorSha256}`; bounded input SHA-256: `{publish.BoundedInputSha256}`.");
        lines.Add($"- Page maps: `{publishFacts.Count(fact => fact.FactType == FactTypes.WebFormsPublishPageMapped)}`; mapless page candidates: `{publishFacts.Count(fact => fact.FactType == FactTypes.WebFormsPublishPageCandidate)}`; bound assemblies: `{publishFacts.Count(fact => fact.FactType == FactTypes.WebFormsPublishAssemblyBound)}`.");
        lines.Add($"- Gaps: `{(publish.GapKinds.Count == 0 ? "none" : string.Join(",", publish.GapKinds))}`.");
        lines.Add("- Published-site binding facts are retained in `facts.ndjson` and `index.sqlite`. Ordered source-to-compiled paths are derived after scan from a combined index; they are not extracted facts and are not included in this scan-time report.");
        lines.Add("- Mapless source-to-method joins remain Tier3 review-only candidates. Static IL and SQL evidence do not prove page activation, runtime calls, or database execution.");
    }

    private static void AddCompiledMetadataEvidence(List<string> lines, ScanResult result)
    {
        var provenance = result.Manifest.CompiledInputProvenance;
        if (provenance is null)
        {
            AddPdbEvidence(lines, result);
            AddIlBodyEvidence(lines, result);
            AddIlRewriteEvidence(lines, result);
            AddIlRewritePdbEvidence(lines, result);
            return;
        }

        lines.Add("");
        lines.Add("## Compiled .NET Metadata Evidence");
        lines.Add("");
        lines.Add($"- Coverage: `{provenance.CoverageState}`");
        lines.Add($"- Artifact visibility: `{provenance.ArtifactVisibility}`");
        lines.Add($"- Bounded input SHA-256: `{provenance.BoundedInputSha256}`");
        lines.Add($"- Generator SHA-256: `{provenance.GeneratorSha256}`");
        if (provenance.OmittedInputCount > 0)
            lines.Add($"- Compiled inputs omitted by artifact limit: `{provenance.OmittedInputCount}`; omitted-input SHA-256: `{provenance.OmittedInputSha256}`.");
        lines.Add("- Binary locations use admitted safe locators and metadata tokens; the serialized `1..1` span is a non-source sentinel, not a source line.");
        lines.Add("- Metadata declarations do not prove source ownership, build freshness, runtime loading, execution, dispatch, or reachability.");

        if (result.Manifest.SourceMetadataReconciliation is { } reconciliation)
        {
            lines.Add($"- Source/metadata reconciliation: `{reconciliation.CoverageState}`; exact joins `{reconciliation.ExactJoinCount}`; explicit gaps `{reconciliation.ExplicitGapCount}`; rule `{reconciliation.RuleId}`; extractor `{reconciliation.ExtractorVersion}`.");
            lines.Add("- Every positive join requires one exact complete identity candidate and bound compiled provenance; zero, multiple, unacceptable, incomplete, and unsupported cases remain unjoined.");
            foreach (var entry in reconciliation.Entries.Take(CompiledMetadataFactLimit))
            {
                lines.Add($"- Reconciliation `{entry.ReconciliationState}`: source `{entry.SourceIdentity}`, metadata `{entry.MetadataIdentity}`, tier `{entry.EvidenceTier}`, provenance `{entry.CompiledProvenanceState}`, gap `{(string.IsNullOrEmpty(entry.GapKind) ? "none" : entry.GapKind)}`.");
            }
            var reportOmitted = Math.Max(0, reconciliation.Entries.Count - CompiledMetadataFactLimit);
            if (reportOmitted > 0)
                lines.Add($"- {reportOmitted} retained reconciliation entries omitted from this report display; exhaustive rows remain in `facts.ndjson` and `index.sqlite`.");
            if (reconciliation.OmittedEntryCount > 0)
                lines.Add($"- {reconciliation.OmittedEntryCount} reconciliation entries omitted from the bounded manifest summary; omitted-entry SHA-256: `{reconciliation.OmittedEntrySha256}`; exhaustive rows remain in `facts.ndjson` and `index.sqlite`.");
        }

        foreach (var outcome in provenance.Outcomes.OrderBy(item => item.SafeLocator, StringComparer.Ordinal).ThenBy(item => item.Role, StringComparer.Ordinal))
        {
            lines.Add($"- Input `{outcome.SafeLocator}` ({outcome.Role}): `{outcome.Outcome}`, provenance `{outcome.ProvenanceState}`, gaps `{(outcome.GapKinds.Count == 0 ? "none" : string.Join(",", outcome.GapKinds))}`.");
        }

        var facts = result.Facts
            .Where(fact => fact.Properties.GetValueOrDefault("evidenceLocationKind") == ManagedMetadataExtractor.MetadataLocationKind)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Properties.GetValueOrDefault("metadataToken"), StringComparer.Ordinal)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        foreach (var fact in facts.Take(CompiledMetadataFactLimit))
        {
            lines.Add($"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at binary `{fact.Evidence.FilePath}` token `{fact.Properties.GetValueOrDefault("metadataToken") ?? "unknown"}`.");
        }
        if (facts.Length > CompiledMetadataFactLimit)
        {
            lines.Add($"- {facts.Length - CompiledMetadataFactLimit} additional compiled metadata facts omitted from this human-readable sample; exhaustive rows remain in `facts.ndjson` and `index.sqlite`.");
        }

        AddPdbEvidence(lines, result);
        AddIlBodyEvidence(lines, result);
        AddIlRewriteEvidence(lines, result);
        AddIlRewritePdbEvidence(lines, result);
    }

    private static void AddPdbEvidence(List<string> lines, ScanResult result)
    {
        if (result.Manifest.PdbInputProvenance is not { } pdb)
            return;
        var pdbFacts = result.Facts.Where(fact => fact.RuleId is
                RuleIds.DotNetPdbInput or RuleIds.DotNetPdbIdentity or RuleIds.DotNetPdbSequencePoint or RuleIds.DotNetPdbGap)
            .ToArray();
        lines.Add("");
        lines.Add("## Compiled .NET PDB Evidence");
        lines.Add("");
        lines.Add($"- Coverage: `{result.Manifest.PdbEvidenceSummary?.CoverageState ?? pdb.CoverageState}`");
        lines.Add($"- PDB input coverage: `{pdb.CoverageState}`");
        lines.Add($"- Artifact visibility: `{pdb.ArtifactVisibility}`");
        lines.Add($"- Bounded input SHA-256: `{pdb.BoundedInputSha256}`");
        lines.Add($"- Generator SHA-256: `{pdb.GeneratorSha256}`");
        lines.Add($"- Documents: `{pdbFacts.Count(fact => fact.FactType == FactTypes.PdbDocumentDeclared)}`; methods: `{pdbFacts.Count(fact => fact.FactType == FactTypes.PdbMethodDeclared)}`; sequence points: `{pdbFacts.Count(fact => fact.FactType == FactTypes.PdbSequencePointDeclared)}`; metadata joins: `{pdbFacts.Count(fact => fact.FactType == FactTypes.MetadataPdbMethodReconciled)}`; source-document joins: `{pdbFacts.Count(fact => fact.FactType == FactTypes.PdbSourceDocumentReconciled)}`; gaps: `{pdbFacts.Count(fact => fact.FactType == FactTypes.AnalysisGap)}`.");
        lines.Add("- PDB inputs bind to assemblies only through exact CodeView/content identity; source documents bind only through one exact checksum candidate. Raw document names are omitted.");
        lines.Add("- Sequence points are compiler-produced debug metadata and do not prove statement execution, control flow, calls, behavior, or rewrite preservation.");
        foreach (var outcome in pdb.Outcomes.OrderBy(item => item.SafeLocator, StringComparer.Ordinal))
            lines.Add($"- PDB input `{outcome.SafeLocator}`: `{outcome.Outcome}`, format `{outcome.Format}`, binding `{outcome.BindingState}`, gaps `{(outcome.GapKinds.Count == 0 ? "none" : string.Join(",", outcome.GapKinds))}`.");
        if (result.Manifest.PdbEvidenceSummary is { } summary)
        {
            foreach (var entry in summary.Entries.Take(CompiledMetadataFactLimit))
                lines.Add($"- `{entry.FactType}` endpoint `{entry.SourceIdentity}` -> `{entry.TargetIdentity}` ({entry.EvidenceTier}, fact `{entry.EvidenceFactId}`, provenance `{entry.ProvenanceState}`).");
            var reportOmitted = Math.Max(0, summary.Entries.Count - CompiledMetadataFactLimit);
            if (reportOmitted > 0)
                lines.Add($"- {reportOmitted} retained PDB endpoint entries omitted from this report display; exhaustive rows remain in `facts.ndjson` and `index.sqlite`.");
            if (summary.OmittedEntryCount > 0)
                lines.Add($"- {summary.OmittedEntryCount} PDB endpoint entries omitted from the bounded manifest summary; omitted-entry SHA-256: `{summary.OmittedEntrySha256}`; exhaustive rows remain in `facts.ndjson` and `index.sqlite`.");
        }
    }

    private static void AddIlBodyEvidence(List<string> lines, ScanResult result)
    {
        if (result.Manifest.IlBodyProvenance is not { } il)
            return;
        var ilFacts = result.Facts.Where(fact => fact.RuleId is
                RuleIds.DotNetIlBody or RuleIds.DotNetIlCall or RuleIds.DotNetIlGap)
            .ToArray();
        lines.Add("");
        lines.Add("## Compiled .NET IL Body Evidence");
        lines.Add("");
        lines.Add($"- Coverage: `{il.CoverageState}`");
        lines.Add($"- Artifact visibility: `{il.ArtifactVisibility}`");
        lines.Add($"- Bounded input SHA-256: `{il.BoundedInputSha256}`");
        lines.Add($"- Generator SHA-256: `{il.GeneratorSha256}`");
        lines.Add($"- Method bodies: `{ilFacts.Count(fact => fact.FactType == FactTypes.ManagedIlBodyDeclared)}`; direct call sites: `{ilFacts.Count(fact => fact.FactType == FactTypes.ManagedIlCallObserved)}`; gaps: `{ilFacts.Count(fact => fact.FactType == FactTypes.AnalysisGap)}`.");
        var valueFacts = result.Facts.Where(fact => fact.RuleId is RuleIds.DotNetIlValues or RuleIds.DotNetIlCommandBinding).ToArray();
        lines.Add($"- Separate partial operand/command lane: `{valueFacts.Count(fact => fact.FactType == FactTypes.ManagedIlCallValuesObserved)}` call operand observations; `{valueFacts.Count(fact => fact.FactType == FactTypes.ManagedIlDatabaseCommandCandidate)}` command configuration candidates; `{valueFacts.Count(fact => fact.FactType == FactTypes.AnalysisGap)}` explicit gaps. Body coverage above does not establish complete value flow, handler-to-command propagation, parameter binding, SQL identity or execution.");
        lines.Add("- Body identities commit every instruction operand (call targets, branch and switch targets, string digests, constants, locals, and exception regions) and are cross-checked between Mono.Cecil and a raw System.Reflection.Metadata IL reader.");
        lines.Add("- IL evidence does not prove execution, dispatch, reachability, behavior, source ownership, semantic equivalence, or rewrite preservation.");
        foreach (var outcome in il.Outcomes.OrderBy(item => item.SafeLocator, StringComparer.Ordinal))
            lines.Add($"- IL input `{outcome.SafeLocator}`: `{outcome.Outcome}`, provenance `{outcome.ProvenanceState}`, gaps `{(outcome.GapKinds.Count == 0 ? "none" : string.Join(",", outcome.GapKinds))}`.");
        foreach (var fact in ilFacts.Where(fact => fact.FactType == FactTypes.ManagedIlBodyDeclared)
                     .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
                     .ThenBy(fact => fact.TargetSymbol, StringComparer.Ordinal)
                     .Take(CompiledMetadataFactLimit))
            lines.Add($"- Body `{fact.TargetSymbol}` ({fact.Properties.GetValueOrDefault("instructionCount")} instructions, `{fact.Properties.GetValueOrDefault("localCount")}` locals, `{fact.Properties.GetValueOrDefault("exceptionRegionCount")}` exception regions).");
        var bodyOmitted = Math.Max(0, ilFacts.Count(fact => fact.FactType == FactTypes.ManagedIlBodyDeclared) - CompiledMetadataFactLimit);
        if (bodyOmitted > 0)
            lines.Add($"- {bodyOmitted} additional IL body rows omitted from this report display; exhaustive rows remain in `facts.ndjson` and `index.sqlite`.");
    }

    private static void AddIlRewriteEvidence(List<string> lines, ScanResult result)
    {
        if (result.Manifest.IlRewriteProvenance is not { } rewrite)
            return;
        var rewriteFacts = result.Facts.Where(fact => fact.RuleId is
                RuleIds.DotNetIlRewrite or RuleIds.DotNetIlRewriteGap)
            .ToArray();
        lines.Add("");
        lines.Add("## Compiled .NET IL Rewrite Evidence");
        lines.Add("");
        lines.Add($"- Coverage: `{rewrite.CoverageState}`");
        lines.Add($"- Artifact visibility: `{rewrite.ArtifactVisibility}`");
        lines.Add($"- Bounded input SHA-256: `{rewrite.BoundedInputSha256}`");
        lines.Add($"- Generator SHA-256: `{rewrite.GeneratorSha256}`");
        lines.Add($"- Rewrite edges: `{rewriteFacts.Count(fact => fact.FactType == FactTypes.ManagedIlRewriteObserved)}`; call-site retargets: `{rewriteFacts.Count(fact => fact.FactType == FactTypes.ManagedIlCallRetargetObserved)}`; gaps: `{rewriteFacts.Count(fact => fact.FactType == FactTypes.AnalysisGap)}`.");
        lines.Add("- Every edge joins one exact method identity across an operator-declared before/after pair whose sides independently satisfy the dual-reader IL body contract; ambiguity, one-side-only membership, mismatch, disagreement, and budget exhaustion fail closed to Tier4 gaps.");
        lines.Add("- Rewrite evidence does not prove semantic equivalence, behavior preservation, compilation provenance, source ownership, PDB offset validity, or safe applicability.");
        foreach (var outcome in rewrite.Outcomes.OrderBy(item => item.PairId, StringComparer.Ordinal))
            lines.Add($"- Rewrite pair `{outcome.PairId}` (`{outcome.BeforeSafeLocator}` -> `{outcome.AfterSafeLocator}`): `{outcome.Outcome}`, gaps `{(outcome.GapKinds.Count == 0 ? "none" : string.Join(",", outcome.GapKinds))}`.");
        foreach (var fact in rewriteFacts.Where(fact => fact.FactType == FactTypes.ManagedIlRewriteObserved)
                     .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
                     .ThenBy(fact => fact.TargetSymbol, StringComparer.Ordinal)
                     .Take(CompiledMetadataFactLimit))
            lines.Add($"- Edge `{fact.Properties.GetValueOrDefault("methodIdentity")}` ({fact.Properties.GetValueOrDefault("relationshipKind")}, token retargeted `{fact.Properties.GetValueOrDefault("tokenRetargeted")}`, `{fact.Properties.GetValueOrDefault("callRetargetCount")}` call retargets).");
        var edgeOmitted = Math.Max(0, rewriteFacts.Count(fact => fact.FactType == FactTypes.ManagedIlRewriteObserved) - CompiledMetadataFactLimit);
        if (edgeOmitted > 0)
            lines.Add($"- {edgeOmitted} additional rewrite edge rows omitted from this report display; exhaustive rows remain in `facts.ndjson` and `index.sqlite`.");
    }

    private static void AddIlRewritePdbEvidence(List<string> lines, ScanResult result)
    {
        if (result.Manifest.IlRewritePdbProvenance is not { } rewritePdb)
            return;
        var rewritePdbFacts = result.Facts.Where(fact => fact.RuleId is
                RuleIds.DotNetIlRewritePdb or RuleIds.DotNetIlRewritePdbGap)
            .ToArray();
        lines.Add("");
        lines.Add("## Compiled .NET IL Rewrite PDB Evidence");
        lines.Add("");
        lines.Add($"- Coverage: `{rewritePdb.CoverageState}`");
        lines.Add($"- Artifact visibility: `{rewritePdb.ArtifactVisibility}`");
        lines.Add($"- Bounded input SHA-256: `{rewritePdb.BoundedInputSha256}`");
        lines.Add($"- Generator SHA-256: `{rewritePdb.GeneratorSha256}`");
        lines.Add($"- PDB identity relationships: `{rewritePdbFacts.Count(fact => fact.FactType == FactTypes.ManagedIlRewritePdbObserved)}`; gaps: `{rewritePdbFacts.Count(fact => fact.FactType == FactTypes.AnalysisGap)}`.");
        lines.Add("- Every relationship joins one exact method identity already proven across the before/after assembly pair, with each PDB bound to its own paired assembly by exact portable content identity and every sequence-point offset validated against the proven body extent; missing, malformed, ambiguous, mismatched, row-inconsistent, reader-disputed, and over-budget sides fail closed to Tier4 gaps.");
        lines.Add("- Rewrite PDB evidence never claims behavioral equivalence, source ownership, preserved debugging behavior, or rewrite attribution; the offset classification compares IL offset vectors only.");
        foreach (var outcome in rewritePdb.Outcomes.OrderBy(item => item.PairId, StringComparer.Ordinal))
            lines.Add($"- Rewrite PDB pair `{outcome.PairId}` (`{outcome.BeforePdbSafeLocator}` -> `{outcome.AfterPdbSafeLocator}`): `{outcome.Outcome}`, joined methods `{outcome.JoinedMethodCount}`, relationships `{outcome.PdbRelationshipCount}` (`{outcome.OffsetsUnchangedCount}` offsets-unchanged, `{outcome.OffsetsChangedCount}` offsets-changed), gaps `{(outcome.GapKinds.Count == 0 ? "none" : string.Join(",", outcome.GapKinds))}`.");
        foreach (var fact in rewritePdbFacts.Where(fact => fact.FactType == FactTypes.ManagedIlRewritePdbObserved)
                     .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
                     .ThenBy(fact => fact.TargetSymbol, StringComparer.Ordinal)
                     .Take(CompiledMetadataFactLimit))
            lines.Add($"- PDB edge `{fact.Properties.GetValueOrDefault("methodIdentity")}` ({fact.Properties.GetValueOrDefault("sequencePointOffsets")}, rewrite `{fact.Properties.GetValueOrDefault("rewriteRelationshipKind")}`, `{fact.Properties.GetValueOrDefault("beforeSequencePointCount")}` -> `{fact.Properties.GetValueOrDefault("afterSequencePointCount")}` sequence points).");
        var pdbEdgeOmitted = Math.Max(0, rewritePdbFacts.Count(fact => fact.FactType == FactTypes.ManagedIlRewritePdbObserved) - CompiledMetadataFactLimit);
        if (pdbEdgeOmitted > 0)
            lines.Add($"- {pdbEdgeOmitted} additional rewrite PDB relationship rows omitted from this report display; exhaustive rows remain in `facts.ndjson` and `index.sqlite`.");
    }

    private static void AddWebFormsEntrySection(List<string> lines, IReadOnlyList<CodeFact> facts)
    {
        var entries = facts.Where(f => f.FactType == FactTypes.WebFormsEntryRelationship
            || f.FactType == FactTypes.AnalysisGap && f.RuleId is RuleIds.WebFormsEntryContainment
                or RuleIds.WebFormsEntryProperty or RuleIds.WebFormsEntryLifecycle)
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal).ThenBy(f => f.Evidence.StartLine)
            .ThenBy(f => f.FactId, StringComparer.Ordinal).ToArray();
        lines.Add("");
        lines.Add("## WebForms Entry Relationships (not calls)");
        lines.Add("");
        lines.Add($"Partial static evidence: showing {Math.Min(50, entries.Length)} of {entries.Length} retained entry/gap rows. Complete rows are in facts.ndjson and index.sqlite; containment is not execution.");
        if (entries.Length > 50) lines.Add("Entry section truncated at 50 rows.");
        if (entries.Length == 0) lines.Add("- None found; absence is not proof of no entry.");
        foreach (var fact in entries.Take(50))
            lines.Add($"- {EntryText(fact.ContractElement)} ({EntryText(fact.EvidenceTier)}) {EntryText(fact.SourceSymbol)} → {EntryText(fact.TargetSymbol)} at {EntryText(fact.Evidence.FilePath)}:{fact.Evidence.StartLine}; rule {EntryText(fact.RuleId)}; first unresolved boundary: {EntryText(fact.Properties.GetValueOrDefault("firstUnresolvedBoundary"))}");
    }

    // Encode repository text as literal HTML entities, including Markdown delimiters
    // and line controls. No repository value can terminate or create a report block.
    private static string EntryText(string? value) => string.Concat((value ?? "").Select(c =>
        char.IsAsciiLetterOrDigit(c) || c == ' ' ? c.ToString() : $"&#{(int)c};"));

    private static void AddFactSection(List<string> lines, string title, IEnumerable<CodeFact> facts, Func<CodeFact, string> format)
    {
        lines.Add("");
        lines.Add($"## {title}");
        lines.Add("");

        var selectedFacts = facts
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => DisplayFactName(fact), StringComparer.Ordinal)
            .Take(50)
            .ToArray();

        lines.AddRange(selectedFacts.Length == 0 ? ["- None found."] : selectedFacts.Select(format));
    }

    private static void AddSqlExecutionContext(List<string> lines, ScanResult result)
    {
        var contextFacts = result.Facts
            .Where(fact => fact.FactType is FactTypes.SqlExecutionContextDeclared or FactTypes.SqlExecutionContextCandidate)
            .GroupBy(
                fact => (fact.Evidence.FilePath, Ordinal: fact.Properties.GetValueOrDefault("statementOrdinal") ?? "0"),
                new SqlContextGroupComparer())
            .Select(group => group
                .OrderBy(fact => fact.FactType == FactTypes.SqlExecutionContextDeclared ? 0 : 1)
                .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
                .First())
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => ParseOrdinal(fact.Properties.GetValueOrDefault("statementOrdinal")))
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        var gaps = result.Facts
            .Where(fact => fact.FactType == FactTypes.AnalysisGap && fact.RuleId == RuleIds.DatabaseSqlContextGap)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => ParseOrdinal(fact.Properties.GetValueOrDefault("statementOrdinal")))
            .ThenBy(fact => fact.Properties.GetValueOrDefault("gapKind"), StringComparer.Ordinal)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        if (contextFacts.Length == 0 && gaps.Length == 0)
        {
            return;
        }

        lines.Add("");
        lines.Add("## SQL Execution Context");
        lines.Add("");
        lines.Add("Static intended-context evidence only. Before manual execution, independently verify the active client connection, server, database, schema, and role. TraceMap does not certify that a step is safe to run.");
        lines.Add("");
        lines.Add("| Step | Kind | Context | Mode | Classification | Capabilities | Stop / review | Rule / tier | Evidence |");
        lines.Add("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");

        CodeFact? previous = null;
        foreach (var fact in contextFacts)
        {
            if (previous is not null && IsContextTransition(previous, fact))
            {
                var transitionEvidence = $"{CombinedReportHelpers.SafePath(previous.Evidence.FilePath)}:{previous.Evidence.StartLine}-{previous.Evidence.EndLine} -> {CombinedReportHelpers.SafePath(fact.Evidence.FilePath)}:{fact.Evidence.StartLine}-{fact.Evidence.EndLine}";
                lines.Add($"| transition | context-change | `{TransitionDisplay(previous)}` -> `{TransitionDisplay(fact)}` | review | needs-review | none | verify active connection and database | `{RuleIds.DatabaseSqlContextGap}` / `{EvidenceTiers.Tier4Unknown}` | `{transitionEvidence}` |");
            }

            var ordinal = DisplayCodeValue(fact.Properties.GetValueOrDefault("statementOrdinal") ?? "0");
            var kind = DisplayCodeValue(fact.Properties.GetValueOrDefault("stepKind") ?? "unknown-sql-step");
            var context = DisplayCodeValue(ContextDisplay(fact));
            var mode = DisplayCodeValue(fact.Properties.GetValueOrDefault("executionMode") ?? "unknown");
            var classification = DisplayCodeValue(fact.Properties.GetValueOrDefault("contextClassification") ?? "unknown");
            var capabilities = DisplayCodeValue(fact.Properties.GetValueOrDefault("requiredCapabilities") ?? "none");
            var stops = DisplayCodeValue(fact.Properties.GetValueOrDefault("stopConditions") ?? "verify-active-connection");
            var evidence = CombinedReportHelpers.SafePath(fact.Evidence.FilePath) + $":{fact.Evidence.StartLine}-{fact.Evidence.EndLine}";
            lines.Add($"| `{ordinal}` | `{kind}` | `{context}` | `{mode}` | `{classification}` | `{capabilities}` | `{stops}` | `{fact.RuleId}` / `{fact.EvidenceTier}` | `{evidence}` |");
            previous = fact;
        }

        if (gaps.Length > 0)
        {
            lines.Add("");
            lines.Add("### SQL Context Gaps");
            lines.Add("");
            foreach (var gap in gaps.Take(100))
            {
                var kind = DisplayCodeValue(gap.Properties.GetValueOrDefault("gapKind") ?? "unknown-context-gap");
                var ordinal = DisplayCodeValue(gap.Properties.GetValueOrDefault("statementOrdinal") ?? "0");
                var evidence = CombinedReportHelpers.SafePath(gap.Evidence.FilePath) + $":{gap.Evidence.StartLine}-{gap.Evidence.EndLine}";
                lines.Add($"- Step `{ordinal}` needs review for `{kind}` ({gap.EvidenceTier}, rule `{gap.RuleId}`, coverage `{DisplayCodeValue(gap.Properties.GetValueOrDefault("coverage") ?? "reduced")}`) at `{evidence}`.");
            }
        }

        lines.Add("");
        lines.Add("SQL context limitations: declarations describe intent, inferred rows are conservative static candidates, and gaps identify missing checked-in evidence. None of these rows prove the selected client tab, runtime database state, authorization, execution success, or operator approval.");
    }

    private static void AddSqlProtectedMaterial(List<string> lines, ScanResult result)
    {
        var findings = result.Facts
            .Where(fact => fact.FactType == FactTypes.SecretBearingSqlStep
                || fact.RuleId == RuleIds.DatabaseSqlSecretSafetyGap)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => ParseOrdinal(fact.Properties.GetValueOrDefault("statementOrdinal")))
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        if (findings.Length == 0)
        {
            return;
        }

        lines.Add("");
        lines.Add("## SQL Protected-Material Steps");
        lines.Add("");
        lines.Add("Category-only static evidence. Values and runnable SQL are intentionally omitted. Absence of a finding does not prove absence of secrets, and no row establishes that a script is safe to run. DBA/operator approval remains required.");
        lines.Add("");
        lines.Add("| Step | Classification | Categories | Stop / review | Rule / tier | Coverage | Evidence |");
        lines.Add("| --- | --- | --- | --- | --- | --- | --- |");
        foreach (var fact in findings)
        {
            var ordinal = DisplayCodeValue(fact.Properties.GetValueOrDefault("statementOrdinal") ?? "0");
            var classification = DisplayCodeValue(fact.Properties.GetValueOrDefault("classification") ?? "not-established");
            var categories = DisplayCodeValue(fact.Properties.GetValueOrDefault("categoryCodes") ?? "dynamic-secret-boundary");
            var stop = DisplayCodeValue(fact.Properties.GetValueOrDefault("stopCondition") ?? "secret-owner-review");
            var coverage = DisplayCodeValue(fact.Properties.GetValueOrDefault("coverage") ?? "reduced");
            var evidence = CombinedReportHelpers.SafePath(fact.Evidence.FilePath) + $":{fact.Evidence.StartLine}-{fact.Evidence.EndLine}";
            lines.Add($"| `{ordinal}` | `{classification}` | `{categories}` | `{stop}` | `{fact.RuleId}` / `{fact.EvidenceTier}` | `{coverage}` | `{evidence}` |");
        }

        lines.Add("");
        lines.Add("SQL protected-material limitations: detection is conservative and static-first; it does not access a database, environment, vault, or secret store, and it does not validate credentials or runtime state.");
    }

    private static void AddPostgresArchiveLinks(List<string> lines, ScanResult result)
    {
        var surfaces = result.Facts
            .Where(fact => fact.FactType == FactTypes.DatabaseLinkSurfaceDeclared)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        if (surfaces.Length == 0)
        {
            return;
        }

        var prerequisites = result.Facts
            .Where(fact => fact.FactType == FactTypes.DatabasePrerequisiteCandidate
                && fact.RuleId == RuleIds.DatabasePostgresArchiveLinkPrerequisite)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.Properties.GetValueOrDefault("prerequisiteCode"), StringComparer.Ordinal)
            .ToArray();
        var edges = result.Facts
            .Where(fact => fact.FactType == FactTypes.DatabaseLinkEdgeCandidate)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        var gaps = result.Facts
            .Where(fact => fact.FactType == FactTypes.AnalysisGap && fact.RuleId == RuleIds.DatabasePostgresArchiveLinkGap)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.Properties.GetValueOrDefault("gapKind"), StringComparer.Ordinal)
            .ToArray();

        lines.Add("");
        lines.Add("## PostgreSQL Archive-Link Evidence");
        lines.Add("");
        lines.Add("Static, PostgreSQL-first evidence only. These rows do not prove connectivity, applied database state, permissions, replication health, scheduled execution, or archive correctness. Values and runnable SQL are omitted.");
        lines.Add("");
        lines.Add("| Step | Mechanism | Surface | Context | Coverage | Rule / tier | Evidence |");
        lines.Add("| --- | --- | --- | --- | --- | --- | --- |");
        foreach (var fact in surfaces)
        {
            var evidence = CombinedReportHelpers.SafePath(fact.Evidence.FilePath) + $":{fact.Evidence.StartLine}-{fact.Evidence.EndLine}";
            lines.Add($"| `{DisplayCodeValue(fact.Properties.GetValueOrDefault("statementOrdinal") ?? "0")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("mechanism") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("surfaceKind") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("contextRole") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("coverage") ?? "reduced")}` | `{fact.RuleId}` / `{fact.EvidenceTier}` | `{evidence}` |");
        }

        lines.Add("");
        lines.Add("### Archive-Link Edges");
        lines.Add("");
        if (edges.Length == 0)
        {
            lines.Add("- None established from checked-in prerequisite/context evidence.");
        }
        else
        {
            lines.Add("| Mechanism | Link | Direction | Coverage | Supporting facts | Rule / tier | Evidence |");
            lines.Add("| --- | --- | --- | --- | --- | --- | --- |");
            foreach (var fact in edges)
            {
                var evidence = CombinedReportHelpers.SafePath(fact.Evidence.FilePath) + $":{fact.Evidence.StartLine}-{fact.Evidence.EndLine}";
                lines.Add($"| `{DisplayCodeValue(fact.Properties.GetValueOrDefault("mechanism") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("linkKind") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("direction") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("coverage") ?? "reduced")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("supportingFactIds") ?? "none")}` | `{fact.RuleId}` / `{fact.EvidenceTier}` | `{evidence}` |");
            }
        }

        lines.Add("");
        lines.Add("### Archive-Link Prerequisites");
        lines.Add("");
        foreach (var fact in prerequisites)
        {
            var evidence = CombinedReportHelpers.SafePath(fact.Evidence.FilePath) + $":{fact.Evidence.StartLine}-{fact.Evidence.EndLine}";
            lines.Add($"- `{DisplayCodeValue(fact.Properties.GetValueOrDefault("mechanism") ?? "unknown")}` requires `{DisplayCodeValue(fact.Properties.GetValueOrDefault("prerequisiteCode") ?? "unknown")}`: `{DisplayCodeValue(fact.Properties.GetValueOrDefault("satisfaction") ?? "missing-evidence")}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{evidence}`.");
        }

        if (gaps.Length > 0)
        {
            lines.Add("");
            lines.Add("### Archive-Link Gaps");
            lines.Add("");
            foreach (var fact in gaps.Take(100))
            {
                var evidence = CombinedReportHelpers.SafePath(fact.Evidence.FilePath) + $":{fact.Evidence.StartLine}-{fact.Evidence.EndLine}";
                lines.Add($"- `{DisplayCodeValue(fact.Properties.GetValueOrDefault("gapKind") ?? "unknown-gap")}` for `{DisplayCodeValue(fact.Properties.GetValueOrDefault("mechanism") ?? "unknown")}` is partial static evidence ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{evidence}`.");
            }
        }
    }

    private static void AddPostgresPermissionPrerequisites(List<string> lines, ScanResult result)
    {
        var permissions = result.Facts
            .Where(fact => fact.FactType == FactTypes.DatabasePermissionDeclared)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        var evidence = result.Facts
            .Where(fact => fact.FactType == FactTypes.DatabasePrerequisiteEvidence)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => ParseOrdinal(fact.Properties.GetValueOrDefault("statementOrdinal")))
            .ThenBy(fact => fact.Properties.GetValueOrDefault("candidateCapability"), StringComparer.Ordinal)
            .ToArray();
        if (permissions.Length == 0 && evidence.Length == 0)
        {
            return;
        }

        // The section is PostgreSQL evidence only when explicit engine evidence attributes at
        // least one row to PostgreSQL. Engine-unknown and inferred rows are SQL evidence and say so.
        var attributed = permissions.Concat(evidence).Any(IsAttributedToPostgreSqlEvidence);

        lines.Add("");
        lines.Add(attributed ? "## PostgreSQL Permission Prerequisite Evidence" : "## SQL Permission Prerequisite Evidence (engine not established)");
        lines.Add("");
        lines.Add("Static script-set evidence only. `present-in-scripts` does not mean a permission is active or sufficient. Effective access, role inheritance, object state, provider/version behavior, and execution authorization require DBA/operator validation. TraceMap does not generate or execute grants.");

        lines.Add("");
        lines.Add("### Explicit Permission Statements");
        lines.Add("");
        lines.Add("| Action | Object | Capability | Context | Engine | Coverage | Rule / tier | Evidence |");
        lines.Add("| --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var fact in permissions)
        {
            var span = CombinedReportHelpers.SafePath(fact.Evidence.FilePath) + $":{fact.Evidence.StartLine}-{fact.Evidence.EndLine}";
            lines.Add($"| `{DisplayCodeValue(fact.Properties.GetValueOrDefault("actionKind") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("objectKind") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("capabilityCode") ?? "unknown-permission")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("contextRole") ?? "unknown")}` | {EngineBasis(fact)} | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("coverage") ?? "reduced")}` | `{fact.RuleId}` / `{fact.EvidenceTier}` | `{span}` |");
        }

        lines.Add("");
        lines.Add("### Operation Prerequisite Coverage");
        lines.Add("");
        lines.Add("| Operation | Capability | Context | Engine | Status | Coverage | Owner question | Rule / tier | Evidence |");
        lines.Add("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var fact in evidence)
        {
            var span = CombinedReportHelpers.SafePath(fact.Evidence.FilePath) + $":{fact.Evidence.StartLine}-{fact.Evidence.EndLine}";
            lines.Add($"| `{DisplayCodeValue(fact.Properties.GetValueOrDefault("operationKind") ?? "unknown-sql-step")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("candidateCapability") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("contextRole") ?? "unknown")}` | {EngineBasis(fact)} | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("evidenceStatus") ?? "unknown")}` | `{DisplayCodeValue(fact.Properties.GetValueOrDefault("coverage") ?? "reduced")}` | {DisplayTableValue(fact.Properties.GetValueOrDefault("ownerQuestion") ?? "Owner validation required.")} | `{fact.RuleId}` / `{fact.EvidenceTier}` | `{span}` |");
        }

        lines.Add("");
        lines.Add("Permission limitations: order is not a PostgreSQL state simulation; cross-file order, transactions, conditional/procedural execution, role inheritance, RLS/policies, live catalog state, and cloud IAM remain unknown unless separately validated with provenance. A row reaches `present-in-scripts` only when explicit engine evidence attributes both the operation and its supporting grant to PostgreSQL.");
    }

    /// <summary>The engine basis a SQL row states: its engine family over its evidence.</summary>
    private static string EngineBasis(CodeFact fact) =>
        $"`{DisplayCodeValue(fact.Properties.GetValueOrDefault("engineFamily") ?? "unknown")}` / `{DisplayCodeValue(fact.Properties.GetValueOrDefault("engineEvidence") ?? "unknown")}`";

    /// <summary>
    /// Explicit evidence attributes a SQL row's statement to PostgreSQL. Mirrors
    /// <c>SqlEngineEvidence.IsAttributedToPostgreSql</c>, which is internal to Core.
    /// </summary>
    private static bool IsAttributedToPostgreSqlEvidence(CodeFact fact) =>
        fact.Properties.GetValueOrDefault("engineFamily") == "postgresql"
            && fact.Properties.GetValueOrDefault("engineEvidence") is "declared" or "format-control";

    private static bool IsContextTransition(CodeFact left, CodeFact right)
    {
        return left.Evidence.FilePath == right.Evidence.FilePath
            && (left.Properties.GetValueOrDefault("serverRole") != right.Properties.GetValueOrDefault("serverRole")
                || left.Properties.GetValueOrDefault("databaseRole") != right.Properties.GetValueOrDefault("databaseRole")
                || left.Properties.GetValueOrDefault("executionMode") != right.Properties.GetValueOrDefault("executionMode"));
    }

    private static void AddProjectOwnershipAndAttribution(List<string> lines, ScanResult result)
    {
        var ownership = result.Facts
            .Where(f => f.FactType == FactTypes.SqlFileOwnershipResolved)
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.FactId, StringComparer.Ordinal)
            .ToArray();
        var attributions = result.Facts
            .Where(f => f.FactType == FactTypes.SqlProviderAttributionResolved)
            .GroupBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var purposes = result.Facts
            .Where(f => f.FactType == FactTypes.ProjectPurposeDeclared)
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.FactId, StringComparer.Ordinal)
            .ToArray();
        var projectRefs = result.Facts
            .Where(f => f.FactType == FactTypes.ProjectReferenceDeclared)
            .ToArray();
        var memberships = result.Facts
            .Where(f => f.FactType == FactTypes.ProjectFileMembershipDeclared)
            .ToArray();

        if (ownership.Length == 0 && purposes.Length == 0 && projectRefs.Length == 0 && memberships.Length == 0)
            return;

        lines.Add("");
        lines.Add("## Static Project Ownership & SQL Attribution");
        lines.Add("");
        lines.Add("Static ownership and layered provider attribution only. Nearest directory, single project, solution membership, startup project, project references, and MigrationsAssembly alone remain candidates and never prove ownership. Scoped direct dependency hints carry `useProven=false` and never switch the SQL parser.");
        lines.Add("");
        lines.Add($"- Project references recorded (separate from file inclusion): `{projectRefs.Length}`");
        lines.Add($"- Project file membership records: `{memberships.Length}`");
        lines.Add($"- Project purpose records: `{purposes.Length}`");
        lines.Add($"- SQL ownership records: `{ownership.Length}` (`owned`: `{ownership.Count(f => f.Properties.GetValueOrDefault("ownershipStatus") == "owned")}`, `unowned`: `{ownership.Count(f => f.Properties.GetValueOrDefault("ownershipStatus") == "unowned")}`, `competing-owners`: `{ownership.Count(f => f.Properties.GetValueOrDefault("ownershipStatus") == "competing-owners")}`)");

        if (ownership.Length > 0)
        {
            lines.Add("");
            lines.Add("| SQL File | Ownership | Owner Project | Migration Set | Selected Intent | Format | Configured | Dependency Hint (`useProven=false`) | Textual Hint | Resolved |");
            lines.Add("|---|---|---|---|---|---|---|---|---|---|");
            foreach (var own in ownership.Take(50))
            {
                var sqlPath = DisplayCodeValue(CombinedReportHelpers.SafePath(own.Evidence.FilePath));
                attributions.TryGetValue(own.Evidence.FilePath, out var attr);
                var status = DisplayCodeValue(own.Properties.GetValueOrDefault("ownershipStatus") ?? "unowned");
                var owner = DisplayCodeValue(own.Properties.GetValueOrDefault("ownerProject") ?? "unknown");
                var migSet = DisplayCodeValue(own.Properties.GetValueOrDefault("migrationSetId") ?? "unknown");
                var intent = DisplayCodeValue(attr?.Properties.GetValueOrDefault("selectedIntentEngine") ?? "unknown");
                var fmt = DisplayCodeValue(attr?.Properties.GetValueOrDefault("formatEngine") ?? "unknown");
                var cfg = DisplayCodeValue(attr?.Properties.GetValueOrDefault("configuredFamily") ?? "unknown");
                var dep = DisplayCodeValue(attr?.Properties.GetValueOrDefault("dependencyHintFamily") ?? "unknown");
                var txt = DisplayCodeValue(attr?.Properties.GetValueOrDefault("textualHintFamily") ?? "unknown");
                var res = DisplayCodeValue(attr?.Properties.GetValueOrDefault("resolvedProviderFamily") ?? "unknown");
                lines.Add($"| `{sqlPath}` | `{status}` | `{owner}` | `{migSet}` | `{intent}` | `{fmt}` | `{cfg}` | `{dep}` | `{txt}` | `{res}` |");
            }
            if (ownership.Length > 50)
                lines.Add($"- Omitted `{ownership.Length - 50}` additional SQL ownership rows; full evidence remains in `facts.ndjson` and `index.sqlite`.");
        }

        if (purposes.Length > 0)
        {
            lines.Add("");
            lines.Add("| Project | Kind | Purpose | Basis | Hint Eligibility | Signals |");
            lines.Add("|---|---|---|---|---|---|");
            foreach (var purpose in purposes.Take(50))
            {
                var proj = DisplayCodeValue(CombinedReportHelpers.SafePath(purpose.ProjectPath ?? purpose.Evidence.FilePath));
                var kind = DisplayCodeValue(purpose.Properties.GetValueOrDefault("projectKind") ?? "unknown");
                var role = DisplayCodeValue(purpose.Properties.GetValueOrDefault("projectPurpose") ?? "unknown");
                var basis = DisplayCodeValue(purpose.Properties.GetValueOrDefault("purposeBasis") ?? "unknown");
                var elig = DisplayCodeValue(purpose.Properties.GetValueOrDefault("productionHintEligibility") ?? "unknown");
                var sigs = DisplayCodeValue(purpose.Properties.GetValueOrDefault("purposeSignals") ?? string.Empty);
                lines.Add($"| `{proj}` | `{kind}` | `{role}` | `{basis}` | `{elig}` | `{sigs}` |");
            }
            if (purposes.Length > 50)
                lines.Add($"- Omitted `{purposes.Length - 50}` additional project purpose rows; full evidence remains in `facts.ndjson` and `index.sqlite`.");
        }
    }

    private static void AddEfCoreMigrationProviderLinkage(List<string> lines, ScanResult result)
    {
        var scopes = result.Facts
            .Where(f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved)
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.Evidence.StartLine)
            .ThenBy(f => f.FactId, StringComparer.Ordinal)
            .ToArray();
        if (scopes.Length == 0)
            return;

        lines.Add("");
        lines.Add("## EF Core Migration Context & Provider Linkage");
        lines.Add("");
        lines.Add("Static EF Core migration-to-DbContext-to-provider linkage only. Connection arguments and secrets are excluded. `runtimeUseProven` is always `false`; unknown is retained whenever any link in the chain is missing, wrapped, conditionally compiled, ambiguous, or conflicting.");
        lines.Add("");
        lines.Add("| Migration File | Assembly | Provider Scope | Status | Surface | Tier | Runtime Proven | Reason |");
        lines.Add("|---|---|---|---|---|---|---|---|");
        foreach (var scope in scopes.Take(50))
        {
            var file = DisplayCodeValue(CombinedReportHelpers.SafePath(scope.Evidence.FilePath));
            var asm = DisplayCodeValue(scope.Properties.GetValueOrDefault("migrationAssemblyName") ?? "unknown");
            var provider = DisplayCodeValue(scope.Properties.GetValueOrDefault("providerScope") ?? "unknown");
            var status = DisplayCodeValue(scope.Properties.GetValueOrDefault("resolutionStatus") ?? "unknown");
            var surface = DisplayCodeValue(scope.Properties.GetValueOrDefault("configurationSurface") ?? "unknown");
            var runtime = DisplayCodeValue(scope.Properties.GetValueOrDefault("runtimeUseProven") ?? "false");
            var reason = DisplayCodeValue(scope.Properties.GetValueOrDefault("reason") ?? "chain-resolved");
            lines.Add($"| `{file}:{scope.Evidence.StartLine}` | `{asm}` | `{provider}` | `{status}` | `{surface}` | `{scope.EvidenceTier}` | `{runtime}` | `{reason}` |");
        }
        if (scopes.Length > 50)
            lines.Add($"- Omitted `{scopes.Length - 50}` additional EF Core migration provider-scope rows; full evidence remains in `facts.ndjson` and `index.sqlite`.");
    }

    private static void AddDeclarativeDatabaseSettings(List<string> lines, ScanResult result)
    {
        var settings = result.Facts
            .Where(f => f.FactType == FactTypes.DatabaseSettingDeclared
                && DeclarativeDatabaseSettingsContract.HasCompatibleProvenance(result.Manifest, f))
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.Evidence.StartLine)
            .ThenBy(f => f.FactId, StringComparer.Ordinal)
            .ToArray();
        var sqlResources = result.Facts
            .Where(f => f.FactType == FactTypes.SqlResourceDeclared
                && DeclarativeDatabaseSettingsContract.HasCompatibleProvenance(result.Manifest, f))
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.Evidence.StartLine)
            .ThenBy(f => f.FactId, StringComparer.Ordinal)
            .ToArray();

        if (settings.Length == 0 && sqlResources.Length == 0)
            return;

        if (settings.Length > 0)
        {
            lines.Add("");
            lines.Add("## Declarative Database Settings");
            lines.Add("");
            lines.Add("Secret-safe static declarative database settings only. Only closed allowlisted provider/dialect tokens are retained; connection strings, URLs, credentials, hosts, ports, and `.env` values are excluded. `runtimeUseProven`, `useProven`, and `parserSwitchAllowed` are always `false`.");
            lines.Add("");
            lines.Add("| Adapter | Module | Scope | Key | Source | Provider Token | Provider Family | Tier | Location | Runtime Proven |");
            lines.Add("|---|---|---|---|---|---|---|---|---|---|");
            foreach (var setting in settings.Take(50))
            {
                var adapter = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(setting.Properties.GetValueOrDefault("adapter")));
                var module = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeModuleDisplayValue(setting.Properties.GetValueOrDefault("module")));
                var scope = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(setting.Properties.GetValueOrDefault("scope")));
                var key = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(setting.Properties.GetValueOrDefault("configurationKey")));
                var source = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(setting.Properties.GetValueOrDefault("settingSource")));
                var token = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(setting.Properties.GetValueOrDefault("providerToken")));
                var family = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(setting.Properties.GetValueOrDefault("providerFamily")));
                var location = DisplayCodeValue($"{CombinedReportHelpers.SafePath(setting.Evidence.FilePath)}:{setting.Evidence.StartLine}");
                var runtime = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(setting.Properties.GetValueOrDefault("runtimeUseProven"), "false"));
                lines.Add($"| `{adapter}` | `{module}` | `{scope}` | `{key}` | `{source}` | `{token}` | `{family}` | `{setting.EvidenceTier}` | `{location}` | `{runtime}` |");
            }
            if (settings.Length > 50)
                lines.Add($"- Omitted `{settings.Length - 50}` additional declarative database setting rows; full evidence remains in `facts.ndjson` and `index.sqlite`.");
        }

        if (sqlResources.Length > 0)
        {
            lines.Add("");
            lines.Add("## Standalone SQL Resources");
            lines.Add("");
            lines.Add("Neutral standalone SQL resource attribution only. Unowned or competing resources remain `Tier4Unknown` with `resolvedProviderFamily=unknown`. `runtimeUseProven`, `useProven`, and `parserSwitchAllowed` are always `false` and never switch the SQL parser.");
            lines.Add("");
            lines.Add("| SQL File | Adapter | Ownership | Module | Migration Set | Explicit Intent | Configured | Dependency Hint (`useProven=false`) | Resolved Family | Disagreement | Tier |");
            lines.Add("|---|---|---|---|---|---|---|---|---|---|---|");
            foreach (var resource in sqlResources.Take(50))
            {
                var sqlPath = DisplayCodeValue(CombinedReportHelpers.SafePath(resource.Evidence.FilePath));
                var adapter = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(resource.Properties.GetValueOrDefault("adapter")));
                var ownership = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(resource.Properties.GetValueOrDefault("ownershipStatus"), "unowned"));
                var module = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeModuleDisplayValue(resource.Properties.GetValueOrDefault("module"), "unowned"));
                var migSet = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(resource.Properties.GetValueOrDefault("migrationSetId"), "unowned"));
                var intent = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(resource.Properties.GetValueOrDefault("explicitIntentEngine")));
                var cfg = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(resource.Properties.GetValueOrDefault("configuredFamily")));
                var dep = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(resource.Properties.GetValueOrDefault("dependencyHintFamily")));
                var resolved = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(resource.Properties.GetValueOrDefault("resolvedProviderFamily")));
                var disagreement = DisplayCodeValue(DeclarativeDatabaseSettingsContract.SafeDisplayValue(resource.Properties.GetValueOrDefault("lowerLayerDisagreement"), "false"));
                lines.Add($"| `{sqlPath}` | `{adapter}` | `{ownership}` | `{module}` | `{migSet}` | `{intent}` | `{cfg}` | `{dep}` | `{resolved}` | `{disagreement}` | `{resource.EvidenceTier}` |");
            }
            if (sqlResources.Length > 50)
                lines.Add($"- Omitted `{sqlResources.Length - 50}` additional standalone SQL resource rows; full evidence remains in `facts.ndjson` and `index.sqlite`.");
        }
    }

    private static void AddSqlRunbookPacketSummary(List<string> lines, ScanResult result, SqlRunbookPacket? suppliedPacket)
    {
        var packet = suppliedPacket ?? SqlRunbookPacketBuilder.Build(result);
        if (packet.StepGroups.Count == 0 && packet.Milestones.Count == 0 && packet.Gaps.Count == 0)
        {
            return;
        }

        lines.Add("");
        lines.Add("## SQL Operator Runbook Packet");
        lines.Add("");
        lines.Add("Standalone safe artifacts: `sql-runbook.md` and `sql-runbook.json`. They are static handoff evidence, not executable SQL, runtime proof, safety certification, approval, or a substitute for DBA/operator judgment.");
        lines.Add("");
        lines.Add($"- Coverage: `{packet.Coverage.Status}`");
        lines.Add($"- Ordered context groups: `{packet.StepGroups.Count}`");
        lines.Add($"- Intended/validation milestones: `{packet.Milestones.Count}`");
        lines.Add($"- Prerequisite rows: `{packet.Prerequisites.Count}`");
        lines.Add($"- Protected steps: `{packet.ProtectedSteps.Count}`");
        lines.Add($"- Static gaps: `{packet.Gaps.Count(gap => gap.Category != "observed-validation")}`");
        lines.Add($"- Observed-validation gaps: `{packet.Gaps.Count(gap => gap.Category == "observed-validation")}`");
        lines.Add($"- Packet rule: `{RuleIds.DatabaseSqlOperatorRunbookPacket}`");
    }

    private static string ContextDisplay(CodeFact fact)
    {
        return string.Join('/',
            fact.Properties.GetValueOrDefault("engineFamily") ?? "unknown",
            fact.Properties.GetValueOrDefault("serverRole") ?? "unknown",
            fact.Properties.GetValueOrDefault("databaseRole") ?? "unknown",
            fact.Properties.GetValueOrDefault("schemaRole") ?? "unspecified");
    }

    private static string TransitionDisplay(CodeFact fact)
    {
        return ContextDisplay(fact) + "/" + (fact.Properties.GetValueOrDefault("executionMode") ?? "unknown");
    }

    private static int ParseOrdinal(string? value)
    {
        return int.TryParse(value, out var ordinal) ? ordinal : int.MaxValue;
    }

    private sealed class SqlContextGroupComparer : IEqualityComparer<(string FilePath, string Ordinal)>
    {
        public bool Equals((string FilePath, string Ordinal) x, (string FilePath, string Ordinal) y)
        {
            return string.Equals(x.FilePath, y.FilePath, StringComparison.Ordinal)
                && string.Equals(x.Ordinal, y.Ordinal, StringComparison.Ordinal);
        }

        public int GetHashCode((string FilePath, string Ordinal) obj)
        {
            return HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(obj.FilePath),
                StringComparer.Ordinal.GetHashCode(obj.Ordinal));
        }
    }

    private static void AddBuildEnvironmentDiagnostics(List<string> lines, ScanResult result)
    {
        var diagnostics = result.Facts
            .Where(fact => fact.FactType == FactTypes.BuildEnvironmentDiagnostic)
            .OrderBy(fact => fact.Properties.GetValueOrDefault("diagnosticKind"), StringComparer.Ordinal)
            .ThenBy(fact => fact.Properties.GetValueOrDefault("diagnosticCode"), StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        if (diagnostics.Length == 0)
        {
            return;
        }

        lines.Add("");
        lines.Add("## Build Environment Diagnostics");
        lines.Add("");
        if (result.Manifest.BuildStatus == "FailedOrPartial")
        {
            lines.Add("Build or project load coverage is reduced; syntax/config fallback analysis continued where possible.");
            lines.Add("");
        }

        lines.Add("| Code | Tier | Rule | Evidence | Guidance | Limitation |");
        lines.Add("| --- | --- | --- | --- | --- | --- |");
        foreach (var fact in diagnostics.Take(100))
        {
            var code = DisplayCodeValue(fact.Properties.GetValueOrDefault("diagnosticCode") ?? fact.ContractElement ?? "unknown");
            var evidence = CombinedReportHelpers.SafePath(fact.Evidence.FilePath) + $":{fact.Evidence.StartLine}";
            var guidance = DisplayTableValue(fact.Properties.GetValueOrDefault("guidance") ?? fact.Properties.GetValueOrDefault("guidanceCode") ?? "Review the diagnostic evidence.");
            var limitation = DisplayTableValue(fact.Properties.GetValueOrDefault("limitation") ?? "Static diagnostic evidence only.");
            lines.Add($"| `{code}` | `{fact.EvidenceTier}` | `{fact.RuleId}` | `{evidence}` | {guidance} | {limitation} |");
        }
    }

    private static void AddAnalyzerCapabilityDiagnostics(List<string> lines, ScanResult result)
    {
        var diagnostics = result.Facts
            .Where(fact => fact.FactType == FactTypes.AnalyzerCapabilityDiagnostic)
            .OrderBy(fact => fact.Properties.GetValueOrDefault("sourceScope"), StringComparer.Ordinal)
            .ThenBy(fact => fact.Properties.GetValueOrDefault("capabilityCode"), StringComparer.Ordinal)
            .ThenBy(fact => fact.Properties.GetValueOrDefault("capabilityState"), StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.RuleId, StringComparer.Ordinal)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        if (diagnostics.Length == 0 || diagnostics.All(IsQuietCapabilityDiagnostic))
        {
            return;
        }

        lines.Add("");
        lines.Add("## Analyzer Capability Diagnostics");
        lines.Add("");
        lines.Add("Capability diagnostics summarize analyzer coverage and legacy toolchain signals. They do not prove absence, impact, no-impact, runtime behavior, or local tool installation.");
        lines.Add("");
        lines.Add("| Capability | State | Coverage | Tier | Rule | Scope | Support | Guidance | Limitation |");
        lines.Add("| --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var fact in diagnostics.Take(100))
        {
            var code = DisplayCodeValue(fact.Properties.GetValueOrDefault("capabilityCode") ?? fact.ContractElement ?? "unknown");
            var state = DisplayCodeValue(fact.Properties.GetValueOrDefault("capabilityState") ?? "unknown");
            var coverage = DisplayCodeValue(fact.Properties.GetValueOrDefault("coverageEffect") ?? "unknown-gap");
            var scope = DisplayCodeValue(fact.Properties.GetValueOrDefault("sourceScope") ?? "workspace");
            var support = DisplayCodeValue(fact.Properties.GetValueOrDefault("supportingFactCount") ?? "0");
            var guidance = DisplayTableValue(fact.Properties.GetValueOrDefault("guidance") ?? fact.Properties.GetValueOrDefault("guidanceCode") ?? "Review capability evidence.");
            var limitation = DisplayTableValue(fact.Properties.GetValueOrDefault("limitation") ?? "Coverage context only.");
            lines.Add($"| `{code}` | `{state}` | `{coverage}` | `{fact.EvidenceTier}` | `{fact.RuleId}` | `{scope}` | `{support}` | {guidance} | {limitation} |");
        }
    }

    private static bool IsQuietCapabilityDiagnostic(CodeFact fact)
    {
        var state = fact.Properties.GetValueOrDefault("capabilityState");
        var effect = fact.Properties.GetValueOrDefault("coverageEffect");
        return state == "available" && (effect is "full-semantic" or "informational");
    }

    private static string DisplayFactName(CodeFact fact)
    {
        return fact.ContractElement ?? fact.TargetSymbol ?? fact.Properties.GetValueOrDefault("keyPath") ?? "unknown";
    }

    private static string DisplaySource(CodeFact fact)
    {
        return string.IsNullOrWhiteSpace(fact.SourceSymbol) ? "unknown" : fact.SourceSymbol;
    }

    private static string DisplayFields(CodeFact fact)
    {
        var fields = new[]
            {
                fact.Properties.GetValueOrDefault("filterFields"),
                fact.Properties.GetValueOrDefault("sortFields"),
                fact.Properties.GetValueOrDefault("selectFields"),
                fact.Properties.GetValueOrDefault("includeFields"),
                fact.Properties.GetValueOrDefault("mutationFields")
            }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal);

        var joined = string.Join(";", fields);
        return string.IsNullOrWhiteSpace(joined) ? "none" : joined;
    }

    private static string FormatQueryPattern(CodeFact fact)
    {
        return IsSqlShapeQueryPattern(fact)
            ? FormatSqlShapeQueryPattern(fact)
            : FormatQueryBuilderPattern(fact);
    }

    private static string FormatWebFormsEventFact(CodeFact fact)
    {
        return fact.FactType switch
        {
            FactTypes.WebFormsEventBindingDeclared => $"- event `{fact.Properties.GetValueOrDefault("eventName") ?? "unknown"}` on `{fact.Properties.GetValueOrDefault("controlId") ?? "unknown"}` -> `{fact.Properties.GetValueOrDefault("handlerName") ?? DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            FactTypes.WebFormsHandlerResolved => $"- handler `{fact.Properties.GetValueOrDefault("handlerName") ?? DisplayFactName(fact)}` resolved as `{fact.Properties.GetValueOrDefault("resolutionKind") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            FactTypes.WebFormsDesignerControlDeclared => $"- designer field `{fact.Properties.GetValueOrDefault("fieldName") ?? DisplayFactName(fact)}` type `{fact.Properties.GetValueOrDefault("controlType") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            FactTypes.WebFormsControlDeclared => $"- control `{fact.Properties.GetValueOrDefault("controlId") ?? DisplayFactName(fact)}` type `{fact.Properties.GetValueOrDefault("controlType") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            FactTypes.WebFormsUserControlRegistered => $"- user-control registration `{fact.Properties.GetValueOrDefault("tagPrefix") ?? "unknown"}:{fact.Properties.GetValueOrDefault("tagName") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            FactTypes.WebFormsCompositionDeclared => $"- composition `{fact.Properties.GetValueOrDefault("relationshipKind") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            FactTypes.WebFormsLifecycleBranchCandidate => $"- lifecycle context `{fact.Properties.GetValueOrDefault("branchContext") ?? "unknown"}` in `{fact.Properties.GetValueOrDefault("lifecycleMethod") ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            FactTypes.WebFormsClientScriptRegistrationCandidate => $"- client-script registration `{fact.Properties.GetValueOrDefault("registrationMethod") ?? "unknown"}` with hashed payload ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            FactTypes.WebFormsPostBackTargetCandidate => $"- postback target candidate `{fact.Properties.GetValueOrDefault("targetResolution") ?? "unresolved"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            FactTypes.WebFormsDataBindingCandidate => $"- data-binding candidate `{fact.Properties.GetValueOrDefault("bindingKind") ?? fact.ContractElement ?? "unknown"}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`",
            _ => $"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`"
        };
    }

    private static string FormatWinFormsFact(CodeFact fact)
    {
        var path = CombinedReportHelpers.SafePath(fact.Evidence.FilePath);
        return fact.FactType switch
        {
            FactTypes.WinFormsSurfaceDeclared => $"- surface `{DisplayCodeValue(fact.Properties.GetValueOrDefault("typeName") ?? DisplayFactName(fact))}` kind `{DisplayCodeValue(fact.Properties.GetValueOrDefault("surfaceKind") ?? "unknown")}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`",
            FactTypes.WinFormsControlDeclared => $"- control `{DisplayCodeValue(fact.Properties.GetValueOrDefault("controlId") ?? DisplayFactName(fact))}` kind `{DisplayCodeValue(fact.Properties.GetValueOrDefault("controlKind") ?? "unknown")}` type `{DisplayCodeValue(fact.Properties.GetValueOrDefault("controlType") ?? "unknown")}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`",
            FactTypes.WinFormsEventBindingDeclared => $"- event `{DisplayCodeValue(fact.Properties.GetValueOrDefault("eventName") ?? "unknown")}` on `{DisplayCodeValue(fact.Properties.GetValueOrDefault("controlId") ?? "unknown")}` -> `{DisplayCodeValue(fact.Properties.GetValueOrDefault("handlerName") ?? DisplayFactName(fact))}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`",
            FactTypes.WinFormsHandlerResolved => $"- handler `{DisplayCodeValue(fact.Properties.GetValueOrDefault("handlerName") ?? DisplayFactName(fact))}` resolved as `{DisplayCodeValue(fact.Properties.GetValueOrDefault("resolutionKind") ?? "unknown")}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`",
            FactTypes.WinFormsNavigationEdgeDeclared => $"- navigation `{DisplayCodeValue(fact.Properties.GetValueOrDefault("navigationKind") ?? DisplayFactName(fact))}` to `{DisplayCodeValue(fact.Properties.GetValueOrDefault("targetFormTypeName") ?? DisplayFactName(fact))}` as `{DisplayCodeValue(fact.Properties.GetValueOrDefault("navigationClassification") ?? "UnknownAnalysisGap")}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`",
            FactTypes.WinFormsCallbackBoundaryDeclared => $"- callback `{DisplayCodeValue(fact.Properties.GetValueOrDefault("boundaryClassification") ?? DisplayFactName(fact))}` event `{DisplayCodeValue(fact.Properties.GetValueOrDefault("eventName") ?? fact.Properties.GetValueOrDefault("callbackKind") ?? "unknown")}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`",
            FactTypes.WinFormsResourceMetadataDeclared => $"- resource metadata `{DisplayCodeValue(fact.Properties.GetValueOrDefault("resourceKind") ?? "unknown")}` keys `{DisplayCodeValue(fact.Properties.GetValueOrDefault("resourceKeyHashes") ?? string.Empty)}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`",
            _ => $"- `{fact.FactType}` `{DisplayFactName(fact)}` ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`"
        };
    }

    private static string FormatLegacyRemotingFact(CodeFact fact)
    {
        var name = fact.Properties.GetValueOrDefault("targetTypeName")
            ?? fact.Properties.GetValueOrDefault("typeName")
            ?? fact.Properties.GetValueOrDefault("channelTypeName")
            ?? fact.Properties.GetValueOrDefault("apiName")
            ?? DisplayFactName(fact);
        var classification = fact.Properties.GetValueOrDefault("registrationKind")
            ?? fact.Properties.GetValueOrDefault("configKind")
            ?? fact.Properties.GetValueOrDefault("apiKind")
            ?? fact.FactType;
        return $"- `{fact.FactType}` `{name}` as static `{classification}` evidence ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`";
    }

    private static string FormatLegacyAsmxFact(CodeFact fact)
    {
        var name = fact.Properties.GetValueOrDefault("serviceClassName")
            ?? fact.Properties.GetValueOrDefault("operationName")
            ?? fact.Properties.GetValueOrDefault("clientName")
            ?? fact.Properties.GetValueOrDefault("metadataFileName")
            ?? fact.Properties.GetValueOrDefault("configKey")
            ?? DisplayFactName(fact);
        var classification = fact.Properties.GetValueOrDefault("mappingKind")
            ?? fact.Properties.GetValueOrDefault("metadataKind")
            ?? fact.Properties.GetValueOrDefault("configKind")
            ?? fact.Properties.GetValueOrDefault("sourceKind")
            ?? fact.FactType;
        return $"- `{fact.FactType}` `{name}` as static ASMX/SOAP `{classification}` evidence ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{fact.Evidence.FilePath}:{fact.Evidence.StartLine}`";
    }

    private static string FormatLegacyAspNetFact(CodeFact fact)
    {
        var name = FirstPresentValue(
            fact.Properties.GetValueOrDefault("routeName"),
            HashLabel(fact, "routeNameHash", "route-name"),
            fact.Properties.GetValueOrDefault("targetPath"),
            HashLabel(fact, "targetPathHash", "navigation-target"),
            fact.Properties.GetValueOrDefault("mappedPagePath"),
            HashLabel(fact, "routePatternHash", "route-pattern"),
            fact.Properties.GetValueOrDefault("handlerTypeName"),
            fact.Properties.GetValueOrDefault("typeName"),
            fact.Properties.GetValueOrDefault("methodName"),
            fact.Properties.GetValueOrDefault("sectionKind"),
            fact.Properties.GetValueOrDefault("identityKind"),
            DisplayFactName(fact));
        var role = FirstPresentValue(
            fact.Properties.GetValueOrDefault("surfaceKind"),
            fact.Properties.GetValueOrDefault("routeShape"),
            fact.Properties.GetValueOrDefault("sectionKind"),
            fact.Properties.GetValueOrDefault("handlerKind"),
            fact.Properties.GetValueOrDefault("identityKind"),
            fact.Properties.GetValueOrDefault("referenceKind"),
            fact.Properties.GetValueOrDefault("edgeKind"),
            fact.FactType);
        var path = CombinedReportHelpers.SafePath(fact.Evidence.FilePath);
        return $"- `{fact.FactType}` `{DisplayCodeValue(name)}` as static ASP.NET `{DisplayCodeValue(role)}` evidence ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`";
    }

    private static string FormatLegacyBatchDataMovementFact(CodeFact fact)
    {
        var surface = DisplayCodeValue(fact.Properties.GetValueOrDefault("surfaceKind") ?? "unknown");
        var mechanism = DisplayCodeValue(fact.Properties.GetValueOrDefault("mechanism") ?? "unknown");
        var operation = DisplayCodeValue(fact.Properties.GetValueOrDefault("operationKind") ?? "unknown");
        var path = CombinedReportHelpers.SafePath(fact.Evidence.FilePath);
        return $"- `{surface}` via `{mechanism}` / `{operation}` as static batch/data-movement evidence ({fact.EvidenceTier}, rule `{fact.RuleId}`) at `{path}:{fact.Evidence.StartLine}`";
    }

    private static string FormatLegacyDataMetadataFact(CodeFact fact)
    {
        var metadataKind = DisplayCodeValue(fact.Properties.GetValueOrDefault("metadataKind") ?? "unknown");
        var label = FirstPresentValue(
            fact.Properties.GetValueOrDefault("entityName"),
            fact.Properties.GetValueOrDefault("storageObjectName"),
            fact.Properties.GetValueOrDefault("columnName"),
            fact.Properties.GetValueOrDefault("connectionName"),
            fact.Properties.GetValueOrDefault("typeName"),
            fact.Properties.GetValueOrDefault("targetName"),
            HashLabel(fact, "entityNameHash", "entity"),
            HashLabel(fact, "storageObjectHash", "storage"),
            HashLabel(fact, "columnHash", "column"),
            HashLabel(fact, "connectionNameHash", "connection"),
            HashLabel(fact, "typeNameHash", "type"),
            fact.ContractElement,
            IsLegacyHashToken(fact.TargetSymbol) ? fact.TargetSymbol : null,
            "hash-only");
        var role = FirstPresentValue(
            fact.Properties.GetValueOrDefault("entityKind"),
            fact.Properties.GetValueOrDefault("storageObjectKind"),
            fact.Properties.GetValueOrDefault("columnKind"),
            fact.Properties.GetValueOrDefault("mappingKind"),
            fact.Properties.GetValueOrDefault("configKind"),
            fact.Properties.GetValueOrDefault("linkKind"),
            fact.Properties.GetValueOrDefault("inventoryKind"),
            fact.FactType);
        var path = CombinedReportHelpers.SafePath(fact.Evidence.FilePath);
        return $"- `{fact.FactType}` `{DisplayCodeValue(metadataKind)}` `{DisplayLegacyDataLabel(label)}` role `{DisplayCodeValue(role)}` rule `{fact.RuleId}` ({fact.EvidenceTier}) at `{path}:{fact.Evidence.StartLine}`";
    }

    private static bool IsSqlShapeQueryPattern(CodeFact fact)
    {
        return fact.Properties.TryGetValue("sqlSourceKind", out var value) && !string.IsNullOrWhiteSpace(value);
    }

    private static string FirstPresentValue(params string?[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
    }

    private static string? HashLabel(CodeFact fact, string key, string prefix)
    {
        return fact.Properties.TryGetValue(key, out var value) && IsHexHash(value)
            ? $"{prefix}-hash:{value}"
            : null;
    }

    private static string DisplayLegacyDataLabel(string value)
    {
        return IsLegacyHashToken(value)
            ? DisplayCodeValue(value)
            : DisplayIdentifierValue(value, IdentifierKind.Column, "hash-only");
    }

    private static bool IsLegacyHashToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var index = value.IndexOf("-hash:", StringComparison.Ordinal);
        return index > 0 && IsHexHash(value[(index + "-hash:".Length)..]);
    }

    private static bool IsHexHash(string value)
    {
        return value.Length is >= 8 and <= 64
            && value.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    private static string FormatSqlShapeQueryPattern(CodeFact fact)
    {
        var operation = DisplayCodeValue(fact.Properties.GetValueOrDefault("operationName") ?? "unknown");
        var table = DisplayIdentifierValue(
            FirstPresent(fact.Properties.GetValueOrDefault("tableName"), fact.Properties.GetValueOrDefault("tableNames")),
            IdentifierKind.Table,
            "unknown");
        var columns = DisplayIdentifierValue(
            FirstPresent(fact.Properties.GetValueOrDefault("columnNames"), fact.Properties.GetValueOrDefault("fieldNames")),
            IdentifierKind.Column,
            "none");
        var sourceKind = DisplayCodeValue(fact.Properties.GetValueOrDefault("sqlSourceKind") ?? "unknown");
        var shapeHash = DisplayCodeValue(fact.Properties.GetValueOrDefault("queryShapeHash") ?? "n/a");
        var path = CombinedReportHelpers.SafePath(fact.Evidence.FilePath);

        return $"- SQL shape `{operation}` table `{table}` columns `{columns}` source `{sourceKind}` shape `{shapeHash}` rule `{fact.RuleId}` ({fact.EvidenceTier}) at `{path}:{fact.Evidence.StartLine}`";
    }

    private static string FormatQueryBuilderPattern(CodeFact fact)
    {
        var operation = DisplayCodeValue(fact.Properties.GetValueOrDefault("operationName") ?? DisplayFactName(fact));
        var patternHash = fact.Properties.GetValueOrDefault("patternHash");
        var hashPart = string.IsNullOrWhiteSpace(patternHash) ? string.Empty : $" pattern `{DisplayCodeValue(patternHash)}`";
        var path = CombinedReportHelpers.SafePath(fact.Evidence.FilePath);
        return $"- Query builder `{operation}` fields `{DisplayFields(fact)}`{hashPart} rule `{fact.RuleId}` ({fact.EvidenceTier}) at `{path}:{fact.Evidence.StartLine}`";
    }

    private static string DisplayIdentifierValue(string? rawValue, IdentifierKind kind, string missingValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return missingValue;
        }

        var allParts = rawValue
            .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(value => DisplayIdentifier(value, kind))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (allParts.Length == 0)
        {
            return missingValue;
        }

        if (allParts.Length <= 20)
        {
            return string.Join(";", allParts);
        }

        return string.Join(";", allParts.Take(20)) + $";... and {allParts.Length - 20} more";
    }

    private static string DisplayIdentifier(string value, IdentifierKind kind)
    {
        var trimmed = value.Trim();
        if (IsSafeIdentifier(trimmed, kind))
        {
            return trimmed;
        }

        return $"unsafe-identifier-hash:{CombinedReportHelpers.Hash(trimmed, 32)}";
    }

    private static bool IsSafeIdentifier(string value, IdentifierKind kind)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdentifierLength(kind))
        {
            return false;
        }

        if (value.Contains("://", StringComparison.Ordinal)
            || value.Contains("--", StringComparison.Ordinal)
            || value.Contains("/*", StringComparison.Ordinal)
            || value.Contains("*/", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var ch in value)
        {
            var allowed = char.IsLetterOrDigit(ch)
                || ch is '_' or '.' or '-'
                || (kind == IdentifierKind.Table && ch == ' ');

            if (!allowed)
            {
                return false;
            }
        }

        var tokens = value
            .Split([' ', '.', '-'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return !tokens.Any(token => SqlKeywords.Contains(token));
    }

    private static int MaxIdentifierLength(IdentifierKind kind)
    {
        return kind == IdentifierKind.Table ? 100 : 80;
    }

    private static string DisplayCodeValue(string value)
    {
        return value.Replace('`', '\'').ReplaceLineEndings(" ");
    }

    private static string DisplayTableValue(string value)
    {
        return DisplayCodeValue(value).Replace("|", "/");
    }

    private static string? FirstPresent(string? first, string? second)
    {
        return string.IsNullOrWhiteSpace(first) ? second : first;
    }

    private enum IdentifierKind
    {
        Table,
        Column
    }

    private static readonly HashSet<string> SqlKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "select",
        "from",
        "insert",
        "into",
        "values",
        "update",
        "set",
        "delete",
        "where",
        "join",
        "having",
        "group",
        "order",
        "by",
        "union",
        "create",
        "alter",
        "drop",
        "truncate",
        "merge",
        "exec"
    };
}
