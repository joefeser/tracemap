using TraceMap.Combine;
using TraceMap.Core;
using TraceMap.Reporting;
using TraceMap.Storage;

namespace TraceMap.Tests;

public sealed class OpenGenericStaticDispatchTests
{
    private const string FixtureSource = """
        namespace Demo;

        public interface IHandler<T>
        {
            void Handle(T value);
        }

        public sealed class GenericHandler<T> : IHandler<T>
        {
            public void Handle(T value) { }
        }

        public sealed class IntHandler : IHandler<int>
        {
            public void Handle(int value) { }
        }

        public sealed class StringHandler : IHandler<string>
        {
            public void Handle(string value) { }
        }

        public interface IPair<TLeft, TRight>
        {
            void Combine(TLeft left, TRight right);
        }

        public sealed class StringRightPairHandler<T> : IPair<T, string>
        {
            public void Combine(T left, string right) { }
        }

        public sealed class DiagonalPairHandler<T> : IPair<T, T>
        {
            public void Combine(T left, T right) { }
        }

        public interface IProcessor
        {
            void Process<U>(U item);
        }

        public sealed class DefaultProcessor : IProcessor
        {
            public void Process<U>(U item) { }
        }

        public abstract class BaseWorker<T>
        {
            public virtual void Run(T value) { }
        }

        public sealed class GenericWorker<T> : BaseWorker<T>
        {
            public override void Run(T value) { }
        }

        public sealed class StringWorker : BaseWorker<string>
        {
            public override void Run(string value) { }
        }

        public sealed class Caller
        {
            public void InvokeAll(
                IHandler<int> intHandler,
                IPair<int, string> intStringPair,
                IPair<int, int> intIntPair,
                IProcessor processor,
                BaseWorker<int> intWorker)
            {
                intHandler.Handle(42);
                intStringPair.Combine(1, "ok");
                intIntPair.Combine(1, 2);
                processor.Process<string>("hello");
                intWorker.Run(7);
            }
        }
        """;

    [Fact]
    public async Task End_to_end_combined_graph_matches_open_generic_and_partial_implementations_fail_closed()
    {
        using var temp = new TempDirectory();
        var repo = Directory.CreateDirectory(Path.Combine(temp.Path, "repo")).FullName;
        File.WriteAllText(
            Path.Combine(repo, "Sample.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(repo, "Sample.cs"), FixtureSource);
        InitGitRepo(repo);

        var scan = ScanEngine.Scan(new ScanOptions(repo, Path.Combine(temp.Path, "scan"), Restore: true));
        var indexPath = Path.Combine(temp.Path, "single.sqlite");
        var combinedPath = Path.Combine(temp.Path, "combined.sqlite");
        SqliteIndexWriter.Write(indexPath, scan.Manifest, scan.Facts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([indexPath], combinedPath, ["app"]));

        var inventory = await CombinedDependencyPathReporter.BuildGraphInventoryAsync(combinedPath);
        var nodesById = inventory.Nodes.ToDictionary(n => n.NodeId, StringComparer.Ordinal);
        var dispatchEdges = inventory.Edges
            .Where(e => e.RuleId == StaticDispatchCandidateBuilder.CandidateRuleId)
            .ToArray();

        // 1. IHandler<int>.Handle(int) matches BOTH IntHandler (SymbolBackedCandidate, Tier1Semantic)
        //    and GenericHandler<T> (WeakerCandidate, Tier2Structural, constraint limitation),
        //    and MUST NOT match StringHandler.
        var intHandlerNode = inventory.Nodes.Single(n => n.DisplayName.Contains("IHandler<int>.Handle(", StringComparison.Ordinal));
        var intHandlerCandidates = dispatchEdges.Where(e => e.FromNodeId == intHandlerNode.NodeId).ToArray();

        var exactInt = Assert.Single(intHandlerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("IntHandler.Handle(", StringComparison.Ordinal));
        Assert.Equal(StaticDispatchCandidateStates.SymbolBackedCandidate, exactInt.CandidateState);
        Assert.Equal(EvidenceTiers.Tier1Semantic, exactInt.EvidenceTier);

        var openGeneric = Assert.Single(intHandlerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("GenericHandler<T>.Handle(", StringComparison.Ordinal));
        Assert.Equal(StaticDispatchCandidateStates.WeakerCandidate, openGeneric.CandidateState);
        Assert.Equal(EvidenceTiers.Tier2Structural, openGeneric.EvidenceTier);
        Assert.NotNull(openGeneric.Limitations);
        Assert.Contains(openGeneric.Limitations!, l => l.Contains("generic type constraints", StringComparison.OrdinalIgnoreCase));

        Assert.DoesNotContain(intHandlerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("StringHandler", StringComparison.Ordinal));
        Assert.DoesNotContain(inventory.Gaps, g => g.NodeId == intHandlerNode.NodeId && g.GapKind == "MemberCandidateUnavailable");

        // 2. Partial generic closure & diagonal unification:
        //    IPair<int, string>.Combine matches StringRightPairHandler<T> ONLY (NOT DiagonalPairHandler<T>).
        var intStrPairNode = inventory.Nodes.Single(n => n.DisplayName.Contains("IPair<int, string>.Combine(", StringComparison.Ordinal));
        var intStrCandidates = dispatchEdges.Where(e => e.FromNodeId == intStrPairNode.NodeId).ToArray();
        Assert.Single(intStrCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("StringRightPairHandler<T>.Combine(", StringComparison.Ordinal));
        Assert.DoesNotContain(intStrCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("DiagonalPairHandler", StringComparison.Ordinal));

        //    IPair<int, int>.Combine matches DiagonalPairHandler<T> ONLY (NOT StringRightPairHandler<T>).
        var intIntPairNode = inventory.Nodes.Single(n => n.DisplayName.Contains("IPair<int, int>.Combine(", StringComparison.Ordinal));
        var intIntCandidates = dispatchEdges.Where(e => e.FromNodeId == intIntPairNode.NodeId).ToArray();
        Assert.Single(intIntCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("DiagonalPairHandler<T>.Combine(", StringComparison.Ordinal));
        Assert.DoesNotContain(intIntCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("StringRightPairHandler", StringComparison.Ordinal));

        // 3. Generic method on non-generic interface: IProcessor.Process<string> matches DefaultProcessor.Process<U>
        var procNode = inventory.Nodes.Single(n => n.DisplayName.Contains("IProcessor.Process<string>(", StringComparison.Ordinal));
        var procCandidates = dispatchEdges.Where(e => e.FromNodeId == procNode.NodeId).ToArray();
        var procCandidate = Assert.Single(procCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("DefaultProcessor.Process<U>(", StringComparison.Ordinal));
        Assert.Equal(StaticDispatchCandidateStates.SymbolBackedCandidate, procCandidate.CandidateState);
        Assert.DoesNotContain(inventory.Gaps, g => g.NodeId == procNode.NodeId && g.GapKind == "MemberCandidateUnavailable");

        // 4. Open generic base class override: BaseWorker<int>.Run matches GenericWorker<T>.Run ONLY (NOT StringWorker.Run)
        var workerNode = inventory.Nodes.Single(n => n.DisplayName.Contains("BaseWorker<int>.Run(", StringComparison.Ordinal));
        var workerCandidates = dispatchEdges.Where(e => e.FromNodeId == workerNode.NodeId).ToArray();
        var openWorker = Assert.Single(workerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("GenericWorker<T>.Run(", StringComparison.Ordinal));
        Assert.Equal(StaticDispatchCandidateStates.WeakerCandidate, openWorker.CandidateState);
        Assert.Equal(EvidenceTiers.Tier2Structural, openWorker.EvidenceTier);
        Assert.DoesNotContain(workerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("StringWorker", StringComparison.Ordinal));
    }

    [Fact]
    public void Closed_string_registration_does_not_annotate_int_candidate_and_open_generic_registration_emits_review_gap()
    {
        var openInterfaceTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.IHandler<T>")}";
        var openImplTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.GenericHandler<T>")}";
        var intInterfaceTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.IHandler`1<System.Runtime@10.0.0.0:int>")}";
        var openImplInterfaceTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.IHandler`1<typeParameter:0:T>")}";
        var paramSig = Uri.EscapeDataString("None:typeParameter:0:T");
        var openDeclMethodId = $"csharp method v3 {Uri.EscapeDataString(openInterfaceTypeId)} Handle`0({paramSig})->void";
        var intCallMethodId = $"csharp method v3 {Uri.EscapeDataString(intInterfaceTypeId)} Handle`0({paramSig})->void";
        var openImplTargetMethodId = $"csharp method v3 {Uri.EscapeDataString(openImplInterfaceTypeId)} Handle`0({paramSig})->void";
        var implMethodId = $"csharp method v3 {Uri.EscapeDataString(openImplTypeId)} Handle`0({paramSig})->void";

        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["node:iface-open"] = new("node:iface-open", "Method", "global::Demo.IHandler<T>.Handle(T value)", "src:1", "app", "abc1234", "Sample.cs", 3, 3),
            ["node:iface-int"] = new("node:iface-int", "Method", "global::Demo.IHandler<int>.Handle(int value)", "src:1", "app", "abc1234", "Sample.cs", 20, 20),
            ["node:impl-open"] = new("node:impl-open", "Method", "global::Demo.GenericHandler<T>.Handle(T value)", "src:1", "app", "abc1234", "Sample.cs", 8, 8)
        };

        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "edge:impl",
                "implements",
                "ImplementsInterfaceMember",
                "node:impl-open",
                "node:iface-open",
                EvidenceTiers.Tier1Semantic,
                ["fact:impl"],
                ["edge:impl"],
                "Sample.cs",
                8,
                8,
                openImplTypeId,
                openInterfaceTypeId,
                implMethodId,
                openImplTargetMethodId,
                "csharp-semantic/0.25.0",
                SourceDeclarationSymbolId: null,
                TargetDeclarationSymbolId: openDeclMethodId)
        };

        var calls = new[]
        {
            new StaticDispatchCallTarget(
                "fact:call-int",
                "src:1",
                "app",
                "node:iface-int",
                "global::Demo.IHandler<int>.Handle(int value)",
                intCallMethodId,
                openInterfaceTypeId,
                EvidenceTiers.Tier1Semantic,
                "Sample.cs",
                20,
                20,
                "abc1234",
                "csharp-semantic/0.25.0",
                TargetDeclarationSymbolId: openDeclMethodId)
        };

        var registrations = new[]
        {
            new StaticDispatchRegistrationFact(
                "fact:reg-string",
                "src:1",
                "app",
                "global::Demo.IHandler<string>",
                "global::Demo.GenericHandler<string>",
                openInterfaceTypeId,
                openImplTypeId,
                "Scoped",
                StaticDispatchRegistrationShapes.ClosedTypePair,
                EvidenceTiers.Tier1Semantic,
                RuleIds.CSharpSemanticRuntimeEvidence,
                "Startup.cs",
                10,
                10,
                "abc1234",
                "csharp-semantic/0.25.0"),
            new StaticDispatchRegistrationFact(
                "fact:reg-open",
                "src:1",
                "app",
                "global::Demo.IHandler<>",
                "global::Demo.GenericHandler<>",
                openInterfaceTypeId,
                openImplTypeId,
                "Scoped",
                StaticDispatchRegistrationShapes.OpenGeneric,
                EvidenceTiers.Tier1Semantic,
                RuleIds.CSharpSemanticRuntimeEvidence,
                "Startup.cs",
                11,
                11,
                "abc1234",
                "csharp-semantic/0.25.0")
        };

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: registrations, callTargets: calls);

        var intCandidate = Assert.Single(result.Edges, e => e.AbstractionSymbolId == "node:iface-int" && e.CandidateSymbolId == "node:impl-open");
        Assert.Equal(StaticDispatchRegistrationContexts.None, intCandidate.RegistrationContext);
        Assert.DoesNotContain("fact:reg-string", intCandidate.SupportingRegistrationFactIds);

        Assert.Contains(result.Gaps, g =>
            g.GapKind == "GenericCandidateNeedsReview"
            && g.Reason == "open-generic-registration"
            && g.SupportingFactIds.Contains("fact:reg-open"));
    }

    private static void InitGitRepo(string repoPath)
    {
        RunGit(repoPath, "init -q");
        RunGit(repoPath, "config user.name Test");
        RunGit(repoPath, "config user.email test@example.com");
        RunGit(repoPath, "add .");
        RunGit(repoPath, "commit -q -m init");
    }

    private static void RunGit(string workingDirectory, string arguments)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        })!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
