using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class CSharpMemberIdentityTests
{
    private const string FixtureSource = """
        using System;

        namespace Demo;

        public interface IBox<T>
        {
            int Count { get; }
            T Value { get; }
            event EventHandler? Changed;
        }

        public class Box<T> : IBox<T>
        {
            public const int Version = 1;
            public static int StaticCount = 0;
            public int SharedField;
            public T? TypedField;

            public int Count { get; set; }
            public T Value { get; set; } = default!;

            public string this[T key] => string.Empty;
            public string this[int key] => string.Empty;
            public string this[in long key] => string.Empty;
            public string this[long key] => string.Empty;

            public event EventHandler? Changed;
            public event Action<T>? Updated;
        }

        public class Outer<T>
        {
            public enum Mode { A, B }

            public class Inner
            {
                public int Flag { get; set; }
                public int Field;
                public event EventHandler? Ping;
            }

            public class InnerGeneric<U>
            {
                public int Tag { get; set; }
            }
        }

        public class DualImpl : IBox<int>, IBox<string>
        {
            int IBox<int>.Count => 1;
            int IBox<int>.Value => 1;
            event EventHandler? IBox<int>.Changed { add { } remove { } }

            int IBox<string>.Count => 2;
            string IBox<string>.Value => "two";
            event EventHandler? IBox<string>.Changed { add { } remove { } }
        }

        public class Caller
        {
            public int UseInt(Box<int> b)
            {
                b.Changed += (_, _) => { };
                b.Updated += _ => { };
                var f = b.SharedField + Box<int>.StaticCount + Box<int>.Version;
                var m = Outer<int>.Mode.A;
                var pair = (Count: 1, Name: "a");
                var tupleRead = pair.Count + pair.Item1;
                return b.Count + b.Value + f + (int)m + tupleRead;
            }

            public int UseString(Box<string> b)
            {
                b.Changed += (_, _) => { };
                b.Updated += _ => { };
                var f = b.SharedField + Box<string>.StaticCount + Box<string>.Version;
                var m = Outer<string>.Mode.A;
                _ = b.Value;
                return b.Count + f + (int)m;
            }

            public int UseNested(Outer<int>.Inner a, Outer<string>.Inner b, Outer<int>.InnerGeneric<bool> c, Outer<string>.InnerGeneric<bool> d)
            {
                a.Ping += (_, _) => { };
                b.Ping += (_, _) => { };
                return a.Flag + b.Flag + a.Field + b.Field + c.Tag + d.Tag;
            }
        }
        """;

    [Fact]
    public void Constructed_generic_properties_preserve_receiver_identity_and_declaration_navigation()
    {
        var compilation = CreateCompilation(FixtureSource);
        var boxOpen = compilation.GetTypeByMetadataName("Demo.Box`1")!;
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var strType = compilation.GetSpecialType(SpecialType.System_String);

        var openCount = boxOpen.GetMembers("Count").OfType<IPropertySymbol>().Single();
        var intCount = boxOpen.Construct(intType).GetMembers("Count").OfType<IPropertySymbol>().Single();
        var strCount = boxOpen.Construct(strType).GetMembers("Count").OfType<IPropertySymbol>().Single();

        var openCountId = CSharpSymbolIdentityProvider.TryCreate(openCount)!;
        var intCountId = CSharpSymbolIdentityProvider.TryCreate(intCount)!;
        var strCountId = CSharpSymbolIdentityProvider.TryCreate(strCount)!;

        Assert.StartsWith("csharp property v2 ", openCountId.SymbolId, StringComparison.Ordinal);
        Assert.Null(openCountId.DeclarationSymbolId);
        Assert.NotEqual(intCountId.SymbolId, strCountId.SymbolId);
        Assert.NotEqual(intCountId.SymbolId, openCountId.SymbolId);
        Assert.Equal(openCountId.SymbolId, intCountId.DeclarationSymbolId);
        Assert.Equal(openCountId.SymbolId, strCountId.DeclarationSymbolId);
        Assert.Equal(openCountId.SymbolId, CSharpSymbolIdentityProvider.TryCreateDeclaration(intCount)!.SymbolId);

        // Substituted property type (T Value) also navigates back to Box<T>.Value
        var openValue = boxOpen.GetMembers("Value").OfType<IPropertySymbol>().Single();
        var intValue = boxOpen.Construct(intType).GetMembers("Value").OfType<IPropertySymbol>().Single();
        var strValue = boxOpen.Construct(strType).GetMembers("Value").OfType<IPropertySymbol>().Single();

        var openValueId = CSharpSymbolIdentityProvider.TryCreate(openValue)!;
        var intValueId = CSharpSymbolIdentityProvider.TryCreate(intValue)!;
        var strValueId = CSharpSymbolIdentityProvider.TryCreate(strValue)!;

        Assert.NotEqual(intValueId.SymbolId, strValueId.SymbolId);
        Assert.Equal(openValueId.SymbolId, intValueId.DeclarationSymbolId);
        Assert.Equal(openValueId.SymbolId, strValueId.DeclarationSymbolId);
    }

    [Fact]
    public void Same_receiver_generic_and_refkind_indexer_overloads_remain_distinct()
    {
        var compilation = CreateCompilation(FixtureSource);
        var boxInt = compilation.GetTypeByMetadataName("Demo.Box`1")!.Construct(compilation.GetSpecialType(SpecialType.System_Int32));
        var indexers = boxInt.GetMembers("this[]").OfType<IPropertySymbol>().ToArray();
        Assert.Equal(4, indexers.Length);

        var ids = indexers.Select(indexer => CSharpSymbolIdentityProvider.TryCreate(indexer)!.SymbolId).ToArray();
        Assert.Equal(4, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Constructed_generic_fields_events_and_nested_receivers_preserve_distinct_identities()
    {
        var compilation = CreateCompilation(FixtureSource);
        var boxOpen = compilation.GetTypeByMetadataName("Demo.Box`1")!;
        var outerOpen = compilation.GetTypeByMetadataName("Demo.Outer`1")!;
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var strType = compilation.GetSpecialType(SpecialType.System_String);
        var boolType = compilation.GetSpecialType(SpecialType.System_Boolean);

        // Fields (instance, static, const, nested enum)
        foreach (var fieldName in new[] { "SharedField", "StaticCount", "Version", "TypedField" })
        {
            var openField = boxOpen.GetMembers(fieldName).OfType<IFieldSymbol>().Single();
            var intField = boxOpen.Construct(intType).GetMembers(fieldName).OfType<IFieldSymbol>().Single();
            var strField = boxOpen.Construct(strType).GetMembers(fieldName).OfType<IFieldSymbol>().Single();

            var openId = CSharpSymbolIdentityProvider.TryCreate(openField)!;
            var intId = CSharpSymbolIdentityProvider.TryCreate(intField)!;
            var strId = CSharpSymbolIdentityProvider.TryCreate(strField)!;

            Assert.StartsWith("csharp field v2 ", openId.SymbolId, StringComparison.Ordinal);
            Assert.Null(openId.DeclarationSymbolId);
            Assert.NotEqual(intId.SymbolId, strId.SymbolId);
            Assert.Equal(openId.SymbolId, intId.DeclarationSymbolId);
            Assert.Equal(openId.SymbolId, strId.DeclarationSymbolId);
        }

        // Nested enum field Outer<int>.Mode.A vs Outer<string>.Mode.A
        var openEnumField = outerOpen.GetTypeMembers("Mode").Single().GetMembers("A").OfType<IFieldSymbol>().Single();
        var intEnumField = outerOpen.Construct(intType).GetTypeMembers("Mode").Single().GetMembers("A").OfType<IFieldSymbol>().Single();
        var strEnumField = outerOpen.Construct(strType).GetTypeMembers("Mode").Single().GetMembers("A").OfType<IFieldSymbol>().Single();
        Assert.NotEqual(CSharpSymbolIdentityProvider.TryCreate(intEnumField)!.SymbolId, CSharpSymbolIdentityProvider.TryCreate(strEnumField)!.SymbolId);
        Assert.Equal(CSharpSymbolIdentityProvider.TryCreate(openEnumField)!.SymbolId, CSharpSymbolIdentityProvider.TryCreate(intEnumField)!.DeclarationSymbolId);

        // Events (EventHandler and Action<T>)
        foreach (var eventName in new[] { "Changed", "Updated" })
        {
            var openEvent = boxOpen.GetMembers(eventName).OfType<IEventSymbol>().Single();
            var intEvent = boxOpen.Construct(intType).GetMembers(eventName).OfType<IEventSymbol>().Single();
            var strEvent = boxOpen.Construct(strType).GetMembers(eventName).OfType<IEventSymbol>().Single();

            var openId = CSharpSymbolIdentityProvider.TryCreate(openEvent)!;
            var intId = CSharpSymbolIdentityProvider.TryCreate(intEvent)!;
            var strId = CSharpSymbolIdentityProvider.TryCreate(strEvent)!;

            Assert.StartsWith("csharp event v2 ", openId.SymbolId, StringComparison.Ordinal);
            Assert.Null(openId.DeclarationSymbolId);
            Assert.NotEqual(intId.SymbolId, strId.SymbolId);
            Assert.Equal(openId.SymbolId, intId.DeclarationSymbolId);
            Assert.Equal(openId.SymbolId, strId.DeclarationSymbolId);
        }

        // Nested generic property, field, event
        var intInner = outerOpen.Construct(intType).GetTypeMembers("Inner").Single();
        var strInner = outerOpen.Construct(strType).GetTypeMembers("Inner").Single();
        Assert.NotEqual(
            CSharpSymbolIdentityProvider.TryCreate(intInner.GetMembers("Flag").Single())!.SymbolId,
            CSharpSymbolIdentityProvider.TryCreate(strInner.GetMembers("Flag").Single())!.SymbolId);
        Assert.NotEqual(
            CSharpSymbolIdentityProvider.TryCreate(intInner.GetMembers("Field").Single())!.SymbolId,
            CSharpSymbolIdentityProvider.TryCreate(strInner.GetMembers("Field").Single())!.SymbolId);
        Assert.NotEqual(
            CSharpSymbolIdentityProvider.TryCreate(intInner.GetMembers("Ping").Single())!.SymbolId,
            CSharpSymbolIdentityProvider.TryCreate(strInner.GetMembers("Ping").Single())!.SymbolId);

        var intNestedGen = outerOpen.Construct(intType).GetTypeMembers("InnerGeneric").Single().Construct(boolType);
        var strNestedGen = outerOpen.Construct(strType).GetTypeMembers("InnerGeneric").Single().Construct(boolType);
        Assert.NotEqual(
            CSharpSymbolIdentityProvider.TryCreate(intNestedGen.GetMembers("Tag").Single())!.SymbolId,
            CSharpSymbolIdentityProvider.TryCreate(strNestedGen.GetMembers("Tag").Single())!.SymbolId);
    }

    [Fact]
    public void Named_and_underlying_tuple_fields_normalize_to_same_constructed_and_declaration_identity()
    {
        var compilation = CreateCompilation(FixtureSource);
        var tree = compilation.SyntaxTrees.Single();
        var model = compilation.GetSemanticModel(tree);
        var memberAccesses = tree.GetRoot().DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Where(m => m.Expression.ToString() == "pair")
            .ToArray();

        var countField = Assert.IsAssignableFrom<IFieldSymbol>(model.GetSymbolInfo(memberAccesses.Single(m => m.Name.Identifier.Text == "Count")).Symbol);
        var item1Field = Assert.IsAssignableFrom<IFieldSymbol>(model.GetSymbolInfo(memberAccesses.Single(m => m.Name.Identifier.Text == "Item1")).Symbol);

        var countId = CSharpSymbolIdentityProvider.TryCreate(countField)!;
        var item1Id = CSharpSymbolIdentityProvider.TryCreate(item1Field)!;

        Assert.Equal(item1Id.SymbolId, countId.SymbolId);
        Assert.NotNull(countId.DeclarationSymbolId);
        Assert.Equal(item1Id.DeclarationSymbolId, countId.DeclarationSymbolId);
        Assert.Equal(countId.DeclarationSymbolId, CSharpSymbolIdentityProvider.TryCreateDeclaration(countField)!.SymbolId);
    }

    [Fact]
    public void Scan_preserves_dual_interface_property_implementations_and_declaration_aware_reverse_impact()
    {
        using var temp = new TempDirectory();
        var repo = Directory.CreateDirectory(Path.Combine(temp.Path, "repo")).FullName;
        File.WriteAllText(
            Path.Combine(repo, "Sample.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(repo, "Sample.cs"), FixtureSource);

        var scan = ScanEngine.Scan(new ScanOptions(repo, Path.Combine(temp.Path, "out"), Restore: true));

        // DualImpl implements both IBox<int>.Count and IBox<string>.Count without dropping either
        var dualCountImpls = scan.Facts
            .Where(f => f.FactType == FactTypes.SymbolRelationship
                && f.Properties.GetValueOrDefault("relationshipKind") == "ImplementsInterfaceMember"
                && f.SourceSymbol?.Contains("DualImpl", StringComparison.Ordinal) == true
                && f.TargetSymbol?.Contains("Count", StringComparison.Ordinal) == true)
            .Select(f => f.Properties["targetSymbolId"])
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(2, dualCountImpls.Length);

        // ReverseImpactTraversal: open Box<T>.Count finds both UseInt and UseString; closed Box<int>.Count finds only UseInt
        var openCountImpl = scan.Facts.Single(f =>
            f.FactType == FactTypes.SymbolRelationship
            && f.Properties.GetValueOrDefault("relationshipKind") == "ImplementsInterfaceMember"
            && f.Properties.GetValueOrDefault("sourceSymbolDisplayName")?.Contains("Box<T>.Count", StringComparison.Ordinal) == true);
        var openCountId = openCountImpl.Properties["sourceSymbolId"];

        var openImpact = ReverseImpactTraversal.Analyze(scan.Facts, new ReverseImpactOptions(openCountId, MaxDepth: 2));
        Assert.Equal(ReverseImpactResolutions.Resolved, openImpact.Resolution);
        Assert.Contains(openImpact.Impacts, i => i.Symbol.DisplayName.Contains("Caller.UseInt", StringComparison.Ordinal));
        Assert.Contains(openImpact.Impacts, i => i.Symbol.DisplayName.Contains("Caller.UseString", StringComparison.Ordinal));

        var intCountAccess = scan.Facts.First(f =>
            f.FactType == FactTypes.PropertyAccessed
            && f.SourceSymbol?.Contains("Caller.UseInt", StringComparison.Ordinal) == true
            && f.Properties.GetValueOrDefault("targetSymbolDisplayName")?.Contains("Box<int>.Count", StringComparison.Ordinal) == true);
        var intCountId = intCountAccess.Properties["targetSymbolId"];
        Assert.Equal(openCountId, intCountAccess.Properties["targetDeclarationSymbolId"]);

        var closedImpact = ReverseImpactTraversal.Analyze(scan.Facts, new ReverseImpactOptions(intCountId, MaxDepth: 2));
        Assert.Equal(ReverseImpactResolutions.Resolved, closedImpact.Resolution);
        Assert.Contains(closedImpact.Impacts, i => i.Symbol.DisplayName.Contains("Caller.UseInt", StringComparison.Ordinal));
        Assert.DoesNotContain(closedImpact.Impacts, i => i.Symbol.DisplayName.Contains("Caller.UseString", StringComparison.Ordinal));
    }

    [Fact]
    public void Type_parameter_receiver_arguments_stay_distinct_across_unrelated_generic_owners()
    {
        const string source = """
            using System;

            namespace Demo;

            public sealed class Box<T>
            {
                public int SharedField;
                public int Count { get; set; }
                public event EventHandler? Changed;
                public void Touch() { }
            }

            public sealed class Alpha<T>
            {
                public int Use(Box<T> box)
                {
                    box.Touch();
                    box.Changed += (_, _) => { };
                    return box.Count + box.SharedField;
                }
            }

            public sealed class Beta<T>
            {
                public int Use(Box<T> box)
                {
                    box.Touch();
                    box.Changed += (_, _) => { };
                    return box.Count + box.SharedField;
                }
            }
            """;

        var compilation = CreateCompilation(source);
        var boxOpen = compilation.GetTypeByMetadataName("Demo.Box`1")!;
        var alpha = compilation.GetTypeByMetadataName("Demo.Alpha`1")!;
        var beta = compilation.GetTypeByMetadataName("Demo.Beta`1")!;
        var alphaBox = boxOpen.Construct(alpha.TypeParameters[0]);
        var betaBox = boxOpen.Construct(beta.TypeParameters[0]);

        foreach (var memberName in new[] { "Touch", "Count", "SharedField", "Changed" })
        {
            var openId = CSharpSymbolIdentityProvider.TryCreate(boxOpen.GetMembers(memberName).Single())!;
            var alphaId = CSharpSymbolIdentityProvider.TryCreate(alphaBox.GetMembers(memberName).Single())!;
            var betaId = CSharpSymbolIdentityProvider.TryCreate(betaBox.GetMembers(memberName).Single())!;

            Assert.NotEqual(alphaId.SymbolId, betaId.SymbolId);
            Assert.NotEqual(openId.SymbolId, alphaId.SymbolId);
            Assert.NotEqual(openId.SymbolId, betaId.SymbolId);
            Assert.Equal(openId.SymbolId, alphaId.DeclarationSymbolId);
            Assert.Equal(openId.SymbolId, betaId.DeclarationSymbolId);
        }

        // End-to-end reverse impact: querying Alpha<T>'s Box<T>.Touch() returns only Alpha, never Beta;
        // querying open Box<T>.Touch() returns both Alpha and Beta via DeclarationSymbolId.
        using var temp = new TempDirectory();
        var repo = Directory.CreateDirectory(Path.Combine(temp.Path, "repo")).FullName;
        File.WriteAllText(
            Path.Combine(repo, "Sample.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(repo, "Sample.cs"), source);

        var scan = ScanEngine.Scan(new ScanOptions(repo, Path.Combine(temp.Path, "out"), Restore: true));
        var alphaCall = scan.Facts.Single(f =>
            f.FactType == FactTypes.CallEdge
            && f.SourceSymbol?.Contains("Alpha<T>.Use", StringComparison.Ordinal) == true
            && f.ContractElement == "Touch");
        var betaCall = scan.Facts.Single(f =>
            f.FactType == FactTypes.CallEdge
            && f.SourceSymbol?.Contains("Beta<T>.Use", StringComparison.Ordinal) == true
            && f.ContractElement == "Touch");

        Assert.NotEqual(alphaCall.Properties["targetSymbolId"], betaCall.Properties["targetSymbolId"]);
        Assert.Equal(alphaCall.Properties["targetDeclarationSymbolId"], betaCall.Properties["targetDeclarationSymbolId"]);

        var alphaOnly = ReverseImpactTraversal.Analyze(scan.Facts, new ReverseImpactOptions(alphaCall.Properties["targetSymbolId"], MaxDepth: 2));
        Assert.Equal(ReverseImpactResolutions.Resolved, alphaOnly.Resolution);
        Assert.Contains(alphaOnly.Impacts, i => i.Symbol.DisplayName.Contains("Alpha<T>.Use", StringComparison.Ordinal));
        Assert.DoesNotContain(alphaOnly.Impacts, i => i.Symbol.DisplayName.Contains("Beta<T>.Use", StringComparison.Ordinal));

        var openAll = ReverseImpactTraversal.Analyze(scan.Facts, new ReverseImpactOptions(alphaCall.Properties["targetDeclarationSymbolId"], MaxDepth: 2));
        Assert.Equal(ReverseImpactResolutions.Resolved, openAll.Resolution);
        Assert.Contains(openAll.Impacts, i => i.Symbol.DisplayName.Contains("Alpha<T>.Use", StringComparison.Ordinal));
        Assert.Contains(openAll.Impacts, i => i.Symbol.DisplayName.Contains("Beta<T>.Use", StringComparison.Ordinal));
    }

    private static CSharpCompilation CreateCompilation(string source)
    {
        var trustedAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [];
        var references = trustedAssemblies
            .Where(path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "System.Collections.dll" or "netstandard.dll")
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "CSharpMemberIdentityFixture",
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Empty(errors);
        return compilation;
    }
}
