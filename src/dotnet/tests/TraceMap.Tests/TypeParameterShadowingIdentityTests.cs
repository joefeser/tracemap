using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.VisualBasic;
using TraceMap.Core;

namespace TraceMap.Tests;

public sealed class TypeParameterShadowingIdentityTests
{
    private const string CSharpFixture = """
        namespace Demo;

        public sealed class Wrapper<TItem>
        {
            public void Touch() { }
        }

        public sealed class Box<T>
        {
            public void M<T>(T value) { }
            public void M<U>(T value) { }

            public void OuterMethod<T>()
            {
                void Local<T>(T localValue) { _ = localValue; }
                Local<int>(1);
            }
        }

        public class Outer<T>
        {
            public void UseOuter(Wrapper<T> w) { w.Touch(); }

            public class Inner<T>
            {
                public void UseInner(Wrapper<T> w) { w.Touch(); }
            }
        }
        """;

    private const string VisualBasicFixture = """
        Namespace Demo
            Public Class Wrapper(Of TItem)
            End Class

            Public Class Box(Of T)
                Public Sub M(Of T)(value As T)
                End Sub

                Public Sub M(Of U)(value As T)
                End Sub
            End Class

            Public Class Outer(Of T)
                Public Sub UseOuter(w As Wrapper(Of T))
                End Sub

                Public Class Inner(Of T)
                    Public Sub UseInner(w As Wrapper(Of T))
                    End Sub
                End Class
            End Class
        End Namespace
        """;

    [Fact]
    public void CSharp_method_type_parameter_shadowing_enclosing_type_parameter_produces_distinct_ids()
    {
        var compilation = CreateCSharpCompilation(CSharpFixture);
        var box = compilation.GetTypeByMetadataName("Demo.Box`1")!;
        var methods = box.GetMembers("M").OfType<IMethodSymbol>().ToArray();
        Assert.Equal(2, methods.Length);

        var id1 = CSharpSymbolIdentityProvider.TryCreate(methods[0])!;
        var id2 = CSharpSymbolIdentityProvider.TryCreate(methods[1])!;

        Assert.NotEqual(id1.SymbolId, id2.SymbolId);
        var unescaped = new[] { Uri.UnescapeDataString(id1.SymbolId), Uri.UnescapeDataString(id2.SymbolId) };
        Assert.Contains(unescaped, s => s.Contains("typeParameter:method:0:T", StringComparison.Ordinal));
        Assert.Contains(unescaped, s => s.Contains("typeParameter:type:0:T", StringComparison.Ordinal));
    }

    [Fact]
    public void CSharp_nested_type_and_local_function_shadowed_type_parameters_use_cumulative_ordinals()
    {
        var compilation = CreateCSharpCompilation(CSharpFixture);
        var outer = compilation.GetTypeByMetadataName("Demo.Outer`1")!;
        var inner = outer.GetTypeMembers("Inner").Single();

        var outerParamType = outer.GetMembers("UseOuter").OfType<IMethodSymbol>().Single().Parameters[0].Type;
        var innerParamType = inner.GetMembers("UseInner").OfType<IMethodSymbol>().Single().Parameters[0].Type;

        var typeKeyMethod = typeof(CSharpSymbolIdentityProvider).GetMethod(
            "TypeKey",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
            [typeof(ITypeSymbol)])!;
        var outerKey = (string)typeKeyMethod.Invoke(null, [outerParamType])!;
        var innerKey = (string)typeKeyMethod.Invoke(null, [innerParamType])!;

        Assert.NotEqual(outerKey, innerKey);
        Assert.Contains("typeParameter:type:0:T", outerKey, StringComparison.Ordinal);
        Assert.Contains("typeParameter:type:1:T", innerKey, StringComparison.Ordinal);

        var ownerTypeKeyMethod = typeof(CSharpSymbolIdentityProvider).GetMethod(
            "TypeKey",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static,
            [typeof(ITypeSymbol), typeof(bool)])!;
        var outerOwnedKey = (string)ownerTypeKeyMethod.Invoke(null, [outerParamType, true])!;
        var innerOwnedKey = (string)ownerTypeKeyMethod.Invoke(null, [innerParamType, true])!;
        Assert.Contains("typeParameter:type:0:T@", outerOwnedKey, StringComparison.Ordinal);
        Assert.Contains("typeParameter:type:1:T@", innerOwnedKey, StringComparison.Ordinal);
        Assert.NotEqual(outerOwnedKey, innerOwnedKey);

        // Nested generic local function shadowing outer method type parameter
        var tree = compilation.SyntaxTrees.Single();
        var model = compilation.GetSemanticModel(tree);
        var localFnSyntax = tree.GetRoot().DescendantNodes().OfType<LocalFunctionStatementSyntax>().Single();
        var localFn = Assert.IsAssignableFrom<IMethodSymbol>(model.GetDeclaredSymbol(localFnSyntax));
        var outerMethod = Assert.IsAssignableFrom<IMethodSymbol>(localFn.ContainingSymbol);

        var outerMethodTpKey = (string)typeKeyMethod.Invoke(null, [outerMethod.TypeParameters[0]])!;
        var localFnTpKey = (string)typeKeyMethod.Invoke(null, [localFn.TypeParameters[0]])!;

        Assert.Equal("typeParameter:method:0:T", outerMethodTpKey);
        Assert.Equal("typeParameter:method:1:T", localFnTpKey);
    }

    [Fact]
    public void VisualBasic_shadowed_method_and_nested_type_parameters_produce_distinct_ids()
    {
        var compilation = CreateVisualBasicCompilation(VisualBasicFixture);
        var box = compilation.GetTypeByMetadataName("Demo.Box`1")!;
        var methods = box.GetMembers("M").OfType<IMethodSymbol>().ToArray();
        Assert.Equal(2, methods.Length);

        var id1 = VisualBasicSymbolIdentityProvider.TryCreate(methods[0])!;
        var id2 = VisualBasicSymbolIdentityProvider.TryCreate(methods[1])!;

        Assert.NotEqual(id1.SymbolId, id2.SymbolId);
        var unescaped = new[] { Uri.UnescapeDataString(id1.SymbolId), Uri.UnescapeDataString(id2.SymbolId) };
        Assert.Contains(unescaped, s => s.Contains("typeParameter:method:0:T", StringComparison.Ordinal));
        Assert.Contains(unescaped, s => s.Contains("typeParameter:type:0:T", StringComparison.Ordinal));

        var outer = compilation.GetTypeByMetadataName("Demo.Outer`1")!;
        var inner = outer.GetTypeMembers("Inner").Single();
        var typeKeyMethod = typeof(VisualBasicSymbolIdentityProvider).GetMethod("TypeKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var outerKey = (string)typeKeyMethod.Invoke(null, [outer.TypeParameters[0]])!;
        var innerKey = (string)typeKeyMethod.Invoke(null, [inner.TypeParameters[0]])!;

        Assert.Equal("typeParameter:type:0:T", outerKey);
        Assert.Equal("typeParameter:type:1:T", innerKey);
    }

    private static CSharpCompilation CreateCSharpCompilation(string source)
    {
        var trustedAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [];
        var references = trustedAssemblies
            .Where(path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "System.Collections.dll" or "netstandard.dll")
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray();

        var compilation = CSharpCompilation.Create(
            "TypeParameterShadowingCSharp",
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Empty(errors);
        return compilation;
    }

    private static VisualBasicCompilation CreateVisualBasicCompilation(string source)
    {
        var trustedAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))?
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries) ?? [];
        var references = trustedAssemblies
            .Where(path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "System.Collections.dll" or "netstandard.dll" or "Microsoft.VisualBasic.Core.dll")
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray();

        var compilation = VisualBasicCompilation.Create(
            "TypeParameterShadowingVb",
            [VisualBasicSyntaxTree.ParseText(source)],
            references,
            new VisualBasicCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.Empty(errors);
        return compilation;
    }
}
