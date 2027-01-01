using System.Text.Json;
using TraceMap.Combine;
using TraceMap.Core;
using TraceMap.Reporting;
using TraceMap.Storage;

namespace TraceMap.Tests;

public sealed class StaticProjectOwnershipAndAttributionTests
{
    private const string PortableDdl = """
        CREATE TABLE orders (
          id bigint,
          status text NOT NULL,
          total numeric(10,2)
        );
        CREATE INDEX orders_status_idx ON orders (status);
        """;

    private const string Npgsql = "    <PackageReference Include=\"Npgsql\" Version=\"9.0.3\" />";
    private const string NpgsqlEf = "    <PackageReference Include=\"Npgsql.EntityFrameworkCore.PostgreSQL\" Version=\"9.0.3\" />";
    private const string SqlClient = "    <PackageReference Include=\"Microsoft.Data.SqlClient\" Version=\"6.0.1\" />";
    private const string Sqlite = "    <PackageReference Include=\"Microsoft.Data.Sqlite\" Version=\"9.0.3\" />";
    private const string TestSdk = "    <PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.11.1\" />";

    [Theory]
    [InlineData("fx-01")]
    [InlineData("fx-02")]
    [InlineData("fx-03")]
    [InlineData("fx-05")]
    [InlineData("fx-06")]
    [InlineData("fx-07")]
    [InlineData("fx-08")]
    public void Paired_nearest_only_variant_keeps_ownership_unknown_and_withholds_dependency_hints(string fixture)
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        var sqlPaths = BuildFixture(repo.Path, fixture, explicitlyMapped: false);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var ownershipFacts = scan.Facts.Where(f => f.FactType == FactTypes.SqlFileOwnershipResolved).ToArray();
        var attributionFacts = scan.Facts.Where(f => f.FactType == FactTypes.SqlProviderAttributionResolved).ToArray();

        Assert.Equal(sqlPaths.Length, ownershipFacts.Length);
        Assert.Equal(sqlPaths.Length, attributionFacts.Length);
        Assert.All(ownershipFacts, fact =>
        {
            Assert.Equal(RuleIds.DatabaseSqlOwnership, fact.RuleId);
            Assert.Equal(EvidenceTiers.Tier4Unknown, fact.EvidenceTier);
            Assert.Equal("unowned", fact.Properties["ownershipStatus"]);
            Assert.Equal("unknown", fact.Properties["ownerProject"]);
            Assert.Equal("unknown", fact.Properties["migrationSetId"]);
        });
        Assert.All(attributionFacts, fact =>
        {
            Assert.Equal(RuleIds.DatabaseSqlProviderAttribution, fact.RuleId);
            Assert.Equal(EvidenceTiers.Tier4Unknown, fact.EvidenceTier);
            Assert.Equal("unowned", fact.Properties["ownershipStatus"]);
            Assert.Equal("unknown", fact.Properties["dependencyHintFamily"]);
            Assert.Equal("false", fact.Properties["useProven"]);
            Assert.Equal("false", fact.Properties["parserSwitchAllowed"]);
            Assert.Equal("unknown", fact.Properties["resolvedProviderFamily"]);
        });
        // Dependency hints and adjacency never switch the SQL parser.
        Assert.DoesNotContain(scan.Facts, fact => fact.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        Assert.Contains(scan.Facts, fact => fact.FactType == FactTypes.AnalysisGap
            && fact.RuleId == RuleIds.DatabaseSqlOwnershipGap
            && fact.Properties.GetValueOrDefault("gapKind") == "sql-ownership-unowned");
    }

    [Fact]
    public void FX01_explicitly_mapped_portable_create_with_npgsql_yields_scoped_tier2_hint_without_parser_switch()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFixture(repo.Path, "fx-01", explicitlyMapped: true);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var ownership = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved);
        var attribution = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved);

        Assert.Equal(EvidenceTiers.Tier2Structural, ownership.EvidenceTier);
        Assert.Equal("owned", ownership.Properties["ownershipStatus"]);
        Assert.Equal("Orders.Api/Orders.Api.csproj", ownership.Properties["ownerProject"]);
        Assert.Equal("orders-migrations", ownership.Properties["migrationSetId"]);
        Assert.Equal("explicit-mapping", ownership.Properties["ownershipBasis"]);

        Assert.Equal(EvidenceTiers.Tier2Structural, attribution.EvidenceTier);
        Assert.Equal("Orders.Api/Orders.Api.csproj", attribution.Properties["ownerProject"]);
        Assert.Equal("unknown", attribution.Properties["selectedIntentEngine"]);
        Assert.Equal("unknown", attribution.Properties["formatEngine"]);
        Assert.Equal("unknown", attribution.Properties["configuredFamily"]);
        Assert.Equal("postgresql", attribution.Properties["dependencyHintFamily"]);
        Assert.Equal("unique-unguarded-direct", attribution.Properties["dependencyHintStatus"]);
        Assert.Equal(EvidenceTiers.Tier2Structural, attribution.Properties["dependencyHintTier"]);
        Assert.Equal("false", attribution.Properties["useProven"]);
        Assert.Equal("false", attribution.Properties["parserSwitchAllowed"]);
        Assert.Equal("scoped-dependency-hint", attribution.Properties["resolvedProviderBasis"]);
        Assert.Equal("postgresql", attribution.Properties["resolvedProviderFamily"]);

        // Never switches the SQL parser: DDL remains neutral Sql*!
        Assert.DoesNotContain(scan.Facts, f => f.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlMigrationFileDeclared);
    }

    [Fact]
    public void FX02_cpm_pin_only_never_produces_a_dependency_hint_even_when_sql_file_is_owned()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFixture(repo.Path, "fx-02", explicitlyMapped: true);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var ownership = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved);
        var attribution = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved);

        Assert.Equal("owned", ownership.Properties["ownershipStatus"]);
        Assert.Equal("src/Orders.Api/Orders.Api.csproj", ownership.Properties["ownerProject"]);
        Assert.Equal("unknown", attribution.Properties["dependencyHintFamily"]);
        Assert.Equal("cpm-pin-only-not-direct", attribution.Properties["dependencyHintStatus"]);
        Assert.Equal("false", attribution.Properties["useProven"]);
        Assert.Equal("unknown", attribution.Properties["resolvedProviderFamily"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, attribution.EvidenceTier);
    }

    [Fact]
    public void FX03_multi_project_orders_postgres_and_reporting_sqlserver_stay_strictly_scoped_when_mapped()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFixture(repo.Path, "fx-03", explicitlyMapped: true);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var ordersAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Api/Migrations/001_init.sql");
        var reportingAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Reporting.Api/Migrations/001_init.sql");

        Assert.Equal("Orders.Api/Orders.Api.csproj", ordersAttr.Properties["ownerProject"]);
        Assert.Equal("postgresql", ordersAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("false", ordersAttr.Properties["useProven"]);

        Assert.Equal("Reporting.Api/Reporting.Api.csproj", reportingAttr.Properties["ownerProject"]);
        Assert.Equal("sqlserver", reportingAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("false", reportingAttr.Properties["useProven"]);
        Assert.DoesNotContain(scan.Facts, f => f.FactType.StartsWith("Postgres", StringComparison.Ordinal));
    }

    [Fact]
    public void FX04_unowned_root_db_migrations_remains_tier4_unknown_with_no_candidates()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "db/migrations/001_init.sql", PortableDdl);
        Write(repo.Path, "README.md", "# synthetic\n");

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var ownership = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved);
        var attribution = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved);

        Assert.Equal(EvidenceTiers.Tier4Unknown, ownership.EvidenceTier);
        Assert.Equal("unowned", ownership.Properties["ownershipStatus"]);
        Assert.Equal("unknown", ownership.Properties["ownerProject"]);
        Assert.Equal("unknown", attribution.Properties["dependencyHintFamily"]);
        Assert.Equal("unknown", attribution.Properties["resolvedProviderFamily"]);
        Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.DatabaseSqlOwnershipGap
            && f.Properties["gapKind"] == "sql-ownership-unowned");
    }

    [Fact]
    public void FX05_two_competing_database_families_in_same_project_stay_unknown_with_conflict_gap()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFixture(repo.Path, "fx-05", explicitlyMapped: true);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var ownership = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved);
        var attribution = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved);

        Assert.Equal("owned", ownership.Properties["ownershipStatus"]);
        Assert.Equal("unknown", attribution.Properties["dependencyHintFamily"]);
        Assert.Equal("conflicting-families", attribution.Properties["dependencyHintStatus"]);
        Assert.Equal("postgresql,sqlserver", attribution.Properties["conflictingDependencyFamilies"]);
        Assert.Equal("unknown", attribution.Properties["resolvedProviderFamily"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, attribution.EvidenceTier);
        Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.DatabaseSqlOwnershipGap
            && f.Properties["gapKind"] == "sql-attribution-conflicting-dependency-families");
    }

    [Fact]
    public void FX06_test_sqlite_sibling_cannot_attribute_main_project_or_establish_production_provider()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFixture(repo.Path, "fx-06", explicitlyMapped: true);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var mainAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "db/migrations/001_init.sql");
        var testAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Tests/Fixtures/001_test.sql");
        var testPurpose = Assert.Single(scan.Facts, f => f.FactType == FactTypes.ProjectPurposeDeclared
            && f.ProjectPath == "Orders.Tests/Orders.Tests.csproj");

        Assert.Equal("Orders.Api/Orders.Api.csproj", mainAttr.Properties["ownerProject"]);
        Assert.Equal("unknown", mainAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("none", mainAttr.Properties["dependencyHintStatus"]);

        Assert.Equal("test", testPurpose.Properties["projectPurpose"]);
        Assert.Equal("ineligible-test-project", testPurpose.Properties["productionHintEligibility"]);
        Assert.Equal("Orders.Tests/Orders.Tests.csproj", testAttr.Properties["ownerProject"]);
        Assert.Equal("unknown", testAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("ineligible-project-purpose", testAttr.Properties["dependencyHintStatus"]);
        Assert.Equal("unknown", testAttr.Properties["resolvedProviderFamily"]);
    }

    [Fact]
    public void FX07_conditional_itemgroup_and_conditional_package_reference_never_prove_ownership_or_hint()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFixture(repo.Path, "fx-07", explicitlyMapped: true);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var conditionalInclusionAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Api/Conditional/001_cond.sql");
        var conditionalInclusionOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "Orders.Api/Conditional/001_cond.sql");
        var mappedFileAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Api/Migrations/001_mapped.sql");

        // Conditional ItemGroup inclusion cannot prove ownership.
        Assert.Equal("unowned", conditionalInclusionOwn.Properties["ownershipStatus"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, conditionalInclusionOwn.EvidenceTier);
        Assert.Contains("guarded-project-inclusion", conditionalInclusionOwn.Properties["candidateReasons"]);
        Assert.Equal("unknown", conditionalInclusionAttr.Properties["dependencyHintFamily"]);

        // Explicitly mapped SQL file owned by a project with ONLY a conditional PackageReference gets no unguarded hint.
        Assert.Equal("owned", mappedFileAttr.Properties["ownershipStatus"]);
        Assert.Equal("unknown", mappedFileAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("guarded-only", mappedFileAttr.Properties["dependencyHintStatus"]);
        Assert.Equal("false", mappedFileAttr.Properties["useProven"]);
    }

    [Fact]
    public void FX08_update_only_items_and_packages_never_establish_inclusion_or_dependency_hint()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFixture(repo.Path, "fx-08", explicitlyMapped: true);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var updateOnlyFileOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "Orders.Api/Migrations/001_update_only.sql");
        var mappedFileAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Api/Migrations/002_mapped.sql");

        Assert.Equal("unowned", updateOnlyFileOwn.Properties["ownershipStatus"]);
        Assert.Contains("update-only-item", updateOnlyFileOwn.Properties["candidateReasons"]);
        Assert.Contains(scan.Facts, f => f.FactType == FactTypes.ProjectFileMembershipDeclared
            && f.Properties["itemOperation"] == "Update"
            && f.Properties["inclusionEligibility"] == "update-only");

        Assert.Equal("owned", mappedFileAttr.Properties["ownershipStatus"]);
        Assert.Equal("unknown", mappedFileAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("update-only", mappedFileAttr.Properties["dependencyHintStatus"]);
    }

    [Fact]
    public void FX09_explicit_postgresql_intent_wins_over_sqlserver_package_and_dsp_with_review_gap()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "Db/Orders.sqlproj", """
            <Project DefaultTargets="Build">
              <PropertyGroup>
                <DSP>Microsoft.Data.Tools.Schema.Sql.Sql160DatabaseSchemaProvider</DSP>
              </PropertyGroup>
              <ItemGroup>
                <Build Include="Tables/Orders.sql" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "Db/Tables/Orders.sql", "-- tracemap-sql-context: engine=postgresql\n" + PortableDdl);
        Write(repo.Path, "App/Orders.Api.csproj", Project(SqlClient, "<None Include=\"Scripts/001.sql\" />"));
        Write(repo.Path, "App/Scripts/001.sql", "-- tracemap-sql-context: engine=postgresql\n" + PortableDdl);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var sqlprojAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Db/Tables/Orders.sql");
        var appAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "App/Scripts/001.sql");

        // Valid explicit PostgreSQL intent wins over SQL Server DSP and keeps lower layers visible.
        Assert.Equal("owned", sqlprojAttr.Properties["ownershipStatus"]);
        Assert.Equal("postgresql", sqlprojAttr.Properties["selectedIntentEngine"]);
        Assert.Equal("declared", sqlprojAttr.Properties["selectedIntentStatus"]);
        Assert.Equal("sqlserver", sqlprojAttr.Properties["configuredFamily"]);
        Assert.Equal("dsp", sqlprojAttr.Properties["configuredFamilySource"]);
        Assert.Equal("postgresql", sqlprojAttr.Properties["resolvedProviderFamily"]);
        Assert.Equal("selected-intent", sqlprojAttr.Properties["resolvedProviderBasis"]);
        Assert.Equal("true", sqlprojAttr.Properties["lowerLayerDisagreement"]);

        // Valid explicit PostgreSQL intent wins over SQL Server PackageReference with review gap.
        Assert.Equal("postgresql", appAttr.Properties["selectedIntentEngine"]);
        Assert.Equal("sqlserver", appAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("postgresql", appAttr.Properties["resolvedProviderFamily"]);
        Assert.Equal("selected-intent", appAttr.Properties["resolvedProviderBasis"]);
        Assert.Equal("true", appAttr.Properties["lowerLayerDisagreement"]);

        Assert.Equal(2, scan.Facts.Count(f => f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.DatabaseSqlOwnershipGap
            && f.Properties["gapKind"] == "sql-attribution-intent-lower-layer-disagreement"));
    }

    [Fact]
    public void FX09_invalid_and_mutually_conflicting_declarations_stay_unknown_and_never_fall_through()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "Orders.Api/Orders.Api.csproj", Project(Npgsql,
            "<None Include=\"Scripts/001_invalid.sql\" />\n    <None Include=\"Scripts/002_conflict.sql\" />"));
        Write(repo.Path, "Orders.Api/Scripts/001_invalid.sql", "-- tracemap-sql-context: engine=sql-server\n" + PortableDdl);
        Write(repo.Path, "Orders.Api/Scripts/002_conflict.sql", "-- tracemap-sql-context: engine=postgresql\n" + PortableDdl);
        Write(repo.Path, "Orders.Api/Scripts/002_conflict.sql" + ProjectOwnershipExtractor.SidecarSuffix, """
            {
              "schemaVersion": "sql-ownership/v1",
              "ownerProject": "../Orders.Api.csproj",
              "engineFamily": "sqlserver"
            }
            """);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var invalidAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Api/Scripts/001_invalid.sql");
        var conflictAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Api/Scripts/002_conflict.sql");

        Assert.Equal("invalid", invalidAttr.Properties["selectedIntentStatus"]);
        Assert.Equal("unknown", invalidAttr.Properties["selectedIntentEngine"]);
        Assert.Equal("unknown", invalidAttr.Properties["resolvedProviderFamily"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, invalidAttr.EvidenceTier);

        Assert.Equal("conflicting", conflictAttr.Properties["selectedIntentStatus"]);
        Assert.Equal("unknown", conflictAttr.Properties["selectedIntentEngine"]);
        Assert.Equal("unknown", conflictAttr.Properties["resolvedProviderFamily"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, conflictAttr.EvidenceTier);
    }

    [Fact]
    public void FX10_invalid_sql_inputs_are_never_rescued_by_ownership_or_provider_hints()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "Orders.Api/Orders.Api.csproj", Project(Npgsql, """
                <None Include="Migrations/001_no_columns.sql" />
                <None Include="Migrations/002_without_rowid.sql" />
                <None Include="Migrations/003_bracket_tsql.sql" />
                <None Include="Migrations/004_mixed.sql" />
            """));
        Write(repo.Path, "Orders.Api/Migrations/001_no_columns.sql", "CREATE TABLE t;\n");
        Write(repo.Path, "Orders.Api/Migrations/002_without_rowid.sql", "CREATE TABLE t (id INTEGER PRIMARY KEY) WITHOUT ROWID;\n");
        Write(repo.Path, "Orders.Api/Migrations/003_bracket_tsql.sql", "CREATE TABLE [dbo].[Orders] ([Id] int);\n");
        Write(repo.Path, "Orders.Api/Migrations/004_mixed.sql", "CREATE TABLE good (id int);\nCREATE TABLE broken (id int\nCREATE TABLE [dbo].[Brackets] ([Id] int);\nALTER TABLE good ADD COLUMN amount int;\n");

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        Assert.DoesNotContain(scan.Facts, f => f.FactType.StartsWith("Postgres", StringComparison.Ordinal));
        // Only 004_mixed.sql has a recognized DDL file declaration.
        var ddlFile = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlMigrationFileDeclared);
        Assert.Equal("Orders.Api/Migrations/004_mixed.sql", ddlFile.Evidence.FilePath);

        foreach (var broken in new[]
                 {
                     "Orders.Api/Migrations/001_no_columns.sql",
                     "Orders.Api/Migrations/002_without_rowid.sql",
                     "Orders.Api/Migrations/003_bracket_tsql.sql"
                 })
        {
            var attr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
                && f.Evidence.FilePath == broken);
            Assert.Equal("owned", attr.Properties["ownershipStatus"]);
            Assert.Equal("failed-or-unsupported", attr.Properties["parseStatus"]);
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseSqlSchemaMigrationGap
                && f.Evidence.FilePath == broken
                && f.Properties["classification"] == "UnsupportedSchemaDdlShape");
        }

        // Conflict markers on 002_without_rowid and 003_bracket_tsql conflict with the Npgsql dependency hint -> stay unknown!
        var sqliteAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Api/Migrations/002_without_rowid.sql");
        Assert.Equal("unknown", sqliteAttr.Properties["resolvedProviderFamily"]);
        Assert.Equal("conflicting-inference", sqliteAttr.Properties["resolvedProviderBasis"]);
    }

    [Fact]
    public void FX13_module_local_resource_control_keeps_embedded_resources_scoped_and_siblings_unowned()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "Modules/Orders/Orders.csproj", Project(Npgsql,
            "    <EmbeddedResource Include=\"Resources/001_orders.sql\" />"));
        Write(repo.Path, "Modules/Orders/Resources/001_orders.sql", PortableDdl);
        Write(repo.Path, "Modules/Orders/Resources/002_unincluded_sibling.sql", PortableDdl);
        Write(repo.Path, "Modules/Reporting/Reporting.csproj", Project(SqlClient,
            "    <EmbeddedResource Include=\"Resources/001_reporting.sql\" />"));
        Write(repo.Path, "Modules/Reporting/Resources/001_reporting.sql", PortableDdl);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var ordersOwned = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "Modules/Orders/Resources/001_orders.sql");
        var siblingUnowned = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "Modules/Orders/Resources/002_unincluded_sibling.sql");
        var reportingOwned = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "Modules/Reporting/Resources/001_reporting.sql");

        Assert.Equal("owned", ordersOwned.Properties["ownershipStatus"]);
        Assert.Equal("module-local-resource", ordersOwned.Properties["ownershipBasis"]);
        Assert.Equal("Modules/Orders/Orders.csproj", ordersOwned.Properties["ownerProject"]);
        Assert.NotEqual(ordersOwned.Properties["migrationSetId"], reportingOwned.Properties["migrationSetId"]);

        Assert.Equal("unowned", siblingUnowned.Properties["ownershipStatus"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, siblingUnowned.EvidenceTier);
        Assert.Contains("Modules/Orders/Orders.csproj", siblingUnowned.Properties["candidateOwners"]);

        Assert.Equal("owned", reportingOwned.Properties["ownershipStatus"]);
        Assert.Equal("module-local-resource", reportingOwned.Properties["ownershipBasis"]);
        Assert.Equal("Modules/Reporting/Reporting.csproj", reportingOwned.Properties["ownerProject"]);
    }

    [Fact]
    public void Project_references_stay_separate_from_file_inclusion_and_preserve_linked_removed_excluded_competing_and_unresolved_paths()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "App.sln", """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Orders.Api", "src\Orders.Api\Orders.Api.csproj", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Orders.Data", "src\Orders.Data\Orders.Data.csproj", "{22222222-2222-2222-2222-222222222222}"
            EndProject
            """);
        Write(repo.Path, "src/Orders.Api/Orders.Api.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net8.0;net10.0</TargetFrameworks>
                <OutputType>Exe</OutputType>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="..\Orders.Data\Orders.Data.csproj" />
                <ProjectReference Include="..\..\outside\Missing.csproj" />
                <ProjectReference Include="..\..\..\outside\Escapes.csproj" />
                <PackageReference Include="Npgsql" Version="9.0.3" />
                <Content Include="..\..\shared\001_shared.sql" Link="Sql/001_shared.sql" />
                <Content Include="Sql\002_removed.sql" />
                <Content Remove="Sql\002_removed.sql" />
                <Content Include="Sql\003_excluded.sql" Exclude="Sql\003_excluded.sql" />
                <Content Include="$(DynamicSqlDir)\004.sql" />
              </ItemGroup>
              <ItemGroup Condition="'$(TargetFramework)' == 'net8.0'">
                <Content Include="Sql\005_tfm_only.sql" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "src/Orders.Data/Orders.Data.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <Content Include="..\..\shared\001_shared.sql" Link="Shared/001_shared.sql" />
                <Content Include="Sql\006_data_only.sql" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "src/Orders.Api/Program.cs", """
            public static class Startup { public static void Configure(dynamic b) { b.MigrationsAssembly("Orders.Data"); } }
            """);
        Write(repo.Path, "shared/001_shared.sql", PortableDdl);
        Write(repo.Path, "src/Orders.Api/Sql/002_removed.sql", PortableDdl);
        Write(repo.Path, "src/Orders.Api/Sql/003_excluded.sql", PortableDdl);
        Write(repo.Path, "src/Orders.Api/Sql/005_tfm_only.sql", PortableDdl);
        Write(repo.Path, "src/Orders.Data/Sql/006_data_only.sql", PortableDdl);
        Write(repo.Path, "src/Orders.Data/Sql/007_unowned_in_data.sql", PortableDdl);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        // Project-to-project references are separate from file inclusion.
        var resolvedRef = Assert.Single(scan.Facts, f => f.FactType == FactTypes.ProjectReferenceDeclared
            && f.Properties["referenceStatus"] == "resolved-in-repo");
        Assert.Equal(RuleIds.ProjectReference, resolvedRef.RuleId);
        Assert.Equal("src/Orders.Api/Orders.Api.csproj", resolvedRef.ProjectPath);
        Assert.Equal("src/Orders.Data/Orders.Data.csproj", resolvedRef.Properties["targetProjectPath"]);
        Assert.Equal("candidate-only", resolvedRef.Properties["ownershipImplication"]);

        var externalRef = Assert.Single(scan.Facts, f => f.FactType == FactTypes.ProjectReferenceDeclared
            && f.Properties["referenceStatus"] == "external-or-escapes-root");
        Assert.DoesNotContain("Escapes.csproj", JsonSerializer.Serialize(externalRef), StringComparison.Ordinal);
        var missingRef = Assert.Single(scan.Facts, f => f.FactType == FactTypes.ProjectReferenceDeclared
            && f.Properties["referenceStatus"] == "missing-in-repo");
        Assert.DoesNotContain("Missing.csproj", JsonSerializer.Serialize(missingRef), StringComparison.Ordinal);

        // Competing owners on shared linked script -> Tier4Unknown!
        var sharedOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "shared/001_shared.sql");
        Assert.Equal(EvidenceTiers.Tier4Unknown, sharedOwn.EvidenceTier);
        Assert.Equal("competing-owners", sharedOwn.Properties["ownershipStatus"]);
        Assert.Equal("src/Orders.Api/Orders.Api.csproj,src/Orders.Data/Orders.Data.csproj", sharedOwn.Properties["competingOwners"]);
        Assert.Equal(2, scan.Facts.Count(f => f.FactType == FactTypes.ProjectFileMembershipDeclared
            && f.Properties.GetValueOrDefault("targetFilePath") == "shared/001_shared.sql"
            && f.Properties.GetValueOrDefault("isLinkedFile") == "true"));

        // Removed, excluded, and TFM-guarded files are NOT owned.
        foreach (var path in new[]
                 {
                     "src/Orders.Api/Sql/002_removed.sql",
                     "src/Orders.Api/Sql/003_excluded.sql",
                     "src/Orders.Api/Sql/005_tfm_only.sql"
                 })
        {
            var own = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved && f.Evidence.FilePath == path);
            Assert.Equal("unowned", own.Properties["ownershipStatus"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, own.EvidenceTier);
        }

        // Unowned file in Orders.Data retains ALL candidate reasons (nearest-directory, solution, project-reference-edge, migrations-assembly-hint) without proving ownership.
        var unownedInData = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "src/Orders.Data/Sql/007_unowned_in_data.sql");
        Assert.Equal("unowned", unownedInData.Properties["ownershipStatus"]);
        Assert.Contains("nearest-directory", unownedInData.Properties["candidateReasons"]);
        Assert.Contains("solution-membership", unownedInData.Properties["candidateReasons"]);
        Assert.Contains("project-reference-edge", unownedInData.Properties["candidateReasons"]);
        Assert.Contains("migrations-assembly-hint", unownedInData.Properties["candidateReasons"]);

        // Literal unconditional inclusion in Orders.Data IS owned by Orders.Data (NOT by Orders.Api via ProjectReference!).
        var dataOwned = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "src/Orders.Data/Sql/006_data_only.sql");
        Assert.Equal("owned", dataOwned.Properties["ownershipStatus"]);
        Assert.Equal("src/Orders.Data/Orders.Data.csproj", dataOwned.Properties["ownerProject"]);
    }

    [Fact]
    public void FX06_extended_purpose_controls_distinguish_paths_near_misses_explicit_flags_sdk_suffix_and_conflicts()
    {
        // 12+ path controls with exact case preserved + near misses + unmarked application.
        var pathCases = new (string Path, string ExpectedPurpose, string ExpectedEligibility)[]
        {
            ("tests/Orders/Orders.csproj", "test", "ineligible-test-project"),
            ("Tests/Orders/Orders.csproj", "test", "ineligible-test-project"),
            ("Examples/Orders/Orders.csproj", "non-production-example", "ineligible-non-production-path"),
            ("eXaMpLeS/Orders/Orders.csproj", "non-production-example", "ineligible-non-production-path"),
            ("fixtures/Orders/Orders.csproj", "non-production-fixture", "ineligible-non-production-path"),
            ("Fixtures/Orders/Orders.csproj", "non-production-fixture", "ineligible-non-production-path"),
            ("Samples/Orders/Orders.csproj", "non-production-sample", "ineligible-non-production-path"),
            ("src/Api.Tests/Api.Tests.csproj", "test", "ineligible-test-project"),
            // Near misses and unmarked ordinary application MUST NOT trigger test/example/fixture/sample path hints:
            ("src/Contest/Contest.csproj", "unmarked-application", "eligible-when-owned"),
            ("src/Latest/Latest.csproj", "unmarked-application", "eligible-when-owned"),
            ("src/Fixtureless/Fixtureless.csproj", "unmarked-application", "eligible-when-owned"),
            ("src/Sampler/Sampler.csproj", "unmarked-application", "eligible-when-owned"),
            ("src/Exemplar/Exemplar.csproj", "unmarked-application", "eligible-when-owned"),
            ("src/Orders.Api/Orders.Api.csproj", "unmarked-application", "eligible-when-owned"),
        };

        foreach (var (path, expectedPurpose, expectedEligibility) in pathCases)
        {
            var result = ProjectPurposeClassifier.Classify(new ProjectPurposeInput(path, "csproj"));
            Assert.Equal(path, result.ProjectPath); // exact path & case preserved
            Assert.Equal(expectedPurpose, result.ProjectPurpose);
            Assert.Equal(expectedEligibility, result.ProductionHintEligibility);
        }

        // Separate explicit true, false, conditional, imported IsTestProject from Test SDK and suffix hints.
        var explicitTrue = ProjectPurposeClassifier.Classify(new ProjectPurposeInput("src/Orders.Api/Orders.Api.csproj", "csproj", HasExplicitIsTestProjectTrue: true));
        Assert.Equal("test", explicitTrue.ProjectPurpose);
        Assert.Equal("explicit-is-test-project", explicitTrue.PurposeBasis);
        Assert.Equal("ineligible-test-project", explicitTrue.ProductionHintEligibility);

        var explicitFalse = ProjectPurposeClassifier.Classify(new ProjectPurposeInput("src/Orders.Api/Orders.Api.csproj", "csproj", HasExplicitIsTestProjectFalse: true));
        Assert.Equal("non-test-declared", explicitFalse.ProjectPurpose);
        Assert.Equal("eligible-when-owned", explicitFalse.ProductionHintEligibility);

        var conditionalProp = ProjectPurposeClassifier.Classify(new ProjectPurposeInput("src/Orders.Api/Orders.Api.csproj", "csproj", HasConditionalIsTestProject: true));
        Assert.Equal("uncertain", conditionalProp.ProjectPurpose);
        Assert.Equal("ineligible-uncertain-purpose", conditionalProp.ProductionHintEligibility);
        Assert.True(conditionalProp.HasUncertainty);

        var importedTrue = ProjectPurposeClassifier.Classify(new ProjectPurposeInput("src/Orders.Api/Orders.Api.csproj", "csproj", HasImportedIsTestProjectTrue: true));
        Assert.Equal("test", importedTrue.ProjectPurpose);
        Assert.Equal("imported-is-test-project", importedTrue.PurposeBasis);

        var testSdkOnly = ProjectPurposeClassifier.Classify(new ProjectPurposeInput("src/Orders.Api/Orders.Api.csproj", "csproj", HasDirectTestSdk: true));
        Assert.Equal("test", testSdkOnly.ProjectPurpose);
        Assert.Equal("test-sdk", testSdkOnly.PurposeBasis);

        var suffixOnly = ProjectPurposeClassifier.Classify(new ProjectPurposeInput("src/Orders/Orders.IntegrationTests.csproj", "csproj"));
        Assert.Equal("test", suffixOnly.ProjectPurpose);
        Assert.Equal("project-name-suffix", suffixOnly.PurposeBasis);

        // Conflicting purpose signals (e.g. IsTestProject=false alongside Test SDK or tests/ segment) preserve ALL signals and fail closed!
        var conflict = ProjectPurposeClassifier.Classify(new ProjectPurposeInput(
            "tests/Orders/Orders.Tests.csproj", "csproj",
            HasExplicitIsTestProjectFalse: true,
            HasDirectTestSdk: true));
        Assert.Equal("conflicting", conflict.ProjectPurpose);
        Assert.True(conflict.HasConflict);
        Assert.Equal("ineligible-conflicting-purpose", conflict.ProductionHintEligibility);
        Assert.Contains("explicit-is-test-project-false", conflict.PurposeSignals);
        Assert.Contains("test-sdk-package", conflict.PurposeSignals);
        Assert.Contains("path-segment-test", conflict.PurposeSignals);
        Assert.Contains("project-name-test-suffix", conflict.PurposeSignals);
    }

    [Fact]
    public void FX06_cross_adapter_maven_and_python_respect_dependency_scope_include_roles_nested_modules_and_permutations()
    {
        var manifest = TestManifest("cross-adapter-1");
        CodeFact MavenPkg(string pomPath, string pkg, string role, string scope) =>
            FactFactory.Create(manifest, FactTypes.PackageReferenced, "jvm.buildfile.v1", EvidenceTiers.Tier2Structural,
                new EvidenceSpan(pomPath, 10, 12, null, "BuildFileExtractor", "jvm-buildfile/0.2.0"),
                projectPath: pomPath, targetSymbol: pkg,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ecosystem"] = "maven",
                    ["declarationRole"] = role,
                    ["dependencyScope"] = scope,
                    ["packageName"] = pkg
                });

        CodeFact PythonPkg(string reqPath, string pkg, string scope, string fileRole, string targetRole, string edgeKind) =>
            FactFactory.Create(manifest, FactTypes.PackageReferenced, "python.metadata.v1", EvidenceTiers.Tier2Structural,
                new EvidenceSpan(reqPath, 1, 1, null, "PythonMetadataExtractor", "python-metadata/0.2.0"),
                projectPath: reqPath, targetSymbol: pkg,
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["ecosystem"] = "pypi",
                    ["dependencyScope"] = scope,
                    ["requirementsFileRole"] = fileRole,
                    ["requirementsTargetRole"] = targetRole,
                    ["requirementsEdgeKind"] = edgeKind,
                    ["packageName"] = pkg
                });

        var modulesForward = new CrossAdapterModuleInput[]
        {
            new("maven", "modules/orders/pom.xml", "pom.xml",
                [
                    MavenPkg("modules/orders/pom.xml", "org.postgresql:postgresql", "direct-dependency", "compile"),
                    MavenPkg("modules/orders/pom.xml", "org.xerial:sqlite-jdbc", "direct-dependency", "test"),
                    MavenPkg("modules/orders/pom.xml", "com.microsoft.sqlserver:mssql-jdbc", "dependency-management", "compile")
                ],
                ["modules/orders/src/main/resources/db/migration/V1__init.sql"],
                ["db/unowned.sql"]),
            new("maven", "modules/orders/nested-tests/tests/pom.xml", "pom.xml",
                [MavenPkg("modules/orders/nested-tests/tests/pom.xml", "org.xerial:sqlite-jdbc", "direct-dependency", "compile")],
                ["modules/orders/nested-tests/tests/src/test/resources/V1__test.sql"],
                []),
            new("pypi", "services/billing/requirements.txt", "requirements",
                [
                    PythonPkg("services/billing/requirements.txt", "psycopg", "runtime", "conventional-runtime", "conventional-runtime", "standalone"),
                    PythonPkg("services/billing/requirements-test.txt", "aiosqlite", "test", "conventional-test", "conventional-test", "requirement-include")
                ],
                ["services/billing/migrations/001.sql"],
                [])
        };

        string[] sqlPaths =
        [
            "modules/orders/src/main/resources/db/migration/V1__init.sql",
            "modules/orders/nested-tests/tests/src/test/resources/V1__test.sql",
            "services/billing/migrations/001.sql",
            "db/unowned.sql"
        ];

        var forward = SqlProviderAttributionExtractor.EvaluateCrossAdapter(manifest, modulesForward, sqlPaths);
        var reversed = SqlProviderAttributionExtractor.EvaluateCrossAdapter(
            manifest,
            modulesForward.Reverse().ToArray(),
            sqlPaths.Reverse().ToArray());

        // Permutation invariance across modules & SQL file ordering!
        Assert.Equal(JsonSerializer.Serialize(forward), JsonSerializer.Serialize(reversed));

        // Maven orders module: test-scoped sqlite and dependencyManagement mssql are excluded, leaving unique unguarded compile-scoped postgresql!
        var ordersAttr = Assert.Single(forward, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "modules/orders/src/main/resources/db/migration/V1__init.sql");
        Assert.Equal("postgresql", ordersAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("false", ordersAttr.Properties["useProven"]);

        // Nested test module: ineligible purpose prevents test sqlite from establishing production provider!
        var nestedTestAttr = Assert.Single(forward, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "modules/orders/nested-tests/tests/src/test/resources/V1__test.sql");
        Assert.Equal("unknown", nestedTestAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("ineligible-project-purpose", nestedTestAttr.Properties["dependencyHintStatus"]);

        // Python billing service: test include role excluded; runtime psycopg remains unique unguarded hint!
        var pyAttr = Assert.Single(forward, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "services/billing/migrations/001.sql");
        Assert.Equal("postgresql", pyAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("false", pyAttr.Properties["useProven"]);

        // Unowned root script stays unowned even with normal application modules present!
        var unownedAttr = Assert.Single(forward, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "db/unowned.sql");
        Assert.Equal("unowned", unownedAttr.Properties["ownershipStatus"]);
        Assert.Equal("unknown", unownedAttr.Properties["dependencyHintFamily"]);
    }

    [Fact]
    public void Distinctive_file_evidence_stays_local_and_same_family_duplicates_are_permutation_invariant()
    {
        using var repoA = new TempDirectory();
        using var repoB = new TempDirectory();
        using var outA = new TempDirectory();
        using var outB = new TempDirectory();

        // Repo A: Npgsql then Npgsql.EntityFrameworkCore.PostgreSQL; distinctive syntax ONLY in 001.sql, portable in 002.sql.
        Write(repoA.Path, "Orders.Api/Orders.Api.csproj", Project(Npgsql + "\n" + NpgsqlEf,
            "    <None Include=\"Migrations/001_enum.sql\" />\n    <None Include=\"Migrations/002_portable.sql\" />"));
        Write(repoA.Path, "Orders.Api/Migrations/001_enum.sql", "CREATE TYPE mood AS ENUM ('sad', 'ok');\n");
        Write(repoA.Path, "Orders.Api/Migrations/002_portable.sql", PortableDdl);

        // Repo B: reversed package & item order!
        Write(repoB.Path, "Orders.Api/Orders.Api.csproj", Project(NpgsqlEf + "\n" + Npgsql,
            "    <None Include=\"Migrations/002_portable.sql\" />\n    <None Include=\"Migrations/001_enum.sql\" />"));
        Write(repoB.Path, "Orders.Api/Migrations/001_enum.sql", "CREATE TYPE mood AS ENUM ('sad', 'ok');\n");
        Write(repoB.Path, "Orders.Api/Migrations/002_portable.sql", PortableDdl);

        var scanA = ScanEngine.Scan(new ScanOptions(repoA.Path, outA.Path));
        var scanB = ScanEngine.Scan(new ScanOptions(repoB.Path, outB.Path));

        var attrA1 = Assert.Single(scanA.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved && f.Evidence.FilePath.EndsWith("001_enum.sql", StringComparison.Ordinal));
        var attrA2 = Assert.Single(scanA.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved && f.Evidence.FilePath.EndsWith("002_portable.sql", StringComparison.Ordinal));
        var attrB1 = Assert.Single(scanB.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved && f.Evidence.FilePath.EndsWith("001_enum.sql", StringComparison.Ordinal));
        var attrB2 = Assert.Single(scanB.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved && f.Evidence.FilePath.EndsWith("002_portable.sql", StringComparison.Ordinal));

        // Distinctive syntax remains strictly local to 001_enum.sql (Tier3SyntaxOrTextual) and NEVER leaks to 002_portable.sql!
        Assert.Equal("postgresql", attrA1.Properties["textualHintFamily"]);
        Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, attrA1.Properties["textualHintTier"]);
        Assert.Equal("unknown", attrA2.Properties["textualHintFamily"]);
        Assert.Equal("none", attrA2.Properties["textualHintTier"]);

        // Same-family duplicates collapse cleanly and identically regardless of declaration order.
        Assert.Equal("postgresql", attrA2.Properties["dependencyHintFamily"]);
        Assert.Equal("2", attrA2.Properties["sameFamilyPackageCount"]);
        Assert.Equal(attrA1.Properties["dependencyHintPackages"], attrB1.Properties["dependencyHintPackages"]);
        Assert.Equal(attrA2.Properties["migrationSetId"], attrB2.Properties["migrationSetId"]);
        Assert.Equal(attrA2.Properties["dependencyHintFamily"], attrB2.Properties["dependencyHintFamily"]);
    }

    [Fact]
    public async Task Legacy_and_mixed_version_indexes_preserve_original_rows_and_never_manufacture_ownership()
    {
        using var temp = new TempDirectory();
        using var currentRepo = new TempDirectory();
        using var currentOut = new TempDirectory();
        BuildFixture(currentRepo.Path, "fx-01", explicitlyMapped: true);

        var currentScan = ScanEngine.Scan(new ScanOptions(currentRepo.Path, currentOut.Path));
        var currentCommit = new string('1', 40);
        var currentManifest = currentScan.Manifest with { CommitSha = currentCommit };
        var currentFacts = currentScan.Facts.Select(f => f with { CommitSha = currentCommit }).ToArray();
        var currentIndex = Path.Combine(temp.Path, "current.sqlite");
        SqliteIndexWriter.Write(currentIndex, currentManifest, currentFacts);

        // Legacy index: pre-#1029 facts ONLY (no SqlFileOwnershipResolved / SqlProviderAttributionResolved).
        var legacyManifest = TestManifest("legacy-scan", "legacy-repo", new string('b', 40));
        var legacySqlHash = FactFactory.Hash("CREATE TABLE legacy_orders (id int);", 32);
        CodeFact[] legacyFacts =
        [
            FactFactory.Create(legacyManifest, FactTypes.ProjectDeclared, RuleIds.ProjectFile, EvidenceTiers.Tier2Structural,
                new EvidenceSpan("Orders.Api/Orders.Api.csproj", 1, 1, null, "ProjectFileExtractor", "project-file/0.4.2"),
                projectPath: "Orders.Api/Orders.Api.csproj",
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal) { ["path"] = "Orders.Api/Orders.Api.csproj" }),
            FactFactory.Create(legacyManifest, FactTypes.PackageReferenced, RuleIds.ProjectFile, EvidenceTiers.Tier2Structural,
                new EvidenceSpan("Orders.Api/Orders.Api.csproj", 5, 5, null, "ProjectFileExtractor", "project-file/0.4.2"),
                projectPath: "Orders.Api/Orders.Api.csproj", targetSymbol: "Npgsql",
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal) { ["ecosystem"] = "nuget", ["packageName"] = "Npgsql" }),
            FactFactory.Create(legacyManifest, FactTypes.PostgresMigrationFileDeclared, RuleIds.DatabasePostgresSchemaMigration, EvidenceTiers.Tier2Structural,
                new EvidenceSpan("Orders.Api/Migrations/001.sql", 1, 3, legacySqlHash, "PostgresSchemaMigrationExtractor", "postgres-schema-migration/0.5.0"),
                targetSymbol: "001.sql",
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal) { ["objectKind"] = "migration-file", ["coverageLabel"] = "bounded-static-evidence" }),
            FactFactory.Create(legacyManifest, FactTypes.PostgresSchemaTableDeclared, RuleIds.DatabasePostgresSchemaMigration, EvidenceTiers.Tier2Structural,
                new EvidenceSpan("Orders.Api/Migrations/001.sql", 1, 3, legacySqlHash, "PostgresSchemaMigrationExtractor", "postgres-schema-migration/0.5.0"),
                targetSymbol: "legacy_orders",
                properties: new SortedDictionary<string, string>(StringComparer.Ordinal) { ["objectKind"] = "table", ["operationKind"] = "create-table", ["tableName"] = "legacy_orders" })
        ];
        var legacyIndex = Path.Combine(temp.Path, "legacy.sqlite");
        SqliteIndexWriter.Write(legacyIndex, legacyManifest, legacyFacts);

        // Verified reader on legacy facts MUST NOT manufacture ownership!
        var legacySummaries = SqlProviderAttributionExtractor.ReadVerifiedOwnershipAndAttribution(legacyManifest, legacyFacts, out var legacyGaps);
        Assert.Empty(legacyGaps);
        Assert.DoesNotContain(legacySummaries, s => s.OwnershipStatus == "owned");

        // Tampered/mismatched provenance ownership row is rejected with a provenance gap!
        var badProvenance = FactFactory.Create(legacyManifest with { CommitSha = new string('c', 40) },
            FactTypes.SqlFileOwnershipResolved, RuleIds.DatabaseSqlOwnership, EvidenceTiers.Tier2Structural,
            new EvidenceSpan("Orders.Api/Migrations/001.sql", 1, 1, null, nameof(ProjectOwnershipExtractor), "project-ownership/0.0.1"),
            projectPath: "Orders.Api/Orders.Api.csproj",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["ownershipStatus"] = "owned",
                ["ownerProject"] = "Orders.Api/Orders.Api.csproj",
                ["migrationSetId"] = "fake"
            });
        var badSummaries = SqlProviderAttributionExtractor.ReadVerifiedOwnershipAndAttribution(legacyManifest, [.. legacyFacts, badProvenance], out var badGaps);
        Assert.Contains(badProvenance.FactId, badGaps);
        Assert.DoesNotContain(badSummaries, s => s.OwnershipStatus == "owned");

        // Mixed-version combined index in DatabaseDesignReviewReporter preserves original rows & hashes without fabricating legacy ownership.
        var combinedIndex = Path.Combine(temp.Path, "combined.sqlite");
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([currentIndex, legacyIndex], combinedIndex, ["current", "legacy"]));
        var report = await DatabaseDesignReviewReporter.BuildReportAsync(
            new DatabaseDesignReviewOptions(combinedIndex, Path.Combine(temp.Path, "review")));

        Assert.Contains(report.GlobalObjects, item => item.EvidenceKind == "sql-ownership"
            && item.Evidence.SourceLabel == "current"
            && item.Metadata.Any(m => m.Key == "ownershipStatus" && m.Value == "owned"));
        Assert.DoesNotContain(report.GlobalObjects, item => item.EvidenceKind == "sql-ownership"
            && item.Evidence.SourceLabel == "legacy");
        Assert.Contains(report.Tables, t => t.SourceLabel == "legacy" && t.TableName == "legacy_orders");

        // Report markdown includes deterministic static project ownership & SQL attribution section.
        var markdown = MarkdownReportWriter.Build(currentScan);
        Assert.Contains("## Static Project Ownership & SQL Attribution", markdown, StringComparison.Ordinal);
        Assert.Contains("Orders.Api/Orders.Api.csproj", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Determinism_versions_and_rule_catalog_are_registered_and_stable()
    {
        Assert.Equal("project-ownership/0.1.0", ScannerVersions.ProjectOwnershipExtractor);
        Assert.Equal("sql-provider-attribution/0.1.0", ScannerVersions.SqlProviderAttributionExtractor);

        var catalog = File.ReadAllText(Path.Combine(FindRepoRoot(), "rules", "rule-catalog.yml"));
        foreach (var rule in new[]
                 {
                     RuleIds.ProjectReference,
                     RuleIds.ProjectFileMembership,
                     RuleIds.ProjectPurpose,
                     RuleIds.ProjectOwnershipGap,
                     RuleIds.DatabaseSqlOwnership,
                     RuleIds.DatabaseSqlOwnershipGap,
                     RuleIds.DatabaseSqlProviderAttribution
                 })
        {
            Assert.Contains($"  - id: {rule}", catalog, StringComparison.Ordinal);
        }

        using var repo = new TempDirectory();
        using var out1 = new TempDirectory();
        using var out2 = new TempDirectory();
        BuildFixture(repo.Path, "fx-03", explicitlyMapped: true);

        var first = ScanEngine.Scan(new ScanOptions(repo.Path, out1.Path));
        var second = ScanEngine.Scan(new ScanOptions(repo.Path, out2.Path));

        Assert.Equal(first.Facts.Select(f => f.FactId), second.Facts.Select(f => f.FactId));
        Assert.Equal(JsonSerializer.Serialize(first.Facts), JsonSerializer.Serialize(second.Facts));
        Assert.Equal(MarkdownReportWriter.Build(first), MarkdownReportWriter.Build(second));
    }

    [Fact]
    public void VisualBasic_and_sqlproj_dsp_conditional_imports_and_no_repo_voting_are_enforced()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        // Three Npgsql projects (including VB with explicit IsTestProject=true) + one unowned script -> NO repository voting!
        Write(repo.Path, "Directory.Build.props", "<Project><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>");
        Write(repo.Path, "SvcA/SvcA.vbproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <IsTestProject>false</IsTestProject>
              </PropertyGroup>
              <Import Project="Extra.props" Condition="'$(Extra)' == 'true'" />
              <ItemGroup>
                <PackageReference Include="Npgsql" Version="9.0.3" />
                <None Include="Scripts/vb_owned.sql" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "SvcA/Extra.props", "<Project><ItemGroup><None Include=\"Scripts/from_cond_import.sql\" /></ItemGroup></Project>");
        Write(repo.Path, "SvcA/Scripts/vb_owned.sql", PortableDdl);
        Write(repo.Path, "SvcA/Scripts/from_cond_import.sql", PortableDdl);
        Write(repo.Path, "SvcB/SvcB.csproj", Project(Npgsql));
        Write(repo.Path, "SvcC/SvcC.csproj", Project(Npgsql));
        Write(repo.Path, "db/unowned.sql", PortableDdl);

        // .sqlproj with conditional DSP and PreDeploy + PostDeploy + Build + Build Remove
        Write(repo.Path, "Warehouse/Warehouse.sqlproj", """
            <Project DefaultTargets="Build">
              <PropertyGroup Condition="'$(Env)' == 'Prod'">
                <DSP>Microsoft.Data.Tools.Schema.Sql.Sql160DatabaseSchemaProvider</DSP>
              </PropertyGroup>
              <ItemGroup>
                <Build Include="Tables/Fact.sql" />
                <Build Include="Tables/Removed.sql" />
                <Build Remove="Tables/Removed.sql" />
                <PostDeploy Include="Scripts/Seed.sql" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "Warehouse/Tables/Fact.sql", PortableDdl);
        Write(repo.Path, "Warehouse/Tables/Removed.sql", PortableDdl);
        Write(repo.Path, "Warehouse/Scripts/Seed.sql", PortableDdl);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        // SvcA.vbproj has imported IsTestProject=true conflicting with explicit IsTestProject=false -> conflicting purpose -> ineligible!
        var vbPurpose = Assert.Single(scan.Facts, f => f.FactType == FactTypes.ProjectPurposeDeclared && f.ProjectPath == "SvcA/SvcA.vbproj");
        Assert.Equal("conflicting", vbPurpose.Properties["projectPurpose"]);
        Assert.Equal("ineligible-conflicting-purpose", vbPurpose.Properties["productionHintEligibility"]);
        var vbAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved && f.Evidence.FilePath == "SvcA/Scripts/vb_owned.sql");
        Assert.Equal("owned", vbAttr.Properties["ownershipStatus"]);
        Assert.Equal("unknown", vbAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("ineligible-project-purpose", vbAttr.Properties["dependencyHintStatus"]);

        // Conditional import item is guarded -> unowned!
        var condImportOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved && f.Evidence.FilePath == "SvcA/Scripts/from_cond_import.sql");
        Assert.Equal("unowned", condImportOwn.Properties["ownershipStatus"]);
        Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap && f.Properties.GetValueOrDefault("gapKind") == "project-conditional-import");

        // No repository voting despite 3 Npgsql projects!
        var unownedAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved && f.Evidence.FilePath == "db/unowned.sql");
        Assert.Equal("unowned", unownedAttr.Properties["ownershipStatus"]);
        Assert.Equal("unknown", unownedAttr.Properties["dependencyHintFamily"]);

        // Conditional .sqlproj DSP stays unknown with explicit gap; Fact.sql and Seed.sql are owned, Removed.sql is unowned!
        var sqlprojPurpose = Assert.Single(scan.Facts, f => f.FactType == FactTypes.ProjectPurposeDeclared && f.ProjectPath == "Warehouse/Warehouse.sqlproj");
        Assert.Equal("conditional", sqlprojPurpose.Properties["dspStatus"]);
        Assert.Equal("unknown", sqlprojPurpose.Properties["dspFamily"]);
        Assert.Equal("owned", Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved && f.Evidence.FilePath == "Warehouse/Tables/Fact.sql").Properties["ownershipStatus"]);
        Assert.Equal("owned", Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved && f.Evidence.FilePath == "Warehouse/Scripts/Seed.sql").Properties["ownershipStatus"]);
        Assert.Equal("unowned", Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved && f.Evidence.FilePath == "Warehouse/Tables/Removed.sql").Properties["ownershipStatus"]);
    }

    [Fact]
    public void Format_vs_dsp_conflict_and_invalid_ownership_manifests_fail_closed()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "Db/Orders.sqlproj", """
            <Project DefaultTargets="Build">
              <PropertyGroup>
                <DSP>Microsoft.Data.Tools.Schema.Sql.Sql160DatabaseSchemaProvider</DSP>
              </PropertyGroup>
              <ItemGroup>
                <Build Include="Tables/DumpConflict.sql" />
              </ItemGroup>
            </Project>
            """);
        // pg-dump format control inside a SQL Server DSP .sqlproj with NO explicit intent -> conflicting inference -> unknown!
        Write(repo.Path, "Db/Tables/DumpConflict.sql", "-- PostgreSQL database dump\n" + PortableDdl);

        // Invalid ownership manifest with duplicate JSON key must be rejected with explicit gap!
        Write(repo.Path, ProjectOwnershipExtractor.ManifestFileName,
            "{\"schemaVersion\":\"sql-ownership/v1\",\"schemaVersion\":\"sql-ownership/v1\",\"mappings\":[]}");

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var dumpAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Db/Tables/DumpConflict.sql");
        Assert.Equal("postgresql", dumpAttr.Properties["formatEngine"]);
        Assert.Equal("sqlserver", dumpAttr.Properties["configuredFamily"]);
        Assert.Equal("unknown", dumpAttr.Properties["resolvedProviderFamily"]);
        Assert.Equal("conflicting-inference", dumpAttr.Properties["resolvedProviderBasis"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, dumpAttr.EvidenceTier);
        Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.DatabaseSqlOwnershipGap
            && f.Properties["gapKind"] == "sql-ownership-mapping-invalid");
    }

    [Fact]
    public void Single_project_in_repo_and_startup_project_are_candidates_only()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "OnlyApp/OnlyApp.csproj", """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Npgsql" Version="9.0.3" /></ItemGroup>
            </Project>
            """);
        Write(repo.Path, "OnlyApp/db/001.sql", PortableDdl);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var own = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved);

        Assert.Equal("unowned", own.Properties["ownershipStatus"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, own.EvidenceTier);
        Assert.Contains("OnlyApp/OnlyApp.csproj", own.Properties["candidateOwners"]);
        Assert.Contains("single-project-in-repo", own.Properties["candidateReasons"]);
        Assert.Contains("nearest-directory", own.Properties["candidateReasons"]);
        Assert.Contains("startup-project", own.Properties["candidateReasons"]);
    }

    [Fact]
    public void Imported_props_items_resolve_relative_to_owning_project_while_keeping_imported_file_provenance()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "build/Common.props", """
            <Project>
              <ItemGroup>
                <ProjectReference Include="..\Shared\Shared.csproj" />
                <Content Include="Scripts/init.sql" />
                <Content Include="Scripts/excluded.sql" Exclude="Scripts/excluded.sql" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <Import Project="../build/Common.props" />
              <ItemGroup>
                <PackageReference Include="Npgsql" Version="9.0.3" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "Shared/Shared.csproj", Project(string.Empty));
        Write(repo.Path, "App/Scripts/init.sql", PortableDdl);
        Write(repo.Path, "App/Scripts/excluded.sql", PortableDdl);
        // Decoy file under build/Scripts must NOT be falsely owned by App/App.csproj!
        Write(repo.Path, "build/Scripts/init.sql", PortableDdl);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        // App/Scripts/init.sql IS owned by App/App.csproj, with evidence provenance on build/Common.props!
        var appOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "App/Scripts/init.sql");
        Assert.Equal("owned", appOwn.Properties["ownershipStatus"]);
        Assert.Equal("App/App.csproj", appOwn.Properties["ownerProject"]);
        var membership = Assert.Single(scan.Facts, f => f.FactType == FactTypes.ProjectFileMembershipDeclared
            && f.Properties.GetValueOrDefault("targetFilePath") == "App/Scripts/init.sql");
        Assert.Equal("build/Common.props", membership.Evidence.FilePath);
        Assert.Equal("App/App.csproj", membership.ProjectPath);

        // Decoy build/Scripts/init.sql stays unowned with no provider hint!
        var buildDecoyOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "build/Scripts/init.sql");
        Assert.Equal("unowned", buildDecoyOwn.Properties["ownershipStatus"]);
        var buildDecoyAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "build/Scripts/init.sql");
        Assert.Equal("unknown", buildDecoyAttr.Properties["dependencyHintFamily"]);

        // Excluded item in Common.props resolves against App/App.csproj and is excluded!
        var excludedOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "App/Scripts/excluded.sql");
        Assert.Equal("unowned", excludedOwn.Properties["ownershipStatus"]);

        // Imported ProjectReference resolves relative to App/App.csproj -> Shared/Shared.csproj, with provenance build/Common.props!
        var pref = Assert.Single(scan.Facts, f => f.FactType == FactTypes.ProjectReferenceDeclared
            && f.ProjectPath == "App/App.csproj");
        Assert.Equal("resolved-in-repo", pref.Properties["referenceStatus"]);
        Assert.Equal("Shared/Shared.csproj", pref.Properties["targetProjectPath"]);
        Assert.Equal("build/Common.props", pref.Evidence.FilePath);
    }

    [Fact]
    public void Wildcard_and_typed_removals_invalidate_matching_item_types_without_cancelling_other_item_types()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        Write(repo.Path, "Orders.Api/Orders.Api.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Npgsql" Version="9.0.3" />
                <ProjectReference Include="..\Data\Data.csproj" />
                <ProjectReference Remove="*" />
                <Content Include="Migrations/001_wildcard_removed.sql" />
                <Content Remove="Migrations/**/*" />
                <Content Include="Migrations/002_expr_removed.sql" />
                <Content Remove="$(RemovedItems)" />
                <EmbeddedResource Include="Migrations/004_resource_wildcard_removed.sql" />
                <EmbeddedResource Remove="Migrations/**/*" />
                <EmbeddedResource Include="Migrations/003_surviving_resource.sql" />
                <None Remove="Migrations/003_surviving_resource.sql" />
                <Content Remove="Migrations/**/*" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "Data/Data.csproj", Project(string.Empty));
        Write(repo.Path, "Orders.Api/Migrations/001_wildcard_removed.sql", PortableDdl);
        Write(repo.Path, "Orders.Api/Migrations/002_expr_removed.sql", PortableDdl);
        Write(repo.Path, "Orders.Api/Migrations/003_surviving_resource.sql", PortableDdl);
        Write(repo.Path, "Orders.Api/Migrations/004_resource_wildcard_removed.sql", PortableDdl);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        // 001 and 002: Content Remove with wildcard / expression (no ".sql" substring) invalidates Content Includes -> unowned!
        foreach (var removed in new[]
                 {
                     "Orders.Api/Migrations/001_wildcard_removed.sql",
                     "Orders.Api/Migrations/002_expr_removed.sql",
                     "Orders.Api/Migrations/004_resource_wildcard_removed.sql"
                 })
        {
            var own = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved && f.Evidence.FilePath == removed);
            Assert.Equal("unowned", own.Properties["ownershipStatus"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, own.EvidenceTier);
            var attr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved && f.Evidence.FilePath == removed);
            Assert.Equal("unknown", attr.Properties["dependencyHintFamily"]);
        }

        // 003: None Remove and Content Remove MUST NOT cancel EmbeddedResource Include -> stays owned with scoped hint!
        var survivingOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "Orders.Api/Migrations/003_surviving_resource.sql");
        Assert.Equal("owned", survivingOwn.Properties["ownershipStatus"]);
        Assert.Equal("module-local-resource", survivingOwn.Properties["ownershipBasis"]);
        Assert.Equal("Orders.Api/Orders.Api.csproj", survivingOwn.Properties["ownerProject"]);
        var survivingAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Api/Migrations/003_surviving_resource.sql");
        Assert.Equal("postgresql", survivingAttr.Properties["dependencyHintFamily"]);
        Assert.Equal("false", survivingAttr.Properties["useProven"]);

        // ProjectReference Include followed by wildcard ProjectReference Remove drops from Tier2Structural to Tier4Unknown!
        var pref = Assert.Single(scan.Facts, f => f.FactType == FactTypes.ProjectReferenceDeclared
            && f.Properties["referenceOperation"] == "Include");
        Assert.Equal(EvidenceTiers.Tier4Unknown, pref.EvidenceTier);
    }

    [Fact]
    public void Item_cap_truncation_and_unresolved_imports_fail_closed_and_never_promote_ownership()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();

        // Project 1: unconditional SQL include followed by >8,192 filler items and a late Build Remove beyond the cap.
        var filler = string.Join(';', Enumerable.Range(0, 8200).Select(i => $"t{i}.sql"));
        Write(repo.Path, "Truncated/Truncated.sqlproj", $"""
            <Project DefaultTargets="Build">
              <PropertyGroup>
                <DSP>Microsoft.Data.Tools.Schema.Sql.Sql160DatabaseSchemaProvider</DSP>
              </PropertyGroup>
              <ItemGroup>
                <Build Include="Tables/Orders.sql" />
                <Build Include="{filler}" />
                <Build Remove="Tables/Orders.sql" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "Truncated/Tables/Orders.sql", PortableDdl);

        // Project 2: unconditional SQL include alongside an unresolved <Import Project="$(MissingProps)" />.
        Write(repo.Path, "UnresolvedImport/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <Import Project="$(MissingProps)" />
              <ItemGroup>
                <PackageReference Include="Npgsql" Version="9.0.3" />
                <Content Include="Migrations/001.sql" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "UnresolvedImport/Migrations/001.sql", PortableDdl);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        // Truncated .sqlproj fails closed: ownership stays unowned, DSP stays conditional/unknown, item-limit gap recorded!
        var truncOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "Truncated/Tables/Orders.sql");
        Assert.Equal("unowned", truncOwn.Properties["ownershipStatus"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, truncOwn.EvidenceTier);
        Assert.Contains("guarded-project-inclusion", truncOwn.Properties["candidateReasons"]);
        Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.ProjectOwnershipGap
            && f.ProjectPath == "Truncated/Truncated.sqlproj"
            && f.Properties["gapKind"] == "project-item-limit-exceeded");
        var truncAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Truncated/Tables/Orders.sql");
        Assert.Equal("unknown", truncAttr.Properties["configuredFamily"]);
        Assert.Equal("unknown", truncAttr.Properties["resolvedProviderFamily"]);

        // Unresolved import fails closed: ownership stays unowned and no dependency hint attaches!
        var unresolvedOwn = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "UnresolvedImport/Migrations/001.sql");
        Assert.Equal("unowned", unresolvedOwn.Properties["ownershipStatus"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, unresolvedOwn.EvidenceTier);
        var unresolvedAttr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "UnresolvedImport/Migrations/001.sql");
        Assert.Equal("unknown", unresolvedAttr.Properties["dependencyHintFamily"]);
    }

    [Fact]
    public void Guarded_unresolved_import_and_truncated_inclusions_still_trigger_competing_owners_against_another_project()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();

        // Shared script 1: legacy sqlproj with unresolved import + unconditional csproj -> competing-owners!
        Write(repo.Path, "LegacyDb/LegacyDb.sqlproj", """
            <Project DefaultTargets="Build">
              <Import Project="$(SqlTargetsPath)" />
              <ItemGroup>
                <Build Include="../shared/001_unresolved_vs_clean.sql" />
              </ItemGroup>
            </Project>
            """);
        Write(repo.Path, "CleanApi/CleanApi.csproj", Project(Npgsql,
            "    <Content Include=\"../shared/001_unresolved_vs_clean.sql\" />\n" +
            "    <Content Include=\"../shared/002_cond_vs_clean.sql\" />\n" +
            "    <Content Include=\"../shared/003_trunc_vs_clean.sql\" />\n" +
            "    <Content Include=\"../shared/004_literal_excluded_vs_clean.sql\" />\n" +
            "    <Content Include=\"../shared/005_cond_then_removed_vs_clean.sql\" />\n" +
            "    <Content Include=\"../shared/006_target_include_vs_clean.sql\" />"));

        // Shared script 2: conditional ItemGroup inclusion in sibling csproj + unconditional CleanApi -> competing-owners!
        // Shared script 4: conditional Include with literal Exclude matching the same file -> MUST NOT block CleanApi!
        // Shared script 5: conditional Include followed by unconditional Remove -> MUST NOT block CleanApi!
        // Shared script 6: Target-scoped Include followed by top-level Remove -> Target runs AFTER evaluation Remove, MUST still block CleanApi!
        Write(repo.Path, "CondApi/CondApi.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <Target Name="AddSharedSql" Condition="'$(RunTarget)' == 'true'">
                <ItemGroup>
                  <Content Include="../shared/006_target_include_vs_clean.sql" />
                </ItemGroup>
              </Target>
              <ItemGroup Condition="'$(IncludeShared)' == 'true'">
                <Content Include="../shared/002_cond_vs_clean.sql" />
                <Content Include="../shared/004_literal_excluded_vs_clean.sql" Exclude="../shared/004_literal_excluded_vs_clean.sql" />
                <Content Include="../shared/005_cond_then_removed_vs_clean.sql" />
              </ItemGroup>
              <ItemGroup>
                <Content Remove="../shared/005_cond_then_removed_vs_clean.sql" />
                <Content Remove="../shared/006_target_include_vs_clean.sql" />
              </ItemGroup>
            </Project>
            """);

        // Shared script 3: item-cap truncated sqlproj + unconditional CleanApi -> competing-owners!
        var filler = string.Join(';', Enumerable.Range(0, 8200).Select(i => $"x{i}.sql"));
        Write(repo.Path, "TruncDb/TruncDb.sqlproj", $"""
            <Project DefaultTargets="Build">
              <ItemGroup>
                <Build Include="../shared/003_trunc_vs_clean.sql" />
                <Build Include="{filler}" />
              </ItemGroup>
            </Project>
            """);

        Write(repo.Path, "shared/001_unresolved_vs_clean.sql", PortableDdl);
        Write(repo.Path, "shared/002_cond_vs_clean.sql", PortableDdl);
        Write(repo.Path, "shared/003_trunc_vs_clean.sql", PortableDdl);
        Write(repo.Path, "shared/004_literal_excluded_vs_clean.sql", PortableDdl);
        Write(repo.Path, "shared/005_cond_then_removed_vs_clean.sql", PortableDdl);
        Write(repo.Path, "shared/006_target_include_vs_clean.sql", PortableDdl);

        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        foreach (var (path, expectedCompetitors) in new[]
                 {
                     ("shared/001_unresolved_vs_clean.sql", "CleanApi/CleanApi.csproj,LegacyDb/LegacyDb.sqlproj"),
                     ("shared/002_cond_vs_clean.sql", "CleanApi/CleanApi.csproj,CondApi/CondApi.csproj"),
                     ("shared/003_trunc_vs_clean.sql", "CleanApi/CleanApi.csproj,TruncDb/TruncDb.sqlproj"),
                     ("shared/006_target_include_vs_clean.sql", "CleanApi/CleanApi.csproj,CondApi/CondApi.csproj")
                 })
        {
            var own = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved && f.Evidence.FilePath == path);
            Assert.Equal("competing-owners", own.Properties["ownershipStatus"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, own.EvidenceTier);
            Assert.Equal(expectedCompetitors, own.Properties["competingOwners"]);
            var attr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved && f.Evidence.FilePath == path);
            Assert.Equal("unknown", attr.Properties["dependencyHintFamily"]);
            Assert.Equal("unknown", attr.Properties["resolvedProviderFamily"]);
        }

        // Literal-excluded guarded Include and unconditionally-removed guarded Include MUST NOT block CleanApi's sole ownership!
        foreach (var solePath in new[]
                 {
                     "shared/004_literal_excluded_vs_clean.sql",
                     "shared/005_cond_then_removed_vs_clean.sql"
                 })
        {
            var own = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved && f.Evidence.FilePath == solePath);
            Assert.Equal("owned", own.Properties["ownershipStatus"]);
            Assert.Equal(EvidenceTiers.Tier2Structural, own.EvidenceTier);
            Assert.Equal("CleanApi/CleanApi.csproj", own.Properties["ownerProject"]);
            var attr = Assert.Single(scan.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved && f.Evidence.FilePath == solePath);
            Assert.Equal("postgresql", attr.Properties["dependencyHintFamily"]);
            Assert.Equal("false", attr.Properties["useProven"]);
        }
    }

    private static string[] BuildFixture(string root, string name, bool explicitlyMapped)
    {
        switch (name)
        {
            case "fx-01":
                Write(root, "Orders.Api/Orders.Api.csproj", Project(Npgsql));
                Write(root, "db/migrations/001_init.sql", PortableDdl);
                if (explicitlyMapped)
                {
                    Write(root, ProjectOwnershipExtractor.ManifestFileName, """
                        {
                          "schemaVersion": "sql-ownership/v1",
                          "mappings": [
                            {
                              "ownerProject": "Orders.Api/Orders.Api.csproj",
                              "migrationSetId": "orders-migrations",
                              "sqlPaths": ["db/migrations/001_init.sql"]
                            }
                          ]
                        }
                        """);
                }
                return ["db/migrations/001_init.sql"];

            case "fx-02":
                // CPM pin only: Directory.Packages.props pins Npgsql, project has NO direct PackageReference!
                Write(root, "Directory.Packages.props",
                    "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup><PackageVersion Include=\"Npgsql\" Version=\"9.0.3\" /></ItemGroup></Project>");
                Write(root, "src/Orders.Api/Orders.Api.csproj", Project(string.Empty));
                Write(root, "src/Orders.Api/Migrations/001_init.sql", PortableDdl);
                if (explicitlyMapped)
                {
                    Write(root, ProjectOwnershipExtractor.ManifestFileName, """
                        {
                          "schemaVersion": "sql-ownership/v1",
                          "mappings": [
                            {
                              "ownerProject": "src/Orders.Api/Orders.Api.csproj",
                              "sqlDirectories": ["src/Orders.Api/Migrations"]
                            }
                          ]
                        }
                        """);
                }
                return ["src/Orders.Api/Migrations/001_init.sql"];

            case "fx-03":
                Write(root, "Orders.Api/Orders.Api.csproj", Project(Npgsql));
                Write(root, "Reporting.Api/Reporting.Api.csproj", Project(SqlClient));
                Write(root, "Orders.Api/Migrations/001_init.sql", PortableDdl);
                Write(root, "Reporting.Api/Migrations/001_init.sql", PortableDdl);
                if (explicitlyMapped)
                {
                    Write(root, ProjectOwnershipExtractor.ManifestFileName, """
                        {
                          "schemaVersion": "sql-ownership/v1",
                          "mappings": [
                            {
                              "ownerProject": "Orders.Api/Orders.Api.csproj",
                              "migrationSetId": "orders-migrations",
                              "sqlPaths": ["Orders.Api/Migrations/001_init.sql"]
                            },
                            {
                              "ownerProject": "Reporting.Api/Reporting.Api.csproj",
                              "migrationSetId": "reporting-migrations",
                              "sqlPaths": ["Reporting.Api/Migrations/001_init.sql"]
                            }
                          ]
                        }
                        """);
                }
                return ["Orders.Api/Migrations/001_init.sql", "Reporting.Api/Migrations/001_init.sql"];

            case "fx-05":
                Write(root, "Orders.Api/Orders.Api.csproj", Project(Npgsql + "\n" + SqlClient));
                Write(root, "Migrations/001_init.sql", PortableDdl);
                if (explicitlyMapped)
                {
                    Write(root, ProjectOwnershipExtractor.ManifestFileName, """
                        {
                          "schemaVersion": "sql-ownership/v1",
                          "mappings": [
                            {
                              "ownerProject": "Orders.Api/Orders.Api.csproj",
                              "sqlPaths": ["Migrations/001_init.sql"]
                            }
                          ]
                        }
                        """);
                }
                return ["Migrations/001_init.sql"];

            case "fx-06":
                Write(root, "Orders.Api/Orders.Api.csproj", Project(string.Empty));
                Write(root, "Orders.Tests/Orders.Tests.csproj", Project(TestSdk + "\n" + Sqlite, extraProps: "<IsTestProject>true</IsTestProject>"));
                Write(root, "db/migrations/001_init.sql", PortableDdl);
                if (explicitlyMapped)
                {
                    Write(root, "Orders.Tests/Fixtures/001_test.sql", PortableDdl);
                    Write(root, ProjectOwnershipExtractor.ManifestFileName, """
                        {
                          "schemaVersion": "sql-ownership/v1",
                          "mappings": [
                            {
                              "ownerProject": "Orders.Api/Orders.Api.csproj",
                              "sqlPaths": ["db/migrations/001_init.sql"]
                            },
                            {
                              "ownerProject": "Orders.Tests/Orders.Tests.csproj",
                              "sqlPaths": ["Orders.Tests/Fixtures/001_test.sql"]
                            }
                          ]
                        }
                        """);
                    return ["db/migrations/001_init.sql", "Orders.Tests/Fixtures/001_test.sql"];
                }
                return ["db/migrations/001_init.sql"];

            case "fx-07":
                Write(root, "Orders.Api/Orders.Api.csproj", """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                      <ItemGroup Condition="'$(UsePostgres)' == 'true'">
                        <PackageReference Include="Npgsql" Version="9.0.3" />
                        <None Include="Conditional/001_cond.sql" />
                      </ItemGroup>
                    </Project>
                    """);
                Write(root, "Orders.Api/Conditional/001_cond.sql", PortableDdl);
                Write(root, "Orders.Api/Migrations/001_mapped.sql", PortableDdl);
                if (explicitlyMapped)
                {
                    Write(root, ProjectOwnershipExtractor.ManifestFileName, """
                        {
                          "schemaVersion": "sql-ownership/v1",
                          "mappings": [
                            {
                              "ownerProject": "Orders.Api/Orders.Api.csproj",
                              "sqlPaths": ["Orders.Api/Migrations/001_mapped.sql"]
                            }
                          ]
                        }
                        """);
                }
                return ["Orders.Api/Conditional/001_cond.sql", "Orders.Api/Migrations/001_mapped.sql"];

            case "fx-08":
                Write(root, "Orders.Api/Orders.Api.csproj", """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
                      <ItemGroup>
                        <PackageReference Update="Npgsql" Version="9.0.3" />
                        <None Update="Migrations/001_update_only.sql" CopyToOutputDirectory="PreserveNewest" />
                      </ItemGroup>
                    </Project>
                    """);
                Write(root, "Orders.Api/Migrations/001_update_only.sql", PortableDdl);
                Write(root, "Orders.Api/Migrations/002_mapped.sql", PortableDdl);
                if (explicitlyMapped)
                {
                    Write(root, ProjectOwnershipExtractor.ManifestFileName, """
                        {
                          "schemaVersion": "sql-ownership/v1",
                          "mappings": [
                            {
                              "ownerProject": "Orders.Api/Orders.Api.csproj",
                              "sqlPaths": ["Orders.Api/Migrations/002_mapped.sql"]
                            }
                          ]
                        }
                        """);
                }
                return ["Orders.Api/Migrations/001_update_only.sql", "Orders.Api/Migrations/002_mapped.sql"];

            default:
                throw new ArgumentOutOfRangeException(nameof(name));
        }
    }

    private static string Project(string packages, string extraItems = "", string extraProps = "") =>
        $"<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><TargetFramework>net10.0</TargetFramework>{extraProps}</PropertyGroup>\n  <ItemGroup>\n{packages}\n{extraItems}\n  </ItemGroup>\n</Project>\n";

    private static ScanManifest TestManifest(string scanId, string repoName = "synthetic-ownership", string? commitSha = null) =>
        new(scanId, repoName, null, "test", commitSha ?? new string('a', 40), "test", DateTimeOffset.UnixEpoch,
            "Level3SyntaxAnalysis", "NotRun", [], [], [], []);

    private static void Write(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string FindRepoRoot()
    {
        var current = AppContext.BaseDirectory;
        while (!string.IsNullOrWhiteSpace(current))
        {
            if (File.Exists(Path.Combine(current, "rules", "rule-catalog.yml"))) return current;
            current = Directory.GetParent(current)?.FullName;
        }
        throw new DirectoryNotFoundException("Unable to find TraceMap repo root.");
    }
}
