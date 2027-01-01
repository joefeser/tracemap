namespace TraceMap.Core;

public sealed record ProjectPurposeInput(
    string ProjectPath,
    string ProjectKind,
    bool HasExplicitIsTestProjectTrue = false,
    bool HasExplicitIsTestProjectFalse = false,
    bool HasImportedIsTestProjectTrue = false,
    bool HasImportedIsTestProjectFalse = false,
    bool HasConditionalIsTestProject = false,
    bool HasUnresolvedPurposeImports = false,
    bool HasDirectTestSdk = false,
    bool HasImportedTestSdk = false,
    bool HasConditionalTestSdk = false,
    bool HasTestFrameworkPackage = false);

public sealed record ProjectPurposeAssessment(
    string ProjectPath,
    string ProjectKind,
    string ProjectPurpose,
    string PurposeBasis,
    string ProductionHintEligibility,
    string EvidenceTier,
    bool HasConflict,
    bool HasUncertainty,
    IReadOnlyList<string> PurposeSignals,
    IReadOnlyList<string> GapKinds);

/// <summary>
/// Deterministically classifies project/module purpose and eligibility for scoped production
/// dependency hints. Preserves exact paths and case, compares case-insensitive whole-segment
/// hints against near misses and unmarked applications, separates explicit/imported/conditional
/// test flags from Test SDK and suffix hints, and fails closed on conflicts or uncertainty.
/// </summary>
public static class ProjectPurposeClassifier
{
    private static readonly HashSet<string> TestSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "tests", "testing", "spec", "specs", "unittests", "integrationtests", "functionaltests"
    };

    private static readonly HashSet<string> ExampleSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "example", "examples"
    };

    private static readonly HashSet<string> FixtureSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "fixture", "fixtures"
    };

    private static readonly HashSet<string> SampleSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "sample", "samples"
    };

    private static readonly HashSet<string> BenchmarkSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "benchmark", "benchmarks"
    };

    private static readonly string[] TestDotSuffixes =
    [
        ".tests", ".test", ".unittests", ".integrationtests", ".functionaltests", ".specs"
    ];

    public static ProjectPurposeAssessment Classify(ProjectPurposeInput input)
    {
        var signals = new SortedSet<string>(StringComparer.Ordinal);
        var gaps = new SortedSet<string>(StringComparer.Ordinal);

        if (input.HasExplicitIsTestProjectTrue) signals.Add("explicit-is-test-project-true");
        if (input.HasExplicitIsTestProjectFalse) signals.Add("explicit-is-test-project-false");
        if (input.HasImportedIsTestProjectTrue) signals.Add("imported-is-test-project-true");
        if (input.HasImportedIsTestProjectFalse) signals.Add("imported-is-test-project-false");
        if (input.HasConditionalIsTestProject) signals.Add("conditional-is-test-project");
        if (input.HasUnresolvedPurposeImports) signals.Add("unresolved-purpose-import");
        if (input.HasDirectTestSdk) signals.Add("test-sdk-package");
        if (input.HasImportedTestSdk) signals.Add("imported-test-sdk-package");
        if (input.HasConditionalTestSdk) signals.Add("conditional-test-sdk-package");
        if (input.HasTestFrameworkPackage) signals.Add("test-framework-package");

        var (pathTest, pathExample, pathFixture, pathSample, pathBenchmark, nameTestSuffix) = InspectPath(input.ProjectPath);
        if (pathTest) signals.Add("path-segment-test");
        if (pathExample) signals.Add("path-segment-example");
        if (pathFixture) signals.Add("path-segment-fixture");
        if (pathSample) signals.Add("path-segment-sample");
        if (pathBenchmark) signals.Add("path-segment-benchmark");
        if (nameTestSuffix) signals.Add("project-name-test-suffix");

        var hasDeclaredTrue = input.HasExplicitIsTestProjectTrue || input.HasImportedIsTestProjectTrue;
        var hasDeclaredFalse = input.HasExplicitIsTestProjectFalse || input.HasImportedIsTestProjectFalse;
        var hasTestEvidence = hasDeclaredTrue
            || input.HasDirectTestSdk
            || input.HasImportedTestSdk
            || input.HasTestFrameworkPackage
            || pathTest
            || nameTestSuffix;
        var hasNonProdPath = pathExample || pathFixture || pathSample || pathBenchmark;

        // Conflicting purpose signals: explicit/imported true vs false, or declared false alongside
        // test SDK/framework/suffix/path signals or non-production path segments.
        var hasConflict = (hasDeclaredTrue && hasDeclaredFalse)
            || (hasDeclaredFalse && (input.HasDirectTestSdk || input.HasImportedTestSdk || input.HasTestFrameworkPackage || pathTest || nameTestSuffix || hasNonProdPath));

        var hasUncertainty = input.HasConditionalIsTestProject
            || input.HasConditionalTestSdk
            || input.HasUnresolvedPurposeImports;

        if (hasConflict)
        {
            gaps.Add("project-purpose-conflicting");
            return new ProjectPurposeAssessment(
                input.ProjectPath,
                input.ProjectKind,
                "conflicting",
                "conflicting-signals",
                "ineligible-conflicting-purpose",
                EvidenceTiers.Tier4Unknown,
                HasConflict: true,
                HasUncertainty: hasUncertainty,
                signals.ToArray(),
                gaps.ToArray());
        }

        if (hasUncertainty)
        {
            gaps.Add("project-purpose-uncertain");
            return new ProjectPurposeAssessment(
                input.ProjectPath,
                input.ProjectKind,
                "uncertain",
                "conditional-or-unresolved-purpose",
                "ineligible-uncertain-purpose",
                EvidenceTiers.Tier4Unknown,
                HasConflict: false,
                HasUncertainty: true,
                signals.ToArray(),
                gaps.ToArray());
        }

        if (hasTestEvidence)
        {
            var (basis, tier) = input.HasExplicitIsTestProjectTrue
                ? ("explicit-is-test-project", EvidenceTiers.Tier2Structural)
                : input.HasImportedIsTestProjectTrue
                    ? ("imported-is-test-project", EvidenceTiers.Tier2Structural)
                    : input.HasDirectTestSdk || input.HasImportedTestSdk
                        ? ("test-sdk", EvidenceTiers.Tier2Structural)
                        : input.HasTestFrameworkPackage
                            ? ("test-framework-package", EvidenceTiers.Tier2Structural)
                            : nameTestSuffix
                                ? ("project-name-suffix", EvidenceTiers.Tier3SyntaxOrTextual)
                                : ("path-segment-hint", EvidenceTiers.Tier3SyntaxOrTextual);

            return new ProjectPurposeAssessment(
                input.ProjectPath,
                input.ProjectKind,
                "test",
                basis,
                "ineligible-test-project",
                tier,
                HasConflict: false,
                HasUncertainty: false,
                signals.ToArray(),
                gaps.ToArray());
        }

        if (hasNonProdPath)
        {
            var distinctKinds = new List<string>(4);
            if (pathExample) distinctKinds.Add("non-production-example");
            if (pathFixture) distinctKinds.Add("non-production-fixture");
            if (pathSample) distinctKinds.Add("non-production-sample");
            if (pathBenchmark) distinctKinds.Add("non-production-benchmark");
            var purpose = distinctKinds.Count == 1 ? distinctKinds[0] : "non-production-mixed";

            return new ProjectPurposeAssessment(
                input.ProjectPath,
                input.ProjectKind,
                purpose,
                "path-segment-hint",
                "ineligible-non-production-path",
                EvidenceTiers.Tier3SyntaxOrTextual,
                HasConflict: false,
                HasUncertainty: false,
                signals.ToArray(),
                gaps.ToArray());
        }

        if (hasDeclaredFalse)
        {
            return new ProjectPurposeAssessment(
                input.ProjectPath,
                input.ProjectKind,
                "non-test-declared",
                input.HasExplicitIsTestProjectFalse ? "explicit-is-test-project" : "imported-is-test-project",
                "eligible-when-owned",
                EvidenceTiers.Tier2Structural,
                HasConflict: false,
                HasUncertainty: false,
                signals.ToArray(),
                gaps.ToArray());
        }

        return new ProjectPurposeAssessment(
            input.ProjectPath,
            input.ProjectKind,
            "unmarked-application",
            "unmarked",
            "eligible-when-owned",
            EvidenceTiers.Tier2Structural,
            HasConflict: false,
            HasUncertainty: false,
            signals.ToArray(),
            gaps.ToArray());
    }

    private static (bool PathTest, bool PathExample, bool PathFixture, bool PathSample, bool PathBenchmark, bool NameTestSuffix)
        InspectPath(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var pathTest = false;
        var pathExample = false;
        var pathFixture = false;
        var pathSample = false;
        var pathBenchmark = false;

        // Inspect directory segments only for whole-segment path hints (keep exact case in output;
        // compare case-insensitively on exact whole segments so near misses like Contest/Latest/
        // Fixtureless/Sampler/Exemplar never match).
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var segment = segments[i];
            if (TestSegments.Contains(segment) || HasTestDotSuffix(segment))
                pathTest = true;
            if (ExampleSegments.Contains(segment))
                pathExample = true;
            if (FixtureSegments.Contains(segment))
                pathFixture = true;
            if (SampleSegments.Contains(segment))
                pathSample = true;
            if (BenchmarkSegments.Contains(segment))
                pathBenchmark = true;
        }

        var fileName = segments.Length > 0 ? segments[^1] : normalized;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var nameTestSuffix = HasTestDotSuffix(stem);
        return (pathTest, pathExample, pathFixture, pathSample, pathBenchmark, nameTestSuffix);
    }

    private static bool HasTestDotSuffix(string value)
    {
        foreach (var suffix in TestDotSuffixes)
        {
            if (value.Length > suffix.Length && value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
