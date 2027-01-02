# EF Core Migration-to-Context & Bound Provider Linkage

TraceMap links independently admitted EF Core migrations (`FrameworkMigrationDeclared`) to their target `DbContext` (`[DbContext(typeof(...))]`) and compiler-bound `DbContextOptionsBuilder` provider configuration calls (`framework-migration/0.4.0`, `framework-migration-syntax-fallback/0.2.0`, `efcore-migration-context-link/0.1.0`).

No application is started, no design-time factory is invoked, no connection string or credential is read or hashed, and no loose `.sql` file is ever attached on assembly name alone.

## Rules & Evidence Tiers

| Rule ID | Fact Types | Tier Discipline |
| --- | --- | --- |
| `database.framework-migration.context-link.v1` | `FrameworkMigrationContextLinked`, `AnalysisGap` | `Tier1Semantic` only for strong-named EF Core `Migration`, `DbContextAttribute`, and `DbContext` symbols (including partial `*.Designer.cs` declarations); `Tier3SyntaxOrTextual` in syntax fallback; `Tier4Unknown` for untrusted/unresolved gaps. |
| `database.efcore.provider-config.v1` | `EfCoreProviderConfigured`, `AnalysisGap` | `Tier1Semantic` only for strong-named `DbContextOptionsBuilder` receivers and allowlisted metadata-only EF Core provider extensions; `Tier3SyntaxOrTextual` in syntax fallback; `Tier4Unknown` for wrappers, lookalikes, dynamic `MigrationsAssembly`, and `#if` gaps. |
| `database.framework-migration.provider-scope.v1` | `FrameworkMigrationProviderScopeResolved`, `AnalysisGap` | `Tier1Semantic` only when every link is a compiler-bound Roslyn symbol in the same project/assembly; `Tier2Structural` when cross-project `<ProjectReference>` (`project.reference.v1`) joins the chain; `Tier4Unknown` whenever any link is missing, broken, wrapped, conditionally compiled, ambiguous, or conflicting. |

## End-to-End Resolution Chain (FX-11)

An admitted EF Core migration resolves `providerScope` only when every link in the chain is established without ambiguity:

1. **Admitted migration**: strong-named `Microsoft.EntityFrameworkCore.Relational` (`adb9793829ddae60`) `Migration` subclass (`Tier1Semantic`).
2. **Migration -> DbContext**: strong-named `[DbContext(typeof(TContext))]` on the migration or its partial `*.Designer.cs` declaration (`Tier1Semantic`), matched by canonical `SymbolId` (preventing namespace/assembly simple-name collisions).
3. **Context -> Provider configuration**: compiler-bound allowlisted EF Core provider call (`UseNpgsql` -> `postgresql`, `UseSqlServer` -> `sqlserver`, `UseSqlite` -> `sqlite`, `UseMySql`/`UseMySQL` -> `mysql`, `UseOracle` -> `oracle`) on trusted `DbContextOptionsBuilder` via `AddDbContext`, `AddDbContextPool`, `AddDbContextFactory`, `AddPooledDbContextFactory`, `OnConfiguring`, `IDesignTimeDbContextFactory<T>`, or `DbContextOptionsBuilder<T>` (`Tier1Semantic`).
4. **Assembly & Project Reference**: exact literal `MigrationsAssembly("...")` matching the migration's compiled assembly name (or default same-assembly as `DbContext`), plus unconditional `Tier2Structural` `<ProjectReference>` reachability from the configuring project to the migrations project (`#1029`).

Any missing or broken link yields `providerScope=unknown`, `ProviderScopeUnavailable`, and `runtimeUseProven=false`. Loose `.sql` files remain governed by `database.sql.ownership.v1` and are never attached by `MigrationsAssembly`.

## Conflicts, Patterns & Fail-Closed Boundaries (FX-12)

- **Multiple providers for one context**: switching between `UseNpgsql` and `UseSqlServer`, `IDesignTimeDbContextFactory<T>` vs runtime divergence, or `#if`/`#else` preprocessor switches keep `providerScope=unknown` with `MultipleProvidersConfiguredForContext` (`Tier4Unknown`).
- **Multiple distinct contexts**: keyed by canonical `contextTypeSymbolId`, preventing cross-context leakage.
- **Opaque wrappers & `#if`**: non-lambda `optionsAction` delegates, helper methods receiving `DbContextOptionsBuilder`, generic `AddDbContext<TContext>` wrappers, dynamic `MigrationsAssembly(...)`, and `#if`-gated single providers emit explicit `Tier4Unknown` gaps and keep `providerScope=unknown`.
- **Lookalikes**: non-`DbContextOptionsBuilder` lookalikes are ignored; source-defined or unsigned Microsoft provider extensions on `DbContextOptionsBuilder` are rejected with `UntrustedProviderExtensionMethod`.
- **Secret safety**: provider invocation spans are added to `protectedSourceSpans` in both semantic and syntax-fallback modes so connection strings and secret-derived hashes never appear in facts, SQLite, logs, or reports.

## Legacy & Mixed-Version Compatibility

- Existing `FrameworkMigrationDeclared`, `FrameworkMigrationOperationCandidate`, and `database.framework-migration.gap.v1` rows retain `providerScope=unknown` and preserve original rows and hashes.
- Legacy `framework-migration/0.3.0` indexes without `efcore-migration-context-link/0.1.0` rows never manufacture provider scopes and continue projecting cleanly in `DatabaseDesignReviewReporter`, `ReleaseReviewReporter`, and `StaticHtmlEvidenceExplorer`.
- Rows with mismatched commit SHA or unknown extractor versions are rejected with explicit provenance gaps.
