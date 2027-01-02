using TraceMap.Core;
using TraceMap.Reporting;
using Xunit;

namespace TraceMap.Tests;

public sealed class MavenNonDirectPackageFilterTests
{
    [Fact]
    public void Excludes_managed_plugin_and_profile_maven_declarations_but_keeps_direct_and_legacy_rows()
    {
        static CombinedFactRow MavenRow(string? declarationRole)
        {
            var props = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["ecosystem"] = "maven",
                ["packageManager"] = "maven",
                ["packageName"] = "org.postgresql:postgresql",
                ["surfaceKind"] = "package-config",
            };
            if (declarationRole is not null)
            {
                props["declarationRole"] = declarationRole;
            }

            return new CombinedFactRow(
                "cf-1", "src-1", "jvm-app", "f-1", "scan-1", "repo", "abc123",
                FactTypes.PackageReferenced, "jvm.buildfile.v1", EvidenceTiers.Tier2Structural,
                "com.example:app", "org.postgresql:postgresql", null, "pom.xml", 10, 14,
                props, "jvm-buildfile/0.2.0", "BuildFileExtractor");
        }

        Assert.False(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("direct-dependency")));
        Assert.False(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow(null)));
        Assert.True(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("dependency-management")));
        Assert.True(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("bom-import")));
        Assert.True(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("plugin-dependency")));
        Assert.True(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("plugin-management-dependency")));
        Assert.True(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("profile-dependency")));
        Assert.True(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("profile-dependency-management")));
        Assert.True(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("profile-bom-import")));
        Assert.True(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("profile-plugin-dependency")));
        Assert.True(PackageDecisionCorrelationReporter.IsNonDirectMavenDeclaration(MavenRow("profile-plugin-management-dependency")));
    }
}
