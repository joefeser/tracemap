using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace TraceMap.Core;

public static class ScanEngine
{
    public static ScanResult Scan(ScanOptions options) => Scan(options, CancellationToken.None);

    public static ScanResult Scan(ScanOptions options, CancellationToken cancellationToken) =>
        Scan(options, receiptRecorder: null, cancellationToken);

    public static ScanResult Scan(
        ScanOptions options,
        ScanReceiptRecorder? receiptRecorder,
        CancellationToken cancellationToken = default,
        ScanProgressReporter? progress = null)
    {
        using var scanOperation = TraceMapDiagnostics.StartScan(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var repoPath = Path.GetFullPath(options.RepoPath);
        var outputPath = Path.GetFullPath(options.OutputPath);
        if (!Directory.Exists(repoPath))
        {
            throw new DirectoryNotFoundException($"Repository path does not exist: {repoPath}");
        }

        if (options.CompiledOnly && ((options.CompiledInputPaths?.Count ?? 0) == 0
            || options.Restore || options.ExactSourceScope
            || options.SolutionPaths is { Count: > 0 } || options.ProjectPaths is { Count: > 0 }
            || options.IncludeGlobs is { Count: > 0 } || options.ExcludeGlobs is { Count: > 0 }
            || options.TargetFramework is not null || options.BinlogPaths is { Count: > 0 }
            || options.WebFormsVbImportContextPath is not null || options.VisualBasicCompilationContextPath is not null
            || options.IndexCiProducers || options.IndexDepsJson || options.WebFormsIisMount is not null))
            throw new ArgumentException("CompiledOnlyRequiresInputsAndNoSourceAnalysisOptions", nameof(options));

        GitMetadata git;
        IReadOnlyList<FileInventoryItem> fullInventory;
        IReadOnlyList<FileInventoryItem> inventory;
        using var discoveryReceipt = receiptRecorder?.StartStage("discovery", "inventory-and-identity");
        try
        {
            using (var discoveryOperation = TraceMapDiagnostics.StartPhase("scan", TraceMapDiagnosticPhases.Discovery, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.RepositoryIdentity);
                git = GitMetadataProvider.Detect(repoPath);
                cancellationToken.ThrowIfCancellationRequested();
                receiptRecorder?.Bind(git);
                progress?.FinishStage(
                    ScanProgressReporter.ScanOperation,
                    ScanProgressStages.RepositoryIdentity,
                    "completed");
                MsBuildBinlogExtractor.ValidateCommitBinding(git.CommitSha, options.BinlogPaths, options.BinlogCommitSha);
                progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.Inventory);
                var sourcePathComparer = CSharpSemanticExtractor.CreateSourcePathComparer(repoPath);
                fullInventory = options.CompiledOnly ? [] : FileInventory.Collect(
                    repoPath,
                    outputPath,
                    options.ExcludeGlobs,
                    sourcePathComparer,
                    options.IncludeGlobs,
                    ExactSourceEnumerationLimit(options));
                inventory = ApplyScope(fullInventory, repoPath, options);
                ValidateExactSourceScope(fullInventory, inventory, options, sourcePathComparer);
                cancellationToken.ThrowIfCancellationRequested();
                progress?.FinishStage(
                    ScanProgressReporter.ScanOperation,
                    ScanProgressStages.Inventory,
                    "completed",
                    counts: new Dictionary<string, long> { ["files"] = inventory.Count });
                discoveryOperation.RecordItems(inventory.Count);
                discoveryOperation.Complete(TraceMapDiagnosticOutcome.Succeeded);
                discoveryReceipt?.Complete("succeeded", "unchanged", "inventory-and-commit-observed");
            }
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                progress?.FailActiveStage(ScanProgressReporter.ScanOperation, "SCAN_DISCOVERY_FAILED");
            }

            discoveryReceipt?.Fail(ex, "stage-started");
            throw;
        }

        IReadOnlyDictionary<string, string> semanticInputSnapshot;
        SemanticExtractionResult semanticResult;
        SemanticExtractionResult csharpSemanticResult;
        bool semanticToolchainReducedCoverage;
        using var semanticReceipt = receiptRecorder?.StartStage("semantic-analysis", "compiler-and-syntax-analysis");
        try
        {
            progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SourceSnapshotCapture);
            try
            {
                semanticInputSnapshot = CaptureSemanticInputSnapshot(repoPath, fullInventory, cancellationToken);
            }
            catch (SourceInventoryException ex)
            {
                throw new SourceSnapshotException(ex, ["source input re-read failed"]);
            }

            progress?.FinishStage(
                ScanProgressReporter.ScanOperation,
                ScanProgressStages.SourceSnapshotCapture,
                "completed");
            progress?.FinishStage(
                ScanProgressReporter.ScanOperation,
                ScanProgressStages.ProjectSelection,
                "completed",
                counts: ProjectSelectionCounts(inventory));
            progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SourceSemanticAnalysis);
            using (var semanticOperation = TraceMapDiagnostics.StartPhase("scan", TraceMapDiagnosticPhases.SemanticAnalysis, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                csharpSemanticResult = options.CompiledOnly
                    ? new SemanticExtractionResult([], [], false, true)
                    : CSharpSemanticExtractor.Extract(
                    repoPath,
                    inventory,
                    options,
                    fullInventory,
                    cancellationToken,
                    progress);
                semanticResult = csharpSemanticResult;
                // A C# restore does not establish coverage of independent VB targets.
                // Preserve the explicit restore request; repeated solution restores are
                // preferable to silently omitting an unproven target.
                var visualBasicSemanticResult = options.CompiledOnly
                    ? new SemanticExtractionResult([], [], false, true)
                    : VisualBasicSemanticExtractor.Extract(
                    repoPath,
                    inventory,
                    options,
                    fullInventory,
                    cancellationToken,
                    progress);
                semanticResult = SemanticExtractionResultMerge.Merge(semanticResult, visualBasicSemanticResult);
                semanticToolchainReducedCoverage = options.CompiledOnly || HasToolchainSemanticReduction(semanticResult);
                var semanticStageCoverage = semanticResult.Attempted
                    ? semanticToolchainReducedCoverage ? "semantic-reduced" : "semantic"
                    : semanticToolchainReducedCoverage ? "syntax-reduced" : "syntax";
                cancellationToken.ThrowIfCancellationRequested();
                var generatedInputs = CaptureGeneratedCompilationInputs(repoPath, fullInventory, semanticResult);
                var generatedSnapshot = CaptureSemanticInputSnapshot(repoPath, generatedInputs, cancellationToken);
                semanticInputSnapshot = semanticInputSnapshot.Concat(generatedSnapshot)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                VerifySemanticInputSnapshot(repoPath, fullInventory.Concat(generatedInputs).ToArray(), semanticResult, semanticInputSnapshot, cancellationToken);
                semanticOperation.Complete(semanticToolchainReducedCoverage
                    ? TraceMapDiagnosticOutcome.Partial
                    : TraceMapDiagnosticOutcome.Succeeded);
                semanticReceipt?.Complete(
                    semanticToolchainReducedCoverage ? "partial" : "succeeded",
                    semanticStageCoverage,
                    "semantic-input-snapshot-verified",
                    retryability: SemanticRetryability(semanticToolchainReducedCoverage, semanticResult.GapFacts),
                    nextAction: semanticToolchainReducedCoverage ? "review-analysis-gaps" : "continue");
                progress?.FinishStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SourceSemanticAnalysis,
                    semanticToolchainReducedCoverage ? "partial" : "completed");
            }
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                progress?.FailActiveStage(ScanProgressReporter.ScanOperation, "SEMANTIC_STAGE_FAILED");
            }

            semanticReceipt?.Fail(ex, "stage-started");
            throw;
        }

        inventory = IncludeSemanticallyAnalyzedFiles(inventory, fullInventory, semanticResult);
        var discoveredSnapshotInventory = IncludeSemanticInputs(repoPath, inventory, fullInventory, semanticResult);
        if (options.ExactSourceScope)
        {
            ValidateExactSourceScope(fullInventory, inventory, options,
                CSharpSemanticExtractor.CreateSourcePathComparer(repoPath));
        }
        IReadOnlyList<FileInventoryItem> authoritativeSnapshotInventory;
        string sourceSnapshotDigest;
        using var preVerificationReceipt = receiptRecorder?.StartStage("source-verification", "pre-extraction-snapshot-verification");
        try
        {
            progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SourceVerification);
            var sourcePathComparer = CSharpSemanticExtractor.CreateSourcePathComparer(repoPath);
            var refreshedFullInventory = options.CompiledOnly ? Array.Empty<FileInventoryItem>() : FileInventory.Collect(
                repoPath,
                outputPath,
                options.ExcludeGlobs,
                sourcePathComparer,
                options.IncludeGlobs,
                ExactSourceEnumerationLimit(options));
            var refreshedInventory = ApplyScope(refreshedFullInventory, repoPath, options);
            refreshedInventory = IncludeSemanticallyAnalyzedFiles(
                refreshedInventory,
                refreshedFullInventory,
                semanticResult);
            var refreshedSnapshotInventory = IncludeSemanticInputs(
                repoPath,
                refreshedInventory,
                refreshedFullInventory,
                semanticResult);
            if (options.ExactSourceScope)
            {
                ValidateExactSourceScope(refreshedFullInventory, refreshedInventory, options,
                    sourcePathComparer);
            }
            VerifySourceSnapshotInventoryMembership(discoveredSnapshotInventory, refreshedSnapshotInventory);
            VerifySemanticInputSnapshot(
                repoPath,
                refreshedSnapshotInventory,
                semanticResult,
                semanticInputSnapshot,
                cancellationToken);
            fullInventory = refreshedFullInventory;
            inventory = refreshedInventory;
            authoritativeSnapshotInventory = refreshedSnapshotInventory;
            sourceSnapshotDigest = CreateSourceSnapshotDigest(repoPath, authoritativeSnapshotInventory, cancellationToken);
            progress?.FinishStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SourceVerification, "completed");
            preVerificationReceipt?.Complete("succeeded", "unchanged", "source-snapshot-verified");
        }
        catch (SourceInventoryException ex)
        {
            var transformed = new SourceSnapshotException(ex, ["source input re-read failed"]);
            progress?.FailActiveStage(ScanProgressReporter.ScanOperation, "SOURCE_VERIFICATION_FAILED");
            preVerificationReceipt?.Fail(transformed, "stage-started");
            throw transformed;
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                progress?.FailActiveStage(ScanProgressReporter.ScanOperation, "SOURCE_VERIFICATION_FAILED");
            }

            preVerificationReceipt?.Fail(ex, "stage-started");
            throw;
        }

        var solutions = inventory
            .Where(item => item.Kind == "Solution")
            .Select(item => item.RelativePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var compiledEvaluation = ScanProgressAmbient.Observe(ScanProgressStages.CompiledMetadata,
            () => ManagedMetadataExtractor.Evaluate(repoPath, git.CommitSha, options, cancellationToken));
        var pdbEvaluation = PortablePdbExtractor.Evaluate(repoPath, options, compiledEvaluation, cancellationToken);
        var ilEvaluation = ScanProgressAmbient.Observe(ScanProgressStages.IlDecode,
            () => IlBodyEvidenceExtractor.Evaluate(options, compiledEvaluation, cancellationToken));
        var ilRewriteEvaluation = IlRewriteEvidenceExtractor.Evaluate(options, cancellationToken);
        var ilRewritePdbEvaluation = IlRewritePdbEvidenceExtractor.Evaluate(options, ilRewriteEvaluation, cancellationToken);
        var webFormsPublishEvaluation = WebFormsPublishMapExtractor.Evaluate(repoPath, git.CommitSha, options, cancellationToken);
        var projects = inventory
            .Where(item => item.Kind is "Project" or "SqlProject" or "VisualBasicProject")
            .Select(item => item.RelativePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var targetFrameworkInfos = ProjectFileReader.ReadTargetFrameworks(repoPath, inventory);
        var targetFrameworks = targetFrameworkInfos
            .Select(item => item.TargetFramework)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        var semanticallyAnalyzedFiles = GetSemanticallyAnalyzedFiles(semanticResult);
        var migrationSyntaxFallback = FrameworkMigrationEvidenceExtractor.ExtractSyntaxFallback(
            repoPath,
            inventory,
            semanticallyAnalyzedFiles);
        var migrationFallbackGaps = migrationSyntaxFallback.Gaps
            .Select(GetGapMessage)
            .ToArray();
        var semanticKnownGaps = git.KnownGaps
            .Concat(options.CompiledOnly ? ["SourceAnalysisExcludedByCompiledOnly: source inventory, MSBuild, semantic and syntax analysis were explicitly excluded; source snapshot covers zero files."] : [])
            .Concat(semanticResult.GapFacts.Select(GetGapMessage))
            .Concat(migrationFallbackGaps)
            .Concat(compiledEvaluation.KnownGaps)
            .OrderBy(gap => gap, StringComparer.Ordinal)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var depsJson = options.IndexDepsJson ? DepsJsonExtractor.Read(options, cancellationToken) : null;
        var producerReadGaps = new List<ProducedPackageReadGap>();
        var producedPackages = ProjectFileReader.ReadProducedPackages(repoPath, inventory, producerReadGaps);
        var ciProducers = options.IndexCiProducers
            ? CiWorkflowProducerExtractor.Read(options, producedPackages, inventory, cancellationToken)
            : null;
        var nugetLockfiles = ProjectFileReader.ReadNuGetLockfiles(repoPath, inventory);
        var packageSites = ProjectFileReader.ReadPackageSites(repoPath, inventory);
        var packageManifestGaps = nugetLockfiles.Gaps
            .Select(gap => $"NuGet lockfile analysis reported `{gap.Category}`.")
            .Concat(packageSites.Where(site => site.Reason != null)
                .Select(site => $"NuGet declaration analysis reported `{site.Reason}`."))
            .Concat(producerReadGaps.Select(gap => $"Package producer file analysis reported `{gap.Kind}`."))
            .Concat(producedPackages.Any(ProjectFileReader.HasDependencyProjectionGap)
                ? ["Package producer dependency analysis reported partial coverage."] : [])
            .Concat(depsJson?.Gaps.Select(gap => $"Build-output dependency analysis reported `{gap.Kind}`.") ?? [])
            .Concat(ciProducers?.Gaps.Select(gap => $"CI workflow producer analysis reported `{gap.Kind}`.") ?? [])
            .OrderBy(gap => gap, StringComparer.Ordinal)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var packageManifestReducedCoverage = packageManifestGaps.Length > 0;
        var migrationFallbackReducedCoverage = migrationFallbackGaps.Length > 0;
        var semanticBuildReducedCoverage = semanticResult.GapFacts.Any(gap =>
            gap.RuleId is not (RuleIds.DatabaseFrameworkMigrationGap
                or RuleIds.DatabaseFrameworkMigrationContextLink
                or RuleIds.DatabaseEfCoreProviderConfig)
            && !IsProducerLocalSemanticGap(gap));
        var semanticBuildStatus = semanticResult.Attempted
            ? semanticBuildReducedCoverage ? "FailedOrPartial" : "Succeeded"
            : "NotRun";
        var semanticAnalysisLevel = semanticResult.Attempted
            ? semanticToolchainReducedCoverage || migrationFallbackReducedCoverage || packageManifestReducedCoverage ? "Level1SemanticAnalysisReduced" : "Level1SemanticAnalysis"
            : options.CompiledOnly || migrationFallbackReducedCoverage || packageManifestReducedCoverage ? "Level3SyntaxAnalysisReduced" : "Level3SyntaxAnalysis";
        var provisionalBuildStatus = packageManifestReducedCoverage ? "FailedOrPartial" : semanticBuildStatus;
        var provisionalKnownGaps = semanticKnownGaps
            .Concat(packageManifestGaps)
            .Concat(pdbEvaluation.KnownGaps)
            .Concat(ilEvaluation.KnownGaps)
            .Concat(ilRewriteEvaluation.KnownGaps)
            .Concat(ilRewritePdbEvaluation.KnownGaps)
            .Concat(webFormsPublishEvaluation.Provenance?.GapKinds.Select(gap => $"Web Forms publish map coverage reduced: `{gap}`.") ?? [])
            .OrderBy(gap => gap, StringComparer.Ordinal)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var provisionalManifest = new ScanManifest(
            CreateScanId(
                git,
                inventory,
                sourceSnapshotDigest,
                options,
                compiledEvaluation.Provenance?.BoundedInputSha256,
                pdbEvaluation.Provenance?.BoundedInputSha256,
                ilEvaluation.Provenance?.BoundedInputSha256,
                ilRewriteEvaluation.Provenance?.BoundedInputSha256,
                ilRewritePdbEvaluation.Provenance?.BoundedInputSha256,
                webFormsPublishEvaluation.Provenance?.BoundedInputSha256,
                depsJson is null ? null : $"{depsJson.GeneratorSha256}:{depsJson.BoundedInputSha256}",
                ciProducersInputSignature: ciProducers is null
                    ? null
                    : $"{ciProducers.GeneratorSha256}:{ciProducers.BoundedInputSha256}"),
            git.RepoName,
            git.RemoteUrl,
            git.Branch,
            git.CommitSha,
            ScannerVersions.TraceMap,
            DateTimeOffset.UtcNow,
            semanticAnalysisLevel,
            provisionalBuildStatus,
            solutions,
            projects,
            targetFrameworks,
            provisionalKnownGaps,
            GetScanRootRelativePath(repoPath, git),
            FactFactory.Hash(repoPath, 32),
            string.IsNullOrWhiteSpace(git.GitRootPath) ? null : FactFactory.Hash(Path.GetFullPath(git.GitRootPath), 32),
            sourceSnapshotDigest,
            compiledEvaluation.Provenance,
            SourceMetadataReconciliation: null,
            PdbInputProvenance: pdbEvaluation.Provenance,
            PdbEvidenceSummary: null,
            IlBodyProvenance: ilEvaluation.Provenance,
            IlRewriteProvenance: ilRewriteEvaluation.Provenance,
            IlRewritePdbProvenance: ilRewritePdbEvaluation.Provenance,
            WebFormsPublishProvenance: webFormsPublishEvaluation.Provenance);

        var binlogFacts = MsBuildBinlogExtractor.Extract(repoPath, provisionalManifest, options.BinlogPaths);
        var binlogGaps = binlogFacts
            .Where(fact => fact.FactType == FactTypes.AnalysisGap)
            .Select(fact => $"MSBuild binlog analysis reported `{fact.Properties.GetValueOrDefault("gapKind") ?? "binlog-gap"}`.")
            .ToArray();
        var binlogRecordedFailure = binlogFacts.Any(fact =>
            fact.FactType == FactTypes.MsBuildBinlogObserved
            && fact.Properties.GetValueOrDefault("recordedBuildResult") == "failed");
        var binlogReducedCoverage = binlogRecordedFailure || binlogGaps.Length > 0;
        var knownGaps = provisionalKnownGaps
            .Concat(binlogGaps)
            .Concat(binlogRecordedFailure ? ["An explicitly supplied MSBuild binlog recorded a failed build."] : [])
            .OrderBy(gap => gap, StringComparer.Ordinal)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var manifest = provisionalManifest with
        {
            AnalysisLevel = binlogReducedCoverage && !semanticToolchainReducedCoverage
                ? semanticResult.Attempted ? "Level1SemanticAnalysisReduced" : "Level3SyntaxAnalysisReduced"
                : semanticAnalysisLevel,
            BuildStatus = binlogReducedCoverage || packageManifestReducedCoverage ? "FailedOrPartial" : semanticBuildStatus,
            KnownGaps = knownGaps
        };

        IReadOnlyList<CodeFact> facts;
        receiptRecorder?.Bind(manifest);
        using var extractionReceipt = receiptRecorder?.StartStage("static-extraction", "deterministic-fact-extraction", manifest.AnalysisLevel);
        try
        {
            using (var extractionOperation = TraceMapDiagnostics.StartPhase("scan", TraceMapDiagnosticPhases.StaticExtraction, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                facts = CreateFacts(
                    manifest,
                    inventory,
                    targetFrameworkInfos,
                    packageSites,
                    ProjectFileReader.ReadCentralPackageVersions(repoPath, inventory),
                    producedPackages,
                    producerReadGaps,
                    nugetLockfiles,
                    depsJson,
                    ciProducers,
                    knownGaps,
                    repoPath,
                    semanticResult,
                    csharpSemanticResult,
                    options,
                    binlogFacts,
                    migrationSyntaxFallback,
                    compiledEvaluation,
                    pdbEvaluation,
                    ilEvaluation,
                    ilRewriteEvaluation,
                    ilRewritePdbEvaluation,
                    webFormsPublishEvaluation,
                    progress,
                    cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                extractionOperation.RecordItems(facts.Count);
                extractionOperation.Complete(manifest.BuildStatus == "FailedOrPartial"
                    ? TraceMapDiagnosticOutcome.Partial
                    : TraceMapDiagnosticOutcome.Succeeded);
                extractionReceipt?.Complete(
                    manifest.BuildStatus == "FailedOrPartial" ? "partial" : "succeeded",
                    manifest.AnalysisLevel,
                    "facts-created",
                    retryability: SemanticRetryability(manifest.BuildStatus == "FailedOrPartial", semanticResult.GapFacts),
                    nextAction: manifest.BuildStatus == "FailedOrPartial" ? "review-analysis-gaps" : "continue",
                    supportingFactIds: facts.Select(fact => fact.FactId),
                    supportingGapIds: facts.Where(fact => fact.FactType == FactTypes.AnalysisGap).Select(fact => fact.FactId));
            }
        }
        catch (Exception ex)
        {
            extractionReceipt?.Fail(ex, "stage-started");
            throw;
        }

        string verificationDigest;
        using var verificationReceipt = receiptRecorder?.StartStage("source-verification", "post-extraction-snapshot-verification", manifest.AnalysisLevel);
        try
        {
            progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SourceVerification);
            var sourcePathComparer = CSharpSemanticExtractor.CreateSourcePathComparer(repoPath);
            var verificationFullInventory = options.CompiledOnly ? Array.Empty<FileInventoryItem>() : FileInventory.Collect(
                repoPath,
                outputPath,
                options.ExcludeGlobs,
                sourcePathComparer,
                options.IncludeGlobs,
                ExactSourceEnumerationLimit(options));
            var verificationInventory = ApplyScope(verificationFullInventory, repoPath, options);
            verificationInventory = IncludeSemanticallyAnalyzedFiles(
                verificationInventory,
                verificationFullInventory,
                semanticResult);
            var verificationSnapshotInventory = IncludeSemanticInputs(
                repoPath,
                verificationInventory,
                verificationFullInventory,
                semanticResult);
            if (options.ExactSourceScope)
            {
                ValidateExactSourceScope(verificationFullInventory, verificationInventory, options,
                    sourcePathComparer);
            }
            VerifySourceSnapshotInventory(authoritativeSnapshotInventory, verificationSnapshotInventory);
            verificationDigest = CreateSourceSnapshotDigest(repoPath, verificationSnapshotInventory);
            VerifySemanticInputSnapshot(repoPath, verificationSnapshotInventory, semanticResult, semanticInputSnapshot, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.Equals(sourceSnapshotDigest, verificationDigest, StringComparison.Ordinal))
                throw new SourceSnapshotException(details: ["(whole-tree digest mismatch: file list and sizes identical but some watched file's content changed — re-scan when the tree is idle)"]);
            progress?.FinishStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SourceVerification, "completed");
            verificationReceipt?.Complete("succeeded", manifest.AnalysisLevel, "source-snapshot-verified");
        }
        catch (SourceInventoryException ex)
        {
            var transformed = new SourceSnapshotException(ex, ["source input re-read failed"]);
            progress?.FailActiveStage(ScanProgressReporter.ScanOperation, "SOURCE_VERIFICATION_FAILED");
            verificationReceipt?.Fail(transformed, "stage-started");
            throw transformed;
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                progress?.FailActiveStage(ScanProgressReporter.ScanOperation, "SOURCE_VERIFICATION_FAILED");
            }

            verificationReceipt?.Fail(ex, "stage-started");
            throw;
        }
        cancellationToken.ThrowIfCancellationRequested();

        manifest = PortablePdbExtractor.FinalizeManifest(manifest, facts);
        manifest = manifest with
        {
            SourceMetadataReconciliation = SourceMetadataReconciler.BuildSummary(manifest, facts),
            PdbEvidenceSummary = PortablePdbExtractor.BuildSummary(manifest, facts)
        };

        scanOperation.RecordItems(facts.Count);
        scanOperation.Complete(
            manifest.BuildStatus == "FailedOrPartial"
                ? TraceMapDiagnosticOutcome.Partial
                : TraceMapDiagnosticOutcome.Succeeded,
            manifest.AnalysisLevel,
            manifest.BuildStatus);
        var result = new ScanResult(manifest, facts, inventory)
        { SourceSnapshotInventory = authoritativeSnapshotInventory };
        receiptRecorder?.Bind(result);
        return result;
    }

    private static string CreateScanId(
        GitMetadata git,
        IReadOnlyList<FileInventoryItem> inventory,
        string sourceSnapshotDigest,
        ScanOptions options,
        string? compiledBoundedInputSha256)
        => CreateScanId(git, inventory, sourceSnapshotDigest, options, compiledBoundedInputSha256, null);

    private static string CreateScanId(
        GitMetadata git,
        IReadOnlyList<FileInventoryItem> inventory,
        string sourceSnapshotDigest,
        ScanOptions options,
        string? compiledBoundedInputSha256,
        string? pdbBoundedInputSha256)
        => CreateScanId(git, inventory, sourceSnapshotDigest, options, compiledBoundedInputSha256, pdbBoundedInputSha256, null);

    private static string CreateScanId(
        GitMetadata git,
        IReadOnlyList<FileInventoryItem> inventory,
        string sourceSnapshotDigest,
        ScanOptions options,
        string? compiledBoundedInputSha256,
        string? pdbBoundedInputSha256,
        string? ilBoundedInputSha256)
        => CreateScanId(git, inventory, sourceSnapshotDigest, options, compiledBoundedInputSha256, pdbBoundedInputSha256, ilBoundedInputSha256, null);

    private static string CreateScanId(
        GitMetadata git,
        IReadOnlyList<FileInventoryItem> inventory,
        string sourceSnapshotDigest,
        ScanOptions options,
        string? compiledBoundedInputSha256,
        string? pdbBoundedInputSha256,
        string? ilBoundedInputSha256,
        string? ilRewriteBoundedInputSha256,
        string? ilRewritePdbBoundedInputSha256 = null,
        string? webFormsPublishBoundedInputSha256 = null,
        string? depsJsonInputSignature = null,
        string? ciProducersInputSignature = null)
    {
        var signature = string.Join('\n', inventory.Select(item => $"{item.RelativePath}|{item.Kind}|{item.SizeBytes}"));
        var binlogSignature = MsBuildBinlogExtractor.CreateInputSignature(options.BinlogPaths, repoPath: options.RepoPath);
        var optionSignature = string.Join('|',
            FrameValues(NormalizeOptionPaths(options.RepoPath, options.SolutionPaths)),
            FrameValues(NormalizeOptionPaths(options.RepoPath, options.ProjectPaths)),
            FrameValues((options.IncludeGlobs ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => NormalizePathForFileSystemComparison(value.Trim()))),
            FrameValues((options.ExcludeGlobs ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => NormalizePathForFileSystemComparison(value.Trim()))),
            FrameValues(string.IsNullOrWhiteSpace(options.TargetFramework) ? [] : [options.TargetFramework.Trim()]),
            $"restore={options.Restore.ToString().ToLowerInvariant()}",
            FrameValues(string.IsNullOrWhiteSpace(options.BinlogCommitSha) ? [] : [options.BinlogCommitSha.Trim()]),
            $"compiled={compiledBoundedInputSha256 ?? string.Empty}",
            $"pdb={pdbBoundedInputSha256 ?? string.Empty}",
            $"il={ilBoundedInputSha256 ?? string.Empty}",
            $"ilrewrite={ilRewriteBoundedInputSha256 ?? string.Empty}",
            $"ilrewritepdb={ilRewritePdbBoundedInputSha256 ?? string.Empty}",
            $"webformspublish={webFormsPublishBoundedInputSha256 ?? string.Empty}");
        if (options.CompiledOnly) optionSignature += "|compiledonly=1";
        if (options.WebFormsIisMount is { } mount) optionSignature += $"|iisMount={FrameValues([mount.UrlPrefix, mount.WebRoot])}";
        if (options.IndexDepsJson) optionSignature += $"|depsjson={depsJsonInputSignature}";
        if (options.IndexCiProducers) optionSignature += $"|ciproducers={ciProducersInputSignature}";
        if (options.CiHintWorkflows is { Count: > 0 }) optionSignature += $"|cihints={FrameValues(options.CiHintWorkflows)}";
        if (options.CiHintConfigurations is { Count: > 0 }) optionSignature += $"|cihintconfigs={FrameValues(options.CiHintConfigurations.Select(kv => $"{kv.Key}={kv.Value}"))}";
        var repoIdentity = string.IsNullOrWhiteSpace(git.RemoteUrl) ? git.RepoName : git.RemoteUrl;
        return "scan-" + FactFactory.Hash($"{repoIdentity}|{git.CommitSha}|{sourceSnapshotDigest}|{signature}|{optionSignature}|{binlogSignature}", 20);
    }

    private static string FrameValues(IEnumerable<string> values)
    {
        var sorted = values.Order(StringComparer.Ordinal).ToArray();
        return $"{sorted.Length}:" + string.Concat(sorted.Select(value => $"{Encoding.UTF8.GetByteCount(value)}:{value}"));
    }

    private static IReadOnlyDictionary<string, long> ProjectSelectionCounts(IReadOnlyList<FileInventoryItem> inventory) =>
        new Dictionary<string, long>
        {
            ["solutions"] = inventory.Count(item => item.Kind == "Solution"),
            ["projects"] = inventory.Count(item => item.Kind is "Project" or "SqlProject" or "VisualBasicProject")
        };

    internal static string CreateSourceSnapshotDigest(
        string repoPath,
        IReadOnlyList<FileInventoryItem> inventory,
        CancellationToken cancellationToken = default) =>
        CreateOrderedSourceSnapshotDigest(repoPath,
            inventory.OrderBy(candidate => candidate.RelativePath, StringComparer.Ordinal), cancellationToken);

    internal static string CreateOrderedSourceSnapshotDigest(
        string repoPath,
        IEnumerable<FileInventoryItem> inventory,
        CancellationToken cancellationToken = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> lengthBuffer = stackalloc byte[sizeof(long)];
        var buffer = new byte[64 * 1024];

        try
        {
            foreach (var item in inventory)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AppendString(hash, item.RelativePath, lengthBuffer);
                AppendString(hash, item.Kind, lengthBuffer);
                var path = Path.Combine(repoPath, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length != item.SizeBytes)
                    throw new SourceSnapshotException(details: [$"{item.RelativePath} (size changed during scan: {item.SizeBytes} -> {stream.Length})"]);

                BinaryPrimitives.WriteInt64BigEndian(lengthBuffer, item.SizeBytes);
                hash.AppendData(lengthBuffer);

                long bytesRead = 0;
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    hash.AppendData(buffer.AsSpan(0, read));
                    bytesRead += read;
                }

                if (bytesRead != item.SizeBytes || stream.Length != item.SizeBytes)
                    throw new SourceSnapshotException(details: [$"{item.RelativePath} (bytes changed while being read)"]);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new SourceInventoryException(ex);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    internal static void VerifySourceSnapshotInventory(
        IReadOnlyList<FileInventoryItem> expected,
        IReadOnlyList<FileInventoryItem> observed)
    {
        var expectedItems = expected.OrderBy(item => item.RelativePath, StringComparer.Ordinal).ToArray();
        var observedItems = observed.OrderBy(item => item.RelativePath, StringComparer.Ordinal).ToArray();
        if (!expectedItems.SequenceEqual(observedItems))
            throw new SourceSnapshotException(details: DescribeInventoryDrift(expectedItems, observedItems));
    }

    private static IReadOnlyList<string> DescribeInventoryDrift(
        FileInventoryItem[] expectedItems,
        FileInventoryItem[] observedItems)
    {
        var observedByPath = observedItems.ToDictionary(item => item.RelativePath, StringComparer.Ordinal);
        var expectedPaths = expectedItems.Select(item => item.RelativePath).ToHashSet(StringComparer.Ordinal);
        var details = new List<string>();
        foreach (var item in expectedItems)
        {
            if (!observedByPath.TryGetValue(item.RelativePath, out var observedItem))
                details.Add($"{item.RelativePath} (disappeared)");
            else if (!item.Equals(observedItem))
                details.Add($"{item.RelativePath} (changed: {item.Kind} {item.SizeBytes} -> {observedItem.Kind} {observedItem.SizeBytes})");
            if (details.Count >= 3)
                return details;
        }
        foreach (var item in observedItems)
        {
            if (!expectedPaths.Contains(item.RelativePath))
            {
                details.Add($"{item.RelativePath} (appeared)");
                if (details.Count >= 3)
                    return details;
            }
        }
        return details;
    }

    private static void VerifySourceSnapshotInventoryMembership(
        IReadOnlyList<FileInventoryItem> expected,
        IReadOnlyList<FileInventoryItem> observed)
    {
        var expectedItems = expected
            .Select(item => (item.RelativePath, item.Kind))
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal)
            .ToArray();
        var observedItems = observed
            .Select(item => (item.RelativePath, item.Kind))
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal)
            .ToArray();
        if (!expectedItems.SequenceEqual(observedItems))
            throw new SourceSnapshotException(details: DescribeMembershipDrift(expectedItems, observedItems));
    }

    private static IReadOnlyList<string> DescribeMembershipDrift(
        (string RelativePath, string Kind)[] expectedItems,
        (string RelativePath, string Kind)[] observedItems)
    {
        var observedByPath = observedItems.ToDictionary(item => item.RelativePath, StringComparer.Ordinal);
        var expectedPaths = expectedItems.Select(item => item.RelativePath).ToHashSet(StringComparer.Ordinal);
        var details = new List<string>();
        foreach (var item in expectedItems)
        {
            if (!observedByPath.TryGetValue(item.RelativePath, out var observedItem))
                details.Add($"{item.RelativePath} (disappeared)");
            else if (observedItem.Kind != item.Kind)
                details.Add($"{item.RelativePath} (kind changed: {item.Kind} -> {observedItem.Kind})");
            if (details.Count >= 3)
                return details;
        }
        foreach (var item in observedItems)
        {
            if (!expectedPaths.Contains(item.RelativePath))
            {
                details.Add($"{item.RelativePath} (appeared)");
                if (details.Count >= 3)
                    return details;
            }
        }
        return details;
    }

    internal static IReadOnlyDictionary<string, string> CaptureSemanticInputSnapshot(
        string repoPath,
        IReadOnlyList<FileInventoryItem> inventory,
        CancellationToken cancellationToken = default)
    {
        return inventory
            .Where(item => FileInventory.IsCSharpKind(item.Kind)
                || FileInventory.IsVisualBasicKind(item.Kind)
                || IsSemanticMetadataKind(item.Kind))
            .ToDictionary(
                item => item.RelativePath,
                item => CreateSourceSnapshotDigest(repoPath, [item], cancellationToken),
                StringComparer.Ordinal);
    }

    internal static void VerifySemanticInputSnapshot(
        string repoPath,
        IReadOnlyList<FileInventoryItem> inventory,
        SemanticExtractionResult semanticResult,
        IReadOnlyDictionary<string, string> baseline,
        CancellationToken cancellationToken = default)
    {
        var protectedPaths = GetSemanticallyAnalyzedFiles(semanticResult)
            .Concat(semanticResult.CompilationInputFiles?.AsEnumerable() ?? Enumerable.Empty<string>())
            .Concat(inventory.Where(item => IsSemanticMetadataKind(item.Kind)).Select(item => item.RelativePath))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var itemsByPath = inventory.ToDictionary(item => item.RelativePath, StringComparer.Ordinal);
        try
        {
            foreach (var path in protectedPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (path.StartsWith("__external__/", StringComparison.Ordinal))
                    continue;

                if (semanticResult.CompilationInputFiles is CompilationInputSet compilerInputs
                    && compilerInputs.Checksums.ContainsKey(path))
                    compilerInputs.Verify(path, Path.Combine(repoPath, path.Replace('/', Path.DirectorySeparatorChar)));
                if (!baseline.TryGetValue(path, out var expected))
                {
                    throw new SourceSnapshotException(details: [$"{path} (no baseline digest captured)"]);
                }
                if (!itemsByPath.TryGetValue(path, out var item))
                    throw new SourceSnapshotException(details: [$"{path} (missing from verification inventory)"]);
                if (!string.Equals(expected, CreateSourceSnapshotDigest(repoPath, [item], cancellationToken), StringComparison.Ordinal))
                    throw new SourceSnapshotException(details: [$"{path} (protected input bytes changed)"]);
            }
        }
        catch (Exception ex) when (ex is SourceInventoryException or IOException or UnauthorizedAccessException)
        {
            throw new SourceSnapshotException(ex, ["source input re-read failed"]);
        }
    }

    private static bool IsSemanticMetadataKind(string kind) =>
        kind is "Solution" or "Project" or "VisualBasicProject" or "MSBuildProps" or "MSBuildTargets";

    // Generated paths nominate inputs for bounded post-generation capture, never an exemption
    // from hashing. Only exact repository-local compilation inputs are admitted.
    internal static IReadOnlyList<FileInventoryItem> CaptureGeneratedCompilationInputs(
        string repoPath, IReadOnlyList<FileInventoryItem> inventory, SemanticExtractionResult semanticResult)
    {
        var known = inventory.Select(item => item.RelativePath).ToHashSet(StringComparer.Ordinal);
        var result = new List<FileInventoryItem>();
        long bytes = 0;
        foreach (var path in (semanticResult.CompilationInputFiles ?? new HashSet<string>()).Order(StringComparer.Ordinal))
        {
            if (known.Contains(path) || path.StartsWith("__external__/", StringComparison.Ordinal)) continue;
            var normalized = path.Replace('\\', '/');
            if (Path.IsPathRooted(path) || normalized.Split('/').Any(segment => segment is ".." or "." or ""))
                throw new SourceSnapshotException(details: ["invalid generated compilation input path"]);
            try
            {
                var inventoryExcluded = IsKnownGeneratedCompilationInput(path);
                var current = repoPath;
                foreach (var segment in normalized.Split('/'))
                {
                    current = Path.Combine(current, segment);
                    inventoryExcluded |= (File.GetAttributes(current) & (FileAttributes.Hidden | FileAttributes.System)) != 0;
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new SourceSnapshotException(details: ["linked generated compilation input"]);
                }
                if (!inventoryExcluded) continue; // Ordinary new source still requires its initial baseline.
                var size = new FileInfo(current).Length;
                if (result.Count >= 4096 || size > 67_108_864 - bytes)
                    throw new SourceSnapshotException(details: ["generated compilation input capture limit"]);
                if (semanticResult.CompilationInputFiles is not CompilationInputSet compilerInputs)
                    throw new SourceSnapshotException(details: ["compilation input lacks immutable compiler evidence"]);
                compilerInputs.Verify(path, current);
                bytes += size;
                result.Add(new(path, path.EndsWith(".vb", StringComparison.OrdinalIgnoreCase) ? "VisualBasic" : "CSharp", size));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new SourceSnapshotException(ex, ["generated compilation input re-read failed"]);
            }
        }
        return result;
    }

    private static bool IsKnownGeneratedCompilationInput(string relativePath) =>
        relativePath.Split('/', '\\').SkipLast(1)
            .Any(segment => segment.Equals("obj", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("bin", StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<FileInventoryItem> IncludeSemanticInputs(
        string repoPath,
        IReadOnlyList<FileInventoryItem> inventory,
        IReadOnlyList<FileInventoryItem> fullInventory,
        SemanticExtractionResult semanticResult)
    {
        var compilationInputFiles = semanticResult.CompilationInputFiles ?? new HashSet<string>(StringComparer.Ordinal);
        return inventory
            .Concat(fullInventory.Where(item =>
                IsSemanticMetadataKind(item.Kind)
                || compilationInputFiles.Contains(item.RelativePath)))
            .Concat(CaptureGeneratedCompilationInputs(repoPath, fullInventory, semanticResult))
            .GroupBy(item => item.RelativePath, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal)
            .ToArray();
    }

    private static void AppendString(IncrementalHash hash, string value, Span<byte> lengthBuffer)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        BinaryPrimitives.WriteInt64BigEndian(lengthBuffer, bytes.Length);
        hash.AppendData(lengthBuffer);
        hash.AppendData(bytes);
    }

    private static string GetScanRootRelativePath(string repoPath, GitMetadata git)
    {
        if (string.IsNullOrWhiteSpace(git.GitRootPath))
        {
            return ".";
        }

        if (git.ScanRootRelativePath is not null)
        {
            var gitRelative = FileInventory.NormalizeRelativePath(git.ScanRootRelativePath);
            return gitRelative is "." or "" ? "." : gitRelative;
        }

        var relative = Path.GetRelativePath(git.GitRootPath, repoPath);
        var normalized = FileInventory.NormalizeRelativePath(relative);
        return normalized is "." or "" || normalized == ".." || normalized.StartsWith("../", StringComparison.Ordinal)
            ? "."
            : normalized;
    }

    private static IReadOnlyList<CodeFact> CreateFacts(
        ScanManifest manifest,
        IReadOnlyList<FileInventoryItem> inventory,
        IReadOnlyList<TargetFrameworkInfo> targetFrameworks,
        IReadOnlyList<PackageReferenceInfo> packageReferences,
        IReadOnlyList<CentralPackageVersionInfo> centralPackageVersions,
        IReadOnlyList<ProducedPackageInfo> producedPackages,
        IReadOnlyList<ProducedPackageReadGap> producerReadGaps,
        NuGetLockfileReadResult nugetLockfiles,
        DepsJsonResult? depsJson,
        CiWorkflowResult? ciProducers,
        IReadOnlyList<string> knownGaps,
        string repoPath,
        SemanticExtractionResult semanticResult,
        SemanticExtractionResult csharpSemanticResult,
        ScanOptions options,
        IReadOnlyList<CodeFact> binlogFacts,
        FrameworkMigrationEvidenceExtractor.SyntaxProtectionResult migrationSyntaxFallback,
        CompiledInputEvaluation compiledEvaluation,
        PdbInputEvaluation pdbEvaluation,
        IlBodyEvaluation ilEvaluation,
        IlRewriteEvaluation ilRewriteEvaluation,
        IlRewritePdbEvaluation ilRewritePdbEvaluation,
        WebFormsPublishEvaluation webFormsPublishEvaluation,
        ScanProgressReporter? progress = null,
        CancellationToken cancellationToken = default)
    {
        var facts = new List<CodeFact>
        {
            FactFactory.Create(
                manifest,
                FactTypes.RepoScanned,
                RuleIds.RepoManifest,
                EvidenceTiers.Tier2Structural,
                new EvidenceSpan(".", 1, 1, null, "RepoManifestExtractor", ScannerVersions.RepoManifestExtractor),
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["fileCount"] = inventory.Count.ToString(),
                    ["projectCount"] = manifest.Projects.Count.ToString(),
                    ["solutionCount"] = manifest.Solutions.Count.ToString(),
                    ["scanScopeSolutions"] = string.Join(",", options.SolutionPaths ?? []),
                    ["scanScopeProjects"] = string.Join(",", options.ProjectPaths ?? []),
                    ["scanScopeIncludes"] = string.Join(",", options.IncludeGlobs ?? []),
                    ["scanScopeExcludes"] = string.Join(",", options.ExcludeGlobs ?? []),
                    ["targetFramework"] = options.TargetFramework ?? string.Empty,
                    ["restoreRequested"] = options.Restore.ToString()
                }),
            FactFactory.Create(
                manifest,
                FactTypes.BuildStatus,
                RuleIds.RepoManifest,
                EvidenceTiers.Tier4Unknown,
                new EvidenceSpan(".", 1, 1, null, "RepoManifestExtractor", ScannerVersions.RepoManifestExtractor),
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["status"] = manifest.BuildStatus,
                    ["reason"] = GetBuildStatusReason(manifest, semanticResult, binlogFacts, knownGaps)
                })
        };

        foreach (var gap in knownGaps)
        {
            if (gap.StartsWith("Compiled metadata coverage reduced:", StringComparison.Ordinal)
                || gap.StartsWith("PDB coverage reduced:", StringComparison.Ordinal)
                || gap.StartsWith("IL body evidence coverage reduced:", StringComparison.Ordinal)
                || gap.StartsWith("IL rewrite evidence coverage reduced:", StringComparison.Ordinal)
                || gap.StartsWith("IL rewrite PDB evidence coverage reduced:", StringComparison.Ordinal)
                || gap.StartsWith("Web Forms publish map coverage reduced:", StringComparison.Ordinal))
                continue;
            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.AnalysisGap,
                RuleIds.RepoManifest,
                EvidenceTiers.Tier4Unknown,
                new EvidenceSpan(".", 1, 1, null, "RepoManifestExtractor", ScannerVersions.RepoManifestExtractor),
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["message"] = gap
                }));
        }

        var compiledFacts = ManagedMetadataExtractor.MaterializeFacts(manifest, compiledEvaluation);
        facts.AddRange(compiledFacts);
        facts.AddRange(PortablePdbExtractor.MaterializeFacts(repoPath, manifest, pdbEvaluation, compiledFacts, inventory, cancellationToken));
        facts.AddRange(ScanProgressAmbient.Observe(ScanProgressStages.IlMaterialization,
            () => IlBodyEvidenceExtractor.MaterializeFacts(manifest, ilEvaluation, compiledFacts, cancellationToken)));
        var ilRewriteFacts = IlRewriteEvidenceExtractor.MaterializeFacts(manifest, ilRewriteEvaluation, cancellationToken);
        facts.AddRange(ilRewriteFacts);
        facts.AddRange(IlRewritePdbEvidenceExtractor.MaterializeFacts(manifest, ilRewritePdbEvaluation, ilRewriteFacts, cancellationToken));
        facts.AddRange(WebFormsPublishMapExtractor.MaterializeFacts(manifest, webFormsPublishEvaluation));

        foreach (var item in inventory)
        {
            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.FileInventoried,
                RuleIds.FileInventory,
                EvidenceTiers.Tier2Structural,
                new EvidenceSpan(item.RelativePath, 1, 1, null, "FileInventoryExtractor", ScannerVersions.FileInventoryExtractor),
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["kind"] = item.Kind,
                    ["sizeBytes"] = item.SizeBytes.ToString()
                }));

            if (item.Kind == "Solution")
            {
                facts.Add(FactFactory.Create(
                    manifest,
                    FactTypes.SolutionDeclared,
                    RuleIds.ProjectFile,
                    EvidenceTiers.Tier2Structural,
                    new EvidenceSpan(item.RelativePath, 1, 1, null, "ProjectFileExtractor", ScannerVersions.ProjectFileExtractor),
                    properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["path"] = item.RelativePath
                    }));
            }
            else if (item.Kind is "Project" or "VisualBasicProject")
            {
                facts.Add(FactFactory.Create(
                    manifest,
                    FactTypes.ProjectDeclared,
                    RuleIds.ProjectFile,
                    EvidenceTiers.Tier2Structural,
                    new EvidenceSpan(item.RelativePath, 1, 1, null, "ProjectFileExtractor", ScannerVersions.ProjectFileExtractor),
                    projectPath: item.RelativePath,
                    properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["path"] = item.RelativePath
                    }));
            }
            else if (item.Kind == "Config" || item.Kind == "Json")
            {
                facts.Add(FactFactory.Create(
                    manifest,
                    FactTypes.ConfigFileDeclared,
                    RuleIds.FileInventory,
                    EvidenceTiers.Tier2Structural,
                    new EvidenceSpan(item.RelativePath, 1, 1, null, "FileInventoryExtractor", ScannerVersions.FileInventoryExtractor),
                    properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["path"] = item.RelativePath,
                        ["kind"] = item.Kind
                    }));
            }
            else if (item.Kind == "Sql")
            {
                facts.Add(FactFactory.Create(
                    manifest,
                    FactTypes.SqlFileDeclared,
                    RuleIds.FileInventory,
                    EvidenceTiers.Tier3SyntaxOrTextual,
                    new EvidenceSpan(item.RelativePath, 1, 1, null, "FileInventoryExtractor", ScannerVersions.FileInventoryExtractor),
                    properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["path"] = item.RelativePath
                    }));
            }
        }

        foreach (var item in targetFrameworks)
        {
            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.TargetFrameworkDeclared,
                RuleIds.ProjectFile,
                EvidenceTiers.Tier2Structural,
                new EvidenceSpan(item.ProjectPath, item.Line, item.Line, null, "ProjectFileExtractor", ScannerVersions.ProjectFileExtractor),
                projectPath: item.ProjectPath,
                targetSymbol: item.TargetFramework,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["targetFramework"] = item.TargetFramework
                }));
        }

        foreach (var item in packageReferences)
        {
            var packageProperties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["dependencyGroup"] = item.DependencyGroup,
                ["dependencyScope"] = item.DependencyScope,
                ["ecosystem"] = "nuget",
                ["manifestKind"] = item.ManifestKind,
                ["package"] = item.PackageName,
                ["packageManager"] = "nuget",
                ["packageName"] = item.PackageName,
                ["sourceKind"] = item.ManifestKind == "packages.config" ? "manifest" : "build-file",
                ["surfaceKind"] = "package-config",
                ["targetFramework"] = item.TargetFramework ?? string.Empty
            };
            AddSafeVersionProperties(packageProperties, item.Version);
            if (!string.IsNullOrWhiteSpace(item.VersionOverride))
            {
                // Central package management: an explicit per-project override pin. Kept SEPARATE from
                // `version` — the effective version (override > central > project) is a consumer-side
                // derivation, never asserted here (rule limitation, rule-catalog project.file.v1).
                AddSafeVersionProperties(packageProperties, item.VersionOverride, "versionOverride", "unsafe-version-override");
            }
            var span = new EvidenceSpan(item.Origin ?? item.ProjectPath, item.Line, item.EndLine ?? item.Line,
                null, "ProjectFileExtractor", ScannerVersions.ProjectFileExtractor);
            if (item.Origin != null)
            {
                foreach (var pair in item.Metadata) packageProperties[pair.Key] = pair.Value;
                packageProperties["declarationEligibility"] = item.Reason == null ? "declared" : "unqualified";
                packageProperties["effectiveVersionStatus"] = "unknown";
                packageProperties["editAuthority"] = "unknown";
            }
            if (item.Reason != null)
            {
                packageProperties.Remove("surfaceKind");
                packageProperties["reason"] = item.Reason;
                facts.Add(FactFactory.Create(manifest, FactTypes.AnalysisGap, RuleIds.ProjectFile, EvidenceTiers.Tier4Unknown,
                    span, projectPath: item.ProjectPath, properties: new Dictionary<string, string>
                    {
                        ["gapKind"] = "nuget-declaration-" + item.Reason,
                        ["operationOrder"] = item.Metadata["operationOrder"],
                        ["message"] = "NuGet operation retained as audit evidence only. Declaration coverage is partial."
                    }));
            }
            facts.Add(FactFactory.Create(manifest,
                item.Reason == null ? FactTypes.PackageReferenced : FactTypes.NuGetPackageOperation,
                RuleIds.ProjectFile, EvidenceTiers.Tier2Structural, span,
                projectPath: item.Origin == null ? null : item.ProjectPath,
                targetSymbol: item.Reason == null ? item.PackageName : null,
                properties: packageProperties));
        }

        foreach (var pin in centralPackageVersions)
        {
            var pinProperties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["dependencyGroup"] = "PackageVersion",
                ["ecosystem"] = "nuget",
                ["manifestKind"] = Path.GetFileName(pin.PropsPath).Equals("Directory.Packages.props", StringComparison.OrdinalIgnoreCase)
                    ? "Directory.Packages.props"
                    : "props",
                ["package"] = pin.PackageName,
                ["packageManager"] = "nuget",
                ["packageName"] = pin.PackageName,
                ["sourceKind"] = "build-file",
                ["surfaceKind"] = "package-config",
                ["targetFramework"] = string.Empty // props pins are TFM-agnostic
            };
            AddSafeVersionProperties(pinProperties, pin.Version);
            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.CentralPackageVersionDeclared,
                RuleIds.ProjectFile,
                EvidenceTiers.Tier2Structural,
                new EvidenceSpan(pin.PropsPath, pin.Line, pin.EndLine, null, "ProjectFileExtractor", ScannerVersions.ProjectFileExtractor),
                targetSymbol: pin.PackageName,
                properties: pinProperties));
        }

        foreach (var gap in producerReadGaps)
            facts.Add(FactFactory.Create(manifest, FactTypes.AnalysisGap, RuleIds.ProjectFile,
                EvidenceTiers.Tier4Unknown,
                new EvidenceSpan(gap.ProjectPath, 1, 1, null, "ProjectFileExtractor", ScannerVersions.ProjectFileExtractor),
                projectPath: gap.ProjectPath,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["gapKind"] = gap.Kind,
                    ["message"] = "Producer XML was unreadable or exceeded the 1 MiB input bound; producer coverage is partial."
                }));

        foreach (var produced in producedPackages)
        {
            var producedProperties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["dependencyGroup"] = "PackageProduced",
                ["ecosystem"] = "nuget",
                ["manifestKind"] = "csproj", // PackageProduced: overridden below for VB projects
                ["package"] = produced.PackageId,
                ["packageManager"] = "nuget",
                ["packageName"] = produced.PackageId,
                ["projectPath"] = produced.ProjectPath,
                ["sourceKind"] = "build-file",
                ["surfaceKind"] = "package-config",
                ["targetFramework"] = string.Empty
            };
            producedProperties["packageIdProvenance"] = produced.PackageIdProvenance; // declared | interpolated | derived-default — a derived default must never be presented as declared
            if (!produced.ExplicitPackageId)
                producedProperties["packageIdSource"] = produced.PackageIdSource; // non-literal id — a weaker claim, visible to consumers
            if (produced.PackSignals is not null)
                producedProperties["packSignals"] = produced.PackSignals; // derived-default only: the pack signals that justified the producer claim
            if (produced.PackDependencies.Count > 0)
            {
                producedProperties["packDependencyCount"] = produced.PackDependencies.Count.ToString();
                var packDependencies = string.Join(',', produced.PackDependencies);
                if (packDependencies.Length <= 256)
                    producedProperties["packDependencies"] = packDependencies; // bounded like lockfile dependencyNames
                else
                {
                    producedProperties["packDependenciesOmittedCount"] = produced.PackDependencies.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    producedProperties["packDependenciesTruncated"] = "true";
                }
            }
            if (produced.UnresolvedPackDependencyCount > 0)
                producedProperties["packDependencyUnresolvedCount"] = produced.UnresolvedPackDependencyCount.ToString();
            if (produced.DependencyEvidence.Count > 0)
            {
                var projection = ProjectFileReader.ProjectDependencyEvidence(produced);
                producedProperties["packDependencyEvidence"] = projection.Json;
                producedProperties["packDependencyEvidenceCount"] = produced.DependencyEvidence.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (projection.Omitted > 0)
                    producedProperties["packDependencyEvidenceOmittedCount"] = projection.Omitted.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (ProjectFileReader.HasDependencyProjectionGap(produced))
                    producedProperties["packDependencyCoverage"] = "partial";

                // The reader retains at most 256 entries. Every retained edge omitted from the
                // JSON summary keeps line-attributed evidence, without an unbounded fact loop.
                var projectedCount = produced.DependencyEvidence.Count - projection.Omitted;
                for (var index = 0; index < produced.DependencyEvidence.Count; index++)
                {
                    var edge = produced.DependencyEvidence[index];
                    if (edge.PackageId is null)
                        AddDependencyGap(edge.Line, "package-producer-dependency-unresolved", edge.IncludeHash);
                    else if (index >= projectedCount)
                        AddDependencyGap(edge.Line, "package-producer-dependency-evidence-omitted", edge.IncludeHash, edge);
                }
                if (produced.OmittedReferenceCount > 0)
                {
                    producedProperties["packDependencyReferenceOmittedCount"] = produced.OmittedReferenceCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    AddDependencyGap(produced.ReferenceLimitLine, "package-producer-reference-limit", null);
                }
                if (projection.Omitted > 0 || producedProperties.ContainsKey("packDependenciesTruncated"))
                    AddDependencyGap(produced.SpanStart, "package-producer-dependency-projection-limit", null);
            }

            void AddDependencyGap(int line, string kind, string? includeHash, PackDependencyEvidence? edge = null)
            {
                var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["gapKind"] = kind,
                    ["message"] = "Static ProjectReference package dependency evidence is incomplete; no restore or pack was evaluated.",
                    ["producerPackageId"] = produced.PackageId
                };
                if (includeHash is not null) properties["includeHash"] = includeHash;
                if (kind == "package-producer-reference-limit")
                    properties["omittedReferenceCount"] = produced.OmittedReferenceCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (edge is not null)
                {
                    properties["targetProjectPath"] = edge.TargetProjectPath!;
                    properties["targetPackageId"] = edge.PackageId!;
                    properties["targetPackageIdSource"] = edge.PackageIdSource!;
                    properties["targetPackageIdProvenance"] = edge.PackageIdProvenance!;
                    properties["targetStartLine"] = edge.TargetStartLine!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    properties["targetEndLine"] = edge.TargetEndLine!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                facts.Add(FactFactory.Create(manifest, FactTypes.AnalysisGap, RuleIds.ProjectFile,
                    EvidenceTiers.Tier4Unknown,
                    new EvidenceSpan(produced.ProjectPath, line, line, null, "ProjectFileExtractor", ScannerVersions.ProjectFileExtractor),
                    projectPath: produced.ProjectPath, properties: properties));
            }
            if (produced.ProjectPath.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase))
                producedProperties["manifestKind"] = "vbproj";
            AddSafeVersionProperties(producedProperties, produced.Version);
            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.PackageProduced,
                RuleIds.ProjectFile,
                EvidenceTiers.Tier2Structural,
                new EvidenceSpan(produced.ProjectPath, produced.SpanStart, produced.Line, null, "ProjectFileExtractor", ScannerVersions.ProjectFileExtractor),
                projectPath: produced.ProjectPath,
                targetSymbol: produced.PackageId,
                properties: producedProperties));
        }

        if (depsJson is not null) facts.AddRange(DepsJsonExtractor.Materialize(manifest, depsJson));
        if (ciProducers is not null) facts.AddRange(CiWorkflowProducerExtractor.Materialize(manifest, ciProducers));

        foreach (var entry in nugetLockfiles.Entries)
        {
            // Lockfile rows carry resolved versions only; packages.lock.json has no registry artifact
            // digest (its contentHash is package-content metadata and is never emitted here).
            var lockfileProperties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["dependencyGroup"] = "lockfile",
                ["dependencyRelation"] = entry.DependencyRelation,
                ["ecosystem"] = "nuget",
                ["lockfileHash"] = entry.LockfileHash,
                ["lockfilePath"] = entry.LockfilePath,
                ["manifestKind"] = "packages.lock.json",
                ["package"] = entry.PackageName,
                ["packageManager"] = "nuget",
                ["packageName"] = entry.PackageName,
                ["sourceKind"] = "lockfile",
                ["surfaceKind"] = "package-config",
                ["targetFramework"] = entry.TargetFramework
            };
            if (entry.DependencyCount > 0)
            {
                lockfileProperties["dependencyCount"] = entry.DependencyCount.ToString();
                if (entry.DependencyNames is not null)
                {
                    lockfileProperties["dependencyNames"] = entry.DependencyNames;
                }
            }

            if (entry.ResolvedVersion is not null)
            {
                lockfileProperties["resolvedVersion"] = entry.ResolvedVersion;
                lockfileProperties["version"] = entry.ResolvedVersion;
            }
            else
            {
                lockfileProperties["redactionReason"] = "unsafe-package-version";
                if (!string.IsNullOrWhiteSpace(entry.ResolvedVersionHash))
                {
                    lockfileProperties["versionHash"] = $"version-hash:{entry.ResolvedVersionHash}";
                }
            }

            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.PackageReferenced,
                RuleIds.ProjectFile,
                EvidenceTiers.Tier2Structural,
                new EvidenceSpan(entry.LockfilePath, entry.Line, entry.Line, null, "NuGetLockfileExtractor", ScannerVersions.NuGetLockfileExtractor),
                targetSymbol: entry.PackageName,
                properties: lockfileProperties));
        }

        foreach (var gap in nugetLockfiles.Gaps)
        {
            facts.Add(FactFactory.Create(
                manifest,
                FactTypes.AnalysisGap,
                RuleIds.ProjectFile,
                EvidenceTiers.Tier4Unknown,
                new EvidenceSpan(gap.LockfilePath, gap.Line, gap.Line, null, "NuGetLockfileExtractor", ScannerVersions.NuGetLockfileExtractor),
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["gapKind"] = gap.Category,
                    ["message"] = gap.Message
                }));
        }

        facts.AddRange(BuildEnvironmentDiagnosticExtractor.Extract(repoPath, manifest, inventory, semanticResult));
        var semanticallyAnalyzedFiles = GetSemanticallyAnalyzedFiles(semanticResult);
        var protectedSourceSpans = (semanticResult.ProtectedSourceSpans ?? [])
            .Concat(migrationSyntaxFallback.ProtectedSpans)
            .Distinct()
            .ToArray();
        var protectedLineRanges = BuildProtectedLineRanges(repoPath, protectedSourceSpans);
        facts.AddRange(CSharpSemanticExtractor.MaterializeFacts(manifest, migrationSyntaxFallback.Gaps));
        if (migrationSyntaxFallback.Facts is { Count: > 0 })
        {
            facts.AddRange(CSharpSemanticExtractor.MaterializeFacts(manifest, migrationSyntaxFallback.Facts));
        }
        progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SyntaxFallback);
        var syntax = CSharpSyntaxExtractor.Extract(repoPath, manifest, inventory, protectedSourceSpans);
        facts.AddRange(syntax);
        facts.AddRange(CSharpProjectSnapshot.Summarize(manifest, inventory, csharpSemanticResult, syntax,
            CSharpSemanticExtractor.CreateSourcePathComparer(repoPath)));
        facts.AddRange(VisualBasicSyntaxExtractor.Extract(repoPath, manifest, inventory, semanticallyAnalyzedFiles, protectedSourceSpans,
            options.WebFormsVbImportContextPath));
        progress?.FinishStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SyntaxFallback, "completed");
        cancellationToken.ThrowIfCancellationRequested();
        var materializedSemanticFacts = CSharpSemanticExtractor.MaterializeFacts(manifest, semanticResult.Facts);
        progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.SpecializedExtraction);
        var extractorOrdinal = 0;
        IReadOnlyList<CodeFact> Observe(string extractor, Func<IReadOnlyList<CodeFact>> extract)
        {
            extractorOrdinal++;
            return progress?.ObserveExtractor(extractor, extractorOrdinal, inventory.Count, extract) ?? extract();
        }

        facts.AddRange(Observe(
            ScanPerformanceExtractors.CSharpIntegrationSyntax,
            () => CSharpIntegrationSyntaxExtractor.Extract(
                repoPath,
                manifest,
                inventory,
                semanticallyAnalyzedFiles,
                protectedSourceSpans)));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.RazorBinding,
            () => FilterProtectedEvidence(RazorBindingExtractor.Extract(repoPath, manifest, inventory), protectedLineRanges).ToArray()));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.LegacyWcf,
            () => FilterProtectedEvidence(LegacyWcfExtractor.Extract(repoPath, manifest, inventory, materializedSemanticFacts), protectedLineRanges).ToArray()));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.LegacyAsmx,
            () => FilterProtectedEvidence(LegacyAsmxExtractor.Extract(repoPath, manifest, inventory, materializedSemanticFacts), protectedLineRanges).ToArray()));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.LegacyRemoting,
            () => FilterProtectedEvidence(
                LegacyRemotingExtractor.Extract(repoPath, manifest, inventory, semanticResult.Facts, semanticResult.Attempted),
                protectedLineRanges).ToArray()));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.SqlFile,
            () => SqlFileExtractor.Extract(repoPath, manifest, inventory)));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.SqlExecutionContext,
            () => SqlExecutionContextExtractor.Extract(repoPath, manifest, inventory)));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.PostgresSchemaMigration,
            () => PostgresSchemaMigrationExtractor.Extract(repoPath, manifest, inventory)));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.SqlProjectRefactor,
            () => SqlProjectRefactorExtractor.Extract(
                repoPath,
                manifest,
                inventory,
                includeUnreferencedLogGaps: options.ProjectPaths is null || options.ProjectPaths.Count == 0)));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.ProjectOwnership,
            () => ProjectOwnershipExtractor.Extract(repoPath, manifest, inventory, facts)));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.SqlProviderAttribution,
            () => SqlProviderAttributionExtractor.Extract(manifest, facts)));
        facts.AddRange(binlogFacts);
        facts.AddRange(Observe(
            ScanPerformanceExtractors.Config,
            () => ConfigExtractor.Extract(repoPath, manifest, inventory)));
        facts.AddRange(CSharpSemanticExtractor.MaterializeFacts(manifest, semanticResult.GapFacts));
        facts.AddRange(materializedSemanticFacts);
        facts.AddRange(Observe(
            ScanPerformanceExtractors.EfCoreMigrationContextLink,
            () => EfCoreMigrationContextLinkExtractor.Link(manifest, facts)));
        facts.AddRange(SourceMetadataReconciler.Reconcile(
            manifest,
            semanticResult.SourceMetadataCandidates,
            compiledFacts,
            inventory));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.LegacyData,
            () => FilterProtectedEvidence(LegacyDataMetadataExtractor.Extract(repoPath, manifest, inventory, facts), protectedLineRanges).ToArray()));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.LegacyDataSymbolComposition,
            () => FilterProtectedEvidence(
                LegacyDataEdmxSymbolComposition.Extract(manifest, inventory, facts, semanticallyAnalyzedFiles),
                protectedLineRanges).ToArray()));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.LegacyWebForms,
            () => FilterProtectedEvidence(LegacyWebFormsExtractor.Extract(repoPath, manifest, inventory, facts, options.WebFormsIisMount), protectedLineRanges).ToArray()));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.LegacyWinForms,
            () => FilterProtectedEvidence(LegacyWinFormsExtractor.Extract(repoPath, manifest, inventory, facts), protectedLineRanges).ToArray()));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.LegacyAspNet,
            () => FilterProtectedEvidence(LegacyAspNetExtractor.Extract(repoPath, manifest, inventory, facts), protectedLineRanges).ToArray()));
        facts.AddRange(Observe(
            ScanPerformanceExtractors.LegacyBatchDataMovement,
            () => FilterProtectedEvidence(
                LegacyBatchDataMovementExtractor.Extract(repoPath, manifest, inventory, facts),
                protectedLineRanges).ToArray()));
        var diagnosticSemanticResult = semanticResult with
        {
            GapFacts = semanticResult.GapFacts.Where(gap => !IsProducerLocalSemanticGap(gap)).ToArray(),
            ReducedCoverage = HasToolchainSemanticReduction(semanticResult)
        };
        var diagnosticCSharpSemanticResult = csharpSemanticResult with
        {
            GapFacts = csharpSemanticResult.GapFacts.Where(gap => !IsProducerLocalSemanticGap(gap)).ToArray(),
            ReducedCoverage = HasToolchainSemanticReduction(csharpSemanticResult)
        };
        facts.AddRange(Observe(
            ScanPerformanceExtractors.AnalyzerCapability,
            () => AnalyzerCapabilityDiagnosticExtractor.Extract(manifest, inventory, diagnosticSemanticResult, facts, options, diagnosticCSharpSemanticResult)));
        progress?.FinishStage(
            ScanProgressReporter.ScanOperation,
            ScanProgressStages.SpecializedExtraction,
            "completed",
            counts: new Dictionary<string, long> { ["facts"] = facts.Count });
        cancellationToken.ThrowIfCancellationRequested();

        return facts
            .GroupBy(fact => fact.FactId, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(fact => fact.FactType, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ThenBy(fact => fact.TargetSymbol, StringComparer.Ordinal)
            .ThenBy(fact => fact.FactId, StringComparer.Ordinal)
            .ToArray();
    }

    internal static IReadOnlySet<string> GetSemanticallyAnalyzedFiles(SemanticExtractionResult semanticResult) =>
        semanticResult.AnalyzedFiles is not null
            ? new HashSet<string>(semanticResult.AnalyzedFiles, StringComparer.Ordinal)
            : semanticResult.Facts
                .Select(candidate => candidate.Evidence.FilePath)
                .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                .ToHashSet(StringComparer.Ordinal);

    internal static IReadOnlyDictionary<string, IReadOnlyList<(int StartLine, int EndLine)>> BuildProtectedLineRanges(
        string repoPath,
        IReadOnlyList<ProtectedSourceSpan> protectedSourceSpans)
    {
        var result = new Dictionary<string, IReadOnlyList<(int StartLine, int EndLine)>>(StringComparer.Ordinal);
        foreach (var group in protectedSourceSpans.GroupBy(span => span.FilePath, StringComparer.Ordinal))
        {
            var fullPath = Path.Combine(repoPath, group.Key);
            if (!File.Exists(fullPath))
            {
                result[group.Key] = [(1, int.MaxValue)];
                continue;
            }

            try
            {
                var source = SourceText.From(File.ReadAllText(fullPath));
                result[group.Key] = group.Select(span =>
                {
                    var start = Math.Clamp(span.Start, 0, source.Length);
                    var length = Math.Clamp(span.Length, 0, source.Length - start);
                    var lineSpan = source.Lines.GetLinePositionSpan(new TextSpan(start, length));
                    return (lineSpan.Start.Line + 1, lineSpan.End.Line + 1);
                }).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                result[group.Key] = [(1, int.MaxValue)];
            }
        }
        return result;
    }

    internal static IEnumerable<CodeFact> FilterProtectedEvidence(
        IEnumerable<CodeFact> facts,
        IReadOnlyDictionary<string, IReadOnlyList<(int StartLine, int EndLine)>> protectedLineRanges) =>
        facts.Where(fact => !protectedLineRanges.TryGetValue(fact.Evidence.FilePath, out var ranges)
            || !ranges.Any(range => fact.Evidence.StartLine <= range.EndLine && range.StartLine <= fact.Evidence.EndLine));

    private static string GetGapMessage(SemanticFactCandidate gap)
    {
        if (gap.Properties is not null && gap.Properties.TryGetValue("message", out var message))
        {
            return message;
        }
        if (gap.RuleId is RuleIds.DatabaseFrameworkMigrationGap
            or RuleIds.DatabaseFrameworkMigrationContextLink
            or RuleIds.DatabaseEfCoreProviderConfig)
        {
            var gapKind = gap.Properties?.GetValueOrDefault("gapKind") ?? gap.ContractElement ?? "UnknownMigrationGap";
            return $"Framework migration coverage reduced: {gapKind}.";
        }
        if (gap.RuleId == RuleIds.CSharpRazorSemanticModelBindingGap)
        {
            var gapKind = gap.Properties?.GetValueOrDefault("gapKind") ?? gap.ContractElement ?? "UnknownRazorModelBindingGap";
            return $"Semantic Razor model-binding coverage reduced: {gapKind}.";
        }
        if (gap.RuleId == RuleIds.CSharpSemanticPropertyMappingGap)
        {
            var gapKind = gap.Properties?.GetValueOrDefault("gapKind") ?? gap.ContractElement ?? "UnknownPropertyMappingGap";
            return $"Direct property-mapping coverage reduced: {gapKind}.";
        }
        if (gap.RuleId == RuleIds.VisualBasicSemanticWorkspace)
        {
            var gapKind = gap.Properties?.GetValueOrDefault("gapKind") ?? gap.ContractElement ?? "UnknownVisualBasicWorkspaceGap";
            return $"Visual Basic semantic coverage reduced: {gapKind}.";
        }
        if (gap.RuleId == RuleIds.VisualBasicSemanticEventWiring)
        {
            var gapKind = gap.Properties?.GetValueOrDefault("gapKind") ?? gap.ContractElement ?? "UnknownVisualBasicEventCompositionGap";
            return $"Visual Basic event-composition coverage reduced: {gapKind}.";
        }
        return "Roslyn semantic analysis reported a gap.";
    }

    private static bool HasToolchainSemanticReduction(SemanticExtractionResult result) =>
        result.GapFacts.Any(gap => !IsProducerLocalSemanticGap(gap));

    private static bool IsProducerLocalSemanticGap(SemanticFactCandidate gap)
    {
        if (gap.RuleId == RuleIds.CSharpRazorSemanticModelBindingGap
            || gap.RuleId == RuleIds.CSharpSemanticPropertyMappingGap
            || gap.RuleId == RuleIds.VisualBasicSemanticEventWiring
            || gap.RuleId == RuleIds.VisualBasicSemanticExternalBoundary
            || gap.RuleId == RuleIds.VisualBasicSemanticMethodInvocation)
        {
            return true;
        }

        // An explicit project scope that excludes one language is an operator scope
        // decision, not a toolchain failure; the gap stays visible but local.
        if (gap.Properties?.GetValueOrDefault("gapKind") is "VisualBasicProjectsOutsideProjectScope" or "CSharpProjectsOutsideProjectScope")
        {
            return true;
        }

        return gap.RuleId == RuleIds.DatabaseOperationCallPattern
            && gap.Properties?.GetValueOrDefault("gapKind") == "VisualBasicAdoNetTargetUnavailable";
    }

    private static string GetBuildStatusReason(
        ScanManifest manifest,
        SemanticExtractionResult semanticResult,
        IReadOnlyList<CodeFact> binlogFacts,
        IReadOnlyList<string> knownGaps)
    {
        if (manifest.BuildStatus == "Succeeded")
        {
            return "MSBuildWorkspace loaded projects and Roslyn compilation reported no errors.";
        }

        if (manifest.BuildStatus != "FailedOrPartial")
        {
            return "No C# or Visual Basic project was available for MSBuildWorkspace semantic analysis.";
        }

        if (knownGaps.Any(gap => (gap.StartsWith("NuGet lockfile analysis reported", StringComparison.Ordinal)
            || gap.StartsWith("Build-output dependency analysis reported", StringComparison.Ordinal)
            || gap.StartsWith("Package producer file analysis reported", StringComparison.Ordinal)
            || gap.StartsWith("Package producer dependency analysis reported", StringComparison.Ordinal)
            || gap.StartsWith("CI workflow producer analysis reported", StringComparison.Ordinal))))
            return "Package/dependency evidence coverage is partial; inspect package manifest gaps and any separate semantic diagnostics.";

        var hasBinlogGap = binlogFacts.Any(fact =>
            fact.FactType == FactTypes.AnalysisGap
            || fact.FactType == FactTypes.MsBuildBinlogObserved
                && fact.Properties.GetValueOrDefault("recordedBuildResult") == "failed");
        var scopeOnlyReduction = semanticResult.ScopeReduced
            && semanticResult.GapFacts.All(gap => gap.Properties?.GetValueOrDefault("diagnosticKind")
                == BuildEnvironmentDiagnosticExtractor.DiagnosticKindScanScope);
        if (scopeOnlyReduction && !hasBinlogGap)
        {
            return "Configured scan scope omitted C# source evidence; semantic coverage is partial without claiming an MSBuildWorkspace load failure.";
        }

        return "MSBuildWorkspace project load or Roslyn compilation reported gaps; syntax fallback still ran.";
    }

    private static void AddSafeVersionProperties(SortedDictionary<string, string> properties, string? version, string key = "version", string? redactionReason = "unsafe-package-version")
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            properties[key] = string.Empty;
            return;
        }

        var trimmed = version.Trim();
        if (IsUnsafePackageVersion(trimmed))
        {
            properties[key + "Hash"] = FactFactory.Hash(trimmed, 32);
            if (redactionReason is not null)
            {
                properties[key == "version" ? "redactionReason" : key + "RedactionReason"] = redactionReason;
            }
            return;
        }

        properties[key] = trimmed;
    }

    private static bool IsUnsafePackageVersion(string value)
    {
        return value.Contains("://", StringComparison.Ordinal)
            || value.Contains("\\", StringComparison.Ordinal)
            || value.StartsWith("/", StringComparison.Ordinal)
            || value.StartsWith("./", StringComparison.Ordinal)
            || value.StartsWith("../", StringComparison.Ordinal)
            || value.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("git+", StringComparison.OrdinalIgnoreCase)
            || value.Contains("${", StringComparison.Ordinal)
            || value.Contains("$(", StringComparison.Ordinal)
            || value.Contains("%", StringComparison.Ordinal);
    }

    private static int? ExactSourceEnumerationLimit(ScanOptions options) =>
        options.ExactSourceScope
            ? (int)Math.Clamp((long)options.ExactSourceMaxFiles * 16, 1024, 65536)
            : null;

    private static void ValidateExactSourceScope(
        IReadOnlyList<FileInventoryItem> fullInventory,
        IReadOnlyList<FileInventoryItem> selectedInventory,
        ScanOptions options,
        StringComparer comparer)
    {
        if (!options.ExactSourceScope)
            return;

        var includes = options.IncludeGlobs ?? [];
        if (includes.Count == 0 || (options.ExcludeGlobs?.Count ?? 0) != 0
            || options.ExactSourceMaxFiles <= 0 || options.ExactSourceMaxBytes <= 0)
            throw new InvalidOperationException("ExactSourceScopeInvalidOptions");

        var declared = new HashSet<string>(comparer);
        foreach (var include in includes)
        {
            var normalized = FileInventory.NormalizeRelativePath(include.Replace('\\', '/'));
            if (string.IsNullOrWhiteSpace(normalized)
                || Path.IsPathRooted(include)
                || normalized.Split('/').Any(part => part is "" or "." or "..")
                || normalized.IndexOfAny(['*', '?', '[', ']']) >= 0
                || !declared.Add(normalized))
                throw new InvalidOperationException("ExactSourceScopeInvalidPath");
        }

        var actual = fullInventory.Select(item => item.RelativePath).ToHashSet(comparer);
        if (!declared.SetEquals(actual)
            || selectedInventory.Count != fullInventory.Count
            || selectedInventory.Any(item => !actual.Contains(item.RelativePath)))
            throw new InvalidOperationException("ExactSourceScopeInventoryMismatch");
        if (fullInventory.Count > options.ExactSourceMaxFiles
            || fullInventory.Sum(item => item.SizeBytes) > options.ExactSourceMaxBytes)
            throw new InvalidOperationException("ExactSourceScopeLimitExceeded");
    }

    internal static string SemanticRetryability(bool reduced, IReadOnlyList<SemanticFactCandidate> gaps) =>
        !reduced ? "not-required" : gaps.Any(gap => gap.Properties?.GetValueOrDefault("gapKind") == "VisualBasicDocumentExtractionFailed")
            ? "retry-after-correction" : "retry-after-dependency-restoration";

    private static IReadOnlyList<FileInventoryItem> ApplyScope(
        IReadOnlyList<FileInventoryItem> inventory,
        string repoPath,
        ScanOptions options)
    {
        var solutionPaths = NormalizeOptionPaths(repoPath, options.SolutionPaths);
        var projectPaths = NormalizeOptionPaths(repoPath, options.ProjectPaths);
        var includeGlobs = (options.IncludeGlobs ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
        var excludeGlobs = (options.ExcludeGlobs ?? []).Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
        var sourcePathComparer = CSharpSemanticExtractor.CreateSourcePathComparer(repoPath);
        var inventoriedProjects = inventory
            .Where(item => item.Kind is "Project" or "SqlProject" or "VisualBasicProject" or "NonCSharpProject")
            .Select(item => item.RelativePath).ToHashSet(sourcePathComparer);
        if (projectPaths.Any(path => !inventoriedProjects.Contains(path)))
            throw new ArgumentException("ProjectScopeUnmatched: every requested project must match an inventoried project.", nameof(options));
        var projectDirectories = projectPaths
            .Select(path => FileInventory.NormalizeRelativePath(Path.GetDirectoryName(path) ?? "."))
            .ToArray();

        return inventory
            .Where(item => includeGlobs.Length == 0 || includeGlobs.Any(glob => GlobMatches(item.RelativePath, glob, sourcePathComparer)))
            .Where(item => excludeGlobs.Length == 0 || !excludeGlobs.Any(glob => GlobMatches(item.RelativePath, glob, sourcePathComparer)))
            .Where(item => solutionPaths.Count == 0 || item.Kind != "Solution" || solutionPaths.Contains(item.RelativePath))
            .Where(item => projectPaths.Count == 0 || item.Kind is not ("Project" or "SqlProject" or "VisualBasicProject" or "NonCSharpProject") || projectPaths.Contains(item.RelativePath))
            .Where(item => projectDirectories.Length == 0
                || includeGlobs.Length > 0
                || item.Kind is "Solution"
                || projectPaths.Contains(item.RelativePath)
                || projectDirectories.Any(directory => IsUnderScopedDirectory(item.RelativePath, directory, sourcePathComparer)))
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<FileInventoryItem> IncludeSemanticallyAnalyzedFiles(
        IReadOnlyList<FileInventoryItem> scopedInventory,
        IReadOnlyList<FileInventoryItem> fullInventory,
        SemanticExtractionResult semanticResult)
    {
        if (semanticResult.AnalyzedFiles is null || semanticResult.AnalyzedFiles.Count == 0)
        {
            return scopedInventory;
        }

        var includedPaths = scopedInventory
            .Select(item => item.RelativePath)
            .ToHashSet(StringComparer.Ordinal);
        return scopedInventory
            .Concat(fullInventory.Where(item =>
                semanticResult.AnalyzedFiles.Contains(item.RelativePath)
                && includedPaths.Add(item.RelativePath)))
            .OrderBy(item => item.RelativePath, StringComparer.Ordinal)
            .ToArray();
    }

    private static HashSet<string> NormalizeOptionPaths(string repoPath, IReadOnlyList<string>? paths)
    {
        repoPath = Path.GetFullPath(repoPath);
        var result = new HashSet<string>(CSharpSemanticExtractor.CreateSourcePathComparer(repoPath));
        foreach (var path in paths ?? [])
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            var nativePath = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            var normalized = Path.GetRelativePath(repoPath, Path.GetFullPath(nativePath, repoPath));
            result.Add(FileInventory.NormalizeRelativePath(normalized));
        }

        return result;
    }

    private static bool IsUnderScopedDirectory(string relativePath, string directory, StringComparer pathComparer)
    {
        if (directory is "." or "")
        {
            return true;
        }

        var normalizedDirectory = directory.TrimEnd('/') + "/";
        var comparison = pathComparer.Equals("a", "A")
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return relativePath.StartsWith(normalizedDirectory, comparison);
    }

    internal static bool GlobMatches(string relativePath, string glob, StringComparer? pathComparer = null)
    {
        pathComparer ??= StringComparer.Ordinal;
        var normalizedPath = NormalizePathForFileSystemComparison(relativePath);
        var normalizedGlob = NormalizePathForFileSystemComparison(glob.Trim());
        if (string.IsNullOrWhiteSpace(normalizedGlob))
        {
            return false;
        }

        if (!normalizedGlob.Contains('*', StringComparison.Ordinal))
        {
            var directoryPrefix = normalizedGlob.TrimEnd('/') + "/";
            var comparison = pathComparer.Equals("a", "A")
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            return normalizedPath.Equals(normalizedGlob, comparison)
                || normalizedPath.StartsWith(directoryPrefix, comparison);
        }

        var regex = "^" + System.Text.RegularExpressions.Regex.Escape(normalizedGlob)
            .Replace("\\*\\*/", "(?:.*/)?", StringComparison.Ordinal)
            .Replace("\\*\\*", ".*", StringComparison.Ordinal)
            .Replace("\\*", "[^/]*", StringComparison.Ordinal) + "$";
        var regexOptions = System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        if (pathComparer.Equals("a", "A"))
            regexOptions |= System.Text.RegularExpressions.RegexOptions.IgnoreCase;
        return System.Text.RegularExpressions.Regex.IsMatch(normalizedPath, regex, regexOptions);
    }

    private static string NormalizePathForFileSystemComparison(string path)
    {
        var normalized = FileInventory.NormalizeRelativePath(path);
        return OperatingSystem.IsMacOS()
            ? normalized.Normalize(NormalizationForm.FormC)
            : normalized;
    }
}
