using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace TraceMap.Core;

public sealed record SemanticFactCandidate(
    string FactType,
    string RuleId,
    string EvidenceTier,
    EvidenceSpan Evidence,
    string? ProjectPath = null,
    string? SourceSymbol = null,
    string? TargetSymbol = null,
    string? ContractElement = null,
    IReadOnlyDictionary<string, string>? Properties = null,
    int? SourceStart = null,
    int? SourceLength = null);

public sealed record ProtectedSourceSpan(string FilePath, int Start, int Length);

public sealed record SemanticExtractionResult(
    IReadOnlyList<SemanticFactCandidate> Facts,
    IReadOnlyList<SemanticFactCandidate> GapFacts,
    bool Attempted,
    bool ReducedCoverage,
    IReadOnlySet<string>? AnalyzedFiles = null,
    bool ScopeReduced = false,
    IReadOnlySet<string>? CompilationInputFiles = null,
    IReadOnlyList<ProtectedSourceSpan>? ProtectedSourceSpans = null,
    IReadOnlyList<SourceMetadataIdentityCandidate>? SourceMetadataCandidates = null)
{
    internal IReadOnlyList<CSharpProjectSnapshot> Projects { get; init; } = [];
}

public static class CSharpSemanticExtractor
{
    private const string SyntheticExternalSourcePrefix = "__external__/csharp-";
    private static readonly ConcurrentDictionary<string, bool> CaseInsensitiveFileSystemCache = new(StringComparer.Ordinal);

    private static readonly Regex SafeCompilerTokenRegex = new(
        "'([A-Za-z_][A-Za-z0-9_]{0,127})'",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex WindowsRootedPathRegex = new(
        @"^(?:[A-Za-z]:[\\/]|\\\\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private sealed record CallbackConversionInfo(
        string BoundaryKind,
        INamedTypeSymbol? DelegateType,
        INamedTypeSymbol? ExpressionTreeType,
        ITypeSymbol TargetType);

    private static readonly HashSet<string> DbSaveMethods = new(StringComparer.Ordinal)
    {
        "SaveChanges",
        "SaveChangesAsync"
    };

    private static readonly HashSet<string> DapperMethods = new(StringComparer.Ordinal)
    {
        "Query",
        "QueryAsync",
        "Execute",
        "ExecuteAsync"
    };

    private static readonly IReadOnlyDictionary<string, string> EfOperationKinds =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Add"] = "insert-candidate",
            ["AddAsync"] = "insert-candidate",
            ["AddRange"] = "insert-candidate",
            ["AddRangeAsync"] = "insert-candidate",
            ["Update"] = "update-candidate",
            ["UpdateRange"] = "update-candidate",
            ["Remove"] = "delete-candidate",
            ["RemoveRange"] = "delete-candidate",
            ["Find"] = "select-candidate",
            ["FindAsync"] = "select-candidate",
            ["FromSql"] = "select-candidate",
            ["FromSqlRaw"] = "select-candidate",
            ["FromSqlInterpolated"] = "select-candidate",
            ["ExecuteSqlRaw"] = "execute-candidate",
            ["ExecuteSqlRawAsync"] = "execute-candidate",
            ["ExecuteSqlInterpolated"] = "execute-candidate",
            ["ExecuteSqlInterpolatedAsync"] = "execute-candidate",
            ["SaveChanges"] = "save-boundary",
            ["SaveChangesAsync"] = "save-boundary",
            ["BeginTransaction"] = "transaction-begin",
            ["BeginTransactionAsync"] = "transaction-begin",
            ["CommitTransaction"] = "transaction-commit",
            ["CommitTransactionAsync"] = "transaction-commit",
            ["RollbackTransaction"] = "transaction-rollback",
            ["RollbackTransactionAsync"] = "transaction-rollback"
        };

    private static readonly HashSet<string> EfOperationContainerNames = new(StringComparer.Ordinal)
    {
        "Database",
        "DatabaseFacade",
        "DbContext",
        "DbSet",
        "EntityFrameworkQueryableExtensions",
        "RelationalDatabaseFacadeExtensions",
        "RelationalQueryableExtensions"
    };

    private static readonly SymbolDisplayFormat SymbolFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions:
            SymbolDisplayMemberOptions.IncludeContainingType
            | SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeExplicitInterface,
        parameterOptions:
            SymbolDisplayParameterOptions.IncludeType
            | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeParamsRefOut
            | SymbolDisplayParameterOptions.IncludeDefaultValue,
        miscellaneousOptions:
            SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    public static SemanticExtractionResult Extract(
        string repoPath,
        IReadOnlyList<FileInventoryItem> inventory,
        ScanOptions? options = null,
        IReadOnlyList<FileInventoryItem>? fullInventory = null,
        CancellationToken cancellationToken = default,
        ScanProgressReporter? progress = null)
    {
        options ??= new ScanOptions(repoPath, ".");
        cancellationToken.ThrowIfCancellationRequested();
        var facts = new List<SemanticFactCandidate>();
        var gaps = new List<SemanticFactCandidate>();
        var analyzedFiles = new HashSet<string>(StringComparer.Ordinal);
        var compilationInputFiles = new CompilationInputSet();
        var protectedSourceSpans = new List<ProtectedSourceSpan>();
        List<SourceMetadataIdentityCandidate>? sourceMetadataCandidates = options.CompiledInputPaths is { Count: > 0 }
            || options.CompiledDependencyPaths is { Count: > 0 }
            || options.CompiledBindingReceiptPaths is { Count: > 0 }
                ? []
                : null;
        var projects = inventory.Where(item => item.Kind == "Project").OrderBy(item => item.RelativePath, StringComparer.Ordinal).ToArray();
        var solutions = inventory.Where(item => item.Kind == "Solution").OrderBy(item => item.RelativePath, StringComparer.Ordinal).ToArray();
        var useFullSourceInventory = options.ProjectPaths is { Count: > 0 }
            && options.IncludeGlobs is not { Count: > 0 };
        var csharpFiles = (useFullSourceInventory ? fullInventory ?? inventory : inventory)
            .Where(item => FileInventory.IsCSharpKind(item.Kind))
            .ToArray();
        var sourcePathComparer = CreateSourcePathComparer(repoPath);
        var inventoriedCSharpPaths = csharpFiles
            .Select(item => item.RelativePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .GroupBy(path => path, sourcePathComparer)
            .ToDictionary(group => group.Key, group => group.First(), sourcePathComparer);
        var compilationInputPaths = (fullInventory ?? inventory)
            .Where(item => FileInventory.IsCSharpKind(item.Kind))
            .Select(item => item.RelativePath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .GroupBy(path => path, sourcePathComparer)
            .ToDictionary(group => group.Key, group => group.First(), sourcePathComparer);
        var explicitlyExcludedSourcePaths = new HashSet<string>(sourcePathComparer);
        var selectedProjectPaths = projects
            .Select(item => item.RelativePath)
            .ToHashSet(sourcePathComparer);
        var excludeGlobs = (options.ExcludeGlobs ?? [])
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        // An explicit --project scope that selects only other-language projects puts
        // the repository's C# projects out of scope; that is not a missing project.
        var csharpProjectsScopedOut = options.ProjectPaths is { Count: > 0 }
            && (fullInventory ?? inventory).Any(item => item.Kind == "Project");
        if (projects.Length == 0 && csharpFiles.Length > 0 && csharpProjectsScopedOut)
        {
            gaps.Add(CreateGap(
                ".",
                "The explicit project scope selected no C# project; inventoried C# files outside that scope received no semantic analysis.",
                "CSharpProjectsOutsideProjectScope"));
            return new SemanticExtractionResult(facts, gaps, Attempted: false, ReducedCoverage: false, AnalyzedFiles: analyzedFiles);
        }

        if (projects.Length == 0 && csharpFiles.Length > 0)
        {
            gaps.Add(CreateGap(
                ".",
                "No C# project or solution was found; semantic analysis is unavailable for inventoried C# files.",
                "NoProjectOrSolution"));
            return new SemanticExtractionResult(facts, gaps, Attempted: false, ReducedCoverage: true, AnalyzedFiles: analyzedFiles);
        }

        if (projects.Length == 0)
        {
            return new SemanticExtractionResult(facts, gaps, Attempted: false, ReducedCoverage: false, AnalyzedFiles: analyzedFiles);
        }

        if (!TryRegisterMsBuild(repoPath, gaps, progress))
        {
            return new SemanticExtractionResult(facts, gaps, Attempted: true, ReducedCoverage: true, AnalyzedFiles: analyzedFiles);
        }

        RunRestoreIfRequested(repoPath, projects, solutions, options, gaps, cancellationToken);

        using var comReferenceFallback = ComReferenceWorkspaceFallback.Prepare(repoPath, projects);
        var workspaceProperties = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(options.TargetFramework))
        {
            workspaceProperties["TargetFramework"] = options.TargetFramework;
        }

        if (comReferenceFallback.IsActive)
        {
            workspaceProperties[ComReferenceWorkspaceFallback.CustomAfterTargetsProperty] = comReferenceFallback.TargetsPath!;
            foreach (var projectPath in comReferenceFallback.ProjectPaths)
            {
                gaps.Add(CreateGap(
                    projectPath,
                    "TraceMap omitted COM-reference resolution during design-time project loading; COM-defined symbols may remain unresolved.",
                    "ComReferenceResolutionSkipped",
                    projectPath));
            }
        }
        else if (comReferenceFallback.ProjectPaths.Count > 0)
        {
            foreach (var projectPath in comReferenceFallback.ProjectPaths)
            {
                gaps.Add(CreateGap(
                    projectPath,
                    "TraceMap could not install the bounded COM-reference design-time fallback; semantic project loading may remain reduced.",
                    "ComReferenceResolutionFallbackUnavailable",
                    projectPath));
            }
        }

        using var workspace = workspaceProperties.Count == 0
            ? MSBuildWorkspace.Create()
            : MSBuildWorkspace.Create(workspaceProperties);
        workspace.RegisterWorkspaceFailedHandler(args =>
        {
            // Attribute only a unique inventoried project path. Never publish the native message.
            var matches = projects.Where(item => args.Diagnostic.Message.Contains(
                Path.GetFullPath(item.RelativePath, repoPath), sourcePathComparer == StringComparer.OrdinalIgnoreCase
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)).Take(2).ToArray();
            var owner = matches.Length == 1 ? matches[0].RelativePath : null;
            gaps.Add(CreateGap(
                owner ?? ".",
                $"MSBuildWorkspace {args.Diagnostic.Kind}: {args.Diagnostic.Message}",
                "WorkspaceDiagnostic", owner));
        });

        var snapshots = new List<CSharpProjectSnapshot>();
        var loadedProjectPaths = new HashSet<string>(sourcePathComparer);
        var attempted = false;

        if (solutions.Length > 0)
        {
            for (var solutionIndex = 0; solutionIndex < solutions.Length; solutionIndex++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var solutionItem = solutions[solutionIndex];
                var solutionOrdinal = solutionIndex + 1;
                attempted = true;
                var solutionPath = Path.Combine(repoPath, solutionItem.RelativePath);
                progress?.StartStage(
                    ScanProgressReporter.ScanOperation,
                    ScanProgressStages.SolutionLoad,
                    solutionOrdinal);
                try
                {
                    var solution = BlockOnWorkspaceWait(
                        workspace.OpenSolutionAsync(solutionPath, cancellationToken: cancellationToken),
                        cancellationToken);
                    ExtractSolution(
                        repoPath,
                        solution,
                        inventoriedCSharpPaths,
                        compilationInputPaths,
                        excludeGlobs,
                        explicitlyExcludedSourcePaths,
                        facts,
                        gaps,
                        loadedProjectPaths,
                        analyzedFiles,
                        compilationInputFiles,
                        protectedSourceSpans,
                        snapshots,
                        sourceMetadataCandidates,
                        options.ProjectPaths is { Count: > 0 } ? selectedProjectPaths : null,
                        cancellationToken,
                        progress);
                    progress?.FinishStage(
                        ScanProgressReporter.ScanOperation,
                        ScanProgressStages.SolutionLoad,
                        "completed",
                        ordinal: solutionOrdinal);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (IsWorkspaceException(ex))
                {
                    gaps.Add(CreateGap(
                        solutionItem.RelativePath,
                        $"Unable to load solution with MSBuildWorkspace: {ex.Message}",
                        "SolutionLoadFailed"));
                    progress?.FinishStage(
                        ScanProgressReporter.ScanOperation,
                        ScanProgressStages.SolutionLoad,
                        "failed",
                        ordinal: solutionOrdinal,
                        failureCode: "SOLUTION_LOAD_FAILED");
                }
            }
        }

        var shouldLoadStandaloneProjects = options.SolutionPaths is not { Count: > 0 };
        var standaloneProjects = shouldLoadStandaloneProjects
            ? projects.Where(project => !loadedProjectPaths.Contains(project.RelativePath)).ToArray()
            : [];
        for (var projectIndex = 0; projectIndex < standaloneProjects.Length; projectIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var projectItem = standaloneProjects[projectIndex];
            var projectOrdinal = projectIndex + 1;
            attempted = true;
            var projectPath = Path.Combine(repoPath, projectItem.RelativePath);
            progress?.StartStage(
                ScanProgressReporter.ScanOperation,
                ScanProgressStages.ProjectLoad,
                projectOrdinal);
            try
            {
                // Opening a referencing project can already have populated this workspace.
                // Reuse the snapshot, but only extract projects selected by the inventory.
                var project = workspace.CurrentSolution.Projects.FirstOrDefault(p =>
                    p.FilePath is not null && sourcePathComparer.Equals(Path.GetFullPath(p.FilePath), Path.GetFullPath(projectPath)))
                    ?? BlockOnWorkspaceWait(
                        workspace.OpenProjectAsync(projectPath, cancellationToken: cancellationToken),
                        cancellationToken);
                var filteredSolution = RemoveExplicitlyExcludedSourceDocuments(
                    repoPath,
                    project.Solution,
                    excludeGlobs,
                    out var excludedPaths);
                explicitlyExcludedSourcePaths.UnionWith(excludedPaths);
                project = filteredSolution.GetProject(project.Id)
                    ?? throw new InvalidOperationException($"Filtered solution no longer contains project '{projectItem.RelativePath}'.");
                ExtractProject(
                    repoPath,
                    project,
                    inventoriedCSharpPaths,
                    compilationInputPaths,
                    facts,
                    gaps,
                    analyzedFiles,
                    compilationInputFiles,
                    protectedSourceSpans,
                    snapshots,
                    sourceMetadataCandidates,
                    projectOrdinal,
                    cancellationToken,
                    progress);
                loadedProjectPaths.Add(projectItem.RelativePath);
                progress?.FinishStage(
                    ScanProgressReporter.ScanOperation,
                    ScanProgressStages.ProjectLoad,
                    "completed",
                    ordinal: projectOrdinal);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (IsWorkspaceException(ex))
            {
                gaps.Add(CreateGap(
                    projectItem.RelativePath,
                    $"Unable to load project with MSBuildWorkspace: {ex.Message}",
                    "ProjectLoadFailed",
                    projectItem.RelativePath));
                progress?.FinishStage(
                    ScanProgressReporter.ScanOperation,
                    ScanProgressStages.ProjectLoad,
                    "failed",
                    ordinal: projectOrdinal,
                    failureCode: "PROJECT_LOAD_FAILED");
            }
        }

        if (explicitlyExcludedSourcePaths.Count > 0)
        {
            gaps.Add(CreateScanScopeExclusionGap(explicitlyExcludedSourcePaths.Count));
        }

        return new SemanticExtractionResult(
            facts,
            gaps,
            Attempted: attempted,
            ReducedCoverage: gaps.Count > 0,
            AnalyzedFiles: analyzedFiles,
            ScopeReduced: explicitlyExcludedSourcePaths.Count > 0,
            CompilationInputFiles: compilationInputFiles,
            ProtectedSourceSpans: protectedSourceSpans,
            SourceMetadataCandidates: sourceMetadataCandidates ?? []) { Projects = snapshots };
    }

    public static IReadOnlyList<CodeFact> MaterializeFacts(ScanManifest manifest, IEnumerable<SemanticFactCandidate> candidates)
    {
        return candidates
            .Select(candidate => FactFactory.Create(
                manifest,
                candidate.FactType,
                candidate.RuleId,
                candidate.EvidenceTier,
                candidate.Evidence,
                projectPath: candidate.ProjectPath,
                sourceSymbol: candidate.SourceSymbol,
                targetSymbol: candidate.TargetSymbol,
                contractElement: candidate.ContractElement,
                properties: candidate.Properties))
            .ToArray();
    }

    private static bool TryRegisterMsBuild(string repoPath, List<SemanticFactCandidate> gaps, ScanProgressReporter? progress)
    {
        progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.MsBuildRegistration);
        if (MsBuildRuntimeRegistration.TryRegister(repoPath, out var error))
        {
            progress?.FinishStage(ScanProgressReporter.ScanOperation, ScanProgressStages.MsBuildRegistration, "completed");
            return true;
        }

        gaps.Add(CreateGap(
            ".",
            $"Unable to register MSBuild for Roslyn semantic analysis: {error}",
            "MSBuildRegistrationFailed"));
        progress?.FinishStage(
            ScanProgressReporter.ScanOperation,
            ScanProgressStages.MsBuildRegistration,
            "failed",
            failureCode: "MSBUILD_REGISTRATION_FAILED");
        return false;
    }

    private static void RunRestoreIfRequested(
        string repoPath,
        IReadOnlyList<FileInventoryItem> projects,
        IReadOnlyList<FileInventoryItem> solutions,
        ScanOptions options,
        List<SemanticFactCandidate> gaps,
        CancellationToken cancellationToken)
    {
        if (!options.Restore)
        {
            return;
        }

        var targets = solutions.Count > 0
            ? solutions.Select(item => item.RelativePath)
            : projects.Select(item => item.RelativePath);
        foreach (var target in targets.OrderBy(path => path, StringComparer.Ordinal))
        {
            var (exitCode, message) = RunDotnetRestore(repoPath, target);
            if (exitCode != 0)
            {
                gaps.Add(CreateGap(
                    target,
                    $"dotnet restore failed with exit code {exitCode}: {message}",
                    "RestoreFailed",
                    target.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? target : null));
            }
        }
    }

    internal static (int ExitCode, string Message) RunDotnetRestore(string repoPath, string relativeTargetPath)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            WorkingDirectory = repoPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        process.StartInfo.ArgumentList.Add("restore");
        process.StartInfo.ArgumentList.Add(relativeTargetPath);

        if (!process.Start())
        {
            return (-1, "dotnet restore process failed to start.");
        }

        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromMinutes(10)))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best-effort cleanup only.
            }

            return (-1, "dotnet restore timed out after 10 minutes.");
        }

        Task.WaitAll([outputTask, errorTask], TimeSpan.FromSeconds(1));
        var output = outputTask.IsCompletedSuccessfully ? outputTask.Result : string.Empty;
        var error = errorTask.IsCompletedSuccessfully ? errorTask.Result : string.Empty;
        var message = string.Join(" ", new[] { LastNonEmptyLine(output), LastNonEmptyLine(error) }
            .Where(line => !string.IsNullOrWhiteSpace(line)));
        return (process.ExitCode, message);
    }

    private static string LastNonEmptyLine(string value)
    {
        return value
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault() ?? string.Empty;
    }

    private static void ExtractSolution(
        string repoPath,
        Solution solution,
        IReadOnlyDictionary<string, string> inventoriedCSharpPaths,
        IReadOnlyDictionary<string, string> compilationInputPaths,
        IReadOnlyList<string> excludeGlobs,
        HashSet<string> explicitlyExcludedSourcePaths,
        List<SemanticFactCandidate> facts,
        List<SemanticFactCandidate> gaps,
        HashSet<string> loadedProjectPaths,
        HashSet<string> analyzedFiles,
        CompilationInputSet compilationInputFiles,
        List<ProtectedSourceSpan> protectedSourceSpans,
        List<CSharpProjectSnapshot> snapshots,
        List<SourceMetadataIdentityCandidate>? sourceMetadataCandidates,
        IReadOnlySet<string>? selectedProjectPaths,
        CancellationToken cancellationToken,
        ScanProgressReporter? progress)
    {
        solution = RemoveExplicitlyExcludedSourceDocuments(
            repoPath,
            solution,
            excludeGlobs,
            out var excludedPaths);
        explicitlyExcludedSourcePaths.UnionWith(excludedPaths);
        var selectedProjects = solution.Projects
            .Where(project => string.Equals(project.Language, LanguageNames.CSharp, StringComparison.Ordinal))
            .OrderBy(project => ToRelativePath(repoPath, project.FilePath), StringComparer.Ordinal)
            .Where(project => selectedProjectPaths is null
                || selectedProjectPaths.Contains(ToRelativePath(repoPath, project.FilePath)))
            .ToArray();
        for (var projectIndex = 0; projectIndex < selectedProjects.Length; projectIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var project = selectedProjects[projectIndex];
            var relativeProjectPath = ToRelativePath(repoPath, project.FilePath);
            ExtractProject(
                repoPath,
                project,
                inventoriedCSharpPaths,
                compilationInputPaths,
                facts,
                gaps,
                analyzedFiles,
                compilationInputFiles,
                protectedSourceSpans,
                snapshots,
                sourceMetadataCandidates,
                projectOrdinal: projectIndex + 1,
                cancellationToken,
                progress);
            if (!string.IsNullOrWhiteSpace(project.FilePath))
            {
                loadedProjectPaths.Add(relativeProjectPath);
            }
        }
    }

    private static void ExtractProject(
        string repoPath,
        Project project,
        IReadOnlyDictionary<string, string> inventoriedCSharpPaths,
        IReadOnlyDictionary<string, string> compilationInputPaths,
        List<SemanticFactCandidate> facts,
        List<SemanticFactCandidate> gaps,
        HashSet<string> analyzedFiles,
        CompilationInputSet compilationInputFiles,
        List<ProtectedSourceSpan> protectedSourceSpans,
        List<CSharpProjectSnapshot> snapshots,
        List<SourceMetadataIdentityCandidate>? sourceMetadataCandidates,
        int? projectOrdinal,
        CancellationToken cancellationToken,
        ScanProgressReporter? progress)
    {
        var projectPath = ToRelativePath(repoPath, project.FilePath);
        Compilation? compilation;
        progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.Compilation, projectOrdinal);
        try
        {
            compilation = BlockOnWorkspaceWait(project.GetCompilationAsync(cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsWorkspaceException(ex))
        {
            gaps.Add(CreateGap(
                projectPath,
                $"Unable to create Roslyn compilation for project: {ex.Message}",
                "CompilationCreateFailed",
                projectPath));
            progress?.FinishStage(
                ScanProgressReporter.ScanOperation,
                ScanProgressStages.Compilation,
                "failed",
                ordinal: projectOrdinal,
                failureCode: "COMPILATION_CREATE_FAILED");
            return;
        }

        if (compilation is null)
        {
            gaps.Add(CreateGap(projectPath, "Roslyn returned no compilation for project.", "CompilationMissing", projectPath));
            progress?.FinishStage(
                ScanProgressReporter.ScanOperation,
                ScanProgressStages.Compilation,
                "failed",
                ordinal: projectOrdinal,
                failureCode: "COMPILATION_MISSING");
            return;
        }

        var gapsBeforeDiagnostics = gaps.Count;
        AddCompilationDiagnostics(repoPath, projectPath, compilation, gaps);
        // Whole-compilation document scope for internal-helper caller enumeration (Fill facts of this compilation only);
        // every compilation error the adapter reports as a CompilationDiagnostic gap makes that enumeration unknown.
        SqlServerCompilationScopes.Register(repoPath, project, compilation, hasErrors: gaps.Count > gapsBeforeDiagnostics,
            compilationInputPaths: compilationInputPaths);
        progress?.FinishStage(
            ScanProgressReporter.ScanOperation,
            ScanProgressStages.Compilation,
            "completed",
            ordinal: projectOrdinal);

        var snapshot = new CSharpProjectSnapshot(projectPath, project);
        var unavailableCompilationInputObserved = false;
        foreach (var document in project.Documents.OrderBy(document => ToRelativePath(repoPath, document.FilePath), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var projection = ToRelativePathProjection(repoPath, document.FilePath);
            if (!projection.IsExternal)
            {
                if (compilationInputPaths.TryGetValue(projection.Path, out var canonicalCompilationInputPath))
                {
                    compilationInputFiles.Record(canonicalCompilationInputPath, document.GetTextAsync(cancellationToken).GetAwaiter().GetResult());
                }
                else if (File.Exists(Path.Combine(repoPath, projection.Path.Replace('/', Path.DirectorySeparatorChar))))
                {
                    // A repository-local compilation input that appeared after initial
                    // inventory remains protected so source mutation fails loudly.
                    compilationInputFiles.Record(projection.Path, document.GetTextAsync(cancellationToken).GetAwaiter().GetResult());
                }
                else
                {
                    unavailableCompilationInputObserved = true;
                }
            }

            string? canonicalEvidencePath = null;
            if (!projection.IsExternal
                && !inventoriedCSharpPaths.TryGetValue(projection.Path, out canonicalEvidencePath))
            {
                continue;
            }

            var firstFact = facts.Count;
            ExtractDocument(
                repoPath,
                projectPath,
                document,
                compilation,
                facts,
                gaps,
                analyzedFiles,
                protectedSourceSpans,
                sourceMetadataCandidates,
                canonicalEvidencePath,
                snapshot,
                cancellationToken);
            if (canonicalEvidencePath is not null)
            {
                snapshot.Record(canonicalEvidencePath, facts, firstFact);
            }
        }

        snapshots.Add(snapshot);
        if (unavailableCompilationInputObserved)
        {
            gaps.Add(CreateGap(
                projectPath,
                "A project-declared C# compilation input was unavailable in the captured source inventory.",
                "CompilationInputUnavailable",
                projectPath));
        }
    }

    internal static Solution RemoveExplicitlyExcludedSourceDocuments(
        string repoPath,
        Solution solution,
        IReadOnlyList<string> excludeGlobs,
        out IReadOnlyList<string> excludedPaths)
    {
        if (excludeGlobs.Count == 0)
        {
            excludedPaths = [];
            return solution;
        }

        var sourcePathComparer = CreateSourcePathComparer(repoPath);
        var excludedDocuments = solution.Projects
            .SelectMany(project => project.Documents)
            .Where(document => !string.IsNullOrWhiteSpace(document.FilePath))
            .Where(document => !ToRelativePathProjection(repoPath, document.FilePath).IsExternal)
            .Select(document => new
            {
                document.Id,
                RelativePath = ToRelativePath(repoPath, document.FilePath)
            })
            .Where(document => excludeGlobs.Any(glob => ScanEngine.GlobMatches(
                document.RelativePath,
                glob,
                sourcePathComparer)))
            .ToArray();
        excludedPaths = excludedDocuments
            .Select(document => document.RelativePath)
            .Distinct(sourcePathComparer)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();

        if (excludedDocuments.Length == 0)
        {
            return solution;
        }
        var filtered = solution.RemoveDocuments(System.Collections.Immutable.ImmutableArray.CreateRange(
            excludedDocuments.Select(document => document.Id)));
        // Internal-helper caller enumeration must not treat a compilation missing excluded documents as complete.
        SqlServerCompilationScopes.MarkReduced(filtered, excludedDocuments.Select(document => document.Id.ProjectId));
        return filtered;
    }

    private static SemanticFactCandidate CreateScanScopeExclusionGap(int excludedDocumentCount)
    {
        var message = $"Configured scan scope omitted {excludedDocumentCount} repository-local C# source document(s) from semantic compilation.";
        return new SemanticFactCandidate(
            FactTypes.AnalysisGap,
            RuleIds.CSharpSemanticWorkspace,
            EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(
                ".",
                1,
                1,
                null,
                "CSharpSemanticExtractor",
                ScannerVersions.CSharpSemanticExtractor),
            Properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["coverageEffect"] = "reduces-semantic-coverage",
                ["diagnosticCode"] = "ScanScopeExcludedSources",
                ["diagnosticKind"] = "scan-scope",
                ["excludedDocumentCount"] = excludedDocumentCount.ToString(),
                ["gapKind"] = "ScanScopeExcludedSources",
                ["guidanceCode"] = "ReviewScanScope",
                ["message"] = message,
                ["messageHash"] = FactFactory.Hash(message, 32),
                ["sanitization"] = "categorical-count"
            });
    }

    private static void ExtractDocument(
        string repoPath,
        string? projectPath,
        Document document,
        Compilation compilation,
        List<SemanticFactCandidate> facts,
        List<SemanticFactCandidate> gaps,
        HashSet<string> analyzedFiles,
        List<ProtectedSourceSpan> protectedSourceSpans,
        List<SourceMetadataIdentityCandidate>? sourceMetadataCandidates,
        string? canonicalEvidencePath,
        CSharpProjectSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        if (!document.SupportsSyntaxTree || IsCompilerGeneratedDocument(document, cancellationToken))
        {
            return;
        }

        var pathProjection = ToRelativePathProjection(repoPath, document.FilePath);
        var filePath = canonicalEvidencePath ?? pathProjection.Path;
        if (pathProjection.IsExternal)
        {
            gaps.Add(CreateGap(
                filePath,
                "Roslyn loaded a source document outside the repository. TraceMap retained semantic evidence under a deterministic synthetic identity; the original host-local path was omitted.",
                "ExternalSourcePathProjected",
                projectPath));
        }
        SyntaxTree? tree;
        SyntaxNode? root;
        try
        {
            tree = BlockOnWorkspaceWait(document.GetSyntaxTreeAsync(cancellationToken), cancellationToken);
            root = tree is null ? null : tree.GetRoot();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsWorkspaceException(ex))
        {
            gaps.Add(CreateGap(filePath, $"Unable to read C# syntax tree for semantic analysis: {ex.Message}", "SyntaxTreeReadFailed", projectPath));
            return;
        }

        if (tree is null || root is null)
        {
            gaps.Add(CreateGap(filePath, "Roslyn returned no syntax tree for document.", "SyntaxTreeMissing", projectPath));
            return;
        }

        var model = compilation.GetSemanticModel(tree, ignoreAccessibility: true);
        analyzedFiles.Add(filePath);
        snapshot.Analyzed.Add(filePath);
        AddTypeDeclarationFacts(projectPath, filePath, root, model, facts);
        FrameworkMigrationEvidenceExtractor.Extract(projectPath, filePath, root, model, facts, gaps, protectedSourceSpans);
        var protectedFactStart = facts.Count;
        RazorSemanticModelBindingExtractor.Extract(projectPath, filePath, root, model, facts, gaps);
        PropertyMappingExtractor.Extract(projectPath, filePath, root, model, facts, gaps);
        LinqPipelineEvidenceExtractor.Extract(projectPath, filePath, root, model, facts, gaps);
        AddSymbolRelationshipFacts(projectPath, filePath, root, model, facts);
        AddFieldDeclarationFacts(projectPath, filePath, root, model, facts);
        AddParameterDeclarationFacts(projectPath, filePath, root, model, facts);
        AddLocalAliasFacts(repoPath, projectPath, filePath, root, model, facts);
        AddFieldAliasFacts(repoPath, projectPath, filePath, root, model, facts);
        AddPropertyAccessFacts(projectPath, filePath, root, model, facts);
        AddMethodInvocationFacts(repoPath, projectPath, filePath, root, model, facts);
        AddObjectCreationFacts(repoPath, projectPath, filePath, root, model, facts);
        AddFlowBoundaryFacts(projectPath, filePath, root, model, facts);
        AddRuntimeEvidenceFacts(projectPath, filePath, root, model, facts);
        AddContractMappingFacts(projectPath, filePath, root, model, facts);
        AddIntegrationFacts(projectPath, filePath, root, model, facts, gaps);
        RemoveProtectedSemanticFacts(facts, protectedFactStart, filePath, protectedSourceSpans);
        if (sourceMetadataCandidates is not null)
            SourceMetadataIdentityCollector.Collect(root, model, projectPath, filePath, LanguageNames.CSharp, sourceMetadataCandidates);
    }

    private static void AddTypeDeclarationFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var declaration in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol symbol)
            {
                continue;
            }

            var properties = AddSymbolProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["name"] = symbol.Name,
                    ["namespace"] = symbol.ContainingNamespace?.IsGlobalNamespace == false ? symbol.ContainingNamespace.ToDisplayString() : string.Empty,
                    ["typeKind"] = symbol.TypeKind.ToString()
                },
                "target",
                symbol);
            if (TryGetEdmEntityTypeIdentity(symbol) is { } conceptualIdentity)
            {
                LegacyDataSafeValues.AddSafeOrHash(properties, "generatedConceptualNamespace", "generatedConceptualNamespaceHash", conceptualIdentity.NamespaceName);
                LegacyDataSafeValues.AddSafeOrHash(properties, "generatedConceptualName", "generatedConceptualNameHash", conceptualIdentity.Name);
            }

            facts.Add(CreateSemanticFact(
                FactTypes.TypeDeclared,
                RuleIds.CSharpSemanticDeclarations,
                projectPath,
                filePath,
                declaration,
                targetSymbol: symbol.ToDisplayString(SymbolFormat),
                properties: properties));
        }
    }

    private static void AddEdmxCompositionCandidateFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts,
        List<SemanticFactCandidate> gaps)
    {
        // Bounded eligibility per design D5: only entity types carrying EF6
        // generated conceptual identity attributes, types referenced in this
        // file as DbSet/IDbSet entity arguments, or declarations in
        // designer-shaped files. No global property inventory is emitted.
        var dbSetEntityTypeIds = root.DescendantNodes().OfType<PropertyDeclarationSyntax>()
            .Select(property => model.GetDeclaredSymbol(property))
            .Where(propertySymbol => propertySymbol is not null && IsDbSetType(propertySymbol.Type))
            .Select(propertySymbol => propertySymbol!.Type is INamedTypeSymbol { TypeArguments.Length: 1 } dbSetType
                ? dbSetType.TypeArguments[0]
                : null)
            .Where(entityType => entityType is not null)
            .Select(entityType => entityType!.ToDisplayString(SymbolFormat))
            .ToHashSet(StringComparer.Ordinal);
        var designerShapedFile = Path.GetFileName(filePath).EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase);

        foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol symbol)
            {
                var carriesEdmAttributeSyntax = declaration.AttributeLists
                    .SelectMany(list => list.Attributes)
                    .Any(attribute => attribute.Name.ToString() is "EdmEntityType" or "EdmEntityTypeAttribute");
                if (designerShapedFile || carriesEdmAttributeSyntax)
                {
                    gaps.Add(CreateGap(
                        filePath,
                        $"A type declaration in an EDMX generated-code candidate file did not resolve to a compiler symbol at line {declaration.GetLocation().GetLineSpan().StartLinePosition.Line + 1}; EF6 composition evidence for it is unavailable.",
                        "EdmxCandidateSymbolResolution",
                        projectPath,
                        declaration.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
                }

                continue;
            }

            var attributeBearing = TryGetEdmEntityTypeIdentity(symbol) is not null;
            var dbSetCandidate = dbSetEntityTypeIds.Contains(symbol.ToDisplayString(SymbolFormat));
            if (!attributeBearing && !dbSetCandidate && !designerShapedFile)
            {
                continue;
            }

            foreach (var property in symbol.GetMembers().OfType<IPropertySymbol>())
            {
                if (!ReferenceEquals(property.ContainingType, symbol)
                    || !property.Locations.Any(location => location.SourceTree == root.SyntaxTree))
                {
                    continue;
                }

                var declarationSyntax = property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() as BasePropertyDeclarationSyntax;
                if (declarationSyntax is null)
                {
                    continue;
                }

                if (model.GetDeclaredSymbol(declarationSyntax) is not IPropertySymbol resolvedProperty || !ReferenceEquals(resolvedProperty, property))
                {
                    gaps.Add(CreateGap(
                        filePath,
                        $"A property declaration on EDMX composition candidate {symbol.ToDisplayString(SymbolFormat)} did not resolve to a compiler symbol; member evidence for it is unavailable.",
                        "EdmxCandidateSymbolResolution",
                        projectPath,
                        declarationSyntax.GetLocation().GetLineSpan().StartLinePosition.Line + 1));
                    continue;
                }

                var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["name"] = property.Name,
                    ["propertyName"] = property.Name,
                    ["edmxCompositionCandidate"] = "True",
                    ["candidateSignal"] = attributeBearing ? "generated-identity-attribute" : dbSetCandidate ? "dbset-entity-argument" : "designer-shaped-file"
                };
                AddSymbolProperties(properties, "target", property);
                AddSymbolProperties(properties, "containingType", symbol);
                facts.Add(CreateSemanticFact(
                    FactTypes.PropertyDeclared,
                    RuleIds.CSharpSemanticDeclarations,
                    projectPath,
                    filePath,
                    declarationSyntax,
                    sourceSymbol: symbol.ToDisplayString(SymbolFormat),
                    targetSymbol: property.ToDisplayString(SymbolFormat),
                    contractElement: property.Name,
                    properties: properties));
            }
        }
    }

    private static readonly HashSet<string> SupportedEdmEntityTypeAttributeNamespaces = new(StringComparer.Ordinal)
    {
        "System.Data.Entity.Core.Objects.DataClasses",
        "System.Data.Objects.DataClasses"
    };

    private static (string NamespaceName, string Name)? TryGetEdmEntityTypeIdentity(INamedTypeSymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (attribute.AttributeClass is not { } attributeClass
                || attributeClass.Name is not ("EdmEntityTypeAttribute" or "EdmEntityType"))
            {
                continue;
            }

            var attributeNamespace = attributeClass.ContainingNamespace?.ToDisplayString() ?? string.Empty;
            if (!SupportedEdmEntityTypeAttributeNamespaces.Contains(attributeNamespace))
            {
                continue;
            }

            string? namespaceName = null;
            string? name = null;
            foreach (var argument in attribute.NamedArguments)
            {
                if (argument.Key == "NamespaceName" && argument.Value.Value is string namespaceValue)
                {
                    namespaceName = namespaceValue;
                }
                else if (argument.Key == "Name" && argument.Value.Value is string nameValue)
                {
                    name = nameValue;
                }
            }

            if (namespaceName is null && attribute.ConstructorArguments.Length == 2
                && attribute.ConstructorArguments[0].Value is string constructorNamespace
                && attribute.ConstructorArguments[1].Value is string constructorName)
            {
                namespaceName = constructorNamespace;
                name ??= constructorName;
            }

            if (!string.IsNullOrWhiteSpace(namespaceName) && !string.IsNullOrWhiteSpace(name))
            {
                return (namespaceName!, name!);
            }
        }

        return null;
    }

    private static void AddSymbolRelationshipFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        AddTypeSymbolRelationshipFacts(projectPath, filePath, root, model, facts);
        AddMemberSymbolRelationshipFacts(projectPath, filePath, root, model, facts);
    }

    private static void AddTypeSymbolRelationshipFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var declaration in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
        {
            if (declaration.BaseList is null || model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol sourceType)
            {
                continue;
            }

            foreach (var baseTypeSyntax in declaration.BaseList.Types)
            {
                if (model.GetTypeInfo(baseTypeSyntax.Type).Type is not INamedTypeSymbol targetType
                    || targetType.TypeKind == TypeKind.Error)
                {
                    continue;
                }

                var relationshipKind = sourceType.TypeKind == TypeKind.Interface && targetType.TypeKind == TypeKind.Interface
                    ? "ExtendsInterface"
                    : targetType.TypeKind == TypeKind.Interface
                        ? "ImplementsInterface"
                        : "InheritsFrom";
                facts.Add(CreateSymbolRelationshipFact(
                    projectPath,
                    filePath,
                    baseTypeSyntax,
                    model,
                    sourceType,
                    targetType,
                    relationshipKind,
                    "BaseList"));
            }
        }
    }

    private static void AddMemberSymbolRelationshipFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var declaration in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration) is not IMethodSymbol method)
            {
                continue;
            }

            AddOverrideRelationshipFact(projectPath, filePath, declaration, model, facts, method, method.OverriddenMethod);
            AddInterfaceMemberRelationshipFacts(projectPath, filePath, declaration, model, facts, method);
        }

        foreach (var declaration in root.DescendantNodes().OfType<BasePropertyDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration) is not IPropertySymbol property)
            {
                continue;
            }

            AddOverrideRelationshipFact(projectPath, filePath, declaration, model, facts, property, property.OverriddenProperty);
            AddInterfaceMemberRelationshipFacts(projectPath, filePath, declaration, model, facts, property);
        }
    }

    private static void AddFieldDeclarationFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var variable in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (variable.Parent?.Parent is not FieldDeclarationSyntax || model.GetDeclaredSymbol(variable) is not IFieldSymbol field)
            {
                continue;
            }

            var properties = AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["fieldName"] = field.Name,
                    ["fieldType"] = field.Type.ToDisplayString(SymbolFormat),
                    ["calleeAssemblyPublicKeyToken"] = field.Type.ContainingAssembly is { } fieldAssembly
                        ? Convert.ToHexStringLower(fieldAssembly.Identity.PublicKeyToken.ToArray()) : string.Empty,
                    ["containingType"] = field.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["declaredAccessibility"] = field.DeclaredAccessibility.ToString(),
                    ["isStatic"] = field.IsStatic.ToString()
                },
                field.ContainingAssembly,
                field.Type.ContainingAssembly);
            AddSymbolProperties(properties, "source", field.ContainingType);
            AddSymbolProperties(properties, "target", field);

            facts.Add(CreateSemanticFact(
                FactTypes.FieldDeclared,
                RuleIds.CSharpSemanticDeclarations,
                projectPath,
                filePath,
                variable,
                sourceSymbol: field.ContainingType?.ToDisplayString(SymbolFormat),
                targetSymbol: field.ToDisplayString(SymbolFormat),
                contractElement: field.Name,
                properties: properties));
        }
    }

    private static void AddParameterDeclarationFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var parameterSyntax in root.DescendantNodes().OfType<ParameterSyntax>())
        {
            if (model.GetDeclaredSymbol(parameterSyntax) is not IParameterSymbol parameter)
            {
                continue;
            }

            var containingSymbol = parameter.ContainingSymbol;
            var properties = AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["parameterName"] = parameter.Name,
                    ["parameterType"] = parameter.Type.ToDisplayString(SymbolFormat),
                    ["parameterOrdinal"] = parameter.Ordinal.ToString(),
                    ["containingSymbol"] = containingSymbol?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["isOptional"] = parameter.IsOptional.ToString()
                },
                containingSymbol?.ContainingAssembly,
                parameter.Type.ContainingAssembly);
            AddSymbolProperties(properties, "source", containingSymbol);
            AddSymbolProperties(properties, "target", parameter);

            facts.Add(CreateSemanticFact(
                FactTypes.ParameterDeclared,
                RuleIds.CSharpSemanticDeclarations,
                projectPath,
                filePath,
                parameterSyntax,
                sourceSymbol: containingSymbol?.ToDisplayString(SymbolFormat),
                targetSymbol: parameter.ToDisplayString(SymbolFormat),
                contractElement: parameter.Name,
                properties: properties));
        }
    }

    private static void AddLocalAliasFacts(
        string repoPath,
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var variable in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (variable.Parent?.Parent is FieldDeclarationSyntax
                || variable.Initializer is null
                || model.GetDeclaredSymbol(variable) is not ILocalSymbol local)
            {
                continue;
            }

            AddLocalAliasFact(
                repoPath,
                projectPath,
                filePath,
                variable,
                variable.Initializer.Value,
                model,
                facts,
                local);
        }

        foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (!assignment.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.SimpleAssignmentExpression)
                || model.GetSymbolInfo(assignment.Left).Symbol is not ILocalSymbol local)
            {
                continue;
            }

            AddLocalAliasFact(
                repoPath,
                projectPath,
                filePath,
                assignment,
                assignment.Right,
                model,
                facts,
                local);
        }
    }

    private static void AddLocalAliasFact(
        string repoPath,
        string? projectPath,
        string filePath,
        SyntaxNode evidenceNode,
        ExpressionSyntax originExpression,
        SemanticModel model,
        List<SemanticFactCandidate> facts,
        ILocalSymbol local)
    {
        var originSymbol = model.GetSymbolInfo(originExpression).Symbol;
        if (originSymbol is null || SymbolEqualityComparer.Default.Equals(originSymbol, local))
        {
            return;
        }

        var containingSymbol = local.ContainingSymbol?.ToDisplayString(SymbolFormat);
        var originType = model.GetTypeInfo(originExpression).Type;
        var aliasSourceLocation = GetSourceLocation(repoPath, local);
        var originSourceLocation = GetSourceLocation(repoPath, originSymbol);
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["aliasSymbol"] = local.ToDisplayString(SymbolFormat),
                ["aliasSymbolKind"] = local.Kind.ToString(),
                ["aliasType"] = local.Type.ToDisplayString(SymbolFormat),
                ["aliasSourceFile"] = aliasSourceLocation.FilePath ?? string.Empty,
                ["aliasSourceStartLine"] = aliasSourceLocation.StartLine?.ToString() ?? string.Empty,
                ["aliasSourceEndLine"] = aliasSourceLocation.EndLine?.ToString() ?? string.Empty,
                ["containingSymbol"] = containingSymbol ?? string.Empty,
                ["originExpressionKind"] = GetExpressionKind(originExpression),
                ["originExpressionHash"] = FactFactory.Hash(originExpression.ToString(), 32),
                ["originSymbol"] = originSymbol.ToDisplayString(SymbolFormat),
                ["originSymbolKind"] = originSymbol.Kind.ToString(),
                ["originType"] = originType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                ["originSourceFile"] = originSourceLocation.FilePath ?? string.Empty,
                ["originSourceStartLine"] = originSourceLocation.StartLine?.ToString() ?? string.Empty,
                ["originSourceEndLine"] = originSourceLocation.EndLine?.ToString() ?? string.Empty
            },
            local.ContainingAssembly,
            originSymbol.ContainingAssembly ?? originType?.ContainingAssembly);
        AddSymbolProperties(properties, "source", local.ContainingSymbol);
        AddSymbolProperties(properties, "target", local);
        AddSymbolProperties(properties, "origin", originSymbol);

        facts.Add(CreateSemanticFact(
            FactTypes.LocalAlias,
            RuleIds.CSharpSemanticLocalAlias,
            projectPath,
            filePath,
            evidenceNode,
            sourceSymbol: containingSymbol,
            targetSymbol: local.ToDisplayString(SymbolFormat),
            contractElement: local.Name,
            properties: properties));
    }

    private static void AddFieldAliasFacts(
        string repoPath,
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (!assignment.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.SimpleAssignmentExpression)
                || model.GetSymbolInfo(assignment.Left).Symbol is not IFieldSymbol field)
            {
                continue;
            }

            AddFieldAliasFact(
                repoPath,
                projectPath,
                filePath,
                assignment,
                assignment.Right,
                model,
                facts,
                field);
        }
    }

    private static void AddFieldAliasFact(
        string repoPath,
        string? projectPath,
        string filePath,
        SyntaxNode evidenceNode,
        ExpressionSyntax originExpression,
        SemanticModel model,
        List<SemanticFactCandidate> facts,
        IFieldSymbol field)
    {
        var originSymbol = model.GetSymbolInfo(originExpression).Symbol;
        if (originSymbol is null || SymbolEqualityComparer.Default.Equals(originSymbol, field))
        {
            return;
        }

        var containingSymbol = model.GetEnclosingSymbol(evidenceNode.SpanStart)?.ToDisplayString(SymbolFormat);
        var originType = model.GetTypeInfo(originExpression).Type;
        var fieldSourceLocation = GetSourceLocation(repoPath, field);
        var originSourceLocation = GetSourceLocation(repoPath, originSymbol);
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["containingSymbol"] = containingSymbol ?? string.Empty,
                ["fieldSymbol"] = field.ToDisplayString(SymbolFormat),
                ["fieldSymbolKind"] = field.Kind.ToString(),
                ["fieldType"] = field.Type.ToDisplayString(SymbolFormat),
                    ["calleeAssemblyPublicKeyToken"] = field.Type.ContainingAssembly is { } fieldAssembly
                        ? Convert.ToHexStringLower(fieldAssembly.Identity.PublicKeyToken.ToArray()) : string.Empty,
                ["fieldSourceFile"] = fieldSourceLocation.FilePath ?? string.Empty,
                ["fieldSourceStartLine"] = fieldSourceLocation.StartLine?.ToString() ?? string.Empty,
                ["fieldSourceEndLine"] = fieldSourceLocation.EndLine?.ToString() ?? string.Empty,
                ["originExpressionKind"] = GetExpressionKind(originExpression),
                ["originExpressionHash"] = FactFactory.Hash(originExpression.ToString(), 32),
                ["originSymbol"] = originSymbol.ToDisplayString(SymbolFormat),
                ["originSymbolKind"] = originSymbol.Kind.ToString(),
                ["originType"] = originType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                ["originSourceFile"] = originSourceLocation.FilePath ?? string.Empty,
                ["originSourceStartLine"] = originSourceLocation.StartLine?.ToString() ?? string.Empty,
                ["originSourceEndLine"] = originSourceLocation.EndLine?.ToString() ?? string.Empty
            },
            field.ContainingAssembly,
            originSymbol.ContainingAssembly ?? originType?.ContainingAssembly);
        AddSymbolProperties(properties, "source", model.GetEnclosingSymbol(evidenceNode.SpanStart));
        AddSymbolProperties(properties, "target", field);
        AddSymbolProperties(properties, "origin", originSymbol);

        facts.Add(CreateSemanticFact(
            FactTypes.FieldAlias,
            RuleIds.CSharpSemanticFieldAlias,
            projectPath,
            filePath,
            evidenceNode,
            sourceSymbol: containingSymbol,
            targetSymbol: field.ToDisplayString(SymbolFormat),
            contractElement: field.Name,
            properties: properties));
    }

    private static void AddPropertyAccessFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var memberAccess in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (model.GetSymbolInfo(memberAccess).Symbol is IPropertySymbol property)
            {
                facts.Add(CreatePropertyAccessFact(projectPath, filePath, memberAccess, model, property));
            }
        }

        foreach (var memberBinding in root.DescendantNodes().OfType<MemberBindingExpressionSyntax>())
        {
            if (model.GetSymbolInfo(memberBinding).Symbol is IPropertySymbol property)
            {
                facts.Add(CreatePropertyAccessFact(projectPath, filePath, memberBinding, model, property));
            }
        }
    }

    private static SemanticFactCandidate CreatePropertyAccessFact(
        string? projectPath,
        string filePath,
        SyntaxNode node,
        SemanticModel model,
        IPropertySymbol property)
    {
        var enclosing = model.GetEnclosingSymbol(node.SpanStart);
        var containingType = property.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty;
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["containingType"] = containingType,
            ["propertyName"] = property.Name,
            ["propertyType"] = property.Type.ToDisplayString(SymbolFormat)
        };
        AddSymbolProperties(properties, "source", enclosing);
        AddSymbolProperties(properties, "target", property);

        if (node is MemberAccessExpressionSyntax access)
        {
            var receiver = model.GetSymbolInfo(access.Expression).Symbol;
            properties["receiverSymbol"] = receiver?.ToDisplayString(SymbolFormat) ?? string.Empty;
            AddSymbolProperties(properties, "receiver", receiver);
        }
        if (node.Parent is AssignmentExpressionSyntax assignment
            && assignment.Left == node && assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
        {
            var valueSymbol = model.GetSymbolInfo(assignment.Right).Symbol;
            properties["accessKind"] = "SimpleAssignmentTarget";
            properties["assignedValueSymbol"] = valueSymbol?.ToDisplayString(SymbolFormat) ?? string.Empty;
            AddSymbolProperties(properties, "assignedValue", valueSymbol);
        }

        return CreateSemanticFact(
            FactTypes.PropertyAccessed,
            RuleIds.CSharpSemanticPropertyAccess,
            projectPath,
            filePath,
            node,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: property.ToDisplayString(SymbolFormat),
            contractElement: property.Name,
            properties: properties);
    }

    private static void AddMethodInvocationFacts(
        string repoPath,
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
            {
                facts.Add(CreateSemanticFact("InvocationUnresolved", CSharpProjectSnapshot.UnknownRule,
                    projectPath, filePath, invocation) with { EvidenceTier = EvidenceTiers.Tier4Unknown });
                continue;
            }

            var enclosing = model.GetEnclosingSymbol(invocation.SpanStart);
            var enclosingSymbol = enclosing?.ToDisplayString(SymbolFormat);
            var methodProperties = AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["containingType"] = method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["methodName"] = method.Name,
                    ["methodKind"] = method.MethodKind.ToString()
                },
                enclosing?.ContainingAssembly,
                method.ContainingAssembly);
            AddSymbolProperties(methodProperties, "source", enclosing);
            AddSymbolProperties(methodProperties, "target", method);
            if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
            {
                var receiver = model.GetSymbolInfo(memberAccess.Expression).Symbol;
                methodProperties["receiverSymbol"] = receiver?.ToDisplayString(SymbolFormat) ?? string.Empty;
                methodProperties["receiverType"] = model.GetTypeInfo(memberAccess.Expression).Type?.ToDisplayString(SymbolFormat) ?? string.Empty;
                AddSymbolProperties(methodProperties, "receiver", receiver);
            }

            facts.Add(CreateSemanticFact(
                FactTypes.MethodInvoked,
                RuleIds.CSharpSemanticMethodInvocation,
                projectPath,
                filePath,
                invocation,
                sourceSymbol: enclosingSymbol,
                targetSymbol: method.ToDisplayString(SymbolFormat),
                contractElement: method.Name,
                properties: methodProperties));

            var callProperties = AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["callerSymbol"] = enclosingSymbol ?? string.Empty,
                    ["calleeSymbol"] = method.ToDisplayString(SymbolFormat),
                    ["calleeName"] = method.Name,
                    ["calleeContainingType"] = method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["callKind"] = "SemanticMethodInvocation",
                    ["coverageLabel"] = "bounded-semantic-callgraph"
                },
                enclosing?.ContainingAssembly,
                method.ContainingAssembly);
            AddSymbolProperties(callProperties, "source", enclosing);
            AddSymbolProperties(callProperties, "target", method);

            facts.Add(CreateSemanticFact(
                FactTypes.CallEdge,
                RuleIds.CSharpSemanticCallGraph,
                projectPath,
                filePath,
                invocation,
                sourceSymbol: enclosingSymbol,
                targetSymbol: method.ToDisplayString(SymbolFormat),
                contractElement: method.Name,
                properties: callProperties));

            AddArgumentPassedFacts(
                repoPath,
                projectPath,
                filePath,
                model,
                facts,
                invocation.ArgumentList.Arguments,
                method,
                invocation,
                enclosing,
                enclosingSymbol,
                method.ToDisplayString(SymbolFormat),
                "SemanticMethodInvocation");
        }
    }

    private static void AddObjectCreationFacts(
        string repoPath,
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            if (model.GetTypeInfo(creation).Type is not INamedTypeSymbol type
                || type.TypeKind == TypeKind.Error)
            {
                continue;
            }

            var constructor = model.GetSymbolInfo(creation).Symbol as IMethodSymbol;
            if (constructor?.ContainingType.TypeKind == TypeKind.Error)
            {
                continue;
            }
            var enclosing = model.GetEnclosingSymbol(creation.SpanStart);
            var enclosingSymbol = enclosing?.ToDisplayString(SymbolFormat);
            var createdType = type.ToDisplayString(SymbolFormat);
            var constructorSymbol = constructor?.ToDisplayString(SymbolFormat) ?? createdType;
            var assignedTo = GetAssignedVariableName(creation);

            var objectProperties = AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["callerSymbol"] = enclosingSymbol ?? string.Empty,
                    ["createdType"] = createdType,
                    ["createdTypeName"] = type.Name,
                    ["constructorSymbol"] = constructorSymbol,
                    ["assignedTo"] = assignedTo ?? string.Empty,
                    ["argumentCount"] = (creation.ArgumentList?.Arguments.Count ?? 0).ToString(),
                    ["creationKind"] = "SemanticObjectCreation"
                },
                enclosing?.ContainingAssembly,
                type.ContainingAssembly);
            AddSymbolProperties(objectProperties, "source", enclosing);
            AddSymbolProperties(objectProperties, "target", type);
            AddSymbolProperties(objectProperties, "constructor", constructor);

            facts.Add(CreateSemanticFact(
                FactTypes.ObjectCreated,
                RuleIds.CSharpSemanticObjectCreation,
                projectPath,
                filePath,
                creation,
                sourceSymbol: enclosingSymbol,
                targetSymbol: createdType,
                contractElement: type.Name,
                properties: objectProperties));

            var callProperties = AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["callerSymbol"] = enclosingSymbol ?? string.Empty,
                    ["calleeSymbol"] = constructorSymbol,
                    ["calleeName"] = type.Name,
                    ["calleeContainingType"] = createdType,
                    ["callKind"] = "SemanticObjectCreation",
                    ["assignedTo"] = assignedTo ?? string.Empty,
                    ["coverageLabel"] = "bounded-semantic-callgraph"
                },
                enclosing?.ContainingAssembly,
                type.ContainingAssembly);
            AddSymbolProperties(callProperties, "source", enclosing);
            AddSymbolProperties(callProperties, "target", (ISymbol?)constructor ?? type);

            facts.Add(CreateSemanticFact(
                FactTypes.CallEdge,
                RuleIds.CSharpSemanticCallGraph,
                projectPath,
                filePath,
                creation,
                sourceSymbol: enclosingSymbol,
                targetSymbol: constructorSymbol,
                contractElement: type.Name,
                properties: callProperties));

            if (constructor is not null && creation.ArgumentList is not null)
            {
                AddArgumentPassedFacts(
                    repoPath,
                    projectPath,
                    filePath,
                    model,
                    facts,
                    creation.ArgumentList.Arguments,
                    constructor,
                    creation,
                    enclosing,
                    enclosingSymbol,
                    constructorSymbol,
                    "SemanticObjectCreation");
            }
        }
    }

    private static void AddArgumentPassedFacts(
        string repoPath,
        string? projectPath,
        string filePath,
        SemanticModel model,
        List<SemanticFactCandidate> facts,
        SeparatedSyntaxList<ArgumentSyntax> arguments,
        IMethodSymbol callee,
        SyntaxNode callSite,
        ISymbol? caller,
        string? callerSymbol,
        string calleeSymbol,
        string callKind)
    {
        for (var index = 0; index < arguments.Count; index++)
        {
            var argument = arguments[index];
            var parameter = ResolveParameter(callee, argument, index);
            if (parameter is null)
            {
                continue;
            }

            var argumentSymbol = model.GetSymbolInfo(argument.Expression).Symbol;
            var argumentType = model.GetTypeInfo(argument.Expression).Type;
            var sourceLocation = GetSourceLocation(repoPath, argumentSymbol);
            var properties = AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["callerSymbol"] = callerSymbol ?? string.Empty,
                    ["calleeSymbol"] = calleeSymbol,
                    ["callKind"] = callKind,
                    ["parameterOrdinal"] = parameter.Ordinal.ToString(),
                    ["parameterName"] = parameter.Name,
                    ["parameterType"] = parameter.Type.ToDisplayString(SymbolFormat),
                    ["argumentOrdinal"] = index.ToString(),
                    ["argumentExpressionKind"] = GetExpressionKind(argument.Expression),
                    ["argumentExpressionHash"] = FactFactory.Hash(argument.Expression.ToString(), 32),
                    ["argumentSymbol"] = argumentSymbol?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["argumentSymbolKind"] = argumentSymbol?.Kind.ToString() ?? string.Empty,
                    ["argumentType"] = argumentType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["argumentSourceFile"] = sourceLocation.FilePath ?? string.Empty,
                    ["argumentSourceStartLine"] = sourceLocation.StartLine?.ToString() ?? string.Empty,
                    ["argumentSourceEndLine"] = sourceLocation.EndLine?.ToString() ?? string.Empty
                },
                caller?.ContainingAssembly,
                callee.ContainingAssembly);
            AddArgumentAssemblyProperties(properties, argumentSymbol, argumentType);
            AddSymbolProperties(properties, "source", caller);
            AddSymbolProperties(properties, "target", callee);
            AddSymbolProperties(properties, "parameter", parameter);
            AddSymbolProperties(properties, "argument", argumentSymbol);

            facts.Add(CreateSemanticFact(
                FactTypes.ArgumentPassed,
                RuleIds.CSharpSemanticValueFlow,
                projectPath,
                filePath,
                argument,
                sourceSymbol: callerSymbol,
                targetSymbol: calleeSymbol,
                contractElement: parameter.Name,
                properties: properties));
        }
    }

    private static void AddIntegrationFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts,
        List<SemanticFactCandidate> gaps)
    {
        AddDbContextFacts(projectPath, filePath, root, model, facts);
        AddEdmxCompositionCandidateFacts(projectPath, filePath, root, model, facts, gaps);
        AddIntegrationInvocationFacts(projectPath, filePath, root, model, facts);
        AddSqlCommandFacts(projectPath, filePath, root, model, facts);
    }

    private static void AddFlowBoundaryFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        AddBranchConditionFacts(projectPath, filePath, root, model, facts);
        AddMutationBoundaryFacts(projectPath, filePath, root, model, facts);
        AddInvocationBoundaryFacts(projectPath, filePath, root, model, facts);
        AddCallbackBoundaryFacts(projectPath, filePath, root, model, facts);
        AddAsyncBoundaryFacts(projectPath, filePath, root, model, facts);
    }

    private static void AddBranchConditionFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var statement in root.DescendantNodes().OfType<IfStatementSyntax>())
        {
            facts.Add(CreateBranchConditionFact(projectPath, filePath, statement, statement.Condition, model, "If"));
        }

        foreach (var expression in root.DescendantNodes().OfType<ConditionalExpressionSyntax>())
        {
            facts.Add(CreateBranchConditionFact(projectPath, filePath, expression, expression.Condition, model, "ConditionalExpression"));
        }

        foreach (var statement in root.DescendantNodes().OfType<SwitchStatementSyntax>())
        {
            facts.Add(CreateBranchConditionFact(projectPath, filePath, statement, statement.Expression, model, "Switch"));
        }

        foreach (var expression in root.DescendantNodes().OfType<SwitchExpressionSyntax>())
        {
            facts.Add(CreateBranchConditionFact(projectPath, filePath, expression, expression.GoverningExpression, model, "SwitchExpression"));
        }
    }

    private static SemanticFactCandidate CreateBranchConditionFact(
        string? projectPath,
        string filePath,
        SyntaxNode evidenceNode,
        ExpressionSyntax condition,
        SemanticModel model,
        string branchKind)
    {
        var conditionType = model.GetTypeInfo(condition).Type;
        return CreateSemanticFact(
            FactTypes.BranchCondition,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            evidenceNode,
            sourceSymbol: GetEnclosingSymbol(model, evidenceNode),
            targetSymbol: branchKind,
            contractElement: branchKind,
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = "BranchCondition",
                ["branchKind"] = branchKind,
                ["conditionExpressionKind"] = GetExpressionKind(condition),
                ["conditionExpressionHash"] = FactFactory.Hash(condition.ToString(), 32),
                ["conditionType"] = conditionType?.ToDisplayString(SymbolFormat) ?? string.Empty
            });
    }

    private static void AddMutationBoundaryFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            var targetSymbol = model.GetSymbolInfo(assignment.Left).Symbol;
            if (targetSymbol is not (IFieldSymbol or IPropertySymbol))
            {
                continue;
            }

            var assignedType = model.GetTypeInfo(assignment.Right).Type;
            facts.Add(CreateSemanticFact(
                FactTypes.ObjectMutation,
                RuleIds.CSharpSemanticFlowBoundary,
                projectPath,
                filePath,
                assignment,
                sourceSymbol: GetEnclosingSymbol(model, assignment),
                targetSymbol: targetSymbol.ToDisplayString(SymbolFormat),
                contractElement: targetSymbol.Name,
                properties: AddAssemblyProperties(
                    new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["boundaryKind"] = "ObjectMutation",
                        ["mutationKind"] = assignment.Kind().ToString(),
                        ["targetSymbol"] = targetSymbol.ToDisplayString(SymbolFormat),
                        ["targetSymbolKind"] = targetSymbol.Kind.ToString(),
                        ["assignedExpressionKind"] = GetExpressionKind(assignment.Right),
                        ["assignedExpressionHash"] = FactFactory.Hash(assignment.Right.ToString(), 32),
                        ["assignedType"] = assignedType?.ToDisplayString(SymbolFormat) ?? string.Empty
                    },
                    model.GetEnclosingSymbol(assignment.SpanStart)?.ContainingAssembly,
                    targetSymbol.ContainingAssembly)));
        }
    }

    private static void AddInvocationBoundaryFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var symbolInfo = model.GetSymbolInfo(invocation);
            var method = symbolInfo.Symbol as IMethodSymbol;
            var expression = invocation.Expression;
            var receiverExpression = GetInvocationReceiver(expression);
            var receiverType = receiverExpression is null ? null : model.GetTypeInfo(receiverExpression).Type;

            if (method is not null)
            {
                AddResolvedInvocationBoundaryFacts(projectPath, filePath, invocation, model, facts, method, receiverExpression, receiverType);
            }
            else if (receiverType?.TypeKind == TypeKind.Dynamic || model.GetTypeInfo(expression).Type?.TypeKind == TypeKind.Dynamic)
            {
                facts.Add(CreateDynamicInvocationFact(projectPath, filePath, invocation, model, expression.ToString(), receiverType));
            }
        }
    }

    private static void AddCallbackBoundaryFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var callback in root.DescendantNodes().OfType<AnonymousFunctionExpressionSyntax>())
        {
            if (!TryGetCallbackConversionInfo(callback, model, out var conversion))
            {
                continue;
            }

            facts.Add(CreateCallbackBoundaryFact(projectPath, filePath, callback, model, conversion));
            foreach (var capturedSymbol in GetCapturedParameterOrLocalSymbols(callback, model))
            {
                facts.Add(CreateCapturedValueCallbackBoundaryFact(projectPath, filePath, callback, model, capturedSymbol, conversion));
            }
        }

        foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (!assignment.IsKind(SyntaxKind.AddAssignmentExpression)
                && !assignment.IsKind(SyntaxKind.SubtractAssignmentExpression))
            {
                continue;
            }

            if (model.GetSymbolInfo(assignment.Left).Symbol is IEventSymbol eventSymbol)
            {
                facts.Add(CreateEventSubscriptionBoundaryFact(projectPath, filePath, assignment, model, eventSymbol));
            }
        }

        foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            if (model.GetTypeInfo(creation).Type is INamedTypeSymbol { TypeKind: TypeKind.Delegate } delegateType)
            {
                facts.Add(CreateDelegateCreationBoundaryFact(projectPath, filePath, creation, model, delegateType));
            }

            if (creation.ArgumentList is not null
                && model.GetSymbolInfo(creation).Symbol is not null)
            {
                AddDelegateArgumentBoundaryFacts(projectPath, filePath, creation.ArgumentList.Arguments, model, facts);
            }
        }

        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation).Symbol is not null)
            {
                AddDelegateArgumentBoundaryFacts(projectPath, filePath, invocation.ArgumentList.Arguments, model, facts);
            }
        }
    }

    private static void AddDelegateArgumentBoundaryFacts(
        string? projectPath,
        string filePath,
        SeparatedSyntaxList<ArgumentSyntax> arguments,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var argument in arguments)
        {
            var convertedType = model.GetTypeInfo(argument.Expression).ConvertedType;
            if (convertedType is INamedTypeSymbol { TypeKind: TypeKind.Delegate } delegateType
                && argument.Expression is not AnonymousFunctionExpressionSyntax)
            {
                facts.Add(CreateDelegateArgumentBoundaryFact(projectPath, filePath, argument, model, delegateType));
            }
        }
    }

    private static SemanticFactCandidate CreateCallbackBoundaryFact(
        string? projectPath,
        string filePath,
        AnonymousFunctionExpressionSyntax callback,
        SemanticModel model,
        CallbackConversionInfo conversion)
    {
        var enclosing = model.GetEnclosingSymbol(callback.SpanStart);
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = conversion.BoundaryKind,
                ["callbackBoundaryKind"] = callback switch
                {
                    SimpleLambdaExpressionSyntax => "SimpleLambda",
                    ParenthesizedLambdaExpressionSyntax => "ParenthesizedLambda",
                    AnonymousMethodExpressionSyntax => "AnonymousMethod",
                    _ => callback.Kind().ToString()
                },
                ["callbackExpressionKind"] = GetExpressionKind(callback),
                ["callbackExpressionHash"] = FactFactory.Hash(callback.ToString(), 32),
                ["callbackParameterCount"] = GetCallbackParameterCount(callback).ToString(),
                ["isAsync"] = callback.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword).ToString()
            },
            enclosing?.ContainingAssembly,
            conversion.TargetType.ContainingAssembly);
        AddCallbackConversionProperties(properties, conversion);
        AddSymbolProperties(properties, "source", enclosing);
        AddSymbolProperties(properties, "target", conversion.TargetType);

        return CreateSemanticFact(
            FactTypes.CallbackBoundary,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            callback,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: conversion.TargetType.ToDisplayString(SymbolFormat),
            contractElement: conversion.BoundaryKind,
            properties: properties);
    }

    private static SemanticFactCandidate CreateCapturedValueCallbackBoundaryFact(
        string? projectPath,
        string filePath,
        AnonymousFunctionExpressionSyntax callback,
        SemanticModel model,
        ISymbol capturedSymbol,
        CallbackConversionInfo conversion)
    {
        var enclosing = model.GetEnclosingSymbol(callback.SpanStart);
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = "CapturedValueCallbackBoundary",
                ["callbackExpressionKind"] = GetExpressionKind(callback),
                ["callbackExpressionHash"] = FactFactory.Hash(callback.ToString(), 32),
                ["capturedSymbol"] = capturedSymbol.ToDisplayString(SymbolFormat),
                ["capturedSymbolKind"] = capturedSymbol.Kind.ToString(),
                ["flowClassification"] = "NeedsReviewValuePath",
                ["isAsync"] = callback.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword).ToString()
            },
            enclosing?.ContainingAssembly,
            conversion.TargetType.ContainingAssembly);
        AddCallbackConversionProperties(properties, conversion);
        AddSymbolProperties(properties, "source", enclosing);
        AddSymbolProperties(properties, "target", conversion.TargetType);
        AddSymbolProperties(properties, "origin", capturedSymbol);

        return CreateSemanticFact(
            FactTypes.CallbackBoundary,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            callback,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: capturedSymbol.ToDisplayString(SymbolFormat),
            contractElement: capturedSymbol.Name,
            properties: properties);
    }

    private static SemanticFactCandidate CreateEventSubscriptionBoundaryFact(
        string? projectPath,
        string filePath,
        AssignmentExpressionSyntax assignment,
        SemanticModel model,
        IEventSymbol eventSymbol)
    {
        var enclosing = model.GetEnclosingSymbol(assignment.SpanStart);
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = "EventSubscriptionBoundary",
                ["eventSymbol"] = eventSymbol.ToDisplayString(SymbolFormat),
                ["eventType"] = eventSymbol.Type.ToDisplayString(SymbolFormat),
                ["subscriptionKind"] = assignment.IsKind(SyntaxKind.AddAssignmentExpression) ? "Subscribe" : "Unsubscribe",
                ["handlerExpressionKind"] = GetExpressionKind(assignment.Right),
                ["handlerExpressionHash"] = FactFactory.Hash(assignment.Right.ToString(), 32),
                ["flowClassification"] = "NeedsReviewValuePath"
            },
            enclosing?.ContainingAssembly,
            eventSymbol.ContainingAssembly);
        AddSymbolProperties(properties, "source", enclosing);
        AddSymbolProperties(properties, "target", eventSymbol);

        return CreateSemanticFact(
            FactTypes.CallbackBoundary,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            assignment,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: eventSymbol.ToDisplayString(SymbolFormat),
            contractElement: eventSymbol.Name,
            properties: properties);
    }

    private static SemanticFactCandidate CreateDelegateCreationBoundaryFact(
        string? projectPath,
        string filePath,
        ObjectCreationExpressionSyntax creation,
        SemanticModel model,
        INamedTypeSymbol delegateType)
    {
        var enclosing = model.GetEnclosingSymbol(creation.SpanStart);
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = "DelegateCreationBoundary",
                ["delegateType"] = delegateType.ToDisplayString(SymbolFormat),
                ["creationExpressionHash"] = FactFactory.Hash(creation.ToString(), 32),
                ["argumentCount"] = (creation.ArgumentList?.Arguments.Count ?? 0).ToString(),
                ["flowClassification"] = "NeedsReviewValuePath"
            },
            enclosing?.ContainingAssembly,
            delegateType.ContainingAssembly);
        AddSymbolProperties(properties, "source", enclosing);
        AddSymbolProperties(properties, "target", delegateType);

        return CreateSemanticFact(
            FactTypes.CallbackBoundary,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            creation,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: delegateType.ToDisplayString(SymbolFormat),
            contractElement: delegateType.Name,
            properties: properties);
    }

    private static SemanticFactCandidate CreateDelegateArgumentBoundaryFact(
        string? projectPath,
        string filePath,
        ArgumentSyntax argument,
        SemanticModel model,
        INamedTypeSymbol delegateType)
    {
        var enclosing = model.GetEnclosingSymbol(argument.SpanStart);
        var argumentSymbol = model.GetSymbolInfo(argument.Expression).Symbol;
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = "DelegateArgumentBoundary",
                ["delegateType"] = delegateType.ToDisplayString(SymbolFormat),
                ["handlerExpressionKind"] = GetExpressionKind(argument.Expression),
                ["handlerExpressionHash"] = FactFactory.Hash(argument.Expression.ToString(), 32),
                ["handlerSymbol"] = argumentSymbol?.ToDisplayString(SymbolFormat) ?? string.Empty,
                ["handlerSymbolKind"] = argumentSymbol?.Kind.ToString() ?? string.Empty,
                ["flowClassification"] = "NeedsReviewValuePath"
            },
            enclosing?.ContainingAssembly,
            delegateType.ContainingAssembly);
        AddSymbolProperties(properties, "source", enclosing);
        AddSymbolProperties(properties, "target", delegateType);
        AddSymbolProperties(properties, "argument", argumentSymbol);

        return CreateSemanticFact(
            FactTypes.CallbackBoundary,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            argument,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: delegateType.ToDisplayString(SymbolFormat),
            contractElement: delegateType.Name,
            properties: properties);
    }

    private static int GetCallbackParameterCount(AnonymousFunctionExpressionSyntax callback)
    {
        return callback switch
        {
            SimpleLambdaExpressionSyntax => 1,
            ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ParameterList.Parameters.Count,
            AnonymousMethodExpressionSyntax anonymous when anonymous.ParameterList is not null
                => anonymous.ParameterList.Parameters.Count,
            _ => 0
        };
    }

    private static IReadOnlyList<ISymbol> GetCapturedParameterOrLocalSymbols(
        AnonymousFunctionExpressionSyntax callback,
        SemanticModel model)
    {
        var captures = new SortedDictionary<string, ISymbol>(StringComparer.Ordinal);
        foreach (var identifier in callback
            .DescendantNodes(descendIntoChildren: node => ReferenceEquals(node, callback) || node is not AnonymousFunctionExpressionSyntax)
            .OfType<IdentifierNameSyntax>())
        {
            var symbol = model.GetSymbolInfo(identifier).Symbol;
            if (symbol is not IParameterSymbol and not ILocalSymbol)
            {
                continue;
            }

            var location = symbol.Locations.FirstOrDefault(location => location.IsInSource);
            if (location is null || callback.Span.Contains(location.SourceSpan))
            {
                continue;
            }

            var identity = CSharpSymbolIdentityProvider.TryCreate(symbol);
            captures[identity?.SymbolId ?? symbol.ToDisplayString(SymbolFormat)] = symbol;
        }

        return captures.Values.ToArray();
    }

    private static bool TryGetCallbackConversionInfo(
        AnonymousFunctionExpressionSyntax callback,
        SemanticModel model,
        out CallbackConversionInfo conversion)
    {
        conversion = null!;
        if (!HasResolvedCallbackCallSite(callback, model))
        {
            return false;
        }

        if (model.GetTypeInfo(callback).ConvertedType is not INamedTypeSymbol convertedType)
        {
            return false;
        }

        if (convertedType.TypeKind == TypeKind.Delegate)
        {
            if (!MatchesCallbackParameterCount(callback, convertedType))
            {
                return false;
            }

            conversion = new CallbackConversionInfo("CallbackBoundary", convertedType, null, convertedType);
            return true;
        }

        if (TryGetExpressionTreeDelegateType(convertedType, out var delegateType)
            && MatchesCallbackParameterCount(callback, delegateType))
        {
            conversion = new CallbackConversionInfo("ExpressionTreeBoundary", delegateType, convertedType, convertedType);
            return true;
        }

        return false;
    }

    // When a lambda or anonymous method is target-typed by an argument to an unresolved
    // call site (overload resolution failure), Roslyn's ConvertedType can pick an arbitrary
    // failed-overload candidate across runs (e.g., Func<T, bool> vs Func<T, int, bool>).
    // Require a resolved call site before emitting Tier1Semantic callback boundaries.
    private static bool HasResolvedCallbackCallSite(
        AnonymousFunctionExpressionSyntax callback,
        SemanticModel model)
    {
        SyntaxNode? current = callback;
        while (current.Parent is not null)
        {
            if (current.Parent is ParenthesizedExpressionSyntax)
            {
                current = current.Parent;
                continue;
            }

            if (current.Parent is ConditionalExpressionSyntax conditional
                && (ReferenceEquals(conditional.WhenTrue, current) || ReferenceEquals(conditional.WhenFalse, current)))
            {
                current = conditional;
                continue;
            }

            if (current.Parent is SwitchExpressionArmSyntax arm
                && ReferenceEquals(arm.Expression, current)
                && arm.Parent is SwitchExpressionSyntax switchExpression)
            {
                current = switchExpression;
                continue;
            }

            break;
        }

        if (current.Parent is not ArgumentSyntax argument)
        {
            return true;
        }

        return argument.Parent?.Parent switch
        {
            InvocationExpressionSyntax invocation => model.GetSymbolInfo(invocation).Symbol is not null,
            BaseObjectCreationExpressionSyntax creation => model.GetSymbolInfo(creation).Symbol is not null,
            ElementAccessExpressionSyntax elementAccess => model.GetSymbolInfo(elementAccess).Symbol is not null,
            ConstructorInitializerSyntax initializer => model.GetSymbolInfo(initializer).Symbol is not null,
            _ => true
        };
    }

    private static bool MatchesCallbackParameterCount(
        AnonymousFunctionExpressionSyntax callback,
        INamedTypeSymbol delegateType)
    {
        if (callback is AnonymousMethodExpressionSyntax { ParameterList: null })
        {
            return true;
        }

        return delegateType.DelegateInvokeMethod is { } invoke
            && invoke.Parameters.Length == GetCallbackParameterCount(callback);
    }

    private static void AddCallbackConversionProperties(
        SortedDictionary<string, string> properties,
        CallbackConversionInfo conversion)
    {
        if (conversion.DelegateType is not null && conversion.ExpressionTreeType is null)
        {
            properties["convertedDelegateType"] = conversion.DelegateType.ToDisplayString(SymbolFormat);
        }

        if (conversion.ExpressionTreeType is not null)
        {
            properties["convertedExpressionType"] = conversion.ExpressionTreeType.ToDisplayString(SymbolFormat);
            properties["underlyingDelegateType"] = conversion.DelegateType?.ToDisplayString(SymbolFormat) ?? string.Empty;
        }
    }

    private static void AddAsyncBoundaryFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var awaitExpression in root.DescendantNodes().OfType<AwaitExpressionSyntax>())
        {
            var fact = CreateAwaitBoundaryFact(projectPath, filePath, awaitExpression, model);
            if (fact is not null)
            {
                facts.Add(fact);
            }
        }

        foreach (var forEach in root.DescendantNodes().OfType<CommonForEachStatementSyntax>())
        {
            if (forEach.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword))
            {
                facts.Add(CreateAsyncStatementBoundaryFact(projectPath, filePath, forEach, model, "AwaitForEachBoundary"));
            }
        }

        foreach (var usingStatement in root.DescendantNodes().OfType<UsingStatementSyntax>())
        {
            if (usingStatement.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword))
            {
                facts.Add(CreateAsyncStatementBoundaryFact(projectPath, filePath, usingStatement, model, "AwaitUsingBoundary"));
            }
        }

        foreach (var localDeclaration in root.DescendantNodes().OfType<LocalDeclarationStatementSyntax>())
        {
            if (localDeclaration.AwaitKeyword.IsKind(SyntaxKind.AwaitKeyword)
                && localDeclaration.UsingKeyword.IsKind(SyntaxKind.UsingKeyword))
            {
                facts.Add(CreateAsyncStatementBoundaryFact(projectPath, filePath, localDeclaration, model, "AwaitUsingBoundary"));
            }
        }

        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation).Symbol is IMethodSymbol method && IsTaskSchedulingMethod(method))
            {
                facts.Add(CreateTaskSchedulingBoundaryFact(projectPath, filePath, invocation, model, method));
            }
        }

        foreach (var yield in root.DescendantNodes().OfType<YieldStatementSyntax>())
        {
            facts.Add(CreateIteratorBoundaryFact(projectPath, filePath, yield, model));
        }
    }

    private static SemanticFactCandidate? CreateAwaitBoundaryFact(
        string? projectPath,
        string filePath,
        AwaitExpressionSyntax awaitExpression,
        SemanticModel model)
    {
        var enclosing = model.GetEnclosingSymbol(awaitExpression.SpanStart);
        var awaitedType = model.GetTypeInfo(awaitExpression.Expression).Type;
        if (awaitedType?.TypeKind == TypeKind.Error)
        {
            return null;
        }
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = "AwaitBoundary",
                ["awaitedExpressionKind"] = GetExpressionKind(awaitExpression.Expression),
                ["awaitedExpressionHash"] = FactFactory.Hash(awaitExpression.Expression.ToString(), 32),
                ["awaitedType"] = awaitedType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                ["flowClassification"] = "NeedsReviewValuePath"
            },
            enclosing?.ContainingAssembly,
            awaitedType?.ContainingAssembly);
        AddSymbolProperties(properties, "source", enclosing);
        AddSymbolProperties(properties, "target", awaitedType);

        return CreateSemanticFact(
            FactTypes.AsyncBoundary,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            awaitExpression,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: awaitedType?.ToDisplayString(SymbolFormat) ?? "await",
            contractElement: "AwaitBoundary",
            properties: properties);
    }

    private static SemanticFactCandidate CreateTaskSchedulingBoundaryFact(
        string? projectPath,
        string filePath,
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IMethodSymbol method)
    {
        var enclosing = model.GetEnclosingSymbol(invocation.SpanStart);
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = "TaskSchedulingBoundary",
                ["methodSymbol"] = method.ToDisplayString(SymbolFormat),
                ["methodName"] = method.Name,
                ["containingType"] = method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                ["argumentCount"] = invocation.ArgumentList.Arguments.Count.ToString(),
                ["flowClassification"] = "NeedsReviewValuePath"
            },
            enclosing?.ContainingAssembly,
            method.ContainingAssembly);
        AddSymbolProperties(properties, "source", enclosing);
        AddSymbolProperties(properties, "target", method);

        return CreateSemanticFact(
            FactTypes.AsyncBoundary,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            invocation,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: method.ToDisplayString(SymbolFormat),
            contractElement: method.Name,
            properties: properties);
    }

    private static SemanticFactCandidate CreateAsyncStatementBoundaryFact(
        string? projectPath,
        string filePath,
        SyntaxNode statement,
        SemanticModel model,
        string boundaryKind)
    {
        var enclosing = model.GetEnclosingSymbol(statement.SpanStart);
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = boundaryKind,
                ["statementKind"] = statement.Kind().ToString(),
                ["statementHash"] = FactFactory.Hash(statement.ToString(), 32),
                ["flowClassification"] = "NeedsReviewValuePath"
            },
            enclosing?.ContainingAssembly,
            enclosing?.ContainingAssembly);
        AddSymbolProperties(properties, "source", enclosing);

        return CreateSemanticFact(
            FactTypes.AsyncBoundary,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            statement,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: boundaryKind,
            contractElement: boundaryKind,
            properties: properties);
    }

    private static SemanticFactCandidate CreateIteratorBoundaryFact(
        string? projectPath,
        string filePath,
        YieldStatementSyntax yield,
        SemanticModel model)
    {
        var enclosing = model.GetEnclosingSymbol(yield.SpanStart);
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = "IteratorBoundary",
                ["yieldKind"] = yield.Kind().ToString(),
                ["flowClassification"] = "NeedsReviewValuePath"
            },
            enclosing?.ContainingAssembly,
            enclosing?.ContainingAssembly);
        AddSymbolProperties(properties, "source", enclosing);

        return CreateSemanticFact(
            FactTypes.AsyncBoundary,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            yield,
            sourceSymbol: enclosing?.ToDisplayString(SymbolFormat),
            targetSymbol: "iterator",
            contractElement: "IteratorBoundary",
            properties: properties);
    }

    private static void AddResolvedInvocationBoundaryFacts(
        string? projectPath,
        string filePath,
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        List<SemanticFactCandidate> facts,
        IMethodSymbol method,
        ExpressionSyntax? receiverExpression,
        ITypeSymbol? receiverType)
    {
        if (IsDependencyResolutionMethod(method, invocation, model, out var dependencyType))
        {
            facts.Add(CreateInvocationBoundaryFact(
                projectPath,
                filePath,
                invocation,
                model,
                method,
                FactTypes.DependencyResolved,
                "DependencyResolved",
                dependencyType,
                receiverExpression,
                receiverType));
        }

        if (IsDeserializerMethod(method, invocation, out var deserializedType))
        {
            facts.Add(CreateInvocationBoundaryFact(
                projectPath,
                filePath,
                invocation,
                model,
                method,
                FactTypes.DeserializedObject,
                "DeserializedObject",
                deserializedType,
                receiverExpression,
                receiverType));
        }

        if (IsReflectionMethod(method))
        {
            facts.Add(CreateInvocationBoundaryFact(
                projectPath,
                filePath,
                invocation,
                model,
                method,
                FactTypes.ReflectionUsage,
                "ReflectionUsage",
                method.ReturnType.ToDisplayString(SymbolFormat),
                receiverExpression,
                receiverType));
        }

        if (IsCollectionMutationMethod(method))
        {
            facts.Add(CreateInvocationBoundaryFact(
                projectPath,
                filePath,
                invocation,
                model,
                method,
                FactTypes.CollectionMutation,
                "CollectionMutation",
                receiverType?.ToDisplayString(SymbolFormat) ?? method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                receiverExpression,
                receiverType));
        }
    }

    private static SemanticFactCandidate CreateInvocationBoundaryFact(
        string? projectPath,
        string filePath,
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IMethodSymbol method,
        string factType,
        string boundaryKind,
        string target,
        ExpressionSyntax? receiverExpression,
        ITypeSymbol? receiverType)
    {
        var receiverSymbol = receiverExpression is null ? null : model.GetSymbolInfo(receiverExpression).Symbol;
        return CreateSemanticFact(
            factType,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            invocation,
            sourceSymbol: GetEnclosingSymbol(model, invocation),
            targetSymbol: string.IsNullOrWhiteSpace(target) ? method.ToDisplayString(SymbolFormat) : target,
            contractElement: method.Name,
            properties: AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["boundaryKind"] = boundaryKind,
                    ["methodSymbol"] = method.ToDisplayString(SymbolFormat),
                    ["methodName"] = method.Name,
                    ["containingType"] = method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["receiverSymbol"] = receiverSymbol?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["receiverType"] = receiverType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["targetType"] = target,
                    ["argumentCount"] = invocation.ArgumentList.Arguments.Count.ToString()
                },
                model.GetEnclosingSymbol(invocation.SpanStart)?.ContainingAssembly,
                method.ContainingAssembly));
    }

    private static SemanticFactCandidate CreateDynamicInvocationFact(
        string? projectPath,
        string filePath,
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        string expression,
        ITypeSymbol? receiverType)
    {
        return CreateSemanticFact(
            FactTypes.DynamicInvocation,
            RuleIds.CSharpSemanticFlowBoundary,
            projectPath,
            filePath,
            invocation,
            sourceSymbol: GetEnclosingSymbol(model, invocation),
            targetSymbol: "dynamic",
            contractElement: "dynamic",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["boundaryKind"] = "DynamicInvocation",
                ["expressionHash"] = FactFactory.Hash(expression, 32),
                ["receiverType"] = receiverType?.ToDisplayString(SymbolFormat) ?? string.Empty
            });
    }

    private static void AddRuntimeEvidenceFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        AddDependencyRegistrationFacts(projectPath, filePath, root, model, facts);
        AddSerializerContractMemberFacts(projectPath, filePath, root, model, facts);
        AddReflectionTargetFacts(projectPath, filePath, root, model, facts);
        AddDynamicDispatchCandidateFacts(projectPath, filePath, root, model, facts);
        AddCollectionElementFlowFacts(projectPath, filePath, root, model, facts);
        AddMutationSemanticsFacts(projectPath, filePath, root, model, facts);
        AddBranchFeasibilityFacts(projectPath, filePath, root, model, facts);
    }

    private static void AddContractMappingFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        AddHttpRouteBindingFacts(projectPath, filePath, root, model, facts);
        AddDatabaseColumnMappingFacts(projectPath, filePath, root, model, facts);
        AddConfigBindingFacts(projectPath, filePath, root, model, facts);
    }

    private static void AddHttpRouteBindingFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var methodDeclaration in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(methodDeclaration) is not IMethodSymbol method)
            {
                continue;
            }

            var methodAttributes = methodDeclaration.AttributeLists.SelectMany(list => list.Attributes).ToArray();
            var classAttributes = methodDeclaration.FirstAncestorOrSelf<ClassDeclarationSyntax>()?.AttributeLists.SelectMany(list => list.Attributes).ToArray() ?? [];
            var routeTemplates = classAttributes.Concat(methodAttributes)
                .Select(attribute => TryGetHttpRouteAttribute(attribute, model, out _, out var routeTemplate) ? routeTemplate : null)
                .Where(template => !string.IsNullOrWhiteSpace(template))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var httpMethods = methodAttributes
                .Select(attribute => TryGetHttpRouteAttribute(attribute, model, out var httpMethod, out _) ? httpMethod : null)
                .Where(methodName => !string.IsNullOrWhiteSpace(methodName))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (routeTemplates.Length == 0 && httpMethods.Length == 0)
            {
                continue;
            }

            var bodyParameters = methodDeclaration.ParameterList.Parameters
                .Select(parameter => (Syntax: parameter, Symbol: model.GetDeclaredSymbol(parameter) as IParameterSymbol))
                .Where(item => item.Symbol is not null && IsHttpBodyParameter(item.Syntax, item.Symbol, model))
                .Select(item => item.Symbol!)
                .ToArray();
            var properties = AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["mappingKind"] = "HttpRouteBinding",
                    ["httpMethods"] = string.Join(",", httpMethods),
                    ["routeTemplates"] = string.Join(",", routeTemplates),
                    ["bodyParameterTypes"] = string.Join(",", bodyParameters.Select(parameter => parameter.Type.ToDisplayString(SymbolFormat))),
                    ["bodyParameterNames"] = string.Join(",", bodyParameters.Select(parameter => parameter.Name)),
                    ["methodSymbol"] = method.ToDisplayString(SymbolFormat),
                    ["containingType"] = method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty
                },
                method.ContainingAssembly,
                method.ContainingAssembly);
            AddSymbolProperties(properties, "target", method);

            facts.Add(CreateSemanticFact(
                FactTypes.HttpRouteBinding,
                RuleIds.CSharpSemanticContractMapping,
                projectPath,
                filePath,
                methodDeclaration,
                sourceSymbol: method.ContainingType?.ToDisplayString(SymbolFormat),
                targetSymbol: method.ToDisplayString(SymbolFormat),
                contractElement: method.Name,
                properties: properties));
        }
    }

    private static void AddDatabaseColumnMappingFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var classDeclaration in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(classDeclaration) is not INamedTypeSymbol type)
            {
                continue;
            }

            foreach (var attribute in classDeclaration.AttributeLists.SelectMany(list => list.Attributes))
            {
                if (!TryGetDatabaseMappingAttribute(attribute, model, out var mappingKind, out var mappedName))
                {
                    continue;
                }

                facts.Add(CreateDatabaseMappingFact(
                    projectPath,
                    filePath,
                    attribute,
                    model,
                    type,
                    type,
                    mappingKind,
                    mappedName,
                    mappingKind == "DatabaseTableMapping"
                        ? GetAttributeConstantStringArgument(attribute, model, "Schema")
                        : null));
            }
        }

        foreach (var member in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            if (member is not PropertyDeclarationSyntax and not FieldDeclarationSyntax)
            {
                continue;
            }

            var symbol = model.GetDeclaredSymbol(member);
            if (symbol is not (IPropertySymbol or IFieldSymbol))
            {
                continue;
            }

            foreach (var attribute in member.AttributeLists.SelectMany(list => list.Attributes))
            {
                if (!TryGetDatabaseMappingAttribute(attribute, model, out var mappingKind, out var mappedName))
                {
                    continue;
                }

                facts.Add(CreateDatabaseMappingFact(
                    projectPath,
                    filePath,
                    attribute,
                    model,
                    symbol.ContainingType,
                    symbol,
                    mappingKind,
                    mappedName));
            }
        }
    }

    private static void AddConfigBindingFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
                || method.Name is not ("Bind" or "Get"))
            {
                continue;
            }

            if (!TryGetConfigurationSection(invocation, out var sectionName))
            {
                continue;
            }

            var boundType = method.TypeArguments.Length > 0
                ? method.TypeArguments[0].ToDisplayString(SymbolFormat)
                : invocation.ArgumentList.Arguments.Select(argument => model.GetTypeInfo(argument.Expression).Type?.ToDisplayString(SymbolFormat)).FirstOrDefault(type => !string.IsNullOrWhiteSpace(type)) ?? string.Empty;
            facts.Add(CreateSemanticFact(
                FactTypes.ConfigBinding,
                RuleIds.CSharpSemanticContractMapping,
                projectPath,
                filePath,
                invocation,
                sourceSymbol: GetEnclosingSymbol(model, invocation),
                targetSymbol: boundType,
                contractElement: sectionName,
                properties: AddAssemblyProperties(
                    new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["mappingKind"] = "ConfigBinding",
                        ["sectionName"] = sectionName,
                        ["boundType"] = boundType,
                        ["methodSymbol"] = method.ToDisplayString(SymbolFormat)
                    },
                    model.GetEnclosingSymbol(invocation.SpanStart)?.ContainingAssembly,
                    method.ContainingAssembly)));
        }
    }

    private static void AddDependencyRegistrationFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
                || !TryGetDependencyRegistration(
                    method,
                    invocation,
                    model,
                    out var registrationKind,
                    out var registrationShape,
                    out var serviceType,
                    out var implementationType,
                    out var serviceTypeSymbol,
                    out var implementationTypeSymbol))
            {
                continue;
            }

            var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["evidenceKind"] = "DependencyRegistered",
                ["registrationKind"] = registrationKind,
                ["registrationShape"] = registrationShape,
                ["serviceType"] = serviceType,
                ["implementationType"] = implementationType,
                ["methodSymbol"] = method.ToDisplayString(SymbolFormat),
                ["argumentCount"] = invocation.ArgumentList.Arguments.Count.ToString()
            };
            AddSymbolProperties(properties, "serviceType", serviceTypeSymbol);
            AddSymbolProperties(properties, "implementationType", implementationTypeSymbol);
            facts.Add(CreateSemanticFact(
                FactTypes.DependencyRegistered,
                RuleIds.CSharpSemanticRuntimeEvidence,
                projectPath,
                filePath,
                invocation,
                sourceSymbol: GetEnclosingSymbol(model, invocation),
                targetSymbol: serviceType,
                contractElement: method.Name,
                properties: AddAssemblyProperties(
                    properties,
                    model.GetEnclosingSymbol(invocation.SpanStart)?.ContainingAssembly,
                    method.ContainingAssembly)));
        }
    }

    private static void AddSerializerContractMemberFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var member in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            if (member is not PropertyDeclarationSyntax and not FieldDeclarationSyntax)
            {
                continue;
            }

            var symbol = model.GetDeclaredSymbol(member);
            if (symbol is not (IPropertySymbol or IFieldSymbol))
            {
                continue;
            }

            foreach (var attributeList in member.AttributeLists)
            {
                foreach (var attribute in attributeList.Attributes)
                {
                    if (!TryGetSerializerContractAttribute(attribute, model, out var attributeName, out var contractName))
                    {
                        continue;
                    }

                    var memberType = symbol switch
                    {
                        IPropertySymbol property => property.Type,
                        IFieldSymbol field => field.Type,
                        _ => null
                    };
                    var containingType = symbol.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty;
                    var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["evidenceKind"] = "SerializerContractMember",
                        ["attributeName"] = attributeName,
                        ["contractName"] = contractName,
                        ["memberName"] = symbol.Name,
                        ["memberSymbol"] = symbol.ToDisplayString(SymbolFormat),
                        ["memberType"] = memberType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                        ["containingType"] = containingType
                    };
                    AddSymbolProperties(properties, "source", symbol.ContainingType);
                    AddSymbolProperties(properties, "target", symbol);
                    facts.Add(CreateSemanticFact(
                        FactTypes.SerializerContractMember,
                        RuleIds.CSharpSemanticRuntimeEvidence,
                        projectPath,
                        filePath,
                        attribute,
                        sourceSymbol: containingType,
                        targetSymbol: symbol.ToDisplayString(SymbolFormat),
                        contractElement: contractName,
                        properties: AddAssemblyProperties(
                            properties,
                            model.GetEnclosingSymbol(attribute.SpanStart)?.ContainingAssembly,
                            symbol.ContainingAssembly)));
                }
            }
        }
    }

    private static void AddReflectionTargetFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
                || !IsReflectionMethod(method)
                || !TryGetReflectionTarget(invocation, method, model, out var reflectionKind, out var declaringType, out var memberName))
            {
                continue;
            }

            var targetSymbol = string.IsNullOrWhiteSpace(memberName) ? declaringType : $"{declaringType}.{memberName}";
            facts.Add(CreateSemanticFact(
                FactTypes.ReflectionTarget,
                RuleIds.CSharpSemanticRuntimeEvidence,
                projectPath,
                filePath,
                invocation,
                sourceSymbol: GetEnclosingSymbol(model, invocation),
                targetSymbol: targetSymbol,
                contractElement: memberName ?? reflectionKind,
                properties: AddAssemblyProperties(
                    new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["evidenceKind"] = "ReflectionTarget",
                        ["reflectionKind"] = reflectionKind,
                        ["declaringType"] = declaringType,
                        ["memberName"] = memberName ?? string.Empty,
                        ["methodSymbol"] = method.ToDisplayString(SymbolFormat)
                    },
                    model.GetEnclosingSymbol(invocation.SpanStart)?.ContainingAssembly,
                    method.ContainingAssembly)));
        }
    }

    private static void AddDynamicDispatchCandidateFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var symbolInfo = model.GetSymbolInfo(invocation);
            if (symbolInfo.Symbol is not null)
            {
                continue;
            }

            var receiverExpression = GetInvocationReceiver(invocation.Expression);
            var receiverType = receiverExpression is null ? null : model.GetTypeInfo(receiverExpression).Type;
            if (receiverType?.TypeKind != TypeKind.Dynamic && model.GetTypeInfo(invocation.Expression).Type?.TypeKind != TypeKind.Dynamic)
            {
                continue;
            }

            var memberName = GetInvocationMemberName(invocation.Expression) ?? "dynamic";
            facts.Add(CreateSemanticFact(
                FactTypes.DynamicDispatchCandidate,
                RuleIds.CSharpSemanticRuntimeEvidence,
                projectPath,
                filePath,
                invocation,
                sourceSymbol: GetEnclosingSymbol(model, invocation),
                targetSymbol: memberName,
                contractElement: memberName,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["evidenceKind"] = "DynamicDispatchCandidate",
                    ["memberName"] = memberName,
                    ["receiverType"] = receiverType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["typeArguments"] = GetInvocationTypeArguments(invocation.Expression),
                    ["argumentCount"] = invocation.ArgumentList.Arguments.Count.ToString(),
                    ["expressionHash"] = FactFactory.Hash(invocation.Expression.ToString(), 32)
                }));
        }
    }

    private static void AddCollectionElementFlowFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
                || !IsCollectionMutationMethod(method)
                || !TryGetCollectionElementArgument(method, invocation, out var elementArgument, out var flowKind, out var elementOrdinal))
            {
                continue;
            }

            var receiverExpression = GetInvocationReceiver(invocation.Expression);
            var receiverSymbol = receiverExpression is null ? null : model.GetSymbolInfo(receiverExpression).Symbol;
            var receiverType = receiverExpression is null ? method.ContainingType : model.GetTypeInfo(receiverExpression).Type;
            var elementSymbol = model.GetSymbolInfo(elementArgument.Expression).Symbol;
            var elementType = model.GetTypeInfo(elementArgument.Expression).Type;
            var target = receiverSymbol?.ToDisplayString(SymbolFormat)
                ?? receiverType?.ToDisplayString(SymbolFormat)
                ?? method.ContainingType?.ToDisplayString(SymbolFormat)
                ?? method.Name;

            facts.Add(CreateSemanticFact(
                FactTypes.CollectionElementFlow,
                RuleIds.CSharpSemanticRuntimeEvidence,
                projectPath,
                filePath,
                invocation,
                sourceSymbol: GetEnclosingSymbol(model, invocation),
                targetSymbol: target,
                contractElement: method.Name,
                properties: AddAssemblyProperties(
                    new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["evidenceKind"] = "CollectionElementFlow",
                        ["flowKind"] = flowKind,
                        ["mutationMethod"] = method.Name,
                        ["collectionSymbol"] = receiverSymbol?.ToDisplayString(SymbolFormat) ?? string.Empty,
                        ["collectionType"] = receiverType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                        ["elementArgumentOrdinal"] = elementOrdinal.ToString(),
                        ["elementExpressionKind"] = GetExpressionKind(elementArgument.Expression),
                        ["elementExpressionHash"] = FactFactory.Hash(elementArgument.Expression.ToString(), 32),
                        ["elementSymbol"] = elementSymbol?.ToDisplayString(SymbolFormat) ?? string.Empty,
                        ["elementType"] = elementType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                        ["methodSymbol"] = method.ToDisplayString(SymbolFormat)
                    },
                    model.GetEnclosingSymbol(invocation.SpanStart)?.ContainingAssembly,
                    method.ContainingAssembly)));
        }
    }

    private static void AddMutationSemanticsFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            var targetSymbol = model.GetSymbolInfo(assignment.Left).Symbol;
            if (targetSymbol is not (IFieldSymbol or IPropertySymbol))
            {
                continue;
            }

            facts.Add(CreateMutationSemanticsFact(
                projectPath,
                filePath,
                assignment,
                assignment.Left,
                assignment.Right,
                model,
                targetSymbol,
                GetAssignmentSemantics(assignment)));
        }

        foreach (var unary in root.DescendantNodes().OfType<PrefixUnaryExpressionSyntax>())
        {
            AddUnaryMutationSemanticsFact(projectPath, filePath, unary, unary.Operand, model, facts);
        }

        foreach (var unary in root.DescendantNodes().OfType<PostfixUnaryExpressionSyntax>())
        {
            AddUnaryMutationSemanticsFact(projectPath, filePath, unary, unary.Operand, model, facts);
        }
    }

    private static void AddBranchFeasibilityFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var statement in root.DescendantNodes().OfType<IfStatementSyntax>())
        {
            AddBranchFeasibilityFact(projectPath, filePath, statement, statement.Condition, model, "If", facts);
        }

        foreach (var expression in root.DescendantNodes().OfType<ConditionalExpressionSyntax>())
        {
            AddBranchFeasibilityFact(projectPath, filePath, expression, expression.Condition, model, "ConditionalExpression", facts);
        }

        foreach (var statement in root.DescendantNodes().OfType<SwitchStatementSyntax>())
        {
            AddBranchFeasibilityFact(projectPath, filePath, statement, statement.Expression, model, "Switch", facts);
        }

        foreach (var expression in root.DescendantNodes().OfType<SwitchExpressionSyntax>())
        {
            AddBranchFeasibilityFact(projectPath, filePath, expression, expression.GoverningExpression, model, "SwitchExpression", facts);
        }
    }

    private static bool TryGetDependencyRegistration(
        IMethodSymbol method,
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        out string registrationKind,
        out string registrationShape,
        out string serviceType,
        out string implementationType,
        out ITypeSymbol? serviceTypeSymbol,
        out ITypeSymbol? implementationTypeSymbol)
    {
        registrationKind = string.Empty;
        registrationShape = string.Empty;
        serviceType = string.Empty;
        implementationType = string.Empty;
        serviceTypeSymbol = null;
        implementationTypeSymbol = null;

        var methodName = method.Name;
        var isKnownRegistrationName = methodName is "AddSingleton" or "AddScoped" or "AddTransient"
            or "AddKeyedSingleton" or "AddKeyedScoped" or "AddKeyedTransient"
            or "Register" or "RegisterType" or "RegisterInstance";
        if (!isKnownRegistrationName)
        {
            return false;
        }

        var typeArguments = method.TypeArguments
            .Where(argument => !string.IsNullOrWhiteSpace(argument.ToDisplayString(SymbolFormat)))
            .ToArray();
        var typeOfArguments = invocation.ArgumentList.Arguments
            .Select(argument => argument.Expression is TypeOfExpressionSyntax typeOfExpression
                ? model.GetTypeInfo(typeOfExpression.Type).Type
                : null)
            .OfType<ITypeSymbol>()
            .ToArray();

        if (typeArguments.Length > 0)
        {
            serviceTypeSymbol = typeArguments[0];
            implementationTypeSymbol = typeArguments.Length > 1 ? typeArguments[1] : serviceTypeSymbol;
        }
        else if (typeOfArguments.Length > 0)
        {
            serviceTypeSymbol = typeOfArguments[0];
            implementationTypeSymbol = typeOfArguments.Length > 1 ? typeOfArguments[1] : serviceTypeSymbol;
        }
        else
        {
            return false;
        }

        serviceType = serviceTypeSymbol.ToDisplayString(SymbolFormat);
        implementationType = implementationTypeSymbol.ToDisplayString(SymbolFormat);
        registrationKind = methodName;
        var hasStaticTypePair = invocation.ArgumentList.Arguments.Count == 0
            || invocation.ArgumentList.Arguments.Count == 2 && typeOfArguments.Length == 2;
        registrationShape = methodName.Contains("Keyed", StringComparison.Ordinal)
            ? "keyed-registration"
            : methodName == "RegisterInstance"
                ? "instance-registration"
                : IsOpenRegistrationType(serviceTypeSymbol) || IsOpenRegistrationType(implementationTypeSymbol)
                    ? "open-generic"
                    : hasStaticTypePair
                        ? "closed-type-pair"
                        : "factory-or-dynamic";
        return true;
    }

    private static bool IsOpenRegistrationType(ITypeSymbol type)
    {
        return type is ITypeParameterSymbol
            || type is INamedTypeSymbol namedType
                && (namedType.IsUnboundGenericType || namedType.TypeArguments.Any(IsOpenRegistrationType));
    }

    private static bool TryGetSerializerContractAttribute(
        AttributeSyntax attribute,
        SemanticModel model,
        out string attributeName,
        out string contractName)
    {
        attributeName = ((model.GetSymbolInfo(attribute).Symbol as IMethodSymbol)?.ContainingType?.ToDisplayString(SymbolFormat)
            ?? attribute.Name.ToString()).Trim();
        contractName = string.Empty;

        var shortName = attributeName.Split('.').Last();
        if (shortName.EndsWith("Attribute", StringComparison.Ordinal))
        {
            shortName = shortName[..^"Attribute".Length];
        }

        if (shortName is not ("JsonPropertyName" or "JsonProperty" or "DataMember"))
        {
            return false;
        }

        contractName = GetAttributeStringArgument(attribute, "Name")
            ?? GetAttributeStringArgument(attribute, "PropertyName")
            ?? GetAttributeStringArgument(attribute, null)
            ?? string.Empty;
        if (string.IsNullOrWhiteSpace(contractName))
        {
            return false;
        }

        return true;
    }

    private static bool TryGetHttpRouteAttribute(
        AttributeSyntax attribute,
        SemanticModel model,
        out string httpMethod,
        out string routeTemplate)
    {
        httpMethod = string.Empty;
        routeTemplate = GetAttributeStringArgument(attribute, null) ?? string.Empty;
        var attributeName = ((model.GetSymbolInfo(attribute).Symbol as IMethodSymbol)?.ContainingType?.ToDisplayString(SymbolFormat)
            ?? attribute.Name.ToString()).Trim();
        var shortName = attributeName.Split('.').Last();
        if (shortName.EndsWith("Attribute", StringComparison.Ordinal))
        {
            shortName = shortName[..^"Attribute".Length];
        }

        httpMethod = shortName switch
        {
            "HttpGet" => "GET",
            "HttpPost" => "POST",
            "HttpPut" => "PUT",
            "HttpDelete" => "DELETE",
            "HttpPatch" => "PATCH",
            "HttpHead" => "HEAD",
            "HttpOptions" => "OPTIONS",
            _ => string.Empty
        };

        return shortName == "Route" || !string.IsNullOrWhiteSpace(httpMethod);
    }

    private static bool IsHttpBodyParameter(ParameterSyntax parameterSyntax, IParameterSymbol parameter, SemanticModel model)
    {
        if (parameterSyntax.AttributeLists
            .SelectMany(list => list.Attributes)
            .Any(attribute => AttributeShortName(attribute, model) == "FromBody"))
        {
            return true;
        }

        var type = parameter.Type;
        return type.TypeKind is TypeKind.Class or TypeKind.Struct
            && type.SpecialType == SpecialType.None
            && !IsKnownTypeLike(type, "String")
            && !IsKnownTypeLike(type, "CancellationToken");
    }

    private static bool TryGetDatabaseMappingAttribute(
        AttributeSyntax attribute,
        SemanticModel model,
        out string mappingKind,
        out string mappedName)
    {
        mappingKind = string.Empty;
        mappedName = string.Empty;
        var shortName = AttributeShortName(attribute, model);
        if (shortName is not ("Table" or "Column"))
        {
            return false;
        }

        mappingKind = shortName == "Table" ? "DatabaseTableMapping" : "DatabaseColumnMapping";
        mappedName = GetAttributeConstantStringArgument(attribute, model, "Name")
            ?? GetAttributeConstantStringArgument(attribute, model, null)
            ?? string.Empty;
        return !string.IsNullOrWhiteSpace(mappedName);
    }

    private static SemanticFactCandidate CreateDatabaseMappingFact(
        string? projectPath,
        string filePath,
        AttributeSyntax attribute,
        SemanticModel model,
        INamedTypeSymbol? containingType,
        ISymbol mappedSymbol,
        string mappingKind,
        string mappedName,
        string? schemaName = null)
    {
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["configurationKind"] = "annotation",
                ["entityType"] = containingType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                ["mappingKind"] = mappingKind,
                ["mappedName"] = mappedName,
                ["mappedSymbol"] = mappedSymbol.ToDisplayString(SymbolFormat),
                ["mappedSymbolKind"] = mappedSymbol.Kind.ToString(),
                ["containingType"] = containingType?.ToDisplayString(SymbolFormat) ?? string.Empty
            },
            mappedSymbol.ContainingAssembly,
            mappedSymbol.ContainingAssembly);
        if (mappingKind == "DatabaseColumnMapping")
        {
            properties["memberName"] = mappedSymbol.Name;
        }
        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            properties["schemaName"] = schemaName;
        }
        AddSymbolProperties(properties, "target", mappedSymbol);

        return CreateSemanticFact(
            FactTypes.DatabaseColumnMapping,
            RuleIds.CSharpSemanticContractMapping,
            projectPath,
            filePath,
            attribute,
            sourceSymbol: containingType?.ToDisplayString(SymbolFormat),
            targetSymbol: mappedSymbol.ToDisplayString(SymbolFormat),
            contractElement: mappedName,
            properties: properties);
    }

    private static bool TryGetConfigurationSection(InvocationExpressionSyntax invocation, out string sectionName)
    {
        sectionName = string.Empty;
        var expression = invocation.Expression;
        var receiver = GetInvocationReceiver(expression);
        while (receiver is InvocationExpressionSyntax receiverInvocation)
        {
            if (GetInvocationMemberName(receiverInvocation.Expression) == "GetSection"
                && receiverInvocation.ArgumentList.Arguments.Count > 0
                && GetNameExpressionValue(receiverInvocation.ArgumentList.Arguments[0].Expression) is { Length: > 0 } literalSection)
            {
                sectionName = literalSection;
                return true;
            }

            receiver = GetInvocationReceiver(receiverInvocation.Expression);
        }

        return false;
    }

    private static string AttributeShortName(AttributeSyntax attribute, SemanticModel model)
    {
        var attributeName = ((model.GetSymbolInfo(attribute).Symbol as IMethodSymbol)?.ContainingType?.ToDisplayString(SymbolFormat)
            ?? attribute.Name.ToString()).Trim();
        var shortName = attributeName.Split('.').Last();
        return shortName.EndsWith("Attribute", StringComparison.Ordinal)
            ? shortName[..^"Attribute".Length]
            : shortName;
    }

    private static bool IsKnownTypeLike(ITypeSymbol type, string name)
    {
        return type.Name.Equals(name, StringComparison.Ordinal)
            || type.ToDisplayString(SymbolFormat).EndsWith("." + name, StringComparison.Ordinal);
    }

    private static bool TryGetReflectionTarget(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        SemanticModel model,
        out string reflectionKind,
        out string declaringType,
        out string? memberName)
    {
        reflectionKind = method.Name;
        declaringType = string.Empty;
        memberName = null;

        if (method.Name is "CreateInstance" or "CreateInstanceFrom")
        {
            declaringType = method.TypeArguments.Length > 0
                ? method.TypeArguments[0].ToDisplayString(SymbolFormat)
                : invocation.ArgumentList.Arguments
                    .Select(argument => GetTypeOfExpressionDisplay(argument.Expression, model))
                    .FirstOrDefault(type => !string.IsNullOrWhiteSpace(type)) ?? string.Empty;
            return !string.IsNullOrWhiteSpace(declaringType);
        }

        if (invocation.Expression is not MemberAccessExpressionSyntax memberAccess)
        {
            return false;
        }

        declaringType = GetTypeOfExpressionDisplay(memberAccess.Expression, model) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(declaringType))
        {
            return false;
        }

        if (invocation.ArgumentList.Arguments.Count > 0)
        {
            memberName = GetNameExpressionValue(invocation.ArgumentList.Arguments[0].Expression);
        }

        return true;
    }

    private static bool TryGetCollectionElementArgument(
        IMethodSymbol method,
        InvocationExpressionSyntax invocation,
        out ArgumentSyntax elementArgument,
        out string flowKind,
        out int elementOrdinal)
    {
        elementArgument = default!;
        flowKind = string.Empty;
        elementOrdinal = 0;

        if (method.Name is not ("Add" or "AddRange" or "Insert" or "InsertRange" or "Enqueue" or "Push" or "TryAdd"))
        {
            return false;
        }

        if (invocation.ArgumentList.Arguments.Count == 0)
        {
            return false;
        }

        elementOrdinal = method.Name is "Insert" or "InsertRange"
            ? Math.Min(1, invocation.ArgumentList.Arguments.Count - 1)
            : method.Name == "TryAdd" && invocation.ArgumentList.Arguments.Count > 1
                ? 1
                : 0;
        elementArgument = invocation.ArgumentList.Arguments[elementOrdinal];
        flowKind = method.Name is "AddRange" or "InsertRange" ? "CollectionRangeInput" : "CollectionElementInput";
        return true;
    }

    private static void AddUnaryMutationSemanticsFact(
        string? projectPath,
        string filePath,
        SyntaxNode evidenceNode,
        ExpressionSyntax operand,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        var targetSymbol = model.GetSymbolInfo(operand).Symbol;
        if (targetSymbol is not (IFieldSymbol or IPropertySymbol))
        {
            return;
        }

        facts.Add(CreateMutationSemanticsFact(
            projectPath,
            filePath,
            evidenceNode,
            operand,
            null,
            model,
            targetSymbol,
            evidenceNode.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PostIncrementExpression ? "Increment" : "Decrement"));
    }

    private static SemanticFactCandidate CreateMutationSemanticsFact(
        string? projectPath,
        string filePath,
        SyntaxNode evidenceNode,
        ExpressionSyntax targetExpression,
        ExpressionSyntax? valueExpression,
        SemanticModel model,
        ISymbol targetSymbol,
        string mutationSemantics)
    {
        var valueType = valueExpression is null ? null : model.GetTypeInfo(valueExpression).Type;
        var targetType = targetSymbol switch
        {
            IPropertySymbol property => property.Type,
            IFieldSymbol field => field.Type,
            _ => null
        };
        return CreateSemanticFact(
            FactTypes.MutationSemantics,
            RuleIds.CSharpSemanticRuntimeEvidence,
            projectPath,
            filePath,
            evidenceNode,
            sourceSymbol: GetEnclosingSymbol(model, evidenceNode),
            targetSymbol: targetSymbol.ToDisplayString(SymbolFormat),
            contractElement: targetSymbol.Name,
            properties: AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["evidenceKind"] = "MutationSemantics",
                    ["mutationSemantics"] = mutationSemantics,
                    ["targetSymbol"] = targetSymbol.ToDisplayString(SymbolFormat),
                    ["targetSymbolKind"] = targetSymbol.Kind.ToString(),
                    ["targetType"] = targetType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                    ["targetExpressionKind"] = GetExpressionKind(targetExpression),
                    ["valueExpressionKind"] = valueExpression is null ? string.Empty : GetExpressionKind(valueExpression),
                    ["valueExpressionHash"] = valueExpression is null ? string.Empty : FactFactory.Hash(valueExpression.ToString(), 32),
                    ["valueType"] = valueType?.ToDisplayString(SymbolFormat) ?? string.Empty
                },
                model.GetEnclosingSymbol(evidenceNode.SpanStart)?.ContainingAssembly,
                targetSymbol.ContainingAssembly));
    }

    private static string GetAssignmentSemantics(AssignmentExpressionSyntax assignment)
    {
        return assignment.Kind() switch
        {
            SyntaxKind.SimpleAssignmentExpression => "Overwrite",
            SyntaxKind.AddAssignmentExpression => "AdditiveUpdate",
            SyntaxKind.SubtractAssignmentExpression => "SubtractiveUpdate",
            SyntaxKind.MultiplyAssignmentExpression => "MultiplicativeUpdate",
            SyntaxKind.DivideAssignmentExpression => "DivisiveUpdate",
            SyntaxKind.ModuloAssignmentExpression => "ModuloUpdate",
            SyntaxKind.AndAssignmentExpression or SyntaxKind.OrAssignmentExpression or SyntaxKind.ExclusiveOrAssignmentExpression => "BitwiseUpdate",
            SyntaxKind.LeftShiftAssignmentExpression or SyntaxKind.RightShiftAssignmentExpression => "ShiftUpdate",
            SyntaxKind.CoalesceAssignmentExpression => "NullCoalescingUpdate",
            _ => "CompoundUpdate"
        };
    }

    private static void AddBranchFeasibilityFact(
        string? projectPath,
        string filePath,
        SyntaxNode evidenceNode,
        ExpressionSyntax condition,
        SemanticModel model,
        string branchKind,
        List<SemanticFactCandidate> facts)
    {
        if (!TryClassifyBranchFeasibility(condition, model, out var feasibilityKind, out var checkedSymbol, out var comparisonOperator, out var constantValue))
        {
            return;
        }

        var enclosingSymbol = model.GetEnclosingSymbol(evidenceNode.SpanStart);
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["evidenceKind"] = "BranchFeasibility",
            ["branchKind"] = branchKind,
            ["feasibilityKind"] = feasibilityKind,
            ["checkedSymbol"] = checkedSymbol ?? string.Empty,
            ["comparisonOperator"] = comparisonOperator ?? string.Empty,
            ["constantValue"] = constantValue ?? string.Empty,
            ["conditionExpressionKind"] = GetExpressionKind(condition),
            ["conditionExpressionHash"] = FactFactory.Hash(condition.ToString(), 32)
        };
        AddSymbolProperties(properties, "source", enclosingSymbol);

        facts.Add(CreateSemanticFact(
            FactTypes.BranchFeasibility,
            RuleIds.CSharpSemanticRuntimeEvidence,
            projectPath,
            filePath,
            evidenceNode,
            sourceSymbol: enclosingSymbol?.ToDisplayString(SymbolFormat),
            targetSymbol: checkedSymbol ?? branchKind,
            contractElement: branchKind,
            properties: properties));
    }

    private static bool TryClassifyBranchFeasibility(
        ExpressionSyntax condition,
        SemanticModel model,
        out string feasibilityKind,
        out string? checkedSymbol,
        out string? comparisonOperator,
        out string? constantValue)
    {
        feasibilityKind = string.Empty;
        checkedSymbol = null;
        comparisonOperator = null;
        constantValue = null;

        var constant = model.GetConstantValue(condition);
        if (constant.HasValue && constant.Value is bool boolValue)
        {
            feasibilityKind = boolValue ? "ConstantTrue" : "ConstantFalse";
            constantValue = boolValue.ToString();
            return true;
        }

        if (condition is BinaryExpressionSyntax binary
            && binary.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression
            && TryGetNullCheckSymbol(binary.Left, binary.Right, model, out checkedSymbol))
        {
            feasibilityKind = binary.IsKind(SyntaxKind.EqualsExpression) ? "NullCheckEquals" : "NullCheckNotEquals";
            comparisonOperator = binary.OperatorToken.ValueText;
            return true;
        }

        if (condition is IsPatternExpressionSyntax patternExpression
            && TryGetNullPatternKind(patternExpression.Pattern, out feasibilityKind))
        {
            checkedSymbol = model.GetSymbolInfo(patternExpression.Expression).Symbol?.ToDisplayString(SymbolFormat)
                ?? GetSafeExpressionName(patternExpression.Expression);
            comparisonOperator = "is";
            return true;
        }

        return false;
    }

    private static bool TryGetNullCheckSymbol(
        ExpressionSyntax left,
        ExpressionSyntax right,
        SemanticModel model,
        out string? checkedSymbol)
    {
        checkedSymbol = null;
        var checkedExpression = IsNullLiteral(left) ? right : IsNullLiteral(right) ? left : null;
        if (checkedExpression is null)
        {
            return false;
        }

        checkedSymbol = model.GetSymbolInfo(checkedExpression).Symbol?.ToDisplayString(SymbolFormat)
            ?? GetSafeExpressionName(checkedExpression);
        return true;
    }

    private static bool TryGetNullPatternKind(PatternSyntax pattern, out string feasibilityKind)
    {
        feasibilityKind = string.Empty;
        if (pattern is ConstantPatternSyntax { Expression: LiteralExpressionSyntax literal }
            && literal.IsKind(SyntaxKind.NullLiteralExpression))
        {
            feasibilityKind = "NullPattern";
            return true;
        }

        if (pattern is UnaryPatternSyntax { Pattern: ConstantPatternSyntax { Expression: LiteralExpressionSyntax unaryLiteral } }
            && unaryLiteral.IsKind(SyntaxKind.NullLiteralExpression))
        {
            feasibilityKind = "NotNullPattern";
            return true;
        }

        return false;
    }

    private static void AddDbContextFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var declaration in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol symbol || !DerivesFromDbContext(symbol))
            {
                continue;
            }

            facts.Add(CreateSemanticFact(
                FactTypes.DbContextDeclared,
                RuleIds.DatabaseEntityFramework,
                projectPath,
                filePath,
                declaration,
                targetSymbol: symbol.ToDisplayString(SymbolFormat),
                contractElement: symbol.Name,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["className"] = symbol.Name,
                    ["namespace"] = symbol.ContainingNamespace?.IsGlobalNamespace == false ? symbol.ContainingNamespace.ToDisplayString() : string.Empty
                }));
        }

        foreach (var propertyDeclaration in root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(propertyDeclaration) is not IPropertySymbol property || !IsDbSetType(property.Type))
            {
                continue;
            }

            var entityType = property.Type is INamedTypeSymbol { TypeArguments.Length: 1 } dbSetType
                ? dbSetType.TypeArguments[0]
                : null;
            var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["entityType"] = entityType?.ToDisplayString(SymbolFormat) ?? string.Empty,
                ["propertyName"] = property.Name,
                ["propertyType"] = property.Type.ToDisplayString(SymbolFormat)
            };
            if (entityType is not null)
            {
                AddSymbolProperties(properties, "entityType", entityType);
            }

            facts.Add(CreateSemanticFact(
                FactTypes.DbSetDeclared,
                RuleIds.DatabaseEntityFramework,
                projectPath,
                filePath,
                propertyDeclaration,
                sourceSymbol: property.ContainingType?.ToDisplayString(SymbolFormat),
                targetSymbol: property.ToDisplayString(SymbolFormat),
                contractElement: property.Name,
                properties: properties));
        }

        AddEntityFrameworkFluentMappingFacts(projectPath, filePath, root, model, facts);
    }

    private static void AddEntityFrameworkFluentMappingFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
            {
                if (TryGetPotentialEntityFrameworkMethodName(invocation, out var unresolvedMethod))
                {
                    facts.Add(CreateEntityFrameworkGap(
                        projectPath,
                        filePath,
                        invocation,
                        "SemanticBindingUnavailable",
                        unresolvedMethod));
                }
                continue;
            }

            if (!IsEntityFrameworkMethod(method))
            {
                continue;
            }

            if (method.Name == "ApplyConfigurationsFromAssembly")
            {
                facts.Add(CreateEntityFrameworkGap(
                    projectPath,
                    filePath,
                    invocation,
                    "AssemblyModelConfigurationUnavailable",
                    method.Name));
                continue;
            }

            if (method.Name is not ("ToTable" or "HasColumnName"))
            {
                continue;
            }

            if (!TryGetConstantStringArgument(invocation, model, method, "name", out var mappedName))
            {
                facts.Add(CreateEntityFrameworkGap(
                    projectPath,
                    filePath,
                    invocation,
                    "DynamicModelMappingName",
                    method.Name));
                continue;
            }

            var entityType = TryGetEntityFrameworkEntityType(invocation, model);
            if (entityType is null)
            {
                facts.Add(CreateEntityFrameworkGap(
                    projectPath,
                    filePath,
                    invocation,
                    "EntityTypeUnavailable",
                    method.Name));
                continue;
            }

            var mappingKind = method.Name == "ToTable"
                ? "DatabaseTableMapping"
                : "DatabaseColumnMapping";
            var properties = AddAssemblyProperties(
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["configurationKind"] = "fluent",
                    ["entityType"] = entityType.ToDisplayString(SymbolFormat),
                    ["mappingKind"] = mappingKind,
                    ["mappedName"] = mappedName,
                    ["methodSymbol"] = method.ToDisplayString(SymbolFormat)
                },
                model.GetEnclosingSymbol(invocation.SpanStart)?.ContainingAssembly,
                method.ContainingAssembly);
            AddSymbolProperties(properties, "entityType", entityType);

            string? memberName = null;
            ISymbol? mappedMember = null;
            if (method.Name == "ToTable")
            {
                if (TryGetConstantStringArgument(invocation, model, method, "schema", out var schemaName))
                {
                    properties["schemaName"] = schemaName;
                }
            }
            else if (!TryGetEntityFrameworkPropertyMember(invocation, model, out memberName, out mappedMember))
            {
                facts.Add(CreateEntityFrameworkGap(
                    projectPath,
                    filePath,
                    invocation,
                    "PropertyIdentityUnavailable",
                    method.Name));
                continue;
            }
            else
            {
                properties["memberName"] = memberName;
                if (mappedMember is not null)
                {
                    AddSymbolProperties(properties, "target", mappedMember);
                }
            }

            facts.Add(CreateSemanticFact(
                FactTypes.DatabaseColumnMapping,
                RuleIds.DatabaseEntityFramework,
                projectPath,
                filePath,
                invocation,
                sourceSymbol: GetEnclosingSymbol(model, invocation),
                targetSymbol: mappedMember?.ToDisplayString(SymbolFormat) ?? entityType.ToDisplayString(SymbolFormat),
                contractElement: mappedName,
                properties: properties));
        }
    }

    private static void AddIntegrationInvocationFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
            {
                if (TryGetPotentialDatabaseOperationMethodName(invocation, out var unresolvedMethod))
                {
                    facts.Add(CreateDatabaseOperationGap(
                        projectPath,
                        filePath,
                        invocation,
                        "SemanticBindingUnavailable",
                        "unknown",
                        unresolvedMethod,
                        "unknown-candidate"));
                }
                continue;
            }

            var methodName = method.Name;
            var containingType = method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty;
            AddDatabaseOperationCandidateFact(projectPath, filePath, invocation, model, method, facts);
            if (OutboundHttpApi.TryClassify(method, out var httpFamily, out var httpVerb))
            {
                var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["containingType"] = containingType,
                    ["methodName"] = methodName
                };
                OutboundHttpApi.AddCallProperties(properties, model.GetOperation(invocation) as IInvocationOperation, httpFamily, httpVerb);
                AddSymbolProperties(properties, "source", model.GetEnclosingSymbol(invocation.SpanStart));
                AddSymbolProperties(properties, "target", method);
                facts.Add(CreateSemanticFact(FactTypes.HttpCallDetected, RuleIds.HttpClientInvocation,
                    projectPath, filePath, invocation, sourceSymbol: GetEnclosingSymbol(model, invocation),
                    targetSymbol: method.ToDisplayString(SymbolFormat), contractElement: methodName, properties: properties));
            }

            if (IsHttpClientFactoryCreateClient(method) && TryGetLiteralArgument(invocation, 0, out var clientName))
            {
                facts.Add(CreateSemanticFact(
                    FactTypes.HttpClientCreated,
                    RuleIds.HttpClientInvocation,
                    projectPath,
                    filePath,
                    invocation,
                    sourceSymbol: GetEnclosingSymbol(model, invocation),
                    targetSymbol: clientName,
                    contractElement: clientName,
                    properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["clientName"] = clientName,
                        ["containingType"] = containingType,
                        ["methodName"] = methodName
                    }));
            }

            if (IsDbSaveCall(method))
            {
                facts.Add(CreateSemanticFact(
                    FactTypes.DbChangeSaved,
                    RuleIds.DatabaseEntityFramework,
                    projectPath,
                    filePath,
                    invocation,
                    sourceSymbol: GetEnclosingSymbol(model, invocation),
                    targetSymbol: method.ToDisplayString(SymbolFormat),
                    contractElement: methodName,
                    properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["containingType"] = containingType,
                        ["methodName"] = methodName
                    }));
            }

            if (IsDapperCall(method))
            {
                facts.Add(CreateSemanticFact(
                    FactTypes.DapperCallDetected,
                    RuleIds.DatabaseDapperInvocation,
                    projectPath,
                    filePath,
                    invocation,
                    sourceSymbol: GetEnclosingSymbol(model, invocation),
                    targetSymbol: method.ToDisplayString(SymbolFormat),
                    contractElement: methodName,
                    properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["containingType"] = containingType,
                        ["methodName"] = methodName
                    }));
            }
        }
    }

    private static void AddDatabaseOperationCandidateFact(
        string? projectPath,
        string filePath,
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IMethodSymbol method,
        List<SemanticFactCandidate> facts)
    {
        string frameworkFamily;
        string operationKind;
        ITypeSymbol? entityType = null;
        string? sql = null;
        var dynamicSqlInput = false;

        if (TryClassifyEntityFrameworkOperation(invocation, model, method, out operationKind, out entityType))
        {
            frameworkFamily = GetNamespaceName((method.ReducedFrom ?? method).ContainingType)
                .StartsWith("System.Data.Entity", StringComparison.Ordinal)
                ? "entity-framework"
                : "ef-core";
            if (method.Name.Contains("Sql", StringComparison.Ordinal))
            {
                _ = TryGetDatabaseOperationSql(invocation, model, method, out sql);
                dynamicSqlInput = sql is null && HasDynamicDatabaseOperationSql(invocation, model, method);
            }
        }
        else if (IsDapperCall(method))
        {
            frameworkFamily = "dapper";
            operationKind = method.Name.StartsWith("Query", StringComparison.Ordinal)
                ? "select-candidate"
                : "execute-candidate";
            _ = TryGetDatabaseOperationSql(invocation, model, method, out sql);
            dynamicSqlInput = sql is null && HasDynamicDatabaseOperationSql(invocation, model, method);
        }
        else if (TryClassifyCommandOperation(invocation, model, method, out operationKind, out sql))
        {
            frameworkFamily = GetNamespaceName(method.ContainingType).StartsWith("Npgsql", StringComparison.Ordinal)
                ? "npgsql"
                : "ado-net";
            dynamicSqlInput = sql is null && HasDynamicCommandConstructionSql(invocation, model);
        }
        else
        {
            return;
        }

        string? tableName = null;
        string? sqlOperationName = null;
        if (!string.IsNullOrWhiteSpace(sql))
        {
            var shape = SqlShapeExtractor.QueryShape(sql);
            sqlOperationName = shape.OperationName;
            tableName = SqlShapeExtractor.TryPrimaryTableIdentity(sql, out var boundedTableIdentity)
                ? boundedTableIdentity
                : shape.PrimaryTable;
            operationKind = OperationKindFromSql(sqlOperationName, operationKind);
        }

        var isBoundary = operationKind is "save-boundary"
            or "transaction-begin"
            or "transaction-commit"
            or "transaction-rollback";
        var targetIdentityStatus = !string.IsNullOrWhiteSpace(tableName)
            ? "table-static"
            : entityType is not null
                ? "entity-static"
                : isBoundary
                    ? "boundary-only"
                    : "unavailable";
        var properties = AddAssemblyProperties(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["coverageLabel"] = targetIdentityStatus == "unavailable" ? "reduced" : "bounded-static-call",
                ["frameworkFamily"] = frameworkFamily,
                ["limitations"] = "Static call-pattern candidate only; runtime execution, target database, generated SQL, affected rows, transaction outcome, and success are not proven.",
                ["methodName"] = method.Name,
                ["operationKind"] = operationKind,
                ["targetIdentityStatus"] = targetIdentityStatus
            },
            model.GetEnclosingSymbol(invocation.SpanStart)?.ContainingAssembly,
            method.ContainingAssembly);
        if (entityType is not null)
        {
            properties["entityType"] = entityType.ToDisplayString(SymbolFormat);
            AddSymbolProperties(properties, "entityType", entityType);
        }
        if (!string.IsNullOrWhiteSpace(tableName))
        {
            properties["tableName"] = tableName;
        }
        if (!string.IsNullOrWhiteSpace(sqlOperationName))
        {
            properties["sqlOperationName"] = sqlOperationName;
        }
        if (frameworkFamily == "ado-net") DatabaseOperationApi.AddProperties(properties, model.GetOperation(invocation) as Microsoft.CodeAnalysis.Operations.IInvocationOperation);
        AddSymbolProperties(properties, "source", model.GetEnclosingSymbol(invocation.SpanStart));
        AddSymbolProperties(properties, "target", method);

        facts.Add(CreateSemanticFact(
            FactTypes.DatabaseOperationCandidate,
            RuleIds.DatabaseOperationCallPattern,
            projectPath,
            filePath,
            invocation,
            sourceSymbol: GetEnclosingSymbol(model, invocation),
            targetSymbol: method.ToDisplayString(SymbolFormat),
            contractElement: operationKind,
            properties: properties));

        if (targetIdentityStatus == "unavailable")
        {
            facts.Add(CreateDatabaseOperationGap(
                projectPath,
                filePath,
                invocation,
                dynamicSqlInput
                    ? "DynamicDatabaseOperationSql"
                    : string.IsNullOrWhiteSpace(sql)
                        ? "DatabaseOperationTargetUnavailable"
                        : string.IsNullOrWhiteSpace(sqlOperationName)
                            ? "DatabaseOperationSqlShapeUnavailable"
                            : "DatabaseOperationTargetUnavailable",
                frameworkFamily,
                method.Name,
                operationKind));
        }
    }

    private static bool TryClassifyEntityFrameworkOperation(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IMethodSymbol method,
        out string operationKind,
        out ITypeSymbol? entityType)
    {
        operationKind = string.Empty;
        entityType = null;
        if (!EfOperationKinds.TryGetValue(method.Name, out var classifiedOperationKind)
            || !IsEntityFrameworkOperationMethod(method))
        {
            return false;
        }
        operationKind = classifiedOperationKind;

        if (operationKind is not ("save-boundary"
            or "transaction-begin"
            or "transaction-commit"
            or "transaction-rollback"))
        {
            entityType = TryGetDatabaseOperationEntityType(invocation, model, method);
        }
        return true;
    }

    private static bool IsEntityFrameworkOperationMethod(IMethodSymbol method)
    {
        for (IMethodSymbol? current = method.ReducedFrom ?? method;
             current is not null;
             current = current.OverriddenMethod)
        {
            var namespaceName = GetNamespaceName(current.ContainingType);
            var knownNamespace = namespaceName.Equals("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                || namespaceName.StartsWith("Microsoft.EntityFrameworkCore.", StringComparison.Ordinal)
                || namespaceName.Equals("System.Data.Entity", StringComparison.Ordinal)
                || namespaceName.StartsWith("System.Data.Entity.", StringComparison.Ordinal);
            if (knownNamespace && EfOperationContainerNames.Contains(current.ContainingType.Name))
                return true;
        }
        return false;
    }

    private static ITypeSymbol? TryGetDatabaseOperationEntityType(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IMethodSymbol method)
    {
        var receiver = GetInvocationReceiver(invocation.Expression);
        var receiverType = receiver is null ? null : model.GetTypeInfo(receiver).Type;
        if (receiverType is INamedTypeSymbol { TypeArguments.Length: 1 } receiverNamed
            && IsDbSetType(receiverNamed))
        {
            return receiverNamed.TypeArguments[0];
        }

        if (method.TypeArguments.Length == 1
            && method.TypeArguments[0].TypeKind != TypeKind.TypeParameter)
        {
            return method.TypeArguments[0];
        }

        for (var index = 0; index < invocation.ArgumentList.Arguments.Count; index++)
        {
            var argument = invocation.ArgumentList.Arguments[index];
            var boundParameter = (model.GetOperation(argument) as Microsoft.CodeAnalysis.Operations.IArgumentOperation)?.Parameter;
            var positionalParameter = argument.NameColon is null && index < method.Parameters.Length
                ? method.Parameters[index]
                : null;
            var parameter = boundParameter ?? positionalParameter;
            if (!IsEntityOperationParameter(parameter))
                continue;

            var argumentType = model.GetTypeInfo(argument.Expression).Type;
            if (argumentType is IArrayTypeSymbol array)
            {
                return array.ElementType;
            }
            if (argumentType is INamedTypeSymbol { TypeArguments.Length: 1 } generic
                && generic.Name is "IEnumerable" or "IAsyncEnumerable")
            {
                return generic.TypeArguments[0];
            }
            if (argumentType is not null
                && argumentType.SpecialType == SpecialType.None
                && argumentType.TypeKind is TypeKind.Class or TypeKind.Struct)
            {
                return argumentType;
            }
        }

        return null;
    }

    private static bool IsEntityOperationParameter(IParameterSymbol? parameter) =>
        parameter is not null
        && (parameter.Name.Equals("entity", StringComparison.OrdinalIgnoreCase)
            || parameter.Name.Equals("entities", StringComparison.OrdinalIgnoreCase));

    private static bool TryGetDatabaseOperationSql(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IMethodSymbol method,
        out string? sql)
    {
        foreach (var parameterName in new[] { "sql", "query", "commandText" })
        {
            if (TryGetConstantStringArgument(invocation, model, method, parameterName, out var value))
            {
                sql = value;
                return true;
            }
        }

        sql = null;
        return false;
    }

    private static bool HasDynamicDatabaseOperationSql(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IMethodSymbol method)
    {
        for (var index = 0; index < invocation.ArgumentList.Arguments.Count; index++)
        {
            var argument = invocation.ArgumentList.Arguments[index];
            var boundParameter = (model.GetOperation(argument) as Microsoft.CodeAnalysis.Operations.IArgumentOperation)?.Parameter;
            var positionalParameter = argument.NameColon is null && index < method.Parameters.Length
                ? method.Parameters[index]
                : null;
            var parameterName = argument.NameColon?.Name.Identifier.ValueText
                ?? boundParameter?.Name
                ?? positionalParameter?.Name;
            if (parameterName is not ("sql" or "query" or "commandText"))
                continue;
            var constant = model.GetConstantValue(argument.Expression);
            return !constant.HasValue || constant.Value is not string;
        }
        return false;
    }

    private static bool HasDynamicCommandConstructionSql(
        InvocationExpressionSyntax invocation,
        SemanticModel model)
    {
        var receiver = UnwrapExpression(GetInvocationReceiver(invocation.Expression));
        if (receiver is not ObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: > 0 } creation)
            return false;
        var constant = model.GetConstantValue(creation.ArgumentList.Arguments[0].Expression);
        return !constant.HasValue || constant.Value is not string;
    }

    private static bool TryClassifyCommandOperation(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IMethodSymbol method,
        out string operationKind,
        out string? sql)
    {
        sql = null;
        if (!DatabaseOperationApi.TryClassify(method, out operationKind, out _)) return false;

        var receiver = UnwrapExpression(GetInvocationReceiver(invocation.Expression));
        if (receiver is ObjectCreationExpressionSyntax creation
            && creation.ArgumentList is { Arguments.Count: > 0 })
        {
            var constant = model.GetConstantValue(creation.ArgumentList.Arguments[0].Expression);
            if (constant.HasValue && constant.Value is string value && !string.IsNullOrWhiteSpace(value))
            {
                sql = value;
            }
        }
        return true;
    }

    private static ExpressionSyntax? UnwrapExpression(ExpressionSyntax? expression)
    {
        while (expression is ParenthesizedExpressionSyntax parenthesized)
        {
            expression = parenthesized.Expression;
        }
        return expression;
    }

    private static string OperationKindFromSql(string? operationName, string fallback) =>
        operationName switch
        {
            "SELECT" => "select-candidate",
            "INSERT" => "insert-candidate",
            "UPDATE" => "update-candidate",
            "DELETE" => "delete-candidate",
            "MERGE" => "upsert-candidate",
            "CALL" or "EXEC" or "EXECUTE" => "stored-routine-call-candidate",
            _ => fallback
        };

    private static bool TryGetPotentialDatabaseOperationMethodName(
        InvocationExpressionSyntax invocation,
        out string methodName)
    {
        methodName = GetInvocationMemberName(invocation.Expression) ?? string.Empty;
        return EfOperationKinds.ContainsKey(methodName)
            || DapperMethods.Contains(methodName)
            || methodName is "SqlQueryRaw"
                or "ExecuteReader"
                or "ExecuteReaderAsync"
                or "ExecuteScalar"
                or "ExecuteScalarAsync"
                or "ExecuteNonQuery"
                or "ExecuteNonQueryAsync";
    }

    private static SemanticFactCandidate CreateDatabaseOperationGap(
        string? projectPath,
        string filePath,
        InvocationExpressionSyntax invocation,
        string classification,
        string frameworkFamily,
        string methodName,
        string operationKind) =>
        new(
            FactTypes.AnalysisGap,
            RuleIds.DatabaseOperationCallPattern,
            EvidenceTiers.Tier4Unknown,
            ToEvidenceSpan(filePath, invocation),
            ProjectPath: projectPath,
            ContractElement: operationKind,
            Properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["classification"] = classification,
                ["coverageLabel"] = "reduced",
                ["frameworkFamily"] = frameworkFamily,
                ["limitations"] = "Static operation target coverage is incomplete; runtime dispatch, SQL generation, database identity, execution, and effects are not proven.",
                ["methodName"] = methodName,
                ["operationKind"] = operationKind
            });

    private static void AddSqlCommandFacts(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> facts)
    {
        foreach (var creation in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
        {
            if (model.GetTypeInfo(creation).Type is not INamedTypeSymbol type || !IsSqlCommandType(type))
            {
                continue;
            }

            facts.Add(CreateSemanticFact(
                FactTypes.SqlCommandDetected,
                RuleIds.DatabaseSqlText,
                projectPath,
                filePath,
                creation,
                sourceSymbol: GetEnclosingSymbol(model, creation),
                targetSymbol: type.ToDisplayString(SymbolFormat),
                contractElement: type.Name,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["typeName"] = type.ToDisplayString(SymbolFormat)
                }));
        }
    }

    private static string? GetEnclosingSymbol(SemanticModel model, SyntaxNode node)
    {
        return model.GetEnclosingSymbol(node.SpanStart)?.ToDisplayString(SymbolFormat);
    }

    private static SortedDictionary<string, string> AddAssemblyProperties(
        SortedDictionary<string, string> properties,
        IAssemblySymbol? callerAssembly,
        IAssemblySymbol? calleeAssembly)
    {
        AddAssemblyProperties(properties, "caller", callerAssembly);
        AddAssemblyProperties(properties, "callee", calleeAssembly);
        return properties;
    }

    private static void AddAssemblyProperties(SortedDictionary<string, string> properties, string prefix, IAssemblySymbol? assembly)
    {
        properties[$"{prefix}AssemblyName"] = assembly?.Identity.Name ?? string.Empty;
        properties[$"{prefix}AssemblyVersion"] = assembly?.Identity.Version?.ToString() ?? string.Empty;
    }

    private static void AddOverrideRelationshipFact(
        string? projectPath,
        string filePath,
        SyntaxNode evidenceNode,
        SemanticModel model,
        List<SemanticFactCandidate> facts,
        ISymbol sourceMember,
        ISymbol? targetMember)
    {
        if (targetMember is null)
        {
            return;
        }

        facts.Add(CreateSymbolRelationshipFact(
            projectPath,
            filePath,
            evidenceNode,
            model,
            sourceMember,
            targetMember,
            "Overrides",
            "Override"));
    }

    private static void AddInterfaceMemberRelationshipFacts(
        string? projectPath,
        string filePath,
        SyntaxNode evidenceNode,
        SemanticModel model,
        List<SemanticFactCandidate> facts,
        ISymbol sourceMember)
    {
        var containingType = sourceMember.ContainingType;
        if (containingType is null)
        {
            return;
        }

        var seenTargets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var interfaceType in containingType.AllInterfaces)
        {
            foreach (var interfaceMember in interfaceType.GetMembers())
            {
                var implementation = containingType.FindImplementationForInterfaceMember(interfaceMember);
                if (!SymbolEqualityComparer.Default.Equals(implementation, sourceMember))
                {
                    continue;
                }

                var targetIdentity = CSharpSymbolIdentityProvider.TryCreate(interfaceMember);
                if (targetIdentity is null || !seenTargets.Add(targetIdentity.SymbolId))
                {
                    continue;
                }

                facts.Add(CreateSymbolRelationshipFact(
                    projectPath,
                    filePath,
                    evidenceNode,
                    model,
                    sourceMember,
                    interfaceMember,
                    "ImplementsInterfaceMember",
                    "InterfaceImplementation"));
            }
        }
    }

    private static SemanticFactCandidate CreateSymbolRelationshipFact(
        string? projectPath,
        string filePath,
        SyntaxNode evidenceNode,
        SemanticModel model,
        ISymbol sourceSymbol,
        ISymbol targetSymbol,
        string relationshipKind,
        string relationshipSource)
    {
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["relationshipKind"] = relationshipKind,
            ["relationshipSource"] = relationshipSource,
            ["sourceSymbol"] = sourceSymbol.ToDisplayString(SymbolFormat),
            ["sourceSymbolKind"] = sourceSymbol.Kind.ToString(),
            ["targetSymbol"] = targetSymbol.ToDisplayString(SymbolFormat),
            ["targetSymbolKind"] = targetSymbol.Kind.ToString()
        };
        AddSymbolProperties(properties, "source", sourceSymbol);
        AddSymbolProperties(properties, "target", targetSymbol);
        AddAssemblyProperties(properties, model.GetEnclosingSymbol(evidenceNode.SpanStart)?.ContainingAssembly ?? sourceSymbol.ContainingAssembly, targetSymbol.ContainingAssembly);

        WebFormsFrameworkEntry.AddWitness(properties, model, targetSymbol, relationshipKind);

        return CreateSemanticFact(
            FactTypes.SymbolRelationship,
            RuleIds.CSharpSemanticSymbolRelationship,
            projectPath,
            filePath,
            evidenceNode,
            sourceSymbol: sourceSymbol.ToDisplayString(SymbolFormat),
            targetSymbol: targetSymbol.ToDisplayString(SymbolFormat),
            contractElement: relationshipKind,
            properties: properties);
    }

    private static SortedDictionary<string, string> AddSymbolProperties(
        SortedDictionary<string, string> properties,
        string prefix,
        ISymbol? symbol)
    {
        var identity = CSharpSymbolIdentityProvider.TryCreate(symbol);
        if (identity is null)
        {
            return properties;
        }

        properties[$"{prefix}SymbolId"] = identity.SymbolId;
        properties[$"{prefix}SymbolLanguage"] = identity.Language;
        properties[$"{prefix}SymbolKind"] = identity.SymbolKind;
        properties[$"{prefix}SymbolDisplayName"] = identity.DisplayName;
        properties[$"{prefix}SymbolAssemblyName"] = identity.AssemblyName ?? string.Empty;
        properties[$"{prefix}SymbolAssemblyVersion"] = identity.AssemblyVersion ?? string.Empty;
        properties[$"{prefix}SymbolAssemblyPublicKeyToken"] = symbol?.ContainingAssembly is { } assembly
            ? Convert.ToHexStringLower(assembly.Identity.PublicKeyToken.ToArray()) : string.Empty;
        properties[$"{prefix}ContainingSymbolId"] = identity.ContainingSymbolId ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(identity.DeclarationSymbolId)
            && !string.Equals(identity.DeclarationSymbolId, identity.SymbolId, StringComparison.Ordinal))
        {
            properties[$"{prefix}DeclarationSymbolId"] = identity.DeclarationSymbolId;
        }
        return properties;
    }

    private static void AddArgumentAssemblyProperties(
        SortedDictionary<string, string> properties,
        ISymbol? argumentSymbol,
        ITypeSymbol? argumentType)
    {
        properties["argumentAssemblyName"] = argumentSymbol?.ContainingAssembly?.Identity.Name
            ?? argumentType?.ContainingAssembly?.Identity.Name
            ?? string.Empty;
        properties["argumentAssemblyVersion"] = argumentSymbol?.ContainingAssembly?.Identity.Version?.ToString()
            ?? argumentType?.ContainingAssembly?.Identity.Version?.ToString()
            ?? string.Empty;
    }

    private static IParameterSymbol? ResolveParameter(IMethodSymbol method, ArgumentSyntax argument, int ordinal)
    {
        if (argument.NameColon is not null)
        {
            var name = argument.NameColon.Name.Identifier.ValueText;
            return method.Parameters.FirstOrDefault(parameter => parameter.Name.Equals(name, StringComparison.Ordinal));
        }

        if (ordinal < method.Parameters.Length)
        {
            return method.Parameters[ordinal];
        }

        return method.Parameters.LastOrDefault(parameter => parameter.IsParams);
    }

    private static string GetExpressionKind(ExpressionSyntax expression)
    {
        return expression switch
        {
            LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.NullLiteralExpression) => "NullLiteral",
            LiteralExpressionSyntax => "Literal",
            IdentifierNameSyntax => "Identifier",
            MemberAccessExpressionSyntax => "MemberAccess",
            InvocationExpressionSyntax => "Invocation",
            ObjectCreationExpressionSyntax => "ObjectCreation",
            LambdaExpressionSyntax => "Lambda",
            AnonymousFunctionExpressionSyntax => "AnonymousFunction",
            _ => expression.Kind().ToString()
        };
    }

    private static string? GetSafeExpressionName(ExpressionSyntax expression)
    {
        return expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            ThisExpressionSyntax => "this",
            BaseExpressionSyntax => "base",
            MemberAccessExpressionSyntax memberAccess when GetSafeExpressionName(memberAccess.Expression) is { Length: > 0 } receiver
                && GetSimpleName(memberAccess.Name) is { Length: > 0 } memberName => $"{receiver}.{memberName}",
            InvocationExpressionSyntax invocation => GetInvocationMemberName(invocation.Expression),
            ConditionalAccessExpressionSyntax => "conditional-access",
            _ => null
        };
    }

    private static string? GetSimpleName(SimpleNameSyntax name)
    {
        return name switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            _ => null
        };
    }

    private static string? GetTypeOfExpressionDisplay(ExpressionSyntax expression, SemanticModel model)
    {
        return expression is TypeOfExpressionSyntax typeOfExpression
            ? model.GetTypeInfo(typeOfExpression.Type).Type?.ToDisplayString(SymbolFormat)
            : null;
    }

    private static string? GetAttributeStringArgument(AttributeSyntax attribute, string? name)
    {
        var arguments = attribute.ArgumentList?.Arguments;
        if (arguments is null)
        {
            return null;
        }

        foreach (var argument in arguments)
        {
            if (name is not null
                && (argument.NameEquals?.Name.Identifier.ValueText.Equals(name, StringComparison.Ordinal) != true))
            {
                continue;
            }

            if (name is null && argument.NameEquals is not null)
            {
                continue;
            }

            if (argument.Expression is LiteralExpressionSyntax literal
                && literal.IsKind(SyntaxKind.StringLiteralExpression)
                && literal.Token.Value is string literalValue)
            {
                return literalValue;
            }
        }

        return null;
    }

    private static string? GetAttributeConstantStringArgument(
        AttributeSyntax attribute,
        SemanticModel model,
        string? name)
    {
        var arguments = attribute.ArgumentList?.Arguments;
        if (arguments is null)
        {
            return null;
        }

        foreach (var argument in arguments)
        {
            if (name is not null
                && argument.NameEquals?.Name.Identifier.ValueText.Equals(name, StringComparison.Ordinal) != true)
            {
                continue;
            }

            if (name is null && argument.NameEquals is not null)
            {
                continue;
            }

            var constant = model.GetConstantValue(argument.Expression);
            if (constant.HasValue
                && constant.Value is string value
                && !string.IsNullOrWhiteSpace(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string? GetNameExpressionValue(ExpressionSyntax expression)
    {
        if (expression is LiteralExpressionSyntax literal
            && literal.IsKind(SyntaxKind.StringLiteralExpression)
            && literal.Token.Value is string literalValue)
        {
            return literalValue;
        }

        if (expression is InvocationExpressionSyntax invocation
            && invocation.Expression is IdentifierNameSyntax identifier
            && identifier.Identifier.ValueText == "nameof"
            && invocation.ArgumentList.Arguments.Count > 0)
        {
            return invocation.ArgumentList.Arguments[0].Expression switch
            {
                IdentifierNameSyntax name => name.Identifier.ValueText,
                MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
                _ => null
            };
        }

        return null;
    }

    private static string? GetInvocationMemberName(ExpressionSyntax expression)
    {
        return expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            MemberAccessExpressionSyntax { Name: IdentifierNameSyntax identifier } => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic.Identifier.ValueText,
            _ => null
        };
    }

    private static string GetInvocationTypeArguments(ExpressionSyntax expression)
    {
        var typeArguments = expression switch
        {
            GenericNameSyntax generic => generic.TypeArgumentList.Arguments.Select(argument => argument.ToString()),
            MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic.TypeArgumentList.Arguments.Select(argument => argument.ToString()),
            _ => []
        };
        return string.Join(",", typeArguments);
    }

    private static bool IsNullLiteral(ExpressionSyntax expression)
    {
        return expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.NullLiteralExpression);
    }

    private static ExpressionSyntax? GetInvocationReceiver(ExpressionSyntax expression)
    {
        return expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Expression,
            MemberBindingExpressionSyntax => null,
            _ => null
        };
    }

    private static bool IsDependencyResolutionMethod(
        IMethodSymbol method,
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        out string dependencyType)
    {
        dependencyType = GetGenericTypeArgument(method)
            ?? GetTypeOfArgument(invocation, model)
            ?? method.ReturnType.ToDisplayString(SymbolFormat);

        var containingType = method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty;
        return method.Name is "GetService" or "GetRequiredService" or "GetServices" or "GetRequiredKeyedService" or "GetKeyedService"
            || (method.Name is "Resolve" or "ResolveOptional" or "ResolveNamed" or "ResolveKeyed"
                && (containingType.Contains("Container", StringComparison.Ordinal)
                    || containingType.Contains("Autofac", StringComparison.Ordinal)
                    || containingType.Contains("Windsor", StringComparison.Ordinal)
                    || containingType.Contains("Ninject", StringComparison.Ordinal)
                    || containingType.Contains("Unity", StringComparison.Ordinal)
                    || containingType.Contains("StructureMap", StringComparison.Ordinal)
                    || containingType.Contains("IServiceProvider", StringComparison.Ordinal)));
    }

    private static bool IsDeserializerMethod(
        IMethodSymbol method,
        InvocationExpressionSyntax invocation,
        out string deserializedType)
    {
        deserializedType = GetGenericTypeArgument(method)
            ?? method.ReturnType.ToDisplayString(SymbolFormat);
        var containingType = method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty;
        var methodName = method.Name;
        return methodName is "Deserialize" or "DeserializeAsync" or "DeserializeObject" or "ReadFromJsonAsync" or "GetFromJsonAsync"
            || (methodName.Contains("Deserialize", StringComparison.Ordinal)
                && (containingType.Contains("Json", StringComparison.Ordinal)
                    || containingType.Contains("Xml", StringComparison.Ordinal)
                    || containingType.Contains("Serializer", StringComparison.Ordinal)));
    }

    private static bool IsReflectionMethod(IMethodSymbol method)
    {
        var containingType = method.ContainingType?.ToDisplayString(SymbolFormat) ?? string.Empty;
        return containingType.Contains("System.Reflection.", StringComparison.Ordinal)
            || containingType.EndsWith("System.Type", StringComparison.Ordinal)
            || containingType.EndsWith("System.Activator", StringComparison.Ordinal)
            || containingType.EndsWith("System.Delegate", StringComparison.Ordinal);
    }

    private static bool IsCollectionMutationMethod(IMethodSymbol method)
    {
        if (method.Name is not ("Add" or "AddRange" or "Insert" or "InsertRange" or "Remove" or "RemoveAt" or "RemoveRange"
            or "Clear" or "Enqueue" or "Dequeue" or "Push" or "Pop" or "TryAdd" or "TryRemove" or "TryTake"))
        {
            return false;
        }

        var type = method.ContainingType;
        if (type is null || type.SpecialType == SpecialType.System_String)
        {
            return false;
        }

        return type.AllInterfaces.Any(IsCollectionLikeType)
            || IsCollectionLikeType(type)
            || type.Name.Contains("Collection", StringComparison.Ordinal)
            || type.Name.Contains("Dictionary", StringComparison.Ordinal)
            || type.Name.Contains("Queue", StringComparison.Ordinal)
            || type.Name.Contains("Stack", StringComparison.Ordinal)
            || type.Name.Contains("Set", StringComparison.Ordinal)
            || type.Name.Contains("List", StringComparison.Ordinal);
    }

    private static bool IsTaskSchedulingMethod(IMethodSymbol method)
    {
        var containingType = method.ContainingType?.OriginalDefinition;
        if (containingType is null)
        {
            return false;
        }

        return (method.Name is "Run" or "Start" or "StartNew" or "ContinueWith"
                && (IsKnownType(containingType, "System.Threading.Tasks.Task")
                    || IsKnownType(containingType, "System.Threading.Tasks.Task<TResult>")
                    || IsKnownType(containingType, "System.Threading.Tasks.TaskFactory")
                    || IsKnownType(containingType, "System.Threading.Tasks.TaskFactory<TResult>")))
            || (method.Name is "QueueUserWorkItem" or "UnsafeQueueUserWorkItem"
                && IsKnownType(containingType, "System.Threading.ThreadPool"));
    }

    private static bool TryGetExpressionTreeDelegateType(INamedTypeSymbol convertedType, out INamedTypeSymbol delegateType)
    {
        delegateType = null!;
        if (!convertedType.Name.Equals("Expression", StringComparison.Ordinal)
            || !GetNamespaceName(convertedType).Equals("System.Linq.Expressions", StringComparison.Ordinal)
            || convertedType.TypeArguments.Length != 1
            || convertedType.TypeArguments[0] is not INamedTypeSymbol { TypeKind: TypeKind.Delegate } typeArgument)
        {
            return false;
        }

        delegateType = typeArgument;
        return true;
    }

    private static bool IsCollectionLikeType(INamedTypeSymbol type)
    {
        var metadataName = type.ConstructedFrom.ToDisplayString(SymbolFormat);
        return metadataName.StartsWith("global::System.Collections.", StringComparison.Ordinal)
            || metadataName.StartsWith("System.Collections.", StringComparison.Ordinal)
            || metadataName.Contains("ICollection", StringComparison.Ordinal)
            || metadataName.Contains("IList", StringComparison.Ordinal)
            || metadataName.Contains("IDictionary", StringComparison.Ordinal)
            || metadataName.Contains("ISet", StringComparison.Ordinal)
            || metadataName.Contains("IProducerConsumerCollection", StringComparison.Ordinal);
    }

    private static string? GetGenericTypeArgument(IMethodSymbol method)
    {
        return method.TypeArguments.Length == 0
            ? null
            : method.TypeArguments[0].ToDisplayString(SymbolFormat);
    }

    private static string? GetTypeOfArgument(InvocationExpressionSyntax invocation, SemanticModel model)
    {
        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            if (argument.Expression is TypeOfExpressionSyntax typeOfExpression)
            {
                return model.GetTypeInfo(typeOfExpression.Type).Type?.ToDisplayString(SymbolFormat);
            }
        }

        return null;
    }

    private static (string? FilePath, int? StartLine, int? EndLine) GetSourceLocation(string repoPath, ISymbol? symbol)
    {
        var location = symbol?.Locations.FirstOrDefault(location => location.IsInSource);
        if (location is null)
        {
            return (null, null, null);
        }

        var span = location.GetLineSpan();
        return (
            ToRelativePath(repoPath, span.Path),
            span.StartLinePosition.Line + 1,
            Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1));
    }

    private static string? GetAssignedVariableName(ObjectCreationExpressionSyntax creation)
    {
        if (creation.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax variable })
        {
            return variable.Identifier.ValueText;
        }

        if (creation.Parent is AssignmentExpressionSyntax assignment)
        {
            return GetSafeExpressionName(assignment.Left);
        }

        return null;
    }

    private static bool IsHttpClientFactoryCreateClient(IMethodSymbol method)
    {
        return method.Name == "CreateClient"
            && method.ContainingType is not null
            && method.ContainingType.Name == "IHttpClientFactory"
            && (GetNamespaceName(method.ContainingType).Equals("System.Net.Http", StringComparison.Ordinal)
                || GetNamespaceName(method.ContainingType).Equals("Microsoft.Extensions.Http", StringComparison.Ordinal));
    }

    private static bool IsDbSaveCall(IMethodSymbol method)
    {
        return DbSaveMethods.Contains(method.Name)
            && method.ContainingType is not null
            && DerivesFromDbContext(method.ContainingType);
    }

    private static bool IsEntityFrameworkMethod(IMethodSymbol method)
    {
        var definition = method.ReducedFrom ?? method;
        var namespaceName = GetNamespaceName(definition.ContainingType);
        return namespaceName.Equals("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
            || namespaceName.StartsWith("Microsoft.EntityFrameworkCore.", StringComparison.Ordinal);
    }

    private static bool TryGetConstantStringArgument(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        IMethodSymbol method,
        string parameterName,
        out string value)
    {
        value = string.Empty;
        ArgumentSyntax? selected = null;
        for (var index = 0; index < invocation.ArgumentList.Arguments.Count; index++)
        {
            var argument = invocation.ArgumentList.Arguments[index];
            var boundParameter = (model.GetOperation(argument) as Microsoft.CodeAnalysis.Operations.IArgumentOperation)?.Parameter;
            var positionalParameter = argument.NameColon is null && index < method.Parameters.Length
                ? method.Parameters[index]
                : null;
            if (argument.NameColon?.Name.Identifier.ValueText.Equals(parameterName, StringComparison.Ordinal) == true
                || boundParameter?.Name.Equals(parameterName, StringComparison.Ordinal) == true
                || positionalParameter?.Name.Equals(parameterName, StringComparison.Ordinal) == true)
            {
                selected = argument;
                break;
            }
        }

        if (selected is null)
        {
            return false;
        }

        var constant = model.GetConstantValue(selected.Expression);
        if (!constant.HasValue || constant.Value is not string text || string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        value = text;
        return true;
    }

    private static ITypeSymbol? TryGetEntityFrameworkEntityType(
        InvocationExpressionSyntax invocation,
        SemanticModel model)
    {
        ExpressionSyntax? cursor = GetInvocationReceiver(invocation.Expression);
        while (cursor is not null)
        {
            var builderEntityType = TryGetEntityTypeFromBuilder(model.GetTypeInfo(cursor).Type);
            if (builderEntityType is not null)
            {
                return builderEntityType;
            }

            if (cursor is not InvocationExpressionSyntax receiverInvocation)
            {
                break;
            }

            if (model.GetSymbolInfo(receiverInvocation).Symbol is IMethodSymbol receiverMethod
                && IsEntityFrameworkMethod(receiverMethod)
                && receiverMethod.Name == "Entity"
                && receiverMethod.TypeArguments.Length == 1)
            {
                return receiverMethod.TypeArguments[0];
            }

            cursor = GetInvocationReceiver(receiverInvocation.Expression);
        }

        return null;
    }

    private static ITypeSymbol? TryGetEntityTypeFromBuilder(ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol { TypeArguments.Length: 1 } namedType
            && namedType.OriginalDefinition.Name == "EntityTypeBuilder"
            && namedType.OriginalDefinition.Arity == 1
            && GetNamespaceName(namedType.OriginalDefinition)
                .Equals("Microsoft.EntityFrameworkCore.Metadata.Builders", StringComparison.Ordinal))
        {
            return namedType.TypeArguments[0];
        }

        return null;
    }

    private static bool TryGetPotentialEntityFrameworkMethodName(
        InvocationExpressionSyntax invocation,
        out string methodName)
    {
        methodName = GetInvocationMemberName(invocation.Expression) ?? string.Empty;
        if (methodName == "ApplyConfigurationsFromAssembly")
        {
            return true;
        }

        if (methodName is not ("ToTable" or "HasColumnName"))
        {
            return false;
        }

        var requiredReceiver = methodName == "ToTable" ? "Entity" : "Property";
        ExpressionSyntax? cursor = GetInvocationReceiver(invocation.Expression);
        while (cursor is InvocationExpressionSyntax receiverInvocation)
        {
            if (GetInvocationMemberName(receiverInvocation.Expression) == requiredReceiver)
            {
                return true;
            }
            cursor = GetInvocationReceiver(receiverInvocation.Expression);
        }

        return false;
    }

    private static bool TryGetEntityFrameworkPropertyMember(
        InvocationExpressionSyntax invocation,
        SemanticModel model,
        out string memberName,
        out ISymbol? member)
    {
        memberName = string.Empty;
        member = null;
        ExpressionSyntax? cursor = GetInvocationReceiver(invocation.Expression);
        while (cursor is InvocationExpressionSyntax receiverInvocation)
        {
            if (model.GetSymbolInfo(receiverInvocation).Symbol is IMethodSymbol receiverMethod
                && IsEntityFrameworkMethod(receiverMethod)
                && receiverMethod.Name == "Property"
                && receiverInvocation.ArgumentList.Arguments.Count > 0)
            {
                var expression = receiverInvocation.ArgumentList.Arguments[0].Expression switch
                {
                    SimpleLambdaExpressionSyntax simple => simple.ExpressionBody,
                    ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ExpressionBody,
                    _ => null
                };
                if (expression is null)
                {
                    return false;
                }

                member = model.GetSymbolInfo(expression).Symbol;
                memberName = member?.Name
                    ?? (expression as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText
                    ?? (expression as IdentifierNameSyntax)?.Identifier.ValueText
                    ?? string.Empty;
                return !string.IsNullOrWhiteSpace(memberName);
            }

            cursor = GetInvocationReceiver(receiverInvocation.Expression);
        }

        return false;
    }

    private static SemanticFactCandidate CreateEntityFrameworkGap(
        string? projectPath,
        string filePath,
        InvocationExpressionSyntax invocation,
        string classification,
        string configurationMethod)
    {
        return new SemanticFactCandidate(
            FactTypes.AnalysisGap,
            RuleIds.DatabaseEntityFramework,
            EvidenceTiers.Tier4Unknown,
            ToEvidenceSpan(filePath, invocation),
            ProjectPath: projectPath,
            ContractElement: configurationMethod,
            Properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["classification"] = classification,
                ["configurationMethod"] = configurationMethod,
                ["coverageLabel"] = "source-unavailable",
                ["expressionHash"] = FactFactory.Hash(invocation.ToString(), 32),
                ["limitations"] = "The static extractor did not evaluate dynamic, helper-driven, reflection-driven, or assembly-scanned EF model configuration."
            },
            SourceStart: invocation.SpanStart,
            SourceLength: invocation.Span.Length);
    }

    private static bool IsDapperCall(IMethodSymbol method)
    {
        return DapperMethods.Contains(method.Name)
            && method.ContainingType is not null
            && (IsKnownType(method.ContainingType, "Dapper.SqlMapper")
                || GetNamespaceName(method.ContainingType).Equals("Dapper", StringComparison.Ordinal));
    }

    private static bool DerivesFromDbContext(INamedTypeSymbol symbol)
    {
        for (INamedTypeSymbol? current = symbol; current is not null; current = current.BaseType)
        {
            if (IsKnownType(current, "Microsoft.EntityFrameworkCore.DbContext")
                || IsKnownType(current, "System.Data.Entity.DbContext"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDbSetType(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { Arity: 1 } namedType)
        {
            return false;
        }

        var namespaceName = GetNamespaceName(namedType.OriginalDefinition);
        return namedType.Name == "DbSet"
                   && (namespaceName.Equals("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                       || namespaceName.Equals("System.Data.Entity", StringComparison.Ordinal))
            || namedType.Name == "IDbSet"
                   && namespaceName.Equals("System.Data.Entity", StringComparison.Ordinal);
    }

    private static bool IsSqlCommandType(INamedTypeSymbol type)
    {
        return IsKnownType(type, "System.Data.SqlClient.SqlCommand")
            || IsKnownType(type, "Microsoft.Data.SqlClient.SqlCommand");
    }

    private static bool IsKnownType(INamedTypeSymbol symbol, string metadataName)
    {
        var displayName = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (displayName.StartsWith("global::", StringComparison.Ordinal))
        {
            displayName = displayName["global::".Length..];
        }

        return displayName.Equals(metadataName, StringComparison.Ordinal);
    }

    private static string GetNamespaceName(INamedTypeSymbol symbol)
    {
        return symbol.ContainingNamespace?.IsGlobalNamespace == false
            ? symbol.ContainingNamespace.ToDisplayString()
            : string.Empty;
    }

    private static bool TryGetLiteralArgument(InvocationExpressionSyntax invocation, int index, out string value)
    {
        value = string.Empty;
        var arguments = invocation.ArgumentList.Arguments;
        if (arguments.Count <= index)
        {
            return false;
        }

        if (arguments[index].Expression is LiteralExpressionSyntax literal
            && literal.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.StringLiteralExpression)
            && literal.Token.Value is string literalValue)
        {
            value = literalValue;
            return true;
        }

        return false;
    }

    private static void AddCompilationDiagnostics(
        string repoPath,
        string? projectPath,
        Compilation compilation,
        List<SemanticFactCandidate> gaps)
    {
        foreach (var diagnostic in compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .OrderBy(diagnostic => ToDiagnosticPath(repoPath, diagnostic), StringComparer.Ordinal)
            .ThenBy(diagnostic => diagnostic.Location.GetLineSpan().StartLinePosition.Line)
            .ThenBy(diagnostic => diagnostic.Id, StringComparer.Ordinal))
        {
            var lineSpan = diagnostic.Location.GetLineSpan();
            var filePath = diagnostic.Location.IsInSource
                ? ToRelativePath(repoPath, lineSpan.Path)
                : projectPath ?? ".";
            gaps.Add(CreateGap(
                filePath,
                $"Compilation diagnostic {diagnostic.Id}: {diagnostic.GetMessage()}",
                "CompilationDiagnostic",
                projectPath,
                lineSpan.StartLinePosition.Line + 1,
                Math.Max(lineSpan.StartLinePosition.Line + 1, lineSpan.EndLinePosition.Line + 1),
                diagnostic.Id));
        }
    }

    private static SemanticFactCandidate CreateSemanticFact(
        string factType,
        string ruleId,
        string? projectPath,
        string filePath,
        SyntaxNode node,
        string? sourceSymbol = null,
        string? targetSymbol = null,
        string? contractElement = null,
        IReadOnlyDictionary<string, string>? properties = null)
    {
        properties = DotNetOccurrence.AttachCSharp(factType, filePath, node, properties);
        return new SemanticFactCandidate(
            factType,
            ruleId,
            EvidenceTiers.Tier1Semantic,
            ToEvidenceSpan(filePath, node),
            projectPath,
            sourceSymbol,
            targetSymbol,
            contractElement,
            properties,
            node.SpanStart,
            node.Span.Length);
    }

    internal static void RemoveProtectedSemanticFacts(
        List<SemanticFactCandidate> facts,
        int startIndex,
        string filePath,
        IReadOnlyList<ProtectedSourceSpan> protectedSourceSpans)
    {
        var spans = protectedSourceSpans
            .Where(span => span.FilePath.Equals(filePath, StringComparison.Ordinal))
            .ToArray();
        if (spans.Length == 0)
        {
            return;
        }

        for (var index = facts.Count - 1; index >= startIndex; index--)
        {
            var fact = facts[index];
            if (fact.SourceStart is not int factStart || fact.SourceLength is not int factLength)
            {
                continue;
            }
            var factEnd = factStart + factLength;
            if (spans.Any(span => factStart < span.Start + span.Length && span.Start < factEnd))
            {
                facts.RemoveAt(index);
            }
        }
    }

    private static SemanticFactCandidate CreateGap(
        string filePath,
        string message,
        string gapKind,
        string? projectPath = null,
        int startLine = 1,
        int endLine = 1,
        string? diagnosticId = null)
    {
        var sanitized = BuildEnvironmentDiagnosticExtractor.SanitizeWorkspaceGap(gapKind, message, diagnosticId);
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverageEffect"] = sanitized.CoverageEffect,
            ["diagnosticCode"] = sanitized.DiagnosticCode,
            ["diagnosticKind"] = sanitized.DiagnosticKind,
            ["gapKind"] = gapKind,
            ["guidanceCode"] = sanitized.GuidanceCode,
            ["message"] = sanitized.Message,
            ["messageHash"] = FactFactory.Hash(sanitized.Message, 32),
            ["sanitization"] = sanitized.Sanitization
        };
        if (!string.IsNullOrWhiteSpace(sanitized.DiagnosticId))
        {
            properties["diagnosticId"] = sanitized.DiagnosticId;
        }

        var diagnosticTokens = ExtractSafeDiagnosticTokens(gapKind, message);
        if (diagnosticTokens.Length > 0)
        {
            properties["diagnosticTokens"] = string.Join(";", diagnosticTokens);
            properties["diagnosticTokenCount"] = diagnosticTokens.Length.ToString();
        }

        return new SemanticFactCandidate(
            FactTypes.AnalysisGap,
            RuleIds.CSharpSemanticWorkspace,
            EvidenceTiers.Tier4Unknown,
            new EvidenceSpan(
                FileInventory.NormalizeRelativePath(filePath),
                Math.Max(1, startLine),
                Math.Max(Math.Max(1, startLine), endLine),
                null,
                "CSharpSemanticExtractor",
                ScannerVersions.CSharpSemanticExtractor),
            ProjectPath: projectPath,
            Properties: properties);
    }

    private static string[] ExtractSafeDiagnosticTokens(string gapKind, string message)
    {
        if (gapKind != "CompilationDiagnostic" || string.IsNullOrWhiteSpace(message))
        {
            return [];
        }

        return SafeCompilerTokenRegex.Matches(message)
            .Select(match => match.Groups[1].Value)
            .Where(IsSafeDiagnosticToken)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .Take(10)
            .ToArray();
    }

    private static bool IsSafeDiagnosticToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 128)
        {
            return false;
        }

        if (!char.IsLetter(value[0]) && value[0] != '_')
        {
            return false;
        }

        return value.All(character => char.IsLetterOrDigit(character) || character == '_');
    }

    private static EvidenceSpan ToEvidenceSpan(string filePath, SyntaxNode node)
    {
        var span = node.SyntaxTree.GetLineSpan(node.Span);
        return new EvidenceSpan(
            FileInventory.NormalizeRelativePath(filePath),
            span.StartLinePosition.Line + 1,
            Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1),
            null,
            "CSharpSemanticExtractor",
            ScannerVersions.CSharpSemanticExtractor);
    }

    private static string ToDiagnosticPath(string repoPath, Diagnostic diagnostic)
    {
        return diagnostic.Location.IsInSource
            ? ToRelativePath(repoPath, diagnostic.Location.GetLineSpan().Path)
            : ".";
    }

    internal static string ToRelativePath(string repoPath, string? path) =>
        ToRelativePathProjection(repoPath, path).Path;

    internal static RelativePathProjection ToRelativePathProjection(string repoPath, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new(".", false);
        }
        if (!OperatingSystem.IsWindows() && WindowsRootedPathRegex.IsMatch(path))
        {
            return new(CreateSyntheticExternalSourcePath(path), true);
        }

        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoPath));
            var fullPath = Path.GetFullPath(path, root);
            var comparison = UsesCaseInsensitiveFileSystem(root)
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            var containmentPrefix = root.EndsWith(Path.DirectorySeparatorChar)
                || root.EndsWith(Path.AltDirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            if (!fullPath.Equals(root, comparison)
                && !fullPath.StartsWith(containmentPrefix, comparison))
            {
                return new(CreateSyntheticExternalSourcePath(path), true);
            }

            var relativePath = FileInventory.NormalizeRelativePath(Path.GetRelativePath(root, fullPath));
            if (!Path.IsPathRooted(relativePath)
                && !relativePath.StartsWith("//", StringComparison.Ordinal)
                && relativePath is not ".."
                && !relativePath.StartsWith("../", StringComparison.Ordinal))
            {
                return new(relativePath is "" ? "." : relativePath, false);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            // Project the unusable path to the same safe boundary as any other
            // Roslyn source identity outside the repository.
        }

        return new(CreateSyntheticExternalSourcePath(path), true);
    }

    internal readonly record struct RelativePathProjection(string Path, bool IsExternal);

    private static string CreateSyntheticExternalSourcePath(string path)
    {
        var normalized = path.Replace('\\', '/').TrimEnd('/');
        var (kind, stableDescriptor) = GetExternalSourceDescriptor(normalized);
        var extension = Path.GetExtension(normalized);
        var safeExtension = extension.Length is > 0 and <= 10
            && extension.Skip(1).All(character => char.IsLetterOrDigit(character))
            ? extension.ToLowerInvariant()
            : string.Empty;
        return $"{SyntheticExternalSourcePrefix}{kind}-{FactFactory.Hash(stableDescriptor, 20)}{safeExtension}";
    }

    private static (string Kind, string Descriptor) GetExternalSourceDescriptor(string normalizedPath)
    {
        foreach (var (marker, kind) in new[]
        {
            ("/.nuget/packages/", "package"),
            ("/packages/", "package"),
            ("/sdk/", "sdk"),
            ("/packs/", "sdk")
        })
        {
            var markerIndex = normalizedPath.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (markerIndex >= 0)
            {
                return (kind, normalizedPath[(markerIndex + marker.Length)..].ToLowerInvariant());
            }
        }

        var fileName = normalizedPath[(normalizedPath.LastIndexOf('/') + 1)..];
        return ("source", string.IsNullOrWhiteSpace(fileName) ? "unknown" : fileName.ToLowerInvariant());
    }

    internal static StringComparer CreateSourcePathComparer(string repoPath) =>
        UsesCaseInsensitiveFileSystem(Path.GetFullPath(repoPath))
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    private static bool UsesCaseInsensitiveFileSystem(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return CaseInsensitiveFileSystemCache.GetOrAdd(fullPath, static candidate =>
        {
            for (var index = candidate.Length - 1; index >= 0; index--)
            {
                if (!char.IsLetter(candidate[index]))
                {
                    continue;
                }

                var toggled = candidate.ToCharArray();
                toggled[index] = char.IsUpper(toggled[index])
                    ? char.ToLowerInvariant(toggled[index])
                    : char.ToUpperInvariant(toggled[index]);
                return Directory.Exists(new string(toggled));
            }

            return false;
        });
    }

    private static bool IsCompilerGeneratedDocument(Document document, CancellationToken cancellationToken)
    {
        if (!IsGeneratedSource(document.FilePath))
        {
            return false;
        }

        try
        {
            var text = BlockOnWorkspaceWait(document.GetTextAsync(cancellationToken), cancellationToken);
            var prefixLength = Math.Min(text.Length, 512);
            var prefix = text.ToString(new Microsoft.CodeAnalysis.Text.TextSpan(0, prefixLength));
            return prefix.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase)
                || prefix.Contains("<autogenerated", StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsWorkspaceException(ex))
        {
            // Preserve the prior fail-closed posture for generated-named files
            // whose source text cannot be inspected safely.
            return true;
        }
    }

    internal static bool IsGeneratedSource(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return false;
        }

        var fileName = Path.GetFileName(fullPath);
        return fileName.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".AssemblyAttributes.cs", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Blocks on a MSBuildWorkspace/Roslyn wait while honoring cancellation.
    /// Cancellation unblocks the caller promptly; the underlying Roslyn work may
    /// continue in the background because these APIs cannot be aborted.
    /// </summary>
    private static T BlockOnWorkspaceWait<T>(Task<T> task, CancellationToken cancellationToken) =>
        task.WaitAsync(cancellationToken).GetAwaiter().GetResult();

    private static bool IsWorkspaceException(Exception ex)
    {
        return ex is not SourceSnapshotException
            and not OperationCanceledException
            and not OutOfMemoryException
            and not StackOverflowException;
    }
}
