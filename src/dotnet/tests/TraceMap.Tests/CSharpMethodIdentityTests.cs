using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using TraceMap.Core;
using TraceMap.Storage;
using Microsoft.Data.Sqlite;

namespace TraceMap.Tests;

public sealed class CSharpMethodIdentityTests
{
    private const string Code = """
        public interface I { void Explicit(ref int value); }
        public class Sample : I {
            public int RefShape(int value) => value;
            public int RefShape(ref int value) => value;
            public int GenericArity<T>() => 1;
            public int GenericArity<T,U>() => 2;
            public void Pick<T>(T value) {}
            public void Pick<T>(int value) {}
            public void Plain(int value) {}
            public void Plain(string value) {}
            public void Modes(in int a, out int b) { b = a; }
            public void Modes(int a, ref int b) {}
            void I.Explicit(ref int value) {}
        }
        """;

    private const string GenericReceiverCode = """
        public interface IReceiver<T>
        {
            void Touch();
        }

        public sealed class DualImpl : IReceiver<int>, IReceiver<string>
        {
            public void Touch() { }
        }

        public sealed class Outer
        {
            public sealed class Nested<T>
            {
                public Nested() { }
                public void Touch() { }
                public void Take(T value) { }
                public T Echo(T value) => value;
                public static void Ping() { }
                public void Map<U>(T first, U second) { }
                public void MapPlain<U>() { }
            }
        }

        public sealed class Box<T>
        {
            public void Take(T value) { }
            public void Take(int value) { }
            public void Swap(T first, string second) { }
            public void Swap(int first, T second) { }
        }

        public sealed class Pair<TLeft, TRight>
        {
            public void Touch() { }
            public static void StaticTouch() { }
        }

        public sealed class GenericOuter<TOuter>
        {
            public sealed class Inner
            {
                public void Touch() { }
                public static void StaticTouch() { }
            }

            public sealed class InnerGeneric<TInner>
            {
                public void Touch() { }
                public void Use(TOuter outer, TInner inner) { }
                public void PassNested(GenericOuter<int>.Inner a) { }
                public void PassNested(GenericOuter<string>.Inner b) { }
            }
        }
        """;

    private static string Id(ISymbol symbol) => CSharpSymbolIdentityProvider.TryCreate(symbol)!.SymbolId;

    private static (CSharpCompilation Source, CSharpCompilation Reader) CompileSourceAndMetadata(string sourceText, string assemblyName = "Fixture")
    {
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            metadataImportOptions: MetadataImportOptions.All);
        var core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        var source = CSharpCompilation.Create(assemblyName, [CSharpSyntaxTree.ParseText(sourceText)], [core], options);
        using var image = new MemoryStream();
        var emitted = source.Emit(image);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var reader = CSharpCompilation.Create($"{assemblyName}Reader", references:
            [core, MetadataReference.CreateFromImage(image.ToArray())], options: options);
        return (source, reader);
    }

    [Theory]
    [InlineData("RefShape")]
    [InlineData("GenericArity")]
    [InlineData("Pick")]
    [InlineData("Plain")]
    [InlineData("Modes")]
    [InlineData("I.Explicit")]
    public void Signatures_are_disjoint_and_repeatable_across_source_and_metadata(string name)
    {
        var (source, reader) = CompileSourceAndMetadata(Code);

        string[] Collect(CSharpCompilation compilation)
        {
            var methods = compilation.GetTypeByMetadataName("Sample")!.GetMembers(name).OfType<IMethodSymbol>().ToArray();
            Assert.Equal(name == "I.Explicit" ? 1 : 2, methods.Length);
            var ids = methods.Select(Id).Order(StringComparer.Ordinal).ToArray();
            Assert.Distinct(ids);
            foreach (var method in methods.Where(m => m.IsGenericMethod))
            {
                var argument = compilation.GetSpecialType(SpecialType.System_Int32);
                Assert.Equal(Id(method), Id(method.Construct(Enumerable.Repeat<ITypeSymbol>(argument, method.Arity).ToArray())));
                Assert.Null(CSharpSymbolIdentityProvider.TryCreate(method)!.DeclarationSymbolId);
            }
            return ids;
        }

        Assert.Equal(Collect(source), Collect(reader));
        Assert.Equal(Collect(source), Collect(source));
    }

    [Fact]
    public void Constructed_generic_receivers_preserve_receiver_identity_and_declaration_navigation_across_source_and_metadata()
    {
        var (source, reader) = CompileSourceAndMetadata(GenericReceiverCode, "GenericFixture");

        Dictionary<string, (string SymbolId, string? DeclarationSymbolId, string? ContainingSymbolId)> Inspect(CSharpCompilation compilation)
        {
            var intType = compilation.GetSpecialType(SpecialType.System_Int32);
            var stringType = compilation.GetSpecialType(SpecialType.System_String);
            var boolType = compilation.GetSpecialType(SpecialType.System_Boolean);
            var doubleType = compilation.GetSpecialType(SpecialType.System_Double);

            static (string SymbolId, string? DeclarationSymbolId, string? ContainingSymbolId) Capture(ISymbol symbol)
            {
                var identity = CSharpSymbolIdentityProvider.TryCreate(symbol)!;
                return (identity.SymbolId, identity.DeclarationSymbolId, identity.ContainingSymbolId);
            }

            var nestedOpen = compilation.GetTypeByMetadataName("Outer+Nested`1")!;
            var nestedInt = nestedOpen.Construct(intType);
            var nestedString = nestedOpen.Construct(stringType);
            var nestedDouble = nestedOpen.Construct(doubleType);

            var touchOpen = Assert.Single(nestedOpen.GetMembers("Touch").OfType<IMethodSymbol>());
            var touchInt = Assert.Single(nestedInt.GetMembers("Touch").OfType<IMethodSymbol>());
            var touchString = Assert.Single(nestedString.GetMembers("Touch").OfType<IMethodSymbol>());
            var takeOpen = Assert.Single(nestedOpen.GetMembers("Take").OfType<IMethodSymbol>());
            var takeInt = Assert.Single(nestedInt.GetMembers("Take").OfType<IMethodSymbol>());
            var takeString = Assert.Single(nestedString.GetMembers("Take").OfType<IMethodSymbol>());
            var echoOpen = Assert.Single(nestedOpen.GetMembers("Echo").OfType<IMethodSymbol>());
            var echoInt = Assert.Single(nestedInt.GetMembers("Echo").OfType<IMethodSymbol>());
            var echoString = Assert.Single(nestedString.GetMembers("Echo").OfType<IMethodSymbol>());
            var pingOpen = Assert.Single(nestedOpen.GetMembers("Ping").OfType<IMethodSymbol>());
            var pingInt = Assert.Single(nestedInt.GetMembers("Ping").OfType<IMethodSymbol>());
            var pingString = Assert.Single(nestedString.GetMembers("Ping").OfType<IMethodSymbol>());
            var ctorOpen = Assert.Single(nestedOpen.InstanceConstructors);
            var ctorInt = Assert.Single(nestedInt.InstanceConstructors);
            var ctorString = Assert.Single(nestedString.InstanceConstructors);

            // Parameterless, parameter-substituted, return-substituted, static, and constructor methods on Nested<T>
            Assert.Distinct(new[] { Id(touchOpen), Id(touchInt), Id(touchString) });
            Assert.Distinct(new[] { Id(takeOpen), Id(takeInt), Id(takeString) });
            Assert.Distinct(new[] { Id(echoOpen), Id(echoInt), Id(echoString) });
            Assert.Distinct(new[] { Id(pingOpen), Id(pingInt), Id(pingString) });
            Assert.Distinct(new[] { Id(ctorOpen), Id(ctorInt), Id(ctorString) });

            // Navigation back to OriginalDefinition via DeclarationSymbolId and TryCreateDeclaration
            Assert.Null(CSharpSymbolIdentityProvider.TryCreate(touchOpen)!.DeclarationSymbolId);
            Assert.Equal(Id(touchOpen), CSharpSymbolIdentityProvider.TryCreate(touchInt)!.DeclarationSymbolId);
            Assert.Equal(Id(touchOpen), CSharpSymbolIdentityProvider.TryCreate(touchString)!.DeclarationSymbolId);
            Assert.Equal(Id(touchOpen), CSharpSymbolIdentityProvider.TryCreateDeclaration(touchInt)!.SymbolId);
            Assert.Equal(Id(takeOpen), CSharpSymbolIdentityProvider.TryCreate(takeInt)!.DeclarationSymbolId);
            Assert.Equal(Id(takeOpen), CSharpSymbolIdentityProvider.TryCreate(takeString)!.DeclarationSymbolId);
            Assert.Equal(Id(ctorOpen), CSharpSymbolIdentityProvider.TryCreate(ctorInt)!.DeclarationSymbolId);
            Assert.Equal(CSharpSymbolIdentityProvider.TryCreate(nestedOpen)!.SymbolId, CSharpSymbolIdentityProvider.TryCreate(touchInt)!.ContainingSymbolId);

            // Generic methods on generic receivers: method type arguments normalize, receiver type arguments stay distinct
            var mapOpen = Assert.Single(nestedOpen.GetMembers("Map").OfType<IMethodSymbol>());
            var mapIntString = Assert.Single(nestedInt.GetMembers("Map").OfType<IMethodSymbol>()).Construct(stringType);
            var mapIntBool = Assert.Single(nestedInt.GetMembers("Map").OfType<IMethodSymbol>()).Construct(boolType);
            var mapDoubleString = Assert.Single(nestedDouble.GetMembers("Map").OfType<IMethodSymbol>()).Construct(stringType);
            Assert.Equal(Id(mapIntString), Id(mapIntBool));
            Assert.NotEqual(Id(mapIntString), Id(mapDoubleString));
            Assert.NotEqual(Id(mapIntString), Id(mapOpen));
            Assert.Equal(Id(mapOpen), CSharpSymbolIdentityProvider.TryCreate(mapIntString)!.DeclarationSymbolId);

            var mapPlainOpen = Assert.Single(nestedOpen.GetMembers("MapPlain").OfType<IMethodSymbol>());
            var mapPlainIntBool = Assert.Single(nestedInt.GetMembers("MapPlain").OfType<IMethodSymbol>()).Construct(boolType);
            var mapPlainStringBool = Assert.Single(nestedString.GetMembers("MapPlain").OfType<IMethodSymbol>()).Construct(boolType);
            Assert.NotEqual(Id(mapPlainIntBool), Id(mapPlainStringBool));
            Assert.Equal(Id(mapPlainOpen), CSharpSymbolIdentityProvider.TryCreate(mapPlainIntBool)!.DeclarationSymbolId);

            // Same-receiver and cross-receiver generic overloads remain disjoint (Box<int>.Take(T) vs Box<int>.Take(int))
            var boxInt = compilation.GetTypeByMetadataName("Box`1")!.Construct(intType);
            var boxString = compilation.GetTypeByMetadataName("Box`1")!.Construct(stringType);
            var boxIntTakeIds = boxInt.GetMembers("Take").OfType<IMethodSymbol>().Select(Id).ToArray();
            Assert.Equal(2, boxIntTakeIds.Length);
            Assert.Distinct(boxIntTakeIds);
            var boxSwapIds = boxInt.GetMembers("Swap").OfType<IMethodSymbol>().Concat(boxString.GetMembers("Swap").OfType<IMethodSymbol>()).Select(Id).ToArray();
            Assert.Equal(4, boxSwapIds.Length);
            Assert.Distinct(boxSwapIds);

            // Multiple generic type arguments (ordered)
            var pairOpen = compilation.GetTypeByMetadataName("Pair`2")!;
            var pairIntString = pairOpen.Construct(intType, stringType);
            var pairStringInt = pairOpen.Construct(stringType, intType);
            var pairTouchOpen = Assert.Single(pairOpen.GetMembers("Touch").OfType<IMethodSymbol>());
            var pairTouchIS = Assert.Single(pairIntString.GetMembers("Touch").OfType<IMethodSymbol>());
            var pairTouchSI = Assert.Single(pairStringInt.GetMembers("Touch").OfType<IMethodSymbol>());
            var pairStaticIS = Assert.Single(pairIntString.GetMembers("StaticTouch").OfType<IMethodSymbol>());
            var pairStaticSI = Assert.Single(pairStringInt.GetMembers("StaticTouch").OfType<IMethodSymbol>());
            Assert.Distinct(new[] { Id(pairTouchOpen), Id(pairTouchIS), Id(pairTouchSI) });
            Assert.NotEqual(Id(pairStaticIS), Id(pairStaticSI));
            Assert.Equal(Id(pairTouchOpen), CSharpSymbolIdentityProvider.TryCreate(pairTouchIS)!.DeclarationSymbolId);

            // Nested generic containing types (outer generic + non-generic inner, outer generic + generic inner, partial construction, and TypeKey on nested generic parameters)
            var outerOpen = compilation.GetTypeByMetadataName("GenericOuter`1")!;
            var innerOpen = Assert.Single(outerOpen.GetTypeMembers("Inner"));
            var innerInt = Assert.Single(outerOpen.Construct(intType).GetTypeMembers("Inner"));
            var innerString = Assert.Single(outerOpen.Construct(stringType).GetTypeMembers("Inner"));
            var innerTouchOpen = Assert.Single(innerOpen.GetMembers("Touch").OfType<IMethodSymbol>());
            var innerTouchInt = Assert.Single(innerInt.GetMembers("Touch").OfType<IMethodSymbol>());
            var innerTouchString = Assert.Single(innerString.GetMembers("Touch").OfType<IMethodSymbol>());
            var innerStaticInt = Assert.Single(innerInt.GetMembers("StaticTouch").OfType<IMethodSymbol>());
            var innerStaticString = Assert.Single(innerString.GetMembers("StaticTouch").OfType<IMethodSymbol>());
            Assert.Distinct(new[] { Id(innerTouchOpen), Id(innerTouchInt), Id(innerTouchString) });
            Assert.NotEqual(Id(innerStaticInt), Id(innerStaticString));
            Assert.Equal(Id(innerTouchOpen), CSharpSymbolIdentityProvider.TryCreate(innerTouchInt)!.DeclarationSymbolId);

            var innerGenOpen = Assert.Single(outerOpen.GetTypeMembers("InnerGeneric"));
            var innerGenIntBool = Assert.Single(outerOpen.Construct(intType).GetTypeMembers("InnerGeneric")).Construct(boolType);
            var innerGenStringBool = Assert.Single(outerOpen.Construct(stringType).GetTypeMembers("InnerGeneric")).Construct(boolType);
            var innerGenPartialOuter = Assert.Single(outerOpen.Construct(intType).GetTypeMembers("InnerGeneric"));
            var innerGenPartialInner = innerGenOpen.Construct(boolType);
            var igTouchOpen = Assert.Single(innerGenOpen.GetMembers("Touch").OfType<IMethodSymbol>());
            var igTouchIntBool = Assert.Single(innerGenIntBool.GetMembers("Touch").OfType<IMethodSymbol>());
            var igTouchStringBool = Assert.Single(innerGenStringBool.GetMembers("Touch").OfType<IMethodSymbol>());
            var igTouchPartialOuter = Assert.Single(innerGenPartialOuter.GetMembers("Touch").OfType<IMethodSymbol>());
            var igTouchPartialInner = Assert.Single(innerGenPartialInner.GetMembers("Touch").OfType<IMethodSymbol>());
            Assert.Distinct(new[] { Id(igTouchOpen), Id(igTouchIntBool), Id(igTouchStringBool), Id(igTouchPartialOuter), Id(igTouchPartialInner) });
            Assert.Equal(Id(igTouchOpen), CSharpSymbolIdentityProvider.TryCreate(igTouchIntBool)!.DeclarationSymbolId);

            // Overloads differing only in outer generic argument of a nested parameter type (TypeKey fix)
            var passNestedIds = innerGenOpen.GetMembers("PassNested").OfType<IMethodSymbol>().Select(Id).ToArray();
            Assert.Equal(2, passNestedIds.Length);
            Assert.Distinct(passNestedIds);

            return new Dictionary<string, (string, string?, string?)>(StringComparer.Ordinal)
            {
                ["touchOpen"] = Capture(touchOpen),
                ["touchInt"] = Capture(touchInt),
                ["touchString"] = Capture(touchString),
                ["takeInt"] = Capture(takeInt),
                ["takeString"] = Capture(takeString),
                ["pingInt"] = Capture(pingInt),
                ["ctorInt"] = Capture(ctorInt),
                ["mapIntString"] = Capture(mapIntString),
                ["pairTouchIS"] = Capture(pairTouchIS),
                ["innerTouchInt"] = Capture(innerTouchInt),
                ["innerTouchString"] = Capture(innerTouchString),
                ["igTouchIntBool"] = Capture(igTouchIntBool),
                ["igTouchStringBool"] = Capture(igTouchStringBool),
            };
        }

        Assert.Equal(Inspect(source), Inspect(reader));
        Assert.Equal(Inspect(source), Inspect(source));
    }

    [Fact]
    public void Persisted_calls_keep_four_distinct_declaration_keys_on_repeat()
    {
        using var source = new TempDirectory();
        using var output = new TempDirectory();
        File.WriteAllText(Path.Combine(source.Path, "Sample.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        File.WriteAllText(Path.Combine(source.Path, "Sample.cs"), Code + """

            class Caller {
                void Call(Sample s, int n) {
                    s.RefShape(n);
                    s.RefShape(ref n);
                    s.GenericArity<int>();
                    s.GenericArity<int,string>();
                }
            }
            """);

        string[] Read(string file)
        {
            var scan = ScanEngine.Scan(new ScanOptions(source.Path, output.Path));
            var index = Path.Combine(output.Path, file);
            SqliteIndexWriter.Write(index, scan.Manifest, scan.Facts);
            using var db = new SqliteConnection($"Data Source={index};Pooling=False");
            db.Open();
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT DISTINCT f.symbol_id FROM fact_symbols f
                JOIN call_edges c ON c.fact_id = f.fact_id
                JOIN symbols s ON s.scan_id = c.scan_id AND s.symbol_id = f.symbol_id
                WHERE f.role = 'target' AND f.symbol_id LIKE 'csharp method v3 %'
                ORDER BY f.symbol_id
                """;
            using var rows = query.ExecuteReader();
            var keys = new List<string>();
            while (rows.Read()) keys.Add(rows.GetString(0));
            Assert.Equal(4, keys.Count);
            return keys.ToArray();
        }

        Assert.Equal(Read("first.sqlite"), Read("second.sqlite"));
    }

    [Fact]
    public void End_to_end_scan_sqlite_and_reverse_impact_preserve_constructed_receivers_and_declaration_navigation()
    {
        using var source = new TempDirectory();
        using var output = new TempDirectory();
        File.WriteAllText(Path.Combine(source.Path, "Sample.csproj"),
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        File.WriteAllText(Path.Combine(source.Path, "Sample.cs"), """
            namespace Demo;

            public interface IReceiver<T> { void Touch(); }
            public sealed class DualImpl : IReceiver<int>, IReceiver<string> { public void Touch() { } }

            public sealed class Sink
            {
                public void WriteDb() { }
            }

            public sealed class Nested<T>
            {
                private readonly Sink sink = new();
                public void Touch() { sink.WriteDb(); }
                public void Take(T value) { }
            }

            public sealed class IntCaller
            {
                public void CallInt(Nested<int> numbers)
                {
                    numbers.Touch();
                    numbers.Take(1);
                }
            }

            public sealed class StringCaller
            {
                public void CallString(Nested<string> text)
                {
                    text.Touch();
                    text.Take("one");
                }
            }
            """);

        var scan1 = ScanEngine.Scan(new ScanOptions(source.Path, output.Path));
        var scan2 = ScanEngine.Scan(new ScanOptions(source.Path, output.Path));

        // 1. Both interface implementations on DualImpl : IReceiver<int>, IReceiver<string> are retained (no silent drop)
        var ifaceEdges = scan1.Facts
            .Where(f => f.FactType == FactTypes.SymbolRelationship
                && f.Properties.GetValueOrDefault("relationshipKind") == "ImplementsInterfaceMember")
            .ToArray();
        Assert.Equal(2, ifaceEdges.Length);
        Assert.Distinct(ifaceEdges.Select(f => f.Properties["targetSymbolId"]));
        Assert.Equal(ifaceEdges[0].Properties["targetDeclarationSymbolId"], ifaceEdges[1].Properties["targetDeclarationSymbolId"]);

        // 2. Persisted SQLite index keeps Nested<int>.Touch() and Nested<string>.Touch() distinct AND links both to Nested<T>.Touch()
        (string SymbolId, string DeclarationSymbolId)[] QueryTouchSymbols(ScanResult scan, string dbName)
        {
            var index = Path.Combine(output.Path, dbName);
            SqliteIndexWriter.Write(index, scan.Manifest, scan.Facts);
            using var db = new SqliteConnection($"Data Source={index};Pooling=False");
            db.Open();
            using var query = db.CreateCommand();
            query.CommandText = """
                SELECT DISTINCT f.symbol_id, s.declaration_symbol_id
                FROM fact_symbols f
                JOIN call_edges c ON c.fact_id = f.fact_id
                JOIN symbols s ON s.scan_id = c.scan_id AND s.symbol_id = f.symbol_id
                WHERE f.role = 'target' AND c.callee_symbol LIKE '%Touch()%'
                ORDER BY f.symbol_id
                """;
            using var rows = query.ExecuteReader();
            var items = new List<(string, string)>();
            while (rows.Read()) items.Add((rows.GetString(0), rows.GetString(1)));
            return items.ToArray();
        }

        var firstRows = QueryTouchSymbols(scan1, "first.sqlite");
        var secondRows = QueryTouchSymbols(scan2, "second.sqlite");
        Assert.Equal(firstRows, secondRows);
        Assert.Equal(2, firstRows.Length);
        Assert.NotEqual(firstRows[0].SymbolId, firstRows[1].SymbolId);
        Assert.Equal(firstRows[0].DeclarationSymbolId, firstRows[1].DeclarationSymbolId);

        var touchIntId = firstRows.Single(r => Uri.UnescapeDataString(Uri.UnescapeDataString(r.SymbolId)).Contains(":int>", StringComparison.Ordinal)).SymbolId;
        var touchStringId = firstRows.Single(r => Uri.UnescapeDataString(Uri.UnescapeDataString(r.SymbolId)).Contains(":string>", StringComparison.Ordinal)).SymbolId;
        var touchDeclId = firstRows[0].DeclarationSymbolId;

        // 3. ReverseImpactTraversal: constructed seeds stay scoped; declaration seed & multi-hop bridge all constructed callers
        var intOnly = ReverseImpactTraversal.Analyze(scan1.Facts, new ReverseImpactOptions(touchIntId, MaxDepth: 2));
        Assert.Equal(ReverseImpactResolutions.Resolved, intOnly.Resolution);
        Assert.Contains(intOnly.Impacts, item => item.Symbol.DisplayName.Contains("IntCaller.CallInt", StringComparison.Ordinal));
        Assert.DoesNotContain(intOnly.Impacts, item => item.Symbol.DisplayName.Contains("StringCaller.CallString", StringComparison.Ordinal));

        var stringOnly = ReverseImpactTraversal.Analyze(scan1.Facts, new ReverseImpactOptions(touchStringId, MaxDepth: 2));
        Assert.Equal(ReverseImpactResolutions.Resolved, stringOnly.Resolution);
        Assert.Contains(stringOnly.Impacts, item => item.Symbol.DisplayName.Contains("StringCaller.CallString", StringComparison.Ordinal));
        Assert.DoesNotContain(stringOnly.Impacts, item => item.Symbol.DisplayName.Contains("IntCaller.CallInt", StringComparison.Ordinal));

        var declAll = ReverseImpactTraversal.Analyze(scan1.Facts, new ReverseImpactOptions(touchDeclId, MaxDepth: 2));
        Assert.Equal(ReverseImpactResolutions.Resolved, declAll.Resolution);
        Assert.Contains(declAll.Impacts, item => item.Symbol.DisplayName.Contains("IntCaller.CallInt", StringComparison.Ordinal));
        Assert.Contains(declAll.Impacts, item => item.Symbol.DisplayName.Contains("StringCaller.CallString", StringComparison.Ordinal));

        // Multi-hop: WriteDb() <- Nested<T>.Touch() <- {IntCaller.CallInt via Nested<int>.Touch(), StringCaller.CallString via Nested<string>.Touch()}
        var writeDbId = scan1.Facts
            .First(f => f.FactType == FactTypes.CallEdge && f.ContractElement == "WriteDb")
            .Properties["targetSymbolId"];
        var multiHop = ReverseImpactTraversal.Analyze(scan1.Facts, new ReverseImpactOptions(writeDbId, MaxDepth: 3));
        Assert.Equal(ReverseImpactResolutions.Resolved, multiHop.Resolution);
        Assert.Contains(multiHop.Impacts, item => item.Symbol.DisplayName.Contains("IntCaller.CallInt", StringComparison.Ordinal));
        Assert.Contains(multiHop.Impacts, item => item.Symbol.DisplayName.Contains("StringCaller.CallString", StringComparison.Ordinal));
    }

    [Fact]
    public void SymbolIdentity_preserves_seven_argument_constructor_and_deconstruction_with_init_only_declaration_id()
    {
        var ctor = typeof(SymbolIdentity).GetConstructor([
            typeof(string), typeof(string), typeof(string), typeof(string),
            typeof(string), typeof(string), typeof(string)
        ]);
        Assert.NotNull(ctor);

        var plain = new SymbolIdentity("id-1", "csharp", "Method", "Foo.Bar()", "Asm", "1.0.0.0", "type-1");
        Assert.Null(plain.DeclarationSymbolId);

        var (symbolId, language, kind, displayName, assemblyName, assemblyVersion, containingSymbolId) = plain;
        Assert.Equal("id-1", symbolId);
        Assert.Equal("csharp", language);
        Assert.Equal("Method", kind);
        Assert.Equal("Foo.Bar()", displayName);
        Assert.Equal("Asm", assemblyName);
        Assert.Equal("1.0.0.0", assemblyVersion);
        Assert.Equal("type-1", containingSymbolId);

        var withDeclaration = plain with { DeclarationSymbolId = "decl-1" };
        Assert.Equal("decl-1", withDeclaration.DeclarationSymbolId);
        Assert.NotEqual(plain, withDeclaration);
    }

    [Fact]
    public void Reverse_impact_on_open_declaration_retains_relationship_and_analysis_gaps_on_constructed_aliases()
    {
        const string declarationId = "csharp method v3 csharp%20type%20Demo%401.0.0.0%20Demo.Box%3CT%3E Touch`0()->void";
        const string constructedId = "csharp method v3 csharp%20type%20Demo%401.0.0.0%20Demo.Box%601%3CSystem.Runtime%4010.0.0.0%3Aint%3E Touch`0()->void";
        const string callerId = "csharp method v3 csharp%20type%20Demo%401.0.0.0%20Demo.Caller Call`0()->void";
        var evidence = new EvidenceSpan("Sample.cs", 10, 10, "sha256:abc", "csharp-semantic", ScannerVersions.CSharpSemanticExtractor);

        var declarationFact = new CodeFact(
            "fact-decl",
            "scan-1",
            "repo",
            "abc1234",
            "Sample.csproj",
            FactTypes.MethodDeclared,
            RuleIds.CSharpSemanticDeclarations,
            EvidenceTiers.Tier1Semantic,
            "Demo.Box<T>",
            "Demo.Box<T>.Touch()",
            "Touch",
            evidence,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["targetSymbolId"] = declarationId,
                ["targetSymbolDisplayName"] = "Demo.Box<T>.Touch()",
                ["targetSymbolKind"] = "Method",
                ["targetSymbolLanguage"] = "csharp"
            });

        // Call targeting constructed receiver with missing file/line evidence -> produces RelationshipMissingEvidence
        var missingEvidenceCall = new CodeFact(
            "fact-call-missing",
            "scan-1",
            "repo",
            "abc1234",
            "Sample.csproj",
            FactTypes.CallEdge,
            RuleIds.CSharpSemanticCallGraph,
            EvidenceTiers.Tier1Semantic,
            "Demo.Caller.Call()",
            "Demo.Box<int>.Touch()",
            "Touch",
            null!,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["sourceSymbolId"] = callerId,
                ["sourceSymbolDisplayName"] = "Demo.Caller.Call()",
                ["sourceSymbolKind"] = "Method",
                ["sourceSymbolLanguage"] = "csharp",
                ["targetSymbolId"] = constructedId,
                ["targetDeclarationSymbolId"] = declarationId,
                ["targetSymbolDisplayName"] = "Demo.Box<int>.Touch()",
                ["targetSymbolKind"] = "Method",
                ["targetSymbolLanguage"] = "csharp"
            });

        // Scoped AnalysisGap tied to the constructed receiver ID
        var scopedGap = new CodeFact(
            "fact-gap-constructed",
            "scan-1",
            "repo",
            "abc1234",
            "Sample.csproj",
            FactTypes.AnalysisGap,
            RuleIds.CSharpSemanticWorkspace,
            EvidenceTiers.Tier4Unknown,
            null,
            "Demo.Box<int>.Touch()",
            null,
            evidence,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["targetSymbolId"] = constructedId,
                ["targetDeclarationSymbolId"] = declarationId,
                ["message"] = "Reduced coverage on constructed Box<int>.Touch()."
            });

        var result = ReverseImpactTraversal.Analyze(
            [declarationFact, missingEvidenceCall, scopedGap],
            new ReverseImpactOptions(declarationId, MaxDepth: 2));

        Assert.Equal(ReverseImpactResolutions.Resolved, result.Resolution);
        Assert.Empty(result.Impacts);
        Assert.Contains(result.Gaps, gap => gap.GapKind == ReverseImpactGapKinds.RelationshipMissingEvidence
            && gap.RelatedSymbolIds.Contains(constructedId));
        Assert.Contains(result.Gaps, gap => gap.GapKind == ReverseImpactGapKinds.AnalysisGap
            && gap.RelatedSymbolIds.Contains(constructedId));
    }
}
