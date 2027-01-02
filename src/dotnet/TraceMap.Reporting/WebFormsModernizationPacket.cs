using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using TraceMap.Core;

namespace TraceMap.Reporting;

public sealed record WebFormsModernizationOptions(
    string IndexPath,
    string OutputDirectory,
    int MaxSurfaces = 1_000,
    int MaxEventChains = 1_000,
    int MaxCandidates = 1_000,
    int MaxGaps = 1_000,
    int MaxDepth = 8,
    int MaxPaths = 1_000,
    int MaxBoundaries = 1_000,
    int MaxIdentityState = 1_000,
    int MaxBatchDataMovement = 1_000,
    int MaxInputFacts = 250_000,
    int MaxInputEdges = 250_000,
    long MaxInputTextBytes = 128 * 1024 * 1024,
    string? SurfaceListPath = null,
    int MaxTraversalWork = 100_000,
    int MaxFrontier = 10_000)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? MaxGraphStorageBytes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LiteralSurfaceListPaths { get; init; }
}

public sealed record WebFormsModernizationResult(
    WebFormsModernizationPacket Packet,
    string JsonPath,
    string MarkdownPath);

public sealed record WebFormsModernizationPacket(
    string SchemaVersion,
    string PacketId,
    string RuleId,
    string ClaimLevel,
    string Coverage,
    IReadOnlyList<WebFormsModernizationSource> Sources,
    WebFormsModernizationSummary Summary,
    IReadOnlyList<WebFormsModernizationProject> Projects,
    IReadOnlyList<WebFormsModernizationSurface> Surfaces,
    IReadOnlyList<WebFormsModernizationEventChain> EventChains,
    IReadOnlyList<WebFormsModernizationDownstreamBoundary> DownstreamBoundaries,
    IReadOnlyList<WebFormsModernizationIdentityState> IdentityStateInventory,
    IReadOnlyList<WebFormsModernizationBatchDataMovement> BatchDataMovementInventory,
    IReadOnlyList<WebFormsModernizationSliceCandidate> StructuralSliceCandidates,
    IReadOnlyList<WebFormsModernizationGap> Gaps,
    IReadOnlyList<string> OwnerQuestions,
    IReadOnlyList<string> Limitations,
    WebFormsModernizationSurfaceSelection? SurfaceSelection = null)
{
    public IReadOnlyList<WebFormsModernizationClientBehavior> ClientBehaviorInventory { get; init; } = [];
    public IReadOnlyList<WebFormsModernizationServerBehavior> ServerBehaviorInventory { get; init; } = [];
}

public sealed record WebFormsModernizationSurfaceSelection(
    string RuleId,
    int RequestedCount,
    int MatchedCount,
    int UnmatchedCount,
    int AmbiguousCount,
    int UnavailableCount,
    IReadOnlyList<WebFormsModernizationSurfaceSelectionItem> Items,
    IReadOnlyList<string> Limitations);

public sealed record WebFormsModernizationSurfaceSelectionItem(
    string Alias,
    string RequestId,
    string Status,
    IReadOnlyList<string> SurfaceIds);

public sealed record WebFormsModernizationSource(
    string SourceId,
    string RepositoryId,
    string ScanId,
    string CommitSha,
    string AnalysisLevel,
    string BuildStatus);

public sealed record WebFormsModernizationSummary(
    int ProjectCount,
    int SurfaceCount,
    int EventChainCount,
    int DownstreamBoundaryCount,
    int IdentityStateCount,
    int BatchDataMovementCount,
    int StructuralSliceCandidateCount,
    int GapCount,
    bool Truncated)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? TraversalWorkUnits { get; init; }
    public int ClientBehaviorCount { get; init; }
    public int ServerBehaviorCount { get; init; }
    public IReadOnlyList<string> TruncationReasons { get; init; } = [];
    public IReadOnlyList<string> CoverageReductionReasons { get; init; } = [];
}

public sealed record WebFormsModernizationClientBehavior(
    string ClientBehaviorId,
    string BehaviorKind,
    string SurfaceId,
    string SelectorKind,
    string? SelectorTarget,
    string TargetResolution,
    IReadOnlyDictionary<string, string> SafeMetadata,
    WebFormsModernizationEvidence Evidence,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> Limitations);

public sealed record WebFormsModernizationServerBehavior(
    string ServerBehaviorId,
    string BehaviorKind,
    string SurfaceId,
    string TargetResolution,
    IReadOnlyDictionary<string, string> SafeMetadata,
    WebFormsModernizationEvidence Evidence,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> Limitations);

public sealed record WebFormsModernizationProject(
    string ProjectId,
    int SurfaceCount,
    IReadOnlyList<WebFormsModernizationEvidence> Evidence,
    IReadOnlyList<string> SupportingFactIds);

public sealed record WebFormsModernizationControlSummary(
    string ControlIdentity,
    string DeclaredId,
    string ControlType,
    string SupportingFactId);

public sealed record WebFormsModernizationSurface(
    string SurfaceId,
    string SurfaceKind,
    string ProjectId,
    IReadOnlyList<string> CompositionTargetIds,
    IReadOnlyList<string> ControlIds,
    WebFormsModernizationEvidence Evidence,
    IReadOnlyList<WebFormsModernizationEvidence> SupportingEvidence,
    IReadOnlyList<string> SupportingFactIds)
{
    public IReadOnlyList<WebFormsModernizationControlSummary> Controls { get; init; } = [];
}

public sealed record WebFormsModernizationEventChain(
    string ChainId,
    string SurfaceId,
    string EventSourceId,
    string BindingFactId,
    string? HandlerId,
    string? HandlerFactId,
    string Classification,
    string? LegacyPathId,
    string? TerminalKind,
    IReadOnlyList<WebFormsModernizationEvidence> Evidence,
    IReadOnlyList<WebFormsModernizationPathEvidence> PathEvidence,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> SupportingEdgeIds,
    IReadOnlyList<string> RuleIds,
    IReadOnlyList<string> EvidenceTiers,
    IReadOnlyList<string> CoverageLabels,
    IReadOnlyList<string> Limitations,
    WebFormsModernizationTraversalObservation? TraversalObservation = null)
{
    public string? HandlerSymbol { get; init; }
    public string HandlerResolution { get; init; } = "unavailable-unclassified";
    public IReadOnlyList<WebFormsModernizationCallEvidence> CallEvidence { get; init; } = [];
    public int CallEvidenceTotalCount { get; init; }
    public bool CallEvidenceTruncated { get; init; }
    public string NextEvidenceKind { get; init; } = "none";
    public IReadOnlyList<string> UnresolvedCallTargets { get; init; } = [];
    public IReadOnlyList<string> NextEvidenceInputs { get; init; } = [];
}

public sealed record WebFormsModernizationCallEvidence(
    string CallEvidenceId,
    string CalleeName,
    string CallKind,
    WebFormsModernizationEvidence Evidence,
    IReadOnlyList<string> Limitations)
{
    public string CallSiteId { get; init; } = string.Empty;
    public string Resolution { get; init; } = "unresolved";
    public string TechnologyFamily { get; init; } = "unresolved";
    public string? DeclaringType { get; init; }
    public string? AssemblyName { get; init; }
}

public sealed record WebFormsModernizationTraversalObservation(
    string RuleId,
    string StopState,
    int ReachedNodeCount,
    int TraversedEdgeCount,
    int DownstreamEdgeCount,
    int TerminalPathCount,
    bool Truncated,
    IReadOnlyList<string> Limitations,
    string CallEvidenceState = "unavailable",
    int HandlerOwnedCallEvidenceCount = 0)
{
    public IReadOnlyList<string> TruncationReasons { get; init; } = [];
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
    public bool TerminalReachabilityAvailable { get; init; }
    public bool TerminalReachabilityComplete { get; init; }
    public int DistinctReachableTerminalCount { get; init; }
    public IReadOnlyList<string> ReachableTerminalIds { get; init; } = [];
    public int? MinimumTerminalDistance { get; init; }
    public IReadOnlyList<string> TerminalReachabilityLimitReasons { get; init; } = [];
    public bool PathEnumerationTruncated { get; init; }
    public IReadOnlyList<string> PathEnumerationTruncationReasons { get; init; } = [];
}

public sealed record WebFormsModernizationPathEvidence(
    string EvidenceId,
    string EvidenceKind,
    string RuleId,
    string EvidenceTier,
    string CoverageLabel,
    string CommitSha,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    string ExtractorId,
    string ExtractorVersion,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> Limitations)
{
    public string ScanId { get; init; } = string.Empty;
}

public sealed record WebFormsModernizationDownstreamBoundary(
    string BoundaryId,
    string ChainId,
    string SurfaceId,
    string? HandlerId,
    string BoundaryCategory,
    string BoundaryKind,
    string BoundaryTargetId,
    string TerminalEvidenceId,
    string Classification,
    string? LegacyPathId,
    IReadOnlyList<WebFormsModernizationEvidence> Evidence,
    IReadOnlyList<WebFormsModernizationPathEvidence> PathEvidence,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> SupportingEdgeIds,
    IReadOnlyList<string> RuleIds,
    IReadOnlyList<string> EvidenceTiers,
    IReadOnlyList<string> CoverageLabels,
    IReadOnlyList<string> Limitations)
{
    public bool TerminalEvidenceIsFact { get; init; }
}

public sealed record WebFormsModernizationIdentityState(
    string IdentityStateId,
    string IdentityKind,
    string Classification,
    string? SurfaceId,
    IReadOnlyDictionary<string, string> SafeMetadata,
    WebFormsModernizationEvidence Evidence,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> Limitations);

public sealed record WebFormsModernizationBatchDataMovement(
    string BatchDataMovementId,
    string SurfaceKind,
    string Mechanism,
    string OperationKind,
    string OwnerStatus,
    string ProjectResolution,
    string? ProjectId,
    IReadOnlyDictionary<string, string> SafeMetadata,
    WebFormsModernizationEvidence Evidence,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> Limitations);

public sealed record WebFormsModernizationSliceCandidate(
    string CandidateId,
    string Classification,
    string RuleId,
    string EvidenceTier,
    string? OwnerLabel,
    bool OwnerNamingRequired,
    IReadOnlyList<string> SurfaceIds,
    IReadOnlyList<WebFormsModernizationEvidence> Evidence,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> CoverageLabels,
    IReadOnlyList<string> Limitations);

public sealed record WebFormsModernizationEvidence(
    string FactId,
    string RuleId,
    string EvidenceTier,
    string CoverageLabel,
    string CommitSha,
    string FilePath,
    int StartLine,
    int EndLine,
    string ExtractorId,
    string ExtractorVersion,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> SupportingEdgeIds,
    IReadOnlyList<string> Limitations)
{
    public string ScanId { get; init; } = string.Empty;
}

public sealed record WebFormsModernizationGap(
    string GapId,
    string Classification,
    string ScopeKind,
    string? ScopeId,
    string RuleId,
    string EvidenceTier,
    string CoverageLabel,
    string CommitSha,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    string? ExtractorId,
    string? ExtractorVersion,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> Limitations,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? TruncationReason = null)
{
    public IReadOnlyDictionary<string, string> SafeMetadata { get; init; } = new SortedDictionary<string, string>(StringComparer.Ordinal);
}

public static class WebFormsModernizationPacketReporter
{
    public const string SchemaVersion = "webforms-modernization-packet.v1";
    public const string PacketRuleId = RuleIds.LegacyWebFormsModernizationPacket;
    private const string ClaimLevel = "local-only";
    private const string UnknownCoverage = "unknown";
    // Matches StaticHtmlEvidenceExplorer's per-collection Web Forms packet admission bound.
    private const int MaxBehaviorRowsPerInventory = 10_000;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static readonly HashSet<string> BatchSurfaceKinds = new(StringComparer.Ordinal)
    {
        "bulk-copy", "configuration-integration", "console-job", "etl-package", "file-data-movement",
        "message-data-movement", "scheduled-task", "stored-procedure-batch", "windows-service"
    };
    private static readonly HashSet<string> BatchMechanisms = new(StringComparer.Ordinal)
    {
        "command-type-stored-procedure", "compiler-resolved-file-system-watcher", "compiler-resolved-hangfire-recurring-job",
        "compiler-resolved-quartz-job-type", "compiler-resolved-service-base-type", "compiler-resolved-sql-bulk-copy",
        "compiler-resolved-system-io-call", "config-key-shape", "declared-sql-bulk-copy-variable", "existing-message-surface",
        "hangfire-recurring-job", "qualified-file-system-watcher", "qualified-system-io-call", "qualified-timer-construction",
        "quartz-job-type", "service-base-type", "ssis-package-file", "static-main-method", "timer-trigger-attribute"
    };
    private static readonly HashSet<string> BatchOperationKinds = new(StringComparer.Ordinal)
    {
        "bind", "consume", "declare", "entry", "execute", "handle", "host", "publish", "read", "schedule", "trigger", "watch", "write"
    };
    private static readonly HashSet<string> BatchOwnerStatuses = new(StringComparer.Ordinal) { "file-level", "member-declared" };
    private static readonly HashSet<string> BatchProjectResolutions = new(StringComparer.Ordinal) { "ambiguous", "resolved", "unavailable" };
    private static readonly IReadOnlyList<string> PacketLimitations =
    [
        "This packet composes deterministic static evidence from one TraceMap snapshot or multiple explicitly combined snapshots; it does not prove runtime reachability, execution, event firing, postback behavior, validation, authorization, persistence, or production use.",
        "Structural candidates group only declared static surface composition; they do not name business capabilities or prove workflow completeness, parity, migration scope, effort, cloud readiness, target architecture, test completeness, security approval, release approval, or safety to change.",
        "A chain ending at a handler or without a terminal is useful reduced evidence, never proof that no backend behavior exists.",
        "Supported compiler-resolved and explicitly qualified file-operation declarations are inventoried as batch/data-movement candidates; indirect wrappers, aliases under reduced semantic coverage, runtime paths, and dynamic locations remain outside coverage, so absence is not proof that code does not read or write files.",
        "Batch/data-movement rows are static candidates only; they do not prove a job is scheduled, runs, succeeds, moves complete data, retries effectively, is idempotent, is monitored, or should use any particular target architecture.",
        "The packet omits snippets, raw SQL, configuration values, URLs, connection strings, credentials, source values, repository remotes, and absolute local paths."
    ];
    private static readonly IReadOnlyList<string> Questions =
    [
        "Which owner-provided capability label should be assigned to each structural candidate?",
        "Which missing or dynamic handler shapes require owner-controlled follow-up evidence?",
        "Which handler-only chains are expected to reach a backend or external boundary?",
        "Which handlers are expected to read or write files through indirect wrappers or dynamic locations not covered by the bounded file-operation rules?",
        "Which batch/data-movement candidates are active, owner-approved workflows rather than dormant or test-only declarations?",
        "Which retry, checkpoint, transaction, and telemetry expectations require runtime or operator evidence beyond the static declarations?",
        "Which reduced build or analysis gaps must be closed before migration planning?"
    ];

    public static WebFormsModernizationPacket ReadValidatedPacket(string path)
    {
        var info = new FileInfo(Path.GetFullPath(path));
        if (!info.Exists || info.Length < 1 || info.Length > 128L * 1024 * 1024)
            throw new InvalidDataException("ApplicationWorkbenchPacketUnavailable");
        try
        {
            var json = File.ReadAllText(info.FullName);
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 96
            });
            StaticHtmlEvidenceExplorer.RejectDuplicateJsonProperties(document.RootElement);
            var packet = JsonSerializer.Deserialize<WebFormsModernizationPacket>(json, JsonOptions)
                ?? throw new InvalidDataException("ApplicationWorkbenchPacketSchemaMismatch");
            StaticHtmlEvidenceExplorer.ValidateWebFormsPacket(packet, expectedCommitSha: null);
            return packet;
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or InvalidOperationException or ArgumentException or NullReferenceException)
        {
            throw new InvalidDataException("ApplicationWorkbenchPacketSchemaMismatch", exception);
        }
    }

    public static async Task<WebFormsModernizationResult> WriteAsync(
        WebFormsModernizationOptions options,
        CancellationToken cancellationToken = default)
    {
        Validate(options);
        var packet = await BuildAsync(options, cancellationToken);
        var output = Path.GetFullPath(options.OutputDirectory);
        if (Directory.Exists(output) || File.Exists(output))
            throw new InvalidDataException("WebFormsModernizationOutputExists");
        var parent = Path.GetDirectoryName(output) ?? throw new InvalidDataException("WebFormsModernizationOutputInvalid");
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(parent, $".{Path.GetFileName(output)}.webforms-modernization-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(staging);
            var json = Path.Combine(staging, "webforms-modernization.json");
            var markdown = Path.Combine(staging, "webforms-modernization.md");
            await using (var stream = new FileStream(json, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, packet, JsonOptions, cancellationToken);
                await stream.WriteAsync("\n"u8.ToArray(), cancellationToken);
            }
            await File.WriteAllTextAsync(markdown, RenderMarkdown(packet), new UTF8Encoding(false), cancellationToken);
            Directory.Move(staging, output);
            return new(packet, Path.Combine(output, Path.GetFileName(json)), Path.Combine(output, Path.GetFileName(markdown)));
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            throw;
        }
    }

    public static async Task<WebFormsModernizationPacket> BuildAsync(
        WebFormsModernizationOptions options,
        CancellationToken cancellationToken = default)
    {
        Validate(options);
        var snapshotBudget = new ReportInputBudget(options.MaxInputFacts, options.MaxInputEdges, options.MaxInputTextBytes);
        var snapshot = await ReadSnapshotAsync(options.IndexPath, snapshotBudget, cancellationToken);
        var surfaceSelection = options.SurfaceListPath is null
            ? null
            : await ResolveSurfaceSelectionAsync(snapshot.Facts, options.SurfaceListPath, snapshot.InputLimit is not null, cancellationToken,
                options.LiteralSurfaceListPaths);
        var selectedSurfaceIds = surfaceSelection?.Items
            .Where(item => item.Status == "matched")
            .SelectMany(item => item.SurfaceIds)
            .ToHashSet(StringComparer.Ordinal);
        var startingFactIds = SelectStartingHandlerFactIds(snapshot, options.MaxEventChains, selectedSurfaceIds);
        // Snapshot admission and graph composition are separate bounded reads. Sharing the
        // mutable budget lets a large snapshot consume the graph's entire allowance before
        // a selected handler can be traversed.
        var graphBudget = new ReportInputBudget(options.MaxInputFacts, options.MaxInputEdges, options.MaxInputTextBytes)
            { MaxGraphStorageBytes = options.MaxGraphStorageBytes ?? ReportInputBudget.DefaultMaxGraphStorageBytes };
        var graphOptions = new CombinedDependencyPathOptions(
            options.IndexPath,
            Path.Combine(Path.GetTempPath(), "tracemap-webforms-modernization-unused"),
            View: LegacyFlowReportConstants.View,
            IncludeLegacyRoots: true,
            MaxDepth: options.MaxDepth,
            MaxPaths: options.MaxPaths,
            MaxFrontier: options.MaxFrontier)
        {
            StartingNodeLimit = Math.Max(1, startingFactIds.Count),
            StartingFactIds = startingFactIds,
            MaxTraversalWork = options.MaxTraversalWork,
            InventoryDistinctTerminals = true
        };
        var legacyFlowBuild = snapshot.IsCombined
            ? await CombinedDependencyPathReporter.BuildBoundedCombinedIndexReportWithTraversalAsync(graphOptions, graphBudget, cancellationToken)
            : await CombinedDependencyPathReporter.BuildBoundedSingleIndexReportWithTraversalAsync(graphOptions, graphBudget, cancellationToken);
        return Build(snapshot, legacyFlowBuild.Report, options, surfaceSelection, legacyFlowBuild.TraversalByStartingFactId);
    }

    private static IReadOnlySet<string> SelectStartingHandlerFactIds(
        Snapshot snapshot,
        int maxEventChains,
        IReadOnlySet<string>? selectedSurfaceIds = null)
    {
        var facts = snapshot.Facts;
        var retainedBindingIds = facts
            .Where(HasRequiredProvenance)
            .Where(fact => fact.FactType is FactTypes.WebFormsEventBindingDeclared or FactTypes.WebFormsClientHttpRequestCandidate)
            .Where(fact => selectedSurfaceIds is null
                || selectedSurfaceIds.Contains(fact.Properties.GetValueOrDefault("surfaceIdentity") ?? ""))
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .Take(maxEventChains)
            .Select(fact => fact.FactId)
            .ToHashSet(StringComparer.Ordinal);

        return facts
            .Where(HasRequiredProvenance)
            .Where(fact => fact.FactType == FactTypes.WebFormsHandlerResolved)
            .Where(fact => retainedBindingIds.Contains(fact.Properties.GetValueOrDefault("bindingFactId") ?? ""))
            .GroupBy(fact => fact.Properties["bindingFactId"], StringComparer.Ordinal)
            .Where(group => group.Count() == 1)
            .Select(group => GraphFactId(snapshot, group.Single().FactId))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string GraphFactId(Snapshot snapshot, string factId) =>
        snapshot.GraphFactIds.TryGetValue(factId, out var combinedFactId)
            ? combinedFactId
            : "single:" + factId;

    private static WebFormsModernizationTraversalObservation ToTraversalObservation(
        CombinedDependencyPathReporter.CombinedDependencyTraversalObservation? observation,
        int handlerOwnedCallEvidenceCount)
    {
        if (observation is null)
        {
            return new WebFormsModernizationTraversalObservation(
                RuleIds.LegacyFlowStaticTraversal,
                "traversal-observation-unavailable",
                0,
                0,
                0,
                0,
                false,
                ["No bounded traversal observation was retained for this handler; no outgoing-edge or terminal absence conclusion is available."],
                "unavailable",
                handlerOwnedCallEvidenceCount);
        }

        var stopState = !observation.TerminalReachabilityComplete
            ? "terminal-reachability-incomplete"
            : observation.DistinctReachableTerminalCount > 0
                ? "supported-terminal-reached"
                : observation.DownstreamEdgeCount == 0
                    ? "no-observed-downstream-edge"
                    : "observed-downstream-without-supported-terminal";
        var callEvidenceState = observation.DownstreamEdgeCount > 0
            ? "joined-downstream-edge-observed"
            : handlerOwnedCallEvidenceCount > 0
                ? "handler-owned-call-evidence-unjoined"
                : !observation.TerminalReachabilityComplete
                    ? "call-evidence-observation-incomplete"
                    : "no-handler-owned-call-evidence-retained";
        return new WebFormsModernizationTraversalObservation(
            RuleIds.LegacyFlowStaticTraversal,
            stopState,
            observation.ReachedNodeCount,
            observation.TraversedEdgeCount,
            observation.DownstreamEdgeCount,
            observation.TerminalPathCount,
            observation.Truncated,
            ["Counts describe bounded static graph observations after handler-root selection. Terminal reachability completeness applies only to the retained graph; handler-owned call evidence is limited to call-edge facts explicitly retained by the handler flow projection. These observations do not prove runtime reachability, execution, branch feasibility, successful binding, or runtime absence."],
            callEvidenceState,
            handlerOwnedCallEvidenceCount)
        {
            TruncationReasons = observation.TruncationReasons,
            LeafNodeKinds = observation.LeafNodeKinds,
            LeafSurfaceKinds = observation.LeafSurfaceKinds,
            LeafRuleIds = observation.LeafRuleIds,
            LeafEvidenceTiers = observation.LeafEvidenceTiers,
            LeafReconciliationStates = observation.LeafReconciliationStates,
            LeafCallEvidenceStates = observation.LeafCallEvidenceStates,
            LeafSourceAvailabilityStates = observation.LeafSourceAvailabilityStates,
            FrontierNodeKinds = observation.FrontierNodeKinds,
            FrontierSurfaceKinds = observation.FrontierSurfaceKinds,
            FrontierRuleIds = observation.FrontierRuleIds,
            TraversedEdgeKinds = observation.TraversedEdgeKinds,
            TraversedRuleIds = observation.TraversedRuleIds,
            DiagnosticShapesTruncated = observation.DiagnosticShapesTruncated,
            TerminalReachabilityAvailable = true,
            TerminalReachabilityComplete = observation.TerminalReachabilityComplete,
            DistinctReachableTerminalCount = observation.DistinctReachableTerminalCount,
            ReachableTerminalIds = observation.ReachableTerminalNodeIds,
            MinimumTerminalDistance = observation.MinimumTerminalDistance,
            TerminalReachabilityLimitReasons = observation.TerminalReachabilityLimitReasons,
            PathEnumerationTruncated = observation.PathEnumerationTruncated,
            PathEnumerationTruncationReasons = observation.PathEnumerationTruncationReasons
        };
    }

    internal static WebFormsModernizationPacket Build(
        Snapshot snapshot,
        CombinedDependencyPathReport legacyFlow,
        WebFormsModernizationOptions options,
        WebFormsModernizationSurfaceSelection? surfaceSelection = null,
        IReadOnlyDictionary<string, CombinedDependencyPathReporter.CombinedDependencyTraversalObservation>? traversalByStartingFactId = null)
    {
        var gaps = new List<WebFormsModernizationGap>();
        var graphInputLimit = legacyFlow.Gaps.FirstOrDefault(gap => gap.GapKind == "GraphInputLimitReached")?.Reason;
        var snapshotInputLimited = snapshot.InputLimit is not null;
        var graphInputLimited = graphInputLimit is not null;
        var inputLimit = snapshot.InputLimit ?? graphInputLimit;
        var inputLimited = snapshotInputLimited || graphInputLimited;
        var sourceAnalysisReduced = IsReducedAnalysisLevel(snapshot.AnalysisLevel);
        if (sourceAnalysisReduced)
            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "SourceAnalysisCoverageReduced", "scan", snapshot.ScanId, []);
        AddGeneratedGap(gaps, options.MaxGaps, snapshot, "IndirectFileOperationBoundaryCoverageUnavailable", "boundary-kind", "file-operation", []);
        var allFacts = snapshot.Facts.OrderBy(fact => fact.FactId, StringComparer.Ordinal).ToArray();
        foreach (var invalid in allFacts.Where(fact => !HasRequiredProvenance(fact)))
            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "EvidenceProvenanceUnavailable", "fact", invalid.FactId, [invalid.FactId]);
        var facts = allFacts.Where(HasRequiredProvenance).ToArray();
        var factsById = facts.ToDictionary(fact => fact.FactId, StringComparer.Ordinal);
        var truncated = legacyFlow.Summary.Truncated || inputLimited;
        var selectedSurfaceIds = surfaceSelection?.Items
            .Where(item => item.Status == "matched")
            .SelectMany(item => item.SurfaceIds)
            .ToHashSet(StringComparer.Ordinal);
        if (surfaceSelection is not null)
        {
            foreach (var item in surfaceSelection.Items.Where(item => item.Status != "matched"))
                AddGeneratedGap(gaps, options.MaxGaps, snapshot,
                    item.Status == "ambiguous" ? "WebFormsSurfaceListEntryAmbiguous"
                        : item.Status == "unavailable" ? "WebFormsSurfaceListEntryUnavailable"
                        : "WebFormsSurfaceListEntryUnmatched",
                    "surface-list-entry", item.RequestId, []);
        }
        var pageFacts = facts.Where(fact => fact.FactType == FactTypes.WebFormsPageDeclared)
            .Where(fact => selectedSurfaceIds is null || selectedSurfaceIds.Contains(SurfaceIdentity(fact)))
            .GroupBy(SurfaceIdentity, StringComparer.Ordinal)
            .Select(group => group
                .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
                .ThenBy(fact => fact.Evidence.StartLine)
                .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
                .First())
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        var retainedPages = pageFacts.Take(options.MaxSurfaces).ToArray();
        if (retainedPages.Length < pageFacts.Length)
        {
            truncated = true;
            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "WebFormsModernizationSurfaceLimitReached", "packet", null,
                pageFacts.Skip(retainedPages.Length).Select(fact => fact.FactId));
        }

        var compositionFacts = facts.Where(fact => fact.FactType == FactTypes.WebFormsCompositionDeclared).ToArray();
        var controlFacts = facts.Where(fact => fact.FactType == FactTypes.WebFormsControlDeclared).ToArray();
        var surfaces = retainedPages.Select(page =>
        {
            var surfaceId = SurfaceIdentity(page);
            var controls = controlFacts.Where(fact => fact.Properties.GetValueOrDefault("surfaceIdentity") == surfaceId).ToArray();
            var controlIds = controls.Select(fact => fact.Properties.GetValueOrDefault("controlIdentity") ?? fact.TargetSymbol)
                .Where(value => !string.IsNullOrWhiteSpace(value)).Cast<string>().ToHashSet(StringComparer.Ordinal);
            var supportingCompositions = compositionFacts.Where(fact => fact.SourceSymbol == surfaceId
                || (fact.SourceSymbol is not null && controlIds.Contains(fact.SourceSymbol))).ToArray();
            return new WebFormsModernizationSurface(
                surfaceId,
                SafeKind(page.Properties.GetValueOrDefault("directiveKind"), "unknown"),
                ProjectId(page.ProjectPath),
                supportingCompositions.Select(fact => SafeIdentity(fact.TargetSymbol)).Where(value => value is not null).Cast<string>().Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                controls.Select(fact => SafeIdentity(fact.Properties.GetValueOrDefault("controlIdentity"))).Where(value => value is not null).Cast<string>().Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                Evidence(page, gaps, options.MaxGaps, snapshot),
                supportingCompositions.Concat(controls).OrderBy(fact => fact.FactId, StringComparer.Ordinal).Select(fact => Evidence(fact, gaps, options.MaxGaps, snapshot)).ToArray(),
                supportingCompositions.Select(fact => fact.FactId).Append(page.FactId).Concat(controls.Select(fact => fact.FactId)).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray())
            {
                Controls = controls.Select(fact => new WebFormsModernizationControlSummary(
                        SafeIdentity(fact.Properties.GetValueOrDefault("controlIdentity")) ?? "unresolved",
                        SafeKind(fact.Properties.GetValueOrDefault("controlId"), "unavailable"),
                        SafeKind(fact.Properties.GetValueOrDefault("controlType"), "unknown"),
                        fact.FactId))
                    .OrderBy(control => control.DeclaredId, StringComparer.Ordinal)
                    .ThenBy(control => control.ControlType, StringComparer.Ordinal)
                    .ThenBy(control => control.ControlIdentity, StringComparer.Ordinal)
                    .ToArray()
            };
        }).OrderBy(surface => surface.SurfaceId, StringComparer.Ordinal).ToArray();

        var projects = surfaces.GroupBy(surface => surface.ProjectId, StringComparer.Ordinal)
            .Select(group => new WebFormsModernizationProject(
                group.Key,
                group.Count(),
                group.SelectMany(surface => surface.SupportingEvidence.Prepend(surface.Evidence)).DistinctBy(evidence => evidence.FactId).OrderBy(evidence => evidence.FactId, StringComparer.Ordinal).ToArray(),
                group.SelectMany(surface => surface.SupportingFactIds).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray()))
            .OrderBy(project => project.ProjectId, StringComparer.Ordinal).ToArray();

        foreach (var fact in facts.Where(fact => fact.FactType == FactTypes.AnalysisGap && fact.RuleId.StartsWith("legacy.webforms.", StringComparison.Ordinal)))
            AddFactGap(gaps, options.MaxGaps, snapshot, fact);

        var handlersByBinding = facts.Where(fact => fact.FactType == FactTypes.WebFormsHandlerResolved)
            .Where(fact => !string.IsNullOrWhiteSpace(fact.Properties.GetValueOrDefault("bindingFactId")))
            .GroupBy(fact => fact.Properties["bindingFactId"], StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(fact => fact.FactId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var handlerResolutionGapsByBinding = facts
            .Where(fact => fact.FactType == FactTypes.AnalysisGap)
            .Where(fact => fact.Properties.GetValueOrDefault("gapKind") is "MissingWebFormsHandler" or "AmbiguousWebFormsHandler" or "UnprovenCrossFileWebFormsHandler")
            .SelectMany(fact => SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds")).Select(bindingFactId => (bindingFactId, fact)))
            .GroupBy(item => item.bindingFactId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Select(item => item.fact).DistinctBy(fact => fact.FactId).OrderBy(fact => fact.FactId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var flowFacts = facts.Where(fact => fact.FactType == FactTypes.WebFormsEventFlowProjected).ToArray();
        var bindings = facts.Where(fact => fact.FactType is FactTypes.WebFormsEventBindingDeclared or FactTypes.WebFormsClientHttpRequestCandidate)
            .Where(fact => selectedSurfaceIds is null
                || selectedSurfaceIds.Contains(fact.Properties.GetValueOrDefault("surfaceIdentity") ?? ""))
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal).ToArray();
        var chains = new List<WebFormsModernizationEventChain>();
        var boundaries = new List<WebFormsModernizationDownstreamBoundary>();
        var omittedChainSupport = new SortedSet<string>(StringComparer.Ordinal);
        var omittedBoundarySupport = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            if (chains.Count >= options.MaxEventChains)
            {
                truncated = true;
                omittedChainSupport.Add(binding.FactId);
                continue;
            }
            var handlers = handlersByBinding.GetValueOrDefault(binding.FactId) ?? [];
            var handler = handlers.Length == 1 ? handlers[0] : null;
            var handlerResolutionGaps = handler is null
                ? handlerResolutionGapsByBinding.GetValueOrDefault(binding.FactId) ?? []
                : [];
            var flowFact = handler is null ? null : flowFacts.FirstOrDefault(fact => SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds")).Contains(handler.FactId, StringComparer.Ordinal));
            var handlerSymbols = handler is null
                ? new HashSet<string>(StringComparer.Ordinal)
                : new[]
                    {
                        handler.TargetSymbol,
                        handler.Properties.GetValueOrDefault("handlerSymbol"),
                        handler.Properties.GetValueOrDefault("handlerSymbolId")
                    }
                    .Where(value => !string.IsNullOrWhiteSpace(value))
                    .Select(value => value!)
                    .ToHashSet(StringComparer.Ordinal);
            var legacyPaths = legacyFlow.Paths.Where(path => !graphInputLimited && (path.SupportingFactIds.Contains(binding.FactId, StringComparer.Ordinal)
                || (handler is not null && (path.SupportingFactIds.Contains(handler.FactId, StringComparer.Ordinal)
                    || (path.Nodes.FirstOrDefault()?.SymbolId is { } rootSymbol && handlerSymbols.Contains(rootSymbol))))))
                .OrderBy(path => path.PathId, StringComparer.Ordinal).ToArray();
            var concreteTerminals = legacyPaths
                .Select(path => path.Nodes.LastOrDefault())
                .Where(node => node is not null && node.SourceKind != "projection" && node.CombinedFactId is not null)
                .Cast<CombinedPathNode>()
                .ToArray();
            legacyPaths = legacyPaths.Where(path =>
            {
                var terminal = path.Nodes.LastOrDefault();
                return terminal?.SourceKind != "projection"
                    || !concreteTerminals.Any(concrete => ProjectionDuplicatesConcreteTerminal(terminal, path, concrete));
            }).ToArray();
            var support = new[] { binding, handler, flowFact }.Where(fact => fact is not null).Cast<CodeFact>().ToArray();
            foreach (var legacyPath in legacyPaths.Cast<CombinedPath?>().DefaultIfEmpty())
            {
                if (chains.Count >= options.MaxEventChains)
                {
                    truncated = true;
                    omittedChainSupport.Add(binding.FactId);
                    if (legacyPath is not null) omittedChainSupport.UnionWith(legacyPath.SupportingFactIds);
                    continue;
                }
                var pathEvidence = PathEvidence(legacyPath, snapshot, gaps, options.MaxGaps);
                var requiredPathEvidenceIds = legacyPath is null
                    ? []
                    : legacyPath.Nodes.Where(node => node.RuleId is not null && node.EvidenceTier is not null)
                        .Select(node => node.CombinedFactId ?? node.NodeId)
                        .Concat(legacyPath.Edges.Select(edge => edge.EdgeId))
                        .Distinct(StringComparer.Ordinal).ToArray();
                var retainedPathEvidenceIds = pathEvidence.Select(evidence => evidence.EvidenceId).ToHashSet(StringComparer.Ordinal);
                var pathProvenanceAvailable = legacyPath is null || requiredPathEvidenceIds.All(retainedPathEvidenceIds.Contains);
                var supportedLegacyPath = pathProvenanceAvailable ? legacyPath : null;
                var classification = handler is null
                    ? snapshotInputLimited ? "UnknownAnalysisGap" : "handler-unavailable"
                    : supportedLegacyPath is not null ? supportedLegacyPath.Classification
                    : inputLimited ? "UnknownAnalysisGap"
                    : flowFact?.Properties.GetValueOrDefault("flowClassification") ?? "NoBackendEvidence";
                var terminalKind = supportedLegacyPath?.Nodes.LastOrDefault()?.SurfaceKind
                    ?? (inputLimited ? null : EmptyToNull(flowFact?.Properties.GetValueOrDefault("terminalSurfaceKind")));
                var handlerOwnedCallEvidenceCount = flowFact is null
                    ? 0
                    : SplitIds(flowFact.Properties.GetValueOrDefault("supportingEdgeIds")).Count;
                const int callEvidenceLimit = 256;
                var handlerCallFacts = flowFact is null
                    ? []
                    : SplitIds(flowFact.Properties.GetValueOrDefault("supportingEdgeIds"))
                        .Where(factsById.ContainsKey)
                        .Select(id => factsById[id])
                        .Where(fact => fact.FactType == FactTypes.CallEdge)
                        .DistinctBy(fact => fact.FactId)
                        .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
                        .ThenBy(fact => fact.Evidence.StartLine)
                        .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
                        .ToArray();
                var callEvidence = handlerCallFacts.Take(callEvidenceLimit)
                    .Select(fact => new WebFormsModernizationCallEvidence(
                        fact.FactId,
                        SafeIdentity(fact.Properties.GetValueOrDefault("calleeName") ?? fact.TargetSymbol) ?? "callee-unavailable",
                        SafeKind(fact.Properties.GetValueOrDefault("callKind"), "call"),
                        Evidence(fact, gaps, options.MaxGaps, snapshot),
                        Limitations(fact))
                    {
                        CallSiteId = CallSiteId(fact),
                        Resolution = CallResolution(fact),
                        TechnologyFamily = CallTechnologyFamily(fact),
                        DeclaringType = SafeIdentity(fact.Properties.GetValueOrDefault("calleeContainingType")),
                        AssemblyName = SafeIdentity(fact.Properties.GetValueOrDefault("calleeAssemblyName"))
                    })
                    .ToArray();
                var traversalObservation = handler is null || graphInputLimited || (snapshotInputLimited && supportedLegacyPath is null)
                    ? null
                    : ToTraversalObservation(
                        traversalByStartingFactId?.GetValueOrDefault(GraphFactId(snapshot, handler.FactId)),
                        handlerOwnedCallEvidenceCount);
                var nextEvidence = NextEvidence(terminalKind, handler, traversalObservation, callEvidence);
                if (!inputLimited && handler is not null && terminalKind is null)
                    AddGeneratedGap(gaps, options.MaxGaps, snapshot, TerminalFreeGapClassification(traversalObservation), "event-chain", binding.FactId, support.Select(fact => fact.FactId));
                var chain = new WebFormsModernizationEventChain(
                    HashId("chain", [binding.FactId, handler?.FactId ?? "handler-unavailable", supportedLegacyPath?.PathId ?? "no-path"]),
                    binding.Properties.GetValueOrDefault("surfaceIdentity") ?? "surface-unavailable",
                    binding.Properties.GetValueOrDefault("eventSourceIdentity") ?? binding.SourceSymbol ?? "event-source-unavailable",
                    binding.FactId,
                    handler?.Properties.GetValueOrDefault("handlerSymbolId"),
                    handler?.FactId,
                    classification,
                    supportedLegacyPath?.PathId,
                    terminalKind,
                    support.Select(fact => Evidence(fact, gaps, options.MaxGaps, snapshot)).ToArray(),
                    pathProvenanceAvailable ? pathEvidence : [],
                    support.Select(fact => fact.FactId).Concat(handlerResolutionGaps.Select(fact => fact.FactId)).Concat(supportedLegacyPath?.SupportingFactIds ?? []).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                    supportedLegacyPath?.SupportingEdgeIds.OrderBy(value => value, StringComparer.Ordinal).ToArray() ?? [],
                    support.Select(fact => fact.RuleId).Concat(handlerResolutionGaps.Select(fact => fact.RuleId)).Concat(supportedLegacyPath?.Edges.Select(edge => edge.RuleId) ?? []).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                    support.Select(fact => fact.EvidenceTier).Concat(handlerResolutionGaps.Select(fact => fact.EvidenceTier)).Concat(supportedLegacyPath?.Edges.Select(edge => edge.EvidenceTier) ?? []).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                    support.Concat(handlerResolutionGaps).Select(fact => fact.Properties.GetValueOrDefault("coverageLabel") ?? UnknownCoverage).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                    inputLimited && supportedLegacyPath is not null
                        ? ["A fully evidenced positive downstream path was retained under partial input; incomplete input prevents completeness or absence conclusions."]
                        : inputLimited
                        ? ["Input admission was truncated; no downstream path or absence conclusion was derived from the incomplete input."]
                        : terminalKind is null && handler is not null
                        ? ["No backend or terminal evidence was composed for this handler in the bounded static snapshot; this is not proof of absence."]
                        : ["The chain is static evidence and does not prove runtime event firing or terminal execution."],
                    traversalObservation)
                {
                    HandlerSymbol = handler?.Properties.GetValueOrDefault("handlerSymbol"),
                    HandlerResolution = handler is not null ? "resolved-static-handler" : HandlerResolution(handlerResolutionGaps),
                    CallEvidence = callEvidence,
                    CallEvidenceTotalCount = Math.Max(handlerOwnedCallEvidenceCount, handlerCallFacts.Length),
                    CallEvidenceTruncated = Math.Max(handlerOwnedCallEvidenceCount, handlerCallFacts.Length) > callEvidence.Length,
                    NextEvidenceKind = nextEvidence.Kind,
                    UnresolvedCallTargets = nextEvidence.Targets,
                    NextEvidenceInputs = nextEvidence.Inputs
                };
                chains.Add(chain);
                if (terminalKind is not null)
                {
                    var terminalNode = supportedLegacyPath?.Nodes.LastOrDefault();
                    var terminalEvidenceId = terminalNode?.CombinedFactId
                        ?? (terminalNode is null ? flowFact?.FactId : terminalNode.NodeId);
                    if (terminalEvidenceId is null)
                    {
                        AddGeneratedGap(gaps, options.MaxGaps, snapshot, "DownstreamBoundaryIdentityUnavailable", "event-chain", chain.ChainId, chain.SupportingFactIds);
                    }
                    else if (boundaries.Count >= options.MaxBoundaries)
                    {
                        truncated = true;
                        omittedBoundarySupport.UnionWith(chain.SupportingFactIds);
                    }
                    else
                    {
                        var category = BoundaryCategory(terminalKind, terminalNode);
                        var projectedTargetHash = terminalNode?.SourceKind == "projection"
                            ? EmptyToNull(terminalNode.ShapeHash)
                            : null;
                        var boundaryTargetIdentity = projectedTargetHash
                            ?? terminalNode?.NodeId
                            ?? EmptyToNull(flowFact?.Properties.GetValueOrDefault("terminalSurfaceNameHash"))
                            ?? EmptyToNull(flowFact?.TargetSymbol)
                            ?? terminalEvidenceId;
                        var boundarySupportFacts = flowFact is null
                            ? []
                            : SplitIds(flowFact.Properties.GetValueOrDefault("supportingFactIds"))
                                .Where(factsById.ContainsKey)
                                .Select(id => factsById[id])
                                .DistinctBy(fact => fact.FactId)
                                .OrderBy(fact => fact.FactId, StringComparer.Ordinal)
                                .ToArray();
                        var boundaryEvidence = chain.Evidence
                            .Concat(boundarySupportFacts.Select(fact => Evidence(fact, gaps, options.MaxGaps, snapshot)))
                            .DistinctBy(evidence => evidence.FactId)
                            .OrderBy(evidence => evidence.FactId, StringComparer.Ordinal)
                            .ToArray();
                        var boundarySupportingFactIds = chain.SupportingFactIds.Concat(boundarySupportFacts.Select(fact => fact.FactId))
                            .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                        var boundaryRuleIds = chain.RuleIds.Concat(chain.PathEvidence.Select(evidence => evidence.RuleId)).Concat(boundarySupportFacts.Select(fact => fact.RuleId))
                            .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                        var boundaryEvidenceTiers = chain.EvidenceTiers.Concat(chain.PathEvidence.Select(evidence => evidence.EvidenceTier)).Concat(boundarySupportFacts.Select(fact => fact.EvidenceTier))
                            .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                        var boundaryCoverageLabels = chain.CoverageLabels.Concat(chain.PathEvidence.Select(evidence => evidence.CoverageLabel)).Concat(boundarySupportFacts.Select(fact => fact.Properties.GetValueOrDefault("coverageLabel") ?? UnknownCoverage))
                            .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
                        var boundary = new WebFormsModernizationDownstreamBoundary(
                            HashId("boundary", [chain.ChainId, terminalKind, terminalEvidenceId]),
                            chain.ChainId,
                            chain.SurfaceId,
                            chain.HandlerId,
                            category,
                            terminalKind,
                            HashId("boundary-target", [boundaryTargetIdentity]),
                            terminalEvidenceId,
                            chain.Classification,
                            chain.LegacyPathId,
                            boundaryEvidence,
                            chain.PathEvidence,
                            boundarySupportingFactIds,
                            chain.SupportingEdgeIds,
                            boundaryRuleIds,
                            boundaryEvidenceTiers,
                            boundaryCoverageLabels,
                            ["The boundary is a possible static downstream path; it does not prove runtime reachability, execution, successful interaction, configuration resolution, transaction outcome, or production use."])
                        {
                            TerminalEvidenceIsFact = terminalNode?.CombinedFactId is not null || terminalNode is null && flowFact is not null
                        };
                        boundaries.Add(boundary);
                        if (category == "configuration" && IsNeedsReviewClassification(chain.Classification))
                            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "ConfigurationBoundaryNeedsReview", "downstream-boundary", boundary.BoundaryId, boundary.SupportingFactIds);
                    }
                }
            }
        }
        if (omittedChainSupport.Count > 0)
        {
            truncated = true;
            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "WebFormsModernizationEventChainLimitReached", "packet", null, omittedChainSupport);
        }
        if (omittedBoundarySupport.Count > 0)
            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "WebFormsModernizationBoundaryLimitReached", "packet", null, omittedBoundarySupport);

        var retainedPathIds = chains.Select(chain => chain.LegacyPathId).Where(id => id is not null).Cast<string>().ToHashSet(StringComparer.Ordinal);
        var surfaceIdByChainId = chains
            .Where(chain => !string.IsNullOrWhiteSpace(chain.SurfaceId))
            .ToDictionary(chain => chain.ChainId, chain => chain.SurfaceId, StringComparer.Ordinal);
        var chainIdsByGraphFactId = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var chainIdsByReachedNodeId = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        void RecordChainFact(string factId, string chainId)
        {
            if (string.IsNullOrWhiteSpace(factId)) return;
            foreach (var candidateId in new[] { factId, GraphFactId(snapshot, factId) })
            {
                if (!chainIdsByGraphFactId.TryGetValue(candidateId, out var set))
                {
                    set = new SortedSet<string>(StringComparer.Ordinal);
                    chainIdsByGraphFactId[candidateId] = set;
                }
                set.Add(chainId);
            }
        }
        foreach (var chain in chains)
        {
            foreach (var factId in chain.SupportingFactIds.Concat(chain.CallEvidence.Select(c => c.CallEvidenceId)))
            {
                RecordChainFact(factId, chain.ChainId);
            }
            if (chain.HandlerFactId is not null
                && traversalByStartingFactId?.TryGetValue(GraphFactId(snapshot, chain.HandlerFactId), out var rawObservation) == true)
            {
                foreach (var reachedNodeId in rawObservation.ReachedNodeIds)
                {
                    if (!chainIdsByReachedNodeId.TryGetValue(reachedNodeId, out var set))
                    {
                        set = new SortedSet<string>(StringComparer.Ordinal);
                        chainIdsByReachedNodeId[reachedNodeId] = set;
                    }
                    set.Add(chain.ChainId);
                }
            }
        }
        foreach (var pathGap in legacyFlow.Gaps)
        {
            var matchedChainIds = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var factId in pathGap.EffectiveSupportingFactIds)
            {
                if (chainIdsByGraphFactId.TryGetValue(factId, out var factChains))
                {
                    matchedChainIds.UnionWith(factChains);
                }
            }
            if (pathGap.NodeId is not null && chainIdsByReachedNodeId.TryGetValue(pathGap.NodeId, out var nodeChains))
            {
                matchedChainIds.UnionWith(nodeChains);
            }
            var includePathGap = pathGap.RuleId?.StartsWith("legacy.webforms.", StringComparison.Ordinal) == true
                || pathGap.GapKind == "GraphInputLimitReached"
                || pathGap.GapKind.Contains("Truncat", StringComparison.OrdinalIgnoreCase)
                || matchedChainIds.Count > 0
                || (pathGap.NodeId is not null && retainedPathIds.Contains(pathGap.NodeId));
            if (!includePathGap) continue;
            var matchedSurfaceIds = matchedChainIds
                .Where(surfaceIdByChainId.ContainsKey)
                .Select(id => surfaceIdByChainId[id])
                .ToHashSet(StringComparer.Ordinal);
            AddPathGap(gaps, options.MaxGaps, snapshot, pathGap, ref truncated, matchedChainIds, matchedSurfaceIds);
        }

        var candidates = BuildCandidates(surfaces, compositionFacts, factsById, options.MaxCandidates, ref truncated, gaps, options.MaxGaps, snapshot);
        var identityFacts = facts.Where(fact => fact.FactType == FactTypes.AspNetIdentityStateDeclared)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        var retainedIdentityFacts = identityFacts.Take(options.MaxIdentityState).ToArray();
        if (retainedIdentityFacts.Length < identityFacts.Length)
        {
            truncated = true;
            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "WebFormsModernizationIdentityStateLimitReached", "packet", null,
                identityFacts.Skip(retainedIdentityFacts.Length).Select(fact => fact.FactId));
        }
        var surfaceByIdentity = surfaces.ToDictionary(surface => surface.SurfaceId, StringComparer.Ordinal);
        var controlSurface = surfaces.SelectMany(surface => surface.ControlIds.Select(controlId => (controlId, surface.SurfaceId)))
            .GroupBy(item => item.controlId, StringComparer.Ordinal)
            .Where(group => group.Select(item => item.SurfaceId).Distinct(StringComparer.Ordinal).Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => group.Select(item => item.SurfaceId).Distinct(StringComparer.Ordinal).Single(),
                StringComparer.Ordinal);
        var identityState = retainedIdentityFacts.Select(fact =>
        {
            var surfaceId = fact.SourceSymbol is not null && surfaceByIdentity.ContainsKey(fact.SourceSymbol)
                ? fact.SourceSymbol
                : fact.TargetSymbol is null ? null : controlSurface.GetValueOrDefault(fact.TargetSymbol);
            var identityStateId = HashId("identity-state", [fact.FactId]);
            var identityKind = IdentityKind(fact.Properties.GetValueOrDefault("identityKind"), out var supportedKind);
            var classification = IdentityClassification(fact.Properties.GetValueOrDefault("declarationStatus"), out var supportedClassification);
            var safeMetadata = IdentitySafeMetadata(fact, out var supportedMetadata);
            if (!supportedKind || !supportedClassification || !supportedMetadata)
                AddGeneratedGap(gaps, options.MaxGaps, snapshot, "UnsupportedIdentityStatePropertyShape", "identity-state", identityStateId, [fact.FactId]);
            var evidence = Evidence(fact, gaps, options.MaxGaps, snapshot);
            return new WebFormsModernizationIdentityState(
                identityStateId,
                identityKind,
                classification,
                surfaceId,
                safeMetadata,
                evidence,
                SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds")).Append(fact.FactId)
                    .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                evidence.Limitations.Append("Identity/state packet composition does not prove effective runtime policy, identity, authorization, session behavior, security quality, vulnerability, compliance, or migration success.")
                    .Distinct(StringComparer.Ordinal).ToArray());
        }).OrderBy(item => item.IdentityStateId, StringComparer.Ordinal).ToArray();
        foreach (var identityGap in facts.Where(fact => fact.FactType == FactTypes.AnalysisGap && fact.RuleId == RuleIds.LegacyAspNetIdentityState))
            AddFactGap(gaps, options.MaxGaps, snapshot, identityGap);
        var batchFacts = facts.Where(fact => fact.FactType == FactTypes.LegacyBatchDataMovementDeclared)
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
        var retainedBatchFacts = batchFacts.Take(options.MaxBatchDataMovement).ToArray();
        if (retainedBatchFacts.Length < batchFacts.Length)
        {
            truncated = true;
            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "WebFormsModernizationBatchDataMovementLimitReached", "packet", null,
                batchFacts.Skip(retainedBatchFacts.Length).Select(fact => fact.FactId));
        }
        var batchDataMovement = retainedBatchFacts.Select(fact =>
        {
            var batchId = HashId("batch-data-movement", [fact.FactId]);
            var surfaceKind = BatchValue(fact.Properties.GetValueOrDefault("surfaceKind"), BatchSurfaceKinds, out var supportedSurface);
            var mechanism = BatchValue(fact.Properties.GetValueOrDefault("mechanism"), BatchMechanisms, out var supportedMechanism);
            var operationKind = BatchValue(fact.Properties.GetValueOrDefault("operationKind"), BatchOperationKinds, out var supportedOperation);
            var ownerStatus = BatchValue(fact.Properties.GetValueOrDefault("ownerStatus"), BatchOwnerStatuses, out var supportedOwner);
            var projectResolution = BatchValue(fact.Properties.GetValueOrDefault("projectResolution"), BatchProjectResolutions, out var supportedProject);
            var safeMetadata = BatchSafeMetadata(fact, out var supportedMetadata);
            if (!supportedSurface || !supportedMechanism || !supportedOperation || !supportedOwner || !supportedProject || !supportedMetadata)
                AddGeneratedGap(gaps, options.MaxGaps, snapshot, "UnsupportedBatchDataMovementPropertyShape", "batch-data-movement", batchId, [fact.FactId]);
            var evidence = Evidence(fact, gaps, options.MaxGaps, snapshot);
            return new WebFormsModernizationBatchDataMovement(
                batchId,
                surfaceKind,
                mechanism,
                operationKind,
                ownerStatus,
                projectResolution,
                fact.ProjectPath is null ? null : ProjectId(fact.ProjectPath),
                safeMetadata,
                evidence,
                SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds")).Append(fact.FactId)
                    .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                evidence.Limitations.Append("Batch/data-movement packet rows do not prove scheduling, execution, successful or complete movement, retries, idempotency, checkpoint effectiveness, transaction outcome, monitoring, target state, or production use.")
                    .Distinct(StringComparer.Ordinal).ToArray());
        }).OrderBy(item => item.BatchDataMovementId, StringComparer.Ordinal).ToArray();
        foreach (var batchGap in facts.Where(fact => fact.FactType == FactTypes.AnalysisGap && fact.RuleId == RuleIds.LegacyWebFormsBatchDataMovement))
            AddFactGap(gaps, options.MaxGaps, snapshot, batchGap);
        var retainedSurfaceIds = surfaces.Select(surface => surface.SurfaceId).ToHashSet(StringComparer.Ordinal);
        var clientBehavior = facts
            .Where(fact => fact.FactType is FactTypes.WebFormsClientEventBindingCandidate
                or FactTypes.WebFormsClientUiMutationCandidate
                or FactTypes.WebFormsClientValidationConstraintCandidate
                or FactTypes.WebFormsClientHttpRequestCandidate)
            .Where(fact => retainedSurfaceIds.Contains(fact.Properties.GetValueOrDefault("surfaceIdentity") ?? fact.SourceSymbol ?? ""))
            .Select(fact => new WebFormsModernizationClientBehavior(
                HashId("client-behavior", [fact.FactId]),
                SafeKind(fact.Properties.GetValueOrDefault("behaviorKind"), "unknown"),
                fact.Properties.GetValueOrDefault("surfaceIdentity") ?? fact.SourceSymbol!,
                SafeKind(fact.Properties.GetValueOrDefault("selectorKind"), "not-applicable"),
                SafeIdentity(fact.Properties.GetValueOrDefault("selectorTarget")),
                SafeKind(fact.Properties.GetValueOrDefault("targetResolution"), "not-applicable"),
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["clientEventName"] = SafeKind(fact.Properties.GetValueOrDefault("clientEventName"), "not-applicable"),
                    ["constraintKind"] = SafeKind(fact.Properties.GetValueOrDefault("constraintKind"), "not-applicable"),
                    ["constraintValue"] = SafeKind(fact.Properties.GetValueOrDefault("constraintValue"), "not-applicable"),
                    ["controlId"] = SafeKind(fact.Properties.GetValueOrDefault("controlId"), "unresolved"),
                    ["generatedClientIdDependency"] = SafeKind(fact.Properties.GetValueOrDefault("generatedClientIdDependency"), "false"),
                    ["staticTargetCount"] = SafeKind(fact.Properties.GetValueOrDefault("staticTargetCount"), "not-applicable"),
                    ["mutationKinds"] = SafeKind(fact.Properties.GetValueOrDefault("mutationKinds"), "not-applicable"),
                    ["serverEventName"] = SafeKind(fact.Properties.GetValueOrDefault("serverEventName"), "not-applicable"),
                    ["serverHandlerName"] = SafeKind(fact.Properties.GetValueOrDefault("serverHandlerName"), "not-applicable"),
                    ["httpMethod"] = SafeKind(fact.Properties.GetValueOrDefault("httpMethod"), "not-applicable"),
                    ["endpointKind"] = SafeKind(fact.Properties.GetValueOrDefault("endpointKind"), "not-applicable"),
                    ["endpointName"] = SafeKind(fact.Properties.GetValueOrDefault("endpointName"), "not-applicable"),
                    ["endpointDeclarationFile"] = SafeKind(fact.Properties.GetValueOrDefault("endpointDeclarationFile"), "not-applicable"),
                    ["callbackKinds"] = SafeKind(fact.Properties.GetValueOrDefault("callbackKinds"), "not-applicable"),
                    ["requestVerificationTokenCandidate"] = SafeKind(fact.Properties.GetValueOrDefault("requestVerificationTokenCandidate"), "false"),
                    ["contentTypeKind"] = SafeKind(fact.Properties.GetValueOrDefault("contentTypeKind"), "not-applicable"),
                    ["dataType"] = SafeKind(fact.Properties.GetValueOrDefault("dataType"), "not-applicable"),
                    ["selectorResolution"] = SafeKind(fact.Properties.GetValueOrDefault("selectorResolution"), "not-applicable")
                },
                Evidence(fact, gaps, options.MaxGaps, snapshot),
                SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds")),
                Limitations(fact)))
            .OrderBy(item => item.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(item => item.Evidence.StartLine)
            .ThenBy(item => item.BehaviorKind, StringComparer.Ordinal)
            .ThenBy(item => item.ClientBehaviorId, StringComparer.Ordinal)
            .ToArray();
        if (clientBehavior.Length > MaxBehaviorRowsPerInventory)
        {
            // Consumers reject collections above their row bound; keep a deterministic
            // prefix and label the omission instead of producing an unreadable packet.
            truncated = true;
            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "WebFormsModernizationClientBehaviorLimitReached", "packet", null,
                clientBehavior.Skip(MaxBehaviorRowsPerInventory).Select(item => item.Evidence.FactId).Take(256));
            clientBehavior = clientBehavior.Take(MaxBehaviorRowsPerInventory).ToArray();
        }
        var serverBehavior = facts
            .Where(fact => fact.FactType is FactTypes.WebFormsServerNavigationCandidate
                or FactTypes.WebFormsRequestLifecycleCandidate
                or FactTypes.WebFormsServerControlStateMutationCandidate
                or FactTypes.WebFormsInlineServerExpressionReferenceCandidate)
            .Where(fact => retainedSurfaceIds.Contains(fact.Properties.GetValueOrDefault("surfaceIdentity") ?? fact.SourceSymbol ?? ""))
            .Select(fact => new WebFormsModernizationServerBehavior(
                HashId("server-behavior", [fact.FactId]),
                SafeKind(fact.Properties.GetValueOrDefault("behaviorKind"), "unknown"),
                fact.Properties.GetValueOrDefault("surfaceIdentity") ?? fact.SourceSymbol!,
                SafeKind(fact.Properties.GetValueOrDefault("targetResolution"), "not-applicable"),
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["branchContext"] = SafeKind(fact.Properties.GetValueOrDefault("branchContext"), "unconditional"),
                    ["conditionHash"] = SafeKind(fact.Properties.GetValueOrDefault("conditionHash"), "not-applicable"),
                    ["controlId"] = SafeKind(fact.Properties.GetValueOrDefault("controlId"), "not-applicable"),
                    ["declarationFile"] = SafeKind(fact.Properties.GetValueOrDefault("declarationFile"), "not-applicable"),
                    ["declarationPathKind"] = SafeKind(fact.Properties.GetValueOrDefault("declarationPathKind"), "not-applicable"),
                    ["endResponse"] = SafeKind(fact.Properties.GetValueOrDefault("endResponse"), "not-applicable"),
                    ["handlerName"] = SafeKind(fact.Properties.GetValueOrDefault("handlerName"), "unavailable"),
                    ["lifecycleOperation"] = SafeKind(fact.Properties.GetValueOrDefault("lifecycleOperation"), "not-applicable"),
                    ["navigationKind"] = SafeKind(fact.Properties.GetValueOrDefault("navigationKind"), "not-applicable"),
                    ["expressionKind"] = SafeKind(fact.Properties.GetValueOrDefault("expressionKind"), "not-applicable"),
                    ["referencedTypeName"] = SafeKind(fact.Properties.GetValueOrDefault("referencedTypeName"), "not-applicable"),
                    ["stateMember"] = SafeKind(fact.Properties.GetValueOrDefault("stateMember"), "not-applicable"),
                    ["targetValueHash"] = SafeKind(fact.Properties.GetValueOrDefault("targetValueHash"), "not-applicable"),
                    ["targetValueLength"] = SafeKind(fact.Properties.GetValueOrDefault("targetValueLength"), "not-applicable")
                },
                Evidence(fact, gaps, options.MaxGaps, snapshot),
                SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds")),
                Limitations(fact)))
            .OrderBy(item => item.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(item => item.Evidence.StartLine)
            .ThenBy(item => item.BehaviorKind, StringComparer.Ordinal)
            .ThenBy(item => item.ServerBehaviorId, StringComparer.Ordinal)
            .ToArray();
        if (serverBehavior.Length > MaxBehaviorRowsPerInventory)
        {
            truncated = true;
            AddGeneratedGap(gaps, options.MaxGaps, snapshot, "WebFormsModernizationServerBehaviorLimitReached", "packet", null,
                serverBehavior.Skip(MaxBehaviorRowsPerInventory).Select(item => item.Evidence.FactId).Take(256));
            serverBehavior = serverBehavior.Take(MaxBehaviorRowsPerInventory).ToArray();
        }
        if (gaps.Any(gap => gap.Classification == "WebFormsModernizationGapLimitReached")) truncated = true;
        if (inputLimited)
        {
            // Reserve one explicit admission gap even when --max-gaps is one.
            var limitGap = CreateGeneratedGap(snapshot, "WebFormsModernizationInputLimitReached", "input", inputLimit, []);
            if (gaps.Count >= options.MaxGaps) gaps[^1] = limitGap; else gaps.Add(limitGap);
        }
        var uniqueGaps = gaps.GroupBy(gap => gap.GapId, StringComparer.Ordinal).Select(group => group.First()).OrderBy(gap => gap.GapId, StringComparer.Ordinal).ToArray();
        var hasReducedInput = facts.Any(fact => fact.EvidenceTier == EvidenceTiers.Tier4Unknown
            || IsReducedCoverageLabel(fact.Properties.GetValueOrDefault("coverageLabel")));
        var coverage = snapshot.BuildStatus == "Succeeded" && !sourceAnalysisReduced && !truncated && uniqueGaps.Length == 0 && !hasReducedInput
            ? "bounded-static-webforms-modernization"
            : "reduced-static-webforms-modernization";
        var truncationReasons = PacketTruncationReasons(inputLimit, legacyFlow, uniqueGaps, truncated);
        var coverageReductionReasons = PacketCoverageReductionReasons(snapshot, sourceAnalysisReduced, hasReducedInput, uniqueGaps, truncated);
        var sources = snapshot.Sources.Count > 0
            ? snapshot.Sources
            : [new WebFormsModernizationSource(
                HashId("source", [snapshot.Repository, snapshot.ScanId, snapshot.CommitSha]),
                HashId("repository", [snapshot.Repository]),
                snapshot.ScanId,
                snapshot.CommitSha,
                snapshot.AnalysisLevel,
                snapshot.BuildStatus)];
        var packetIdentity = new List<string>
        {
            SchemaVersion,
            snapshot.ScanId,
            snapshot.CommitSha,
            coverage,
            $"truncated:{truncated.ToString().ToLowerInvariant()}"
        };
        packetIdentity.AddRange(sources.OrderBy(source => source.SourceId, StringComparer.Ordinal)
            .Select(source => $"source:{source.SourceId}:{source.CommitSha}"));
        packetIdentity.AddRange(truncationReasons.Select(reason => $"truncation-reason:{reason}"));
        packetIdentity.AddRange(coverageReductionReasons.Select(reason => $"coverage-reduction-reason:{reason}"));
        packetIdentity.AddRange(projects.Select(project => $"project:{project.ProjectId}:{project.SurfaceCount}"));
        packetIdentity.AddRange(surfaces.Select(surface => $"surface:{surface.SurfaceId}"));
        packetIdentity.AddRange(chains.OrderBy(chain => chain.ChainId, StringComparer.Ordinal).Select(chain => $"chain:{chain.ChainId}"));
        packetIdentity.AddRange(boundaries.OrderBy(boundary => boundary.BoundaryId, StringComparer.Ordinal).Select(boundary => $"boundary:{boundary.BoundaryId}"));
        packetIdentity.AddRange(identityState.Select(state => $"identity:{state.IdentityStateId}"));
        packetIdentity.AddRange(batchDataMovement.Select(item => $"batch:{item.BatchDataMovementId}"));
        packetIdentity.AddRange(candidates.Select(candidate => $"candidate:{candidate.CandidateId}"));
        packetIdentity.AddRange(clientBehavior.Select(item => $"client-behavior:{item.ClientBehaviorId}"));
        packetIdentity.AddRange(serverBehavior.Select(item => $"server-behavior:{item.ServerBehaviorId}"));
        packetIdentity.AddRange(uniqueGaps.Select(gap => $"gap:{gap.GapId}"));
        packetIdentity.AddRange(surfaceSelection?.Items
            .OrderBy(item => item.RequestId, StringComparer.Ordinal)
            .ThenBy(item => item.Alias, StringComparer.Ordinal)
            .Select(item => $"selection:{item.Alias}:{item.RequestId}:{item.Status}:{string.Join(',', item.SurfaceIds.OrderBy(id => id, StringComparer.Ordinal))}")
            ?? []);
        var packetId = HashId("packet", packetIdentity);
        return new(
            SchemaVersion,
            packetId,
            PacketRuleId,
            ClaimLevel,
            coverage,
            sources,
            new(projects.Length, surfaces.Length, chains.Count, boundaries.Count, identityState.Length, batchDataMovement.Length, candidates.Count, uniqueGaps.Length, truncated)
            {
                TraversalWorkUnits = legacyFlow.Summary.TraversalWorkUnits,
                ClientBehaviorCount = clientBehavior.Length,
                ServerBehaviorCount = serverBehavior.Length,
                TruncationReasons = truncationReasons,
                CoverageReductionReasons = coverageReductionReasons
            },
            projects,
            surfaces,
            chains.OrderBy(chain => chain.ChainId, StringComparer.Ordinal).ToArray(),
            boundaries.OrderBy(boundary => boundary.BoundaryId, StringComparer.Ordinal).ToArray(),
            identityState,
            batchDataMovement,
            candidates,
            uniqueGaps,
            Questions,
            PacketLimitations,
            surfaceSelection)
        {
            ClientBehaviorInventory = clientBehavior,
            ServerBehaviorInventory = serverBehavior
        };
    }

    private static IReadOnlyList<WebFormsModernizationSliceCandidate> BuildCandidates(
        IReadOnlyList<WebFormsModernizationSurface> surfaces,
        IReadOnlyList<CodeFact> compositionFacts,
        IReadOnlyDictionary<string, CodeFact> factsById,
        int maxCandidates,
        ref bool truncated,
        List<WebFormsModernizationGap> gaps,
        int maxGaps,
        Snapshot snapshot)
    {
        var surfaceSet = surfaces.Select(surface => surface.SurfaceId).ToHashSet(StringComparer.Ordinal);
        var containingSurfaceByControl = surfaces
            .SelectMany(surface => surface.ControlIds.Select(controlId => (controlId, surface.SurfaceId)))
            .GroupBy(item => item.controlId, StringComparer.Ordinal)
            .Where(group => group.Select(item => item.SurfaceId).Distinct(StringComparer.Ordinal).Count() == 1)
            .ToDictionary(
                group => group.Key,
                group => group.Select(item => item.SurfaceId).Distinct(StringComparer.Ordinal).Single(),
                StringComparer.Ordinal);
        var adjacency = surfaces.ToDictionary(surface => surface.SurfaceId, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var fact in compositionFacts)
        {
            var source = SafeIdentity(fact.SourceSymbol);
            var target = SafeIdentity(fact.TargetSymbol);
            if (source is not null && !surfaceSet.Contains(source))
                source = containingSurfaceByControl.GetValueOrDefault(source);
            if (source is null || target is null || !surfaceSet.Contains(source) || !surfaceSet.Contains(target)) continue;
            adjacency[source].Add(target);
            adjacency[target].Add(source);
        }
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<WebFormsModernizationSliceCandidate>();
        foreach (var root in surfaces.Select(surface => surface.SurfaceId).OrderBy(value => value, StringComparer.Ordinal))
        {
            if (!visited.Add(root)) continue;
            var queue = new Queue<string>();
            var component = new SortedSet<string>(StringComparer.Ordinal) { root };
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                foreach (var next in adjacency[queue.Dequeue()])
                    if (visited.Add(next)) { component.Add(next); queue.Enqueue(next); }
            }
            if (result.Count >= maxCandidates)
            {
                truncated = true;
                var omittedSupport = surfaces.First(surface => surface.SurfaceId == root).SupportingFactIds;
                AddGeneratedGap(gaps, maxGaps, snapshot, "WebFormsModernizationCandidateLimitReached", "packet", null, omittedSupport);
                break;
            }
            var support = surfaces.Where(surface => component.Contains(surface.SurfaceId)).SelectMany(surface => surface.SupportingFactIds)
                .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var evidence = support.Where(factsById.ContainsKey).Select(id => factsById[id]).OrderBy(fact => fact.FactId, StringComparer.Ordinal)
                .Select(fact => Evidence(fact, gaps, maxGaps, snapshot)).ToArray();
            result.Add(new(
                HashId("candidate", component),
                "structural-candidate",
                PacketRuleId,
                WeakestTier(evidence.Select(item => item.EvidenceTier)),
                null,
                true,
                component.ToArray(),
                evidence,
                support,
                evidence.Select(item => item.CoverageLabel).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
                ["This grouping reflects only deterministic static surface composition; an owner must name and validate any capability boundary."]));
        }
        return result.OrderBy(candidate => candidate.CandidateId, StringComparer.Ordinal).ToArray();
    }

    private static WebFormsModernizationEvidence Evidence(CodeFact fact, List<WebFormsModernizationGap> gaps, int maxGaps, Snapshot snapshot)
    {
        var coverage = fact.Properties.GetValueOrDefault("coverageLabel");
        if (string.IsNullOrWhiteSpace(coverage))
        {
            coverage = UnknownCoverage;
            AddGeneratedGap(gaps, maxGaps, snapshot, "EvidenceCoverageLabelUnavailable", "fact", fact.FactId, [fact.FactId]);
        }
        var filePath = SafeFilePath(fact.Evidence.FilePath);
        if (filePath == "path-unavailable")
            AddGeneratedGap(gaps, maxGaps, snapshot, "EvidenceFilePathUnavailable", "fact", fact.FactId, [fact.FactId]);
        return new(
            fact.FactId,
            fact.RuleId,
            fact.EvidenceTier,
            coverage,
            fact.CommitSha,
            filePath,
            fact.Evidence.StartLine,
            fact.Evidence.EndLine,
            fact.Evidence.ExtractorId,
            fact.Evidence.ExtractorVersion,
            SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds")),
            SplitIds(fact.Properties.GetValueOrDefault("supportingEdgeIds")),
            Limitations(fact))
        {
            ScanId = fact.ScanId
        };
    }

    internal static IReadOnlyList<WebFormsModernizationPathEvidence> PathEvidence(
        CombinedPath? path,
        Snapshot snapshot,
        List<WebFormsModernizationGap> gaps,
        int maxGaps)
    {
        if (path is null) return [];
        var items = new List<WebFormsModernizationPathEvidence>();
        var pathSupport = path.SupportingFactIds.Concat(path.SupportingEdgeIds).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).Take(256).ToArray();
        AddGeneratedGap(gaps, maxGaps, snapshot, "LegacyPathEvidenceCoverageUnavailable", "legacy-path", path.PathId, pathSupport);
        foreach (var node in path.Nodes.Where(node => node.RuleId is not null && node.EvidenceTier is not null))
        {
            var safePath = node.FilePath is null ? null : SafeFilePath(node.FilePath);
            if (safePath is null or "path-unavailable" || node.StartLine is null or <= 0 || node.EndLine is null || node.EndLine < node.StartLine
                || string.IsNullOrWhiteSpace(node.ScanId) || string.IsNullOrWhiteSpace(node.CommitSha))
            {
                AddGeneratedGap(gaps, maxGaps, snapshot, "LegacyPathEvidenceProvenanceUnavailable", "path-node", node.NodeId, node.CombinedFactId is null ? [] : [node.CombinedFactId]);
                continue;
            }
            items.Add(new WebFormsModernizationPathEvidence(
                node.CombinedFactId ?? node.NodeId,
                "path-node",
                node.RuleId!,
                node.EvidenceTier!,
                UnknownCoverage,
                node.CommitSha,
                safePath,
                node.StartLine,
                node.EndLine,
                "CombinedDependencyPathReporter",
                LegacyFlowReportConstants.SchemaVersion,
                node.CombinedFactId is null ? [] : [node.CombinedFactId],
                node.Limitations ?? ["Static legacy-flow node evidence does not prove runtime reachability or execution."])
            {
                ScanId = node.ScanId ?? string.Empty
            });
        }
        foreach (var edge in path.Edges)
        {
            var safePath = edge.FilePath is null ? null : SafeFilePath(edge.FilePath);
            if (safePath is null or "path-unavailable" || edge.StartLine is null or <= 0 || edge.EndLine is null || edge.EndLine < edge.StartLine)
            {
                AddGeneratedGap(gaps, maxGaps, snapshot, "LegacyPathEvidenceProvenanceUnavailable", "path-edge", edge.EdgeId, edge.SupportingFactIds);
                continue;
            }
            // Scan and commit provenance must come from the same node: in combined
            // indexes an edge can belong to a different source than the packet's primary.
            var edgeNode = path.Nodes.FirstOrDefault(node => node.NodeId == edge.FromNodeId && node.ScanId is not null)
                ?? path.Nodes.FirstOrDefault(node => node.NodeId == edge.ToNodeId && node.ScanId is not null);
            var edgeScanId = edgeNode?.ScanId ?? string.Empty;
            if (string.IsNullOrWhiteSpace(edgeScanId) || string.IsNullOrWhiteSpace(edgeNode?.CommitSha))
            {
                AddGeneratedGap(gaps, maxGaps, snapshot, "LegacyPathEvidenceProvenanceUnavailable", "path-edge", edge.EdgeId, edge.SupportingFactIds);
                continue;
            }
            items.Add(new WebFormsModernizationPathEvidence(
            edge.EdgeId,
            "path-edge",
            edge.RuleId,
            edge.EvidenceTier,
            UnknownCoverage,
            edgeNode.CommitSha,
            safePath,
            edge.StartLine,
            edge.EndLine,
            "CombinedDependencyPathReporter",
            LegacyFlowReportConstants.SchemaVersion,
            edge.SupportingFactIds.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            ["Static legacy-flow edge evidence does not prove runtime reachability or execution."])
            {
                ScanId = edgeScanId
            });
        }
        return items.OrderBy(item => item.EvidenceId, StringComparer.Ordinal).ToArray();
    }

    private static void AddFactGap(List<WebFormsModernizationGap> gaps, int maxGaps, Snapshot snapshot, CodeFact fact)
    {
        if (gaps.Count >= maxGaps)
        {
            AddGeneratedGap(gaps, maxGaps, snapshot, "WebFormsModernizationGapLimitReached", "packet", null, [fact.FactId]);
            return;
        }
        var evidence = Evidence(fact, gaps, maxGaps, snapshot);
        if (gaps.Count >= maxGaps)
        {
            AddGeneratedGap(gaps, maxGaps, snapshot, "WebFormsModernizationGapLimitReached", "packet", null, [fact.FactId]);
            return;
        }
        gaps.Add(new(
            HashId("gap", [fact.FactId]),
            SafeKind(fact.Properties.GetValueOrDefault("gapKind"), "AnalysisGap"),
            "fact",
            SafeIdentity(fact.TargetSymbol),
            fact.RuleId,
            fact.EvidenceTier,
            evidence.CoverageLabel,
            fact.CommitSha,
            evidence.FilePath,
            evidence.StartLine,
            evidence.EndLine,
            evidence.ExtractorId,
            evidence.ExtractorVersion,
            SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds")).Append(fact.FactId)
                .Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            evidence.Limitations)
        {
            SafeMetadata = new SortedDictionary<string, string>(new[] { "controlPrefix", "controlType", "registrationAssembly", "registrationNamespace", "registrationState" }
                .Where(fact.Properties.ContainsKey)
                .ToDictionary(key => key, key => SafeIdentity(fact.Properties[key]) ?? "unavailable", StringComparer.Ordinal), StringComparer.Ordinal)
        });
    }

    internal const int MaxGapAssociationIds = 4_096;

    private static void AddPathGap(
        List<WebFormsModernizationGap> gaps,
        int maxGaps,
        Snapshot snapshot,
        CombinedPathGap gap,
        ref bool packetTruncated,
        IReadOnlyCollection<string>? associatedChainIds = null,
        IReadOnlyCollection<string>? associatedSurfaceIds = null)
    {
        if (gaps.Count >= maxGaps)
        {
            AddGeneratedGap(gaps, maxGaps, snapshot, "WebFormsModernizationGapLimitReached", "packet", null, gap.EffectiveSupportingFactIds);
            return;
        }
        var safeMetadata = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var limitations = new List<string>
        {
            "The legacy-flow gap preserves incomplete static path coverage and does not prove absence."
        };
        if (associatedChainIds is { Count: > 0 })
        {
            var orderedChains = associatedChainIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
            safeMetadata["chainIds"] = string.Join(";", orderedChains.Take(MaxGapAssociationIds));
            if (orderedChains.Length > MaxGapAssociationIds)
            {
                safeMetadata["chainIdsTruncated"] = "true";
                safeMetadata["associatedChainCount"] = orderedChains.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                packetTruncated = true;
                limitations.Add($"Associated chain membership exceeded the {MaxGapAssociationIds}-entry metadata cap and was truncated; unlisted chains are not proven unaffected.");
            }
        }
        if (associatedSurfaceIds is { Count: > 0 })
        {
            var orderedSurfaces = associatedSurfaceIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
            safeMetadata["surfaceIds"] = string.Join(";", orderedSurfaces.Take(MaxGapAssociationIds));
            if (orderedSurfaces.Length > MaxGapAssociationIds)
            {
                safeMetadata["surfaceIdsTruncated"] = "true";
                safeMetadata["associatedSurfaceCount"] = orderedSurfaces.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                packetTruncated = true;
                limitations.Add($"Associated surface membership exceeded the {MaxGapAssociationIds}-entry metadata cap and was truncated; unlisted surfaces are not proven unaffected.");
            }
        }
        gaps.Add(new(
            HashId("gap", [gap.GapId]),
            SafeKind(gap.GapKind, "LegacyFlowGap"),
            "legacy-flow",
            SafeIdentity(gap.NodeId),
            gap.RuleId ?? PacketRuleId,
            gap.EvidenceTier ?? EvidenceTiers.Tier4Unknown,
            UnknownCoverage,
            gap.CommitSha ?? snapshot.CommitSha,
            gap.FilePath is null ? null : SafeFilePath(gap.FilePath),
            gap.StartLine,
            gap.EndLine,
            "CombinedDependencyPathReporter",
            "legacy-flow.v1",
            gap.EffectiveSupportingFactIds.OrderBy(value => value, StringComparer.Ordinal).ToArray(),
            limitations.ToArray(),
            gap.GapKind == "TruncatedByLimit" && gap.Reason is "depth" or "frontier" or "path" or "cycle" or "work"
                ? gap.Reason : null)
        {
            SafeMetadata = safeMetadata
        });
    }

    private static void AddGeneratedGap(List<WebFormsModernizationGap> gaps, int maxGaps, Snapshot snapshot, string classification, string scopeKind, string? scopeId, IEnumerable<string> support)
    {
        var supporting = support.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        var gapId = HashId("gap", [classification, scopeKind, scopeId ?? "none", .. supporting]);
        if (gaps.Any(gap => gap.GapId == gapId)) return;
        if (gaps.Select(gap => gap.GapId).Distinct(StringComparer.Ordinal).Count() >= maxGaps)
        {
            const string limitClassification = "WebFormsModernizationGapLimitReached";
            if (gaps.Any(gap => gap.Classification == limitClassification)) return;
            var limitSupport = supporting.Take(16).ToArray();
            var limitGap = CreateGeneratedGap(snapshot, limitClassification, "packet", null, limitSupport);
            gaps[^1] = limitGap;
            return;
        }
        gaps.Add(CreateGeneratedGap(snapshot, classification, scopeKind, scopeId, supporting));
    }

    private static string TerminalFreeGapClassification(WebFormsModernizationTraversalObservation? observation) =>
        observation?.StopState switch
        {
            "terminal-reachability-incomplete" => "BoundedTraversalTruncated",
            "observed-downstream-without-supported-terminal" => "DownstreamWithoutSupportedTerminal",
            _ => "NoBackendEvidence"
        };

    private static WebFormsNextEvidence NextEvidence(
        string? terminalKind,
        CodeFact? handler,
        WebFormsModernizationTraversalObservation? traversal,
        IReadOnlyList<WebFormsModernizationCallEvidence> calls)
    {
        if (terminalKind is not null)
        {
            return new("none", [], []);
        }

        var targets = calls
            .Where(call => call.Resolution != "compiler-resolved" || call.TechnologyFamily == "unresolved")
            .Select(call => call.CalleeName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .Take(32)
            .ToArray();
        if (handler is null)
        {
            return new("handler-source-or-binding", targets, ["linked-code-behind-or-inherited-handler-declaration"]);
        }
        if (traversal is not null && !traversal.TerminalReachabilityComplete)
        {
            return new(
                "traversal-bound",
                targets,
                traversal.TerminalReachabilityLimitReasons.Select(reason => $"increase-or-inspect-{reason}-bound").OrderBy(value => value, StringComparer.Ordinal).ToArray());
        }
        if (targets.Length > 0)
        {
            return new("semantic-call-resolution", targets, ["project-or-assembly-input-containing-the-listed-call-targets"]);
        }
        if (traversal?.LeafSourceAvailabilityStates.Contains("no-exact-declaration-or-body-evidence-retained", StringComparer.Ordinal) == true)
        {
            return new("declaration-source", [], ["exact-declaration-or-body-source-for-the-retained-leaf"]);
        }
        if (traversal?.LeafCallEvidenceStates.Contains("method-invocation-source-retained-without-call-fact", StringComparer.Ordinal) == true)
        {
            return new("downstream-call-edge", [], ["call-edge-evidence-for-the-retained-leaf-invocation"]);
        }
        if (traversal?.LeafSourceAvailabilityStates.Contains("exact-method-declaration-without-body-evidence", StringComparer.Ordinal) == true)
        {
            return new("method-body-evidence", [], ["inspect-retained-leaf-source-membership-body-facts-and-exact-symbol-identity"]);
        }
        if (traversal?.LeafCallEvidenceStates.Contains("call-fact-source-retained-without-graph-edge", StringComparer.Ordinal) == true)
        {
            return new("downstream-graph-edge", [], ["inspect-retained-call-target-and-exact-graph-node-identity"]);
        }
        return new("terminal-classification", [], ["supported-terminal-evidence-or-a-specific-unresolved-frontier"]);
    }

    private static WebFormsModernizationGap CreateGeneratedGap(
        Snapshot snapshot,
        string classification,
        string scopeKind,
        string? scopeId,
        IReadOnlyList<string> supporting)
    {
        var gapId = HashId("gap", [classification, scopeKind, scopeId ?? "none", .. supporting]);
        return new(
            gapId,
            classification,
            scopeKind,
            scopeId,
            PacketRuleId,
            EvidenceTiers.Tier4Unknown,
            UnknownCoverage,
            snapshot.CommitSha,
            null,
            null,
            null,
            "WebFormsModernizationPacketReporter",
            "webforms-modernization-packet/1.2.2",
            supporting,
            ["The packet failed closed because required evidence was unavailable or bounded by a deterministic limit."]);
    }

    private static async Task<Snapshot> ReadSnapshotAsync(string path, ReportInputBudget budget, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(path),
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false
        }.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using (var queryOnly = connection.CreateCommand())
            {
                queryOnly.CommandText = "pragma query_only = on; pragma temp_store=file; pragma cache_size=-8192;";
                await queryOnly.ExecuteNonQueryAsync(cancellationToken);
            }
            if (await TableExistsAsync(connection, "index_sources", cancellationToken)
                && await TableExistsAsync(connection, "combined_facts", cancellationToken))
            {
                return await ReadCombinedSnapshotAsync(connection, budget, cancellationToken);
            }
            if (!await TableExistsAsync(connection, "scan_manifest", cancellationToken)
                || !await TableExistsAsync(connection, "facts", cancellationToken)
                || await TableExistsAsync(connection, "index_sources", cancellationToken))
                throw new InvalidDataException("WebFormsModernizationIndexUnsupported");
            await using (var count = connection.CreateCommand())
            {
                count.CommandText = "select count(*) from scan_manifest;";
                if (Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken)) != 1)
                    throw new InvalidDataException("WebFormsModernizationSnapshotInvalid");
            }
            string repository;
            string scanId;
            string commit;
            string analysis;
            string build;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "select scan_id, repo, commit_sha, analysis_level, build_status from scan_manifest limit 1;";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken)) throw new InvalidDataException("WebFormsModernizationScanIdentityUnavailable");
                scanId = reader.GetString(0);
                repository = reader.GetString(1);
                commit = reader.GetString(2);
                analysis = reader.GetString(3);
                build = reader.GetString(4);
                if (!IsCommitSha(commit))
                    throw new InvalidDataException("WebFormsModernizationCommitIdentityUnavailable");
            }
            await using (var identity = connection.CreateCommand())
            {
                identity.CommandText = """
                    select count(*) from facts
                    where scan_id <> $scan or repo <> $repo or commit_sha <> $commit;
                    """;
                identity.Parameters.AddWithValue("$scan", scanId);
                identity.Parameters.AddWithValue("$repo", repository);
                identity.Parameters.AddWithValue("$commit", commit);
                if (Convert.ToInt64(await identity.ExecuteScalarAsync(cancellationToken)) != 0)
                    throw new InvalidDataException("WebFormsModernizationSourceIdentityMismatch");
            }
            var facts = new List<CodeFact>();
            string? inputLimit = null;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = $$"""
                select fact_id, scan_id, repo, commit_sha, project_path, fact_type, rule_id, evidence_tier,
                       source_symbol, target_symbol, contract_element, file_path, start_line, end_line,
                       snippet_hash, extractor_id, extractor_version, properties_json,
                       {{CombinedDependencyPathReporter.TextByteCountSql("fact_id", "scan_id", "repo", "commit_sha", "project_path", "fact_type", "rule_id", "evidence_tier", "source_symbol", "target_symbol", "contract_element", "file_path", "snippet_hash", "extractor_id", "extractor_version", "properties_json")}}
                from facts where rule_id like 'legacy.webforms.%' or rule_id = $identityRule order by fact_id;
                """;
                command.Parameters.AddWithValue("$identityRule", RuleIds.LegacyAspNetIdentityState);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    try { budget.Retain(reader.GetInt64(18)); }
                    catch (ReportInputLimitException exception) { inputLimit = "snapshot-" + exception.Limit; break; }
                    facts.Add(ReadFactRow(reader));
                }
            }
            if (inputLimit is null)
            {
                var retainedIds = facts.Select(fact => fact.FactId).ToHashSet(StringComparer.Ordinal);
                var referencedFactIds = facts
                    .Where(fact => fact.FactType == FactTypes.WebFormsEventFlowProjected)
                    .SelectMany(fact => SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds"))
                        .Concat(SplitIds(fact.Properties.GetValueOrDefault("supportingEdgeIds"))))
                    .Where(id => !retainedIds.Contains(id))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToArray();
                foreach (var batch in referencedFactIds.Chunk(400))
                {
                    await using var command = connection.CreateCommand();
                    var parameters = batch.Select((_, index) => "$fact" + index).ToArray();
                    command.CommandText = $$"""
                    select fact_id, scan_id, repo, commit_sha, project_path, fact_type, rule_id, evidence_tier,
                           source_symbol, target_symbol, contract_element, file_path, start_line, end_line,
                           snippet_hash, extractor_id, extractor_version, properties_json,
                           {{CombinedDependencyPathReporter.TextByteCountSql("fact_id", "scan_id", "repo", "commit_sha", "project_path", "fact_type", "rule_id", "evidence_tier", "source_symbol", "target_symbol", "contract_element", "file_path", "snippet_hash", "extractor_id", "extractor_version", "properties_json")}}
                    from facts where fact_id in ({{string.Join(",", parameters)}}) order by fact_id;
                    """;
                    for (var index = 0; index < batch.Length; index++)
                        command.Parameters.AddWithValue(parameters[index], batch[index]);
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        try { budget.Retain(reader.GetInt64(18)); }
                        catch (ReportInputLimitException exception) { inputLimit = "snapshot-" + exception.Limit; break; }
                        var fact = ReadFactRow(reader);
                        if (retainedIds.Add(fact.FactId)) facts.Add(fact);
                    }
                    if (inputLimit is not null) break;
                }
            }
            if (facts.Any(fact => fact.ScanId != scanId || fact.Repo != repository || fact.CommitSha != commit))
                throw new InvalidDataException("WebFormsModernizationSourceIdentityMismatch");
            return new(repository, scanId, commit, analysis, build, facts, inputLimit);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception exception) when (exception is SqliteException or JsonException or InvalidCastException or FormatException or OverflowException)
        {
            throw new InvalidDataException("WebFormsModernizationIndexUnsupported", exception);
        }
    }

    private static async Task<Snapshot> ReadCombinedSnapshotAsync(
        SqliteConnection connection,
        ReportInputBudget budget,
        CancellationToken cancellationToken)
    {
        var sourceRows = new List<(string SourceIndexId, string Label, string Repo, string ScanId, string CommitSha, string AnalysisLevel, string BuildStatus)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                select source_index_id, label, repo_name, scan_id, commit_sha, analysis_level, build_status
                from index_sources order by label collate binary, source_index_id collate binary;
                """;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var commit = reader.GetString(4);
                if (!IsCommitSha(commit))
                {
                    throw new InvalidDataException("WebFormsModernizationCommitIdentityUnavailable");
                }
                sourceRows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), commit, reader.GetString(5), reader.GetString(6)));
            }
        }
        // combine accepts a single scan too (including focused publish proofs).
        // The combined schema is not evidence that two repositories were loaded.
        if (sourceRows.Count == 0)
        {
            throw new InvalidDataException("WebFormsModernizationCombinedSourcesUnavailable");
        }

        var webSourceIds = new List<string>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                select source_index_id
                from combined_facts
                where fact_type = $fact_type
                group by source_index_id
                order by source_index_id collate binary;
                """;
            command.Parameters.AddWithValue("$fact_type", FactTypes.WebFormsPageDeclared);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) webSourceIds.Add(reader.GetString(0));
        }
        if (webSourceIds.Count != 1)
        {
            throw new InvalidDataException(webSourceIds.Count == 0
                ? "WebFormsModernizationPrimarySourceUnavailable"
                : "WebFormsModernizationPrimarySourceAmbiguous");
        }

        var primary = sourceRows.Single(source => source.SourceIndexId == webSourceIds[0]);
        var facts = new List<CodeFact>();
        var graphFactIds = new Dictionary<string, string>(StringComparer.Ordinal);
        string? inputLimit = null;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = CombinedWebFormsFactQuery("source_index_id = $source and (rule_id like 'legacy.webforms.%' or rule_id = $identity_rule)");
            command.Parameters.AddWithValue("$source", primary.SourceIndexId);
            command.Parameters.AddWithValue("$identity_rule", RuleIds.LegacyAspNetIdentityState);
            await ReadCombinedFactsAsync(command, facts, graphFactIds, budget, cancellationToken, limit => inputLimit = limit);
        }
        if (inputLimit is null)
        {
            var retainedIds = facts.Select(fact => fact.FactId).ToHashSet(StringComparer.Ordinal);
            var referencedIds = facts
                .Where(fact => fact.FactType == FactTypes.WebFormsEventFlowProjected)
                .SelectMany(fact => SplitIds(fact.Properties.GetValueOrDefault("supportingFactIds"))
                    .Concat(SplitIds(fact.Properties.GetValueOrDefault("supportingEdgeIds"))))
                .Where(id => !retainedIds.Contains(id))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
            foreach (var batch in referencedIds.Chunk(400))
            {
                await using var command = connection.CreateCommand();
                command.CommandText = CombinedWebFormsFactQuery("source_index_id = $source and original_fact_id in (select value from json_each($fact_ids))");
                command.Parameters.AddWithValue("$source", primary.SourceIndexId);
                command.Parameters.AddWithValue("$fact_ids", JsonSerializer.Serialize(batch));
                await ReadCombinedFactsAsync(command, facts, graphFactIds, budget, cancellationToken, limit => inputLimit = limit);
                if (inputLimit is not null) break;
            }
        }

        if (facts.Any(fact => fact.ScanId != primary.ScanId || fact.Repo != primary.Repo || fact.CommitSha != primary.CommitSha))
        {
            throw new InvalidDataException("WebFormsModernizationSourceIdentityMismatch");
        }
        var orderedSources = sourceRows
            .OrderByDescending(source => source.SourceIndexId == primary.SourceIndexId)
            .ThenBy(source => source.Label, StringComparer.Ordinal)
            .ThenBy(source => source.SourceIndexId, StringComparer.Ordinal);
        var sources = orderedSources.Select(source => new WebFormsModernizationSource(
            HashId("source", [source.Repo, source.ScanId, source.CommitSha]),
            HashId("repository", [source.Repo]),
            source.ScanId,
            source.CommitSha,
            source.AnalysisLevel,
            source.BuildStatus)).ToArray();
        var combinedAnalysis = sourceRows.Any(source => IsReducedAnalysisLevel(source.AnalysisLevel))
            ? "CombinedSemanticAnalysisReduced"
            : primary.AnalysisLevel;
        var combinedBuild = sourceRows.All(source => string.Equals(source.BuildStatus, "Succeeded", StringComparison.Ordinal))
            ? "Succeeded"
            : "FailedOrPartial";
        return new Snapshot(primary.Repo, primary.ScanId, primary.CommitSha, combinedAnalysis, combinedBuild, facts, inputLimit)
        {
            Sources = sources,
            GraphFactIds = graphFactIds,
            IsCombined = true
        };
    }

    private static string CombinedWebFormsFactQuery(string predicate) => $$"""
        select combined_fact_id, original_fact_id, scan_id, repo, commit_sha, project_path, fact_type, rule_id, evidence_tier,
               source_symbol, target_symbol, contract_element, file_path, start_line, end_line,
               snippet_hash, extractor_id, extractor_version, properties_json,
               {{CombinedDependencyPathReporter.TextByteCountSql("combined_fact_id", "original_fact_id", "scan_id", "repo", "commit_sha", "project_path", "fact_type", "rule_id", "evidence_tier", "source_symbol", "target_symbol", "contract_element", "file_path", "snippet_hash", "extractor_id", "extractor_version", "properties_json")}}
        from combined_facts where {{predicate}} order by original_fact_id collate binary;
        """;

    private static async Task ReadCombinedFactsAsync(
        SqliteCommand command,
        List<CodeFact> facts,
        Dictionary<string, string> graphFactIds,
        ReportInputBudget budget,
        CancellationToken cancellationToken,
        Action<string> limitReached)
    {
        var retained = facts.Select(fact => fact.FactId).ToHashSet(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            try { budget.Retain(reader.GetInt64(19)); }
            catch (ReportInputLimitException exception) { limitReached("snapshot-" + exception.Limit); break; }
            var originalFactId = reader.GetString(1);
            graphFactIds[originalFactId] = reader.GetString(0);
            if (!retained.Add(originalFactId)) continue;
            var properties = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(18)) ?? [];
            facts.Add(new CodeFact(
                originalFactId, reader.GetString(2), reader.GetString(3), reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.GetString(6), reader.GetString(7), reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10), reader.IsDBNull(11) ? null : reader.GetString(11),
                new EvidenceSpan(reader.GetString(12), reader.GetInt32(13), reader.GetInt32(14), reader.IsDBNull(15) ? null : reader.GetString(15),
                    reader.IsDBNull(16) ? "unknown" : reader.GetString(16), reader.IsDBNull(17) ? "unknown" : reader.GetString(17)),
                new SortedDictionary<string, string>(properties, StringComparer.Ordinal)));
        }
    }

    private static CodeFact ReadFactRow(SqliteDataReader reader)
    {
        var properties = JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(17)) ?? [];
        return new(
            reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10),
            new(reader.GetString(11), reader.GetInt32(12), reader.GetInt32(13), reader.IsDBNull(14) ? null : reader.GetString(14), reader.GetString(15), reader.GetString(16)),
            new SortedDictionary<string, string>(properties, StringComparer.Ordinal));
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string tableName, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from sqlite_master where type = 'table' and name = $name;";
        command.Parameters.AddWithValue("$name", tableName);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) > 0;
    }

    private static string RenderMarkdown(WebFormsModernizationPacket packet)
    {
        var b = new StringBuilder();
        b.AppendLine("# TraceMap Web Forms Modernization Evidence Packet").AppendLine();
        b.AppendLine($"- Schema: `{packet.SchemaVersion}`");
        b.AppendLine($"- Packet: `{packet.PacketId}`");
        b.AppendLine($"- Rule: `{packet.RuleId}`");
        b.AppendLine($"- Claim level: `{packet.ClaimLevel}`");
        b.AppendLine($"- Coverage: `{packet.Coverage}`");
        b.AppendLine($"- Sources: `{packet.Sources.Count}`");
        foreach (var source in packet.Sources)
            b.AppendLine($"- Source: repository `{source.RepositoryId}`, scan `{source.ScanId}`, commit `{source.CommitSha}`, analysis `{source.AnalysisLevel}`, build `{source.BuildStatus}`");
        b.AppendLine($"- Surfaces: `{packet.Summary.SurfaceCount}`; event chains: `{packet.Summary.EventChainCount}`; inline client behaviors: `{packet.Summary.ClientBehaviorCount}`; server behaviors: `{packet.Summary.ServerBehaviorCount}`; downstream boundaries: `{packet.Summary.DownstreamBoundaryCount}`; identity/state declarations: `{packet.Summary.IdentityStateCount}`; batch/data-movement declarations: `{packet.Summary.BatchDataMovementCount}`; structural candidates: `{packet.Summary.StructuralSliceCandidateCount}`; gaps: `{packet.Summary.GapCount}`; truncated: `{packet.Summary.Truncated}`.").AppendLine();
        if (packet.SurfaceSelection is not null)
        {
            b.AppendLine("## Requested page coverage").AppendLine();
            b.AppendLine($"Requested: `{packet.SurfaceSelection.RequestedCount}`; matched: `{packet.SurfaceSelection.MatchedCount}`; unmatched: `{packet.SurfaceSelection.UnmatchedCount}`; ambiguous: `{packet.SurfaceSelection.AmbiguousCount}`; unavailable: `{packet.SurfaceSelection.UnavailableCount}`.").AppendLine();
            b.AppendLine("| Page alias | Match status | Static event chains | Downstream boundaries | First unresolved state |");
            b.AppendLine("| --- | --- | ---: | ---: | --- |");
            foreach (var item in packet.SurfaceSelection.Items)
            {
                var chains = packet.EventChains.Where(chain => item.SurfaceIds.Contains(chain.SurfaceId, StringComparer.Ordinal)).ToArray();
                var boundaries = packet.DownstreamBoundaries.Count(boundary => item.SurfaceIds.Contains(boundary.SurfaceId, StringComparer.Ordinal));
                var unresolved = item.Status != "matched" ? item.Status
                    : chains.Length == 0 ? "no-static-event-binding"
                    : chains.All(chain => chain.HandlerFactId is null) ? "handler-unavailable"
                    : chains.All(chain => chain.TerminalKind is null) ? "terminal-unavailable"
                    : "none-within-bounds";
                b.AppendLine($"| `{item.Alias}` | `{item.Status}` | {chains.Length} | {boundaries} | `{unresolved}` |");
            }
            b.AppendLine().AppendLine("Page aliases preserve input order; the source list and its raw paths are not copied into this packet.").AppendLine();
        }
        b.AppendLine("## Surfaces").AppendLine();
        if (packet.Surfaces.Count == 0) b.AppendLine("- No supported Web Forms surfaces were available; see gaps.");
        foreach (var surface in packet.Surfaces)
            b.AppendLine($"- `{surface.SurfaceId}` — `{surface.SurfaceKind}`, project `{surface.ProjectId}`, fact `{surface.Evidence.FactId}`, rule `{surface.Evidence.RuleId}`, tier `{surface.Evidence.EvidenceTier}`, coverage `{surface.Evidence.CoverageLabel}`, span `{surface.Evidence.FilePath}:{surface.Evidence.StartLine}-{surface.Evidence.EndLine}`, extractor `{surface.Evidence.ExtractorId}/{surface.Evidence.ExtractorVersion}`.");
        b.AppendLine().AppendLine("## Event chains").AppendLine();
        if (packet.EventChains.Count == 0) b.AppendLine("- No supported static event chains were composed; this is not proof of absence.");
        foreach (var chain in packet.EventChains)
        {
            var truncationReasons = chain.TraversalObservation?.TruncationReasons.Count > 0
                ? string.Join(", ", chain.TraversalObservation.TruncationReasons.Select(reason => $"`{reason}`"))
                : "none retained";
            var terminalReachabilityLimitReasons = chain.TraversalObservation?.TerminalReachabilityLimitReasons.Count > 0
                ? string.Join(", ", chain.TraversalObservation.TerminalReachabilityLimitReasons.Select(reason => $"`{reason}`"))
                : "none retained";
            var pathEnumerationTruncationReasons = chain.TraversalObservation?.PathEnumerationTruncationReasons.Count > 0
                ? string.Join(", ", chain.TraversalObservation.PathEnumerationTruncationReasons.Select(reason => $"`{reason}`"))
                : "none retained";
            var traversal = chain.TraversalObservation is null
                ? "traversal observation unavailable"
                : $"traversal `{chain.TraversalObservation.StopState}` (reached nodes {chain.TraversalObservation.ReachedNodeCount}, traversed edges {chain.TraversalObservation.TraversedEdgeCount}, downstream edges {chain.TraversalObservation.DownstreamEdgeCount}, compatibility truncation reasons {truncationReasons}); terminal inventory (complete `{chain.TraversalObservation.TerminalReachabilityComplete}`, distinct supported terminals {chain.TraversalObservation.DistinctReachableTerminalCount}, minimum distance {chain.TraversalObservation.MinimumTerminalDistance?.ToString() ?? "unavailable"}, limit reasons {terminalReachabilityLimitReasons}); path detail (truncated `{chain.TraversalObservation.PathEnumerationTruncated}`, reasons {pathEnumerationTruncationReasons}); call evidence `{chain.TraversalObservation.CallEvidenceState}` (handler-owned call edges {chain.TraversalObservation.HandlerOwnedCallEvidenceCount}); terminal-free shapes (leaf node kinds {MarkdownValues(chain.TraversalObservation.LeafNodeKinds)}, leaf surface kinds {MarkdownValues(chain.TraversalObservation.LeafSurfaceKinds)}, leaf rules {MarkdownValues(chain.TraversalObservation.LeafRuleIds)}, leaf tiers {MarkdownValues(chain.TraversalObservation.LeafEvidenceTiers)}, leaf reconciliation states {MarkdownValues(chain.TraversalObservation.LeafReconciliationStates)}, leaf call evidence states {MarkdownValues(chain.TraversalObservation.LeafCallEvidenceStates)}, leaf source availability states {MarkdownValues(chain.TraversalObservation.LeafSourceAvailabilityStates)}, frontier node kinds {MarkdownValues(chain.TraversalObservation.FrontierNodeKinds)}, frontier surface kinds {MarkdownValues(chain.TraversalObservation.FrontierSurfaceKinds)}, frontier rules {MarkdownValues(chain.TraversalObservation.FrontierRuleIds)}, traversed edge kinds {MarkdownValues(chain.TraversalObservation.TraversedEdgeKinds)}, traversed rules {MarkdownValues(chain.TraversalObservation.TraversedRuleIds)}, shape sets truncated `{chain.TraversalObservation.DiagnosticShapesTruncated}`)";
            b.AppendLine($"- `{chain.ChainId}` — `{chain.EventSourceId}` -> `{chain.HandlerId ?? "handler-unavailable"}` -> `{chain.TerminalKind ?? "terminal-unavailable"}`; classification `{chain.Classification}`; {traversal}; next evidence `{chain.NextEvidenceKind}` (targets {MarkdownValues(chain.UnresolvedCallTargets)}, inputs {MarkdownValues(chain.NextEvidenceInputs)}); supporting facts {string.Join(", ", chain.SupportingFactIds.Select(id => $"`{id}`"))}.");
        }
        b.AppendLine().AppendLine("## Downstream boundaries").AppendLine();
        if (packet.DownstreamBoundaries.Count == 0) b.AppendLine("- No supported downstream boundary was composed; this is not proof of absence.");
        foreach (var boundary in packet.DownstreamBoundaries)
        {
            var primaryEvidence = boundary.PathEvidence.FirstOrDefault(evidence => evidence.FilePath is not null && evidence.StartLine is not null && evidence.EndLine is not null);
            var evidenceSpan = primaryEvidence is null ? "span-unavailable" : $"{primaryEvidence.FilePath}:{primaryEvidence.StartLine}-{primaryEvidence.EndLine}";
            b.AppendLine($"- `{boundary.BoundaryId}` — chain `{boundary.ChainId}` -> `{boundary.BoundaryCategory}/{boundary.BoundaryKind}`; target `{boundary.BoundaryTargetId}`; terminal evidence `{boundary.TerminalEvidenceId}`; classification `{boundary.Classification}`; evidence `{evidenceSpan}`; supporting facts {string.Join(", ", boundary.SupportingFactIds.Select(id => $"`{id}`"))}; rules {string.Join(", ", boundary.RuleIds.Select(id => $"`{id}`"))}.");
        }
        b.AppendLine().AppendLine("## Identity and state declarations").AppendLine();
        if (packet.IdentityStateInventory.Count == 0) b.AppendLine("- No supported identity/state declaration was inventoried; this is not proof of absence.");
        foreach (var item in packet.IdentityStateInventory)
            b.AppendLine($"- `{item.IdentityStateId}` — `{item.IdentityKind}` / `{item.Classification}`; surface `{item.SurfaceId ?? "unassociated"}`; fact `{item.Evidence.FactId}`; rule `{item.Evidence.RuleId}`; tier `{item.Evidence.EvidenceTier}`; coverage `{item.Evidence.CoverageLabel}`; span `{item.Evidence.FilePath}:{item.Evidence.StartLine}-{item.Evidence.EndLine}`.");
        b.AppendLine().AppendLine("## Batch and data-movement inventory").AppendLine();
        if (packet.BatchDataMovementInventory.Count == 0) b.AppendLine("- No supported batch/data-movement declaration was inventoried; this is not proof of absence.");
        foreach (var item in packet.BatchDataMovementInventory)
            b.AppendLine($"- `{item.BatchDataMovementId}` — `{item.SurfaceKind}` / `{item.Mechanism}` / `{item.OperationKind}`; owner `{item.OwnerStatus}`; project `{item.ProjectId ?? item.ProjectResolution}`; fact `{item.Evidence.FactId}`; rule `{item.Evidence.RuleId}`; tier `{item.Evidence.EvidenceTier}`; coverage `{item.Evidence.CoverageLabel}`; span `{item.Evidence.FilePath}:{item.Evidence.StartLine}-{item.Evidence.EndLine}`.");
        b.AppendLine().AppendLine("## Inline client behavior inventory").AppendLine();
        if (packet.ClientBehaviorInventory.Count == 0) b.AppendLine("- No supported inline client behavior was inventoried; this is not proof of absence.");
        foreach (var item in packet.ClientBehaviorInventory)
            b.AppendLine($"- `{item.ClientBehaviorId}` — `{item.BehaviorKind}` on surface `{item.SurfaceId}`; selector `{item.SelectorKind}/{item.SelectorTarget ?? "unavailable"}`; target `{item.TargetResolution}`; fact `{item.Evidence.FactId}`; rule `{item.Evidence.RuleId}`; tier `{item.Evidence.EvidenceTier}`; span `{item.Evidence.FilePath}:{item.Evidence.StartLine}-{item.Evidence.EndLine}`.");
        b.AppendLine().AppendLine("## Server behavior inventory").AppendLine();
        if (packet.ServerBehaviorInventory.Count == 0) b.AppendLine("- No supported server behavior was inventoried; this is not proof of absence.");
        foreach (var item in packet.ServerBehaviorInventory)
            b.AppendLine($"- `{item.ServerBehaviorId}` — `{item.BehaviorKind}` on surface `{item.SurfaceId}`; handler `{item.SafeMetadata.GetValueOrDefault("handlerName") ?? "unavailable"}`; target `{item.TargetResolution}`; fact `{item.Evidence.FactId}`; rule `{item.Evidence.RuleId}`; tier `{item.Evidence.EvidenceTier}`; span `{item.Evidence.FilePath}:{item.Evidence.StartLine}-{item.Evidence.EndLine}`.");
        b.AppendLine().AppendLine("## Structural slice candidates").AppendLine();
        foreach (var candidate in packet.StructuralSliceCandidates)
            b.AppendLine($"- `{candidate.CandidateId}` — classification `{candidate.Classification}`, owner naming required `{candidate.OwnerNamingRequired}`, surfaces {string.Join(", ", candidate.SurfaceIds.Select(id => $"`{id}`"))}.");
        b.AppendLine().AppendLine("## Gaps").AppendLine();
        if (packet.Gaps.Count == 0) b.AppendLine("- No packet gaps were emitted within the bounded inputs; this is not a completeness claim.");
        foreach (var gap in packet.Gaps)
            b.AppendLine($"- `{gap.GapId}` — `{gap.Classification}`, rule `{gap.RuleId}`, tier `{gap.EvidenceTier}`, coverage `{gap.CoverageLabel}`, metadata {MarkdownValues(gap.SafeMetadata.Select(item => $"{item.Key}={item.Value}").ToArray())}, supporting facts {string.Join(", ", gap.SupportingFactIds.Select(id => $"`{id}`"))}.");
        b.AppendLine().AppendLine("## Owner questions").AppendLine();
        foreach (var question in packet.OwnerQuestions) b.AppendLine($"- {question}");
        b.AppendLine().AppendLine("## Limitations and non-claims").AppendLine();
        foreach (var limitation in packet.Limitations) b.AppendLine($"- {limitation}");
        return b.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    private static string MarkdownValues(IReadOnlyList<string> values)
        => values.Count == 0 ? "none retained" : string.Join(", ", values.Select(value => $"`{value}`"));

    private static async Task<WebFormsModernizationSurfaceSelection> ResolveSurfaceSelectionAsync(
        IReadOnlyList<CodeFact> facts,
        string surfaceListPath,
        bool factSnapshotTruncated,
        CancellationToken cancellationToken,
        bool literalPaths)
    {
        if (!File.Exists(surfaceListPath)) throw new FileNotFoundException("WebFormsSurfaceListUnavailable");
        const int maximumBytes = 4 * 1024 * 1024;
        const int maximumRows = 10_000;
        const int maximumEntries = 10_000;
        var info = new FileInfo(surfaceListPath);
        if (info.Length > maximumBytes) throw new InvalidDataException("WebFormsSurfaceListLimitReached");
        var lines = new List<string>();
        await using (var stream = new FileStream(surfaceListPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true))
        using (var boundedStream = new SurfaceListByteLimitStream(stream, maximumBytes))
        using (var reader = new StreamReader(boundedStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                if (lines.Count >= maximumRows) throw new InvalidDataException("WebFormsSurfaceListLimitReached");
                lines.Add(line);
            }
        }
        var requests = literalPaths ? lines.Where(line => line.Length > 0).ToArray() : lines.Select(ExtractSurfaceListValue)
            .Where(value => value is not null)
            .Cast<string>()
            .Where(value => !IsSurfaceListHeader(value))
            .ToArray();
        if (requests.Length == 0) throw new InvalidDataException("WebFormsSurfaceListEmpty");
        if (requests.Length > maximumEntries) throw new InvalidDataException("WebFormsSurfaceListLimitReached");

        var pages = facts.Where(HasRequiredProvenance)
            .Where(fact => fact.FactType == FactTypes.WebFormsPageDeclared)
            .Select(fact => (Fact: fact, Path: NormalizeSurfaceListPath(fact.Evidence.FilePath)))
            .ToArray();
        var items = requests.Select((request, index) =>
        {
            var normalized = NormalizeSurfaceListPath(request);
            var pathQualified = normalized.Contains('/', StringComparison.Ordinal);
            var matches = pages.Where(page => pathQualified
                    ? page.Path.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                    : Path.GetFileName(page.Path).Equals(normalized, StringComparison.OrdinalIgnoreCase))
                .Select(page => SurfaceIdentity(page.Fact))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            var status = matches.Length > 1 ? "ambiguous"
                : matches.Length == 1 && (pathQualified || !factSnapshotTruncated) ? "matched"
                : factSnapshotTruncated ? "unavailable" : "unmatched";
            return new WebFormsModernizationSurfaceSelectionItem(
                $"page-{index + 1:000}",
                HashId("surface-request", [normalized.ToUpperInvariant()]),
                status,
                matches);
        }).ToArray();
        return new(
            PacketRuleId,
            items.Length,
            items.Count(item => item.Status == "matched"),
            items.Count(item => item.Status == "unmatched"),
            items.Count(item => item.Status == "ambiguous"),
            items.Count(item => item.Status == "unavailable"),
            items,
            [
                "Selection matches static Web Forms page declarations only and does not prove runtime routing, rendering, event firing, handler reachability, binding success, or downstream execution.",
                "Filename-only entries are accepted only when they identify one surface; ambiguous and unmatched entries remain explicit gaps.",
                "Raw page-list values are not retained in the packet; deterministic aliases preserve input order."
            ]);
    }

    private static string? ExtractSurfaceListValue(string line)
    {
        var value = line.Trim();
        if (value.Length == 0 || value.StartsWith('#')) return null;
        if (value[0] == '"')
        {
            var closingQuote = value.IndexOf('"', 1);
            return closingQuote < 0 ? value[1..].Trim() : value[1..closingQuote].Replace("\"\"", "\"", StringComparison.Ordinal).Trim();
        }
        var comma = value.IndexOf(',');
        return (comma < 0 ? value : value[..comma]).Trim();
    }

    private static bool IsSurfaceListHeader(string value) =>
        value.Equals("path", StringComparison.OrdinalIgnoreCase)
        || value.Equals("page", StringComparison.OrdinalIgnoreCase)
        || value.Equals("file", StringComparison.OrdinalIgnoreCase)
        || value.Equals("surface", StringComparison.OrdinalIgnoreCase);

    private static string NormalizeSurfaceListPath(string value)
    {
        var normalized = value.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
        return normalized.TrimStart('/');
    }

    private static void Validate(WebFormsModernizationOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.IndexPath)) throw new ArgumentException("webforms-modernization requires --index <index.sqlite>.");
        if (string.IsNullOrWhiteSpace(options.OutputDirectory)) throw new ArgumentException("webforms-modernization requires --out <directory>.");
        if (!File.Exists(options.IndexPath)) throw new FileNotFoundException("WebFormsModernizationIndexUnavailable");
        if (options.SurfaceListPath is not null && !File.Exists(options.SurfaceListPath)) throw new FileNotFoundException("WebFormsSurfaceListUnavailable");
        if (options.MaxSurfaces <= 0 || options.MaxEventChains <= 0 || options.MaxCandidates <= 0 || options.MaxGaps <= 0 || options.MaxDepth <= 0 || options.MaxPaths <= 0 || options.MaxBoundaries <= 0 || options.MaxIdentityState <= 0 || options.MaxBatchDataMovement <= 0 || options.MaxInputFacts <= 0 || options.MaxInputEdges <= 0 || options.MaxInputTextBytes <= 0 || options.MaxTraversalWork <= 0 || options.MaxFrontier <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), "Web Forms modernization bounds must be positive.");
        if (options.MaxGraphStorageBytes is { } storage && (storage < 64 * 1024 || storage > 16L * 1024 * 1024 * 1024))
            throw new ArgumentOutOfRangeException(nameof(options), "Graph storage must be between 64 KiB and 16 GiB.");
    }

    private static string SurfaceIdentity(CodeFact fact) =>
        fact.Properties.GetValueOrDefault("surfaceIdentity") ?? fact.SourceSymbol ?? HashId("surface", [fact.FactId]);
    private static string ProjectId(string? projectPath) => projectPath is null ? "project-unassigned" : HashId("project", [projectPath]);
    private static IReadOnlyDictionary<string, string> IdentitySafeMetadata(CodeFact fact, out bool supported)
    {
        string[] allowed =
        [
            "anonymousUserMarkerDeclared", "authenticationMode", "authorizationAction", "controlType", "cookielessSetting",
            "cookielessSettingDeclared", "cookieNameDeclared", "credentialAttributesDeclared", "crossAppRedirectSetting",
            "crossAppRedirectSettingDeclared", "declarationOrdinal", "decryptionAlgorithm", "decryptionKeyDeclared", "defaultProviderDeclared",
            "domainDeclared", "enabledSetting", "enabledSettingDeclared", "httpOnlySetting", "httpOnlySettingDeclared",
            "impersonationSetting", "impersonationSettingDeclared", "loginTargetDeclared", "providerClassification",
            "requireSslSetting", "requireSslSettingDeclared", "rolesDeclared", "rolesEntryCount", "rolesWildcardDeclared",
            "sameSite", "sessionMode", "slidingExpirationSetting", "slidingExpirationSettingDeclared",
            "stateConnectionDeclared", "timeoutDeclared", "usersDeclared", "usersEntryCount", "usersWildcardDeclared",
            "validationAlgorithm", "validationKeyDeclared", "verbsDeclared", "verbsEntryCount", "verbsWildcardDeclared"
        ];
        supported = true;
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in fact.Properties.Where(pair => allowed.Contains(pair.Key, StringComparer.Ordinal)).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var value = SafeIdentityMetadataValue(pair.Key, pair.Value);
            if (value is null)
            {
                supported = false;
                continue;
            }
            result[pair.Key] = value;
        }
        return result;
    }
    private static IReadOnlyDictionary<string, string> BatchSafeMetadata(CodeFact fact, out bool supported)
    {
        string[] allowed =
        [
            "apiClassification", "checkpointDeclaration", "configurationKeyHash", "configurationKind",
            "errorHandlingDeclaration", "loopDeclaration", "messageSurfaceKind", "retryDeclaration",
            "scheduleReferenceHash", "scheduleSource", "telemetryDeclaration", "transactionDeclaration"
        ];
        supported = true;
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in fact.Properties.Where(pair => allowed.Contains(pair.Key, StringComparer.Ordinal)).OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var value = SafeBatchMetadataValue(pair.Key, pair.Value);
            if (value is null)
            {
                supported = false;
                continue;
            }
            result[pair.Key] = value;
        }

        var knownKeys = allowed
            .Concat(["coverageLabel", "databaseOperationFactIds", "externalBoundaryFactIds", "limitations", "mechanism",
                "messageBoundaryFactIds", "operationKind", "ownerMember", "ownerStatus", "ownerType", "projectResolution",
                "scheduleConfigFactId", "supportingFactIds", "surfaceKind"])
            .ToHashSet(StringComparer.Ordinal);
        if (fact.Properties.Keys.Any(key => !knownKeys.Contains(key))) supported = false;
        return result;
    }
    private static string? SafeBatchMetadataValue(string key, string value)
    {
        if (key is "configurationKeyHash" or "scheduleReferenceHash")
            return value.Length == 32 && value.All(character => char.IsAsciiHexDigit(character)) ? value : null;
        if (key is "checkpointDeclaration" or "retryDeclaration" or "telemetryDeclaration" or "transactionDeclaration")
            return value == "named-call" ? value : null;
        if (key == "errorHandlingDeclaration") return value == "catch-clause" ? value : null;
        if (key == "loopDeclaration") return value is "present" or "not-observed" ? value : null;
        if (key == "configurationKind") return value is "etl" or "file-boundary" or "message-boundary" or "schedule" ? value : null;
        if (key == "messageSurfaceKind") return MessageSurfaceIdentity.SurfaceKinds.Contains(value, StringComparer.Ordinal) ? value : null;
        if (key == "scheduleSource") return value is "config-reference-matched" or "config-reference-unavailable" or "dynamic-or-unavailable" or "literal-omitted" or "omitted-static-or-dynamic" or "unavailable" ? value : null;
        if (key == "apiClassification")
            return value is "AppendAllLines" or "AppendAllText" or "Copy" or "Create" or "EnumerateFiles" or "GetFiles"
                or "Move" or "OpenRead" or "OpenWrite" or "ReadAllBytes" or "ReadAllLines" or "ReadAllText" or "ReadLines"
                or "Replace" or "WriteAllBytes" or "WriteAllLines" or "WriteAllText" ? value : null;
        return null;
    }
    private static string BatchValue(string? value, IReadOnlySet<string> allowed, out bool supported)
    {
        supported = value is not null && allowed.Contains(value);
        return supported ? value! : "unknown";
    }
    private static string? SafeIdentityMetadataValue(string key, string value)
    {
        if (key == "cookielessSetting")
            return value is "AutoDetect" or "UseCookies" or "UseDeviceProfile" or "UseUri" or "true" or "false" ? value : null;
        if (key.EndsWith("Declared", StringComparison.Ordinal) || key.EndsWith("Setting", StringComparison.Ordinal))
            return value is "true" or "false" ? value : null;
        if (key.EndsWith("EntryCount", StringComparison.Ordinal) || key == "declarationOrdinal")
            return int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count) && count >= 0
                ? count.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : null;
        return key switch
        {
            "authenticationMode" when value is "None" or "Windows" or "Forms" or "Passport" or "unsupported-or-custom" => value,
            "authorizationAction" when value is "allow" or "deny" => value,
            "controlType" when value is "ChangePassword" or "CreateUserWizard" or "Login" or "LoginName" or "LoginStatus" or "LoginView" or "PasswordRecovery" => value,
            "decryptionAlgorithm" when value is "3DES" or "AES" or "Auto" or "DES" or "TripleDES" or "unsupported-or-custom" => value,
            "providerClassification" when value is "framework-declared" or "custom-or-unresolved" => value,
            "sameSite" when value is "Lax" or "None" or "Strict" or "Unspecified" or "unsupported-or-custom" => value,
            "sessionMode" when value is "Custom" or "InProc" or "Off" or "SQLServer" or "StateServer" or "unsupported-or-custom" => value,
            "validationAlgorithm" when value is "AES" or "HMACSHA256" or "HMACSHA384" or "HMACSHA512" or "MD5" or "SHA1" or "TripleDES" or "unsupported-or-custom" => value,
            _ => null
        };
    }
    private static string IdentityKind(string? value, out bool supported)
    {
        supported = value is "authentication" or "authorization-section" or "impersonation" or "machine-key-presence"
            or "membership" or "role-manager" or "session-state" or "cookie-policy" or "anonymous-identification"
            or "profile" or "forms-authentication" or "authorization-rule" or "membership-provider" or "role-provider"
            or "identity-pipeline-component" or "login-control" or "custom-principal-type" or "custom-identity-type";
        return supported ? value! : "unknown";
    }
    private static string IdentityClassification(string? value, out bool supported)
    {
        supported = value is "declared-in-checked-in-config" or "declared-in-markup" or "compiler-resolved-interface";
        return supported ? value! : "unknown";
    }
    private static bool ProjectionDuplicatesConcreteTerminal(CombinedPathNode projection, CombinedPath projectionPath, CombinedPathNode concrete)
    {
        if (string.IsNullOrWhiteSpace(projection.ShapeHash)
            || string.IsNullOrWhiteSpace(concrete.CombinedFactId)
            || !projectionPath.SupportingFactIds.Contains(concrete.CombinedFactId, StringComparer.Ordinal))
            return false;
        var concreteDisplay = EmptyToNull(concrete.SurfaceName) ?? EmptyToNull(concrete.DisplayName);
        return concreteDisplay is not null
            && string.Equals(projection.ShapeHash, FactFactory.Hash(concreteDisplay, 32), StringComparison.Ordinal);
    }
    private static string CallSiteId(CodeFact fact)
    {
        var siteEvidence = string.IsNullOrWhiteSpace(fact.Evidence.SnippetHash)
            ? fact.Properties.GetValueOrDefault("calleeName") ?? fact.ContractElement ?? "callee-unavailable"
            : fact.Evidence.SnippetHash!;
        return HashId("call-site", [SafeFilePath(fact.Evidence.FilePath), fact.Evidence.StartLine.ToString(System.Globalization.CultureInfo.InvariantCulture), fact.Evidence.EndLine.ToString(System.Globalization.CultureInfo.InvariantCulture), siteEvidence]);
    }

    private static string CallResolution(CodeFact fact) =>
        fact.Properties.GetValueOrDefault("callKind")?.StartsWith("Semantic", StringComparison.Ordinal) == true
            ? "compiler-resolved"
            : "syntax-only";

    private static string HandlerResolution(IReadOnlyList<CodeFact> gaps)
    {
        var kinds = gaps.Select(fact => fact.Properties.GetValueOrDefault("gapKind")).ToHashSet(StringComparer.Ordinal);
        if (kinds.Contains("AmbiguousWebFormsHandler")) return "ambiguous-linked-method";
        if (kinds.Contains("UnprovenCrossFileWebFormsHandler")) return "unproven-cross-file";
        if (kinds.Contains("MissingWebFormsHandler")) return "missing-linked-method";
        return "unavailable-unclassified";
    }

    private static string CallTechnologyFamily(CodeFact fact)
    {
        if (CallResolution(fact) != "compiler-resolved") return "unresolved";
        var type = fact.Properties.GetValueOrDefault("calleeContainingType") ?? string.Empty;
        var assembly = fact.Properties.GetValueOrDefault("calleeAssemblyName") ?? string.Empty;
        var callerAssembly = fact.Properties.GetValueOrDefault("callerAssemblyName") ?? string.Empty;
        if (type.StartsWith("Telerik.", StringComparison.OrdinalIgnoreCase)
            || assembly.StartsWith("Telerik", StringComparison.OrdinalIgnoreCase)) return "telerik";
        if (!string.IsNullOrWhiteSpace(assembly)
            && !string.IsNullOrWhiteSpace(callerAssembly)
            && assembly.Equals(callerAssembly, StringComparison.OrdinalIgnoreCase)) return "application";
        if (assembly.Equals("mscorlib", StringComparison.OrdinalIgnoreCase)
            || assembly.Equals("netstandard", StringComparison.OrdinalIgnoreCase)
            || assembly.Equals("System", StringComparison.OrdinalIgnoreCase)
            || assembly.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
            || assembly.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)
            || assembly.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)) return "framework";
        return string.IsNullOrWhiteSpace(assembly) ? "unresolved" : "third-party";
    }

    private static string? SafeIdentity(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Length <= 256 ? value : HashId("identity", [value]);

    private sealed record WebFormsNextEvidence(string Kind, IReadOnlyList<string> Targets, IReadOnlyList<string> Inputs);
    private static string SafeKind(string? value, string fallback) => string.IsNullOrWhiteSpace(value) || value.Length > 96 ? fallback : value;
    private static string BoundaryCategory(string surfaceKind, CombinedPathNode? terminalNode) => surfaceKind switch
    {
        "sql-query" or "sql-persistence" or "legacy-data" => "database",
        "http-client" or "wcf-operation" or "remoting-endpoint" or "remoting-registration" or "remoting-channel" or "remoting-object" or "remoting-api"
            or "asmx-service" or "asmx-operation" or "asmx-client" or "asmx-metadata" => "service",
        "message-queue" or "message-topic" or "message-subscription" or "message-exchange" or "message-stream" or "message-event" or "message-channel" or "message-unknown" => "messaging",
        "package-config" when !string.IsNullOrWhiteSpace(terminalNode?.ConfigKey) => "configuration",
        "package-config" => "dependency",
        "asmx-config" => "configuration",
        _ => "dependency"
    };
    private static bool IsNeedsReviewClassification(string classification) => classification is
        CombinedDependencyPathClassifications.NeedsReviewStaticPath
        or CombinedDependencyPathClassifications.AnalysisGap
        or CombinedDependencyPathClassifications.ReducedCoverage
        or CombinedDependencyPathClassifications.UnknownAnalysisGap;
    private static string SafeFilePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        var isWindowsDrivePath = normalized.Length >= 3
            && char.IsAsciiLetter(normalized[0])
            && normalized[1] == ':'
            && normalized[2] == '/';
        var isUncPath = normalized.StartsWith("//", StringComparison.Ordinal);
        return Path.IsPathRooted(path) || normalized.StartsWith("/", StringComparison.Ordinal)
            || isWindowsDrivePath || isUncPath || normalized.Split('/').Contains("..", StringComparer.Ordinal)
            ? "path-unavailable"
            : normalized;
    }
    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static bool IsReducedCoverageLabel(string? value) => string.IsNullOrWhiteSpace(value)
        || value.Contains("reduced", StringComparison.OrdinalIgnoreCase)
        || value.Contains("partial", StringComparison.OrdinalIgnoreCase)
        || value.Contains("unknown", StringComparison.OrdinalIgnoreCase)
        || value.Contains("unavailable", StringComparison.OrdinalIgnoreCase);
    private static bool IsReducedAnalysisLevel(string? value) =>
        !string.Equals(value, "Level1SemanticAnalysis", StringComparison.Ordinal);
    private static bool IsCommitSha(string? value) => value is { Length: 40 or 64 }
        && value.All(Uri.IsHexDigit);
    private static bool HasRequiredProvenance(CodeFact fact) =>
        !string.IsNullOrWhiteSpace(fact.RuleId)
        && !string.IsNullOrWhiteSpace(fact.EvidenceTier)
        && !string.IsNullOrWhiteSpace(fact.CommitSha)
        && !string.IsNullOrWhiteSpace(fact.Evidence.ExtractorId)
        && !string.IsNullOrWhiteSpace(fact.Evidence.ExtractorVersion)
        && fact.Evidence.StartLine > 0
        && fact.Evidence.EndLine >= fact.Evidence.StartLine;
    private static IReadOnlyList<string> SplitIds(string? value) => string.IsNullOrWhiteSpace(value)
        ? [] : value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).OrderBy(item => item, StringComparer.Ordinal).ToArray();
    private static IReadOnlyList<string> Limitations(CodeFact fact)
    {
        var value = fact.Properties.GetValueOrDefault("ruleLimitations") ?? fact.Properties.GetValueOrDefault("limitations");
        return string.IsNullOrWhiteSpace(value) ? ["No fact-specific limitation text was persisted; consult the rule catalog."] : [value];
    }
    private static string WeakestTier(IEnumerable<string> tiers)
    {
        var values = tiers.ToArray();
        if (values.Length == 0 || values.Contains(EvidenceTiers.Tier4Unknown, StringComparer.Ordinal)) return EvidenceTiers.Tier4Unknown;
        if (values.Contains(EvidenceTiers.Tier3SyntaxOrTextual, StringComparer.Ordinal)) return EvidenceTiers.Tier3SyntaxOrTextual;
        if (values.Contains(EvidenceTiers.Tier2Structural, StringComparer.Ordinal)) return EvidenceTiers.Tier2Structural;
        return EvidenceTiers.Tier1Semantic;
    }

    private static IReadOnlyList<string> PacketTruncationReasons(
        string? inputLimit,
        CombinedDependencyPathReport legacyFlow,
        IReadOnlyList<WebFormsModernizationGap> gaps,
        bool truncated)
    {
        if (!truncated) return [];
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(inputLimit)) reasons.Add($"input-limit:{inputLimit}");
        foreach (var gap in legacyFlow.Gaps.Where(gap => gap.GapKind is "TruncatedByLimit" or "GraphInputLimitReached"))
            reasons.Add($"legacy-flow:{gap.GapKind}:{gap.Reason ?? "unspecified"}");
        foreach (var gap in gaps.Where(gap => gap.Classification.EndsWith("LimitReached", StringComparison.Ordinal)
            || gap.Classification is "TruncatedByLimit" or "BoundedTraversalTruncated"))
            reasons.Add($"packet-gap:{gap.Classification}:{gap.TruncationReason ?? "unspecified"}");
        if (reasons.Count == 0) reasons.Add("bounded-output-truncated:reason-unavailable");
        return reasons.ToArray();
    }

    private static IReadOnlyList<string> PacketCoverageReductionReasons(
        Snapshot snapshot,
        bool sourceAnalysisReduced,
        bool hasReducedInput,
        IReadOnlyList<WebFormsModernizationGap> gaps,
        bool truncated)
    {
        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        if (!string.Equals(snapshot.BuildStatus, "Succeeded", StringComparison.Ordinal)) reasons.Add("build-not-succeeded");
        if (sourceAnalysisReduced) reasons.Add("source-analysis-reduced");
        if (hasReducedInput) reasons.Add("reduced-or-unknown-fact-coverage");
        if (gaps.Count > 0) reasons.Add("explicit-evidence-gaps-retained");
        if (truncated) reasons.Add("bounded-output-truncated");
        return reasons.ToArray();
    }
    private static string HashId(string kind, IEnumerable<string> values)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\0", values.Prepend($"webforms-modernization/{kind}/v1"))));
        return $"{kind}-{Convert.ToHexString(bytes).ToLowerInvariant()[..24]}";
    }

    internal sealed record Snapshot(
        string Repository,
        string ScanId,
        string CommitSha,
        string AnalysisLevel,
        string BuildStatus,
        IReadOnlyList<CodeFact> Facts,
        string? InputLimit = null)
    {
        public IReadOnlyList<WebFormsModernizationSource> Sources { get; init; } = [];
        public IReadOnlyDictionary<string, string> GraphFactIds { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public bool IsCombined { get; init; }
    }
}

internal sealed class SurfaceListByteLimitStream(Stream inner, long maximumBytes) : Stream
{
    private long bytesRead;

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count)
        => Account(inner.Read(buffer, offset, BoundedCount(count)));

    public override int Read(Span<byte> buffer)
        => Account(inner.Read(buffer[..BoundedCount(buffer.Length)]));

    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
        => Account(await inner.ReadAsync(buffer.AsMemory(offset, BoundedCount(count)), cancellationToken).ConfigureAwait(false));

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
        => Account(await inner.ReadAsync(buffer[..BoundedCount(buffer.Length)], cancellationToken).ConfigureAwait(false));

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    private int BoundedCount(int requested)
    {
        if (requested == 0) return 0;
        var remaining = maximumBytes - bytesRead;
        return remaining > 0 ? (int)Math.Min(requested, remaining) : 1;
    }

    private int Account(int count)
    {
        if (count > 0 && bytesRead >= maximumBytes)
            throw new InvalidDataException("WebFormsSurfaceListLimitReached");
        bytesRead += count;
        return count;
    }
}
