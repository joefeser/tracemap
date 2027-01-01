using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using TraceMap.Combine;
using TraceMap.Core;
using TraceMap.Reporting;
using TraceMap.Storage;

namespace TraceMap.Tests;

public sealed class EfCoreMigrationContextProviderTests
{
    private const string SecretSentinel = "TOP_SECRET_SENTINEL_1030_DO_NOT_LEAK";
    private const string ConnectionStringWithSecret = $"Host=prod.internal;Database=orders;Username=sa;Password={SecretSentinel}";

    private static readonly Lazy<ImmutableArray<MetadataReference>> PlatformReferenceCache =
        new(CreatePlatformReferences);

    private static readonly Lazy<IReadOnlyDictionary<string, byte[]>> ProviderStubBytesCache =
        new(CreateProviderStubAssemblies);

    [Fact]
    public void FX11_end_to_end_admitted_chain_resolves_partial_designer_migration_and_never_attaches_loose_sql()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFx11Repo(repo.Path, includeLooseSql: true);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        Assert.Equal("Succeeded", result.Manifest.BuildStatus);
        var migrationDecl = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationDeclared
            && f.Evidence.FilePath == "Orders.Migrations/Init.cs");
        Assert.Equal(EvidenceTiers.Tier1Semantic, migrationDecl.EvidenceTier);
        Assert.Equal("unknown", migrationDecl.Properties["providerScope"]);

        var contextLink = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationContextLinked);
        Assert.Equal(RuleIds.DatabaseFrameworkMigrationContextLink, contextLink.RuleId);
        Assert.Equal(EvidenceTiers.Tier1Semantic, contextLink.EvidenceTier);
        Assert.Equal("Orders.Migrations/Init.Designer.cs", contextLink.Evidence.FilePath);
        Assert.Equal("true", contextLink.Properties["isPartialDesignerDeclaration"]);
        Assert.Equal("Orders.Migrations", contextLink.Properties["migrationAssemblyName"]);
        Assert.Equal("false", contextLink.Properties["runtimeUseProven"]);
        Assert.Null(contextLink.Evidence.SnippetHash);

        var providerConfig = Assert.Single(result.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
        Assert.Equal(RuleIds.DatabaseEfCoreProviderConfig, providerConfig.RuleId);
        Assert.Equal(EvidenceTiers.Tier1Semantic, providerConfig.EvidenceTier);
        Assert.Equal("postgresql", providerConfig.Properties["providerFamily"]);
        Assert.Equal("UseNpgsql", providerConfig.Properties["providerMethodName"]);
        Assert.Equal("Orders.Migrations", providerConfig.Properties["migrationsAssembly"]);
        Assert.Equal("literal", providerConfig.Properties["migrationsAssemblyStatus"]);
        Assert.Equal("di-add-dbcontext", providerConfig.Properties["configurationKind"]);
        Assert.Equal("runtime", providerConfig.Properties["configurationSurface"]);
        Assert.Equal("false", providerConfig.Properties["runtimeUseProven"]);
        Assert.Equal(contextLink.Properties["contextTypeSymbolId"], providerConfig.Properties["contextTypeSymbolId"]);
        Assert.Null(providerConfig.Evidence.SnippetHash);

        var projectRef = Assert.Single(result.Facts, f => f.FactType == FactTypes.ProjectReferenceDeclared
            && f.ProjectPath == "Orders.Api/Orders.Api.csproj"
            && f.Properties.GetValueOrDefault("targetProjectPath") == "Orders.Migrations/Orders.Migrations.csproj");
        Assert.Equal(EvidenceTiers.Tier2Structural, projectRef.EvidenceTier);

        var resolved = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
        Assert.Equal(RuleIds.DatabaseFrameworkMigrationProviderScope, resolved.RuleId);
        Assert.Equal(EvidenceTiers.Tier2Structural, resolved.EvidenceTier);
        Assert.Equal("postgresql", resolved.Properties["providerScope"]);
        Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        Assert.Equal("false", resolved.Properties["runtimeUseProven"]);
        Assert.Equal(EvidenceTiers.Tier1Semantic, resolved.Properties["migrationBindingTier"]);
        Assert.Equal(EvidenceTiers.Tier1Semantic, resolved.Properties["contextBindingTier"]);
        Assert.Equal(EvidenceTiers.Tier1Semantic, resolved.Properties["providerBindingTier"]);
        Assert.Equal(EvidenceTiers.Tier2Structural, resolved.Properties["projectLinkTier"]);
        Assert.Equal("Orders.Migrations", resolved.Properties["migrationsAssembly"]);

        // Loose .sql file in Orders.Migrations MUST remain unowned and unknown (never attached on assembly name alone).
        var sqlOwn = Assert.Single(result.Facts, f => f.FactType == FactTypes.SqlFileOwnershipResolved
            && f.Evidence.FilePath == "Orders.Migrations/loose.sql");
        Assert.Equal("unowned", sqlOwn.Properties["ownershipStatus"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, sqlOwn.EvidenceTier);
        var sqlAttr = Assert.Single(result.Facts, f => f.FactType == FactTypes.SqlProviderAttributionResolved
            && f.Evidence.FilePath == "Orders.Migrations/loose.sql");
        Assert.Equal("unknown", sqlAttr.Properties["resolvedProviderFamily"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, sqlAttr.EvidenceTier);
    }

    [Theory]
    [InlineData("missing-project-reference")]
    [InlineData("conditional-project-reference")]
    [InlineData("wrong-migrations-assembly")]
    [InlineData("missing-migrations-assembly")]
    [InlineData("dynamic-migrations-assembly")]
    [InlineData("missing-dbcontext-attribute")]
    [InlineData("mismatched-dbcontext-attribute")]
    [InlineData("namespace-collision")]
    public void FX11_each_broken_link_keeps_provider_scope_unknown_with_ProviderScopeUnavailable(string brokenLink)
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFx11Repo(repo.Path, brokenLink: brokenLink);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        var resolved = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
        Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        Assert.Equal("unknown", resolved.Properties["providerScope"]);
        Assert.Equal("unavailable", resolved.Properties["resolutionStatus"]);
        Assert.Equal("false", resolved.Properties["runtimeUseProven"]);

        var gap = Assert.Single(result.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.DatabaseFrameworkMigrationProviderScope
            && f.Properties.GetValueOrDefault("gapKind") == "ProviderScopeUnavailable");
        Assert.Equal(EvidenceTiers.Tier4Unknown, gap.EvidenceTier);
        Assert.Equal("unknown", gap.Properties["providerScope"]);
        Assert.Equal("false", gap.Properties["runtimeUseProven"]);
    }

    [Fact]
    public void FX12_one_context_switching_between_UseNpgsql_and_UseSqlServer_emits_MultipleProvidersConfiguredForContext()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFx11Repo(repo.Path, customProgramSource: """
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            using Orders.Data;
            namespace Orders.Api;
            public static class Startup
            {
                public static void Configure(IServiceCollection services, bool useSqlServer, string conn)
                {
                    services.AddDbContext<OrdersContext>(options =>
                    {
                        if (useSqlServer)
                            options.UseSqlServer(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                        else
                            options.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                    });
                }
            }
            """);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        var resolved = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
        Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        Assert.Equal("unknown", resolved.Properties["providerScope"]);
        Assert.Equal("conflicting-providers", resolved.Properties["resolutionStatus"]);
        Assert.Equal("false", resolved.Properties["runtimeUseProven"]);

        var gap = Assert.Single(result.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.DatabaseFrameworkMigrationProviderScope
            && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
        Assert.Equal("postgresql,sqlserver", gap.Properties["configuredProviders"]);
        Assert.Equal("unknown", gap.Properties["providerScope"]);
        Assert.Equal("false", gap.Properties["runtimeUseProven"]);
    }

    [Fact]
    public void FX12_multiple_distinct_contexts_bind_independently_without_leaking_across_contexts()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        var refsDir = WriteStubRefs(repo.Path);

        Write(repo.Path, "App.Data/App.Data.csproj", Csproj("App.Data", refsDir, includeEfCore: true));
        Write(repo.Path, "App.Data/Contexts.cs", """
            using Microsoft.EntityFrameworkCore;
            namespace App.Data;
            public sealed class OrdersContext(DbContextOptions<OrdersContext> options) : DbContext(options) { }
            public sealed class ReportingContext(DbContextOptions<ReportingContext> options) : DbContext(options) { }
            """);

        Write(repo.Path, "Orders.Migrations/Orders.Migrations.csproj", Csproj("Orders.Migrations", refsDir, includeEfCore: true, includeRelational: true, projectRefs: ["../App.Data/App.Data.csproj"]));
        Write(repo.Path, "Orders.Migrations/Init.cs", """
            using Microsoft.EntityFrameworkCore.Migrations;
            namespace Orders.Migrations;
            public partial class Init : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("orders");
                protected override void Down(MigrationBuilder migrationBuilder) { }
            }
            """);
        Write(repo.Path, "Orders.Migrations/Init.Designer.cs", """
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using Microsoft.EntityFrameworkCore.Migrations;
            using App.Data;
            namespace Orders.Migrations;
            [DbContext(typeof(OrdersContext))]
            [Migration("20260101_Init")]
            partial class Init { }
            """);

        Write(repo.Path, "Reporting.Migrations/Reporting.Migrations.csproj", Csproj("Reporting.Migrations", refsDir, includeEfCore: true, includeRelational: true, projectRefs: ["../App.Data/App.Data.csproj"]));
        Write(repo.Path, "Reporting.Migrations/Init.cs", """
            using Microsoft.EntityFrameworkCore.Migrations;
            namespace Reporting.Migrations;
            public partial class Init : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("reports");
                protected override void Down(MigrationBuilder migrationBuilder) { }
            }
            """);
        Write(repo.Path, "Reporting.Migrations/Init.Designer.cs", """
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using Microsoft.EntityFrameworkCore.Migrations;
            using App.Data;
            namespace Reporting.Migrations;
            [DbContext(typeof(ReportingContext))]
            [Migration("20260101_Init")]
            partial class Init { }
            """);

        Write(repo.Path, "App.Api/App.Api.csproj", Csproj("App.Api", refsDir,
            includeEfCore: true, includeRelational: true,
            providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll", "Microsoft.EntityFrameworkCore.SqlServer.dll"],
            projectRefs: ["../App.Data/App.Data.csproj", "../Orders.Migrations/Orders.Migrations.csproj", "../Reporting.Migrations/Reporting.Migrations.csproj"]));
        Write(repo.Path, "App.Api/Program.cs", """
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            using App.Data;
            namespace App.Api;
            public static class Startup
            {
                public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                {
                    services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                    services.AddDbContextFactory<ReportingContext>(o => o.UseSqlServer(sqlConn, b => b.MigrationsAssembly("Reporting.Migrations")));
                }
            }
            """);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var scopes = result.Facts.Where(f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved).ToArray();
        Assert.Equal(2, scopes.Length);

        var ordersScope = Assert.Single(scopes, s => s.Properties["migrationAssemblyName"] == "Orders.Migrations");
        Assert.Equal("postgresql", ordersScope.Properties["providerScope"]);
        Assert.Equal("resolved", ordersScope.Properties["resolutionStatus"]);

        var reportingScope = Assert.Single(scopes, s => s.Properties["migrationAssemblyName"] == "Reporting.Migrations");
        Assert.Equal("sqlserver", reportingScope.Properties["providerScope"]);
        Assert.Equal("resolved", reportingScope.Properties["resolutionStatus"]);
    }

    [Fact]
    public void FX12_design_time_factory_divergence_keeps_provider_scope_unknown()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFx11Repo(repo.Path, extraApiFileName: "DesignTimeFactory.cs", extraApiSource: """
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Design;
            using Orders.Data;
            namespace Orders.Api;
            public sealed class OrdersDesignTimeFactory : IDesignTimeDbContextFactory<OrdersContext>
            {
                public OrdersContext CreateDbContext(string[] args)
                {
                    var builder = new DbContextOptionsBuilder<OrdersContext>();
                    builder.UseSqlServer("Server=local", b => b.MigrationsAssembly("Orders.Migrations"));
                    return new OrdersContext(builder.Options);
                }
            }
            """);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        var resolved = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
        Assert.Equal("unknown", resolved.Properties["providerScope"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        var gap = Assert.Single(result.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
        Assert.Equal("true", gap.Properties["designTimeDivergence"]);
        Assert.Equal("postgresql,sqlserver", gap.Properties["configuredProviders"]);
    }

    [Fact]
    public void FX12_same_assembly_OnConfiguring_resolves_at_Tier1Semantic_and_covers_factory_overloads()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        var refsDir = WriteStubRefs(repo.Path);

        Write(repo.Path, "SingleProject/SingleProject.csproj", Csproj("SingleProject", refsDir,
            includeEfCore: true, includeRelational: true,
            providerDlls: ["Microsoft.EntityFrameworkCore.Sqlite.dll"]));
        Write(repo.Path, "SingleProject/AppContext.cs", """
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using Microsoft.EntityFrameworkCore.Migrations;
            namespace SingleProject;
            public sealed class LocalContext : DbContext
            {
                protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
                    => optionsBuilder.UseSqlite("Data Source=local.db");
            }
            [DbContext(typeof(LocalContext))]
            public sealed class Init : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("items");
                protected override void Down(MigrationBuilder migrationBuilder) { }
            }
            """);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        var resolved = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
        Assert.Equal(EvidenceTiers.Tier1Semantic, resolved.EvidenceTier);
        Assert.Equal("sqlite", resolved.Properties["providerScope"]);
        Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        Assert.Equal("on-configuring", resolved.Properties["configurationKind"]);
        Assert.Equal("false", resolved.Properties["runtimeUseProven"]);
    }

    [Theory]
    [InlineData("UseNpgsql", "postgresql", "Npgsql.EntityFrameworkCore.PostgreSQL.dll")]
    [InlineData("UseSqlServer", "sqlserver", "Microsoft.EntityFrameworkCore.SqlServer.dll")]
    [InlineData("UseSqlite", "sqlite", "Microsoft.EntityFrameworkCore.Sqlite.dll")]
    [InlineData("UseMySql", "mysql", "Pomelo.EntityFrameworkCore.MySql.dll")]
    [InlineData("UseMySQL", "mysql", "MySql.EntityFrameworkCore.dll")]
    [InlineData("UseOracle", "oracle", "Oracle.EntityFrameworkCore.dll")]
    public void FX12_allowlisted_provider_identities_bind_with_AddDbContext_variants(string methodName, string expectedFamily, string providerDll)
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        var refsDir = WriteStubRefs(repo.Path);

        Write(repo.Path, "App/App.csproj", Csproj("App", refsDir,
            includeEfCore: true, includeRelational: true, providerDlls: [providerDll]));
        Write(repo.Path, "App/App.cs", $$"""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using Microsoft.EntityFrameworkCore.Migrations;
            using Microsoft.Extensions.DependencyInjection;
            namespace App;
            public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options) { }
            [DbContext(typeof(AppDbContext))]
            public sealed class Init : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("items");
                protected override void Down(MigrationBuilder migrationBuilder) { }
            }
            public static class Startup
            {
                public static void Configure(IServiceCollection services, string conn)
                    => services.AddPooledDbContextFactory<AppDbContext>(o => o.{{methodName}}(conn));
            }
            """);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var resolved = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
        Assert.Equal(expectedFamily, resolved.Properties["providerScope"]);
        Assert.Equal(EvidenceTiers.Tier1Semantic, resolved.EvidenceTier);
        Assert.Equal("di-add-pooled-dbcontext-factory", resolved.Properties["configurationKind"]);
        Assert.Equal("false", resolved.Properties["runtimeUseProven"]);
    }

    [Fact]
    public void FX12_conditional_compilation_if_else_provider_switch_keeps_provider_scope_unknown()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFx11Repo(repo.Path, customProgramSource: """
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            using Orders.Data;
            namespace Orders.Api;
            public static class Startup
            {
                public static void Configure(IServiceCollection services, string conn)
                {
                    services.AddDbContext<OrdersContext>(options =>
                    {
            #if USE_SQLSERVER
                        options.UseSqlServer(conn, b => b.MigrationsAssembly("Orders.Migrations"));
            #else
                        options.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
            #endif
                    });
                }
            }
            """);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        var resolved = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
        Assert.Equal("unknown", resolved.Properties["providerScope"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        var gap = Assert.Single(result.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
        Assert.Equal("true", gap.Properties["conditionallyCompiled"]);
    }

    [Fact]
    public void FX12_opaque_wrappers_and_lookalike_methods_never_overclaim()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFx11Repo(repo.Path, customProgramSource: """
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            using Orders.Data;
            namespace Orders.Api;
            public sealed class FakeBuilder { }
            public static class MyExtensions
            {
                public static FakeBuilder UseNpgsql(this FakeBuilder builder, string conn) => builder;
                public static DbContextOptionsBuilder UseNpgsql(this DbContextOptionsBuilder builder, string conn, int custom) => builder;
            }
            public static class Startup
            {
                public static void Configure(IServiceCollection services, string conn)
                {
                    new FakeBuilder().UseNpgsql(conn);
                    services.AddDbContext<OrdersContext>(ConfigureOpaque);
                    services.AddDbContext<OrdersContext>(o => o.UseNpgsql(conn, 42));
                }
                private static void ConfigureOpaque(DbContextOptionsBuilder options) => options.UseNpgsql("Server=x");
            }
            """);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        Assert.DoesNotContain(result.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured
            && f.Properties.GetValueOrDefault("contextTypeName")?.Contains("OrdersContext", StringComparison.Ordinal) == true);
        Assert.Contains(result.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
            && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
        Assert.Contains(result.Facts, f => f.FactType == FactTypes.AnalysisGap
            && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
            && f.Properties.GetValueOrDefault("gapKind") == "UntrustedProviderExtensionMethod");

        var resolved = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
        Assert.Equal("unknown", resolved.Properties["providerScope"]);
        Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
    }

    [Fact]
    public async Task Secret_connection_strings_and_secret_derived_hashes_never_leak_into_artifacts()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        BuildFx11Repo(repo.Path, connectionStringLiteral: ConnectionStringWithSecret);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
        var factsPath = Path.Combine(output.Path, "facts.ndjson");
        var indexPath = Path.Combine(output.Path, "index.sqlite");
        var reportPath = Path.Combine(output.Path, "report.md");
        await JsonlFactWriter.WriteAsync(factsPath, result.Facts);
        SqliteIndexWriter.Write(indexPath, result.Manifest, result.Facts);
        File.WriteAllText(reportPath, MarkdownReportWriter.Build(result));

        var forbiddenTokens = new[]
        {
            SecretSentinel,
            ConnectionStringWithSecret,
            FactFactory.Hash(ConnectionStringWithSecret, 32),
            FactFactory.Hash($"\"{ConnectionStringWithSecret}\"", 32)
        };

        var factsText = File.ReadAllText(factsPath);
        var reportText = File.ReadAllText(reportPath);
        var sqliteText = Encoding.UTF8.GetString(File.ReadAllBytes(indexPath));
        SqliteConnection.ClearAllPools();

        foreach (var token in forbiddenTokens)
        {
            Assert.DoesNotContain(token, factsText, StringComparison.Ordinal);
            Assert.DoesNotContain(token, reportText, StringComparison.Ordinal);
            Assert.DoesNotContain(token, sqliteText, StringComparison.Ordinal);
        }

        var resolved = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
        Assert.Equal("postgresql", resolved.Properties["providerScope"]);
    }

    [Fact]
    public void Syntax_fallback_keeps_links_at_Tier3_marks_reduced_coverage_and_protects_secrets()
    {
        using var repo = new TempDirectory();
        using var output = new TempDirectory();
        // No .csproj -> projectless / syntax fallback only!
        Write(repo.Path, "Migrations/Init.cs", """
            using Microsoft.EntityFrameworkCore.Migrations;
            namespace Orders.Migrations;
            public partial class Init : Migration
            {
                protected override void Up(MigrationBuilder b) => b.DropTable("orders");
            }
            """);
        Write(repo.Path, "Migrations/Init.Designer.cs", """
            using Microsoft.EntityFrameworkCore.Infrastructure;
            using Microsoft.EntityFrameworkCore.Migrations;
            namespace Orders.Migrations;
            [DbContext(typeof(OrdersContext))]
            [Migration("20260101_Init")]
            partial class Init { }
            """);
        Write(repo.Path, "Program.cs", $$"""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            public static class Program
            {
                public static void Main(IServiceCollection services)
                {
                    services.AddDbContext<OrdersContext>(o => o.UseNpgsql("{{ConnectionStringWithSecret}}", b => b.MigrationsAssembly("Orders.Migrations")));
                }
            }
            """);

        var result = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));

        Assert.Equal("Level3SyntaxAnalysisReduced", result.Manifest.AnalysisLevel);
        var contextLink = Assert.Single(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationContextLinked);
        Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, contextLink.EvidenceTier);
        Assert.Equal("syntax-fallback", contextLink.Properties["bindingMode"]);

        var providerConfig = Assert.Single(result.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
        Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, providerConfig.EvidenceTier);
        Assert.Equal("syntax-fallback", providerConfig.Properties["bindingMode"]);
        Assert.Equal("false", providerConfig.Properties["runtimeUseProven"]);

        // Syntax fallback NEVER resolves providerScope to postgresql!
        Assert.DoesNotContain(result.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved
            && f.Properties.GetValueOrDefault("providerScope") != "unknown");

        // Secret never leaks in syntax fallback either!
        var serialized = string.Join('\n', result.Facts.Select(f =>
            $"{f.SourceSymbol}|{f.TargetSymbol}|{f.Evidence.SnippetHash}|{string.Join(',', f.Properties.Select(kv => $"{kv.Key}={kv.Value}"))}"));
        Assert.DoesNotContain(SecretSentinel, serialized, StringComparison.Ordinal);
        Assert.DoesNotContain(FactFactory.Hash(ConnectionStringWithSecret, 32), serialized, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deterministic_outputs_and_legacy_mixed_version_compatibility_in_sqlite_and_reports()
    {
        using var repo = new TempDirectory();
        using var out1 = new TempDirectory();
        using var out2 = new TempDirectory();
        BuildFx11Repo(repo.Path);

        var scan1 = ScanEngine.Scan(new ScanOptions(repo.Path, out1.Path));
        var scan2 = ScanEngine.Scan(new ScanOptions(repo.Path, out2.Path));

        await JsonlFactWriter.WriteAsync(Path.Combine(out1.Path, "facts.ndjson"), scan1.Facts);
        await JsonlFactWriter.WriteAsync(Path.Combine(out2.Path, "facts.ndjson"), scan2.Facts);
        var report1 = MarkdownReportWriter.Build(scan1);
        var report2 = MarkdownReportWriter.Build(scan2);

        Assert.Equal(await File.ReadAllTextAsync(Path.Combine(out1.Path, "facts.ndjson")),
            await File.ReadAllTextAsync(Path.Combine(out2.Path, "facts.ndjson")));
        Assert.Equal(report1, report2);
        Assert.Contains("EF Core Migration Context & Provider Linkage", report1, StringComparison.Ordinal);

        // Mixed-version combined index: source A is legacy 0.3.0 (no provider scope), source B is current scan!
        using var mixedDir = new TempDirectory();
        var legacyIndex = Path.Combine(mixedDir.Path, "legacy.sqlite");
        var currentIndex = Path.Combine(mixedDir.Path, "current.sqlite");
        var combinedIndex = Path.Combine(mixedDir.Path, "combined.sqlite");
        var commitSha = new string('a', 40);
        var legacyManifest = scan1.Manifest with { ScanId = "scan-legacy-030", RepoName = "legacy-repo", CommitSha = commitSha };
        var currentManifest = scan1.Manifest with { CommitSha = commitSha };
        var currentFacts = scan1.Facts.Select(f => f with { CommitSha = commitSha }).ToArray();
        var legacyDecl = FactFactory.Create(
            legacyManifest,
            FactTypes.FrameworkMigrationDeclared,
            RuleIds.DatabaseFrameworkMigrationDeclaration,
            EvidenceTiers.Tier1Semantic,
            new EvidenceSpan("Migrations/LegacyInit.cs", 5, 10, null, "FrameworkMigrationEvidenceExtractor", "framework-migration/0.3.0"),
            targetSymbol: "global::Legacy.LegacyInit",
            contractElement: "framework-migration",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["coverageLabel"] = "bounded-static-migration",
                ["declarationKind"] = "framework-migration",
                ["frameworkFamily"] = "ef-core",
                ["limitations"] = "Static framework migration declaration only; execution, ordering, provider selection, generated SQL, database state, rollback, and safety are not proven.",
                ["providerScope"] = "unknown"
            });
        SqliteIndexWriter.Write(legacyIndex, legacyManifest, [legacyDecl]);
        SqliteIndexWriter.Write(currentIndex, currentManifest, currentFacts);
        await CombinedIndexBuilder.CombineAsync(new CombineOptions([legacyIndex, currentIndex], combinedIndex, ["legacy", "current"]));

        var designReview = await DatabaseDesignReviewReporter.WriteAsync(
            new DatabaseDesignReviewOptions(combinedIndex, Path.Combine(mixedDir.Path, "design-review")));
        Assert.Contains(designReview.Report.GlobalObjects, o => o.Evidence.SourceLabel == "legacy" && o.EvidenceKind == "framework-migration");
        Assert.Contains(designReview.Report.GlobalObjects, o => o.Evidence.SourceLabel == "current" && o.EvidenceKind == "framework-migration-provider-scope");

        // Provenance verification rejects mismatched commit / bogus extractor version!
        var badFact = Assert.Single(scan1.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved) with
        {
            FactId = "bad-provenance-fact",
            Evidence = new EvidenceSpan("Orders.Migrations/Init.cs", 1, 1, null, "EfCoreMigrationContextLinkExtractor", "efcore-migration-context-link/9.9.9")
        };
        var verified = EfCoreMigrationContextLinkExtractor.ReadVerifiedMigrationProviderScopes(
            scan1.Manifest,
            scan1.Facts.Append(badFact).ToArray(),
            out var provenanceGaps);
        Assert.Single(verified);
        Assert.Equal("postgresql", verified[0].ProviderScope);
        Assert.False(verified[0].RuntimeUseProven);
        Assert.Contains("bad-provenance-fact", provenanceGaps);
    }

    [Fact]
    public void FX12_additional_patterns_single_if_generic_wrapper_unsigned_microsoft_provider_and_design_time_agreement()
    {
        // 1. Single #if gating sole provider call -> stays unknown (ProviderScopeUnavailable, conditional-compilation-provider).
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string conn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                        {
                #if ALWAYS_DEFINED_OR_NOT
                            options.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                #endif
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 2. Design-time factory agreeing with runtime (both UseNpgsql + MigrationsAssembly) -> resolves with runtime+design-time, runtimeUseProven=false!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, extraApiFileName: "DesignTimeFactory.cs", extraApiSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Design;
                using Orders.Data;
                namespace Orders.Api;
                public sealed class OrdersDesignTimeFactory : IDesignTimeDbContextFactory<OrdersContext>
                {
                    public OrdersContext CreateDbContext(string[] args)
                    {
                        var builder = new DbContextOptionsBuilder<OrdersContext>();
                        builder.UseNpgsql("Host=localhost", b => b.MigrationsAssembly("Orders.Migrations"));
                        return new OrdersContext(builder.Options);
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("runtime+design-time", resolved.Properties["configurationSurface"]);
            Assert.Equal("false", resolved.Properties["runtimeUseProven"]);
        }

        // 3. Unsigned forged Microsoft.EntityFrameworkCore.SqlServer.dll -> rejected with UntrustedProviderExtensionMethod!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = Path.Combine(repo.Path, "_refs");
            Directory.CreateDirectory(refsDir);
            var unsignedSqlServer = CompileStub(
                "Microsoft.EntityFrameworkCore.SqlServer",
                """
                using Microsoft.EntityFrameworkCore;
                namespace Microsoft.EntityFrameworkCore
                {
                    public static class SqlServerDbContextOptionsExtensions
                    {
                        public static DbContextOptionsBuilder UseSqlServer(this DbContextOptionsBuilder optionsBuilder, string? connectionString = null) => optionsBuilder;
                    }
                }
                """,
                PlatformReferenceCache.Value);
            File.WriteAllBytes(Path.Combine(refsDir, "Microsoft.EntityFrameworkCore.SqlServer.dll"), unsignedSqlServer);

            Write(repo.Path, "App/App.csproj", Csproj("App", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Microsoft.EntityFrameworkCore.SqlServer.dll"]));
            Write(repo.Path, "App/App.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                namespace App;
                public sealed class AppDbContext : DbContext
                {
                    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
                        => optionsBuilder.UseSqlServer("Server=localhost");
                }
                [DbContext(typeof(AppDbContext))]
                public sealed class Init : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                    protected override void Down(MigrationBuilder b) { }
                }
                """);

            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "UntrustedProviderExtensionMethod");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 4. Generic wrapper AddDbContext<TContext> + helper call -> ProviderConfigurationWrapperUnavailable, never overclaims!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void AddGenericDb<TContext>(IServiceCollection services, string conn) where TContext : DbContext
                        => services.AddDbContext<TContext>(o => o.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations")));
                    public static void Configure(IServiceCollection services, string conn)
                        => services.AddDbContext<OrdersContext>(o => ConfigureHelper(o, conn));
                    private static void ConfigureHelper(DbContextOptionsBuilder o, string conn)
                        => o.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Equal(2, scan.Facts.Count(f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable"));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 5. Source-defined lookalike [DbContext(typeof(...))] attribute -> rejected with UntrustedDbContextAttribute!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "App/App.csproj", Csproj("App", refsDir, includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"]));
            Write(repo.Path, "App/App.cs", """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Migrations;
                namespace FakeAttrs
                {
                    [AttributeUsage(AttributeTargets.Class)]
                    public sealed class DbContextAttribute(Type contextType) : Attribute { public Type ContextType { get; } = contextType; }
                }
                namespace App
                {
                    using FakeAttrs;
                    public sealed class AppDbContext : DbContext
                    {
                        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql("Host=localhost");
                    }
                    [DbContext(typeof(AppDbContext))]
                    public sealed class Init : Migration
                    {
                        protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                        protected override void Down(MigrationBuilder b) { }
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseFrameworkMigrationContextLink
                && f.Properties.GetValueOrDefault("gapKind") == "UntrustedDbContextAttribute");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }
    }

    [Fact]
    public void Fail_closed_invariant_blocks_scope_on_unresolved_provider_opaque_relational_helper_and_conditional_migrations_assembly()
    {
        // 1. PRRT_kwDOS4xeu87LLjax: Context has BOTH a valid UseNpgsql AND an unresolved UseSqlite call (SemanticBindingUnavailable) -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, bool alt, string conn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                        {
                            if (alt)
                                options.UseSqlite(conn);
                            else
                                options.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "SemanticBindingUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
            Assert.Equal("provider-semantic-binding-unavailable", resolved.Properties["reason"]);
        }

        // 2. PRRT_kwDOS4xeu87LLja1: Provider options lambda passes relational options builder to opaque helper (b => ConfigureMigrations(b)) -> MUST stay unknown even when migration is in DbContext's own assembly!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "SingleApp/SingleApp.csproj", Csproj("SingleApp", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"]));
            Write(repo.Path, "SingleApp/App.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                using Microsoft.Extensions.DependencyInjection;
                using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
                namespace SingleApp;
                public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options) { }
                [DbContext(typeof(AppDbContext))]
                public sealed class Init : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                    protected override void Down(MigrationBuilder b) { }
                }
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string conn)
                        => services.AddDbContext<AppDbContext>(o => o.UseNpgsql(conn, b => ConfigureMigrations(b)));
                    private static void ConfigureMigrations(NpgsqlDbContextOptionsBuilder b)
                        => b.MigrationsAssembly("Other.Migrations");
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var cfg = Assert.Single(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            Assert.Equal("wrapper-unavailable", cfg.Properties["migrationsAssemblyStatus"]);
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable"
                && f.Properties.GetValueOrDefault("reason") == "relational-options-builder-passed-to-helper");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 3. PRRT_kwDOS4xeu87LLja2: Unconditional UseNpgsql with #if/#else selecting MigrationsAssembly inside options callback -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string conn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                            options.UseNpgsql(conn, b =>
                            {
                #if ALT_MIGRATIONS
                                b.MigrationsAssembly("Alt.Migrations");
                #else
                                b.MigrationsAssembly("Orders.Migrations");
                #endif
                            }));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var cfg = Assert.Single(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            Assert.Equal("conditional-unavailable", cfg.Properties["migrationsAssemblyStatus"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 4. Sibling: Runtime branch-conditioned MigrationsAssembly inside options callback (if (flag) b.MigrationsAssembly(...)) -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, bool separate, string conn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                            options.UseNpgsql(conn, b =>
                            {
                                if (separate)
                                    b.MigrationsAssembly("Orders.Migrations");
                            }));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var cfg = Assert.Single(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            Assert.Equal("dynamic-unavailable", cfg.Properties["migrationsAssemblyStatus"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 5. Sibling: Design-time factory passing builder local to an opaque helper -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, extraApiFileName: "DesignTimeFactory.cs", extraApiSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Design;
                using Orders.Data;
                namespace Orders.Api;
                public sealed class OrdersDesignTimeFactory : IDesignTimeDbContextFactory<OrdersContext>
                {
                    public OrdersContext CreateDbContext(string[] args)
                    {
                        var builder = new DbContextOptionsBuilder<OrdersContext>();
                        builder.UseNpgsql("Host=localhost", b => b.MigrationsAssembly("Orders.Migrations"));
                        OverrideInHelper(builder);
                        return new OrdersContext(builder.Options);
                    }
                    private static void OverrideInHelper(DbContextOptionsBuilder b) => b.UseSqlServer("Server=other");
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }
    }

    [Fact]
    public void Fail_closed_invariant_blocks_opaque_factory_without_direct_provider_and_loop_or_deferred_migrations_assembly()
    {
        // 1. PRRT_kwDOS4xeu87LMTKj: IDesignTimeDbContextFactory<T> creates a builder and configures it EXCLUSIVELY
        // through a helper accepting non-generic DbContextOptionsBuilder (NO direct provider call in factory!),
        // while runtime registers UseNpgsql -> MUST emit ProviderConfigurationWrapperUnavailable and keep scope unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, extraApiFileName: "DesignTimeFactory.cs", extraApiSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Design;
                using Orders.Data;
                namespace Orders.Api;
                public sealed class OrdersDesignTimeFactory : IDesignTimeDbContextFactory<OrdersContext>
                {
                    public OrdersContext CreateDbContext(string[] args)
                    {
                        var builder = new DbContextOptionsBuilder<OrdersContext>();
                        ConfigureInHelper(builder);
                        return new OrdersContext(builder.Options);
                    }
                    private static void ConfigureInHelper(DbContextOptionsBuilder b)
                        => b.UseSqlServer("Server=other", s => s.MigrationsAssembly("Orders.Migrations"));
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 2. Sibling of PRRT_kwDOS4xeu87LMTKj: Standalone DbContextOptionsBuilder<T> outside a factory passed exclusively to helper
        // (and untyped DbContextOptionsBuilder local inside IDesignTimeDbContextFactory<T> passed exclusively to helper).
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, extraApiFileName: "StandaloneBuilderHelper.cs", extraApiSource: """
                using Microsoft.EntityFrameworkCore;
                using Orders.Data;
                namespace Orders.Api;
                public static class StandaloneBuilderHelper
                {
                    public static OrdersContext Create()
                    {
                        var builder = new DbContextOptionsBuilder<OrdersContext>();
                        ConfigureExternal(builder);
                        return new OrdersContext(builder.Options);
                    }
                    private static void ConfigureExternal(DbContextOptionsBuilder b)
                        => b.UseSqlServer("Server=other");
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 3. PRRT_kwDOS4xeu87LMTKl: while/for/foreach/do/catch/null-conditional/nested-lambda conditioned MigrationsAssembly -> MUST stay unknown!
        var loopAndDeferredBodies = new[]
        {
            "while (flag) { b.MigrationsAssembly(\"Orders.Migrations\"); break; }",
            "for (var i = 0; i < count; i++) { b.MigrationsAssembly(\"Orders.Migrations\"); break; }",
            "foreach (var _ in items) { b.MigrationsAssembly(\"Orders.Migrations\"); break; }",
            "do { if (flag) break; b.MigrationsAssembly(\"Orders.Migrations\"); } while (false);",
            "try { } catch { b.MigrationsAssembly(\"Orders.Migrations\"); }",
            "var maybe = flag ? b : null; maybe?.MigrationsAssembly(\"Orders.Migrations\");",
            "System.Action deferred = () => b.MigrationsAssembly(\"Orders.Migrations\");"
        };
        foreach (var body in loopAndDeferredBodies)
        {
            using var repo = new TempDirectory();
            using var output = new TempDirectory();
            BuildFx11Repo(repo.Path, customProgramSource: $$"""
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, bool flag, int count, int[] items, string conn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                            options.UseNpgsql(conn, b =>
                            {
                                {{body}}
                            }));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var cfg = Assert.Single(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            Assert.Equal("dynamic-unavailable", cfg.Properties["migrationsAssemblyStatus"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 4. Sibling of PRRT_kwDOS4xeu87LMTKl: Sole provider call inside a zero-iteration loop (while (flag) { options.UseNpgsql(...); break; }) -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, bool flag, string conn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                        {
                            while (flag)
                            {
                                options.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                                break;
                            }
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 5. Positive control: Unconditional UseNpgsql with trusted EF Core chained calls (EnableDetailedErrors) + DesignTimeFactory agreeing -> STILL resolves cleanly!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path,
                customProgramSource: """
                    using Microsoft.EntityFrameworkCore;
                    using Microsoft.Extensions.DependencyInjection;
                    using Orders.Data;
                    namespace Orders.Api;
                    public static class Startup
                    {
                        public static void Configure(IServiceCollection services, string conn)
                        {
                            services.AddDbContext<OrdersContext>(options =>
                                options.EnableDetailedErrors()
                                       .UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations")));
                        }
                    }
                    """,
                extraApiFileName: "DesignTimeFactory.cs",
                extraApiSource: """
                    using Microsoft.EntityFrameworkCore;
                    using Microsoft.EntityFrameworkCore.Design;
                    using Orders.Data;
                    namespace Orders.Api;
                    public sealed class OrdersDesignTimeFactory : IDesignTimeDbContextFactory<OrdersContext>
                    {
                        public OrdersContext CreateDbContext(string[] args)
                        {
                            var builder = new DbContextOptionsBuilder<OrdersContext>();
                            builder.EnableDetailedErrors().UseNpgsql("Host=localhost", b => b.MigrationsAssembly("Orders.Migrations"));
                            return new OrdersContext(builder.Options);
                        }
                    }
                    """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("runtime+design-time", resolved.Properties["configurationSurface"]);
            Assert.Equal("false", resolved.Properties["runtimeUseProven"]);
        }
    }

    [Fact]
    public void Fail_closed_invariant_blocks_early_return_or_jump_before_migrations_assembly_and_provider_calls()
    {
        // 1. PRRT_kwDOS4xeu87LMfwZ: Preceding early-return / goto / caught-throw before MigrationsAssembly -> MUST stay unknown!
        var earlyExitBodies = new[]
        {
            "if (useDefault) return; b.MigrationsAssembly(\"Orders.Migrations\");",
            "if (useDefault) { return; } b.MigrationsAssembly(\"Orders.Migrations\");",
            "if (useDefault) goto skip; b.MigrationsAssembly(\"Orders.Migrations\"); skip: ;",
            "try { if (useDefault) throw new System.InvalidOperationException(); b.MigrationsAssembly(\"Orders.Migrations\"); } catch { }"
        };
        foreach (var body in earlyExitBodies)
        {
            using var repo = new TempDirectory();
            using var output = new TempDirectory();
            BuildFx11Repo(repo.Path, customProgramSource: $$"""
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, bool useDefault, string conn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                            options.UseNpgsql(conn, b =>
                            {
                                {{body}}
                            }));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var cfg = Assert.Single(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            Assert.Equal("dynamic-unavailable", cfg.Properties["migrationsAssemblyStatus"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 2. Sibling: Preceding early-return before sole UseNpgsql call in AddDbContext -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, bool skip, string conn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                        {
                            if (skip) return;
                            options.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 3. Sibling: Preceding early-return in OnConfiguring (if (optionsBuilder.IsConfigured) return;) -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "SingleApp/SingleApp.csproj", Csproj("SingleApp", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"]));
            Write(repo.Path, "SingleApp/App.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                namespace SingleApp;
                public sealed class AppDbContext : DbContext
                {
                    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
                    {
                        if (optionsBuilder.IsConfigured) return;
                        optionsBuilder.UseNpgsql("Host=localhost");
                    }
                }
                [DbContext(typeof(AppDbContext))]
                public sealed class Init : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                    protected override void Down(MigrationBuilder b) { }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 4. Positive control: Preceding nested lambda/local function containing `return` does NOT falsely mark MigrationsAssembly unavailable!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string conn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                            options.UseNpgsql(conn, b =>
                            {
                                Func<int> nestedLambda = () => { return 1; };
                                int LocalFunc() { return 2; }
                                _ = nestedLambda() + LocalFunc();
                                b.MigrationsAssembly("Orders.Migrations");
                            }));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        }
    }

    [Fact]
    public void Fail_closed_invariant_tracks_builder_aliases_and_escapes_across_relational_and_options_builder_surfaces()
    {
        // 1. PRRT_kwDOS4xeu87LMfwb: Relational builder alias (typed, object-upcast, ctor, delegate) passed to opaque helper -> MUST stay unknown even in same assembly!
        var relationalEscapeBodies = new[]
        {
            "var alias = b; ConfigureMigrations(alias);",
            "object alias = b; ConfigureObject(alias);",
            "new MigrationHelper(b).Apply();",
            "System.Action<NpgsqlDbContextOptionsBuilder> f = ConfigureMigrations; f(b);"
        };
        foreach (var body in relationalEscapeBodies)
        {
            using var repo = new TempDirectory();
            using var output = new TempDirectory();
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "SingleApp/SingleApp.csproj", Csproj("SingleApp", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"]));
            Write(repo.Path, "SingleApp/App.cs", $$"""
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                using Microsoft.Extensions.DependencyInjection;
                using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
                namespace SingleApp;
                public sealed class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options) { }
                [DbContext(typeof(AppDbContext))]
                public sealed class Init : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                    protected override void Down(MigrationBuilder b) { }
                }
                public sealed class MigrationHelper(NpgsqlDbContextOptionsBuilder builder)
                {
                    public void Apply() => builder.MigrationsAssembly("Other.Migrations");
                }
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string conn)
                        => services.AddDbContext<AppDbContext>(o => o.UseNpgsql(conn, b => { {{body}} }));
                    private static void ConfigureMigrations(NpgsqlDbContextOptionsBuilder b) => b.MigrationsAssembly("Other.Migrations");
                    private static void ConfigureObject(object o) { if (o is NpgsqlDbContextOptionsBuilder b) b.MigrationsAssembly("Other.Migrations"); }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var cfg = Assert.Single(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            Assert.Equal("wrapper-unavailable", cfg.Properties["migrationsAssemblyStatus"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 2. Sibling: AddDbContext options builder alias passed to opaque helper OR calling conflicting provider via alias -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string conn)
                    {
                        services.AddDbContext<OrdersContext>(o =>
                        {
                            o.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                            var alias = o;
                            ConfigureOpaque(alias);
                        });
                    }
                    private static void ConfigureOpaque(DbContextOptionsBuilder b) => b.UseSqlServer("Server=other");
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 3. Sibling: Conflicting UseSqlServer invoked through an alias inside AddDbContext -> MUST emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string conn)
                    {
                        services.AddDbContext<OrdersContext>(o =>
                        {
                            o.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                            var alias = o;
                            alias.UseSqlServer(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 4. Sibling: OnConfiguring options builder alias passed to opaque helper -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "SingleApp/SingleApp.csproj", Csproj("SingleApp", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"]));
            Write(repo.Path, "SingleApp/App.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                namespace SingleApp;
                public sealed class AppDbContext : DbContext
                {
                    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
                    {
                        optionsBuilder.UseNpgsql("Host=localhost");
                        var alias = optionsBuilder;
                        ConfigureOpaque(alias);
                    }
                    private static void ConfigureOpaque(DbContextOptionsBuilder b) { }
                }
                [DbContext(typeof(AppDbContext))]
                public sealed class Init : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                    protected override void Down(MigrationBuilder b) { }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 5. Sibling: Design-time factory upcasting builder to object alias before passing to helper -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, extraApiFileName: "DesignTimeFactory.cs", extraApiSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Design;
                using Orders.Data;
                namespace Orders.Api;
                public sealed class OrdersDesignTimeFactory : IDesignTimeDbContextFactory<OrdersContext>
                {
                    public OrdersContext CreateDbContext(string[] args)
                    {
                        var builder = new DbContextOptionsBuilder<OrdersContext>();
                        object alias = builder;
                        ConfigureObject(alias);
                        return new OrdersContext(builder.Options);
                    }
                    private static void ConfigureObject(object b)
                    {
                        if (b is DbContextOptionsBuilder opts) opts.UseSqlServer("Server=other");
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 6. Sibling: Unresolved non-Use* helper on options alias inside AddDbContext -> MUST emit SemanticBindingUnavailable and keep unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string conn)
                    {
                        services.AddDbContext<OrdersContext>(o =>
                        {
                            o.UseNpgsql(conn, b => b.MigrationsAssembly("Orders.Migrations"));
                            var alias = o;
                            MissingOpaqueHelper(alias);
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "SemanticBindingUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 7. Positive control: Local aliases used exclusively for direct trusted EF Core calls still resolve cleanly!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string conn)
                    {
                        services.AddDbContext<OrdersContext>(o =>
                        {
                            var optsAlias = o;
                            optsAlias.UseNpgsql(conn, b =>
                            {
                                var relAlias = b;
                                relAlias.MigrationsAssembly("Orders.Migrations");
                            });
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        }
    }

    [Fact]
    public void Fail_closed_invariant_selects_context_type_argument_correctly_across_all_efcore_di_overloads()
    {
        // 1. PRRT_kwDOS4xeu87LMnxY: AddDbContextFactory<OrdersContext, OrdersFactory>(o => o.UseSqlServer(...))
        // alongside AddDbContext<OrdersContext>(o => o.UseNpgsql(...)) -> MUST emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public sealed class OrdersFactory : IDbContextFactory<OrdersContext>
                {
                    public OrdersContext CreateDbContext() => new(new DbContextOptions<OrdersContext>());
                }
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        services.AddDbContextFactory<OrdersContext, OrdersFactory>(o => o.UseSqlServer(sqlConn, b => b.MigrationsAssembly("Orders.Migrations")));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var gap = Assert.Single(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            Assert.Equal("postgresql,sqlserver", gap.Properties["configuredProviders"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 2. Sibling: AddDbContextFactory<OrdersContext, OrdersFactory> with opaque helper -> MUST emit ProviderConfigurationWrapperUnavailable!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public sealed class OrdersFactory : IDbContextFactory<OrdersContext>
                {
                    public OrdersContext CreateDbContext() => new(new DbContextOptions<OrdersContext>());
                }
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        services.AddDbContextFactory<OrdersContext, OrdersFactory>(o => ConfigureOpaque(o));
                    }
                    private static void ConfigureOpaque(DbContextOptionsBuilder b) => b.UseSqlServer("Server=other");
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 3. Sibling: ConfigureDbContext<OrdersContext> conflicting with AddDbContext<OrdersContext> -> MUST emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        services.ConfigureDbContext<OrdersContext>(o => o.UseSqlServer(sqlConn, b => b.MigrationsAssembly("Orders.Migrations")));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 4. Positive controls: AddDbContextFactory<OrdersContext, OrdersFactory> alone AND AddDbContext<object, OrdersContext> both resolve cleanly!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public sealed class OrdersFactory : IDbContextFactory<OrdersContext>
                {
                    public OrdersContext CreateDbContext() => new(new DbContextOptions<OrdersContext>());
                }
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                    {
                        services.AddDbContextFactory<OrdersContext, OrdersFactory>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("di-add-dbcontext-factory", resolved.Properties["configurationKind"]);
        }

        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                    {
                        services.AddDbContext<object, OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("di-add-dbcontext", resolved.Properties["configurationKind"]);
        }

        // 5. Syntax fallback sibling: AddDbContextFactory<OrdersContext, OrdersFactory> extracts OrdersContext (not OrdersFactory).
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            Write(repo.Path, "Program.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                public static class Program
                {
                    public static void Main(IServiceCollection services)
                        => services.AddDbContextFactory<OrdersContext, OrdersFactory>(o => o.UseNpgsql("Host=localhost"));
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var cfg = Assert.Single(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            Assert.Equal(EvidenceTiers.Tier3SyntaxOrTextual, cfg.EvidenceTier);
            Assert.Equal("OrdersContext", cfg.Properties["contextTypeName"]);
        }
    }

    [Fact]
    public void Fail_closed_invariant_binds_static_extension_named_arguments_and_verifies_builder_receiver_origin()
    {
        // 1. PRRT_kwDOS4xeu87LMs4w: Static extension call with reordered named arguments
        // SqlServerDbContextOptionsExtensions.UseSqlServer(connectionString: sqlConn, optionsBuilder: options)
        // alongside UseNpgsql -> MUST bind receiver by parameter name and emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                        {
                            options.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations"));
                            SqlServerDbContextOptionsExtensions.UseSqlServer(connectionString: sqlConn, optionsBuilder: options);
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var gap = Assert.Single(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            Assert.Equal("postgresql,sqlserver", gap.Properties["configuredProviders"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 2. Positive control for PRRT_kwDOS4xeu87LMs4w: Static extension call with reordered named arguments
        // (including named npgsqlOptionsAction and named assemblyName) resolves postgresql cleanly!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                    {
                        EntityFrameworkServiceCollectionExtensions.AddDbContext<OrdersContext>(
                            optionsAction: options =>
                                NpgsqlDbContextOptionsBuilderExtensions.UseNpgsql(
                                    npgsqlOptionsAction: b => b.MigrationsAssembly(assemblyName: "Orders.Migrations"),
                                    connectionString: pgConn,
                                    optionsBuilder: options),
                            serviceCollection: services);
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        }

        // 3. PRRT_kwDOS4xeu87LMs4y: MigrationsAssembly invoked on a DIFFERENT relational builder (other.MigrationsAssembly)
        // MUST NOT be attributed to callback parameter b!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, NpgsqlDbContextOptionsBuilder other)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                            options.UseNpgsql(pgConn, b => other.MigrationsAssembly("Orders.Migrations")));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var cfg = Assert.Single(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            Assert.Equal("none", cfg.Properties["migrationsAssemblyStatus"]);
            Assert.False(cfg.Properties.ContainsKey("migrationsAssembly"));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 4. Sibling of PRRT_kwDOS4xeu87LMs4y: Reassigned or ternary relational builder possibly aliasing b
        // (var alias = b; if (flag) alias = other; alias.MigrationsAssembly(...) and (flag ? b : other).MigrationsAssembly(...))
        // MUST mark dynamic-unavailable and keep scope unknown!
        var uncertainRelBodies = new[]
        {
            "var alias = b; if (flag) alias = other; alias.MigrationsAssembly(\"Orders.Migrations\");",
            "(flag ? b : other).MigrationsAssembly(\"Orders.Migrations\");"
        };
        foreach (var body in uncertainRelBodies)
        {
            using var repo = new TempDirectory();
            using var output = new TempDirectory();
            BuildFx11Repo(repo.Path, customProgramSource: $$"""
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, bool flag, string pgConn, NpgsqlDbContextOptionsBuilder other)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                            options.UseNpgsql(pgConn, b =>
                            {
                                {{body}}
                            }));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var cfg = Assert.Single(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            Assert.Equal("dynamic-unavailable", cfg.Properties["migrationsAssemblyStatus"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 5. Sibling of PRRT_kwDOS4xeu87LMs4y on AddDbContext & OnConfiguring:
        // Unrelated `new DbContextOptionsBuilder()` local inside callback MUST NOT bind to OrdersContext / AppDbContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                        {
                            var other = new DbContextOptionsBuilder();
                            other.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations"));
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.DoesNotContain(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal("no-provider-configured-for-context", resolved.Properties["reason"]);
        }

        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "SingleApp/SingleApp.csproj", Csproj("SingleApp", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"]));
            Write(repo.Path, "SingleApp/App.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                namespace SingleApp;
                public sealed class AppDbContext : DbContext
                {
                    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
                    {
                        var other = new DbContextOptionsBuilder();
                        other.UseNpgsql("Host=localhost");
                    }
                }
                [DbContext(typeof(AppDbContext))]
                public sealed class Init : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                    protected override void Down(MigrationBuilder b) { }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.DoesNotContain(scan.Facts, f => f.FactType == FactTypes.EfCoreProviderConfigured);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 6. Sibling: Uncertain options alias (flag ? options : other) calling conflicting UseSqlServer -> MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, bool flag, string pgConn, string sqlConn, DbContextOptionsBuilder other)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                        {
                            options.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations"));
                            var maybe = flag ? options : other;
                            maybe.UseSqlServer(sqlConn, b => b.MigrationsAssembly("Orders.Migrations"));
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 7. Positive control: Trusted fluent chain on relational builder (var alias = b.CommandTimeout(30); alias.MigrationsAssembly(...))
        // still proves origin from b and resolves postgresql cleanly!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                    {
                        services.AddDbContext<OrdersContext>(options =>
                            options.UseNpgsql(pgConn, b =>
                            {
                                var alias = b.CommandTimeout(30);
                                alias.MigrationsAssembly("Orders.Migrations");
                            }));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        }
    }

    [Fact]
    public void Fail_closed_invariant_tracks_all_context_origins_across_reassigned_and_multi_context_builder_aliases()
    {
        // 1. PRRT_kwDOS4xeu87LM0aV: Untyped builder local reassigned from OtherContext to OrdersContext
        // and calling UseSqlServer alongside AddDbContext<OrdersContext>(UseNpgsql) -> MUST emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        DbContextOptionsBuilder shared = new DbContextOptionsBuilder<OtherContext>();
                        shared = new DbContextOptionsBuilder<OrdersContext>();
                        shared.UseSqlServer(sqlConn, b => b.MigrationsAssembly("Orders.Migrations"));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var gap = Assert.Single(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            Assert.Equal("postgresql,sqlserver", gap.Properties["configuredProviders"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 2. Sibling: Ternary between two generic builders calling UseSqlServer -> MUST emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, bool flag, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        DbContextOptionsBuilder shared = flag
                            ? new DbContextOptionsBuilder<OtherContext>()
                            : new DbContextOptionsBuilder<OrdersContext>();
                        shared.UseSqlServer(sqlConn, b => b.MigrationsAssembly("Orders.Migrations"));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 3. Sibling: Reassigned multi-context alias passed to opaque helper (and array containing both builders) -> MUST emit ProviderConfigurationWrapperUnavailable for OrdersContext!
        var helperBodies = new[]
        {
            "DbContextOptionsBuilder shared = new DbContextOptionsBuilder<OtherContext>(); shared = new DbContextOptionsBuilder<OrdersContext>(); ConfigureHelper(shared);",
            "ConfigureArray(new object[] { new DbContextOptionsBuilder<OtherContext>(), new DbContextOptionsBuilder<OrdersContext>() });"
        };
        foreach (var body in helperBodies)
        {
            using var repo = new TempDirectory();
            using var output = new TempDirectory();
            BuildFx11Repo(repo.Path, customProgramSource: $$"""
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        {{body}}
                    }
                    private static void ConfigureHelper(DbContextOptionsBuilder b) => b.UseSqlServer("Server=other");
                    private static void ConfigureArray(object[] items) { }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 4. Sibling: Sole provider configured through alias reassigned to untyped new DbContextOptionsBuilder() -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(bool flag, string pgConn)
                    {
                        DbContextOptionsBuilder b = new DbContextOptionsBuilder<OrdersContext>();
                        if (flag) b = new DbContextOptionsBuilder();
                        b.UseNpgsql(pgConn, r => r.MigrationsAssembly("Orders.Migrations"));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 5. Positive control: Single-context untyped alias never reassigned to another builder still resolves cleanly!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(string pgConn)
                    {
                        DbContextOptionsBuilder b = new DbContextOptionsBuilder<OrdersContext>();
                        b.UseNpgsql(pgConn, r => r.MigrationsAssembly("Orders.Migrations"));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        }
    }

    [Fact]
    public void Fail_closed_invariant_resolves_builder_aliases_and_control_flow_in_top_level_statements_and_constructors()
    {
        // 1. PRRT_kwDOS4xeu87LM98Y: Minimal-hosting top-level statements (no MethodDeclarationSyntax) with untyped builder alias
        // calling UseSqlServer alongside AddDbContext<OrdersContext>(UseNpgsql) -> MUST emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, apiExe: true, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                IServiceCollection services = null!;
                services.AddDbContext<OrdersContext>(o => o.UseNpgsql("Host=pg", b => b.MigrationsAssembly("Orders.Migrations")));
                DbContextOptionsBuilder shared = new DbContextOptionsBuilder<OrdersContext>();
                shared.UseSqlServer("Server=sql", b => b.MigrationsAssembly("Orders.Migrations"));
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var gap = Assert.Single(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            Assert.Equal("postgresql,sqlserver", gap.Properties["configuredProviders"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 2. Sibling: Untyped builder alias inside a constructor (ConstructorDeclarationSyntax, no MethodDeclarationSyntax)
        // calling conflicting UseSqlServer -> MUST emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public sealed class Startup
                {
                    public Startup(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        DbContextOptionsBuilder shared = new DbContextOptionsBuilder<OrdersContext>();
                        shared.UseSqlServer(sqlConn, b => b.MigrationsAssembly("Orders.Migrations"));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 3. Sibling: Early return or branch in top-level statements before sole provider call -> MUST keep scope unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, apiExe: true, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Orders.Data;
                if (args.Length > 0) return;
                var builder = new DbContextOptionsBuilder<OrdersContext>();
                builder.UseNpgsql("Host=pg", b => b.MigrationsAssembly("Orders.Migrations"));
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal("runtime-conditioned-provider", resolved.Properties["reason"]);
        }

        // 4. Positive control: Unconditional untyped alias in top-level statements resolves postgresql cleanly!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, apiExe: true, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Orders.Data;
                DbContextOptionsBuilder shared = new DbContextOptionsBuilder<OrdersContext>();
                shared.UseNpgsql("Host=pg", b => b.MigrationsAssembly("Orders.Migrations"));
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        }
    }

    [Fact]
    public void Fail_closed_invariant_propagates_generic_wrapper_gaps_to_callers_and_tracks_untyped_field_property_and_return_origins()
    {
        // 1. PRRT_kwDOS4xeu87LNCH2: Generic helper Register<TContext>(services) calling AddDbContext<TContext>(UseSqlServer)
        // invoked as Register<OrdersContext>(services) alongside AddDbContext<OrdersContext>(UseNpgsql) -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        Register<OrdersContext>(services, sqlConn);
                    }
                    private static void Register<TContext>(IServiceCollection services, string conn) where TContext : DbContext
                        => services.AddDbContext<TContext>(o => o.UseSqlServer(conn, b => b.MigrationsAssembly("Orders.Migrations")));
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable"
                && !string.IsNullOrWhiteSpace(f.Properties.GetValueOrDefault("contextTypeSymbolId")));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 2. Sibling of PRRT_kwDOS4xeu87LNCH2: Generic wrapper TYPE DbRegistrar<OrdersContext>.Register(services) -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class DbRegistrar<TContext> where TContext : DbContext
                {
                    public static void Register(IServiceCollection services, string conn)
                        => services.AddDbContext<TContext>(o => o.UseSqlServer(conn));
                }
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        DbRegistrar<OrdersContext>.Register(services, sqlConn);
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 3. Positive control for PRRT_kwDOS4xeu87LNCH2: Generic wrapper invoked ONLY for OtherContext + unrelated generic Log<OrdersContext>()
        // MUST NOT block OrdersContext from resolving postgresql!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        Register<OtherContext>(services, sqlConn);
                        _ = LogContext<OrdersContext>();
                    }
                    private static void Register<TContext>(IServiceCollection services, string conn) where TContext : DbContext
                        => services.AddDbContext<TContext>(o => o.UseSqlServer(conn));
                    private static string LogContext<TContext>() where TContext : DbContext => typeof(TContext).Name;
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        }

        // 4. PRRT_kwDOS4xeu87LNCH6: Untyped static field initializer `static DbContextOptionsBuilder shared = new DbContextOptionsBuilder<OrdersContext>();`
        // + `shared.UseSqlServer(sqlConn)` alongside AddDbContext<OrdersContext>(UseNpgsql) -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    private static DbContextOptionsBuilder shared = new DbContextOptionsBuilder<OrdersContext>();
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                        shared.UseSqlServer(sqlConn, b => b.MigrationsAssembly("Orders.Migrations"));
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 5. Sibling of PRRT_kwDOS4xeu87LNCH6: Cross-file untyped field initializer mutated in another file -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path,
                extraApiFileName: "SharedHolder.cs",
                extraApiSource: """
                    using Microsoft.EntityFrameworkCore;
                    using Orders.Data;
                    namespace Orders.Api;
                    public static class SharedHolder
                    {
                        public static DbContextOptionsBuilder Shared = new DbContextOptionsBuilder<OrdersContext>();
                    }
                    """);
            Write(repo.Path, "Orders.Api/Mutator.cs", """
                using Microsoft.EntityFrameworkCore;
                namespace Orders.Api;
                public static class Mutator
                {
                    public static void Mutate(string sqlConn) => SharedHolder.Shared.UseSqlServer(sqlConn);
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 6. Sibling of PRRT_kwDOS4xeu87LNCH6: Untyped property initializer and type-erased method return -> MUST stay unknown!
        var erasedBodies = new[]
        {
            """
            private static DbContextOptionsBuilder Shared { get; } = new DbContextOptionsBuilder<OrdersContext>();
            public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
            {
                services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                Shared.UseSqlServer(sqlConn);
            }
            """,
            """
            private static DbContextOptionsBuilder CreateErased() => new DbContextOptionsBuilder<OrdersContext>();
            public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
            {
                services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                CreateErased().UseSqlServer(sqlConn);
            }
            """
        };
        foreach (var members in erasedBodies)
        {
            using var repo = new TempDirectory();
            using var output = new TempDirectory();
            BuildFx11Repo(repo.Path, customProgramSource: $$"""
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    {{members}}
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }
    }

    [Fact]
    public void Fail_closed_invariant_includes_inherited_OnConfiguring_and_captured_options_builders_in_nested_lambdas()
    {
        // 1. PRRT_kwDOS4xeu87LNINw: OrdersContext inherits OnConfiguring(UseSqlServer) from BaseOrdersContext
        // while AddDbContext<OrdersContext> configures UseNpgsql -> MUST emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "Orders.Data/Orders.Data.csproj", Csproj("Orders.Data", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Microsoft.EntityFrameworkCore.SqlServer.dll"]));
            Write(repo.Path, "Orders.Data/OrdersContext.cs", """
                using Microsoft.EntityFrameworkCore;
                namespace Orders.Data;
                public abstract class BaseOrdersContext(DbContextOptions options) : DbContext(options)
                {
                    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
                        => optionsBuilder.UseSqlServer("Server=base");
                }
                public sealed class OrdersContext(DbContextOptions<OrdersContext> options) : BaseOrdersContext(options) { }
                """);
            Write(repo.Path, "Orders.Migrations/Orders.Migrations.csproj", Csproj("Orders.Migrations", refsDir,
                includeEfCore: true, includeRelational: true,
                projectRefs: ["../Orders.Data/Orders.Data.csproj"]));
            Write(repo.Path, "Orders.Migrations/Init.cs", """
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                using Orders.Data;
                namespace Orders.Migrations;
                [DbContext(typeof(OrdersContext))]
                public sealed class Init : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                    protected override void Down(MigrationBuilder b) { }
                }
                """);
            Write(repo.Path, "Orders.Api/Orders.Api.csproj", Csproj("Orders.Api", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"],
                projectRefs: ["../Orders.Data/Orders.Data.csproj", "../Orders.Migrations/Orders.Migrations.csproj"]));
            Write(repo.Path, "Orders.Api/Program.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                        => services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                }
                """);

            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var gap = Assert.Single(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            Assert.Equal("postgresql,sqlserver", gap.Properties["configuredProviders"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 2. Sibling of PRRT_kwDOS4xeu87LNINw: Inherited OnConfiguring passes builder to opaque helper -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "Orders.Data/Orders.Data.csproj", Csproj("Orders.Data", refsDir, includeEfCore: true));
            Write(repo.Path, "Orders.Data/OrdersContext.cs", """
                using Microsoft.EntityFrameworkCore;
                namespace Orders.Data;
                public abstract class BaseOrdersContext(DbContextOptions options) : DbContext(options)
                {
                    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => ConfigureOpaque(optionsBuilder);
                    private static void ConfigureOpaque(DbContextOptionsBuilder b) { }
                }
                public sealed class OrdersContext(DbContextOptions<OrdersContext> options) : BaseOrdersContext(options) { }
                """);
            Write(repo.Path, "Orders.Migrations/Orders.Migrations.csproj", Csproj("Orders.Migrations", refsDir,
                includeEfCore: true, includeRelational: true,
                projectRefs: ["../Orders.Data/Orders.Data.csproj"]));
            Write(repo.Path, "Orders.Migrations/Init.cs", """
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                using Orders.Data;
                namespace Orders.Migrations;
                [DbContext(typeof(OrdersContext))]
                public sealed class Init : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                    protected override void Down(MigrationBuilder b) { }
                }
                """);
            Write(repo.Path, "Orders.Api/Orders.Api.csproj", Csproj("Orders.Api", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"],
                projectRefs: ["../Orders.Data/Orders.Data.csproj", "../Orders.Migrations/Orders.Migrations.csproj"]));
            Write(repo.Path, "Orders.Api/Program.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                        => services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                }
                """);

            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal("opaque-wrapper-unavailable", resolved.Properties["reason"]);
        }

        // 3. Positive control for PRRT_kwDOS4xeu87LNINw: BaseOrdersContext without OnConfiguring override resolves postgresql cleanly!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "Orders.Data/Orders.Data.csproj", Csproj("Orders.Data", refsDir, includeEfCore: true));
            Write(repo.Path, "Orders.Data/OrdersContext.cs", """
                using Microsoft.EntityFrameworkCore;
                namespace Orders.Data;
                public abstract class BaseOrdersContext(DbContextOptions options) : DbContext(options) { }
                public sealed class OrdersContext(DbContextOptions<OrdersContext> options) : BaseOrdersContext(options) { }
                """);
            Write(repo.Path, "Orders.Migrations/Orders.Migrations.csproj", Csproj("Orders.Migrations", refsDir,
                includeEfCore: true, includeRelational: true,
                projectRefs: ["../Orders.Data/Orders.Data.csproj"]));
            Write(repo.Path, "Orders.Migrations/Init.cs", """
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                using Orders.Data;
                namespace Orders.Migrations;
                [DbContext(typeof(OrdersContext))]
                public sealed class Init : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("orders");
                    protected override void Down(MigrationBuilder b) { }
                }
                """);
            Write(repo.Path, "Orders.Api/Orders.Api.csproj", Csproj("Orders.Api", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"],
                projectRefs: ["../Orders.Data/Orders.Data.csproj", "../Orders.Migrations/Orders.Migrations.csproj"]));
            Write(repo.Path, "Orders.Api/Program.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                        => services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                }
                """);

            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        }

        // 4. PRRT_kwDOS4xeu87LNINx: Captured options builder in nested lambda inside AddDbContext<OrdersContext>
        // (o.UseNpgsql(...); Action configure = () => o.UseSqlServer(...); configure();) -> MUST emit MultipleProvidersConfiguredForContext!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o =>
                        {
                            o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations"));
                            Action configure = () => o.UseSqlServer(sqlConn);
                            configure();
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var gap = Assert.Single(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            Assert.Equal("postgresql,sqlserver", gap.Properties["configuredProviders"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 5. Sibling of PRRT_kwDOS4xeu87LNINx: Sole provider inside nested lambda AND unresolved provider inside nested lambda -> MUST stay unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                    {
                        services.AddDbContext<OrdersContext>(o =>
                        {
                            Action configure = () => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations"));
                            configure();
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal("runtime-conditioned-provider", resolved.Properties["reason"]);
        }

        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqliteConn)
                    {
                        services.AddDbContext<OrdersContext>(o =>
                        {
                            o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations"));
                            Action configure = () => o.UseSqlite(sqliteConn);
                            configure();
                        });
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.Properties.GetValueOrDefault("gapKind") == "SemanticBindingUnavailable");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }
    }

    [Fact]
    public void Fail_closed_invariant_preserves_constructed_generic_context_identities_and_inspects_disabled_sibling_registrations()
    {
        // 1. PRRT_kwDOS4xeu87LNOAi: Closed generic contexts TenantContext<TenantA> and TenantContext<TenantB> MUST keep distinct
        // linking keys so registering only TenantContext<TenantA> NEVER resolves migrations attributed to TenantContext<TenantB>!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            var refsDir = WriteStubRefs(repo.Path);
            Write(repo.Path, "MultiTenant/MultiTenant.csproj", Csproj("MultiTenant", refsDir,
                includeEfCore: true, includeRelational: true,
                providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"]));
            Write(repo.Path, "MultiTenant/Contexts.cs", """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                using Microsoft.Extensions.DependencyInjection;
                namespace MultiTenant;
                public sealed class TenantA { }
                public sealed class TenantB { }
                public class TenantContext<TTenant>(DbContextOptions<TenantContext<TTenant>> options) : DbContext(options) { }
                [DbContext(typeof(TenantContext<TenantA>))]
                public sealed class InitA : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("a_items");
                    protected override void Down(MigrationBuilder b) { }
                }
                [DbContext(typeof(TenantContext<TenantB>))]
                public sealed class InitB : Migration
                {
                    protected override void Up(MigrationBuilder b) => b.DropTable("b_items");
                    protected override void Down(MigrationBuilder b) { }
                }
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn)
                        => services.AddDbContext<TenantContext<TenantA>>(o => o.UseNpgsql(pgConn));
                }
                """);

            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var scopes = scan.Facts.Where(f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved).ToArray();
            Assert.Equal(2, scopes.Length);

            var scopeA = Assert.Single(scopes, s => s.Properties["migrationTypeName"].EndsWith("InitA", StringComparison.Ordinal));
            Assert.Equal("postgresql", scopeA.Properties["providerScope"]);
            Assert.Equal("resolved", scopeA.Properties["resolutionStatus"]);

            var scopeB = Assert.Single(scopes, s => s.Properties["migrationTypeName"].EndsWith("InitB", StringComparison.Ordinal));
            Assert.Equal("unknown", scopeB.Properties["providerScope"]);
            Assert.Equal("no-provider-configured-for-context", scopeB.Properties["reason"]);
            Assert.NotEqual(scopeA.Properties["contextTypeSymbolId"], scopeB.Properties["contextTypeSymbolId"]);
        }

        // 2. PRRT_kwDOS4xeu87LNOAj: Active AddDbContext<OrdersContext>(UseNpgsql) with sibling disabled #if AddDbContext<OrdersContext>(UseSqlServer)
        // -> MUST emit MultipleProvidersConfiguredForContext (conditionallyCompiled=true) and keep scope unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                #if USE_SQLSERVER
                        services.AddDbContext<OrdersContext>(o => o.UseSqlServer(sqlConn, b => b.MigrationsAssembly("Orders.Migrations")));
                #endif
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var gap = Assert.Single(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            Assert.Equal("postgresql,sqlserver", gap.Properties["configuredProviders"]);
            Assert.Equal("true", gap.Properties["conditionallyCompiled"]);
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
            Assert.Equal(EvidenceTiers.Tier4Unknown, resolved.EvidenceTier);
        }

        // 3. Sibling of PRRT_kwDOS4xeu87LNOAj: Disabled #if design-time factory for OrdersContext -> MUST keep scope unknown!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, extraApiFileName: "DesignTimeFactory.cs", extraApiSource: """
                #if ENABLE_DESIGN_TIME_SQLSERVER
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Design;
                using Orders.Data;
                namespace Orders.Api;
                public sealed class OrdersDesignTimeFactory : IDesignTimeDbContextFactory<OrdersContext>
                {
                    public OrdersContext CreateDbContext(string[] args)
                    {
                        var builder = new DbContextOptionsBuilder<OrdersContext>();
                        builder.UseSqlServer("Server=local", b => b.MigrationsAssembly("Orders.Migrations"));
                        return new OrdersContext(builder.Options);
                    }
                }
                #endif
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            Assert.Contains(scan.Facts, f => f.FactType == FactTypes.AnalysisGap
                && f.Properties.GetValueOrDefault("gapKind") == "MultipleProvidersConfiguredForContext");
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("unknown", resolved.Properties["providerScope"]);
        }

        // 4. Positive control for PRRT_kwDOS4xeu87LNOAj: Disabled #if registration for an UNRELATED context (OtherContext)
        // MUST NOT block OrdersContext from resolving postgresql!
        using (var repo = new TempDirectory())
        using (var output = new TempDirectory())
        {
            BuildFx11Repo(repo.Path, customProgramSource: """
                using Microsoft.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                using Orders.Data;
                namespace Orders.Api;
                public static class Startup
                {
                    public static void Configure(IServiceCollection services, string pgConn, string sqlConn)
                    {
                        services.AddDbContext<OrdersContext>(o => o.UseNpgsql(pgConn, b => b.MigrationsAssembly("Orders.Migrations")));
                #if USE_OTHER_SQLSERVER
                        services.AddDbContext<OtherContext>(o => o.UseSqlServer(sqlConn));
                #endif
                    }
                }
                """);
            var scan = ScanEngine.Scan(new ScanOptions(repo.Path, output.Path));
            var resolved = Assert.Single(scan.Facts, f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved);
            Assert.Equal("postgresql", resolved.Properties["providerScope"]);
            Assert.Equal("resolved", resolved.Properties["resolutionStatus"]);
        }
    }

    [Fact]
    public async Task Reporting_consumers_validate_provenance_for_efcore_linkage_facts_and_reject_stale_or_mismatched_rows()
    {
        using var repo = new TempDirectory();
        using var scanOut = new TempDirectory();
        BuildFx11Repo(repo.Path);
        var scan = ScanEngine.Scan(new ScanOptions(repo.Path, scanOut.Path));
        var commitSha = new string('b', 40);
        var manifest = scan.Manifest with { CommitSha = commitSha };
        var validFacts = scan.Facts
            .Where(f => f.RuleId is RuleIds.DatabaseFrameworkMigrationDeclaration
                or RuleIds.DatabaseFrameworkMigrationContextLink
                or RuleIds.DatabaseEfCoreProviderConfig
                or RuleIds.DatabaseFrameworkMigrationProviderScope)
            .Select(f => f with { CommitSha = commitSha })
            .ToArray();

        var validContextLink = Assert.Single(validFacts, f => f.RuleId == RuleIds.DatabaseFrameworkMigrationContextLink);
        var validProviderConfig = Assert.Single(validFacts, f => f.RuleId == RuleIds.DatabaseEfCoreProviderConfig);
        var validProviderScope = Assert.Single(validFacts, f => f.RuleId == RuleIds.DatabaseFrameworkMigrationProviderScope);

        var invalidFacts = new[]
        {
            validContextLink with
            {
                FactId = "bad-ctx-version",
                Evidence = validContextLink.Evidence with { ExtractorVersion = "framework-migration/9.9.9" }
            },
            validProviderConfig with
            {
                FactId = "bad-cfg-commit",
                CommitSha = new string('c', 40)
            },
            validProviderScope with
            {
                FactId = "bad-scope-extractor",
                Evidence = validProviderScope.Evidence with { ExtractorId = "WrongExtractor" }
            },
            validProviderScope with
            {
                FactId = "bad-scope-version",
                Evidence = validProviderScope.Evidence with { ExtractorVersion = "efcore-migration-context-link/9.9.9" }
            }
        };

        var allFacts = validFacts.Concat(invalidFacts).ToArray();

        // 1. StaticHtmlEvidenceExplorer (PRRT_kwDOS4xeu87LLsjw): accepts valid rows with static-boundary limitations and omits all 4 invalid rows with FrameworkMigrationMetadataUnavailableRuleId!
        using var explorerDir = new TempDirectory();
        var explorerInput = Path.Combine(explorerDir.Path, "scan");
        var explorerOutput = Path.Combine(explorerDir.Path, "explorer");
        Directory.CreateDirectory(explorerInput);
        await ManifestWriter.WriteAsync(Path.Combine(explorerInput, "scan-manifest.json"), manifest);
        await JsonlFactWriter.WriteAsync(Path.Combine(explorerInput, "facts.ndjson"), allFacts);
        await File.WriteAllTextAsync(Path.Combine(explorerInput, "index.sqlite"), "fixture");
        await File.WriteAllTextAsync(Path.Combine(explorerInput, "report.md"), "# fixture\n");

        var explorer = await StaticHtmlEvidenceExplorer.GenerateAsync(new StaticHtmlEvidenceExplorerOptions(explorerInput, explorerOutput));
        Assert.Single(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.DatabaseFrameworkMigrationContextLink);
        Assert.Single(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.DatabaseEfCoreProviderConfig);
        Assert.Single(explorer.Data.EvidenceRows, r => r.RuleId == RuleIds.DatabaseFrameworkMigrationProviderScope);
        var explorerMetadataGaps = explorer.Data.Gaps
            .Where(g => g.RuleId == StaticHtmlEvidenceExplorer.FrameworkMigrationMetadataUnavailableRuleId)
            .ToArray();
        Assert.Equal(invalidFacts.Length, explorerMetadataGaps.Length);

        // 2. DatabaseDesignReviewReporter & ReleaseReviewReporter: reject stale/wrong extractor/commit rows with provenance gaps!
        using var reportDir = new TempDirectory();
        var beforeIdx = Path.Combine(reportDir.Path, "before.sqlite");
        var afterIdx = Path.Combine(reportDir.Path, "after.sqlite");
        SqliteIndexWriter.Write(beforeIdx, manifest with { ScanId = "scan-before" }, []);
        SqliteIndexWriter.Write(afterIdx, manifest, allFacts);

        var designReview = await DatabaseDesignReviewReporter.WriteAsync(
            new DatabaseDesignReviewOptions(afterIdx, Path.Combine(reportDir.Path, "design")));
        var designProvFactIds = designReview.Report.Gaps
            .Where(g => g.GapKind == "FrameworkMigrationEvidenceProvenanceUnavailable")
            .SelectMany(g => g.SupportingFactIds)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var invalid in invalidFacts)
        {
            Assert.Contains(invalid.FactId, designProvFactIds);
        }
        Assert.Single(designReview.Report.GlobalObjects, o => o.EvidenceKind == "framework-migration-provider-scope");

        var releaseReview = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeIdx, afterIdx, Path.Combine(reportDir.Path, "release"), Scope: "sql-evidence"));
        Assert.Contains(releaseReview.Report.SqlEvidence.Gaps, g =>
            g.GapKind is "FrameworkMigrationEvidenceProvenanceUnavailable" or "ExtractorProvenanceUnavailable");
        Assert.DoesNotContain(releaseReview.Report.SqlEvidence.Findings, f =>
            f.SupportingFactIds.Any(id => invalidFacts.Any(inv => id.EndsWith(inv.FactId, StringComparison.Ordinal))));

        // Clean valid + same-commit wrong-version index verifies per-fact version rejection in ReleaseReviewReporter.
        var versionMismatchIdx = Path.Combine(reportDir.Path, "after-version.sqlite");
        SqliteIndexWriter.Write(versionMismatchIdx, manifest, validFacts.Append(invalidFacts[3]).ToArray());
        var versionReleaseReview = await ReleaseReviewReporter.WriteAsync(
            new ReleaseReviewOptions(beforeIdx, versionMismatchIdx, Path.Combine(reportDir.Path, "release-version"), Scope: "sql-evidence"));
        Assert.Single(versionReleaseReview.Report.SqlEvidence.Findings, f => f.RuleId == RuleIds.DatabaseFrameworkMigrationProviderScope);
        Assert.Contains(versionReleaseReview.Report.SqlEvidence.Gaps, g =>
            g.GapKind == "FrameworkMigrationEvidenceProvenanceUnavailable"
            && g.SupportingFactIds.Any(id => id.EndsWith("bad-scope-version", StringComparison.Ordinal)));
    }

    [Fact]
    public void Rule_catalog_registers_all_new_efcore_migration_context_provider_rules_with_limitations()
    {
        var catalog = File.ReadAllText(Path.Combine(FindRepoRoot(), "rules", "rule-catalog.yml"));
        foreach (var ruleId in new[]
        {
            RuleIds.DatabaseFrameworkMigrationContextLink,
            RuleIds.DatabaseEfCoreProviderConfig,
            RuleIds.DatabaseFrameworkMigrationProviderScope
        })
        {
            Assert.Contains($"  - id: {ruleId}", catalog, StringComparison.Ordinal);
        }
    }

    private static void BuildFx11Repo(
        string root,
        string? brokenLink = null,
        bool includeLooseSql = false,
        string? customProgramSource = null,
        string? extraApiFileName = null,
        string? extraApiSource = null,
        string connectionStringLiteral = "Host=localhost;Database=orders",
        bool apiExe = false)
    {
        var refsDir = WriteStubRefs(root);

        Write(root, "Orders.Data/Orders.Data.csproj", Csproj("Orders.Data", refsDir, includeEfCore: true));
        Write(root, "Orders.Data/OrdersContext.cs", """
            using Microsoft.EntityFrameworkCore;
            namespace Orders.Data
            {
                public sealed class OrdersContext(DbContextOptions<OrdersContext> options) : DbContext(options) { }
                public sealed class OtherContext(DbContextOptions<OtherContext> options) : DbContext(options) { }
            }
            namespace Billing.Data
            {
                public sealed class OrdersContext(DbContextOptions<OrdersContext> options) : DbContext(options) { }
            }
            """);

        Write(root, "Orders.Migrations/Orders.Migrations.csproj", Csproj("Orders.Migrations", refsDir,
            includeEfCore: true, includeRelational: true,
            projectRefs: ["../Orders.Data/Orders.Data.csproj"]));
        Write(root, "Orders.Migrations/Init.cs", """
            using Microsoft.EntityFrameworkCore.Migrations;
            namespace Orders.Migrations;
            public partial class Init : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("orders");
                protected override void Down(MigrationBuilder migrationBuilder) { }
            }
            """);

        var designerSource = brokenLink switch
        {
            "missing-dbcontext-attribute" => """
                using Microsoft.EntityFrameworkCore.Migrations;
                namespace Orders.Migrations;
                [Migration("20260101_Init")]
                partial class Init { }
                """,
            "mismatched-dbcontext-attribute" => """
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                using Orders.Data;
                namespace Orders.Migrations;
                [DbContext(typeof(OtherContext))]
                [Migration("20260101_Init")]
                partial class Init { }
                """,
            _ => """
                using Microsoft.EntityFrameworkCore.Infrastructure;
                using Microsoft.EntityFrameworkCore.Migrations;
                using Orders.Data;
                namespace Orders.Migrations;
                [DbContext(typeof(OrdersContext))]
                [Migration("20260101_Init")]
                partial class Init { }
                """
        };
        Write(root, "Orders.Migrations/Init.Designer.cs", designerSource);

        if (includeLooseSql)
        {
            Write(root, "Orders.Migrations/loose.sql", "CREATE TABLE loose_orders (id bigint, status text NOT NULL);\n");
        }

        var apiProjectRefs = brokenLink switch
        {
            "missing-project-reference" => new[] { "../Orders.Data/Orders.Data.csproj" },
            "conditional-project-reference" => new[] { "../Orders.Data/Orders.Data.csproj" },
            _ => new[] { "../Orders.Data/Orders.Data.csproj", "../Orders.Migrations/Orders.Migrations.csproj" }
        };
        var extraItemGroup = brokenLink == "conditional-project-reference"
            ? """
              <ItemGroup Condition="'$(IncludeMigrations)' == 'true'">
                <ProjectReference Include="../Orders.Migrations/Orders.Migrations.csproj" />
              </ItemGroup>
              """
            : string.Empty;
        if (apiExe)
        {
            extraItemGroup = "<PropertyGroup><OutputType>Exe</OutputType></PropertyGroup>\n" + extraItemGroup;
        }

        Write(root, "Orders.Api/Orders.Api.csproj", Csproj("Orders.Api", refsDir,
            includeEfCore: true, includeRelational: true,
            providerDlls: ["Npgsql.EntityFrameworkCore.PostgreSQL.dll", "Microsoft.EntityFrameworkCore.SqlServer.dll"],
            projectRefs: apiProjectRefs,
            extraXml: extraItemGroup));

        var registeredContext = brokenLink == "namespace-collision" ? "Billing.Data.OrdersContext" : "Orders.Data.OrdersContext";
        var optionsCall = brokenLink switch
        {
            "wrong-migrations-assembly" => $"options.UseNpgsql(\"{connectionStringLiteral}\", b => b.MigrationsAssembly(\"Wrong.Migrations\"))",
            "missing-migrations-assembly" => $"options.UseNpgsql(\"{connectionStringLiteral}\")",
            "dynamic-migrations-assembly" => $"options.UseNpgsql(\"{connectionStringLiteral}\", b => b.MigrationsAssembly(GetAssembly()))",
            _ => $"options.UseNpgsql(\"{connectionStringLiteral}\", b => b.MigrationsAssembly(\"Orders.Migrations\"))"
        };

        var programSource = customProgramSource ?? $$"""
            using Microsoft.EntityFrameworkCore;
            using Microsoft.Extensions.DependencyInjection;
            namespace Orders.Api;
            public static class Startup
            {
                private static string GetAssembly() => "Orders.Migrations";
                public static void Configure(IServiceCollection services)
                {
                    services.AddDbContext<{{registeredContext}}>(options => {{optionsCall}});
                }
            }
            """;
        Write(root, "Orders.Api/Program.cs", programSource);

        if (extraApiFileName is not null && extraApiSource is not null)
        {
            Write(root, $"Orders.Api/{extraApiFileName}", extraApiSource);
        }
    }

    private static string WriteStubRefs(string repoRoot)
    {
        var refsDir = Path.Combine(repoRoot, "_refs");
        Directory.CreateDirectory(refsDir);
        foreach (var pair in ProviderStubBytesCache.Value)
        {
            File.WriteAllBytes(Path.Combine(refsDir, pair.Key), pair.Value);
        }
        return refsDir;
    }

    private static string Csproj(
        string assemblyName,
        string refsDir,
        bool includeEfCore = false,
        bool includeRelational = false,
        string[]? providerDlls = null,
        string[]? projectRefs = null,
        string extraXml = "")
    {
        var sb = new StringBuilder();
        sb.AppendLine("<Project Sdk=\"Microsoft.NET.Sdk\">");
        sb.AppendLine("  <PropertyGroup>");
        sb.AppendLine("    <TargetFramework>net10.0</TargetFramework>");
        sb.AppendLine($"    <AssemblyName>{assemblyName}</AssemblyName>");
        sb.AppendLine("    <ImplicitUsings>enable</ImplicitUsings>");
        sb.AppendLine("    <Nullable>enable</Nullable>");
        sb.AppendLine("  </PropertyGroup>");
        sb.AppendLine("  <ItemGroup>");
        if (includeEfCore)
        {
            var efDir = Path.GetDirectoryName(typeof(DbContext).Assembly.Location)!;
            foreach (var full in Directory.GetFiles(efDir, "Microsoft.EntityFrameworkCore*.dll")
                .Concat(Directory.GetFiles(efDir, "Microsoft.Extensions.*.dll"))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(p => p, StringComparer.Ordinal))
            {
                var fileName = Path.GetFileName(full);
                if (!includeRelational && fileName.Equals("Microsoft.EntityFrameworkCore.Relational.dll", StringComparison.OrdinalIgnoreCase))
                    continue;
                sb.AppendLine($"    <Reference Include=\"{Path.GetFileNameWithoutExtension(fileName)}\"><HintPath>{full}</HintPath></Reference>");
            }
        }
        else if (includeRelational)
        {
            var relPath = typeof(Migration).Assembly.Location;
            sb.AppendLine($"    <Reference Include=\"Microsoft.EntityFrameworkCore.Relational\"><HintPath>{relPath}</HintPath></Reference>");
        }
        foreach (var providerDll in providerDlls ?? [])
        {
            sb.AppendLine($"    <Reference Include=\"{Path.GetFileNameWithoutExtension(providerDll)}\"><HintPath>{Path.Combine(refsDir, providerDll)}</HintPath></Reference>");
        }
        foreach (var projectRef in projectRefs ?? [])
        {
            sb.AppendLine($"    <ProjectReference Include=\"{projectRef}\" />");
        }
        sb.AppendLine("  </ItemGroup>");
        if (!string.IsNullOrWhiteSpace(extraXml))
        {
            sb.AppendLine(extraXml);
        }
        sb.AppendLine("</Project>");
        return sb.ToString();
    }

    private static IReadOnlyDictionary<string, byte[]> CreateProviderStubAssemblies()
    {
        var msPublicKey = typeof(Migration).Assembly.GetName().GetPublicKey()!.ToImmutableArray();
        var refs = PlatformReferenceCache.Value;
        return new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Npgsql.EntityFrameworkCore.PostgreSQL.dll"] = CompileStub(
                "Npgsql.EntityFrameworkCore.PostgreSQL",
                """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                namespace Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure
                {
                    public sealed class NpgsqlOptionsExtension : RelationalOptionsExtension
                    {
                        public override DbContextOptionsExtensionInfo Info => throw new NotImplementedException();
                        protected override RelationalOptionsExtension Clone() => throw new NotImplementedException();
                        public override void ApplyServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                    }
                    public sealed class NpgsqlDbContextOptionsBuilder : RelationalDbContextOptionsBuilder<NpgsqlDbContextOptionsBuilder, NpgsqlOptionsExtension>
                    {
                        public NpgsqlDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder) : base(optionsBuilder) { }
                    }
                }
                namespace Microsoft.EntityFrameworkCore
                {
                    using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
                    public static class NpgsqlDbContextOptionsBuilderExtensions
                    {
                        public static DbContextOptionsBuilder UseNpgsql(this DbContextOptionsBuilder optionsBuilder, string? connectionString = null, Action<NpgsqlDbContextOptionsBuilder>? npgsqlOptionsAction = null) => optionsBuilder;
                        public static DbContextOptionsBuilder<TContext> UseNpgsql<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder, string? connectionString = null, Action<NpgsqlDbContextOptionsBuilder>? npgsqlOptionsAction = null) where TContext : DbContext => optionsBuilder;
                    }
                }
                """,
                refs),
            ["Microsoft.EntityFrameworkCore.SqlServer.dll"] = CompileStub(
                "Microsoft.EntityFrameworkCore.SqlServer",
                """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                namespace Microsoft.EntityFrameworkCore.Infrastructure
                {
                    public sealed class SqlServerOptionsExtension : RelationalOptionsExtension
                    {
                        public override DbContextOptionsExtensionInfo Info => throw new NotImplementedException();
                        protected override RelationalOptionsExtension Clone() => throw new NotImplementedException();
                        public override void ApplyServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                    }
                    public sealed class SqlServerDbContextOptionsBuilder : RelationalDbContextOptionsBuilder<SqlServerDbContextOptionsBuilder, SqlServerOptionsExtension>
                    {
                        public SqlServerDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder) : base(optionsBuilder) { }
                    }
                }
                namespace Microsoft.EntityFrameworkCore
                {
                    using Microsoft.EntityFrameworkCore.Infrastructure;
                    public static class SqlServerDbContextOptionsExtensions
                    {
                        public static DbContextOptionsBuilder UseSqlServer(this DbContextOptionsBuilder optionsBuilder, string? connectionString = null, Action<SqlServerDbContextOptionsBuilder>? sqlServerOptionsAction = null) => optionsBuilder;
                        public static DbContextOptionsBuilder<TContext> UseSqlServer<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder, string? connectionString = null, Action<SqlServerDbContextOptionsBuilder>? sqlServerOptionsAction = null) where TContext : DbContext => optionsBuilder;
                    }
                }
                """,
                refs,
                msPublicKey),
            ["Microsoft.EntityFrameworkCore.Sqlite.dll"] = CompileStub(
                "Microsoft.EntityFrameworkCore.Sqlite",
                """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                namespace Microsoft.EntityFrameworkCore.Infrastructure
                {
                    public sealed class SqliteOptionsExtension : RelationalOptionsExtension
                    {
                        public override DbContextOptionsExtensionInfo Info => throw new NotImplementedException();
                        protected override RelationalOptionsExtension Clone() => throw new NotImplementedException();
                        public override void ApplyServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                    }
                    public sealed class SqliteDbContextOptionsBuilder : RelationalDbContextOptionsBuilder<SqliteDbContextOptionsBuilder, SqliteOptionsExtension>
                    {
                        public SqliteDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder) : base(optionsBuilder) { }
                    }
                }
                namespace Microsoft.EntityFrameworkCore
                {
                    using Microsoft.EntityFrameworkCore.Infrastructure;
                    public static class SqliteDbContextOptionsBuilderExtensions
                    {
                        public static DbContextOptionsBuilder UseSqlite(this DbContextOptionsBuilder optionsBuilder, string? connectionString = null, Action<SqliteDbContextOptionsBuilder>? sqliteOptionsAction = null) => optionsBuilder;
                        public static DbContextOptionsBuilder<TContext> UseSqlite<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder, string? connectionString = null, Action<SqliteDbContextOptionsBuilder>? sqliteOptionsAction = null) where TContext : DbContext => optionsBuilder;
                    }
                }
                """,
                refs,
                msPublicKey),
            ["Pomelo.EntityFrameworkCore.MySql.dll"] = CompileStub(
                "Pomelo.EntityFrameworkCore.MySql",
                """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                namespace Microsoft.EntityFrameworkCore.Infrastructure
                {
                    public sealed class MySqlOptionsExtension : RelationalOptionsExtension
                    {
                        public override DbContextOptionsExtensionInfo Info => throw new NotImplementedException();
                        protected override RelationalOptionsExtension Clone() => throw new NotImplementedException();
                        public override void ApplyServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                    }
                    public sealed class MySqlDbContextOptionsBuilder : RelationalDbContextOptionsBuilder<MySqlDbContextOptionsBuilder, MySqlOptionsExtension>
                    {
                        public MySqlDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder) : base(optionsBuilder) { }
                    }
                }
                namespace Microsoft.EntityFrameworkCore
                {
                    using Microsoft.EntityFrameworkCore.Infrastructure;
                    public static class MySqlDbContextOptionsBuilderExtensions
                    {
                        public static DbContextOptionsBuilder UseMySql(this DbContextOptionsBuilder optionsBuilder, string? connectionString = null, Action<MySqlDbContextOptionsBuilder>? mySqlOptionsAction = null) => optionsBuilder;
                        public static DbContextOptionsBuilder<TContext> UseMySql<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder, string? connectionString = null, Action<MySqlDbContextOptionsBuilder>? mySqlOptionsAction = null) where TContext : DbContext => optionsBuilder;
                    }
                }
                """,
                refs),
            ["MySql.EntityFrameworkCore.dll"] = CompileStub(
                "MySql.EntityFrameworkCore",
                """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                namespace MySql.EntityFrameworkCore.Infrastructure
                {
                    public sealed class MySQLOptionsExtension : RelationalOptionsExtension
                    {
                        public override DbContextOptionsExtensionInfo Info => throw new NotImplementedException();
                        protected override RelationalOptionsExtension Clone() => throw new NotImplementedException();
                        public override void ApplyServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                    }
                    public sealed class MySQLDbContextOptionsBuilder : RelationalDbContextOptionsBuilder<MySQLDbContextOptionsBuilder, MySQLOptionsExtension>
                    {
                        public MySQLDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder) : base(optionsBuilder) { }
                    }
                }
                namespace Microsoft.EntityFrameworkCore
                {
                    using MySql.EntityFrameworkCore.Infrastructure;
                    public static class MySQLDbContextOptionsExtensions
                    {
                        public static DbContextOptionsBuilder UseMySQL(this DbContextOptionsBuilder optionsBuilder, string? connectionString = null, Action<MySQLDbContextOptionsBuilder>? mySqlOptionsAction = null) => optionsBuilder;
                        public static DbContextOptionsBuilder<TContext> UseMySQL<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder, string? connectionString = null, Action<MySQLDbContextOptionsBuilder>? mySqlOptionsAction = null) where TContext : DbContext => optionsBuilder;
                    }
                }
                """,
                refs),
            ["Oracle.EntityFrameworkCore.dll"] = CompileStub(
                "Oracle.EntityFrameworkCore",
                """
                using System;
                using Microsoft.EntityFrameworkCore;
                using Microsoft.EntityFrameworkCore.Infrastructure;
                namespace Oracle.EntityFrameworkCore.Infrastructure
                {
                    public sealed class OracleOptionsExtension : RelationalOptionsExtension
                    {
                        public override DbContextOptionsExtensionInfo Info => throw new NotImplementedException();
                        protected override RelationalOptionsExtension Clone() => throw new NotImplementedException();
                        public override void ApplyServices(Microsoft.Extensions.DependencyInjection.IServiceCollection services) { }
                    }
                    public sealed class OracleDbContextOptionsBuilder : RelationalDbContextOptionsBuilder<OracleDbContextOptionsBuilder, OracleOptionsExtension>
                    {
                        public OracleDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder) : base(optionsBuilder) { }
                    }
                }
                namespace Microsoft.EntityFrameworkCore
                {
                    using Oracle.EntityFrameworkCore.Infrastructure;
                    public static class OracleDbContextOptionsExtensions
                    {
                        public static DbContextOptionsBuilder UseOracle(this DbContextOptionsBuilder optionsBuilder, string? connectionString = null, Action<OracleDbContextOptionsBuilder>? oracleOptionsAction = null) => optionsBuilder;
                        public static DbContextOptionsBuilder<TContext> UseOracle<TContext>(this DbContextOptionsBuilder<TContext> optionsBuilder, string? connectionString = null, Action<OracleDbContextOptionsBuilder>? oracleOptionsAction = null) where TContext : DbContext => optionsBuilder;
                    }
                }
                """,
                refs)
        };
    }

    private static byte[] CompileStub(
        string assemblyName,
        string source,
        ImmutableArray<MetadataReference> references,
        ImmutableArray<byte> publicKey = default)
    {
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);
        if (!publicKey.IsDefaultOrEmpty)
        {
            options = options.WithCryptoPublicKey(publicKey).WithPublicSign(true);
        }
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source)],
            references,
            options);
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        Assert.True(emit.Success, $"Stub {assemblyName} failed to compile:\n{string.Join('\n', emit.Diagnostics)}");
        return stream.ToArray();
    }

    private static ImmutableArray<MetadataReference> CreatePlatformReferences()
    {
        var references = new List<MetadataReference>();
        var coreLibDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var packsRoot = Path.GetFullPath(Path.Combine(coreLibDir, "..", "..", "..", "packs", "Microsoft.NETCore.App.Ref"));
        string? refPackDir = null;
        if (Directory.Exists(packsRoot))
        {
            refPackDir = Directory.GetDirectories(packsRoot)
                .OrderByDescending(d => d, StringComparer.Ordinal)
                .Select(d => Path.Combine(d, "ref", "net10.0"))
                .FirstOrDefault(Directory.Exists);
        }

        if (refPackDir is not null)
        {
            references.AddRange(Directory.GetFiles(refPackDir, "*.dll")
                .Select(path => MetadataReference.CreateFromFile(path)));
        }
        else
        {
            references.AddRange(((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
                .Split(Path.PathSeparator)
                .Select(path => MetadataReference.CreateFromFile(path)));
        }

        var efDirectory = Path.GetDirectoryName(typeof(Migration).Assembly.Location)!;
        references.AddRange(Directory.GetFiles(efDirectory, "Microsoft.EntityFrameworkCore*.dll")
            .Select(path => MetadataReference.CreateFromFile(path)));
        references.AddRange(Directory.GetFiles(efDirectory, "Microsoft.Extensions.*.dll")
            .Select(path => MetadataReference.CreateFromFile(path)));
        return references.DistinctBy(r => r.Display, StringComparer.Ordinal).ToImmutableArray();
    }

    private static void Write(string root, string relativePath, string content)
    {
        var full = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "rules", "rule-catalog.yml")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        throw new DirectoryNotFoundException("Repository root not found.");
    }
}
