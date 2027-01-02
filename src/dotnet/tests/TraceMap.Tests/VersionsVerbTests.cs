using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TraceMap.Cli;
using TraceMap.Core;
using Xunit;

namespace TraceMap.Tests;

// The versions verb's output IS the ua scan-cache key material — its contract is determinism,
// completeness, and self-verifying provenance (review: no checked-in test covered the output).
public class VersionsVerbTests
{
    private static (string Output, JsonDocument Doc) Run()
    {
        var writer = new StringWriter();
        Assert.Equal(0, Program.RunVersions(writer));
        var text = writer.ToString();
        return (text, JsonDocument.Parse(text));
    }

    [Fact]
    public void Output_is_deterministic()
    {
        var (first, _) = Run();
        var (second, _) = Run();
        Assert.Equal(first, second); // same process, same constants: byte-identical manifest
    }

    [Fact]
    public void Every_scanner_versions_constant_is_present_and_ordinal_sorted()
    {
        var (_, doc) = Run();
        var expected = typeof(ScannerVersions).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => f.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        var actual = doc.RootElement.EnumerateObject()
            .Select(p => p.Name)
            .Where(n => n is not ("generator" or "generatorSha256" or "setSha256"))
            .ToArray();
        Assert.Equal(expected, actual); // complete AND ordinal — the cache key never reorders silently
    }

    [Fact]
    public void SetSha256_matches_the_canonical_extractor_set()
    {
        var (text, doc) = Run();
        var fields = doc.RootElement.EnumerateObject().Select(p => p.Name)
            .Where(n => n is not ("generator" or "generatorSha256" or "setSha256"))
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(n => $"  \"{n}\": \"{doc.RootElement.GetProperty(n).GetString()}\"")
            .ToArray();
        var setJson = "{\n" + string.Join(",\n", fields) + "\n}";
        var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(setJson))).ToLowerInvariant();
        Assert.Equal(expected, doc.RootElement.GetProperty("setSha256").GetString());
        Assert.Contains("\"ci-workflow/", text); // the manifest carries the live extractor set
    }

    [Fact]
    public void Generator_provenance_hashes_the_actual_generator_binary_independently_of_setSha256()
    {
        var (_, doc) = Run();
        var generator = doc.RootElement.GetProperty("generator").GetString();
        Assert.Equal("tracemap-versions-manifest/1", generator);

        var cliPath = typeof(Program).Assembly.Location;
        var corePath = typeof(ScannerVersions).Assembly.Location;
        Assert.False(string.IsNullOrWhiteSpace(cliPath));
        Assert.False(string.IsNullOrWhiteSpace(corePath));
        Assert.True(File.Exists(cliPath));
        Assert.True(File.Exists(corePath));

        var cliBytes = File.ReadAllBytes(cliPath);
        var coreBytes = File.ReadAllBytes(corePath);
        var cliSha = Convert.ToHexString(SHA256.HashData(cliBytes)).ToLowerInvariant();
        var coreSha = Convert.ToHexString(SHA256.HashData(coreBytes)).ToLowerInvariant();
        var expectedBinaryHash = cliBytes.AsSpan().SequenceEqual(coreBytes)
            ? cliSha
            : Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes($"tracemap-versions-generator/v1\nTraceMap.Cli={cliSha}\nTraceMap.Core={coreSha}\n"))).ToLowerInvariant();
        var literalLabelHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(generator!))).ToLowerInvariant();

        var actualGeneratorSha256 = doc.RootElement.GetProperty("generatorSha256").GetString();
        var actualSetSha256 = doc.RootElement.GetProperty("setSha256").GetString();

        Assert.Equal(expectedBinaryHash, actualGeneratorSha256);
        Assert.Equal(Program.ComputeVersionsGeneratorSha256(), actualGeneratorSha256);
        Assert.NotEqual(cliSha, actualGeneratorSha256); // binds both TraceMap.Cli and TraceMap.Core in multi-DLL layouts
        Assert.NotEqual(literalLabelHash, actualGeneratorSha256);
        Assert.NotEqual(actualSetSha256, actualGeneratorSha256);

        // Generic dotnet muxer host must never substitute for unavailable assembly bytes.
        Assert.Throws<InvalidOperationException>(() => GeneratorBinaryIdentity.ReadBytes("", "", "/usr/share/dotnet/dotnet"));
    }

    [Fact] // review: a misspelled option must FAIL, never silently print the manifest (automation cannot detect typos)
    public static async Task Unexpected_arguments_fail_without_printing_the_manifest()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await TraceMapCommand.RunAsync(["versions", "--json"], output, error);
        Assert.Equal(1, exit);
        Assert.Equal("", output.ToString()); // nothing printed to stdout — no manifest for a bad invocation
        Assert.Contains("unsupported versions option", error.ToString(), StringComparison.Ordinal);
    }
}
