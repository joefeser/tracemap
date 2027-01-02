using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceMap.Reporting;
using TraceMap.Cli;
using TraceMap.Core;
using static TraceMap.Tests.WebFormsReviewExecutionShared;
using Fixture = TraceMap.Tests.WebFormsReviewExecutionShared.Fixture;

namespace TraceMap.Tests;

// Split of the former single 23.6-minute serialized class into runtime-weighted
// siblings (trx-measured; xunit serializes tests within a class but parallelizes
// across classes). Every sibling name deliberately contains the substring
// WebFormsReviewExecutionTests so existing --filter lanes keep matching the whole
// family. Test bodies move verbatim; shared plumbing (JsonOptions, Scan, Hash,
// RewriteCheckpoint, the Fixture) lives in WebFormsReviewExecutionShared, imported
// with `using static` so moved bodies compile unchanged. Runtime weights (baseline
// trx, per class): QueryEvidence ~6.5 min (the Query_only_consumes theory alone is
// 6.4 min serialized and caps further per-class gains), ReportsAndRecovery ~4.8,
// ToolLocation ~3.5, original ~3.4, StatusAndPhaseUsage ~3.0, Relocation ~2.4.

internal static class WebFormsReviewExecutionShared
{
    internal static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    internal static void RewriteCheckpoint(WebFormsReviewExecutionShared.Fixture fixture, WebFormsReviewCheckpoint checkpoint)
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            checkpoint with { CheckpointPayloadSha256 = "" }, JsonOptions)));
        File.WriteAllText(Path.Combine(fixture.Run, "checkpoints", checkpoint.Sequence.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".json"),
            JsonSerializer.Serialize(checkpoint with { CheckpointPayloadSha256 = digest }, JsonOptions));
    }

    internal static Task<int> Scan(string[] args, TextWriter output, TextWriter error, CancellationToken token) =>
        TraceMapCommand.RunAsync(["scan", .. args], output, error, token);
    internal static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant(); }

    internal sealed class Fixture : IDisposable
    {
        public string Root { get; }
        public string Source => Path.Combine(Root, "source");
        public string Published => Path.Combine(Root, "published");
        public string Run => Path.Combine(Root, "run");
        public string Manifest => Path.Combine(Run, "run-manifest.json");
        public string ConfigPath => Path.Combine(Root, "config.json");
        public WebFormsReviewConfig Config { get; set; }
        public StringWriter Output { get; } = new();
        public StringWriter Error { get; } = new();
        public Fixture(string pathSuffix = "")
        {
            Root = WebFormsReviewPreflightCommand.PhysicalPath(Path.Combine(Path.GetTempPath(), "tracemap native execution #&%-" + Guid.NewGuid().ToString("N") + pathSuffix));
            Directory.CreateDirectory(Path.Combine(Source, "Pages"));
            Directory.CreateDirectory(Path.Combine(Source, "Unselected"));
            Directory.CreateDirectory(Published);
            File.WriteAllText(Path.Combine(Source, "Pages", "Lookup.aspx"), "<%@ Page Language=\"VB\" CodeFile=\"Lookup.aspx.vb\" Inherits=\"Lookup\" %>");
            File.WriteAllText(Path.Combine(Source, "Pages", "Lookup.aspx.vb"), "Public Class Lookup\n Public Sub Load()\n End Sub\nEnd Class\n");
            File.WriteAllText(Path.Combine(Source, "Pages", "Ignored.vbproj"), "<Project/>");
            File.WriteAllText(Path.Combine(Source, "Unselected", "Other.vb"), "Public Class Other\nEnd Class\n");
            var repo = FindRepoRoot();
            File.Copy(Path.Combine(repo, "samples", "compiled-dotnet-evidence", "csharp", "bin", "Debug", "net10.0", "CompiledEvidence.CSharp.dll"), Path.Combine(Published, "Public.dll"));
            foreach (var args in new[] { new[] { "init", "-q" }, new[] { "config", "user.name", "Public test" },
                new[] { "config", "user.email", "public@example.invalid" }, new[] { "add", "." }, new[] { "commit", "-qm", "public source" } })
            {
                using var process = new Process { StartInfo = new("git") { WorkingDirectory = Source,
                    RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false } };
                foreach (var arg in args) process.StartInfo.ArgumentList.Add(arg);
                process.Start(); var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
                Assert.True(process.WaitForExit(10_000)); Task.WaitAll(stdout, stderr); Assert.Equal(0, process.ExitCode);
            }
            Config = new(WebFormsReviewPreflightCommand.ConfigSchema, "fresh", Source, GitMetadataProvider.Detect(Source).CommitSha,
                "projectless", null, [], ["Pages"], "selected", ["Pages/Lookup.aspx"], Published, ["Public.dll"], [], [], [], [], null, new());
        }
        public async Task Preflight()
        {
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config, JsonOptions));
            Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "preflight", "--config", ConfigPath, "--out", Run], Output, Error));
            Output.GetStringBuilder().Clear(); Error.GetStringBuilder().Clear();
        }
        public void WritePublishReceipt(string? mutation = null)
        {
            Directory.CreateDirectory(Path.Combine(Published, "bin"));
            Directory.CreateDirectory(Path.Combine(Published, "Pages"));
            Directory.CreateDirectory(Path.Combine(Published, "receipts"));
            File.Copy(Path.Combine(Published, "Public.dll"), Path.Combine(Published, "bin", "Public.dll"));
            File.WriteAllText(Path.Combine(Published, "Pages", "Lookup.aspx.compiled"), "<preserve virtualPath=\"/Pages/Lookup.aspx\" assembly=\"Public\" type=\"Public.GeneratedPage\" />");
            var sources = new[] { "Pages/Lookup.aspx", "Pages/Lookup.aspx.vb" }.Select(path => new
            { path, sha256 = mutation == "source-hash" ? new string('a', 64) : Hash(Path.Combine(Source, path)) }).ToArray();
            var sourceDigest = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", sources.Select(source => source.path + ":" + source.sha256)) + "\n"))).ToLowerInvariant();
            var published = new[]
            {
                new { path = mutation == "escape" ? "../bin/Public.dll" : "bin/Public.dll", sha256 = Hash(Path.Combine(Published, "bin", "Public.dll")), kind = "assembly" },
                new { path = "Pages/Lookup.aspx.compiled", sha256 = Hash(Path.Combine(Published, "Pages", "Lookup.aspx.compiled")), kind = "compiled-map" }
            };
            var receipt = new
            {
                schemaVersion = "webforms-publish-binding.v1", visibility = "local-only", sourceCommitSha = mutation == "commit" ? new string('a', 40) : Config.SourceCommitSha,
                receiptGeneratorSha256 = Hash(typeof(WebFormsReviewExecutionTests).Assembly.Location),
                compilerSha256 = new string('a', 64), compilerProvenance = "unavailable-public-input-membership-test-not-build-proof",
                boundedInputSha256 = sourceDigest, sourceFiles = mutation == "duplicate" ? [.. sources, sources[0]] : sources,
                publishedFiles = published,
                pages = new[] { new { virtualPath = "/Pages/Lookup.aspx", sourcePath = mutation == "page" ? "Pages/Other.aspx" : "Pages/Lookup.aspx", assembly = "Public", generatedType = "Public.GeneratedPage", mapPath = "Pages/Lookup.aspx.compiled" } }
            };
            File.WriteAllText(Path.Combine(Published, "receipts", "publish.json"), JsonSerializer.Serialize(receipt, JsonOptions));
            Config = Config with { PrimaryAssemblies = mutation == "undeclared-dll" ? ["Public.dll"] : ["bin/Public.dll"],
                PageMaps = ["Pages/Lookup.aspx.compiled"], PublishReceiptRelativePath = "receipts/publish.json" };
        }
        public void AddPublicEventFixture(string sourceFolder = "Pages", bool http = false)
        {
            File.WriteAllText(Path.Combine(Source, "Pages", "Lookup.aspx"), "<%@ Page Language=\"VB\" CodeFile=\"Lookup.aspx.vb\" Inherits=\"Lookup\" %>\n<asp:DropDownList ID=\"Names\" runat=\"server\" OnInit=\"Names_Init\" />");
            File.WriteAllText(Path.Combine(Source, "Pages", "Lookup.aspx.vb"), "Public Class Lookup\n Protected Sub Names_Init(sender As Object, e As System.EventArgs)\n  System.Console.WriteLine(\"public fixture\")\n End Sub\nEnd Class\n");
            if (http)
                File.WriteAllText(Path.Combine(Source, "Pages", "Lookup.aspx.vb"), "Public Class Lookup\n Protected Sub Names_Init(sender As Object, e As System.EventArgs)\n  SendRequest()\n End Sub\n Private Sub SendRequest()\n  Dim client As New System.Net.WebClient()\n  client.UploadString(\"https://example.invalid/test\", \"public fixture\")\n End Sub\nEnd Class\n");
            if (sourceFolder != "Pages")
            {
                Directory.Move(Path.Combine(Source, "Pages"), Path.Combine(Source, sourceFolder));
                Config = Config with { SourceFolders = [sourceFolder], PageRelativePaths = [$"{sourceFolder}/Lookup.aspx"] };
            }
            foreach (var arguments in new[] { new[] { "add", "." }, new[] { "commit", "-qm", "public event fixture" } })
            {
                var start = new ProcessStartInfo("git") { WorkingDirectory = Source, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                foreach (var argument in arguments) start.ArgumentList.Add(argument);
                using var process = Process.Start(start)!;
                var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
                Assert.True(process.WaitForExit(10_000)); Task.WaitAll(stdout, stderr); Assert.Equal(0, process.ExitCode);
            }
            Config = Config with { SourceCommitSha = GitMetadataProvider.Detect(Source).CommitSha };
        }
        public Task<int> Execute(string action, LocalReviewScanRunner runner, CancellationToken token = default)
        {
            Output.GetStringBuilder().Clear(); Error.GetStringBuilder().Clear();
            return WebFormsReviewExecutionCommand.RunWithAttachmentAsync([action, "--run", Run], Output, Error, runner,
                WebFormsReviewAttachmentExecution.WriteAsync, token);
        }
        public Task<int> ExecuteAttachment(string action, WebFormsReviewAttachmentRunner runner, CancellationToken token = default)
        {
            Output.GetStringBuilder().Clear(); Error.GetStringBuilder().Clear();
            return WebFormsReviewExecutionCommand.RunWithAttachmentAsync([action, "--run", Run], Output, Error,
                (_, _, _, _) => throw new InvalidOperationException("must not source scan"), runner, token);
        }
        public Task<int> ExecuteReports(string action, WebFormsReviewReportRunner runner, CancellationToken token = default)
        {
            Output.GetStringBuilder().Clear(); Error.GetStringBuilder().Clear();
            return WebFormsReviewExecutionCommand.RunWithReportsAsync([action, "--run", Run], Output, Error,
                (_, _, _, _) => throw new InvalidOperationException("must not source scan"),
                WebFormsReviewAttachmentExecution.WriteAsync, runner, token);
        }
        public async Task<string> PreflightAttachment(int? manifestBytes = null)
        {
            var parent = Path.Combine(Root, "retained-parent");
            Assert.Equal(0, await TraceMapCommand.RunAsync(["scan", "--repo", Source, "--out", parent,
                "--include", "Pages/**", "--exclude", "**/*.vbproj", "--retain-source-snapshot"], TextWriter.Null, TextWriter.Null));
            if (manifestBytes is int size)
            {
                var path = Path.Combine(parent, "scan-manifest.json");
                var manifest = JsonSerializer.Deserialize<ScanManifest>(File.ReadAllText(path), JsonOptions)!
                    with { TargetFrameworks = Enumerable.Repeat("", 64).ToArray() };
                var baseBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions).Length;
                // Keep each modeled JSON string within the evidence index token budget.
                var contentBytes = size - baseBytes;
                var frameworks = Enumerable.Range(0, 64).Select(i =>
                    new string('a', contentBytes / 64 + (i < contentBytes % 64 ? 1 : 0))).ToArray();
                var json = JsonSerializer.Serialize(manifest with { TargetFrameworks = frameworks }, JsonOptions);
                File.WriteAllText(path, json);
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(parent, "index.sqlite"), Pooling = false }.ToString());
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "update scan_manifest set manifest_json=$json";
                command.Parameters.AddWithValue("$json", json);
                command.ExecuteNonQuery();

                var retentionPath = Path.Combine(parent, SourceSnapshotRetention.ManifestName);
                var retained = JsonSerializer.Deserialize<SourceSnapshotRetentionManifest>(File.ReadAllText(retentionPath), JsonOptions)!
                    with { ScanManifestSha256 = Hash(path) };
                retained = retained with { BoundedInputSha256 = SourceSnapshotRetention.InputDigest(retained) };
                File.WriteAllText(retentionPath, JsonSerializer.Serialize(retained, JsonOptions));
            }
            Config = Config with { Operation = "attach", ParentScanRoot = parent };
            await Preflight();
            return parent;
        }
        public WebFormsReviewPreflightManifest Plan() => JsonSerializer.Deserialize<WebFormsReviewPreflightManifest>(File.ReadAllText(Manifest), JsonOptions)!;
        public WebFormsReviewCheckpoint LastCheckpoint() => JsonSerializer.Deserialize<WebFormsReviewCheckpoint>(File.ReadAllText(
            Directory.GetFiles(Path.Combine(Run, "checkpoints"), "*.json").Order(StringComparer.Ordinal).Last()), JsonOptions)!;
        private static string FindRepoRoot()
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "AGENTS.md")) && Directory.Exists(Path.Combine(directory.FullName, "samples"))) return directory.FullName;
            throw new InvalidOperationException("Public fixture unavailable");
        }
        public void Dispose()
        {
            Output.Dispose(); Error.Dispose();
            // Some cases relocate the source repository inside Root. Clean the
            // whole owned temporary tree rather than only its original Git path.
            TempDirectory.DeleteTree(Root);
        }
    }

}

public sealed class WebFormsReviewExecutionTests
{
    [Fact]
    public async Task Render_sorts_pages_by_normalized_folder_and_filename_and_controls_by_identifier()
    {
        using var fixture = new Fixture();
        fixture.AddPublicEventFixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));

        var checkpoint = fixture.LastCheckpoint();
        var reportPath = Path.Combine(fixture.Run, checkpoint.Reports!.ReportAttempt);
        var handoff = JsonSerializer.Deserialize<NativeWebFormsReviewHandoff>(
            File.ReadAllText(Path.Combine(reportPath, "handoff.local.json")), JsonOptions)!;
        var original = handoff.Packet.Surfaces.First(surface => surface.Controls.Count > 0);
        var controls = new[]
        {
            original.Controls[0] with { DeclaredId = "z" },
            original.Controls[0] with { DeclaredId = "a" },
            original.Controls[0] with { DeclaredId = "A" }
        };
        var shuffledPaths = new[] { "folder/b.aspx", "z.aspx", "Folder\\a.aspx", "A.aspx", "Folder/A.aspx" };
        var surfaces = shuffledPaths.Select(path => original with
        {
            Evidence = original.Evidence with { FilePath = path },
            Controls = controls
        }).ToArray();
        var renderedHandoff = handoff with
        {
            Packet = handoff.Packet with { Surfaces = surfaces }
        };
        using var writer = new StringWriter();
        WebFormsReviewReportExecution.Render(writer, renderedHandoff, 0, 0, 0, CancellationToken.None);
        var html = writer.ToString();

        var expectedPageOrder = new[] { "A.aspx", "z.aspx", "Folder/A.aspx", "Folder\\a.aspx", "folder/b.aspx" };
        var pagePositions = expectedPageOrder.Select(path => html.IndexOf(path, StringComparison.Ordinal)).ToArray();
        Assert.All(pagePositions, position => Assert.True(position >= 0));
        Assert.Equal(pagePositions.Order().ToArray(), pagePositions);
        Assert.Contains("Folder\\a.aspx", html, StringComparison.Ordinal);
        Assert.Contains("folder/b.aspx", html, StringComparison.Ordinal);

        var firstRowStart = html.IndexOf("<tr><td data-label=\"Page / controls\">A.aspx", StringComparison.Ordinal);
        var nextRowStart = html.IndexOf("<tr><td data-label=\"Page / controls\">z.aspx", StringComparison.Ordinal);
        Assert.True(firstRowStart >= 0);
        Assert.True(nextRowStart > firstRowStart);
        var firstRow = html[firstRowStart..nextRowStart];
        var controlPositions = new[] { "<li>A (", "<li>a (", "<li>z (" }
            .Select(identifier => firstRow.IndexOf(identifier, StringComparison.Ordinal)).ToArray();
        Assert.All(controlPositions, position => Assert.True(position >= 0));
        Assert.Equal(controlPositions.Order().ToArray(), controlPositions);
    }
    [Fact]
    public async Task Fresh_executes_one_normal_scan_and_resume_keeps_retained_evidence_unchanged()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        var preflightHash = Hash(fixture.Manifest);
        var called = 0;
        Assert.Equal(0, await fixture.Execute("run", async (args, output, error, token) =>
        {
            called++;
            return await Scan(args, output, error, token);
        }));
        Assert.Equal(1, called);
        var checkpoint = fixture.LastCheckpoint();
        Assert.Equal("scan-completed-reports-pending", checkpoint.State);
        Assert.Equal("review-only-static-not-runtime", checkpoint.ClaimLevel);
        Assert.True(checkpoint.FactCount > 0);
        Assert.Equal(64, checkpoint.SourceSnapshotDigest!.Length);
        Assert.Contains("UnifiedReportsPending", checkpoint.Gaps);
        Assert.Equal(Hash(typeof(WebFormsReviewExecutionCommand).Assembly.Location), checkpoint.GeneratorSha256);
        Assert.Equal(preflightHash, checkpoint.PreflightSha256);
        Assert.Equal(2, checkpoint.Sequence);
        Assert.Equal(Hash(Path.Combine(fixture.Run, "checkpoints", "0001.json")), checkpoint.PreviousCheckpointSha256);
        Assert.Equal(preflightHash, Hash(fixture.Manifest));
        var hashes = checkpoint.Artifacts.ToDictionary(item => item.RelativePath, item => Hash(Path.Combine(fixture.Run, item.RelativePath)));
        var scan = Path.Combine(fixture.Run, checkpoint.Attempt, "scan");
        var manifest = JsonSerializer.Deserialize<ScanManifest>(File.ReadAllText(Path.Combine(scan, "scan-manifest.json")), JsonOptions)!;
        Assert.NotNull(manifest.CompiledInputProvenance);
        Assert.NotNull(manifest.IlBodyProvenance);
        Assert.Contains(checkpoint.Artifacts, item => item.RelativePath.EndsWith("/" + SourceSnapshotRetention.ManifestName, StringComparison.Ordinal));
        Assert.Contains(checkpoint.Artifacts, item => item.RelativePath.EndsWith("/" + SourceSnapshotRetention.RosterName, StringComparison.Ordinal));
        Assert.Empty(manifest.Projects);
        var facts = File.ReadLines(Path.Combine(scan, "facts.ndjson")).Select(line => JsonSerializer.Deserialize<CodeFact>(line, JsonOptions)!).ToArray();
        Assert.DoesNotContain(facts, fact => fact.Evidence.FilePath.StartsWith("Unselected/", StringComparison.Ordinal));
        Assert.DoesNotContain(facts, fact => fact.Evidence.FilePath.EndsWith("Ignored.vbproj", StringComparison.Ordinal));
        Assert.Contains(facts, fact => fact.FactType == FactTypes.ManagedMethodDeclared);
        Assert.Contains(facts, fact => fact.FactType == FactTypes.ManagedIlBodyDeclared);
        // Resume is retained-evidence validation, not a scan of current source.
        File.AppendAllText(Path.Combine(fixture.Source, "Pages", "Lookup.aspx.vb"), "' changed current source\n");
        Assert.Equal(0, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not rescan")));
        Assert.Contains("retainedSnapshot=true;sourceRescanned=false", fixture.Output.ToString(), StringComparison.Ordinal);
        foreach (var item in hashes) Assert.Equal(item.Value, Hash(Path.Combine(fixture.Run, item.Key)));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(fixture.Run, "checkpoints"), "*.json").Length);
        Assert.Equal(preflightHash, Hash(fixture.Manifest));
        Assert.Equal(1, await fixture.Execute("run", Scan));
        Assert.Contains("RUN_ALREADY_STARTED_USE_RESUME", fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Failed_attempt_is_retained_and_resume_uses_a_fresh_owned_attempt()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(1, await fixture.Execute("run", (args, _, _, _) =>
        {
            var path = args[Array.IndexOf(args, "--out") + 1];
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "incomplete.txt"), "public incomplete output");
            return Task.FromResult(1);
        }));
        var failed = fixture.LastCheckpoint();
        Assert.Equal("scan-failed", failed.State);
        Assert.Equal("scan", failed.PhaseUsage!.Phase);
        Assert.Empty(failed.Artifacts);
        Assert.Null(failed.ScanId);
        var retained = Path.Combine(fixture.Run, failed.Attempt, "scan", "incomplete.txt");
        var before = Hash(retained);
        Assert.Equal(0, await fixture.Execute("resume", Scan));
        var completed = fixture.LastCheckpoint();
        Assert.NotEqual(failed.Attempt, completed.Attempt);
        Assert.Equal(4, completed.Sequence);
        Assert.Equal(before, Hash(retained));
    }
    [Fact]
    public async Task Cancelled_attempt_records_a_resumable_checkpoint_without_completion_claim()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Execute("run", (_, _, _, _) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        }, cancellation.Token));
        Assert.Equal("scan-cancelled", fixture.LastCheckpoint().State);
        Assert.Equal("scan", fixture.LastCheckpoint().PhaseUsage!.Phase);
        Assert.Equal(0, await fixture.Execute("resume", Scan));
    }
    [Theory]
    [InlineData("changed")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("sidecar")]
    public async Task Resume_rejects_modified_missing_extra_or_active_sidecar_artifacts(string kind)
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        var scan = Path.Combine(fixture.Run, fixture.LastCheckpoint().Attempt, "scan");
        if (kind == "changed") File.AppendAllText(Path.Combine(scan, "report.md"), "changed");
        if (kind == "missing") File.Delete(Path.Combine(scan, "facts.ndjson"));
        if (kind == "extra") File.WriteAllText(Path.Combine(scan, "extra.txt"), "extra");
        if (kind == "sidecar") File.WriteAllText(Path.Combine(scan, "index.sqlite-wal"), "active");
        Assert.Equal(1, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not rescan")));
        Assert.Equal(2, fixture.LastCheckpoint().Sequence);
        Assert.DoesNotContain("webFormsExecution=scan-completed", fixture.Output.ToString(), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("generator")]
    [InlineData("budget")]
    [InlineData("sequence")]
    [InlineData("bounded")]
    [InlineData("preflight")]
    [InlineData("state")]
    [InlineData("gaps")]
    public async Task Tool_config_and_checkpoint_tampering_fail_before_execution(string kind)
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        if (kind is "sequence" or "bounded" or "preflight" or "state" or "gaps")
        {
            Assert.Equal(1, await fixture.Execute("run", (_, _, _, _) => Task.FromResult(1)));
            var path = Path.Combine(fixture.Run, "checkpoints", "0002.json");
            var value = fixture.LastCheckpoint();
            value = kind switch
            {
                "sequence" => value with { PreviousCheckpointSha256 = new string('a', 64) },
                "bounded" => value with { BoundedInputSha256 = new string('a', 64) },
                "state" => value with { State = "scan-cancelled" },
                "gaps" => value with { Gaps = [] },
                _ => value with { PreflightSha256 = new string('a', 64) }
            };
            File.WriteAllText(path, JsonSerializer.Serialize(value, JsonOptions));
        }
        else
        {
            var plan = fixture.Plan();
            plan = kind == "generator" ? plan with { GeneratorSha256 = new string('a', 64) }
                : plan with { Configuration = plan.Configuration with { Budgets = plan.Configuration.Budgets with { IlMaxWork = 1 } } };
            File.WriteAllText(fixture.Manifest, JsonSerializer.Serialize(plan, JsonOptions));
        }
        Assert.Equal(1, await fixture.Execute(kind is "generator" or "budget" ? "run" : "resume",
            (_, _, _, _) => throw new InvalidOperationException("must not execute")));
        Assert.DoesNotContain("webFormsExecution=scan-completed", fixture.Output.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Changed_input_during_scan_is_not_published_as_completed_evidence()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(1, await fixture.Execute("run", async (args, output, error, token) =>
        {
            var result = await Scan(args, output, error, token);
            File.AppendAllText(Path.Combine(fixture.Published, "Public.dll"), "changed-after-scan");
            return result;
        }));
        Assert.Equal("scan-failed", fixture.LastCheckpoint().State);
        Assert.Empty(fixture.LastCheckpoint().Artifacts);
        Assert.DoesNotContain("webFormsExecution=scan-completed", fixture.Output.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Unexpected_scan_failure_reports_phase_and_category_without_private_details()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(1, await fixture.Execute("run", (_, _, _, _) =>
            throw new IOException("private-path/private-query/private-value", unchecked((int)0x80070020))));
        Assert.Contains("webFormsFailurePhase=scan;category=io;hresult=80070020", fixture.Error.ToString());
        Assert.DoesNotContain("private-", fixture.Error.ToString());
        Assert.Equal("scan-failed", fixture.LastCheckpoint().State);
        Assert.Empty(fixture.LastCheckpoint().Artifacts);
    }
    [Fact]
    public async Task Malformed_produced_index_is_categorical_and_retained_but_not_admitted()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(1, await fixture.Execute("run", async (args, output, error, token) =>
        {
            var result = await Scan(args, output, error, token);
            var scan = args[Array.IndexOf(args, "--out") + 1];
            File.WriteAllText(Path.Combine(scan, "index.sqlite"), "not a SQLite file");
            return result;
        }));
        Assert.Equal("scan-failed", fixture.LastCheckpoint().State);
        Assert.Contains("WEBFORMS_EXECUTION_INPUT_OUTPUT_OR_CHECKPOINT_INVALID", fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Source, fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Run, fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Concurrent_executor_cannot_start_a_second_scan()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = fixture.Execute("run", async (_, _, _, _) => { started.SetResult(); await release.Task; return 1; });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20));
        try
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            Assert.Equal(1, await WebFormsReviewExecutionCommand.RunAsync(["run", "--run", fixture.Run], output, error,
                (_, _, _, _) => throw new InvalidOperationException("must not execute")));
        }
        finally { release.SetResult(); }
        Assert.Equal(1, await first);
        Assert.Equal(2, fixture.LastCheckpoint().Sequence);
    }
    [Fact]
    public async Task Public_scan_still_rejects_option_like_tokens_as_missing_values()
    {
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(1, await TraceMapCommand.RunAsync(["scan", "--include", "--legacy"], output, error));
        Assert.Empty(output.ToString());
        Assert.Contains("Missing value for --include.", error.ToString(), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("", "Pages")]
    [InlineData(",literal", "Pages,literal")]
    [InlineData("", "--legacy")]
    [InlineData(",literal", "--legacy,literal")]
    public async Task Actual_CLI_dispatch_executes_and_resumes_the_fresh_scan(string pathSuffix, string sourceFolder)
    {
        using var fixture = new Fixture(pathSuffix);
        fixture.AddPublicEventFixture(sourceFolder);
        await fixture.Preflight();
        Assert.True(await TraceMapCommand.RunAsync(["webforms-review", "run", "--run", fixture.Run], fixture.Output, fixture.Error) == 0,
            fixture.Error.ToString());
        Assert.Contains("reviewOnly=true;sourceRescanned=true", fixture.Output.ToString(), StringComparison.Ordinal);
        Assert.Contains("sourceExtractionScope=current-invocation;reportPhaseSourceRescanned=false;scanOperation=fresh;scanCheckpointSha256=", fixture.Output.ToString(), StringComparison.Ordinal);
        fixture.Output.GetStringBuilder().Clear();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "resume", "--run", fixture.Run], fixture.Output, fixture.Error));
        Assert.DoesNotContain("reviewOnly=true;sourceRescanned=true", fixture.Output.ToString(), StringComparison.Ordinal);
        Assert.Equal("reports-completed-review-only", fixture.LastCheckpoint().State);
        Assert.Equal(4, fixture.LastCheckpoint().Sequence);
        var checkpoint = fixture.LastCheckpoint();
        var report = Path.Combine(fixture.Run, checkpoint.Reports!.ReportAttempt);
        Assert.True(File.Exists(Path.Combine(report, "index.html")));
        Assert.True(File.Exists(Path.Combine(report, "handoff.local.json")));
        Assert.True(File.Exists(Path.Combine(report, "compiled", "compiled-paths.handoff.local.json")));
        Assert.DoesNotContain("UnifiedReportsPending", checkpoint.Gaps);
        Assert.Equal(Hash(Path.Combine(fixture.Run, "checkpoints", "0002.json")), checkpoint.Reports.ScanCheckpointSha256);
        Assert.Contains("scanCheckpointSha256=" + checkpoint.Reports.ScanCheckpointSha256, fixture.Output.ToString(), StringComparison.Ordinal);
        Assert.Contains("sourceRescanned=false", fixture.Output.ToString(), StringComparison.Ordinal);
        var handoff = JsonSerializer.Deserialize<NativeWebFormsReviewHandoff>(File.ReadAllText(Path.Combine(report, "handoff.local.json")), JsonOptions)!;
        Assert.NotEmpty(handoff.Packet.EventChains);
        Assert.True(handoff.RequestedCompiledRoots > 0);
        Assert.Equal(handoff.PacketSha256, WebFormsReviewReportExecution.CanonicalHash(handoff.Packet, 268_435_456, CancellationToken.None));
        Assert.Equal("review-evidence.sqlite", handoff.EvidenceIndexRelativePath);
        Assert.Contains(checkpoint.Artifacts, artifact => artifact.RelativePath.EndsWith("/review-evidence.sqlite", StringComparison.Ordinal));
        fixture.Output.GetStringBuilder().Clear();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "query", "--run", fixture.Run,
            "--pointer", "/packet/eventChains/0", "--depth", "2", "--limit", "50"], fixture.Output, fixture.Error));
        var slice = JsonSerializer.Deserialize<WebFormsEvidenceResponse>(fixture.Output.ToString(), JsonOptions)!;
        Assert.Equal("webforms-review-evidence-slice.v1", slice.SchemaVersion);
        Assert.Equal("Lookup.Names_Init(Object,System.EventArgs)", slice.Result.Children.Single(item => item.Pointer.EndsWith("/handlerSymbol", StringComparison.Ordinal)).Value!.Value.GetString());
        Assert.Equal(Hash(typeof(WebFormsReviewExecutionCommand).Assembly.Location), slice.GeneratorSha256);
        Assert.Equal(Hash(Path.Combine(report, "review-evidence.sqlite")), slice.IndexSha256);
        Assert.Equal(4, fixture.LastCheckpoint().Sequence);
    }
    [Theory]
    [InlineData("projects")]
    [InlineData("solution")]
    public async Task Explicit_project_or_solution_outside_source_folder_is_admitted_as_a_selected_input(string mode)
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        var plan = fixture.Plan();
        var relative = mode == "projects" ? "Public.vbproj" : "Public.sln";
        plan = plan with { Configuration = plan.Configuration with
        { ProjectMode = mode, ProjectRelativePaths = mode == "projects" ? [relative] : [], SolutionRelativePath = mode == "solution" ? relative : null } };
        var args = WebFormsReviewExecutionCommand.ScanArguments(plan, "public-output");
        Assert.Contains(Enumerable.Range(0, args.Length - 1), index => args[index] == "--include" && args[index + 1] == relative);
        Assert.Contains(Enumerable.Range(0, args.Length - 1), index => args[index] == (mode == "projects" ? "--project" : "--solution") && args[index + 1] == relative);
        Assert.DoesNotContain(mode == "projects" ? "--solution" : "--project", args);
        Assert.DoesNotContain("--restore", args);
    }
    [Fact]
    public async Task Literal_source_folder_with_glob_character_cannot_expand_scope()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        var plan = fixture.Plan();
        plan = plan with { Configuration = plan.Configuration with { SourceFolders = ["Pages*"] } };
        var exception = Assert.ThrowsAny<Exception>(() => WebFormsReviewExecutionCommand.ScanArguments(plan, "public-output"));
        Assert.Equal("WEBFORMS_EXECUTION_SOURCE_SCOPE_GLOB_UNSUPPORTED", exception.Message);
    }
    [Fact]
    public async Task Native_receipt_references_original_published_files_and_pins_its_source_membership()
    {
        using var fixture = new Fixture();
        fixture.WritePublishReceipt();
        var publishedBefore = Directory.GetFiles(fixture.Published, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        await fixture.Preflight();
        var plan = fixture.Plan();
        Assert.Contains(plan.Inputs, input => input.Role == "publish-receipt");
        Assert.Contains(plan.Inputs, input => input.Role == "publish-source" && input.Path.EndsWith("Lookup.aspx.vb", StringComparison.Ordinal));
        Assert.Equal(1, plan.Inputs.Count(input => input.Path.EndsWith("Lookup.aspx", StringComparison.Ordinal)));
        Assert.Equal(0, await fixture.Execute("run", Scan));
        var checkpoint = fixture.LastCheckpoint();
        Assert.DoesNotContain("PublishMapExecutionPending", checkpoint.Gaps);
        Assert.Contains("BuildAuthenticityNotEstablished", checkpoint.Gaps);
        var scanPath = Path.Combine(fixture.Run, checkpoint.Attempt, "scan");
        var manifest = JsonSerializer.Deserialize<ScanManifest>(File.ReadAllText(Path.Combine(scanPath, "scan-manifest.json")), JsonOptions)!;
        Assert.Equal("bound", manifest.WebFormsPublishProvenance!.Status);
        Assert.NotNull(manifest.WebFormsPublishProvenance.PublishedRootPathHash);
        var facts = File.ReadLines(Path.Combine(scanPath, "facts.ndjson")).Select(line => JsonSerializer.Deserialize<CodeFact>(line, JsonOptions)!).ToArray();
        Assert.Single(facts, fact => fact.FactType == FactTypes.WebFormsPublishPageMapped);
        Assert.DoesNotContain(checkpoint.Artifacts, item => item.RelativePath.EndsWith(".dll", StringComparison.Ordinal));
        foreach (var item in publishedBefore) Assert.Equal(item.Value, Hash(item.Key));
    }
    [Theory]
    [InlineData("source-hash")]
    [InlineData("undeclared-dll")]
    [InlineData("page")]
    [InlineData("duplicate")]
    [InlineData("escape")]
    [InlineData("commit")]
    public async Task Invalid_publish_receipt_cannot_start_a_native_run(string mutation)
    {
        using var fixture = new Fixture();
        fixture.WritePublishReceipt(mutation);
        File.WriteAllText(fixture.ConfigPath, JsonSerializer.Serialize(fixture.Config, JsonOptions));
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "preflight", "--config", fixture.ConfigPath, "--out", fixture.Run], fixture.Output, fixture.Error));
        Assert.False(Directory.Exists(fixture.Run));
        Assert.DoesNotContain(fixture.Source, fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("unchanged")]
    [InlineData("changed")]
    [InlineData("missing")]
    public async Task External_receipts_are_used_in_place_and_resume_rechecks_them(string mutation)
    {
        using var fixture = new Fixture();
        fixture.WritePublishReceipt();
        var evidence = Path.Combine(fixture.Root, "evidence");
        Directory.CreateDirectory(evidence);
        var receipt = Path.Combine(evidence, "publish.json");
        File.Move(Path.Combine(fixture.Published, "receipts", "publish.json"), receipt);
        var binding = Path.Combine(evidence, "binding.json");
        File.WriteAllText(binding, "{\"schemaVersion\":\"compiled-input-binding-set.v1\",\"bindings\":[]}");
        fixture.Config = fixture.Config with { ReceiptRoot = evidence, PublishReceiptRelativePath = "publish.json", BindingReceipts = ["binding.json"] };
        var publishedBefore = Directory.GetFiles(fixture.Published, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        var receiptBefore = Hash(receipt);
        var bindingBefore = Hash(binding);
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", async (args, output, error, token) =>
        {
            Assert.Equal(receipt, args[Array.IndexOf(args, "--webforms-publish-receipt") + 1]);
            Assert.Equal(binding, args[Array.IndexOf(args, "--compiled-binding-receipt") + 1]);
            Assert.Equal(fixture.Published, args[Array.IndexOf(args, "--webforms-published-root") + 1]);
            return await Scan(args, output, error, token);
        }));
        var checkpoint = fixture.LastCheckpoint();
        Assert.DoesNotContain("PublishMapExecutionPending", checkpoint.Gaps);
        Assert.DoesNotContain("PublishReceiptCoverageReduced", checkpoint.Gaps);
        Assert.Equal(receiptBefore, Hash(receipt));
        Assert.Equal(bindingBefore, Hash(binding));
        foreach (var pair in publishedBefore) Assert.Equal(pair.Value, Hash(pair.Key));
        Assert.Equal(publishedBefore.Count, Directory.GetFiles(fixture.Published, "*", SearchOption.AllDirectories).Length);
        if (mutation == "changed") File.AppendAllText(receipt, "\n");
        if (mutation == "missing") File.Delete(binding);
        Assert.Equal(mutation == "unchanged" ? 0 : 1, await fixture.Execute("resume",
            (_, _, _, _) => throw new InvalidOperationException("must not rescan")));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(fixture.Run, "checkpoints"), "*.json").Length);
        Assert.DoesNotContain(evidence, fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Effective_vb_context_is_forwarded_and_resume_rechecks_its_hash()
    {
        using var fixture = new Fixture();
        var context = Path.Combine(fixture.Published, "effective-imports.json");
        // Invalid context intentionally pins sanitized partial-analysis behavior.
        File.WriteAllText(context, "{}");
        fixture.Config = fixture.Config with { VbImportContextRelativePath = "effective-imports.json" };
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", async (args, output, error, token) =>
        {
            Assert.Equal(context, args[Array.IndexOf(args, "--webforms-vb-import-context") + 1]);
            return await Scan(args, output, error, token);
        }));
        File.AppendAllText(context, " ");
        Assert.Equal(1, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not rescan")));
        Assert.ThrowsAny<Exception>(() => WebFormsReviewPreflightCommand.ValidateConfig(fixture.Config with
            { Operation = "attach", ParentScanRoot = fixture.Source }));
    }
    [Theory]
    [InlineData("context")]
    [InlineData("reference")]
    [InlineData("source")]
    public async Task Explicit_vb_context_is_forwarded_and_all_inputs_are_rechecked(string mutation)
    {
        using var fixture = new Fixture();
        var reference = Path.Combine(fixture.Published, "CoreReference.dll");
        File.Copy(typeof(object).Assembly.Location, reference);
        var source = Path.Combine(fixture.Source, "Pages", "Lookup.aspx.vb");
        var context = Path.Combine(fixture.Published, "compilation-context.json");
        File.WriteAllText(context, JsonSerializer.Serialize(new
        {
            schemaVersion = "vb-compilation-context.v1", commitSha = fixture.Config.SourceCommitSha,
            rootNamespace = "", optionStrict = true, optionInfer = true, optionExplicit = true,
            imports = Array.Empty<string>(),
            sources = new[] { new { path = "Pages/Lookup.aspx.vb", sha256 = Hash(source) } },
            references = new[] { new { path = reference, sha256 = Hash(reference) } }
        }));
        fixture.Config = fixture.Config with { VbCompilationContextRelativePath = "compilation-context.json" };
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", async (args, output, error, token) =>
        {
            Assert.Equal(context, args[Array.IndexOf(args, "--vb-compilation-context") + 1]);
            return await Scan(args, output, error, token);
        }));
        File.AppendAllText(mutation == "context" ? context : mutation == "source" ? source : reference, " ");
        Assert.Equal(1, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not rescan")));
        Assert.ThrowsAny<Exception>(() => WebFormsReviewPreflightCommand.ValidateConfig(fixture.Config with { Operation = "attach", ParentScanRoot = fixture.Source }));
    }
    [Fact]
    public async Task Explicit_vb_context_is_forwarded_only_after_valid_envelope_preflight()
    {
        using var fixture = new Fixture();
        File.WriteAllText(Path.Combine(fixture.Published, "bad-context.json"),
            "{\"schemaVersion\":\"prepared-vb-compilation-context.v1\"}");
        fixture.Config = fixture.Config with { VbCompilationContextRelativePath = "bad-context.json" };
        File.WriteAllText(fixture.ConfigPath, JsonSerializer.Serialize(fixture.Config, JsonOptions));
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "preflight", "--config", fixture.ConfigPath, "--out", fixture.Run], fixture.Output, fixture.Error));
        Assert.DoesNotContain(fixture.Root, fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(fixture.Manifest));
    }
    [Fact]
    public void Fixture_cleanup_clears_readonly_git_objects()
    {
        using var fixture = new Fixture();
        var gitFile = Directory.EnumerateFiles(Path.Combine(fixture.Source, ".git", "objects"), "*", SearchOption.AllDirectories).First();
        File.SetAttributes(gitFile, File.GetAttributes(gitFile) | FileAttributes.ReadOnly);
        fixture.Dispose();
        Assert.False(Directory.Exists(fixture.Root));
    }
}

public sealed class WebFormsReviewExecutionTestsQueryEvidence
{
    [Theory]
    [InlineData("changed-index")]
    [InlineData("sidecar")]
    [InlineData("external-inputs-unavailable")]
    public async Task Query_only_consumes_the_checkpointed_index_and_never_repairs_it(string scenario)
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var checkpoint = fixture.LastCheckpoint();
        var index = Path.Combine(fixture.Run, checkpoint.Reports!.ReportAttempt, "review-evidence.sqlite");
        var hash = Hash(index);
        if (scenario == "changed-index") File.AppendAllText(index, "changed retained bytes");
        if (scenario == "sidecar") File.WriteAllText(index + "-wal", "unadmitted sidecar");
        if (scenario == "external-inputs-unavailable")
        {
            Directory.Move(fixture.Source, Path.Combine(fixture.Root, "unavailable-source"));
            Directory.Move(fixture.Published, Path.Combine(fixture.Root, "unavailable-published"));
        }
        fixture.Output.GetStringBuilder().Clear(); fixture.Error.GetStringBuilder().Clear();
        var exit = await TraceMapCommand.RunAsync(["webforms-review", "query", "--run", fixture.Run, "--pointer", "/coverage", "--depth", "0"], fixture.Output, fixture.Error);
        Assert.Equal(scenario == "external-inputs-unavailable" ? 0 : 1, exit);
        Assert.Equal(checkpoint.Sequence, fixture.LastCheckpoint().Sequence);
        if (scenario != "changed-index") Assert.Equal(hash, Hash(index));
        if (exit != 0) Assert.Empty(fixture.Output.ToString());
        else Assert.Contains("External source, DLLs and other artifacts were not revalidated", fixture.Output.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Queries_share_read_locks_but_report_exclusive_lock_contention_without_claiming_index_corruption()
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        var args = new[] { "webforms-review", "query", "--run", fixture.Run, "--pointer", "/coverage", "--depth", "0" };
        using (var reader = new FileStream(Path.Combine(fixture.Run, ".native-run.lock"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            using var firstOutput = new StringWriter(); using var secondOutput = new StringWriter();
            using var firstError = new StringWriter(); using var secondError = new StringWriter();
            var results = await Task.WhenAll(TraceMapCommand.RunAsync(args, firstOutput, firstError), TraceMapCommand.RunAsync(args, secondOutput, secondError));
            Assert.All(results, result => Assert.Equal(0, result));
            Assert.Empty(firstError.ToString()); Assert.Empty(secondError.ToString());
            Assert.Equal(firstOutput.ToString(), secondOutput.ToString());
            Assert.Throws<IOException>(() => new FileStream(Path.Combine(fixture.Run, ".native-run.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None));
        }
        using (var writer = new FileStream(Path.Combine(fixture.Run, ".native-run.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            using var output = new StringWriter(); using var error = new StringWriter();
            Assert.Equal(1, await TraceMapCommand.RunAsync(args, output, error));
            Assert.Empty(output.ToString());
            Assert.Contains("WEBFORMS_EVIDENCE_QUERY_RUN_BUSY_OR_LOCK_UNAVAILABLE", error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("INDEX_INVALID", error.ToString(), StringComparison.Ordinal);
        }
        foreach (var item in before) Assert.Equal(item.Value, Hash(item.Key));
        Assert.Equal(before.Count, Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).Length);
    }
}

public sealed class WebFormsReviewExecutionTestsToolLocation
{
    [Fact]
    public async Task Retained_tool_copy_matches_the_pinned_distribution_without_rewriting_run_or_copying_external_runtime()
    {
        using var fixture = new Fixture(); fixture.AddPublicEventFixture(); await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var tool = fixture.LastCheckpoint().ToolDistribution!;
        Assert.Equal(WebFormsReviewExecutionCommand.ToolLocationRule, tool.RuleId);
        Assert.Equal(Environment.Version.ToString(), tool.RuntimeVersion);
        Assert.Equal(fixture.LastCheckpoint().RuntimeInputsSha256, tool.RuntimeInputsSha256);
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        var target = Path.Combine(fixture.Root, "retained-tool");
        using var output = new StringWriter();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "retain-tool", "--run", fixture.Run, "--out", target], output, fixture.Error));
        Assert.Contains("copiedCodeExecuted=false", output.ToString(), StringComparison.Ordinal);
        Assert.Equal(tool.RuntimeInputsSha256, await WebFormsReviewExecutionCommand.RuntimeDigestAsync(target, default));
        var copy = JsonSerializer.Deserialize<WebFormsReviewToolCopy>(File.ReadAllText(Path.Combine(target, WebFormsReviewExecutionCommand.ToolCopyName)), JsonOptions)!;
        Assert.Equal(WebFormsReviewExecutionCommand.ToolCopyRule, copy.RuleId);
        Assert.Equal("local-only", copy.Visibility);
        Assert.Equal(Hash(typeof(WebFormsReviewExecutionCommand).Assembly.Location), copy.GeneratorSha256);
        Assert.Equal(64, copy.BoundedInputSha256.Length);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(copy with { PayloadSha256 = "" }, JsonOptions))), copy.PayloadSha256);
        Assert.All(copy.Files, file => Assert.Equal(file.Sha256, Hash(Path.Combine(target, file.RelativePath))));
        Assert.Equal(Hash(Path.Combine(tool.DistributionRoot, tool.EntryRelativePath)), Hash(Path.Combine(target, tool.EntryRelativePath)));
        Assert.Equal(copy.Files.Count + 1, Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length);
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        var start = new ProcessStartInfo(string.IsNullOrWhiteSpace(host) ? "dotnet" : host)
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { Path.Combine(target, tool.EntryRelativePath), "webforms-review", "resume", "--run", fixture.Run })
            start.ArgumentList.Add(argument);
        using (var process = Process.Start(start)!)
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120)))
        {
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, process.ExitCode);
                Assert.Contains("sourceRescanned=false", await stdout, StringComparison.Ordinal);
                Assert.Empty(await stderr);
            }
            finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        }
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "retain-tool", "--run", fixture.Run, "--out", target], TextWriter.Null, fixture.Error));
        Assert.Contains("LOCATION_OUTPUT_EXISTS", fixture.Error.ToString(), StringComparison.Ordinal);
        foreach (var item in before) Assert.Equal(item.Value, Hash(item.Key));
        Assert.Equal(before.Count, Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).Length);
        using var retention = new StringWriter();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "retention-plan", "--run", fixture.Run], retention, fixture.Error));
        var plan = JsonSerializer.Deserialize<WebFormsReviewRetentionPlan>(retention.ToString(), JsonOptions)!;
        Assert.Contains(plan.ProtectedDependencies, item => item.Role == "original-tool-distribution" && item.Path == tool.DistributionRoot);
        Assert.Contains(plan.ProtectedDependencies, item => item.Role == "original-dotnet-runtime" && item.Path == tool.DotnetRuntimeRoot);
        Assert.Empty(plan.DeletionCandidates);
    }
    [Theory]
    [InlineData("missing-location", "ORIGINAL_TOOL_LOCATION_UNAVAILABLE")]
    [InlineData("missing-original", "ORIGINAL_TOOL_UNAVAILABLE")]
    [InlineData("changed-original", "ORIGINAL_TOOL_CHANGED")]
    [InlineData("runtime-version", "TOOL_RUNTIME_VERSION_MISMATCH")]
    [InlineData("wrong-entry", "ORIGINAL_TOOL_ENTRY_MISMATCH")]
    [InlineData("source-overlap", "LOCATION_OVERLAPS_DEPENDENCY")]
    public async Task Tool_copy_refuses_missing_changed_or_overlapping_dependencies_without_output(string scenario, string category)
    {
        using var fixture = new Fixture(); fixture.AddPublicEventFixture(); await fixture.Preflight();
        Assert.True(await fixture.Execute("run", Scan) == 0, fixture.Error.ToString());
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var checkpoint = fixture.LastCheckpoint(); var tool = checkpoint.ToolDistribution!;
        if (scenario == "missing-location") tool = null!;
        if (scenario == "missing-original") tool = tool with { DistributionRoot = Path.Combine(fixture.Root, "missing-tool") };
        if (scenario == "changed-original")
        {
            var different = Path.Combine(fixture.Root, "different-tool"); Directory.CreateDirectory(different);
            File.WriteAllText(Path.Combine(different, "different.dll"), "synthetic-not-an-assembly");
            tool = tool with { DistributionRoot = different };
        }
        if (scenario == "runtime-version") tool = tool with { RuntimeVersion = "999.0.0" };
        if (scenario == "wrong-entry") tool = tool with { EntryRelativePath = Path.GetFileName(typeof(ScanOptions).Assembly.Location) };
        RewriteCheckpoint(fixture, checkpoint with { ToolDistribution = tool });
        var target = scenario == "source-overlap" ? Path.Combine(fixture.Source, "tool-copy") : Path.Combine(fixture.Root, "retained-tool");
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "retain-tool", "--run", fixture.Run, "--out", target], TextWriter.Null, fixture.Error));
        Assert.Contains(category, fixture.Error.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(target));
        Assert.Empty(Directory.GetDirectories(fixture.Root, "retained-tool.pending-*"));
    }
    [Theory]
    [InlineData("rule")]
    [InlineData("tier")]
    [InlineData("relative-distribution")]
    [InlineData("relative-runtime")]
    [InlineData("entry")]
    [InlineData("runtime")]
    [InlineData("hash")]
    [InlineData("limitations")]
    public async Task Invalid_tool_location_is_rejected_before_resume_even_with_recomputed_payload(string mutation)
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(1, await fixture.Execute("run", (_, _, _, _) => Task.FromResult(1)));
        var checkpoint = fixture.LastCheckpoint(); var tool = checkpoint.ToolDistribution!;
        tool = mutation switch
        {
            "rule" => tool with { RuleId = "unknown" },
            "tier" => tool with { EvidenceTier = "Tier1Semantic" },
            "relative-distribution" => tool with { DistributionRoot = "relative" },
            "relative-runtime" => tool with { DotnetRuntimeRoot = "relative" },
            "entry" => tool with { EntryRelativePath = "../tracemap.dll" },
            "runtime" => tool with { RuntimeVersion = "invalid" },
            "hash" => tool with { RuntimeInputsSha256 = new string('a', 64) },
            _ => tool with { Limitations = [] }
        };
        RewriteCheckpoint(fixture, checkpoint with { ToolDistribution = tool });
        Assert.Equal(1, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not scan")));
        Assert.Contains("TOOL_LOCATION_INVALID", fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Historical_absent_tool_location_stays_unknown_on_status_and_completed_resume()
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        RewriteCheckpoint(fixture, fixture.LastCheckpoint() with { ToolDistribution = null });
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var output = new StringWriter();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "status", "--run", fixture.Run, "--json"], output, fixture.Error));
        Assert.Null(JsonSerializer.Deserialize<WebFormsReviewStatus>(output.ToString(), JsonOptions)!.OriginalTool);
        Assert.Equal(0, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not rescan")));
        Assert.Null(fixture.LastCheckpoint().ToolDistribution);
        foreach (var item in before) Assert.Equal(item.Value, Hash(item.Key));
        Assert.Equal(before.Count, Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).Length);
    }
    [Fact]
    public async Task Historical_checkpoint_without_phase_usage_remains_unknown_and_resumes_without_rewriting()
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        RewriteCheckpoint(fixture, fixture.LastCheckpoint() with { PhaseUsage = null });
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var output = new StringWriter();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "status", "--run", fixture.Run, "--json"], output, fixture.Error));
        var status = JsonSerializer.Deserialize<WebFormsReviewStatus>(output.ToString(), JsonOptions)!;
        Assert.All(status.Phases, phase => Assert.Null(phase.ResourceUsage));
        Assert.Equal(0, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not rescan")));
        foreach (var item in before) Assert.Equal(item.Value, Hash(item.Key));
        Assert.Equal(before.Count, Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).Length);
    }
    [Fact]
    public async Task Runtime_digest_pins_dependency_bytes_without_paths_or_timestamp_discovery()
    {
        using var fixture = new Fixture();
        var runtime = Path.Combine(fixture.Root, "runtime");
        Directory.CreateDirectory(runtime);
        File.WriteAllText(Path.Combine(runtime, "Public.Core.dll"), "public tool dependency bytes");
        File.WriteAllText(Path.Combine(runtime, "tool.deps.json"), "{}");
        var original = await WebFormsReviewExecutionCommand.RuntimeDigestAsync(runtime, CancellationToken.None);
        File.SetLastWriteTimeUtc(Path.Combine(runtime, "Public.Core.dll"), DateTime.UtcNow.AddDays(-1));
        Assert.Equal(original, await WebFormsReviewExecutionCommand.RuntimeDigestAsync(runtime, CancellationToken.None));
        File.AppendAllText(Path.Combine(runtime, "Public.Core.dll"), "changed");
        Assert.NotEqual(original, await WebFormsReviewExecutionCommand.RuntimeDigestAsync(runtime, CancellationToken.None));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WebFormsReviewExecutionCommand.RuntimeDigestAsync(runtime, new CancellationToken(true)));
    }
}

public sealed class WebFormsReviewExecutionTestsStatusAndPhaseUsage
{
    [Theory]
    [InlineData("rule")]
    [InlineData("tier")]
    [InlineData("phase")]
    [InlineData("scope")]
    [InlineData("elapsed")]
    [InlineData("samples")]
    [InlineData("interval")]
    [InlineData("memory")]
    [InlineData("limitations")]
    public async Task Malformed_phase_usage_is_refused_even_with_a_recomputed_payload_hash(string mutation)
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(1, await fixture.Execute("run", (_, _, _, _) => Task.FromResult(1)));
        var checkpoint = fixture.LastCheckpoint();
        var usage = checkpoint.PhaseUsage!;
        usage = mutation switch
        {
            "rule" => usage with { RuleId = "unknown" },
            "tier" => usage with { EvidenceTier = "Tier1Semantic" },
            "phase" => usage with { Phase = "reports" },
            "scope" => usage with { MeasurementScope = "exact-phase-peak" },
            "elapsed" => usage with { ElapsedMilliseconds = -1 },
            "samples" => usage with { SuccessfulMemorySamples = -1 },
            "interval" => usage with { RequestedSamplingIntervalMilliseconds = 0 },
            "memory" => usage with { SuccessfulMemorySamples = 1, MaximumObservedWorkingSetBytes = 0 },
            _ => usage with { Limitations = [] }
        };
        RewriteCheckpoint(fixture, checkpoint with { PhaseUsage = usage });
        Assert.Equal(1, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not scan")));
        Assert.Contains("PHASE_USAGE_INVALID", fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Preflight_status_is_read_only_and_does_not_create_a_lock_or_invent_execution_usage()
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var output = new StringWriter();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "status", "--run", fixture.Run, "--json"], output, fixture.Error));
        var status = JsonSerializer.Deserialize<WebFormsReviewStatus>(output.ToString(), JsonOptions)!;
        Assert.Equal("preflight-completed-with-deferred-validation", status.State); Assert.Equal(0, status.CheckpointSequence);
        Assert.False(status.RetainedArtifactsVerified); Assert.Null(status.WorkbenchPath);
        Assert.Equal("local-only", status.Visibility); Assert.Equal("retained-status-not-fresh-source-or-runtime", status.ClaimLevel);
        Assert.Equal(Hash(typeof(WebFormsReviewExecutionCommand).Assembly.Location), status.GeneratorSha256);
        Assert.Equal(64, status.BoundedInputSha256.Length); Assert.All(status.Phases, phase => Assert.Null(phase.WorkUnitsUsed));
        Assert.All(status.Phases, phase => Assert.Null(phase.ResourceUsage));
        Assert.All(status.Phases, phase => Assert.Null(phase.AdmissionWork));
        Assert.Equal(fixture.Config.Operation, status.Operation); Assert.Equal(fixture.Config.PageMode, status.PageMode);
        Assert.Equal(fixture.Config.SourceCommitSha, status.SourceCommitSha);
        Assert.Equal(fixture.Config.Budgets.IlMaxBodies ?? 50_000,
            status.Phases.Single(phase => phase.Name == "scan").ConfiguredLimits["ilBodies"]);
        Assert.Contains(status.NextActions, action => action.Arguments.FirstOrDefault() == "run");
        Assert.False(File.Exists(Path.Combine(fixture.Run, ".native-run.lock")));
        foreach (var (path, sha) in before) Assert.Equal(sha, Hash(path));
        Assert.Equal(before.Count, Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).Length);
    }
    [Theory]
    [InlineData("scan-failed")]
    [InlineData("scan-completed")]
    [InlineData("reports-failed")]
    [InlineData("reports-completed")]
    [InlineData("relocated")]
    [InlineData("missing-inputs")]
    public async Task Native_status_reports_actual_retained_state_and_bounded_counts_without_scanning_or_repair(string scenario)
    {
        using var fixture = new Fixture(); fixture.AddPublicEventFixture(); await fixture.Preflight();
        Assert.Equal(scenario == "scan-failed" ? 1 : 0, await fixture.Execute("run", scenario == "scan-failed" ? (_, _, _, _) => Task.FromResult(1) : Scan));
        if (scenario == "reports-failed") Assert.Equal(1, await fixture.ExecuteReports("resume", (_, _, _, _) => throw new InvalidOperationException("public failure")));
        else if (scenario is not ("scan-failed" or "scan-completed")) Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var root = fixture.Run;
        if (scenario == "relocated")
        {
            root = Path.Combine(fixture.Root, "copy");
            Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "relocate", "--run", fixture.Run, "--out", root], TextWriter.Null, fixture.Error));
        }
        if (scenario == "missing-inputs") Directory.Move(fixture.Source, Path.Combine(fixture.Root, "source-preserved-elsewhere"));
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var output = new StringWriter();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "status", "--run", root, "--json"], output, fixture.Error));
        var status = JsonSerializer.Deserialize<WebFormsReviewStatus>(output.ToString(), JsonOptions)!;
        var checkpoint = fixture.LastCheckpoint();
        Assert.Equal(checkpoint.State, status.State); Assert.Equal(checkpoint.Sequence, status.CheckpointSequence);
        var admissionWork = status.Phases.Single(phase => phase.Name == "scan").AdmissionWork;
        if (scenario == "scan-failed") Assert.Null(admissionWork);
        else
        {
            Assert.NotNull(admissionWork); Assert.Equal(2, admissionWork.Count);
            Assert.All(admissionWork, usage => Assert.InRange(usage.ConsumedWorkUnits, 1, usage.MaxWorkUnits));
            Assert.Equal(new[] { "metadata", "il-body" }, admissionWork.Select(usage => usage.Phase));
        }
        Assert.Equal(fixture.Config.Operation, status.Operation); Assert.Equal(fixture.Config.PageMode, status.PageMode);
        Assert.Equal(fixture.Config.SourceCommitSha, status.SourceCommitSha);
        Assert.Equal(scenario != "scan-failed", status.RetainedArtifactsVerified);
        Assert.All(status.Phases, phase => Assert.NotEmpty(phase.UsageGaps));
        Assert.Null(status.Phases.Single(phase => phase.Name == "preflight").ResourceUsage);
        Assert.NotNull(status.Phases.Single(phase => phase.Name == "scan").ResourceUsage);
        var activeUsage = status.Phases.Single(phase => phase.Name == (scenario.StartsWith("reports-", StringComparison.Ordinal)
            || scenario is "relocated" or "missing-inputs" ? "reports" : "scan")).ResourceUsage!;
        Assert.True(activeUsage.ElapsedMilliseconds >= 0);
        Assert.Equal(WebFormsReviewPhaseObservation.Rule, activeUsage.RuleId);
        Assert.Equal(JsonSerializer.Serialize(checkpoint.PhaseUsage, JsonOptions), JsonSerializer.Serialize(activeUsage, JsonOptions));
        Assert.All(status.Phases.Where(phase => phase.Name != "reports"), phase => Assert.Null(phase.WorkUnitsUsed));
        var complete = checkpoint.State == "reports-completed-review-only";
        Assert.Equal(complete, status.WorkbenchPath is not null);
        Assert.Equal(complete ? checkpoint.Artifacts.Single(item => item.RelativePath == checkpoint.Reports!.ReportAttempt + "/combined.sqlite").Sha256 : null,
            status.CombinedIndexSha256);
        Assert.Contains(status.NextActions, action => action.Arguments.FirstOrDefault() == (complete ? "query" : "resume"));
        if (complete)
        {
            var reports = status.Phases.Single(phase => phase.Name == "reports");
            Assert.Equal(checkpoint.Reports!.Surfaces, reports.ObservedCounts["surfaces"]);
            Assert.Equal(checkpoint.Reports.CompiledPaths, reports.ObservedCounts["compiledVariants"]);
            Assert.Equal(fixture.Config.Budgets.GraphMaxPaths, reports.ConfiguredLimits["pathsPerGraphQuery"]);
            Assert.Equal(fixture.Config.Budgets.GraphMaxWork, reports.ConfiguredLimits["traversalWorkPerGraphQuery"]);
            Assert.Equal(WebFormsReviewPreflightCommand.ResolveNewReportBudgets(fixture.Config.Budgets).MaxGraphStorageBytes,
                reports.ConfiguredLimits["graphStorageBytes"]);
            Assert.NotNull(reports.WorkUnitsUsed);
            Assert.InRange(reports.WorkUnitsUsed.GetValueOrDefault(), 0, fixture.Config.Budgets.GraphMaxWork * 2);
            Assert.Equal(reports.WorkUnitsUsed, reports.ObservedCounts["compiledTraversalWorkUnits"] + reports.ObservedCounts["pageTraversalWorkUnits"]);
            Assert.Equal("page-and-compiled-graph-query-traversal-all-selected-roots", reports.WorkUnitsScope);
            Assert.Contains("Measured traversal work units: page query", File.ReadAllText(status.WorkbenchPath!), StringComparison.Ordinal);
            Assert.Equal(checkpoint.Reports.Coverage, status.Coverage);
        }
        else Assert.Null(status.Phases.Single(phase => phase.Name == "reports").WorkUnitsUsed);
        if (scenario == "missing-inputs")
        {
            Assert.True(status.InputLocators.Sum(item => item.Missing) > 0);
            Assert.Contains(status.NextActions, action => action.Kind == "restore-input-locators");
        }
        foreach (var (path, sha) in before) Assert.Equal(sha, Hash(path));
        Assert.Equal(before.Count, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        using var text = new StringWriter();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "status", "--run", root], text, fixture.Error));
        Assert.Contains("resumeAdmissionPerformed=false", text.ToString(), StringComparison.Ordinal);
        Assert.Contains("workUsage=not-fully-retained", text.ToString(), StringComparison.Ordinal);
        Assert.Contains("exactPhasePeak=false;childrenIncluded=false", text.ToString(), StringComparison.Ordinal);
        if (complete) Assert.Contains("sharedAcrossSelectedRoots=true", text.ToString(), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("changed-artifact")]
    [InlineData("busy")]
    public async Task Native_status_refuses_corrupt_or_concurrently_locked_evidence(string scenario)
    {
        using var fixture = new Fixture(); await fixture.Preflight(); Assert.Equal(0, await fixture.Execute("run", Scan));
        var checkpoint = fixture.LastCheckpoint();
        if (scenario == "changed-artifact") File.AppendAllText(Path.Combine(fixture.Run, checkpoint.Artifacts[0].RelativePath), "changed");
        using var held = scenario == "busy" ? new FileStream(Path.Combine(fixture.Run, ".native-run.lock"), FileMode.Open, FileAccess.Read, FileShare.None) : null;
        using var output = new StringWriter();
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "status", "--run", fixture.Run, "--json"], output, fixture.Error));
        Assert.Empty(output.ToString()); Assert.Equal(checkpoint.Sequence, fixture.LastCheckpoint().Sequence);
    }
}

public sealed class WebFormsReviewExecutionTestsRelocation
{
    [Fact]
    public async Task Completed_relocation_preserves_original_checkpoints_artifacts_query_and_resume_without_rewriting()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var checkpoint = fixture.LastCheckpoint();
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories)
            .ToDictionary(path => Path.GetRelativePath(fixture.Run, path), Hash, StringComparer.Ordinal);
        File.WriteAllText(Path.Combine(fixture.Run, "unadmitted-private-marker.txt"), "must remain only in source run");
        var destination = Path.Combine(fixture.Root, "durable-copy");
        Assert.Equal(0, await Native(["relocate", "--run", fixture.Run, "--out", destination]));
        Assert.False(File.Exists(Path.Combine(destination, "unadmitted-private-marker.txt")));
        Assert.True(File.Exists(Path.Combine(fixture.Run, "unadmitted-private-marker.txt")));
        foreach (var (relative, sha) in before)
        {
            Assert.Equal(sha, Hash(Path.Combine(fixture.Run, relative)));
            Assert.Equal(sha, Hash(Path.Combine(destination, relative)));
        }
        var location = JsonSerializer.Deserialize<WebFormsReviewLocation>(File.ReadAllText(Path.Combine(destination,
            WebFormsReviewExecutionCommand.LocationName)), JsonOptions)!;
        Assert.Equal(fixture.Run, location.OriginalPolicyRoot); Assert.Equal(destination, location.CurrentRoot);
        Assert.Equal(Hash(typeof(WebFormsReviewExecutionCommand).Assembly.Location), location.GeneratorSha256);
        Assert.Equal(64, location.BoundedInputSha256.Length); Assert.Equal("local-only", location.Visibility);
        Assert.Equal(0, await Native(["query", "--run", destination, "--pointer", "/coverage", "--depth", "0"]));
        Assert.Equal(0, await WebFormsReviewExecutionCommand.RunWithReportsAsync(["resume", "--run", destination],
            TextWriter.Null, fixture.Error, (_, _, _, _) => throw new InvalidOperationException("must not scan"),
            (_, _, _, _) => throw new InvalidOperationException("must not attach"),
            (_, _, _, _) => throw new InvalidOperationException("must not render")));
        Assert.Equal(checkpoint.Sequence, Directory.GetFiles(Path.Combine(destination, "checkpoints"), "*.json").Length);
        var second = Path.Combine(fixture.Root, "second-copy");
        Assert.Equal(0, await Native(["relocate", "--run", destination, "--out", second]));
        var secondLocation = JsonSerializer.Deserialize<WebFormsReviewLocation>(File.ReadAllText(Path.Combine(second,
            WebFormsReviewExecutionCommand.LocationName)), JsonOptions)!;
        Assert.Equal(fixture.Run, secondLocation.OriginalPolicyRoot);
        Assert.Equal(Hash(Path.Combine(destination, WebFormsReviewExecutionCommand.LocationName)), secondLocation.PreviousLocationSha256);
        // Old locations need not exist for a read-only query; no old-root reads or redirects.
        Directory.Move(fixture.Run, Path.Combine(fixture.Root, "original-preserved-elsewhere"));
        Directory.Move(destination, Path.Combine(fixture.Root, "first-copy-preserved-elsewhere"));
        Assert.Equal(0, await Native(["query", "--run", second, "--pointer", "/coverage", "--depth", "0"]));
        Directory.Move(fixture.Source, Path.Combine(fixture.Root, "source-preserved-elsewhere"));
        Directory.Move(fixture.Published, Path.Combine(fixture.Root, "published-preserved-elsewhere"));
        Assert.Equal(0, await Native(["retention-plan", "--run", second]));
        Assert.Equal(0, await Native(["query", "--run", second, "--pointer", "/coverage", "--depth", "0"]));

        async Task<int> Native(string[] args)
        {
            fixture.Error.GetStringBuilder().Clear();
            return await TraceMapCommand.RunAsync(["webforms-review", .. args], TextWriter.Null, fixture.Error);
        }
    }
    [Fact]
    public async Task Retention_plan_is_hash_bound_protect_only_and_does_not_change_run_or_external_dependencies()
    {
        using var fixture = new Fixture();
        var parent = await fixture.PreflightAttachment();
        Assert.Equal(0, await fixture.Execute("run", (_, _, _, _) => throw new InvalidOperationException("no scan")));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var before = Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var output = new StringWriter();
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "retention-plan", "--run", fixture.Run], output, fixture.Error));
        var plan = JsonSerializer.Deserialize<WebFormsReviewRetentionPlan>(output.ToString(), JsonOptions)!;
        Assert.Equal("dry-run-protect-only", plan.Mode); Assert.Empty(plan.DeletionCandidates);
        Assert.Equal("local-only", plan.Visibility); Assert.Equal(64, plan.BoundedInputSha256.Length);
        Assert.Equal(Hash(typeof(WebFormsReviewExecutionCommand).Assembly.Location), plan.GeneratorSha256);
        Assert.Contains(plan.ProtectedDependencies, item => item.Role == "parent-scan-root" && item.Path == parent);
        Assert.Contains(plan.ProtectedDependencies, item => item.Role == "source-root" && item.Path == fixture.Source);
        Assert.Contains(plan.ProtectedDependencies, item => item.Role == "published-root" && item.Path == fixture.Published);
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), Directory.GetFiles(fixture.Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));
        foreach (var (path, sha) in before) Assert.Equal(sha, Hash(path));
    }
    [Theory]
    [InlineData("incomplete")]
    [InlineData("changed-artifact")]
    [InlineData("changed-checkpoint")]
    [InlineData("source-overlap")]
    [InlineData("published-overlap")]
    [InlineData("run-overlap")]
    [InlineData("existing-output")]
    [InlineData("active-lock")]
    public async Task Relocation_refuses_unadmitted_changed_overlapping_or_busy_runs(string scenario)
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        if (scenario != "incomplete") Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var checkpoint = fixture.LastCheckpoint();
        var destination = scenario switch
        {
            "source-overlap" => Path.Combine(fixture.Source, "copy"),
            "published-overlap" => Path.Combine(fixture.Published, "copy"),
            "run-overlap" => Path.Combine(fixture.Run, "copy"),
            _ => Path.Combine(fixture.Root, "copy")
        };
        if (scenario == "changed-artifact") File.AppendAllText(Path.Combine(fixture.Run, checkpoint.Artifacts[0].RelativePath), "changed");
        if (scenario == "changed-checkpoint") File.AppendAllText(Path.Combine(fixture.Run, "checkpoints", "0001.json"), "changed");
        if (scenario == "existing-output") Directory.CreateDirectory(destination);
        using var held = scenario == "active-lock" ? new FileStream(Path.Combine(fixture.Run, ".native-run.lock"), FileMode.Open, FileAccess.Read, FileShare.None) : null;
        using var output = new StringWriter();
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "relocate", "--run", fixture.Run, "--out", destination], output, fixture.Error));
        Assert.Empty(output.ToString()); Assert.True(File.Exists(fixture.Manifest));
        Assert.False(File.Exists(Path.Combine(destination, WebFormsReviewExecutionCommand.LocationName)));
    }
    [Theory]
    [InlineData("location-changed")]
    [InlineData("missing-location")]
    [InlineData("copied-again-manually")]
    [InlineData("changed-index")]
    public async Task Relocated_query_refuses_invalid_location_or_owned_evidence(string scenario)
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var destination = Path.Combine(fixture.Root, "copy");
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "relocate", "--run", fixture.Run, "--out", destination], TextWriter.Null, fixture.Error));
        var location = Path.Combine(destination, WebFormsReviewExecutionCommand.LocationName);
        if (scenario == "location-changed") File.AppendAllText(location, "changed");
        if (scenario == "missing-location") File.Move(location, Path.Combine(fixture.Root, "preserved-location.json"));
        if (scenario == "copied-again-manually")
        {
            var moved = Path.Combine(fixture.Root, "unregistered-move"); Directory.Move(destination, moved); destination = moved;
        }
        if (scenario == "changed-index") File.AppendAllText(Path.Combine(destination, fixture.LastCheckpoint().Reports!.ReportAttempt, "review-evidence.sqlite"), "changed");
        using var output = new StringWriter();
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "query", "--run", destination], output, fixture.Error));
        Assert.Empty(output.ToString());
    }
    [Fact]
    public async Task Relocation_policy_root_tampering_is_rejected_even_with_recomputed_location_hashes()
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var destination = Path.Combine(fixture.Root, "copy");
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "relocate", "--run", fixture.Run, "--out", destination], TextWriter.Null, fixture.Error));
        var path = Path.Combine(destination, WebFormsReviewExecutionCommand.LocationName);
        var location = JsonSerializer.Deserialize<WebFormsReviewLocation>(File.ReadAllText(path), JsonOptions)!;
        location = location with { OriginalPolicyRoot = Path.Combine(fixture.Root, "wrong-original-root") };
        location = location with { BoundedInputSha256 = Digest(new
        {
            location.GeneratorSha256, location.RunId, location.PreflightSha256, location.CheckpointSha256, location.ArtifactsSha256,
            location.OriginalPolicyRoot, location.CurrentRoot, location.CopiedFromRoot, location.PreviousLocationSha256, location.CopiedFiles
        }), PayloadSha256 = "" };
        location = location with { PayloadSha256 = Digest(location) };
        File.WriteAllText(path, JsonSerializer.Serialize(location, JsonOptions));
        using var output = new StringWriter();
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "query", "--run", destination], output, fixture.Error));
        Assert.Empty(output.ToString());
        Assert.Contains("CHECKPOINT_INVALID", fixture.Error.ToString(), StringComparison.Ordinal);

        static string Digest<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions)));
    }
    [Theory]
    [InlineData("scan")]
    [InlineData("reports")]
    public async Task Relocated_history_never_uses_original_policy_locators_to_bypass_current_owned_links(string phase)
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var destination = Path.Combine(fixture.Root, "copy");
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "relocate", "--run", fixture.Run, "--out", destination], TextWriter.Null, fixture.Error));
        var checkpoint = fixture.LastCheckpoint();
        var directory = Path.Combine(destination, phase == "scan" ? checkpoint.Attempt + "/scan" : checkpoint.Reports!.ReportAttempt);
        var preserved = Path.Combine(fixture.Root, "unowned-" + phase);
        Directory.Move(directory, preserved);
        using var link = DirectoryLinkFixture.Create(directory, preserved);
        using var output = new StringWriter();
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "query", "--run", destination], output, fixture.Error));
        Assert.Empty(output.ToString()); Assert.Contains("OUTPUT_LINK_INVALID", fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Cancelled_relocation_does_not_create_a_completed_copy_or_delete_source_proof()
    {
        using var fixture = new Fixture(); await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var checkpointHash = Hash(Path.Combine(fixture.Run, "checkpoints", "0004.json"));
        var destination = Path.Combine(fixture.Root, "cancelled-copy");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TraceMapCommand.RunAsync(
            ["webforms-review", "relocate", "--run", fixture.Run, "--out", destination], TextWriter.Null, fixture.Error, cancellation.Token));
        Assert.False(Directory.Exists(destination));
        Assert.Equal(checkpointHash, Hash(Path.Combine(fixture.Run, "checkpoints", "0004.json")));
    }
}

public sealed class WebFormsReviewExecutionTestsHandlerHttp
{
    [Theory]
    [InlineData("valid")]
    [InlineData("scan")]
    [InlineData("source")]
    [InlineData("commit")]
    [InlineData("symbol")]
    public async Task Explicit_source_root_selects_method_outside_previous_report_roots_and_checks_identity(string scenario)
    {
        using var fixture = new Fixture();
        fixture.AddPublicEventFixture(http: true);
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var bundle = Path.Combine(fixture.Run, fixture.LastCheckpoint().Reports!.ReportAttempt);
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var error = new StringWriter();
        var destination = Path.Combine(fixture.Root, "source-http-query");
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
            "--bundle", bundle, "--handler", "SendRequest", "--out", destination, "--surface", "http-client"], TextWriter.Null, error));
        Assert.Contains("HANDLER_REQUERY_ROOT_NOT_FOUND", error.ToString(), StringComparison.Ordinal);
        CombinedPathSymbolRoot root;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(bundle, "combined.sqlite"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT s.source_index_id,s.scan_id,s.commit_sha,f.target_symbol FROM combined_facts f JOIN index_sources s ON s.source_index_id=f.source_index_id WHERE f.fact_type='MethodDeclared' AND f.target_symbol LIKE '%SendRequest%'";
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            root = new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
            Assert.False(reader.Read());
        }
        root = scenario switch
        {
            "scan" => root with { ScanId = "missing" },
            "source" => root with { SourceIndexId = "missing" },
            "commit" => root with { CommitSha = "missing" },
            "symbol" => root with { SymbolId = "missing" },
            _ => root
        };
        var selector = Path.Combine(fixture.Root, "source-root.json");
        File.WriteAllText(selector, JsonSerializer.Serialize(root, JsonOptions));
        var result = await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
            "--bundle", bundle, "--source-root", selector, "--out", destination, "--surface", "http-client"], TextWriter.Null, error);
        Assert.True(result == (scenario == "valid" ? 0 : 1), error.ToString());
        if (scenario != "valid")
        {
            Assert.Contains("SOURCE_ROOT_NOT_FOUND", error.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(destination));
        }
        else
        {
            var receipt = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(destination,
                WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
            Assert.True(receipt.ExactChains > 0);
            Assert.Equal("http-client", receipt.Query.ToSurface);
            Assert.Equal("single-source-method-retained-static-review-not-parity", receipt.ClaimLevel);
            Assert.Equal("exact-source-method", receipt.RootSelectionKind);
            Assert.Contains(receipt.Limitations, limitation => limitation.Contains("runtime HTTP execution", StringComparison.Ordinal));
            Assert.Equal(WebFormsReviewExecutionCommand.HandlerRequeryHash(receipt), receipt.BoundedInputSha256);
            var report = JsonSerializer.Deserialize<GroupedCompiledPathHandoff>(File.ReadAllText(Path.Combine(destination,
                GroupedCompiledPathReportWriter.HandoffName)), JsonOptions)!;
            Assert.NotEmpty(report.Variants);
            Assert.All(report.Variants, variant =>
            {
                var nodes = variant.NodeReferences.Select(id => report.Nodes[id]).ToArray();
                Assert.Contains(nodes, node => node.SymbolId == root.SymbolId);
                Assert.Equal("http-client", nodes[^1].SurfaceKind);
                Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, nodes[^1].EvidenceTier);
                Assert.Equal(RuleIds.VisualBasicSyntaxHttpCandidate, nodes[^1].RuleId);
                Assert.NotEmpty(variant.Path.SupportingFactIds);
            });
        }
        foreach (var (path, hash) in before) Assert.Equal(hash, Hash(path));
    }

    [Theory]
    [InlineData("--surface-name", "DbDataAdapter.Fill")]
    [InlineData("--traversal-scope", "compiled-il")]
    [InlineData("--view", "method-graph")]
    [InlineData("--surface", "http-client")]
    [InlineData("--surface", "unknown")]
    public async Task Http_rejects_incompatible_or_duplicate_options(string key, string value)
    {
        using var error = new StringWriter();
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", Path.GetTempPath(),
            "--bundle", Path.GetTempPath(), "--handler", "Handler", "--out", Path.GetTempPath(),
            "--surface", "http-client", key, value], TextWriter.Null, error));
        Assert.Contains("HANDLER_REQUERY_SURFACE_OR_SCOPE_INVALID", error.ToString());
    }

    [Fact]
    public async Task Http_rejects_compiled_root_before_opening_selector()
    {
        using var error = new StringWriter();
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", Path.GetTempPath(),
            "--bundle", Path.GetTempPath(), "--compiled-root", "not-a-selector", "--out", Path.GetTempPath(),
            "--surface", "http-client"], TextWriter.Null, error));
        Assert.Contains("HANDLER_REQUERY_SURFACE_OR_SCOPE_INVALID", error.ToString());
    }

    [Fact]
    public async Task Http_returns_retained_caller_to_terminal_path_without_upgrading_syntax_evidence()
    {
        using var fixture = new Fixture();
        fixture.AddPublicEventFixture(http: true);
        await fixture.Preflight();
        Assert.True(await fixture.Execute("run", Scan) == 0, fixture.Error.ToString());
        Assert.True(await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync) == 0, fixture.Error.ToString());
        var bundle = Path.Combine(fixture.Run, fixture.LastCheckpoint().Reports!.ReportAttempt);
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var error = new StringWriter();
        using var output = new StringWriter();
        var destination = Path.Combine(fixture.Root, "http-query");
        Assert.True(await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
            "--bundle", bundle, "--handler", "Names_Init", "--out", destination, "--surface", "http-client"], output, error) == 0, error.ToString());
        var receipt = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(destination,
            WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
        Assert.Equal("http-client", receipt.Query.ToSurface);
        Assert.Null(receipt.Query.SurfaceName);
        Assert.True(receipt.PathEnumerationPerformed);
        Assert.True(receipt.ExactChains > 0);
        Assert.Equal(WebFormsReviewExecutionCommand.HandlerRequeryHash(receipt), receipt.BoundedInputSha256);
        var report = JsonSerializer.Deserialize<GroupedCompiledPathHandoff>(File.ReadAllText(Path.Combine(destination,
            GroupedCompiledPathReportWriter.HandoffName)), JsonOptions)!;
        Assert.NotEmpty(report.Variants);
        Assert.All(report.Variants, variant =>
        {
            var nodes = variant.NodeReferences.Select(id => report.Nodes[id]).ToArray();
            Assert.Equal("http-client", nodes[^1].SurfaceKind);
            Assert.Contains(nodes, node => node.SymbolId?.Contains("Names_Init", StringComparison.Ordinal) == true);
            Assert.Contains(nodes, node => node.SymbolId?.Contains("SendRequest", StringComparison.Ordinal) == true);
            Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, nodes[^1].EvidenceTier);
            Assert.Equal(RuleIds.VisualBasicSyntaxHttpCandidate, nodes[^1].RuleId);
            Assert.Equal("Pages/Lookup.aspx.vb", nodes[^1].FilePath);
            Assert.Equal(7, nodes[^1].StartLine);
            Assert.NotEmpty(variant.Path.SupportingFactIds);
            Assert.NotEmpty(variant.EdgeReferences);
        });
        var dbDestination = Path.Combine(fixture.Root, "database-query");
        Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
            "--bundle", bundle, "--handler", "Names_Init", "--out", dbDestination], output, error));
        var db = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(dbDestination,
            WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
        Assert.Equal("database-operations", db.Query.ToSurface);
        Assert.Equal(0, db.ExactChains);
        Assert.Equal(receipt.CombinedIndexSha256, db.CombinedIndexSha256);
        Assert.NotEqual(receipt.BoundedInputSha256, db.BoundedInputSha256);
        foreach (var (path, hash) in before) Assert.Equal(hash, Hash(path));
    }
}

public sealed class WebFormsReviewExecutionTestsReportsAndRecovery
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Attach_produces_a_new_compiled_only_index_and_resume_preserves_parent_and_derived_bytes(bool retainedRoster)
    {
        using var fixture = new Fixture();
        var parent = Path.Combine(fixture.Root, "parent");
        Assert.Equal(0, await TraceMapCommand.RunAsync(["scan", "--repo", fixture.Source, "--out", parent,
            "--include", "Pages/**", "--exclude", "**/*.vbproj", .. retainedRoster ? new[] { "--retain-source-snapshot" } : []], TextWriter.Null, TextWriter.Null));
        fixture.Config = fixture.Config with { Operation = "attach", ParentScanRoot = parent,
            Budgets = fixture.Config.Budgets with { IlMaxBodies = retainedRoster ? 250_000 : null } };
        await fixture.Preflight();
        var before = Directory.GetFiles(parent, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        Assert.Equal(0, await fixture.Execute("run", (_, _, _, _) => throw new InvalidOperationException("must not source scan")));
        var checkpoint = fixture.LastCheckpoint();
        Assert.Equal("scan-completed-reports-pending", checkpoint.State);
        Assert.Contains("CrossIndexParentJoinsPending", checkpoint.Gaps);
        var derivedRoot = Path.Combine(fixture.Run, checkpoint.Attempt, "scan");
        var derived = JsonSerializer.Deserialize<ScanManifest>(File.ReadAllText(Path.Combine(derivedRoot, "scan-manifest.json")), JsonOptions)!;
        CompiledAttachmentProducer.ValidateContext(derived);
        Assert.Equal(retainedRoster ? 250_000 : 50_000, derived.IlBodyProvenance!.EffectiveLimits.MaxBodyCount);
        Assert.Equal(Hash(Path.Combine(parent, "index.sqlite")), derived.CompiledAttachment!.ParentIndexSha256);
        Assert.Equal(Hash(Path.Combine(parent, "scan-manifest.json")), derived.CompiledAttachment.ParentManifestSha256);
        Assert.Equal("NotRun", derived.BuildStatus);
        Assert.NotEqual(fixture.Plan().ParentScanId, derived.ScanId);
        var facts = File.ReadLines(Path.Combine(derivedRoot, "facts.ndjson")).Select(line => JsonSerializer.Deserialize<CodeFact>(line, JsonOptions)!).ToArray();
        Assert.Contains(facts, fact => fact.FactType == FactTypes.ManagedIlBodyDeclared);
        Assert.DoesNotContain(facts, fact => fact.FactType is FactTypes.FileInventoried or FactTypes.MethodDeclared or FactTypes.CallEdge);
        Assert.False(File.Exists(Path.Combine(derivedRoot, SourceSnapshotRetention.RosterName)));
        var report = File.ReadAllText(Path.Combine(derivedRoot, "report.md"));
        Assert.Contains(derived.CompiledAttachment.ParentIndexSha256, report, StringComparison.Ordinal);
        Assert.Contains("Source analysis and builds were not rerun", report, StringComparison.Ordinal);
        var derivedHashes = Directory.GetFiles(derivedRoot, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        Assert.Equal(0, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not source scan")));
        Assert.Equal(2, fixture.LastCheckpoint().Sequence);
        foreach (var pair in derivedHashes) Assert.Equal(pair.Value, Hash(pair.Key));
        Assert.Equal(before.Count, Directory.GetFiles(parent, "*", SearchOption.AllDirectories).Length);
        foreach (var pair in before) Assert.Equal(pair.Value, Hash(pair.Key));
        File.AppendAllText(Path.Combine(fixture.Source, "Pages", "Lookup.aspx.vb"), "' changed retained source\n");
        Assert.Equal(1, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not source scan")));
        Assert.DoesNotContain("webFormsExecution=scan-completed", fixture.Output.ToString(), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_or_cancelled_attachment_keeps_attempt_bytes_and_resumes_without_a_source_scan(bool cancelled)
    {
        using var fixture = new Fixture();
        var parent = await fixture.PreflightAttachment();
        var hashes = Directory.GetFiles(parent, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var cancellation = new CancellationTokenSource();
        Task FailAttempt(WebFormsReviewPreflightManifest _, ScanManifest __, string output, CancellationToken ___)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, "incomplete.txt"), "retained public failed attachment bytes");
            if (cancelled) { cancellation.Cancel(); throw new OperationCanceledException(cancellation.Token); }
            throw new InvalidOperationException("public fixture failure");
        }
        var run = fixture.ExecuteAttachment("run", FailAttempt, cancellation.Token);
        if (cancelled) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        else Assert.Equal(1, await run);
        var failed = fixture.LastCheckpoint();
        Assert.Equal(cancelled ? "scan-cancelled" : "scan-failed", failed.State);
        Assert.Empty(failed.Artifacts);
        var marker = Path.Combine(fixture.Run, failed.Attempt, "scan", "incomplete.txt");
        var markerHash = Hash(marker);
        Assert.Equal(0, await fixture.Execute("resume", (_, _, _, _) => throw new InvalidOperationException("must not source scan")));
        Assert.Equal(4, fixture.LastCheckpoint().Sequence);
        Assert.NotEqual(failed.Attempt, fixture.LastCheckpoint().Attempt);
        Assert.Equal(markerHash, Hash(marker));
        foreach (var pair in hashes) Assert.Equal(pair.Value, Hash(pair.Key));
    }
    [Theory]
    [InlineData("parent-report")]
    [InlineData("parent-sidecar")]
    [InlineData("source")]
    [InlineData("derived")]
    public async Task Post_extraction_parent_source_and_derived_tampering_cannot_admit_completion(string mutation)
    {
        using var fixture = new Fixture();
        var parent = await fixture.PreflightAttachment();
        Assert.Equal(1, await fixture.ExecuteAttachment("run", async (plan, manifest, output, token) =>
        {
            await WebFormsReviewAttachmentExecution.WriteAsync(plan, manifest, output, token);
            if (mutation == "parent-report") File.AppendAllText(Path.Combine(parent, "report.md"), "changed public fixture");
            if (mutation == "parent-sidecar") File.WriteAllText(Path.Combine(parent, "index.sqlite-wal"), "active public fixture");
            if (mutation == "source") File.AppendAllText(Path.Combine(fixture.Source, "Pages", "Lookup.aspx.vb"), "' changed public fixture\n");
            if (mutation == "derived")
            {
                var path = Path.Combine(output, "scan-manifest.json");
                var derived = JsonSerializer.Deserialize<ScanManifest>(File.ReadAllText(path), JsonOptions)!;
                File.WriteAllText(path, JsonSerializer.Serialize(derived with
                { CompiledAttachment = derived.CompiledAttachment! with { ParentIndexSha256 = new string('a', 64) } }, JsonOptions));
            }
        }));
        Assert.Equal("scan-failed", fixture.LastCheckpoint().State);
        Assert.Null(fixture.LastCheckpoint().ScanId);
        Assert.DoesNotContain("webFormsExecution=scan-completed", fixture.Output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.Root, fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Theory]
    [InlineData("parent")]
    [InlineData("output")]
    [InlineData("extra")]
    public async Task Attachment_resume_rejects_changed_parent_or_derived_artifacts_without_reextracting(string mutation)
    {
        using var fixture = new Fixture();
        var parent = await fixture.PreflightAttachment();
        Assert.Equal(0, await fixture.Execute("run", (_, _, _, _) => throw new InvalidOperationException("must not source scan")));
        var output = Path.Combine(fixture.Run, fixture.LastCheckpoint().Attempt, "scan");
        if (mutation == "parent") File.AppendAllText(Path.Combine(parent, "report.md"), "changed public fixture");
        if (mutation == "output") File.AppendAllText(Path.Combine(output, "report.md"), "changed public fixture");
        if (mutation == "extra") File.WriteAllText(Path.Combine(output, "extra.json"), "{}");
        Assert.Equal(1, await fixture.ExecuteAttachment("resume", (_, _, _, _) => throw new InvalidOperationException("must not reextract")));
        Assert.Equal(2, fixture.LastCheckpoint().Sequence);
        Assert.DoesNotContain("webFormsExecution=scan-completed", fixture.Output.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Native_report_failure_identifies_stage_without_exposing_private_paths()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        var plan = JsonSerializer.Deserialize<WebFormsReviewPreflightManifest>(
            File.ReadAllText(Path.Combine(fixture.Run, "run-manifest.json")), JsonOptions)!;
        var exception = await Assert.ThrowsAsync<InvalidDataException>(() =>
            WebFormsReviewReportExecution.WriteAsync(plan, Path.Combine(fixture.Run, "missing-scan"),
                Path.Combine(fixture.Run, "failed-report"), CancellationToken.None));
        Assert.Equal("WEBFORMS_NATIVE_REPORT_COMBINE_FAILED", exception.Message);
        Assert.DoesNotContain(fixture.Root, exception.Message, StringComparison.Ordinal);
    }
    [Fact]
    public async Task Native_attachment_reports_pin_parent_and_generated_view_without_source_scan()
    {
        using var fixture = new Fixture();
        fixture.Config = fixture.Config with { Budgets = fixture.Config.Budgets with { Reports = new(MaxProjectionInputBytes: 1_048_576) } };
        var parent = await fixture.PreflightAttachment(manifestBytes: ScanManifest.MaxReviewBytes);
        var parentHash = Hash(Path.Combine(parent, "index.sqlite"));
        Assert.Equal(0, await fixture.ExecuteReports("run", WebFormsReviewReportExecution.WriteAsync));
        var checkpoint = fixture.LastCheckpoint();
        Assert.Contains("reportPhaseSourceRescanned=false;scanOperation=attach;scanCheckpointSha256=", fixture.Output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("reviewOnly=true;sourceRescanned=true", fixture.Output.ToString(), StringComparison.Ordinal);
        Assert.Equal("reports-completed-review-only", checkpoint.State);
        Assert.Equal(parentHash, Hash(Path.Combine(parent, "index.sqlite")));
        var handoff = JsonSerializer.Deserialize<NativeWebFormsReviewHandoff>(File.ReadAllText(Path.Combine(fixture.Run,
            checkpoint.Reports!.ReportAttempt, "handoff.local.json")), JsonOptions)!;
        Assert.Equal(2, handoff.ScanManifests.Count);
        Assert.Equal("review-only-static-not-runtime", handoff.ClaimLevel);
        Assert.Equal(checkpoint.Reports.ResultBoundedInputSha256, handoff.BoundedInputSha256);
        Assert.Equal(Hash(typeof(WebFormsReviewExecutionCommand).Assembly.Location), handoff.GeneratorSha256);
        Assert.Equal(0, await fixture.ExecuteReports("resume", (_, _, _, _) => throw new InvalidOperationException("must not rerender")));
        Assert.Equal(checkpoint.Sequence, fixture.LastCheckpoint().Sequence);
    }
    [Fact]
    public async Task Report_recovery_verifies_large_attachment_manifest_content()
    {
        using var fixture = new Fixture();
        fixture.Config = fixture.Config with { Budgets = fixture.Config.Budgets with { Reports = new(MaxProjectionInputBytes: 1_048_576) { MaxEvidenceNodes = 2 } } };
        await fixture.PreflightAttachment(manifestBytes: ScanManifest.MaxReviewBytes);
        Assert.Equal(1, await fixture.ExecuteReports("run", WebFormsReviewReportExecution.WriteAsync));
        Assert.Contains("WEBFORMS_EVIDENCE_NODE_LIMIT", fixture.LastCheckpoint().Gaps);

        using var error = new StringWriter();
        var exit = await TraceMapCommand.RunAsync(["webforms-review", "recover-reports", "--run", fixture.Run,
            "--out", Path.Combine(fixture.Root, "recovered")], TextWriter.Null, error);
        Assert.True(exit == 0, error.ToString());
    }

    [Fact]
    public async Task Report_policy_tampering_is_rejected_even_with_a_recomputed_payload_hash()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var checkpoint = fixture.LastCheckpoint();
        var changed = checkpoint with { Reports = checkpoint.Reports! with { PolicySha256 = new string('a', 64) }, CheckpointPayloadSha256 = "" };
        changed = changed with { CheckpointPayloadSha256 = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(changed, JsonOptions))) };
        File.WriteAllText(Path.Combine(fixture.Run, "checkpoints", "0004.json"), JsonSerializer.Serialize(changed, JsonOptions));
        Assert.Equal(1, await fixture.ExecuteReports("resume", (_, _, _, _) => throw new InvalidOperationException("must not execute")));
        Assert.Contains("REPORT_CONTEXT_INVALID", fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Report_output_limit_keeps_scan_completed_and_partial_report_unadmitted()
    {
        using var fixture = new Fixture();
        fixture.Config = fixture.Config with { Budgets = fixture.Config.Budgets with { Reports = new(MaxOutputBytes: 1) } };
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        var scan = fixture.LastCheckpoint();
        Assert.Equal(1, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        Assert.Equal("reports-failed", fixture.LastCheckpoint().State);
        Assert.Equal(scan.Artifacts, fixture.LastCheckpoint().Artifacts);
        Assert.True(File.Exists(Path.Combine(fixture.Run, fixture.LastCheckpoint().Reports!.ReportAttempt, "combined.sqlite")));
        Assert.Contains("WEBFORMS_NATIVE_REPORT_OUTPUT_LIMIT", fixture.LastCheckpoint().Gaps);
        Assert.Contains("WEBFORMS_NATIVE_REPORT_OUTPUT_LIMIT", fixture.Error.ToString(), StringComparison.Ordinal);
    }
    [Fact]
    public async Task Failed_report_keeps_scan_and_partial_bytes_and_resumes_into_fresh_report_attempt()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        var scan = fixture.LastCheckpoint();
        string? marker = null;
        Assert.Equal(1, await fixture.ExecuteReports("resume", (_, _, path, _) =>
        {
            Directory.CreateDirectory(path);
            marker = Path.Combine(path, "partial.txt"); File.WriteAllText(marker, "retained unadmitted partial bytes");
            throw new InvalidOperationException("public simulated report failure");
        }));
        var failed = fixture.LastCheckpoint();
        Assert.Equal("reports-failed", failed.State);
        Assert.Equal("reports", failed.PhaseUsage!.Phase);
        Assert.Equal(scan.Artifacts, failed.Artifacts);
        var markerHash = Hash(marker!);
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var complete = fixture.LastCheckpoint();
        Assert.Contains("reviewOnly=true;sourceRescanned=false", fixture.Output.ToString(), StringComparison.Ordinal);
        Assert.Equal("reports-completed-review-only", complete.State);
        Assert.Equal(6, complete.Sequence);
        Assert.Equal(scan.Attempt, complete.Attempt);
        Assert.NotEqual(failed.Reports!.ReportAttempt, complete.Reports!.ReportAttempt);
        Assert.Equal(markerHash, Hash(marker!));
        foreach (var artifact in scan.Artifacts) Assert.Equal(artifact.Sha256, Hash(Path.Combine(fixture.Run, artifact.RelativePath)));
    }
    [Fact]
    public async Task Cancelled_report_is_recorded_without_rescanning_on_resume()
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.ExecuteReports("resume", (_, _, _, _) =>
        {
            cancellation.Cancel(); throw new OperationCanceledException(cancellation.Token);
        }, cancellation.Token));
        Assert.Equal("reports-cancelled", fixture.LastCheckpoint().State);
        Assert.Equal("reports", fixture.LastCheckpoint().PhaseUsage!.Phase);
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        Assert.Equal("reports-completed-review-only", fixture.LastCheckpoint().State);
    }
    [Theory]
    [InlineData("before-admission")]
    [InlineData("completed-resume")]
    public async Task Changed_report_bytes_refuse_admission_or_completed_resume(string when)
    {
        using var fixture = new Fixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        var result = await fixture.ExecuteReports("resume", async (plan, scan, path, token) =>
        {
            var produced = await WebFormsReviewReportExecution.WriteAsync(plan, scan, path, token);
            if (when == "before-admission") File.AppendAllText(Path.Combine(path, "index.html"), "changed");
            return produced;
        });
        if (when == "before-admission")
        {
            Assert.Equal(1, result);
            Assert.Equal("reports-failed", fixture.LastCheckpoint().State);
            Assert.Contains("REPORT_OUTPUT_CHANGED", fixture.Error.ToString(), StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(0, result);
            var complete = fixture.LastCheckpoint();
            File.AppendAllText(Path.Combine(fixture.Run, complete.Reports!.ReportAttempt, "handoff.local.json"), "changed");
            Assert.Equal(1, await fixture.ExecuteReports("resume", (_, _, _, _) => throw new InvalidOperationException("must not regenerate")));
            Assert.Contains("OUTPUT_CHANGED", fixture.Error.ToString(), StringComparison.Ordinal);
            Assert.Equal(complete.Sequence, fixture.LastCheckpoint().Sequence);
        }
    }
    [Theory]
    [InlineData(null, 20_000_000)]
    [InlineData(7, 20_000_000)]
    [InlineData(20_000_000, 40_000_000)]
    [InlineData(30_000_000, 50_000_000)]
    [InlineData(49_999_999, 50_000_000)]
    public void Report_recovery_node_budget_strictly_increases_within_supported_ceiling(int? failedLimit, int expected)
    {
        var actual = WebFormsReviewExecutionCommand.RecoveryMaxEvidenceNodes(failedLimit);
        Assert.Equal(expected, actual);
        Assert.True(actual > (failedLimit ?? WebFormsReviewEvidenceIndex.MaxNodes));
    }
    [Theory]
    [InlineData(1)]
    [InlineData(50_000_001)]
    public void Report_recovery_refuses_invalid_node_budgets(int failedLimit) =>
        Assert.ThrowsAny<Exception>(() => WebFormsReviewExecutionCommand.RecoveryMaxEvidenceNodes(failedLimit));
    [Fact]
    public async Task Report_recovery_at_supported_ceiling_refuses_before_creating_bundle()
    {
        using var fixture = new Fixture();
        fixture.Config = fixture.Config with { Budgets = fixture.Config.Budgets with { Reports = new() { MaxEvidenceNodes = WebFormsReviewEvidenceIndex.MaxSupportedNodes } } };
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(1, await fixture.ExecuteReports("resume", (_, _, _, _) => throw WebFormsReviewEvidenceIndex.Invalid("NODE_LIMIT")));
        var target = Path.Combine(fixture.Root, "ceiling-recovery");
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "recover-reports", "--run", fixture.Run, "--out", target], output, error));
        Assert.Contains("WEBFORMS_EXECUTION_RECOVERY_NODE_BUDGET_EXHAUSTED", error.ToString());
        Assert.False(Directory.Exists(target));
        Assert.Equal(before, Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash));
    }
    [Theory]
    [InlineData("valid")]
    [InlineData("wrong-scan")]
    [InlineData("wrong-symbol")]
    [InlineData("duplicate-json")]
    public async Task Exact_compiled_root_requery_does_not_require_original_handler_membership(string scenario)
    {
        using var fixture = new Fixture();
        fixture.AddPublicEventFixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var bundle = Path.Combine(fixture.Run, fixture.LastCheckpoint().Reports!.ReportAttempt);
        CombinedPathSymbolRoot root;
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(bundle, "combined.sqlite"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT s.source_index_id,s.scan_id,s.commit_sha,f.target_symbol FROM combined_facts f JOIN index_sources s ON s.source_index_id=f.source_index_id WHERE f.fact_type='ManagedMethodDeclared' ORDER BY f.target_symbol LIMIT 1";
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            root = new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
        }
        if (scenario == "wrong-scan") root = root with { ScanId = "missing" };
        if (scenario == "wrong-symbol") root = root with { SymbolId = "missing" };
        var selector = Path.Combine(fixture.Root, "compiled-root.local.json");
        var json = JsonSerializer.Serialize(root, JsonOptions);
        if (scenario == "duplicate-json") json = json.Replace("\"scanId\":", "\"scanId\":\"other\",\"scanId\":", StringComparison.Ordinal);
        File.WriteAllText(selector, json);
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        var destination = Path.Combine(fixture.Root, "compiled-query");
        using var error = new StringWriter();
        var result = await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
            "--bundle", bundle, "--compiled-root", selector, "--out", destination], TextWriter.Null, error);
        Assert.True(result == (scenario == "valid" ? 0 : 1), error.ToString());
        if (scenario == "valid")
        {
            var receipt = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(destination,
                WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
            Assert.Equal(root, receipt.Root);
            Assert.Equal("exact-compiled-method", receipt.RootSelectionKind);
            Assert.Equal("compiled-il-with-root-attachment", receipt.Query.TraversalScope);
            Assert.Equal("single-compiled-method-retained-static-review-not-parity", receipt.ClaimLevel);
            Assert.Equal(WebFormsReviewExecutionCommand.HandlerRequeryHash(receipt), receipt.BoundedInputSha256);
        }
        else Assert.False(Directory.Exists(destination));
        Assert.Equal(before, Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash));
    }
    [Theory]
    [InlineData(32)]
    [InlineData(48)]
    public async Task Completed_handler_requery_depth_override_preserves_original_artifacts(int depth)
    {
        using var fixture = new Fixture();
        fixture.AddPublicEventFixture();
        await fixture.Preflight();
        Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(0, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var checkpoint = fixture.LastCheckpoint();
        var bundle = Path.Combine(fixture.Run, checkpoint.Reports!.ReportAttempt);
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        var destination = Path.Combine(fixture.Root, "deeper-completed-query");
        using var error = new StringWriter();
        var result = await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
            "--bundle", bundle, "--handler", "Names_Init", "--out", destination,
            "--max-depth", depth.ToString(System.Globalization.CultureInfo.InvariantCulture)], TextWriter.Null, error);
        Assert.True(result == 0, error.ToString());
        var receipt = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(destination,
            WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
        Assert.Equal(depth, receipt.Query.MaxDepth);
        Assert.Null(receipt.RootSelectionKind);
        Assert.Equal("database-operations", receipt.Query.ToSurface);
        Assert.Equal(0, receipt.ExactChains);
        Assert.Equal(TraceMap.Reporting.RetainedMethodGraphWriter.JsonName, receipt.ZeroPathDiagnosticReport);
        Assert.Equal(4, receipt.Artifacts.Count);
        foreach (var artifact in receipt.Artifacts)
            Assert.Equal(artifact.Sha256, Hash(Path.Combine(destination, artifact.RelativePath)));
        using var graphDocument = JsonDocument.Parse(File.ReadAllText(Path.Combine(destination, receipt.ZeroPathDiagnosticReport!)));
        Assert.Equal(64, graphDocument.RootElement.GetProperty("generatorSha256").GetString()!.Length);
        Assert.Equal(64, graphDocument.RootElement.GetProperty("boundedInputSha256").GetString()!.Length);
        var graph = graphDocument.RootElement.GetProperty("graph");
        Assert.True(graph.GetProperty("work").GetInt32() + receipt.TraversalWorkUnits <= fixture.Config.Budgets.GraphMaxWork);
        Assert.NotNull(receipt.CompletedReportSha256);
        Assert.True(receipt.PathEnumerationPerformed);
        Assert.Equal(WebFormsReviewExecutionCommand.HandlerRequeryHash(receipt), receipt.BoundedInputSha256);
        Assert.Equal(before.Count, Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).Length);
        foreach (var (path, hash) in before) Assert.Equal(hash, Hash(path));
    }
    [Theory]
    [InlineData("unchanged")]
    [InlineData("compiled")]
    [InlineData("application")]
    [InlineData("scan")]
    [InlineData("existing-output")]
    public async Task Report_recovery_reuses_consistent_failed_outputs_in_separate_bundle_and_refuses_tampering(string mutation)
    {
        using var fixture = new Fixture(); fixture.AddPublicEventFixture();
        fixture.Config = fixture.Config with { Budgets = fixture.Config.Budgets with { Reports = new() { MaxEvidenceNodes = 7 } } };
        await fixture.Preflight(); Assert.Equal(0, await fixture.Execute("run", Scan));
        Assert.Equal(1, await fixture.ExecuteReports("resume", WebFormsReviewReportExecution.WriteAsync));
        var failed = fixture.LastCheckpoint(); Assert.Contains("WEBFORMS_EVIDENCE_NODE_LIMIT", failed.Gaps);
        var attempt = Path.Combine(fixture.Run, failed.Reports!.ReportAttempt);
        var target = Path.Combine(fixture.Root, "recovered");
        if (mutation == "compiled") File.AppendAllText(Path.Combine(attempt, "compiled/compiled-paths.handoff.local.json"), " ");
        if (mutation == "application") File.AppendAllText(Path.Combine(attempt, "handoff.local.json"), "invalid");
        if (mutation == "scan") File.AppendAllText(Path.Combine(fixture.Run, failed.Artifacts[0].RelativePath), "invalid");
        if (mutation == "existing-output") Directory.CreateDirectory(target);
        var before = Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).ToDictionary(path => path, Hash);
        using var output = new StringWriter(); using var error = new StringWriter();
        var exit = await TraceMapCommand.RunAsync(["webforms-review", "recover-reports", "--run", fixture.Run, "--out", target], output, error);
        if (mutation == "unchanged")
        {
            Assert.True(exit == 0, error.ToString());
            Assert.Contains("no-graph-traversal", output.ToString());
            var receipt = JsonSerializer.Deserialize<WebFormsReportRecoveryReceipt>(File.ReadAllText(Path.Combine(target,
                WebFormsReviewExecutionCommand.RecoveryName)), JsonOptions)!;
            Assert.Equal("recovered-static-reports-original-run-not-completed", receipt.ClaimLevel);
            Assert.Equal(WebFormsReviewExecutionCommand.RecoveryHash(receipt), receipt.BoundedInputSha256);
            Assert.Equal(WebFormsReviewEvidenceIndex.NewPlanMaxNodes, receipt.MaxEvidenceNodes);
            Assert.Equal("reports-failed", fixture.LastCheckpoint().State);
            using var query = new StringWriter();
            Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "query-recovery", "--bundle", target,
                "--document", "compiled", "--pointer", "/chains", "--depth", "0"], query, error));
            Assert.Contains("recovered-static-reports-original-run-not-completed", query.ToString());
            using var handlerQuery = new StringWriter();
            Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "query-recovery", "--bundle", target,
                "--handler", "MissingHandler"], handlerQuery, error));
            Assert.Contains("/handler-summary/exactChains", handlerQuery.ToString());
            var handlerFolder = Path.Combine(fixture.Root, "handler-query");
            using var requeryOutput = new StringWriter();
            Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                "--bundle", target, "--handler", "Names_Init", "--out", handlerFolder], requeryOutput, error));
            var handlerReceipt = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(handlerFolder,
                WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
            Assert.Equal(WebFormsReviewExecutionCommand.HandlerRequeryHash(handlerReceipt), handlerReceipt.BoundedInputSha256);
            Assert.True(handlerReceipt.Query.ExactFromSymbol);
            Assert.Single(handlerReceipt.Query.SymbolRoots!);
            Assert.NotNull(handlerReceipt.GraphObservation);
            Assert.True(handlerReceipt.PathEnumerationPerformed);
            Assert.Equal(TraceMap.Reporting.GroupedCompiledPathReportWriter.HtmlName, handlerReceipt.PrimaryReport);
            Assert.Equal(handlerReceipt.CombinedIndexSha256, handlerReceipt.GraphObservation.InputSha256);
            Assert.Contains("no-scan;no-combine", requeryOutput.ToString());
            foreach (var depth in new[] { 1, 32, 48, 64 })
            {
                var deeperFolder = Path.Combine(fixture.Root, $"handler-depth-{depth}");
                Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                    "--bundle", target, "--handler", "Names_Init", "--out", deeperFolder,
                    "--max-depth", depth.ToString(System.Globalization.CultureInfo.InvariantCulture)], requeryOutput, error));
                var deeper = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(deeperFolder,
                    WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
                Assert.Equal(depth, deeper.Query.MaxDepth);
                Assert.Equal(handlerReceipt.Query.MaxTraversalWork, deeper.Query.MaxTraversalWork);
                Assert.Equal(handlerReceipt.Query.MaxPaths, deeper.Query.MaxPaths);
                Assert.Equal(handlerReceipt.Query.MaxFrontier, deeper.Query.MaxFrontier);
                Assert.Equal(handlerReceipt.CombinedIndexSha256, deeper.CombinedIndexSha256);
                Assert.Equal(WebFormsReviewExecutionCommand.HandlerRequeryHash(deeper), deeper.BoundedInputSha256);
                Assert.NotEqual(deeper.BoundedInputSha256,
                    WebFormsReviewExecutionCommand.HandlerRequeryHash(deeper with { Query = deeper.Query with { MaxDepth = depth == 1 ? 2 : 1 } }));
            }
            foreach (var value in new[] { "0", "65", "-1", "abc", "2147483648" })
            {
                var invalidFolder = Path.Combine(fixture.Root, "invalid-depth");
                Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                    "--bundle", target, "--handler", "Names_Init", "--out", invalidFolder, "--max-depth", value], TextWriter.Null, error));
                Assert.False(Directory.Exists(invalidFolder));
            }
            var graphFolder = Path.Combine(fixture.Root, "handler-method-graph");
            Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                "--bundle", target, "--handler", "Names_Init", "--out", graphFolder, "--view", "method-graph", "--max-depth", "32"], requeryOutput, error));
            var graphReceipt = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(graphFolder,
                WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
            Assert.Equal("unfiltered-retained-outgoing", graphReceipt.Query.TraversalScope);
            Assert.Equal(32, graphReceipt.Query.MaxDepth);
            Assert.Null(graphReceipt.Query.ToSurface);
            Assert.False(graphReceipt.PathEnumerationPerformed);
            Assert.Equal("method-graph", graphReceipt.ReportVariant);
            Assert.Equal(0, graphReceipt.ExactChains);
            Assert.Equal(0, graphReceipt.EvidenceVariants);
            Assert.Equal(TraceMap.Reporting.RetainedMethodGraphWriter.HtmlName, graphReceipt.PrimaryReport);
            Assert.False(File.Exists(Path.Combine(graphFolder, TraceMap.Reporting.GroupedCompiledPathReportWriter.HtmlName)));
            Assert.False(File.Exists(Path.Combine(graphFolder, TraceMap.Reporting.GroupedCompiledPathReportWriter.HandoffName)));
            Assert.DoesNotContain(graphReceipt.Artifacts, artifact => artifact.RelativePath.StartsWith("compiled-paths.", StringComparison.Ordinal));
            Assert.Equal(WebFormsReviewExecutionCommand.HandlerRequeryHash(graphReceipt), graphReceipt.BoundedInputSha256);
            Assert.Contains(graphReceipt.Artifacts, artifact => artifact.RelativePath == TraceMap.Reporting.RetainedMethodGraphWriter.JsonName);
            Assert.Contains("Call graph tree", File.ReadAllText(Path.Combine(graphFolder, TraceMap.Reporting.RetainedMethodGraphWriter.HtmlName)));
            var fillFolder = Path.Combine(fixture.Root, "handler-fill-query");
            using var fillOutput = new StringWriter();
            Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                "--bundle", target, "--handler", "Names_Init", "--out", fillFolder, "--surface-name", "DbDataAdapter.Fill"], fillOutput, error));
            var fillReceipt = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(fillFolder,
                WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
            Assert.Equal("DbDataAdapter.Fill", fillReceipt.Query.SurfaceName);
            Assert.Equal(WebFormsReviewExecutionCommand.HandlerRequeryHash(fillReceipt), fillReceipt.BoundedInputSha256);
            Assert.Equal(handlerReceipt.CombinedIndexSha256, fillReceipt.CombinedIndexSha256);
            Assert.Contains("handlerQuery.terminalScope=DbDataAdapter.Fill", fillOutput.ToString());
            var compiledFolder = Path.Combine(fixture.Root, "handler-compiled-query");
            using var compiledOutput = new StringWriter();
            Assert.Equal(0, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                "--bundle", target, "--handler", "Names_Init", "--out", compiledFolder, "--surface-name", "DbDataAdapter.Fill",
                "--traversal-scope", "compiled-il", "--max-depth", "48"], compiledOutput, error));
            var compiledReceipt = JsonSerializer.Deserialize<WebFormsHandlerRequeryReceipt>(File.ReadAllText(Path.Combine(compiledFolder,
                WebFormsReviewExecutionCommand.HandlerRequeryName)), JsonOptions)!;
            Assert.Equal("compiled-il-with-root-attachment", compiledReceipt.Query.TraversalScope);
            Assert.Equal(48, compiledReceipt.Query.MaxDepth);
            Assert.Equal(WebFormsReviewExecutionCommand.HandlerRequeryHash(compiledReceipt), compiledReceipt.BoundedInputSha256);
            Assert.Equal(handlerReceipt.CombinedIndexSha256, compiledReceipt.CombinedIndexSha256);
            Assert.NotEqual(compiledReceipt.BoundedInputSha256, fillReceipt.BoundedInputSha256);
            var badScope = Path.Combine(fixture.Root, "bad-scope");
            Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                "--bundle", target, "--handler", "Names_Init", "--out", badScope,
                "--max-depth", "32", "--max-depth", "48"], TextWriter.Null, error));
            Assert.False(Directory.Exists(badScope));
            Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                "--bundle", target, "--handler", "Names_Init", "--out", badScope, "--surface-name", "Wrong"], TextWriter.Null, error));
            Assert.False(Directory.Exists(badScope));
            Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                "--bundle", target, "--handler", "Names_Init", "--out", badScope, "--traversal-scope", "Wrong"], TextWriter.Null, error));
            Assert.False(Directory.Exists(badScope));
            Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                "--bundle", target, "--handler", "Names_Init", "--out", handlerFolder], TextWriter.Null, error));
            Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "requery-handler", "--run", fixture.Run,
                "--bundle", target, "--handler", "MissingHandler", "--out", Path.Combine(fixture.Root, "missing-handler")], TextWriter.Null, error));
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "missing-handler")));
            File.AppendAllText(Path.Combine(target, WebFormsReviewEvidenceIndex.Name), "tamper");
            Assert.Equal(1, await TraceMapCommand.RunAsync(["webforms-review", "query-recovery", "--bundle", target], TextWriter.Null, error));
        }
        else { Assert.Equal(1, exit); Assert.DoesNotContain(fixture.Root, error.ToString()); Assert.False(File.Exists(Path.Combine(target, WebFormsReviewExecutionCommand.RecoveryName))); }
        Assert.Equal(before.Count, Directory.GetFiles(fixture.Run, "*", SearchOption.AllDirectories).Length);
        foreach (var (path, hash) in before) Assert.Equal(hash, Hash(path));
    }
}
