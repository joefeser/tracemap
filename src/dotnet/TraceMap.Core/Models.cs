using System.Text.Json;
using System.Text.Json.Serialization;

namespace TraceMap.Core;

[method: JsonConstructor]
public sealed record ScanManifest(
    string ScanId,
    string RepoName,
    string? RemoteUrl,
    string? Branch,
    string CommitSha,
    string ScannerVersion,
    DateTimeOffset ScannedAt,
    string AnalysisLevel,
    string BuildStatus,
    IReadOnlyList<string> Solutions,
    IReadOnlyList<string> Projects,
    IReadOnlyList<string> TargetFrameworks,
    IReadOnlyList<string> KnownGaps,
    string? ScanRootRelativePath = null,
    string? ScanRootPathHash = null,
    string? GitRootHash = null,
    string? SourceSnapshotDigest = null,
    CompiledInputProvenance? CompiledInputProvenance = null,
    SourceMetadataReconciliationSummary? SourceMetadataReconciliation = null,
    PdbInputProvenance? PdbInputProvenance = null,
    PdbEvidenceSummary? PdbEvidenceSummary = null,
    IlBodyProvenance? IlBodyProvenance = null,
    IlRewriteProvenance? IlRewriteProvenance = null,
    IlRewritePdbProvenance? IlRewritePdbProvenance = null,
    WebFormsPublishProvenance? WebFormsPublishProvenance = null) : IJsonOnDeserialized
{
    // Bound each serialized scan manifest consumed by review and attachment validation.
    public const int MaxReviewBytes = 16 * 1024 * 1024;

    // Additive context for a compiled-only derived scan. Ordinary scans keep
    // their existing serialized shape, and parent source facts are not copied.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CompiledAttachmentContext? CompiledAttachment { get; init; }

    public string? SourceSnapshotDigest { get; init; } = ValidateSourceSnapshotDigest(SourceSnapshotDigest);

    void IJsonOnDeserialized.OnDeserialized()
    {
        ValidateSourceSnapshotDigest(SourceSnapshotDigest);
    }

    private static string? ValidateSourceSnapshotDigest(string? value) =>
        value is null
        || (value.Length == 64
            && value.All(character => character is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
            ? value
            : throw new JsonException("sourceSnapshotDigest must be null or a 64-character lowercase hexadecimal SHA-256 digest.");

    public ScanManifest(
        string ScanId,
        string RepoName,
        string? RemoteUrl,
        string? Branch,
        string CommitSha,
        string ScannerVersion,
        DateTimeOffset ScannedAt,
        string AnalysisLevel,
        string BuildStatus,
        IReadOnlyList<string> Solutions,
        IReadOnlyList<string> Projects,
        IReadOnlyList<string> TargetFrameworks,
        IReadOnlyList<string> KnownGaps,
        string? ScanRootRelativePath,
        string? ScanRootPathHash,
        string? GitRootHash)
        : this(
            ScanId,
            RepoName,
            RemoteUrl,
            Branch,
            CommitSha,
            ScannerVersion,
            ScannedAt,
            AnalysisLevel,
            BuildStatus,
            Solutions,
            Projects,
            TargetFrameworks,
            KnownGaps,
            ScanRootRelativePath,
            ScanRootPathHash,
            GitRootHash,
            SourceSnapshotDigest: null,
            CompiledInputProvenance: null,
            SourceMetadataReconciliation: null,
            PdbInputProvenance: null,
            PdbEvidenceSummary: null,
            IlBodyProvenance: null,
            IlRewriteProvenance: null,
            IlRewritePdbProvenance: null)
    {
    }
}

public sealed record EvidenceSpan(
    string FilePath,
    int StartLine,
    int EndLine,
    string? SnippetHash,
    string ExtractorId,
    string ExtractorVersion);

public sealed record CodeFact(
    string FactId,
    string ScanId,
    string Repo,
    string CommitSha,
    string? ProjectPath,
    string FactType,
    string RuleId,
    string EvidenceTier,
    string? SourceSymbol,
    string? TargetSymbol,
    string? ContractElement,
    // Legacy or externally-produced facts may deserialize with a null evidence
    // span even though scanner-authored facts should provide one. Artifact
    // readers must guard this boundary and emit reduced-coverage gaps instead
    // of assuming source spans are always available.
    EvidenceSpan Evidence,
    IReadOnlyDictionary<string, string> Properties);

public sealed record SymbolIdentity(
    string SymbolId,
    string Language,
    string SymbolKind,
    string DisplayName,
    string? AssemblyName,
    string? AssemblyVersion,
    string? ContainingSymbolId)
{
    public string? DeclarationSymbolId { get; init; }
}

public sealed record SymbolOccurrence(
    string SymbolId,
    string FactId,
    string Role,
    string OccurrenceKind,
    EvidenceSpan Evidence);

public sealed record SymbolRelationship(
    string SourceSymbolId,
    string TargetSymbolId,
    string RelationshipKind,
    string RuleId,
    EvidenceSpan Evidence);

public sealed record ScanOptions(
    string RepoPath,
    string OutputPath,
    IReadOnlyList<string>? SolutionPaths = null,
    IReadOnlyList<string>? ProjectPaths = null,
    IReadOnlyList<string>? IncludeGlobs = null,
    IReadOnlyList<string>? ExcludeGlobs = null,
    string? TargetFramework = null,
    bool Restore = false,
    IReadOnlyList<string>? BinlogPaths = null,
    string? BinlogCommitSha = null,
    IReadOnlyList<string>? CompiledInputPaths = null,
    IReadOnlyList<string>? CompiledDependencyPaths = null,
    IReadOnlyList<string>? CompiledBindingReceiptPaths = null,
    CompiledInputLimits? CompiledInputLimits = null,
    IReadOnlyList<string>? PdbInputPaths = null,
    PdbInputLimits? PdbInputLimits = null,
    bool IlBodyEvidence = false,
    IlBodyLimits? IlBodyLimits = null,
    bool IlRewriteEvidence = false,
    IReadOnlyList<string>? IlRewriteBeforePaths = null,
    IReadOnlyList<string>? IlRewriteAfterPaths = null,
    IlRewriteLimits? IlRewriteLimits = null,
    bool IlRewritePdbEvidence = false,
    IReadOnlyList<string>? IlRewriteBeforePdbPaths = null,
    IReadOnlyList<string>? IlRewriteAfterPdbPaths = null,
    IlRewritePdbLimits? IlRewritePdbLimits = null,
    string? WebFormsPublishReceiptPath = null,
    bool ExactSourceScope = false,
    int ExactSourceMaxFiles = 256,
    long ExactSourceMaxBytes = 67_108_864,
    string? WebFormsPublishedRootPath = null,
    string? WebFormsPublishSourceRelativeBase = null)
{
    public IReadOnlyList<string>? IlLifecycleRoots { get; init; }
    public bool IlOpaqueRootInitializers { get; init; }
    public bool IlExternalTraceBoundary { get; init; }
    public bool IlCompiledScalarBoundary { get; init; }
    public bool IlInfoMessageBoundary { get; init; }
    public bool CompiledOnly { get; init; }
    public WebFormsIisMount? WebFormsIisMount { get; init; }
    public bool IndexDepsJson { get; init; }
    public DepsJsonLimits? DepsJsonLimits { get; init; }
    public string? WebFormsVbImportContextPath { get; init; }
    public bool IndexCiProducers { get; init; }
    public IReadOnlyList<string>? CiHintWorkflows { get; init; } // operator hints (ci-hints.v1.json packWorkflows[].uses): a job-level uses: match means THIS REPO publishes packages (live: shared dotnet-release-library.yml@main with nuget_publication_path)
    public IReadOnlyDictionary<string, string>? CiHintConfigurations { get; init; } // optional per-hint pack configuration (ci-hints.v1 packWorkflows[].configuration): the shared workflow's pack call lives in an unscanned repo, so the configuration is OPERATOR ASSERTION — the only honest channel (2026-11-09). Feeds configuration-aware conditioned-identity resolution.
    public string? VisualBasicCompilationContextPath { get; init; }
}

public sealed record FileInventoryItem(
    string RelativePath,
    string Kind,
    long SizeBytes);

public sealed record GitMetadata(
    string RepoName,
    string? RemoteUrl,
    string? Branch,
    string CommitSha,
    IReadOnlyList<string> KnownGaps,
    string? GitRootPath = null,
    string? ScanRootRelativePath = null);

public sealed record ScanResult(
    ScanManifest Manifest,
    IReadOnlyList<CodeFact> Facts,
    IReadOnlyList<FileInventoryItem> Inventory)
{
    // Includes semantic metadata that may not have FileInventoried facts.
    // This execution-only value is not a new implicit serialized artifact.
    [JsonIgnore]
    public IReadOnlyList<FileInventoryItem>? SourceSnapshotInventory { get; init; }
}

public static class EvidenceTiers
{
    public const string Tier1Semantic = nameof(Tier1Semantic);
    public const string Tier2Structural = nameof(Tier2Structural);
    public const string Tier3SyntaxOrTextual = nameof(Tier3SyntaxOrTextual);
    public const string Tier4Unknown = nameof(Tier4Unknown);
}

public static class FactTypes
{
    public const string WebFormsEntryRelationship = nameof(WebFormsEntryRelationship);
    public const string RepoScanned = nameof(RepoScanned);
    public const string BuildStatus = nameof(BuildStatus);
    public const string AnalysisGap = nameof(AnalysisGap);
    public const string BuildEnvironmentDiagnostic = nameof(BuildEnvironmentDiagnostic);
    public const string AnalyzerCapabilityDiagnostic = nameof(AnalyzerCapabilityDiagnostic);
    public const string FileInventoried = nameof(FileInventoried);
    public const string SolutionDeclared = nameof(SolutionDeclared);
    public const string ProjectDeclared = nameof(ProjectDeclared);
    public const string ProjectReferenceDeclared = nameof(ProjectReferenceDeclared);
    public const string ProjectFileMembershipDeclared = nameof(ProjectFileMembershipDeclared);
    public const string ProjectPurposeDeclared = nameof(ProjectPurposeDeclared);
    public const string SqlFileOwnershipResolved = nameof(SqlFileOwnershipResolved);
    public const string SqlProviderAttributionResolved = nameof(SqlProviderAttributionResolved);
    public const string DatabaseSettingDeclared = nameof(DatabaseSettingDeclared);
    public const string SqlResourceDeclared = nameof(SqlResourceDeclared);
    public const string PackageReferenced = nameof(PackageReferenced);
    public const string NuGetPackageOperation = nameof(NuGetPackageOperation);
    public const string CentralPackageVersionDeclared = nameof(CentralPackageVersionDeclared);
    public const string PackageProduced = nameof(PackageProduced);
    public const string TargetFrameworkDeclared = nameof(TargetFrameworkDeclared);
    public const string ConfigFileDeclared = nameof(ConfigFileDeclared);
    public const string SqlFileDeclared = nameof(SqlFileDeclared);
    public const string SqlExecutionContextDeclared = nameof(SqlExecutionContextDeclared);
    public const string SqlExecutionContextCandidate = nameof(SqlExecutionContextCandidate);
    public const string SecretBearingSqlStep = nameof(SecretBearingSqlStep);
    public const string DatabaseLinkSurfaceDeclared = nameof(DatabaseLinkSurfaceDeclared);
    public const string DatabaseLinkEdgeCandidate = nameof(DatabaseLinkEdgeCandidate);
    public const string DatabasePrerequisiteCandidate = nameof(DatabasePrerequisiteCandidate);
    public const string DatabasePermissionDeclared = nameof(DatabasePermissionDeclared);
    public const string DatabasePrerequisiteEvidence = nameof(DatabasePrerequisiteEvidence);
    public const string FrameworkMigrationDeclared = nameof(FrameworkMigrationDeclared);
    public const string FrameworkMigrationOperationCandidate = nameof(FrameworkMigrationOperationCandidate);
    public const string FrameworkMigrationContextLinked = nameof(FrameworkMigrationContextLinked);
    public const string EfCoreProviderConfigured = nameof(EfCoreProviderConfigured);
    public const string FrameworkMigrationProviderScopeResolved = nameof(FrameworkMigrationProviderScopeResolved);
    public const string TypeDeclared = nameof(TypeDeclared);
    public const string MethodDeclared = nameof(MethodDeclared);
    public const string PropertyDeclared = nameof(PropertyDeclared);
    public const string FieldDeclared = nameof(FieldDeclared);
    public const string ParameterDeclared = nameof(ParameterDeclared);
    public const string LocalAlias = nameof(LocalAlias);
    public const string FieldAlias = nameof(FieldAlias);
    public const string DependencyResolved = nameof(DependencyResolved);
    public const string DeserializedObject = nameof(DeserializedObject);
    public const string ReflectionUsage = nameof(ReflectionUsage);
    public const string DynamicInvocation = nameof(DynamicInvocation);
    public const string CollectionMutation = nameof(CollectionMutation);
    public const string ObjectMutation = nameof(ObjectMutation);
    public const string BranchCondition = nameof(BranchCondition);
    public const string CallbackBoundary = nameof(CallbackBoundary);
    public const string AsyncBoundary = nameof(AsyncBoundary);
    public const string DependencyRegistered = nameof(DependencyRegistered);
    public const string SerializerContractMember = nameof(SerializerContractMember);
    public const string ReflectionTarget = nameof(ReflectionTarget);
    public const string DynamicDispatchCandidate = nameof(DynamicDispatchCandidate);
    public const string CollectionElementFlow = nameof(CollectionElementFlow);
    public const string MutationSemantics = nameof(MutationSemantics);
    public const string BranchFeasibility = nameof(BranchFeasibility);
    public const string SymbolRelationship = nameof(SymbolRelationship);
    public const string HttpRouteBinding = nameof(HttpRouteBinding);
    public const string DatabaseColumnMapping = nameof(DatabaseColumnMapping);
    public const string ConfigBinding = nameof(ConfigBinding);
    public const string EnumDeclared = nameof(EnumDeclared);
    public const string EventDeclared = nameof(EventDeclared);
    public const string VisualBasicEventBindingDeclared = nameof(VisualBasicEventBindingDeclared);
    public const string VisualBasicEventRaised = nameof(VisualBasicEventRaised);
    public const string AttributeUsed = nameof(AttributeUsed);
    public const string MemberAccessName = nameof(MemberAccessName);
    public const string InvocationName = nameof(InvocationName);
    public const string CallEdge = nameof(CallEdge);
    public const string ObjectCreated = nameof(ObjectCreated);
    public const string ArgumentPassed = nameof(ArgumentPassed);
    public const string CalculationExpression = nameof(CalculationExpression);
    public const string BranchingLogic = nameof(BranchingLogic);
    public const string RetryPolicyLogic = nameof(RetryPolicyLogic);
    public const string SerializationLogic = nameof(SerializationLogic);
    public const string InfrastructureBoilerplate = nameof(InfrastructureBoilerplate);
    public const string QueryPatternDetected = nameof(QueryPatternDetected);
    public const string PostgresMigrationFileDeclared = nameof(PostgresMigrationFileDeclared);
    public const string PostgresSchemaSnapshotDeclared = nameof(PostgresSchemaSnapshotDeclared);
    public const string PostgresSchemaTableDeclared = nameof(PostgresSchemaTableDeclared);
    public const string PostgresSchemaColumnDeclared = nameof(PostgresSchemaColumnDeclared);
    public const string PostgresSchemaConstraintDeclared = nameof(PostgresSchemaConstraintDeclared);
    public const string PostgresSchemaIndexDeclared = nameof(PostgresSchemaIndexDeclared);
    public const string PostgresSchemaEnumDeclared = nameof(PostgresSchemaEnumDeclared);
    public const string PostgresSchemaRoutineDeclared = nameof(PostgresSchemaRoutineDeclared);
    public const string PostgresMigrationOperation = nameof(PostgresMigrationOperation);
    // Engine-unknown projections of the same bounded DDL grammar. Recognizing shared
    // SQL syntax does not prove the database engine; only explicit engine evidence
    // (declared context or a dump/snapshot format control) produces Postgres* facts.
    public const string SqlMigrationFileDeclared = nameof(SqlMigrationFileDeclared);
    public const string SqlMigrationOperation = nameof(SqlMigrationOperation);
    public const string SqlSchemaTableDeclared = nameof(SqlSchemaTableDeclared);
    public const string SqlSchemaColumnDeclared = nameof(SqlSchemaColumnDeclared);
    public const string SqlSchemaConstraintDeclared = nameof(SqlSchemaConstraintDeclared);
    public const string SqlSchemaIndexDeclared = nameof(SqlSchemaIndexDeclared);
    public const string SqlSchemaEnumDeclared = nameof(SqlSchemaEnumDeclared);
    public const string SqlSchemaRoutineDeclared = nameof(SqlSchemaRoutineDeclared);
    public const string SqlProjectRefactorLogDeclared = nameof(SqlProjectRefactorLogDeclared);
    public const string SqlProjectRefactorOperation = nameof(SqlProjectRefactorOperation);
    public const string MsBuildBinlogObserved = nameof(MsBuildBinlogObserved);
    public const string MsBuildProjectObserved = nameof(MsBuildProjectObserved);
    public const string MsBuildProjectReferenceObserved = nameof(MsBuildProjectReferenceObserved);
    public const string MsBuildDiagnosticObserved = nameof(MsBuildDiagnosticObserved);
    public const string VisualBasicProjectObserved = nameof(VisualBasicProjectObserved);
    public const string ObjectShapeInferred = nameof(ObjectShapeInferred);
    public const string PropertyAccessed = nameof(PropertyAccessed);
    public const string MethodInvoked = nameof(MethodInvoked);
    public const string HttpCallDetected = nameof(HttpCallDetected);
    public const string HttpClientCreated = nameof(HttpClientCreated);
    public const string DbContextDeclared = nameof(DbContextDeclared);
    public const string DbSetDeclared = nameof(DbSetDeclared);
    public const string DbChangeSaved = nameof(DbChangeSaved);
    public const string SqlTextArgumentCandidate = nameof(SqlTextArgumentCandidate);
    public const string DatabaseOperationCandidate = nameof(DatabaseOperationCandidate);
    public const string DatabaseParameterCandidate = nameof(DatabaseParameterCandidate);
    public const string DapperCallDetected = nameof(DapperCallDetected);
    public const string SqlCommandDetected = nameof(SqlCommandDetected);
    public const string SqlTextUsed = nameof(SqlTextUsed);
    public const string ConfigKeyDeclared = nameof(ConfigKeyDeclared);
    public const string ConnectionStringDeclared = nameof(ConnectionStringDeclared);
    public const string WcfClientEndpointDeclared = nameof(WcfClientEndpointDeclared);
    public const string WcfServiceEndpointDeclared = nameof(WcfServiceEndpointDeclared);
    public const string WcfServiceContractDeclared = nameof(WcfServiceContractDeclared);
    public const string WcfOperationContractDeclared = nameof(WcfOperationContractDeclared);
    public const string WcfGeneratedClientDeclared = nameof(WcfGeneratedClientDeclared);
    public const string WcfServiceHostDeclared = nameof(WcfServiceHostDeclared);
    public const string WcfServiceReferenceMetadataDeclared = nameof(WcfServiceReferenceMetadataDeclared);
    public const string WcfMetadataOperationDeclared = nameof(WcfMetadataOperationDeclared);
    public const string WcfServiceReferenceMapping = nameof(WcfServiceReferenceMapping);
    public const string AsmxHostDeclared = nameof(AsmxHostDeclared);
    public const string AsmxServiceClassDeclared = nameof(AsmxServiceClassDeclared);
    public const string AsmxOperationDeclared = nameof(AsmxOperationDeclared);
    public const string AsmxSoapOperationDeclared = nameof(AsmxSoapOperationDeclared);
    public const string AsmxGeneratedClientDeclared = nameof(AsmxGeneratedClientDeclared);
    public const string AsmxClientOperationDeclared = nameof(AsmxClientOperationDeclared);
    public const string AsmxProxyMetadataDeclared = nameof(AsmxProxyMetadataDeclared);
    public const string AsmxConfigDeclared = nameof(AsmxConfigDeclared);
    public const string AsmxServiceReferenceMapping = nameof(AsmxServiceReferenceMapping);
    public const string RemotingApiUsageDeclared = nameof(RemotingApiUsageDeclared);
    public const string RemotingMarshalByRefObjectDeclared = nameof(RemotingMarshalByRefObjectDeclared);
    public const string RemotingChannelDeclared = nameof(RemotingChannelDeclared);
    public const string RemotingChannelRegistered = nameof(RemotingChannelRegistered);
    public const string RemotingServiceTypeRegistered = nameof(RemotingServiceTypeRegistered);
    public const string RemotingClientTypeRegistered = nameof(RemotingClientTypeRegistered);
    public const string RemotingClientActivationDeclared = nameof(RemotingClientActivationDeclared);
    public const string RemotingConfigSectionDeclared = nameof(RemotingConfigSectionDeclared);
    public const string RemotingConfigChannelDeclared = nameof(RemotingConfigChannelDeclared);
    public const string RemotingConfigServiceDeclared = nameof(RemotingConfigServiceDeclared);
    public const string RemotingConfigClientDeclared = nameof(RemotingConfigClientDeclared);
    public const string RemotingConfigProviderDeclared = nameof(RemotingConfigProviderDeclared);
    public const string WebFormsPageDeclared = nameof(WebFormsPageDeclared);
    public const string WebFormsPublishPageMapped = nameof(WebFormsPublishPageMapped);
    public const string WebFormsPublishPageCandidate = nameof(WebFormsPublishPageCandidate);
    public const string WebFormsPublishSourceBound = nameof(WebFormsPublishSourceBound);
    public const string WebFormsPublishAssemblyBound = nameof(WebFormsPublishAssemblyBound);
    public const string WebFormsControlDeclared = nameof(WebFormsControlDeclared);
    public const string WebFormsUserControlRegistered = nameof(WebFormsUserControlRegistered);
    public const string WebFormsCompositionDeclared = nameof(WebFormsCompositionDeclared);
    public const string WebFormsEventBindingDeclared = nameof(WebFormsEventBindingDeclared);
    public const string WebFormsDesignerControlDeclared = nameof(WebFormsDesignerControlDeclared);
    public const string WebFormsHandlerResolved = nameof(WebFormsHandlerResolved);
    public const string WebFormsEventFlowProjected = nameof(WebFormsEventFlowProjected);
    public const string WebFormsLogicSignalDetected = nameof(WebFormsLogicSignalDetected);
    public const string WebFormsLifecycleBranchCandidate = nameof(WebFormsLifecycleBranchCandidate);
    public const string WebFormsAngularOwnerCandidate = nameof(WebFormsAngularOwnerCandidate);
    public const string WebFormsAngularClickCandidate = nameof(WebFormsAngularClickCandidate);
    public const string WebFormsAngularServiceCallCandidate = nameof(WebFormsAngularServiceCallCandidate);
    public const string WebFormsAngularFactoryRegistrationCandidate = nameof(WebFormsAngularFactoryRegistrationCandidate);
    public const string WebFormsAngularServiceRegistrationCandidate = nameof(WebFormsAngularServiceRegistrationCandidate);
    public const string WebFormsAngularServiceMemberDeclaredCandidate = nameof(WebFormsAngularServiceMemberDeclaredCandidate);
    public const string WebFormsAngularServiceMemberPostHandlerCandidate = nameof(WebFormsAngularServiceMemberPostHandlerCandidate);
    public const string WebFormsAngularServiceMemberPostCandidate = nameof(WebFormsAngularServiceMemberPostCandidate);
    public const string WebFormsAngularServiceMemberCandidate = nameof(WebFormsAngularServiceMemberCandidate);
    public const string WebFormsAngularPostHandlerCandidate = nameof(WebFormsAngularPostHandlerCandidate);
    public const string WebFormsAngularThenCallbackCandidate = nameof(WebFormsAngularThenCallbackCandidate);
    public const string WebFormsAngularPartialClickHandlerCandidate = nameof(WebFormsAngularPartialClickHandlerCandidate);
    public const string WebFormsAngularClickHandlerCandidate = nameof(WebFormsAngularClickHandlerCandidate);
    public const string WebFormsInlineServerStringCandidate = nameof(WebFormsInlineServerStringCandidate);
    public const string WebFormsInlineServerInitializerCandidate = nameof(WebFormsInlineServerInitializerCandidate);
    public const string WebFormsExternalScriptReferenceCandidate = nameof(WebFormsExternalScriptReferenceCandidate);
    public const string WebFormsScriptBundleDeclaredCandidate = nameof(WebFormsScriptBundleDeclaredCandidate);
    public const string WebFormsScriptBundleMemberCandidate = nameof(WebFormsScriptBundleMemberCandidate);
    public const string WebFormsScriptBundleReferenceCandidate = nameof(WebFormsScriptBundleReferenceCandidate);
    public const string WebFormsClientScriptRegistrationCandidate = nameof(WebFormsClientScriptRegistrationCandidate);
    public const string WebFormsClientEventBindingCandidate = nameof(WebFormsClientEventBindingCandidate);
    public const string WebFormsClientUiMutationCandidate = nameof(WebFormsClientUiMutationCandidate);
    public const string WebFormsClientValidationConstraintCandidate = nameof(WebFormsClientValidationConstraintCandidate);
    public const string WebFormsClientHttpRequestCandidate = nameof(WebFormsClientHttpRequestCandidate);
    public const string WebFormsClientHttpHandlerDeclared = nameof(WebFormsClientHttpHandlerDeclared);
    public const string WebFormsServerNavigationCandidate = nameof(WebFormsServerNavigationCandidate);
    public const string WebFormsRequestLifecycleCandidate = nameof(WebFormsRequestLifecycleCandidate);
    public const string WebFormsServerControlStateMutationCandidate = nameof(WebFormsServerControlStateMutationCandidate);
    public const string WebFormsInlineServerExpressionReferenceCandidate = nameof(WebFormsInlineServerExpressionReferenceCandidate);
    public const string WebFormsPostBackTargetCandidate = nameof(WebFormsPostBackTargetCandidate);
    public const string WebFormsDataBindingCandidate = nameof(WebFormsDataBindingCandidate);
    public const string WinFormsSurfaceDeclared = nameof(WinFormsSurfaceDeclared);
    public const string WinFormsControlDeclared = nameof(WinFormsControlDeclared);
    public const string WinFormsEventBindingDeclared = nameof(WinFormsEventBindingDeclared);
    public const string WinFormsHandlerResolved = nameof(WinFormsHandlerResolved);
    public const string WinFormsNavigationEdgeDeclared = nameof(WinFormsNavigationEdgeDeclared);
    public const string WinFormsCallbackBoundaryDeclared = nameof(WinFormsCallbackBoundaryDeclared);
    public const string WinFormsHandlerFlowProjected = nameof(WinFormsHandlerFlowProjected);
    public const string WinFormsResourceMetadataDeclared = nameof(WinFormsResourceMetadataDeclared);
    public const string AspNetSurfaceDeclared = nameof(AspNetSurfaceDeclared);
    public const string AspNetRouteDeclared = nameof(AspNetRouteDeclared);
    public const string AspNetConfigSurfaceDeclared = nameof(AspNetConfigSurfaceDeclared);
    public const string AspNetHandlerDeclared = nameof(AspNetHandlerDeclared);
    public const string AspNetPageMethodDeclared = nameof(AspNetPageMethodDeclared);
    public const string AspNetNavigationReferenceDeclared = nameof(AspNetNavigationReferenceDeclared);
    public const string AspNetNavigationEdgeDeclared = nameof(AspNetNavigationEdgeDeclared);
    public const string AspNetIdentityStateDeclared = nameof(AspNetIdentityStateDeclared);
    public const string LegacyBatchDataMovementDeclared = nameof(LegacyBatchDataMovementDeclared);
    public const string LegacyDataMetadataDeclared = nameof(LegacyDataMetadataDeclared);
    public const string LegacyDataEntityDeclared = nameof(LegacyDataEntityDeclared);
    public const string LegacyDataStorageObjectDeclared = nameof(LegacyDataStorageObjectDeclared);
    public const string LegacyDataColumnDeclared = nameof(LegacyDataColumnDeclared);
    public const string LegacyDataMappingDeclared = nameof(LegacyDataMappingDeclared);
    public const string LegacyDataProviderConfigDeclared = nameof(LegacyDataProviderConfigDeclared);
    public const string LegacyDataGeneratedCodeLinked = nameof(LegacyDataGeneratedCodeLinked);
    public const string LegacyDataGeneratedFileScope = nameof(LegacyDataGeneratedFileScope);
    public const string AccessQueryDeclared = nameof(AccessQueryDeclared);
    public const string AccessQueryDependencyCandidate = nameof(AccessQueryDependencyCandidate);
    public const string AccessQueryOutputDeclared = nameof(AccessQueryOutputDeclared);
    public const string AccessQueryOutputSourceCandidate = nameof(AccessQueryOutputSourceCandidate);
    public const string AccessQueryActionLineageCandidate = nameof(AccessQueryActionLineageCandidate);
    public const string AccessQueryCrosstabLineageCandidate = nameof(AccessQueryCrosstabLineageCandidate);
    public const string AccessExternalLinkDeclared = nameof(AccessExternalLinkDeclared);
    public const string AccessFormDeclared = nameof(AccessFormDeclared);
    public const string AccessReportDeclared = nameof(AccessReportDeclared);
    public const string AccessControlDeclared = nameof(AccessControlDeclared);
    public const string AccessBindingDeclared = nameof(AccessBindingDeclared);
    public const string AccessVbaModuleDeclared = nameof(AccessVbaModuleDeclared);
    public const string AccessVbaProcedureDeclared = nameof(AccessVbaProcedureDeclared);
    public const string AccessEventBindingCandidate = nameof(AccessEventBindingCandidate);
    public const string AccessNavigationCandidate = nameof(AccessNavigationCandidate);
    public const string AccessUiStateEffectCandidate = nameof(AccessUiStateEffectCandidate);
    public const string AccessCommandCandidate = nameof(AccessCommandCandidate);
    public const string AccessMacroDeclared = nameof(AccessMacroDeclared);
    public const string UiTemplateBinding = nameof(UiTemplateBinding);
    public const string UiFormControlBinding = nameof(UiFormControlBinding);
    public const string UiEventBinding = nameof(UiEventBinding);
    public const string UiTemplateVariable = nameof(UiTemplateVariable);
    public const string UiBindingGap = nameof(UiBindingGap);
    public const string RazorBinding = nameof(RazorBinding);
    public const string RazorFormTarget = nameof(RazorFormTarget);
    public const string RazorModelBindingTarget = nameof(RazorModelBindingTarget);
    public const string RazorBindingGap = nameof(RazorBindingGap);
    public const string PropertyMappingDeclared = nameof(PropertyMappingDeclared);
    public const string MessagePublisherSurface = nameof(MessagePublisherSurface);
    public const string MessageConsumerSurface = nameof(MessageConsumerSurface);
    public const string MessageBindingDeclared = nameof(MessageBindingDeclared);
    public const string ManagedAssemblyDeclared = nameof(ManagedAssemblyDeclared);
    public const string ManagedInputAdmitted = nameof(ManagedInputAdmitted);
    public const string ManagedModuleDeclared = nameof(ManagedModuleDeclared);
    public const string ManagedTypeDeclared = nameof(ManagedTypeDeclared);
    public const string ManagedMethodDeclared = nameof(ManagedMethodDeclared);
    public const string ManagedFieldDeclared = nameof(ManagedFieldDeclared);
    public const string ManagedPropertyDeclared = nameof(ManagedPropertyDeclared);
    public const string ManagedEventDeclared = nameof(ManagedEventDeclared);
    public const string SourceMetadataIdentityObserved = nameof(SourceMetadataIdentityObserved);
    public const string SourceMetadataIdentityReconciled = nameof(SourceMetadataIdentityReconciled);
    public const string PdbInputAdmitted = nameof(PdbInputAdmitted);
    public const string PdbDocumentDeclared = nameof(PdbDocumentDeclared);
    public const string PdbMethodDeclared = nameof(PdbMethodDeclared);
    public const string PdbSequencePointDeclared = nameof(PdbSequencePointDeclared);
    public const string MetadataPdbMethodReconciled = nameof(MetadataPdbMethodReconciled);
    public const string PdbSourceDocumentReconciled = nameof(PdbSourceDocumentReconciled);
    public const string ManagedIlBodyDeclared = nameof(ManagedIlBodyDeclared);
    public const string ManagedIlCallObserved = nameof(ManagedIlCallObserved);
    public const string ManagedLateBindingCensus = nameof(ManagedLateBindingCensus);
    public const string ManagedIlCallValuesObserved = nameof(ManagedIlCallValuesObserved);
    public const string ManagedIlReturnValuesObserved = nameof(ManagedIlReturnValuesObserved);
    public const string ManagedIlDatabaseCommandCandidate = nameof(ManagedIlDatabaseCommandCandidate);
    public const string ManagedIlSqlShapeCandidate = nameof(ManagedIlSqlShapeCandidate);
    public const string ManagedIlSqlObjectPathCandidate = nameof(ManagedIlSqlObjectPathCandidate);
    public const string LinqPipelineCandidate = nameof(LinqPipelineCandidate);
    public const string ManagedIlSqlLifecycleCandidate = nameof(ManagedIlSqlLifecycleCandidate);
    public const string ManagedIlSqlLifecycleEntryCandidate = nameof(ManagedIlSqlLifecycleEntryCandidate);
    public const string ManagedIlRewriteObserved = nameof(ManagedIlRewriteObserved);
    public const string ManagedIlCallRetargetObserved = nameof(ManagedIlCallRetargetObserved);
    public const string ManagedIlRewritePdbObserved = nameof(ManagedIlRewritePdbObserved);
}

public static class RuleIds
{
    public const string WebFormsEntryContainment = "legacy.webforms.entry-containment.v1";
    public const string WebFormsEntryProperty = "legacy.webforms.entry-property.v1";
    public const string WebFormsEntryLifecycle = "legacy.webforms.entry-lifecycle.v1";
    public const string RepoManifest = "repo.manifest.v1";
    public const string ScannerStageReceipt = "scanner.stage-receipt.v1";
    public const string FileInventory = "file.inventory.v1";
    public const string ProjectFile = "project.file.v1";
    public const string ProjectReference = "project.reference.v1";
    public const string ProjectFileMembership = "project.file-membership.v1";
    public const string ProjectPurpose = "project.purpose.v1";
    public const string ProjectOwnershipGap = "project.ownership.gap.v1";
    public const string CSharpSyntaxDeclarations = "csharp.syntax.declarations.v1";
    public const string CSharpSyntaxMemberAccess = "csharp.syntax.memberaccess.v1";
    public const string CSharpSyntaxInvocation = "csharp.syntax.invocation.v1";
    public const string CSharpSyntaxCallGraph = "csharp.syntax.callgraph.v1";
    public const string CSharpSyntaxObjectCreation = "csharp.syntax.objectcreation.v1";
    public const string CSharpSyntaxLogicShape = "csharp.syntax.logicshape.v1";
    public const string CSharpSyntaxQueryPattern = "csharp.syntax.querypattern.v1";
    public const string CSharpSyntaxObjectShape = "csharp.syntax.objectshape.v1";
    public const string CSharpSyntaxAspNetRoute = "csharp.syntax.aspnetroute.v1";
    public const string CSharpSemanticDeclarations = "csharp.semantic.declarations.v1";
    public const string CSharpSemanticPropertyAccess = "csharp.semantic.propertyaccess.v1";
    public const string CSharpSemanticMethodInvocation = "csharp.semantic.methodinvocation.v1";
    public const string CSharpSemanticCallGraph = "csharp.semantic.callgraph.v1";
    public const string CSharpSemanticObjectCreation = "csharp.semantic.objectcreation.v1";
    public const string CSharpSemanticValueFlow = "csharp.semantic.valueflow.v1";
    public const string CSharpSemanticLocalAlias = "csharp.semantic.localalias.v1";
    public const string CSharpSemanticFieldAlias = "csharp.semantic.fieldalias.v1";
    public const string CSharpSemanticParameterForwarding = "csharp.semantic.parameterforwarding.v1";
    public const string CSharpSemanticSymbolIdentity = "csharp.semantic.symbolidentity.v1";
    public const string CSharpSemanticSymbolRelationship = "csharp.semantic.symbolrelationship.v1";
    public const string CSharpSemanticContractMapping = "csharp.semantic.contractmapping.v1";
    public const string CSharpSemanticFlowBoundary = "csharp.semantic.flowboundary.v1";
    public const string CSharpSemanticRuntimeEvidence = "csharp.semantic.runtimeevidence.v1";
    public const string CSharpSemanticWorkspace = "csharp.semantic.workspace.v1";
    public const string VisualBasicSemanticCompilation = "vb.semantic.compilation.v1";
    public const string VisualBasicSemanticWorkspace = "vb.semantic.workspace.v1";
    public const string VisualBasicSemanticDeclarations = "vb.semantic.declarations.v1";
    public const string VisualBasicSemanticPropertyAccess = "vb.semantic.propertyaccess.v1";
    public const string VisualBasicSemanticReadOnlyGetterCall = "vb.semantic.readonly-getter-call.v1";
    public const string VisualBasicSemanticMethodInvocation = "vb.semantic.methodinvocation.v1";
    public const string VisualBasicSemanticCallGraph = "vb.semantic.callgraph.v1";
    public const string VisualBasicSemanticObjectCreation = "vb.semantic.objectcreation.v1";
    public const string VisualBasicSemanticValueFlow = "vb.semantic.valueflow.v1";
    public const string VisualBasicSemanticSymbolRelationship = "vb.semantic.symbolrelationship.v1";
    public const string VisualBasicSemanticEventWiring = "vb.semantic.event-wiring.v1";
    public const string VisualBasicSemanticConfigBinding = "vb.semantic.config-binding.v1";
    public const string VisualBasicSemanticExternalBoundary = "vb.semantic.external-boundary.v1";
    public const string VisualBasicSyntaxDeclarations = "vb.syntax.declarations.v1";
    public const string VisualBasicHttpCoverageGap = "vb.syntax.http-coverage-gap.v1";
    public const string VisualBasicSyntaxHttpCandidate = "vb.syntax.http-candidate.v1";
    public const string VisualBasicSyntaxMemberAccess = "vb.syntax.memberaccess.v1";
    public const string VisualBasicSyntaxInvocation = "vb.syntax.invocation.v1";
    public const string VisualBasicSyntaxCallGraph = "vb.syntax.callgraph.v1";
    public const string VisualBasicSyntaxObjectCreation = "vb.syntax.objectcreation.v1";
    public const string VisualBasicSyntaxEventWiring = "vb.syntax.event-wiring.v1";
    public const string VisualBasicSqlArgument = "vb.syntax.sql-text-argument.v1";
    public const string VisualBasicSyntaxDatabaseOperation = "vb.syntax.database-operation.v1";
    public const string VisualBasicSyntaxDatabaseParameter = "vb.syntax.database-parameter.v1";
    public const string CSharpRazorSemanticModelBinding = "csharp.razor.semantic-model-binding.v1";
    public const string CSharpRazorSemanticModelBindingGap = "csharp.razor.semantic-model-binding-gap.v1";
    public const string CSharpSemanticPropertyMapping = "csharp.semantic.propertymapping.v1";
    public const string CSharpSemanticPropertyMappingGap = "csharp.semantic.propertymapping-gap.v1";
    public const string DatabaseFrameworkMigrationDeclaration = "database.framework-migration.declaration.v1";
    public const string DatabaseFrameworkMigrationOperation = "database.framework-migration.operation.v1";
    public const string DatabaseFrameworkMigrationGap = "database.framework-migration.gap.v1";
    public const string DatabaseFrameworkMigrationContextLink = "database.framework-migration.context-link.v1";
    public const string DatabaseEfCoreProviderConfig = "database.efcore.provider-config.v1";
    public const string DatabaseFrameworkMigrationProviderScope = "database.framework-migration.provider-scope.v1";
    public const string BuildEnvironmentTargetFramework = "build.environment.target-framework.v1";
    public const string BuildEnvironmentToolset = "build.environment.toolset.v1";
    public const string BuildEnvironmentProjectFormat = "build.environment.project-format.v1";
    public const string BuildEnvironmentRestore = "build.environment.restore.v1";
    public const string BuildEnvironmentGeneratedFiles = "build.environment.generated-files.v1";
    public const string BuildEnvironmentWorkspaceDiagnostic = "build.environment.workspace-diagnostic.v1";
    public const string AnalyzerCapabilitySemantic = "analyzer.capability.semantic.v1";
    public const string AnalyzerCapabilitySyntaxFallback = "analyzer.capability.syntax-fallback.v1";
    public const string AnalyzerCapabilityProjectConfig = "analyzer.capability.project-config.v1";
    public const string AnalyzerCapabilityPackageRestore = "analyzer.capability.package-restore.v1";
    public const string AnalyzerCapabilityGeneratedDesignTime = "analyzer.capability.generated-design-time.v1";
    public const string AnalyzerCapabilityLegacyToolchain = "analyzer.capability.legacy-toolchain.v1";
    public const string AnalyzerCapabilityDownstreamCoverage = "analyzer.capability.downstream-coverage.v1";
    public const string HttpClientInvocation = "http.client.invocation.v1";
    public const string DatabaseEntityFramework = "database.ef.v1";
    public const string DatabaseOperationCallPattern = "database.operation.call-pattern.v1";
    public const string DatabaseDapperInvocation = "database.dapper.invocation.v1";
    public const string DatabaseSqlText = "database.sql.text.v1";
    public const string DatabaseSqlShape = "database.sql.shape.v1";
    public const string DatabaseSqlContextDeclaration = "database.sql.context.declaration.v1";
    public const string DatabaseSqlContextSyntax = "database.sql.context.syntax.v1";
    public const string DatabaseSqlContextGap = "database.sql.context.gap.v1";
    public const string DatabaseSqlSecretBearingStep = "database.sql.secret-bearing-step.v1";
    public const string DatabaseSqlSecretTextCandidate = "database.sql.secret-text-candidate.v1";
    public const string DatabaseSqlSecretSafetyGap = "database.sql.secret-safety-gap.v1";
    public const string DatabasePostgresArchiveLink = "database.postgres.archive-link.v1";
    public const string DatabasePostgresArchiveLinkPrerequisite = "database.postgres.archive-link.prerequisite.v1";
    public const string DatabasePostgresArchiveLinkGap = "database.postgres.archive-link.gap.v1";
    public const string DatabasePostgresPermissionStatement = "database.postgres.permission.statement.v1";
    public const string DatabasePostgresPermissionPrerequisite = "database.postgres.permission.prerequisite.v1";
    public const string DatabasePostgresPermissionCoverage = "database.postgres.permission.coverage.v1";
    public const string DatabasePostgresPermissionGap = "database.postgres.permission.gap.v1";
    public const string DatabasePostgresSchemaMigration = "database.postgres.schema-migration.v1";
    public const string DatabasePostgresSchemaMigrationGap = "database.postgres.schema-migration.gap.v1";
    // Engine-unknown rules: the statement shape was recognized by shared SQL grammar,
    // but no explicit engine evidence attributes it to PostgreSQL.
    public const string DatabaseSqlPermissionStatement = "database.sql.permission.statement.v1";
    public const string DatabaseSqlPermissionGap = "database.sql.permission.gap.v1";
    public const string DatabaseSqlSchemaMigration = "database.sql.schema-migration.v1";
    public const string DatabaseSqlSchemaMigrationGap = "database.sql.schema-migration.gap.v1";
    public const string DatabaseSqlProjectRefactorIntent = "database.sql-project.refactor-intent.v1";
    public const string DatabaseSqlProjectRefactorIntentGap = "database.sql-project.refactor-intent.gap.v1";
    public const string DatabaseSqlOwnership = "database.sql.ownership.v1";
    public const string DatabaseSqlOwnershipGap = "database.sql.ownership.gap.v1";
    public const string DatabaseSqlProviderAttribution = "database.sql.provider-attribution.v1";
    public const string TypeScriptDeclarativeDbSettings = "typescript.database.declarative-settings.v1";
    public const string TypeScriptDatabaseSqlResource = "typescript.database.sql-resource.v1";
    public const string TypeScriptDeclarativeDbSettingsGap = "typescript.database.declarative-settings.gap.v1";
    public const string PythonDeclarativeDbSettings = "python.database.declarative-settings.v1";
    public const string PythonDatabaseSqlResource = "python.database.sql-resource.v1";
    public const string PythonDeclarativeDbSettingsGap = "python.database.declarative-settings.gap.v1";
    public const string JvmDeclarativeDbSettings = "jvm.database.declarative-settings.v1";
    public const string JvmDatabaseSqlResource = "jvm.database.sql-resource.v1";
    public const string JvmDeclarativeDbSettingsGap = "jvm.database.declarative-settings.gap.v1";
    public const string SwiftDeclarativeDbSettings = "swift.database.declarative-settings.v1";
    public const string SwiftDatabaseSqlResource = "swift.database.sql-resource.v1";
    public const string SwiftDeclarativeDbSettingsGap = "swift.database.declarative-settings.gap.v1";
    public const string BuildMsBuildBinlogObservation = "build.msbuild-binlog.observation.v1";
    public const string BuildMsBuildBinlogGap = "build.msbuild-binlog.gap.v1";
    public const string DatabaseSqlOperatorRunbookPacket = "database.sql.operator-runbook-packet.v1";
    public const string DatabaseSqlValidationSummaryObservation = "database.sql.validation-summary.observation.v1";
    public const string DatabaseSqlValidationSummaryGap = "database.sql.validation-summary.gap.v1";
    public const string PackageDecisionRecord = "package.decision.record.v1";
    public const string PackageDecisionCorrelation = "package.decision.correlation.v1";
    public const string ConfigKey = "config.key.v1";
    public const string LegacyWcfConfig = "legacy.wcf.config.v1";
    public const string LegacyWcfContract = "legacy.wcf.contract.v1";
    public const string LegacyWcfHost = "legacy.wcf.host.v1";
    public const string LegacyWcfMetadata = "legacy.wcf.metadata.v1";
    public const string LegacyWcfOperationNormalization = "legacy.wcf.operation-normalization.v1";
    public const string LegacyWcfMapping = "legacy.wcf.mapping.v1";
    public const string LegacyAsmxHost = "legacy.asmx.host.v1";
    public const string LegacyAsmxService = "legacy.asmx.service.v1";
    public const string LegacyAsmxOperation = "legacy.asmx.operation.v1";
    public const string LegacyAsmxClient = "legacy.asmx.client.v1";
    public const string LegacyAsmxMetadata = "legacy.asmx.metadata.v1";
    public const string LegacyAsmxConfig = "legacy.asmx.config.v1";
    public const string LegacyAsmxMapping = "legacy.asmx.mapping.v1";
    public const string LegacyRemotingApi = "legacy.remoting.api.v1";
    public const string LegacyRemotingMarshalByRef = "legacy.remoting.marshal-by-ref.v1";
    public const string LegacyRemotingChannel = "legacy.remoting.channel.v1";
    public const string LegacyRemotingRegistration = "legacy.remoting.registration.v1";
    public const string LegacyRemotingConfig = "legacy.remoting.config.v1";
    public const string LegacyWebFormsInventory = "legacy.webforms.inventory.v1";
    public const string LegacyWebFormsPublishMap = "legacy.webforms.publish-map.v1";
    public const string LegacyWebFormsComposition = "legacy.webforms.composition.v1";
    public const string LegacyWebFormsEventBinding = "legacy.webforms.event-binding.v1";
    public const string LegacyWebFormsHandlerResolution = "legacy.webforms.handler-resolution.v1";
    public const string LegacyWebFormsDesignerControl = "legacy.webforms.designer-control.v1";
    public const string LegacyWebFormsEventFlow = "legacy.webforms.event-flow.v1";
    public const string LegacyWebFormsLogicSignal = "legacy.webforms.logic-signal.v1";
    public const string LegacyWebFormsLifecycleContext = "legacy.webforms.lifecycle-context.v1";
    public const string LegacyWebFormsAngularServiceHttp = "legacy.webforms.angularjs-service-http.v1";
    public const string LegacyWebFormsAngularClick = "legacy.webforms.angularjs-click.v1";
    public const string LegacyWebFormsScriptBundles = "legacy.webforms.script-bundles.v1";
    public const string LegacyWebFormsClientScript = "legacy.webforms.client-script.v1";
    public const string LegacyWebFormsInlineClientBehavior = "legacy.webforms.inline-client-behavior.v1";
    public const string LegacyWebFormsInlineClientHttpRequest = "legacy.webforms.inline-client-http-request.v1";
    public const string LegacyWebFormsClientHttpHandlerResolution = "legacy.webforms.client-http-handler-resolution.v1";
    public const string LegacyWebFormsServerBehavior = "legacy.webforms.server-behavior.v1";
    public const string LegacyWebFormsInlineServerExpression = "legacy.webforms.inline-server-expression.v1";
    public const string LegacyWebFormsPostBackTarget = "legacy.webforms.postback-target.v1";
    public const string LegacyWebFormsDataBinding = "legacy.webforms.data-binding.v1";
    public const string LegacyWebFormsModernizationPacket = "legacy.webforms.modernization-packet.v1";
    public const string DiagnosticWebFormsRawExactCallEvidence = "diagnostic.webforms.raw-exact-call-evidence.v1";
    public const string DiagnosticWebFormsAnonymousCodePathReview = "diagnostic.webforms.anonymous-code-path-review.v1";
    public const string LegacyWinFormsInventory = "legacy.winforms.inventory.v1";
    public const string LegacyWinFormsControl = "legacy.winforms.control.v1";
    public const string LegacyWinFormsEventBinding = "legacy.winforms.event-binding.v1";
    public const string LegacyWinFormsHandlerResolution = "legacy.winforms.handler-resolution.v1";
    public const string LegacyWinFormsNavigation = "legacy.winforms.navigation.v1";
    public const string LegacyWinFormsCallbackBoundary = "legacy.winforms.callback-boundary.v1";
    public const string LegacyWinFormsHandlerFlow = "legacy.winforms.handler-flow.v1";
    public const string LegacyWinFormsResourceMetadata = "legacy.winforms.resource-metadata.v1";
    public const string LegacyAspNetSurface = "legacy.aspnet.surface.v1";
    public const string LegacyAspNetRoute = "legacy.aspnet.route.v1";
    public const string LegacyAspNetConfig = "legacy.aspnet.config.v1";
    public const string LegacyAspNetHandler = "legacy.aspnet.handler.v1";
    public const string LegacyAspNetPageMethod = "legacy.aspnet.page-method.v1";
    public const string LegacyAspNetNavigation = "legacy.aspnet.navigation.v1";
    public const string LegacyAspNetIdentityState = "legacy.aspnet.identity-state.v1";
    public const string LegacyWebFormsBatchDataMovement = "legacy.webforms.batch-data-movement.v1";
    public const string LegacyDataMetadataInventory = "legacy.data.metadata.inventory.v1";
    public const string LegacyDataDbml = "legacy.data.dbml.v1";
    public const string LegacyDataEdmx = "legacy.data.edmx.v1";
    public const string LegacyDataEdmxSymbolComposition = "legacy.data.edmx.symbol-composition.v1";
    public const string LegacyDataTypedDataSet = "legacy.data.typed-dataset.v1";
    public const string LegacyDataConfig = "legacy.data.config.v1";
    public const string LegacyDataGeneratedLink = "legacy.data.generated-link.v1";
    public const string LegacyDataModelIdentity = "legacy.data.model.identity.v1";
    public const string LegacyDataModelRelationship = "legacy.data.model.relationship.v1";
    public const string LegacyDataOrmNHibernate = "legacy.data.orm.nhibernate.v1";
    public const string LegacyDataOrmUnsupported = "legacy.data.orm.unsupported.v1";
    public const string LegacyDataModelGeneratedLink = "legacy.data.model.generated-link.v1";
    public const string LegacyDataModelSurface = "legacy.data.model.surface.v1";
    public const string LegacyAccessDatabaseInventory = "legacy.access.database.inventory.v1";
    public const string LegacyAccessSchema = "legacy.access.schema.v1";
    public const string LegacyAccessQuery = "legacy.access.query.v1";
    public const string LegacyAccessExternalLink = "legacy.access.external-link.v1";
    public const string LegacyAccessUiSurface = "legacy.access.ui-surface.v1";
    public const string LegacyAccessBinding = "legacy.access.binding.v1";
    public const string LegacyAccessVba = "legacy.access.vba.v1";
    public const string LegacyAccessEventBinding = "legacy.access.event-binding.v1";
    public const string LegacyAccessMacroGap = "legacy.access.macro-gap.v1";
    public const string LegacyAccessCoverageGap = "legacy.access.coverage-gap.v1";
    public const string LegacyAccessDesignInput = "legacy.access.design-input.v1";
    public const string LegacyAccessScreenDataFlow = "legacy.access.screen-data-flow.v1";
    public const string LegacyAccessCopyCloneCandidate = "legacy.access.copy-clone-candidate.v1";
    public const string LegacyFlowInputAvailability = "legacy.flow.input-availability.v1";
    public const string LegacyFlowRootSelection = "legacy.flow.root-selection.v1";
    public const string LegacyFlowStaticTraversal = "legacy.flow.static-traversal.v1";
    public const string LegacyFlowParameterForwardUnavailable = "legacy.flow.parameter-forward-unavailable.v1";
    public const string LegacyFlowClassification = "legacy.flow.classification.v1";
    public const string LegacyFlowGapPropagation = "legacy.flow.gap-propagation.v1";
    public const string LegacyFlowRedaction = "legacy.flow.redaction.v1";
    public const string LegacyFlowReport = "legacy.flow.report.v1";
    public const string ContractDeltaReduction = "contract.delta.reduce.v1";
    public const string ContractDeltaInput = "contract.delta.input.v2";
    public const string ContractDeltaImpact = "contract.delta.impact.v2";
    public const string ContractDeltaContext = "contract.delta.context.v2";
    public const string EndpointAlignment = "endpoint.alignment.v1";
    public const string RazorBinding = "csharp.razor.binding.v1";
    public const string RazorFormTarget = "csharp.razor.form-target.v1";
    public const string RazorModelBinding = "csharp.razor.model-binding.v1";
    public const string RazorBindingGap = "csharp.razor.binding-gap.v1";
    public const string MessageSurfacePublish = "message.surface.publish.v1";
    public const string MessageSurfaceConsume = "message.surface.consume.v1";
    public const string MessageSurfaceBinding = "message.surface.binding.v1";
    public const string MessageSurfaceIdentity = "message.surface.identity.v1";
    public const string MessageSurfaceCombine = "message.surface.combine.v1";
    public const string MessageSurfaceCandidateEdge = "message.surface.candidate-edge.v1";
    public const string MessageSurfacePaths = "message.surface.paths.v1";
    public const string MessageSurfaceReducer = "message.surface.reducer.v1";
    public const string MessageSurfaceGap = "message.surface.gap.v1";
    public const string MessageFlowContext = "message.flow.context.v1";
    public const string MessageFlowGap = "message.flow.gap.v1";
    public const string ReverseImpactTraversal = "impact.reverse.traversal.v1";
    public const string ReverseImpactGap = "impact.reverse.gap.v1";
    public const string DotNetCompiledInput = "dotnet.compiled.input.v1";
    public const string DotNetCompiledAssembly = "dotnet.compiled.assembly.v1";
    public const string DotNetCompiledMember = "dotnet.compiled.member.v1";
    public const string DotNetCompiledGap = "dotnet.compiled.gap.v1";
    public const string DotNetCompiledSourceIdentity = "dotnet.compiled.source-identity.v1";
    public const string DotNetPdbInput = "dotnet.compiled.pdb-input.v1";
    public const string DotNetPdbIdentity = "dotnet.compiled.pdb-identity.v1";
    public const string DotNetPdbSequencePoint = "dotnet.compiled.sequence-point.v1";
    public const string DotNetPdbGap = "dotnet.compiled.pdb-gap.v1";
    public const string DotNetIlBody = "dotnet.compiled.il-body.v1";
    public const string DotNetIlCall = "dotnet.compiled.il-call.v1";
    public const string DotNetIlLateBindingCensus = "dotnet.il.late-binding-census.v1";
    public const string DotNetIlValues = "dotnet.compiled.il-values.v1";
    public const string DotNetIlCommandBinding = "dotnet.compiled.il-command-binding.v1";
    public const string DotNetIlSqlShape = "dotnet.compiled.il-sql-shape.v1";
    public const string DotNetIlSqlObjectPath = "dotnet.compiled.il-sql-object-path.v1";
    public const string DotNetSemanticLinqPipeline = "dotnet.semantic.linq-pipeline.v1";
    public const string DotNetIlSqlLifecycle = "dotnet.compiled.il-sql-lifecycle.v1";
    public const string DotNetIlGap = "dotnet.compiled.il-gap.v1";
    public const string DotNetIlRewrite = "dotnet.compiled.il-rewrite.v1";
    public const string DotNetIlRewriteGap = "dotnet.compiled.il-rewrite-gap.v1";
    public const string DotNetIlRewritePdb = "dotnet.compiled.il-rewrite-pdb.v1";
    public const string DotNetIlRewritePdbGap = "dotnet.compiled.il-rewrite-pdb-gap.v1";
}

public static class ScannerVersions
{
    public const string TraceMap = TraceMapDiagnostics.ToolVersion;
    public const string RepoManifestExtractor = "repo-manifest/0.1.0";
    public const string FileInventoryExtractor = "file-inventory/0.1.0";
    public const string ProjectFileExtractor = "project-file/0.5.0"; // 0.5.0: qualified NuGet declarations; 0.4.2: bounded producer input/edge gaps and attributed summary omissions; 0.4.1: final-value producer gates and bounded dependency provenance/gaps; 0.2.0: CPM pins + versionOverride (#804); 0.3.0: PackageProduced facts (#818); 0.4.0: SDK-default identity tiers — packageIdProvenance (declared/interpolated/derived-default), bounded $(MSBuildProjectName) evaluation, pack signals and ProjectReference pack dependencies
    public const string DepsJsonExtractor = "deps-json/0.1.0";
    public const string CiWorkflowExtractor = "ci-workflow/0.4.10"; // 0.4.10: CONFIGURATION-AWARE CONDITIONED IDENTITY — a conditioned identity branch whose condition is provably false under the KNOWN pack configuration (-c/--configuration on direct pack steps; the operator-asserted ci-hints.v1 optional configuration field for hint sweeps) no longer poisons a resolvable head declaration (live estate: ReleaseBench-conditioned Alt.* groups hid org-prefixed head identities estate-wide); $(Platform) stays sticky (platforms are never guessed); Target-scoped and inherited-phase conditioned claims keep the conservative refusal; the hints parse gains the validated optional field. Digest changes — cache contract bump, never silent resume. 0.4.9: // 0.4.9: preserve unattributed direct pack evidence over same-package hints. 0.4.8: PARALLEL CLAIMS — the hint sweep emits alongside PROJECT-LANE claims (a metadata csproj no longer hides the shared workflow's pack intent from fusion; class precedence labels ci-defined, the project claim persists as shadow); direct ci-pack-step rows still defer (stronger ci signal). Digest changes (claimed projects now derive) — cache contract bump, never silent resume. 0.4.7: ONE PROJECT, ONE IDENTITY — a physical project claimed with two package identities (a -p:PackageId step + the filename default from another step or the hint sweep) collapsed to the strongest tier (declared outranks derived-default; suppressed claim = typed ci-producer-identity-conflict gap; distinct declared IDs remain separate claims; matching derived IDs retain version evidence). Extraction-policy change: bump per the cache contract, never silently resume. 0.4.6: inherited imports always gap; sticky target-scoped packability; legacy explicit ids use bounded guards. 0.4.5: three-phase identity precedence (props -> body -> targets, per-property last-wins) replaces round-7 conservative mixed-refusal — props-side PackageId resolves over body AssemblyName, targets overrides both; typed hints errors name element+shape (collapse message) // 0.4.4: inherited identity consulted BEFORE the body chain (props-side PackageId outranks body AssemblyName; targets overrides both — mixed cases conservatively refuse); Otherwise branches treated as conditional (no Condition attribute, fires when no When matched) // 0.4.3: conditioned IsPackable=false checks unprovable BEFORE NotPackable (round-5 order bug — silent skip); conditioned identity branches never resolve (DeclaresIdentity refusal); IsConditioned walks ALL ancestors (Choose/When); direct-pack declared-id rows carry provenance+source (no blanket derived-default); direct-pack gaps name the packed project // 0.4.2: Condition attributes honored — conditioned IsPackable (body or inherited) is unprovable (never a definitive skip), conditioned central Test.Sdk emits a typed conditional-test-sdk gap instead of silently dropping producers (live estate casualties: whole services vanished with zero gaps) // 0.4.1: non-literal IsPackable refuses (unprovable-packable gap, never guessed); ANY project-level Import refuses (expression imports bypassed the .props/.targets suffix guard); nearest Directory.Build Test.Sdk references mark test projects; CI bounded digest includes the resolved identity + source; ci-hints rejects duplicate JSON properties // 0.4.0: FULL identity chain under CI pack intent — a declared PackageId/AssemblyName (bounded-evaluated) IS the id (declared-id tier), filename default only as the last resort; recovers 88 honest producers the filename-only guard dropped // 0.3.1: custom imports and linked Directory.Build metadata refuse to derive (typed gaps); strict-UTF-8 hints file // 0.3: guarded derived ids (AssemblyName/Directory.Build identity defers to the project lane — typed gap, never a wrong filename id) + parser-backed hint calls (0.2's raw-line scan removed); policy change — no cache resumes silently (the versions-verb contract's first live catch: 0.2.0's unchanged set would have silently reused stale scans). 0.2: derived-default ids from the packed project filename
    public const string NuGetLockfileExtractor = "nuget-lockfile/0.1.0";
    public const string BuildEnvironmentExtractor = "build-environment/0.6.1";
    public const string AnalyzerCapabilityExtractor = "analyzer-capability/0.1.0";
    public const string CSharpSyntaxExtractor = "csharp-syntax/0.6.0";
    public const string CSharpAspNetSyntaxRouteExtractor = "csharp-aspnet-syntax-route/0.1.0";
    public const string CSharpIntegrationSyntaxExtractor = "csharp-integration-syntax/0.4.2";
    public const string CSharpSemanticExtractor = "csharp-semantic/0.27.1";
    public const string VisualBasicSemanticExtractor = "vb-semantic/0.15.0";
    public const string VisualBasicSyntaxExtractor = "vb-syntax/0.6.1";
    public const string CSharpPropertyMappingExtractor = "csharp-property-mapping/0.5.0";
    public const string FrameworkMigrationEvidenceExtractor = "framework-migration/0.4.0"; // 0.4.0: extract migration [DbContext] links, bound EF Core provider configuration calls, and protect provider argument spans (#1030); 0.3.0: initial bounded EF Core migration declaration/operation extractor
    public const string FrameworkMigrationSyntaxFallbackExtractor = "framework-migration-syntax-fallback/0.2.0"; // 0.2.0: Tier3 syntax fallback for migration [DbContext] links and EF Core provider configuration calls with secret-span protection (#1030)
    public const string EfCoreMigrationContextLinkExtractor = "efcore-migration-context-link/0.1.0"; // 0.1.0: cross-project EF Core migration-to-context-to-provider scope resolution (#1030)
    public const string ManagedMetadataExtractor = "managed-metadata/0.2.0+cecil-0.11.6"; // 0.2.0: ManagedAssemblyDeclared gains runtimeFloor* properties (#853)
    public const string SourceMetadataReconciliationExtractor = "source-metadata-reconciliation/0.5.0";
    public const string PortablePdbExtractor = "portable-pdb/0.1.0+srm-10.0.0+cecil-0.11.6";
    public const string IlBodyEvidenceExtractor = "il-body-evidence/0.2.71+srm-10.0.0+cecil-0.11.6"; // 0.2.71: P2 interpreter trio (#926/#927/#928) — validate stelem.ref against retained array element type (lifecycle-array-store-type), unbox.any System.Boolean on boxed-bool preserves payload after reference-truth branches, and gate mixed/literal digest-mismatch folding on binary CompareString mode (Option Compare Text / unknown mode keeps string-compare hypothetical). 0.2.70: bounded local string-array snapshots for exact framework Concat(String[]) with fail-closed escape/mutation/merge handling. 0.2.69: diagnostic-only root work accounting and work-limit fork census; budgets and interpreter outcomes unchanged. 0.2.68 review follow-up: literal-literal equality compares digests (identical digests are the same interned literal — never fold unequal), and the VB both-literal fold is binary-only (Option Compare Text keeps the hypothetical marker; extends the #928 class). 0.2.68: string-compare markers key forks by their carried provenance (independent values keep independent decisions; the marker kind fell to "site" and under-keyed), and the census-driven capacity raise 128->256 paths / 12->16 sites (the two-string root shape carries ~8 genuine runtime binaries). 0.2.67: review round 5 — concatenations containing digest-only literals stay unbound, ToArray validates every element against the requested type, and the equality-only nonzero marker resolves solely against zero. 0.2.66: review round 4 — unbound-int comparison polarity (every strict relation vs 0/1 negates the equal-assumption), digest-mismatched string comparisons return an equality-only nonzero marker (ordering consumers refuse), and array casts validate the element type (tok:/t: prefixes compared bare). 0.2.65: review round 3 — unsigned ordering honored in short branch forms (.un.s), IsNothing returns the raw null-equality test (never negated), same-form plain-string equality compares texts, and concrete checked-overflow arithmetic refuses by name. 0.2.64: review round 2 — merges of written sources refuse, executed output parameters read back unknown, boxed booleans retain their runtime type, and derived-exact strings compare against ldstr digests by digest reconstruction (the ordinal shortcut never crosses the plain/digest forms — it had silently mis-folded the type-name dispatch). 0.2.63: review fixes — per-opcode strict integer comparisons (cgt is x>y, never !(x<y); .un compares unsigned) and the Fill count stays an unbound integer (fork on 0/1 compares, refuse equality, discard fine). 0.2.62: external-detach unsubscribe (an unmatched InfoMessage remove_InfoMessage of a tracked-shape handler records unsubscribe-external instead of refusing; the external subscription stays unproven). 0.2.61: both-null fold in the reference non-null test (cgt.un/clt.un with both operands proven null resolves to the is-null constant; pinned by the Cecil-rewritten Release-shape pin). 0.2.56: indexed For battery (sub/sub.ovf, length-k bounds, full .s/.un branch family, backward counted loops, get_Count/get_Item, IsNothing/IsDBNull)
    public const string IlRewriteEvidenceExtractor = "il-rewrite-evidence/0.1.1+srm-10.0.0+cecil-0.11.6";
    public const string IlRewritePdbEvidenceExtractor = "il-rewrite-pdb-evidence/0.1.0+srm-10.0.0+cecil-0.11.6";
    public const string ConfigExtractor = "config/0.1.0";
    public const string SqlTextExtractor = "sql-text/0.1.0";
    public const string SqlShapeExtractor = "sql-shape/0.2.1"; // 0.2.1: align PostgreSQL dollar-quote tag validation and Unicode identifier handling with shared SQL lexer (#1022)
    public const string SqlExecutionContextExtractor = "sql-execution-context/0.2.2"; // 0.2.2: distinguish identifier-internal $ tags from PostgreSQL dollar-quoted bodies in shared SQL lexer (#1022); 0.2.1: split standalone GO batch separators in shared SQL lexer, report out-of-range sidecar ordinals, and guard v1 sidecar bindings against GO ordinal shifts (#1040, #1041); 0.2.0: engineFamily comes from engine evidence, not the recognized shape; facts gain engineEvidence and dialectMarkers; declared-engine-syntax-conflict gap (#1025)
    public const string SqlSecretSafetyExtractor = "sql-secret-safety/0.1.1"; // 0.1.1: inherits identifier-internal $ disambiguation from shared SQL lexer (#1022)
    public const string PostgresArchiveLinkExtractor = "postgres-archive-link/0.1.2"; // 0.1.2: inherits identifier-internal $ disambiguation from shared SQL lexer (#1022); 0.1.1: surfaces, prerequisites, edges and gaps carry the statement's engineFamily, engineEvidence and dialectMarkers (#1025)
    public const string PostgresPermissionEvidenceExtractor = "postgres-permission-evidence/0.2.1"; // 0.2.1: inherits identifier-internal $ disambiguation from shared SQL lexer (#1022); 0.2.0: portable permission statements use the engine-unknown database.sql.permission.* rules unless engine evidence is explicit; prerequisite candidates, coverage and gaps carry the engine evidence (#1025)
    public const string PostgresSchemaMigrationExtractor = "postgres-schema-migration/0.7.3"; // 0.7.3: inherits identifier-internal $ disambiguation from shared SQL lexer (#1022); 0.7.2: report omitted CREATE TABLE clauses (#1037); 0.7.1: inherits standalone GO batch boundary splitting and ambiguous v1 sidecar engine-declaration gating from shared SQL lexer/context (#1040, #1041); 0.7.0: shared DDL grammar emits engine-unknown Sql* facts under database.sql.schema-migration.v1; Postgres* facts require declared or format-control engine evidence (#1025)
    public const string SqlProjectRefactorExtractor = "sql-project-refactor/0.1.0";
    public const string ProjectOwnershipExtractor = "project-ownership/0.1.0";
    public const string SqlProviderAttributionExtractor = "sql-provider-attribution/0.1.0";
    public const string MsBuildBinlogExtractor = "msbuild-binlog/0.1.0";
    public const string LegacyWcfExtractor = "legacy-wcf/0.3.1";
    public const string LegacyAsmxExtractor = "legacy-asmx/0.2.0";
    public const string LegacyRemotingExtractor = "legacy-remoting/0.1.0";
    public const string LegacyWebFormsExtractor = "legacy-webforms/0.38.9";
    public const string WebFormsPublishMapExtractor = "webforms-publish-map/0.1.3";
    public const string LegacyWinFormsExtractor = "legacy-winforms/0.1.0";
    public const string LegacyAspNetExtractor = "legacy-aspnet/0.2.0";
    public const string LegacyBatchDataMovementExtractor = "legacy-batch-data-movement/0.2.0";
    public const string LegacyDataExtractor = "legacy-data/0.1.1";
    public const string LegacyDataSymbolComposition = "legacy-data-composition/0.1.0";
    public const string AccessExtractor = "legacy-access/0.3.2";
    public const string EndpointAlignment = "endpoint-alignment/0.1.0";
    public const string LinqPipelineEvidenceExtractor = "linq-pipeline-evidence/0.2.0";
    public const string RazorBindingExtractor = "csharp-razor-binding/0.1.0";
}
