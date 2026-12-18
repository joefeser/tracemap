using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TraceMap.Core;
using TraceMap.Storage;

namespace TraceMap.Tests;

public sealed class CSharpGraphCorrectnessFixtureTests
{
    private const string SemanticExtractor = "CSharpSemanticExtractor";
    private const string AssemblyVersion = "1.0.0.0";
    private const string ReceiverFixtureFilePath = "src/ReceiverSample/Receivers.cs";
    private const int ReceiverFixtureGapLine = 38;

    [Fact]
    public void Same_name_types_keep_assembly_aware_ids_and_local_framework_collisions_separate()
    {
        using var temp = new TempDirectory();
        WriteProject(temp.Path, "Alpha");
        WriteProject(temp.Path, "Beta");
        WriteProject(temp.Path, "CollisionApp");
        WriteSource(temp.Path, "Alpha", "Collision.cs", """
            namespace Shared;

            public sealed class Collision
            {
                public void Ping() { }

                public void Invoke()
                {
                    Ping();
                }
            }
            """);
        WriteSource(temp.Path, "Beta", "Collision.cs", """
            namespace Shared;

            public sealed class Collision
            {
                public void Ping() { }

                public void Invoke()
                {
                    Ping();
                }
            }
            """);
        WriteSource(temp.Path, "CollisionApp", "TaskCollision.cs", """
            namespace CollisionApp;

            public sealed class Task
            {
                public void Run() { }
            }

            public sealed class Caller
            {
                public void Execute()
                {
                    var local = new Task();
                    var external = System.Threading.Tasks.Task.CompletedTask;
                    local.Run();
                    external.GetAwaiter();
                }
            }
            """);

        var result = Scan(temp.Path);

        Assert.Equal("Succeeded", result.Manifest.BuildStatus);
        Assert.DoesNotContain(result.Facts, fact =>
            fact.FactType == FactTypes.AnalysisGap
            && fact.RuleId == RuleIds.CSharpSemanticWorkspace);

        var alphaDeclaration = AssertSemanticFact(result, FactTypes.TypeDeclared, "src/Alpha/Collision.cs", 3, 11, "global::Shared.Collision");
        var betaDeclaration = AssertSemanticFact(result, FactTypes.TypeDeclared, "src/Beta/Collision.cs", 3, 11, "global::Shared.Collision");
        Assert.Equal("csharp type Alpha%401.0.0.0 Shared.Collision", alphaDeclaration.Properties["targetSymbolId"]);
        Assert.Equal("csharp type Beta%401.0.0.0 Shared.Collision", betaDeclaration.Properties["targetSymbolId"]);
        Assert.NotEqual(alphaDeclaration.Properties["targetSymbolId"], betaDeclaration.Properties["targetSymbolId"]);

        var alphaCall = AssertSemanticCall(result, "src/Alpha/Collision.cs", 9, "Ping");
        var betaCall = AssertSemanticCall(result, "src/Beta/Collision.cs", 9, "Ping");
        Assert.Equal("Alpha", alphaCall.Properties["callerAssemblyName"]);
        Assert.Equal("Alpha", alphaCall.Properties["calleeAssemblyName"]);
        Assert.Equal("Beta", betaCall.Properties["callerAssemblyName"]);
        Assert.Equal("Beta", betaCall.Properties["calleeAssemblyName"]);
        AssertCallIdentity(
            alphaCall,
            "csharp method v2 csharp%20type%20Alpha%25401.0.0.0%20Shared.Collision Invoke`0()->void",
            "csharp method v2 csharp%20type%20Alpha%25401.0.0.0%20Shared.Collision Ping`0()->void",
            "Alpha",
            "Alpha");
        AssertCallIdentity(
            betaCall,
            "csharp method v2 csharp%20type%20Beta%25401.0.0.0%20Shared.Collision Invoke`0()->void",
            "csharp method v2 csharp%20type%20Beta%25401.0.0.0%20Shared.Collision Ping`0()->void",
            "Beta",
            "Beta");
        Assert.NotEqual(alphaCall.Properties["targetSymbolId"], betaCall.Properties["targetSymbolId"]);

        var localTask = AssertSemanticFact(result, FactTypes.TypeDeclared, "src/CollisionApp/TaskCollision.cs", 3, 6, "global::CollisionApp.Task");
        Assert.Equal("csharp type CollisionApp%401.0.0.0 CollisionApp.Task", localTask.Properties["targetSymbolId"]);
        var localRun = AssertSemanticCall(result, "src/CollisionApp/TaskCollision.cs", 14, "Run");
        var externalAwaiter = AssertSemanticCall(result, "src/CollisionApp/TaskCollision.cs", 15, "GetAwaiter");
        const string executeId = "csharp method v2 csharp%20type%20CollisionApp%25401.0.0.0%20CollisionApp.Caller Execute`0()->void";
        AssertCallIdentity(
            localRun,
            executeId,
            "csharp method v2 csharp%20type%20CollisionApp%25401.0.0.0%20CollisionApp.Task Run`0()->void",
            "CollisionApp",
            "CollisionApp");
        AssertCallIdentity(
            externalAwaiter,
            executeId,
            "csharp method v2 csharp%20type%20System.Runtime%254010.0.0.0%20System.Threading.Tasks.Task GetAwaiter`0()->System.Runtime%4010.0.0.0%3ASystem.Runtime.CompilerServices.TaskAwaiter",
            "CollisionApp",
            "System.Runtime",
            calleeAssemblyVersion: "10.0.0.0");
        Assert.NotEqual(localRun.Properties["targetSymbolId"], externalAwaiter.Properties["targetSymbolId"]);
    }

    [Fact]
    public void Partial_type_declarations_merge_and_cross_file_call_uses_canonical_member_endpoints()
    {
        using var temp = new TempDirectory();
        WriteProject(temp.Path, "PartialSample");
        WriteSource(temp.Path, "PartialSample", "Worker.State.cs", """
            namespace PartialSample;

            public sealed partial class Worker
            {
                private readonly Helper helper = new();

                public void Run()
                {
                    Execute();
                    helper.Touch();
                }
            }

            public sealed class Helper
            {
                public void Touch() { }
            }
            """);
        WriteSource(temp.Path, "PartialSample", "Worker.Behavior.cs", """
            namespace PartialSample;

            public sealed partial class Worker
            {
                private void Execute()
                {
                    helper.Touch();
                }
            }
            """);

        var result = Scan(temp.Path);

        Assert.Equal("Succeeded", result.Manifest.BuildStatus);
        Assert.DoesNotContain(result.Facts, fact =>
            fact.FactType == FactTypes.AnalysisGap
            && fact.RuleId == RuleIds.CSharpSemanticWorkspace);
        var stateDeclaration = AssertSemanticFact(result, FactTypes.TypeDeclared, "src/PartialSample/Worker.State.cs", 3, 12, "global::PartialSample.Worker");
        var behaviorDeclaration = AssertSemanticFact(result, FactTypes.TypeDeclared, "src/PartialSample/Worker.Behavior.cs", 3, 9, "global::PartialSample.Worker");
        Assert.Equal("csharp type PartialSample%401.0.0.0 PartialSample.Worker", stateDeclaration.Properties["targetSymbolId"]);
        Assert.Equal(stateDeclaration.Properties["targetSymbolId"], behaviorDeclaration.Properties["targetSymbolId"]);

        var crossFileCall = AssertSemanticCall(result, "src/PartialSample/Worker.State.cs", 9, "Execute");
        const string workerRunId = "csharp method v2 csharp%20type%20PartialSample%25401.0.0.0%20PartialSample.Worker Run`0()->void";
        const string workerExecuteId = "csharp method v2 csharp%20type%20PartialSample%25401.0.0.0%20PartialSample.Worker Execute`0()->void";
        const string helperTouchId = "csharp method v2 csharp%20type%20PartialSample%25401.0.0.0%20PartialSample.Helper Touch`0()->void";
        AssertCallIdentity(crossFileCall, workerRunId, workerExecuteId, "PartialSample", "PartialSample");

        var helperCalls = result.Facts
            .Where(fact => IsSemanticCall(fact, "Touch"))
            .OrderBy(fact => fact.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(fact => fact.Evidence.StartLine)
            .ToArray();
        Assert.Collection(
            helperCalls,
            call =>
            {
                AssertSpanAndProvenance(call, "src/PartialSample/Worker.Behavior.cs", 7, 7);
                AssertCallIdentity(call, workerExecuteId, helperTouchId, "PartialSample", "PartialSample");
            },
            call =>
            {
                AssertSpanAndProvenance(call, "src/PartialSample/Worker.State.cs", 10, 10);
                AssertCallIdentity(call, workerRunId, helperTouchId, "PartialSample", "PartialSample");
            });
        Assert.Equal(helperCalls[0].Properties["targetSymbolId"], helperCalls[1].Properties["targetSymbolId"]);
    }

    [Fact]
    public void Receiver_resolution_honors_fields_parameters_inline_declarations_and_shadowing_and_reports_unresolved_calls()
    {
        using var temp = new TempDirectory();
        WriteProject(temp.Path, "ReceiverSample");
        WriteSource(temp.Path, "ReceiverSample", "Receivers.cs", """
            namespace Alpha
            {
                public sealed class Receiver { public void Touch() { } }
            }

            namespace Beta
            {
                public sealed class Receiver { public void Touch() { } }
            }

            namespace ReceiverSample
            {
                public sealed class Consumer
                {
                    private readonly Alpha.Receiver receiver = new();
                    public PropertyReceiver Property { get; } = new();

                    public void Exercise(Beta.Receiver parameter, object candidate)
                    {
                        receiver.Touch();
                        parameter.Touch();
                        Property.Touch();
                        if (TryResolve(out var inline)) inline.Touch();
                        if (candidate is PatternReceiver patterned) patterned.Touch();
                        {
                            var receiver = new Beta.Receiver();
                            receiver.Touch();
                            this.receiver.Touch();
                        }
                    }

                    private static bool TryResolve(out InlineReceiver value)
                    {
                        value = new InlineReceiver();
                        return true;
                    }

                    public void Broken(MissingReceiver missing)
                    {
                        missing.Touch();
                    }
                }

                public sealed class PropertyReceiver { public void Touch() { } }
                public sealed class InlineReceiver { public void Touch() { } }
                public sealed class PatternReceiver { public void Touch() { } }
            }
            """);

        var result = Scan(temp.Path);

        Assert.Equal("FailedOrPartial", result.Manifest.BuildStatus);
        Assert.Equal("Level1SemanticAnalysisReduced", result.Manifest.AnalysisLevel);
        const string exerciseId = "csharp method v2 csharp%20type%20ReceiverSample%25401.0.0.0%20ReceiverSample.Consumer Exercise`0(None%3AReceiverSample%401.0.0.0%3ABeta.Receiver%2CNone%3ASystem.Runtime%4010.0.0.0%3Aobject)->void";
        const string alphaTouchId = "csharp method v2 csharp%20type%20ReceiverSample%25401.0.0.0%20Alpha.Receiver Touch`0()->void";
        const string betaTouchId = "csharp method v2 csharp%20type%20ReceiverSample%25401.0.0.0%20Beta.Receiver Touch`0()->void";
        const string propertyTouchId = "csharp method v2 csharp%20type%20ReceiverSample%25401.0.0.0%20ReceiverSample.PropertyReceiver Touch`0()->void";
        const string inlineTouchId = "csharp method v2 csharp%20type%20ReceiverSample%25401.0.0.0%20ReceiverSample.InlineReceiver Touch`0()->void";
        const string patternTouchId = "csharp method v2 csharp%20type%20ReceiverSample%25401.0.0.0%20ReceiverSample.PatternReceiver Touch`0()->void";
        var expectedCalls = new[]
        {
            (Line: 20, TargetId: alphaTouchId),
            (Line: 21, TargetId: betaTouchId),
            (Line: 22, TargetId: propertyTouchId),
            (Line: 23, TargetId: inlineTouchId),
            (Line: 24, TargetId: patternTouchId),
            (Line: 27, TargetId: betaTouchId),
            (Line: 28, TargetId: alphaTouchId)
        };
        foreach (var expected in expectedCalls)
        {
            var call = AssertSemanticCall(result, "src/ReceiverSample/Receivers.cs", expected.Line, "Touch");
            AssertCallIdentity(call, exerciseId, expected.TargetId, "ReceiverSample", "ReceiverSample");
        }

        var gap = Assert.Single(result.Facts, fact =>
            fact.FactType == FactTypes.AnalysisGap
            && fact.RuleId == RuleIds.CSharpSemanticWorkspace
            && fact.Properties.GetValueOrDefault("diagnosticId") == "CS0246"
            && fact.Properties.GetValueOrDefault("diagnosticTokens")?.Split(';').Contains("MissingReceiver") == true);
        Assert.Equal(EvidenceTiers.Tier4Unknown, gap.EvidenceTier);
        AssertSpanAndProvenance(gap, "src/ReceiverSample/Receivers.cs", 38, 38);
        Assert.DoesNotContain(result.Facts, fact =>
            fact.FactType == FactTypes.CallEdge
            && fact.EvidenceTier == EvidenceTiers.Tier1Semantic
            && fact.Evidence.FilePath == "src/ReceiverSample/Receivers.cs"
            && fact.Evidence.StartLine == 40);
        var syntaxFallback = Assert.Single(result.Facts, fact =>
            fact.FactType == FactTypes.CallEdge
            && fact.RuleId == RuleIds.CSharpSyntaxCallGraph
            && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual
            && fact.TargetSymbol == "Touch"
            && fact.Evidence.FilePath == "src/ReceiverSample/Receivers.cs"
            && fact.Evidence.StartLine == 40);
        Assert.Equal(40, syntaxFallback.Evidence.EndLine);
        Assert.Equal("CSharpSyntaxExtractor", syntaxFallback.Evidence.ExtractorId);
        Assert.Equal(ScannerVersions.CSharpSyntaxExtractor, syntaxFallback.Evidence.ExtractorVersion);
    }

    [Fact]
    public void Unrelated_missing_receiver_fallback_persists_without_activating_RX04_contract()
    {
        using var temp = new TempDirectory();
        WriteProject(temp.Path, "OtherSample");
        WriteSource(temp.Path, "OtherSample", "Consumer.cs", """
            namespace OtherSample;

            public sealed class Consumer
            {
                public void Broken(MissingReceiver missing)
                {
                    missing.Touch();
                }
            }
            """);

        var result = Scan(temp.Path);

        var gap = Assert.Single(result.Facts, fact =>
            fact.FactType == FactTypes.AnalysisGap
            && fact.RuleId == RuleIds.CSharpSemanticWorkspace
            && fact.Evidence.FilePath == "src/OtherSample/Consumer.cs"
            && fact.Evidence.StartLine == 5
            && fact.Properties.GetValueOrDefault("diagnosticId") == "CS0246"
            && fact.Properties.GetValueOrDefault("diagnosticTokens")?.Split(';').Contains("MissingReceiver") == true);
        Assert.Equal(EvidenceTiers.Tier4Unknown, gap.EvidenceTier);
        Assert.Single(result.Facts, fact =>
            fact.FactType == FactTypes.CallEdge
            && fact.RuleId == RuleIds.CSharpSyntaxCallGraph
            && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual
            && fact.Evidence.FilePath == "src/OtherSample/Consumer.cs"
            && fact.Evidence.StartLine == 7
            && fact.TargetSymbol == "Touch");
    }

    [Fact]
    public void Declared_relationship_direction_survives_extraction_persistence_and_in_memory_reverse_query()
    {
        using var temp = new TempDirectory();
        WriteProject(temp.Path, "DirectionSample");
        WriteSource(temp.Path, "DirectionSample", "Direction.cs", """
            namespace DirectionSample;

            public interface IWorker
            {
                void Execute();
            }

            public abstract class BaseWorker
            {
                public abstract void Run();
            }

            public sealed class Worker : BaseWorker, IWorker
            {
                public void Execute() { }
                public override void Run() { }
            }

            public sealed class Controller
            {
                private readonly IWorker worker = new Worker();

                public void Handle()
                {
                    worker.Execute();
                }
            }
            """);

        var result = Scan(temp.Path);

        Assert.Equal("Succeeded", result.Manifest.BuildStatus);
        const string interfaceTypeId = "csharp type DirectionSample%401.0.0.0 DirectionSample.IWorker";
        const string workerTypeId = "csharp type DirectionSample%401.0.0.0 DirectionSample.Worker";
        const string interfaceExecuteId = "csharp method v2 csharp%20type%20DirectionSample%25401.0.0.0%20DirectionSample.IWorker Execute`0()->void";
        const string workerExecuteId = "csharp method v2 csharp%20type%20DirectionSample%25401.0.0.0%20DirectionSample.Worker Execute`0()->void";
        const string baseRunId = "csharp method v2 csharp%20type%20DirectionSample%25401.0.0.0%20DirectionSample.BaseWorker Run`0()->void";
        const string workerRunId = "csharp method v2 csharp%20type%20DirectionSample%25401.0.0.0%20DirectionSample.Worker Run`0()->void";
        const string handleId = "csharp method v2 csharp%20type%20DirectionSample%25401.0.0.0%20DirectionSample.Controller Handle`0()->void";

        AssertRelationship(
            result,
            "ImplementsInterface",
            workerTypeId,
            interfaceTypeId,
            "global::DirectionSample.Worker",
            "global::DirectionSample.IWorker",
            13);
        AssertRelationship(
            result,
            "ImplementsInterfaceMember",
            workerExecuteId,
            interfaceExecuteId,
            "global::DirectionSample.Worker.Execute()",
            "global::DirectionSample.IWorker.Execute()",
            15);
        AssertRelationship(
            result,
            "Overrides",
            workerRunId,
            baseRunId,
            "global::DirectionSample.Worker.Run()",
            "global::DirectionSample.BaseWorker.Run()",
            16);
        var call = AssertSemanticCall(result, "src/DirectionSample/Direction.cs", 25, "Execute");
        AssertCallIdentity(call, handleId, interfaceExecuteId, "DirectionSample", "DirectionSample");

        var interfaceImpact = ReverseImpactTraversal.Analyze(
            result.Facts,
            new ReverseImpactOptions(interfaceExecuteId, 1));
        Assert.Equal("Resolved", interfaceImpact.Resolution);
        Assert.Contains(interfaceImpact.Impacts, impact =>
            impact.Symbol.SymbolId == workerExecuteId
            && impact.Path.Single().RelationshipKind == "ImplementsInterfaceMember"
            && impact.Path.Single().TraversalDirection == "TargetToSource");
        Assert.Contains(interfaceImpact.Impacts, impact =>
            impact.Symbol.SymbolId == handleId
            && impact.Path.Single().RelationshipKind == "Calls"
            && impact.Path.Single().TraversalDirection == "TargetToSource");

        var baseImpact = ReverseImpactTraversal.Analyze(
            result.Facts,
            new ReverseImpactOptions(baseRunId, 1, ["inheritance"]));
        var overrideImpact = Assert.Single(baseImpact.Impacts);
        Assert.Equal(workerRunId, overrideImpact.Symbol.SymbolId);
        Assert.Equal("Overrides", overrideImpact.Path.Single().RelationshipKind);

        var wrongDirection = ReverseImpactTraversal.Analyze(
            result.Facts,
            new ReverseImpactOptions(handleId, 1));
        Assert.Empty(wrongDirection.Impacts);
    }

    private static ScanResult Scan(string repoPath)
    {
        var expectedCommitSha = CommitFixture(repoPath);
        var outputPath = Path.Combine(repoPath, ".tracemap");
        var result = ScanEngine.Scan(new ScanOptions(repoPath, outputPath));

        Assert.Matches("^[0-9a-f]{40}$", result.Manifest.CommitSha);
        Assert.Equal(expectedCommitSha, result.Manifest.CommitSha);
        Assert.All(result.Facts, fact => Assert.Equal(expectedCommitSha, fact.CommitSha));

        var jsonlPath = Path.Combine(outputPath, "facts.ndjson");
        var sqlitePath = Path.Combine(outputPath, "index.sqlite");
        JsonlFactWriter.WriteAsync(jsonlPath, result.Facts).GetAwaiter().GetResult();
        SqliteIndexWriter.Write(sqlitePath, result.Manifest, result.Facts);

        var persistedFacts = File.ReadLines(jsonlPath)
            .Select(line => JsonSerializer.Deserialize<CodeFact>(line, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
            .Select(fact => Assert.IsType<CodeFact>(fact))
            .ToArray();
        Assert.Equal(result.Facts.Count, persistedFacts.Length);
        Assert.All(persistedFacts, fact => Assert.Equal(expectedCommitSha, fact.CommitSha));
        AssertSqliteRoundTrip(sqlitePath, result.Manifest, persistedFacts);

        return result with { Facts = persistedFacts };
    }

    private static CodeFact AssertSemanticCall(ScanResult result, string filePath, int line, string contractElement)
    {
        var fact = Assert.Single(result.Facts, fact =>
            IsSemanticCall(fact, contractElement)
            && fact.Evidence.FilePath == filePath
            && fact.Evidence.StartLine == line);
        AssertSpanAndProvenance(fact, filePath, line, line);
        Assert.False(string.IsNullOrWhiteSpace(fact.Properties["sourceSymbolId"]));
        Assert.False(string.IsNullOrWhiteSpace(fact.Properties["targetSymbolId"]));
        return fact;
    }

    private static bool IsSemanticCall(CodeFact fact, string contractElement) =>
        fact.FactType == FactTypes.CallEdge
        && fact.RuleId == RuleIds.CSharpSemanticCallGraph
        && fact.EvidenceTier == EvidenceTiers.Tier1Semantic
        && fact.ContractElement == contractElement;

    private static CodeFact AssertRelationship(
        ScanResult result,
        string relationshipKind,
        string sourceSymbolId,
        string targetSymbolId,
        string sourceSymbol,
        string targetSymbol,
        int line)
    {
        var fact = Assert.Single(result.Facts, fact =>
            fact.FactType == FactTypes.SymbolRelationship
            && fact.RuleId == RuleIds.CSharpSemanticSymbolRelationship
            && fact.EvidenceTier == EvidenceTiers.Tier1Semantic
            && fact.Properties.GetValueOrDefault("relationshipKind") == relationshipKind
            && fact.Properties.GetValueOrDefault("sourceSymbolId") == sourceSymbolId
            && fact.Properties.GetValueOrDefault("targetSymbolId") == targetSymbolId);
        Assert.Equal(sourceSymbol, fact.SourceSymbol);
        Assert.Equal(targetSymbol, fact.TargetSymbol);
        Assert.Equal(sourceSymbol, fact.Properties.GetValueOrDefault("sourceSymbol"));
        Assert.Equal(targetSymbol, fact.Properties.GetValueOrDefault("targetSymbol"));
        AssertSpanAndProvenance(fact, "src/DirectionSample/Direction.cs", line, line);
        return fact;
    }

    private static void AssertCallIdentity(
        CodeFact fact,
        string sourceSymbolId,
        string targetSymbolId,
        string callerAssemblyName,
        string calleeAssemblyName,
        string callerAssemblyVersion = AssemblyVersion,
        string calleeAssemblyVersion = AssemblyVersion)
    {
        Assert.Equal(sourceSymbolId, fact.Properties["sourceSymbolId"]);
        Assert.Equal(targetSymbolId, fact.Properties["targetSymbolId"]);
        Assert.Equal(callerAssemblyName, fact.Properties["callerAssemblyName"]);
        Assert.Equal(callerAssemblyVersion, fact.Properties["callerAssemblyVersion"]);
        Assert.Equal(calleeAssemblyName, fact.Properties["calleeAssemblyName"]);
        Assert.Equal(calleeAssemblyVersion, fact.Properties["calleeAssemblyVersion"]);
    }

    private static CodeFact AssertSemanticFact(
        ScanResult result,
        string factType,
        string filePath,
        int startLine,
        int endLine,
        string targetSymbol)
    {
        var fact = Assert.Single(result.Facts, fact =>
            fact.FactType == factType
            && fact.RuleId == RuleIds.CSharpSemanticDeclarations
            && fact.EvidenceTier == EvidenceTiers.Tier1Semantic
            && fact.TargetSymbol == targetSymbol
            && fact.Evidence.FilePath == filePath);
        AssertSpanAndProvenance(fact, filePath, startLine, endLine);
        return fact;
    }

    private static void AssertSpanAndProvenance(CodeFact fact, string filePath, int startLine, int endLine)
    {
        Assert.Equal(filePath, fact.Evidence.FilePath);
        Assert.Equal(startLine, fact.Evidence.StartLine);
        Assert.Equal(endLine, fact.Evidence.EndLine);
        Assert.Equal(SemanticExtractor, fact.Evidence.ExtractorId);
        Assert.Equal(ScannerVersions.CSharpSemanticExtractor, fact.Evidence.ExtractorVersion);
    }

    private static void AssertSqliteRoundTrip(string sqlitePath, ScanManifest manifest, IReadOnlyList<CodeFact> facts)
    {
        using var connection = new SqliteConnection($"Data Source={sqlitePath}");
        connection.Open();
        Assert.Equal(manifest.CommitSha, ExecuteScalar(connection, "select commit_sha from scan_manifest;"));
        Assert.Equal(facts.Count, long.Parse(ExecuteScalar(connection, "select count(*) from facts;")));

        foreach (var fact in facts.Where(fact =>
            IsSemanticCall(fact, fact.ContractElement ?? string.Empty)
            || (fact.FactType == FactTypes.SymbolRelationship
                && fact.RuleId == RuleIds.CSharpSemanticSymbolRelationship
                && fact.EvidenceTier == EvidenceTiers.Tier1Semantic)
            || (fact.FactType == FactTypes.CallEdge
                && fact.RuleId == RuleIds.CSharpSyntaxCallGraph
                && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual)
            || (fact.FactType == FactTypes.AnalysisGap && fact.RuleId == RuleIds.CSharpSemanticWorkspace)))
        {
            using var factCommand = connection.CreateCommand();
            factCommand.CommandText = """
                select fact_id, commit_sha, fact_type, rule_id, evidence_tier,
                       source_symbol, target_symbol, contract_element,
                       file_path, start_line, end_line, extractor_id, extractor_version, properties_json
                from facts
                where fact_id = $fact_id;
                """;
            factCommand.Parameters.AddWithValue("$fact_id", fact.FactId);
            using var reader = factCommand.ExecuteReader();
            Assert.True(reader.Read());
            Assert.Equal(fact.FactId, reader.GetString(0));
            Assert.Equal(fact.CommitSha, reader.GetString(1));
            Assert.Equal(fact.FactType, reader.GetString(2));
            Assert.Equal(fact.RuleId, reader.GetString(3));
            Assert.Equal(fact.EvidenceTier, reader.GetString(4));
            Assert.Equal(fact.SourceSymbol, ReadNullableString(reader, 5));
            Assert.Equal(fact.TargetSymbol, ReadNullableString(reader, 6));
            Assert.Equal(fact.ContractElement, ReadNullableString(reader, 7));
            Assert.Equal(fact.Evidence.FilePath, reader.GetString(8));
            Assert.Equal(fact.Evidence.StartLine, reader.GetInt32(9));
            Assert.Equal(fact.Evidence.EndLine, reader.GetInt32(10));
            Assert.Equal(fact.Evidence.ExtractorId, reader.GetString(11));
            Assert.Equal(fact.Evidence.ExtractorVersion, reader.GetString(12));
            var properties = JsonSerializer.Deserialize<Dictionary<string, string>>(
                reader.GetString(13),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.NotNull(properties);
            Assert.Equal(
                fact.Properties.OrderBy(item => item.Key, StringComparer.Ordinal),
                properties.OrderBy(item => item.Key, StringComparer.Ordinal));
            Assert.False(reader.Read());
            reader.Close();

            if (fact.FactType == FactTypes.SymbolRelationship)
            {
                Assert.True(
                    fact.Properties.TryGetValue("sourceSymbolId", out var sourceSymbolId)
                    && !string.IsNullOrWhiteSpace(sourceSymbolId),
                    $"Relationship `{fact.FactId}` must declare a sourceSymbolId.");
                Assert.True(
                    fact.Properties.TryGetValue("targetSymbolId", out var targetSymbolId)
                    && !string.IsNullOrWhiteSpace(targetSymbolId),
                    $"Relationship `{fact.FactId}` must declare a targetSymbolId.");
                Assert.Equal(sourceSymbolId, ReadFactSymbol(connection, fact.FactId, "source"));
                Assert.Equal(targetSymbolId, ReadFactSymbol(connection, fact.FactId, "target"));
                AssertSymbolRelationshipSqliteRoundTrip(connection, fact);
                continue;
            }

            if (fact.FactType != FactTypes.CallEdge)
            {
                continue;
            }

            if (fact.RuleId == RuleIds.CSharpSemanticCallGraph)
            {
                Assert.Equal(fact.Properties["sourceSymbolId"], ReadFactSymbol(connection, fact.FactId, "source"));
                Assert.Equal(fact.Properties["targetSymbolId"], ReadFactSymbol(connection, fact.FactId, "target"));
            }

            using var callCommand = connection.CreateCommand();
            callCommand.CommandText = """
                select fact_id, commit_sha, rule_id, evidence_tier, caller_symbol,
                       caller_assembly_name, caller_assembly_version, callee_symbol,
                       callee_assembly_name, callee_assembly_version, callee_containing_type,
                       call_kind, file_path, start_line, end_line
                from call_edges
                where fact_id = $fact_id;
                """;
            callCommand.Parameters.AddWithValue("$fact_id", fact.FactId);
            using var callReader = callCommand.ExecuteReader();
            Assert.True(callReader.Read());
            Assert.Equal(fact.FactId, callReader.GetString(0));
            Assert.Equal(fact.CommitSha, callReader.GetString(1));
            Assert.Equal(fact.RuleId, callReader.GetString(2));
            Assert.Equal(fact.EvidenceTier, callReader.GetString(3));
            Assert.Equal(fact.SourceSymbol, ReadNullableString(callReader, 4));
            Assert.Equal(fact.Properties.GetValueOrDefault("callerAssemblyName"), ReadNullableString(callReader, 5));
            Assert.Equal(fact.Properties.GetValueOrDefault("callerAssemblyVersion"), ReadNullableString(callReader, 6));
            Assert.Equal(fact.TargetSymbol, callReader.GetString(7));
            Assert.Equal(fact.Properties.GetValueOrDefault("calleeAssemblyName"), ReadNullableString(callReader, 8));
            Assert.Equal(fact.Properties.GetValueOrDefault("calleeAssemblyVersion"), ReadNullableString(callReader, 9));
            Assert.Equal(fact.Properties.GetValueOrDefault("calleeContainingType"), ReadNullableString(callReader, 10));
            Assert.Equal(fact.Properties.GetValueOrDefault("callKind"), ReadNullableString(callReader, 11));
            Assert.Equal(fact.Evidence.FilePath, callReader.GetString(12));
            Assert.Equal(fact.Evidence.StartLine, callReader.GetInt32(13));
            Assert.Equal(fact.Evidence.EndLine, callReader.GetInt32(14));
            Assert.False(callReader.Read());
        }

        var receiverGap = facts.SingleOrDefault(fact =>
            fact.FactType == FactTypes.AnalysisGap
            && fact.RuleId == RuleIds.CSharpSemanticWorkspace
            && fact.EvidenceTier == EvidenceTiers.Tier4Unknown
            && fact.Evidence.FilePath == ReceiverFixtureFilePath
            && fact.Evidence.StartLine == ReceiverFixtureGapLine
            && fact.Properties.GetValueOrDefault("diagnosticId") == "CS0246"
            && fact.Properties.GetValueOrDefault("diagnosticTokens")?.Split(';').Contains("MissingReceiver") == true);
        if (receiverGap is not null)
        {
            var syntaxCall = Assert.Single(facts, fact =>
                fact.FactType == FactTypes.CallEdge
                && fact.RuleId == RuleIds.CSharpSyntaxCallGraph
                && fact.EvidenceTier == EvidenceTiers.Tier3SyntaxOrTextual
                && fact.Evidence.FilePath == receiverGap.Evidence.FilePath
                && fact.Evidence.StartLine == receiverGap.Evidence.StartLine + 2
                && fact.TargetSymbol == "Touch");
            AssertUnresolvedReceiverSqliteRoundTrip(connection, receiverGap, syntaxCall);
        }
    }

    private static void AssertSymbolRelationshipSqliteRoundTrip(SqliteConnection connection, CodeFact fact)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            select r.source_symbol_id, r.target_symbol_id, r.relationship_kind, r.rule_id,
                   r.evidence_tier, r.file_path, r.start_line, r.end_line,
                   f.source_symbol, f.target_symbol
            from symbol_relationships r
            join facts f on f.fact_id = r.relationship_id
            where r.relationship_id = $relationship_id;
            """;
        command.Parameters.AddWithValue("$relationship_id", fact.FactId);
        using var reader = command.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(fact.Properties["sourceSymbolId"], reader.GetString(0));
        Assert.Equal(fact.Properties["targetSymbolId"], reader.GetString(1));
        Assert.Equal(fact.Properties["relationshipKind"], reader.GetString(2));
        Assert.Equal(fact.RuleId, reader.GetString(3));
        Assert.Equal(fact.EvidenceTier, reader.GetString(4));
        Assert.Equal(fact.Evidence.FilePath, reader.GetString(5));
        Assert.Equal(fact.Evidence.StartLine, reader.GetInt32(6));
        Assert.Equal(fact.Evidence.EndLine, reader.GetInt32(7));
        Assert.Equal(fact.SourceSymbol, reader.GetString(8));
        Assert.Equal(fact.TargetSymbol, reader.GetString(9));
        Assert.False(reader.Read());
    }

    private static void AssertUnresolvedReceiverSqliteRoundTrip(
        SqliteConnection connection,
        CodeFact expectedGap,
        CodeFact expectedSyntaxCall)
    {
        var filePath = expectedGap.Evidence.FilePath;
        var gapLine = expectedGap.Evidence.StartLine;
        var callLine = expectedSyntaxCall.Evidence.StartLine;

        using (var absentSemanticFact = connection.CreateCommand())
        {
            absentSemanticFact.CommandText = """
                select count(*)
                from facts
                where fact_type = $fact_type
                  and rule_id = $rule_id
                  and evidence_tier = $evidence_tier
                  and file_path = $file_path
                  and start_line = $line;
                """;
            absentSemanticFact.Parameters.AddWithValue("$fact_type", FactTypes.CallEdge);
            absentSemanticFact.Parameters.AddWithValue("$rule_id", RuleIds.CSharpSemanticCallGraph);
            absentSemanticFact.Parameters.AddWithValue("$evidence_tier", EvidenceTiers.Tier1Semantic);
            absentSemanticFact.Parameters.AddWithValue("$file_path", filePath);
            absentSemanticFact.Parameters.AddWithValue("$line", callLine);
            Assert.Equal(0L, Assert.IsType<long>(absentSemanticFact.ExecuteScalar()));
        }

        using (var absentSemanticCall = connection.CreateCommand())
        {
            absentSemanticCall.CommandText = """
                select count(*)
                from call_edges
                where rule_id = $rule_id
                  and evidence_tier = $evidence_tier
                  and file_path = $file_path
                  and start_line = $line;
                """;
            absentSemanticCall.Parameters.AddWithValue("$rule_id", RuleIds.CSharpSemanticCallGraph);
            absentSemanticCall.Parameters.AddWithValue("$evidence_tier", EvidenceTiers.Tier1Semantic);
            absentSemanticCall.Parameters.AddWithValue("$file_path", filePath);
            absentSemanticCall.Parameters.AddWithValue("$line", callLine);
            Assert.Equal(0L, Assert.IsType<long>(absentSemanticCall.ExecuteScalar()));
        }

        using (var gapCommand = connection.CreateCommand())
        {
            gapCommand.CommandText = """
                select fact_id, commit_sha, end_line, extractor_id, extractor_version, properties_json
                from facts
                where fact_type = $fact_type
                  and rule_id = $rule_id
                  and evidence_tier = $evidence_tier
                  and file_path = $file_path
                  and start_line = $line;
                """;
            gapCommand.Parameters.AddWithValue("$fact_type", FactTypes.AnalysisGap);
            gapCommand.Parameters.AddWithValue("$rule_id", RuleIds.CSharpSemanticWorkspace);
            gapCommand.Parameters.AddWithValue("$evidence_tier", EvidenceTiers.Tier4Unknown);
            gapCommand.Parameters.AddWithValue("$file_path", filePath);
            gapCommand.Parameters.AddWithValue("$line", gapLine);
            using var gapReader = gapCommand.ExecuteReader();
            Assert.True(gapReader.Read());
            Assert.Equal(expectedGap.FactId, gapReader.GetString(0));
            Assert.Equal(expectedGap.CommitSha, gapReader.GetString(1));
            Assert.Equal(expectedGap.Evidence.EndLine, gapReader.GetInt32(2));
            Assert.Equal(SemanticExtractor, gapReader.GetString(3));
            Assert.Equal(ScannerVersions.CSharpSemanticExtractor, gapReader.GetString(4));
            var gapProperties = JsonSerializer.Deserialize<Dictionary<string, string>>(
                gapReader.GetString(5),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            Assert.NotNull(gapProperties);
            Assert.Equal("CS0246", gapProperties["diagnosticId"]);
            Assert.Contains("MissingReceiver", gapProperties["diagnosticTokens"].Split(';'));
            Assert.False(gapReader.Read());
        }

    }

    private static string? ReadNullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static string ReadFactSymbol(SqliteConnection connection, string factId, string role)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "select symbol_id from fact_symbols where fact_id = $fact_id and role = $role;";
        command.Parameters.AddWithValue("$fact_id", factId);
        command.Parameters.AddWithValue("$role", role);
        return Assert.IsType<string>(command.ExecuteScalar());
    }

    private static string ExecuteScalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string CommitFixture(string repoPath)
    {
        RunGit(repoPath, "init", "-b", "fixture");
        RunGit(repoPath, "config", "user.email", "tests@example.invalid");
        RunGit(repoPath, "config", "user.name", "TraceMap Tests");
        RunGit(repoPath, "config", "commit.gpgsign", "false");
        RunGit(repoPath, "add", ".");
        RunGit(repoPath, "commit", "-m", "fixture");
        return RunGit(repoPath, "rev-parse", "HEAD").Trim();
    }

    private static string RunGit(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        startInfo.Environment["GIT_AUTHOR_DATE"] = "2000-01-01T00:00:00Z";
        startInfo.Environment["GIT_COMMITTER_DATE"] = "2000-01-01T00:00:00Z";
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo);
        Assert.NotNull(process);
        var standardOutput = process.StandardOutput.ReadToEnd();
        var standardError = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)} failed: {standardError}");
        return standardOutput;
    }

    private static void WriteProject(string repoPath, string projectName)
    {
        var directory = Path.Combine(repoPath, "src", projectName);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, projectName + ".csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
    }

    private static void WriteSource(string repoPath, string projectName, string fileName, string source)
    {
        File.WriteAllText(Path.Combine(repoPath, "src", projectName, fileName), source);
    }
}
