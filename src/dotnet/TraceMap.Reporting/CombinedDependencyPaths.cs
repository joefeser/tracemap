using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using TraceMap.Core;

namespace TraceMap.Reporting;

public sealed record CombinedDependencyPathOptions(
    string IndexPath,
    string OutputPath,
    string Format = "markdown",
    string? FromEndpoint = null,
    string? FromSymbol = null,
    string? FromSource = null,
    string? FromWebFormsEvent = null,
    string? ToSurface = null,
    string? SurfaceName = null,
    string? SourcePair = null,
    string? Classification = null,
    string? View = null,
    bool IncludeLegacyRoots = false,
    int MaxDepth = 8,
    int MaxPaths = 100,
    int MaxFrontier = 10000,
    string? MessageDirection = null)
{
    // Packet callers select their own roots; ordinary paths consumers retain
    // the historical selector ceiling and selection behavior.
    internal int StartingNodeLimit { get; init; } = 250;
    internal IReadOnlySet<string>? StartingFactIds { get; init; }
    public bool ExactFromSymbol { get; init; }
    public bool CompiledOnly { get; init; }
    [JsonIgnore]
    public Action<RetainedMethodGraph>? MethodGraphObserver { get; init; }
    [JsonIgnore]
    public Action<RetainedMethodGraph>? ZeroPathGraphObserver { get; init; }
    internal IReadOnlyList<CombinedPathSymbolRoot>? SymbolRoots { get; init; }
    // Deterministic work bound, including nonterminal/cyclic exploration.
    public int MaxTraversalWork { get; init; } = 100_000;
    // Web Forms packet composition inventories one shortest witness per
    // distinct supported terminal before enumerating depth-bounded details.
    internal bool InventoryDistinctTerminals { get; init; }
}

public sealed record CombinedDependencyPathResult(
    CombinedDependencyPathReport Report,
    string? MarkdownPath,
    string? JsonPath);

public sealed record CombinedDependencyPathReport(
    string Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? SchemaVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? View,
    string ReportCoverage,
    IReadOnlyList<string> CoverageWarnings,
    CombinedPathQuery Query,
    IReadOnlyList<CombinedReportSource> Sources,
    CombinedPathSummary Summary,
    IReadOnlyList<CombinedPath> Paths,
    IReadOnlyList<CombinedPathGap> Gaps,
    CombinedPathInventory Inventory,
    IReadOnlyList<string> Limitations)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CombinedPathRootTraversal? RootTraversal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WebFormsEntryInventory? WebFormsEntries { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CompiledAttachmentIndexLink>? CompiledAttachmentLinks { get; init; }
}

public sealed record CombinedPathRootTraversal(
    int ReachedNodeCount,
    int TraversedEdgeCount,
    IReadOnlyList<string> TraversedEdgeKinds,
    IReadOnlyList<string> LeafNodeKinds,
    bool DiagnosticShapesTruncated)
{
    public int TerminalCallerCount { get; init; }
    public int ReachableTerminalCallerCount { get; init; }
    public int ReachableUnresolvedIlCallCount { get; init; }
    public int ReachableFillMemberRefCount { get; init; }
    public int ReachableUnrecognizedFillMemberRefCount { get; init; }
    public IReadOnlyDictionary<string, int> ReachableUnresolvedIlCallsByReason { get; init; }
        = new Dictionary<string, int>(StringComparer.Ordinal);
}

public sealed record CombinedPathQuery(
    string? FromEndpoint,
    string? FromSymbol,
    string? FromSource,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? FromWebFormsEvent,
    string? ToSurface,
    string? SurfaceName,
    string? SourcePair,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Classification,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    bool IncludeLegacyRoots,
    int MaxDepth,
    int MaxPaths,
    int MaxFrontier,
    string Algorithm,
    string AlgorithmVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? MessageDirection,
    int MaxTraversalWork = 100_000,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ExactFromSymbol = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CombinedPathSymbolRoot>? SymbolRoots { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TraversalScope { get; init; }
}

public sealed record CombinedPathSummary(
    int SourceCount,
    int GraphNodeCount,
    int GraphEdgeCount,
    int PathCount,
    int GapCount,
    int SelectorCandidateCount,
    bool Truncated)
{
    // Search's actual counter, shared by all roots in this one query. Null in
    // historical reports means unrecorded, not zero. Graph admission is separate.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TraversalWorkUnits { get; init; }
}

public sealed record CombinedPath(
    string PathId,
    string Classification,
    string Confidence,
    int Length,
    string StartNodeId,
    string EndNodeId,
    IReadOnlyList<CombinedPathNode> Nodes,
    IReadOnlyList<CombinedPathEdge> Edges,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> SupportingEdgeIds,
    IReadOnlyList<CombinedPathNote> Notes);

public sealed record CombinedPathNode(
    string NodeId,
    string NodeKind,
    string DisplayName,
    string SourceIndexId,
    string SourceLabel,
    string? ScanId,
    string? CommitSha,
    string? SymbolId,
    string? CombinedFactId,
    string? RuleId,
    string? EvidenceTier,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    string? SurfaceKind,
    string? SurfaceName,
    string? HttpMethod,
    string? NormalizedPathKey,
    string? OperationName,
    string? TableName,
    string? ColumnNames,
    string? SourceKind,
    string? ShapeHash,
    string? TextHash,
    string? TextLength,
    string? PackageName,
    string? ConfigKey,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? OperationDirection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? SurfaceSubtype = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? Limitations = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    CompiledCommandConfigurationCandidate? CommandBinding = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    OutboundHttpCallEvidence? HttpCallEvidence = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DatabaseCallEvidence? DatabaseCallEvidence { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompiledDatabaseApiEvidence? CompiledDatabaseApiEvidence { get; init; }
}

public sealed record CompiledCommandOperandOrigin(string Kind, string Identity);
public sealed record CompiledCommandConfigurationCandidate(
    string Schema, string CombinedFactId, string IlBodyFactId, string IlCallFactId,
    IReadOnlyList<string> ConfigurationCallFactIds,
    CompiledCommandOperandOrigin CommandReceiverOrigin,
    CompiledCommandOperandOrigin EndpointReceiverOrigin,
    CompiledCommandOperandOrigin CommandTextOrigin,
    CompiledCommandOperandOrigin CommandTypeOrigin,
    string GeneratorSha256, string BoundedInputSha256)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ContainingMethodFactId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompiledCommandPathValueBinding? CommandTextFromPath { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompiledCommandPathValueBinding? CommandTypeFromPath { get; init; }
}

public sealed record CompiledCommandValueStep(string CallFactId, string OperandFactId,
    string CallerBodyFactId, string CallerMethodFactId, string TargetMethodFactId,
    int TargetArgumentSlot, string Opcode, string GeneratorSha256, string BoundedInputSha256);
public sealed record CompiledCommandPathValueBinding(string Schema, string RuleId, string EvidenceTier,
    string State, CompiledCommandOperandOrigin Origin, string OriginBodyFactId,
    IReadOnlyList<CompiledCommandValueStep> Steps, IReadOnlyList<string> Gaps,
    string GeneratorSha256, string BoundedInputSha256, string ArtifactVisibility = "local-only")
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompiledStringComposition? Composition { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CompiledCommandPathValueBinding>? Alternatives { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginMethodIdentity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Limitations { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CompiledOperandCheckFailure>? OperandCheckFailures { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CompiledCommandReturnStep>? ReturnSteps { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompiledSymbolicMethodInput? SymbolicInput { get; init; }
}

public sealed record CompiledSymbolicMethodInput(string MethodFactId, string MethodIdentity,
    string ProducerCallFactId, string BodyFactId, string ReturnFactId,
    IReadOnlyList<string> ValueGaps);

public sealed record CompiledOperandCheckFailure(string RuleId, string EvidenceTier,
    string EdgeId, string CallFactId, string OperandFactId, string BodyFactId,
    IReadOnlyList<string> FailedChecks)
{
    public string OperandState { get; init; } = "unavailable";
    public int? ExceptionRegionCount { get; init; }
}

public sealed record CompiledStringComposition(string RuleId, string EvidenceTier, string Operation,
    string ProducerCallFactId, string OperandFactId, string BodyFactId,
    IReadOnlyList<CompiledCommandOperandOrigin> Operands)
{
    public IReadOnlyList<CompiledCommandPathValueBinding> OperandBindings { get; init; } = [];
}

public sealed record CompiledCommandReturnStep(string ProducerCallFactId, string CalleeBodyFactId,
    string ReturnFactId, string GeneratorSha256, string BoundedInputSha256);

public sealed record CombinedPathEdge(
    string EdgeId,
    string EdgeKind,
    string FromNodeId,
    string ToNodeId,
    string Classification,
    string RuleId,
    string EvidenceTier,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> SupportingCombinedEdgeIds,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? RegistrationContext = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? SupportingRegistrationFactIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? CandidateCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? OmittedCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? CandidateLimit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? CandidateCapReason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? CandidateState = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? CandidateBridgeKind = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? SupportingRelationshipIds = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CompiledAttachmentLinkSha256 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Limitations { get; init; }
}

public sealed record CombinedPathNote(string Code, string Message);

// A sampled traversal prefix, never a terminal path or runtime claim.
public sealed record CombinedCutoffWitness(IReadOnlyList<CombinedPathNode> Nodes,
    IReadOnlyList<CombinedPathEdge> Edges, bool PrefixTruncated, bool LastEdgeNotTraversed);

public sealed record CombinedPathGap(
    string GapId,
    string GapKind,
    string Classification,
    string Message,
    string? SourceIndexId,
    string? SourceLabel,
    string? NodeId,
    string? CombinedFactId,
    string? RuleId,
    string? EvidenceTier,
    string? FilePath,
    int? StartLine,
    string? Reason,
    string? CommitSha = null,
    string? ExtractorVersion = null,
    string? EvidenceScope = null,
    int? EndLine = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? CandidateCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? CandidateLimit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? SupportingFactIds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? GroupedEvidenceCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? SupportingFactLimit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? CallEvidenceCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? RelationshipEvidenceCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? RegistrationEvidenceCount = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CombinedCutoffWitness? CutoffWitness { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CutoffCause { get; init; }
    // Path-local evaluation depth, not a node's shortest/discovery depth.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CutoffTraversalDepth { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CutoffMaxDepth { get; init; }
    [JsonIgnore]
    public IReadOnlyList<string> EffectiveSupportingFactIds => SupportingFactIds is { Count: > 0 }
        ? SupportingFactIds
        : CombinedFactId is null ? [] : [CombinedFactId];
}

public sealed record CombinedPathInventory(
    IReadOnlyDictionary<string, int> NodesByKind,
    IReadOnlyDictionary<string, int> EdgesByKind,
    IReadOnlyDictionary<string, int> NodesBySource,
    IReadOnlyDictionary<string, int> SurfacesByKind,
    IReadOnlyDictionary<string, int> GapsByKind,
    IReadOnlyList<CombinedPathNode> EvidenceNodes,
    IReadOnlyList<CombinedPathEdge> EvidenceEdges);

internal sealed record CombinedPathGraphInventory(
    IReadOnlyList<CombinedReportSource> Sources,
    IReadOnlyList<string> CoverageWarnings,
    IReadOnlyList<CombinedPathNode> Nodes,
    IReadOnlyList<CombinedPathEdge> Edges,
    IReadOnlyList<CombinedPathGap> Gaps);

public static class CombinedDependencyPathClassifications
{
    public const string StrongStaticPath = nameof(StrongStaticPath);
    public const string ProbableStaticPath = nameof(ProbableStaticPath);
    public const string NeedsReviewPath = nameof(NeedsReviewPath);
    public const string NeedsReviewStaticPath = nameof(NeedsReviewStaticPath);
    public const string ReducedCoverage = nameof(ReducedCoverage);
    public const string AnalysisGap = nameof(AnalysisGap);
    public const string NoBackendEvidence = nameof(NoBackendEvidence);
    public const string UnknownAnalysisGap = nameof(UnknownAnalysisGap);
    public const string NoPathFound = nameof(NoPathFound);
    public const string SelectorNoMatch = nameof(SelectorNoMatch);
    public const string ClassificationFilterNoMatch = nameof(ClassificationFilterNoMatch);
}

public static class LegacyFlowReportConstants
{
    public const string SchemaVersion = "legacy-flow.v1";
    public const string View = "legacy-flows";
}

public static class CombinedValueOriginClassifications
{
    public const string StrongStaticValuePath = nameof(StrongStaticValuePath);
    public const string ProbableStaticValuePath = nameof(ProbableStaticValuePath);
    public const string NeedsReviewValuePath = nameof(NeedsReviewValuePath);
    public const string UnknownAnalysisGap = nameof(UnknownAnalysisGap);
    public const string NoValuePathEvidence = nameof(NoValuePathEvidence);
}

public static partial class CombinedDependencyPathReporter
{
    private const int MaxTraversalDiagnosticShapes = 32;
    private const string Version = "1.0";
    private const string Algorithm = "bounded-bfs";
    private const string AlgorithmVersion = "1.11";
    private const int MarkdownPathLimit = 100;
    private const int MarkdownInventoryLimit = 200;
    private const string EndpointMatchRuleId = "combined.paths.endpoint-match.v1";
    private const string FactAttachedRuleId = "combined.paths.fact-attached-to-symbol.v1";
    private const string SurfaceEvidenceRuleId = "combined.paths.surface-evidence.v1";
    private const string QueryGapRuleId = "combined.paths.query-gap.v1";
    private const string TruncationGapRuleId = "combined.paths.truncation-gap.v1";
    private const string SymbolReconciliationRuleId = "combined.paths.symbol-reconciliation.v1";
    private const string ProjectlessVisualBasicReceiverBridgeRuleId = "combined.paths.projectless-vb-receiver-bridge.v1";
    private const string ProjectlessVisualBasicConstructorBridgeRuleId = "combined.paths.projectless-vb-constructor-bridge.v1";

    private static readonly HashSet<string> EdgeKindTerms = new(StringComparer.Ordinal)
    {
        "calls",
        "creates",
        "inherits",
        "implements",
        "overrides",
        "argument-passed",
        "parameter-forward",
        "fact-attached-to-symbol",
        "surface-evidence",
        "symbol-reconciliation",
        "compiled-source-identity",
        "explicit-reference-member-candidate",
        "projectless-source-pdb-identity",
        "projectless-publish-method-candidate",
        "projectless-publish-member-candidate",
        "compiled-il-call",
        "compiled-il-callvirt-candidate",
        FrameworkVersionCandidateEdge,
        "projectless-vb-receiver-bridge",
        "projectless-vb-constructor-bridge",
        "interface-candidate",
        "override-candidate",
        "message-publish-consume"
    };

    private static readonly HashSet<string> LegacyTerminalSurfaceKinds = new(StringComparer.Ordinal)
    {
        "sql-query",
        "sql-persistence",
        "http-client",
        "wcf-operation",
        "remoting-endpoint",
        "remoting-registration",
        "remoting-channel",
        "remoting-object",
        "remoting-api",
        "legacy-data",
        "dependency-surface",
        "package-config",
        "asmx-service",
        "asmx-operation",
        "asmx-client",
        "asmx-config",
        "asmx-metadata"
    };

    public static async Task<CombinedDependencyPathResult> WriteAsync(CombinedDependencyPathOptions options, CancellationToken cancellationToken = default)
    {
        var report = await BuildReportAsync(options, cancellationToken);
        var format = NormalizeFormat(options.Format);
        var (markdownPath, jsonPath) = await WriteOutputsAsync(options.OutputPath, format, report, cancellationToken);
        return new CombinedDependencyPathResult(report, markdownPath, jsonPath);
    }

    public static async Task<CombinedDependencyPathReport> BuildReportAsync(CombinedDependencyPathOptions options, CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        var sourcePair = ParseSourcePair(options.SourcePair);
        var (read, graph) = await BuildGraphAsync(options.IndexPath, sourcePair, options.IncludeLegacyRoots || IsLegacyView(options.View), allowSingleIndex: true, cancellationToken);
        return BuildReport(options, read, graph, sourcePair);
    }

    internal static async Task<(CombinedDependencyPathReport Report, IReadOnlySet<string> ReachedNodeIds)> BuildReportWithTraversalScopeAsync(
        CombinedDependencyPathOptions options,
        string? startNodeKind,
        CancellationToken cancellationToken = default)
    {
        ValidateOptions(options);
        var sourcePair = ParseSourcePair(options.SourcePair);
        var (read, graph) = await BuildGraphAsync(
            options.IndexPath,
            sourcePair,
            options.IncludeLegacyRoots || IsLegacyView(options.View),
            allowSingleIndex: true,
            cancellationToken);
        var sourceFilter = string.IsNullOrWhiteSpace(options.FromSource) ? null : options.FromSource.Trim();
        var report = BuildReport(options, read, graph, sourcePair);
        var starts = ResolveStartNodes(options, graph, sourceFilter).Nodes
            .Where(node => startNodeKind is null || string.Equals(node.NodeKind, startNodeKind, StringComparison.Ordinal))
            .ToArray();
        var terminalNodes = ResolveTerminalNodes(options, graph, starts);
        if (starts.Length == 0 || terminalNodes.Count == 0)
        {
            return (report, starts.Select(node => node.NodeId).ToHashSet(StringComparer.Ordinal));
        }

        return (report, Search(graph, starts, terminalNodes, options.MaxDepth, options.MaxPaths, options.MaxFrontier, options.IncludeLegacyRoots || IsLegacyView(options.View), options.MaxTraversalWork, options.InventoryDistinctTerminals, options.CompiledOnly).ReachedNodeIds);
    }

    internal static async Task<CombinedPathGraphInventory> BuildGraphInventoryAsync(
        string indexPath,
        string? sourcePair = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(indexPath))
        {
            throw new ArgumentException("paths requires --index <index.sqlite|combined.sqlite>.");
        }

        var parsedSourcePair = ParseSourcePair(sourcePair);
        var (read, graph) = await BuildGraphAsync(indexPath, parsedSourcePair, includeLegacyRoots: false, allowSingleIndex: false, cancellationToken);
        return ToGraphInventory(read, graph);
    }

    internal static CombinedPathGraphInventory BuildGraphInventory(
        CombinedReadResult read,
        string? sourcePair = null)
    {
        ArgumentNullException.ThrowIfNull(read);
        var parsedSourcePair = ParseSourcePair(sourcePair);
        var endpointFindings = CombinedDependencyReporter.EnumerateEndpoints(read.Sources, read.Facts, expandAmbiguity: true);
        var surfaces = CombinedDependencyReporter.BuildSurfaces(read.Facts, read.Sources);
        return ToGraphInventory(read, BuildGraph(read, endpointFindings, surfaces, parsedSourcePair, includeLegacyRoots: false));
    }

    private static CombinedPathGraphInventory ToGraphInventory(CombinedReadResult read, EvidenceGraph graph)
    {
        return new CombinedPathGraphInventory(
            read.Sources.OrderBy(source => source.Label, StringComparer.Ordinal).ThenBy(source => source.SourceIndexId, StringComparer.Ordinal).ToArray(),
            read.CoverageWarnings.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            graph.Nodes.Values
                .Select(node => node.ToReportNode())
                .OrderBy(node => node.SourceLabel, StringComparer.Ordinal)
                .ThenBy(node => node.NodeKind, StringComparer.Ordinal)
                .ThenBy(node => node.DisplayName, StringComparer.Ordinal)
                .ThenBy(node => node.NodeId, StringComparer.Ordinal)
                .ToArray(),
            graph.Edges
                .Select(edge => edge.ToReportEdge())
                .ToArray(),
            graph.Gaps
                .GroupBy(gap => gap.GapId, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(gap => gap.GapKind, StringComparer.Ordinal)
                .ThenBy(gap => gap.SourceLabel, StringComparer.Ordinal)
                .ThenBy(gap => gap.FilePath, StringComparer.Ordinal)
                .ThenBy(gap => gap.StartLine ?? 0)
                .ThenBy(gap => gap.GapId, StringComparer.Ordinal)
                .ToArray());
    }

    private static async Task<(CombinedReadResult Read, EvidenceGraph Graph)> BuildGraphAsync(
        string indexPath,
        (string Client, string Server)? sourcePair,
        bool includeLegacyRoots,
        bool allowSingleIndex,
        CancellationToken cancellationToken,
        ReportInputBudget? budget = null,
        IndexedGraphStore? graphStorage = null)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = indexPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        if (budget is not null)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "pragma query_only=on; pragma temp_store=file; pragma cache_size=-8192;";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        graphStorage?.MarkObservationStage("path-index-read");
        var read = await ReadPathIndexAsync(connection, indexPath, allowSingleIndex, cancellationToken, budget, graphStorage?.Facts);
        graphStorage?.MarkObservationStage("endpoint-matching");
        var endpointFindings = CombinedDependencyReporter.EnumerateEndpoints(read.Sources, read.Facts, expandAmbiguity: true);
        graphStorage?.MarkObservationStage("surface-inventory");
        var surfaces = CombinedDependencyReporter.BuildSurfaces(read.Facts, read.Sources);
        var graph = BuildGraph(read, endpointFindings, surfaces, sourcePair, includeLegacyRoots, budget, graphStorage);
        return (read, graph);
    }

    private static void ValidateOptions(CombinedDependencyPathOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.IndexPath))
        {
            throw new ArgumentException("paths requires --index <index.sqlite|combined.sqlite>.");
        }

        if (string.IsNullOrWhiteSpace(options.OutputPath))
        {
            throw new ArgumentException("paths requires --out <path>.");
        }

        if (options.MaxDepth <= 0)
        {
            throw new ArgumentException("--max-depth must be a positive integer.");
        }

        if (options.MaxPaths <= 0)
        {
            throw new ArgumentException("--max-paths must be a positive integer.");
        }

        if (options.MaxFrontier <= 0)
        {
            throw new ArgumentException("--max-frontier must be a positive integer.");
        }
        if (options.MaxTraversalWork <= 0)
        {
            throw new ArgumentException("--max-traversal-work must be a positive integer.");
        }
        if (options.StartingNodeLimit <= 0) throw new ArgumentOutOfRangeException(nameof(options));
        if (options.CompiledOnly && options.InventoryDistinctTerminals)
            throw new ArgumentException("Compiled-only traversal does not support terminal inventory traversal.");

        if (!string.IsNullOrWhiteSpace(options.ToSurface))
        {
            var surfaceKind = options.ToSurface.Trim();
            if (EdgeKindTerms.Contains(surfaceKind))
            {
                throw new ArgumentException($"paths --to-surface '{surfaceKind}' is an edge kind, not a terminal surface.");
            }

            if (surfaceKind != "database-operations" && !CombinedTerminalSurfaceKinds.AllSet.Contains(surfaceKind))
            {
                throw new ArgumentException($"paths --to-surface must be database-operations or one of {CombinedTerminalSurfaceKinds.ValidationList}.");
            }
        }

        if (!string.IsNullOrWhiteSpace(options.Classification)
            && ClassificationRank(NormalizeClassification(options.Classification.Trim(), options.IncludeLegacyRoots || IsLegacyView(options.View))) == 99)
        {
            throw new ArgumentException("paths --classification must be one of StrongStaticPath, ProbableStaticPath, NeedsReviewStaticPath, NoBackendEvidence, ReducedCoverage, or AnalysisGap.");
        }

        CombinedReportHelpers.NormalizeMessageDirection(options.MessageDirection, "paths");
    }

    private static CombinedDependencyPathReport BuildReport(
        CombinedDependencyPathOptions options,
        CombinedReadResult read,
        EvidenceGraph graph,
        (string Client, string Server)? sourcePair)
        => BuildReportWithTraversalObservations(options, read, graph, sourcePair).Report;

    private static CombinedDependencyPathBuildResult BuildReportWithTraversalObservations(
        CombinedDependencyPathOptions options,
        CombinedReadResult read,
        EvidenceGraph graph,
        (string Client, string Server)? sourcePair)
    {
        var legacyMode = options.IncludeLegacyRoots || IsLegacyView(options.View);
        var sourceFilter = string.IsNullOrWhiteSpace(options.FromSource) ? null : options.FromSource.Trim();
        var resolvedStarts = ResolveStartNodes(options, graph, sourceFilter);
        var startNodes = resolvedStarts.Nodes;
        var terminalNodes = ResolveTerminalNodes(options, graph, startNodes);
        var gaps = new List<CombinedPathGap>(graph.Gaps);
        var selectorCandidateCount = resolvedStarts.TotalMatchCount;
        var paths = new List<CombinedPath>();
        var truncated = false;
        SearchResult? search = null;
        RetainedMethodGraph? methodGraph = null;

        if (resolvedStarts.TotalMatchCount > startNodes.Count)
        {
            gaps.Add(new CombinedPathGap(
                $"gap:truncated:selector-candidates:{resolvedStarts.TotalMatchCount}",
                "TruncatedByLimit",
                CombinedDependencyPathClassifications.NeedsReviewPath,
                $"Selector matched {resolvedStarts.TotalMatchCount} starting nodes; traversal used the first {startNodes.Count} deterministic candidates.",
                null,
                sourceFilter,
                null,
                null,
                TruncationGapRuleId,
                EvidenceTiers.Tier4Unknown,
                null,
                null,
                "selector-candidates"));
            truncated = true;
        }

        if (options.MethodGraphObserver is not null)
        {
            methodGraph = BuildMethodGraph(graph, read, startNodes, options);
            truncated |= methodGraph.Cutoffs.Count != 0;
            options.MethodGraphObserver(methodGraph);
        }
        else if (startNodes.Count == 0)
        {
            gaps.Add(CreateSelectorGap(read, options, sourceFilter));
        }
        else if (terminalNodes.Count == 0)
        {
            // Preserve bounded outgoing-graph observations even when the index
            // contains no supported terminal surface. The public path result
            // remains SelectorNoMatch and makes no terminal claim.
            search = Search(graph, startNodes, terminalNodes, options.MaxDepth, options.MaxPaths, options.MaxFrontier, legacyMode, options.MaxTraversalWork, options.InventoryDistinctTerminals, options.CompiledOnly);
            gaps.AddRange(search.Gaps);
            truncated = truncated || search.Truncated;
            gaps.Add(new CombinedPathGap(
                "gap:selector:no-terminal-surface",
                "SelectorNoMatch",
                CombinedDependencyPathClassifications.SelectorNoMatch,
                "No terminal dependency surfaces matched the query.",
                null,
                null,
                null,
                null,
                QueryGapRuleId,
                EvidenceTiers.Tier4Unknown,
                null,
                null,
                "selector"));
        }
        else
        {
            search = Search(graph, startNodes, terminalNodes, options.MaxDepth, options.MaxPaths, options.MaxFrontier, legacyMode, options.MaxTraversalWork, options.InventoryDistinctTerminals, options.CompiledOnly);
            paths.AddRange(search.Paths);
            gaps.AddRange(search.Gaps);
            truncated = truncated || search.Truncated;

            if (paths.Count == 0)
            {
                var gap = options.CompiledOnly
                    ? new CombinedPathGap("gap:compiled-baseline:no-path", "CompiledBaselineNoPath",
                        CombinedDependencyPathClassifications.AnalysisGap,
                        "No terminal path was retained under the compiled-only edge scope. Source bridges were excluded; this does not prove absence of backend behavior.",
                        null, sourceFilter, startNodes[0].NodeId, null, QueryGapRuleId, EvidenceTiers.Tier4Unknown, null, null, "compiled-scope")
                    : CreateNoPathGap(read, graph, startNodes, options.MaxDepth, options.MaxFrontier, legacyMode);
                if (options.CompiledOnly)
                {
                    gaps.Add(gap);
                }
                else if (legacyMode && gap.Classification == CombinedDependencyPathClassifications.NoBackendEvidence)
                {
                    paths.AddRange(startNodes
                        .Take(options.MaxPaths)
                        .Select((node, index) => ToNoBackendEvidencePath($"path:no-backend:{index + 1:0000}", node)));
                    if (startNodes.Count > options.MaxPaths)
                    {
                        truncated = true;
                        gaps.Add(TruncatedGap("path", startNodes[options.MaxPaths].NodeId, graph));
                    }
                }
                else
                {
                    gaps.Add(gap);
                }
            }
        }

        // Keep zero-path diagnostics separate from path acceptance. Reuse the
        // constructed graph and only the unused work allowance; never rebuild it.
        if (options.MethodGraphObserver is null && options.ZeroPathGraphObserver is not null &&
            search is not null && search.Paths.Count == 0 && startNodes.Count != 0 &&
            search.Work < options.MaxTraversalWork)
        {
            options.ZeroPathGraphObserver(BuildMethodGraph(graph, read, startNodes,
                options with { MaxTraversalWork = options.MaxTraversalWork - search.Work }));
        }

        var reportPaths = legacyMode
            ? paths.Select(path => ToLegacyPath(path, graph)).ToList()
            : paths;

        if (!string.IsNullOrWhiteSpace(options.Classification))
        {
            var requested = NormalizeClassification(options.Classification.Trim(), legacyMode);
            var beforeFilterCount = reportPaths.Count;
            reportPaths = reportPaths.Where(path => string.Equals(NormalizeClassification(path.Classification, legacyMode), requested, StringComparison.Ordinal)).ToList();
            if (beforeFilterCount > 0 && reportPaths.Count == 0)
            {
                gaps.Add(new CombinedPathGap(
                    $"gap:selector:classification:{Hash(requested, 16)}",
                    "ClassificationFilterNoMatch",
                    CombinedDependencyPathClassifications.ClassificationFilterNoMatch,
                    "Static paths existed before classification filtering, but none matched the requested classification.",
                    null,
                    sourceFilter,
                    null,
                    null,
                    RuleIds.LegacyFlowClassification,
                    EvidenceTiers.Tier4Unknown,
                    null,
                    null,
                    "classification"));
            }
        }

        var sortedPaths = reportPaths
            .OrderBy(path => ClassificationRank(path.Classification))
            .ThenBy(path => path.Length)
            .ThenBy(path => path.Nodes.FirstOrDefault()?.SourceLabel, StringComparer.Ordinal)
            .ThenBy(path => path.Nodes.LastOrDefault()?.SourceLabel, StringComparer.Ordinal)
            .ThenBy(path => string.Join("|", path.Nodes.Select(node => node.DisplayName)), StringComparer.Ordinal)
            .ThenBy(path => string.Join("|", path.Nodes.Select(node => node.FilePath)), StringComparer.Ordinal)
            .ThenBy(path => path.Nodes.FirstOrDefault()?.StartLine ?? 0)
            .ThenBy(path => path.PathId, StringComparer.Ordinal)
            .ToArray();
        var sortedGaps = gaps
            .Select(gap => legacyMode ? SanitizeGap(gap) : gap)
            .GroupBy(gap => gap.GapId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(gap => gap.GapKind, StringComparer.Ordinal)
            .ThenBy(gap => gap.SourceLabel, StringComparer.Ordinal)
            .ThenBy(gap => gap.FilePath, StringComparer.Ordinal)
            .ThenBy(gap => gap.StartLine ?? 0)
            .ThenBy(gap => gap.GapId, StringComparer.Ordinal)
            .ToArray();
        var warnings = read.CoverageWarnings
            .Select(value => legacyMode ? SafeDisplay(value) ?? "redacted" : value)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        var participatingNodes = sortedPaths.SelectMany(path => path.Nodes)
            .Concat(sortedGaps.Select(gap => gap.NodeId is not null && graph.Nodes.TryGetValue(gap.NodeId, out var node) ? node.ToReportNode() : null).OfType<CombinedPathNode>())
            .Select(node => legacyMode ? SanitizeNode(node) : node)
            .GroupBy(node => node.NodeId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(node => node.SourceLabel, StringComparer.Ordinal)
            .ThenBy(node => node.NodeKind, StringComparer.Ordinal)
            .ThenBy(node => node.DisplayName, StringComparer.Ordinal)
            .ThenBy(node => node.NodeId, StringComparer.Ordinal)
            .ToArray();
        var participatingEdges = sortedPaths.SelectMany(path => path.Edges)
            .GroupBy(edge => edge.EdgeId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(edge => edge.EdgeKind, StringComparer.Ordinal)
            .ThenBy(edge => edge.FilePath, StringComparer.Ordinal)
            .ThenBy(edge => edge.StartLine ?? 0)
            .ThenBy(edge => edge.EdgeId, StringComparer.Ordinal)
            .ToArray();

        var rootTraversal = options.ExactFromSymbol && startNodes.Count == 1 && search is not null
            ? search.TraversalByRootNodeId.GetValueOrDefault(startNodes[0].NodeId)
            : null;
        var compiledRootDiagnostics = rootTraversal is not null
            && options.ToSurface == "database-api"
            ? SummarizeCompiledIlRootDiagnostics(read, graph, search!.ReachedNodeIds, startNodes[0].NodeId)
            : null;
        var report = new CombinedDependencyPathReport(
            Version,
            legacyMode ? LegacyFlowReportConstants.SchemaVersion : null,
            legacyMode ? LegacyFlowReportConstants.View : null,
            warnings.Length == 0 && !sortedGaps.Any(gap => gap.Classification is CombinedDependencyPathClassifications.AnalysisGap or CombinedDependencyPathClassifications.ReducedCoverage) ? "FullEvidenceAvailable" : "ReducedCoverage",
            warnings,
            new CombinedPathQuery(
                legacyMode ? SafeDisplay(options.FromEndpoint) : options.FromEndpoint,
                legacyMode ? SafeDisplay(options.FromSymbol) : options.FromSymbol,
                legacyMode && sourceFilter is not null ? SafeSourceLabel(sourceFilter) : sourceFilter,
                legacyMode ? SafeDisplay(options.FromWebFormsEvent) : options.FromWebFormsEvent,
                options.ToSurface,
                legacyMode ? SafeDisplay(options.SurfaceName) : options.SurfaceName,
                sourcePair is null ? null : $"{EscapeSourcePairLabel(sourcePair.Value.Client)}:{EscapeSourcePairLabel(sourcePair.Value.Server)}",
                options.Classification,
                legacyMode,
                options.MaxDepth,
                options.MaxPaths,
                options.MaxFrontier,
                methodGraph is not null ? "unique-node-breadth-first-outgoing" : Algorithm,
                AlgorithmVersion,
                CombinedReportHelpers.NormalizeMessageDirection(options.MessageDirection, "paths"),
                options.MaxTraversalWork,
                options.ExactFromSymbol) { SymbolRoots = options.SymbolRoots, TraversalScope = methodGraph is not null ? "unfiltered-retained-outgoing" : options.CompiledOnly ? "compiled-il-with-root-attachment" : null },
            read.Sources.Select(source => legacyMode ? SanitizeSource(source) : source).OrderBy(source => source.Label, StringComparer.Ordinal).ThenBy(source => source.SourceIndexId, StringComparer.Ordinal).ToArray(),
            new CombinedPathSummary(
                read.Sources.Count,
                graph.Nodes.Count,
                graph.Edges.Count,
                sortedPaths.Length,
                sortedGaps.Length,
                selectorCandidateCount,
                truncated) { TraversalWorkUnits = methodGraph?.Work ?? search?.Work ?? 0 },
            sortedPaths,
            sortedGaps,
            new CombinedPathInventory(
                CountBy(participatingNodes, node => node.NodeKind),
                CountBy(participatingEdges, edge => edge.EdgeKind),
                CountBy(participatingNodes, node => node.SourceLabel),
                CountBy(participatingNodes.Where(node => node.SurfaceKind is not null), node => node.SurfaceKind!),
                CountBy(sortedGaps, gap => gap.GapKind),
                participatingNodes,
                participatingEdges),
            ReportLimitations(legacyMode, participatingNodes, sortedGaps)
                .Concat(options.CompiledOnly ? new[]
                { "Compiled-IL scope permits at most one evidenced root attachment, then only retained compiled calls and compiled database API candidates. Source bridges are excluded; root attachment is not IL, runtime dispatch, build authenticity or historical parity proof." } : [])
                .Concat(read.CompiledAttachmentLinks.Count == 0 ? [] : new[]
                { "Compiled attachment joins use an explicitly validated local parent/index link and preserve original fact namespaces. They remain static review evidence, not runtime execution, source-line identity, build authenticity or full-site coverage." }).ToArray())
        {
            // Legacy roots alone must not suppress private inventory; shareable legacy views still omit it.
            WebFormsEntries = IsLegacyView(options.View) ? null : BuildWebFormsEntryInventory(read, options.StartingFactIds is not null),
            CompiledAttachmentLinks = read.CompiledAttachmentLinks.Count == 0 ? null : read.CompiledAttachmentLinks,
            RootTraversal = rootTraversal is null ? null : new CombinedPathRootTraversal(
                rootTraversal.ReachedNodeCount,
                rootTraversal.TraversedEdgeCount,
                rootTraversal.TraversedEdgeKinds,
                rootTraversal.LeafNodeKinds,
                rootTraversal.DiagnosticShapesTruncated)
            {
                TerminalCallerCount = compiledRootDiagnostics?.TerminalCallerCount ?? 0,
                ReachableTerminalCallerCount = compiledRootDiagnostics?.ReachableTerminalCallerCount ?? 0,
                ReachableUnresolvedIlCallCount = compiledRootDiagnostics?.ReachableUnresolvedIlCallCount ?? 0,
                ReachableFillMemberRefCount = compiledRootDiagnostics?.ReachableFillMemberRefCount ?? 0,
                ReachableUnrecognizedFillMemberRefCount = compiledRootDiagnostics?.ReachableUnrecognizedFillMemberRefCount ?? 0,
                ReachableUnresolvedIlCallsByReason = compiledRootDiagnostics?.ReachableUnresolvedIlCallsByReason
                    ?? new Dictionary<string, int>(StringComparer.Ordinal)
            }
        };
        var observations = startNodes
            .Where(node => node.CombinedFactId is not null)
            .GroupBy(node => node.CombinedFactId!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => MergeTraversalObservations(group.Select(node =>
                    search?.TraversalByRootNodeId.GetValueOrDefault(node.NodeId)
                        ?? new CombinedDependencyTraversalObservation(0, 0, 0, 0, false, []))),
                StringComparer.Ordinal);
        return new CombinedDependencyPathBuildResult(report, observations);
    }

    private static CombinedDependencyTraversalObservation MergeTraversalObservations(
        IEnumerable<CombinedDependencyTraversalObservation> observations)
    {
        var rows = observations.ToArray();
        var terminalDistances = rows
            .Where(row => row.MinimumTerminalDistance is not null)
            .Select(row => row.MinimumTerminalDistance!.Value)
            .ToArray();
        var merged = new CombinedDependencyTraversalObservation(
            rows.Sum(row => row.ReachedNodeCount),
            rows.Sum(row => row.TraversedEdgeCount),
            rows.Sum(row => row.DownstreamEdgeCount),
            rows.Sum(row => row.TerminalPathCount),
            rows.Any(row => row.Truncated),
            rows.SelectMany(row => row.TruncationReasons).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray())
        {
            LeafNodeKinds = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.LeafNodeKinds)),
            LeafSurfaceKinds = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.LeafSurfaceKinds)),
            LeafRuleIds = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.LeafRuleIds)),
            LeafEvidenceTiers = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.LeafEvidenceTiers)),
            LeafReconciliationStates = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.LeafReconciliationStates)),
            LeafCallEvidenceStates = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.LeafCallEvidenceStates)),
            LeafSourceAvailabilityStates = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.LeafSourceAvailabilityStates)),
            FrontierNodeKinds = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.FrontierNodeKinds)),
            FrontierSurfaceKinds = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.FrontierSurfaceKinds)),
            FrontierRuleIds = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.FrontierRuleIds)),
            TraversedEdgeKinds = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.TraversedEdgeKinds)),
            TraversedRuleIds = BoundedTraversalDiagnosticValues(rows.SelectMany(row => row.TraversedRuleIds)),
            TerminalReachabilityComplete = rows.Length > 0 && rows.All(row => row.TerminalReachabilityComplete),
            DistinctReachableTerminalCount = rows.SelectMany(row => row.ReachableTerminalNodeIds).Distinct(StringComparer.Ordinal).Count(),
            MinimumTerminalDistance = terminalDistances.Length > 0 ? terminalDistances.Min() : null,
            TerminalReachabilityLimitReasons = rows.SelectMany(row => row.TerminalReachabilityLimitReasons)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray(),
            PathEnumerationTruncated = rows.Any(row => row.PathEnumerationTruncated),
            PathEnumerationTruncationReasons = rows.SelectMany(row => row.PathEnumerationTruncationReasons)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray(),
            ReachableTerminalNodeIds = rows.SelectMany(row => row.ReachableTerminalNodeIds)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray(),
            ReachedNodeIds = rows.SelectMany(row => row.ReachedNodeIds)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray()
        };
        merged = merged with
        {
            DiagnosticShapesTruncated = rows.Any(row => row.DiagnosticShapesTruncated)
                || TraversalDiagnosticShapeSets(rows).Any(values => values.Distinct(StringComparer.Ordinal).Skip(MaxTraversalDiagnosticShapes).Any())
        };
        return merged;
    }

    private static IEnumerable<IEnumerable<string>> TraversalDiagnosticShapeSets(
        IEnumerable<CombinedDependencyTraversalObservation> observations)
    {
        var rows = observations.ToArray();
        yield return rows.SelectMany(row => row.LeafNodeKinds);
        yield return rows.SelectMany(row => row.LeafSurfaceKinds);
        yield return rows.SelectMany(row => row.LeafRuleIds);
        yield return rows.SelectMany(row => row.LeafEvidenceTiers);
        yield return rows.SelectMany(row => row.LeafReconciliationStates);
        yield return rows.SelectMany(row => row.LeafCallEvidenceStates);
        yield return rows.SelectMany(row => row.LeafSourceAvailabilityStates);
        yield return rows.SelectMany(row => row.FrontierNodeKinds);
        yield return rows.SelectMany(row => row.FrontierSurfaceKinds);
        yield return rows.SelectMany(row => row.FrontierRuleIds);
        yield return rows.SelectMany(row => row.TraversedEdgeKinds);
        yield return rows.SelectMany(row => row.TraversedRuleIds);
    }

    private static IReadOnlyList<string> BoundedTraversalDiagnosticValues(IEnumerable<string> values)
        => values.Where(value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .Take(MaxTraversalDiagnosticShapes)
            .ToArray();

    private static string LeafReconciliationState(GraphNode node)
        => node.NodeKind == "SymbolCandidate" && node.SourceKind == "projection"
            ? "nonsemantic-projection-isolated-by-evidence-tier"
            : node.NodeKind is "Symbol" or "Method" or "Type"
                ? "canonical-symbol-no-reconciliation-needed"
                : node.SurfaceKind is not null
                    ? "surface-not-supported-as-terminal"
                    : "not-applicable";

    private static string LeafCallEvidenceState(
        EvidenceGraph graph,
        GraphNode node,
        bool callEdgeFilteredByCycle,
        bool edgeFilteredByDispatchCrossHop)
    {
        if (node.NodeKind is not ("Symbol" or "Method" or "Type"))
        {
            return "noncanonical-leaf-not-applicable";
        }

        if (callEdgeFilteredByCycle)
        {
            return "outgoing-call-edge-filtered-by-cycle";
        }

        if (edgeFilteredByDispatchCrossHop)
        {
            return "outgoing-edge-filtered-by-dispatch-cross-hop";
        }

        var hasOutgoingCallEdge = graph.Outgoing.TryGetValue(node.NodeId, out var outgoing)
            && outgoing.Any(edge => edge.EdgeKind == "calls");
        if (hasOutgoingCallEdge)
        {
            return "outgoing-call-edge-retained-but-not-traversed";
        }

        if (graph.CallFactSourceNodeIds.Contains(node.NodeId))
        {
            return "call-fact-source-retained-without-graph-edge";
        }

        if (graph.MethodInvocationSourceNodeIds.Contains(node.NodeId))
        {
            return "method-invocation-source-retained-without-call-fact";
        }

        return "no-call-shaped-source-evidence-retained";
    }

    private static string LeafSourceAvailabilityState(EvidenceGraph graph, GraphNode node)
    {
        if (node.NodeKind is not ("Symbol" or "Method" or "Type"))
        {
            return "noncanonical-leaf-not-applicable";
        }

        var declaration = graph.ExactMethodDeclarationNodeIds.Contains(node.NodeId);
        var body = graph.SourceBodyEvidenceNodeIds.Contains(node.NodeId);
        return (declaration, body) switch
        {
            (true, true) => "exact-method-declaration-and-body-evidence-retained",
            (true, false) => "exact-method-declaration-without-body-evidence",
            (false, true) => "source-owned-body-evidence-without-exact-declaration",
            _ => "no-exact-declaration-or-body-evidence-retained"
        };
    }

    private static bool IsSourceBodyEvidenceFactType(string factType)
        => factType is FactTypes.ArgumentPassed
            or FactTypes.PropertyAccessed
            or FactTypes.ObjectCreated
            or FactTypes.CalculationExpression
            or FactTypes.BranchingLogic
            or FactTypes.RetryPolicyLogic
            or FactTypes.SerializationLogic
            or FactTypes.QueryPatternDetected
            or FactTypes.HttpCallDetected
            or FactTypes.DbChangeSaved
            or FactTypes.DatabaseOperationCandidate
            or FactTypes.DapperCallDetected
            or FactTypes.SqlCommandDetected
            or FactTypes.SqlTextUsed;

    private static EvidenceGraph BuildGraph(
        CombinedReadResult read,
        IEnumerable<CombinedEndpointFinding> endpointFindings,
        IReadOnlyList<CombinedDependencySurfaceRow> surfaces,
        (string Client, string Server)? sourcePair,
        bool includeLegacyRoots,
        ReportInputBudget? budget = null,
        IndexedGraphStore? graphStorage = null)
    {
        var graph = new EvidenceGraph(read.Sources, budget, graphStorage);
        graph.CommandFacts = read.Facts;
        graphStorage?.MarkObservationStage("initial-nodes");
        var factsById = CombinedFactsById(read.Facts);
        foreach (var fact in IdentityOrderedFacts(read.Facts))
        {
            // Entry inventories and their gaps never seed call graph nodes,
            // representative facts, attachments or selector roots.
            if (fact.FactType == FactTypes.WebFormsEntryRelationship
                || fact.RuleId is RuleIds.WebFormsEntryContainment or RuleIds.WebFormsEntryProperty or RuleIds.WebFormsEntryLifecycle)
                continue;
            // Operand/configuration rows are supporting evidence for exact
            // IL call sites, not independent symbols or traversal roots.
            if (fact.FactType is FactTypes.ManagedIlCallValuesObserved or FactTypes.ManagedIlDatabaseCommandCandidate)
                continue;
            if (fact.FactType is FactTypes.HttpCallDetected or FactTypes.HttpRouteBinding)
            {
                graph.AddNode(ToEndpointNode(fact));
            }

            if (includeLegacyRoots && fact.FactType is FactTypes.WebFormsHandlerResolved or FactTypes.WinFormsHandlerResolved)
            {
                graph.AddNode(fact.FactType == FactTypes.WinFormsHandlerResolved ? ToWinFormsRootNode(fact) : ToWebFormsRootNode(fact));
                continue;
            }

            if (includeLegacyRoots && fact.FactType == FactTypes.WcfGeneratedClientDeclared)
            {
                graph.AddNode(ToWcfClientNode(fact));
            }

            AddSymbolNodeAndAttachment(graph, fact, fact.SourceSymbol, fact.CombinedFactId);
            if (!string.IsNullOrWhiteSpace(fact.SourceSymbol))
            {
                graph.RecordSourceFact(SymbolNodeId(fact.SourceIndexId, fact.SourceSymbol), fact.FactType);
            }
            if (!IsDependencySurfaceFact(fact))
            {
                AddSymbolNodeAndAttachment(graph, fact, fact.TargetSymbol, fact.CombinedFactId);
            }
            if (fact.FactType == FactTypes.MethodDeclared && !string.IsNullOrWhiteSpace(fact.TargetSymbol))
            {
                graph.RecordExactMethodDeclaration(SymbolNodeId(fact.SourceIndexId, fact.TargetSymbol));
            }
        }

        graphStorage?.MarkObservationStage("source-edges");
        foreach (var edge in read.Edges)
        {
            if (string.IsNullOrWhiteSpace(edge.SourceSymbol) || string.IsNullOrWhiteSpace(edge.TargetSymbol))
            {
                continue;
            }

            var normalizedEdgeKind = NormalizeEdgeKind(edge.EdgeKind);
            // The normalized relationship table may project symbols.display_name
            // (for example "void Type.Method(int)"), while compiler-resolved call
            // facts use the exact source symbol ("global::Type.Method(int value)").
            // Use the relationship fact's own paired identities when available so
            // candidate dispatch can join without a fuzzy name conversion.
            var relationshipFact = normalizedEdgeKind is "implements" or "inherits" or "overrides"
                ? factsById.GetValueOrDefault(edge.EdgeId)
                : null;
            var sourceSymbol = relationshipFact is not null
                && !string.IsNullOrWhiteSpace(relationshipFact.SourceSymbol)
                && !string.IsNullOrWhiteSpace(relationshipFact.TargetSymbol)
                    ? relationshipFact.SourceSymbol!
                    : edge.SourceSymbol;
            var targetSymbol = relationshipFact is not null
                && !string.IsNullOrWhiteSpace(relationshipFact.SourceSymbol)
                && !string.IsNullOrWhiteSpace(relationshipFact.TargetSymbol)
                    ? relationshipFact.TargetSymbol!
                    : edge.TargetSymbol;
            var from = graph.GetOrAddSymbolNode(edge.SourceIndexId, edge.SourceLabel, sourceSymbol, edge.FilePath, edge.StartLine, edge.EndLine, edge.RuleId, edge.EvidenceTier);
            var to = graph.GetOrAddSymbolNode(edge.SourceIndexId, edge.SourceLabel, targetSymbol, edge.FilePath, edge.StartLine, edge.EndLine, edge.RuleId, edge.EvidenceTier);
            var supportingFactIds = normalizedEdgeKind is "implements" or "inherits" or "overrides"
                && factsById.ContainsKey(edge.EdgeId)
                    ? new[] { edge.EdgeId }
                    : [];
            graph.AddEdge(new GraphEdge(
                $"edge:{edge.EdgeId}:{normalizedEdgeKind}",
                normalizedEdgeKind,
                from.NodeId,
                to.NodeId,
                "EvidenceEdge",
                edge.RuleId,
                edge.EvidenceTier,
                supportingFactIds,
                [edge.EdgeId],
                SafePath(edge.FilePath),
                edge.StartLine,
                edge.EndLine,
                edge.EdgeKind) { SuppressTargetDispatch = factsById.GetValueOrDefault(edge.EdgeId)?.Properties.GetValueOrDefault("dispatchKind") == "explicit-nonvirtual" });
        }

        // A resumable or externally assembled index can retain the authoritative
        // Tier-1 CallEdge fact while its normalized call_edges projection is
        // absent. Preserve the exact compiler-resolved graph edge in that case.
        // The identity matches the normalized edge identity, so ordinary indexes
        // deduplicate here and retain their existing behavior.
        foreach (var fact in FactsOfTypes(read.Facts, FactTypes.CallEdge)
            .Where(fact => fact.EvidenceTier == EvidenceTiers.Tier1Semantic
                && !string.IsNullOrWhiteSpace(fact.SourceSymbol)
                && !string.IsNullOrWhiteSpace(fact.TargetSymbol))
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal))
        {
            var from = graph.GetOrAddSymbolNode(fact.SourceIndexId, fact.SourceLabel, fact.SourceSymbol!, fact.FilePath,
                fact.StartLine, fact.EndLine, fact.RuleId, fact.EvidenceTier);
            var to = graph.GetOrAddSymbolNode(fact.SourceIndexId, fact.SourceLabel, fact.TargetSymbol!, fact.FilePath,
                fact.StartLine, fact.EndLine, fact.RuleId, fact.EvidenceTier);
            graph.AddEdge(new GraphEdge(
                $"edge:{fact.CombinedFactId}:calls",
                "calls",
                from.NodeId,
                to.NodeId,
                "EvidenceEdge",
                fact.RuleId,
                fact.EvidenceTier,
                [],
                [fact.CombinedFactId],
                SafePath(fact.FilePath),
                fact.StartLine,
                fact.EndLine,
                "calls") { SuppressTargetDispatch = fact.Properties.GetValueOrDefault("dispatchKind") == "explicit-nonvirtual" });
        }

        graphStorage?.MarkObservationStage("surface-projection");
        var remotingFacts = read.Facts
            .Where(IsRemotingFact)
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal)
            .ToArray();
        var callFacts = FactsOfTypes(read.Facts, FactTypes.CallEdge)
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal)
            .ToArray();
        var configureCallersByConfig = RemotingConfigureCallersByConfig(remotingFacts, callFacts);

        foreach (var surface in surfaces)
        {
            if (!factsById.TryGetValue(surface.CombinedFactId, out var fact))
            {
                continue;
            }

            if (includeLegacyRoots && fact.FactType == FactTypes.WcfServiceReferenceMapping)
            {
                continue;
            }

            if (includeLegacyRoots && IsRemotingSurface(surface.SurfaceKind))
            {
                continue;
            }

            var surfaceNode = ToSurfaceNode(surface);
            graph.AddNode(surfaceNode);
            var attached = false;
            foreach (var symbol in SurfaceAttachmentSymbols(fact, callFacts, configureCallersByConfig))
            {
                if (IsLegacyDataFact(fact)
                    && !string.Equals(symbol, fact.SourceSymbol?.Trim(), StringComparison.Ordinal)
                    && !graph.Nodes.ContainsKey(SymbolNodeId(fact.SourceIndexId, symbol)))
                {
                    continue;
                }

                var symbolNode = graph.GetOrAddSymbolNode(fact.SourceIndexId, fact.SourceLabel, symbol, fact.FilePath, fact.StartLine, fact.EndLine, fact.RuleId, fact.EvidenceTier);
                graph.AddEdge(new GraphEdge(
                    $"surface:{surface.CombinedFactId}:{symbolNode.NodeId}",
                    "surface-evidence",
                    symbolNode.NodeId,
                    surfaceNode.NodeId,
                    "EvidenceEdge",
                    SurfaceEvidenceRuleId,
                    fact.EvidenceTier,
                    [surface.CombinedFactId],
                    [],
                    SafePath(fact.FilePath),
                    fact.StartLine,
                    fact.EndLine));
                attached = true;
            }

            if (!attached)
            {
                graph.Gaps.Add(new CombinedPathGap(
                    $"gap:unlinked-surface:{surface.CombinedFactId}",
                    "UnlinkedSurface",
                    CombinedDependencyPathClassifications.NeedsReviewPath,
                    $"Surface `{surface.DisplayName}` is discoverable but could not be attached to a symbol with current evidence.",
                    surface.SourceIndexId,
                    surface.SourceLabel,
                    surfaceNode.NodeId,
                    surface.CombinedFactId,
                    surface.RuleId,
                    surface.EvidenceTier,
                    SafePath(surface.FilePath),
                    surface.StartLine,
                    "surface-link"));
            }
        }

        if (includeLegacyRoots)
        {
            graphStorage?.MarkObservationStage("legacy-roots");
            AddLegacyFlowNodesAndEdges(graph, read.Facts, surfaces);
            AddLegacyAvailabilityGaps(graph, read);
        }

        graphStorage?.MarkObservationStage("endpoint-edges");
        foreach (var finding in endpointFindings)
        {
            if (sourcePair is not null
                && (!string.Equals(finding.ClientSourceLabel, sourcePair.Value.Client, StringComparison.Ordinal)
                    || !string.Equals(finding.ServerSourceLabel, sourcePair.Value.Server, StringComparison.Ordinal)))
            {
                continue;
            }

            if (finding.ClientCombinedFactId is null || finding.ServerCombinedFactId is null)
            {
                continue;
            }

            var clientId = FactNodeId(finding.ClientCombinedFactId);
            var serverId = FactNodeId(finding.ServerCombinedFactId);
            if (!graph.Nodes.ContainsKey(clientId) || !graph.Nodes.ContainsKey(serverId))
            {
                continue;
            }

            graph.AddEdge(new GraphEdge(
                $"endpoint-match:{finding.ClientCombinedFactId}:{finding.ServerCombinedFactId}",
                "endpoint-match",
                clientId,
                serverId,
                finding.Classification,
                EndpointMatchRuleId,
                finding.StaticMatchQuality == "High" ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier3SyntaxOrTextual,
                [finding.ClientCombinedFactId, finding.ServerCombinedFactId],
                [],
                SafePath(finding.ServerFilePath ?? finding.ClientFilePath ?? string.Empty),
                finding.ServerStartLine ?? finding.ClientStartLine,
                finding.ServerEndLine ?? finding.ClientEndLine));
        }

        graphStorage?.MarkObservationStage("symbol-reconciliation");
        AddSymbolReconciliationEdges(graph);
        graphStorage?.MarkObservationStage("compiled-il");
        AddBoundCompiledIlEdges(graph, read.Facts, read.CompiledAttachmentLinks, graphStorage);
        graphStorage?.MarkObservationStage("vb-receiver-bridges");
        AddProjectlessVisualBasicReceiverBridgeEdges(graph, read.Facts);
        graphStorage?.MarkObservationStage("vb-implicit-receiver-bridges");
        AddProjectlessVisualBasicImplicitReceiverBridgeEdges(graph, read.Facts);
        graphStorage?.MarkObservationStage("vb-constructor-bridges");
        AddProjectlessVisualBasicConstructorBridgeEdges(graph, read.Facts);
        graphStorage?.MarkObservationStage("dispatch-candidates");
        AddDispatchCandidateEdges(graph, read.Facts, read.Sources, read.HasFactExtractorVersion);
        graphStorage?.MarkObservationStage("edge-order");
        graph.Sort();
        return graph;
    }

    private static async Task<CombinedReadResult> ReadPathIndexAsync(SqliteConnection connection, string indexPath, bool allowSingleIndex,
        CancellationToken cancellationToken, ReportInputBudget? budget = null, IIndexedCombinedFacts? factStorage = null)
    {
        if (await TableExistsAsync(connection, "index_sources", cancellationToken)
            && await TableExistsAsync(connection, "combined_facts", cancellationToken)
            && await ViewExistsAsync(connection, "combined_dependency_edges", cancellationToken))
        {
            await CombinedDependencyReporter.ValidateCombinedIndexAsync(connection, cancellationToken);
            return await CombinedDependencyReporter.ReadAsync(connection, cancellationToken, budget is null ? null
                : (input, sources, hasId, hasVersion, token) => ReadCompactCombinedFactsAsync(input, sources, hasId, hasVersion, budget, token, factStorage), budget);
        }

        if (allowSingleIndex
            && await TableExistsAsync(connection, "scan_manifest", cancellationToken)
            && await TableExistsAsync(connection, "facts", cancellationToken))
        {
            return await ReadSingleIndexAsync(connection, indexPath, cancellationToken);
        }

        throw new InvalidDataException(allowSingleIndex
            ? "tracemap paths requires a TraceMap index.sqlite or combined.sqlite file."
            : "tracemap paths graph inventory requires a combined index produced by tracemap combine.");
    }

    private static async Task<CombinedReadResult> ReadSingleIndexAsync(
        SqliteConnection connection,
        string indexPath,
        CancellationToken cancellationToken,
        ReportInputBudget? budget = null,
        IReadOnlySet<string>? selectedFactIds = null,
        int maxDepth = 8,
        int maxFrontier = 10000,
        int maxTraversalWork = 100_000)
    {
        var (source, manifestJson) = await ReadSingleSourceAsync(connection, indexPath, cancellationToken);
        var warnings = new List<string>();
        AddSingleCoverageWarnings(source, warnings);
        var hasFactExtractorVersion = await CombinedDependencyReporter.ColumnExistsAsync(
            connection,
            "facts",
            "extractor_version",
            cancellationToken);
        var hasFactExtractorId = await CombinedDependencyReporter.ColumnExistsAsync(
            connection,
            "facts",
            "extractor_id",
            cancellationToken);
        var selectedSymbols = budget is not null && selectedFactIds is not null
            ? await ReadSelectedSymbolClosureAsync(connection, selectedFactIds, maxDepth, maxFrontier, budget.MaxFacts, cancellationToken)
            : null;
        var originalSelectedFactIds = selectedFactIds?.Select(id => id.StartsWith("single:", StringComparison.Ordinal)
            ? id["single:".Length..]
            : id).ToHashSet(StringComparer.Ordinal);
        var facts = budget is null
            ? await ReadSingleFactsAsync(connection, source, hasFactExtractorVersion, hasFactExtractorId, cancellationToken)
            : await ReadCompactSingleFactsAsync(connection, source, hasFactExtractorVersion, hasFactExtractorId, budget, cancellationToken,
                originalSelectedFactIds, selectedSymbols, maxFrontier, maxTraversalWork);
        var edges = await ReadSingleEdgesAsync(connection, source, cancellationToken, budget, selectedSymbols);
        var counts = new SortedDictionary<string, long>(StringComparer.Ordinal);
        if (await TableExistsAsync(connection, "parameter_forward_edges", cancellationToken))
        {
            counts["parameter-forward-edges"] = await CountRowsAsync(connection, "parameter_forward_edges", cancellationToken);
        }

        counts["async-boundaries"] = facts.Count(fact => fact.FactType == FactTypes.AsyncBoundary);
        counts["callback-boundaries"] = facts.Count(fact => fact.FactType == FactTypes.CallbackBoundary);
        var knownGaps = facts
            .Where(fact => fact.FactType == FactTypes.AnalysisGap)
            .GroupBy(fact => fact.RuleId, StringComparer.Ordinal)
            .Select(group => new CombinedKnownGapRow(source.SourceIndexId, source.Label, group.Key, group.Count(), "Analysis gap evidence is present."))
            .OrderBy(gap => gap.Category, StringComparer.Ordinal)
            .ToArray();
        _ = manifestJson;
        return new CombinedReadResult(
            [source],
            knownGaps,
            warnings.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            facts,
            edges,
            counts.Where(pair => pair.Value > 0).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            hasFactExtractorVersion);
    }

    private static async Task<(CombinedReportSource Source, string ManifestJson)> ReadSingleSourceAsync(SqliteConnection connection, string indexPath, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select scan_id, repo, commit_sha, scanner_version, analysis_level, build_status, manifest_json
            from scan_manifest
            order by scanned_at desc
            limit 1;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidDataException("TraceMap index does not contain a scan manifest.");
        }

        var scannerVersion = reader.GetString(3);
        var source = new CombinedReportSource(
            "single",
            "single",
            Hash(Path.GetFullPath(indexPath), 32),
            reader.GetString(0),
            "source",
            null,
            null,
            reader.GetString(2),
            scannerVersion,
            InferLanguage(scannerVersion),
            null,
            false,
            ".",
            null,
            null,
            reader.GetString(4),
            reader.GetString(5));
        return (source, reader.GetString(6));
    }

    private static async Task<IReadOnlyList<CombinedFactRow>> ReadSingleFactsAsync(
        SqliteConnection connection,
        CombinedReportSource source,
        bool hasExtractorVersion,
        bool hasExtractorId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var extractorVersionExpression = hasExtractorVersion ? "extractor_version" : "null";
        var extractorIdExpression = hasExtractorId ? "extractor_id" : "null";
        command.CommandText = $$"""
            select fact_id, scan_id, repo, commit_sha, fact_type, rule_id, evidence_tier,
                   source_symbol, target_symbol, contract_element, file_path, start_line, end_line, properties_json,
                   {{extractorVersionExpression}}, {{extractorIdExpression}}
            from facts
            order by file_path, start_line, fact_type, fact_id;
            """;
        var rows = new List<CombinedFactRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var factId = reader.GetString(0);
            rows.Add(new CombinedFactRow(
                $"{source.SourceIndexId}:{factId}",
                source.SourceIndexId,
                source.Label,
                factId,
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.GetString(10),
                reader.GetInt32(11),
                reader.GetInt32(12),
                ParseProperties(reader.GetString(13)),
                reader.IsDBNull(14) ? null : reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetString(15)));
        }

        return rows;
    }

    private static async Task<IReadOnlyList<CombinedDependencyEdgeRow>> ReadSingleEdgesAsync(
        SqliteConnection connection,
        CombinedReportSource source,
        CancellationToken cancellationToken,
        ReportInputBudget? budget = null,
        IReadOnlySet<string>? selectedSymbols = null)
    {
        var edges = new List<CombinedDependencyEdgeRow>();
        if (await TableExistsAsync(connection, "call_edges", cancellationToken))
        {
            await ReadSingleEdgeQueryAsync(connection, source, edges, """
                select 'calls', fact_id, fact_id, caller_symbol, callee_symbol, callee_assembly_name, callee_assembly_version, rule_id, evidence_tier, file_path, start_line, end_line
                from call_edges
                where $symbols is null or caller_symbol in (select value from json_each($symbols))
                order by file_path, start_line, fact_id;
                """, cancellationToken, budget, selectedSymbols);
        }

        if (await TableExistsAsync(connection, "object_creations", cancellationToken))
        {
            await ReadSingleEdgeQueryAsync(connection, source, edges, """
                select 'creates', fact_id, fact_id, caller_symbol, created_type, created_type_assembly_name, created_type_assembly_version, rule_id, evidence_tier, file_path, start_line, end_line
                from object_creations
                where $symbols is null or caller_symbol in (select value from json_each($symbols))
                order by file_path, start_line, fact_id;
                """, cancellationToken, budget, selectedSymbols);
        }

        if (await TableExistsAsync(connection, "symbol_relationships", cancellationToken))
        {
            await ReadSingleEdgeQueryAsync(connection, source, edges, """
                select relationships.relationship_kind,
                       relationships.relationship_id,
                       relationships.relationship_id,
                       coalesce(nullif(relationship_fact.source_symbol, ''), source_symbols.display_name, relationships.source_symbol_id),
                       coalesce(nullif(relationship_fact.target_symbol, ''), target_symbols.display_name, relationships.target_symbol_id),
                       source_symbols.assembly_name,
                       source_symbols.assembly_version,
                       relationships.rule_id,
                       relationships.evidence_tier,
                       relationships.file_path,
                       relationships.start_line,
                       relationships.end_line
                from symbol_relationships relationships
                left join facts relationship_fact on relationship_fact.scan_id = relationships.scan_id and relationship_fact.fact_id = relationships.relationship_id
                left join symbols source_symbols on source_symbols.scan_id = relationships.scan_id and source_symbols.symbol_id = relationships.source_symbol_id
                left join symbols target_symbols on target_symbols.scan_id = relationships.scan_id and target_symbols.symbol_id = relationships.target_symbol_id
                where $symbols is null
                   or coalesce(nullif(relationship_fact.source_symbol, ''), source_symbols.display_name, relationships.source_symbol_id) in (select value from json_each($symbols))
                   or coalesce(nullif(relationship_fact.target_symbol, ''), target_symbols.display_name, relationships.target_symbol_id) in (select value from json_each($symbols))
                order by relationships.file_path, relationships.start_line, relationships.relationship_id;
                """, cancellationToken, budget, selectedSymbols);
        }

        if (await TableExistsAsync(connection, "parameter_forward_edges", cancellationToken))
        {
            await ReadSingleEdgeQueryAsync(connection, source, edges, """
                select 'parameter-forward', fact_id, fact_id,
                       source_method_symbol || ':' || source_parameter_symbol,
                       target_method_symbol || ':' || target_parameter_symbol,
                       target_assembly_name, target_assembly_version, rule_id, evidence_tier, file_path, start_line, end_line
                from parameter_forward_edges
                where $symbols is null or source_method_symbol in (select value from json_each($symbols))
                order by file_path, start_line, fact_id;
                """, cancellationToken, budget, selectedSymbols);
        }

        return edges
            .OrderBy(edge => edge.EdgeKind, StringComparer.Ordinal)
            .ThenBy(edge => edge.SourceSymbol, StringComparer.Ordinal)
            .ThenBy(edge => edge.TargetSymbol, StringComparer.Ordinal)
            .ThenBy(edge => edge.FilePath, StringComparer.Ordinal)
            .ThenBy(edge => edge.StartLine)
            .ThenBy(edge => edge.EdgeId, StringComparer.Ordinal)
            .ToArray();
    }

    private static async Task ReadSingleEdgeQueryAsync(
        SqliteConnection connection,
        CombinedReportSource source,
        List<CombinedDependencyEdgeRow> edges,
        string sql,
        CancellationToken cancellationToken,
        ReportInputBudget? budget = null,
        IReadOnlySet<string>? selectedSymbols = null)
    {
        await using var command = connection.CreateCommand();
        // This private helper receives only compile-time SQL literals from its
        // call sites; no repository or user value supplies query syntax.
        command.CommandText = budget is null ? sql : $$"""
            with input(edge_kind, edge_id, original_fact_id, source_symbol, target_symbol,
                       assembly_name, assembly_version, rule_id, evidence_tier, file_path, start_line, end_line) as (
                {{sql.Trim().TrimEnd(';')}}
            )
            select *, {{TextByteCountSql("edge_kind", "edge_id", "original_fact_id", "source_symbol", "target_symbol", "assembly_name", "assembly_version", "rule_id", "evidence_tier", "file_path")}}
            from input;
            """; // nosemgrep: csharp.lang.security.sqli.csharp-sqli
        command.Parameters.AddWithValue("$symbols", selectedSymbols is null
            ? DBNull.Value
            : JsonSerializer.Serialize(selectedSymbols.Order(StringComparer.Ordinal)));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            budget?.Retain(reader.GetInt64(12), edge: true);
            var originalId = reader.GetString(1);
            edges.Add(new CombinedDependencyEdgeRow(
                reader.GetString(0),
                source.SourceIndexId,
                source.Label,
                $"{source.SourceIndexId}:{reader.GetString(1)}",
                originalId,
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.GetString(7),
                reader.GetString(8),
                reader.GetString(9),
                reader.GetInt32(10),
                reader.GetInt32(11)));
        }
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string tableName, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from sqlite_master where type = 'table' and name = $name;";
        command.Parameters.AddWithValue("$name", tableName);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) > 0;
    }

    private static async Task<bool> ViewExistsAsync(SqliteConnection connection, string viewName, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from sqlite_master where type = 'view' and name = $name;";
        command.Parameters.AddWithValue("$name", viewName);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) > 0;
    }

    private static async Task<long> CountRowsAsync(SqliteConnection connection, string tableName, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"select count(*) from {tableName};";
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
    }

    private static void AddSingleCoverageWarnings(CombinedReportSource source, List<string> warnings)
    {
        if (SourceHasReducedCoverage(source))
        {
            warnings.Add($"single has reduced coverage ({source.AnalysisLevel}, build {source.BuildStatus}).");
        }
    }

    private static IReadOnlyDictionary<string, string> ParseProperties(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new SortedDictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            return JsonSerializer.Deserialize<SortedDictionary<string, string>>(json, CombinedDependencyReporter.JsonOptions)
                ?? new SortedDictionary<string, string>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["propertiesHash"] = Hash(json, 32)
            };
        }
    }

    private static void AddLegacyFlowNodesAndEdges(EvidenceGraph graph, IReadOnlyList<CombinedFactRow> facts, IReadOnlyList<CombinedDependencySurfaceRow> surfaces)
    {
        var factsBySourceOriginalId = CombinedFactsBySourceKey(facts);
        var surfacesByKind = surfaces
            .GroupBy(surface => surface.SurfaceKind, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        foreach (var handler in FactsOfTypes(facts, FactTypes.WebFormsHandlerResolved, FactTypes.WinFormsHandlerResolved).OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal))
        {
            var root = handler.FactType == FactTypes.WinFormsHandlerResolved ? ToWinFormsRootNode(handler) : ToWebFormsRootNode(handler);
            graph.AddNode(root);
            var handlerSymbol = HandlerSymbol(handler);
            if (!string.IsNullOrWhiteSpace(handlerSymbol))
            {
                var symbol = graph.GetOrAddSymbolNode(handler.SourceIndexId, handler.SourceLabel, handlerSymbol!, handler.FilePath, handler.StartLine, handler.EndLine, handler.RuleId, handler.EvidenceTier);
                graph.AddEdge(new GraphEdge(
                    $"legacy-root:{handler.CombinedFactId}:{symbol.NodeId}",
                    "legacy-root-selection",
                    root.NodeId,
                    symbol.NodeId,
                    "EvidenceEdge",
                    RuleIds.LegacyFlowRootSelection,
                    handler.EvidenceTier,
                    SupportingFacts(handler, factsBySourceOriginalId),
                    [],
                    SafePath(handler.FilePath),
                    handler.StartLine,
                    handler.EndLine));
            }
        }

        AddUnresolvedRootGaps(graph, facts);

        foreach (var mapping in FactsOfTypes(facts, FactTypes.WcfServiceReferenceMapping).OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal))
        {
            var operation = ToWcfOperationSurfaceNode(mapping);
            graph.AddNode(operation);
            var sourceSymbol = mapping.SourceSymbol ?? CombinedDependencyReporter.FirstValue(mapping.Properties, "clientOperationSymbol", "generatedClientOperation");
            if (!string.IsNullOrWhiteSpace(sourceSymbol))
            {
                var source = graph.GetOrAddSymbolNode(mapping.SourceIndexId, mapping.SourceLabel, sourceSymbol!, mapping.FilePath, mapping.StartLine, mapping.EndLine, mapping.RuleId, mapping.EvidenceTier);
                graph.AddEdge(new GraphEdge(
                    $"legacy-wcf:{mapping.CombinedFactId}:{source.NodeId}",
                    "wcf-service-reference",
                    source.NodeId,
                    operation.NodeId,
                    "EvidenceEdge",
                    RuleIds.LegacyFlowStaticTraversal,
                    mapping.EvidenceTier,
                    SupportingFacts(mapping, factsBySourceOriginalId),
                    [],
                    SafePath(mapping.FilePath),
                    mapping.StartLine,
                    mapping.EndLine));
            }
        }

        foreach (var legacyData in facts.Where(IsLegacyDataFact).OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal))
        {
            var node = ToLegacyDataSurfaceNode(legacyData);
            if (node is null)
            {
                continue;
            }

            graph.AddNode(node);
            foreach (var symbolValue in LegacyDataAttachmentSymbols(legacyData))
            {
                var symbol = graph.GetOrAddSymbolNode(legacyData.SourceIndexId, legacyData.SourceLabel, symbolValue, legacyData.FilePath, legacyData.StartLine, legacyData.EndLine, legacyData.RuleId, legacyData.EvidenceTier);
                graph.AddEdge(new GraphEdge(
                    $"legacy-data:{legacyData.CombinedFactId}:{symbol.NodeId}",
                    "legacy-data-link",
                    symbol.NodeId,
                    node.NodeId,
                    "EvidenceEdge",
                    RuleIds.LegacyFlowStaticTraversal,
                    legacyData.EvidenceTier,
                    SupportingFacts(legacyData, factsBySourceOriginalId),
                    [],
                    SafePath(legacyData.FilePath),
                    legacyData.StartLine,
                    legacyData.EndLine));
            }
        }

        foreach (var projection in FactsOfTypes(facts, FactTypes.WebFormsEventFlowProjected, FactTypes.WinFormsHandlerFlowProjected).OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal))
        {
            AddHandlerOwnedCallProjectionEdges(graph, projection, factsBySourceOriginalId);
            AddProjectionEdge(graph, projection, factsBySourceOriginalId, surfacesByKind);
        }

        AddRemotingNodesAndEdges(graph, facts, factsBySourceOriginalId);
    }

    private static void AddUnresolvedRootGaps(EvidenceGraph graph, IReadOnlyList<CombinedFactRow> facts)
    {
        var resolvedBindingIds = FactsOfTypes(facts, FactTypes.WebFormsHandlerResolved, FactTypes.WinFormsHandlerResolved)
            .SelectMany(fact => SplitList(CombinedDependencyReporter.FirstValue(fact.Properties, "supportingFactIds"))
                .Select(id => SourceFactKey(fact.SourceIndexId, id)))
            .ToHashSet(StringComparer.Ordinal);
        var resolvedHandlerKeys = FactsOfTypes(facts, FactTypes.WebFormsHandlerResolved, FactTypes.WinFormsHandlerResolved)
            .Select(fact => UiBindingKey(fact))
            .Where(key => key is not null)
            .Select(key => key!)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var binding in FactsOfTypes(facts, FactTypes.WebFormsEventBindingDeclared, FactTypes.WebFormsClientHttpRequestCandidate, FactTypes.WinFormsEventBindingDeclared).OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal))
        {
            var bindingKey = UiBindingKey(binding);
            if (resolvedBindingIds.Contains(SourceFactKey(binding.SourceIndexId, binding.OriginalFactId))
                || (bindingKey is not null && resolvedHandlerKeys.Contains(bindingKey)))
            {
                continue;
            }

            graph.Gaps.Add(new CombinedPathGap(
                $"gap:legacy-root:unresolved:{binding.CombinedFactId}",
                "UnresolvedRoot",
                CombinedDependencyPathClassifications.AnalysisGap,
                "Legacy UI event binding evidence had no resolved handler under available static evidence.",
                binding.SourceIndexId,
                binding.SourceLabel,
                null,
                binding.CombinedFactId,
                RuleIds.LegacyFlowRootSelection,
                EvidenceTiers.Tier4Unknown,
                SafePath(binding.FilePath),
                binding.StartLine,
                "UnresolvedRoot"));
        }
    }

    private static void AddLegacyAvailabilityGaps(EvidenceGraph graph, CombinedReadResult read)
    {
        var first = read.Sources.OrderBy(source => source.Label, StringComparer.Ordinal).FirstOrDefault();
        if (!FactsOfTypes(read.Facts, FactTypes.WebFormsEventBindingDeclared, FactTypes.WebFormsHandlerResolved, FactTypes.WinFormsEventBindingDeclared, FactTypes.WinFormsHandlerResolved, FactTypes.HttpRouteBinding, FactTypes.WcfServiceHostDeclared, FactTypes.WcfOperationContractDeclared).Any())
        {
            graph.Gaps.Add(new CombinedPathGap(
                "gap:legacy:no-roots-found",
                "NoRootsFound",
                CombinedDependencyPathClassifications.AnalysisGap,
                "No credible WinForms, WebForms, API, or service root evidence was available in the index.",
                first?.SourceIndexId,
                first?.Label,
                null,
                null,
                RuleIds.LegacyFlowInputAvailability,
                EvidenceTiers.Tier4Unknown,
                null,
                null,
                "NoRootsFound"));
        }

        if (!read.Edges.Any(edge => edge.EdgeKind == "parameter-forward"))
        {
            graph.Gaps.Add(new CombinedPathGap(
                "gap:legacy:parameter-forward-unavailable",
                "ExtractorUnavailable",
                CombinedDependencyPathClassifications.AnalysisGap,
                "Parameter-forward evidence was unavailable or empty; value-flow conclusions use available call/object/symbol evidence only.",
                first?.SourceIndexId,
                first?.Label,
                null,
                null,
                RuleIds.LegacyFlowParameterForwardUnavailable,
                EvidenceTiers.Tier4Unknown,
                null,
                null,
                "ParameterForwardEvidenceUnavailable"));
        }

        if (!read.Facts.Any(IsLegacyDataFact))
        {
            graph.Gaps.Add(new CombinedPathGap(
                "gap:legacy:data-metadata-unavailable",
                "ExtractorUnavailable",
                CombinedDependencyPathClassifications.AnalysisGap,
                "Legacy data metadata evidence was unavailable; no-backend conclusions are capped by this missing optional extractor family.",
                first?.SourceIndexId,
                first?.Label,
                null,
                null,
                RuleIds.LegacyFlowInputAvailability,
                EvidenceTiers.Tier4Unknown,
                null,
                null,
                "legacy-data-metadata"));
        }

        AddRemotingAvailabilityGaps(graph, read);
    }

    private static void AddRemotingNodesAndEdges(
        EvidenceGraph graph,
        IReadOnlyList<CombinedFactRow> facts,
        IReadOnlyDictionary<string, CombinedFactRow> factsBySourceOriginalId)
    {
        var remotingFacts = facts
            .Where(IsRemotingFact)
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal)
            .ToArray();
        var remotingBySourceOriginalId = remotingFacts
            .GroupBy(fact => SourceFactKey(fact.SourceIndexId, fact.OriginalFactId), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal).First(), StringComparer.Ordinal);
        var callFacts = FactsOfTypes(facts, FactTypes.CallEdge)
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal)
            .ToArray();
        var configureCallersByConfig = RemotingConfigureCallersByConfig(remotingFacts, callFacts);

        foreach (var fact in remotingFacts)
        {
            var node = ToRemotingNode(fact);
            graph.AddNode(node);
            foreach (var symbol in RemotingAttachmentSymbols(fact, callFacts, configureCallersByConfig))
            {
                var symbolNode = graph.GetOrAddSymbolNode(fact.SourceIndexId, fact.SourceLabel, symbol, fact.FilePath, fact.StartLine, fact.EndLine, fact.RuleId, fact.EvidenceTier);
                graph.AddEdge(new GraphEdge(
                    $"remoting-evidence:{fact.CombinedFactId}:{symbolNode.NodeId}",
                    "remoting-evidence",
                    symbolNode.NodeId,
                    node.NodeId,
                    "EvidenceEdge",
                    RuleIds.LegacyFlowStaticTraversal,
                    fact.EvidenceTier,
                    RemotingSupportingFacts(fact, factsBySourceOriginalId),
                    [],
                    SafePath(fact.FilePath),
                    fact.StartLine,
                    fact.EndLine));
            }
        }

        foreach (var registration in remotingFacts.Where(fact => fact.FactType == FactTypes.RemotingChannelRegistered))
        {
            var supportingIds = ParseRemotingSupportingFactIds(registration, out var malformed);
            if (malformed)
            {
                graph.Gaps.Add(RemotingGap(
                    registration,
                    "MalformedSupportingFactIds",
                    "Remoting supportingFactIds used mixed delimiters; the field was ignored for static edge construction.",
                    RuleIds.LegacyFlowGapPropagation,
                    CombinedDependencyPathClassifications.AnalysisGap));
                continue;
            }

            var linked = false;
            foreach (var supportingId in supportingIds)
            {
                if (!remotingBySourceOriginalId.TryGetValue(SourceFactKey(registration.SourceIndexId, supportingId), out var declaration)
                    || declaration.FactType != FactTypes.RemotingChannelDeclared)
                {
                    continue;
                }

                graph.AddEdge(new GraphEdge(
                    $"remoting-channel-link:{declaration.CombinedFactId}:{registration.CombinedFactId}",
                    "remoting-channel-link",
                    ToRemotingNode(declaration).NodeId,
                    ToRemotingNode(registration).NodeId,
                    "EvidenceEdge",
                    RuleIds.LegacyFlowStaticTraversal,
                    MaxEvidenceTier(declaration.EvidenceTier, registration.EvidenceTier),
                    [declaration.CombinedFactId, registration.CombinedFactId],
                    [],
                    SafePath(registration.FilePath),
                    registration.StartLine,
                    registration.EndLine));
                linked = true;
            }

            var linkKind = CombinedDependencyReporter.FirstValue(registration.Properties, "linkKind");
            if (!linked && (string.IsNullOrWhiteSpace(linkKind) || string.Equals(linkKind, "unsupported-dynamic-or-nonlocal", StringComparison.Ordinal)))
            {
                graph.Gaps.Add(RemotingGap(
                    registration,
                    "UnsupportedRemotingChannelLink",
                    "Remoting channel registration could not be linked to a channel declaration using deterministic same-source evidence.",
                    registration.RuleId,
                    CombinedDependencyPathClassifications.NeedsReviewStaticPath));
            }
        }

        foreach (var gapFact in FactsOfTypes(facts, FactTypes.AnalysisGap)
            .Where(fact => fact.RuleId.StartsWith("legacy.remoting.", StringComparison.Ordinal))
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal))
        {
            var code = CombinedDependencyReporter.FirstValue(gapFact.Properties, "classification", "gapKind", "reason") ?? "RemotingAnalysisGap";
            graph.Gaps.Add(RemotingGap(
                gapFact,
                code,
                $"Remoting analysis gap preserved from `{gapFact.RuleId}`.",
                RuleIds.LegacyFlowGapPropagation,
                CombinedDependencyPathClassifications.AnalysisGap));
        }
    }

    private static void AddRemotingAvailabilityGaps(EvidenceGraph graph, CombinedReadResult read)
    {
        foreach (var source in read.Sources.OrderBy(source => source.Label, StringComparer.Ordinal).ThenBy(source => source.SourceIndexId, StringComparer.Ordinal))
        {
            if (!IsCSharpSource(source))
            {
                continue;
            }

            if (read.Facts.Any(fact => fact.SourceIndexId == source.SourceIndexId
                && (IsRemotingFact(fact) || fact.FactType == FactTypes.AnalysisGap && fact.RuleId.StartsWith("legacy.remoting.", StringComparison.Ordinal))))
            {
                continue;
            }

            if (SourceSupportsRemotingExtraction(source))
            {
                graph.Gaps.Add(new CombinedPathGap(
                    $"gap:legacy-remoting:none:{source.SourceIndexId}",
                    "NoRemotingEvidenceFound",
                    CombinedDependencyPathClassifications.NoBackendEvidence,
                    "No Remoting evidence found under available Remoting extractor coverage; this does not prove Remoting is unused at runtime.",
                    source.SourceIndexId,
                    source.Label,
                    null,
                    null,
                    RuleIds.LegacyFlowInputAvailability,
                    EvidenceTiers.Tier4Unknown,
                    null,
                    null,
                    "legacy-remoting",
                    source.CommitSha,
                    source.ScannerVersion,
                    "source-manifest"));
            }
            else
            {
                graph.Gaps.Add(new CombinedPathGap(
                    $"gap:legacy-remoting:schema:{source.SourceIndexId}",
                    "SchemaMissing",
                    CombinedDependencyPathClassifications.AnalysisGap,
                    "Remoting extractor availability could not be proven from this index; absence is an availability gap, not clean absence.",
                    source.SourceIndexId,
                    source.Label,
                    null,
                    null,
                    RuleIds.LegacyFlowInputAvailability,
                    EvidenceTiers.Tier4Unknown,
                    null,
                    null,
                    "legacy-remoting",
                    source.CommitSha,
                    source.ScannerVersion,
                    "source-manifest"));
            }
        }
    }

    private static void AddProjectionEdge(
        EvidenceGraph graph,
        CombinedFactRow projection,
        IReadOnlyDictionary<string, CombinedFactRow> factsBySourceOriginalId,
        IReadOnlyDictionary<string, CombinedDependencySurfaceRow[]> surfacesByKind)
    {
        var handlerSymbol = projection.SourceSymbol ?? CombinedDependencyReporter.FirstValue(projection.Properties, "handlerSymbolId", "handlerName");
        var surfaceKind = CombinedDependencyReporter.FirstValue(projection.Properties, "terminalSurfaceKind");
        if (string.IsNullOrWhiteSpace(handlerSymbol) || string.IsNullOrWhiteSpace(surfaceKind))
        {
            return;
        }

        var source = graph.GetOrAddSymbolNode(projection.SourceIndexId, projection.SourceLabel, handlerSymbol!, projection.FilePath, projection.StartLine, projection.EndLine, projection.RuleId, projection.EvidenceTier);
        GraphNode terminal;
        var terminalHash = CombinedDependencyReporter.FirstValue(projection.Properties, "terminalSurfaceNameHash");
        if (surfacesByKind.TryGetValue(surfaceKind!, out var candidates) && !string.IsNullOrWhiteSpace(terminalHash))
        {
            var matched = candidates.FirstOrDefault(surface => string.Equals(Hash(surface.DisplayName, 32), terminalHash, StringComparison.Ordinal));
            terminal = matched is null ? ToProjectionTerminalNode(projection, surfaceKind!, terminalHash) : ToSurfaceNode(matched);
        }
        else
        {
            terminal = ToProjectionTerminalNode(projection, surfaceKind!, terminalHash);
        }

        graph.AddNode(terminal);
        if (HasExistingNonProjectionPath(graph, source.NodeId, terminal.NodeId, maxDepth: 12))
        {
            return;
        }

        graph.AddEdge(new GraphEdge(
            $"legacy-projection:{projection.CombinedFactId}:{terminal.NodeId}",
            projection.FactType == FactTypes.WinFormsHandlerFlowProjected ? "winforms-handler-flow-projection" : "webforms-event-flow-projection",
            source.NodeId,
            terminal.NodeId,
            "EvidenceEdge",
            RuleIds.LegacyFlowStaticTraversal,
            projection.EvidenceTier,
            SupportingFacts(projection, factsBySourceOriginalId),
            [],
            SafePath(projection.FilePath),
            projection.StartLine,
            projection.EndLine));
    }

    private static void AddHandlerOwnedCallProjectionEdges(
        EvidenceGraph graph,
        CombinedFactRow projection,
        IReadOnlyDictionary<string, CombinedFactRow> factsBySourceOriginalId)
    {
        if (projection.FactType != FactTypes.WebFormsEventFlowProjected)
        {
            return;
        }

        var supportingIds = SplitList(CombinedDependencyReporter.FirstValue(projection.Properties, "supportingFactIds"))
            .ToHashSet(StringComparer.Ordinal);
        var handlers = supportingIds
            .Select(id => factsBySourceOriginalId.GetValueOrDefault(SourceFactKey(projection.SourceIndexId, id)))
            .Where(fact => fact?.FactType == FactTypes.WebFormsHandlerResolved)
            .Cast<CombinedFactRow>()
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal)
            .ToArray();
        if (handlers.Length != 1)
        {
            return;
        }

        var handler = handlers[0];
        var handlerSymbol = HandlerSymbol(handler);
        if (string.IsNullOrWhiteSpace(handlerSymbol)
            || !string.Equals(projection.SourceSymbol, handlerSymbol, StringComparison.Ordinal))
        {
            return;
        }

        var source = graph.GetOrAddSymbolNode(
            handler.SourceIndexId,
            handler.SourceLabel,
            handlerSymbol,
            handler.FilePath,
            handler.StartLine,
            handler.EndLine,
            handler.RuleId,
            handler.EvidenceTier);
        foreach (var edgeId in SplitList(CombinedDependencyReporter.FirstValue(projection.Properties, "supportingEdgeIds")))
        {
            if (!supportingIds.Contains(edgeId)
                || !factsBySourceOriginalId.TryGetValue(SourceFactKey(projection.SourceIndexId, edgeId), out var call)
                || call.FactType != FactTypes.CallEdge
                || string.IsNullOrWhiteSpace(call.SourceSymbol)
                || string.IsNullOrWhiteSpace(call.TargetSymbol)
                || string.Equals(call.SourceSymbol, handlerSymbol, StringComparison.Ordinal))
            {
                continue;
            }

            var target = call.EvidenceTier == EvidenceTiers.Tier1Semantic
                ? graph.GetOrAddSymbolNode(
                    call.SourceIndexId,
                    call.SourceLabel,
                    call.TargetSymbol,
                    call.FilePath,
                    call.StartLine,
                    call.EndLine,
                    call.RuleId,
                    call.EvidenceTier)
                : ToHandlerCallProjectionNode(call);
            graph.AddNode(target);
            if (source.NodeId == target.NodeId || HasExistingNonProjectionPath(graph, source.NodeId, target.NodeId, maxDepth: 1))
            {
                continue;
            }

            graph.AddEdge(new GraphEdge(
                $"legacy-handler-call:{projection.CombinedFactId}:{call.CombinedFactId}",
                "webforms-handler-call-support-projection",
                source.NodeId,
                target.NodeId,
                "EvidenceEdge",
                RuleIds.LegacyFlowStaticTraversal,
                MaxEvidenceTier(projection.EvidenceTier, call.EvidenceTier),
                SupportingFacts(projection, factsBySourceOriginalId)
                    .Append(handler.CombinedFactId)
                    .Append(call.CombinedFactId)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray(),
                [call.CombinedFactId],
                SafePath(call.FilePath),
                call.StartLine,
                call.EndLine));
        }
    }

    private static GraphNode ToHandlerCallProjectionNode(CombinedFactRow call)
    {
        var targetHash = Hash(call.TargetSymbol ?? call.CombinedFactId, 16);
        return new GraphNode(
            $"handler-call-target:{call.CombinedFactId}:{targetHash}",
            "SymbolCandidate",
            $"call-target-candidate:{targetHash}",
            call.SourceIndexId,
            SafeSourceLabel(call.SourceLabel),
            call.ScanId,
            call.CommitSha,
            null,
            call.CombinedFactId,
            call.RuleId,
            call.EvidenceTier,
            SafePath(call.FilePath),
            call.StartLine,
            call.EndLine,
            SurfaceKind: null,
            SurfaceName: null,
            HttpMethod: null,
            NormalizedPathKey: null,
            OperationName: null,
            TableName: null,
            ColumnNames: null,
            SourceKind: "projection",
            ShapeHash: targetHash,
            TextHash: null,
            TextLength: null,
            PackageName: null,
            ConfigKey: null);
    }

    private static GraphNode ToWebFormsRootNode(CombinedFactRow fact)
    {
        var handlerName = CombinedDependencyReporter.FirstValue(fact.Properties, "handlerName") ?? fact.ContractElement ?? fact.TargetSymbol ?? "handler";
        var eventName = CombinedDependencyReporter.FirstValue(fact.Properties, "eventName") ?? "event";
        var controlId = CombinedDependencyReporter.FirstValue(fact.Properties, "controlId") ?? "control";
        var page = CombinedDependencyReporter.FirstValue(fact.Properties, "markupFile", "pageTypeName") ?? fact.SourceSymbol ?? "page";
        var isLifecycle = IsWebFormsLifecycle(handlerName);
        var label = isLifecycle
            ? $"webforms-lifecycle {SafeDisplay(handlerName)}"
            : $"webforms-event {SafeDisplay(page)}/{SafeDisplay(controlId)}/{SafeDisplay(eventName)}";
        return new GraphNode(
            FactNodeId(fact.CombinedFactId),
            isLifecycle ? "webforms-lifecycle" : "webforms-event",
            label,
            fact.SourceIndexId,
            SafeSourceLabel(fact.SourceLabel),
            fact.ScanId,
            fact.CommitSha,
            HandlerSymbol(fact),
            fact.CombinedFactId,
            RuleIds.LegacyFlowRootSelection,
            fact.EvidenceTier,
            SafePath(fact.FilePath),
            fact.StartLine,
            fact.EndLine,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null);
    }

    private static GraphNode ToWinFormsRootNode(CombinedFactRow fact)
    {
        var handlerName = CombinedDependencyReporter.FirstValue(fact.Properties, "handlerName") ?? fact.ContractElement ?? fact.TargetSymbol ?? "handler";
        var eventName = CombinedDependencyReporter.FirstValue(fact.Properties, "eventName") ?? "event";
        var controlId = CombinedDependencyReporter.FirstValue(fact.Properties, "controlId") ?? "control";
        var form = CombinedDependencyReporter.FirstValue(fact.Properties, "formTypeName") ?? fact.SourceSymbol ?? "form";
        var label = $"winforms-event {SafeDisplay(form)}/{SafeDisplay(controlId)}/{SafeDisplay(eventName)}";
        return new GraphNode(
            FactNodeId(fact.CombinedFactId),
            "winforms-event",
            label,
            fact.SourceIndexId,
            SafeSourceLabel(fact.SourceLabel),
            fact.ScanId,
            fact.CommitSha,
            HandlerSymbol(fact),
            fact.CombinedFactId,
            RuleIds.LegacyFlowRootSelection,
            fact.EvidenceTier,
            SafePath(fact.FilePath),
            fact.StartLine,
            fact.EndLine,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null);
    }

    private static GraphNode ToWcfClientNode(CombinedFactRow fact)
    {
        var label = SafeDisplay(fact.TargetSymbol ?? fact.ContractElement ?? "wcf-client") ?? "wcf-client";
        return new GraphNode(
            FactNodeId(fact.CombinedFactId),
            "wcf-client",
            label,
            fact.SourceIndexId,
            SafeSourceLabel(fact.SourceLabel),
            fact.ScanId,
            fact.CommitSha,
            fact.TargetSymbol,
            fact.CombinedFactId,
            fact.RuleId,
            fact.EvidenceTier,
            SafePath(fact.FilePath),
            fact.StartLine,
            fact.EndLine,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null);
    }

    private static GraphNode ToWcfOperationSurfaceNode(CombinedFactRow fact)
    {
        var operationName = CombinedDependencyReporter.FirstValue(fact.Properties, "normalizedOperationName", "operationName")
            ?? fact.ContractElement
            ?? fact.TargetSymbol
            ?? "operation";
        var safeOperation = SafeDisplay(operationName);
        return new GraphNode(
            SurfaceNodeId(fact.CombinedFactId),
            "wcf-operation",
            $"wcf-operation:{safeOperation}",
            fact.SourceIndexId,
            SafeSourceLabel(fact.SourceLabel),
            fact.ScanId,
            fact.CommitSha,
            fact.TargetSymbol,
            fact.CombinedFactId,
            fact.RuleId,
            fact.EvidenceTier,
            SafePath(fact.FilePath),
            fact.StartLine,
            fact.EndLine,
            "wcf-operation",
            safeOperation,
            null,
            null,
            safeOperation,
            null,
            null,
            null,
            CombinedDependencyReporter.FirstValue(fact.Properties, "mappingHash", "metadataHash"),
            null,
            null,
            null,
            null);
    }

    private static GraphNode? ToLegacyDataSurfaceNode(CombinedFactRow fact)
    {
        var descriptor = LegacyDataModelDescriptorProjection.TryProject(ToSurfaceProjectionInput(fact));
        if (descriptor is null)
        {
            return null;
        }

        return new GraphNode(
            SurfaceNodeId(fact.CombinedFactId),
            "legacy-data",
            descriptor.DisplayName,
            fact.SourceIndexId,
            SafeSourceLabel(fact.SourceLabel),
            fact.ScanId,
            fact.CommitSha,
            fact.TargetSymbol ?? fact.SourceSymbol,
            fact.CombinedFactId,
            fact.RuleId,
            fact.EvidenceTier,
            SafePath(fact.FilePath),
            fact.StartLine,
            fact.EndLine,
            "legacy-data",
            descriptor.DisplayName,
            null,
            null,
            descriptor.MetadataFormat,
            descriptor.DisplayClearance ? descriptor.ContainerName : null,
            null,
            descriptor.SourceArtifactType,
            descriptor.StableModelKey ?? descriptor.DisplayNameHash,
            descriptor.DisplayNameHash,
            CombinedDependencyReporter.FirstValue(fact.Properties, "textLength"),
            null,
            null,
            SurfaceSubtype: "data-model",
            Limitations: descriptor.Limitations);
    }

    private static CombinedSurfaceFactInput ToSurfaceProjectionInput(CombinedFactRow fact)
    {
        return new CombinedSurfaceFactInput(
            fact.CombinedFactId,
            fact.SourceIndexId,
            fact.SourceLabel,
            fact.OriginalFactId,
            fact.ScanId,
            fact.CommitSha,
            fact.FactType,
            fact.RuleId,
            fact.EvidenceTier,
            fact.FilePath,
            fact.StartLine,
            fact.EndLine,
            fact.Properties,
            fact.ExtractorVersion,
            fact.SourceSymbol,
            fact.TargetSymbol);
    }

    private static GraphNode ToProjectionTerminalNode(CombinedFactRow fact, string surfaceKind, string? terminalHash)
    {
        var safeKind = LegacyTerminalSurfaceKinds.Contains(surfaceKind) ? surfaceKind : "dependency-surface";
        var display = string.IsNullOrWhiteSpace(terminalHash) ? $"{safeKind}:projection:{Hash(fact.CombinedFactId, 16)}" : $"{safeKind}:hash:{terminalHash}";
        return new GraphNode(
            $"projection:{fact.CombinedFactId}:{Hash(display, 16)}",
            safeKind switch
            {
                "wcf-operation" => "wcf-operation",
                "asmx-service" => "asmx-service",
                "asmx-operation" => "asmx-operation",
                "asmx-client" => "asmx-client",
                "asmx-config" => "asmx-config",
                "asmx-metadata" => "asmx-metadata",
                "remoting-endpoint" => "remoting-endpoint",
                "remoting-registration" => "remoting-registration",
                "remoting-channel" => "remoting-channel",
                "remoting-object" => "remoting-object",
                "remoting-api" => "remoting-api",
                "legacy-data" => "legacy-data",
                "sql-query" => "SqlSurface",
                "http-client" => "HttpClientSurface",
                _ => "DependencySurface"
            },
            display,
            fact.SourceIndexId,
            SafeSourceLabel(fact.SourceLabel),
            fact.ScanId,
            fact.CommitSha,
            null,
            fact.CombinedFactId,
            fact.RuleId,
            fact.EvidenceTier,
            SafePath(fact.FilePath),
            fact.StartLine,
            fact.EndLine,
            safeKind,
            display,
            null,
            null,
            null,
            null,
            null,
            "projection",
            terminalHash,
            null,
            null,
            null,
            null);
    }

    private static IReadOnlyList<string> SupportingFacts(CombinedFactRow fact, IReadOnlyDictionary<string, CombinedFactRow> factsBySourceOriginalId)
    {
        return SplitList(CombinedDependencyReporter.FirstValue(fact.Properties, "supportingFactIds"))
            .Select(id => factsBySourceOriginalId.TryGetValue(SourceFactKey(fact.SourceIndexId, id), out var supporting) ? supporting.CombinedFactId : id)
            .Append(fact.CombinedFactId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<string> RemotingSupportingFacts(CombinedFactRow fact, IReadOnlyDictionary<string, CombinedFactRow> factsBySourceOriginalId)
    {
        return ParseRemotingSupportingFactIds(fact, out var malformed)
            .Select(id => factsBySourceOriginalId.TryGetValue(SourceFactKey(fact.SourceIndexId, id), out var supporting) ? supporting.CombinedFactId : id)
            .Append(fact.CombinedFactId)
            .Append(malformed ? $"malformed-supportingFactIds:{Hash(fact.CombinedFactId, 12)}" : null)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
    }

    private static IEnumerable<string> LegacyDataAttachmentSymbols(CombinedFactRow fact)
    {
        return new[]
            {
                fact.SourceSymbol,
                fact.TargetSymbol,
                CombinedDependencyReporter.FirstValue(fact.Properties, "typeName", "entityName", "generatedTypeName", "generatedSymbol", "tableAdapterTypeName")
            }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal);
    }

    private static string? HandlerSymbol(CombinedFactRow fact)
    {
        return CombinedDependencyReporter.FirstValue(fact.Properties, "handlerSymbol", "handlerSymbolId")
            ?? fact.TargetSymbol
            ?? fact.ContractElement;
    }

    private static string? UiBindingKey(CombinedFactRow fact)
    {
        var surfaceIdentity = CombinedDependencyReporter.FirstValue(fact.Properties, "surfaceIdentity");
        var controlId = CombinedDependencyReporter.FirstValue(fact.Properties, "controlId");
        var eventName = CombinedDependencyReporter.FirstValue(fact.Properties, "eventName");
        var handlerName = CombinedDependencyReporter.FirstValue(fact.Properties, "handlerName") ?? fact.ContractElement ?? fact.TargetSymbol;
        if (string.IsNullOrWhiteSpace(controlId) || string.IsNullOrWhiteSpace(eventName) || string.IsNullOrWhiteSpace(handlerName))
        {
            return null;
        }

        var surfaceKey = surfaceIdentity
            ?? CombinedDependencyReporter.FirstValue(fact.Properties, "markupFile")
            ?? fact.FilePath;
        return $"{fact.SourceIndexId}\0{surfaceKey}\0{controlId}\0{eventName}\0{handlerName}";
    }

    private static string SourceFactKey(string sourceIndexId, string originalFactId)
    {
        return $"{sourceIndexId}\0{originalFactId}";
    }

    private static bool HasExistingNonProjectionPath(EvidenceGraph graph, string startNodeId, string terminalNodeId, int maxDepth)
    {
        var queue = new Queue<(string NodeId, int Depth)>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { startNodeId };
        queue.Enqueue((startNodeId, 0));

        while (queue.Count > 0)
        {
            var (nodeId, depth) = queue.Dequeue();
            if (nodeId == terminalNodeId && depth > 0)
            {
                return true;
            }

            if (depth >= maxDepth || !graph.Outgoing.TryGetValue(nodeId, out var outgoing))
            {
                continue;
            }

            foreach (var edge in outgoing)
            {
                if (IsLegacyFlowProjectionEdge(edge.EdgeKind))
                {
                    continue;
                }

                if (seen.Add(edge.ToNodeId))
                {
                    queue.Enqueue((edge.ToNodeId, depth + 1));
                }
            }
        }

        return false;
    }

    private static bool IsWebFormsLifecycle(string value)
    {
        return value is "Page_Load" or "Page_Init" or "Page_PreRender" or "Application_Start";
    }

    private static bool IsLegacyDataFact(CombinedFactRow fact)
    {
        return LegacyDataModelDescriptorProjection.IsTerminalLegacyDataDescriptor(ToSurfaceProjectionInput(fact));
    }

    private static bool IsRemotingFact(CombinedFactRow fact)
    {
        return fact.FactType.StartsWith("Remoting", StringComparison.Ordinal)
            || fact.RuleId.StartsWith("legacy.remoting.", StringComparison.Ordinal) && fact.FactType != FactTypes.AnalysisGap;
    }

    private static bool IsCSharpSource(CombinedReportSource source)
    {
        return string.Equals(source.Language, "csharp", StringComparison.OrdinalIgnoreCase)
            || source.ScannerVersion.Contains("tracemap", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SourceSupportsRemotingExtraction(CombinedReportSource source)
    {
        return string.Equals(source.ScannerVersion, ScannerVersions.TraceMap, StringComparison.Ordinal)
            || source.ScannerVersion.Contains("legacy-remoting", StringComparison.OrdinalIgnoreCase)
            || TryGetTraceMapMilestone(source.ScannerVersion, out var milestone) && milestone >= 16;
    }

    private static bool TryGetTraceMapMilestone(string value, out int milestone)
    {
        milestone = 0;
        const string token = "milestone";
        var index = value.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return false;
        }

        var start = index + token.Length;
        var end = start;
        while (end < value.Length && char.IsDigit(value[end]))
        {
            end++;
        }

        return end > start && int.TryParse(value[start..end], out milestone);
    }

    private static IReadOnlyList<string> SplitList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        return value
            .Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => item.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
    }

    private static void AddSymbolNodeAndAttachment(EvidenceGraph graph, CombinedFactRow fact, string? symbol, string combinedFactId)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return;
        }

        var factNodeId = FactNodeId(combinedFactId);
        var symbolNode = graph.GetOrAddSymbolNode(fact.SourceIndexId, fact.SourceLabel, symbol, fact.FilePath, fact.StartLine, fact.EndLine, fact.RuleId, fact.EvidenceTier);
        if (graph.Nodes.ContainsKey(factNodeId))
        {
            graph.AddEdge(new GraphEdge(
                $"fact-symbol:{combinedFactId}:{symbolNode.NodeId}",
                "fact-attached-to-symbol",
                factNodeId,
                symbolNode.NodeId,
                "EvidenceEdge",
                FactAttachedRuleId,
                fact.EvidenceTier,
                [combinedFactId],
                [],
                SafePath(fact.FilePath),
                fact.StartLine,
                fact.EndLine));
            if (fact.FactType is FactTypes.HttpCallDetected or FactTypes.HttpRouteBinding)
            {
                graph.AddEdge(new GraphEdge(
                    $"symbol-fact:{symbolNode.NodeId}:{combinedFactId}",
                    "fact-attached-to-symbol",
                    symbolNode.NodeId,
                    factNodeId,
                    "EvidenceEdge",
                    FactAttachedRuleId,
                    fact.EvidenceTier,
                    [combinedFactId],
                    [],
                    SafePath(fact.FilePath),
                    fact.StartLine,
                    fact.EndLine));
            }
        }
    }

    private static void AddSymbolReconciliationEdges(EvidenceGraph graph)
    {
        var symbolNodes = graph.SymbolReconciliationGroups();

        foreach (var group in symbolNodes)
        {
            var qualified = group
                .Where(pair => pair.Alias.TypeKey is not null)
                .GroupBy(pair => $"{pair.Alias.TypeKey}\0{pair.Alias.SignatureKey ?? string.Empty}", StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key!, pair => pair.Select(item => item.Node).DistinctBy(node => node.NodeId).ToArray(), StringComparer.Ordinal);
            var allQualified = qualified.Values.SelectMany(nodes => nodes).DistinctBy(node => node.NodeId).ToArray();
            var bare = group
                .Where(pair => pair.Alias.TypeKey is null)
                .Select(pair => pair.Node)
                .DistinctBy(node => node.NodeId)
                .ToArray();

            foreach (var pair in group.Where(pair => pair.Alias.TypeKey is not null))
            {
                if (!qualified.TryGetValue($"{pair.Alias.TypeKey}\0{pair.Alias.SignatureKey ?? string.Empty}", out var sameType))
                {
                    continue;
                }

                foreach (var target in sameType)
                {
                    AddSymbolReconciliationEdge(graph, pair.Node, target);
                }
            }

            var signedQualifiedByType = group
                .Where(pair => pair.Alias.TypeKey is not null && pair.Alias.SignatureKey is not null)
                .GroupBy(pair => pair.Alias.TypeKey, StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key!, pair => pair.Select(item => item.Node).DistinctBy(node => node.NodeId).ToArray(), StringComparer.Ordinal);
            foreach (var unsigned in group.Where(pair => pair.Alias.TypeKey is not null && pair.Alias.SignatureKey is null))
            {
                if (!signedQualifiedByType.TryGetValue(unsigned.Alias.TypeKey!, out var signedSameType) || signedSameType.Length != 1)
                {
                    continue;
                }

                AddSymbolReconciliationEdge(graph, unsigned.Node, signedSameType[0]);
                AddSymbolReconciliationEdge(graph, signedSameType[0], unsigned.Node);
            }

            if (bare.Length == 0 || allQualified.Length != 1)
            {
                continue;
            }

            foreach (var bareNode in bare)
            {
                AddSymbolReconciliationEdge(graph, allQualified[0], bareNode);
                AddSymbolReconciliationEdge(graph, bareNode, allQualified[0]);
            }
        }
    }

    private static void AddSymbolReconciliationEdge(EvidenceGraph graph, GraphNode from, GraphNode to)
    {
        if (from.NodeId == to.NodeId || from.SourceIndexId != to.SourceIndexId)
        {
            return;
        }

        graph.AddEdge(new GraphEdge(
            $"symbol-reconciliation:{from.NodeId}:{to.NodeId}",
            "symbol-reconciliation",
            from.NodeId,
            to.NodeId,
            "EvidenceEdge",
            SymbolReconciliationRuleId,
            EvidenceTiers.Tier3SyntaxOrTextual,
            [],
            [],
            from.FilePath ?? to.FilePath,
            from.StartLine ?? to.StartLine,
            from.EndLine ?? to.EndLine));
    }

    private static void AddProjectlessVisualBasicReceiverBridgeEdges(
        EvidenceGraph graph,
        IReadOnlyList<CombinedFactRow> facts)
    {
        var syntaxCalls = FactsOfTypes(facts, FactTypes.CallEdge)
            .Where(fact => fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph
                && string.Equals(CombinedDependencyReporter.FirstValue(fact.Properties, "callKind"), "SyntaxInvocation", StringComparison.Ordinal)
                && (!string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "receiverName"))
                    || string.Equals(CombinedDependencyReporter.FirstValue(fact.Properties, "receiverTypeResolution"),
                        "inline-object-creation-syntax", StringComparison.Ordinal))
                && !IsVisualBasicExplicitSelfReceiver(CombinedDependencyReporter.FirstValue(fact.Properties, "receiverName"))
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "calleeName")))
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal)
            .ToArray();
        if (syntaxCalls.Length == 0)
        {
            return;
        }

        var creations = FactsOfTypes(facts, FactTypes.CallEdge)
            .Where(fact => fact.FactType == FactTypes.CallEdge
                && IsSupportedVisualBasicReceiverCreation(fact)
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "assignedTo"))
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "calleeContainingType", "calleeName")))
            .ToArray();
        var declarations = FactsOfTypes(facts, FactTypes.MethodDeclared)
            .Where(fact => fact.FactType == FactTypes.MethodDeclared
                && fact.RuleId == RuleIds.VisualBasicSemanticDeclarations
                && fact.EvidenceTier == EvidenceTiers.Tier1Semantic
                && !string.IsNullOrWhiteSpace(fact.TargetSymbol)
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "containingType"))
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "methodName")))
            .ToArray();
        var syntaxDeclarations = FactsOfTypes(facts, FactTypes.MethodDeclared)
            .Where(fact => fact.FactType == FactTypes.MethodDeclared
                && fact.RuleId == RuleIds.VisualBasicSyntaxDeclarations
                && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "containingType"))
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "methodName", "name")))
            .ToArray();
        var fieldDeclarations = FactsOfTypes(facts, FactTypes.FieldDeclared)
            .Where(fact => fact.FactType == FactTypes.FieldDeclared
                && fact.RuleId == RuleIds.VisualBasicSyntaxDeclarations
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "containingType"))
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "fieldName")))
            .ToArray();
        var syntaxTypeDeclarations = FactsOfTypes(facts, FactTypes.TypeDeclared)
            .Where(fact => fact.FactType == FactTypes.TypeDeclared
                && fact.RuleId == RuleIds.VisualBasicSyntaxDeclarations
                && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "name", "qualifiedName")))
            .ToArray();
        var receiverBodyFacts = FactsOfTypes(facts, FactTypes.CallEdge, FactTypes.MethodInvoked, FactTypes.ObjectCreated, FactTypes.PropertyAccessed)
            .Where(fact => IsVisualBasicReceiverBodyFact(fact)
                && VisualBasicQualifiedMemberKey(fact.SourceSymbol) is not null)
            .Select(fact => new { Fact = fact, Member = VisualBasicQualifiedMemberKey(fact.SourceSymbol)!.Value })
            .GroupBy(item => $"{item.Fact.SourceIndexId}\0{item.Member.Type}\0{item.Member.Name}\0{item.Member.Arity}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Fact).OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);

        foreach (var call in syntaxCalls)
        {
            var projectionNode = ToHandlerCallProjectionNode(call);
            GraphNode bridgeSource;
            if (graph.Nodes.TryGetValue(projectionNode.NodeId, out var retainedProjection))
            {
                bridgeSource = retainedProjection;
            }
            else if (!string.IsNullOrWhiteSpace(call.SourceSymbol)
                && graph.Nodes.TryGetValue(SymbolNodeId(call.SourceIndexId, call.SourceSymbol), out var retainedCaller))
            {
                // Once a projectless receiver bridge reaches a syntax method,
                // continue through receiver calls in that method from its
                // canonical source node. Those downstream calls are not owned
                // directly by the original Web Forms handler projection.
                bridgeSource = retainedCaller;
            }
            else
            {
                AddProjectlessVisualBasicReceiverBridgeGap(
                    graph,
                    call,
                    "ProjectlessVisualBasicReceiverSourceUnavailable",
                    "The syntax-only VB invocation was retained, but neither its handler-call projection nor its canonical caller node was available in the bounded graph input.",
                    "call-source-unavailable",
                    0,
                    [call.CombinedFactId]);
                continue;
            }
            if (!int.TryParse(CombinedDependencyReporter.FirstValue(call.Properties, "argumentCount"), out var argumentCount))
            {
                AddProjectlessVisualBasicReceiverBridgeGap(
                    graph,
                    call,
                    "ProjectlessVisualBasicReceiverArgumentCountUnavailable",
                    "The syntax-only VB invocation did not retain a usable argument count, so no type/name/arity bridge was attempted.",
                    "argument-count-unavailable",
                    0,
                    [call.CombinedFactId],
                    bridgeSource.NodeId);
                continue;
            }

            var receiverName = CombinedDependencyReporter.FirstValue(call.Properties, "receiverName") ?? string.Empty;
            var explicitlyQualifiedField = receiverName.StartsWith("Me.", StringComparison.OrdinalIgnoreCase)
                || receiverName.StartsWith("MyBase.", StringComparison.OrdinalIgnoreCase);
            var explicitlyQualifiedBaseField = receiverName.StartsWith("MyBase.", StringComparison.OrdinalIgnoreCase);
            var receiverLookupName = receiverName.Split('.').Last();
            var memberReceiverCreations = explicitlyQualifiedField
                ? []
                : creations
                .Where(creation => creation.SourceIndexId == call.SourceIndexId
                    && string.Equals(creation.FilePath, call.FilePath, StringComparison.OrdinalIgnoreCase)
                    && SameVisualBasicContainingMember(creation.SourceSymbol, creation.Properties, call.SourceSymbol, call.Properties)
                    && creation.StartLine <= call.StartLine
                    && IsVisualBasicReceiverCreationInScope(creation.Properties, call.StartLine, call.EndLine)
                    && string.Equals(CombinedDependencyReporter.FirstValue(creation.Properties, "assignedTo"), receiverLookupName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(creation => creation.StartLine)
                .ThenBy(creation => creation.CombinedFactId, StringComparer.Ordinal)
                .ToArray();
            var receiverCreations = memberReceiverCreations.Length > 0
                ? memberReceiverCreations
                : creations
                    .Where(creation => IsMatchingVisualBasicReceiverFieldCreation(creation, call, receiverLookupName, fieldDeclarations))
                    .OrderBy(creation => creation.StartLine)
                    .ThenBy(creation => creation.CombinedFactId, StringComparer.Ordinal)
                    .ToArray();
            var explicitReceiverType = NormalizeVisualBasicTypeName(
                CombinedDependencyReporter.FirstValue(call.Properties, "receiverType"));
            var typedReceiver = receiverCreations.Length == 0 && !string.IsNullOrWhiteSpace(explicitReceiverType)
                ? new VisualBasicReceiverProvenance(explicitReceiverType, [call])
                : null;
            var qualifiedTypeReceivers = receiverCreations.Length == 0 && typedReceiver is null
                ? FindExactVisualBasicQualifiedTypeReceivers(receiverName, syntaxTypeDeclarations)
                : [];
            var declaredFieldReceivers = receiverCreations.Length == 0 && typedReceiver is null && qualifiedTypeReceivers.Length == 0
                ? FindVisualBasicDeclaredFieldReceivers(call, receiverLookupName, explicitlyQualifiedBaseField, syntaxTypeDeclarations, fieldDeclarations)
                : [];
            if (receiverCreations.Length == 0 && typedReceiver is null && qualifiedTypeReceivers.Length == 0 && declaredFieldReceivers.Length == 0)
            {
                AddProjectlessVisualBasicReceiverBridgeGap(
                    graph,
                    call,
                    "ProjectlessVisualBasicReceiverCreationUnavailable",
                    "No retained syntax or semantic VB object creation, explicit caller parameter/local/field receiver type, exact qualified VB type, or uniquely declared typed field on the caller type or its retained base-type chain associates the invocation receiver with a type.",
                    "receiver-provenance-unavailable",
                    0,
                    [call.CombinedFactId],
                    bridgeSource.NodeId);
                continue;
            }

            if (receiverCreations.Length > 1 || qualifiedTypeReceivers.Length > 1 || declaredFieldReceivers.Length > 1)
            {
                AddProjectlessVisualBasicReceiverBridgeGap(
                    graph,
                    call,
                    "ProjectlessVisualBasicReceiverCreationAmbiguous",
                    "Multiple retained object creations, exact qualified types, or declared typed fields can own the syntax-only invocation receiver; TraceMap did not choose a target.",
                    "receiver-provenance-ambiguous",
                    receiverCreations.Length + qualifiedTypeReceivers.Length + declaredFieldReceivers.Length,
                    receiverCreations.Select(fact => fact.CombinedFactId)
                        .Concat(qualifiedTypeReceivers.SelectMany(candidate => candidate.Evidence.Select(fact => fact.CombinedFactId)))
                        .Concat(declaredFieldReceivers.SelectMany(candidate => candidate.Evidence.Select(fact => fact.CombinedFactId)))
                        .Append(call.CombinedFactId),
                    bridgeSource.NodeId);
                continue;
            }

            var receiverEvidence = receiverCreations.Length == 1
                ? new VisualBasicReceiverProvenance(
                    NormalizeVisualBasicTypeName(CombinedDependencyReporter.FirstValue(receiverCreations[0].Properties, "calleeContainingType", "calleeName")),
                    [receiverCreations[0]])
                : typedReceiver
                    ?? (qualifiedTypeReceivers.Length == 1
                        ? qualifiedTypeReceivers[0]
                        : declaredFieldReceivers[0]);
            var createdType = receiverEvidence.TypeName;
            var methodName = CombinedDependencyReporter.FirstValue(call.Properties, "calleeName")!;
            if (string.IsNullOrWhiteSpace(createdType))
            {
                continue;
            }

            var semanticCandidates = declarations
                .Where(declaration => VisualBasicTypeMatches(VisualBasicContainingType(declaration), createdType)
                    && string.Equals(CombinedDependencyReporter.FirstValue(declaration.Properties, "methodName"), methodName, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(CombinedDependencyReporter.FirstValue(declaration.Properties, "parameterCount"), out var parameterCount)
                    && parameterCount == argumentCount)
                .OrderBy(declaration => declaration.CombinedFactId, StringComparer.Ordinal)
                .ToArray();
            var semanticReceiverIdentity = ResolveUniqueVisualBasicReceiverTypeIdentity(semanticCandidates, createdType);
            var semanticTargets = semanticReceiverIdentity is null
                ? []
                : semanticCandidates.Where(declaration =>
                    declaration.SourceIndexId == semanticReceiverIdentity.Value.SourceIndexId
                    && string.Equals(VisualBasicContainingType(declaration), semanticReceiverIdentity.Value.TypeName, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            if (semanticCandidates.Length > 0 && semanticReceiverIdentity is null)
            {
                AddProjectlessVisualBasicReceiverBridgeGap(
                    graph,
                    call,
                    "ProjectlessVisualBasicReceiverTargetAmbiguous",
                    "A syntax-only invocation receiver discovered multiple semantic VB type identities by simple name. Simple names cannot authorize a member join, so TraceMap did not choose a target.",
                    "semantic-type-identity-ambiguous",
                    semanticCandidates.Length,
                    semanticCandidates.Select(fact => fact.CombinedFactId)
                        .Concat(receiverEvidence.Evidence.Select(fact => fact.CombinedFactId)).Append(call.CombinedFactId),
                    bridgeSource.NodeId);
                continue;
            }
            if (semanticTargets.Length > 1)
            {
                AddProjectlessVisualBasicReceiverBridgeGap(
                    graph,
                    call,
                    "ProjectlessVisualBasicReceiverTargetAmbiguous",
                    "A syntax-only invocation receiver matched multiple semantic VB method declarations by type, method name, and argument count; TraceMap did not choose a target.",
                    "semantic-target-ambiguous",
                    semanticTargets.Length,
                    semanticTargets.Select(fact => fact.CombinedFactId)
                        .Concat(receiverEvidence.Evidence.Select(fact => fact.CombinedFactId)).Append(call.CombinedFactId),
                    bridgeSource.NodeId);
                continue;
            }

            CombinedFactRow target;
            GraphNode targetNode;
            string bridgeEvidenceTier;
            IReadOnlyList<string> targetBodyEvidenceIds = [];
            if (semanticTargets.Length == 1)
            {
                target = semanticTargets[0];
                targetNode = graph.GetOrAddSymbolNode(
                    target.SourceIndexId,
                    target.SourceLabel,
                    target.TargetSymbol!,
                    target.FilePath,
                    target.StartLine,
                    target.EndLine,
                    target.RuleId,
                    target.EvidenceTier);
                bridgeEvidenceTier = EvidenceTiers.Tier2Structural;
            }
            else
            {
                var syntaxIdentityCandidates = syntaxDeclarations
                    .Where(declaration => VisualBasicTypeMatches(VisualBasicContainingType(declaration), createdType)
                        && string.Equals(CombinedDependencyReporter.FirstValue(declaration.Properties, "methodName", "name"), methodName, StringComparison.OrdinalIgnoreCase)
                        && (!int.TryParse(CombinedDependencyReporter.FirstValue(declaration.Properties, "parameterCount"), out var declarationParameterCount)
                            || declarationParameterCount == argumentCount))
                    .OrderBy(declaration => declaration.CombinedFactId, StringComparer.Ordinal)
                    .ToArray();
                var syntaxReceiverIdentity = ResolveUniqueVisualBasicReceiverTypeIdentity(syntaxIdentityCandidates, createdType);
                var syntaxCandidates = (syntaxReceiverIdentity is null
                        ? []
                        : syntaxIdentityCandidates.Where(declaration =>
                            declaration.SourceIndexId == syntaxReceiverIdentity.Value.SourceIndexId
                            && string.Equals(VisualBasicContainingType(declaration), syntaxReceiverIdentity.Value.TypeName, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                var signatureCandidates = FilterVisualBasicExplicitArgumentTypes(
                    call,
                    syntaxCandidates,
                    syntaxTypeDeclarations);
                var signatureIdentities = signatureCandidates
                    .GroupBy(VisualBasicSyntaxMemberIdentity, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (signatureIdentities.Length > 1)
                {
                    AddProjectlessVisualBasicReceiverBridgeGap(
                        graph,
                        call,
                        "ProjectlessVisualBasicReceiverTargetAmbiguous",
                        "The receiver type, method name, arity, and retained argument types still matched multiple distinct syntax method signatures; TraceMap did not use body availability to choose an overload.",
                        "syntax-signature-ambiguous",
                        signatureIdentities.Length,
                        signatureCandidates.Select(candidate => candidate.CombinedFactId)
                            .Concat(receiverEvidence.Evidence.Select(fact => fact.CombinedFactId)).Append(call.CombinedFactId),
                        bridgeSource.NodeId);
                    continue;
                }
                var syntaxTargets = signatureCandidates
                    .Select(declaration => new
                    {
                        Declaration = declaration,
                        BodyFacts = VisualBasicBodyFactsForDeclaration(
                            declaration,
                            receiverBodyFacts.GetValueOrDefault($"{declaration.SourceIndexId}\0{VisualBasicContainingType(declaration)}\0{methodName}\0{argumentCount}", []))
                    })
                    // The declaration itself does not retain overload arity in older
                    // syntax artifacts. Require the exact arity-bearing member node
                    // emitted by call-shaped body evidence before joining it.
                    .Select(candidate => new
                    {
                        candidate.Declaration,
                        candidate.BodyFacts,
                        BodySymbols = candidate.BodyFacts.Select(fact => fact.SourceSymbol!)
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                    })
                    .Where(candidate => candidate.BodySymbols.Length == 1
                        && graph.Nodes.ContainsKey(SymbolNodeId(candidate.Declaration.SourceIndexId, candidate.BodySymbols[0])))
                    .OrderBy(candidate => candidate.Declaration.CombinedFactId, StringComparer.Ordinal)
                    .ToArray();
                if (syntaxIdentityCandidates.Length > 0 && syntaxReceiverIdentity is null)
                {
                    AddProjectlessVisualBasicReceiverBridgeGap(
                        graph,
                        call,
                        "ProjectlessVisualBasicReceiverTargetAmbiguous",
                        "A syntax-only invocation receiver discovered multiple syntax VB type identities by simple name. Simple names cannot authorize a member join, so TraceMap did not choose a target.",
                        "syntax-type-identity-ambiguous",
                        syntaxIdentityCandidates.Length,
                        syntaxIdentityCandidates.Select(fact => fact.CombinedFactId)
                            .Concat(receiverEvidence.Evidence.Select(fact => fact.CombinedFactId)).Append(call.CombinedFactId),
                        bridgeSource.NodeId);
                    continue;
                }
                var syntaxDestinations = syntaxTargets
                    .GroupBy(candidate => VisualBasicSyntaxMemberIdentity(candidate.Declaration), StringComparer.OrdinalIgnoreCase)
                    .Select(group => new
                    {
                        NodeId = SymbolNodeId(group.First().Declaration.SourceIndexId, group.First().BodySymbols[0]),
                        Candidates = group.ToArray()
                    })
                    .OrderBy(destination => destination.NodeId, StringComparer.Ordinal)
                    .ToArray();
                if (syntaxDestinations.Length != 1)
                {
                    var noSignatureMatch = syntaxCandidates.Length > 0 && signatureCandidates.Length == 0;
                    var unavailableReason = noSignatureMatch
                        ? "syntax-argument-types-unmatched"
                        : syntaxTargets.Length == 0
                            ? "syntax-body-target-unavailable"
                            : "target-unavailable";
                    AddProjectlessVisualBasicReceiverBridgeGap(
                        graph,
                        call,
                        syntaxDestinations.Length == 0
                            ? "ProjectlessVisualBasicReceiverTargetUnavailable"
                            : "ProjectlessVisualBasicReceiverTargetAmbiguous",
                        syntaxDestinations.Length == 0
                            ? noSignatureMatch
                                ? "The receiver type, method name, and arity matched retained syntax declarations, but the explicit argument types matched none of their parameter signatures or statically proven base/interface types."
                                : "A syntax-only invocation receiver has one retained local object creation or declared field, but neither a unique semantic declaration nor a unique syntax declaration with exact arity-bearing body evidence matched its type and method."
                            : "A syntax-only invocation receiver matched multiple distinct syntax method destinations with exact arity-bearing body evidence; TraceMap did not choose a target.",
                        syntaxDestinations.Length == 0 ? unavailableReason : "syntax-target-ambiguous",
                        noSignatureMatch ? syntaxCandidates.Length : syntaxDestinations.Length,
                        syntaxTargets.Select(candidate => candidate.Declaration.CombinedFactId)
                            .Concat(receiverEvidence.Evidence.Select(fact => fact.CombinedFactId)).Append(call.CombinedFactId),
                        bridgeSource.NodeId);
                    continue;
                }

                var syntaxDestination = syntaxDestinations[0];
                target = syntaxDestination.Candidates[0].Declaration;
                targetNode = graph.Nodes[syntaxDestination.NodeId];
                bridgeEvidenceTier = EvidenceTiers.Tier3SyntaxOrTextual;
                targetBodyEvidenceIds = syntaxDestination.Candidates
                    .SelectMany(candidate => candidate.BodyFacts.Select(fact => fact.CombinedFactId)
                        .Append(candidate.Declaration.CombinedFactId))
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
            }
            graph.AddEdge(new GraphEdge(
                $"projectless-vb-receiver-bridge:{call.CombinedFactId}:{target.CombinedFactId}",
                "projectless-vb-receiver-bridge",
                bridgeSource.NodeId,
                targetNode.NodeId,
                "EvidenceEdge",
                ProjectlessVisualBasicReceiverBridgeRuleId,
                bridgeEvidenceTier,
                new[] { call.CombinedFactId, target.CombinedFactId }
                    .Concat(receiverEvidence.Evidence.Select(fact => fact.CombinedFactId))
                    .Concat(targetBodyEvidenceIds)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray(),
                [],
                SafePath(call.FilePath),
                call.StartLine,
                call.EndLine));
        }
    }

    private static bool IsSupportedVisualBasicReceiverCreation(CombinedFactRow fact)
    {
        var callKind = CombinedDependencyReporter.FirstValue(fact.Properties, "callKind");
        return fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph
                && string.Equals(callKind, "SyntaxObjectCreation", StringComparison.Ordinal)
            || fact.RuleId == RuleIds.VisualBasicSemanticCallGraph
                && fact.EvidenceTier == EvidenceTiers.Tier1Semantic
                && string.Equals(callKind, "SemanticObjectCreation", StringComparison.Ordinal);
    }

    private static void AddProjectlessVisualBasicImplicitReceiverBridgeEdges(
        EvidenceGraph graph,
        IReadOnlyList<CombinedFactRow> facts)
    {
        var declarations = FactsOfTypes(facts, FactTypes.MethodDeclared)
            .Where(fact => fact.RuleId == RuleIds.VisualBasicSyntaxDeclarations
                && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "memberIdentity"))
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "qualifiedContainingType", "containingType"))
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "methodName", "name")))
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal)
            .ToArray();
        var typeDeclarations = FactsOfTypes(facts, FactTypes.TypeDeclared)
            .Where(fact => fact.RuleId == RuleIds.VisualBasicSyntaxDeclarations
                && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual)
            .ToArray();
        var bodyFacts = FactsOfTypes(facts, FactTypes.CallEdge, FactTypes.MethodInvoked, FactTypes.ObjectCreated, FactTypes.PropertyAccessed)
            .Where(fact => IsVisualBasicReceiverBodyFact(fact)
                && !string.IsNullOrWhiteSpace(fact.SourceSymbol))
            .GroupBy(fact => $"{fact.SourceIndexId}\0{NormalizeVisualBasicMemberSymbol(fact.SourceSymbol)}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);

        foreach (var call in FactsOfTypes(facts, FactTypes.CallEdge)
            .Where(fact => fact.FactType == FactTypes.CallEdge
                && fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph
                && string.Equals(CombinedDependencyReporter.FirstValue(fact.Properties, "callKind"), "SyntaxInvocation", StringComparison.Ordinal)
                && (string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "receiverName"))
                    || IsVisualBasicExplicitSelfReceiver(CombinedDependencyReporter.FirstValue(fact.Properties, "receiverName")))
                && !string.Equals(CombinedDependencyReporter.FirstValue(fact.Properties, "receiverTypeResolution"),
                    "inline-object-creation-syntax", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "calleeName"))
                && VisualBasicQualifiedMemberKey(fact.SourceSymbol) is not null)
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal))
        {
            if (!int.TryParse(CombinedDependencyReporter.FirstValue(call.Properties, "argumentCount"), out var argumentCount)) continue;
            var caller = VisualBasicQualifiedMemberKey(call.SourceSymbol)!.Value;
            var methodName = CombinedDependencyReporter.FirstValue(call.Properties, "calleeName")!;
            var candidates = declarations
                .Where(declaration => declaration.SourceIndexId == call.SourceIndexId
                    && string.Equals(VisualBasicContainingType(declaration), caller.Type, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(CombinedDependencyReporter.FirstValue(declaration.Properties, "methodName", "name"), methodName, StringComparison.OrdinalIgnoreCase)
                    && int.TryParse(CombinedDependencyReporter.FirstValue(declaration.Properties, "parameterCount"), out var parameterCount)
                    && parameterCount == argumentCount)
                .ToArray();
            if (candidates.Length == 0) continue;

            var signatureCandidates = FilterVisualBasicExplicitArgumentTypes(call, candidates, typeDeclarations);
            var destinations = signatureCandidates
                .Select(declaration =>
                {
                    var identity = CombinedDependencyReporter.FirstValue(declaration.Properties, "memberIdentity")!;
                    var matchingBodies = bodyFacts.GetValueOrDefault(
                        $"{declaration.SourceIndexId}\0{NormalizeVisualBasicMemberSymbol(identity)}", []);
                    var bodySymbols = matchingBodies
                        .Select(fact => fact.SourceSymbol!.Trim())
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    var targetSymbol = graph.Nodes.ContainsKey(SymbolNodeId(declaration.SourceIndexId, identity))
                        ? identity
                        : bodySymbols.Length == 1 && graph.Nodes.ContainsKey(SymbolNodeId(declaration.SourceIndexId, bodySymbols[0]))
                            ? bodySymbols[0]
                            : null;
                    return new
                    {
                        Declaration = declaration,
                        Identity = identity,
                        TargetSymbol = targetSymbol,
                        BodyFacts = matchingBodies
                    };
                })
                .Where(candidate => candidate.BodyFacts.Length > 0 && candidate.TargetSymbol is not null)
                .GroupBy(candidate => $"{candidate.Declaration.SourceIndexId}\0{NormalizeVisualBasicMemberSymbol(candidate.Identity)}", StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderBy(candidate => candidate.Identity, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.Declaration.CombinedFactId, StringComparer.Ordinal)
                .ToArray();
            var callerNodeId = graph.Nodes.TryGetValue(SymbolNodeId(call.SourceIndexId, call.SourceSymbol!), out var existingCallerNode)
                ? existingCallerNode.NodeId
                : ToHandlerCallProjectionNode(call).NodeId;
            if (destinations.Length != 1)
            {
                AddProjectlessVisualBasicReceiverBridgeGap(
                    graph,
                    call,
                    destinations.Length == 0
                        ? "ProjectlessVisualBasicImplicitReceiverTargetUnavailable"
                        : "ProjectlessVisualBasicImplicitReceiverTargetAmbiguous",
                    destinations.Length == 0
                        ? "An unqualified syntax-only VB call matched declarations on its exact containing type, but no unique typed declaration with retained body evidence was available."
                        : "An unqualified syntax-only VB call matched multiple typed declarations with retained body evidence on its exact containing type; TraceMap did not choose a target.",
                    destinations.Length == 0 ? "implicit-target-unavailable" : "implicit-target-ambiguous",
                    destinations.Length == 0 ? candidates.Length : destinations.Length,
                    candidates.Select(candidate => candidate.CombinedFactId).Append(call.CombinedFactId),
                    callerNodeId);
                continue;
            }

            if (!graph.Nodes.TryGetValue(SymbolNodeId(call.SourceIndexId, call.SourceSymbol!), out var sourceNode)) continue;
            var destination = destinations[0];
            var targetNode = graph.Nodes[SymbolNodeId(destination.Declaration.SourceIndexId, destination.TargetSymbol!)];
            graph.AddEdge(new GraphEdge(
                $"projectless-vb-implicit-receiver-bridge:{call.CombinedFactId}:{destination.Declaration.CombinedFactId}",
                "projectless-vb-receiver-bridge",
                sourceNode.NodeId,
                targetNode.NodeId,
                "EvidenceEdge",
                ProjectlessVisualBasicReceiverBridgeRuleId,
                EvidenceTiers.Tier3SyntaxOrTextual,
                destination.BodyFacts.Select(fact => fact.CombinedFactId)
                    .Append(call.CombinedFactId)
                    .Append(destination.Declaration.CombinedFactId)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray(),
                [],
                SafePath(call.FilePath),
                call.StartLine,
                call.EndLine));
        }
    }

    private static void AddProjectlessVisualBasicConstructorBridgeEdges(
        EvidenceGraph graph,
        IReadOnlyList<CombinedFactRow> facts)
    {
        var constructors = FactsOfTypes(facts, FactTypes.MethodDeclared)
            .Where(fact => fact.RuleId == RuleIds.VisualBasicSyntaxDeclarations
                && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual
                && string.Equals(CombinedDependencyReporter.FirstValue(fact.Properties, "methodName", "name"), "New", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(CombinedDependencyReporter.FirstValue(fact.Properties, "memberIdentity")))
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal)
            .ToArray();
        if (constructors.Length == 0) return;
        var constructorsByTypeAndArity = constructors
            .Where(fact => int.TryParse(CombinedDependencyReporter.FirstValue(fact.Properties, "parameterCount"), out _))
            .GroupBy(fact => $"{SimpleVisualBasicTypeName(VisualBasicContainingType(fact))}\0"
                + CombinedDependencyReporter.FirstValue(fact.Properties, "parameterCount"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);

        var bodyFacts = FactsOfTypes(facts, FactTypes.CallEdge, FactTypes.MethodInvoked, FactTypes.ObjectCreated, FactTypes.PropertyAccessed)
            .Where(fact => IsVisualBasicReceiverBodyFact(fact)
                && !string.IsNullOrWhiteSpace(fact.SourceSymbol))
            .GroupBy(fact => $"{fact.SourceIndexId}\0{NormalizeVisualBasicMemberSymbol(fact.SourceSymbol)}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key,
                group => group.OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal).ToArray(),
                StringComparer.OrdinalIgnoreCase);

        foreach (var creation in FactsOfTypes(facts, FactTypes.ObjectCreated)
            .Where(fact => fact.FactType == FactTypes.ObjectCreated
                && fact.RuleId == RuleIds.VisualBasicSyntaxObjectCreation
                && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual
                && string.Equals(fact.ExtractorId, "VisualBasicSyntaxExtractor", StringComparison.Ordinal)
                && !string.Equals(CombinedDependencyReporter.FirstValue(fact.Properties, "resolution"), "unresolved-constructor", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(fact.SourceSymbol))
            .OrderBy(fact => fact.CombinedFactId, StringComparer.Ordinal))
        {
            var createdType = NormalizeVisualBasicTypeName(
                CombinedDependencyReporter.FirstValue(creation.Properties, "createdType"));
            if (createdType.Length == 0
                || !int.TryParse(CombinedDependencyReporter.FirstValue(creation.Properties, "argumentCount"), out var arity)
                || !graph.Nodes.TryGetValue(SymbolNodeId(creation.SourceIndexId, creation.SourceSymbol!), out var sourceNode))
            {
                continue;
            }

            var candidates = constructorsByTypeAndArity
                .GetValueOrDefault($"{SimpleVisualBasicTypeName(createdType)}\0{arity}", []);
            var matching = candidates
                .Where(declaration => string.Equals(VisualBasicContainingType(declaration), createdType, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (matching.Length == 0 && !createdType.Contains('.') && !createdType.Contains('+'))
            {
                // A bare New Type() cannot select an arbitrary namespace by
                // simple name. Only the creation site's lexical namespace or
                // an explicit, non-aliased Imports clause may qualify it.
                var lexicalNamespace = NormalizeVisualBasicTypeName(
                    CombinedDependencyReporter.FirstValue(creation.Properties, "lexicalNamespace"));
                var importedNamespaces = (CombinedDependencyReporter.FirstValue(creation.Properties, "importedNamespaces") ?? string.Empty)
                    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(NormalizeVisualBasicTypeName);
                var qualifiedNames = importedNamespaces
                    .Append(lexicalNamespace)
                    .Where(name => name.Length > 0)
                    .SelectMany(name =>
                    {
                        // Imports may name either a namespace or the type itself.
                        // Keep both possibilities and let the exact declaration
                        // identity plus the uniqueness gate decide.
                        var namespaceCandidate = $"{name}.{createdType}";
                        return string.Equals(SimpleVisualBasicTypeName(name), createdType,
                            StringComparison.OrdinalIgnoreCase)
                            ? new[] { name, namespaceCandidate }
                            : new[] { namespaceCandidate };
                    })
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                matching = candidates
                    .Where(declaration => qualifiedNames.Contains(VisualBasicContainingType(declaration)))
                    .ToArray();
            }
            if (matching.Length == 0)
            {
                if (candidates.Length > 0)
                {
                    AddProjectlessVisualBasicConstructorBridgeGap(graph, creation, sourceNode,
                        "ProjectlessVisualBasicConstructorTargetUnavailable", "constructor-qualified-type-unavailable",
                        "A constructor shares the created type's simple name and arity, but no exact qualified type identity was retained; TraceMap did not infer a namespace.",
                        candidates);
                }
                continue; // External or implicit constructor; no source-body claim.
            }

            var identity = ResolveUniqueVisualBasicReceiverTypeIdentity(matching, VisualBasicContainingType(matching[0]));
            if (identity is null || matching.Length != 1)
            {
                AddProjectlessVisualBasicConstructorBridgeGap(graph, creation, sourceNode,
                    "ProjectlessVisualBasicConstructorTargetAmbiguous", "constructor-target-ambiguous",
                    "The created VB type and constructor arity match multiple retained constructor declarations or type identities; no constructor was selected.",
                    matching);
                continue;
            }

            var target = matching[0];
            var memberIdentity = CombinedDependencyReporter.FirstValue(target.Properties, "memberIdentity")!;
            var exactBody = bodyFacts.GetValueOrDefault($"{target.SourceIndexId}\0{NormalizeVisualBasicMemberSymbol(memberIdentity)}", []);
            if (exactBody.Length == 0
                || !graph.Nodes.TryGetValue(SymbolNodeId(target.SourceIndexId, memberIdentity), out var targetNode))
            {
                AddProjectlessVisualBasicConstructorBridgeGap(graph, creation, sourceNode,
                    "ProjectlessVisualBasicConstructorBodyUnavailable", "constructor-body-unavailable",
                    "One constructor declaration matched the created type and arity, but no exact retained constructor body evidence was available for a path edge.",
                    matching);
                continue;
            }

            graph.AddEdge(new GraphEdge(
                $"projectless-vb-constructor-bridge:{creation.CombinedFactId}:{target.CombinedFactId}",
                "projectless-vb-constructor-bridge",
                sourceNode.NodeId,
                targetNode.NodeId,
                "EvidenceEdge",
                ProjectlessVisualBasicConstructorBridgeRuleId,
                EvidenceTiers.Tier3SyntaxOrTextual,
                exactBody.Select(fact => fact.CombinedFactId)
                    .Append(creation.CombinedFactId)
                    .Append(target.CombinedFactId)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray(),
                [],
                SafePath(creation.FilePath),
                creation.StartLine,
                creation.EndLine));
        }
    }

    private static void AddProjectlessVisualBasicConstructorBridgeGap(
        EvidenceGraph graph, CombinedFactRow creation, GraphNode sourceNode,
        string gapKind, string reason, string message, IReadOnlyList<CombinedFactRow> candidates)
    {
        graph.Gaps.Add(new CombinedPathGap(
            $"gap:projectless-vb-constructor-bridge:{creation.CombinedFactId}:{reason}",
            gapKind,
            CombinedDependencyPathClassifications.AnalysisGap,
            message,
            creation.SourceIndexId,
            creation.SourceLabel,
            sourceNode.NodeId,
            creation.CombinedFactId,
            ProjectlessVisualBasicConstructorBridgeRuleId,
            EvidenceTiers.Tier4Unknown,
            SafePath(creation.FilePath),
            creation.StartLine,
            reason,
            creation.CommitSha,
            creation.ExtractorVersion,
            "projectless-vb-constructor",
            creation.EndLine,
            CandidateCount: candidates.Count,
            SupportingFactIds: candidates.Select(candidate => candidate.CombinedFactId)
                .Append(creation.CombinedFactId)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray()));
    }

    private static bool IsVisualBasicExplicitSelfReceiver(string? receiverName) =>
        string.Equals(receiverName?.Trim(), "Me", StringComparison.OrdinalIgnoreCase)
        || string.Equals(receiverName?.Trim(), "MyClass", StringComparison.OrdinalIgnoreCase);

    private static bool IsVisualBasicReceiverBodyFact(CombinedFactRow fact) =>
        fact.FactType == FactTypes.CallEdge
            && (fact.RuleId == RuleIds.VisualBasicSyntaxCallGraph
                || fact.RuleId == RuleIds.VisualBasicSemanticCallGraph && fact.EvidenceTier == EvidenceTiers.Tier1Semantic)
        || fact.FactType == FactTypes.MethodInvoked
            && fact.RuleId == RuleIds.VisualBasicSemanticMethodInvocation
            && fact.EvidenceTier == EvidenceTiers.Tier1Semantic
        || fact.FactType == FactTypes.PropertyAccessed
            && fact.RuleId == RuleIds.VisualBasicSemanticPropertyAccess
            && fact.EvidenceTier == EvidenceTiers.Tier1Semantic
        || fact.FactType == FactTypes.ObjectCreated
            && (fact.RuleId == RuleIds.VisualBasicSyntaxObjectCreation
                || fact.RuleId == RuleIds.VisualBasicSemanticObjectCreation && fact.EvidenceTier == EvidenceTiers.Tier1Semantic);

    private static string NormalizeVisualBasicMemberSymbol(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var trimmed = value.Trim();
        if (trimmed.StartsWith("Global::", StringComparison.OrdinalIgnoreCase)) return trimmed[8..];
        return trimmed.StartsWith("Global.", StringComparison.OrdinalIgnoreCase) ? trimmed[7..] : trimmed;
    }

    private static bool IsVisualBasicReceiverCreationInScope(
        IReadOnlyDictionary<string, string> properties,
        int callStartLine,
        int callEndLine)
    {
        var startText = CombinedDependencyReporter.FirstValue(properties, "lexicalScopeStartLine");
        var endText = CombinedDependencyReporter.FirstValue(properties, "lexicalScopeEndLine");
        if (startText is null && endText is null)
        {
            return true;
        }

        return int.TryParse(startText, out var scopeStartLine)
            && int.TryParse(endText, out var scopeEndLine)
            && scopeStartLine <= callStartLine
            && scopeEndLine >= callEndLine;
    }

    private static bool SameVisualBasicContainingMember(
        string? leftSymbol,
        IReadOnlyDictionary<string, string> leftProperties,
        string? rightSymbol,
        IReadOnlyDictionary<string, string> rightProperties)
    {
        if (!string.IsNullOrWhiteSpace(leftSymbol)
            && string.Equals(leftSymbol.Trim(), rightSymbol?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var leftValue = leftSymbol ?? CombinedDependencyReporter.FirstValue(leftProperties, "callerName");
        var rightValue = rightSymbol ?? CombinedDependencyReporter.FirstValue(rightProperties, "callerName");
        var leftQualified = VisualBasicQualifiedMemberKey(leftValue);
        var rightQualified = VisualBasicQualifiedMemberKey(rightValue);
        if (leftQualified is not null && rightQualified is not null)
        {
            return leftQualified.Value.Arity == rightQualified.Value.Arity
                && string.Equals(leftQualified.Value.Type, rightQualified.Value.Type, StringComparison.OrdinalIgnoreCase)
                && string.Equals(leftQualified.Value.Name, rightQualified.Value.Name, StringComparison.OrdinalIgnoreCase);
        }

        var left = VisualBasicMemberKey(leftValue);
        var right = VisualBasicMemberKey(rightValue);
        return left is not null && right is not null
            && left.Value.Arity == right.Value.Arity
            && string.Equals(left.Value.Name, right.Value.Name, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMatchingVisualBasicReceiverFieldCreation(
        CombinedFactRow creation,
        CombinedFactRow call,
        string receiverName,
        IReadOnlyList<CombinedFactRow> fieldDeclarations)
    {
        if (creation.SourceIndexId != call.SourceIndexId
            || !string.Equals(creation.FilePath, call.FilePath, StringComparison.OrdinalIgnoreCase)
            || creation.StartLine > call.StartLine
            || !string.Equals(CombinedDependencyReporter.FirstValue(creation.Properties, "assignedTo"), receiverName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var caller = VisualBasicQualifiedMemberKey(call.SourceSymbol
            ?? CombinedDependencyReporter.FirstValue(call.Properties, "callerName"));
        if (caller is null)
        {
            return false;
        }

        return fieldDeclarations.Any(field =>
            field.SourceIndexId == creation.SourceIndexId
            && string.Equals(field.FilePath, creation.FilePath, StringComparison.OrdinalIgnoreCase)
            && field.StartLine <= creation.StartLine
            && field.EndLine >= creation.EndLine
            && string.Equals(CombinedDependencyReporter.FirstValue(field.Properties, "fieldName"), receiverName, StringComparison.OrdinalIgnoreCase)
            && VisualBasicTypeMatches(VisualBasicContainingType(field), caller.Value.Type));
    }

    private sealed record VisualBasicReceiverProvenance(
        string TypeName,
        IReadOnlyList<CombinedFactRow> Evidence);

    private static VisualBasicReceiverProvenance[] FindExactVisualBasicQualifiedTypeReceivers(
        string receiverName,
        IReadOnlyList<CombinedFactRow> typeDeclarations)
    {
        var normalizedReceiver = NormalizeVisualBasicTypeName(receiverName);
        if (!normalizedReceiver.Contains('.', StringComparison.Ordinal))
        {
            return [];
        }

        return typeDeclarations
            .Where(declaration => string.Equals(
                VisualBasicTypeDeclarationName(declaration),
                normalizedReceiver,
                StringComparison.OrdinalIgnoreCase))
            .GroupBy(declaration => $"{declaration.SourceIndexId}\0{VisualBasicTypeDeclarationName(declaration)}", StringComparer.OrdinalIgnoreCase)
            .Select(group => new VisualBasicReceiverProvenance(
                VisualBasicTypeDeclarationName(group.First()),
                group.OrderBy(declaration => declaration.CombinedFactId, StringComparer.Ordinal).ToArray()))
            .OrderBy(candidate => candidate.Evidence[0].CombinedFactId, StringComparer.Ordinal)
            .ToArray();
    }

    private sealed record VisualBasicTypeDeclarationGroup(
        string SourceIndexId,
        string QualifiedName,
        IReadOnlyList<CombinedFactRow> Declarations)
    {
        public CombinedFactRow Representative => Declarations[0];
    }

    private static VisualBasicReceiverProvenance[] FindVisualBasicDeclaredFieldReceivers(
        CombinedFactRow call,
        string receiverName,
        bool startAtBaseType,
        IReadOnlyList<CombinedFactRow> typeDeclarations,
        IReadOnlyList<CombinedFactRow> fieldDeclarations)
    {
        var caller = VisualBasicQualifiedMemberKey(call.SourceSymbol
            ?? CombinedDependencyReporter.FirstValue(call.Properties, "callerName"));
        if (caller is null)
        {
            return [];
        }

        var rootGroups = GroupVisualBasicTypeDeclarations(typeDeclarations
            .Where(declaration => declaration.SourceIndexId == call.SourceIndexId
                && VisualBasicTypeMatches(VisualBasicTypeDeclarationName(declaration), caller.Value.Type)));
        if (rootGroups.Length != 1)
        {
            return [];
        }

        var results = new List<VisualBasicReceiverProvenance>();
        var queue = new Queue<(VisualBasicTypeDeclarationGroup Group, CombinedFactRow[] Path)>();
        queue.Enqueue((rootGroups[0], [rootGroups[0].Representative]));
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0 && visited.Count < 16)
        {
            var (group, path) = queue.Dequeue();
            if (!visited.Add($"{group.SourceIndexId}\0{group.QualifiedName}"))
            {
                continue;
            }

            if (!startAtBaseType || path.Length > 1)
            {
                AddDirectFieldCandidates(group.QualifiedName, group.SourceIndexId, path);
            }
            foreach (var declaration in group.Declarations)
            {
                var stepPath = ReferenceEquals(declaration, path[^1]) ? path : path[..^1].Append(declaration).ToArray();
                foreach (var baseName in SplitVisualBasicBaseTypes(
                    CombinedDependencyReporter.FirstValue(declaration.Properties, "baseTypes")))
                {
                    var baseGroups = UniqueVisualBasicTypeDeclarationsScoped(baseName, group.Declarations, typeDeclarations);
                    if (baseGroups.Length > 1)
                    {
                        continue;
                    }

                    if (baseGroups.Length == 1)
                    {
                        queue.Enqueue((baseGroups[0], stepPath.Append(baseGroups[0].Representative).ToArray()));
                    }
                    else
                    {
                        // The derived declaration itself proves the immediate base
                        // relationship when the base type's TypeDeclared fact was not
                        // retained, provided the base reference matches unambiguously.
                        AddScopedFieldCandidates(baseName, group.Declarations, stepPath);
                    }
                }
            }
        }

        return results
            .GroupBy(candidate => $"{candidate.TypeName}\0{candidate.Evidence[^1].CombinedFactId}", StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(candidate => candidate.Evidence.Count)
                .ThenBy(candidate => string.Join("\0", candidate.Evidence.Select(fact => fact.CombinedFactId)), StringComparer.Ordinal)
                .First())
            .OrderBy(candidate => candidate.Evidence[^1].CombinedFactId, StringComparer.Ordinal)
            .ToArray();

        void AddDirectFieldCandidates(string ownerName, string ownerSourceIndexId, IReadOnlyList<CombinedFactRow> path)
        {
            foreach (var field in fieldDeclarations.Where(field =>
                field.SourceIndexId == ownerSourceIndexId
                && VisualBasicTypeMatches(VisualBasicContainingType(field), ownerName)
                && string.Equals(CombinedDependencyReporter.FirstValue(field.Properties, "fieldName"), receiverName, StringComparison.OrdinalIgnoreCase)))
            {
                var fieldType = NormalizeVisualBasicTypeName(CombinedDependencyReporter.FirstValue(field.Properties, "fieldType", "declaredType"));
                if (!string.IsNullOrWhiteSpace(fieldType))
                {
                    results.Add(new VisualBasicReceiverProvenance(fieldType, path.Append(field).ToArray()));
                }
            }
        }

        void AddScopedFieldCandidates(string referencedOwnerName, IReadOnlyList<CombinedFactRow> referencingDeclarations, IReadOnlyList<CombinedFactRow> path)
        {
            var matchingFields = fieldDeclarations
                .Where(field => VisualBasicScopedTypeMatches(VisualBasicContainingType(field), referencedOwnerName, referencingDeclarations)
                    && string.Equals(CombinedDependencyReporter.FirstValue(field.Properties, "fieldName"), receiverName, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var distinctOwners = matchingFields
                .Select(field => $"{field.SourceIndexId}\0{VisualBasicContainingType(field)}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (distinctOwners.Length != 1)
            {
                return;
            }

            foreach (var field in matchingFields)
            {
                var fieldType = NormalizeVisualBasicTypeName(CombinedDependencyReporter.FirstValue(field.Properties, "fieldType", "declaredType"));
                if (!string.IsNullOrWhiteSpace(fieldType))
                {
                    results.Add(new VisualBasicReceiverProvenance(fieldType, path.Append(field).ToArray()));
                }
            }
        }
    }

    private static string[] SplitVisualBasicBaseTypes(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(NormalizeVisualBasicTypeName)
                .Where(type => !string.IsNullOrWhiteSpace(type))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

    private static (string Name, int Arity)? VisualBasicMemberKey(string? value)
    {
        var qualified = VisualBasicQualifiedMemberKey(value);
        return qualified is null ? null : (qualified.Value.Name, qualified.Value.Arity);
    }

    private static (string Type, string Name, int Arity)? VisualBasicQualifiedMemberKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim().Replace("Global::", string.Empty, StringComparison.OrdinalIgnoreCase);
        var slash = text.LastIndexOf('/');
        if (slash > 0 && int.TryParse(text[(slash + 1)..], out var slashArity))
        {
            var slashName = text[..slash];
            var dot = slashName.LastIndexOf('.');
            if (dot <= 0) return null;
            return (NormalizeVisualBasicTypeName(slashName[..dot]), slashName[(dot + 1)..], slashArity);
        }

        var open = text.IndexOf('(');
        if (open <= 0 || !text.EndsWith(')')) return null;
        var member = text[..open];
        var memberDot = member.LastIndexOf('.');
        if (memberDot <= 0) return null;
        var type = NormalizeVisualBasicTypeName(member[..memberDot]);
        var name = member[(memberDot + 1)..];
        var parameters = text[(open + 1)..^1];
        if (parameters.Length == 0) return (type, name, 0);
        var depth = 0;
        var arity = 1;
        foreach (var character in parameters)
        {
            if (character == '(') depth++;
            else if (character == ')' && depth > 0) depth--;
            else if (character == ',' && depth == 0) arity++;
        }
        return (type, name, arity);
    }

    private static void AddProjectlessVisualBasicReceiverBridgeGap(
        EvidenceGraph graph,
        CombinedFactRow call,
        string gapKind,
        string message,
        string reason,
        int candidateCount,
        IEnumerable<string> supportingFactIds,
        string? nodeId = null)
    {
        graph.Gaps.Add(new CombinedPathGap(
            $"gap:projectless-vb-receiver-bridge:{call.CombinedFactId}:{reason}",
            gapKind,
            CombinedDependencyPathClassifications.AnalysisGap,
            message,
            call.SourceIndexId,
            call.SourceLabel,
            nodeId ?? ToHandlerCallProjectionNode(call).NodeId,
            call.CombinedFactId,
            ProjectlessVisualBasicReceiverBridgeRuleId,
            EvidenceTiers.Tier4Unknown,
            SafePath(call.FilePath),
            call.StartLine,
            reason,
            call.CommitSha,
            call.ExtractorVersion,
            "projectless-vb-local-receiver",
            call.EndLine,
            CandidateCount: candidateCount,
            SupportingFactIds: supportingFactIds.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray()));
    }

    private static string SimpleVisualBasicTypeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var normalized = NormalizeVisualBasicTypeName(value);
        var separator = Math.Max(normalized.LastIndexOf('.'), normalized.LastIndexOf('+'));
        return separator >= 0 ? normalized[(separator + 1)..] : normalized;
    }

    private static string NormalizeVisualBasicTypeName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var normalized = value.Trim();
        if (normalized.StartsWith("Global::", StringComparison.OrdinalIgnoreCase)) normalized = normalized[8..];
        else if (normalized.StartsWith("Global.", StringComparison.OrdinalIgnoreCase)) normalized = normalized[7..];
        var result = new StringBuilder(normalized.Length);
        for (var index = 0; index < normalized.Length; index++)
        {
            if (normalized[index] != '(' || index + 3 >= normalized.Length
                || !normalized.AsSpan(index + 1).StartsWith("Of", StringComparison.OrdinalIgnoreCase)
                || !char.IsWhiteSpace(normalized[index + 3]))
            {
                result.Append(normalized[index]);
                continue;
            }

            var depth = 1;
            var cursor = index + 1;
            while (cursor < normalized.Length && depth > 0)
            {
                if (normalized[cursor] == '(') depth++;
                else if (normalized[cursor] == ')') depth--;
                cursor++;
            }
            if (depth != 0) return string.Empty;
            index = cursor - 1; // The for-loop advance lands on the next separator.
        }
        return result.ToString();
    }

    private static string VisualBasicContainingType(CombinedFactRow fact) =>
        NormalizeVisualBasicTypeName(CombinedDependencyReporter.FirstValue(
            fact.Properties, "qualifiedContainingType", "containingType"));

    private static string VisualBasicTypeDeclarationName(CombinedFactRow fact) =>
        NormalizeVisualBasicTypeName(CombinedDependencyReporter.FirstValue(
            fact.Properties, "qualifiedName", "name"));

    private static bool VisualBasicTypeMatches(string declaredType, string candidateType)
    {
        var declared = NormalizeVisualBasicTypeName(declaredType);
        var candidate = NormalizeVisualBasicTypeName(candidateType);
        if (string.Equals(declared, candidate, StringComparison.OrdinalIgnoreCase)) return true;
        if (declared.Length == 0 || candidate.Length == 0) return false;
        if (candidate.Contains('.') || candidate.Contains('+')) return false;
        return string.Equals(SimpleVisualBasicTypeName(declared), candidate, StringComparison.OrdinalIgnoreCase);
    }

    private static (string SourceIndexId, string TypeName)? ResolveUniqueVisualBasicReceiverTypeIdentity(
        IReadOnlyList<CombinedFactRow> candidates,
        string discoveredType)
    {
        var normalizedDiscoveredType = NormalizeVisualBasicTypeName(discoveredType);
        var identities = candidates
            .Select(candidate => (candidate.SourceIndexId, TypeName: VisualBasicContainingType(candidate)))
            .Where(identity => identity.TypeName.Length > 0
                && (!normalizedDiscoveredType.Contains('.') && !normalizedDiscoveredType.Contains('+')
                    || string.Equals(identity.TypeName, normalizedDiscoveredType, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(identity => $"{identity.SourceIndexId}\0{identity.TypeName}", StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        return identities.Length == 1 ? identities[0] : null;
    }

    private static string VisualBasicSyntaxMemberIdentity(CombinedFactRow declaration)
    {
        var parameterTypes = CombinedDependencyReporter.FirstValue(declaration.Properties, "parameterTypes") ?? string.Empty;
        return string.Join("\0",
            declaration.SourceIndexId,
            VisualBasicContainingType(declaration),
            CombinedDependencyReporter.FirstValue(declaration.Properties, "methodName", "name") ?? string.Empty,
            parameterTypes.Length > 0 ? parameterTypes : $"legacy-declaration:{declaration.CombinedFactId}",
            CombinedDependencyReporter.FirstValue(declaration.Properties, "parameterCount") ?? string.Empty);
    }

    private static CombinedFactRow[] VisualBasicBodyFactsForDeclaration(
        CombinedFactRow declaration,
        IReadOnlyList<CombinedFactRow> bodyFacts)
    {
        var memberIdentity = CombinedDependencyReporter.FirstValue(declaration.Properties, "memberIdentity");
        if (string.IsNullOrWhiteSpace(memberIdentity)) return bodyFacts.ToArray();

        // Current syntax extraction emits the same fully qualified, typed
        // identity for the declaration and every fact owned by its body. Once
        // that evidence exists, never collapse back to type/name/arity: doing
        // so would merge same-arity overloads and authorize the wrong body.
        return bodyFacts
            .Where(fact => string.Equals(
                fact.SourceSymbol?.Trim(),
                memberIdentity.Trim(),
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static CombinedFactRow[] FilterVisualBasicExplicitArgumentTypes(
        CombinedFactRow call,
        IReadOnlyList<CombinedFactRow> candidates,
        IReadOnlyList<CombinedFactRow> typeDeclarations)
    {
        var argumentTypes = SplitVisualBasicSignatureTypes(
            CombinedDependencyReporter.FirstValue(call.Properties, "argumentTypes"));
        if (argumentTypes.Length == 0 || candidates.Count < 2)
        {
            return candidates.ToArray();
        }

        var signatures = candidates
            .Select(candidate => new
            {
                Candidate = candidate,
                Types = SplitVisualBasicSignatureTypes(
                    CombinedDependencyReporter.FirstValue(candidate.Properties, "parameterTypes"))
            })
            .ToArray();
        if (signatures.Any(signature => signature.Types.Length != argumentTypes.Length
                || signature.Types.Any(type => type.Equals("unavailable", StringComparison.OrdinalIgnoreCase))))
        {
            return candidates.ToArray();
        }

        for (var index = 0; index < argumentTypes.Length; index++)
        {
            if (!argumentTypes[index].Equals("unavailable", StringComparison.OrdinalIgnoreCase)) continue;
            if (signatures.Select(signature => signature.Types[index])
                .Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            {
                return candidates.ToArray();
            }
        }

        return signatures
            .Where(signature => argumentTypes.Select((type, index) => (type, index)).All(item =>
                item.type.Equals("unavailable", StringComparison.OrdinalIgnoreCase)
                || VisualBasicArgumentTypeMatchesParameter(
                    item.type,
                    signature.Types[item.index],
                    typeDeclarations)))
            .Select(signature => signature.Candidate)
            .ToArray();
    }

    private static bool VisualBasicArgumentTypeMatchesParameter(
        string argumentType,
        string parameterType,
        IReadOnlyList<CombinedFactRow> typeDeclarations)
    {
        var arg = NormalizeVisualBasicSignatureType(argumentType);
        var param = NormalizeVisualBasicSignatureType(parameterType);
        if (arg.Length == 0 || param.Length == 0) return false;

        if (arg.EndsWith("()", StringComparison.Ordinal) || param.EndsWith("()", StringComparison.Ordinal))
        {
            if (!string.Equals(arg, param, StringComparison.OrdinalIgnoreCase)) return false;
            var elementType = arg[..^2].Trim();
            return elementType.Length > 0
                && !elementType.Contains('(')
                && UniqueVisualBasicTypeDeclarations(elementType, typeDeclarations).Length <= 1;
        }

        if (arg.Contains('(') || param.Contains('('))
        {
            return string.Equals(arg, param, StringComparison.OrdinalIgnoreCase);
        }

        var paramGroups = UniqueVisualBasicTypeDeclarations(param, typeDeclarations);
        if (paramGroups.Length > 1)
        {
            return false;
        }

        if (string.Equals(arg, param, StringComparison.OrdinalIgnoreCase))
        {
            var argGroups = UniqueVisualBasicTypeDeclarations(arg, typeDeclarations);
            if (argGroups.Length == 0 && paramGroups.Length == 0) return true;
            return argGroups.Length == 1
                && paramGroups.Length == 1
                && SameVisualBasicTypeIdentity(argGroups[0], paramGroups[0]);
        }

        var roots = UniqueVisualBasicTypeDeclarations(arg, typeDeclarations);
        if (roots.Length != 1) return false;

        if (VisualBasicDeclarationMatchesParameter(roots[0], param, paramGroups))
        {
            return true;
        }

        var queue = new Queue<VisualBasicTypeDeclarationGroup>();
        queue.Enqueue(roots[0]);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0 && visited.Count < 16)
        {
            var current = queue.Dequeue();
            if (!visited.Add($"{current.SourceIndexId}\0{current.QualifiedName}")) continue;

            var supertypes = current.Declarations
                .SelectMany(declaration => SplitVisualBasicBaseTypes(
                        CombinedDependencyReporter.FirstValue(declaration.Properties, "baseTypes"))
                    .Concat(SplitVisualBasicBaseTypes(
                        CombinedDependencyReporter.FirstValue(declaration.Properties, "implementedInterfaces"))))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var supertype in supertypes)
            {
                var next = UniqueVisualBasicTypeDeclarationsScoped(supertype, current.Declarations, typeDeclarations);
                if (next.Length > 1)
                {
                    continue;
                }

                if (next.Length == 1)
                {
                    if (VisualBasicDeclarationMatchesParameter(next[0], param, paramGroups))
                    {
                        return true;
                    }
                    queue.Enqueue(next[0]);
                }
                else if (paramGroups.Length == 0 && VisualBasicTypeMatches(supertype, param))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool VisualBasicDeclarationMatchesParameter(
        VisualBasicTypeDeclarationGroup candidate,
        string parameterType,
        IReadOnlyList<VisualBasicTypeDeclarationGroup> parameterDeclarations)
    {
        if (!VisualBasicTypeMatches(candidate.QualifiedName, parameterType))
        {
            return false;
        }

        return parameterDeclarations.Count == 0
            || (parameterDeclarations.Count == 1
                && SameVisualBasicTypeIdentity(candidate, parameterDeclarations[0]));
    }

    private static bool SameVisualBasicTypeIdentity(
        VisualBasicTypeDeclarationGroup left,
        VisualBasicTypeDeclarationGroup right) =>
        string.Equals(left.SourceIndexId, right.SourceIndexId, StringComparison.Ordinal)
        && string.Equals(left.QualifiedName, right.QualifiedName, StringComparison.OrdinalIgnoreCase);

    private static VisualBasicTypeDeclarationGroup[] GroupVisualBasicTypeDeclarations(
        IEnumerable<CombinedFactRow> declarations) =>
        declarations
            .OrderBy(declaration => declaration.CombinedFactId, StringComparer.Ordinal)
            .GroupBy(declaration => $"{declaration.SourceIndexId}\0{VisualBasicTypeDeclarationName(declaration)}", StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var items = group.ToArray();
                return new VisualBasicTypeDeclarationGroup(
                    items[0].SourceIndexId,
                    VisualBasicTypeDeclarationName(items[0]),
                    items);
            })
            .Take(2)
            .ToArray();

    private static VisualBasicTypeDeclarationGroup[] UniqueVisualBasicTypeDeclarations(
        string typeName,
        IReadOnlyList<CombinedFactRow> typeDeclarations) =>
        GroupVisualBasicTypeDeclarations(typeDeclarations
            .Where(declaration => VisualBasicTypeMatches(VisualBasicTypeDeclarationName(declaration), typeName)));

    private static VisualBasicTypeDeclarationGroup[] UniqueVisualBasicTypeDeclarationsScoped(
        string referencedTypeName,
        IReadOnlyList<CombinedFactRow> referencingDeclarations,
        IReadOnlyList<CombinedFactRow> typeDeclarations) =>
        GroupVisualBasicTypeDeclarations(typeDeclarations
            .Where(declaration => VisualBasicScopedTypeMatches(
                VisualBasicTypeDeclarationName(declaration),
                referencedTypeName,
                referencingDeclarations)));

    private static bool VisualBasicScopedTypeMatches(
        string declaredType,
        string referencedType,
        IReadOnlyList<CombinedFactRow> referencingDeclarations)
    {
        if (VisualBasicTypeMatches(declaredType, referencedType))
        {
            return true;
        }

        var declared = NormalizeVisualBasicTypeName(declaredType);
        var referenced = NormalizeVisualBasicTypeName(referencedType);
        if (declared.Length == 0 || referenced.Length == 0 || (!referenced.Contains('.') && !referenced.Contains('+')))
        {
            return false;
        }

        foreach (var prefix in CollectVisualBasicQualificationPrefixes(referencingDeclarations))
        {
            if (string.Equals(declared, $"{prefix}.{referenced}", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<string> CollectVisualBasicQualificationPrefixes(
        IReadOnlyList<CombinedFactRow> declarations)
    {
        var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var declaration in declarations)
        {
            var lexicalNamespace = NormalizeVisualBasicTypeName(
                CombinedDependencyReporter.FirstValue(declaration.Properties, "namespace", "lexicalNamespace"));
            if (lexicalNamespace.Length > 0)
            {
                var segments = lexicalNamespace.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                for (var length = 1; length <= segments.Length; length++)
                {
                    prefixes.Add(string.Join(".", segments.Take(length)));
                }
            }

            foreach (var key in new[] { "importedNamespaces", "configuredImportedNamespaces", "effectiveImportedNamespaces" })
            {
                var raw = CombinedDependencyReporter.FirstValue(declaration.Properties, key);
                if (string.IsNullOrWhiteSpace(raw)) continue;
                foreach (var imported in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var normalized = NormalizeVisualBasicTypeName(imported);
                    if (normalized.Length > 0)
                    {
                        prefixes.Add(normalized);
                    }
                }
            }
        }

        return prefixes;
    }

    private static string[] SplitVisualBasicSignatureTypes(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split(';', StringSplitOptions.TrimEntries)
                .Select(NormalizeVisualBasicSignatureType)
                .Where(type => type.Length > 0)
                .ToArray();

    private static string NormalizeVisualBasicSignatureType(string value)
    {
        var normalized = value.Trim();
        if (normalized.StartsWith("Global::", StringComparison.OrdinalIgnoreCase)) return normalized[8..];
        return normalized.StartsWith("Global.", StringComparison.OrdinalIgnoreCase) ? normalized[7..] : normalized;
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static void AddDispatchCandidateEdges(
        EvidenceGraph graph,
        IReadOnlyList<CombinedFactRow> facts,
        IReadOnlyList<CombinedReportSource> sources,
        bool hasFactExtractorVersion)
    {
        if (!hasFactExtractorVersion)
        {
            graph.Gaps.Add(new CombinedPathGap(
                "gap:dispatch:schema:extractor-version",
                "DispatchCandidateSchemaUnavailable",
                CombinedDependencyPathClassifications.NeedsReviewPath,
                "The fact schema does not expose per-fact extractor identity; static dispatch candidates are unavailable for this index.",
                null,
                null,
                null,
                null,
                StaticDispatchCandidateBuilder.GapRuleId,
                EvidenceTiers.Tier4Unknown,
                null,
                null,
                "fact-extractor-schema-unavailable",
                null,
                null,
                "dispatch-candidate-context"));
            return;
        }

        var factsById = CombinedFactsById(facts);
        var relationshipEdges = graph.Edges
            .Where(edge => edge.EdgeKind is "implements" or "inherits" or "overrides")
            .ToArray();
        var candidateNodes = new DispatchGraphNodes(graph.Nodes);
        var registrations = FactsOfTypes(facts, FactTypes.DependencyRegistered)
            .Select(ToStaticDispatchRegistrationFact)
            .Where(registration => registration is not null)
            .Select(registration => registration!)
            .OrderBy(registration => registration.FactId, StringComparer.Ordinal)
            .ToArray();
        var callTargets = FactsOfTypes(facts, FactTypes.CallEdge)
            .Where(fact => !string.IsNullOrWhiteSpace(fact.TargetSymbol))
            .Select(fact => new StaticDispatchCallTarget(
                fact.CombinedFactId,
                fact.SourceIndexId,
                fact.SourceLabel,
                SymbolNodeId(fact.SourceIndexId, fact.TargetSymbol!),
                fact.TargetSymbol!,
                fact.Properties.GetValueOrDefault("targetSymbolId"),
                fact.Properties.GetValueOrDefault("targetContainingSymbolId"),
                fact.EvidenceTier,
                SafePath(fact.FilePath),
                fact.StartLine,
                fact.EndLine,
                fact.CommitSha,
                fact.ExtractorVersion,
                NullIfWhiteSpace(fact.Properties.GetValueOrDefault("targetDeclarationSymbolId"))))
            .OrderBy(call => call.FactId, StringComparer.Ordinal)
            .ToArray();
        var sourceContexts = sources
            .Select(source => new StaticDispatchSourceContext(
                source.SourceIndexId,
                source.Label,
                source.Language,
                source.AnalysisLevel,
                source.BuildStatus,
                source.CommitSha,
                source.ScannerVersion))
            .ToArray();
        var candidates = StaticDispatchCandidateBuilder.Build(
            candidateNodes,
            relationshipEdges.Select(edge =>
            {
                var relationshipFact = edge.SupportingFactIds
                    .Where(factsById.ContainsKey)
                    .Select(id => factsById[id])
                    .FirstOrDefault();
                return new StaticDispatchRelationshipEdge(
                    edge.EdgeId,
                    edge.EdgeKind,
                    edge.OriginalRelationshipKind,
                    edge.FromNodeId,
                    edge.ToNodeId,
                    edge.EvidenceTier,
                    edge.SupportingFactIds,
                    edge.SupportingCombinedEdgeIds,
                    edge.FilePath,
                    edge.StartLine,
                    edge.EndLine,
                    relationshipFact?.Properties.GetValueOrDefault("sourceContainingSymbolId"),
                    relationshipFact?.Properties.GetValueOrDefault("targetContainingSymbolId"),
                    relationshipFact?.Properties.GetValueOrDefault("sourceSymbolId"),
                    relationshipFact?.Properties.GetValueOrDefault("targetSymbolId"),
                    relationshipFact?.ExtractorVersion,
                    NullIfWhiteSpace(relationshipFact?.Properties.GetValueOrDefault("sourceDeclarationSymbolId")),
                    NullIfWhiteSpace(relationshipFact?.Properties.GetValueOrDefault("targetDeclarationSymbolId")));
            }),
            graph.ScannerVersionFor,
            registrations: registrations,
            callTargets: callTargets,
            sourceContexts: sourceContexts);

        foreach (var candidate in candidates.Edges)
        {
            graph.AddEdge(new GraphEdge(
                candidate.CandidateId,
                candidate.ConsumerEdgeKind,
                candidate.AbstractionSymbolId,
                candidate.CandidateSymbolId,
                CombinedDependencyPathClassifications.NeedsReviewPath,
                candidate.RuleId,
                candidate.EvidenceTier,
                candidate.SupportingFactIds,
                candidate.SupportingEdgeIds,
                candidate.FilePath,
                candidate.StartLine,
                candidate.EndLine,
                candidate.RelationshipKind,
                candidate.RegistrationContext == StaticDispatchRegistrationContexts.None ? null : candidate.RegistrationContext,
                candidate.SupportingRegistrationFactIds.Count == 0 ? null : candidate.SupportingRegistrationFactIds,
                candidate.State,
                candidate.BridgeKind,
                candidate.SupportingRelationshipIds)
            {
                CustomLimitations = StaticDispatchCandidateBuilder.NonDefaultLimitations(candidate.Limitations)
            });
        }

        foreach (var gap in candidates.Gaps)
        {
            graph.Gaps.Add(new CombinedPathGap(
                gap.GapId,
                gap.GapKind,
                CombinedDependencyPathClassifications.NeedsReviewPath,
                gap.Message,
                gap.SourceIndexId,
                gap.SourceLabel,
                gap.NodeId,
                gap.SupportingFactIds.FirstOrDefault(),
                gap.RuleId,
                gap.EvidenceTier,
                gap.FilePath,
                gap.StartLine,
                gap.Reason,
                gap.CommitSha,
                gap.ExtractorVersion,
                gap.EvidenceScope,
                gap.EndLine,
                gap.CandidateCount,
                gap.CandidateLimit,
                gap.SupportingFactIds,
                gap.GroupedEvidenceCount,
                gap.SupportingFactLimit,
                gap.CallEvidenceCount,
                gap.RelationshipEvidenceCount,
                gap.RegistrationEvidenceCount));
        }
    }

    private static StaticDispatchRegistrationFact? ToStaticDispatchRegistrationFact(CombinedFactRow fact)
    {
        var serviceType = fact.Properties.GetValueOrDefault("serviceType")?.Trim();
        var implementationType = fact.Properties.GetValueOrDefault("implementationType")?.Trim();
        var registrationKind = fact.Properties.GetValueOrDefault("registrationKind")?.Trim()
            ?? fact.ContractElement?.Trim();
        var serviceTypeSymbolId = fact.Properties.GetValueOrDefault("serviceTypeSymbolId")?.Trim();
        var implementationTypeSymbolId = fact.Properties.GetValueOrDefault("implementationTypeSymbolId")?.Trim();
        if (string.IsNullOrWhiteSpace(serviceType)
            || string.IsNullOrWhiteSpace(implementationType)
            || string.IsNullOrWhiteSpace(registrationKind))
        {
            return null;
        }

        var hasArgumentCount = int.TryParse(fact.Properties.GetValueOrDefault("argumentCount"), out var argumentCount);
        var declaredShape = fact.Properties.GetValueOrDefault("registrationShape")?.Trim();
        var shape = ClassifyStaticDispatchRegistrationShape(
            registrationKind,
            serviceType,
            implementationType,
            serviceTypeSymbolId,
            implementationTypeSymbolId,
            argumentCount,
            hasArgumentCount,
            declaredShape,
            fact.EvidenceTier);
        return new StaticDispatchRegistrationFact(
            fact.CombinedFactId,
            fact.SourceIndexId,
            fact.SourceLabel,
            serviceType,
            implementationType,
            serviceTypeSymbolId,
            implementationTypeSymbolId,
            registrationKind,
            shape,
            fact.EvidenceTier,
            fact.RuleId,
            SafePath(fact.FilePath),
            fact.StartLine,
            fact.EndLine,
            fact.CommitSha,
            fact.ExtractorVersion);
    }

    private static string ClassifyStaticDispatchRegistrationShape(
        string registrationKind,
        string serviceType,
        string implementationType,
        string? serviceTypeSymbolId,
        string? implementationTypeSymbolId,
        int argumentCount,
        bool hasArgumentCount,
        string? declaredShape,
        string evidenceTier)
    {
        if (evidenceTier is not (EvidenceTiers.Tier1Semantic or EvidenceTiers.Tier2Structural))
        {
            return StaticDispatchRegistrationShapes.ObservationOnly;
        }

        if (string.Equals(declaredShape, "open-generic", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(declaredShape)
                && (serviceType.Contains("<>", StringComparison.Ordinal)
                    || implementationType.Contains("<>", StringComparison.Ordinal)))
        {
            return StaticDispatchRegistrationShapes.OpenGeneric;
        }

        if (string.IsNullOrWhiteSpace(serviceTypeSymbolId)
            || string.IsNullOrWhiteSpace(implementationTypeSymbolId)
            || !hasArgumentCount
            || string.IsNullOrWhiteSpace(declaredShape)
                && (serviceType.Contains('<', StringComparison.Ordinal)
                    || implementationType.Contains('<', StringComparison.Ordinal)))
        {
            return StaticDispatchRegistrationShapes.ObservationOnly;
        }

        if ((!string.IsNullOrWhiteSpace(declaredShape)
                && !string.Equals(declaredShape, "closed-type-pair", StringComparison.Ordinal))
            || registrationKind.Contains("Keyed", StringComparison.Ordinal)
            || string.Equals(registrationKind, "RegisterInstance", StringComparison.Ordinal)
            || argumentCount is not (0 or 2))
        {
            return StaticDispatchRegistrationShapes.Unsupported;
        }

        return StaticDispatchRegistrationShapes.ClosedTypePair;
    }

    private static SymbolAlias? TryCreateSymbolAlias(string displayName)
    {
        var normalized = displayName.Trim();
        if (normalized.Length == 0 || normalized.Contains("):", StringComparison.Ordinal))
        {
            return null;
        }

        string? signature = null;
        var parenIndex = normalized.IndexOf('(', StringComparison.Ordinal);
        if (parenIndex >= 0)
        {
            var closeParenIndex = normalized.LastIndexOf(')');
            if (closeParenIndex > parenIndex)
            {
                signature = CleanSignature(normalized[(parenIndex + 1)..closeParenIndex]);
            }

            normalized = normalized[..parenIndex];
        }

        normalized = normalized.Trim().TrimEnd('.');
        if (normalized.Length == 0 || normalized.Contains(' '))
        {
            return null;
        }

        var parts = normalized.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return null;
        }

        var member = CleanSymbolPart(parts[^1]);
        if (member.Length == 0 || !char.IsLetter(member[0]))
        {
            return null;
        }

        // The penultimate segment alone conflates NamespaceA.Type.New with
        // NamespaceB.Type.New. Preserve the entire declaring-type path so
        // same-name classes cannot become a traversal shortcut.
        var type = parts.Length >= 2
            ? string.Join('.', parts[..^1].Select(CleanSymbolPart))
            : null;

        return new SymbolAlias(
            MemberKey: member.ToLowerInvariant(),
            TypeKey: string.IsNullOrWhiteSpace(type) ? null : type.ToLowerInvariant(),
            SignatureKey: signature);
    }

    private static string CleanSymbolPart(string value)
    {
        var cleaned = value.Trim();
        var globalIndex = cleaned.LastIndexOf("global::", StringComparison.Ordinal);
        if (globalIndex >= 0)
        {
            cleaned = cleaned[(globalIndex + "global::".Length)..];
        }

        var genericIndex = cleaned.IndexOf('<', StringComparison.Ordinal);
        if (genericIndex >= 0)
        {
            cleaned = cleaned[..genericIndex];
        }

        return cleaned;
    }

    private static string? CleanSignature(string value)
    {
        var cleaned = string.Join(",", value
            .Split(',', StringSplitOptions.TrimEntries)
            .Where(part => part.Length > 0)
            .Select(part => string.Join(" ", part.Split(' ', StringSplitOptions.RemoveEmptyEntries))));
        return cleaned.Length == 0 ? null : cleaned.ToLowerInvariant();
    }

    internal static bool CompiledBaselineAllowsEdge(string kind, bool enteredCompiled)
        => kind is "compiled-il-call" or "compiled-il-callvirt-candidate" or FrameworkVersionCandidateEdge or "compiled-database-api-candidate"
            || (!enteredCompiled && kind is "legacy-root-selection" or "compiled-source-identity"
                or "projectless-source-pdb-identity" or "projectless-publish-member-candidate"
                or "projectless-publish-method-candidate");

    internal static bool IsPublishIdentityRoundtrip(string previousKind, string previousFrom, string previousTo,
        string nextKind, string nextFrom, string nextTo) =>
        previousKind == "projectless-publish-member-candidate" && nextKind == previousKind &&
        previousFrom == nextTo && previousTo == nextFrom;

    private static (Dictionary<string, int>? Distances, int Work) FindTerminalDistances(
        EvidenceGraph graph, IReadOnlySet<string> terminals, int maxDepth, int maxStates, int maxWork)
    {
        if (terminals.Count > maxStates) return (null, 0);
        var distances = terminals.Order(StringComparer.Ordinal).ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        var pending = new Queue<string>(distances.Keys);
        var work = 0;
        while (pending.TryDequeue(out var node))
        {
            if (work >= maxWork) return (null, work);
            work++;
            var depth = distances[node];
            if (depth >= maxDepth) continue;
            using var predecessors = graph.Incoming.Predecessors(node).GetEnumerator();
            while (true)
            {
                if (work >= maxWork) return (null, work);
                if (!predecessors.MoveNext()) break;
                work++;
                var predecessor = predecessors.Current;
                if (distances.ContainsKey(predecessor)) continue;
                if (distances.Count >= maxStates) return (null, work);
                distances.Add(predecessor, depth + 1);
                pending.Enqueue(predecessor);
            }
        }
        return (distances, work);
    }

    private static SearchResult Search(EvidenceGraph graph, IReadOnlyList<GraphNode> starts, IReadOnlySet<string> terminalNodeIds, int maxDepth, int maxPaths, int maxFrontier, bool depthFirst = false, int maxTraversalWork = 100_000, bool inventoryDistinctTerminals = false, bool compiledOnly = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTraversalWork);
        // Legacy reports enumerate bounded evidence paths, not shortest paths.
        // Finish one branch before expanding siblings to avoid a breadth-wide
        // frontier. Do not globally deduplicate nodes: alternate routes can carry
        // different evidence and have different path-local cycle constraints.
        var queue = new LinkedList<PathState>();
        var pendingRootCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        void EnqueueFirst(PathState state)
        {
            queue.AddFirst(state);
            pendingRootCounts[state.RootNodeId] = pendingRootCounts.GetValueOrDefault(state.RootNodeId) + 1;
        }
        void EnqueueLast(PathState state)
        {
            queue.AddLast(state);
            pendingRootCounts[state.RootNodeId] = pendingRootCounts.GetValueOrDefault(state.RootNodeId) + 1;
        }
        PathState DequeueFirst()
        {
            var state = queue.First!.Value;
            queue.RemoveFirst();
            if (pendingRootCounts[state.RootNodeId] == 1) pendingRootCounts.Remove(state.RootNodeId);
            else pendingRootCounts[state.RootNodeId]--;
            return state;
        }
        bool HasWaitingOtherRoot(string rootNodeId) => pendingRootCounts.Count
            > (pendingRootCounts.ContainsKey(rootNodeId) ? 1 : 0);
        var traversal = starts.ToDictionary(
            node => node.NodeId,
            _ => new TraversalAccumulator(),
            StringComparer.Ordinal);
        foreach (var start in starts.OrderBy(node => node.SourceLabel, StringComparer.Ordinal).ThenBy(node => node.DisplayName, StringComparer.Ordinal).ThenBy(node => node.NodeId, StringComparer.Ordinal))
        {
            EnqueueLast(new PathState(start.NodeId, [start.NodeId], []));
        }

        var paths = new List<CombinedPath>();
        var gaps = new List<CombinedPathGap>();
        var witnessedCutoffs = new HashSet<string>(StringComparer.Ordinal);
        var witnessCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        CombinedPathGap Cutoff(string reason, PathState state, GraphEdge? rejectedEdge = null, string? cause = null)
        {
            cause ??= reason == "depth" ? "depth-limit-reached" : "repeated-node-cycle";
            var gap = TruncatedGap(reason, rejectedEdge?.ToNodeId ?? state.NodeIds[^1], graph) with
            {
                CutoffCause = cause,
                CutoffTraversalDepth = state.EdgeIds.Count,
                CutoffMaxDepth = maxDepth,
                Message = CutoffDiagnosticMessage(cause) ?? "Traversal cutoff; coverage remains partial."
            };
            if (witnessCounts.GetValueOrDefault(reason) >= 3 || !witnessedCutoffs.Add(gap.GapId)) return gap;
            witnessCounts[reason] = witnessCounts.GetValueOrDefault(reason) + 1;
            var nodeIds = rejectedEdge is null ? state.NodeIds.ToArray() : state.NodeIds.Append(rejectedEdge.ToNodeId).ToArray();
            var edgeIds = rejectedEdge is null ? state.EdgeIds.ToArray() : state.EdgeIds.Append(rejectedEdge.EdgeId).ToArray();
            return gap with { CutoffWitness = new(
                nodeIds.Take(65).Select(id => graph.Nodes[id].ToReportNode()).ToArray(),
                edgeIds.Take(64).Select(id => graph.EdgesById[id].ToReportEdge()).ToArray(),
                edgeIds.Length > 64, rejectedEdge is not null) };
        }
        var reachedNodeIds = starts.Select(node => node.NodeId).ToHashSet(StringComparer.Ordinal);
        // Terminal inventory answers which supported terminals are reachable;
        // ordinary enumeration still retains bounded, distinct route detail.
        // A shortest witness may also be found by enumeration, so identify it
        // by its exact root and edge sequence before adding another path row.
        var retainedPathRoutes = new HashSet<string>(StringComparer.Ordinal);
        static string PathRouteKey(PathState state) =>
            state.RootNodeId + "\0" + string.Join("\0", state.EdgeIds);
        var truncated = false;
        var sequence = 0;
        var work = 0;
        var workExhausted = false;
        Dictionary<string, int>? terminalDistances = null;
        if (depthFirst && !compiledOnly && !inventoryDistinctTerminals
            && terminalNodeIds.Count > 0 && maxTraversalWork >= 1024)
        {
            // A reverse over-approximation can only rule out a depth-bounded
            // completion; it cannot admit a path or prove runtime reachability.
            // Charge every visited key/reference to the same global work budget.
            // If the bounded pass is incomplete, discard it and enumerate as
            // before. Never prune using a partial reverse index.
            (terminalDistances, work) = FindTerminalDistances(graph, terminalNodeIds,
                maxDepth, maxFrontier, maxTraversalWork / 4);
        }
        if (inventoryDistinctTerminals)
        {
            var inventory = FindDistinctTerminalWitnesses(
                graph,
                starts,
                terminalNodeIds,
                maxPaths,
                maxFrontier,
                maxTraversalWork,
                traversal,
                reachedNodeIds);
            work = inventory.Work;
            if (inventory.LimitReason is not null)
            {
                truncated = true;
                gaps.Add(TruncatedGap(inventory.LimitReason, inventory.LimitNodeId ?? starts[0].NodeId, graph));
            }
            foreach (var witness in inventory.Witnesses)
            {
                sequence++;
                retainedPathRoutes.Add(PathRouteKey(witness));
                var path = ToPath($"path:{sequence:0000}", graph, witness);
                paths.Add(path with
                {
                    Notes =
                    [
                        .. path.Notes,
                        new CombinedPathNote(
                            "TerminalReachabilityInventory",
                            "A cycle-safe bounded reachability inventory retained one deterministic shortest witness for this distinct supported terminal. Completeness is reported separately, and static reachability does not prove runtime execution.")
                    ]
                });
            }
        }
        var activeLegacyRootId = "";
        var activeLegacyRootWork = 0;
        var legacyRootWorkSlice = Math.Max(1, Math.Min(64, maxTraversalWork / Math.Max(1, starts.Count)));
        void CountWork(string rootNodeId)
        {
            work++;
            if (!depthFirst) return;
            if (!string.Equals(activeLegacyRootId, rootNodeId, StringComparison.Ordinal))
            {
                activeLegacyRootId = rootNodeId;
                activeLegacyRootWork = 0;
            }
            activeLegacyRootWork++;
        }
        void YieldLegacyRoot(string rootNodeId)
        {
            if (!depthFirst
                || activeLegacyRootWork < legacyRootWorkSlice
                || queue.First is null
                || !string.Equals(queue.First.Value.RootNodeId, rootNodeId, StringComparison.Ordinal)
                || !HasWaitingOtherRoot(rootNodeId))
                return;

            while (queue.First is { } first
                && string.Equals(first.Value.RootNodeId, rootNodeId, StringComparison.Ordinal))
            {
                var pending = first.Value;
                queue.RemoveFirst();
                queue.AddLast(pending);
            }
            activeLegacyRootId = "";
            activeLegacyRootWork = 0;
        }
        bool ShouldPauseLegacyRoot(string rootNodeId) => depthFirst
            && activeLegacyRootWork >= legacyRootWorkSlice
            && HasWaitingOtherRoot(rootNodeId);
        void ExhaustWork(string rootNodeId)
        {
            truncated = true;
            workExhausted = true;
            traversal[rootNodeId].MarkTruncated("work");
            foreach (var pendingRoot in queue.Select(item => item.RootNodeId).Distinct(StringComparer.Ordinal))
                traversal[pendingRoot].MarkTruncated("work");
            gaps.Add(TruncatedGap("work", rootNodeId, graph));
        }
        void RecordNodeShape(
            TraversalAccumulator accumulator,
            string nodeId,
            bool frontier,
            bool callEdgeFilteredByCycle = false,
            bool edgeFilteredByDispatchCrossHop = false)
        {
            if (!graph.Nodes.TryGetValue(nodeId, out var node)) return;
            (frontier ? accumulator.FrontierNodeKinds : accumulator.LeafNodeKinds).Add(node.NodeKind);
            if (!string.IsNullOrWhiteSpace(node.SurfaceKind))
                (frontier ? accumulator.FrontierSurfaceKinds : accumulator.LeafSurfaceKinds).Add(node.SurfaceKind);
            if (!string.IsNullOrWhiteSpace(node.RuleId))
                (frontier ? accumulator.FrontierRuleIds : accumulator.LeafRuleIds).Add(node.RuleId);
            if (!frontier)
            {
                if (!string.IsNullOrWhiteSpace(node.EvidenceTier)) accumulator.LeafEvidenceTiers.Add(node.EvidenceTier);
                accumulator.LeafReconciliationStates.Add(LeafReconciliationState(node));
                accumulator.LeafCallEvidenceStates.Add(LeafCallEvidenceState(
                    graph,
                    node,
                    callEdgeFilteredByCycle,
                    edgeFilteredByDispatchCrossHop));
                accumulator.LeafSourceAvailabilityStates.Add(LeafSourceAvailabilityState(graph, node));
            }
        }
        void RecordQueuedFrontiers()
        {
            foreach (var pending in queue)
                RecordNodeShape(traversal[pending.RootNodeId], pending.NodeIds[^1], frontier: true);
        }
        while (queue.Count > 0 && paths.Count < maxPaths)
        {
            if (work >= maxTraversalWork) { RecordQueuedFrontiers(); ExhaustWork(queue.First!.Value.RootNodeId); break; }
            if (queue.Count > maxFrontier)
            {
                truncated = true;
                RecordQueuedFrontiers();
                foreach (var rootNodeId in queue.Select(item => item.RootNodeId).Distinct(StringComparer.Ordinal))
                    traversal[rootNodeId].MarkTruncated("frontier");
                gaps.Add(TruncatedGap("frontier", queue.First!.Value.NodeIds[0], graph));
                break;
            }

            var state = DequeueFirst();
            CountWork(state.RootNodeId);
            var currentNodeId = state.NodeIds[^1];
            if (terminalNodeIds.Contains(currentNodeId) && state.EdgeIds.Count > 0)
            {
                if (!inventoryDistinctTerminals || retainedPathRoutes.Add(PathRouteKey(state)))
                {
                    traversal[state.RootNodeId].TerminalPathCount++;
                    sequence++;
                    var path = ToPath($"path:{sequence:0000}", graph, state);
                    paths.Add(inventoryDistinctTerminals
                        ? path with
                        {
                            Notes =
                            [
                                .. path.Notes,
                                new CombinedPathNote(
                                    "BoundedPathDetail",
                                    "This alternate route was retained by bounded path enumeration. Terminal reachability completeness is reported separately; static path detail does not prove runtime execution.")
                            ]
                        }
                        : path);
                }
                YieldLegacyRoot(state.RootNodeId);
                continue;
            }

            if (state.EdgeIds.Count >= maxDepth)
            {
                truncated = true;
                RecordNodeShape(traversal[state.RootNodeId], currentNodeId, frontier: true);
                traversal[state.RootNodeId].MarkTruncated("depth");
                gaps.Add(Cutoff("depth", state));
                YieldLegacyRoot(state.RootNodeId);
                continue;
            }

            if (!graph.Outgoing.TryGetValue(currentNodeId, out var outgoing))
            {
                RecordNodeShape(traversal[state.RootNodeId], currentNodeId, frontier: false);
                YieldLegacyRoot(state.RootNodeId);
                continue;
            }

            IReadOnlyList<GraphEdge> orderedOutgoing = depthFirst
                ? new ReversedGraphEdges(outgoing)
                : outgoing;
            var enqueuedChild = false;
            var paused = false;
            var callEdgeFilteredByCycle = false;
            var edgeFilteredByDispatchCrossHop = false;
            for (var edgeIndex = state.NextOutgoingIndex; edgeIndex < orderedOutgoing.Count; edgeIndex++)
            {
                if (edgeIndex > state.NextOutgoingIndex && ShouldPauseLegacyRoot(state.RootNodeId))
                {
                    EnqueueFirst(state with
                    {
                        NextOutgoingIndex = edgeIndex,
                        TraversedOutgoing = state.TraversedOutgoing || enqueuedChild
                    });
                    paused = true;
                    break;
                }
                if (work >= maxTraversalWork)
                {
                    RecordNodeShape(traversal[state.RootNodeId], currentNodeId, frontier: true);
                    RecordQueuedFrontiers();
                    ExhaustWork(state.RootNodeId);
                    break;
                }
                CountWork(state.RootNodeId);
                var edge = orderedOutgoing[edgeIndex];
                // Root attachment preserves its evidence tier; it is not an IL call.
                // Once attached, source reconciliation/receiver/constructor edges
                // cannot be used to leave and re-enter the compiled call tree.
                if (compiledOnly && !CompiledBaselineAllowsEdge(edge.EdgeKind, state.CompiledBaselineEntered)) continue;
                if (terminalDistances is not null && terminalDistances.ContainsKey(state.RootNodeId)
                    && (!terminalDistances.TryGetValue(edge.ToNodeId, out var remainingDepth)
                    || remainingDepth > maxDepth - state.EdgeIds.Count - 1))
                {
                    // The over-approximate graph cannot finish this branch inside
                    // the depth cap. Retain an explicit depth gap; do not turn
                    // pruning into a NoBackendEvidence or completeness claim.
                    truncated = true;
                    traversal[state.RootNodeId].MarkTruncated("depth");
                    RecordNodeShape(traversal[state.RootNodeId], edge.ToNodeId, frontier: true);
                    gaps.Add(Cutoff("depth", state, edge, terminalDistances.ContainsKey(edge.ToNodeId)
                        ? "terminal-distance-exceeds-remaining-depth" : "terminal-route-not-found-within-depth-bound"));
                    continue;
                }
                if (IsDispatchCandidateCrossHop(graph, state, edge))
                {
                    edgeFilteredByDispatchCrossHop = true;
                    continue;
                }

                if (state.NodeIds.Contains(edge.ToNodeId, StringComparer.Ordinal))
                {
                    if (edge.EdgeKind == "calls") callEdgeFilteredByCycle = true;
                    // Symbol reconciliation is deliberately bidirectional so a
                    // bare syntax name and its unique qualified identity can
                    // share downstream evidence. Its reverse edge is an alias
                    // back-edge, not evidence that bounded traversal omitted a
                    // reachable branch.
                    if (edge.EdgeKind != "symbol-reconciliation")
                    {
                        truncated = true;
                        traversal[state.RootNodeId].MarkTruncated("cycle");
                        var prior = state.EdgeIds.Count > 0 ? graph.EdgesById[state.EdgeIds[^1]] : null;
                        var identityRoundtrip = prior is not null && IsPublishIdentityRoundtrip(
                            prior.EdgeKind, prior.FromNodeId, prior.ToNodeId, edge.EdgeKind, edge.FromNodeId, edge.ToNodeId);
                        gaps.Add(Cutoff("cycle", state, edge, identityRoundtrip ? "candidate-identity-roundtrip" : "repeated-node-cycle"));
                    }
                    continue;
                }

                var observation = traversal[state.RootNodeId];
                observation.ReachedNodeIds.Add(edge.ToNodeId);
                observation.TraversedEdgeIds.Add(edge.EdgeId);
                if (edge.EdgeKind != "legacy-root-selection")
                {
                    observation.DownstreamEdgeIds.Add(edge.EdgeId);
                    observation.TraversedEdgeKinds.Add(edge.EdgeKind);
                    observation.TraversedRuleIds.Add(edge.RuleId);
                }
                var next = new PathState(state.RootNodeId, [.. state.NodeIds, edge.ToNodeId], [.. state.EdgeIds, edge.EdgeId])
                { CompiledBaselineEntered = state.CompiledBaselineEntered || edge.EdgeKind != "legacy-root-selection" };
                if (depthFirst) EnqueueFirst(next);
                else EnqueueLast(next);
                reachedNodeIds.Add(edge.ToNodeId);
                enqueuedChild = true;
            }
            if (workExhausted) break;
            if (!paused && !state.TraversedOutgoing && !enqueuedChild)
                RecordNodeShape(
                    traversal[state.RootNodeId],
                    currentNodeId,
                    frontier: false,
                    callEdgeFilteredByCycle,
                    edgeFilteredByDispatchCrossHop);
            YieldLegacyRoot(state.RootNodeId);
        }

        if (paths.Count >= maxPaths && queue.Count > 0)
        {
            truncated = true;
            RecordQueuedFrontiers();
            foreach (var rootNodeId in queue.Select(item => item.RootNodeId).Distinct(StringComparer.Ordinal))
                traversal[rootNodeId].MarkTruncated("path");
            gaps.Add(TruncatedGap("path", queue.First!.Value.NodeIds[0], graph));
        }

        // Depth bounds ordinary evidence-path enumeration, but it should not
        // decide whether a supported terminal is discoverable. For roots that
        // reached the depth frontier without a terminal, perform one bounded,
        // cycle-safe reachability prewalk and retain a deterministic shortest
        // terminal witness. Other truncated branches remain explicitly partial.
        // The prewalk enforces the same compiled-baseline edge scope as the
        // main traversal, so compiled-only queries recover witnesses through
        // compiled-legal edges only; a root with no compiled-legal terminal
        // keeps its depth gap.
        if (!inventoryDistinctTerminals && !workExhausted && paths.Count < maxPaths && terminalNodeIds.Count > 0)
        {
            foreach (var start in starts
                .OrderBy(node => node.SourceLabel, StringComparer.Ordinal)
                .ThenBy(node => node.DisplayName, StringComparer.Ordinal)
                .ThenBy(node => node.NodeId, StringComparer.Ordinal))
            {
                var accumulator = traversal[start.NodeId];
                if (accumulator.TerminalPathCount > 0
                    || !accumulator.TruncationReasons.Contains("depth")
                    || paths.Count >= maxPaths)
                    continue;

                var remainingWork = maxTraversalWork - work;
                if (remainingWork <= 0)
                {
                    ExhaustWork(start.NodeId);
                    break;
                }

                var witness = FindShortestTerminalWitness(
                    graph,
                    start.NodeId,
                    terminalNodeIds,
                    maxFrontier,
                    remainingWork,
                    compiledOnly);
                work += witness.Work;
                if (witness.FrontierExceeded)
                {
                    truncated = true;
                    accumulator.MarkTruncated("frontier");
                    gaps.Add(TruncatedGap("frontier", witness.FrontierNodeId ?? start.NodeId, graph));
                }
                if (witness.WorkExhausted)
                {
                    ExhaustWork(start.NodeId);
                    break;
                }
                if (witness.State is null) continue;

                foreach (var nodeId in witness.State.NodeIds.Skip(1))
                {
                    accumulator.ReachedNodeIds.Add(nodeId);
                    reachedNodeIds.Add(nodeId);
                }
                foreach (var edgeId in witness.State.EdgeIds)
                {
                    var edge = graph.EdgesById[edgeId];
                    accumulator.TraversedEdgeIds.Add(edgeId);
                    if (edge.EdgeKind == "legacy-root-selection") continue;
                    accumulator.DownstreamEdgeIds.Add(edgeId);
                    accumulator.TraversedEdgeKinds.Add(edge.EdgeKind);
                    accumulator.TraversedRuleIds.Add(edge.RuleId);
                }
                accumulator.TerminalPathCount++;
                sequence++;
                var path = ToPath($"path:{sequence:0000}", graph, witness.State);
                paths.Add(path with
                {
                    Notes =
                    [
                        .. path.Notes,
                        new CombinedPathNote(
                            "TerminalReachabilityPrewalk",
                            $"A cycle-safe bounded reachability prewalk found this shortest terminal witness after ordinary path enumeration reached its configured depth of {maxDepth}. Other branches can remain partial, and static reachability does not prove runtime execution.")
                    ]
                });
            }
        }

        return new SearchResult(
            paths,
            gaps,
            truncated,
            reachedNodeIds,
            traversal.ToDictionary(
                item => item.Key,
                item => new CombinedDependencyTraversalObservation(
                    item.Value.ReachedNodeIds.Count,
                    item.Value.TraversedEdgeIds.Count,
                    item.Value.DownstreamEdgeIds.Count,
                    item.Value.TerminalPathCount,
                    item.Value.Truncated,
                    item.Value.TruncationReasons.OrderBy(value => value, StringComparer.Ordinal).ToArray())
                {
                    LeafNodeKinds = BoundedTraversalDiagnosticValues(item.Value.LeafNodeKinds),
                    LeafSurfaceKinds = BoundedTraversalDiagnosticValues(item.Value.LeafSurfaceKinds),
                    LeafRuleIds = BoundedTraversalDiagnosticValues(item.Value.LeafRuleIds),
                    LeafEvidenceTiers = BoundedTraversalDiagnosticValues(item.Value.LeafEvidenceTiers),
                    LeafReconciliationStates = BoundedTraversalDiagnosticValues(item.Value.LeafReconciliationStates),
                    LeafCallEvidenceStates = BoundedTraversalDiagnosticValues(item.Value.LeafCallEvidenceStates),
                    LeafSourceAvailabilityStates = BoundedTraversalDiagnosticValues(item.Value.LeafSourceAvailabilityStates),
                    FrontierNodeKinds = BoundedTraversalDiagnosticValues(item.Value.FrontierNodeKinds),
                    FrontierSurfaceKinds = BoundedTraversalDiagnosticValues(item.Value.FrontierSurfaceKinds),
                    FrontierRuleIds = BoundedTraversalDiagnosticValues(item.Value.FrontierRuleIds),
                    TraversedEdgeKinds = BoundedTraversalDiagnosticValues(item.Value.TraversedEdgeKinds),
                    TraversedRuleIds = BoundedTraversalDiagnosticValues(item.Value.TraversedRuleIds),
                    DiagnosticShapesTruncated = item.Value.DiagnosticShapeValueCount > MaxTraversalDiagnosticShapes,
                    TerminalReachabilityComplete = item.Value.TerminalReachabilityComplete,
                    DistinctReachableTerminalCount = item.Value.ReachableTerminalNodeIds.Count,
                    MinimumTerminalDistance = item.Value.MinimumTerminalDistance,
                    TerminalReachabilityLimitReasons = item.Value.TerminalReachabilityLimitReasons.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                    PathEnumerationTruncated = item.Value.PathEnumerationTruncated,
                    PathEnumerationTruncationReasons = item.Value.PathEnumerationTruncationReasons.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                    ReachableTerminalNodeIds = item.Value.ReachableTerminalNodeIds.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                    ReachedNodeIds = item.Value.ReachedNodeIds.OrderBy(value => value, StringComparer.Ordinal).ToArray()
                },
                StringComparer.Ordinal)) { Work = work };
    }

    private static TerminalInventoryResult FindDistinctTerminalWitnesses(
        EvidenceGraph graph,
        IReadOnlyList<GraphNode> starts,
        IReadOnlySet<string> terminalNodeIds,
        int maxPaths,
        int maxFrontier,
        int maxWork,
        IReadOnlyDictionary<string, TraversalAccumulator> traversal,
        ISet<string> reachedNodeIds)
    {
        var queue = new Queue<TerminalInventoryKey>();
        var predecessors = new Dictionary<TerminalInventoryKey, TerminalInventoryPredecessor?>();
        var pendingByRoot = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var start in starts
            .OrderBy(node => node.SourceLabel, StringComparer.Ordinal)
            .ThenBy(node => node.DisplayName, StringComparer.Ordinal)
            .ThenBy(node => node.NodeId, StringComparer.Ordinal))
        {
            var key = new TerminalInventoryKey(start.NodeId, start.NodeId, DispatchTraversalMode.None);
            predecessors.Add(key, null);
            queue.Enqueue(key);
            pendingByRoot[start.NodeId] = 1;
        }

        var witnesses = new List<PathState>();
        var work = 0;
        string? limitReason = null;
        string? limitNodeId = null;

        void Enqueue(TerminalInventoryKey key)
        {
            queue.Enqueue(key);
            pendingByRoot[key.RootNodeId] = pendingByRoot.GetValueOrDefault(key.RootNodeId) + 1;
        }

        TerminalInventoryKey Dequeue()
        {
            var key = queue.Dequeue();
            if (pendingByRoot[key.RootNodeId] == 1) pendingByRoot.Remove(key.RootNodeId);
            else pendingByRoot[key.RootNodeId]--;
            return key;
        }

        void MarkIncomplete(string reason, string nodeId, string? activeRoot = null)
        {
            limitReason = reason;
            limitNodeId = nodeId;
            var affectedRoots = queue.Select(item => item.RootNodeId).ToHashSet(StringComparer.Ordinal);
            if (activeRoot is not null) affectedRoots.Add(activeRoot);
            foreach (var root in affectedRoots)
                traversal[root].MarkTerminalReachabilityIncomplete(reason);
        }

        while (queue.Count > 0)
        {
            if (queue.Count > maxFrontier)
            {
                MarkIncomplete("frontier", queue.Peek().NodeId);
                break;
            }
            if (work >= maxWork)
            {
                MarkIncomplete("work", queue.Peek().NodeId);
                break;
            }

            var current = Dequeue();
            work++;
            var accumulator = traversal[current.RootNodeId];
            if (!string.Equals(current.NodeId, current.RootNodeId, StringComparison.Ordinal)
                && terminalNodeIds.Contains(current.NodeId))
            {
                if (accumulator.ReachableTerminalNodeIds.Add(current.NodeId))
                {
                    var distance = predecessors[current]?.Distance ?? 0;
                    accumulator.MinimumTerminalDistance = accumulator.MinimumTerminalDistance is null
                        ? distance
                        : Math.Min(accumulator.MinimumTerminalDistance.Value, distance);
                    if (witnesses.Count >= maxPaths)
                    {
                        MarkIncomplete("path", current.NodeId, current.RootNodeId);
                        break;
                    }
                    witnesses.Add(ReconstructTerminalWitness(current, predecessors));
                }
                if (!pendingByRoot.ContainsKey(current.RootNodeId)) accumulator.TerminalReachabilityComplete = true;
                continue;
            }

            if (graph.Outgoing.TryGetValue(current.NodeId, out var outgoing))
            {
                foreach (var edge in outgoing)
                {
                    if (work >= maxWork)
                    {
                        MarkIncomplete("work", current.NodeId, current.RootNodeId);
                        break;
                    }
                    work++;
                    if (!TryAdvanceDispatchMode(current.DispatchMode, edge, out var nextMode)) continue;
                    var next = new TerminalInventoryKey(current.RootNodeId, edge.ToNodeId, nextMode);
                    if (predecessors.ContainsKey(next)) continue;
                    if (queue.Count >= maxFrontier)
                    {
                        MarkIncomplete("frontier", edge.ToNodeId, current.RootNodeId);
                        break;
                    }
                    predecessors.Add(
                        next,
                        new TerminalInventoryPredecessor(
                            current,
                            edge.EdgeId,
                            (predecessors[current]?.Distance ?? 0) + 1));

                    Enqueue(next);
                    accumulator.ReachedNodeIds.Add(edge.ToNodeId);
                    accumulator.TraversedEdgeIds.Add(edge.EdgeId);
                    reachedNodeIds.Add(edge.ToNodeId);
                    if (edge.EdgeKind != "legacy-root-selection")
                    {
                        accumulator.DownstreamEdgeIds.Add(edge.EdgeId);
                        accumulator.TraversedEdgeKinds.Add(edge.EdgeKind);
                        accumulator.TraversedRuleIds.Add(edge.RuleId);
                    }
                }
            }
            if (limitReason is not null) break;
            if (!pendingByRoot.ContainsKey(current.RootNodeId)) accumulator.TerminalReachabilityComplete = true;
        }

        foreach (var accumulator in traversal.Values)
            accumulator.TerminalPathCount = accumulator.ReachableTerminalNodeIds.Count;

        return new TerminalInventoryResult(witnesses, work, limitReason, limitNodeId);
    }

    private static PathState ReconstructTerminalWitness(
        TerminalInventoryKey terminal,
        IReadOnlyDictionary<TerminalInventoryKey, TerminalInventoryPredecessor?> predecessors)
    {
        var nodes = new List<string>();
        var edges = new List<string>();
        var cursor = terminal;
        while (true)
        {
            nodes.Add(cursor.NodeId);
            var predecessor = predecessors[cursor];
            if (predecessor is null) break;
            edges.Add(predecessor.EdgeId);
            cursor = predecessor.Previous;
        }
        nodes.Reverse();
        edges.Reverse();
        RemoveTerminalWitnessCycles(nodes, edges);
        return new PathState(terminal.RootNodeId, nodes, edges);
    }

    private static void RemoveTerminalWitnessCycles(List<string> nodes, List<string> edges)
    {
        while (true)
        {
            var firstByNode = new Dictionary<string, int>(StringComparer.Ordinal);
            var removed = false;
            for (var index = 0; index < nodes.Count; index++)
            {
                if (!firstByNode.TryAdd(nodes[index], index))
                {
                    var first = firstByNode[nodes[index]];
                    nodes.RemoveRange(first + 1, index - first);
                    edges.RemoveRange(first, index - first);
                    removed = true;
                    break;
                }
            }
            if (!removed) return;
        }
    }

    private static TerminalWitnessResult FindShortestTerminalWitness(
        EvidenceGraph graph,
        string rootNodeId,
        IReadOnlySet<string> terminalNodeIds,
        int maxFrontier,
        int maxWork,
        bool compiledOnly)
    {
        var root = new TerminalWitnessKey(rootNodeId, DispatchTraversalMode.None);
        var queue = new Queue<TerminalWitnessKey>();
        var predecessors = new Dictionary<TerminalWitnessKey, TerminalWitnessPredecessor?>
        {
            [root] = null
        };
        queue.Enqueue(root);
        var work = 0;

        while (queue.Count > 0)
        {
            if (queue.Count > maxFrontier)
                return new TerminalWitnessResult(null, work, false, true, queue.Peek().NodeId);
            if (work >= maxWork)
                return new TerminalWitnessResult(null, work, true, false, queue.Peek().NodeId);

            var current = queue.Dequeue();
            work++;
            if (!string.Equals(current.NodeId, rootNodeId, StringComparison.Ordinal)
                && terminalNodeIds.Contains(current.NodeId))
            {
                var nodes = new List<string>();
                var edges = new List<string>();
                var cursor = current;
                while (true)
                {
                    nodes.Add(cursor.NodeId);
                    var predecessor = predecessors[cursor];
                    if (predecessor is null) break;
                    edges.Add(predecessor.EdgeId);
                    cursor = predecessor.Previous;
                }
                nodes.Reverse();
                edges.Reverse();
                return new TerminalWitnessResult(
                    new PathState(rootNodeId, nodes, edges),
                    work,
                    false,
                    false,
                    null);
            }

            if (!graph.Outgoing.TryGetValue(current.NodeId, out var outgoing)) continue;
            foreach (var edge in outgoing)
            {
                // The witness BFS mirrors the compiled-baseline scope of the main
                // traversal: out-of-scope edges never join a witness path and never
                // consume the work budget (a source-heavy frontier must not starve
                // the compiled-legal search); the root-attachment entry edges stop
                // being legal once the baseline is entered.
                if (compiledOnly && !CompiledBaselineAllowsEdge(edge.EdgeKind, current.CompiledBaselineEntered)) continue;
                if (work >= maxWork)
                    return new TerminalWitnessResult(null, work, true, false, current.NodeId);
                work++;
                if (!TryAdvanceDispatchMode(current.DispatchMode, edge, out var nextMode)) continue;
                // The baseline bit is tracked only where it gates edges; mixed-mode
                // key identity stays byte-identical to the scope-less prewalk.
                var nextEntered = compiledOnly && (current.CompiledBaselineEntered || edge.EdgeKind != "legacy-root-selection");
                // Compiled-only witnesses are node-simple: a baseline-state split must
                // never turn a walk that revisits a node into the "shortest" witness.
                // The simplicity scan is charged to the same work bound as the BFS so
                // a long forward chain cannot escape the budget with Θ(N²) scanning.
                var chainExhausted = false;
                if (compiledOnly
                    && NodeAlreadyOnWitnessChain(predecessors, current, edge.ToNodeId, maxWork, ref work, out chainExhausted))
                    continue;
                if (chainExhausted)
                    return new TerminalWitnessResult(null, work, true, false, current.NodeId);
                var next = new TerminalWitnessKey(edge.ToNodeId, nextMode, nextEntered);
                if (predecessors.ContainsKey(next)) continue;
                if (queue.Count >= maxFrontier)
                    return new TerminalWitnessResult(null, work, false, true, edge.ToNodeId);
                predecessors.Add(next, new TerminalWitnessPredecessor(current, edge.EdgeId));
                queue.Enqueue(next);
            }
        }

        return new TerminalWitnessResult(null, work, false, false, null);
    }

    /// Walks the predecessor chain of a BFS state; used to keep compiled-only
    /// witnesses node-simple (no revisited node IDs on one witness path). Every
    /// step is charged against the same work bound as the BFS itself.
    private static bool NodeAlreadyOnWitnessChain(
        Dictionary<TerminalWitnessKey, TerminalWitnessPredecessor?> predecessors,
        TerminalWitnessKey current,
        string nodeId,
        int maxWork,
        ref int work,
        out bool exhausted)
    {
        exhausted = false;
        var cursor = current;
        while (true)
        {
            if (work >= maxWork)
            {
                exhausted = true;
                return false;
            }
            work++;
            if (string.Equals(cursor.NodeId, nodeId, StringComparison.Ordinal)) return true;
            var predecessor = predecessors[cursor];
            if (predecessor is null) return false;
            cursor = predecessor.Previous;
        }
    }

    private static bool TryAdvanceDispatchMode(
        DispatchTraversalMode current,
        GraphEdge edge,
        out DispatchTraversalMode next)
    {
        var edgeKind = edge.EdgeKind;
        var nonvirtualTarget = (current & DispatchTraversalMode.NonvirtualTarget) != 0;
        current &= ~DispatchTraversalMode.NonvirtualTarget;
        next = current;
        if (edgeKind is "implements" or "overrides")
        {
            if (current == DispatchTraversalMode.Candidate) return false;
            next = DispatchTraversalMode.Relationship;
        }
        else if (edgeKind is "interface-candidate" or "override-candidate")
        {
            if (nonvirtualTarget) return false;
            if (current == DispatchTraversalMode.Relationship) return false;
            next = DispatchTraversalMode.Candidate;
        }
        if (edge.SuppressTargetDispatch) next |= DispatchTraversalMode.NonvirtualTarget;
        return true;
    }

    private static bool IsDispatchCandidateCrossHop(EvidenceGraph graph, PathState state, GraphEdge edge)
    {
        if (state.EdgeIds.Count == 0)
        {
            return false;
        }

        var isRelationshipEdge = edge.EdgeKind is "implements" or "overrides";
        var isCandidateEdge = edge.EdgeKind is "interface-candidate" or "override-candidate";
        if (isCandidateEdge && graph.EdgesById[state.EdgeIds[^1]].SuppressTargetDispatch)
            return true;
        if (!isRelationshipEdge && !isCandidateEdge)
        {
            return false;
        }

        var hasRelationshipHop = false;
        var hasCandidateHop = false;
        foreach (var edgeId in state.EdgeIds)
        {
            var prior = graph.EdgesById[edgeId];
            hasRelationshipHop = hasRelationshipHop || prior.EdgeKind is "implements" or "overrides";
            hasCandidateHop = hasCandidateHop || prior.EdgeKind is "interface-candidate" or "override-candidate";
        }

        return (isCandidateEdge && hasRelationshipHop)
            || (isRelationshipEdge && hasCandidateHop);
    }

    private static CombinedPath ToPath(string pathId, EvidenceGraph graph, PathState state)
    {
        var nodes = state.NodeIds.Select(nodeId => graph.Nodes[nodeId].ToReportNode()).ToArray();
        var edges = state.EdgeIds.Select(edgeId => graph.EdgesById[edgeId].ToReportEdge()).ToArray();
        ProjectCompiledCommandValues(graph, nodes, edges);
        var classification = Classify(edges);
        return new CombinedPath(
            pathId,
            classification,
            Confidence(classification),
            edges.Length,
            nodes[0].NodeId,
            nodes[^1].NodeId,
            nodes,
            edges,
            edges.SelectMany(edge => edge.SupportingFactIds).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            edges.SelectMany(edge => edge.SupportingCombinedEdgeIds).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            NotesFor(edges));
    }

    private static CombinedPath ToNoBackendEvidencePath(string pathId, GraphNode root)
    {
        var node = root.ToReportNode();
        return new CombinedPath(
            pathId,
            CombinedDependencyPathClassifications.NoBackendEvidence,
            "Low",
            0,
            node.NodeId,
            node.NodeId,
            [SanitizeNode(node)],
            [],
            node.CombinedFactId is null ? [] : [node.CombinedFactId],
            [],
            [
                new CombinedPathNote("NoBackendEvidence", "No backend evidence found under available full coverage; absence is not proven."),
                new CombinedPathNote("StaticEvidenceOnly", "Legacy flow results are static evidence and do not prove runtime execution.")
            ]);
    }

    private static CombinedPath ToLegacyPath(CombinedPath path, EvidenceGraph graph)
    {
        var classification = NormalizeClassification(ClassifyLegacy(path, graph), legacyMode: true);
        var notes = path.Notes
            .Append(new CombinedPathNote("StaticEvidenceOnly", "Possible static path evidence only; this does not prove runtime execution, branch feasibility, service reachability, SQL execution, or production use."))
            .Concat(path.Nodes.Any(node => node.NodeKind == "remoting-object")
                ? [new CombinedPathNote("RemotingObjectShapeOnly", "MarshalByRefObject evidence is object-shape evidence only; it does not prove hosting, activation, reachability, deployment, process boundary, lifetime, or production use.")]
                : [])
            .Append(new CombinedPathNote("LegacyFlowRules", string.Join(",", LegacyFlowRuleIdsFor(path).OrderBy(value => value, StringComparer.Ordinal))))
            .DistinctBy(note => $"{note.Code}\0{note.Message}")
            .OrderBy(note => note.Code, StringComparer.Ordinal)
            .ThenBy(note => note.Message, StringComparer.Ordinal)
            .ToArray();
        return path with
        {
            Classification = classification,
            Confidence = Confidence(classification),
            Nodes = path.Nodes.Select(SanitizeNode).ToArray(),
            Edges = path.Edges.Select(SanitizeEdge).ToArray(),
            Notes = notes
        };
    }

    private static string ClassifyLegacy(CombinedPath path, EvidenceGraph graph)
    {
        if (path.Classification == CombinedDependencyPathClassifications.NoBackendEvidence)
        {
            return CombinedDependencyPathClassifications.NoBackendEvidence;
        }

        if (path.Edges.Any(edge => edge.EvidenceTier == EvidenceTiers.Tier4Unknown)
            || path.Edges.Any(edge => edge.Classification == CombinedEndpointClassifications.UnknownAnalysisGap))
        {
            return CombinedDependencyPathClassifications.AnalysisGap;
        }

        if (path.Nodes.Any(node => node.EvidenceTier == EvidenceTiers.Tier4Unknown))
        {
            return CombinedDependencyPathClassifications.ReducedCoverage;
        }

        var terminal = path.Nodes.LastOrDefault();
        if (terminal is not null && IsRemotingSurface(terminal.SurfaceKind))
        {
            if (path.Edges.Any(edge => edge.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual)
                || path.Edges.Any(edge => edge.EdgeKind is "interface-candidate" or "override-candidate")
                || path.Edges.Any(edge => edge.EdgeKind == "symbol-reconciliation" || IsLegacyFlowProjectionEdge(edge.EdgeKind))
                || path.Nodes.Any(node => node.NodeKind == "remoting-object")
                || terminal.SurfaceKind is "remoting-channel" or "remoting-object" or "remoting-api")
            {
                return CombinedDependencyPathClassifications.NeedsReviewStaticPath;
            }

            return CombinedDependencyPathClassifications.ProbableStaticPath;
        }

        var genericTerminal = terminal is not null && IsGenericTerminalKey(terminal.SurfaceName ?? terminal.DisplayName);
        var highFanOut = terminal is not null
            && graph.Edges.HasAtLeastIncomingEdges(terminal.NodeId, 5);
        if (path.Edges.Any(edge => edge.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual)
            || path.Edges.Any(edge => edge.EdgeKind is "interface-candidate" or "override-candidate")
            || path.Edges.Any(edge => edge.EdgeKind == "symbol-reconciliation" || IsLegacyFlowProjectionEdge(edge.EdgeKind))
            || path.Edges.Any(edge => edge.EdgeKind == "endpoint-match" && edge.Classification != CombinedEndpointClassifications.MatchedEndpoint)
            || genericTerminal
            || highFanOut)
        {
            return CombinedDependencyPathClassifications.NeedsReviewStaticPath;
        }

        if (path.Edges.Any(edge => edge.EvidenceTier == EvidenceTiers.Tier2Structural)
            || path.Nodes.Any(node => node.EvidenceTier == EvidenceTiers.Tier2Structural)
            || path.Edges.Any(edge => edge.EdgeKind is "wcf-service-reference" or "legacy-data-link"))
        {
            return CombinedDependencyPathClassifications.ProbableStaticPath;
        }

        return CombinedDependencyPathClassifications.StrongStaticPath;
    }

    private static bool IsRemotingSurface(string? surfaceKind)
    {
        return surfaceKind is "remoting-endpoint" or "remoting-registration" or "remoting-channel" or "remoting-object" or "remoting-api";
    }

    private static bool IsLegacyFlowProjectionEdge(string? edgeKind)
    {
        return edgeKind is "webforms-event-flow-projection"
            or "winforms-handler-flow-projection"
            or "webforms-handler-call-support-projection";
    }

    private static IReadOnlyList<string> LegacyFlowRuleIdsFor(CombinedPath path)
    {
        var rules = new SortedSet<string>(StringComparer.Ordinal)
        {
            RuleIds.LegacyFlowClassification,
            RuleIds.LegacyFlowReport
        };
        foreach (var node in path.Nodes)
        {
            if (!string.IsNullOrWhiteSpace(node.RuleId))
            {
                rules.Add(node.RuleId);
            }
        }

        foreach (var edge in path.Edges)
        {
            rules.Add(edge.RuleId);
        }

        return rules.ToArray();
    }

    private static CombinedPathNode SanitizeNode(CombinedPathNode node)
    {
        return node with
        {
            DisplayName = SafeDisplay(node.DisplayName) ?? "redacted",
            SourceLabel = SafeSourceLabel(node.SourceLabel),
            FilePath = node.FilePath is null ? null : SafePath(node.FilePath),
            SurfaceName = SafeDisplay(node.SurfaceName),
            OperationName = SafeDisplay(node.OperationName),
            TableName = SafeDisplay(node.TableName),
            ColumnNames = SafeDisplay(node.ColumnNames),
            PackageName = SafeDisplay(node.PackageName),
            ConfigKey = SafeDisplay(node.ConfigKey)
        };
    }

    private static CombinedPathEdge SanitizeEdge(CombinedPathEdge edge)
    {
        return edge with { FilePath = edge.FilePath is null ? null : SafePath(edge.FilePath) };
    }

    internal static string? CutoffDiagnosticMessage(string? cause) => cause switch
    {
        "terminal-route-not-found-within-depth-bound" => "Reverse terminal filtering found no route within its search bound; this does not establish forward depth exhaustion. The candidate edge was not traversed. Its target or downstream edges may still exist in the full evidence graph. Longer routes, missing evidence, or a branch without a supported terminal remain possible.",
        "terminal-distance-exceeds-remaining-depth" => "The known terminal distance exceeds the remaining path depth. The candidate edge was not traversed.",
        "candidate-identity-roundtrip" => "An immediate return across a publish-member identity candidate was skipped. This is not evidence of application recursion.",
        "depth-limit-reached" => "Traversal reached the configured edge-depth limit. Coverage remains partial.",
        "repeated-node-cycle" => "Traversal skipped a repeated node. This static cycle is not proof of runtime recursion.",
        _ => null
    };

    internal static CombinedPathGap SanitizeGap(CombinedPathGap gap)
    {
        return gap with
        {
            Classification = NormalizeClassification(gap.Classification, legacyMode: true),
            SourceLabel = gap.SourceLabel is null ? null : SafeSourceLabel(gap.SourceLabel),
            // Regenerate only fixed scanner-owned prose. Never exempt the
            // incoming message or any source-derived field from redaction.
            Message = (gap.GapKind == "TruncatedByLimit" && gap.RuleId == TruncationGapRuleId
                ? CutoffDiagnosticMessage(gap.CutoffCause) : null) ?? SafeDisplay(gap.Message) ?? "redacted",
            FilePath = gap.FilePath is null ? null : SafePath(gap.FilePath),
            CutoffWitness = gap.CutoffWitness is not { } witness ? null : witness with
            {
                Nodes = witness.Nodes.Select(SanitizeNode).ToArray(),
                Edges = witness.Edges.Select(SanitizeEdge).ToArray()
            }
        };
    }

    internal static string Classify(IReadOnlyList<CombinedPathEdge> edges)
    {
        if (edges.Any(edge => edge.Classification == CombinedEndpointClassifications.UnknownAnalysisGap))
        {
            return CombinedDependencyPathClassifications.UnknownAnalysisGap;
        }

        if (edges.Any(edge => edge.EdgeKind is "interface-candidate" or "override-candidate")
            || edges.Any(edge => edge.EdgeKind == "endpoint-match" && (edge.Classification != CombinedEndpointClassifications.MatchedEndpoint || edge.EvidenceTier != EvidenceTiers.Tier2Structural))
            || edges.Any(edge => edge.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual))
        {
            return CombinedDependencyPathClassifications.NeedsReviewPath;
        }

        if (edges.Any(edge => edge.EvidenceTier == EvidenceTiers.Tier2Structural))
        {
            return CombinedDependencyPathClassifications.ProbableStaticPath;
        }

        return CombinedDependencyPathClassifications.StrongStaticPath;
    }

    private static IReadOnlyList<CombinedPathNote> NotesFor(IReadOnlyList<CombinedPathEdge> edges)
    {
        var notes = new List<CombinedPathNote>();
        var valueOriginClassification = ClassifyValueOrigin(edges);
        if (valueOriginClassification is not null)
        {
            notes.Add(new CombinedPathNote(
                "ValueOriginClassification",
                $"{valueOriginClassification}: value-origin context is additive and does not replace the canonical path classification."));
        }

        if (edges.Any(edge => edge.EdgeKind == "endpoint-match"))
        {
            notes.Add(new CombinedPathNote("StaticEndpointEvidence", "Endpoint hops are static method/path evidence and do not prove runtime traffic or reachability."));
        }

        if (edges.Any(edge => edge.EdgeKind == "parameter-forward"))
        {
            notes.Add(new CombinedPathNote("ParameterForwardingBoundary", "Parameter-forwarding hops are direct static argument evidence, not full taint analysis or mutation tracking."));
        }

        if (edges.Any(edge => edge.EdgeKind is "calls" or "creates" or "inherits" or "implements" or "overrides"))
        {
            notes.Add(new CombinedPathNote("StaticCodeEvidence", "Code relationship hops do not prove dynamic dispatch, runtime DI, reflection, branch feasibility, collection contents, or serializer behavior."));
        }

        if (edges.Any(edge => edge.EdgeKind == FrameworkVersionCandidateEdge))
        {
            notes.Add(new CombinedPathNote("FrameworkSignatureCandidate", "This route includes a unique embedded desktop framework-version signature candidate. Declaring assembly identity remains exact, but runtime binding and compatibility are unproven; argument and return-value propagation cannot cross this candidate."));
        }

        if (edges.Any(edge => edge.EdgeKind == "explicit-reference-member-candidate"))
            notes.Add(new CombinedPathNote("ExplicitReferenceMemberCandidate", "The compiler reference bytes and complete member identity match one retained compiled method. Original-build correspondence and runtime loading remain unproven; provenance is unchanged and command values are not propagated across this candidate."));
        if (edges.Any(edge => edge.EdgeKind is "compiled-source-identity" or "projectless-source-pdb-identity" or "compiled-il-call" or "compiled-il-callvirt-candidate"))
        {
            notes.Add(new CombinedPathNote("BoundCompiledIlEvidence", "Exact bound source identity or uniquely owned checksum-matched PDB sequence points and admitted IL call operands are static evidence only. They do not prove execution, branch feasibility, virtual dispatch, or external assembly resolution."));
        }

        if (edges.Any(edge => edge.EdgeKind is "projectless-publish-method-candidate" or "projectless-publish-member-candidate"))
        {
            notes.Add(new CombinedPathNote("ProjectlessPublishMethodCandidate", "Verified no-PDB publish inputs plus unique qualified source and bound metadata declarations give review-only candidates, not exact source-method identity, execution, or runtime page activation."));
        }

        if (edges.Any(edge => edge.EdgeKind is "interface-candidate" or "override-candidate"))
        {
            notes.Add(new CombinedPathNote("StaticDispatchCandidate", "Interface or override candidate hops are static review evidence and do not prove runtime dispatch, dependency-injection target selection, or object lifetime."));
        }

        if (edges.Any(edge => edge.RegistrationContext == StaticDispatchRegistrationContexts.Candidate))
        {
            notes.Add(new CombinedPathNote("DependencyRegistrationContext", "A statically visible DI registration agrees with an existing relationship-backed candidate; this is review context only and does not prove runtime binding, registration order, lifetime, or execution."));
        }

        if (edges.Any(edge => edge.EdgeKind == "symbol-reconciliation"))
        {
            notes.Add(new CombinedPathNote("SymbolReconciliationBoundary", "Symbol reconciliation hops connect source-local symbol names when deterministic aliases match; they are review-tier evidence, not compiler-resolved call evidence."));
        }

        if (edges.Any(edge => edge.EdgeKind == "projectless-vb-receiver-bridge"))
        {
            notes.Add(new CombinedPathNote("ProjectlessVisualBasicReceiverBridge", "This review-tier hop joins a syntax-only VB invocation using one uniquely retained receiver provenance plus method identity. Provenance may be a local or direct inline object creation, one explicit caller parameter/local/field type, an exact namespace-qualified retained type, a containing-type field initializer, one typed field reached through a unique retained syntax-only base-type chain, or the exact containing type for an unqualified implicit-Me or explicit Me/MyClass call; local creation takes precedence. It may continue from a reached syntax method through another independently supported receiver call. It prefers one semantic type/name/arity declaration; under reduced semantic coverage it requires one syntax type/name declaration and an exact arity-bearing member-body symbol. Only after receiver identity is unique may exact ordered text-only argument/parameter types eliminate different-signature overloads. Partial argument types may narrow candidates only when every unresolved position has the same retained parameter type across all candidates. Named, wholly unknown, conflicting, or signature-incomplete evidence does not authorize that filter. Ambiguous receiver, inheritance, field, signature, or target evidence fails closed. The resulting target hop is not compiler-resolved call evidence or proof of runtime execution."));
        }

        if (edges.Any(edge => edge.EdgeKind == "projectless-vb-constructor-bridge"))
        {
            notes.Add(new CombinedPathNote("ProjectlessVisualBasicConstructorBridge", "This syntax-only review hop connects one VB object creation to a unique explicit constructor with retained body evidence by type identity and arity. It permits static analysis of constructor side effects, including an inline New expression, but does not prove property values, runtime execution, or successful binding. Ambiguous or unavailable constructor bodies fail closed."));
        }

        if (edges.Any(edge => edge.EdgeKind is "remoting-evidence" or "remoting-channel-link"))
        {
            notes.Add(new CombinedPathNote("StaticRemotingEvidence", "Static Remoting evidence marks a boundary candidate only; it does not prove runtime channel setup, object activation, process boundary, deployment, reachability, lifetime, or production use."));
        }

        return notes
            .OrderBy(note => note.Code, StringComparer.Ordinal)
            .ThenBy(note => note.Message, StringComparer.Ordinal)
            .ToArray();
    }

    internal static string? ClassifyValueOrigin(IReadOnlyList<CombinedPathEdge> edges)
    {
        var valueEdges = edges
            .Where(edge => edge.EdgeKind is "parameter-forward" or "argument-passed")
            .ToArray();
        if (valueEdges.Length == 0)
        {
            return null;
        }

        if (valueEdges.Any(edge => edge.EvidenceTier == EvidenceTiers.Tier4Unknown)
            || Classify(edges) == CombinedDependencyPathClassifications.UnknownAnalysisGap)
        {
            return CombinedValueOriginClassifications.UnknownAnalysisGap;
        }

        if (edges.Any(edge => edge.EdgeKind == "symbol-reconciliation")
            || valueEdges.Any(edge => edge.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual)
            || edges.Any(edge => edge.EdgeKind == "endpoint-match" && edge.Classification != CombinedEndpointClassifications.MatchedEndpoint))
        {
            return CombinedValueOriginClassifications.NeedsReviewValuePath;
        }

        if (edges.Any(edge => edge.EvidenceTier == EvidenceTiers.Tier2Structural)
            || valueEdges.Any(edge => edge.EvidenceTier != EvidenceTiers.Tier1Semantic))
        {
            return CombinedValueOriginClassifications.ProbableStaticValuePath;
        }

        return CombinedValueOriginClassifications.StrongStaticValuePath;
    }

    private static SelectorResolution ResolveStartNodes(CombinedDependencyPathOptions options, EvidenceGraph graph, string? sourceFilter)
    {
        var legacyMode = options.IncludeLegacyRoots || IsLegacyView(options.View);
        IEnumerable<GraphNode> candidates;
        if (options.SymbolRoots is not null)
        {
            var roots = options.SymbolRoots.ToHashSet();
            candidates = graph.Nodes.Values.Where(node => node.NodeKind is "Method" or "Symbol"
                && node.ScanId is not null && node.CommitSha is not null && node.SymbolId is not null
                && roots.Contains(new(node.SourceIndexId, node.ScanId, node.CommitSha, node.SymbolId)));
        }
        else if (!string.IsNullOrWhiteSpace(options.FromEndpoint))
        {
            var endpoint = ParseEndpointSelector(options.FromEndpoint);
            candidates = graph.Nodes.Values.Where(node =>
                node.NodeKind is "EndpointClient" or "EndpointRoute"
                && CombinedDependencyReporter.MethodsCompatible(endpoint.Method, node.HttpMethod ?? "ANY")
                && string.Equals(node.NormalizedPathKey, endpoint.PathKey, StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(options.FromSymbol))
            {
                var selector = options.FromSymbol.Trim();
                candidates = candidates.Where(node => EndpointNodeMatchesSymbol(graph, node, selector));
            }
        }
        else if (!string.IsNullOrWhiteSpace(options.FromWebFormsEvent))
        {
            var selector = options.FromWebFormsEvent.Trim();
            candidates = graph.Nodes.Values.Where(node =>
                node.NodeKind is "webforms-event" or "webforms-lifecycle"
                && WebFormsRootMatches(node, selector));
        }
        else if (!string.IsNullOrWhiteSpace(options.FromSymbol))
        {
            var selector = options.FromSymbol.Trim();
            candidates = graph.Nodes.Values.Where(node =>
                node.NodeKind is "Symbol" or "Method" or "Type" or "webforms-event" or "webforms-lifecycle" or "EndpointRoute" or "wcf-operation"
                && NodeMatchesSymbol(node, selector, options.ExactFromSymbol));
        }
        else if (!string.IsNullOrWhiteSpace(sourceFilter))
        {
            candidates = graph.Nodes.Values.Where(node => string.Equals(node.SourceLabel, sourceFilter, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            var matchedClientIds = graph.Edges
                .Where(edge => edge.EdgeKind == "endpoint-match")
                .Select(edge => edge.FromNodeId)
                .ToHashSet(StringComparer.Ordinal);
            candidates = graph.Nodes.Values.Where(node =>
                matchedClientIds.Contains(node.NodeId)
                || (legacyMode && node.NodeKind is "webforms-event" or "webforms-lifecycle" or "winforms-event" or "EndpointRoute"));
        }

        if (!string.IsNullOrWhiteSpace(sourceFilter))
        {
            candidates = candidates.Where(node => string.Equals(node.SourceLabel, sourceFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (options.StartingFactIds is not null)
            candidates = candidates.Where(node => node.CombinedFactId is not null && options.StartingFactIds.Contains(node.CombinedFactId));
        var ordered = candidates
            .OrderBy(node => node.SourceLabel, StringComparer.Ordinal)
            .ThenBy(node => node.DisplayName, StringComparer.Ordinal)
            .ThenBy(node => node.FilePath, StringComparer.Ordinal)
            .ThenBy(node => node.StartLine ?? 0)
            .ThenBy(node => node.NodeId, StringComparer.Ordinal)
            .ToArray();
        return new SelectorResolution(ordered.Take(options.StartingNodeLimit).ToArray(), ordered.Length);
    }

    private static bool WebFormsRootMatches(GraphNode node, string selector)
    {
        return string.Equals(node.CombinedFactId, selector, StringComparison.Ordinal)
            || string.Equals(node.DisplayName, selector, StringComparison.OrdinalIgnoreCase)
            || node.DisplayName.Contains(selector, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(node.SymbolId) && string.Equals(node.SymbolId, selector, StringComparison.Ordinal));
    }

    private static bool EndpointNodeMatchesSymbol(EvidenceGraph graph, GraphNode endpointNode, string selector)
    {
        return graph.Outgoing.TryGetValue(endpointNode.NodeId, out var outgoing)
            && outgoing
                .Where(edge => edge.EdgeKind == "fact-attached-to-symbol")
                .Select(edge => graph.Nodes.TryGetValue(edge.ToNodeId, out var node) ? node : null)
                .OfType<GraphNode>()
                .Any(node => NodeMatchesSymbol(node, selector));
    }

    private static bool NodeMatchesSymbol(GraphNode node, string selector, bool exact = false)
    {
        return string.Equals(node.SymbolId, selector, StringComparison.Ordinal)
            || string.Equals(node.DisplayName, selector, StringComparison.Ordinal)
            || (!exact && node.DisplayName.Contains(selector, StringComparison.OrdinalIgnoreCase));
    }

    private static IReadOnlySet<string> ResolveTerminalNodes(CombinedDependencyPathOptions options, EvidenceGraph graph, IReadOnlyList<GraphNode> startNodes)
    {
        var surfaceKind = string.IsNullOrWhiteSpace(options.ToSurface) ? null : options.ToSurface.Trim();
        var surfaceName = string.IsNullOrWhiteSpace(options.SurfaceName) ? null : options.SurfaceName.Trim();
        var messageDirection = CombinedReportHelpers.NormalizeMessageDirection(options.MessageDirection, "paths");
        var explicitSurfaceKind = surfaceKind is not null;
        var startFactIds = startNodes
            .Select(node => node.CombinedFactId)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToHashSet(StringComparer.Ordinal);
        return graph.Nodes.Values
            .Where(node => node.SurfaceKind is not null)
            .Where(node => explicitSurfaceKind || IsDefaultTerminalSurface(node, startFactIds))
            .Where(node => surfaceKind is null || (surfaceKind == "database-operations"
                ? node.SurfaceKind is "database-api" or "sql-query" or "sql-persistence"
                : string.Equals(node.SurfaceKind, surfaceKind, StringComparison.Ordinal)))
            .Where(node => surfaceName is null || SurfaceNameMatches(node, surfaceName))
            .Where(node => messageDirection is null || !IsMessageSurfaceKind(node.SurfaceKind) || string.Equals(node.OperationDirection, messageDirection, StringComparison.Ordinal))
            .Select(node => node.NodeId)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsDefaultTerminalSurface(GraphNode node, IReadOnlySet<string> startFactIds)
    {
        if (node.SurfaceKind is "http-route" or "database-api")
        {
            return false;
        }

        if (node.SurfaceKind is "remoting-channel" or "remoting-object" or "remoting-api")
        {
            return false;
        }

        return node.SurfaceKind != "http-client"
            || node.CombinedFactId is null
            || !startFactIds.Contains(node.CombinedFactId);
    }

    private static bool SurfaceNameMatches(GraphNode node, string selector)
    {
        var values = new[]
        {
            node.SurfaceName ?? node.DisplayName,
            node.CombinedFactId,
            OriginalFactIdFromCombined(node.CombinedFactId),
            node.TableName,
            node.ShapeHash,
            node.TextHash
        }.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value!).ToArray();
        if (selector == "*")
        {
            return true;
        }

        var starts = selector.StartsWith('*');
        var ends = selector.EndsWith('*');
        var trimmed = selector.Trim('*');
        if (starts && ends)
        {
            return values.Any(value => value.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        if (starts)
        {
            return values.Any(value => value.EndsWith(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        if (ends)
        {
            return values.Any(value => value.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase));
        }

        return values.Any(value => string.Equals(value, selector, StringComparison.OrdinalIgnoreCase));
    }

    private static CombinedPathGap CreateSelectorGap(CombinedReadResult read, CombinedDependencyPathOptions options, string? sourceFilter)
    {
        var message = "No starting evidence matched the query selectors.";
        if (!string.IsNullOrWhiteSpace(options.FromSource) && !read.Sources.Any(source => string.Equals(source.Label, sourceFilter, StringComparison.OrdinalIgnoreCase)))
        {
            message = $"No source matched `{sourceFilter}`.";
        }

        return new CombinedPathGap(
            "gap:selector:no-start-node",
            "SelectorNoMatch",
            CombinedDependencyPathClassifications.SelectorNoMatch,
            message,
            null,
            sourceFilter,
            null,
            null,
            QueryGapRuleId,
            EvidenceTiers.Tier4Unknown,
            null,
            null,
            "selector");
    }

    private static CombinedPathGap CreateNoPathGap(CombinedReadResult read, EvidenceGraph graph, IReadOnlyList<GraphNode> starts, int maxDepth, int maxFrontier, bool legacyMode)
    {
        var sourceIds = ReachableSourceIds(graph, starts, maxDepth, maxFrontier);
        var reducedSource = read.Sources
            .Where(source => sourceIds.Contains(source.SourceIndexId))
            .FirstOrDefault(SourceHasReducedCoverage);
        if (reducedSource is not null)
        {
            return new CombinedPathGap(
                $"gap:no-path:coverage:{reducedSource.SourceIndexId}",
                legacyMode ? "ReducedCoverage" : "UnknownAnalysisGap",
                legacyMode ? CombinedDependencyPathClassifications.ReducedCoverage : CombinedDependencyPathClassifications.UnknownAnalysisGap,
                $"No path was found, but `{reducedSource.Label}` has reduced coverage; absence of evidence is coverage-relative.",
                reducedSource.SourceIndexId,
                reducedSource.Label,
                starts.FirstOrDefault(node => node.SourceIndexId == reducedSource.SourceIndexId)?.NodeId,
                null,
                QueryGapRuleId,
                EvidenceTiers.Tier4Unknown,
                null,
                null,
                "coverage");
        }

        var first = starts.First();
        return new CombinedPathGap(
            $"gap:no-path:{first.NodeId}",
            legacyMode ? "NoBackendEvidence" : "NoPathFound",
            legacyMode ? CombinedDependencyPathClassifications.NoBackendEvidence : CombinedDependencyPathClassifications.NoPathFound,
            legacyMode
                ? "No backend evidence found under available full coverage; absence is not proven."
                : "Selectors matched starting evidence, but no path reached a terminal dependency surface within the current graph and bounds.",
            first.SourceIndexId,
            first.SourceLabel,
            first.NodeId,
            first.CombinedFactId,
            first.RuleId,
            first.EvidenceTier,
            first.FilePath,
            first.StartLine,
            "no-path");
    }

    private static bool SourceHasReducedCoverage(CombinedReportSource source)
    {
        return !source.AnalysisLevel.Equals("Level1SemanticAnalysis", StringComparison.Ordinal)
            || !source.BuildStatus.Equals("Succeeded", StringComparison.Ordinal)
            || source.CommitSha == "unknown";
    }

    private static IReadOnlySet<string> ReachableSourceIds(EvidenceGraph graph, IReadOnlyList<GraphNode> starts, int maxDepth, int maxFrontier)
    {
        var sourceIds = new HashSet<string>(starts.Select(node => node.SourceIndexId), StringComparer.Ordinal);
        var queue = new Queue<(string NodeId, int Depth)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in starts)
        {
            queue.Enqueue((start.NodeId, 0));
            seen.Add(start.NodeId);
        }

        var visitedStates = 0;
        while (queue.Count > 0 && visitedStates < maxFrontier)
        {
            visitedStates++;
            var (nodeId, depth) = queue.Dequeue();
            if (graph.Nodes.TryGetValue(nodeId, out var node))
            {
                sourceIds.Add(node.SourceIndexId);
            }

            if (depth >= maxDepth || !graph.Outgoing.TryGetValue(nodeId, out var outgoing))
            {
                continue;
            }

            foreach (var edge in outgoing)
            {
                if (seen.Add(edge.ToNodeId))
                {
                    queue.Enqueue((edge.ToNodeId, depth + 1));
                }
            }
        }

        return sourceIds;
    }

    private static IReadOnlyList<string> SurfaceAttachmentSymbols(
        CombinedFactRow fact,
        IReadOnlyList<CombinedFactRow> callFacts,
        IReadOnlyDictionary<string, IReadOnlyList<string>> configureCallersByConfig)
    {
        if (IsLegacyDataFact(fact))
        {
            return LegacyDataAttachmentSymbols(fact).ToArray();
        }

        if (IsRemotingFact(fact))
        {
            return RemotingAttachmentSymbols(fact, callFacts, configureCallersByConfig).ToArray();
        }

        return new[]
            {
                fact.SourceSymbol,
                IsAsmxOperationSurfaceFact(fact) ? fact.TargetSymbol : null,
                CombinedDependencyReporter.FirstValue(
                    fact.Properties,
                    "methodSymbol",
                    "containingMethod",
                    "containingSymbol",
                    "containingType",
                    "targetContainingType")
            }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsAsmxOperationSurfaceFact(CombinedFactRow fact)
    {
        return fact.FactType is FactTypes.AsmxOperationDeclared
            or FactTypes.AsmxSoapOperationDeclared
            or FactTypes.AsmxClientOperationDeclared
            or FactTypes.AsmxServiceReferenceMapping;
    }

    private static GraphNode ToRemotingNode(CombinedFactRow fact)
    {
        var surfaceKind = RemotingSurfaceKind(fact);
        var nodeKind = RemotingNodeKind(fact);
        var displayHash = RemotingDisplayHash(fact);
        var safeName = SafeDisplay(CombinedDependencyReporter.FirstValue(
                fact.Properties,
                "targetTypeName",
                "typeName",
                "channelTypeName",
                "channelKind",
                "providerKind",
                "apiName",
                "registrationKind")
            ?? fact.TargetSymbol
            ?? fact.ContractElement
            ?? displayHash
            ?? fact.OriginalFactId)
            ?? displayHash
            ?? fact.OriginalFactId;
        var display = displayHash is null || string.Equals(safeName, displayHash, StringComparison.Ordinal)
            ? $"{nodeKind}:{safeName}"
            : $"{nodeKind}:{safeName}:{displayHash}";
        var surfaceName = displayHash ?? safeName;
        return new GraphNode(
            SurfaceNodeId(fact.CombinedFactId),
            nodeKind,
            display,
            fact.SourceIndexId,
            SafeSourceLabel(fact.SourceLabel),
            fact.ScanId,
            fact.CommitSha,
            fact.TargetSymbol ?? fact.SourceSymbol,
            fact.CombinedFactId,
            fact.RuleId,
            fact.EvidenceTier,
            SafePath(fact.FilePath),
            fact.StartLine,
            fact.EndLine,
            surfaceKind,
            surfaceName,
            null,
            null,
            SafeDisplay(CombinedDependencyReporter.FirstValue(fact.Properties, "registrationKind", "apiKind")),
            null,
            null,
            "remoting-static-evidence",
            displayHash,
            null,
            null,
            null,
            null);
    }

    private static string? RemotingSurfaceKind(CombinedFactRow fact)
    {
        return fact.FactType switch
        {
            FactTypes.RemotingServiceTypeRegistered or FactTypes.RemotingClientTypeRegistered => "remoting-registration",
            FactTypes.RemotingClientActivationDeclared or FactTypes.RemotingConfigServiceDeclared or FactTypes.RemotingConfigClientDeclared => "remoting-endpoint",
            FactTypes.RemotingChannelDeclared or FactTypes.RemotingChannelRegistered or FactTypes.RemotingConfigChannelDeclared or FactTypes.RemotingConfigProviderDeclared => "remoting-channel",
            FactTypes.RemotingMarshalByRefObjectDeclared => "remoting-object",
            FactTypes.RemotingApiUsageDeclared or FactTypes.RemotingConfigSectionDeclared => "remoting-api",
            _ => null
        };
    }

    private static string RemotingNodeKind(CombinedFactRow fact)
    {
        return fact.FactType switch
        {
            FactTypes.RemotingServiceTypeRegistered
                or FactTypes.RemotingClientTypeRegistered => "remoting-registration",
            FactTypes.RemotingClientActivationDeclared
                or FactTypes.RemotingConfigServiceDeclared
                or FactTypes.RemotingConfigClientDeclared => "remoting-endpoint",
            FactTypes.RemotingChannelDeclared
                or FactTypes.RemotingChannelRegistered
                or FactTypes.RemotingConfigChannelDeclared
                or FactTypes.RemotingConfigProviderDeclared => "remoting-channel",
            FactTypes.RemotingMarshalByRefObjectDeclared => "remoting-object",
            FactTypes.RemotingApiUsageDeclared or FactTypes.RemotingConfigSectionDeclared => "remoting-api",
            _ => "remoting-api"
        };
    }

    private static IEnumerable<string> RemotingAttachmentSymbols(
        CombinedFactRow fact,
        IReadOnlyList<CombinedFactRow> callFacts,
        IReadOnlyDictionary<string, IReadOnlyList<string>> configureCallersByConfig)
    {
        var symbols = new List<string?>
            {
                fact.SourceSymbol,
                fact.TargetSymbol,
                CombinedDependencyReporter.FirstValue(
                    fact.Properties,
                    "methodSymbol",
                    "containingMethod",
                    "containingSymbol",
                    "targetTypeName",
                    "typeName",
                    "channelTypeName")
            };
        symbols.AddRange(RemotingCallSiteAttachmentSymbols(fact, callFacts));
        if (IsRemotingConfigFact(fact))
        {
            var configFile = Path.GetFileName(fact.FilePath);
            if (!string.IsNullOrWhiteSpace(configFile)
                && configureCallersByConfig.TryGetValue(SourceFactKey(fact.SourceIndexId, configFile), out var configureCallers))
            {
                symbols.AddRange(configureCallers);
            }
        }

        return symbols
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!.Trim())
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> RemotingConfigureCallersByConfig(
        IReadOnlyList<CombinedFactRow> remotingFacts,
        IReadOnlyList<CombinedFactRow> callFacts)
    {
        var result = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var fact in remotingFacts.Where(fact => fact.FactType == FactTypes.RemotingApiUsageDeclared))
        {
            if (!IsConfigureRemotingApiFact(fact))
            {
                continue;
            }

            var configFileName = CombinedDependencyReporter.FirstValue(fact.Properties, "configFileName");
            if (string.IsNullOrWhiteSpace(configFileName))
            {
                continue;
            }

            var key = SourceFactKey(fact.SourceIndexId, configFileName);
            if (!result.TryGetValue(key, out var callers))
            {
                callers = [];
                result[key] = callers;
            }

            foreach (var symbol in RemotingCallSiteAttachmentSymbols(fact, callFacts))
            {
                callers.Add(symbol);
            }
        }

        return result.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray(),
            StringComparer.Ordinal);
    }

    private static IEnumerable<string> RemotingCallSiteAttachmentSymbols(CombinedFactRow fact, IReadOnlyList<CombinedFactRow> callFacts)
    {
        foreach (var call in callFacts)
        {
            if (!RemotingCallSiteMatches(fact, call))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(call.SourceSymbol))
            {
                yield return call.SourceSymbol!;
            }

            if (!string.IsNullOrWhiteSpace(call.TargetSymbol))
            {
                yield return call.TargetSymbol!;
            }
        }
    }

    private static bool RemotingCallSiteMatches(CombinedFactRow remotingFact, CombinedFactRow callFact)
    {
        return string.Equals(remotingFact.SourceIndexId, callFact.SourceIndexId, StringComparison.Ordinal)
            && string.Equals(SafePath(remotingFact.FilePath), SafePath(callFact.FilePath), StringComparison.Ordinal)
            && callFact.StartLine >= remotingFact.StartLine
            && callFact.StartLine <= remotingFact.EndLine
            && RemotingCallTargetMatches(remotingFact, callFact.TargetSymbol ?? CombinedDependencyReporter.FirstValue(callFact.Properties, "calleeName"));
    }

    private static bool RemotingCallTargetMatches(CombinedFactRow fact, string? targetSymbol)
    {
        if (string.IsNullOrWhiteSpace(targetSymbol))
        {
            return false;
        }

        return ExpectedRemotingCallNames(fact).Any(expected => SymbolNameMatches(targetSymbol, expected));
    }

    private static IEnumerable<string> ExpectedRemotingCallNames(CombinedFactRow fact)
    {
        if (fact.FactType == FactTypes.RemotingChannelRegistered)
        {
            yield return "RegisterChannel";
            yield break;
        }

        if (fact.FactType == FactTypes.RemotingClientActivationDeclared)
        {
            yield return "GetObject";
            yield break;
        }

        if (fact.FactType == FactTypes.RemotingApiUsageDeclared)
        {
            foreach (var candidate in new[] { fact.TargetSymbol, fact.ContractElement, CombinedDependencyReporter.FirstValue(fact.Properties, "apiName") })
            {
                var name = LastSymbolPart(candidate);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    yield return name!;
                }
            }

            yield break;
        }

        var registrationKind = CombinedDependencyReporter.FirstValue(fact.Properties, "registrationKind") ?? fact.ContractElement;
        switch (registrationKind)
        {
            case "well-known-service":
                yield return "RegisterWellKnownServiceType";
                break;
            case "well-known-client":
                yield return "RegisterWellKnownClientType";
                break;
            case "activated-service":
                yield return "RegisterActivatedServiceType";
                break;
            case "activated-client":
                yield return "RegisterActivatedClientType";
                break;
            case "configure":
                yield return "Configure";
                break;
        }
    }

    private static bool SymbolNameMatches(string candidate, string expected)
    {
        return string.Equals(candidate, expected, StringComparison.Ordinal)
            || candidate.EndsWith("." + expected, StringComparison.Ordinal)
            || candidate.Contains("." + expected + "(", StringComparison.Ordinal);
    }

    private static string? LastSymbolPart(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return null;
        }

        var paren = symbol.IndexOf('(', StringComparison.Ordinal);
        var end = paren >= 0 ? paren : symbol.Length;
        var dot = symbol.LastIndexOf('.', end - 1, end);
        return dot >= 0 ? symbol[(dot + 1)..end] : symbol[..end];
    }

    private static bool IsConfigureRemotingApiFact(CombinedFactRow fact)
    {
        return fact.FactType == FactTypes.RemotingApiUsageDeclared
            && ExpectedRemotingCallNames(fact).Any(name => string.Equals(name, "Configure", StringComparison.Ordinal));
    }

    private static bool IsRemotingConfigFact(CombinedFactRow fact)
    {
        return fact.FactType is FactTypes.RemotingConfigServiceDeclared
            or FactTypes.RemotingConfigClientDeclared
            or FactTypes.RemotingConfigChannelDeclared
            or FactTypes.RemotingConfigProviderDeclared;
    }

    private static string? RemotingDisplayHash(CombinedFactRow fact)
    {
        foreach (var (property, prefix) in new[]
        {
            ("urlHash", "url"),
            ("objectUriHash", "objectUri"),
            ("valueHash", "value"),
            ("applicationNameHash", "application"),
            ("configValueHash", "value")
        })
        {
            var value = CombinedDependencyReporter.FirstValue(fact.Properties, property);
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var hash = new string(value.Trim().Where(UriHashCharacter).Take(8).ToArray()).ToLowerInvariant();
            if (hash.Length > 0)
            {
                return $"{prefix}-{hash}";
            }
        }

        return null;
    }

    private static bool UriHashCharacter(char value)
    {
        return value is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
    }

    private static IReadOnlyList<string> ParseRemotingSupportingFactIds(CombinedFactRow fact, out bool malformed)
    {
        malformed = false;
        var value = CombinedDependencyReporter.FirstValue(fact.Properties, "supportingFactIds");
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var hasSemicolon = value.Contains(';', StringComparison.Ordinal);
        var hasComma = value.Contains(',', StringComparison.Ordinal);
        if (hasSemicolon && hasComma)
        {
            malformed = true;
            return [];
        }

        var tokens = hasSemicolon
            ? value.Split(';')
            : hasComma
                ? value.Split(',')
                : [value];
        return tokens
            .Select(token => token.Trim())
            .Where(token => token.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(token => token, StringComparer.Ordinal)
            .ToArray();
    }

    private static CombinedPathGap RemotingGap(
        CombinedFactRow fact,
        string code,
        string message,
        string ruleId,
        string classification)
    {
        return new CombinedPathGap(
            $"gap:legacy-remoting:{code}:{fact.CombinedFactId}",
            code,
            classification,
            message,
            fact.SourceIndexId,
            fact.SourceLabel,
            IsRemotingFact(fact) ? ToRemotingNode(fact).NodeId : null,
            fact.CombinedFactId,
            ruleId,
            fact.EvidenceTier,
            SafePath(fact.FilePath),
            fact.StartLine,
            "legacy-remoting");
    }

    private static string MaxEvidenceTier(string left, string right)
    {
        return EvidenceTierRank(left) >= EvidenceTierRank(right) ? left : right;
    }

    private static int EvidenceTierRank(string tier)
    {
        return tier switch
        {
            EvidenceTiers.Tier1Semantic => 1,
            EvidenceTiers.Tier2Structural => 2,
            EvidenceTiers.Tier3SyntaxOrTextual => 3,
            EvidenceTiers.Tier4Unknown => 4,
            _ => 4
        };
    }

    private static string? OriginalFactIdFromCombined(string? combinedFactId)
    {
        if (string.IsNullOrWhiteSpace(combinedFactId))
        {
            return null;
        }

        var index = combinedFactId.IndexOf(':', StringComparison.Ordinal);
        return index >= 0 && index < combinedFactId.Length - 1 ? combinedFactId[(index + 1)..] : combinedFactId;
    }

    private static bool IsDependencySurfaceFact(CombinedFactRow fact)
    {
        if (fact.Properties.TryGetValue("surfaceKind", out var surfaceKind) && !string.IsNullOrWhiteSpace(surfaceKind))
        {
            return true;
        }

        if (IsLegacyDataFact(fact))
        {
            return true;
        }

        return fact.FactType is FactTypes.QueryPatternDetected
            or FactTypes.SqlTextUsed
            or FactTypes.DatabaseColumnMapping
            or FactTypes.DatabaseOperationCandidate
            or FactTypes.DapperCallDetected
            or FactTypes.SqlCommandDetected
            or FactTypes.HttpCallDetected
            or FactTypes.PackageReferenced
            or FactTypes.ConfigBinding
            or FactTypes.ConfigKeyDeclared
            or FactTypes.ConnectionStringDeclared;
    }

    private static CombinedPathGap TruncatedGap(string reason, string nodeId, EvidenceGraph graph)
    {
        graph.Nodes.TryGetValue(nodeId, out var node);
        return new CombinedPathGap(
            $"gap:truncated:{reason}:{nodeId}",
            "TruncatedByLimit",
            CombinedDependencyPathClassifications.NeedsReviewPath,
            $"Path search was truncated by {reason} limit.",
            node?.SourceIndexId,
            node?.SourceLabel,
            nodeId,
            node?.CombinedFactId,
            TruncationGapRuleId,
            EvidenceTiers.Tier4Unknown,
            node?.FilePath,
            node?.StartLine,
            reason);
    }

    private static GraphNode ToEndpointNode(CombinedFactRow fact)
    {
        var isClient = fact.FactType == FactTypes.HttpCallDetected;
        var method = string.Join(",", CombinedDependencyReporter.SplitMethods(CombinedDependencyReporter.FirstValue(fact.Properties, "httpMethod", "httpMethods", "methodName") ?? fact.ContractElement));
        var normalized = CombinedDependencyReporter.TryNormalizeEndpoint(fact.Properties);
        var key = CombinedDependencyReporter.FirstValue(fact.Properties, "normalizedPathKey")
            ?? normalized?.PathKey
            ?? CombinedDependencyReporter.FirstValue(fact.Properties, "normalizedPathTemplate", "routeTemplate", "path")
            ?? fact.TargetSymbol
            ?? "unknown";
        return new GraphNode(
            FactNodeId(fact.CombinedFactId),
            isClient ? "EndpointClient" : "EndpointRoute",
            $"{method} {key}",
            fact.SourceIndexId,
            fact.SourceLabel,
            fact.ScanId,
            fact.CommitSha,
            null,
            fact.CombinedFactId,
            fact.RuleId,
            fact.EvidenceTier,
            SafePath(fact.FilePath),
            fact.StartLine,
            fact.EndLine,
            null,
            null,
            method,
            key,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null);
    }

    private static GraphNode ToSurfaceNode(CombinedDependencySurfaceRow surface)
    {
        return new GraphNode(
            SurfaceNodeId(surface.CombinedFactId),
            surface.SurfaceKind switch
            {
                "sql-query" => "SqlSurface",
                "sql-persistence" => "SqlPersistenceSurface",
                "http-client" => "HttpClientSurface",
                "http-route" => "HttpRouteSurface",
                "package-config" => surface.ConfigKey is not null ? "ConfigSurface" : "PackageSurface",
                "legacy-data" => "legacy-data",
                "message-queue" or "message-topic" or "message-subscription" or "message-exchange" or "message-stream" or "message-event" or "message-channel" or "message-unknown" => "MessageSurface",
                _ => "DependencySurface"
            },
            surface.DisplayName,
            surface.SourceIndexId,
            surface.SourceLabel,
            surface.ScanId,
            surface.CommitSha,
            null,
            surface.CombinedFactId,
            surface.RuleId,
            surface.EvidenceTier,
            SafePath(surface.FilePath),
            surface.StartLine,
            surface.EndLine,
            surface.SurfaceKind,
            surface.DisplayName,
            surface.HttpMethod,
            surface.NormalizedPathKey,
            surface.OperationName,
            surface.TableName,
            surface.ColumnNames,
            surface.SourceKind,
            surface.ShapeHash,
            surface.TextHash,
            surface.TextLength,
            surface.PackageName,
            surface.ConfigKey,
            surface.OperationDirection,
            surface.SurfaceSubtype,
            Limitations: surface.SurfaceKind == "legacy-data" ? surface.LegacyDataLimitations : null,
            HttpCallEvidence: surface.HttpCallEvidence, DatabaseCallEvidence: surface.DatabaseCallEvidence);
    }

    private static bool IsMessageSurfaceKind(string? surfaceKind)
    {
        return surfaceKind is "message-queue"
            or "message-topic"
            or "message-subscription"
            or "message-exchange"
            or "message-stream"
            or "message-event"
            or "message-channel"
            or "message-unknown";
    }

    private static (string Method, string PathKey) ParseEndpointSelector(string value)
    {
        var trimmed = value.Trim();
        var separator = trimmed.IndexOf(' ', StringComparison.Ordinal);
        if (separator <= 0 || separator == trimmed.Length - 1)
        {
            throw new ArgumentException("--from-endpoint must be '<METHOD> <PATH_KEY>'.");
        }

        var path = trimmed[(separator + 1)..].Trim();
        var normalized = EndpointRouteNormalizer.Normalize(path);
        return (trimmed[..separator].Trim().ToUpperInvariant(), normalized.PathKey);
    }

    internal static (string Client, string Server)? ParseSourcePair(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new StringBuilder();
        string? client = null;
        var escaped = false;
        foreach (var character in value)
        {
            if (escaped)
            {
                builder.Append(character);
                escaped = false;
                continue;
            }

            if (character == '\\')
            {
                escaped = true;
                continue;
            }

            if (character == ':' && client is null)
            {
                client = builder.ToString();
                builder.Clear();
                continue;
            }

            builder.Append(character);
        }

        if (escaped)
        {
            builder.Append('\\');
        }

        if (client is null)
        {
            throw new ArgumentException("paths --source-pair must be '<client>:<server>'; escape literal colons as \\:.");
        }

        client = client.Trim();
        var server = builder.ToString().Trim();
        if (string.IsNullOrWhiteSpace(client) || string.IsNullOrWhiteSpace(server))
        {
            throw new ArgumentException("paths --source-pair client and server labels cannot be empty.");
        }

        return (client, server);
    }

    private static string EscapeSourcePairLabel(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(":", "\\:", StringComparison.Ordinal);
    }

    private static async Task ValidatePathSchemaAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await CombinedDependencyReporter.ValidateCombinedIndexAsync(connection, cancellationToken);
    }

    private static async Task<(string? MarkdownPath, string? JsonPath)> WriteOutputsAsync(string outputPath, string format, CombinedDependencyPathReport report, CancellationToken cancellationToken)
    {
        var fullPath = Path.GetFullPath(outputPath);
        if (Directory.Exists(fullPath) || string.IsNullOrWhiteSpace(Path.GetExtension(fullPath)))
        {
            Directory.CreateDirectory(fullPath);
            var markdownPath = Path.Combine(fullPath, "paths-report.md");
            var jsonPath = Path.Combine(fullPath, "paths-report.json");
            await File.WriteAllTextAsync(markdownPath, RenderMarkdown(report), cancellationToken);
            await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(report, CombinedDependencyReporter.JsonOptions) + Environment.NewLine, cancellationToken);
            return (markdownPath, jsonPath);
        }

        var directoryName = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directoryName))
        {
            Directory.CreateDirectory(directoryName);
        }

        if (format == "json")
        {
            await File.WriteAllTextAsync(fullPath, JsonSerializer.Serialize(report, CombinedDependencyReporter.JsonOptions) + Environment.NewLine, cancellationToken);
            return (null, fullPath);
        }

        await File.WriteAllTextAsync(fullPath, RenderMarkdown(report), cancellationToken);
        return (fullPath, null);
    }

    private static string RenderMarkdown(CombinedDependencyPathReport report)
    {
        var legacyMode = report.SchemaVersion == LegacyFlowReportConstants.SchemaVersion || report.View == LegacyFlowReportConstants.View;
        var builder = new StringBuilder();
        builder.AppendLine(legacyMode ? "# Legacy Static Flow Report" : "# TraceMap Paths Report");
        builder.AppendLine();
        builder.AppendLine("## Summary");
        builder.AppendLine();
        builder.AppendLine(legacyMode
            ? "- Results are static evidence views of possible static paths; they do not prove runtime execution, reachability, SQL execution, production dependency, or impact."
            : "- Paths are static evidence trails, not runtime execution traces.");
        builder.AppendLine($"- Report coverage: `{report.ReportCoverage}`");
        if (legacyMode)
        {
            builder.AppendLine($"- Schema version: `{report.SchemaVersion}`");
        }
        builder.AppendLine($"- Sources: `{report.Summary.SourceCount}`");
        builder.AppendLine($"- Graph nodes: `{report.Summary.GraphNodeCount}`");
        builder.AppendLine($"- Graph edges: `{report.Summary.GraphEdgeCount}`");
        builder.AppendLine($"- Paths: `{report.Summary.PathCount}`");
        builder.AppendLine($"- Gaps: `{report.Summary.GapCount}`");
        AppendList(builder, "Coverage warnings", report.CoverageWarnings);
        builder.AppendLine();

        builder.AppendLine("## Query");
        builder.AppendLine();
        builder.AppendLine($"- From endpoint: `{report.Query.FromEndpoint ?? "default"}`");
        builder.AppendLine($"- From symbol: `{report.Query.FromSymbol ?? "n/a"}`");
        builder.AppendLine($"- From WebForms event: `{report.Query.FromWebFormsEvent ?? "n/a"}`");
        builder.AppendLine($"- From source: `{report.Query.FromSource ?? "n/a"}`");
        builder.AppendLine($"- To surface: `{report.Query.ToSurface ?? "all"}`");
        builder.AppendLine($"- Surface name: `{report.Query.SurfaceName ?? "n/a"}`");
        builder.AppendLine($"- Message direction: `{report.Query.MessageDirection ?? "all"}`");
        builder.AppendLine($"- Source pair: `{report.Query.SourcePair ?? "n/a"}`");
        builder.AppendLine($"- Classification: `{report.Query.Classification ?? "all"}`");
        builder.AppendLine($"- Bounds: depth `{report.Query.MaxDepth}`, paths `{report.Query.MaxPaths}`, frontier `{report.Query.MaxFrontier}`");
        builder.AppendLine();

        builder.AppendLine("## Sources");
        builder.AppendLine();
        AppendRows(builder, report.Sources, "| Label | Language | Repo | Commit | Analysis | Build |", "| --- | --- | --- | --- | --- | --- |",
            source => $"| {Cell(source.Label)} | {Cell(source.Language ?? "unknown")} | {Cell(source.RepoName)} | {Cell(source.CommitSha)} | {Cell(source.AnalysisLevel)} | {Cell(source.BuildStatus)} |");

        AppendWebFormsEntryInventory(builder, report.WebFormsEntries);
        builder.AppendLine(legacyMode ? "## Representative Static Paths" : "## Paths");
        builder.AppendLine();
        if (report.Paths.Count == 0)
        {
            builder.AppendLine(legacyMode ? "No possible static paths found for this query." : "No dependency paths found for this query.");
            builder.AppendLine();
        }
        else
        {
            if (report.Paths.Count > MarkdownPathLimit)
            {
                builder.AppendLine($"Showing first {MarkdownPathLimit} of {report.Paths.Count} paths.");
                builder.AppendLine();
            }

            foreach (var path in report.Paths.Take(MarkdownPathLimit))
            {
                builder.AppendLine($"### {Cell(path.PathId)} `{path.Classification}` `{path.Confidence}`");
                builder.AppendLine();
                builder.AppendLine("| Hop | Source | Node | Evidence | Edge In |");
                builder.AppendLine("| --- | --- | --- | --- | --- |");
                for (var index = 0; index < path.Nodes.Count; index++)
                {
                    var node = path.Nodes[index];
                    var edge = index == 0 ? null : path.Edges[index - 1];
                    var boundary = index > 0 && path.Nodes[index - 1].SourceIndexId != node.SourceIndexId ? "source transition: " : string.Empty;
                    builder.AppendLine($"| {index} | {Cell(node.SourceLabel)} | {Cell($"{node.NodeKind} {node.DisplayName}")} | {Cell(Evidence(node.RuleId, node.EvidenceTier, node.FilePath, node.StartLine))} | {Cell(boundary + (edge?.EdgeKind ?? "start"))} |");
                }

                builder.AppendLine();
                foreach (var edge in path.Edges)
                    foreach (var limitation in edge.Limitations ?? CompiledEdgeLimitations.ForRule(edge.RuleId) ?? [])
                        builder.AppendLine($"- Transition `{Cell(edge.EdgeId)}` / `{Cell(edge.RuleId)}` limitation: {Cell(limitation)}");
                AppendPathNotes(builder, path.Notes);
                builder.AppendLine();
            }
        }

        builder.AppendLine(legacyMode ? "## Analysis Gaps" : "## Path Gaps");
        builder.AppendLine();
        AppendRows(builder, report.Gaps, "| Kind | Classification | Source | Message | Evidence |", "| --- | --- | --- | --- | --- |",
            gap => $"| {Cell(gap.GapKind)} | {Cell(gap.Classification)} | {Cell(gap.SourceLabel ?? "n/a")} | {Cell(gap.Message)} | {Cell(Evidence(gap))} |");

        builder.AppendLine("## Evidence Inventory");
        builder.AppendLine();
        AppendDictionary(builder, "Nodes by kind", report.Inventory.NodesByKind);
        AppendDictionary(builder, "Edges by kind", report.Inventory.EdgesByKind);
        AppendDictionary(builder, "Nodes by source", report.Inventory.NodesBySource);
        AppendDictionary(builder, "Surfaces by kind", report.Inventory.SurfacesByKind);
        AppendDictionary(builder, "Gaps by kind", report.Inventory.GapsByKind);
        builder.AppendLine();

        builder.AppendLine("## Limitations");
        builder.AppendLine();
        foreach (var limitation in report.Limitations)
        {
            builder.AppendLine($"- {limitation}");
        }

        return builder.ToString();
    }

    private static void AppendRows<T>(StringBuilder builder, IReadOnlyList<T> rows, string header, string separator, Func<T, string> render)
    {
        if (rows.Count == 0)
        {
            builder.AppendLine("No evidence found.");
            builder.AppendLine();
            return;
        }

        if (rows.Count > MarkdownInventoryLimit)
        {
            builder.AppendLine($"Showing first {MarkdownInventoryLimit} of {rows.Count} rows. JSON contains all returned rows.");
            builder.AppendLine();
        }

        builder.AppendLine(header);
        builder.AppendLine(separator);
        foreach (var row in rows.Take(MarkdownInventoryLimit))
        {
            builder.AppendLine(render(row));
        }

        builder.AppendLine();
    }

    private static void AppendDictionary(StringBuilder builder, string title, IReadOnlyDictionary<string, int> counts)
    {
        if (counts.Count == 0)
        {
            return;
        }

        builder.AppendLine($"- {title}: {string.Join(", ", counts.Select(pair => $"`{Cell(pair.Key)}` {pair.Value}"))}");
    }

    private static void AppendList(StringBuilder builder, string title, IReadOnlyList<string> values)
    {
        if (values.Count == 0)
        {
            return;
        }

        builder.AppendLine($"- {title}:");
        foreach (var value in values)
        {
            builder.AppendLine($"  - {Cell(value)}");
        }
    }

    private static void AppendPathNotes(StringBuilder builder, IReadOnlyList<CombinedPathNote> notes)
    {
        if (notes.Count == 0)
        {
            return;
        }

        builder.AppendLine();
        builder.AppendLine("Notes:");
        foreach (var note in notes.OrderBy(note => note.Code, StringComparer.Ordinal))
        {
            builder.AppendLine($"- `{Cell(note.Code)}`: {Cell(note.Message)}");
        }
    }

    private static string Evidence(string? ruleId, string? evidenceTier, string? filePath, int? startLine)
    {
        return $"{ruleId ?? "n/a"} {evidenceTier ?? "n/a"} {filePath ?? "n/a"}:{startLine ?? 0}";
    }

    private static string Evidence(CombinedPathGap gap)
    {
        var evidence = Evidence(gap.RuleId, gap.EvidenceTier, gap.FilePath, gap.StartLine);
        if (string.IsNullOrWhiteSpace(gap.CommitSha) && string.IsNullOrWhiteSpace(gap.ExtractorVersion) && string.IsNullOrWhiteSpace(gap.EvidenceScope))
        {
            return evidence;
        }

        return $"{evidence} commit:{gap.CommitSha ?? "n/a"} extractor:{gap.ExtractorVersion ?? "n/a"} scope:{gap.EvidenceScope ?? "n/a"}";
    }

    private static string Cell(string value)
    {
        return CombinedDependencyReporter.Cell(value)
            .Replace("[", "\\[", StringComparison.Ordinal)
            .Replace("]", "\\]", StringComparison.Ordinal)
            .Replace("(", "\\(", StringComparison.Ordinal)
            .Replace(")", "\\)", StringComparison.Ordinal);
    }

    private static IReadOnlyDictionary<string, int> CountBy<T>(IEnumerable<T> rows, Func<T, string> selector)
    {
        return rows
            .GroupBy(selector, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
    }

    private static string Confidence(string classification)
    {
        return classification switch
        {
            CombinedDependencyPathClassifications.StrongStaticPath => "High",
            CombinedDependencyPathClassifications.ProbableStaticPath => "Medium",
            CombinedDependencyPathClassifications.NeedsReviewStaticPath => "Low",
            CombinedDependencyPathClassifications.NoBackendEvidence => "Low",
            CombinedDependencyPathClassifications.ReducedCoverage => "Low",
            CombinedDependencyPathClassifications.AnalysisGap => "Low",
            _ => "Low"
        };
    }

    private static int ClassificationRank(string classification)
    {
        return classification switch
        {
            CombinedDependencyPathClassifications.StrongStaticPath => 0,
            CombinedDependencyPathClassifications.ProbableStaticPath => 1,
            CombinedDependencyPathClassifications.NeedsReviewStaticPath => 2,
            CombinedDependencyPathClassifications.NeedsReviewPath => 2,
            CombinedDependencyPathClassifications.NoBackendEvidence => 3,
            CombinedDependencyPathClassifications.ReducedCoverage => 4,
            CombinedDependencyPathClassifications.AnalysisGap => 5,
            CombinedDependencyPathClassifications.UnknownAnalysisGap => 5,
            CombinedDependencyPathClassifications.NoPathFound => 6,
            CombinedDependencyPathClassifications.SelectorNoMatch => 7,
            CombinedDependencyPathClassifications.ClassificationFilterNoMatch => 8,
            _ => 99
        };
    }

    private static string NormalizeClassification(string value, bool legacyMode)
    {
        if (!legacyMode)
        {
            return value;
        }

        return value switch
        {
            CombinedDependencyPathClassifications.NeedsReviewPath => CombinedDependencyPathClassifications.NeedsReviewStaticPath,
            CombinedDependencyPathClassifications.UnknownAnalysisGap => CombinedDependencyPathClassifications.AnalysisGap,
            CombinedDependencyPathClassifications.NoPathFound => CombinedDependencyPathClassifications.NoBackendEvidence,
            "NoBackendEvidenceFound" => CombinedDependencyPathClassifications.NoBackendEvidence,
            _ => value
        };
    }

    private static bool IsLegacyView(string? view)
    {
        return string.Equals(view, LegacyFlowReportConstants.View, StringComparison.OrdinalIgnoreCase);
    }

    private static string? InferLanguage(string? scannerVersion)
    {
        if (string.IsNullOrWhiteSpace(scannerVersion))
        {
            return null;
        }

        if (scannerVersion.Contains("typescript", StringComparison.OrdinalIgnoreCase))
        {
            return "typescript";
        }

        if (scannerVersion.Contains("jvm", StringComparison.OrdinalIgnoreCase))
        {
            return "jvm";
        }

        if (scannerVersion.Contains("python", StringComparison.OrdinalIgnoreCase))
        {
            return "python";
        }

        if (scannerVersion.Contains("swift", StringComparison.OrdinalIgnoreCase))
        {
            return "swift";
        }

        if (scannerVersion.Contains("tracemap-go", StringComparison.OrdinalIgnoreCase))
        {
            return "go";
        }

        if (scannerVersion.Contains("tracemap", StringComparison.OrdinalIgnoreCase))
        {
            return "csharp";
        }

        return null;
    }

    private static int EdgeRank(string edgeKind)
    {
        return edgeKind switch
        {
            // Encoded calls and their evidenced root attachments must be walked
            // before source alias/receiver detours. Otherwise a deep mixed graph
            // can enumerate exponentially many bridge variants without ever
            // reaching its already-admitted IL terminal. This changes scheduling,
            // not admission, evidence tiers, or the global work/path limits.
            "compiled-il-call" or "compiled-il-callvirt-candidate" or FrameworkVersionCandidateEdge
                or "compiled-database-api-candidate" or "compiled-source-identity"
                or "projectless-source-pdb-identity" or "projectless-publish-member-candidate"
                or "projectless-publish-method-candidate" => 0,
            "endpoint-match" => 0,
            "calls" => 1,
            "creates" => 2,
            "projectless-vb-constructor-bridge" => 2,
            "parameter-forward" => 3,
            "argument-passed" => 4,
            "surface-evidence" => 5,
            "remoting-evidence" => 5,
            "remoting-channel-link" => 5,
            "interface-candidate" => 6,
            "override-candidate" => 6,
            "fact-attached-to-symbol" => 6,
            "symbol-reconciliation" => 7,
            "inherits" => 8,
            "implements" => 9,
            "overrides" => 10,
            _ => 99
        };
    }

    private static string NormalizeEdgeKind(string value)
    {
        var normalized = value.Trim().Replace("_", "-", StringComparison.Ordinal).Replace(" ", "-", StringComparison.Ordinal).ToLowerInvariant();
        return normalized switch
        {
            "call" => "calls",
            "create" => "creates",
            "parameter-forwarded" => "parameter-forward",
            "argumentpassed" => "argument-passed",
            "parameterforwarded" => "parameter-forward",
            "factattachedtosymbol" => "fact-attached-to-symbol",
            "surfaceevidence" => "surface-evidence",
            "inheritsfrom" => "inherits",
            "implementsinterface" => "implements",
            "implementsinterfacemember" => "implements",
            "extendsinterface" => "inherits",
            "mapstoconceptualentity" => "MapsToConceptualEntity",
            "mapstoconceptualproperty" => "MapsToConceptualProperty",
            "mapstostoragetable" => "MapsToStorageTable",
            "mapstostoragecolumn" => "MapsToStorageColumn",
            _ => normalized
        };
    }

    private static string NormalizeFormat(string format)
    {
        return format.ToLowerInvariant() switch
        {
            "markdown" or "md" => "markdown",
            "json" => "json",
            _ => throw new ArgumentException("paths --format must be markdown or json.")
        };
    }

    private static string FactNodeId(string combinedFactId) => $"fact:{combinedFactId}";

    private static string SurfaceNodeId(string combinedFactId) => $"surface:{combinedFactId}";

    private static string SymbolNodeId(string sourceIndexId, string displayName)
    {
        return $"symbol:{sourceIndexId}:{Hash(NormalizeSymbol(displayName), 24)}";
    }

    private static string NormalizeSymbol(string value)
    {
        return value.Trim().ReplaceLineEndings(" ");
    }

    private static string SafePath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return "n/a";
        }

        return Path.IsPathFullyQualified(filePath)
            ? $"absolute-path-hash:{Hash(filePath, 16)}"
            : filePath.Replace('\\', '/');
    }

    private static string? SafeDisplay(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        var trimmed = value.Trim().ReplaceLineEndings(" ");
        if (LooksUnsafe(trimmed))
        {
            return $"redacted-hash:{Hash(trimmed, 16)}";
        }

        return trimmed.Length > 160 ? $"{trimmed[..120]}...hash:{Hash(trimmed, 16)}" : trimmed;
    }

    private static string SafeSourceLabel(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value == "single")
        {
            return string.IsNullOrWhiteSpace(value) ? "source" : value;
        }

        return LooksUnsafeSourceLabel(value) || value.Contains('/', StringComparison.Ordinal) || value.Contains('\\', StringComparison.Ordinal) || value.Contains(':', StringComparison.Ordinal)
            ? $"source:{Hash(value, 16)}"
            : value;
    }

    private static CombinedReportSource SanitizeSource(CombinedReportSource source)
    {
        return source with
        {
            Label = SafeSourceLabel(source.Label),
            RepoName = "source",
            RemoteUrl = null,
            ScanRootRelativePath = source.ScanRootRelativePath is null ? null : SafeDisplay(source.ScanRootRelativePath),
        };
    }

    private static bool LooksUnsafe(string value)
    {
        return Path.IsPathFullyQualified(value)
            || value.Contains("://", StringComparison.Ordinal)
            || value.Contains("Data Source=", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Initial Catalog=", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Password=", StringComparison.OrdinalIgnoreCase)
            || value.Contains("User ID=", StringComparison.OrdinalIgnoreCase)
            || value.Contains("select ", StringComparison.OrdinalIgnoreCase)
            || value.Contains(" from ", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("git@", StringComparison.OrdinalIgnoreCase)
            || value.Contains(".git", StringComparison.OrdinalIgnoreCase)
            || value.Contains("secret", StringComparison.OrdinalIgnoreCase)
            || value.Contains("token", StringComparison.OrdinalIgnoreCase)
            || value.Contains("private", StringComparison.OrdinalIgnoreCase)
            || value.Contains("internal", StringComparison.OrdinalIgnoreCase);
    }

    private static bool LooksUnsafeSourceLabel(string value)
    {
        return LooksUnsafe(value)
            || value.Contains("corp", StringComparison.OrdinalIgnoreCase)
            || value.Contains("customer", StringComparison.OrdinalIgnoreCase)
            || value.Contains("prod", StringComparison.OrdinalIgnoreCase)
            || value.Contains("client", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> ReportLimitations(bool legacyMode, IReadOnlyList<CombinedPathNode> participatingNodes, IReadOnlyList<CombinedPathGap> gaps)
    {
        var limitations = new SortedSet<string>(CombinedDependencyReporter.Limitations, StringComparer.Ordinal);
        if (legacyMode && (participatingNodes.Any(node => node.NodeKind.StartsWith("remoting-", StringComparison.Ordinal))
            || gaps.Any(gap => string.Equals(gap.Reason, "legacy-remoting", StringComparison.Ordinal))))
        {
            limitations.Add("Static Remoting evidence is a boundary candidate only; it does not prove runtime channel setup, remote object activation, process boundary, object lifetime, deployment, endpoint reachability, exploitability, impact, or production usage.");
            limitations.Add("Remoting activation, registration, URL, object URI, channel, provider, and config values are displayed only through safe names or stable hashes.");
        }

        return limitations.ToArray();
    }

    private static bool IsGenericTerminalKey(string value)
    {
        var normalized = value.Trim().Trim('`', '"', '\'').ToLowerInvariant();
        return normalized is "status" or "id" or "name" or "value" or "result" or "response"
            || normalized.EndsWith(":status", StringComparison.Ordinal)
            || normalized.EndsWith(":id", StringComparison.Ordinal)
            || normalized.EndsWith(":name", StringComparison.Ordinal)
            || normalized.EndsWith(":value", StringComparison.Ordinal)
            || normalized.EndsWith(":result", StringComparison.Ordinal)
            || normalized.EndsWith(":response", StringComparison.Ordinal);
    }

    private static string Hash(string value, int length)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        var text = Convert.ToHexString(bytes).ToLowerInvariant();
        return text[..Math.Min(length, text.Length)];
    }

    private sealed class EvidenceGraph(IReadOnlyList<CombinedReportSource> sources, ReportInputBudget? budget = null,
        IndexedGraphStore? store = null)
    {
        public GraphNodes Nodes { get; } = new(store);
        public GraphEdges Edges { get; } = new(store);
        public GraphEdgeIds EdgesById { get; } = new(store);
        public GraphOutgoing Outgoing { get; } = new(store);
        public GraphIncoming Incoming { get; } = new(store);
        public HashSet<string> CallFactSourceNodeIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> MethodInvocationSourceNodeIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> SourceBodyEvidenceNodeIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ExactMethodDeclarationNodeIds { get; } = new(StringComparer.Ordinal);
        public List<CombinedPathGap> Gaps { get; } = [];
        public IReadOnlyList<CombinedFactRow> CommandFacts { get; set; } = [];
        public string? CommandProjectionGeneratorSha256 { get; set; }
        private IReadOnlyDictionary<string, CombinedFactRow>? commandFactsByCombinedId;
        private IReadOnlyDictionary<(string SourceIndexId, string OriginalFactId), CombinedFactRow[]>? commandFactsByOriginalId;
        public IReadOnlyDictionary<string, CombinedFactRow> CommandFactsByCombinedId
            => commandFactsByCombinedId ??= CombinedFactsById(CommandFacts, uniqueOnly: true);
        public IReadOnlyDictionary<(string SourceIndexId, string OriginalFactId), CombinedFactRow[]> CommandFactsByOriginalId
            => commandFactsByOriginalId ??= CombinedFactsByOriginalId(CommandFacts);
        private Dictionary<(string SourceIndexId, string CallFactId), CombinedFactRow[]>? commandOperandFacts;
        private Dictionary<(string Source, string Type, string Reference), CombinedFactRow[]>? commandRelatedFacts;
        public IReadOnlyList<CombinedFactRow> CommandRelatedFacts(string source, string type, string reference)
        {
            if (CommandFacts is IIndexedCombinedFacts indexed) return indexed.CommandRelatedFacts(source, type, reference);
            commandRelatedFacts ??= FactsOfTypes(CommandFacts, FactTypes.ManagedIlBodyDeclared,
                    FactTypes.ManagedIlCallObserved, FactTypes.ManagedIlReturnValuesObserved)
                .Where(fact => CommandFactReference(fact) is not null)
                .GroupBy(fact => (fact.SourceIndexId, fact.FactType, CommandFactReference(fact)!))
                .ToDictionary(group => group.Key, group => group.Take(2).ToArray());
            return commandRelatedFacts.GetValueOrDefault((source, type, reference)) ?? [];
        }
        public IReadOnlyList<CombinedFactRow> CommandOperandFacts(string sourceIndexId, string callFactId)
        {
            commandOperandFacts ??= FactsOfTypes(CommandFacts, FactTypes.ManagedIlCallValuesObserved)
                .Where(fact => !string.IsNullOrWhiteSpace(fact.Properties.GetValueOrDefault("ilCallFactId")))
                .GroupBy(fact => (fact.SourceIndexId, CallFactId: fact.Properties["ilCallFactId"]))
                .ToDictionary(group => group.Key, group => group.Take(2).ToArray());
            return commandOperandFacts.GetValueOrDefault((sourceIndexId, callFactId)) ?? [];
        }
        private readonly Dictionary<string, CombinedReportSource> sourcesById = sources.ToDictionary(source => source.SourceIndexId, StringComparer.Ordinal);

        public IEnumerable<IReadOnlyList<(GraphNode Node, SymbolAlias Alias)>> SymbolReconciliationGroups()
        {
            if (store is not null) return store.SymbolReconciliationGroups();
            return Nodes.Values
                .Where(node => node.NodeKind is "Symbol" or "Method" or "Type")
                .Select(node => (Node: node, Alias: TryCreateSymbolAlias(node.DisplayName)))
                .Where(pair => pair.Alias is not null)
                .Select(pair => (pair.Node, Alias: pair.Alias!))
                .GroupBy(pair => $"{pair.Node.SourceIndexId}\0{pair.Alias.MemberKey}", pair => pair, StringComparer.Ordinal)
                .Select(group => (IReadOnlyList<(GraphNode Node, SymbolAlias Alias)>)group.ToArray())
                .ToArray();
        }

        public string? ScannerVersionFor(string sourceIndexId)
        {
            return sourcesById.TryGetValue(sourceIndexId, out var source) ? source.ScannerVersion : null;
        }

        public void AddNode(GraphNode node)
        {
            if (budget is not null && !Nodes.ContainsKey(node.NodeId) && Nodes.Count >= (long)budget.MaxFacts * 2)
                throw new ReportInputLimitException("graph-nodes");
            Nodes.TryAdd(node.NodeId, node);
        }

        public void RecordSourceFact(string nodeId, string factType)
        {
            // Calls are body observations too, even when no outgoing graph edge
            // can be constructed. Keep availability separate from connectivity.
            if (factType is FactTypes.CallEdge or FactTypes.MethodInvoked || IsSourceBodyEvidenceFactType(factType))
            {
                SourceBodyEvidenceNodeIds.Add(nodeId);
            }
            if (factType == FactTypes.CallEdge)
            {
                CallFactSourceNodeIds.Add(nodeId);
            }
            else if (factType == FactTypes.MethodInvoked)
            {
                MethodInvocationSourceNodeIds.Add(nodeId);
            }
        }

        public void RecordExactMethodDeclaration(string nodeId) => ExactMethodDeclarationNodeIds.Add(nodeId);

        public GraphNode GetOrAddSymbolNode(string sourceIndexId, string sourceLabel, string displayName, string filePath, int startLine, int endLine, string ruleId, string evidenceTier)
        {
            var nodeId = SymbolNodeId(sourceIndexId, displayName);
            if (Nodes.TryGetValue(nodeId, out var existing))
            {
                return existing;
            }

            if (budget is not null && Nodes.Count >= (long)budget.MaxFacts * 2)
                throw new ReportInputLimitException("graph-nodes");

            sourcesById.TryGetValue(sourceIndexId, out var source);
            var node = new GraphNode(
                nodeId,
                displayName.Contains('(') ? "Method" : displayName.Contains('.') ? "Type" : "Symbol",
                displayName,
                sourceIndexId,
                sourceLabel,
                source?.ScanId,
                source?.CommitSha,
                displayName,
                null,
                ruleId,
                evidenceTier,
                SafePath(filePath),
                startLine,
                endLine,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null);
            Nodes[nodeId] = node;
            return node;
        }

        public void AddEdge(GraphEdge edge)
        {
            if (EdgesById.ContainsKey(edge.EdgeId))
            {
                return;
            }

            if (!Nodes.ContainsKey(edge.FromNodeId) || !Nodes.ContainsKey(edge.ToNodeId))
            {
                return;
            }

            if (budget is not null && Edges.Count >= budget.MaxEdges)
                throw new ReportInputLimitException("graph-edges");

            Edges.Add(edge);
            Incoming.Add(edge);
            if (store is not null) return;
            EdgesById[edge.EdgeId] = edge;
            Outgoing.Add(edge);
        }

        public void Sort()
        {
            Edges.Sort(CompareEdges);
            foreach (var pair in Outgoing.MemoryEntries)
            {
                pair.Value.Sort(CompareEdges);
            }
        }

        private int CompareEdges(GraphEdge left, GraphEdge right)
        {
            var rank = EdgeRank(left.EdgeKind).CompareTo(EdgeRank(right.EdgeKind));
            if (rank != 0)
            {
                return rank;
            }

            var leftDisplayName = Nodes.TryGetValue(left.ToNodeId, out var leftNode) ? leftNode.DisplayName : string.Empty;
            var rightDisplayName = Nodes.TryGetValue(right.ToNodeId, out var rightNode) ? rightNode.DisplayName : string.Empty;
            var toName = string.Compare(leftDisplayName, rightDisplayName, StringComparison.Ordinal);
            if (toName != 0)
            {
                return toName;
            }

            var file = string.Compare(left.FilePath, right.FilePath, StringComparison.Ordinal);
            if (file != 0)
            {
                return file;
            }

            var line = (left.StartLine ?? 0).CompareTo(right.StartLine ?? 0);
            return line != 0 ? line : string.Compare(left.EdgeId, right.EdgeId, StringComparison.Ordinal);
        }
    }

    internal sealed record CombinedDependencyPathBuildResult(
        CombinedDependencyPathReport Report,
        IReadOnlyDictionary<string, CombinedDependencyTraversalObservation> TraversalByStartingFactId)
    {
        internal IndexedGraphUsage? GraphStorage { get; init; }
        internal IndexedGraphUsage? RefusedGraphStorage { get; init; }
    }

    internal sealed record CombinedDependencyTraversalObservation(
        int ReachedNodeCount,
        int TraversedEdgeCount,
        int DownstreamEdgeCount,
        int TerminalPathCount,
        bool Truncated,
        IReadOnlyList<string> TruncationReasons)
    {
        public IReadOnlyList<string> LeafNodeKinds { get; init; } = [];
        public IReadOnlyList<string> LeafSurfaceKinds { get; init; } = [];
        public IReadOnlyList<string> LeafRuleIds { get; init; } = [];
        public IReadOnlyList<string> LeafEvidenceTiers { get; init; } = [];
        public IReadOnlyList<string> LeafReconciliationStates { get; init; } = [];
        public IReadOnlyList<string> LeafCallEvidenceStates { get; init; } = [];
        public IReadOnlyList<string> LeafSourceAvailabilityStates { get; init; } = [];
        public IReadOnlyList<string> FrontierNodeKinds { get; init; } = [];
        public IReadOnlyList<string> FrontierSurfaceKinds { get; init; } = [];
        public IReadOnlyList<string> FrontierRuleIds { get; init; } = [];
        public IReadOnlyList<string> TraversedEdgeKinds { get; init; } = [];
        public IReadOnlyList<string> TraversedRuleIds { get; init; } = [];
        public bool DiagnosticShapesTruncated { get; init; }
        public bool TerminalReachabilityComplete { get; init; }
        public int DistinctReachableTerminalCount { get; init; }
        public int? MinimumTerminalDistance { get; init; }
        public IReadOnlyList<string> TerminalReachabilityLimitReasons { get; init; } = [];
        public bool PathEnumerationTruncated { get; init; }
        public IReadOnlyList<string> PathEnumerationTruncationReasons { get; init; } = [];
        internal IReadOnlyList<string> ReachableTerminalNodeIds { get; init; } = [];
        internal IReadOnlyList<string> ReachedNodeIds { get; init; } = [];
    }

    private sealed record SearchResult(
        IReadOnlyList<CombinedPath> Paths,
        IReadOnlyList<CombinedPathGap> Gaps,
        bool Truncated,
        IReadOnlySet<string> ReachedNodeIds,
        IReadOnlyDictionary<string, CombinedDependencyTraversalObservation> TraversalByRootNodeId)
    {
        public int Work { get; init; }
    }

    private sealed record PathState(
        string RootNodeId,
        IReadOnlyList<string> NodeIds,
        IReadOnlyList<string> EdgeIds,
        int NextOutgoingIndex = 0,
        bool TraversedOutgoing = false)
    {
        public bool CompiledBaselineEntered { get; init; }
    }

    private enum DispatchTraversalMode
    {
        None,
        Relationship,
        Candidate,
        NonvirtualTarget = 4
    }

    private sealed record TerminalWitnessKey(
        string NodeId,
        DispatchTraversalMode DispatchMode,
        bool CompiledBaselineEntered = false);

    private sealed record TerminalWitnessPredecessor(
        TerminalWitnessKey Previous,
        string EdgeId);

    private sealed record TerminalWitnessResult(
        PathState? State,
        int Work,
        bool WorkExhausted,
        bool FrontierExceeded,
        string? FrontierNodeId);

    private sealed record TerminalInventoryKey(
        string RootNodeId,
        string NodeId,
        DispatchTraversalMode DispatchMode);

    private sealed record TerminalInventoryPredecessor(
        TerminalInventoryKey Previous,
        string EdgeId,
        int Distance);

    private sealed record TerminalInventoryResult(
        IReadOnlyList<PathState> Witnesses,
        int Work,
        string? LimitReason,
        string? LimitNodeId);

    private sealed class TraversalAccumulator
    {
        public HashSet<string> ReachedNodeIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> TraversedEdgeIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> DownstreamEdgeIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LeafNodeKinds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LeafSurfaceKinds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LeafRuleIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LeafEvidenceTiers { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LeafReconciliationStates { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LeafCallEvidenceStates { get; } = new(StringComparer.Ordinal);
        public HashSet<string> LeafSourceAvailabilityStates { get; } = new(StringComparer.Ordinal);
        public HashSet<string> FrontierNodeKinds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> FrontierSurfaceKinds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> FrontierRuleIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> TraversedEdgeKinds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> TraversedRuleIds { get; } = new(StringComparer.Ordinal);
        public int DiagnosticShapeValueCount => new[]
        {
            LeafNodeKinds.Count,
            LeafSurfaceKinds.Count,
            LeafRuleIds.Count,
            LeafEvidenceTiers.Count,
            LeafReconciliationStates.Count,
            LeafCallEvidenceStates.Count,
            LeafSourceAvailabilityStates.Count,
            FrontierNodeKinds.Count,
            FrontierSurfaceKinds.Count,
            FrontierRuleIds.Count,
            TraversedEdgeKinds.Count,
            TraversedRuleIds.Count
        }.Max();
        public int TerminalPathCount { get; set; }
        public bool Truncated { get; set; }
        public HashSet<string> TruncationReasons { get; } = new(StringComparer.Ordinal);
        public bool TerminalReachabilityComplete { get; set; }
        public HashSet<string> ReachableTerminalNodeIds { get; } = new(StringComparer.Ordinal);
        public int? MinimumTerminalDistance { get; set; }
        public HashSet<string> TerminalReachabilityLimitReasons { get; } = new(StringComparer.Ordinal);
        public bool PathEnumerationTruncated { get; set; }
        public HashSet<string> PathEnumerationTruncationReasons { get; } = new(StringComparer.Ordinal);

        public void MarkTruncated(string reason)
        {
            Truncated = true;
            TruncationReasons.Add(reason);
            PathEnumerationTruncated = true;
            PathEnumerationTruncationReasons.Add(reason);
        }

        public void MarkTerminalReachabilityIncomplete(string reason)
        {
            TerminalReachabilityComplete = false;
            Truncated = true;
            TruncationReasons.Add(reason);
            TerminalReachabilityLimitReasons.Add(reason);
        }
    }

    private sealed record SelectorResolution(IReadOnlyList<GraphNode> Nodes, int TotalMatchCount);

    private sealed record SymbolAlias(string MemberKey, string? TypeKey, string? SignatureKey);

    private sealed record GraphNode(
        string NodeId,
        string NodeKind,
        string DisplayName,
        string SourceIndexId,
        string SourceLabel,
        string? ScanId,
        string? CommitSha,
        string? SymbolId,
        string? CombinedFactId,
        string? RuleId,
        string? EvidenceTier,
        string? FilePath,
        int? StartLine,
        int? EndLine,
        string? SurfaceKind,
        string? SurfaceName,
        string? HttpMethod,
        string? NormalizedPathKey,
        string? OperationName,
        string? TableName,
        string? ColumnNames,
        string? SourceKind,
        string? ShapeHash,
        string? TextHash,
        string? TextLength,
        string? PackageName,
        string? ConfigKey,
        string? OperationDirection = null,
        string? SurfaceSubtype = null,
        IReadOnlyList<string>? Limitations = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        CompiledCommandConfigurationCandidate? CommandBinding = null,
        OutboundHttpCallEvidence? HttpCallEvidence = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        DatabaseCallEvidence? DatabaseCallEvidence = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        CompiledDatabaseApiEvidence? CompiledDatabaseApiEvidence = null)
    {
        public CombinedPathNode ToReportNode()
        {
            return new CombinedPathNode(
                NodeId,
                NodeKind,
                DisplayName,
                SourceIndexId,
                SourceLabel,
                ScanId,
                CommitSha,
                SymbolId,
                CombinedFactId,
                RuleId,
                EvidenceTier,
                FilePath,
                StartLine,
                EndLine,
                SurfaceKind,
                SurfaceName,
                HttpMethod,
                NormalizedPathKey,
                OperationName,
                TableName,
                ColumnNames,
                SourceKind,
                ShapeHash,
                TextHash,
                TextLength,
                PackageName,
                ConfigKey,
                OperationDirection,
                SurfaceSubtype,
                Limitations,
                CommandBinding,
                HttpCallEvidence) { DatabaseCallEvidence = DatabaseCallEvidence, CompiledDatabaseApiEvidence = CompiledDatabaseApiEvidence };
        }
    }

    private sealed record GraphEdge(
        string EdgeId,
        string EdgeKind,
        string FromNodeId,
        string ToNodeId,
        string Classification,
        string RuleId,
        string EvidenceTier,
        IReadOnlyList<string> SupportingFactIds,
        IReadOnlyList<string> SupportingCombinedEdgeIds,
        string? FilePath,
        int? StartLine,
        int? EndLine,
        string? OriginalRelationshipKind = null,
        string? RegistrationContext = null,
        IReadOnlyList<string>? SupportingRegistrationFactIds = null,
        string? CandidateState = null,
        string? CandidateBridgeKind = null,
        IReadOnlyList<string>? SupportingRelationshipIds = null)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool SuppressTargetDispatch { get; init; }
        public string? CompiledAttachmentLinkSha256 { get; init; }
        public IReadOnlyList<string>? CustomLimitations { get; init; }
        public CombinedPathEdge ToReportEdge()
        {
            var ruleLimitations = CompiledEdgeLimitations.ForRule(RuleId);
            IReadOnlyList<string>? limitations = ruleLimitations;
            if (CustomLimitations is { Count: > 0 })
            {
                limitations = (ruleLimitations ?? [])
                    .Concat(CustomLimitations)
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray();
            }

            return new CombinedPathEdge(
                EdgeId,
                EdgeKind,
                FromNodeId,
                ToNodeId,
                Classification,
                RuleId,
                EvidenceTier,
                SupportingFactIds.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                SupportingCombinedEdgeIds.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                FilePath,
                StartLine,
                EndLine,
                RegistrationContext,
                SupportingRegistrationFactIds?.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                CandidateState: CandidateState,
                CandidateBridgeKind: CandidateBridgeKind,
                SupportingRelationshipIds: SupportingRelationshipIds?.OrderBy(value => value, StringComparer.Ordinal).ToArray())
            { CompiledAttachmentLinkSha256 = CompiledAttachmentLinkSha256,
                Limitations = limitations };
        }
    }
}
