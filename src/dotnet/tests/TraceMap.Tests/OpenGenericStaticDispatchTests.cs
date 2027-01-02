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

        public sealed class ArrayHandler<T> : IHandler<T[]>
        {
            public void Handle(T[] value) { }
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

        public sealed class ArrayPairHandler<T> : IPair<T[], T>
        {
            public void Combine(T[] left, T right) { }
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

        public class GenericWorker<T> : BaseWorker<T>
        {
            public override void Run(T value) { }
        }

        public sealed class ConcreteIntWorker : GenericWorker<int>
        {
            public override void Run(int value) { }
        }

        public sealed class ConcreteStringWorker : GenericWorker<string>
        {
            public override void Run(string value) { }
        }

        public sealed class StringWorker : BaseWorker<string>
        {
            public override void Run(string value) { }
        }

        public sealed class Caller
        {
            public void InvokeAll(
                IHandler<int> intHandler,
                IHandler<int[]> intArrayHandler,
                IPair<int, string> intStringPair,
                IPair<int, int> intIntPair,
                IPair<int[], int> intArrayIntPair,
                IPair<int[], string> intArrayStringPair,
                IProcessor processor,
                BaseWorker<int> intWorker)
            {
                intHandler.Handle(42);
                intArrayHandler.Handle([1, 2]);
                intStringPair.Combine(1, "ok");
                intIntPair.Combine(1, 2);
                intArrayIntPair.Combine([1], 2);
                intArrayStringPair.Combine([1], "no");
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
        Assert.DoesNotContain(intHandlerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("ArrayHandler", StringComparison.Ordinal));
        Assert.DoesNotContain(inventory.Gaps, g => g.NodeId == intHandlerNode.NodeId && g.GapKind == "MemberCandidateUnavailable");

        // 1b. ArrayHandler<T> : IHandler<T[]> matches IHandler<int[]> ONLY (NOT IHandler<int>),
        //     and ArrayPairHandler<T> : IPair<T[], T> matches IPair<int[], int> ONLY (NOT IPair<int[], string>).
        var intArrayHandlerNode = inventory.Nodes.Single(n => n.DisplayName.Contains("IHandler<int[]>.Handle(", StringComparison.Ordinal));
        var intArrayCandidates = dispatchEdges.Where(e => e.FromNodeId == intArrayHandlerNode.NodeId).ToArray();
        Assert.Single(intArrayCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("ArrayHandler<T>.Handle(", StringComparison.Ordinal));

        var arrIntPairNode = inventory.Nodes.Single(n => n.DisplayName.Contains("IPair<int[], int>.Combine(", StringComparison.Ordinal));
        var arrIntPairCandidates = dispatchEdges.Where(e => e.FromNodeId == arrIntPairNode.NodeId).ToArray();
        Assert.Single(arrIntPairCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("ArrayPairHandler<T>.Combine(", StringComparison.Ordinal));

        var arrStrPairNode = inventory.Nodes.Single(n => n.DisplayName.Contains("IPair<int[], string>.Combine(", StringComparison.Ordinal));
        var arrStrPairCandidates = dispatchEdges.Where(e => e.FromNodeId == arrStrPairNode.NodeId).ToArray();
        Assert.DoesNotContain(arrStrPairCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("ArrayPairHandler", StringComparison.Ordinal));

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

        // 4. Open generic base class override + downstream concrete override expansion:
        //    BaseWorker<int>.Run matches GenericWorker<T>.Run AND ConcreteIntWorker.Run,
        //    and MUST NOT match StringWorker.Run or ConcreteStringWorker.Run.
        var workerNode = inventory.Nodes.Single(n => n.DisplayName.Contains("BaseWorker<int>.Run(", StringComparison.Ordinal));
        var workerCandidates = dispatchEdges.Where(e => e.FromNodeId == workerNode.NodeId).ToArray();
        var openWorker = Assert.Single(workerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("GenericWorker<T>.Run(", StringComparison.Ordinal));
        Assert.Equal(StaticDispatchCandidateStates.WeakerCandidate, openWorker.CandidateState);
        Assert.Equal(EvidenceTiers.Tier2Structural, openWorker.EvidenceTier);
        var concreteIntWorker = Assert.Single(workerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("ConcreteIntWorker.Run(", StringComparison.Ordinal));
        Assert.Equal(StaticDispatchCandidateStates.WeakerCandidate, concreteIntWorker.CandidateState);
        Assert.Equal(EvidenceTiers.Tier2Structural, concreteIntWorker.EvidenceTier);
        Assert.DoesNotContain(workerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("StringWorker", StringComparison.Ordinal));
        Assert.DoesNotContain(workerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("ConcreteStringWorker", StringComparison.Ordinal));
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

    [Fact]
    public void Mismatched_closed_implementation_registration_is_rejected_while_matching_closed_registration_binds()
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
                "edge:impl", "implements", "ImplementsInterfaceMember", "node:impl-open", "node:iface-open",
                EvidenceTiers.Tier1Semantic, ["fact:impl"], ["edge:impl"], "Sample.cs", 8, 8,
                openImplTypeId, openInterfaceTypeId, implMethodId, openImplTargetMethodId, "csharp-semantic/0.25.0",
                SourceDeclarationSymbolId: null, TargetDeclarationSymbolId: openDeclMethodId)
        };

        var calls = new[]
        {
            new StaticDispatchCallTarget(
                "fact:call-int", "src:1", "app", "node:iface-int", "global::Demo.IHandler<int>.Handle(int value)",
                intCallMethodId, openInterfaceTypeId, EvidenceTiers.Tier1Semantic, "Sample.cs", 20, 20, "abc1234", "csharp-semantic/0.25.0",
                TargetDeclarationSymbolId: openDeclMethodId)
        };

        // Invalid cross-type registration: IHandler<int> -> GenericHandler<string> MUST NOT annotate candidate
        var mismatchedReg = new StaticDispatchRegistrationFact(
            "fact:reg-mismatch", "src:1", "app", "global::Demo.IHandler<int>", "global::Demo.GenericHandler<string>",
            openInterfaceTypeId, openImplTypeId, "Scoped", StaticDispatchRegistrationShapes.ClosedTypePair,
            EvidenceTiers.Tier1Semantic, RuleIds.CSharpSemanticRuntimeEvidence, "Startup.cs", 10, 10, "abc1234", "csharp-semantic/0.25.0");
        var mismatchedResult = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: [mismatchedReg], callTargets: calls);
        var mismatchedCandidate = Assert.Single(mismatchedResult.Edges, e => e.AbstractionSymbolId == "node:iface-int" && e.CandidateSymbolId == "node:impl-open");
        Assert.Equal(StaticDispatchRegistrationContexts.None, mismatchedCandidate.RegistrationContext);
        Assert.DoesNotContain("fact:reg-mismatch", mismatchedCandidate.SupportingRegistrationFactIds);
        Assert.Contains(mismatchedResult.Gaps, g => g.GapKind == "RegistrationCompatibilityUnproven" && g.SupportingFactIds.Contains("fact:reg-mismatch"));

        // Matching registration: IHandler<int> -> GenericHandler<int> DOES annotate candidate
        var matchingReg = mismatchedReg with { FactId = "fact:reg-match", ImplementationType = "global::Demo.GenericHandler<int>" };
        var matchingResult = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: [matchingReg], callTargets: calls);
        var matchingCandidate = Assert.Single(matchingResult.Edges, e => e.AbstractionSymbolId == "node:iface-int" && e.CandidateSymbolId == "node:impl-open");
        Assert.Equal(StaticDispatchRegistrationContexts.Candidate, matchingCandidate.RegistrationContext);
        Assert.Contains("fact:reg-match", matchingCandidate.SupportingRegistrationFactIds);
    }

    [Fact]
    public void Non_generic_service_registered_with_closed_open_generic_implementation_retains_candidate_context()
    {
        var workerInterfaceTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.IWorker")}";
        var openWorkerImplTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.GenericWorker<T>")}";
        var workerMethodId = $"csharp method v3 {Uri.EscapeDataString(workerInterfaceTypeId)} Run`0()->void";
        var implMethodId = $"csharp method v3 {Uri.EscapeDataString(openWorkerImplTypeId)} Run`0()->void";

        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["node:iface-worker"] = new("node:iface-worker", "Method", "global::Demo.IWorker.Run()", "src:1", "app", "abc1234", "Sample.cs", 3, 3),
            ["node:impl-worker"] = new("node:impl-worker", "Method", "global::Demo.GenericWorker<T>.Run()", "src:1", "app", "abc1234", "Sample.cs", 8, 8)
        };

        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "edge:impl-worker", "implements", "ImplementsInterfaceMember", "node:impl-worker", "node:iface-worker",
                EvidenceTiers.Tier1Semantic, ["fact:impl-worker"], ["edge:impl-worker"], "Sample.cs", 8, 8,
                openWorkerImplTypeId, workerInterfaceTypeId, implMethodId, workerMethodId, "csharp-semantic/0.25.0")
        };

        var registration = new StaticDispatchRegistrationFact(
            "fact:reg-worker-int", "src:1", "app", "global::Demo.IWorker", "global::Demo.GenericWorker<int>",
            workerInterfaceTypeId, openWorkerImplTypeId, "Scoped", StaticDispatchRegistrationShapes.ClosedTypePair,
            EvidenceTiers.Tier1Semantic, RuleIds.CSharpSemanticRuntimeEvidence, "Startup.cs", 12, 12, "abc1234", "csharp-semantic/0.25.0");

        var result = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: [registration]);

        var candidate = Assert.Single(result.Edges, e => e.AbstractionSymbolId == "node:iface-worker" && e.CandidateSymbolId == "node:impl-worker");
        Assert.Equal(StaticDispatchRegistrationContexts.Candidate, candidate.RegistrationContext);
        Assert.Contains("fact:reg-worker-int", candidate.SupportingRegistrationFactIds);
        Assert.DoesNotContain(result.Gaps, g => g.GapKind == "RegistrationCompatibilityUnproven");
    }

    [Fact]
    public void Reverse_impact_open_declaration_seed_preserves_id_connected_hops_while_constructed_seed_preserves_raw_endpoint()
    {
        const string source = """
            namespace Demo;
            public sealed class Box<T> { public void Touch() { } }
            public sealed class Mid { public void CallInt(Box<int> b) => b.Touch(); }
            public sealed class Entry { public void Start(Mid m, Box<int> b) => m.CallInt(b); }
            """;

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
        File.WriteAllText(Path.Combine(repo, "Sample.cs"), source);
        InitGitRepo(repo);

        var scan = ScanEngine.Scan(new ScanOptions(repo, Path.Combine(temp.Path, "scan"), Restore: true));
        var callToInt = scan.Facts.Single(f => f.FactType == FactTypes.CallEdge && f.ContractElement == "Touch");
        var constructedId = callToInt.Properties["targetSymbolId"];
        var declarationId = callToInt.Properties["targetDeclarationSymbolId"];
        Assert.NotEqual(declarationId, constructedId);

        // Open declaration seed: every hop chain must be ID-connected from seed through each hop
        var openImpact = ReverseImpactTraversal.Analyze(scan.Facts, new ReverseImpactOptions(declarationId, MaxDepth: 3));
        Assert.Equal(ReverseImpactResolutions.Resolved, openImpact.Resolution);
        var entryImpact = Assert.Single(openImpact.Impacts, i => i.Symbol.DisplayName.Contains("Entry.Start", StringComparison.Ordinal));
        Assert.Equal(2, entryImpact.Path.Count);
        Assert.Equal(declarationId, entryImpact.TraversalSeedSymbolId);
        Assert.Equal(declarationId, entryImpact.Path[0].TargetSymbolId);
        Assert.Equal(entryImpact.Path[0].SourceSymbolId, entryImpact.Path[1].TargetSymbolId);
        Assert.Equal(entryImpact.Symbol.SymbolId, entryImpact.Path[1].SourceSymbolId);

        // Direct constructed seed: retains raw constructed TargetSymbolId unchanged
        var closedImpact = ReverseImpactTraversal.Analyze(scan.Facts, new ReverseImpactOptions(constructedId, MaxDepth: 3));
        Assert.Equal(ReverseImpactResolutions.Resolved, closedImpact.Resolution);
        var closedMid = Assert.Single(closedImpact.Impacts, i => i.Symbol.DisplayName.Contains("Mid.CallInt", StringComparison.Ordinal));
        Assert.Equal(constructedId, closedMid.TraversalSeedSymbolId);
        Assert.Equal(constructedId, closedMid.Path[0].TargetSymbolId);
    }

    [Fact]
    public void Global_namespace_type_arguments_in_di_registrations_reject_mismatches_and_allow_matching_and_unbound_params()
    {
        var openInterfaceTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.IHandler<T>")}";
        var openImplTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.GenericHandler<T>")}";
        var openExtraImplTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.ExtraHandler<T, U>")}";
        var orderInterfaceTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.IHandler`1<Sample@1.0.0.0:Order>")}";
        var openImplInterfaceTypeId = $"csharp type {Uri.EscapeDataString("Sample@1.0.0.0")} {Uri.EscapeDataString("Demo.IHandler`1<typeParameter:type:0:T>")}";
        var paramSig = Uri.EscapeDataString("None:typeParameter:type:0:T");
        var openDeclMethodId = $"csharp method v3 {Uri.EscapeDataString(openInterfaceTypeId)} Handle`0({paramSig})->void";
        var orderCallMethodId = $"csharp method v3 {Uri.EscapeDataString(orderInterfaceTypeId)} Handle`0({paramSig})->void";
        var openImplTargetMethodId = $"csharp method v3 {Uri.EscapeDataString(openImplInterfaceTypeId)} Handle`0({paramSig})->void";
        var implMethodId = $"csharp method v3 {Uri.EscapeDataString(openImplTypeId)} Handle`0({paramSig})->void";
        var extraImplMethodId = $"csharp method v3 {Uri.EscapeDataString(openExtraImplTypeId)} Handle`0({paramSig})->void";

        var nodes = new Dictionary<string, StaticDispatchCandidateNode>(StringComparer.Ordinal)
        {
            ["node:iface-open"] = new("node:iface-open", "Method", "Demo.IHandler<T>.Handle(T value)", "src:1", "app", "abc1234", "Sample.cs", 3, 3),
            ["node:iface-order"] = new("node:iface-order", "Method", "Demo.IHandler<Order>.Handle(Order value)", "src:1", "app", "abc1234", "Sample.cs", 20, 20),
            ["node:impl-open"] = new("node:impl-open", "Method", "Demo.GenericHandler<T>.Handle(T value)", "src:1", "app", "abc1234", "Sample.cs", 8, 8),
            ["node:impl-extra"] = new("node:impl-extra", "Method", "Demo.ExtraHandler<T, U>.Handle(T value)", "src:1", "app", "abc1234", "Sample.cs", 12, 12)
        };

        var relationships = new[]
        {
            new StaticDispatchRelationshipEdge(
                "edge:impl", "implements", "ImplementsInterfaceMember", "node:impl-open", "node:iface-open",
                EvidenceTiers.Tier1Semantic, ["fact:impl"], ["edge:impl"], "Sample.cs", 8, 8,
                openImplTypeId, openInterfaceTypeId, implMethodId, openImplTargetMethodId, "csharp-semantic/0.25.0",
                SourceDeclarationSymbolId: null, TargetDeclarationSymbolId: openDeclMethodId),
            new StaticDispatchRelationshipEdge(
                "edge:impl-extra", "implements", "ImplementsInterfaceMember", "node:impl-extra", "node:iface-open",
                EvidenceTiers.Tier1Semantic, ["fact:impl-extra"], ["edge:impl-extra"], "Sample.cs", 12, 12,
                openExtraImplTypeId, openInterfaceTypeId, extraImplMethodId, openImplTargetMethodId, "csharp-semantic/0.25.0",
                SourceDeclarationSymbolId: null, TargetDeclarationSymbolId: openDeclMethodId)
        };

        var calls = new[]
        {
            new StaticDispatchCallTarget(
                "fact:call-order", "src:1", "app", "node:iface-order", "Demo.IHandler<Order>.Handle(Order value)",
                orderCallMethodId, openInterfaceTypeId, EvidenceTiers.Tier1Semantic, "Sample.cs", 20, 20, "abc1234", "csharp-semantic/0.25.0",
                TargetDeclarationSymbolId: openDeclMethodId)
        };

        // Mismatched global-namespace type arguments: Order != Invoice must NOT promote to Candidate.
        var mismatchedReg = new StaticDispatchRegistrationFact(
            "fact:reg-order-invoice", "src:1", "app", "Demo.IHandler<Order>", "Demo.GenericHandler<Invoice>",
            openInterfaceTypeId, openImplTypeId, "Scoped", StaticDispatchRegistrationShapes.ClosedTypePair,
            EvidenceTiers.Tier1Semantic, RuleIds.CSharpSemanticRuntimeEvidence, "Startup.cs", 10, 10, "abc1234", "csharp-semantic/0.25.0");
        var mismatchedResult = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: [mismatchedReg], callTargets: calls);
        var mismatchedCandidate = Assert.Single(mismatchedResult.Edges, e => e.AbstractionSymbolId == "node:iface-order" && e.CandidateSymbolId == "node:impl-open");
        Assert.Equal(StaticDispatchRegistrationContexts.None, mismatchedCandidate.RegistrationContext);
        Assert.Contains(mismatchedResult.Gaps, g => g.GapKind == "RegistrationCompatibilityUnproven" && g.SupportingFactIds.Contains("fact:reg-order-invoice"));

        // Matching global-namespace type arguments (Order == Order) + extra unbound U (Invoice) DO promote.
        var matchingReg = mismatchedReg with { FactId = "fact:reg-order-order", ImplementationType = "Demo.GenericHandler<Order>" };
        var extraUnboundReg = mismatchedReg with
        {
            FactId = "fact:reg-extra-unbound",
            ImplementationType = "Demo.ExtraHandler<Order, Invoice>",
            ImplementationTypeSymbolId = openExtraImplTypeId
        };
        var matchingResult = StaticDispatchCandidateBuilder.Build(nodes, relationships, registrations: [matchingReg, extraUnboundReg], callTargets: calls);
        var matchedGeneric = Assert.Single(matchingResult.Edges, e => e.AbstractionSymbolId == "node:iface-order" && e.CandidateSymbolId == "node:impl-open");
        var matchedExtra = Assert.Single(matchingResult.Edges, e => e.AbstractionSymbolId == "node:iface-order" && e.CandidateSymbolId == "node:impl-extra");
        Assert.Equal(StaticDispatchRegistrationContexts.Candidate, matchedGeneric.RegistrationContext);
        Assert.Equal(StaticDispatchRegistrationContexts.Candidate, matchedExtra.RegistrationContext);
        Assert.DoesNotContain(matchingResult.Gaps, g => g.GapKind == "RegistrationCompatibilityUnproven");
    }

    [Fact]
    public async Task Nested_generic_override_continuation_preserves_cumulative_type_parameter_ordinals()
    {
        const string source = """
            namespace Demo;

            public abstract class BaseWorker<TA, TB>
            {
                public abstract void Run();
            }

            public class Outer<TOuter>
            {
                public class Middle<TMiddle> : BaseWorker<TOuter, TMiddle>
                {
                    public override void Run() { }
                }
            }

            public sealed class Leaf : Outer<int>.Middle<string>
            {
                public override void Run() { }
            }

            public sealed class Caller
            {
                public void Execute(BaseWorker<int, string> worker) => worker.Run();
            }
            """;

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
        File.WriteAllText(Path.Combine(repo, "Sample.cs"), source);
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

        var baseWorkerNode = inventory.Nodes.Single(n => n.DisplayName.Contains("BaseWorker<int, string>.Run()", StringComparison.Ordinal));
        var baseWorkerCandidates = dispatchEdges.Where(e => e.FromNodeId == baseWorkerNode.NodeId).ToArray();

        Assert.Contains(baseWorkerCandidates, e => nodesById[e.ToNodeId].DisplayName.Contains("Leaf.Run()", StringComparison.Ordinal));
        Assert.DoesNotContain(inventory.Gaps, g =>
            g.GapKind == "GenericCandidateNeedsReview"
            && g.Reason == "open-generic-override-continuation-unverified");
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
