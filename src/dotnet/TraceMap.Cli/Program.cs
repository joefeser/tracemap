using System.Text;
using System.Text.Json;
using TraceMap.Core;
using TraceMap.Combine;
using TraceMap.EndpointAlignment;
using TraceMap.Reduction;
using TraceMap.Reporting;
using TraceMap.Storage;

namespace TraceMap.Cli;

public static class Program
{

    internal const long MaxCiHintsBytes = 1_048_576;

    /// ci-hints.v1: { "packWorkflows": [ { "uses": "<owner>/<repo>/.github/workflows/<file>", "configuration": "<pack configuration>" }, ... ] }.
    /// The optional 'configuration' field (0.4.10+) asserts the configuration the shared workflow
    /// packs at — operator knowledge the scanned tree cannot carry (the shared workflow lives in
    /// another repo); it releases configuration-conditioned identity branches for hinted repos.
    /// A malformed or misspelled hints file fails the command instead of silently disabling hints
    /// (a typo would otherwise be indistinguishable from "this estate has no hinted workflows").
    internal sealed record CiHintEntry(string Uses, string? Configuration);

    internal static IReadOnlyList<CiHintEntry> ReadCiHints(string path)
    {
        if (!File.Exists(path)) throw new ArgumentException($"--ci-hints file not found: {path}");
        if (new FileInfo(path).Length > MaxCiHintsBytes)
            throw new ArgumentException($"--ci-hints file exceeds {MaxCiHintsBytes} bytes: {path}");
        System.Text.Json.JsonDocument doc;
        // Strict UTF-8 like the workflow reader: replacement-decoded bytes would pass validation and
        // then never match a real uses: value — a publication assertion silently dropped (review).
        string hintsText;
        try { hintsText = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(File.ReadAllBytes(path)); }
        catch (System.Text.DecoderFallbackException ex) { throw new ArgumentException($"--ci-hints file is not valid UTF-8: {ex.Message}"); }
        // A leading UTF-8 BOM is legal (PowerShell writes one by default): strict decoding keeps
        // U+FEFF and JsonDocument rejects it — strip exactly one, never more (review: BOM regression).
        if (hintsText.Length > 0 && hintsText[0] == '\uFEFF') hintsText = hintsText[1..];
        try { doc = System.Text.Json.JsonDocument.Parse(hintsText); }
        catch (System.Text.Json.JsonException ex) { throw new ArgumentException($"--ci-hints file is not valid JSON: {ex.Message}"); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
                throw new ArgumentException("--ci-hints file must be a ci-hints.v1 object with a packWorkflows array.");
            // JsonDocument keeps duplicate property names and TryGetProperty picks one — a duplicated
            // "packWorkflows" could silently select the last (empty) list and disable hints while the
            // command exits 0. Duplicates at the root or in an entry are a typed refusal (review).
            var seenRoot = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in doc.RootElement.EnumerateObject())
                if (!seenRoot.Add(property.Name))
                    throw new ArgumentException($"--ci-hints file has a duplicate property '{property.Name}' — each property may occur once.");
            if (!doc.RootElement.TryGetProperty("packWorkflows", out var packWorkflows))
                throw new ArgumentException("--ci-hints file must be a ci-hints.v1 object; the packWorkflows property is MISSING.");
            if (packWorkflows.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                if (packWorkflows.ValueKind == System.Text.Json.JsonValueKind.Object)
                    throw new ArgumentException("--ci-hints packWorkflows must be an ARRAY; found a single object — the PowerShell single-element collapse. Rebuild the file with the runbook census block.");
                throw new ArgumentException($"--ci-hints packWorkflows must be an ARRAY; found {packWorkflows.ValueKind}.");
            }
            var hints = new List<CiHintEntry>();
            var configurationByUses = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in packWorkflows.EnumerateArray())
            {
                if (entry.ValueKind != System.Text.Json.JsonValueKind.Object)
                    throw new ArgumentException("--ci-hints packWorkflows entries must be objects with a non-empty string 'uses'.");
                var seenEntry = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in entry.EnumerateObject())
                    if (!seenEntry.Add(property.Name))
                        throw new ArgumentException($"--ci-hints packWorkflows entry has a duplicate property '{property.Name}' — each property may occur once.");
                if (!entry.TryGetProperty("uses", out var uses)
                    || uses.ValueKind != System.Text.Json.JsonValueKind.String
                    || string.IsNullOrWhiteSpace(uses.GetString()))
                    throw new ArgumentException("--ci-hints packWorkflows entries must be objects with a non-empty string 'uses'.");
                var usesValue = uses.GetString()!.Trim();
                // the optional pack configuration (2026-11-09): operator assertion of the execution
                // shape the shared workflow runs at — the only channel for knowledge the scanned
                // tree cannot carry (the shared workflow lives in another repo). Present + non-string
                // or blank = typed refusal; two entries asserting DIFFERENT configurations for the
                // same uses: is a contradiction, never a last-wins.
                string? configuration = null;
                if (entry.TryGetProperty("configuration", out var configurationElement))
                {
                    if (configurationElement.ValueKind != System.Text.Json.JsonValueKind.String
                        || string.IsNullOrWhiteSpace(configurationElement.GetString()))
                        throw new ArgumentException("--ci-hints packWorkflows entry 'configuration' must be a non-empty string (the pack configuration the shared workflow runs at, e.g. \"Release\").");
                    configuration = configurationElement.GetString()!.Trim();
                    if (configurationByUses.TryGetValue(usesValue, out var existing) && !existing.Equals(configuration, StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException($"--ci-hints packWorkflows has two entries for '{usesValue}' asserting different configurations ('{existing}' vs '{configuration}') — a contradiction; assert one configuration per workflow.");
                    configurationByUses[usesValue] = configuration;
                }
                hints.Add(new CiHintEntry(usesValue, configuration));
            }
            return hints;
        }
    }

    internal static string ComputeVersionsGeneratorSha256()
    {
        // Delegate to GeneratorBinaryIdentity so a generic dotnet host never substitutes for
        // TraceMap binaries, and bind both TraceMap.Cli (command logic) and TraceMap.Core
        // (ScannerVersions constants reflected by RunVersions).
        var cliBytes = GeneratorBinaryIdentity.ReadBytes(typeof(Program).Assembly);
        var coreBytes = GeneratorBinaryIdentity.ReadBytes(typeof(ScannerVersions).Assembly);
        var cliSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(cliBytes)).ToLowerInvariant();
        if (cliBytes.AsSpan().SequenceEqual(coreBytes))
        {
            return cliSha;
        }

        var coreSha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(coreBytes)).ToLowerInvariant();
        var combined = $"tracemap-versions-generator/v1\nTraceMap.Cli={cliSha}\nTraceMap.Core={coreSha}\n";
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(combined))).ToLowerInvariant();
    }

    internal static int RunVersions(TextWriter output)
    {
        // Stable extractor-version manifest (ordinal-sorted JSON). Consumers key scan caches on
        // this set instead of binary identity, so reporting/export-only changes stop invalidating
        // cached evidence. CONTRACT: any extractor behavior change MUST bump its ScannerVersions
        // constant, or consumers will silently reuse stale evidence.
        var fields = typeof(ScannerVersions).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (Name: f.Name, Value: (string)f.GetRawConstantValue()!))
            .OrderBy(pair => pair.Name, StringComparer.Ordinal)
            .ToList();
        var setJson = "{\n" + string.Join(",\n", fields.Select(f => $"  \"{f.Name}\": \"{f.Value}\"")) + "\n}";
        var generator = "tracemap-versions-manifest/1";
        var setSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(setJson))).ToLowerInvariant();
        var generatorSha256 = ComputeVersionsGeneratorSha256();
        var sb = new StringBuilder().AppendLine("{");
        for (var i = 0; i < fields.Count; i++)
            sb.Append("  \"").Append(fields[i].Name).Append("\": \"").Append(fields[i].Value).AppendLine("\",");
        sb.Append("  \"generator\": \"").Append(generator).AppendLine("\",");
        sb.Append("  \"generatorSha256\": \"").Append(generatorSha256).AppendLine("\",");
        sb.Append("  \"setSha256\": \"").Append(setSha256).AppendLine("\"");
        sb.AppendLine("}");
        output.Write(sb.ToString());
        return 0;
    }

    public static async Task<int> Main(string[] args)
    {
        return await TraceMapCommand.RunAsync(args, Console.Out, Console.Error);
    }
}

public static class TraceMapCommand
{
    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            await output.WriteLineAsync(RootHelp());
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        var rest = args.Skip(1).ToArray();

        if (rest.Any(IsHelp))
        {
            await output.WriteLineAsync(command switch
            {
                "sqlserver-schema" => SqlServerSchemaCommand.Help,
                "sqlserver-ddl" => SqlServerDdlCommand.Help,
                "sqlserver-result-schema" => SqlServerResultCommand.SchemaHelp,
                "sqlserver-ddl-result" => SqlServerResultCommand.DdlHelp,
                "sqlserver-ddl-table-result" => SqlServerResultCommand.DdlTableHelp,
                "sqlserver-datatable-result" => SqlServerDataTableCommand.Help,
                "sqlserver-dataset-result" => SqlServerDataSetCommand.Help,
                "sqlserver-helper-result" => SqlServerHelperResultCommand.Help,
                "sqlserver-internal-helper-result" => SqlServerInternalHelperResultCommand.Help,
                "sqlserver-compiled-lifecycle" => SqlServerCompiledLifecycleCommand.Help,
                "sqlserver-field-read" => SqlServerFieldReadCommand.Help,
                "scan" => ScanHelp(),
                "version" => VersionHelp(),
                "versions" => "tracemap versions — prints the ScannerVersions extractor set as stable ordinal JSON (cache-key manifest; contract: extractor behavior changes bump their ScannerVersions constant)",
                "validate-index" => "tracemap validate-index --index <path> --commit <sha> --facts <count>",
                "local-review" => LocalReviewHelp(),
                "workspace" => WorkspaceCommand.Help,
                "sqlserver-definitions" => SqlServerLocalDefinitionsCommand.Help,
                "sqlserver-source-binding" => SqlServerSourceBindingCommand.Help,
                "webforms-review" => rest.FirstOrDefault() == "wizard" ? WebFormsWizardCommand.Help : WebFormsReviewPreflightCommand.Help,
                "report" => ReportHelp(),
                "database-design-review" => DatabaseDesignReviewHelp(),
                "webforms-modernization" => WebFormsModernizationHelp(),
                "reduce" => ReduceHelp(),
                "flow" => FlowHelp(),
                "relate" => RelateHelp(),
                "export" => ExportHelp(),
                "endpoints" => EndpointsHelp(),
                "combine" => CombineHelp(),
                "paths" => PathsHelp(),
                "route-flow" => RouteFlowHelp(),
                "property-flow" => PropertyFlowHelp(),
                "diff" => DiffHelp(),
                "snapshot-diff" => SnapshotDiffHelp(),
                "impact" => ImpactHelp(),
                "reverse-impact" => ReverseImpactHelp(),
                "reverse" => ReverseHelp(),
                "release-review" => ReleaseReviewHelp(),
                "access-review" => AccessReviewHelp(),
                "portfolio" => PortfolioHelp(),
                "package-impact" => PackageImpactHelp(),
                "package-decision" => PackageDecisionHelp(),
                "vault" => VaultHelp(),
                "docs-export" => DocsExportHelp(),
                "contract-diff" => ContractDiffHelp(),
                "baseline" => BaselineHelp(),
                "evidence-pack" => EvidencePackHelp(),
                "explorer" => ExplorerHelp(),
                _ => RootHelp()
            });
            return command is "sqlserver-source-binding" or "sqlserver-definitions" or "workspace" or "sqlserver-compiled-lifecycle" or "sqlserver-field-read" or "sqlserver-internal-helper-result" or "sqlserver-helper-result" or "sqlserver-dataset-result" or "sqlserver-datatable-result" or "sqlserver-ddl-table-result" or "sqlserver-ddl-result" or "sqlserver-result-schema" or "sqlserver-ddl" or "sqlserver-schema" or "scan" or "versions" or "version" or "validate-index" or "local-review" or "webforms-review" or "report" or "database-design-review" or "webforms-modernization" or "reduce" or "flow" or "relate" or "export" or "endpoints" or "combine" or "paths" or "route-flow" or "property-flow" or "diff" or "snapshot-diff" or "impact" or "reverse-impact" or "reverse" or "release-review" or "access-review" or "portfolio" or "package-impact" or "package-decision" or "vault" or "docs-export" or "contract-diff" or "baseline" or "evidence-pack" or "explorer" ? 0 : 1;
        }

        using var commandOperation = TraceMapDiagnostics.StartCommand(command);
        try
        {
            var exitCode = command switch
            {
                "sqlserver-schema" => SqlServerSchemaCommand.Run(rest, output),
                "sqlserver-ddl" => SqlServerDdlCommand.Run(rest, output),
                "sqlserver-result-schema" => SqlServerResultCommand.RunSchema(rest, output),
                "sqlserver-ddl-result" => SqlServerResultCommand.RunDdl(rest, output),
                "sqlserver-ddl-table-result" => SqlServerResultCommand.RunDdlTable(rest, output),
                "sqlserver-datatable-result" => SqlServerDataTableCommand.Run(rest, output),
                "sqlserver-dataset-result" => SqlServerDataSetCommand.Run(rest, output),
                "sqlserver-helper-result" => SqlServerHelperResultCommand.Run(rest, output),
                "sqlserver-internal-helper-result" => SqlServerInternalHelperResultCommand.Run(rest, output),
                "sqlserver-compiled-lifecycle" => SqlServerCompiledLifecycleCommand.Run(rest, output),
                "sqlserver-field-read" => SqlServerFieldReadCommand.Run(rest, output),
                "scan" => await RunScanAsync(rest, output, error, cancellationToken),
                "versions" => rest.Length == 0
                    ? Program.RunVersions(output)
                    : await RejectVersionsArguments(rest, error),
                "version" => await RunVersionAsync(rest, output, error),
                "validate-index" => await RunValidateIndexAsync(rest, output, error),
                "local-review" => await LocalReviewCommand.RunAsync(rest, output, error, RunScanAsync, cancellationToken),
                "workspace" => await WorkspaceCommand.RunAsync(rest, output, error, cancellationToken),
                "sqlserver-definitions" => SqlServerLocalDefinitionsCommand.Run(rest, output, cancellationToken),
                "sqlserver-source-binding" => await SqlServerSourceBindingCommand.RunAsync(rest, output, cancellationToken),
                "webforms-review" => rest.FirstOrDefault() == "wizard"
                    ? await WebFormsWizardCommand.RunAsync(rest, Console.In, output, error, cancellationToken)
                    : rest.FirstOrDefault() == "start"
                    ? await WebFormsReviewStartCommand.RunAsync(rest, output, error, RunNativeReviewScanAsync, cancellationToken)
                    : rest.FirstOrDefault() == "migration-review"
                    ? await WebFormsReviewExecutionCommand.MigrationReviewAsync(rest, output, error, RunNativeReviewScanAsync, cancellationToken)
                    : rest.FirstOrDefault() == "query-migration"
                    ? await WebFormsReviewExecutionCommand.QueryMigrationAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() == "migrate-config"
                    ? await WebFormsConfigMigrationCommand.RunAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() == "import-proof"
                    ? await WebFormsProofImportCommand.RunAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() is "run" or "resume"
                    ? await WebFormsReviewExecutionCommand.RunAsync(rest, output, error, RunNativeReviewScanAsync, cancellationToken)
                    : rest.FirstOrDefault() == "query"
                    ? await WebFormsReviewExecutionCommand.QueryAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() == "recover-reports"
                    ? await WebFormsReviewExecutionCommand.RecoverReportsAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() == "query-recovery"
                    ? await WebFormsReviewExecutionCommand.QueryRecoveryAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() == "requery-handler"
                    ? await WebFormsReviewExecutionCommand.RequeryHandlerAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() == "status"
                    ? await WebFormsReviewExecutionCommand.StatusAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() == "retain-tool"
                    ? await WebFormsReviewExecutionCommand.RetainToolAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() is "relocate" or "retention-plan"
                    ? await WebFormsReviewExecutionCommand.RetentionAsync(rest, output, error, cancellationToken)
                    : rest.FirstOrDefault() == "prepare"
                    ? await WebFormsReviewPreparationCommand.RunAsync(rest, output, error, cancellationToken)
                    : await WebFormsReviewPreflightCommand.RunAsync(rest, output, error, cancellationToken),
                "report" => await RunReportAsync(rest, output, error, cancellationToken),
                "database-design-review" => await RunDatabaseDesignReviewAsync(rest, output, error, cancellationToken),
                "webforms-modernization" => await RunWebFormsModernizationAsync(rest, output, error, cancellationToken),
                "reduce" => await RunReduceAsync(rest, output, error, cancellationToken),
                "flow" => await RunFlowAsync(rest, output, error, cancellationToken),
                "relate" => await RunRelateAsync(rest, output, error, cancellationToken),
                "export" => await RunExportAsync(rest, output, error, cancellationToken),
                "endpoints" => await RunEndpointsAsync(rest, output, error, cancellationToken),
                "combine" => await RunCombineAsync(rest, output, error, cancellationToken),
                "paths" => await RunPathsAsync(rest, output, error, cancellationToken),
                "route-flow" => await RunRouteFlowAsync(rest, output, error, cancellationToken),
                "property-flow" => await RunPropertyFlowAsync(rest, output, error, cancellationToken),
                "diff" => await RunDiffAsync(rest, output, error, cancellationToken),
                "snapshot-diff" => await RunSnapshotDiffAsync(rest, output, error, cancellationToken),
                "impact" => await RunImpactAsync(rest, output, error, cancellationToken),
                "reverse-impact" => await RunReverseImpactAsync(rest, output, error, cancellationToken),
                "reverse" => await RunReverseAsync(rest, output, error, cancellationToken),
                "release-review" => await RunReleaseReviewAsync(rest, output, error, cancellationToken),
                "access-review" => await RunAccessReviewAsync(rest, output, error, cancellationToken),
                "portfolio" => await RunPortfolioAsync(rest, output, error, cancellationToken),
                "package-impact" => await RunPackageImpactAsync(rest, output, error, cancellationToken),
                "package-decision" => await RunPackageDecisionAsync(rest, output, error, cancellationToken),
                "vault" => await RunVaultAsync(rest, output, error, cancellationToken),
                "docs-export" => await RunDocsExportAsync(rest, output, error, cancellationToken),
                "contract-diff" => await RunContractDiffAsync(rest, output, error, cancellationToken),
                "baseline" => await RunBaselineAsync(rest, output, error, cancellationToken),
                "evidence-pack" => await RunEvidencePackAsync(rest, output, error, cancellationToken),
                "explorer" => await RunExplorerAsync(rest, output, error, cancellationToken),
                _ => await UnknownCommandAsync(command, error)
            };
            commandOperation.Complete(exitCode == 0
                ? TraceMapDiagnosticOutcome.Succeeded
                : TraceMapDiagnosticOutcome.Failed);
            return exitCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            commandOperation.Complete(TraceMapDiagnosticOutcome.Cancelled);
            throw;
        }
        catch (Exception ex)
        {
            commandOperation.Complete(TraceMapDiagnosticOutcome.Failed);
            var snapshotDetail = SourceSnapshotException.Describe(ex);
            await error.WriteLineAsync(snapshotDetail is null
                ? $"error: {ex.Message}"
                : $"error: {ex.Message} ({snapshotDetail})");
            return 1;
        }
    }

    private static async Task<int> RejectVersionsArguments(string[] args, TextWriter error)
    {
        // versions takes NO options — a misspelled flag must fail, never silently print the
        // manifest (review: automation cannot detect typos otherwise; the version-command rule)
        await error.WriteLineAsync($"error: unsupported versions option(s): {string.Join(", ", args)}.");
        return 1;
    }

    private static async Task<int> RunVersionAsync(string[] args, TextWriter output, TextWriter error)
    {
        var unknown = args.Where(argument => !string.Equals(argument, "--json", StringComparison.Ordinal)).ToArray();
        if (unknown.Length > 0)
        {
            await error.WriteLineAsync($"error: unsupported version option(s): {string.Join(", ", unknown)}.");
            return 1;
        }

        var result = TraceMapVersionInfo.Create();
        if (args.Contains("--json", StringComparer.Ordinal))
        {
            await output.WriteLineAsync(JsonSerializer.Serialize(result, TraceMapVersionInfo.JsonOptions));
            return 0;
        }

        await output.WriteLineAsync($"TraceMap {result.ToolVersion} ({result.DistributionKind})");
        await output.WriteLineAsync($"Readiness: {result.Readiness.Outcome}");
        if (!string.Equals(result.Readiness.NextAction, "none", StringComparison.Ordinal))
        {
            await output.WriteLineAsync($"Next action: {result.Readiness.NextAction}");
        }

        return 0;
    }

    private static async Task<int> RunValidateIndexAsync(string[] args, TextWriter output, TextWriter error)
    {
        var values = ParseOptions(args);
        var path = values.GetValueOrDefault("--index");
        var commit = values.GetValueOrDefault("--commit");
        var count = values.GetValueOrDefault("--facts");
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(commit)
            || !long.TryParse(count, out var expectedFacts) || expectedFacts <= 0)
        {
            await error.WriteLineAsync("error: validate-index requires --index, --commit, and positive --facts.");
            return 1;
        }

        SqliteIndexValidator.Validate(path, commit, expectedFacts);
        await output.WriteLineAsync("index-valid");
        return 0;
    }

    private static async Task<int> RunReduceAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: reduce requires --index <path>.");
            return 1;
        }

        var hasContractDelta = values.TryGetValue("--contract-delta", out var contractDeltaPath) && !string.IsNullOrWhiteSpace(contractDeltaPath);
        var hasSqlSchemaDelta = values.TryGetValue("--sql-schema-delta", out var sqlSchemaDeltaPath) && !string.IsNullOrWhiteSpace(sqlSchemaDeltaPath);
        if (hasContractDelta && hasSqlSchemaDelta)
        {
            await error.WriteLineAsync("error: reduce accepts either --contract-delta <path> or --sql-schema-delta <path>, not both.");
            return 1;
        }

        if (!hasContractDelta && !hasSqlSchemaDelta)
        {
            await error.WriteLineAsync("error: reduce requires --contract-delta <path> or --sql-schema-delta <path>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: reduce requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: reduce --format must be markdown or json.");
            return 1;
        }

        ReduceResult result;
        using (var reductionOperation = TraceMapDiagnostics.StartPhase("reduce", TraceMapDiagnosticPhases.Reduction, cancellationToken))
        {
            result = await ContractDeltaReducer.ReduceAsync(
                new ReduceOptions(
                    indexPath,
                    contractDeltaPath,
                    outputPath,
                    format,
                    values.GetValueOrDefault("--scope"),
                    values.GetValueOrDefault("--source"),
                    values.GetValueOrDefault("--change-id"),
                    values.GetValueOrDefault("--kind"),
                    values.GetValueOrDefault("--surface"),
                    values.GetValueOrDefault("--endpoint"),
                    values.HasFlag("--include-paths"),
                    values.HasFlag("--include-reverse"),
                    values.HasFlag("--exit-code"),
                    ParsePositiveInt(values, "--max-findings", 100),
                    ParsePositiveInt(values, "--max-evidence-rows", 500),
                    ParsePositiveInt(values, "--max-paths-per-change", 5),
                    ParsePositiveInt(values, "--max-context-queries", 50),
                    ParsePositiveInt(values, "--max-gaps", 1000),
                    sqlSchemaDeltaPath,
                    values.GetValueOrDefault("--table"),
                    values.GetValueOrDefault("--column"),
                    values.GetValueOrDefault("--query-shape")),
                cancellationToken);
            reductionOperation.RecordItems(result.Report.Findings.Count);
            reductionOperation.Complete(result.Report.ReportCoverage.Contains("partial", StringComparison.OrdinalIgnoreCase)
                ? TraceMapDiagnosticOutcome.Partial
                : TraceMapDiagnosticOutcome.Succeeded);
        }

        await output.WriteLineAsync($"TraceMap reduce completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Changes analyzed: {result.Report.Summary.ChangeCount}");
        await output.WriteLineAsync($"Findings written: {result.Report.Findings.Count}");
        await output.WriteLineAsync($"Evidence rows: {result.Report.Summary.EvidenceRowCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Sources: {result.Report.Index.SourceCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return values.HasFlag("--exit-code") && result.HasActionableFindings ? 1 : 0;
    }

    private static Task<int> RunScanAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        RunScanWithOptionsAsync(args, output, error, cancellationToken, preserveOptionValues: false);

    // Native configuration already supplies one structured value per option. Do not
    // apply the public scan CLI's historical comma-list expansion to those paths.
    private static Task<int> RunNativeReviewScanAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        RunScanWithOptionsAsync(args, output, error, cancellationToken, preserveOptionValues: true);

    private static async Task<int> RunScanWithOptionsAsync(string[] args, TextWriter output, TextWriter error,
        CancellationToken cancellationToken, bool preserveOptionValues)
    {
        var values = ParseOptions(args, preserveOptionValues, "--retain-source-snapshot");
        if (!values.TryGetValue("--repo", out var repoPath) || string.IsNullOrWhiteSpace(repoPath))
        {
            await error.WriteLineAsync("error: scan requires --repo <path>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: scan requires --out <path>.");
            return 1;
        }

        var rewriteBefore = values.GetMany("--il-rewrite-before");
        if ((values.TryGetValue("--webforms-published-root", out var declaredPublishedRoot)
            && !string.IsNullOrWhiteSpace(declaredPublishedRoot) || values.TryGetValue("--webforms-publish-source-base", out _))
            && (!values.TryGetValue("--webforms-publish-receipt", out var declaredPublishReceipt) || string.IsNullOrWhiteSpace(declaredPublishReceipt)))
        {
            await error.WriteLineAsync("error: --webforms-published-root requires --webforms-publish-receipt; --webforms-publish-source-base also requires that receipt.");
            return 1;
        }
        var rewriteAfter = values.GetMany("--il-rewrite-after");
        if (!values.HasFlag("--il-rewrite-evidence") && (rewriteBefore.Count > 0 || rewriteAfter.Count > 0))
        {
            await error.WriteLineAsync("error: --il-rewrite-before/--il-rewrite-after require --il-rewrite-evidence.");
            return 1;
        }

        if (values.HasFlag("--il-rewrite-evidence") && rewriteBefore.Count != rewriteAfter.Count)
        {
            await error.WriteLineAsync("error: --il-rewrite-before and --il-rewrite-after must be declared as equal-length ordinal pairs.");
            return 1;
        }

        var rewritePdbBefore = values.GetMany("--il-rewrite-pdb-before");
        var rewritePdbAfter = values.GetMany("--il-rewrite-pdb-after");
        if (!values.HasFlag("--il-rewrite-pdb-evidence") && (rewritePdbBefore.Count > 0 || rewritePdbAfter.Count > 0))
        {
            await error.WriteLineAsync("error: --il-rewrite-pdb-before/--il-rewrite-pdb-after require --il-rewrite-pdb-evidence.");
            return 1;
        }

        if (values.HasFlag("--il-rewrite-pdb-evidence"))
        {
            if (!values.HasFlag("--il-rewrite-evidence"))
            {
                await error.WriteLineAsync("error: --il-rewrite-pdb-evidence requires --il-rewrite-evidence.");
                return 1;
            }

            if (rewritePdbBefore.Count != rewritePdbAfter.Count)
            {
                await error.WriteLineAsync("error: --il-rewrite-pdb-before and --il-rewrite-pdb-after must be declared as equal-length ordinal pairs.");
                return 1;
            }

            if (rewritePdbBefore.Count != rewriteBefore.Count)
            {
                await error.WriteLineAsync("error: --il-rewrite-pdb-before/--il-rewrite-pdb-after must align ordinally with the declared --il-rewrite-before/--il-rewrite-after pairs.");
                return 1;
            }
        }

        var sqlValidationSummaryPaths = values.GetMany("--sql-validation-summary");
        var sqlValidationAsOf = ParseSqlValidationAsOf(values, sqlValidationSummaryPaths);
        var retainSnapshot = values.HasFlag("--retain-source-snapshot");
        if (!retainSnapshot && new[] { "--source-snapshot-max-files", "--source-snapshot-max-source-bytes", "--source-snapshot-max-roster-bytes" }
            .Any(key => values.Keys.Contains(key, StringComparer.Ordinal)))
            throw new ArgumentException("Source snapshot limits require --retain-source-snapshot.");
        var snapshotMaxFiles = ParsePositiveLong(values, "--source-snapshot-max-files", 1_000_000);
        var snapshotMaxSourceBytes = ParsePositiveLong(values, "--source-snapshot-max-source-bytes", 68_719_476_736);
        var snapshotMaxRosterBytes = ParsePositiveLong(values, "--source-snapshot-max-roster-bytes", 67_108_864);
        if (retainSnapshot) SourceSnapshotRetention.ValidateLimits(snapshotMaxFiles, snapshotMaxSourceBytes, snapshotMaxRosterBytes);

        var scanOptions = new ScanOptions(
            repoPath,
            outputPath,
            SolutionPaths: values.GetMany("--solution"),
            ProjectPaths: values.GetMany("--project"),
            IncludeGlobs: values.GetMany("--include"),
            ExcludeGlobs: values.GetMany("--exclude"),
            TargetFramework: values.GetValueOrDefault("--target-framework"),
            Restore: values.HasFlag("--restore"),
            BinlogPaths: values.GetMany("--binlog"),
            BinlogCommitSha: values.GetValueOrDefault("--binlog-commit-sha"),
            CompiledInputPaths: values.GetMany("--compiled-input"),
            CompiledDependencyPaths: values.GetMany("--compiled-dependency"),
            CompiledBindingReceiptPaths: values.GetMany("--compiled-binding-receipt"),
            CompiledInputLimits: new CompiledInputLimits(
                ParsePositiveInt(values, "--compiled-max-artifacts", 32),
                ParsePositiveLong(values, "--compiled-max-file-bytes", 67_108_864),
                ParsePositiveInt(values, "--compiled-max-types", 50_000),
                ParsePositiveInt(values, "--compiled-max-members", 250_000),
                ParsePositiveInt(values, "--compiled-max-text", 4_096),
                ParsePositiveLong(values, "--compiled-max-work", 500_000)),
            PdbInputPaths: values.GetMany("--pdb-input"),
            PdbInputLimits: new PdbInputLimits(
                ParsePositiveInt(values, "--pdb-max-artifacts", 32),
                ParsePositiveLong(values, "--pdb-max-file-bytes", 67_108_864),
                ParsePositiveInt(values, "--pdb-max-documents", 50_000),
                ParsePositiveInt(values, "--pdb-max-methods", 250_000),
                ParsePositiveInt(values, "--pdb-max-sequence-points", 1_000_000),
                ParsePositiveInt(values, "--pdb-max-source-files", 50_000),
                ParsePositiveLong(values, "--pdb-max-source-file-bytes", 67_108_864),
                ParsePositiveLong(values, "--pdb-max-source-total-bytes", 1_073_741_824),
                ParsePositiveInt(values, "--pdb-max-text", 4_096),
                ParsePositiveLong(values, "--pdb-max-work", 1_500_000)),
            IlBodyEvidence: values.HasFlag("--il-body-evidence"),
            IlBodyLimits: new IlBodyLimits(
                ParsePositiveInt(values, "--il-max-bodies", 50_000),
                ParsePositiveInt(values, "--il-max-instructions-per-body", 100_000),
                ParsePositiveInt(values, "--il-max-locals-per-body", 10_000),
                ParsePositiveInt(values, "--il-max-exception-regions-per-body", 10_000),
                ParsePositiveInt(values, "--il-max-text", 4_096),
                ParsePositiveLong(values, "--il-max-work", 2_000_000)),
            IlRewriteEvidence: values.HasFlag("--il-rewrite-evidence"),
            IlRewriteBeforePaths: values.GetMany("--il-rewrite-before"),
            IlRewriteAfterPaths: values.GetMany("--il-rewrite-after"),
            IlRewriteLimits: new IlRewriteLimits(
                ParsePositiveInt(values, "--il-max-rewrite-pairs", 16)),
            IlRewritePdbEvidence: values.HasFlag("--il-rewrite-pdb-evidence"),
            IlRewriteBeforePdbPaths: values.GetMany("--il-rewrite-pdb-before"),
            IlRewriteAfterPdbPaths: values.GetMany("--il-rewrite-pdb-after"),
            IlRewritePdbLimits: new IlRewritePdbLimits(
                ParsePositiveLong(values, "--il-rewrite-pdb-max-file-bytes", 67_108_864),
                ParsePositiveInt(values, "--il-rewrite-pdb-max-documents", 50_000),
                ParsePositiveInt(values, "--il-rewrite-pdb-max-methods", 250_000),
                ParsePositiveInt(values, "--il-rewrite-pdb-max-sequence-points", 1_000_000),
                ParsePositiveInt(values, "--il-rewrite-pdb-max-text", 4_096),
                ParsePositiveLong(values, "--il-rewrite-pdb-max-work", 1_500_000)),
            WebFormsPublishReceiptPath: values.GetValueOrDefault("--webforms-publish-receipt"),
            ExactSourceScope: values.HasFlag("--exact-source-scope"),
            ExactSourceMaxFiles: ParsePositiveInt(values, "--exact-source-max-files", 256),
            ExactSourceMaxBytes: ParsePositiveLong(values, "--exact-source-max-bytes", 67_108_864),
            WebFormsPublishedRootPath: values.GetValueOrDefault("--webforms-published-root"),
            WebFormsPublishSourceRelativeBase: values.GetValueOrDefault("--webforms-publish-source-base"))
        {
            IlLifecycleRoots = values.GetMany("--il-lifecycle-root"),
            IlOpaqueRootInitializers = values.HasFlag("--il-opaque-root-initializers"),
            IlExternalTraceBoundary = values.HasFlag("--il-external-trace-boundary"),
            IlCompiledScalarBoundary = values.HasFlag("--il-compiled-scalar-boundary"),
            IlInfoMessageBoundary = values.HasFlag("--il-info-message-boundary"),
            CompiledOnly = values.HasFlag("--compiled-only"),
            WebFormsIisMount = values.GetMany("--webforms-iis-mount") switch
            {
                [] => null,
                [var mapping] => WebFormsIisMount.Parse(mapping),
                _ => throw new ArgumentException("Specify only one --webforms-iis-mount.")
            },
            IndexDepsJson = values.HasFlag("--index-deps-json"),
            IndexCiProducers = values.HasFlag("--index-ci-producers"),
            CiHintWorkflows = ReadCiHintsOption(values),
            CiHintConfigurations = ReadCiHintsEntries(values)?.Where(entry => entry.Configuration is not null)
                .GroupBy(entry => entry.Uses, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Configuration!, StringComparer.Ordinal),
            WebFormsVbImportContextPath = values.GetValueOrDefault("--webforms-vb-import-context"),
            VisualBasicCompilationContextPath = values.GetValueOrDefault("--vb-compilation-context")
        };
        var receiptRecorder = new ScanReceiptRecorder(
            scanOptions,
            sqlValidationSummaryPaths.Append(sqlValidationAsOf?.ToString("O") ?? string.Empty));
        string fullOutputPath;
        try
        {
            fullOutputPath = Path.GetFullPath(outputPath);
            ScanOutputTransaction.ValidateProtectedRoot(fullOutputPath, repoPath);
        }
        catch (Exception)
        {
            await error.WriteLineAsync("error: output-path-invalid");
            return 1;
        }
        ScanDiagnosticProgress? diagnosticBinding;
        try { diagnosticBinding = ScanDiagnosticProgress.Create(values.GetValueOrDefault("--diagnostic-progress"), repoPath, fullOutputPath, scanOptions); }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        { await error.WriteLineAsync("error: scan-diagnostic-progress-invalid"); return 1; }
        using var diagnosticScope = diagnosticBinding;
        ScanResult result;
        var progress = ScanProgressAmbient.Current;
        try
        {
            result = ScanEngine.Scan(scanOptions, receiptRecorder, cancellationToken, progress);
        }
        catch (Exception ex)
        {
            receiptRecorder.Complete(
                ex is OperationCanceledException ? "cancelled" : ex is TimeoutException ? "timed-out" : "failed",
                "unknown");
            if (receiptRecorder.CanWriteAuthoritativeReceipt
                && ScanOutputTransaction.CanWriteFailureReceipt(fullOutputPath, repoPath))
            {
                try
                {
                    await ScanExecutionReceiptWriter.WriteAsync(
                        Path.Combine(fullOutputPath, "scan-receipt.json"),
                        receiptRecorder.CreateReceipt(),
                        CancellationToken.None);
                }
                catch
                {
                    // The original categorical scan failure remains authoritative.
                    // Receipt-write failure must not expose a second raw exception.
                }
            }
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
                throw;
            await error.WriteLineAsync(FormatScanError(ex));
            return 1;
        }
        try
        {
            progress?.StartStage(ScanProgressReporter.ScanOperation, ScanProgressStages.ArtifactWrite);
            using (var receiptOperation = receiptRecorder.StartStage("artifact-write", "output-directory-prepare", result.Manifest.AnalysisLevel, "occurred", "completed"))
            {
                await RunReceiptStageAsync(receiptOperation, () =>
                {
                    ScanOutputTransaction.ValidateTarget(fullOutputPath, repoPath);
                    receiptOperation.Complete("succeeded", result.Manifest.AnalysisLevel, "output-directory-prepared");
                    return Task.CompletedTask;
                });
            }
            await ScanOutputTransaction.WriteAsync(fullOutputPath, repoPath, async artifactOutputPath =>
            {
                var logsPath = Path.Combine(artifactOutputPath, "logs");
                Directory.CreateDirectory(logsPath);

                using (var receiptOperation = receiptRecorder.StartStage("artifact-write", "manifest-write", result.Manifest.AnalysisLevel, "occurred", "completed"))
                {
                    await RunReceiptStageAsync(receiptOperation, async () =>
                    {
                        using var operation = TraceMapDiagnostics.StartPhase("scan", TraceMapDiagnosticPhases.ManifestWrite, cancellationToken);
                        await ManifestWriter.WriteAsync(Path.Combine(artifactOutputPath, "scan-manifest.json"), result.Manifest, cancellationToken);
                        operation.Complete(TraceMapDiagnosticOutcome.Succeeded);
                        receiptOperation.Complete("succeeded", result.Manifest.AnalysisLevel, "manifest-written");
                    });
                }
                if (retainSnapshot)
                {
                    using var retainedOperation = receiptRecorder.StartStage("artifact-write", "source-snapshot-retention",
                        result.Manifest.AnalysisLevel, "occurred", "completed");
                    await RunReceiptStageAsync(retainedOperation, async () =>
                    {
                        await SourceSnapshotRetention.WriteAsync(artifactOutputPath, repoPath, result,
                            snapshotMaxFiles, snapshotMaxSourceBytes, snapshotMaxRosterBytes, cancellationToken);
                        retainedOperation.Complete("succeeded", result.Manifest.AnalysisLevel, "source-snapshot-roster-retained");
                    });
                }
                using (var receiptOperation = receiptRecorder.StartStage("artifact-write", "facts-write", result.Manifest.AnalysisLevel, "occurred", "completed"))
                {
                    await RunReceiptStageAsync(receiptOperation, async () =>
                    {
                        using var operation = TraceMapDiagnostics.StartPhase("scan", TraceMapDiagnosticPhases.FactsWrite, cancellationToken);
                        await JsonlFactWriter.WriteAsync(Path.Combine(artifactOutputPath, "facts.ndjson"), result.Facts, cancellationToken);
                        operation.RecordItems(result.Facts.Count);
                        operation.Complete(TraceMapDiagnosticOutcome.Succeeded);
                        receiptOperation.Complete("succeeded", result.Manifest.AnalysisLevel, "facts-written", supportingFactIds: result.Facts.Select(fact => fact.FactId));
                    });
                }
                using (var receiptOperation = receiptRecorder.StartStage("artifact-write", "index-write", result.Manifest.AnalysisLevel, "occurred", "completed"))
                {
                    await RunReceiptStageAsync(receiptOperation, () =>
                    {
                        using var operation = TraceMapDiagnostics.StartPhase("scan", TraceMapDiagnosticPhases.IndexWrite, cancellationToken);
                        SqliteIndexWriter.Write(Path.Combine(artifactOutputPath, "index.sqlite"), result.Manifest, result.Facts);
                        operation.RecordItems(result.Facts.Count);
                        operation.Complete(TraceMapDiagnosticOutcome.Succeeded);
                        receiptOperation.Complete("succeeded", result.Manifest.AnalysisLevel, "index-written");
                        return Task.CompletedTask;
                    });
                }
                using (var receiptOperation = receiptRecorder.StartStage("artifact-write", "report-write", result.Manifest.AnalysisLevel, "occurred", "completed"))
                {
                    await RunReceiptStageAsync(receiptOperation, async () =>
                    {
                        using var operation = TraceMapDiagnostics.StartPhase("scan", TraceMapDiagnosticPhases.ReportWrite, cancellationToken);
                        var staticPacket = SqlRunbookPacketBuilder.Build(result);
                        var validationComposition = await SqlValidationSummaryReader.ReadAsync(
                            sqlValidationSummaryPaths,
                            [SqlRunbookPacketBuilder.ValidationExpectedSource(result, staticPacket, evaluatedAt: sqlValidationAsOf)],
                            cancellationToken);
                        var packetCandidate = SqlRunbookPacketBuilder.Build(result, validationComposition);
                        await MarkdownReportWriter.WriteAsync(Path.Combine(artifactOutputPath, "report.md"), result, packetCandidate, cancellationToken);
                        if (SqlRunbookPacketBuilder.HasMeaningfulContent(packetCandidate))
                            await SqlRunbookPacketWriter.WriteAsync(artifactOutputPath, packetCandidate, cancellationToken);
                        operation.Complete(validationComposition.Gaps.Count > 0
                            ? TraceMapDiagnosticOutcome.Partial
                            : TraceMapDiagnosticOutcome.Succeeded);
                        receiptOperation.Complete(
                            validationComposition.Gaps.Count > 0 ? "partial" : "succeeded",
                            result.Manifest.AnalysisLevel,
                            "report-written",
                            retryability: validationComposition.Gaps.Count > 0 ? "retry-after-input-correction" : "not-required",
                            nextAction: validationComposition.Gaps.Count > 0 ? "review-validation-gaps" : "continue",
                            supportingGapIds: validationComposition.Gaps.Select(gap => gap.GapId));
                        if (validationComposition.Gaps.Count > 0)
                            receiptRecorder.MarkPartial(result.Manifest.AnalysisLevel, validationComposition.Gaps.Select(gap => gap.GapId));
                    });
                }
                using (var receiptOperation = receiptRecorder.StartStage("artifact-write", "analyzer-log-write", result.Manifest.AnalysisLevel, "occurred", "completed"))
                {
                    await RunReceiptStageAsync(receiptOperation, async () =>
                    {
                        using var operation = TraceMapDiagnostics.StartPhase("scan", TraceMapDiagnosticPhases.AnalyzerLogWrite, cancellationToken);
                        await WriteAnalyzerLogAsync(Path.Combine(logsPath, "analyzer.log"), result, cancellationToken);
                        operation.Complete(TraceMapDiagnosticOutcome.Succeeded);
                        receiptOperation.Complete("succeeded", result.Manifest.AnalysisLevel, "analyzer-log-written");
                    });
                }

                if (receiptRecorder.CanWriteAuthoritativeReceipt)
                {
                    await WriteFinalScanReceiptAsync(
                        Path.Combine(artifactOutputPath, "scan-receipt.json"),
                        receiptRecorder,
                        result.Manifest.AnalysisLevel,
                        cancellationToken);
                }
            });
            progress?.FinishStage(
                ScanProgressReporter.ScanOperation,
                ScanProgressStages.ArtifactWrite,
                "completed",
                counts: new Dictionary<string, long> { ["facts"] = result.Facts.Count });
            progress?.Emit(
                ScanProgressReporter.ScanOperation,
                ScanProgressStages.ScanPublication,
                "completed");
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException)
            {
                progress?.FailActiveStage(ScanProgressReporter.ScanOperation, "ARTIFACT_WRITE_FAILED");
            }

            receiptRecorder.Complete(
                ex is OperationCanceledException ? "cancelled" : ex is TimeoutException ? "timed-out" : "failed",
                result.Manifest.AnalysisLevel,
                result.Facts.Select(fact => fact.FactId),
                result.Facts.Where(fact => fact.FactType == FactTypes.AnalysisGap).Select(fact => fact.FactId));
            try
            {
                if (!ScanOutputTransaction.HasCompleteOutput(fullOutputPath)
                    && ScanOutputTransaction.CanWriteFailureReceipt(fullOutputPath, repoPath))
                {
                    await ScanExecutionReceiptWriter.WriteAsync(
                        Path.Combine(fullOutputPath, "scan-receipt.json"),
                        receiptRecorder.CreateReceipt(),
                        CancellationToken.None);
                }
            }
            catch
            {
                // Preserve the categorical artifact failure without exposing a
                // secondary writer exception or protected output path.
            }
            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
                throw;
            await error.WriteLineAsync($"error: {(ex is SourceSnapshotRetentionException retainedFailure
                ? retainedFailure.Message : ScanReceiptRecorder.ClassifyOutputFailure(ex))}");
            return 1;
        }

        await output.WriteLineAsync($"TraceMap scan completed: {fullOutputPath}");
        await output.WriteLineAsync($"Facts written: {result.Facts.Count}");
        await output.WriteLineAsync($"Analysis level: {result.Manifest.AnalysisLevel}");
        return 0;
    }

    private static string SafeScanError(Exception exception) =>
        exception is ArgumentException argument
        && argument.Message.StartsWith("--binlog", StringComparison.Ordinal)
            ? argument.Message
            : exception is InvalidOperationException scopeError
                && scopeError.Message is "ExactSourceScopeInvalidOptions"
                    or "ExactSourceScopeInvalidPath"
                    or "ExactSourceScopeInventoryMismatch"
                    or "ExactSourceScopeLimitExceeded"
                    or "ExactSourceScopeEnumerationLimitExceeded"
                    ? scopeError.Message
                    : ScanReceiptRecorder.ClassifyFailure(exception);

    // categorical error line for the scan command; appends up to three differing
    // input paths when the snapshot guard knows them (Data["details"], relative paths only)
    internal static string FormatScanError(Exception exception)
    {
        var categorical = SafeScanError(exception);
        var snapshotDetail = SourceSnapshotException.Describe(exception);
        return snapshotDetail is null
            ? $"error: {categorical}"
            : $"error: {categorical} ({snapshotDetail})";
    }

    private static async Task RunReceiptStageAsync(ScanReceiptOperation operation, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            operation.FailOutput(ex, "stage-started");
            throw;
        }
    }

    internal static async Task WriteFinalScanReceiptAsync(
        string path,
        ScanReceiptRecorder recorder,
        string coverage,
        CancellationToken cancellationToken,
        Func<string, ScanExecutionReceipt, CancellationToken, Task>? writer = null)
    {
        writer ??= ScanExecutionReceiptWriter.WriteAsync;
        try
        {
            await writer(path, recorder.CreateReceipt(), cancellationToken);
        }
        catch (Exception ex)
        {
            using var operation = recorder.StartStage("artifact-write", "receipt-write", coverage, "occurred", "unknown");
            operation.FailOutput(ex, "analyzer-log-written", "unknown");
            throw;
        }
    }

    private static async Task<int> RunReportAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: report requires --index <path>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: report requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: report --format must be markdown or json.");
            return 1;
        }

        CombinedDependencyReportResult result;
        using (var reportOperation = TraceMapDiagnostics.StartPhase("report", TraceMapDiagnosticPhases.CombinedReport, cancellationToken))
        {
            result = await CombinedDependencyReporter.WriteAsync(
                new CombinedDependencyReportOptions(indexPath, outputPath, format),
                cancellationToken);
            reportOperation.RecordItems(result.Report.Summary.FactCount);
            reportOperation.Complete(TraceMapDiagnosticOutcome.Succeeded);
        }

        await output.WriteLineAsync($"TraceMap report completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Sources: {result.Report.Summary.SourceCount}");
        await output.WriteLineAsync($"Facts: {result.Report.Summary.FactCount}");
        await output.WriteLineAsync($"Dependency edges: {result.Report.Summary.DependencyEdgeCount}");
        await output.WriteLineAsync($"Endpoint findings: {result.Report.Summary.EndpointFindingCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return 0;
    }

    private static async Task<int> RunDatabaseDesignReviewAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: database-design-review requires --index <index.sqlite|combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: database-design-review requires --out <path>.");
            return 1;
        }

        var result = await DatabaseDesignReviewReporter.WriteAsync(
            new DatabaseDesignReviewOptions(
                indexPath,
                outputPath,
                values.GetValueOrDefault("--format") ?? "markdown",
                ParsePositiveInt(values, "--max-objects", 500),
                ParsePositiveInt(values, "--max-evidence", 2000),
                ParsePositiveInt(values, "--max-route-references", 500),
                ParsePositiveInt(values, "--max-gaps", 1000)),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap database design review completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Coverage: {result.Report.Coverage}");
        await output.WriteLineAsync($"Tables: {result.Report.Summary.TableCount}");
        await output.WriteLineAsync($"Query references: {result.Report.Summary.QueryReferenceCount}");
        await output.WriteLineAsync($"Route references: {result.Report.Summary.RouteReferenceCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        return 0;
    }

    private static async Task<int> RunWebFormsModernizationAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        string[] supportedOptions =
        [
            "--index", "--out", "--surface-list", "--max-surfaces", "--max-event-chains", "--max-candidates",
            "--max-gaps", "--max-depth", "--max-paths", "--max-boundaries", "--max-identity-state", "--max-batch-data-movement",
            "--max-input-facts", "--max-input-edges", "--max-input-text-bytes", "--max-traversal-work"
        ];
        var unknownOptions = values.Keys.Except(supportedOptions, StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
        if (unknownOptions.Length > 0)
        {
            await error.WriteLineAsync($"error: unsupported webforms-modernization option(s): {string.Join(", ", unknownOptions)}.");
            return 1;
        }
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: webforms-modernization requires --index <index.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: webforms-modernization requires --out <directory>.");
            return 1;
        }

        var result = await WebFormsModernizationPacketReporter.WriteAsync(new(
            indexPath,
            outputPath,
            ParsePositiveInt(values, "--max-surfaces", 1_000),
            ParsePositiveInt(values, "--max-event-chains", 1_000),
            ParsePositiveInt(values, "--max-candidates", 1_000),
            ParsePositiveInt(values, "--max-gaps", 1_000),
            ParsePositiveInt(values, "--max-depth", 8),
            ParsePositiveInt(values, "--max-paths", 1_000),
            ParsePositiveInt(values, "--max-boundaries", 1_000),
            ParsePositiveInt(values, "--max-identity-state", 1_000),
            ParsePositiveInt(values, "--max-batch-data-movement", 1_000),
            ParsePositiveInt(values, "--max-input-facts", 250_000),
            ParsePositiveInt(values, "--max-input-edges", 250_000),
            ParsePositiveInt(values, "--max-input-text-bytes", 128 * 1024 * 1024),
            values.GetValueOrDefault("--surface-list"),
            ParsePositiveInt(values, "--max-traversal-work", 100_000)), cancellationToken);
        await output.WriteLineAsync($"TraceMap Web Forms modernization packet completed: {result.JsonPath}");
        await output.WriteLineAsync($"Sources: {result.Packet.Sources.Count}");
        foreach (var source in result.Packet.Sources)
        {
            await output.WriteLineAsync($"Source repository: {source.RepositoryId}; commit SHA: {source.CommitSha}; scan: {source.ScanId}");
        }
        await output.WriteLineAsync($"Coverage: {result.Packet.Coverage}");
        await output.WriteLineAsync($"Surfaces: {result.Packet.Summary.SurfaceCount}");
        await output.WriteLineAsync($"Event chains: {result.Packet.Summary.EventChainCount}");
        await output.WriteLineAsync($"Downstream boundaries: {result.Packet.Summary.DownstreamBoundaryCount}");
        await output.WriteLineAsync($"Identity/state declarations: {result.Packet.Summary.IdentityStateCount}");
        await output.WriteLineAsync($"Batch/data-movement declarations: {result.Packet.Summary.BatchDataMovementCount}");
        if (result.Packet.SurfaceSelection is not null)
            await output.WriteLineAsync($"Requested pages: {result.Packet.SurfaceSelection.RequestedCount}; matched: {result.Packet.SurfaceSelection.MatchedCount}; unmatched: {result.Packet.SurfaceSelection.UnmatchedCount}; ambiguous: {result.Packet.SurfaceSelection.AmbiguousCount}; unavailable: {result.Packet.SurfaceSelection.UnavailableCount}");
        await output.WriteLineAsync($"Gaps: {result.Packet.Summary.GapCount}");
        return 0;
    }

    private static async Task<int> RunPathsAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args, "--include-legacy-roots", "--exact-from-symbol");
        if (values.HasFlag("--exact-from-symbol") && !values.TryGetValue("--from-symbol", out _))
        {
            await error.WriteLineAsync("error: paths --exact-from-symbol requires --from-symbol.");
            return 1;
        }
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: paths requires --index <combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: paths requires --out <path>.");
            return 1;
        }

        foreach (var unsupported in new[] { "--to-endpoint", "--to-source", "--to-symbol" })
        {
            if (values.TryGetValue(unsupported, out _))
            {
                await error.WriteLineAsync($"error: paths {unsupported} is not supported in v1.");
                return 1;
            }
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: paths --format must be markdown or json.");
            return 1;
        }

        var result = await CombinedDependencyPathReporter.WriteAsync(
            new CombinedDependencyPathOptions(
                IndexPath: indexPath,
                OutputPath: outputPath,
                Format: format,
                FromEndpoint: values.GetValueOrDefault("--from-endpoint"),
                FromSymbol: values.GetValueOrDefault("--from-symbol"),
                FromSource: values.GetValueOrDefault("--from-source"),
                FromWebFormsEvent: values.GetValueOrDefault("--from-webforms-event"),
                ToSurface: values.GetValueOrDefault("--to-surface"),
                SurfaceName: values.GetValueOrDefault("--surface-name"),
                SourcePair: values.GetValueOrDefault("--source-pair"),
                Classification: values.GetValueOrDefault("--classification"),
                View: values.GetValueOrDefault("--view"),
                IncludeLegacyRoots: values.HasFlag("--include-legacy-roots"),
                MaxDepth: ParsePositiveInt(values, "--max-depth", 8),
                MaxPaths: ParsePositiveInt(values, "--max-paths", 100),
                MaxFrontier: ParsePositiveInt(values, "--max-frontier", 10000),
                MessageDirection: values.GetValueOrDefault("--message-direction"))
            { ExactFromSymbol = values.HasFlag("--exact-from-symbol") },
            cancellationToken);

        await output.WriteLineAsync($"TraceMap paths completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Sources: {result.Report.Summary.SourceCount}");
        await output.WriteLineAsync($"Graph nodes: {result.Report.Summary.GraphNodeCount}");
        await output.WriteLineAsync($"Graph edges: {result.Report.Summary.GraphEdgeCount}");
        await output.WriteLineAsync($"Paths: {result.Report.Summary.PathCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return 0;
    }

    private static async Task<int> RunRouteFlowAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: route-flow requires --index <combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: route-flow requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: route-flow --format must be markdown or json.");
            return 1;
        }

        var result = await CombinedRouteFlowReporter.WriteAsync(
            new CombinedRouteFlowOptions(
                indexPath,
                outputPath,
                format,
                values.GetValueOrDefault("--route"),
                values.GetValueOrDefault("--client-call"),
                values.GetValueOrDefault("--from-endpoint"),
                values.GetValueOrDefault("--from-webforms-event"),
                values.GetValueOrDefault("--from-symbol"),
                values.GetValueOrDefault("--from-source"),
                values.GetValueOrDefault("--to-surface"),
                values.GetValueOrDefault("--surface-name"),
                values.GetValueOrDefault("--classification"),
                ParsePositiveInt(values, "--max-depth", 8),
                ParsePositiveInt(values, "--max-paths", 100),
                ParsePositiveInt(values, "--max-frontier", 10000),
                ParsePositiveInt(values, "--max-logic-rows", 200),
                ParsePositiveInt(values, "--max-gaps", 1000),
                values.HasFlag("--exit-code")),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap route-flow completed: {CombinedReportHelpers.SafePath(result.MarkdownPath ?? result.JsonPath ?? outputPath)}");
        await output.WriteLineAsync($"Classification: {result.Report.Summary.Classification}");
        await output.WriteLineAsync($"Entry evidence: {result.Report.Summary.EntryEvidenceCount}");
        await output.WriteLineAsync($"Static flow rows: {result.Report.Summary.FlowRowCount}");
        await output.WriteLineAsync($"Business/data logic rows: {result.Report.Summary.LogicRowCount}");
        await output.WriteLineAsync($"Dependency surfaces: {result.Report.Summary.DependencySurfaceCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return values.HasFlag("--exit-code") && result.ExitCodeWouldBeNonZero ? 1 : 0;
    }

    private static async Task<int> RunPropertyFlowAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: property-flow requires --index <combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--property", out var propertySelector) || string.IsNullOrWhiteSpace(propertySelector))
        {
            await error.WriteLineAsync("error: property-flow requires --property <selector>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: property-flow requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: property-flow --format must be markdown or json.");
            return 1;
        }

        var result = await PropertyFlowReporter.WriteAsync(
            new PropertyFlowOptions(
                indexPath,
                outputPath,
                propertySelector,
                format,
                values.GetValueOrDefault("--source"),
                values.GetValueOrDefault("--framework") ?? "any",
                ParsePositiveInt(values, "--max-roots", 25),
                ParsePositiveInt(values, "--max-depth", 10),
                ParsePositiveInt(values, "--max-paths", 100),
                ParsePositiveInt(values, "--max-frontier", 10000),
                ParsePositiveInt(values, "--max-inventory", 1000),
                ParsePositiveInt(values, "--max-gaps", 1000),
                values.GetValueOrDefault("--observed-evidence")),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap property-flow completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Selected roots: {result.Report.Summary.SelectedRootCount} of {result.Report.Summary.TotalCandidateCount}");
        await output.WriteLineAsync($"Paths: {result.Report.Summary.PathCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Truncated: {result.Report.Summary.Truncated}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return 0;
    }

    private static async Task<int> RunDiffAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--before", out var beforePath) || string.IsNullOrWhiteSpace(beforePath))
        {
            await error.WriteLineAsync("error: diff requires --before <combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--after", out var afterPath) || string.IsNullOrWhiteSpace(afterPath))
        {
            await error.WriteLineAsync("error: diff requires --after <combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: diff requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: diff --format must be markdown or json.");
            return 1;
        }

        var result = await CombinedDependencyDiffer.WriteAsync(
            new CombinedDependencyDiffOptions(
                beforePath,
                afterPath,
                outputPath,
                format,
                values.GetValueOrDefault("--scope"),
                values.HasFlag("--include-paths"),
                values.HasFlag("--allow-identity-mismatch"),
                values.HasFlag("--exit-code"),
                values.GetValueOrDefault("--source"),
                values.GetValueOrDefault("--endpoint"),
                values.GetValueOrDefault("--surface"),
                values.GetValueOrDefault("--surface-name"),
                ParsePositiveInt(values, "--max-depth", 8),
                ParsePositiveInt(values, "--max-paths", 100),
                ParsePositiveInt(values, "--max-frontier", 10000),
                ParsePositiveInt(values, "--max-diff-rows", 1000),
                ParsePositiveInt(values, "--max-gaps", 1000)),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap diff completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Source diffs: {result.Report.Summary.SourceDiffCount}");
        await output.WriteLineAsync($"Coverage diffs: {result.Report.Summary.CoverageDiffCount}");
        await output.WriteLineAsync($"Endpoint diffs: {result.Report.Summary.EndpointDiffCount}");
        await output.WriteLineAsync($"Surface diffs: {result.Report.Summary.SurfaceDiffCount}");
        await output.WriteLineAsync($"Edge diffs: {result.Report.Summary.EdgeDiffCount}");
        await output.WriteLineAsync($"Path diffs: {result.Report.Summary.PathDiffCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return values.HasFlag("--exit-code") && result.HasDiffs ? 1 : 0;
    }

    private static async Task<int> RunSnapshotDiffAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--before", out var beforePath) || string.IsNullOrWhiteSpace(beforePath))
        {
            await error.WriteLineAsync("error: snapshot-diff requires --before <index.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--after", out var afterPath) || string.IsNullOrWhiteSpace(afterPath))
        {
            await error.WriteLineAsync("error: snapshot-diff requires --after <index.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: snapshot-diff requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: snapshot-diff --format must be markdown or json.");
            return 1;
        }

        var result = await SnapshotDiffReporter.WriteAsync(
            new SnapshotDiffOptions(
                beforePath,
                afterPath,
                outputPath,
                format,
                values.GetValueOrDefault("--scope"),
                values.HasFlag("--include-paths"),
                values.HasFlag("--allow-identity-mismatch"),
                values.HasFlag("--exit-code"),
                values.GetValueOrDefault("--source"),
                values.GetValueOrDefault("--endpoint"),
                values.GetValueOrDefault("--surface"),
                values.GetValueOrDefault("--surface-name"),
                ParsePositiveInt(values, "--max-depth", 8),
                ParsePositiveInt(values, "--max-paths", 100),
                ParsePositiveInt(values, "--max-frontier", 10000),
                ParsePositiveInt(values, "--max-diff-rows", 1000),
                ParsePositiveInt(values, "--max-gaps", 1000)),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap snapshot-diff completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Sources: {result.Report.Summary.SourceCount}");
        await output.WriteLineAsync($"Source diffs: {result.Report.Summary.SourceDiffCount}");
        await output.WriteLineAsync($"Coverage diffs: {result.Report.Summary.CoverageDiffCount}");
        await output.WriteLineAsync($"Extractor diffs: {result.Report.Summary.ExtractorVersionDiffCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return values.HasFlag("--exit-code") && result.HasDiffs ? 1 : 0;
    }

    private static async Task<int> RunContractDiffAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--before", out var beforePath) || string.IsNullOrWhiteSpace(beforePath))
        {
            await error.WriteLineAsync("error: contract-diff requires --before <index.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--after", out var afterPath) || string.IsNullOrWhiteSpace(afterPath))
        {
            await error.WriteLineAsync("error: contract-diff requires --after <index.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: contract-diff requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: contract-diff --format must be markdown or json.");
            return 1;
        }

        var result = await ApiDtoContractDiffReporter.WriteAsync(
            new ApiDtoContractDiffOptions(
                beforePath,
                afterPath,
                outputPath,
                format,
                values.GetValueOrDefault("--scope"),
                values.GetValueOrDefault("--source"),
                values.GetValueOrDefault("--endpoint"),
                values.GetValueOrDefault("--type"),
                values.GetValueOrDefault("--property"),
                values.GetValueOrDefault("--change-kind"),
                ParsePositiveInt(values, "--max-diff-rows", 1000),
                ParsePositiveInt(values, "--max-evidence-rows", 500),
                ParsePositiveInt(values, "--max-gaps", 1000),
                values.HasFlag("--exit-code")),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap contract-diff completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Endpoint diffs: {result.Report.Summary.EndpointDiffCount}");
        await output.WriteLineAsync($"DTO type diffs: {result.Report.Summary.DtoTypeDiffCount}");
        await output.WriteLineAsync($"DTO property diffs: {result.Report.Summary.DtoPropertyDiffCount}");
        await output.WriteLineAsync($"Method diffs: {result.Report.Summary.MethodDiffCount}");
        await output.WriteLineAsync($"Request/response diffs: {result.Report.Summary.RequestResponseDiffCount}");
        await output.WriteLineAsync($"Route shape diffs: {result.Report.Summary.RouteShapeDiffCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return values.HasFlag("--exit-code") && result.HasActionableDiffs ? 1 : 0;
    }

    private static async Task<int> RunImpactAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--before", out var beforePath) || string.IsNullOrWhiteSpace(beforePath))
        {
            await error.WriteLineAsync("error: impact requires --before <combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--after", out var afterPath) || string.IsNullOrWhiteSpace(afterPath))
        {
            await error.WriteLineAsync("error: impact requires --after <combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: impact requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: impact --format must be markdown or json.");
            return 1;
        }

        var result = await CombinedChangeImpactReporter.WriteAsync(
            new CombinedChangeImpactOptions(
                beforePath,
                afterPath,
                outputPath,
                format,
                values.GetValueOrDefault("--scope"),
                values.HasFlag("--include-paths"),
                values.HasFlag("--allow-identity-mismatch"),
                values.HasFlag("--exit-code"),
                values.GetValueOrDefault("--source"),
                values.GetValueOrDefault("--endpoint"),
                values.GetValueOrDefault("--surface"),
                values.GetValueOrDefault("--surface-name"),
                ParsePositiveInt(values, "--max-impact-items", 100),
                ParsePositiveInt(values, "--max-paths-per-item", 5),
                ParsePositiveInt(values, "--max-path-queries", 50),
                ParsePositiveInt(values, "--max-depth", 8),
                ParsePositiveInt(values, "--max-frontier", 10000),
                ParsePositiveInt(values, "--max-gaps", 1000)),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap impact completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Diff rows considered: {result.Report.Summary.DiffCount}");
        await output.WriteLineAsync($"Impact items: {result.Report.Summary.ImpactItemCount}");
        await output.WriteLineAsync($"Endpoint impacts: {result.Report.Summary.EndpointImpactCount}");
        await output.WriteLineAsync($"Surface impacts: {result.Report.Summary.SurfaceImpactCount}");
        await output.WriteLineAsync($"Edge impacts: {result.Report.Summary.EdgeImpactCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return values.HasFlag("--exit-code") && result.HasImpactItems ? 1 : 0;
    }

    private static async Task<int> RunReverseAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: reverse requires --index <combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: reverse requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: reverse --format must be markdown or json.");
            return 1;
        }

        var result = await CombinedReverseReporter.WriteAsync(
            new CombinedReverseOptions(
                indexPath,
                outputPath,
                format,
                values.GetValueOrDefault("--source"),
                values.GetValueOrDefault("--surface"),
                values.GetValueOrDefault("--surface-name"),
                values.GetValueOrDefault("--to") ?? "endpoints",
                ParsePositiveInt(values, "--max-depth", 8),
                ParsePositiveInt(values, "--max-frontier", 10000),
                ParsePositiveInt(values, "--max-surfaces", 200),
                ParsePositiveInt(values, "--max-roots", 100),
                ParsePositiveInt(values, "--max-paths-per-root", 5),
                ParsePositiveInt(values, "--max-gaps", 1000),
                values.HasFlag("--exit-code"),
                values.GetValueOrDefault("--message-direction")),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap reverse completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Sources: {result.Report.Summary.SourceCount}");
        await output.WriteLineAsync($"Selected surfaces: {result.Report.Summary.SelectedSurfaceCount}");
        await output.WriteLineAsync($"Reverse roots: {result.Report.Summary.ReverseRootCount}");
        await output.WriteLineAsync($"Paths: {result.Report.Summary.PathCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return values.HasFlag("--exit-code") && result.HasReverseEvidence ? 1 : 0;
    }

    private static async Task<int> RunReverseImpactAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args, "--exclude-contained-members");
        var indexPath = LastRawOptionValue(args, "--index");
        if (string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: reverse-impact requires --index <index.sqlite>.");
            return 1;
        }

        var selector = LastRawOptionValue(args, "--selector");
        if (string.IsNullOrWhiteSpace(selector))
        {
            await error.WriteLineAsync("error: reverse-impact requires --selector <canonical-id-or-exact-display-name>.");
            return 1;
        }

        var depthText = LastRawOptionValue(args, "--depth");
        if (depthText is null
            || !int.TryParse(depthText, out var depth)
            || depth is < 1 or > 20)
        {
            await error.WriteLineAsync("error: reverse-impact requires --depth <1-20>.");
            return 1;
        }

        var outputPath = LastRawOptionValue(args, "--out");
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: reverse-impact requires --out <result.json>.");
            return 1;
        }

        var fullIndexPath = Path.GetFullPath(indexPath);
        var fullOutputPath = Path.GetFullPath(outputPath);
        if (string.Equals(fullIndexPath, fullOutputPath, StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: reverse-impact output must not replace the input index.");
            return 1;
        }

        if (FileSystemEntryExists(fullOutputPath))
        {
            await error.WriteLineAsync("error: reverse-impact output must be a new file and must not alias an existing artifact.");
            return 1;
        }

        ReverseImpactResult result;
        try
        {
            var relationshipFilters = ParseReverseImpactRelations(args);
            var artifact = await ReverseImpactArtifactReader.ReadAsync(
                fullIndexPath,
                ParseBoundedPositiveInt(
                    values,
                    "--max-input-facts",
                    ReverseImpactArtifactReader.DefaultMaxFacts,
                    ReverseImpactArtifactReader.MaximumFacts,
                    "InvalidInputFactLimit"),
                cancellationToken);
            result = ReverseImpactTraversal.Analyze(
                artifact.Facts,
                new ReverseImpactOptions(
                    selector,
                    depth,
                    relationshipFilters,
                    !values.HasFlag("--exclude-contained-members"),
                    ParseBoundedPositiveInt(values, "--max-traversal-states", ReverseImpactContract.DefaultMaxTraversalStates, ReverseImpactContract.MaximumLimit, "InvalidTraversalLimit"),
                    ParseBoundedPositiveInt(values, "--max-frontier", ReverseImpactContract.DefaultMaxFrontierSize, ReverseImpactContract.MaximumLimit, "InvalidTraversalLimit"),
                    ParseBoundedPositiveInt(values, "--max-results", ReverseImpactContract.DefaultMaxResults, ReverseImpactContract.MaximumLimit, "InvalidTraversalLimit")));

            var parent = Path.GetDirectoryName(fullOutputPath);
            if (string.IsNullOrWhiteSpace(parent))
            {
                throw new ReverseImpactInputException(
                    "ReverseImpactOutputPathInvalid",
                    "The reverse-impact output path is invalid.",
                    nameof(fullOutputPath));
            }

            await WriteNewFileAtomicallyAsync(
                fullOutputPath,
                JsonSerializer.Serialize(result, JsonOptions.Stable) + "\n",
                cancellationToken);
        }
        catch (ReverseImpactArtifactException exception)
        {
            await error.WriteLineAsync($"error: {exception.ErrorCode}.");
            return 1;
        }
        catch (ReverseImpactInputException exception)
        {
            await error.WriteLineAsync($"error: {exception.ErrorCode}.");
            return 1;
        }

        await output.WriteLineAsync($"TraceMap reverse-impact completed: {fullOutputPath}");
        await output.WriteLineAsync($"Resolution: {result.Resolution}");
        await output.WriteLineAsync($"Impacts: {result.Impacts.Count}");
        await output.WriteLineAsync($"Gaps: {result.Gaps.Count}");
        await output.WriteLineAsync($"Truncated: {result.Truncated.ToString().ToLowerInvariant()}");
        return 0;
    }

    private static async Task<int> RunReleaseReviewAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args, "--include-priority");
        if (!values.TryGetValue("--before", out var beforePath) || string.IsNullOrWhiteSpace(beforePath))
        {
            await error.WriteLineAsync("error: release-review requires --before <index.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--after", out var afterPath) || string.IsNullOrWhiteSpace(afterPath))
        {
            await error.WriteLineAsync("error: release-review requires --after <index.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: release-review requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: release-review --format must be markdown or json.");
            return 1;
        }

        var sqlValidationSummaryPaths = values.GetMany("--sql-validation-summary");
        var sqlValidationAsOf = ParseSqlValidationAsOf(values, sqlValidationSummaryPaths);

        var result = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(
                beforePath,
                afterPath,
                outputPath,
                format,
                values.GetValueOrDefault("--scope"),
                values.HasFlag("--include-paths"),
                values.HasFlag("--include-reverse"),
                values.HasFlag("--allow-identity-mismatch"),
                values.GetValueOrDefault("--source"),
                values.GetValueOrDefault("--endpoint"),
                values.GetValueOrDefault("--surface"),
                values.GetValueOrDefault("--surface-name"),
                values.GetValueOrDefault("--contract-delta"),
                values.GetValueOrDefault("--sql-schema-delta"),
                values.GetValueOrDefault("--package-delta"),
                ParsePositiveInt(values, "--max-findings", 100),
                ParsePositiveInt(values, "--max-surface-rows", 50),
                ParsePositiveInt(values, "--max-paths", 25),
                ParsePositiveInt(values, "--max-gaps", 1000),
                ParsePositiveInt(values, "--max-checklist-items", 50),
                values.HasFlag("--include-priority"),
                sqlValidationSummaryPaths,
                sqlValidationAsOf),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap release-review completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Mode: {result.Report.Mode}");
        await output.WriteLineAsync($"Rollup: {result.Report.Summary.RollupClassification}");
        await output.WriteLineAsync($"Top changed surfaces: {result.Report.Summary.TopChangedSurfaceCount}");
        await output.WriteLineAsync($"Contract findings: {result.Report.Summary.ContractFindingCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        return 0;
    }

    private static async Task<int> RunAccessReviewAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            await output.WriteLineAsync(AccessReviewHelp());
            return 0;
        }

        var subcommand = args[0].ToLowerInvariant();
        if (subcommand != "create")
        {
            await error.WriteLineAsync("error: access-review supports only the create subcommand.");
            return 1;
        }

        var values = ParseOptions(args.Skip(1).ToArray(), "--force");
        if (!values.TryGetValue("--scan-output", out var scanOutputPath) || string.IsNullOrWhiteSpace(scanOutputPath))
        {
            await error.WriteLineAsync("error: access-review create requires --scan-output <access-scan-directory>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: access-review create requires --out <bundle-directory>.");
            return 1;
        }

        var result = await AccessLocalReviewBundle.CreateAsync(
            new AccessLocalReviewBundleOptions(
                scanOutputPath,
                outputPath,
                values.HasFlag("--force"),
                ParsePositiveInt(values, "--max-findings", 1_000)),
            cancellationToken);

        await output.WriteLineAsync("TraceMap access-review create completed.");
        await output.WriteLineAsync($"Claim level: {result.Manifest.ClaimLevel}");
        await output.WriteLineAsync($"Access evidence status: {result.Manifest.AccessEvidenceStatus}");
        await output.WriteLineAsync($"Access findings: {result.Manifest.Counts.AccessFindingCount}");
        await output.WriteLineAsync($"Access gaps: {result.Manifest.Counts.AccessGapCount}");
        await output.WriteLineAsync($"Explorer evidence rows: {result.Manifest.Counts.ExplorerEvidenceRowCount}");
        await output.WriteLineAsync($"Files: {result.WrittenFiles.Count}");
        return 0;
    }

    private static async Task<int> RunPortfolioAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: portfolio requires --out <path>.");
            return 1;
        }

        if (values.HasFlag("--exit-code") || values.HasFlag("--allow-mixed-inputs") || values.HasFlag("--release-review"))
        {
            await error.WriteLineAsync("error: portfolio deferred v1 flag is not supported.");
            return 1;
        }

        var indexes = values.GetMany("--index");
        var labels = values.GetMany("--label");
        if (indexes.Count != labels.Count)
        {
            await error.WriteLineAsync("error: portfolio requires each --index to have exactly one --label.");
            return 1;
        }

        var inputs = indexes
            .Select((index, i) => new PortfolioInputSpec(labels[i], index))
            .ToArray();
        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: portfolio --format must be markdown or json.");
            return 1;
        }

        var result = await PortfolioReporter.WriteAsync(
            new PortfolioReportOptions(
                inputs,
                outputPath,
                format,
                values.GetValueOrDefault("--manifest"),
                values.GetValueOrDefault("--before-manifest"),
                values.GetValueOrDefault("--after-manifest"),
                values.GetValueOrDefault("--source"),
                values.GetValueOrDefault("--group"),
                values.GetValueOrDefault("--surface"),
                values.GetValueOrDefault("--surface-name"),
                values.HasFlag("--include-impact"),
                values.HasFlag("--include-paths"),
                values.HasFlag("--include-reverse"),
                ParsePositiveInt(values, "--max-sources", 200),
                ParsePositiveInt(values, "--max-surface-rows", 500),
                ParsePositiveInt(values, "--max-endpoint-findings", 500),
                ParsePositiveInt(values, "--max-shared-surfaces", 200),
                ParsePositiveInt(values, "--max-edge-rows", 500),
                ParsePositiveInt(values, "--max-diff-rows", 200),
                ParsePositiveInt(values, "--max-impact-items", 100),
                ParsePositiveInt(values, "--max-paths", 100),
                ParsePositiveInt(values, "--max-roots", 100),
                ParsePositiveInt(values, "--max-depth", 8),
                ParsePositiveInt(values, "--max-frontier", 10000),
                ParsePositiveInt(values, "--max-gaps", 1000)),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap portfolio completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Sources: {result.Report.Summary.SourceCount}");
        await output.WriteLineAsync($"Inputs: {result.Report.Summary.InputCount}");
        await output.WriteLineAsync($"Surfaces: {result.Report.Summary.SurfaceCount}");
        await output.WriteLineAsync($"Edges: {result.Report.Summary.EdgeCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.Summary.ReportCoverage}");
        return 0;
    }

    private static async Task<int> RunPackageImpactAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: package-impact requires --index <path>.");
            return 1;
        }

        if (!values.TryGetValue("--package-delta", out var packageDeltaPath) || string.IsNullOrWhiteSpace(packageDeltaPath))
        {
            await error.WriteLineAsync("error: package-impact requires --package-delta <path>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: package-impact requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("md", StringComparison.OrdinalIgnoreCase)
            && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: package-impact --format must be markdown or json.");
            return 1;
        }

        var result = await PackageUpgradeImpactReporter.WriteAsync(
            new PackageImpactOptions(
                indexPath,
                packageDeltaPath,
                outputPath,
                format,
                values.GetValueOrDefault("--source"),
                values.GetValueOrDefault("--package"),
                values.GetValueOrDefault("--ecosystem"),
                ParsePositiveInt(values, "--max-findings", 100),
                ParsePositiveInt(values, "--max-gaps", 1000),
                values.HasFlag("--exit-code")),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap package-impact completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Sources: {result.Report.Summary.SourceCount}");
        await output.WriteLineAsync($"Delta changes: {result.Report.Summary.SelectedChangeCount}");
        await output.WriteLineAsync($"Package evidence: {result.Report.Summary.PackageEvidenceCount}");
        await output.WriteLineAsync($"Findings: {result.Report.Summary.FindingCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return values.HasFlag("--exit-code") && result.HasFindings ? 1 : 0;
    }

    private static async Task<int> RunPackageDecisionAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        var supportedOptions = new HashSet<string>(StringComparer.Ordinal)
        {
            "--decision", "--index", "--label", "--manifest", "--before-manifest", "--after-manifest",
            "--advisory-profile", "--deployment-references", "--out", "--format", "--source", "--ecosystem",
            "--decision-id", "--classification", "--max-findings", "--max-gaps", "--as-of", "--max-depth",
            "--max-paths", "--max-frontier", "--max-roots", "--max-paths-per-root", "--include-paths",
            "--include-reverse", "--exit-code"
        };
        var unsupported = values.Keys.FirstOrDefault(key => !supportedOptions.Contains(key));
        if (unsupported is not null)
        {
            await error.WriteLineAsync($"error: package-decision does not support option {unsupported}.");
            return 1;
        }
        if (!values.TryGetValue("--decision", out var decisionPath) || string.IsNullOrWhiteSpace(decisionPath))
        {
            await error.WriteLineAsync("error: package-decision requires --decision <path>.");
            return 1;
        }
        var indexes = values.GetMany("--index");
        var labels = values.GetMany("--label");
        var manifestPath = values.GetValueOrDefault("--manifest");
        var beforeManifestPath = values.GetValueOrDefault("--before-manifest");
        var afterManifestPath = values.GetValueOrDefault("--after-manifest");
        var advisoryProfilePath = values.GetValueOrDefault("--advisory-profile");
        var deploymentReferencesPath = values.GetValueOrDefault("--deployment-references");
        var comparisonRequested = !string.IsNullOrWhiteSpace(beforeManifestPath) || !string.IsNullOrWhiteSpace(afterManifestPath);
        if (comparisonRequested && (string.IsNullOrWhiteSpace(beforeManifestPath) || string.IsNullOrWhiteSpace(afterManifestPath)))
        {
            await error.WriteLineAsync("error: package-decision requires --before-manifest and --after-manifest together.");
            return 1;
        }
        if (indexes.Count == 0 && string.IsNullOrWhiteSpace(manifestPath) && !comparisonRequested)
        {
            await error.WriteLineAsync("error: package-decision requires --index <path> or --manifest <portfolio.json>.");
            return 1;
        }
        if (!string.IsNullOrWhiteSpace(manifestPath) && indexes.Count > 0)
        {
            await error.WriteLineAsync("error: package-decision --manifest cannot be mixed with --index.");
            return 1;
        }
        if (comparisonRequested && (indexes.Count > 0 || !string.IsNullOrWhiteSpace(manifestPath)))
        {
            await error.WriteLineAsync("error: package-decision --before-manifest/--after-manifest cannot be mixed with --index or --manifest.");
            return 1;
        }
        if (indexes.Count > 1 && labels.Count != indexes.Count || labels.Count > 0 && labels.Count != indexes.Count)
        {
            await error.WriteLineAsync("error: package-decision requires one --label for each --index.");
            return 1;
        }
        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: package-decision requires --out <path>.");
            return 1;
        }
        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase) && !format.Equals("md", StringComparison.OrdinalIgnoreCase) && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: package-decision --format must be markdown or json.");
            return 1;
        }
        var result = await PackageDecisionCorrelationReporter.WriteAsync(new PackageDecisionOptions(
            decisionPath,
            indexes.FirstOrDefault() ?? string.Empty,
            outputPath,
            format,
            values.GetValueOrDefault("--source"),
            values.GetValueOrDefault("--ecosystem"),
            values.GetValueOrDefault("--decision-id"),
            values.GetValueOrDefault("--classification"),
            ParsePositiveInt(values, "--max-findings", 200),
            ParsePositiveInt(values, "--max-gaps", 1000),
            values.HasFlag("--exit-code"),
            values.GetValueOrDefault("--as-of"),
            indexes,
            labels,
            manifestPath,
            values.HasFlag("--include-paths"),
            values.HasFlag("--include-reverse"),
            ParsePositiveInt(values, "--max-depth", 8),
            ParsePositiveInt(values, "--max-paths", 100),
            ParsePositiveInt(values, "--max-frontier", 10000),
            ParsePositiveInt(values, "--max-roots", 100),
            ParsePositiveInt(values, "--max-paths-per-root", 5),
            beforeManifestPath,
            afterManifestPath,
            advisoryProfilePath,
            deploymentReferencesPath), cancellationToken);
        await output.WriteLineAsync($"TraceMap package-decision completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Exact matches: {result.Report.Summary.ExactCount}");
        await output.WriteLineAsync($"Possible matches: {result.Report.Summary.PossibleCount}");
        await output.WriteLineAsync($"Gaps: {result.Report.Summary.GapCount}");
        return values.HasFlag("--exit-code") && result.ExitCodeTriggered ? 1 : 0;
    }

    private static async Task<int> RunVaultAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            await output.WriteLineAsync(VaultHelp());
            return 0;
        }

        var subcommand = args[0].ToLowerInvariant();
        if (subcommand != "export")
        {
            await error.WriteLineAsync("error: vault supports only the export subcommand.");
            return 1;
        }

        var values = ParseOptions(args.Skip(1).ToArray(), "--dry-run", "--force");
        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: vault export requires --out <vault-output>.");
            return 1;
        }

        var format = values.GetMany("--format").Count == 0
            ? "markdown,json"
            : string.Join(',', values.GetMany("--format"));
        var result = await VaultExporter.ExportAsync(
            new VaultExportOptions(
                values.GetValueOrDefault("--combined-index"),
                outputPath,
                values.GetMany("--paths-report"),
                values.GetMany("--reverse-report"),
                values.GetValueOrDefault("--source-claim-catalog"),
                values.GetValueOrDefault("--minimum-claim-level"),
                values.GetValueOrDefault("--date"),
                format,
                values.HasFlag("--dry-run"),
                values.HasFlag("--force"),
                values.GetMany("--property-flow-report")),
            cancellationToken);

        await output.WriteLineAsync(values.HasFlag("--dry-run")
            ? $"TraceMap vault export dry run: {Path.GetFullPath(outputPath)}"
            : $"TraceMap vault export completed: {Path.GetFullPath(outputPath)}");
        await output.WriteLineAsync($"Classification: {result.Graph.Classification}");
        await output.WriteLineAsync($"Nodes: {result.Graph.Nodes.Count}");
        await output.WriteLineAsync($"Edges: {result.Graph.Edges.Count}");
        await output.WriteLineAsync($"Gaps: {result.Graph.Gaps.Count}");
        await output.WriteLineAsync($"Files: {result.PlannedFiles.Count}");
        return 0;
    }

    private static async Task<int> RunDocsExportAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            await output.WriteLineAsync(DocsExportHelp());
            return 0;
        }

        if (args.Count(arg => arg == "--format") > 1)
        {
            await error.WriteLineAsync("error: docs-export accepts one --format value.");
            return 1;
        }

        if (OptionHasEmptyRawValue(args, "--format"))
        {
            await error.WriteLineAsync("error: docs-export --format must contain markdown, jsonl, or markdown,jsonl.");
            return 1;
        }

        if (OptionHasEmptyRawValue(args, "--families"))
        {
            await error.WriteLineAsync("error: docs-export --families must contain one or more closed family tokens.");
            return 1;
        }

        var values = ParseOptions(args, "--dry-run", "--force");
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: docs-export requires --index <index-or-combined.sqlite>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: docs-export requires --out <path>.");
            return 1;
        }

        var result = await EvidenceDocsExporter.ExportAsync(
            new EvidenceDocsExportOptions(
                indexPath,
                outputPath,
                values.GetMany("--route-flow-report"),
                values.GetMany("--paths-report"),
                values.GetMany("--reverse-report"),
                values.GetMany("--combined-report"),
                values.GetMany("--release-review-report"),
                values.GetMany("--vault-graph"),
                values.GetMany("--evidence-pack"),
                values.GetValueOrDefault("--source-claim-catalog"),
                values.GetValueOrDefault("--minimum-claim-level"),
                values.GetMany("--families").Count == 0 ? null : string.Join(',', values.GetMany("--families")),
                values.GetMany("--format").Count == 0 ? null : string.Join(',', values.GetMany("--format")),
                values.GetValueOrDefault("--date"),
                values.HasFlag("--dry-run"),
                values.HasFlag("--force"),
                values.GetMany("--property-flow-report"),
                values.GetMany("--webforms-packet")),
            cancellationToken);

        await output.WriteLineAsync(values.HasFlag("--dry-run")
            ? $"TraceMap docs-export dry run: {Path.GetFullPath(outputPath)}"
            : $"TraceMap docs-export completed: {Path.GetFullPath(outputPath)}");
        await output.WriteLineAsync($"Claim level: {result.Manifest.ClaimLevel}");
        await output.WriteLineAsync($"Chunks: {result.Chunks.Count}");
        await output.WriteLineAsync($"Gaps: {result.Manifest.Gaps.Count}");
        await output.WriteLineAsync($"Files: {result.PlannedFiles.Count}");
        return 0;
    }

    private static async Task<int> RunExplorerAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            await output.WriteLineAsync(ExplorerHelp());
            return 0;
        }

        var subcommand = args[0].ToLowerInvariant();
        if (subcommand != "generate")
        {
            await error.WriteLineAsync("error: explorer supports only the generate subcommand.");
            return 1;
        }

        var values = ParseOptions(args.Skip(1).ToArray(), "--force");
        if (!values.TryGetValue("--input", out var inputPath) || string.IsNullOrWhiteSpace(inputPath))
        {
            await error.WriteLineAsync("error: explorer generate requires --input <artifact-dir>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: explorer generate requires --out <explorer-output>.");
            return 1;
        }

        var result = await StaticHtmlEvidenceExplorer.GenerateAsync(
            new StaticHtmlEvidenceExplorerOptions(
                inputPath,
                outputPath,
                values.GetValueOrDefault("--safety-profile"),
                values.HasFlag("--force")),
            cancellationToken);

        await output.WriteLineAsync("TraceMap explorer generate completed.");
        await output.WriteLineAsync($"Safety profile: {result.Manifest.SafetyProfile}");
        await output.WriteLineAsync($"Artifacts: {result.Manifest.Counts.ArtifactCount}");
        await output.WriteLineAsync($"Evidence rows: {result.Manifest.Counts.EvidenceRowCount}");
        await output.WriteLineAsync($"Gaps: {result.Manifest.Counts.GapCount}");
        await output.WriteLineAsync($"Files: {result.WrittenFiles.Count}");
        return 0;
    }

    private static async Task<int> RunBaselineAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            await output.WriteLineAsync(BaselineHelp());
            return 0;
        }

        var subcommand = args[0].ToLowerInvariant();
        var values = ParseOptions(args.Skip(1).ToArray(), "--dry-run", "--public-source");
        switch (subcommand)
        {
            case "create":
            {
                if (!values.TryGetValue("--scan-output", out var scanOutput) || string.IsNullOrWhiteSpace(scanOutput))
                {
                    await error.WriteLineAsync("error: baseline create requires --scan-output <path>.");
                    return 1;
                }

                if (!values.TryGetValue("--label", out var label) || string.IsNullOrWhiteSpace(label))
                {
                    await error.WriteLineAsync("error: baseline create requires --label <neutral-slug>.");
                    return 1;
                }

                if (!values.TryGetValue("--purpose", out var purpose) || string.IsNullOrWhiteSpace(purpose))
                {
                    await error.WriteLineAsync("error: baseline create requires --purpose <neutral-slug>.");
                    return 1;
                }

                if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
                {
                    await error.WriteLineAsync("error: baseline create requires --out <path>.");
                    return 1;
                }

                var result = await LegacyBaselineArtifacts.CreateAsync(
                    new LegacyBaselineCreateOptions(
                        scanOutput,
                        label,
                        purpose,
                        outputPath,
                        values.GetValueOrDefault("--classification") ?? LegacyBaselineClassifications.PublicSafe,
                        values.GetValueOrDefault("--created-at"),
                        values.HasFlag("--dry-run"),
                        values.HasFlag("--public-source")),
                    cancellationToken);

                await output.WriteLineAsync($"TraceMap baseline create {(values.HasFlag("--dry-run") ? "dry-run " : string.Empty)}completed: {result.Manifest.BaselineId}");
                await output.WriteLineAsync($"Safety classification: {result.Manifest.Safety.Classification}");
                await output.WriteLineAsync($"Facts: {result.Manifest.Counts.FactsTotal}");
                await output.WriteLineAsync($"Gaps: {result.Manifest.Counts.GapsTotal}");
                foreach (var diagnostic in result.Diagnostics)
                {
                    await WriteBaselineDiagnosticAsync(error, diagnostic);
                }

                if (result.ManifestPath is not null)
                {
                    await output.WriteLineAsync($"Manifest: {result.ManifestPath}");
                    await output.WriteLineAsync($"Summary: {result.SummaryPath}");
                }

                return result.Manifest.Safety.Classification == LegacyBaselineClassifications.Rejected ? 1 : 0;
            }

            case "validate":
            {
                if (!values.TryGetValue("--manifest", out var manifestPath) || string.IsNullOrWhiteSpace(manifestPath))
                {
                    await error.WriteLineAsync("error: baseline validate requires --manifest <path>.");
                    return 1;
                }

                var result = await LegacyBaselineArtifacts.ValidateAsync(new LegacyBaselineValidateOptions(manifestPath), cancellationToken);
                await output.WriteLineAsync($"TraceMap baseline validate completed: {manifestPath}");
                await output.WriteLineAsync($"Safety classification: {result.Classification}");
                await output.WriteLineAsync($"Valid: {result.IsValid.ToString().ToLowerInvariant()}");
                foreach (var diagnostic in result.Diagnostics)
                {
                    await WriteBaselineDiagnosticAsync(error, diagnostic);
                }

                return result.IsValid ? 0 : 1;
            }

            case "compare":
            {
                if (!values.TryGetValue("--baseline", out var baselinePath) || string.IsNullOrWhiteSpace(baselinePath))
                {
                    await error.WriteLineAsync("error: baseline compare requires --baseline <baseline-manifest.json>.");
                    return 1;
                }

                if (!values.TryGetValue("--candidate", out var candidatePath) || string.IsNullOrWhiteSpace(candidatePath))
                {
                    await error.WriteLineAsync("error: baseline compare requires --candidate <baseline-manifest.json>.");
                    return 1;
                }

                if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
                {
                    await error.WriteLineAsync("error: baseline compare requires --out <path>.");
                    return 1;
                }

                var result = await LegacyBaselineArtifacts.CompareAsync(
                    new LegacyBaselineCompareOptions(
                        baselinePath,
                        candidatePath,
                        outputPath,
                        values.GetValueOrDefault("--migration-map"),
                        values.GetValueOrDefault("--generated-at")),
                    cancellationToken);

                await output.WriteLineAsync($"TraceMap baseline compare completed: {result.JsonPath}");
                await output.WriteLineAsync($"Overall status: {result.Comparison.OverallStatus}");
                await output.WriteLineAsync($"Review entries: {result.Comparison.ReviewNeeded.Count}");
                foreach (var diagnostic in result.Diagnostics)
                {
                    await WriteBaselineDiagnosticAsync(error, diagnostic);
                }

                return 0;
            }

            default:
                await error.WriteLineAsync($"error: unknown baseline subcommand '{subcommand}'.");
                return 1;
        }
    }

    private static async Task WriteBaselineDiagnosticAsync(TextWriter error, LegacyBaselineValidationDiagnostic diagnostic)
    {
        await error.WriteLineAsync($"warning: {diagnostic.Category}: ruleId={diagnostic.RuleId}; path={diagnostic.Path}; {diagnostic.Message}");
    }

    private static async Task<int> RunEvidencePackAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || IsHelp(args[0]))
        {
            await output.WriteLineAsync(EvidencePackHelp());
            return 0;
        }

        var subcommand = args[0].ToLowerInvariant();
        var values = ParseOptions(args.Skip(1).ToArray(), "--dry-run", "--force");
        switch (subcommand)
        {
            case "create":
            {
                if (!values.TryGetValue("--input", out var input) || string.IsNullOrWhiteSpace(input))
                {
                    await error.WriteLineAsync("error: evidence-pack create requires --input <path>.");
                    return 1;
                }

                if (!values.TryGetValue("--input-kind", out var inputKind) || string.IsNullOrWhiteSpace(inputKind))
                {
                    await error.WriteLineAsync("error: evidence-pack create requires --input-kind <kind>.");
                    return 1;
                }

                if (!values.TryGetValue("--label", out var label) || string.IsNullOrWhiteSpace(label))
                {
                    await error.WriteLineAsync("error: evidence-pack create requires --label <neutral-slug>.");
                    return 1;
                }

                if (!values.TryGetValue("--purpose", out var purpose) || string.IsNullOrWhiteSpace(purpose))
                {
                    await error.WriteLineAsync("error: evidence-pack create requires --purpose <neutral-slug>.");
                    return 1;
                }

                if (!values.TryGetValue("--claim-level", out var claimLevel) || string.IsNullOrWhiteSpace(claimLevel))
                {
                    await error.WriteLineAsync("error: evidence-pack create requires --claim-level <local-only|demo-safe|public-safe>.");
                    return 1;
                }

                if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
                {
                    await error.WriteLineAsync("error: evidence-pack create requires --out <path>.");
                    return 1;
                }

                var result = await LegacyEvidencePacks.CreateAsync(
                    new LegacyEvidencePackCreateOptions(
                        input,
                        inputKind,
                        label,
                        purpose,
                        claimLevel,
                        outputPath,
                        values.GetValueOrDefault("--date"),
                        values.HasFlag("--dry-run")),
                    cancellationToken);

                await output.WriteLineAsync($"TraceMap evidence-pack create {(values.HasFlag("--dry-run") ? "dry-run " : string.Empty)}completed: {result.Pack.PackId}");
                await output.WriteLineAsync($"Claim level: {result.Pack.ClaimLevel}");
                await output.WriteLineAsync($"Safety classification: {result.Validation.Classification}");
                await output.WriteLineAsync($"Facts: {result.Pack.Summary.FactCount}");
                await output.WriteLineAsync($"Gaps: {result.Pack.Summary.GapCount + result.Pack.Gaps.Count}");
                foreach (var diagnostic in result.Validation.Diagnostics)
                {
                    await WriteEvidencePackDiagnosticAsync(error, diagnostic);
                }

                if (result.JsonPath is not null)
                {
                    await output.WriteLineAsync($"Pack: {result.JsonPath}");
                    await output.WriteLineAsync($"Markdown: {result.MarkdownPath}");
                    await output.WriteLineAsync($"Validation: {result.ValidationPath}");
                }

                return result.Validation.IsValid ? 0 : 1;
            }

            case "validate":
            {
                if (!values.TryGetValue("--pack", out var packPath) || string.IsNullOrWhiteSpace(packPath))
                {
                    await error.WriteLineAsync("error: evidence-pack validate requires --pack <evidence-pack.json>.");
                    return 1;
                }

                var result = await LegacyEvidencePacks.ValidateAsync(
                    new LegacyEvidencePackValidateOptions(packPath, values.GetValueOrDefault("--expected-claim-level")),
                    cancellationToken);
                await output.WriteLineAsync($"TraceMap evidence-pack validate completed: {packPath}");
                await output.WriteLineAsync($"Safety classification: {result.Classification}");
                await output.WriteLineAsync($"Valid: {result.IsValid.ToString().ToLowerInvariant()}");
                foreach (var diagnostic in result.Diagnostics)
                {
                    await WriteEvidencePackDiagnosticAsync(error, diagnostic);
                }

                return result.IsValid ? 0 : 1;
            }

            case "promote":
            {
                if (!values.TryGetValue("--pack", out var packPath) || string.IsNullOrWhiteSpace(packPath))
                {
                    await error.WriteLineAsync("error: evidence-pack promote requires --pack <evidence-pack.json>.");
                    return 1;
                }

                if (!values.TryGetValue("--markdown", out var markdownPath) || string.IsNullOrWhiteSpace(markdownPath))
                {
                    await error.WriteLineAsync("error: evidence-pack promote requires --markdown <evidence-pack.md>.");
                    return 1;
                }

                if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
                {
                    await error.WriteLineAsync("error: evidence-pack promote requires --out <path>.");
                    return 1;
                }

                var result = await LegacyEvidencePacks.PromoteAsync(
                    new LegacyEvidencePackPromoteOptions(
                        packPath,
                        markdownPath,
                        outputPath,
                        values.HasFlag("--force"),
                        values.HasFlag("--dry-run")),
                    cancellationToken);
                await output.WriteLineAsync($"TraceMap evidence-pack promote {(values.HasFlag("--dry-run") ? "dry-run " : string.Empty)}completed: {outputPath}");
                await output.WriteLineAsync($"Safety classification: {result.Validation.Classification}");
                await output.WriteLineAsync($"Valid: {result.Validation.IsValid.ToString().ToLowerInvariant()}");
                foreach (var diagnostic in result.Validation.Diagnostics)
                {
                    await WriteEvidencePackDiagnosticAsync(error, diagnostic);
                }

                return result.Validation.IsValid ? 0 : 1;
            }

            default:
                await error.WriteLineAsync($"error: unknown evidence-pack subcommand '{subcommand}'.");
                return 1;
        }
    }

    private static async Task WriteEvidencePackDiagnosticAsync(TextWriter error, LegacyEvidencePackValidationDiagnostic diagnostic)
    {
        await error.WriteLineAsync($"warning: {diagnostic.Category}: ruleId={diagnostic.RuleId}; path={diagnostic.Path}; {diagnostic.Message}");
    }

    private static async Task<int> RunEndpointsAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--client-index", out var clientIndexPath) || string.IsNullOrWhiteSpace(clientIndexPath))
        {
            await error.WriteLineAsync("error: endpoints requires --client-index <path>.");
            return 1;
        }

        if (!values.TryGetValue("--server-index", out var serverIndexPath) || string.IsNullOrWhiteSpace(serverIndexPath))
        {
            await error.WriteLineAsync("error: endpoints requires --server-index <path>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: endpoints requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "markdown";
        if (!format.Equals("markdown", StringComparison.OrdinalIgnoreCase) && !format.Equals("md", StringComparison.OrdinalIgnoreCase) && !format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            await error.WriteLineAsync("error: endpoints --format must be markdown or json.");
            return 1;
        }

        var result = await EndpointAlignmentEngine.AlignAsync(
            new EndpointAlignmentOptions(
                clientIndexPath,
                serverIndexPath,
                outputPath,
                format.Equals("json", StringComparison.OrdinalIgnoreCase) ? "json" : "markdown",
                values.GetValueOrDefault("--client-label"),
                values.GetValueOrDefault("--server-label")),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap endpoints completed: {result.MarkdownPath ?? result.JsonPath}");
        await output.WriteLineAsync($"Findings written: {result.Report.Findings.Count}");
        await output.WriteLineAsync($"Report coverage: {result.Report.ReportCoverage}");
        return 0;
    }

    private static async Task<int> RunCombineAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        var indexPaths = values.GetMany("--index");
        if (indexPaths.Count == 0)
        {
            await error.WriteLineAsync("error: combine requires at least one --index <path>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: combine requires --out <path>.");
            return 1;
        }

        var labels = values.GetMany("--label");
        if (labels.Count > 0 && labels.Count != indexPaths.Count)
        {
            await error.WriteLineAsync("error: combine requires either no --label values or one --label value per --index.");
            return 1;
        }

        var result = await CombinedIndexBuilder.CombineAsync(
            new CombineOptions(indexPaths, outputPath, labels),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap combine completed: {result.OutputPath}");
        await output.WriteLineAsync($"Sources imported: {result.Sources.Count}");
        await output.WriteLineAsync($"Facts imported: {result.FactCount}");
        await output.WriteLineAsync($"Symbols imported: {result.SymbolCount}");
        await output.WriteLineAsync($"Relationships imported: {result.RelationshipCount}");
        await output.WriteLineAsync($"Call edges imported: {result.CallEdgeCount}");
        return 0;
    }

    private static async Task<int> RunFlowAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: flow requires --index <path>.");
            return 1;
        }

        if (!values.TryGetValue("--symbol", out var symbol) || string.IsNullOrWhiteSpace(symbol))
        {
            await error.WriteLineAsync("error: flow requires --symbol <symbol-or-fragment>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: flow requires --out <path>.");
            return 1;
        }

        var maxDepth = ParsePositiveInt(values, "--max-depth", 5);
        var maxPaths = ParsePositiveInt(values, "--max-paths", 50);
        var report = await FlowPathReporter.WriteAsync(
            new FlowOptions(indexPath, symbol, outputPath, maxDepth, maxPaths),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap flow completed: {report.ReportPath}");
        await output.WriteLineAsync($"Parameter-forward edges indexed: {report.EdgeCount}");
        await output.WriteLineAsync($"Paths written: {report.PathCount}");
        return 0;
    }

    private static async Task<int> RunRelateAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: relate requires --index <path>.");
            return 1;
        }

        if (!values.TryGetValue("--symbol", out var symbol) || string.IsNullOrWhiteSpace(symbol))
        {
            await error.WriteLineAsync("error: relate requires --symbol <symbol-or-fragment>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: relate requires --out <path>.");
            return 1;
        }

        var maxDepth = ParsePositiveInt(values, "--max-depth", 5);
        var maxPaths = ParsePositiveInt(values, "--max-paths", 100);
        var direction = values.GetValueOrDefault("--direction") ?? "both";
        var report = await SymbolRelationshipReporter.WriteAsync(
            new RelationshipOptions(indexPath, symbol, outputPath, direction, maxDepth, maxPaths),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap relate completed: {report.ReportPath}");
        await output.WriteLineAsync($"Symbol relationships indexed: {report.RelationshipCount}");
        await output.WriteLineAsync($"Paths written: {report.PathCount}");
        return 0;
    }

    private static async Task<int> RunExportAsync(string[] args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var values = ParseOptions(args);
        if (!values.TryGetValue("--index", out var indexPath) || string.IsNullOrWhiteSpace(indexPath))
        {
            await error.WriteLineAsync("error: export requires --index <path>.");
            return 1;
        }

        if (!values.TryGetValue("--out", out var outputPath) || string.IsNullOrWhiteSpace(outputPath))
        {
            await error.WriteLineAsync("error: export requires --out <path>.");
            return 1;
        }

        var format = values.GetValueOrDefault("--format") ?? "json";
        var report = await IndexExporter.WriteAsync(
            new IndexExportOptions(indexPath, outputPath, format),
            cancellationToken);

        await output.WriteLineAsync($"TraceMap export completed: {report.OutputPath}");
        await output.WriteLineAsync($"Format: {report.Format}");
        await output.WriteLineAsync($"Facts exported: {report.FactCount}");
        await output.WriteLineAsync($"Relationships exported: {report.RelationshipCount}");
        await output.WriteLineAsync($"Call edges exported: {report.CallEdgeCount}");
        return 0;
    }

    private static async Task WriteAnalyzerLogAsync(string path, ScanResult result, CancellationToken cancellationToken)
    {
        var lines = new List<string>
        {
            $"scanId={result.Manifest.ScanId}",
            $"repo={result.Manifest.RepoName}",
            $"commitSha={result.Manifest.CommitSha}",
            $"analysisLevel={result.Manifest.AnalysisLevel}",
            $"buildStatus={result.Manifest.BuildStatus}",
            $"facts={result.Facts.Count}"
        };
        lines.AddRange(result.Manifest.KnownGaps.Select(gap => $"knownGap={gap}"));
        lines.AddRange(result.Facts
            .Where(fact => fact.FactType == FactTypes.AnalyzerCapabilityDiagnostic)
            .GroupBy(fact => new
            {
                Code = fact.Properties.GetValueOrDefault("capabilityCode") ?? "unknown",
                State = fact.Properties.GetValueOrDefault("capabilityState") ?? "unknown",
                Effect = fact.Properties.GetValueOrDefault("coverageEffect") ?? "unknown"
            })
            .OrderBy(group => group.Key.Code, StringComparer.Ordinal)
            .ThenBy(group => group.Key.State, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Effect, StringComparer.Ordinal)
            .Select(group => $"capability={group.Key.Code};state={group.Key.State};coverage={group.Key.Effect};count={group.Count()}"));
        await File.WriteAllLinesAsync(path, lines, cancellationToken);
    }

    private static ParsedOptions ParseOptions(string[] args, params string[] additionalFlags)
        => ParseOptions(args, preserveOptionValues: false, additionalFlags);

    private static ParsedOptions ParseOptions(string[] args, bool preserveOptionValues, params string[] additionalFlags)
    {
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            var arg = args[index];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Unexpected argument: {arg}");
            }

            if (arg is "--compiled-only" or "--restore" or "--index-deps-json" or "--index-ci-producers" or "--include-paths" or "--include-reverse" or "--include-impact" or "--allow-identity-mismatch" or "--exit-code" or "--allow-mixed-inputs" or "--release-review" or "--il-body-evidence" or "--il-opaque-root-initializers" or "--il-external-trace-boundary" or "--il-compiled-scalar-boundary" or "--il-info-message-boundary" or "--il-rewrite-evidence" or "--il-rewrite-pdb-evidence" or "--exact-source-scope"
                || additionalFlags.Contains(arg, StringComparer.Ordinal))
            {
                flags.Add(arg);
                continue;
            }

            // Native scan arguments are generated key/value pairs, not caller CLI tokens.
            if (index + 1 >= args.Length || (!preserveOptionValues && args[index + 1].StartsWith("--", StringComparison.Ordinal)))
            {
                throw new ArgumentException($"Missing value for {arg}.");
            }

            if (!values.TryGetValue(arg, out var list))
            {
                list = [];
                values[arg] = list;
            }

            var rawValue = args[++index];
            if (preserveOptionValues || arg is "--surface-list" or "--from-symbol" or "--webforms-iis-mount") list.Add(rawValue);
            else list.AddRange(rawValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        return new ParsedOptions(values, flags);
    }

    private static IReadOnlyList<string>? ReadCiHintsOption(ParsedOptions values)
    {
        var entries = ReadCiHintsEntries(values);
        return entries?.Select(entry => entry.Uses).ToArray();
    }

    private static IReadOnlyList<Program.CiHintEntry>? ReadCiHintsEntries(ParsedOptions values)
    {
        if (!values.TryGetValue("--ci-hints", out var raw) || raw is not { } path) return null;
        // Hints are inputs to the CI producer lane only; accepting them with the lane off would
        // silently ignore an operator assertion.
        if (!values.HasFlag("--index-ci-producers"))
            throw new ArgumentException("--ci-hints requires --index-ci-producers.");
        return Program.ReadCiHints(path);
    }

    private static int ParsePositiveInt(ParsedOptions values, string key, int defaultValue)
    {
        if (!values.TryGetValue(key, out var value))
        {
            return defaultValue;
        }

        if (int.TryParse(value, out var parsed) && parsed > 0)
        {
            return parsed;
        }

        throw new ArgumentException($"{key} must be a positive integer.");
    }

    private static long ParsePositiveLong(ParsedOptions values, string key, long defaultValue)
    {
        if (!values.TryGetValue(key, out var value))
        {
            return defaultValue;
        }

        if (long.TryParse(value, out var parsed) && parsed > 0)
        {
            return parsed;
        }

        throw new ArgumentException($"{key} must be a positive integer.");
    }

    private static int ParseBoundedPositiveInt(
        ParsedOptions values,
        string key,
        int defaultValue,
        int maximum,
        string errorCode)
    {
        if (!values.TryGetValue(key, out var value))
        {
            return defaultValue;
        }

        if (int.TryParse(value, out var parsed) && parsed is >= 1 && parsed <= maximum)
        {
            return parsed;
        }

        throw new ReverseImpactInputException(
            errorCode,
            $"{key} must be an integer between 1 and {maximum}.",
            key);
    }

    private static IReadOnlyList<string>? ParseReverseImpactRelations(string[] args)
    {
        var relations = new List<string>();
        var supplied = false;
        for (var index = 0; index < args.Length; index++)
        {
            if (!string.Equals(args[index], "--relation", StringComparison.Ordinal))
            {
                continue;
            }

            supplied = true;
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ReverseImpactInputException(
                    "InvalidRelationshipFilter",
                    "--relation requires a supported non-empty value.",
                    "--relation");
            }

            foreach (var token in args[++index].Split(',', StringSplitOptions.None))
            {
                var relation = token.Trim().ToLowerInvariant();
                if (relation.Length == 0
                    || !ReverseImpactContract.SupportedRelationshipFilters.Contains(relation, StringComparer.Ordinal))
                {
                    throw new ReverseImpactInputException(
                        "InvalidRelationshipFilter",
                        "--relation requires a supported non-empty value.",
                        "--relation");
                }

                relations.Add(relation);
            }
        }

        return supplied
            ? Array.AsReadOnly(relations.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray())
            : null;
    }

    internal static async Task WriteNewFileAtomicallyAsync(
        string fullOutputPath,
        string content,
        CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(fullOutputPath);
        if (string.IsNullOrWhiteSpace(parent))
        {
            throw new ReverseImpactInputException(
                "ReverseImpactOutputPathInvalid",
                "The reverse-impact output path is invalid.",
                nameof(fullOutputPath));
        }

        var stagedPath = Path.Combine(parent, $".tracemap-reverse-impact-{Guid.NewGuid():N}.tmp");
        var published = false;
        try
        {
            Directory.CreateDirectory(parent);
            await using (var stream = new FileStream(
                stagedPath,
                new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    Options = FileOptions.Asynchronous
                }))
            {
                var bytes = new UTF8Encoding(false).GetBytes(content);
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(stagedPath, fullOutputPath, overwrite: false);
            published = true;
        }
        catch (IOException) when (FileSystemEntryExists(fullOutputPath))
        {
            throw new ReverseImpactInputException(
                "ReverseImpactOutputAlreadyExists",
                "The reverse-impact output must be a new file.",
                nameof(fullOutputPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ReverseImpactInputException(
                "ReverseImpactOutputWriteFailed",
                "The reverse-impact output could not be written.",
                nameof(fullOutputPath));
        }
        finally
        {
            if (!published)
            {
                try
                {
                    File.Delete(stagedPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Preserve the primary write, promotion, or cancellation failure.
                }
            }
        }
    }

    private static bool FileSystemEntryExists(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
        {
            return true;
        }

        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
        {
            return false;
        }

        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        try
        {
            return Directory.EnumerateFileSystemEntries(parent)
                .Any(entry => string.Equals(Path.GetFullPath(entry), path, comparison));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static DateTimeOffset? ParseOptionalDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (DateTimeOffset.TryParse(value, out var parsed))
        {
            return parsed;
        }

        if (DateTime.TryParse($"{value}-01", out var date))
        {
            return new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Utc));
        }

        throw new ArgumentException("Date values must be full dates or year-month values.");
    }

    private static DateTimeOffset? ParseSqlValidationAsOf(ParsedOptions values, IReadOnlyList<string> summaryPaths)
    {
        var text = values.GetValueOrDefault("--sql-validation-as-of");
        if (summaryPaths.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("--sql-validation-as-of requires at least one --sql-validation-summary.");
            return null;
        }
        if (string.IsNullOrWhiteSpace(text))
            throw new ArgumentException("--sql-validation-summary requires --sql-validation-as-of <RFC3339 timestamp> for deterministic freshness evaluation.");
        if (!SqlValidationSummaryReader.TryParseTimestamp(text, out var value))
            throw new ArgumentException("--sql-validation-as-of must use RFC3339 with an explicit offset.");
        return value;
    }

    private static bool IsHelp(string arg)
    {
        return arg is "-h" or "--help" or "help";
    }

    private static bool OptionHasEmptyRawValue(string[] args, string option)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == option && (index + 1 >= args.Length || string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static string? LastRawOptionValue(string[] args, string option)
    {
        string? value = null;
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index] == option
                && index + 1 < args.Length
                && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = args[index + 1];
                index++;
            }
        }

        return value;
    }

    private sealed class ParsedOptions(
        Dictionary<string, List<string>> values,
        HashSet<string> flags)
    {
        public IEnumerable<string> Keys => values.Keys.Concat(flags);

        public bool TryGetValue(string key, out string? value)
        {
            if (values.TryGetValue(key, out var list) && list.Count > 0)
            {
                value = list[^1];
                return true;
            }

            value = null;
            return false;
        }

        public string? GetValueOrDefault(string key)
        {
            return TryGetValue(key, out var value) ? value : null;
        }

        public IReadOnlyList<string> GetMany(string key)
        {
            return values.TryGetValue(key, out var list) ? list : [];
        }

        public bool HasFlag(string key)
        {
            return flags.Contains(key);
        }
    }

    private static async Task<int> NotImplementedYetAsync(string command, TextWriter error)
    {
        await error.WriteLineAsync($"error: tracemap {command} is a Milestone 0 command skeleton and is not implemented yet.");
        return 2;
    }

    private static async Task<int> UnknownCommandAsync(string command, TextWriter error)
    {
        await error.WriteLineAsync($"error: unknown command '{command}'.");
        return 1;
    }

    private static string RootHelp()
    {
        return """
            TraceMap deterministic C# repository indexer

            Usage:
              tracemap version [--json]
              tracemap versions
              tracemap workspace <init|verify|collect> --root <workspace-folder> [options]
              tracemap sqlserver-source-binding compare --help
              tracemap sqlserver-definitions <verify|collect> --input <local-manifest.json> --source-root <offline-definitions> [--out <new-folder>]
              tracemap local-review run --repo <path> --out <new-output-root> [--webforms-modernization] [--explorer]
              tracemap webforms-review preflight --config <private-json> --out <new-run-root>
              tracemap scan --repo <path> --out <path>
              tracemap report --index <path> --out <path>
              tracemap sqlserver-schema <produce|compare> --help
              tracemap sqlserver-ddl <produce|compare> --help
              tracemap sqlserver-result-schema <produce|compare> --help
              tracemap sqlserver-ddl-result <produce|compare> --help
              tracemap sqlserver-ddl-table-result <produce|compare> --help
              tracemap sqlserver-datatable-result compare --help
              tracemap sqlserver-dataset-result compare --help
              tracemap sqlserver-helper-result compare --help
              tracemap sqlserver-internal-helper-result compare --help
              tracemap sqlserver-compiled-lifecycle compare --help
              tracemap sqlserver-field-read compare --help
              tracemap database-design-review --index <combined.sqlite> --out <path>
              tracemap webforms-modernization --index <index.sqlite> --out <directory>
              tracemap reduce --index <path> --contract-delta <path> --out <path>
              tracemap flow --index <path> --symbol <symbol-or-fragment> --out <path>
              tracemap relate --index <path> --symbol <symbol-or-fragment> --out <path>
              tracemap export --index <path> --out <path> [--format <json|mermaid>]
              tracemap endpoints --client-index <path> --server-index <path> --out <path> [--format <markdown|json>]
              tracemap combine --index <path> [--index <path>] --out <combined.sqlite> [--label <label>]
              tracemap paths --index <combined.sqlite> --out <path> [selectors]
              tracemap diff --before <combined.sqlite> --after <combined.sqlite> --out <path>
              tracemap snapshot-diff --before <index.sqlite> --after <index.sqlite> --out <path>
              tracemap contract-diff --before <index.sqlite> --after <index.sqlite> --out <path>
              tracemap impact --before <combined.sqlite> --after <combined.sqlite> --out <path>
              tracemap reverse-impact --index <index.sqlite> --selector <id-or-name> --depth <1-20> --out <result.json>
              tracemap reverse --index <combined.sqlite> --out <path> [selectors]
              tracemap release-review --before <index.sqlite> --after <index.sqlite> --out <path>
              tracemap access-review create --scan-output <access-scan-directory> --out <bundle-directory>
              tracemap portfolio --out <path> (--index <index.sqlite> --label <label> ... | --manifest <portfolio.json>)
              tracemap package-impact --index <index.sqlite> --package-delta <delta.json> --out <path>
              tracemap package-decision --decision <package-decision.json> --index <index.sqlite> --out <path> [--format <markdown|json>] [selectors]
              tracemap vault export --combined-index <combined.sqlite> --out <vault-output>
              tracemap docs-export --index <index-or-combined.sqlite> --out <docs-output>
              tracemap baseline create --scan-output <path> --label <neutral-slug> --purpose <neutral-slug> --out <path>
              tracemap evidence-pack create --input <path> --input-kind <kind> --label <neutral-slug> --purpose <neutral-slug> --claim-level <level> --date <yyyy-MM> --out <path>
              tracemap explorer generate --input <artifact-dir> --out <explorer-output>

            Commands:
              version   Show installed build identity and bounded local readiness.
              local-review Run a guided local scan and compatible review stages.
              webforms-review Validate private inputs, prepare declared receipts and checkpoint fresh scans.
              scan      Inventory a repository and emit TraceMap artifacts.
              report    Generate a combined dependency report from a combined index.
              database-design-review Compose existing PostgreSQL design, query, and route evidence.
              webforms-modernization Compose existing Web Forms evidence into a local modernization packet.
              reduce    Reduce a contract delta against an index.
              flow      Trace deterministic parameter-forwarding paths.
              relate    Trace deterministic symbol relationship paths.
              export    Export a deterministic JSON summary or Mermaid graph from an index.
              endpoints Align client HTTP calls with server HTTP route bindings.
              combine   Combine multiple TraceMap indexes into one queryable SQLite database.
              paths     Trace deterministic dependency paths through a combined index.
              route-flow Report static route-centered call flow evidence from a combined index.
              diff      Compare two combined indexes and report static evidence changes.
              snapshot-diff Compare two TraceMap snapshots by source, coverage, and extractor evidence.
              contract-diff Compare API/DTO static contract evidence between two indexes.
              impact    Explain static change evidence between two combined indexes.
              reverse-impact Query bounded incoming impact relationships from one immutable scan index.
              reverse   Trace reverse static reachability from dependency surfaces.
              release-review Assemble a deterministic before/after release evidence packet.
              access-review Compose an existing Access scan into a private local review bundle.
              portfolio Summarize dependency evidence across many TraceMap indexes.
              package-impact Report static package upgrade evidence from indexed package declarations.
              package-decision Correlate external package decision records with static, combined, or portfolio inputs.
              vault    Export deterministic Markdown evidence notes and graph.json from existing TraceMap evidence.
              docs-export Generate deterministic Markdown and JSONL evidence docs for external ingestion.
              baseline Create, validate, and compare redacted legacy baseline summaries.
              evidence-pack Create, validate, and promote redacted legacy evidence packs.
              explorer Generate a local static HTML evidence explorer from existing TraceMap artifacts.
            """;
    }

    private static string VersionHelp()
    {
        return """
            Usage:
              tracemap version [--json]

            Reports schema-versioned build identity and bounded local readiness.
            The JSON output omits executable paths, environment values, and raw diagnostics.
            Git is required for authoritative repository identity. Missing MSBuild reduces
            semantic coverage but does not prevent syntax and structural evidence.
            """;
    }

    private static string LocalReviewHelp()
    {
        return """
            Usage:
              tracemap local-review run --repo <path> --out <new-output-root> [scan options] [--webforms-modernization] [--explorer] [--diagnostic-progress <file>] [--timeout-seconds <30-86400>]

            Safe scan options:
              --solution <path>        Repeatable solution selection.
              --project <path>         Repeatable project selection.
              --include <glob>         Repeatable inventory inclusion.
              --exclude <glob>         Repeatable inventory exclusion.
              --target-framework <tfm> Semantic target-framework selection.
              --vb-compilation-context <json> Explicit hash-bound projectless VB inputs; no reference discovery.

            Diagnostic options:
              --diagnostic-progress <file>
                                       Enables bounded, privacy-safe progress
                                       diagnostics. Emits categorical progress
                                       lines to stderr immediately and atomically
                                       maintains a sanitized checkpoint file at
                                       the given path. The path must live outside
                                       the scanned repository and the review
                                       output. The checkpoint is an operational
                                       observation, not scan evidence.
              --timeout-seconds <30-86400>
                                       Fails the review with LOCAL_REVIEW_TIMEOUT
                                       after a cooperative cancellation budget is
                                       exceeded. Omitted means no timeout. A timed
                                       out or cancelled run never publishes a
                                       successful review; cancellation is
                                       cooperative and cannot interrupt APIs that
                                       ignore it.

            The v1 guided path never restores packages, accesses a network service,
            uploads artifacts, or overwrites an existing nonempty output. It emits
            local-review-result.json and README.md beside the generated stage folders.
            """;
    }

    private static string ScanHelp()
    {
        return """
            Usage:
              tracemap scan --repo <path> --out <path> [--solution <path>] [--project <path>] [--include <glob>] [--exclude <glob>] [--target-framework <tfm>] [--restore] [--binlog <path> --binlog-commit-sha <sha>] [--compiled-input <assembly>] [--compiled-dependency <assembly>] [--compiled-binding-receipt <json>] [--pdb-input <pdb>] [--sql-validation-summary <path>]

            Required:
              --repo <path>   Repository or folder to scan.
              --out <path>    Output directory for TraceMap artifacts.

            Optional:
              --solution <path>        Solution to load. Repeat or comma-separate for multiple.
              --project <path>         Project to load. Repeat or comma-separate for multiple.
              --include <glob>         Include only matching inventoried paths. Repeatable.
              --exclude <glob>         Exclude matching inventoried paths. Repeatable.
              --exact-source-scope     Require literal --include paths to equal the complete eligible repository inventory; reject omitted, unsupported, or newly discovered semantic inputs.
              --exact-source-max-files <count>
              --exact-source-max-bytes <count>
                                       Hard file/byte limits for exact source scope (defaults: 256 files, 64 MiB); candidate enumeration has a separate hard limit.
              --retain-source-snapshot Retain the complete local byte-snapshot roster for later immutable attachment; no source snippets or runtime proof.
              --source-snapshot-max-files <count>
              --source-snapshot-max-source-bytes <count>
              --source-snapshot-max-roster-bytes <count>
                                       Retention admission limits (defaults: 1000000 files, 64 GiB raw source, 64 MiB streamed roster); requires --retain-source-snapshot.
              --target-framework <tfm> MSBuild TargetFramework property for semantic load.
              --webforms-iis-mount <URL-prefix=repo-relative-root>
                                       Map one IIS application mount for root-relative WebForms script includes.
              --index-deps-json        Read existing bin/**/*.deps.json as stale-qualified build-output evidence; does not build.
              --index-ci-producers     Read .github/workflows/*.yml|*.yaml dotnet pack definitions as ci-defined producer evidence.
              --ci-hints <file>         Operator hints JSON (ci-hints.v1: packWorkflows[].uses, optional per-entry "configuration": the pack configuration the shared workflow runs at — operator knowledge the scanned tree cannot carry; 0.4.10 releases configuration-conditioned identity branches under it) — a job-level reusable-workflow call to a hinted workflow means this repo publishes; unclaimed SDK projects become ci producers (derived ids).
              --restore                Run dotnet restore for selected solution/project targets before semantic load.
              --binlog <path>          Explicit local MSBuild binary log to ingest offline. Repeatable; never discovered.
              --binlog-commit-sha <sha>
                                       Required with --binlog and must match the repository commit detected by TraceMap.
              --compiled-input <path>  Explicit primary managed assembly. Repeatable; never discovered.
              --compiled-dependency <path>
                                       Explicit dependency candidate admitted under the same bounded policy. Repeatable.
              --compiled-binding-receipt <path>
                                       Optional compiled-input-binding-set.v1 receipt. Repeatable.
              --webforms-publish-receipt <path>
                                       Explicit local-only webforms-publish-binding.v1 receipt. Never discovered.
              --webforms-vb-import-context <path>
                Local Windows effective VB imports capture; source/config/provider hashes are rechecked.
                Current environment evidence only, not historical build proof. Requires re-extraction.
              --webforms-published-root <absolute-path>
                                       Optional explicit published-file root, independent of receipt location. Hash checked, never written.
              --webforms-publish-source-base <repo-relative-folder>
                                       Explicit receipt source-path base inside the repository; receipts remain unchanged.
              --pdb-input <path>       Explicit portable PDB, assembly with embedded portable PDB, or Windows PDB input. Repeatable; never discovered.
              --compiled-max-artifacts <count>
              --compiled-max-file-bytes <count>
              --compiled-max-types <count>
              --compiled-max-members <count>
              --compiled-max-text <count>
              --compiled-max-work <count>
                                       Positive deterministic compiled-input limits; max-text must be at least 71.
              --diagnostic-progress <file>
                                       Write live bounded phase checkpoints outside repo/output before analysis starts.
                                       Requires fresh checkpoint and sidecars; operational only, not completion evidence.
              --compiled-only          Exclude source inventory, MSBuild, semantic and syntax analysis. Requires explicit compiled inputs.
                                       Keeps repository identity and compiled validation; source coverage is explicitly reduced.
              --il-body-evidence        Extract bounded operand-aware IL method-body and direct-call evidence from admitted compiled inputs. Never discovered.
              --il-compiled-scalar-boundary
                                       Opt in to bounded retained static String-to-String transforms inside root scalar initializer chains.
                                       Requires opaque-root-initializers and selected roots; internal control/effects remain unmodeled.
              --il-info-message-boundary
                                       Opt in to bounded inspected SqlConnection.InfoMessage callbacks and partial post-Fill naming.
                                       Requires selected roots; event timing, names, external effects and normal return remain unproven.
              --il-external-trace-boundary
                                       Opt in to exact signed System.Web Current/Trace/Write root chains with scalar string arguments.
                                       Requires selected roots; external effects/throws remain unmodeled and conditional.
              --il-opaque-root-initializers
                                       Opt in to conditional typed-unknown root scalar initializer chains; requires --il-lifecycle-root.
                                       External effects and normal return are unproved; emits a separate opaque-entry schema when used.
              --il-lifecycle-root <sha256:0x06token>
                                       Repeatable (max 16). Explicit admitted assembly SHA-256 and method-definition token.
                                       Retain only the selected lifecycle root/constructor/callee slice, up to 1 MiB per reader.
                                       Raw IL/source lanes remain; corpus object-path/lifecycle enumeration is not performed.
              --il-max-bodies <count>
              --il-max-instructions-per-body <count>
              --il-max-locals-per-body <count>
              --il-max-exception-regions-per-body <count>
              --il-max-text <count>
              --il-max-work <count>
                                       Positive deterministic IL body/call limits shared with the rewrite lane.
              --il-rewrite-evidence     Compare operator-declared before/after managed assembly pairs and emit bounded IL rewrite identity edges. The scanner never performs or attributes the rewrite; both sides must independently pass the dual-reader IL body contract.
              --il-rewrite-before <path>
              --il-rewrite-after <path>
                                       Explicit paired inputs. Repeatable; the nth before and after declarations form one ordinal pair and both lists must have equal length.
              --il-max-rewrite-pairs <count>
                                       Positive deterministic rewrite-pair limit; declared pairs beyond it emit bounded limit gaps.
              --il-rewrite-pdb-evidence
                                       Prove Portable PDB method and sequence-point identities across declared before/after rewrite pairs. Requires --il-rewrite-evidence; each PDB side must bind its own paired assembly by exact portable content identity, and only fully proven pairs emit per-method offset-classified relationships. Never claims behavioral equivalence, source ownership, or preserved debugging behavior.
              --il-rewrite-pdb-before <path>
              --il-rewrite-pdb-after <path>
                                       Explicit paired Portable PDB files or assemblies carrying embedded portable PDBs. Repeatable; the nth PDB declarations pair with the nth declared assembly pair and both lists must match the assembly pair count.
              --il-rewrite-pdb-max-file-bytes <count>
              --il-rewrite-pdb-max-documents <count>
              --il-rewrite-pdb-max-methods <count>
              --il-rewrite-pdb-max-sequence-points <count>
              --il-rewrite-pdb-max-text <count>
              --il-rewrite-pdb-max-work <count>
                                       Positive deterministic rewrite PDB limits; max-text must be at least 71.
              --pdb-max-artifacts <count>
              --pdb-max-file-bytes <count>
              --pdb-max-documents <count>
              --pdb-max-methods <count>
              --pdb-max-sequence-points <count>
              --pdb-max-source-files <count>
              --pdb-max-source-file-bytes <count>
              --pdb-max-source-total-bytes <count>
              --pdb-max-text <count>
              --pdb-max-work <count>
                                       Positive deterministic PDB-input limits; max-text must be at least 71.
              --sql-validation-summary <path>
                                       Explicit sql-validation-summary/v1 input. Repeatable; never executed.
              --sql-validation-as-of <timestamp>
                                       Required with summaries; RFC3339 instant used for deterministic freshness.

            Outputs:
              scan-manifest.json
              facts.ndjson
              index.sqlite
              report.md
              logs/analyzer.log
              scan-receipt.json       Commit-bound sanitized operational receipt; omitted when no exact commit is available.

            Truthfulness failures (exit code 1; normal scan artifacts are not written):
              SourceInventoryIncomplete          An in-scope inventory entry could not be read.
              SourceSnapshotChangedDuringScan    Protected input bytes changed or disappeared during analysis.
                                                  When the differing input is known, the error names up to three paths.
              A commit-bound failure may write only scan-receipt.json with categorical diagnostics.
            """;
    }

    private static string ReportHelp()
    {
        return """
            Usage:
              tracemap report --index <combined.sqlite> --out <path> [--format <markdown|json>]

            Required:
              --index <path>             Combined TraceMap index from tracemap combine.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. File outputs default to markdown; directory outputs write both.

            Outputs:
              dependency-report.md and/or dependency-report.json
            """;
    }

    private static string DatabaseDesignReviewHelp()
    {
        return """
            Usage:
              tracemap database-design-review --index <index.sqlite|combined.sqlite> --out <path> [--format <markdown|json>] [bounds]

            Required:
              --index <path>             Scanner index.sqlite or combined TraceMap index.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. Directory outputs write both.
              --max-objects <n>          Maximum table/global design objects (default 500).
              --max-evidence <n>         Maximum declaration/operation/query rows (default 2000).
              --max-route-references <n> Maximum proven static route references (default 500).
              --max-gaps <n>             Maximum structured gap rows (default 1000).

            Outputs:
              database-design-review.md and database-design-review.json

            Boundaries:
              Read-side composition only. No database connection, SQL execution,
              migration execution, runtime reachability claim, or release approval.
              Single-index input reports route-path coverage as unavailable.
            """;
    }

    private static string WebFormsModernizationHelp()
    {
        return """
            Usage:
              tracemap webforms-modernization --index <index.sqlite> --out <directory> [bounds]

            Required:
              --index <path>             One immutable TraceMap scan index.
              --out <directory>          New output directory.

            Optional:
              --surface-list <path>      UTF-8 text/CSV page list; first column is a repo-relative
                                         .aspx path or a unique filename. Restricts page/event output.
              --max-surfaces <n>         Maximum surface rows (default 1000).
              --max-event-chains <n>     Maximum event chains (default 1000).
              --max-boundaries <n>       Maximum downstream boundary rows (default 1000).
              --max-identity-state <n>   Maximum identity/state rows (default 1000).
              --max-batch-data-movement <n>
                                         Maximum batch/data-movement rows (default 1000).
              --max-candidates <n>       Maximum structural candidates (default 1000).
              --max-gaps <n>             Maximum gap rows (default 1000).
              --max-depth <n>            Ordinary legacy path-enumeration depth (default 8).
                                         A bounded shortest-terminal prewalk may retain one
                                         longer witness while other branches remain partial.
              --max-paths <n>            Legacy static-flow path limit (default 1000).
              --max-traversal-work <n>   Shared legacy traversal work ceiling (default 100000).
              --max-input-facts <n>      Retained snapshot/graph fact rows (default 250000).
              --max-input-edges <n>      Loaded and derived graph edge ceiling (default 250000).
              --max-input-text-bytes <n> Retained UTF-8 input text budget (default 134217728).

            Outputs:
              webforms-modernization.json and webforms-modernization.md

            Boundaries:
              Local-only, single-snapshot static evidence composition. No runtime,
              business-capability, parity, migration-estimate, architecture, or release claim.
              Surface-list values are represented by ordered aliases and hashes; raw values
              are not copied into the packet. Unmatched or ambiguous entries remain gaps.
            """;
    }

    private static string PathsHelp()
    {
        return """
            Usage:
              tracemap paths --index <index.sqlite|combined.sqlite> --out <path> [--format <markdown|json>] [selectors]

            Required:
              --index <path>             TraceMap index or combined index.
              --out <path>               Output directory or file path.

            Selectors:
              --from-endpoint "<M> <P>"  Start from an HTTP endpoint method/path key.
              --from-symbol <symbol>     Start from matching source-local symbol candidates.
              --exact-from-symbol       Require exact symbol identity for --from-symbol.
              --from-webforms-event <id>  Start from a WebForms event/root fact or selector.
              --from-source <label>      Constrain start evidence to a source label.
              --to-surface <kind>        database-operations (source SQL + compiled database API),
                                          database-api, sql-query, sql-persistence, http-route, http-client,
                                          package-config, wcf-operation, asmx-service,
                                          asmx-operation, asmx-client, asmx-config,
                                          asmx-metadata, legacy-data, dependency-surface,
                                          remoting-endpoint, remoting-registration,
                                          remoting-channel, remoting-object, remoting-api,
                                          message-queue, message-topic, message-subscription,
                                          message-exchange, message-stream, message-event,
                                          message-channel, message-unknown.
              --surface-name <text>      Exact name, or leading/trailing * wildcard.
              --message-direction <dir>  For message surfaces: publish, consume, bind, declare, or all.
              --source-pair <a>:<b>      Constrain endpoint crossing; escape literal colons as \:.
              --classification <value>   StrongStaticPath, ProbableStaticPath,
                                          NeedsReviewStaticPath, NoBackendEvidence,
                                          ReducedCoverage, or AnalysisGap.

            Legacy flow view:
              --include-legacy-roots      Include WebForms/API/service roots in path composition.
              --view legacy-flows         Use legacy static-flow wording and schema metadata.

            Bounds:
              --max-depth <n>            Ordinary path-enumeration depth. Default: 8.
                                         A bounded shortest-terminal prewalk may retain one
                                         longer witness while other branches remain partial.
              --max-paths <n>            Default: 100.
              --max-frontier <n>         Default: 10000.

            Outputs:
              paths-report.md and/or paths-report.json
            """;
    }

    private static string RouteFlowHelp()
    {
        return """
            Usage:
              tracemap route-flow --index <combined.sqlite> --out <path> [--format <markdown|json>] [selectors]

            Required:
              --index <path>             Combined TraceMap index from tracemap combine.
              --out <path>               Output directory or file path.

            Selectors:
              --route "<M> <P>"          Select server HTTP route evidence.
              --client-call "<M> <P>"    Select client HTTP call evidence.
              --from-endpoint "<M> <P>"  Reuse paths endpoint selector grammar.
              --from-webforms-event <id> Reuse paths WebForms root selector grammar.
              --from-symbol <symbol>     Reuse paths symbol selector grammar.
              --from-source <label>      Constrain entry evidence to a source label.
              --to-surface <kind>        sql-query, sql-persistence, http-route, http-client,
                                          package-config, wcf-operation, asmx-service,
                                          asmx-operation, asmx-client, asmx-config,
                                          asmx-metadata, remoting-endpoint,
                                          remoting-registration, remoting-channel,
                                          remoting-object, remoting-api, legacy-data,
                                          dependency-surface, message-queue, message-topic,
                                          message-subscription, message-exchange,
                                          message-stream, message-event, message-channel,
                                          or message-unknown.
              --surface-name <text>      Exact name, or leading/trailing * wildcard.
              --classification <value>   StrongStaticRouteFlow, ProbableStaticRouteFlow,
                                          NeedsReviewStaticRouteFlow, NoRouteFlowEvidence,
                                          or UnknownAnalysisGap.

            Bounds:
              --max-depth <n>            Default: 8.
              --max-paths <n>            Default: 100.
              --max-frontier <n>         Default: 10000.
              --max-logic-rows <n>       Default: 200.
              --max-gaps <n>             Default: 1000.
              --exit-code                Return 1 for review, no-evidence, unknown, or blocking-gap results.

            Outputs:
              route-flow-report.md and/or route-flow-report.json

            Notes:
              Route-flow reports are static evidence only. They do not prove runtime execution, traffic, auth, dependency-injection target selection, SQL execution, or production use.
            """;
    }

    private static string PropertyFlowHelp()
    {
        return """
            Usage:
              tracemap property-flow --index <combined.sqlite> --property <selector> --out <path> [--format <markdown|json>]

            Required:
              --index <path>             Combined TraceMap index from tracemap combine.
              --property <selector>      field:, control:, binding:, model:, dto:, symbol:, or fact: selector.
              --out <path>               Output directory or file path.

            Selectors:
              field:<name>               UI field or safe visible field/control name.
              control:<name>             Form control name such as formControlName or HTML name.
              binding:<name>             Template binding expression or property path.
              model:<type>.<property>    Model or view-model property evidence.
              dto:<type>.<property>      DTO/serializer contract property evidence.
              symbol:<id-or-display>     Source-local symbol identity or safe display name.
              fact:<combinedFactId>      Exact combined_facts.combined_fact_id.

            Filters:
              --source <label>           Case-insensitive exact source label filter.
              --framework <value>        angular, razor, or any. Default: any.
              --observed-evidence <path> Optional demo metadata JSON file. Does not upgrade static lineage.

            Bounds:
              --max-roots <n>            Default: 25.
              --max-depth <n>            Default: 10.
              --max-paths <n>            Default: 100.
              --max-frontier <n>         Default: 10000.
              --max-inventory <n>        Default: 1000.
              --max-gaps <n>             Default: 1000.

            Outputs:
              property-flow-report.md and/or property-flow-report.json

            Notes:
              Property-flow reports are static evidence only. They do not prove runtime UI visibility, submitted values, branch feasibility, auth, dependency-injection target selection, SQL execution, or production use.
            """;
    }

    private static string DiffHelp()
    {
        return """
            Usage:
              tracemap diff --before <combined.sqlite> --after <combined.sqlite> --out <path> [--format <markdown|json>] [selectors]

            Required:
              --before <path>            Earlier combined TraceMap index.
              --after <path>             Later combined TraceMap index.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. File outputs default to markdown; directory outputs write both.
              --scope <value>            all, sources, endpoints, surfaces, edges, or paths. Comma-separated. Default: sources,endpoints,surfaces,edges.
              --include-paths            Enable bounded dependency path comparison.
              --allow-identity-mismatch  Continue when same source labels point at different source identities.
              --exit-code                Return exit code 1 when diff rows are present.
              --source <label>           Filter to one source label.
              --endpoint "<M> <P>"       Filter endpoint/path diffs to method/path key.
              --surface <kind>           sql-query, http-route, http-client, or package-config.
              --surface-name <text>      Exact case-insensitive surface name.
              --max-depth <n>            Path diff depth. Default: 8.
              --max-paths <n>            Path diff paths per snapshot. Default: 100.
              --max-frontier <n>         Path diff frontier cap. Default: 10000.
              --max-diff-rows <n>        Diff rows per kind. Default: 1000.
              --max-gaps <n>             Gap rows. Default: 1000.

            Outputs:
              diff-report.md and/or diff-report.json
            """;
    }

    private static string SnapshotDiffHelp()
    {
        return """
            Usage:
              tracemap snapshot-diff --before <index.sqlite> --after <index.sqlite> --out <path> [--format <markdown|json>] [selectors]

            Required:
              --before <path>            Earlier TraceMap index, single-language or combined.
              --after <path>             Later TraceMap index of the same mode.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. File outputs default to markdown; directory outputs write both.
              --scope <value>            all, sources, coverage, endpoints, contract-shapes, surfaces, graph, gaps, extractors, or paths.
              --include-paths            Reserve bounded path comparison for combined indexes.
              --allow-identity-mismatch  Continue when same source labels point at different source identities.
              --exit-code                Return exit code 1 when snapshot diff rows are present.
              --source <label>           Filter to one source label.
              --endpoint "<M> <P>"       Filter future endpoint/path evidence to method/path key.
              --surface <kind>           Filter future surface evidence.
              --surface-name <text>      Filter future surface evidence by name.
              --max-depth <n>            Path diff depth. Default: 8.
              --max-paths <n>            Path diff paths per snapshot. Default: 100.
              --max-frontier <n>         Path diff frontier cap. Default: 10000.
              --max-diff-rows <n>        Diff rows per kind. Default: 1000.
              --max-gaps <n>             Gap rows. Default: 1000.

            Outputs:
              snapshot-diff-report.md and/or snapshot-diff-report.json
            """;
    }

    private static string ContractDiffHelp()
    {
        return """
            Usage:
              tracemap contract-diff --before <index.sqlite> --after <index.sqlite> --out <path> [--format <markdown|json>] [selectors]

            Required:
              --before <path>            Earlier TraceMap index, single-language or combined.
              --after <path>             Later TraceMap index of the same mode.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. File outputs default to markdown; directory outputs write both.
              --scope <value>            all, endpoints, dto-types, dto-properties, methods, request-response, or route-shapes.
              --exit-code                Return exit code 1 only for Added, Removed, or ChangedEvidence rows.
              --source <label>           Filter combined indexes to one source label.
              --endpoint "<M> <P>"       Filter endpoint/route evidence to method/path key.
              --type <name>              Filter DTO/type evidence by exact safe identity or display name.
              --property <name>          Filter DTO property/member evidence by exact name.
              --change-kind <kind>       endpoint, dto-type, dto-property, method, request-response, or route-shape.
              --max-diff-rows <n>        Diff rows per kind. Default: 1000.
              --max-evidence-rows <n>    Reserved evidence row budget. Default: 500.
              --max-gaps <n>             Gap rows. Default: 1000.

            Outputs:
              contract-diff-report.md and/or contract-diff-report.json
            """;
    }

    private static string ImpactHelp()
    {
        return """
            Usage:
              tracemap impact --before <combined.sqlite> --after <combined.sqlite> --out <path> [--format <markdown|json>] [selectors]

            Required:
              --before <path>            Earlier combined TraceMap index.
              --after <path>             Later combined TraceMap index.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. File outputs default to markdown; directory outputs write both.
              --scope <value>            all, sources, coverage, endpoints, surfaces, edges, or paths. Comma-separated. Default: sources,coverage,endpoints,surfaces,edges.
              --include-paths            Include bounded before/after path context for changed endpoint, surface, and edge items.
              --allow-identity-mismatch  Continue when same source labels point at different source identities.
              --exit-code                Return exit code 1 when impact items are present.
              --source <label>           Filter to one source label.
              --endpoint "<M> <P>"       Filter endpoint/path evidence to method/path key.
              --surface <kind>           sql-query, http-route, http-client, or package-config.
              --surface-name <text>      Exact case-insensitive surface name.
              --max-impact-items <n>     Impact rows. Default: 100.
              --max-paths-per-item <n>   Path rows per item when path evidence is included. Default: 5.
              --max-path-queries <n>     Reserved path-context query cap. Default: 50.
              --max-depth <n>            Path diff depth. Default: 8.
              --max-frontier <n>         Path diff frontier cap. Default: 10000.
              --max-gaps <n>             Gap rows. Default: 1000.

            Outputs:
              impact-report.md and/or impact-report.json
            """;
    }

    private static string ReverseImpactHelp()
    {
        return """
            Usage:
              tracemap reverse-impact --index <index.sqlite> --selector <id-or-name> --depth <1-20> --out <result.json> [options]

            Required:
              --index <path>             Standard single-scan TraceMap SQLite index.
              --selector <value>         Exact canonical symbol ID or exact unambiguous display name.
              --depth <1-20>             Explicit bounded reverse traversal depth.
              --out <result.json>        New file for machine-readable tracemap.reverse-impact.v1 output.

            Optional:
              --relation <value>         calls, references, inheritance, http, database, or mapping. Repeat or comma-separate.
              --exclude-contained-members Do not expand a type seed to proven directly contained members.
              --max-input-facts <n>      Maximum facts loaded, from 1 through 1000000. Default: 1000000.
              --max-traversal-states <n> Processed states, from 1 through 1000000. Default: 100000.
              --max-frontier <n>         Retained frontier, from 1 through 1000000. Default: 10000.
              --max-results <n>          Emitted results, from 1 through 1000000. Default: 10000.

            Notes:
              This command reads but does not mutate the supplied index. Combined or mixed-snapshot indexes fail closed.
              Existing output paths are rejected so filesystem aliases cannot overwrite an input artifact.
              Results are deterministic static evidence, not runtime reachability, risk, release approval, or proof of safety.
              Ambiguous selectors return candidates and a gap without selecting a symbol heuristically.
            """;
    }

    private static string ReverseHelp()
    {
        return """
            Usage:
              tracemap reverse --index <combined.sqlite> --out <path> [--format <markdown|json>] [selectors]

            Required:
              --index <path>             Combined TraceMap index from tracemap combine.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. File outputs default to markdown; directory outputs write both.
              --exit-code                Return exit code 1 when reverse roots or paths are present.
              --source <label>           Filter selected surfaces and requested roots to one source label.
              --surface <kind>           sql-query, http-route, http-client, package-config,
                                          legacy-data, message-queue, message-topic,
                                          message-subscription, message-exchange,
                                          message-stream, message-event, message-channel,
                                          or message-unknown.
              --surface-name <text>      Exact case-insensitive surface name.
              --message-direction <dir>  For message surfaces: publish, consume, bind, declare, or all.
              --to <target>              endpoints, symbols, sources, or all. Default: endpoints.
              --max-surfaces <n>         Selected surfaces. Default: 200.
              --max-roots <n>            Reverse roots. Default: 100.
              --max-paths-per-root <n>   Paths per root. Default: 5.
              --max-depth <n>            Reverse traversal depth. Default: 8.
              --max-frontier <n>         Reverse traversal frontier cap. Default: 10000.
              --max-gaps <n>             Gap rows. Default: 1000.

            Outputs:
              reverse-report.md and/or reverse-report.json
            """;
    }

    private static string ReleaseReviewHelp()
    {
        return """
            Usage:
              tracemap release-review --before <index.sqlite> --after <index.sqlite> --out <path> [--format <markdown|json>] [selectors]

            Required:
              --before <path>            Earlier TraceMap index, single-language or combined.
              --after <path>             Later TraceMap index of the same mode.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. File outputs default to markdown; directory outputs write both.
              --scope <value>            all, sources, coverage, surfaces, contracts, api-dto, sql-schema, sql-evidence, access-evidence, packages, paths, reverse, gaps, or checklist.
              --contract-delta <path>    Include contract delta impact context.
              --sql-schema-delta <path>  Validate SQL/schema delta input and report workflow status.
              --package-delta <path>     Validate package delta input and report deferred package-upgrade status.
              --sql-validation-summary <path>
                                         Compose an explicit sql-validation-summary/v1 input. Repeatable; never executed.
              --sql-validation-as-of <timestamp>
                                         Required with summaries; RFC3339 instant used for deterministic freshness.
              --include-paths            Include bounded path context where combined indexes support it.
              --include-reverse          Include bounded reverse context where combined indexes support it.
              --include-priority         Include deterministic review priority scoring in release-review output.
              --allow-identity-mismatch  Continue when combined source labels point at different source identities.
              --source <label>           Filter to one source label.
              --endpoint "<M> <P>"       Filter endpoint/path evidence to method/path key where compatible.
              --surface <kind>           sql-query, http-route, http-client, or package-config.
              --surface-name <text>      Exact case-insensitive surface name where compatible.
              --max-findings <n>         Release findings. Default: 100.
              --max-surface-rows <n>     Top changed surface rows. Default: 50.
              --max-paths <n>            Path/reverse rows exposed by release review. Default: 25.
              --max-gaps <n>             Gap rows. Default: 1000.
              --max-checklist-items <n>  Checklist rows. Default: 50.

            Outputs:
              release-review.md and/or release-review.json
            """;
    }

    private static string AccessReviewHelp()
    {
        return """
            Usage:
              tracemap access-review create --scan-output <access-scan-directory> --out <bundle-directory> [--force] [--max-findings <1-10000>]

            Required:
              --scan-output <path>       Existing Microsoft Access scan output with the five standard TraceMap artifacts.
              --out <path>               New local review bundle directory outside the scan output.

            Optional:
              --force                    Replace only a compatible TraceMap-generated Access review bundle.
              --max-findings <n>         Bounded Access findings. Default: 1000; maximum: 10000.

            Outputs:
              README.md
              access-review-manifest.json
              release-review/release-review.md
              release-review/release-review.json
              explorer/index.html
              explorer/assets/*
              explorer/data/*

            Notes:
              The command is read-side composition only. It does not invoke Microsoft Access,
              COM, a scanner, queries, forms, reports, VBA, or macros.
              The bundle is hidden local evidence and is not approved for publication by default.
            """;
    }

    private static string PortfolioHelp()
    {
        return """
            Usage:
              tracemap portfolio --out <path> --index <index.sqlite> --label <label> [--index <path> --label <label> ...]
              tracemap portfolio --out <path> --manifest <portfolio.json>
              tracemap portfolio --out <path> --before-manifest <portfolio.json> --after-manifest <portfolio.json>

            Required:
              --out <path>               Output directory or file path.

            Inputs:
              --index <path>             TraceMap single-language or combined index. Repeatable.
              --label <label>            Label paired with each --index. Repeatable.
              --manifest <path>          Portfolio manifest with version 1.0 and inputs.
              --before-manifest <path>   Earlier portfolio manifest for source-level comparison.
              --after-manifest <path>    Later portfolio manifest for source-level comparison.

            Optional:
              --format <value>           markdown or json. Directory outputs write both.
              --source <label>           Filter to one source or combined container label.
              --group <tag>              Filter to manifest group or role tag.
              --surface <kind>           http-client, http-route, sql-query, sql-persistence, or package-config.
              --surface-name <text>      Case-insensitive contained surface name.
              --include-impact           Request deferred portfolio impact context.
              --include-paths            Request deferred path context.
              --include-reverse          Request deferred reverse context.
              --max-sources <n>          Source rows. Default: 200.
              --max-surface-rows <n>     Dependency surface rows. Default: 500.
              --max-endpoint-findings <n> Endpoint findings. Default: 500.
              --max-shared-surfaces <n>  Shared surface groups. Default: 200.
              --max-edge-rows <n>        Dependency edge rows. Default: 500.
              --max-diff-rows <n>        Source comparison rows. Default: 200.
              --max-impact-items <n>     Deferred impact item cap. Default: 100.
              --max-paths <n>            Deferred path cap. Default: 100.
              --max-roots <n>            Deferred reverse root cap. Default: 100.
              --max-depth <n>            Deferred graph depth. Default: 8.
              --max-frontier <n>         Deferred graph frontier. Default: 10000.
              --max-gaps <n>             Gap rows. Default: 1000.

            Outputs:
              portfolio-report.md and/or portfolio-report.json
            """;
    }

    private static string PackageImpactHelp()
    {
        return """
            Usage:
              tracemap package-impact --index <index.sqlite> --package-delta <delta.json> --out <path> [--format <markdown|json>] [selectors]

            Required:
              --index <path>             TraceMap single-language or combined index.
              --package-delta <path>     package-delta.v1 JSON file.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. Directory outputs write both.
              --source <label>           Filter to one source label.
              --package <name>           Filter delta changes by package name.
              --ecosystem <name>         Filter delta changes by ecosystem.
              --max-findings <n>         Finding rows. Default: 100.
              --max-gaps <n>             Gap rows. Default: 1000.
              --exit-code                Return exit code 1 when static package evidence findings are present.

            Delta schema:
              { "version": "package-delta.v1", "changes": [{ "id": "pkg-1", "packageName": "Newtonsoft.Json", "ecosystem": "nuget", "changeType": "updated", "oldVersion": "13.0.1", "newVersion": "13.0.3" }] }

            Outputs:
              package-impact-report.md and/or package-impact-report.json
            """;
    }

    private static string PackageDecisionHelp()
    {
        return """
            Usage:
              tracemap package-decision --decision <package-decision.json> (--index <index.sqlite> --label <label> ... | --manifest <portfolio.json> | --before-manifest <p.json> --after-manifest <p.json>) --out <path> [options]

            Required:
              --decision <path>          package-decision.v1 external record file.
              --index <path>             TraceMap single/combined index; repeat with one --label per input.
              --label <label>            Stable input label; repeat in the same order as --index.
              --manifest <path>          Existing portfolio manifest v1.0; mutually exclusive with --index.
              --before-manifest <path>   Portfolio manifest v1.0 for the before snapshot; paired with --after-manifest.
              --after-manifest <path>    Portfolio manifest v1.0 for the after snapshot; mutually exclusive with --index/--manifest.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. Directory outputs write both.
              --source <label>           Filter source, container, or original source label.
              --ecosystem <name>         Filter ecosystem (also scopes deployment references).
              --decision-id <id>         Filter producer-scoped decision ID.
              --classification <rung>    Filter output correlation rung.
              --advisory-profile <path>  advisory-profile.v1 external claims file; rendered as external opinions only.
              --deployment-references <path>
                                         package-deployment-reference.v1 file; all rows render as RuntimeUnprovenReference.
              --max-findings <n>         Correlation row and artifact change cap. Default: 200.
              --max-gaps <n>             Gap row cap. Default: 1000.
              --include-paths            Attach bounded package-config graph context.
              --include-reverse          Attach bounded reverse graph context.
              --max-depth <n>            Optional context traversal bound. Default: 8.
              --max-paths <n>            Optional forward context row cap. Default: 100.
              --max-frontier <n>         Optional graph frontier bound. Default: 10000.
              --max-roots <n>            Optional reverse context row cap. Default: 100.
              --max-paths-per-root <n>   Optional reverse path bound. Default: 5.
              --as-of <RFC3339 UTC>      Deterministic effectiveness context.
              --exit-code                Return 1 only for exact reject/revoke matches; quarantine is non-terminal.

            Outputs:
              package-decision-report.md and/or package-decision-report.json

            The command reports producer-supplied state and static evidence only. It does not
            authenticate producers, fetch or execute packages, or enforce admission/revocation.
            Before/after artifact changes are cross-snapshot portfolio evidence, not a single
            coherent release state. Advisory claims are external producer opinions. Deployment
            references are runtime-unproven and never count as exact matches.
            """;
    }

    private static string VaultHelp()
    {
        return """
            Usage:
              tracemap vault export --combined-index <combined.sqlite> --out <vault-output> [--format <markdown|json|markdown,json>]
              tracemap vault export --paths-report <paths-report.json> --out <vault-output>
              tracemap vault export --reverse-report <reverse-report.json> --out <vault-output>
              tracemap vault export --property-flow-report <property-flow-report.json> --out <vault-output>

            Inputs:
              --combined-index <path>          Existing combined TraceMap SQLite index. Read-only.
              --paths-report <path>            Existing paths-report.json. Repeatable.
              --reverse-report <path>          Existing reverse-report.json. Repeatable.
              --property-flow-report <path>    Existing property-flow-report.json. Repeatable; terminal-context navigation remains hidden/local.
              --source-claim-catalog <path>    source-claim-catalog.v1 JSON for demo/public promotion.

            Options:
              --out <path>                     Output vault directory.
              --minimum-claim-level <value>    hidden, demo-safe, or public-safe. Default: hidden.
              --date <yyyy-MM>                 Required for demo-safe and public-safe deterministic output.
              --format <value>                 markdown, json, or markdown,json. Default: markdown,json.
              --dry-run                        Validate and list planned files without writing.
              --force                          Replace stale generated files after validation.

            Outputs:
              graph.json, README.md, index.md, and deterministic Markdown notes.

            Notes:
              The vault is a local navigation aid over static evidence. It does not prove runtime behavior, deployment, release safety, vulnerabilities, production traffic, or impact.
            """;
    }

    private static string DocsExportHelp()
    {
        return """
            Usage:
              tracemap docs-export --index <index-or-combined.sqlite> --out <docs-output> [--format <markdown|jsonl|markdown,jsonl>]

            Inputs:
              --index <path>                    Existing TraceMap scan or combined SQLite index. Read-only.
              --route-flow-report <path>        Existing route-flow JSON report. Repeatable.
              --property-flow-report <path>     Existing property-flow JSON report. Repeatable.
              --paths-report <path>             Existing paths-report JSON. Repeatable.
              --reverse-report <path>           Existing reverse-report JSON. Repeatable.
              --combined-report <path>          Existing combined dependency report JSON. Repeatable.
              --release-review-report <path>    Existing release-review JSON. Repeatable.
              --vault-graph <path>              Existing vault graph JSON. Schema gaps are emitted unless compatible.
              --evidence-pack <path>            Existing evidence-pack JSON. Repeatable.
              --webforms-packet <path>          Existing webforms-modernization-packet.v1 JSON. Repeatable.
              --source-claim-catalog <path>     source-claim-catalog.v1 JSON for demo/public promotion.

            Options:
              --out <path>                      Output docs directory.
              --minimum-claim-level <value>     hidden, demo-safe, or public-safe. Default: hidden.
              --families <value>                Comma-separated closed family list.
              --format <value>                  markdown, jsonl, or markdown,jsonl. Default: markdown,jsonl.
              --date <yyyy-MM>                  Required for demo-safe and public-safe deterministic output.
              --dry-run                         Validate and list planned files without writing.
              --force                           Replace stale generated files after validation.

            Outputs:
              manifest.json, query-recipes.json, chunks.jsonl, README.md, index.md, QUERY_RECIPES.md, and chunk Markdown files depending on --format.

            Notes:
              Docs export emits deterministic evidence documents for external systems. TraceMap does not call LLMs, generate embeddings, write vector databases, prompt-classify claims, rank retrieval, or answer questions.
            """;
    }

    private static string BaselineHelp()
    {
        return """
            Usage:
              tracemap baseline create --scan-output <path> --label <neutral-slug> --purpose <neutral-slug> --out <path> [--dry-run]
              tracemap baseline validate --manifest <baseline-manifest.json>
              tracemap baseline compare --baseline <baseline-manifest.json> --candidate <baseline-manifest.json> --out <path>

            Create required:
              --scan-output <path>       Existing TraceMap scan output under samples/ or ignored .tmp storage.
              --label <neutral-slug>     Neutral sample label. Paths, remotes, hostnames, and identity-looking labels are rejected.
              --purpose <neutral-slug>   Neutral baseline purpose such as original-parser-snapshot.
              --out <path>               .tmp/legacy-baselines/<baseline-id> or .kiro/baselines/legacy/<baseline-id>.

            Create optional:
              --classification <value>   public-safe or local-only. Default: public-safe.
              --created-at <yyyy-MM>     Fixture-pinned creation period for deterministic output.
              --public-source            Allow public repository identity hash and commit SHA.
              --dry-run                  Report safety classification without writing output files.

            Compare optional:
              --migration-map <path>     legacy-baseline-migration-map.v1 JSON file for schema, rule, or fact renames.
              --generated-at <yyyy-MM>   Fixture-pinned comparison period for deterministic output.

            Outputs:
              baseline-manifest.json, baseline-summary.md, comparison.json, comparison.md
            """;
    }

    private static string EvidencePackHelp()
    {
        return """
            Usage:
              tracemap evidence-pack create --input <path> --input-kind <kind> --label <neutral-slug> --purpose <neutral-slug> --claim-level <local-only|demo-safe|public-safe> --date <yyyy-MM> --out <path> [--dry-run]
              tracemap evidence-pack validate --pack <evidence-pack.json> [--expected-claim-level <local-only|demo-safe|public-safe>]
              tracemap evidence-pack promote --pack <evidence-pack.json> --markdown <evidence-pack.md> --out docs/evidence-packs/legacy/<pack-id> [--force] [--dry-run]

            Create required:
              --input <path>             Existing redacted summary, baseline manifest, or scan output.
              --input-kind <kind>        legacy-validation-summary, public-demo-summary, legacy-baseline, or scan-output.
              --label <neutral-slug>     Neutral sample label. Paths, remotes, hostnames, and identity-looking labels are rejected.
              --purpose <neutral-slug>   Neutral evidence-pack purpose such as legacy-validation-proof.
              --claim-level <value>      local-only, demo-safe, or public-safe.
              --out <path>               Usually .tmp/legacy-evidence-packs/<pack-id>.

            Create optional:
              --date <yyyy-MM>           Required for demo-safe and public-safe deterministic output.
              --dry-run                  Build and validate the pack without writing files.

            Validate optional:
              --expected-claim-level <value>  Fail when the pack claim level differs.

            Promote optional:
              --force                    Replace an existing approved promotion destination.
              --dry-run                  Validate promotion inputs without copying files.

            Outputs:
              evidence-pack.json, evidence-pack.md, validation-result.json
            """;
    }

    private static string ExplorerHelp()
    {
        return """
            Usage:
              tracemap explorer generate --input <artifact-dir> --out <explorer-output> [--safety-profile <public-demo|hidden-local>] [--force]

            Required:
              --input <artifact-dir>      Directory containing generated TraceMap artifacts such as scan-manifest.json and facts.ndjson.
              --out <explorer-output>     Output directory for the local static explorer.

            Optional:
              --safety-profile <value>    public-demo (default) or hidden-local.
              --force                     Overwrite prior TraceMap-generated explorer output.

            Outputs:
              index.html
              assets/explorer.css
              assets/explorer.js
              data/explorer-manifest.json
              data/explorer-data.json
              README.md

            Notes:
              The explorer is a local generated artifact, not the public tracemap.tools site.
              It renders selected generated artifacts and does not rescan source code,
              query databases, call services, or derive new impact conclusions.
            """;
    }

    private static string ReduceHelp()
    {
        return """
            Usage:
              tracemap reduce --index <path> --contract-delta <path> --out <path>
              tracemap reduce --index <path> --sql-schema-delta <path> --out <path>

            Required:
              --index <path>             Existing TraceMap index.sqlite.
              --contract-delta <path>    Contract delta JSON file. Mutually exclusive with --sql-schema-delta.
              --sql-schema-delta <path>  SQL/schema delta JSON file. Mutually exclusive with --contract-delta.
              --out <path>               Output directory, impact-report.md, or impact-report.json path.

            Optional:
              --format <value>           markdown or json. Directory outputs write both.
              --scope <value>            all or comma-separated contract kinds. Default: all.
              --source <label>           Combined-index source label filter.
              --change-id <id>           v2 contract-delta change id filter.
              --kind <kind>              Filter to one v2 contract kind.
              --table <name>             Filter SQL/schema changes by table selector.
              --column <name>            Filter SQL/schema changes by column or mapped-name selector.
              --query-shape <hash>       Filter SQL/schema changes by query shape hash.
              --endpoint "<M> <P>"       Filter endpoint contract changes by method/path.
              --surface <kind>           Filter dependency-surface contract changes by kind.
              --include-paths            Request bounded combined-index path context.
              --include-reverse          Request bounded combined-index reverse context.
              --exit-code                Return 1 for actionable findings; SQL/schema review-tier findings return 0.
              --max-findings <n>         Finding rows. Default: 100.
              --max-evidence-rows <n>    Evidence rows across all findings. Default: 500.
              --max-paths-per-change <n> Reserved path context cap. Default: 5.
              --max-context-queries <n>  Reserved context query cap. Default: 50.
              --max-gaps <n>             Gap rows. Default: 1000.

            Outputs:
              impact-report.md and/or impact-report.json
            """;
    }

    private static string FlowHelp()
    {
        return """
            Usage:
              tracemap flow --index <path> --symbol <symbol-or-fragment> --out <path> [--max-depth <n>] [--max-paths <n>]

            Required:
              --index <path>             Existing TraceMap index.sqlite.
              --symbol <symbol>          Source parameter symbol or fragment to trace.
              --out <path>               Output directory or flow-report.md path.

            Optional:
              --max-depth <n>            Maximum forwarding edges per path. Default: 5.
              --max-paths <n>            Maximum paths to write. Default: 50.

            Outputs:
              flow-report.md
            """;
    }

    private static string RelateHelp()
    {
        return """
            Usage:
              tracemap relate --index <path> --symbol <symbol-or-fragment> --out <path> [--direction <incoming|outgoing|both>] [--max-depth <n>] [--max-paths <n>]

            Required:
              --index <path>             Existing TraceMap index.sqlite.
              --symbol <symbol>          Symbol ID/display name fragment to trace.
              --out <path>               Output directory or relationship-report.md path.

            Optional:
              --direction <value>        incoming, outgoing, or both. Default: both.
              --max-depth <n>            Maximum relationship edges per path. Default: 5.
              --max-paths <n>            Maximum paths to write. Default: 100.

            Outputs:
              relationship-report.md
            """;
    }

    private static string ExportHelp()
    {
        return """
            Usage:
              tracemap export --index <path> --out <path> [--format <json|mermaid>]

            Required:
              --index <path>             Existing TraceMap index.sqlite.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           json or mermaid. Default: json.

            Outputs:
              index-export.json or relationships.mmd
            """;
    }

    private static string EndpointsHelp()
    {
        return """
            Usage:
              tracemap endpoints --client-index <path> --server-index <path> --out <path> [--format <markdown|json>] [--client-label <label>] [--server-label <label>]

            Required:
              --client-index <path>      Client TraceMap index.sqlite.
              --server-index <path>      Server TraceMap index.sqlite.
              --out <path>               Output directory or file path.

            Optional:
              --format <value>           markdown or json. File outputs default to markdown; directory outputs write both.
              --client-label <label>     Human-readable client source label.
              --server-label <label>     Human-readable server source label.

            Outputs:
              endpoint-report.md and/or endpoint-report.json
            """;
    }

    private static string CombineHelp()
    {
        return """
            Usage:
              tracemap combine --index <path> [--index <path>] --out <combined.sqlite> [--label <label>]

            Required:
              --index <path>             Existing TraceMap index.sqlite. Repeat or comma-separate for multiple.
              --out <path>               Output combined SQLite database path.

            Optional:
              --label <label>            Source label. Provide none, or one per --index.

            Outputs:
              combined.sqlite with index_sources, combined_facts, combined_symbols, dependency tables, and derived-row placeholders.
        """;
    }

}
