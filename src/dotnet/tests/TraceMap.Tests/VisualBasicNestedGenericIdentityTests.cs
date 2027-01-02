using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.Data.Sqlite;
using TraceMap.Core;
using TraceMap.Storage;

namespace TraceMap.Tests;

public sealed class VisualBasicNestedGenericIdentityTests
{
    private const string FixtureSource = """
        Imports System
        Imports System.Collections.Generic

        Namespace Demo
            Public Class Outer(Of T)
                Public Class Inner
                End Class

                Public Class InnerGeneric(Of U)
                End Class

                Public Event Changed(value As T)
            End Class

            Public Class Level1(Of T)
                Public Class Level2
                    Public Class Level3(Of U)
                        Public Class Leaf
                        End Class
                    End Class
                End Class
            End Class

            Public Class Consumer
                Public Sub TakeInner(item As Outer(Of Integer).Inner)
                End Sub

                Public Sub TakeInner(item As Outer(Of String).Inner)
                End Sub

                Public Sub TakeNestedGeneric(item As Outer(Of Integer).InnerGeneric(Of Boolean))
                End Sub

                Public Sub TakeNestedGeneric(item As Outer(Of String).InnerGeneric(Of Boolean))
                End Sub

                Public Sub TakeDeep(item As Level1(Of Integer).Level2.Level3(Of Boolean).Leaf)
                End Sub

                Public Sub TakeDeep(item As Level1(Of String).Level2.Level3(Of Boolean).Leaf)
                End Sub

                Public Sub TakeTupleNamed(item As Outer(Of (First As Integer, Second As String)).Inner)
                End Sub

                Public Sub TakeTupleUnnamed(item As Outer(Of (Integer, String)).Inner)
                End Sub

                Public Sub TakeTupleSwapped(item As Outer(Of (String, Integer)).Inner)
                End Sub

                Public Function TopLevelList(items As List(Of Integer)) As List(Of Integer)
                    Return items
                End Function

                Public Property IntInnerProp As Outer(Of Integer).Inner
                Public Property StrInnerProp As Outer(Of String).Inner

                Public IntInnerField As Outer(Of Integer).Inner
                Public StrInnerField As Outer(Of String).Inner

                Public Event IntInnerEvent As Action(Of Outer(Of Integer).Inner)
                Public Event StrInnerEvent As Action(Of Outer(Of String).Inner)

                Public Sub Caller(a As Outer(Of Integer).Inner, b As Outer(Of String).Inner)
                    TakeInner(a)
                    TakeInner(b)
                End Sub
            End Class

            Public Class OpenConsumer(Of T, U)
                Public Sub TakeOpen(item As Outer(Of T).InnerGeneric(Of U))
                End Sub
            End Class
        End Namespace
        """;

    [Fact]
    public void Nested_non_generic_type_in_generic_outer_preserves_enclosing_type_arguments()
    {
        var compilation = CreateCompilation(FixtureSource);
        var consumer = compilation.GetTypeByMetadataName("Demo.Consumer")!;
        var overloads = consumer.GetMembers("TakeInner").OfType<IMethodSymbol>().ToArray();
        Assert.Equal(2, overloads.Length);

        var firstId = VisualBasicSymbolIdentityProvider.TryCreate(overloads[0])!;
        var secondId = VisualBasicSymbolIdentityProvider.TryCreate(overloads[1])!;

        Assert.NotEqual(firstId.SymbolId, secondId.SymbolId);
        Assert.Contains("Outer`1", Uri.UnescapeDataString(firstId.SymbolId), StringComparison.Ordinal);
        Assert.Contains("Outer`1", Uri.UnescapeDataString(secondId.SymbolId), StringComparison.Ordinal);

        // Properties, fields, and events typed with Outer(Of Integer).Inner vs Outer(Of String).Inner
        var intProp = VisualBasicSymbolIdentityProvider.TryCreate(consumer.GetMembers("IntInnerProp").Single())!;
        var strProp = VisualBasicSymbolIdentityProvider.TryCreate(consumer.GetMembers("StrInnerProp").Single())!;
        Assert.Contains("Integer", Uri.UnescapeDataString(intProp.SymbolId), StringComparison.Ordinal);
        Assert.Contains("String", Uri.UnescapeDataString(strProp.SymbolId), StringComparison.Ordinal);

        var intField = VisualBasicSymbolIdentityProvider.TryCreate(consumer.GetMembers("IntInnerField").Single())!;
        var strField = VisualBasicSymbolIdentityProvider.TryCreate(consumer.GetMembers("StrInnerField").Single())!;
        Assert.Contains("Integer", Uri.UnescapeDataString(intField.SymbolId), StringComparison.Ordinal);
        Assert.Contains("String", Uri.UnescapeDataString(strField.SymbolId), StringComparison.Ordinal);

        var intEvent = VisualBasicSymbolIdentityProvider.TryCreate(consumer.GetMembers("IntInnerEvent").Single())!;
        var strEvent = VisualBasicSymbolIdentityProvider.TryCreate(consumer.GetMembers("StrInnerEvent").Single())!;
        Assert.Contains("Integer", Uri.UnescapeDataString(intEvent.SymbolId), StringComparison.Ordinal);
        Assert.Contains("String", Uri.UnescapeDataString(strEvent.SymbolId), StringComparison.Ordinal);
    }

    [Fact]
    public void Nested_generic_and_deeply_nested_types_preserve_enclosing_type_arguments()
    {
        var compilation = CreateCompilation(FixtureSource);
        var consumer = compilation.GetTypeByMetadataName("Demo.Consumer")!;

        var nestedGeneric = consumer.GetMembers("TakeNestedGeneric").OfType<IMethodSymbol>().ToArray();
        Assert.Equal(2, nestedGeneric.Length);
        var ng1 = VisualBasicSymbolIdentityProvider.TryCreate(nestedGeneric[0])!;
        var ng2 = VisualBasicSymbolIdentityProvider.TryCreate(nestedGeneric[1])!;
        Assert.NotEqual(ng1.SymbolId, ng2.SymbolId);

        var deep = consumer.GetMembers("TakeDeep").OfType<IMethodSymbol>().ToArray();
        Assert.Equal(2, deep.Length);
        var deep1 = VisualBasicSymbolIdentityProvider.TryCreate(deep[0])!;
        var deep2 = VisualBasicSymbolIdentityProvider.TryCreate(deep[1])!;
        Assert.NotEqual(deep1.SymbolId, deep2.SymbolId);
    }

    [Fact]
    public void Synthesized_vb_event_delegate_on_constructed_generic_type_preserves_enclosing_arguments()
    {
        var compilation = CreateCompilation(FixtureSource);
        var outerOpen = compilation.GetTypeByMetadataName("Demo.Outer`1")!;
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var strType = compilation.GetSpecialType(SpecialType.System_String);

        var intEvent = outerOpen.Construct(intType).GetMembers("Changed").OfType<IEventSymbol>().Single();
        var strEvent = outerOpen.Construct(strType).GetMembers("Changed").OfType<IEventSymbol>().Single();

        var intId = VisualBasicSymbolIdentityProvider.TryCreate(intEvent)!;
        var strId = VisualBasicSymbolIdentityProvider.TryCreate(strEvent)!;

        Assert.NotEqual(intId.SymbolId, strId.SymbolId);
    }

    [Fact]
    public void Tuple_inside_nested_generic_normalizes_element_names_and_distinguishes_order()
    {
        var compilation = CreateCompilation(FixtureSource);
        var consumer = compilation.GetTypeByMetadataName("Demo.Consumer")!;

        var namedParam = consumer.GetMembers("TakeTupleNamed").OfType<IMethodSymbol>().Single().Parameters[0];
        var unnamedParam = consumer.GetMembers("TakeTupleUnnamed").OfType<IMethodSymbol>().Single().Parameters[0];
        var swappedParam = consumer.GetMembers("TakeTupleSwapped").OfType<IMethodSymbol>().Single().Parameters[0];

        var namedTypeKey = ExtractParameterTypeSegment(VisualBasicSymbolIdentityProvider.TryCreate(namedParam)!.SymbolId);
        var unnamedTypeKey = ExtractParameterTypeSegment(VisualBasicSymbolIdentityProvider.TryCreate(unnamedParam)!.SymbolId);
        var swappedTypeKey = ExtractParameterTypeSegment(VisualBasicSymbolIdentityProvider.TryCreate(swappedParam)!.SymbolId);

        Assert.Equal(namedTypeKey, unnamedTypeKey);
        Assert.NotEqual(namedTypeKey, swappedTypeKey);
    }

    [Fact]
    public void Unbound_nested_generic_remains_distinct_from_open_and_closed_constructions()
    {
        var compilation = CreateCompilation(FixtureSource);
        var outerOpen = compilation.GetTypeByMetadataName("Demo.Outer`1")!;
        var innerGenericOpen = outerOpen.GetTypeMembers("InnerGeneric").Single();
        var intType = compilation.GetSpecialType(SpecialType.System_Int32);
        var boolType = compilation.GetSpecialType(SpecialType.System_Boolean);

        var closed = outerOpen.Construct(intType).GetTypeMembers("InnerGeneric").Single().Construct(boolType);
        var unbound = innerGenericOpen.ConstructUnboundGenericType();

        var consumer = compilation.GetTypeByMetadataName("Demo.Consumer")!;
        var openConsumer = compilation.GetTypeByMetadataName("Demo.OpenConsumer`2")!;
        var openMethodParamType = openConsumer.GetMembers("TakeOpen").OfType<IMethodSymbol>().Single().Parameters[0].Type;

        // Compare via parameter IDs on synthetic/resolved types using a small VB helper compilation
        var probe = CreateCompilation("""
            Imports System
            Namespace Demo
                Public Class Outer(Of T)
                    Public Class InnerGeneric(Of U)
                    End Class
                End Class
                Public Class Probe
                    Public Function F1(x As Outer(Of Integer).InnerGeneric(Of Boolean)) As Type
                        Return GetType(Outer(Of ).InnerGeneric(Of ))
                    End Function
                End Class
            End Namespace
            """);
        var tree = probe.SyntaxTrees.Single();
        var model = probe.GetSemanticModel(tree);
        var getTypeExpr = tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.VisualBasic.Syntax.GetTypeExpressionSyntax>().Single();
        var unboundType = Assert.IsAssignableFrom<INamedTypeSymbol>(model.GetTypeInfo(getTypeExpr.Type).Type);
        Assert.True(unboundType.IsUnboundGenericType);
        Assert.True(unbound.IsUnboundGenericType);
        Assert.False(closed.IsUnboundGenericType);

        // Verify via VisualBasicSymbolIdentityProvider using a method returning/taking each type through reflection/direct comparison
        var closedMethod = consumer.GetMembers("TakeNestedGeneric").OfType<IMethodSymbol>().First();
        var openMethod = openConsumer.GetMembers("TakeOpen").OfType<IMethodSymbol>().Single();
        var closedId = VisualBasicSymbolIdentityProvider.TryCreate(closedMethod)!.SymbolId;
        var openId = VisualBasicSymbolIdentityProvider.TryCreate(openMethod)!.SymbolId;

        Assert.NotEqual(closedId, openId);
        Assert.NotEqual(openMethodParamType, closed);
        // Verify unbound generic TypeKey differs from open and closed via local/parameter-like check
        var typeKeyMethod = typeof(VisualBasicSymbolIdentityProvider).GetMethod("TypeKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(typeKeyMethod);
        var closedKey = (string)typeKeyMethod!.Invoke(null, [closed])!;
        var openKey = (string)typeKeyMethod.Invoke(null, [openMethodParamType])!;
        var unboundKey = (string)typeKeyMethod.Invoke(null, [unboundType])!;

        Assert.NotEqual(closedKey, openKey);
        Assert.NotEqual(closedKey, unboundKey);
        Assert.NotEqual(openKey, unboundKey);
    }

    [Fact]
    public void Top_level_generic_type_key_preserves_backward_compatible_format()
    {
        var compilation = CreateCompilation(FixtureSource);
        var consumer = compilation.GetTypeByMetadataName("Demo.Consumer")!;
        var method = consumer.GetMembers("TopLevelList").OfType<IMethodSymbol>().Single();

        var identity = VisualBasicSymbolIdentityProvider.TryCreate(method)!;
        var unescaped = Uri.UnescapeDataString(identity.SymbolId);

        Assert.Contains("System.Collections.Generic.List(Of T)<", unescaped, StringComparison.Ordinal);
        Assert.DoesNotContain("List`1<", unescaped, StringComparison.Ordinal);
    }

    [Fact]
    public void Scan_emits_distinct_method_and_call_identities_for_nested_generic_overloads_deterministically()
    {
        using var temp = new TempDirectory();
        var repo = Directory.CreateDirectory(Path.Combine(temp.Path, "repo")).FullName;
        File.WriteAllText(
            Path.Combine(repo, "Sample.vbproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(repo, "Sample.vb"), FixtureSource);

        var out1 = Path.Combine(temp.Path, "out1");
        var out2 = Path.Combine(temp.Path, "out2");
        var first = ScanEngine.Scan(new ScanOptions(repo, out1, Restore: true));
        var second = ScanEngine.Scan(new ScanOptions(repo, out2, Restore: true));

        var declared = first.Facts
            .Where(f => f.FactType == FactTypes.MethodDeclared && f.ContractElement == "TakeInner")
            .Select(f => f.Properties["targetSymbolId"])
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(2, declared.Length);
        Assert.Equal(2, declared.Distinct(StringComparer.Ordinal).Count());

        var called = first.Facts
            .Where(f => f.FactType == FactTypes.CallEdge && f.ContractElement == "TakeInner")
            .Select(f => f.Properties["targetSymbolId"])
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(2, called.Length);
        Assert.Equal(declared, called);

        var declaredSecond = second.Facts
            .Where(f => f.FactType == FactTypes.MethodDeclared && f.ContractElement == "TakeInner")
            .Select(f => f.Properties["targetSymbolId"])
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(declared, declaredSecond);

        var indexPath = Path.Combine(out1, "index.sqlite");
        SqliteIndexWriter.Write(indexPath, first.Manifest, first.Facts);
        using var connection = new SqliteConnection($"Data Source={indexPath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from symbols where symbol_kind = 'Method' and display_name like '%Consumer.TakeInner(%';";
        Assert.Equal(2L, Convert.ToInt64(command.ExecuteScalar()));
    }

    private static string ExtractParameterTypeSegment(string parameterSymbolId)
    {
        var lastColon = parameterSymbolId.LastIndexOf(':');
        Assert.True(lastColon > 0);
        return Uri.UnescapeDataString(parameterSymbolId[(lastColon + 1)..]);
    }

    private static VisualBasicCompilation CreateCompilation(string source)
    {
        var trustedAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [];
        var references = trustedAssemblies
            .Where(path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "System.Collections.dll" or "netstandard.dll" or "Microsoft.VisualBasic.Core.dll")
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray();

        var compilation = VisualBasicCompilation.Create(
            "VbNestedGenericFixture",
            [VisualBasicSyntaxTree.ParseText(source)],
            references,
            new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Empty(errors);
        return compilation;
    }
}
