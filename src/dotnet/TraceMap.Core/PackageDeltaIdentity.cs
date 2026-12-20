using System.Text.RegularExpressions;

namespace TraceMap.Core;

public enum PackageComparison { Different, Equal, Unresolved }

public static partial class PackageDeltaIdentity
{
    public const string Limitation = "Package identity requires a known ecosystem and a complete name. NuGet preserves punctuation, Python folds separator runs and Maven compares exact group and artifact only. Type and classifier are unverified.";

    [GeneratedRegex("[-_.]+", RegexOptions.NonBacktracking)]
    private static partial Regex PythonSeparator();

    [GeneratedRegex(@"\A(?:[A-Za-z0-9][A-Za-z0-9._-]*/)?[0-9][A-Za-z0-9._+-]*\z", RegexOptions.NonBacktracking)]
    private static partial Regex ExtractorVersionPattern();

    public static string? SafeExtractorVersion(string? value) =>
        value is { Length: <= 128 } && ExtractorVersionPattern().IsMatch(value) ? value : null;

    public static bool IsBuildOutput(IReadOnlyDictionary<string, string> properties) =>
        properties.GetValueOrDefault("evidenceSource") == "build-output"
        || properties.GetValueOrDefault("manifestKind") == "deps.json";

    public static string? Ecosystem(IReadOnlyDictionary<string, string> properties)
    {
        var ecosystem = properties.GetValueOrDefault("ecosystem");
        var alternative = properties.GetValueOrDefault("packageEcosystem");
        if (string.IsNullOrWhiteSpace(ecosystem))
            return alternative;
        return string.IsNullOrWhiteSpace(alternative) || ecosystem.Equals(alternative, StringComparison.OrdinalIgnoreCase)
            ? ecosystem : null;
    }

    public static bool IsComplete(string? ecosystem, string? name) =>
        !string.IsNullOrWhiteSpace(name) && ecosystem?.ToLowerInvariant() switch
        {
            "nuget" or "npm" or "python" or "swift" => true,
            "maven" or "gradle" => name.Split(':') is [var group, var artifact]
                && !string.IsNullOrWhiteSpace(group) && !string.IsNullOrWhiteSpace(artifact),
            _ => false
        };

    public static PackageComparison Compare(string? ecosystem, string? name, string? observedEcosystem, string? observedName)
    {
        if (!string.IsNullOrWhiteSpace(ecosystem) && !string.IsNullOrWhiteSpace(observedEcosystem)
            && !ecosystem.Equals(observedEcosystem, StringComparison.OrdinalIgnoreCase))
            return PackageComparison.Different;

        if (!IsComplete(ecosystem, name) || string.IsNullOrWhiteSpace(observedName))
            return PackageComparison.Unresolved;

        var incomplete = !IsComplete(observedEcosystem, observedName);
        if (incomplete && !string.IsNullOrWhiteSpace(observedEcosystem))
            return PackageComparison.Unresolved;

        var equal = ecosystem!.ToLowerInvariant() switch
        {
            "nuget" or "npm" => string.Equals(name, observedName, StringComparison.OrdinalIgnoreCase),
            "python" => string.Equals(PythonSeparator().Replace(name!, "-"),
                PythonSeparator().Replace(observedName!, "-"), StringComparison.OrdinalIgnoreCase),
            _ => name == observedName
        };
        if (!equal)
            return PackageComparison.Different;
        return incomplete ? PackageComparison.Unresolved : PackageComparison.Equal;
    }
}
