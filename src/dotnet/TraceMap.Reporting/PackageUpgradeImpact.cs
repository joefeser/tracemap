using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceMap.Core;

namespace TraceMap.Reporting;

public sealed record PackageImpactOptions(
    string IndexPath,
    string PackageDeltaPath,
    string OutputPath,
    string Format = "markdown",
    string? Source = null,
    string? Package = null,
    string? Ecosystem = null,
    int MaxFindings = 100,
    int MaxGaps = 1000,
    bool ExitCode = false);

public sealed record PackageImpactResult(
    PackageImpactDocument Report,
    string? MarkdownPath,
    string? JsonPath)
{
    public bool HasFindings => Report.Findings.Count > 0;
}

public sealed record PackageImpactDocument(
    string Version,
    string ReportCoverage,
    PackageImpactDelta Delta,
    PackageImpactSummary Summary,
    IReadOnlyList<PackageImpactSource> Sources,
    IReadOnlyList<PackageImpactFinding> Findings,
    IReadOnlyList<PackageImpactGap> Gaps,
    IReadOnlyList<string> Limitations);

public sealed record PackageImpactDelta(
    string SchemaVersion,
    string? SourceRepoHash,
    string? SourceCommitSha,
    IReadOnlyList<PackageImpactChange> Changes);

public sealed record PackageImpactSource(
    string SourceIndexId,
    string Label,
    string IndexPathHash,
    string ScanId,
    string RepoName,
    string? RemoteUrlHash,
    string? Branch,
    string CommitSha,
    string ScannerVersion,
    string? Language,
    string? ScanRootRelativePath,
    string? ScanRootPathHash,
    string? GitRootHash,
    string AnalysisLevel,
    string BuildStatus);

public sealed record PackageImpactSummary(
    string IndexKind,
    int SourceCount,
    int DeltaChangeCount,
    int SelectedChangeCount,
    int PackageEvidenceCount,
    int FindingCount,
    int GapCount,
    bool FindingCapReached,
    bool GapCapReached);

public sealed record PackageImpactChange(
    string Id,
    string PackageName,
    string? Ecosystem,
    string ChangeType,
    string? OldVersion,
    string? OldVersionHash,
    string? NewVersion,
    string? NewVersionHash,
    string? SourceRepoHash = null,
    string? SourceCommitSha = null);

public sealed record PackageImpactFinding(
    string FindingId,
    string Classification,
    string ChangeId,
    string PackageName,
    string? Ecosystem,
    string ChangeType,
    string RuleId,
    string EvidenceRuleId,
    string EvidenceTier,
    string SourceLabel,
    string SourceIndexId,
    string ScanId,
    string CommitSha,
    string FactId,
    string OriginalFactId,
    string FactType,
    string FilePath,
    int StartLine,
    int EndLine,
    string? RequestedOldVersion,
    string? RequestedOldVersionHash,
    string? RequestedNewVersion,
    string? RequestedNewVersionHash,
    string? ObservedVersion,
    string? ObservedVersionHash,
    string? VersionHash,
    string? RedactionReason,
    IReadOnlyList<KeyValuePair<string, string>> Metadata);

public sealed record PackageImpactGap(
    string GapId,
    string Classification,
    string Message,
    string RuleId,
    string EvidenceTier,
    string? ChangeId = null,
    string? PackageName = null,
    string? Ecosystem = null,
    string? SourceLabel = null,
    string? ScanId = null,
    string? CommitSha = null,
    IReadOnlyList<KeyValuePair<string, string>>? Metadata = null)
{
    public IReadOnlyList<string> SupportingFactIds { get; init; } = [];
    public int SupportingFactIdsOmittedCount { get; init; }
}

public static class PackageUpgradeImpactReporter
{
    private const string Version = "1.2";
    private const string DeltaVersion = "package-delta.v1";
    private const string RuleId = "package.upgrade.impact.v1";
    private const int MarkdownRowLimit = 200;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly IReadOnlyList<string> Limitations =
    [
        "Package upgrade findings are static package declaration evidence only. They do not prove package restore, installed versions, transitive dependency resolution, runtime loading, deployment, or API compatibility.",
        "Version values are descriptive and safely rendered or hashed. TraceMap does not interpret semantic versioning or compatibility.",
        "Missing package evidence under reduced coverage is an analysis gap, not proof that a package is absent.",
        PackageDeltaIdentity.Limitation,
        "Package-name matching can miss aliases, relocated packages, shaded dependencies, generated manifests, imported build files, and dynamically declared dependencies.",
        "No vulnerability database, registry, changelog, license, LLM, embedding, vector, or prompt-based analysis is used."
    ];

    public static async Task<PackageImpactResult> WriteAsync(PackageImpactOptions options, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(options.IndexPath))
        {
            throw new ArgumentException("package-impact requires --index <path>.", nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.PackageDeltaPath))
        {
            throw new ArgumentException("package-impact requires --package-delta <path>.", nameof(options));
        }

        if (string.IsNullOrWhiteSpace(options.OutputPath))
        {
            throw new ArgumentException("package-impact requires --out <path>.", nameof(options));
        }

        var format = CombinedReportHelpers.NormalizeFormat(options.Format, "package-impact");
        var delta = await ReadDeltaAsync(options.PackageDeltaPath, cancellationToken);
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = options.IndexPath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var read = await ReadIndexAsync(connection, cancellationToken);
        var selectedSources = ApplySourceFilter(read.Sources, options.Source);
        var selectedSourceIds = selectedSources.Select(source => source.SourceIndexId).ToHashSet(StringComparer.Ordinal);
        var unqualified = read.Facts.Where(IsUnqualifiedProjectReference).Select(f => f.SourceIndexId).ToHashSet(StringComparer.Ordinal);
        var packages = read.Facts.Where(fact => fact.FactType == FactTypes.PackageReferenced
                && !IsUnqualifiedProjectReference(fact)
                && !PackageDecisionCorrelationReporter.IsBuildOutputPackage(fact)
                && !PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(fact)
                && selectedSourceIds.Contains(fact.SourceIndexId))
            .ToDictionary(fact => fact.CombinedFactId, StringComparer.Ordinal);
        var surfaces = CombinedDependencyReporter.BuildSurfaces(packages.Values.ToArray())
            .Where(surface => surface.SurfaceKind == "package-config")
            .Select(surface => surface with { Ecosystem = PackageDeltaIdentity.Ecosystem(packages[surface.CombinedFactId].Properties) })
            .OrderBy(surface => surface.SourceLabel, StringComparer.Ordinal)
            .ThenBy(surface => surface.PackageName ?? surface.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(surface => surface.FilePath, StringComparer.Ordinal)
            .ThenBy(surface => surface.StartLine)
            .ToArray();

        var selectedChanges = delta.Changes
            .Where(change => string.IsNullOrWhiteSpace(options.Package)
                || (!PackageDeltaIdentity.IsComplete(change.Ecosystem, change.PackageName)
                    && string.Equals(change.PackageName, options.Package, StringComparison.OrdinalIgnoreCase))
                || PackageDeltaIdentity.Compare(change.Ecosystem, options.Package, change.Ecosystem, change.PackageName) == PackageComparison.Equal)
            .Where(change => MatchesSelector(change.Ecosystem, options.Ecosystem))
            .OrderBy(change => change.PackageName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(change => change.Ecosystem ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(change => change.Id, StringComparer.Ordinal)
            .ToArray();

        var buildOutputFactsBySource = read.Facts
            .Where(PackageDecisionCorrelationReporter.IsBuildOutputPackage)
            .GroupBy(fact => fact.SourceIndexId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => PackageGapFactEvidence.Bound(group.Select(fact => fact.OriginalFactId)), StringComparer.Ordinal);
        var coverageWarnings = selectedSources
            .SelectMany(source => CoverageWarningsFor(source, read.KnownGaps
                .Where(gap => gap.SourceIndexId == source.SourceIndexId || string.Equals(gap.SourceLabel, source.Label, StringComparison.Ordinal))
                .Select(gap => $"{gap.Category}: {gap.Example}")
                .ToArray())
                .Concat(unqualified.Contains(source.SourceIndexId)
                    ? new[] { "Unqualified NuGet project references excluded. Rescan to establish declaration operations." } : [])
                .Concat(buildOutputFactsBySource.ContainsKey(source.SourceIndexId)
                    ? new[] { "Build-output package evidence has unknown freshness and is excluded from current-source impact findings." } : [])
                .Distinct(StringComparer.Ordinal)
                .Select(warning => (Source: source, Warning: warning, FactIds: warning.StartsWith("Build-output package evidence", StringComparison.Ordinal)
                    ? buildOutputFactsBySource[source.SourceIndexId] : (Ids: (IReadOnlyList<string>)Array.Empty<string>(), OmittedCount: 0))))
            .OrderBy(item => item.Source.Label, StringComparer.Ordinal)
            .ThenBy(item => item.Warning, StringComparer.Ordinal)
            .ToArray();
        var reducedCoverage = coverageWarnings.Length > 0;
        var findings = new List<PackageImpactFinding>();
        var gaps = new List<PackageImpactGap>();
        var findingCapReached = false;
        var gapCapReached = false;

        foreach (var change in selectedChanges)
        {
            var unresolved = !PackageDeltaIdentity.IsComplete(change.Ecosystem, change.PackageName);
            var matched = false;
            foreach (var surface in surfaces)
            {
                var comparison = PackageDeltaIdentity.Compare(change.Ecosystem, change.PackageName, surface.Ecosystem, surface.PackageName);
                unresolved |= comparison == PackageComparison.Unresolved;
                if (comparison != PackageComparison.Equal)
                    continue;

                matched = true;
                if (findings.Count >= options.MaxFindings)
                {
                    findingCapReached = true;
                    break;
                }

                var package = packages[surface.CombinedFactId];
                findings.Add(ToFinding(change, surface, package.ExtractorVersion,
                    SafeVersion(package.Properties.GetValueOrDefault("versionOverride"), out _)));
            }

            if (!matched)
                AddGap(gaps, options.MaxGaps, ref gapCapReached, NoMatchGap(change, read, selectedSources, reducedCoverage, unresolved));
        }

        foreach (var item in coverageWarnings)
        {
            AddGap(gaps, options.MaxGaps, ref gapCapReached, CoverageGap(item.Warning, item.Source) with { SupportingFactIds = item.FactIds.Ids, SupportingFactIdsOmittedCount = item.FactIds.OmittedCount });
        }

        var reportCoverage = reducedCoverage || gaps.Any(gap => gap.Classification == "UnknownAnalysisGap") || gapCapReached || findingCapReached ? "ReducedCoverage" : "FullEvidenceAvailable";
        var report = new PackageImpactDocument(
            Version,
            reportCoverage,
            delta,
            new PackageImpactSummary(
                read.IndexKind,
                selectedSources.Count,
                delta.Changes.Count,
                selectedChanges.Length,
                surfaces.Length,
                findings.Count,
                gaps.Count,
                findingCapReached,
                gapCapReached),
            selectedSources
                .OrderBy(source => source.Label, StringComparer.Ordinal)
                .ThenBy(source => source.SourceIndexId, StringComparer.Ordinal)
                .Select(ToPackageSource)
                .ToArray(),
            findings
                .OrderBy(finding => finding.PackageName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(finding => finding.SourceLabel, StringComparer.Ordinal)
                .ThenBy(finding => finding.FilePath, StringComparer.Ordinal)
                .ThenBy(finding => finding.StartLine)
                .ToArray(),
            gaps
                .OrderBy(gap => gap.Classification, StringComparer.Ordinal)
                .ThenBy(gap => gap.ChangeId ?? string.Empty, StringComparer.Ordinal)
                .ThenBy(gap => gap.Message, StringComparer.Ordinal)
                .ToArray(),
            Limitations);

        var (markdownPath, jsonPath) = await CombinedReportHelpers.WriteOutputsAsync(
            options.OutputPath,
            format,
            "package-impact-report.md",
            "package-impact-report.json",
            report,
            RenderMarkdown,
            JsonOptions,
            cancellationToken);
        return new PackageImpactResult(report, markdownPath, jsonPath);
    }

    private static async Task<PackageImpactDelta> ReadDeltaAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("Package delta file was not found.", path);
        }

        var json = await File.ReadAllTextAsync(path, cancellationToken);
        var input = JsonSerializer.Deserialize<PackageDeltaInput>(json, JsonOptions)
            ?? throw new InvalidDataException("Package delta JSON could not be parsed.");
        if (!string.Equals(input.Version, DeltaVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Package delta version must be {DeltaVersion}.");
        }

        if (input.Changes is null || input.Changes.Count == 0)
        {
            throw new InvalidDataException("Package delta requires a non-empty changes array.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var changes = new List<PackageImpactChange>();
        foreach (var change in input.Changes)
        {
            var packageName = change.PackageName ?? change.Name;
            var id = change.Id?.Trim();
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new InvalidDataException("Package delta change id is required.");
            }

            if (!ids.Add(id))
            {
                throw new InvalidDataException($"Package delta contains duplicate change id '{id}'.");
            }

            if (string.IsNullOrWhiteSpace(packageName))
            {
                throw new InvalidDataException($"Package delta change '{id}' requires packageName.");
            }

            var changeType = string.IsNullOrWhiteSpace(change.ChangeType) ? "updated" : change.ChangeType.Trim();
            if (!new[] { "added", "removed", "updated", "changed" }.Contains(changeType, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Package delta change '{id}' has unsupported changeType '{changeType}'.");
            }

            var oldVersion = SafeVersion(change.OldVersion, out var oldVersionHash);
            var newVersion = SafeVersion(change.NewVersion, out var newVersionHash);
            var changeSourceRepoHash = HashSensitiveValue(change.SourceRepo) ?? HashSensitiveValue(input.SourceRepo);
            changes.Add(new PackageImpactChange(
                id,
                packageName.Trim(),
                NullIfWhiteSpace(change.Ecosystem),
                changeType.ToLowerInvariant(),
                oldVersion,
                oldVersionHash,
                newVersion,
                newVersionHash,
                changeSourceRepoHash,
                NormalizeCommitSha(change.SourceCommitSha) ?? NormalizeCommitSha(input.SourceCommitSha)));
        }

        return new PackageImpactDelta(
            DeltaVersion,
            HashSensitiveValue(input.SourceRepo),
            NormalizeCommitSha(input.SourceCommitSha),
            changes);
    }

    private static async Task<PackageIndexReadResult> ReadIndexAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var hasSources = await TableExistsAsync(connection, "index_sources", cancellationToken);
        var hasCombinedFacts = await TableExistsAsync(connection, "combined_facts", cancellationToken);
        if (hasSources && hasCombinedFacts)
        {
            var read = await CombinedDependencyReporter.ReadAsync(connection, cancellationToken);
            return new PackageIndexReadResult("combined", read.Sources, read.Facts, read.KnownGaps);
        }

        var hasManifest = await TableExistsAsync(connection, "scan_manifest", cancellationToken);
        var hasFacts = await TableExistsAsync(connection, "facts", cancellationToken);
        if (hasManifest && hasFacts)
        {
            return await ReadSingleIndexAsync(connection, cancellationToken);
        }

        throw new InvalidDataException("package-impact requires a TraceMap single index or combined index.");
    }

    private static async Task<PackageIndexReadResult> ReadSingleIndexAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var manifest = await ReadSingleManifestAsync(connection, cancellationToken);
        var source = new CombinedReportSource(
            "default",
            "default",
            CombinedReportHelpers.Hash(manifest.RemoteUrl ?? manifest.RepoName, 16),
            manifest.ScanId,
            manifest.RepoName,
            manifest.RemoteUrl,
            manifest.Branch,
            manifest.CommitSha,
            manifest.ScannerVersion,
            LanguageFromScanner(manifest.ScannerVersion),
            null,
            false,
            manifest.ScanRootRelativePath,
            manifest.ScanRootPathHash,
            manifest.GitRootHash,
            manifest.AnalysisLevel,
            manifest.BuildStatus);
        var facts = await ReadSingleFactsAsync(connection, source, cancellationToken);
        var knownGaps = manifest.KnownGaps
            .Select((gap, index) => new CombinedKnownGapRow(source.SourceIndexId, source.Label, $"manifest-gap-{index + 1}", 1, gap))
            .ToArray();
        return new PackageIndexReadResult("single", [source], facts, knownGaps);
    }

    private static async Task<ScanManifest> ReadSingleManifestAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "select manifest_json from scan_manifest order by scanned_at desc limit 1;";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string json
            ? JsonSerializer.Deserialize<ScanManifest>(json, JsonOptions) ?? throw new InvalidDataException("TraceMap scan manifest could not be parsed.")
            : throw new InvalidDataException("TraceMap index does not contain a scan manifest.");
    }

    private static async Task<IReadOnlyList<CombinedFactRow>> ReadSingleFactsAsync(SqliteConnection connection, CombinedReportSource source, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        var hasVersion = await CombinedDependencyReporter.ColumnExistsAsync(connection, "facts", "extractor_version", cancellationToken);
        command.CommandText = $"""
            select fact_id,
                   scan_id,
                   repo,
                   commit_sha,
                   fact_type,
                   rule_id,
                   evidence_tier,
                   source_symbol,
                   target_symbol,
                   contract_element,
                   file_path,
                   start_line,
                   end_line,
                   properties_json,
                   {(hasVersion ? "extractor_version" : "null")}
            from facts
            order by file_path, start_line, fact_type, fact_id;
            """;
        var facts = new List<CombinedFactRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var factId = reader.GetString(0);
            facts.Add(new CombinedFactRow(
                factId,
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
                reader.IsDBNull(14) ? null : reader.GetString(14)));
        }

        return facts;
    }

    private static bool IsUnqualifiedProjectReference(CombinedFactRow fact) =>
        ProjectFileReader.IsUnqualifiedProjectReference(fact.FactType, fact.RuleId, fact.ExtractorVersion, fact.Properties);

    private static PackageImpactFinding ToFinding(PackageImpactChange change, CombinedDependencySurfaceRow surface, string? extractorVersion, string? versionOverride)
    {
        return new PackageImpactFinding(
            $"package-impact:{CombinedReportHelpers.Hash($"{change.Id}:{surface.CombinedFactId}", 24)}",
            "StaticPackageEvidence",
            change.Id,
            surface.PackageName ?? surface.DisplayName,
            change.Ecosystem ?? surface.Ecosystem,
            change.ChangeType,
            RuleId,
            surface.RuleId,
            surface.EvidenceTier,
            surface.SourceLabel,
            surface.SourceIndexId,
            surface.ScanId,
            surface.CommitSha,
            surface.CombinedFactId,
            surface.OriginalFactId,
            surface.FactType,
            CombinedReportHelpers.SafePath(surface.FilePath),
            surface.StartLine,
            surface.EndLine,
            change.OldVersion,
            change.OldVersionHash,
            change.NewVersion,
            change.NewVersionHash,
            surface.Version,
            surface.Version is null && surface.VersionHash is null ? null : surface.VersionHash,
            surface.VersionHash,
            surface.RedactionReason,
            CombinedReportHelpers.SortedMetadata([
                Pair("extractorVersion", PackageDeltaIdentity.SafeExtractorVersion(extractorVersion)),
                Pair("versionOverride", versionOverride),
                Pair("packageManager", surface.PackageManager),
                Pair("manifestKind", surface.ManifestKind),
                Pair("dependencyScope", surface.DependencyScope),
                Pair("dependencyGroup", surface.DependencyGroup),
                Pair("configKey", surface.ConfigKey),
                Pair("displayName", surface.DisplayName),
                Pair("deltaSourceRepoHash", change.SourceRepoHash),
                Pair("deltaSourceCommitSha", change.SourceCommitSha)
            ]));
    }

    private static PackageImpactGap NoMatchGap(
        PackageImpactChange change,
        PackageIndexReadResult read,
        IReadOnlyList<CombinedReportSource> selectedSources,
        bool reducedCoverage,
        bool unresolved)
    {
        var source = selectedSources.OrderBy(item => item.Label, StringComparer.Ordinal).FirstOrDefault()
            ?? read.Sources.OrderBy(item => item.Label, StringComparer.Ordinal).FirstOrDefault();
        var classification = reducedCoverage || unresolved ? "UnknownAnalysisGap" : "NoStaticPackageEvidence";
        var message = unresolved
            ? $"Missing or unsupported package ecosystem or incomplete coordinate for {change.PackageName} requires review."
            : reducedCoverage
            ? $"No matching package evidence for {change.PackageName}; selected coverage is reduced."
            : $"No matching static package declaration evidence for {change.PackageName}.";
        return new PackageImpactGap(
            $"package-gap:{CombinedReportHelpers.Hash($"{classification}:{change.Id}:{source?.ScanId}", 24)}",
            classification,
            message,
            RuleId,
            reducedCoverage || unresolved ? EvidenceTiers.Tier4Unknown : EvidenceTiers.Tier2Structural,
            change.Id,
            change.PackageName,
            change.Ecosystem,
            source?.Label,
            source?.ScanId,
            source?.CommitSha,
            CombinedReportHelpers.SortedMetadata([
                Pair("indexKind", read.IndexKind),
                Pair("sourceCount", selectedSources.Count.ToString(CultureInfo.InvariantCulture)),
                Pair("changeType", change.ChangeType)
            ]));
    }

    private static PackageImpactGap CoverageGap(string warning, CombinedReportSource source)
    {
        return new PackageImpactGap(
            $"package-coverage:{CombinedReportHelpers.Hash($"{source.SourceIndexId}:{warning}:{source.ScanId}", 24)}",
            "ReducedCoverage",
            warning,
            RuleId,
            EvidenceTiers.Tier4Unknown,
            SourceLabel: source?.Label,
            ScanId: source?.ScanId,
            CommitSha: source?.CommitSha);
    }

    private static void AddGap(List<PackageImpactGap> gaps, int maxGaps, ref bool capReached, PackageImpactGap gap)
    {
        if (gaps.Count >= maxGaps)
        {
            capReached = true;
            return;
        }

        gaps.Add(gap);
    }

    private static IReadOnlyList<CombinedReportSource> ApplySourceFilter(IReadOnlyList<CombinedReportSource> sources, string? sourceFilter)
    {
        if (string.IsNullOrWhiteSpace(sourceFilter))
        {
            return sources;
        }

        var filtered = sources
            .Where(source => string.Equals(source.Label, sourceFilter, StringComparison.Ordinal))
            .ToArray();
        if (filtered.Length == 0)
        {
            throw new InvalidDataException("package-impact index does not contain the requested --source label.");
        }

        return filtered;
    }

    private static bool MatchesSelector(string? value, string? selector)
    {
        return string.IsNullOrWhiteSpace(selector)
            || string.Equals(value, selector, StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> CoverageWarningsFor(CombinedReportSource source, IReadOnlyList<string> knownGaps)
    {
        var warnings = new SortedSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(source.CommitSha) || source.CommitSha == "unknown")
        {
            warnings.Add($"{source.Label} has unknown commit SHA; scan provenance is reduced.");
        }

        if (!string.Equals(source.BuildStatus, "Succeeded", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"{source.Label} build status is {source.BuildStatus}; package absence cannot be treated as clean.");
        }

        if (!string.Equals(source.AnalysisLevel, "Level1SemanticAnalysis", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add($"{source.Label} analysis level is {source.AnalysisLevel}; package evidence may be reduced.");
        }

        foreach (var gap in knownGaps)
        {
            if (!string.IsNullOrWhiteSpace(gap))
            {
                warnings.Add($"{source.Label} known gap: {gap}");
            }
        }

        return warnings.ToArray();
    }

    private static PackageImpactSource ToPackageSource(CombinedReportSource source)
    {
        return new PackageImpactSource(
            source.SourceIndexId,
            source.Label,
            source.IndexPathHash,
            source.ScanId,
            source.RepoName,
            HashSensitiveValue(source.RemoteUrl),
            source.Branch,
            source.CommitSha,
            source.ScannerVersion,
            source.Language,
            source.ScanRootRelativePath,
            source.ScanRootPathHash,
            source.GitRootHash,
            source.AnalysisLevel,
            source.BuildStatus);
    }

    private static string RenderMarkdown(PackageImpactDocument report)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# TraceMap Package Impact Report");
        builder.AppendLine();
        builder.AppendLine($"- Version: `{report.Version}`");
        builder.AppendLine($"- Coverage: `{report.ReportCoverage}`");
        builder.AppendLine($"- Index kind: `{report.Summary.IndexKind}`");
        builder.AppendLine($"- Sources: `{report.Summary.SourceCount}`");
        builder.AppendLine($"- Delta changes: `{report.Summary.SelectedChangeCount}` selected of `{report.Summary.DeltaChangeCount}`");
        builder.AppendLine($"- Static package evidence rows: `{report.Summary.PackageEvidenceCount}`");
        builder.AppendLine($"- Findings: `{report.Summary.FindingCount}`");
        builder.AppendLine($"- Gaps: `{report.Summary.GapCount}`");
        builder.AppendLine();

        builder.AppendLine("## Package Findings");
        builder.AppendLine();
        if (report.Findings.Count == 0)
        {
            builder.AppendLine("No static package evidence findings matched the selected package delta.");
        }
        else
        {
            builder.AppendLine("| Package | Change | Source | Evidence | Version | Location | Rule |");
            builder.AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
            foreach (var finding in report.Findings.Take(MarkdownRowLimit))
            {
                var requested = VersionRange(finding);
                var observed = finding.ObservedVersion ?? finding.VersionHash ?? finding.ObservedVersionHash ?? "n/a";
                if (finding.Metadata.FirstOrDefault(pair => pair.Key == "versionOverride").Value is { } versionOverride)
                    observed += $" (declared override {versionOverride}, effective version unknown)";
                builder.AppendLine($"| {Cell(finding.PackageName)} | {Cell($"{finding.ChangeType} {requested}")} | {Cell(finding.SourceLabel)} | {Cell($"{finding.Classification} {finding.EvidenceTier}")} | {Cell(observed)} | {Cell($"{finding.FilePath}:{finding.StartLine}-{finding.EndLine}")} | {Cell($"{finding.RuleId}; evidence {finding.EvidenceRuleId}")} |");
            }

            if (report.Findings.Count > MarkdownRowLimit)
            {
                builder.AppendLine();
                builder.AppendLine($"Additional findings omitted from Markdown: `{report.Findings.Count - MarkdownRowLimit}`. See JSON output.");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## Gaps");
        builder.AppendLine();
        if (report.Gaps.Count == 0)
        {
            builder.AppendLine("No package-impact gaps were recorded.");
        }
        else
        {
            builder.AppendLine("| Classification | Change | Message | Evidence |");
            builder.AppendLine("| --- | --- | --- | --- |");
            foreach (var gap in report.Gaps.Take(MarkdownRowLimit))
            {
                builder.AppendLine($"| {Cell(gap.Classification)} | {Cell(gap.ChangeId ?? "n/a")} | {Cell(gap.Message)} | {Cell($"{gap.RuleId} {gap.EvidenceTier}" + PackageGapFactEvidence.Summary(gap.SupportingFactIds, gap.SupportingFactIdsOmittedCount))} |");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## Sources");
        builder.AppendLine();
        builder.AppendLine("| Label | Scan ID | Commit | Analysis | Build |");
        builder.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var source in report.Sources)
        {
            builder.AppendLine($"| {Cell(source.Label)} | {Cell(source.ScanId)} | {Cell(source.CommitSha)} | {Cell(source.AnalysisLevel)} | {Cell(source.BuildStatus)} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Limitations");
        builder.AppendLine();
        foreach (var limitation in report.Limitations)
        {
            builder.AppendLine($"- {limitation}");
        }

        return builder.ToString();
    }

    private static string VersionRange(PackageImpactFinding finding)
    {
        var oldValue = finding.RequestedOldVersion ?? finding.RequestedOldVersionHash;
        var newValue = finding.RequestedNewVersion ?? finding.RequestedNewVersionHash;
        if (oldValue is null && newValue is null)
        {
            return string.Empty;
        }

        return $"{oldValue ?? "n/a"} -> {newValue ?? "n/a"}";
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, string name, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from sqlite_master where type = 'table' and name = $name;";
        command.Parameters.AddWithValue("$name", name);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) > 0;
    }

    private static IReadOnlyDictionary<string, string> ParseProperties(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string?>>(json, JsonOptions)?
                .Where(pair => pair.Value is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.Ordinal)
                ?? new Dictionary<string, string>(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private static string? SafeVersion(string? value, out string? hash)
    {
        hash = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length <= 80
            && trimmed.All(character => char.IsLetterOrDigit(character) || character is '.' or '-' or '_' or '+' or '~')
            && !trimmed.Contains("://", StringComparison.Ordinal)
            && !trimmed.Contains('@', StringComparison.Ordinal))
        {
            return trimmed;
        }

        hash = $"version-hash:{CombinedReportHelpers.Hash(trimmed, 16)}";
        return null;
    }

    private static string? LanguageFromScanner(string scannerVersion)
    {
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

        return "csharp";
    }

    private static string? NullIfWhiteSpace(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string? HashSensitiveValue(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : $"value-hash:{CombinedReportHelpers.Hash(value.Trim(), 16)}";
    }

    private static string? NormalizeCommitSha(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length is >= 7 and <= 64 && trimmed.All(Uri.IsHexDigit)
            ? trimmed.ToLowerInvariant()
            : $"commit-hash:{CombinedReportHelpers.Hash(trimmed, 16)}";
    }

    private static KeyValuePair<string, string?> Pair(string key, string? value)
    {
        return new KeyValuePair<string, string?>(key, value);
    }

    private static string Cell(string? value)
    {
        return CombinedReportHelpers.Cell(value);
    }

    private sealed record PackageIndexReadResult(
        string IndexKind,
        IReadOnlyList<CombinedReportSource> Sources,
        IReadOnlyList<CombinedFactRow> Facts,
        IReadOnlyList<CombinedKnownGapRow> KnownGaps);

    private sealed record PackageDeltaInput(
        string? Version,
        string? SourceRepo,
        string? SourceCommitSha,
        IReadOnlyList<PackageChangeInput>? Changes);

    private sealed record PackageChangeInput(
        string Id,
        string? PackageName,
        string? Name,
        string? Ecosystem,
        string? ChangeType,
        string? OldVersion,
        string? NewVersion,
        string? SourceRepo,
        string? SourceCommitSha);
}
