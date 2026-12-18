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

    private static string Id(ISymbol symbol) => CSharpSymbolIdentityProvider.TryCreate(symbol)!.SymbolId;

    [Theory]
    [InlineData("RefShape")]
    [InlineData("GenericArity")]
    [InlineData("Pick")]
    [InlineData("Plain")]
    [InlineData("Modes")]
    [InlineData("I.Explicit")]
    public void Signatures_are_disjoint_and_repeatable_across_source_and_metadata(string name)
    {
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            metadataImportOptions: MetadataImportOptions.All);
        var core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        var source = CSharpCompilation.Create("Fixture", [CSharpSyntaxTree.ParseText(Code)], [core], options);
        using var image = new MemoryStream();
        var emitted = source.Emit(image);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        var reader = CSharpCompilation.Create("Reader", references:
            [core, MetadataReference.CreateFromImage(image.ToArray())], options: options);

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
            }
            return ids;
        }

        Assert.Equal(Collect(source), Collect(reader));
        Assert.Equal(Collect(source), Collect(source));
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
                WHERE f.role = 'target' AND f.symbol_id LIKE 'csharp method v2 %'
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
}
