using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace TraceMap.Core;

public sealed record VerifiedMigrationProviderScopeSummary(
    string MigrationTypeSymbolId,
    string MigrationTypeName,
    string ContextTypeSymbolId,
    string ProviderScope,
    string ResolutionStatus,
    string ConfigurationSurface,
    bool RuntimeUseProven,
    bool ProvenanceVerified);

/// <summary>
/// Extracts bounded EF Core migration-to-DbContext links ([DbContext(typeof(...))]),
/// compiler-bound DbContextOptionsBuilder provider calls (UseNpgsql, UseSqlServer,
/// UseSqlite, UseMySql/UseMySQL, UseOracle + literal MigrationsAssembly), syntax-fallback
/// Tier3 candidates, and cross-project migration provider-scope resolution.
/// Never starts applications, never invokes factories, never inspects or hashes connection
/// strings or secrets, and never attaches loose SQL files on assembly name alone.
/// </summary>
public static partial class EfCoreMigrationContextLinkExtractor
{
    private const string EfCoreAssembly = "Microsoft.EntityFrameworkCore";
    private const string EfRelationalAssembly = "Microsoft.EntityFrameworkCore.Relational";
    private const string EfDesignAssembly = "Microsoft.EntityFrameworkCore.Design";
    private const string EfPublicKeyToken = "adb9793829ddae60";

    private const string DbContextMetadataName = "Microsoft.EntityFrameworkCore.DbContext";
    private const string DbContextAttributeMetadataName = "Microsoft.EntityFrameworkCore.Infrastructure.DbContextAttribute";
    private const string DbContextOptionsBuilderMetadataName = "Microsoft.EntityFrameworkCore.DbContextOptionsBuilder";
    private const string DbContextOptionsBuilderGenericMetadataName = "Microsoft.EntityFrameworkCore.DbContextOptionsBuilder`1";
    private const string RelationalOptionsBuilderMetadataName = "Microsoft.EntityFrameworkCore.Infrastructure.RelationalDbContextOptionsBuilder`2";
    private const string DesignTimeFactoryMetadataName = "Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory`1";
    private const string ServiceCollectionExtensionsMetadataName = "Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions";

    private const string ContextLinkLimitations =
        "Static EF Core migration-to-DbContext attribute linkage only; runtime execution, ordering, provider selection, database state, and safety are not proven.";
    private const string ProviderConfigLimitations =
        "Static EF Core DbContextOptionsBuilder provider call candidate only; connection arguments and secrets are excluded; application startup, runtime selection, connectivity, and execution are not proven.";
    private const string ProviderScopeLimitations =
        "Static cross-project EF Core migration provider-scope resolution only; unknown is retained whenever any link is missing, ambiguous, wrapped, conditionally compiled, or conflicting; runtimeUseProven is always false.";
    private const string GapLimitations =
        "Static EF Core migration-context-provider evidence is partial, ambiguous, conflicting, wrapped, conditionally compiled, or unavailable; providerScope remains unknown and runtimeUseProven is false.";

    private sealed record ProviderExtensionSpec(
        string MethodName,
        string ProviderFamily,
        string AssemblyName,
        string ContainingNamespace,
        bool RequireMicrosoftPublicKeyToken);

    private static readonly ProviderExtensionSpec[] AllowlistedProviderExtensions =
    [
        new("UseNpgsql", "postgresql", "Npgsql.EntityFrameworkCore.PostgreSQL", "Microsoft.EntityFrameworkCore", false),
        new("UseSqlServer", "sqlserver", "Microsoft.EntityFrameworkCore.SqlServer", "Microsoft.EntityFrameworkCore", true),
        new("UseSqlite", "sqlite", "Microsoft.EntityFrameworkCore.Sqlite.Core", "Microsoft.EntityFrameworkCore", true),
        new("UseSqlite", "sqlite", "Microsoft.EntityFrameworkCore.Sqlite", "Microsoft.EntityFrameworkCore", true),
        new("UseMySql", "mysql", "Pomelo.EntityFrameworkCore.MySql", "Microsoft.EntityFrameworkCore", false),
        new("UseMySQL", "mysql", "MySql.EntityFrameworkCore", "Microsoft.EntityFrameworkCore", false),
        new("UseOracle", "oracle", "Oracle.EntityFrameworkCore", "Microsoft.EntityFrameworkCore", false)
    ];

    private static readonly Dictionary<string, string> AllowlistedMethodFamilies = new(StringComparer.Ordinal)
    {
        ["UseNpgsql"] = "postgresql",
        ["UseSqlServer"] = "sqlserver",
        ["UseSqlite"] = "sqlite",
        ["UseMySql"] = "mysql",
        ["UseMySQL"] = "mysql",
        ["UseOracle"] = "oracle"
    };

    private static readonly Dictionary<string, string> NuGetProviderPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Npgsql.EntityFrameworkCore.PostgreSQL"] = "postgresql",
        ["Npgsql"] = "postgresql",
        ["Microsoft.EntityFrameworkCore.SqlServer"] = "sqlserver",
        ["Microsoft.Data.SqlClient"] = "sqlserver",
        ["Microsoft.EntityFrameworkCore.Sqlite"] = "sqlite",
        ["Microsoft.EntityFrameworkCore.Sqlite.Core"] = "sqlite",
        ["Microsoft.Data.Sqlite"] = "sqlite",
        ["Pomelo.EntityFrameworkCore.MySql"] = "mysql",
        ["MySql.EntityFrameworkCore"] = "mysql",
        ["MySqlConnector"] = "mysql",
        ["Oracle.EntityFrameworkCore"] = "oracle",
        ["Oracle.ManagedDataAccess.Core"] = "oracle"
    };

    private static readonly HashSet<string> AllowedLinkerVersions = new(StringComparer.Ordinal)
    {
        ScannerVersions.EfCoreMigrationContextLinkExtractor
    };

    internal static void ExtractSemantic(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        IReadOnlyDictionary<INamedTypeSymbol, TypeDeclarationSyntax> admittedMigrations,
        List<SemanticFactCandidate> facts,
        List<SemanticFactCandidate> gaps,
        List<ProtectedSourceSpan>? protectedSourceSpans)
    {
        // Precompute directive conditional-compilation map for this syntax tree once.
        var conditionalRanges = ComputeConditionalDirectiveSpans(root);

        // 1. Extract [DbContext(typeof(TContext))] attributes on admitted migrations in THIS file
        // (supports partial *.Designer.cs declarations cleanly without duplication across partials).
        foreach (var declaration in root.DescendantNodes().OfType<TypeDeclarationSyntax>().OrderBy(n => n.SpanStart))
        {
            if (model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol migrationSymbol)
                continue;
            if (!IsInAdmittedSet(admittedMigrations, migrationSymbol))
                continue;

            var migrationIdentity = CSharpSymbolIdentityProvider.TryCreate(migrationSymbol);
            if (migrationIdentity is null)
                continue;

            var isPartialDesigner = migrationSymbol.DeclaringSyntaxReferences.Length > 1
                || filePath.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase);

            if (HasDisabledDbContextAttribute(declaration))
            {
                gaps.Add(CreateSemanticGap(
                    projectPath,
                    filePath,
                    declaration,
                    RuleIds.DatabaseFrameworkMigrationContextLink,
                    "ConditionalCompilationContextUnavailable",
                    migrationSymbolId: migrationIdentity.SymbolId));
            }

            foreach (var attrList in declaration.AttributeLists)
            {
                foreach (var attrSyntax in attrList.Attributes)
                {
                    var attrSymbol = model.GetSymbolInfo(attrSyntax).Symbol as IMethodSymbol;
                    var attrType = attrSymbol?.ContainingType;
                    var syntaxAttrName = SimpleAttributeName(attrSyntax);

                    if (IsTrustedDbContextAttribute(attrType))
                    {
                        if (IsInsideSpan(attrSyntax.SpanStart, conditionalRanges))
                        {
                            gaps.Add(CreateSemanticGap(
                                projectPath,
                                filePath,
                                attrSyntax,
                                RuleIds.DatabaseFrameworkMigrationContextLink,
                                "ConditionalCompilationContextUnavailable",
                                migrationSymbolId: migrationIdentity.SymbolId));
                            continue;
                        }
                        var typeOfExpr = attrSyntax.ArgumentList?.Arguments
                            .Select(arg => arg.Expression)
                            .OfType<TypeOfExpressionSyntax>()
                            .FirstOrDefault();
                        if (typeOfExpr is not null
                            && model.GetTypeInfo(typeOfExpr.Type).Type is INamedTypeSymbol contextSymbol
                            && DerivesFromTrustedDbContext(contextSymbol)
                            && CreateContextSymbolId(contextSymbol) is { } contextSymbolId)
                        {
                            CollectInheritedOnConfiguringBaseContexts(
                                contextSymbol,
                                out var inheritedBaseIds,
                                out var hasExternalInheritedOnConfiguring);

                            var linkProps = new SortedDictionary<string, string>(StringComparer.Ordinal)
                            {
                                ["bindingMode"] = "semantic",
                                ["contextAssemblyIdentity"] = FrameworkMigrationEvidenceExtractor.AssemblyIdentity(contextSymbol.ContainingAssembly),
                                ["contextAssemblyName"] = contextSymbol.ContainingAssembly?.Identity.Name ?? "unknown",
                                ["contextTypeName"] = contextSymbol.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat),
                                ["contextTypeSymbolId"] = contextSymbolId,
                                ["coverageLabel"] = "bounded-static-migration",
                                ["declarationKind"] = "migration-dbcontext-attribute",
                                ["frameworkFamily"] = "ef-core",
                                ["isPartialDesignerDeclaration"] = isPartialDesigner ? "true" : "false",
                                ["limitations"] = ContextLinkLimitations,
                                ["migrationAssemblyIdentity"] = FrameworkMigrationEvidenceExtractor.AssemblyIdentity(migrationSymbol.ContainingAssembly),
                                ["migrationAssemblyName"] = migrationSymbol.ContainingAssembly?.Identity.Name ?? "unknown",
                                ["migrationTypeName"] = migrationSymbol.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat),
                                ["migrationTypeSymbolId"] = migrationIdentity.SymbolId,
                                ["runtimeUseProven"] = "false"
                            };
                            if (inheritedBaseIds.Count > 0)
                            {
                                linkProps["inheritedOnConfiguringBaseSymbolIds"] = string.Join(',', inheritedBaseIds);
                            }
                            if (hasExternalInheritedOnConfiguring)
                            {
                                linkProps["inheritedExternalOnConfiguring"] = "true";
                            }

                            facts.Add(new SemanticFactCandidate(
                                FactTypes.FrameworkMigrationContextLinked,
                                RuleIds.DatabaseFrameworkMigrationContextLink,
                                EvidenceTiers.Tier1Semantic,
                                Evidence(filePath, attrSyntax, syntaxFallback: false),
                                projectPath,
                                SourceSymbol: migrationSymbol.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat),
                                TargetSymbol: contextSymbol.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat),
                                ContractElement: "migration-dbcontext-link",
                                Properties: linkProps));
                        }
                        else
                        {
                            gaps.Add(CreateSemanticGap(
                                projectPath,
                                filePath,
                                attrSyntax,
                                RuleIds.DatabaseFrameworkMigrationContextLink,
                                "DbContextTypeBindingUnavailable",
                                migrationSymbolId: migrationIdentity.SymbolId));
                        }
                    }
                    else if (syntaxAttrName is "DbContext" or "DbContextAttribute")
                    {
                        gaps.Add(CreateSemanticGap(
                            projectPath,
                            filePath,
                            attrSyntax,
                            RuleIds.DatabaseFrameworkMigrationContextLink,
                            attrType is null ? "SemanticBindingUnavailable" : "UntrustedDbContextAttribute",
                            migrationSymbolId: migrationIdentity.SymbolId));
                    }
                }
            }
        }

        var reportedWrapperSpans = new HashSet<(string ContextId, int SpanStart)>();

        // 2. Inspect DI registrations (AddDbContext*, AddDbContextFactory, AddPooledDbContextFactory)
        // for opaque wrappers, generic context type parameters, builder aliases/escapes, and disabled #if-only branches.
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            if (!TryGetTrustedDiRegistrationFromInvocation(
                invocation,
                model,
                out _,
                out var concreteContext,
                out var isGenericTypeParam,
                out var targetMethod))
            {
                continue;
            }

            if (isGenericTypeParam)
            {
                gaps.Add(CreateSemanticGap(
                    projectPath,
                    filePath,
                    invocation,
                    RuleIds.DatabaseEfCoreProviderConfig,
                    "ProviderConfigurationWrapperUnavailable",
                    extra: ("reason", "generic-context-type-parameter")));
                continue;
            }

            if (concreteContext is null || targetMethod is null)
                continue;

            var contextId = CreateContextSymbolId(concreteContext);
            var optionsArg = FindOptionsActionArgument(invocation, targetMethod);
            if (optionsArg is null)
                continue;

            if (optionsArg.Expression is not AnonymousFunctionExpressionSyntax lambda)
            {
                gaps.Add(CreateSemanticGap(
                    projectPath,
                    filePath,
                    optionsArg,
                    RuleIds.DatabaseEfCoreProviderConfig,
                    "ProviderConfigurationWrapperUnavailable",
                    contextSymbolId: contextId,
                    extra: ("reason", "non-lambda-options-action")));
                continue;
            }

            var optionsParam = FindOptionsBuilderLambdaParameter(lambda, model);
            if (optionsParam is not null && !string.IsNullOrWhiteSpace(contextId))
            {
                InspectOptionsBuilderEscapes(
                    projectPath,
                    filePath,
                    lambda,
                    contextId,
                    optionsParam,
                    model,
                    gaps,
                    reportedWrapperSpans,
                    "options-builder-passed-to-helper");
            }

            var disabledProviders = FindProvidersInDisabledText(lambda);
            var hasActiveProviderCall = lambda.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Any(call => AllowlistedMethodFamilies.ContainsKey(InvocationName(call)));
            if (!hasActiveProviderCall && disabledProviders.Count > 0)
            {
                gaps.Add(CreateSemanticGap(
                    projectPath,
                    filePath,
                    lambda,
                    RuleIds.DatabaseEfCoreProviderConfig,
                    "ConditionalCompilationProviderUnavailable",
                    contextSymbolId: contextId,
                    extra: ("disabledBranchProviders", string.Join(',', disabledProviders))));
            }
        }

        // 3. Inspect OnConfiguring(DbContextOptionsBuilder) overrides for opaque helpers, builder aliases/escapes, & disabled-only #if branches.
        foreach (var methodDecl in root.DescendantNodes().OfType<MethodDeclarationSyntax>().OrderBy(n => n.SpanStart))
        {
            if (model.GetDeclaredSymbol(methodDecl) is not IMethodSymbol methodSymbol)
                continue;
            if (!IsTrustedOnConfiguringOverride(methodSymbol))
                continue;
            if (methodSymbol.ContainingType is not { } contextSymbol || !DerivesFromTrustedDbContext(contextSymbol))
                continue;
            var contextId = CreateContextSymbolId(contextSymbol);
            var optionsParam = methodSymbol.Parameters.FirstOrDefault();
            if (optionsParam is not null && !string.IsNullOrWhiteSpace(contextId))
            {
                InspectOptionsBuilderEscapes(
                    projectPath,
                    filePath,
                    methodDecl,
                    contextId,
                    optionsParam,
                    model,
                    gaps,
                    reportedWrapperSpans,
                    "options-builder-passed-to-helper",
                    configurationKind: "on-configuring");
            }

            var disabledProviders = FindProvidersInDisabledText(methodDecl);
            var hasActiveProviderCall = methodDecl.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Any(call => AllowlistedMethodFamilies.ContainsKey(InvocationName(call)));
            if (!hasActiveProviderCall && disabledProviders.Count > 0)
            {
                gaps.Add(CreateSemanticGap(
                    projectPath,
                    filePath,
                    methodDecl,
                    RuleIds.DatabaseEfCoreProviderConfig,
                    "ConditionalCompilationProviderUnavailable",
                    contextSymbolId: contextId,
                    extra: ("disabledBranchProviders", string.Join(',', disabledProviders)),
                    configurationKind: "on-configuring"));
            }
        }

        // 3b. Inspect IDesignTimeDbContextFactory<T> implementations and standalone DbContextOptionsBuilder<T>
        // usages independently of whether a direct allowlisted provider call exists in the same method/type.
        var (fileGenericBuilderMap, fileUncertainSymbols) = CollectGenericBuilderContextMap(root, model);
        foreach (var typeDecl in root.DescendantNodes().OfType<TypeDeclarationSyntax>().OrderBy(n => n.SpanStart))
        {
            if (model.GetDeclaredSymbol(typeDecl) is not INamedTypeSymbol typeSymbol)
                continue;
            var factoryContexts = GetDesignTimeFactoryContexts(typeSymbol);
            if (factoryContexts.Count == 0)
                continue;

            var disabledProviders = FindProvidersInDisabledText(typeDecl);
            var hasActiveProviderCall = typeDecl.DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Any(call => AllowlistedMethodFamilies.ContainsKey(InvocationName(call)));
            if (!hasActiveProviderCall && disabledProviders.Count > 0)
            {
                foreach (var factoryCtx in factoryContexts)
                {
                    var ctxId = CreateContextSymbolId(factoryCtx);
                    if (!string.IsNullOrWhiteSpace(ctxId))
                    {
                        gaps.Add(CreateSemanticGap(
                            projectPath,
                            filePath,
                            typeDecl,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            "ConditionalCompilationProviderUnavailable",
                            contextSymbolId: ctxId,
                            extra: ("disabledBranchProviders", string.Join(',', disabledProviders))));
                    }
                }
            }

            var factoryTracked = CollectTrackedBuilderAliases(
                typeDecl,
                model,
                t => IsTrustedDbContextOptionsBuilder(t, out _));
            var factoryTrackedNames = factoryTracked.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);

            foreach (var call in typeDecl.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(n => n.SpanStart))
            {
                if (AllowlistedMethodFamilies.ContainsKey(InvocationName(call)))
                    continue;

                var callSymbol = model.GetSymbolInfo(call).Symbol as IMethodSymbol;
                if (callSymbol is not null)
                {
                    var original = (callSymbol.ReducedFrom ?? callSymbol).OriginalDefinition;
                    if (MatchAllowlistedProviderExtension(original) is not null
                        || IsTrustedEfCoreOptionsBuilderMethod(original)
                        || original.ContainingType?.SpecialType == SpecialType.System_Object)
                    {
                        continue;
                    }
                }

                foreach (var expr in EnumerateCallOperands(call, callSymbol))
                {
                    var matched = ExpressionReferencesTrackedBuilder(
                            expr,
                            factoryTracked,
                            t => IsTrustedDbContextOptionsBuilder(t, out _),
                            model)
                        || (callSymbol is null && ExpressionReferencesTrackedName(expr, factoryTrackedNames));
                    if (!matched)
                        continue;

                    var targets = ResolveTargetContextsForOperand(expr, fileGenericBuilderMap, factoryContexts, model);
                    foreach (var targetCtx in targets)
                    {
                        var ctxId = CreateContextSymbolId(targetCtx);
                        if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, call.SpanStart)))
                        {
                            gaps.Add(CreateSemanticGap(
                                projectPath,
                                filePath,
                                call,
                                RuleIds.DatabaseEfCoreProviderConfig,
                                callSymbol is null ? "SemanticBindingUnavailable" : "ProviderConfigurationWrapperUnavailable",
                                contextSymbolId: ctxId,
                                extra: callSymbol is null ? null : ("reason", "factory-options-builder-passed-to-helper")));
                        }
                    }
                }
            }

            foreach (var creation in typeDecl.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().OrderBy(n => n.SpanStart))
            {
                var ctorSymbol = model.GetSymbolInfo(creation).Symbol as IMethodSymbol;
                if (ctorSymbol is not null && IsTrustedEfCoreOptionsBuilderMethod(ctorSymbol.OriginalDefinition))
                    continue;
                if (creation.ArgumentList is null)
                    continue;

                foreach (var arg in creation.ArgumentList.Arguments)
                {
                    if (!ExpressionReferencesTrackedBuilder(
                            arg.Expression,
                            factoryTracked,
                            t => IsTrustedDbContextOptionsBuilder(t, out _),
                            model))
                    {
                        continue;
                    }

                    var targets = ResolveTargetContextsForOperand(arg.Expression, fileGenericBuilderMap, factoryContexts, model);
                    foreach (var targetCtx in targets)
                    {
                        var ctxId = CreateContextSymbolId(targetCtx);
                        if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, creation.SpanStart)))
                        {
                            gaps.Add(CreateSemanticGap(
                                projectPath,
                                filePath,
                                creation,
                                RuleIds.DatabaseEfCoreProviderConfig,
                                ctorSymbol is null ? "SemanticBindingUnavailable" : "ProviderConfigurationWrapperUnavailable",
                                contextSymbolId: ctxId,
                                extra: ctorSymbol is null ? null : ("reason", "factory-options-builder-passed-to-helper")));
                        }
                    }
                }
            }

            foreach (var assign in typeDecl.DescendantNodes().OfType<AssignmentExpressionSyntax>().OrderBy(n => n.SpanStart))
            {
                if (!ExpressionReferencesTrackedBuilder(
                        assign.Right,
                        factoryTracked,
                        t => IsTrustedDbContextOptionsBuilder(t, out _),
                        model))
                {
                    continue;
                }

                var enclosingScope = FindEnclosingExecutableScope(assign, typeDecl);
                var lhsSymbol = model.GetSymbolInfo(assign.Left).Symbol;
                if (lhsSymbol is not null && IsDeclaredInsideScope(lhsSymbol, enclosingScope))
                    continue;

                var targets = ResolveTargetContextsForOperand(assign.Right, fileGenericBuilderMap, factoryContexts, model);
                foreach (var targetCtx in targets)
                {
                    var ctxId = CreateContextSymbolId(targetCtx);
                    if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, assign.SpanStart)))
                    {
                        gaps.Add(CreateSemanticGap(
                            projectPath,
                            filePath,
                            assign,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            "ProviderConfigurationWrapperUnavailable",
                            contextSymbolId: ctxId,
                            extra: ("reason", "options-builder-escaped-via-assignment")));
                    }
                }
            }
        }

        // Standalone generic DbContextOptionsBuilder<T> (including aliases/casts/constructors/escaping assignments)
        // forwarded to an opaque helper outside factories/AddDbContext/OnConfiguring.
        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            if (AllowlistedMethodFamilies.ContainsKey(InvocationName(call)))
                continue;

            var callSymbol = model.GetSymbolInfo(call).Symbol as IMethodSymbol;
            if (callSymbol is not null)
            {
                var original = (callSymbol.ReducedFrom ?? callSymbol).OriginalDefinition;
                if (MatchAllowlistedProviderExtension(original) is not null
                    || IsTrustedEfCoreOptionsBuilderMethod(original)
                    || original.ContainingType?.SpecialType == SpecialType.System_Object)
                {
                    continue;
                }
            }

            foreach (var expr in EnumerateCallOperands(call, callSymbol))
            {
                foreach (var genericCtx in CollectGenericBuilderContexts(expr, fileGenericBuilderMap, model))
                {
                    var ctxId = CreateContextSymbolId(genericCtx);
                    if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, call.SpanStart)))
                    {
                        gaps.Add(CreateSemanticGap(
                            projectPath,
                            filePath,
                            call,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            callSymbol is null ? "SemanticBindingUnavailable" : "ProviderConfigurationWrapperUnavailable",
                            contextSymbolId: ctxId,
                            extra: callSymbol is null ? null : ("reason", "options-builder-passed-to-helper")));
                    }
                }
            }
        }

        foreach (var creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            var ctorSymbol = model.GetSymbolInfo(creation).Symbol as IMethodSymbol;
            if (ctorSymbol is not null && IsTrustedEfCoreOptionsBuilderMethod(ctorSymbol.OriginalDefinition))
                continue;
            if (creation.ArgumentList is null)
                continue;

            foreach (var arg in creation.ArgumentList.Arguments)
            {
                foreach (var genericCtx in CollectGenericBuilderContexts(arg.Expression, fileGenericBuilderMap, model))
                {
                    var ctxId = CreateContextSymbolId(genericCtx);
                    if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, creation.SpanStart)))
                    {
                        gaps.Add(CreateSemanticGap(
                            projectPath,
                            filePath,
                            creation,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            ctorSymbol is null ? "SemanticBindingUnavailable" : "ProviderConfigurationWrapperUnavailable",
                            contextSymbolId: ctxId,
                            extra: ctorSymbol is null ? null : ("reason", "options-builder-passed-to-helper")));
                    }
                }
            }
        }

        foreach (var assign in root.DescendantNodes().OfType<AssignmentExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            var genericContexts = CollectGenericBuilderContexts(assign.Right, fileGenericBuilderMap, model);
            if (genericContexts.Count == 0)
                continue;

            var enclosingScope = (SyntaxNode?)assign.Ancestors().OfType<AnonymousFunctionExpressionSyntax>().FirstOrDefault()
                ?? FindEnclosingExecutableScope(assign, root);
            var lhsSymbol = model.GetSymbolInfo(assign.Left).Symbol;
            if (lhsSymbol is not null && IsDeclaredInsideScope(lhsSymbol, enclosingScope))
                continue;

            foreach (var genericCtx in genericContexts)
            {
                var ctxId = CreateContextSymbolId(genericCtx);
                if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, assign.SpanStart)))
                {
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        assign,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "ProviderConfigurationWrapperUnavailable",
                        contextSymbolId: ctxId,
                        extra: ("reason", "options-builder-escaped-via-assignment")));
                }
            }
        }

        // Untyped field/property initializers and type-erased returns storing a DbContextOptionsBuilder<TContext>
        // (prevents cross-file or cross-method type erasure from silently hiding provider calls).
        foreach (var decl in root.DescendantNodes().OfType<VariableDeclaratorSyntax>().OrderBy(n => n.SpanStart))
        {
            if (decl.Initializer is null)
                continue;
            if (model.GetDeclaredSymbol(decl) is not IFieldSymbol fieldSym)
                continue;
            if (IsTrustedDbContextOptionsBuilder(fieldSym.Type, out var fieldCtx) && fieldCtx is not null)
                continue;

            foreach (var genericCtx in CollectGenericBuilderContexts(decl.Initializer.Value, fileGenericBuilderMap, model))
            {
                var ctxId = CreateContextSymbolId(genericCtx);
                if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, decl.SpanStart)))
                {
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        decl,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "ProviderConfigurationWrapperUnavailable",
                        contextSymbolId: ctxId,
                        extra: ("reason", "options-builder-escaped-via-field-or-property")));
                }
            }
        }

        foreach (var propDecl in root.DescendantNodes().OfType<PropertyDeclarationSyntax>().OrderBy(n => n.SpanStart))
        {
            if (model.GetDeclaredSymbol(propDecl) is not IPropertySymbol propSym)
                continue;
            if (IsTrustedDbContextOptionsBuilder(propSym.Type, out var propCtx) && propCtx is not null)
                continue;

            var initExpr = propDecl.Initializer?.Value ?? propDecl.ExpressionBody?.Expression;
            if (initExpr is null)
                continue;

            foreach (var genericCtx in CollectGenericBuilderContexts(initExpr, fileGenericBuilderMap, model))
            {
                var ctxId = CreateContextSymbolId(genericCtx);
                if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, propDecl.SpanStart)))
                {
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        propDecl,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "ProviderConfigurationWrapperUnavailable",
                        contextSymbolId: ctxId,
                        extra: ("reason", "options-builder-escaped-via-field-or-property")));
                }
            }
        }

        foreach (var retStmt in root.DescendantNodes().OfType<ReturnStatementSyntax>().OrderBy(n => n.SpanStart))
        {
            if (retStmt.Expression is null)
                continue;
            var genericContexts = CollectGenericBuilderContexts(retStmt.Expression, fileGenericBuilderMap, model);
            if (genericContexts.Count == 0)
                continue;
            if (EnclosingCallablePreservesGenericOptionsBuilderReturn(retStmt, model))
                continue;

            foreach (var genericCtx in genericContexts)
            {
                var ctxId = CreateContextSymbolId(genericCtx);
                if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, retStmt.SpanStart)))
                {
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        retStmt,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "ProviderConfigurationWrapperUnavailable",
                        contextSymbolId: ctxId,
                        extra: ("reason", "options-builder-escaped-via-return")));
                }
            }
        }

        foreach (var arrow in root.DescendantNodes().OfType<ArrowExpressionClauseSyntax>().OrderBy(n => n.SpanStart))
        {
            if (arrow.Parent is PropertyDeclarationSyntax)
                continue;
            var genericContexts = CollectGenericBuilderContexts(arrow.Expression, fileGenericBuilderMap, model);
            if (genericContexts.Count == 0)
                continue;
            if (EnclosingCallablePreservesGenericOptionsBuilderReturn(arrow, model))
                continue;

            foreach (var genericCtx in genericContexts)
            {
                var ctxId = CreateContextSymbolId(genericCtx);
                if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, arrow.SpanStart)))
                {
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        arrow,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "ProviderConfigurationWrapperUnavailable",
                        contextSymbolId: ctxId,
                        extra: ("reason", "options-builder-escaped-via-return")));
                }
            }
        }

        // 3c. Propagate generic DbContext wrapper registrations (e.g., Register<OrdersContext>(services) or
        // DbRegistrar<OrdersContext>.Register(services)) to context-scoped ProviderConfigurationWrapperUnavailable gaps.
        InspectGenericWrapperCallers(projectPath, filePath, root, model, gaps, reportedWrapperSpans);

        // 3d. Inspect disabled #if/#elif/#else preprocessor blocks outside active options lambdas
        // (sibling AddDbContext*/ConfigureDbContext/DbContextOptionsBuilder<T>/IDesignTimeDbContextFactory<T>/OnConfiguring).
        InspectDisabledContextRegistrations(projectPath, filePath, root, model, gaps);

        // 4. Inspect every allowlisted EF Core provider invocation (UseNpgsql, UseSqlServer, UseSqlite, UseMySql/UseMySQL, UseOracle).
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            var methodName = InvocationName(invocation);
            if (!AllowlistedMethodFamilies.ContainsKey(methodName))
                continue;

            // ALWAYS protect provider invocation spans so connection strings & secrets never leak into
            // any semantic/syntax snippet, callbackExpressionHash, or argumentExpressionHash!
            protectedSourceSpans?.Add(new ProtectedSourceSpan(filePath, invocation.SpanStart, invocation.Span.Length));

            var targetMethod = model.GetSymbolInfo(invocation).Symbol as IMethodSymbol;
            if (targetMethod is null)
            {
                // Unresolved call inside a recognizable EF Core configuration scope emits a bounded gap.
                foreach (var unresolvedScope in TryResolveContextsFromEnclosingScope(invocation, fileGenericBuilderMap, model))
                {
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        invocation,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "SemanticBindingUnavailable",
                        contextSymbolId: CreateContextSymbolId(unresolvedScope.Context),
                        configurationKind: unresolvedScope.ConfigKind));
                }
                continue;
            }

            var originalMethod = (targetMethod.ReducedFrom ?? targetMethod).OriginalDefinition;
            if (originalMethod.Parameters.Length == 0)
                continue;

            // Receiver parameter 0 MUST be trusted strong-named Microsoft.EntityFrameworkCore.DbContextOptionsBuilder!
            // Lookalike calls on unrelated builders (e.g., FakeBuilder.UseNpgsql) are ignored completely.
            var receiverParamType = originalMethod.Parameters[0].Type;
            if (!IsTrustedDbContextOptionsBuilder(receiverParamType, out _))
                continue;

            var receiverExpression = GetExtensionReceiverExpression(invocation, targetMethod);
            var resolvedBindings = ResolveContextBindings(
                invocation,
                receiverExpression,
                root,
                fileGenericBuilderMap,
                fileUncertainSymbols,
                model);

            var spec = MatchAllowlistedProviderExtension(originalMethod);
            if (spec is null)
            {
                // Lookalike or unsigned extension method defined on real DbContextOptionsBuilder!
                if (resolvedBindings.Count == 0)
                {
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        invocation,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "UntrustedProviderExtensionMethod",
                        contextSymbolId: null,
                        extra: ("providerMethodName", methodName)));
                }
                else
                {
                    foreach (var binding in resolvedBindings)
                    {
                        gaps.Add(CreateSemanticGap(
                            projectPath,
                            filePath,
                            invocation,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            "UntrustedProviderExtensionMethod",
                            contextSymbolId: CreateContextSymbolId(binding.Context),
                            extra: ("providerMethodName", methodName),
                            configurationKind: binding.ConfigKind));
                    }
                }
                continue;
            }

            // If no concrete DbContext can be bound (e.g. inside an untyped helper method accepting DbContextOptionsBuilder),
            // do NOT fabricate a context binding. Callers passing options into that helper emit ProviderConfigurationWrapperUnavailable.
            if (resolvedBindings.Count == 0)
                continue;

            var receiverTypeDisplay = receiverExpression is not null
                && model.GetTypeInfo(receiverExpression).Type is { } concreteReceiverType
                    ? concreteReceiverType.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat)
                    : receiverParamType.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat);

            foreach (var (contextSymbol, configKind, configSurface, enclosingScopeNode, uncertainReceiver) in resolvedBindings)
            {
                var boundContextId = CreateContextSymbolId(contextSymbol);
                if (boundContextId is null)
                    continue;

                // Extract MigrationsAssembly(...) from provider options lambda (strictly constant strings on trusted RelationalDbContextOptionsBuilder).
                var (migAssemblyStatus, migAssemblyValue) = ExtractMigrationsAssembly(
                    projectPath,
                    filePath,
                    invocation,
                    targetMethod,
                    originalMethod.ContainingAssembly,
                    conditionalRanges,
                    model,
                    boundContextId,
                    gaps);

                // Detect #if / #elif / #else conditional compilation around this call or in sibling disabled text.
                var insideConditionalDirective = IsInsideSpan(invocation.SpanStart, conditionalRanges);
                var disabledProviders = enclosingScopeNode is not null
                    ? FindProvidersInDisabledText(enclosingScopeNode)
                    : new SortedSet<string>(StringComparer.Ordinal);
                var conditionallyCompiled = insideConditionalDirective || disabledProviders.Count > 0;
                var runtimeConditioned = uncertainReceiver
                    || (enclosingScopeNode is not null && IsConditionallyOrDeferredExecuted(invocation, enclosingScopeNode));

                var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["bindingMode"] = "semantic",
                    ["conditionallyCompiled"] = conditionallyCompiled ? "true" : "false",
                    ["configurationKind"] = configKind,
                    ["configurationSurface"] = configSurface,
                    ["contextAssemblyIdentity"] = FrameworkMigrationEvidenceExtractor.AssemblyIdentity(contextSymbol.ContainingAssembly),
                    ["contextAssemblyName"] = contextSymbol.ContainingAssembly?.Identity.Name ?? "unknown",
                    ["contextTypeName"] = contextSymbol.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat),
                    ["contextTypeSymbolId"] = boundContextId,
                    ["coverageLabel"] = "bounded-static-efcore-provider",
                    ["frameworkFamily"] = "ef-core",
                    ["limitations"] = ProviderConfigLimitations,
                    ["migrationsAssemblyStatus"] = migAssemblyStatus,
                    ["providerAssemblyIdentity"] = FrameworkMigrationEvidenceExtractor.AssemblyIdentity(originalMethod.ContainingAssembly),
                    ["providerFamily"] = spec.ProviderFamily,
                    ["providerMethodName"] = spec.MethodName,
                    ["providerReceiverType"] = receiverTypeDisplay,
                    ["runtimeUseProven"] = "false"
                };
                if (runtimeConditioned)
                {
                    props["runtimeConditioned"] = "true";
                }
                if (!string.IsNullOrWhiteSpace(migAssemblyValue))
                {
                    props["migrationsAssembly"] = migAssemblyValue;
                }
                if (disabledProviders.Count > 0)
                {
                    props["disabledBranchProviders"] = string.Join(',', disabledProviders);
                }

                facts.Add(new SemanticFactCandidate(
                    FactTypes.EfCoreProviderConfigured,
                    RuleIds.DatabaseEfCoreProviderConfig,
                    EvidenceTiers.Tier1Semantic,
                    Evidence(filePath, invocation, syntaxFallback: false),
                    projectPath,
                    SourceSymbol: contextSymbol.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat),
                    TargetSymbol: originalMethod.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat),
                    ContractElement: spec.ProviderFamily,
                    Properties: props));
            }
        }
    }

    internal static void ExtractSyntaxFallback(
        IReadOnlyDictionary<string, CompilationUnitSyntax> allRoots,
        IReadOnlyList<FileInventoryItem> fallbackFiles,
        IReadOnlyList<UsingDirectiveSyntax> globalUsings,
        List<SemanticFactCandidate> facts,
        List<SemanticFactCandidate> gaps,
        List<ProtectedSourceSpan> protectedSourceSpans)
    {
        // Collect simple migration candidate type names across all parsed trees so partial *.Designer.cs
        // declarations without `: Migration` in the designer file still match their migration candidate.
        var migrationTypeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in allRoots.Values)
        {
            foreach (var decl in root.DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (FrameworkMigrationEvidenceExtractor.IsMigrationSyntaxCandidate(decl, globalUsings))
                {
                    migrationTypeNames.Add(decl.Identifier.ValueText);
                }
            }
        }

        foreach (var file in fallbackFiles)
        {
            if (!allRoots.TryGetValue(file.RelativePath, out var root))
                continue;

            // 1. Syntax-only [DbContext(typeof(...))] on migration candidates (strictly Tier3SyntaxOrTextual!).
            foreach (var decl in root.DescendantNodes().OfType<TypeDeclarationSyntax>().OrderBy(n => n.SpanStart))
            {
                var attrs = decl.AttributeLists.SelectMany(l => l.Attributes).ToArray();
                var dbContextAttr = attrs.FirstOrDefault(a => SimpleAttributeName(a) is "DbContext" or "DbContextAttribute");
                if (dbContextAttr is null)
                    continue;

                var hasMigrationAttr = attrs.Any(a => SimpleAttributeName(a) is "Migration" or "MigrationAttribute");
                var isMigrationCandidate = migrationTypeNames.Contains(decl.Identifier.ValueText) || hasMigrationAttr;
                if (!isMigrationCandidate)
                    continue;

                var typeOfExpr = dbContextAttr.ArgumentList?.Arguments
                    .Select(arg => arg.Expression)
                    .OfType<TypeOfExpressionSyntax>()
                    .FirstOrDefault();
                if (typeOfExpr is null)
                    continue;

                var contextName = typeOfExpr.Type.ToString();
                var isPartialDesigner = decl.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword))
                    || file.RelativePath.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase);

                facts.Add(new SemanticFactCandidate(
                    FactTypes.FrameworkMigrationContextLinked,
                    RuleIds.DatabaseFrameworkMigrationContextLink,
                    EvidenceTiers.Tier3SyntaxOrTextual,
                    Evidence(file.RelativePath, dbContextAttr, syntaxFallback: true),
                    SourceSymbol: decl.Identifier.ValueText,
                    TargetSymbol: contextName,
                    ContractElement: "migration-dbcontext-link",
                    Properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["bindingMode"] = "syntax-fallback",
                        ["contextTypeName"] = contextName,
                        ["coverageLabel"] = "reduced-static-migration",
                        ["declarationKind"] = "migration-dbcontext-attribute",
                        ["frameworkFamily"] = "ef-core",
                        ["isPartialDesignerDeclaration"] = isPartialDesigner ? "true" : "false",
                        ["limitations"] = ContextLinkLimitations,
                        ["migrationTypeName"] = decl.Identifier.ValueText,
                        ["runtimeUseProven"] = "false"
                    }));
            }

            // 2. Syntax-only provider calls (UseNpgsql, UseSqlServer, etc.) — strictly Tier3SyntaxOrTextual + secret protection!
            var conditionalRanges = ComputeConditionalDirectiveSpans(root);
            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(n => n.SpanStart))
            {
                var methodName = InvocationName(invocation);
                if (!AllowlistedMethodFamilies.TryGetValue(methodName, out var family))
                    continue;

                // Protect span so secrets inside UseNpgsql("Host=...") NEVER leak even in syntax fallback!
                protectedSourceSpans.Add(new ProtectedSourceSpan(file.RelativePath, invocation.SpanStart, invocation.Span.Length));

                var syntaxContext = TryExtractSyntaxContextName(invocation);
                var (migStatus, migValue) = TryExtractSyntaxMigrationsAssembly(invocation);
                var conditionallyCompiled = IsInsideSpan(invocation.SpanStart, conditionalRanges);

                var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["bindingMode"] = "syntax-fallback",
                    ["conditionallyCompiled"] = conditionallyCompiled ? "true" : "false",
                    ["configurationKind"] = "syntax-candidate",
                    ["configurationSurface"] = "unknown",
                    ["contextTypeName"] = syntaxContext ?? "unknown",
                    ["coverageLabel"] = "reduced-static-efcore-provider",
                    ["frameworkFamily"] = "ef-core",
                    ["limitations"] = ProviderConfigLimitations,
                    ["migrationsAssemblyStatus"] = migStatus,
                    ["providerFamily"] = family,
                    ["providerMethodName"] = methodName,
                    ["runtimeUseProven"] = "false"
                };
                if (!string.IsNullOrWhiteSpace(migValue))
                {
                    props["migrationsAssembly"] = migValue;
                }

                facts.Add(new SemanticFactCandidate(
                    FactTypes.EfCoreProviderConfigured,
                    RuleIds.DatabaseEfCoreProviderConfig,
                    EvidenceTiers.Tier3SyntaxOrTextual,
                    Evidence(file.RelativePath, invocation, syntaxFallback: true),
                    SourceSymbol: syntaxContext ?? "unknown",
                    TargetSymbol: methodName,
                    ContractElement: family,
                    Properties: props));

                gaps.Add(new SemanticFactCandidate(
                    FactTypes.AnalysisGap,
                    RuleIds.DatabaseEfCoreProviderConfig,
                    EvidenceTiers.Tier4Unknown,
                    Evidence(file.RelativePath, invocation, syntaxFallback: true),
                    ContractElement: "SemanticBindingUnavailable",
                    Properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["coverageLabel"] = "reduced-static-efcore-provider",
                        ["frameworkFamily"] = "ef-core",
                        ["gapKind"] = "SemanticBindingUnavailable",
                        ["limitations"] = GapLimitations,
                        ["providerMethodName"] = methodName,
                        ["providerScope"] = "unknown",
                        ["runtimeUseProven"] = "false"
                    }));
            }
        }
    }

    /// <summary>
    /// Cross-project static resolution linking admitted EF Core migrations to their DbContext
    /// and compiler-bound provider configurations using #1029 ProjectReference edges and #1026
    /// package hints. Never promotes syntax fallback to semantic/structural resolution, never
    /// attaches loose SQL files, and always sets runtimeUseProven=false.
    /// </summary>
    public static IReadOnlyList<CodeFact> Link(ScanManifest manifest, IReadOnlyList<CodeFact> facts)
    {
        // Group admitted migrations by canonical migrationTypeSymbolId (deduplicating partial Init.cs / Init.Designer.cs).
        var admittedMigrations = facts
            .Where(f => f.FactType == FactTypes.FrameworkMigrationDeclared
                && f.RuleId == RuleIds.DatabaseFrameworkMigrationDeclaration
                && f.EvidenceTier == EvidenceTiers.Tier1Semantic
                && !string.IsNullOrWhiteSpace(f.Properties.GetValueOrDefault("targetSymbolId")))
            .GroupBy(f => f.Properties["targetSymbolId"], StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g
                .OrderBy(f => f.Evidence.FilePath.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
                .ThenBy(f => f.Evidence.StartLine)
                .ThenBy(f => f.FactId, StringComparer.Ordinal)
                .First())
            .ToArray();

        if (admittedMigrations.Length == 0)
            return [];

        // Index semantic [DbContext] links by migrationTypeSymbolId.
        var contextLinksByMigration = facts
            .Where(f => f.FactType == FactTypes.FrameworkMigrationContextLinked
                && f.RuleId == RuleIds.DatabaseFrameworkMigrationContextLink
                && f.EvidenceTier == EvidenceTiers.Tier1Semantic
                && !string.IsNullOrWhiteSpace(f.Properties.GetValueOrDefault("migrationTypeSymbolId")))
            .GroupBy(f => f.Properties["migrationTypeSymbolId"], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.FactId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        // Index migration-scoped context-link gaps (untrusted/unresolved/conditional [DbContext] attributes).
        var contextLinkGapsByMigration = facts
            .Where(f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseFrameworkMigrationContextLink
                && !string.IsNullOrWhiteSpace(f.Properties.GetValueOrDefault("migrationTypeSymbolId")))
            .GroupBy(f => f.Properties["migrationTypeSymbolId"], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.FactId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        // Index semantic provider configs by contextTypeSymbolId.
        var providersByContext = facts
            .Where(f => f.FactType == FactTypes.EfCoreProviderConfigured
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && f.EvidenceTier == EvidenceTiers.Tier1Semantic
                && !string.IsNullOrWhiteSpace(f.Properties.GetValueOrDefault("contextTypeSymbolId")))
            .GroupBy(f => f.Properties["contextTypeSymbolId"], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.FactId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        // Index context-scoped gaps (opaque wrappers, untrusted provider extensions, conditional-only branches, etc.).
        var providerGapsByContext = facts
            .Where(f => f.FactType == FactTypes.AnalysisGap
                && f.RuleId == RuleIds.DatabaseEfCoreProviderConfig
                && !string.IsNullOrWhiteSpace(f.Properties.GetValueOrDefault("contextTypeSymbolId")))
            .GroupBy(f => f.Properties["contextTypeSymbolId"], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.FactId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);

        // Index unconditional Tier2Structural <ProjectReference> edges from #1029 ProjectOwnershipExtractor.
        var projectRefGraph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var pref in facts.Where(f =>
            f.FactType == FactTypes.ProjectReferenceDeclared
            && f.RuleId == RuleIds.ProjectReference
            && f.EvidenceTier == EvidenceTiers.Tier2Structural
            && f.Properties.GetValueOrDefault("referenceStatus") == "resolved-in-repo"
            && f.Properties.GetValueOrDefault("referenceOperation") == "Include"
            && string.IsNullOrWhiteSpace(f.Properties.GetValueOrDefault("guards"))
            && !string.IsNullOrWhiteSpace(f.ProjectPath)
            && !string.IsNullOrWhiteSpace(f.Properties.GetValueOrDefault("targetProjectPath"))))
        {
            if (!projectRefGraph.TryGetValue(pref.ProjectPath!, out var targets))
            {
                targets = new HashSet<string>(StringComparer.Ordinal);
                projectRefGraph[pref.ProjectPath!] = targets;
            }
            targets.Add(pref.Properties["targetProjectPath"]);
        }

        // Index #1026 qualified direct NuGet provider package hints per project (corroboration only).
        var packageFamiliesByProject = facts
            .Where(f => f.FactType == FactTypes.PackageReferenced
                && f.RuleId == RuleIds.ProjectFile
                && !ProjectFileReader.IsUnqualifiedProjectReference(f.FactType, f.RuleId, f.Evidence.ExtractorVersion, f.Properties)
                && !string.IsNullOrWhiteSpace(f.ProjectPath)
                && f.TargetSymbol is not null
                && NuGetProviderPackages.ContainsKey(f.TargetSymbol))
            .GroupBy(f => f.ProjectPath!, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.Select(f => NuGetProviderPackages[f.TargetSymbol!])
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(v => v, StringComparer.Ordinal)
                    .ToArray(),
                StringComparer.Ordinal);

        // Precompute migration projects by (contextTypeSymbolId, migrationAssemblyName) for ambiguity/collision detection.
        var projectsByContextAndAssembly = new Dictionary<(string ContextId, string AssemblyName), HashSet<string>>();
        foreach (var migration in admittedMigrations)
        {
            var migId = migration.Properties["targetSymbolId"];
            var migAsm = ExtractSimpleAssemblyName(migration.Properties.GetValueOrDefault("targetAssemblyIdentity"));
            var migProj = migration.ProjectPath ?? string.Empty;
            if (string.IsNullOrWhiteSpace(migAsm) || string.IsNullOrWhiteSpace(migProj))
                continue;
            if (!contextLinksByMigration.TryGetValue(migId, out var links))
                continue;
            foreach (var ctxId in links.Select(l => l.Properties["contextTypeSymbolId"]).Distinct(StringComparer.Ordinal))
            {
                var key = (ctxId, migAsm);
                if (!projectsByContextAndAssembly.TryGetValue(key, out var set))
                {
                    set = new HashSet<string>(StringComparer.Ordinal);
                    projectsByContextAndAssembly[key] = set;
                }
                set.Add(migProj);
            }
        }

        var emitted = new List<CodeFact>();
        foreach (var migration in admittedMigrations)
        {
            var migSymbolId = migration.Properties["targetSymbolId"];
            var migTypeName = migration.Properties.GetValueOrDefault("migrationTypeName") ?? migration.TargetSymbol ?? "unknown";
            var migAssemblyName = ExtractSimpleAssemblyName(migration.Properties.GetValueOrDefault("targetAssemblyIdentity"));
            var migProjectPath = migration.ProjectPath ?? "unknown";
            var span = new EvidenceSpan(
                migration.Evidence.FilePath,
                migration.Evidence.StartLine,
                migration.Evidence.EndLine,
                null,
                nameof(EfCoreMigrationContextLinkExtractor),
                ScannerVersions.EfCoreMigrationContextLinkExtractor);

            // Step 1: Verify unique compiler-bound [DbContext(typeof(...))] link and absence of migration-scoped context-link gaps.
            var migrationLinkGaps = contextLinkGapsByMigration.GetValueOrDefault(migSymbolId) ?? [];
            if (migrationLinkGaps.Length > 0)
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    "unknown", "unknown", "migration-context-binding-gap", emitted);
                continue;
            }
            var contextLinks = contextLinksByMigration.GetValueOrDefault(migSymbolId) ?? [];
            var distinctContexts = contextLinks
                .Select(l => l.Properties["contextTypeSymbolId"])
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            if (distinctContexts.Length == 0)
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    "unknown", "unknown", "missing-dbcontext-attribute", emitted);
                continue;
            }
            if (distinctContexts.Length > 1)
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    "unknown", "unknown", "ambiguous-dbcontext-attribute", emitted);
                continue;
            }

            var contextLink = contextLinks[0];
            var contextSymbolId = contextLink.Properties["contextTypeSymbolId"];
            var contextTypeName = contextLink.Properties.GetValueOrDefault("contextTypeName") ?? contextLink.TargetSymbol ?? "unknown";
            var contextAssemblyName = contextLink.Properties.GetValueOrDefault("contextAssemblyName") ?? "unknown";

            // Step 2: Gather all bound provider configs and gaps for this DbContext (including inherited OnConfiguring from base DbContexts).
            var configList = new List<CodeFact>(providersByContext.GetValueOrDefault(contextSymbolId) ?? []);
            var gapList = new List<CodeFact>(providerGapsByContext.GetValueOrDefault(contextSymbolId) ?? []);

            if (contextLink.Properties.TryGetValue("inheritedOnConfiguringBaseSymbolIds", out var inheritedCsv)
                && !string.IsNullOrWhiteSpace(inheritedCsv))
            {
                foreach (var baseId in inheritedCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (providersByContext.TryGetValue(baseId, out var baseConfigs))
                    {
                        foreach (var baseCfg in baseConfigs.Where(c => c.Properties.GetValueOrDefault("configurationKind") == "on-configuring"))
                            configList.Add(baseCfg);
                    }
                    if (providerGapsByContext.TryGetValue(baseId, out var baseGaps))
                    {
                        foreach (var baseGap in baseGaps.Where(g => g.Properties.GetValueOrDefault("configurationKind") == "on-configuring"))
                            gapList.Add(baseGap);
                    }
                }
            }

            var configs = configList.ToArray();
            var ctxGaps = gapList.ToArray();
            var hasExternalInheritedOnConfiguring = contextLink.Properties.GetValueOrDefault("inheritedExternalOnConfiguring") == "true";

            var configuredProviders = new SortedSet<string>(StringComparer.Ordinal);
            var runtimeProviders = new SortedSet<string>(StringComparer.Ordinal);
            var designTimeProviders = new SortedSet<string>(StringComparer.Ordinal);
            var anyConditional = false;

            foreach (var cfg in configs)
            {
                var family = cfg.Properties.GetValueOrDefault("providerFamily");
                if (!string.IsNullOrWhiteSpace(family))
                {
                    configuredProviders.Add(family);
                    var surface = cfg.Properties.GetValueOrDefault("configurationSurface");
                    if (surface == "design-time") designTimeProviders.Add(family);
                    else runtimeProviders.Add(family);
                }

                if (cfg.Properties.GetValueOrDefault("conditionallyCompiled") == "true")
                {
                    anyConditional = true;
                }

                var disabledCsv = cfg.Properties.GetValueOrDefault("disabledBranchProviders");
                if (!string.IsNullOrWhiteSpace(disabledCsv))
                {
                    anyConditional = true;
                    foreach (var disabled in disabledCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        configuredProviders.Add(disabled);
                    }
                }
            }

            foreach (var gap in ctxGaps)
            {
                var disabledCsv = gap.Properties.GetValueOrDefault("disabledBranchProviders");
                if (!string.IsNullOrWhiteSpace(disabledCsv))
                {
                    anyConditional = true;
                    foreach (var disabled in disabledCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        configuredProviders.Add(disabled);
                    }
                }
            }

            // FX-12: Multiple distinct providers configured for one context -> keep providerScope=unknown with MultipleProvidersConfiguredForContext!
            if (configuredProviders.Count > 1)
            {
                var designTimeDivergence = runtimeProviders.Count > 0
                    && designTimeProviders.Count > 0
                    && !runtimeProviders.SetEquals(designTimeProviders);
                var configuredCsv = string.Join(',', configuredProviders);
                EmitConflictingProviders(
                    manifest,
                    span,
                    migration.ProjectPath,
                    migSymbolId,
                    migTypeName,
                    migAssemblyName,
                    migProjectPath,
                    contextSymbolId,
                    contextTypeName,
                    configuredCsv,
                    designTimeDivergence,
                    anyConditional,
                    emitted);
                continue;
            }

            // Check blocking context gaps (opaque wrappers, untrusted extensions, conditional-only compilation, unresolved bindings, inherited external OnConfiguring, or any other provider-config gap).
            if (hasExternalInheritedOnConfiguring)
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "inherited-on-configuring-unavailable", emitted);
                continue;
            }
            if (ctxGaps.Any(g => g.Properties.GetValueOrDefault("gapKind") == "ProviderConfigurationWrapperUnavailable"))
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "opaque-wrapper-unavailable", emitted);
                continue;
            }
            if (ctxGaps.Any(g => g.Properties.GetValueOrDefault("gapKind") == "UntrustedProviderExtensionMethod"))
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "untrusted-provider-extension", emitted);
                continue;
            }
            if (anyConditional || ctxGaps.Any(g => g.Properties.GetValueOrDefault("gapKind") == "ConditionalCompilationProviderUnavailable"))
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "conditional-compilation-provider", emitted);
                continue;
            }
            if (ctxGaps.Any(g => g.Properties.GetValueOrDefault("gapKind") == "SemanticBindingUnavailable"))
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "provider-semantic-binding-unavailable", emitted);
                continue;
            }
            if (ctxGaps.Any(g => g.Properties.GetValueOrDefault("gapKind") == "DynamicMigrationsAssemblyUnavailable"))
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "dynamic-migrations-assembly", emitted);
                continue;
            }
            if (ctxGaps.Length > 0)
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "provider-configuration-gap", emitted);
                continue;
            }
            if (configs.Length == 0)
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "no-provider-configured-for-context", emitted);
                continue;
            }
            if (configs.Any(c => c.Properties.GetValueOrDefault("runtimeConditioned") == "true"))
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "runtime-conditioned-provider", emitted);
                continue;
            }

            // Check dynamic / conditional / conflicting / unresolved / wrapped MigrationsAssembly calls on configs for this context.
            if (configs.Any(c => c.Properties.GetValueOrDefault("migrationsAssemblyStatus") is "dynamic-unavailable" or "conditional-unavailable" or "conflicting-unavailable" or "unresolved" or "wrapper-unavailable"))
            {
                var statusReason = configs.Select(c => c.Properties.GetValueOrDefault("migrationsAssemblyStatus")).FirstOrDefault(s =>
                    s is "dynamic-unavailable" or "conditional-unavailable" or "conflicting-unavailable" or "unresolved" or "wrapper-unavailable") switch
                {
                    "conditional-unavailable" => "conditional-migrations-assembly",
                    "wrapper-unavailable" => "opaque-wrapper-unavailable",
                    "unresolved" => "provider-semantic-binding-unavailable",
                    _ => "dynamic-migrations-assembly"
                };
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, statusReason, emitted);
                continue;
            }

            var distinctEffectiveMigAssemblies = configs
                .Select(c => c.Properties.GetValueOrDefault("migrationsAssemblyStatus") == "literal"
                    && !string.IsNullOrWhiteSpace(c.Properties.GetValueOrDefault("migrationsAssembly"))
                        ? c.Properties["migrationsAssembly"]
                        : contextAssemblyName)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (distinctEffectiveMigAssemblies.Length > 1)
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, "conflicting-migrations-assembly", emitted);
                continue;
            }

            // Step 3: Verify assembly name match AND static project-reference reachability!
            var matchedConfigs = new List<(CodeFact Config, string ProjectLinkTier, string ReferenceChain)>();
            string? firstFailureReason = null;

            foreach (var cfg in configs)
            {
                var status = cfg.Properties.GetValueOrDefault("migrationsAssemblyStatus") ?? "none";
                var declaredAsm = cfg.Properties.GetValueOrDefault("migrationsAssembly");

                if (status == "literal")
                {
                    if (!string.Equals(declaredAsm, migAssemblyName, StringComparison.Ordinal))
                    {
                        firstFailureReason ??= "migrations-assembly-mismatch";
                        continue;
                    }
                }
                else
                {
                    // Without MigrationsAssembly(...), EF Core only discovers migrations in the DbContext's own assembly.
                    if (!string.Equals(migAssemblyName, contextAssemblyName, StringComparison.Ordinal))
                    {
                        firstFailureReason ??= "missing-migrations-assembly-link";
                        continue;
                    }
                }

                var cfgProject = cfg.ProjectPath;
                if (string.IsNullOrWhiteSpace(cfgProject) || string.IsNullOrWhiteSpace(migration.ProjectPath))
                {
                    firstFailureReason ??= "missing-project-reference";
                    continue;
                }

                if (string.Equals(cfgProject, migration.ProjectPath, StringComparison.Ordinal))
                {
                    matchedConfigs.Add((cfg, "none", "same-project"));
                    continue;
                }

                var chain = FindProjectReferenceChain(projectRefGraph, cfgProject, migration.ProjectPath);
                if (chain is null)
                {
                    firstFailureReason ??= "missing-project-reference";
                    continue;
                }

                // Check for assembly name collision: does cfgProject reach >1 distinct migrations projects with the SAME assembly name & context?
                if (projectsByContextAndAssembly.TryGetValue((contextSymbolId, migAssemblyName), out var candidateProjects)
                    && candidateProjects.Count > 1
                    && candidateProjects.Count(p => string.Equals(p, cfgProject, StringComparison.Ordinal) || FindProjectReferenceChain(projectRefGraph, cfgProject, p) is not null) > 1)
                {
                    firstFailureReason = "ambiguous-migrations-assembly-target";
                    matchedConfigs.Clear();
                    break;
                }

                matchedConfigs.Add((cfg, EvidenceTiers.Tier2Structural, string.Join("->", chain)));
            }

            if (matchedConfigs.Count == 0)
            {
                EmitUnavailable(manifest, span, migration.ProjectPath, migSymbolId, migTypeName, migAssemblyName, migProjectPath,
                    contextSymbolId, contextTypeName, firstFailureReason ?? "missing-project-reference", emitted);
                continue;
            }

            var resolvedProvider = configuredProviders.First();
            var requiresStructuralLink = matchedConfigs.Any(m => m.ProjectLinkTier == EvidenceTiers.Tier2Structural);
            var resolvedTier = requiresStructuralLink ? EvidenceTiers.Tier2Structural : EvidenceTiers.Tier1Semantic;

            var hasRuntime = matchedConfigs.Any(m => m.Config.Properties.GetValueOrDefault("configurationSurface") == "runtime");
            var hasDesignTime = matchedConfigs.Any(m => m.Config.Properties.GetValueOrDefault("configurationSurface") == "design-time");
            var surfaceLabel = (hasRuntime, hasDesignTime) switch
            {
                (true, true) => "runtime+design-time",
                (false, true) => "design-time",
                _ => "runtime"
            };

            var primaryMatch = matchedConfigs[0];
            var providerProjectPath = primaryMatch.Config.ProjectPath ?? "unknown";
            var packageHintStatus = ComputePackageHintStatus(packageFamiliesByProject, providerProjectPath, resolvedProvider);

            var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["configurationKind"] = primaryMatch.Config.Properties.GetValueOrDefault("configurationKind") ?? "unknown",
                ["configurationSurface"] = surfaceLabel,
                ["contextBindingTier"] = EvidenceTiers.Tier1Semantic,
                ["contextTypeName"] = contextTypeName,
                ["contextTypeSymbolId"] = contextSymbolId,
                ["coverageLabel"] = "bounded-static-migration-provider-scope",
                ["frameworkFamily"] = "ef-core",
                ["limitations"] = ProviderScopeLimitations,
                ["migrationAssemblyName"] = migAssemblyName,
                ["migrationBindingTier"] = EvidenceTiers.Tier1Semantic,
                ["migrationProjectPath"] = migProjectPath,
                ["migrationTypeName"] = migTypeName,
                ["migrationTypeSymbolId"] = migSymbolId,
                ["packageHintStatus"] = packageHintStatus,
                ["projectLinkTier"] = requiresStructuralLink ? EvidenceTiers.Tier2Structural : "none",
                ["projectReferenceChain"] = primaryMatch.ReferenceChain,
                ["providerBindingTier"] = EvidenceTiers.Tier1Semantic,
                ["providerMethodName"] = primaryMatch.Config.Properties.GetValueOrDefault("providerMethodName") ?? "unknown",
                ["providerProjectPath"] = providerProjectPath,
                ["providerScope"] = resolvedProvider,
                ["resolutionStatus"] = "resolved",
                ["runtimeUseProven"] = "false"
            };
            if (primaryMatch.Config.Properties.TryGetValue("migrationsAssembly", out var matchedMigAsm) && !string.IsNullOrWhiteSpace(matchedMigAsm))
            {
                props["migrationsAssembly"] = matchedMigAsm;
            }

            emitted.Add(FactFactory.Create(
                manifest,
                FactTypes.FrameworkMigrationProviderScopeResolved,
                RuleIds.DatabaseFrameworkMigrationProviderScope,
                resolvedTier,
                span,
                projectPath: migration.ProjectPath,
                sourceSymbol: migTypeName,
                targetSymbol: contextTypeName,
                contractElement: resolvedProvider,
                properties: props));
        }

        return emitted
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.FactType, StringComparer.Ordinal)
            .ThenBy(f => f.FactId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>
    /// Reads verified migration provider-scope resolution facts from a scan or index.
    /// Legacy pre-#1030 indexes without these facts never manufacture provider scopes,
    /// and facts with mismatched commit SHA or unknown extractor versions are rejected
    /// and returned in <paramref name="provenanceGapFactIds"/>.
    /// </summary>
    public static IReadOnlyList<VerifiedMigrationProviderScopeSummary> ReadVerifiedMigrationProviderScopes(
        ScanManifest manifest,
        IReadOnlyList<CodeFact> facts,
        out IReadOnlyList<string> provenanceGapFactIds)
    {
        var gapIds = new List<string>();
        var results = new List<VerifiedMigrationProviderScopeSummary>();

        foreach (var fact in facts
            .Where(f => f.FactType == FactTypes.FrameworkMigrationProviderScopeResolved)
            .OrderBy(f => f.Evidence.FilePath, StringComparer.Ordinal)
            .ThenBy(f => f.FactId, StringComparer.Ordinal))
        {
            if (fact.Evidence is null
                || !string.Equals(fact.RuleId, RuleIds.DatabaseFrameworkMigrationProviderScope, StringComparison.Ordinal)
                || !string.Equals(fact.CommitSha, manifest.CommitSha, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(fact.Evidence.FilePath)
                || !AllowedLinkerVersions.Contains(fact.Evidence.ExtractorVersion))
            {
                gapIds.Add(fact.FactId);
                continue;
            }

            results.Add(new VerifiedMigrationProviderScopeSummary(
                fact.Properties.GetValueOrDefault("migrationTypeSymbolId") ?? "unknown",
                fact.Properties.GetValueOrDefault("migrationTypeName") ?? fact.SourceSymbol ?? "unknown",
                fact.Properties.GetValueOrDefault("contextTypeSymbolId") ?? "unknown",
                fact.Properties.GetValueOrDefault("providerScope") ?? "unknown",
                fact.Properties.GetValueOrDefault("resolutionStatus") ?? "unknown",
                fact.Properties.GetValueOrDefault("configurationSurface") ?? "unknown",
                RuntimeUseProven: false,
                ProvenanceVerified: true));
        }

        provenanceGapFactIds = gapIds.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        return results;
    }

    private static void EmitUnavailable(
        ScanManifest manifest,
        EvidenceSpan span,
        string? projectPath,
        string migSymbolId,
        string migTypeName,
        string migAssemblyName,
        string migProjectPath,
        string contextSymbolId,
        string contextTypeName,
        string reason,
        List<CodeFact> emitted)
    {
        emitted.Add(FactFactory.Create(
            manifest,
            FactTypes.FrameworkMigrationProviderScopeResolved,
            RuleIds.DatabaseFrameworkMigrationProviderScope,
            EvidenceTiers.Tier4Unknown,
            span,
            projectPath: projectPath,
            sourceSymbol: migTypeName,
            targetSymbol: contextTypeName,
            contractElement: "unknown",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["configurationSurface"] = "unknown",
                ["contextTypeName"] = contextTypeName,
                ["contextTypeSymbolId"] = contextSymbolId,
                ["coverageLabel"] = "reduced-static-migration-provider-scope",
                ["frameworkFamily"] = "ef-core",
                ["limitations"] = ProviderScopeLimitations,
                ["migrationAssemblyName"] = migAssemblyName,
                ["migrationProjectPath"] = migProjectPath,
                ["migrationTypeName"] = migTypeName,
                ["migrationTypeSymbolId"] = migSymbolId,
                ["providerScope"] = "unknown",
                ["reason"] = reason,
                ["resolutionStatus"] = "unavailable",
                ["runtimeUseProven"] = "false"
            }));

        emitted.Add(FactFactory.Create(
            manifest,
            FactTypes.AnalysisGap,
            RuleIds.DatabaseFrameworkMigrationProviderScope,
            EvidenceTiers.Tier4Unknown,
            span,
            projectPath: projectPath,
            sourceSymbol: migTypeName,
            contractElement: "ProviderScopeUnavailable",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["contextTypeSymbolId"] = contextSymbolId,
                ["coverageLabel"] = "reduced-static-migration-provider-scope",
                ["frameworkFamily"] = "ef-core",
                ["gapKind"] = "ProviderScopeUnavailable",
                ["limitations"] = GapLimitations,
                ["migrationTypeSymbolId"] = migSymbolId,
                ["providerScope"] = "unknown",
                ["reason"] = reason,
                ["runtimeUseProven"] = "false"
            }));
    }

    private static void EmitConflictingProviders(
        ScanManifest manifest,
        EvidenceSpan span,
        string? projectPath,
        string migSymbolId,
        string migTypeName,
        string migAssemblyName,
        string migProjectPath,
        string contextSymbolId,
        string contextTypeName,
        string configuredProvidersCsv,
        bool designTimeDivergence,
        bool conditionallyCompiled,
        List<CodeFact> emitted)
    {
        emitted.Add(FactFactory.Create(
            manifest,
            FactTypes.FrameworkMigrationProviderScopeResolved,
            RuleIds.DatabaseFrameworkMigrationProviderScope,
            EvidenceTiers.Tier4Unknown,
            span,
            projectPath: projectPath,
            sourceSymbol: migTypeName,
            targetSymbol: contextTypeName,
            contractElement: "unknown",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["conditionallyCompiled"] = conditionallyCompiled ? "true" : "false",
                ["configurationSurface"] = designTimeDivergence ? "runtime+design-time" : "unknown",
                ["configuredProviders"] = configuredProvidersCsv,
                ["contextTypeName"] = contextTypeName,
                ["contextTypeSymbolId"] = contextSymbolId,
                ["coverageLabel"] = "reduced-static-migration-provider-scope",
                ["designTimeDivergence"] = designTimeDivergence ? "true" : "false",
                ["frameworkFamily"] = "ef-core",
                ["limitations"] = ProviderScopeLimitations,
                ["migrationAssemblyName"] = migAssemblyName,
                ["migrationProjectPath"] = migProjectPath,
                ["migrationTypeName"] = migTypeName,
                ["migrationTypeSymbolId"] = migSymbolId,
                ["providerScope"] = "unknown",
                ["reason"] = "multiple-providers-configured",
                ["resolutionStatus"] = "conflicting-providers",
                ["runtimeUseProven"] = "false"
            }));

        emitted.Add(FactFactory.Create(
            manifest,
            FactTypes.AnalysisGap,
            RuleIds.DatabaseFrameworkMigrationProviderScope,
            EvidenceTiers.Tier4Unknown,
            span,
            projectPath: projectPath,
            sourceSymbol: migTypeName,
            contractElement: "MultipleProvidersConfiguredForContext",
            properties: new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["conditionallyCompiled"] = conditionallyCompiled ? "true" : "false",
                ["configuredProviders"] = configuredProvidersCsv,
                ["contextTypeSymbolId"] = contextSymbolId,
                ["coverageLabel"] = "reduced-static-migration-provider-scope",
                ["designTimeDivergence"] = designTimeDivergence ? "true" : "false",
                ["frameworkFamily"] = "ef-core",
                ["gapKind"] = "MultipleProvidersConfiguredForContext",
                ["limitations"] = GapLimitations,
                ["migrationTypeSymbolId"] = migSymbolId,
                ["providerScope"] = "unknown",
                ["runtimeUseProven"] = "false"
            }));
    }

    private static string ComputePackageHintStatus(
        Dictionary<string, string[]> packageFamiliesByProject,
        string providerProjectPath,
        string resolvedProvider)
    {
        if (!packageFamiliesByProject.TryGetValue(providerProjectPath, out var families) || families.Length == 0)
            return "none";
        if (families.Length == 1 && string.Equals(families[0], resolvedProvider, StringComparison.Ordinal))
            return "corroborated";
        return "conflicting";
    }

    private static List<string>? FindProjectReferenceChain(
        Dictionary<string, HashSet<string>> graph,
        string startProject,
        string targetProject)
    {
        var queue = new Queue<List<string>>();
        var visited = new HashSet<string>(StringComparer.Ordinal) { startProject };
        queue.Enqueue([startProject]);

        while (queue.Count > 0)
        {
            var path = queue.Dequeue();
            var current = path[^1];
            if (!graph.TryGetValue(current, out var neighbors))
                continue;
            foreach (var next in neighbors.OrderBy(n => n, StringComparer.Ordinal))
            {
                if (string.Equals(next, targetProject, StringComparison.Ordinal))
                {
                    var complete = new List<string>(path) { next };
                    return complete;
                }
                if (visited.Add(next))
                {
                    var extended = new List<string>(path) { next };
                    queue.Enqueue(extended);
                }
            }
        }
        return null;
    }

    private static string ExtractSimpleAssemblyName(string? assemblyIdentity)
    {
        if (string.IsNullOrWhiteSpace(assemblyIdentity))
            return "unknown";
        var comma = assemblyIdentity.IndexOf(',', StringComparison.Ordinal);
        return comma > 0 ? assemblyIdentity[..comma].Trim() : assemblyIdentity.Trim();
    }

    private static (string Status, string? AssemblyName) ExtractMigrationsAssembly(
        string? projectPath,
        string filePath,
        InvocationExpressionSyntax providerInvocation,
        IMethodSymbol providerMethod,
        IAssemblySymbol? providerAssembly,
        List<(int Start, int End)> conditionalRanges,
        SemanticModel model,
        string contextSymbolId,
        List<SemanticFactCandidate> gaps)
    {
        var optionsActionArg = FindProviderOptionsActionArgument(providerInvocation, providerMethod);
        if (optionsActionArg is null)
            return ("none", null);

        if (optionsActionArg.Expression is not AnonymousFunctionExpressionSyntax lambda)
        {
            gaps.Add(CreateSemanticGap(
                projectPath,
                filePath,
                optionsActionArg,
                RuleIds.DatabaseEfCoreProviderConfig,
                "ProviderConfigurationWrapperUnavailable",
                contextSymbolId: contextSymbolId,
                extra: ("reason", "non-lambda-provider-options-action")));
            return ("wrapper-unavailable", null);
        }

        var relParam = (model.GetSymbolInfo(lambda).Symbol as IMethodSymbol)?.Parameters
            .FirstOrDefault(p => IsTrustedRelationalOptionsBuilder(p.Type));
        bool IsTrustedRelFluent(IMethodSymbol m) => IsTrustedRelationalBuilderMethod(m, providerAssembly);
        var provenRelational = relParam is not null
            ? CollectProvenOriginAliases(lambda, relParam, IsTrustedRelFluent, IsTrustedRelationalOptionsBuilder, model)
            : new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var mayRelational = relParam is not null
            ? CollectSeededMayAliases(lambda, relParam, IsTrustedRelationalOptionsBuilder, model)
            : new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var mayRelationalNames = mayRelational.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);

        var foundLiterals = new SortedSet<string>(StringComparer.Ordinal);
        var hadDynamic = false;
        var hadConditional = false;
        var hadUnresolved = false;
        var hadWrapper = false;

        // Fail closed if disabled #if/#elif/#else branches inside the options callback mention MigrationsAssembly.
        if (HasDisabledMigrationsAssembly(lambda))
        {
            hadConditional = true;
            gaps.Add(CreateSemanticGap(
                projectPath,
                filePath,
                lambda,
                RuleIds.DatabaseEfCoreProviderConfig,
                "ConditionalCompilationProviderUnavailable",
                contextSymbolId: contextSymbolId,
                extra: ("reason", "conditional-migrations-assembly")));
        }

        foreach (var call in lambda.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            var callName = InvocationName(call);
            var callSymbol = model.GetSymbolInfo(call).Symbol as IMethodSymbol;
            if (callSymbol is null)
            {
                if (string.Equals(callName, "MigrationsAssembly", StringComparison.Ordinal)
                    || EnumerateCallOperands(call, null).Any(expr =>
                        ExpressionReferencesSymbols(expr, mayRelational, IsTrustedRelationalOptionsBuilder, model)
                        || ExpressionReferencesTrackedName(expr, mayRelationalNames)))
                {
                    hadUnresolved = true;
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        call,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "SemanticBindingUnavailable",
                        contextSymbolId: contextSymbolId));
                }
                continue;
            }

            if (string.Equals(callName, "MigrationsAssembly", StringComparison.Ordinal)
                && IsTrustedRelationalOptionsBuilder(callSymbol.ContainingType))
            {
                var relReceiver = GetCallReceiverExpression(call, callSymbol);
                var unwrappedRelReceiver = UnwrapTrustedFluentExpression(
                    relReceiver,
                    IsTrustedRelFluent,
                    IsTrustedRelationalOptionsBuilder,
                    model);
                var isProvenRelReceiver = unwrappedRelReceiver is not null
                    && model.GetSymbolInfo(unwrappedRelReceiver).Symbol is { } relRecvSym
                    && provenRelational.Contains(relRecvSym);

                if (!isProvenRelReceiver)
                {
                    // If the callback parameter MAY flow into this receiver (e.g. ternary or conditional reassignment),
                    // fail closed as dynamic-unavailable; if it is an unrelated builder (e.g. other.MigrationsAssembly),
                    // do not attribute its assembly selection to this provider configuration.
                    if (ExpressionReferencesSymbols(relReceiver, mayRelational, IsTrustedRelationalOptionsBuilder, model))
                    {
                        hadDynamic = true;
                        gaps.Add(CreateSemanticGap(
                            projectPath,
                            filePath,
                            call,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            "DynamicMigrationsAssemblyUnavailable",
                            contextSymbolId: contextSymbolId,
                            extra: ("reason", "uncertain-migrations-assembly-receiver")));
                    }
                    continue;
                }

                if (IsInsideSpan(call.SpanStart, conditionalRanges))
                {
                    hadConditional = true;
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        call,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "ConditionalCompilationProviderUnavailable",
                        contextSymbolId: contextSymbolId,
                        extra: ("reason", "conditional-migrations-assembly")));
                    continue;
                }

                if (IsConditionallyOrDeferredExecuted(call, lambda))
                {
                    hadDynamic = true;
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        call,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "DynamicMigrationsAssemblyUnavailable",
                        contextSymbolId: contextSymbolId,
                        extra: ("reason", "branch-or-loop-conditioned-migrations-assembly")));
                    continue;
                }

                var asmArg = FindArgumentForParameter(call, callSymbol, 0);
                if (asmArg is not null
                    && model.GetConstantValue(asmArg.Expression) is { HasValue: true, Value: string literal }
                    && !string.IsNullOrWhiteSpace(literal))
                {
                    foundLiterals.Add(literal);
                }
                else
                {
                    hadDynamic = true;
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        call,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "DynamicMigrationsAssemblyUnavailable",
                        contextSymbolId: contextSymbolId));
                }
                continue;
            }

            // Detect opaque helpers receiving the relational options builder (direct, aliased, cast, wrapped, or via delegate).
            var original = (callSymbol.ReducedFrom ?? callSymbol).OriginalDefinition;
            if (IsTrustedRelationalBuilderMethod(original, providerAssembly)
                || original.ContainingType?.SpecialType == SpecialType.System_Object)
            {
                continue;
            }

            if (EnumerateCallOperands(call, callSymbol).Any(expr =>
                ExpressionReferencesSymbols(expr, mayRelational, IsTrustedRelationalOptionsBuilder, model)))
            {
                hadWrapper = true;
                gaps.Add(CreateSemanticGap(
                    projectPath,
                    filePath,
                    call,
                    RuleIds.DatabaseEfCoreProviderConfig,
                    "ProviderConfigurationWrapperUnavailable",
                    contextSymbolId: contextSymbolId,
                    extra: ("reason", "relational-options-builder-passed-to-helper")));
            }
        }

        // Detect relational options builder passed into non-EF constructors (e.g. b => new MigrationHelper(b).Apply()).
        foreach (var creation in lambda.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            var ctorSymbol = model.GetSymbolInfo(creation).Symbol as IMethodSymbol;
            if (ctorSymbol is not null && IsTrustedRelationalBuilderMethod(ctorSymbol.OriginalDefinition, providerAssembly))
                continue;
            if (creation.ArgumentList is null)
                continue;

            if (creation.ArgumentList.Arguments.Any(arg =>
                ExpressionReferencesSymbols(arg.Expression, mayRelational, IsTrustedRelationalOptionsBuilder, model)))
            {
                if (ctorSymbol is null)
                {
                    hadUnresolved = true;
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        creation,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "SemanticBindingUnavailable",
                        contextSymbolId: contextSymbolId));
                }
                else
                {
                    hadWrapper = true;
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        creation,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "ProviderConfigurationWrapperUnavailable",
                        contextSymbolId: contextSymbolId,
                        extra: ("reason", "relational-options-builder-passed-to-helper")));
                }
            }
        }

        // Detect relational options builder escaping via assignment to a field, property, object initializer, or outer captured variable.
        foreach (var assign in lambda.DescendantNodes().OfType<AssignmentExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            if (!ExpressionReferencesSymbols(assign.Right, mayRelational, IsTrustedRelationalOptionsBuilder, model))
                continue;

            var lhsSymbol = model.GetSymbolInfo(assign.Left).Symbol;
            if (lhsSymbol is not null && IsDeclaredInsideScope(lhsSymbol, lambda))
                continue;

            hadWrapper = true;
            gaps.Add(CreateSemanticGap(
                projectPath,
                filePath,
                assign,
                RuleIds.DatabaseEfCoreProviderConfig,
                "ProviderConfigurationWrapperUnavailable",
                contextSymbolId: contextSymbolId,
                extra: ("reason", "relational-options-builder-escaped-via-assignment")));
        }

        if (hadWrapper) return ("wrapper-unavailable", null);
        if (hadUnresolved) return ("unresolved", null);
        if (hadConditional) return ("conditional-unavailable", null);
        if (hadDynamic) return ("dynamic-unavailable", null);
        if (foundLiterals.Count > 1) return ("conflicting-unavailable", null);
        if (foundLiterals.Count == 1) return ("literal", foundLiterals.First());
        return ("none", null);
    }

    private static bool IsTrustedRelationalBuilderMethod(IMethodSymbol originalMethod, IAssemblySymbol? providerAssembly)
    {
        if (IsTrustedEfCoreOptionsBuilderMethod(originalMethod))
            return true;
        var asm = originalMethod.ContainingAssembly;
        return asm is not null
            && providerAssembly is not null
            && originalMethod.DeclaringSyntaxReferences.Length == 0
            && originalMethod.Locations.All(l => !l.IsInSource)
            && asm.Locations.All(l => !l.IsInSource)
            && SymbolEqualityComparer.Default.Equals(asm, providerAssembly);
    }

    private static bool IsConditionallyOrDeferredExecuted(SyntaxNode node, SyntaxNode boundary)
    {
        var insideTryWithCatch = false;
        for (var probe = node.Parent; probe is not null && probe != boundary; probe = probe.Parent)
        {
            if (probe is TryStatementSyntax tryStmt && tryStmt.Catches.Count > 0)
            {
                insideTryWithCatch = true;
                break;
            }
        }

        SyntaxNode previous = node;
        for (var current = node.Parent; current is not null; previous = current, current = current.Parent)
        {
            if (current is BlockSyntax block && previous is StatementSyntax blockStmt)
            {
                if (HasPrecedingControlFlowExit(block.Statements, blockStmt, insideTryWithCatch))
                    return true;
            }
            else if (current is SwitchSectionSyntax switchSection && previous is StatementSyntax sectionStmt)
            {
                if (HasPrecedingControlFlowExit(switchSection.Statements, sectionStmt, insideTryWithCatch))
                    return true;
            }
            else if (current is CompilationUnitSyntax unit && previous is GlobalStatementSyntax targetGlobal)
            {
                foreach (var member in unit.Members)
                {
                    if (ReferenceEquals(member, targetGlobal))
                        break;
                    if (member is GlobalStatementSyntax precedingGlobal
                        && StatementContainsScopeExit(precedingGlobal.Statement, insideTryWithCatch))
                    {
                        return true;
                    }
                }
            }

            if (ReferenceEquals(current, boundary))
                break;

            if (current is IfStatementSyntax
                or SwitchStatementSyntax
                or SwitchExpressionSyntax
                or ConditionalExpressionSyntax
                or WhileStatementSyntax
                or ForStatementSyntax
                or ForEachStatementSyntax
                or ForEachVariableStatementSyntax
                or DoStatementSyntax
                or CatchClauseSyntax
                or CatchFilterClauseSyntax
                or ConditionalAccessExpressionSyntax
                or AnonymousFunctionExpressionSyntax
                or LocalFunctionStatementSyntax)
            {
                return true;
            }

            if (current is BinaryExpressionSyntax binary
                && binary.Kind() is SyntaxKind.LogicalAndExpression
                    or SyntaxKind.LogicalOrExpression
                    or SyntaxKind.CoalesceExpression
                && ReferenceEquals(binary.Right, previous))
            {
                return true;
            }

            if (current is AssignmentExpressionSyntax assignment
                && assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)
                && ReferenceEquals(assignment.Right, previous))
            {
                return true;
            }
        }
        return false;
    }

    private static bool HasPrecedingControlFlowExit(
        SyntaxList<StatementSyntax> statements,
        StatementSyntax targetStatement,
        bool treatThrowAsExit)
    {
        for (var i = 0; i < statements.Count; i++)
        {
            var stmt = statements[i];
            if (ReferenceEquals(stmt, targetStatement))
                return false;
            if (StatementContainsScopeExit(stmt, treatThrowAsExit))
                return true;
        }
        return false;
    }

    private static bool StatementContainsScopeExit(SyntaxNode root, bool treatThrowAsExit)
    {
        foreach (var node in root.DescendantNodesAndSelf(descendIntoChildren: n =>
            n is not AnonymousFunctionExpressionSyntax and not LocalFunctionStatementSyntax))
        {
            if (node is ReturnStatementSyntax
                or GotoStatementSyntax
                or BreakStatementSyntax
                or ContinueStatementSyntax
                or YieldStatementSyntax)
            {
                return true;
            }
            if (treatThrowAsExit && node is ThrowStatementSyntax or ThrowExpressionSyntax)
            {
                return true;
            }
        }
        return false;
    }

    private static void InspectOptionsBuilderEscapes(
        string? projectPath,
        string filePath,
        SyntaxNode scopeNode,
        string contextId,
        IParameterSymbol optionsParam,
        SemanticModel model,
        List<SemanticFactCandidate> gaps,
        HashSet<(string ContextId, int SpanStart)> reportedWrapperSpans,
        string helperReason,
        string? configurationKind = null)
    {
        var tracked = CollectSeededMayAliases(
            scopeNode,
            optionsParam,
            t => IsTrustedDbContextOptionsBuilder(t, out _),
            model);
        var trackedNames = tracked.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);

        foreach (var call in scopeNode.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            var callName = InvocationName(call);
            var callSymbol = model.GetSymbolInfo(call).Symbol as IMethodSymbol;
            if (callSymbol is null)
            {
                // Unresolved allowlisted Use* calls are reported by Pass 4 as SemanticBindingUnavailable.
                if (AllowlistedMethodFamilies.ContainsKey(callName))
                    continue;

                if (EnumerateCallOperands(call, null).Any(expr =>
                    ExpressionReferencesSymbols(expr, tracked, t => IsTrustedDbContextOptionsBuilder(t, out _), model)
                    || ExpressionReferencesTrackedName(expr, trackedNames)))
                {
                    if (reportedWrapperSpans.Add((contextId, call.SpanStart)))
                    {
                        gaps.Add(CreateSemanticGap(
                            projectPath,
                            filePath,
                            call,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            "SemanticBindingUnavailable",
                            contextSymbolId: contextId,
                            configurationKind: configurationKind));
                    }
                }
                continue;
            }

            var original = (callSymbol.ReducedFrom ?? callSymbol).OriginalDefinition;
            if (MatchAllowlistedProviderExtension(original) is not null
                || IsTrustedEfCoreOptionsBuilderMethod(original)
                || original.ContainingType?.SpecialType == SpecialType.System_Object)
            {
                continue;
            }

            // Untrusted Use* lookalikes on real DbContextOptionsBuilder are handled separately in Pass 4 as UntrustedProviderExtensionMethod.
            if (AllowlistedMethodFamilies.ContainsKey(callName)
                && original.Parameters.Length > 0
                && IsTrustedDbContextOptionsBuilder(original.Parameters[0].Type, out _))
            {
                continue;
            }

            if (EnumerateCallOperands(call, callSymbol).Any(expr =>
                ExpressionReferencesSymbols(expr, tracked, t => IsTrustedDbContextOptionsBuilder(t, out _), model)))
            {
                if (reportedWrapperSpans.Add((contextId, call.SpanStart)))
                {
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        call,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        "ProviderConfigurationWrapperUnavailable",
                        contextSymbolId: contextId,
                        extra: ("reason", helperReason),
                        configurationKind: configurationKind));
                }
            }
        }

        foreach (var creation in scopeNode.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            var ctorSymbol = model.GetSymbolInfo(creation).Symbol as IMethodSymbol;
            if (ctorSymbol is not null && IsTrustedEfCoreOptionsBuilderMethod(ctorSymbol.OriginalDefinition))
                continue;
            if (creation.ArgumentList is null)
                continue;

            if (creation.ArgumentList.Arguments.Any(arg =>
                ExpressionReferencesSymbols(arg.Expression, tracked, t => IsTrustedDbContextOptionsBuilder(t, out _), model)))
            {
                if (reportedWrapperSpans.Add((contextId, creation.SpanStart)))
                {
                    gaps.Add(CreateSemanticGap(
                        projectPath,
                        filePath,
                        creation,
                        RuleIds.DatabaseEfCoreProviderConfig,
                        ctorSymbol is null ? "SemanticBindingUnavailable" : "ProviderConfigurationWrapperUnavailable",
                        contextSymbolId: contextId,
                        extra: ctorSymbol is null ? null : ("reason", helperReason),
                        configurationKind: configurationKind));
                }
            }
        }

        foreach (var assign in scopeNode.DescendantNodes().OfType<AssignmentExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            if (!ExpressionReferencesSymbols(assign.Right, tracked, t => IsTrustedDbContextOptionsBuilder(t, out _), model))
                continue;

            var lhsSymbol = model.GetSymbolInfo(assign.Left).Symbol;
            if (lhsSymbol is not null && IsDeclaredInsideScope(lhsSymbol, scopeNode))
                continue;

            if (reportedWrapperSpans.Add((contextId, assign.SpanStart)))
            {
                gaps.Add(CreateSemanticGap(
                    projectPath,
                    filePath,
                    assign,
                    RuleIds.DatabaseEfCoreProviderConfig,
                    "ProviderConfigurationWrapperUnavailable",
                    contextSymbolId: contextId,
                    extra: ("reason", "options-builder-escaped-via-assignment"),
                    configurationKind: configurationKind));
            }
        }
    }

    private static HashSet<ISymbol> CollectSeededMayAliases(
        SyntaxNode scopeNode,
        ISymbol seedSymbol,
        Func<ITypeSymbol?, bool> isTargetBuilderType,
        SemanticModel model)
    {
        var tracked = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { seedSymbol };
        var declarators = scopeNode.DescendantNodes().OfType<VariableDeclaratorSyntax>().ToArray();
        var assignments = scopeNode.DescendantNodes().OfType<AssignmentExpressionSyntax>().ToArray();

        for (var pass = 0; pass < 8; pass++)
        {
            var changed = false;
            foreach (var decl in declarators)
            {
                if (decl.Initializer is null)
                    continue;
                if (model.GetDeclaredSymbol(decl) is ILocalSymbol localSym
                    && !tracked.Contains(localSym)
                    && ExpressionReferencesSymbols(decl.Initializer.Value, tracked, isTargetBuilderType, model))
                {
                    tracked.Add(localSym);
                    changed = true;
                }
            }

            foreach (var assign in assignments)
            {
                if (model.GetSymbolInfo(assign.Left).Symbol is (ILocalSymbol or IParameterSymbol) and var lhsSym
                    && !tracked.Contains(lhsSym)
                    && ExpressionReferencesSymbols(assign.Right, tracked, isTargetBuilderType, model))
                {
                    tracked.Add(lhsSym);
                    changed = true;
                }
            }

            if (!changed)
                break;
        }

        return tracked;
    }

    private static HashSet<ISymbol> CollectProvenOriginAliases(
        SyntaxNode scopeNode,
        ISymbol seedSymbol,
        Func<IMethodSymbol, bool> isTrustedFluentMethod,
        Func<ITypeSymbol?, bool> isTargetBuilderType,
        SemanticModel model)
    {
        var proven = new HashSet<ISymbol>(SymbolEqualityComparer.Default) { seedSymbol };
        var declarators = scopeNode.DescendantNodes().OfType<VariableDeclaratorSyntax>().ToArray();
        var assignmentsBySymbol = new Dictionary<ISymbol, List<ExpressionSyntax>>(SymbolEqualityComparer.Default);
        foreach (var assign in scopeNode.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (model.GetSymbolInfo(assign.Left).Symbol is { } lhsSym)
            {
                if (!assignmentsBySymbol.TryGetValue(lhsSym, out var list))
                {
                    list = [];
                    assignmentsBySymbol[lhsSym] = list;
                }
                list.Add(assign.Right);
            }
        }

        // If seedSymbol itself is reassigned inside scopeNode to something outside proven, keep seedSymbol only
        // if every assignment originates from proven (otherwise even seedSymbol's value can diverge).
        if (assignmentsBySymbol.TryGetValue(seedSymbol, out var seedReassignments))
        {
            if (seedReassignments.Any(rhs =>
                UnwrapTrustedFluentExpression(rhs, isTrustedFluentMethod, isTargetBuilderType, model) is not { } unwrapped
                || !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(unwrapped).Symbol, seedSymbol)))
            {
                proven.Remove(seedSymbol);
                return proven;
            }
        }

        for (var pass = 0; pass < 8; pass++)
        {
            var changed = false;
            foreach (var decl in declarators)
            {
                if (model.GetDeclaredSymbol(decl) is not ILocalSymbol localSym || proven.Contains(localSym))
                    continue;

                var hasValueSource = false;
                var allFromProven = true;

                if (decl.Initializer is not null)
                {
                    hasValueSource = true;
                    var unwrappedInit = UnwrapTrustedFluentExpression(
                        decl.Initializer.Value,
                        isTrustedFluentMethod,
                        isTargetBuilderType,
                        model);
                    if (unwrappedInit is null
                        || model.GetSymbolInfo(unwrappedInit).Symbol is not { } initSym
                        || !proven.Contains(initSym))
                    {
                        allFromProven = false;
                    }
                }

                if (allFromProven && assignmentsBySymbol.TryGetValue(localSym, out var assigns))
                {
                    foreach (var rhs in assigns)
                    {
                        hasValueSource = true;
                        var unwrappedRhs = UnwrapTrustedFluentExpression(
                            rhs,
                            isTrustedFluentMethod,
                            isTargetBuilderType,
                            model);
                        if (unwrappedRhs is null
                            || model.GetSymbolInfo(unwrappedRhs).Symbol is not { } rhsSym
                            || !proven.Contains(rhsSym))
                        {
                            allFromProven = false;
                            break;
                        }
                    }
                }

                if (hasValueSource && allFromProven)
                {
                    proven.Add(localSym);
                    changed = true;
                }
            }

            if (!changed)
                break;
        }

        return proven;
    }

    private static bool ExpressionReferencesSymbols(
        ExpressionSyntax? expr,
        HashSet<ISymbol> tracked,
        Func<ITypeSymbol?, bool> isTargetBuilderType,
        SemanticModel model,
        int depth = 0)
    {
        if (expr is null || depth > 12 || tracked.Count == 0)
            return false;

        var unwrapped = UnwrapExpression(expr, isTargetBuilderType, model);
        if (unwrapped is null)
            return false;

        if (model.GetSymbolInfo(unwrapped).Symbol is { } sym && tracked.Contains(sym))
            return true;

        return unwrapped switch
        {
            ConditionalExpressionSyntax cond =>
                ExpressionReferencesSymbols(cond.WhenTrue, tracked, isTargetBuilderType, model, depth + 1)
                || ExpressionReferencesSymbols(cond.WhenFalse, tracked, isTargetBuilderType, model, depth + 1),
            BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.CoalesceExpression) =>
                ExpressionReferencesSymbols(bin.Left, tracked, isTargetBuilderType, model, depth + 1)
                || ExpressionReferencesSymbols(bin.Right, tracked, isTargetBuilderType, model, depth + 1),
            SwitchExpressionSyntax sw => sw.Arms.Any(a =>
                ExpressionReferencesSymbols(a.Expression, tracked, isTargetBuilderType, model, depth + 1)),
            AssignmentExpressionSyntax assign =>
                ExpressionReferencesSymbols(assign.Right, tracked, isTargetBuilderType, model, depth + 1),
            InitializerExpressionSyntax init => init.Expressions.Any(e =>
                ExpressionReferencesSymbols(e, tracked, isTargetBuilderType, model, depth + 1)),
            ArrayCreationExpressionSyntax arr when arr.Initializer is not null =>
                ExpressionReferencesSymbols(arr.Initializer, tracked, isTargetBuilderType, model, depth + 1),
            ImplicitArrayCreationExpressionSyntax impArr =>
                ExpressionReferencesSymbols(impArr.Initializer, tracked, isTargetBuilderType, model, depth + 1),
            CollectionExpressionSyntax col => col.Elements
                .OfType<ExpressionElementSyntax>()
                .Any(e => ExpressionReferencesSymbols(e.Expression, tracked, isTargetBuilderType, model, depth + 1)),
            TupleExpressionSyntax tuple => tuple.Arguments.Any(a =>
                ExpressionReferencesSymbols(a.Expression, tracked, isTargetBuilderType, model, depth + 1)),
            AnonymousObjectCreationExpressionSyntax anon => anon.Initializers.Any(i =>
                ExpressionReferencesSymbols(i.Expression, tracked, isTargetBuilderType, model, depth + 1)),
            _ => false
        };
    }

    private static ExpressionSyntax? UnwrapTrustedFluentExpression(
        ExpressionSyntax? expression,
        Func<IMethodSymbol, bool> isTrustedFluentMethod,
        Func<ITypeSymbol?, bool> isTargetBuilderType,
        SemanticModel model)
    {
        var current = expression;
        var guard = 0;
        while (current is not null && guard++ < 16)
        {
            switch (current)
            {
                case ParenthesizedExpressionSyntax paren:
                    current = paren.Expression;
                    continue;
                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    current = postfix.Operand;
                    continue;
                case CastExpressionSyntax cast:
                    current = cast.Expression;
                    continue;
                case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AsExpression):
                    current = bin.Left;
                    continue;
                case InvocationExpressionSyntax call
                    when model.GetSymbolInfo(call).Symbol is IMethodSymbol callSym
                        && isTrustedFluentMethod((callSym.ReducedFrom ?? callSym).OriginalDefinition)
                        && model.GetTypeInfo(call).Type is { } returnType
                        && isTargetBuilderType(returnType):
                    var recv = GetCallReceiverExpression(call, callSym)
                        ?? (callSym.IsExtensionMethod && callSym.ReducedFrom is null
                            ? FindArgumentForParameter(call, callSym, 0)?.Expression
                            : null);
                    if (recv is null)
                        return current;
                    current = recv;
                    continue;
            }
            break;
        }
        return current;
    }

    private static ArgumentSyntax? FindArgumentForParameter(
        InvocationExpressionSyntax invocation,
        IMethodSymbol method,
        int parameterIndex)
    {
        if (parameterIndex < 0 || parameterIndex >= method.Parameters.Length)
            return null;
        var targetParam = method.Parameters[parameterIndex];
        var args = invocation.ArgumentList.Arguments;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg.NameColon is not null)
            {
                if (arg.NameColon.Name.Identifier.ValueText.Equals(targetParam.Name, StringComparison.Ordinal))
                    return arg;
            }
            else if (i == parameterIndex)
            {
                return arg;
            }
        }
        return null;
    }

    private static HashSet<ISymbol> CollectTrackedBuilderAliases(
        SyntaxNode scopeNode,
        SemanticModel model,
        Func<ITypeSymbol?, bool> isTargetBuilderType,
        ISymbol? seedSymbol = null)
    {
        var tracked = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        if (seedSymbol is not null)
        {
            tracked.Add(seedSymbol);
        }

        foreach (var paramSyntax in scopeNode.DescendantNodesAndSelf().OfType<ParameterSyntax>())
        {
            if (model.GetDeclaredSymbol(paramSyntax) is IParameterSymbol paramSym
                && isTargetBuilderType(paramSym.Type))
            {
                tracked.Add(paramSym);
            }
        }

        var declarators = scopeNode.DescendantNodes().OfType<VariableDeclaratorSyntax>().ToArray();
        foreach (var decl in declarators)
        {
            if (model.GetDeclaredSymbol(decl) is ILocalSymbol localSym
                && isTargetBuilderType(localSym.Type))
            {
                tracked.Add(localSym);
            }
        }

        var assignments = scopeNode.DescendantNodes().OfType<AssignmentExpressionSyntax>().ToArray();
        for (var pass = 0; pass < 8; pass++)
        {
            var changed = false;
            foreach (var decl in declarators)
            {
                if (decl.Initializer is null)
                    continue;
                if (model.GetDeclaredSymbol(decl) is ILocalSymbol localSym
                    && !tracked.Contains(localSym)
                    && ExpressionReferencesTrackedBuilder(decl.Initializer.Value, tracked, isTargetBuilderType, model))
                {
                    tracked.Add(localSym);
                    changed = true;
                }
            }

            foreach (var assign in assignments)
            {
                if (model.GetSymbolInfo(assign.Left).Symbol is (ILocalSymbol or IParameterSymbol) and var lhsSym
                    && !tracked.Contains(lhsSym)
                    && ExpressionReferencesTrackedBuilder(assign.Right, tracked, isTargetBuilderType, model))
                {
                    tracked.Add(lhsSym);
                    changed = true;
                }
            }

            if (!changed)
                break;
        }

        return tracked;
    }

    private static (Dictionary<ISymbol, HashSet<INamedTypeSymbol>> ContextsBySymbol, HashSet<ISymbol> UncertainSymbols)
        CollectGenericBuilderContextMap(SyntaxNode scopeNode, SemanticModel model)
    {
        var map = new Dictionary<ISymbol, HashSet<INamedTypeSymbol>>(SymbolEqualityComparer.Default);
        var uncertain = new HashSet<ISymbol>(SymbolEqualityComparer.Default);

        static bool AddContext(Dictionary<ISymbol, HashSet<INamedTypeSymbol>> dict, ISymbol sym, INamedTypeSymbol ctx)
        {
            if (!dict.TryGetValue(sym, out var set))
            {
                set = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
                dict[sym] = set;
            }
            return set.Add(ctx);
        }

        foreach (var paramSyntax in scopeNode.DescendantNodesAndSelf().OfType<ParameterSyntax>())
        {
            if (model.GetDeclaredSymbol(paramSyntax) is IParameterSymbol paramSym
                && IsTrustedDbContextOptionsBuilder(paramSym.Type, out var ctx)
                && ctx is not null)
            {
                AddContext(map, paramSym, ctx);
            }
        }

        var declarators = scopeNode.DescendantNodes().OfType<VariableDeclaratorSyntax>().ToArray();
        var properties = scopeNode.DescendantNodes().OfType<PropertyDeclarationSyntax>().ToArray();
        foreach (var decl in declarators)
        {
            if (model.GetDeclaredSymbol(decl) is (ILocalSymbol or IFieldSymbol) and var declSym)
            {
                var declType = declSym switch
                {
                    ILocalSymbol l => l.Type,
                    IFieldSymbol f => f.Type,
                    _ => null
                };
                if (IsTrustedDbContextOptionsBuilder(declType, out var ctx) && ctx is not null)
                {
                    AddContext(map, declSym, ctx);
                }
            }
        }

        foreach (var prop in properties)
        {
            if (model.GetDeclaredSymbol(prop) is IPropertySymbol propSym
                && IsTrustedDbContextOptionsBuilder(propSym.Type, out var ctx)
                && ctx is not null)
            {
                AddContext(map, propSym, ctx);
            }
        }

        var assignments = scopeNode.DescendantNodes().OfType<AssignmentExpressionSyntax>().ToArray();
        for (var pass = 0; pass < 8; pass++)
        {
            var changed = false;
            foreach (var decl in declarators)
            {
                if (decl.Initializer is null)
                    continue;
                if (model.GetDeclaredSymbol(decl) is (ILocalSymbol or IFieldSymbol) and var declSym)
                {
                    foreach (var ctx in CollectGenericBuilderContexts(decl.Initializer.Value, map, model))
                    {
                        if (AddContext(map, declSym, ctx))
                            changed = true;
                    }
                }
            }

            foreach (var prop in properties)
            {
                var initExpr = prop.Initializer?.Value ?? prop.ExpressionBody?.Expression;
                if (initExpr is null)
                    continue;
                if (model.GetDeclaredSymbol(prop) is IPropertySymbol propSym)
                {
                    foreach (var ctx in CollectGenericBuilderContexts(initExpr, map, model))
                    {
                        if (AddContext(map, propSym, ctx))
                            changed = true;
                    }
                }
            }

            foreach (var assign in assignments)
            {
                if (model.GetSymbolInfo(assign.Left).Symbol is (ILocalSymbol or IParameterSymbol or IFieldSymbol or IPropertySymbol) and var lhsSym)
                {
                    foreach (var ctx in CollectGenericBuilderContexts(assign.Right, map, model))
                    {
                        if (AddContext(map, lhsSym, ctx))
                            changed = true;
                    }
                }
            }

            if (!changed)
                break;
        }

        // Mark symbols uncertain if they collect multiple contexts, or if any initializer/assignment
        // can flow an untyped/conditional/uncertain builder value into them.
        foreach (var (sym, ctxSet) in map)
        {
            if (ctxSet.Count > 1)
                uncertain.Add(sym);
        }

        for (var pass = 0; pass < 4; pass++)
        {
            var changed = false;
            foreach (var decl in declarators)
            {
                if (decl.Initializer is null)
                    continue;
                if (model.GetDeclaredSymbol(decl) is (ILocalSymbol or IFieldSymbol) and var declSym
                    && map.ContainsKey(declSym)
                    && !uncertain.Contains(declSym)
                    && IsUncertainGenericBuilderRhs(decl.Initializer.Value, map, uncertain, model))
                {
                    uncertain.Add(declSym);
                    changed = true;
                }
            }

            foreach (var prop in properties)
            {
                var initExpr = prop.Initializer?.Value ?? prop.ExpressionBody?.Expression;
                if (initExpr is null)
                    continue;
                if (model.GetDeclaredSymbol(prop) is IPropertySymbol propSym
                    && map.ContainsKey(propSym)
                    && !uncertain.Contains(propSym)
                    && IsUncertainGenericBuilderRhs(initExpr, map, uncertain, model))
                {
                    uncertain.Add(propSym);
                    changed = true;
                }
            }

            foreach (var assign in assignments)
            {
                if (model.GetSymbolInfo(assign.Left).Symbol is (ILocalSymbol or IParameterSymbol or IFieldSymbol or IPropertySymbol) and var lhsSym
                    && map.ContainsKey(lhsSym)
                    && !uncertain.Contains(lhsSym)
                    && IsUncertainGenericBuilderRhs(assign.Right, map, uncertain, model))
                {
                    uncertain.Add(lhsSym);
                    changed = true;
                }
            }

            if (!changed)
                break;
        }

        return (map, uncertain);
    }

    private static bool EnclosingCallablePreservesGenericOptionsBuilderReturn(SyntaxNode node, SemanticModel model)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case MethodDeclarationSyntax methodDecl:
                    return model.GetDeclaredSymbol(methodDecl) is IMethodSymbol m
                        && IsTrustedDbContextOptionsBuilder(m.ReturnType, out var mCtx)
                        && mCtx is not null;
                case LocalFunctionStatementSyntax localFn:
                    return model.GetDeclaredSymbol(localFn) is IMethodSymbol lf
                        && IsTrustedDbContextOptionsBuilder(lf.ReturnType, out var lfCtx)
                        && lfCtx is not null;
                case AccessorDeclarationSyntax accessor:
                    return model.GetDeclaredSymbol(accessor) is IMethodSymbol acc
                        && IsTrustedDbContextOptionsBuilder(acc.ReturnType, out var accCtx)
                        && accCtx is not null;
                case AnonymousFunctionExpressionSyntax anon:
                    return model.GetSymbolInfo(anon).Symbol is IMethodSymbol anonSym
                        && IsTrustedDbContextOptionsBuilder(anonSym.ReturnType, out var anonCtx)
                        && anonCtx is not null;
            }
        }
        return false;
    }

    private static void InspectGenericWrapperCallers(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> gaps,
        HashSet<(string ContextId, int SpanStart)> reportedWrapperSpans)
    {
        var cache = new Dictionary<(ISymbol Def, string TypeParamName), bool>();

        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol callSymbol)
                continue;
            if (TryGetTrustedDiRegistration(callSymbol, out _, out _, out _))
                continue;
            var originalMethod = (callSymbol.ReducedFrom ?? callSymbol).OriginalDefinition;
            if (MatchAllowlistedProviderExtension(originalMethod) is not null
                || IsTrustedEfCoreOptionsBuilderMethod(originalMethod))
            {
                continue;
            }

            // Case 1: Generic method call with concrete DbContext type argument (e.g., Register<OrdersContext>(services)).
            if (callSymbol.TypeArguments.Length > 0 && originalMethod.DeclaringSyntaxReferences.Length > 0)
            {
                for (var i = 0; i < callSymbol.TypeArguments.Length && i < originalMethod.TypeParameters.Length; i++)
                {
                    if (callSymbol.TypeArguments[i] is INamedTypeSymbol concreteCtx
                        && DerivesFromTrustedDbContext(concreteCtx)
                        && WrapperSymbolConfiguresDbContext(originalMethod, originalMethod.TypeParameters[i].Name, model.Compilation, cache, 0))
                    {
                        var ctxId = CreateContextSymbolId(concreteCtx);
                        if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, call.SpanStart)))
                        {
                            gaps.Add(CreateSemanticGap(
                                projectPath,
                                filePath,
                                call,
                                RuleIds.DatabaseEfCoreProviderConfig,
                                "ProviderConfigurationWrapperUnavailable",
                                contextSymbolId: ctxId,
                                extra: ("reason", "generic-wrapper-caller-unavailable")));
                        }
                    }
                }
            }

            // Case 2: Method call on a generic type instantiated with a concrete DbContext (e.g., DbRegistrar<OrdersContext>.Register(services)).
            if (callSymbol.ContainingType is { IsGenericType: true } constructedType
                && constructedType.OriginalDefinition.DeclaringSyntaxReferences.Length > 0)
            {
                var origType = constructedType.OriginalDefinition;
                for (var i = 0; i < constructedType.TypeArguments.Length && i < origType.TypeParameters.Length; i++)
                {
                    if (constructedType.TypeArguments[i] is INamedTypeSymbol concreteCtx
                        && DerivesFromTrustedDbContext(concreteCtx)
                        && WrapperSymbolConfiguresDbContext(origType, origType.TypeParameters[i].Name, model.Compilation, cache, 0))
                    {
                        var ctxId = CreateContextSymbolId(concreteCtx);
                        if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, call.SpanStart)))
                        {
                            gaps.Add(CreateSemanticGap(
                                projectPath,
                                filePath,
                                call,
                                RuleIds.DatabaseEfCoreProviderConfig,
                                "ProviderConfigurationWrapperUnavailable",
                                contextSymbolId: ctxId,
                                extra: ("reason", "generic-wrapper-caller-unavailable")));
                        }
                    }
                }
            }
        }

        // Case 3: Generic type construction (e.g., new DbRegistrar<OrdersContext>()).
        foreach (var creation in root.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>().OrderBy(n => n.SpanStart))
        {
            if (model.GetTypeInfo(creation).Type is not INamedTypeSymbol { IsGenericType: true } constructedType)
                continue;
            var origType = constructedType.OriginalDefinition;
            if (origType.DeclaringSyntaxReferences.Length == 0)
                continue;

            for (var i = 0; i < constructedType.TypeArguments.Length && i < origType.TypeParameters.Length; i++)
            {
                if (constructedType.TypeArguments[i] is INamedTypeSymbol concreteCtx
                    && DerivesFromTrustedDbContext(concreteCtx)
                    && WrapperSymbolConfiguresDbContext(origType, origType.TypeParameters[i].Name, model.Compilation, cache, 0))
                {
                    var ctxId = CreateContextSymbolId(concreteCtx);
                    if (!string.IsNullOrWhiteSpace(ctxId) && reportedWrapperSpans.Add((ctxId, creation.SpanStart)))
                    {
                        gaps.Add(CreateSemanticGap(
                            projectPath,
                            filePath,
                            creation,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            "ProviderConfigurationWrapperUnavailable",
                            contextSymbolId: ctxId,
                            extra: ("reason", "generic-wrapper-caller-unavailable")));
                    }
                }
            }
        }
    }

    private static bool WrapperSymbolConfiguresDbContext(
        ISymbol definitionSymbol,
        string typeParamName,
        Compilation compilation,
        Dictionary<(ISymbol Def, string TypeParamName), bool> cache,
        int depth)
    {
        if (depth > 4)
            return false;
        var key = (definitionSymbol, typeParamName);
        if (cache.TryGetValue(key, out var cached))
            return cached;

        cache[key] = false;
        var matched = false;
        foreach (var syntaxRef in definitionSymbol.DeclaringSyntaxReferences)
        {
            var declSyntax = syntaxRef.GetSyntax();
            foreach (var genericName in declSyntax.DescendantNodes().OfType<GenericNameSyntax>())
            {
                var name = genericName.Identifier.ValueText;
                if (name is not ("AddDbContext"
                    or "AddDbContextPool"
                    or "AddDbContextFactory"
                    or "AddPooledDbContextFactory"
                    or "ConfigureDbContext"
                    or "DbContextOptionsBuilder"
                    or "IDesignTimeDbContextFactory"))
                {
                    continue;
                }
                if (genericName.TypeArgumentList.Arguments.Any(arg =>
                    arg.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
                        .Any(id => string.Equals(id.Identifier.ValueText, typeParamName, StringComparison.Ordinal))))
                {
                    matched = true;
                    break;
                }
            }

            if (matched)
                break;

            foreach (var inv in declSyntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (AllowlistedMethodFamilies.ContainsKey(InvocationName(inv)))
                {
                    matched = true;
                    break;
                }
            }

            if (matched)
                break;

            // Follow transitive generic helper calls within the same compilation (up to depth 4).
            if (depth < 4 && compilation.ContainsSyntaxTree(syntaxRef.SyntaxTree))
            {
                var declModel = compilation.GetSemanticModel(syntaxRef.SyntaxTree);
                foreach (var innerCall in declSyntax.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (declModel.GetSymbolInfo(innerCall).Symbol is not IMethodSymbol innerMethod)
                        continue;
                    var innerOrig = (innerMethod.ReducedFrom ?? innerMethod).OriginalDefinition;
                    if (innerMethod.TypeArguments.Length > 0 && innerOrig.DeclaringSyntaxReferences.Length > 0)
                    {
                        for (var i = 0; i < innerMethod.TypeArguments.Length && i < innerOrig.TypeParameters.Length; i++)
                        {
                            if (innerMethod.TypeArguments[i] is ITypeParameterSymbol tp
                                && string.Equals(tp.Name, typeParamName, StringComparison.Ordinal)
                                && WrapperSymbolConfiguresDbContext(innerOrig, innerOrig.TypeParameters[i].Name, compilation, cache, depth + 1))
                            {
                                matched = true;
                                break;
                            }
                        }
                    }
                    if (matched)
                        break;
                }
            }

            if (matched)
                break;
        }

        cache[key] = matched;
        return matched;
    }

    private static bool IsUncertainGenericBuilderRhs(
        ExpressionSyntax rhs,
        Dictionary<ISymbol, HashSet<INamedTypeSymbol>> map,
        HashSet<ISymbol> uncertain,
        SemanticModel model)
    {
        var unwrapped = UnwrapExpression(rhs, t => IsTrustedDbContextOptionsBuilder(t, out _), model);
        if (unwrapped is ConditionalExpressionSyntax or SwitchExpressionSyntax
            || (unwrapped is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.CoalesceExpression)))
        {
            return true;
        }

        var rhsContexts = CollectGenericBuilderContexts(rhs, map, model);
        if (rhsContexts.Count != 1)
            return true;

        if (unwrapped is not null
            && model.GetSymbolInfo(unwrapped).Symbol is { } rhsSym
            && uncertain.Contains(rhsSym))
        {
            return true;
        }

        return false;
    }

    private static IReadOnlyList<INamedTypeSymbol> CollectGenericBuilderContexts(
        ExpressionSyntax? expr,
        Dictionary<ISymbol, HashSet<INamedTypeSymbol>> map,
        SemanticModel model)
    {
        var results = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        CollectGenericBuilderContextsCore(expr, map, model, results, 0);
        if (results.Count <= 1)
            return results.ToArray();
        return results
            .OrderBy(c => CreateContextSymbolId(c) ?? c.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat), StringComparer.Ordinal)
            .ToArray();
    }

    private static void CollectGenericBuilderContextsCore(
        ExpressionSyntax? expr,
        Dictionary<ISymbol, HashSet<INamedTypeSymbol>> map,
        SemanticModel model,
        HashSet<INamedTypeSymbol> results,
        int depth)
    {
        if (expr is null || depth > 12)
            return;

        if (model.GetTypeInfo(expr).Type is { } exprType
            && IsTrustedDbContextOptionsBuilder(exprType, out var directCtx)
            && directCtx is not null)
        {
            results.Add(directCtx);
        }

        var unwrapped = UnwrapExpression(expr, t => IsTrustedDbContextOptionsBuilder(t, out _), model);
        if (unwrapped is null)
            return;

        if (!ReferenceEquals(unwrapped, expr)
            && model.GetTypeInfo(unwrapped).Type is { } unwrappedType
            && IsTrustedDbContextOptionsBuilder(unwrappedType, out var unwrappedCtx)
            && unwrappedCtx is not null)
        {
            results.Add(unwrappedCtx);
        }

        if (model.GetSymbolInfo(unwrapped).Symbol is { } sym && map.TryGetValue(sym, out var mappedSet))
        {
            foreach (var mappedCtx in mappedSet)
                results.Add(mappedCtx);
        }

        switch (unwrapped)
        {
            case ConditionalExpressionSyntax cond:
                CollectGenericBuilderContextsCore(cond.WhenTrue, map, model, results, depth + 1);
                CollectGenericBuilderContextsCore(cond.WhenFalse, map, model, results, depth + 1);
                break;
            case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.CoalesceExpression):
                CollectGenericBuilderContextsCore(bin.Left, map, model, results, depth + 1);
                CollectGenericBuilderContextsCore(bin.Right, map, model, results, depth + 1);
                break;
            case SwitchExpressionSyntax sw:
                foreach (var arm in sw.Arms)
                    CollectGenericBuilderContextsCore(arm.Expression, map, model, results, depth + 1);
                break;
            case AssignmentExpressionSyntax assign:
                CollectGenericBuilderContextsCore(assign.Right, map, model, results, depth + 1);
                break;
            case InitializerExpressionSyntax init:
                foreach (var e in init.Expressions)
                    CollectGenericBuilderContextsCore(e, map, model, results, depth + 1);
                break;
            case ArrayCreationExpressionSyntax arr when arr.Initializer is not null:
                CollectGenericBuilderContextsCore(arr.Initializer, map, model, results, depth + 1);
                break;
            case ImplicitArrayCreationExpressionSyntax impArr:
                CollectGenericBuilderContextsCore(impArr.Initializer, map, model, results, depth + 1);
                break;
            case CollectionExpressionSyntax col:
                foreach (var elem in col.Elements.OfType<ExpressionElementSyntax>())
                    CollectGenericBuilderContextsCore(elem.Expression, map, model, results, depth + 1);
                break;
            case TupleExpressionSyntax tuple:
                foreach (var arg in tuple.Arguments)
                    CollectGenericBuilderContextsCore(arg.Expression, map, model, results, depth + 1);
                break;
            case AnonymousObjectCreationExpressionSyntax anon:
                foreach (var init in anon.Initializers)
                    CollectGenericBuilderContextsCore(init.Expression, map, model, results, depth + 1);
                break;
        }
    }

    private static bool ExpressionReferencesTrackedBuilder(
        ExpressionSyntax? expr,
        HashSet<ISymbol> tracked,
        Func<ITypeSymbol?, bool> isTargetBuilderType,
        SemanticModel model,
        int depth = 0)
    {
        if (expr is null || depth > 12)
            return false;

        if (model.GetTypeInfo(expr).Type is { } directType && isTargetBuilderType(directType))
            return true;

        var unwrapped = UnwrapExpression(expr, isTargetBuilderType, model);
        if (unwrapped is null)
            return false;

        if (!ReferenceEquals(unwrapped, expr)
            && model.GetTypeInfo(unwrapped).Type is { } unwrappedType
            && isTargetBuilderType(unwrappedType))
        {
            return true;
        }

        if (model.GetSymbolInfo(unwrapped).Symbol is { } sym && tracked.Contains(sym))
            return true;

        return unwrapped switch
        {
            ConditionalExpressionSyntax cond =>
                ExpressionReferencesTrackedBuilder(cond.WhenTrue, tracked, isTargetBuilderType, model, depth + 1)
                || ExpressionReferencesTrackedBuilder(cond.WhenFalse, tracked, isTargetBuilderType, model, depth + 1),
            BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.CoalesceExpression) =>
                ExpressionReferencesTrackedBuilder(bin.Left, tracked, isTargetBuilderType, model, depth + 1)
                || ExpressionReferencesTrackedBuilder(bin.Right, tracked, isTargetBuilderType, model, depth + 1),
            SwitchExpressionSyntax sw => sw.Arms.Any(a =>
                ExpressionReferencesTrackedBuilder(a.Expression, tracked, isTargetBuilderType, model, depth + 1)),
            AssignmentExpressionSyntax assign =>
                ExpressionReferencesTrackedBuilder(assign.Right, tracked, isTargetBuilderType, model, depth + 1),
            InitializerExpressionSyntax init => init.Expressions.Any(e =>
                ExpressionReferencesTrackedBuilder(e, tracked, isTargetBuilderType, model, depth + 1)),
            ArrayCreationExpressionSyntax arr when arr.Initializer is not null =>
                ExpressionReferencesTrackedBuilder(arr.Initializer, tracked, isTargetBuilderType, model, depth + 1),
            ImplicitArrayCreationExpressionSyntax impArr =>
                ExpressionReferencesTrackedBuilder(impArr.Initializer, tracked, isTargetBuilderType, model, depth + 1),
            CollectionExpressionSyntax col => col.Elements
                .OfType<ExpressionElementSyntax>()
                .Any(e => ExpressionReferencesTrackedBuilder(e.Expression, tracked, isTargetBuilderType, model, depth + 1)),
            TupleExpressionSyntax tuple => tuple.Arguments.Any(a =>
                ExpressionReferencesTrackedBuilder(a.Expression, tracked, isTargetBuilderType, model, depth + 1)),
            AnonymousObjectCreationExpressionSyntax anon => anon.Initializers.Any(i =>
                ExpressionReferencesTrackedBuilder(i.Expression, tracked, isTargetBuilderType, model, depth + 1)),
            _ => false
        };
    }

    private static bool ExpressionReferencesTrackedName(ExpressionSyntax expr, HashSet<string> trackedNames)
    {
        if (trackedNames.Count == 0)
            return false;
        foreach (var id in expr.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (trackedNames.Contains(id.Identifier.ValueText))
                return true;
        }
        return false;
    }

    private static ExpressionSyntax? UnwrapExpression(
        ExpressionSyntax? expression,
        Func<ITypeSymbol?, bool> isTargetBuilderType,
        SemanticModel model)
    {
        var current = expression;
        var guard = 0;
        while (current is not null && guard++ < 16)
        {
            switch (current)
            {
                case ParenthesizedExpressionSyntax paren:
                    current = paren.Expression;
                    continue;
                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    current = postfix.Operand;
                    continue;
                case CastExpressionSyntax cast:
                    current = cast.Expression;
                    continue;
                case BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AsExpression):
                    current = bin.Left;
                    continue;
                case InvocationExpressionSyntax call
                    when call.Expression is MemberAccessExpressionSyntax memberAccess
                        && model.GetTypeInfo(call).Type is { } returnType
                        && isTargetBuilderType(returnType):
                    current = memberAccess.Expression;
                    continue;
                case InvocationExpressionSyntax call
                    when call.Expression is MemberBindingExpressionSyntax
                        && call.Parent is ConditionalAccessExpressionSyntax condAccess
                        && model.GetTypeInfo(call).Type is { } condReturnType
                        && isTargetBuilderType(condReturnType):
                    current = condAccess.Expression;
                    continue;
            }
            break;
        }
        return current;
    }

    private static IEnumerable<ExpressionSyntax> EnumerateCallOperands(
        InvocationExpressionSyntax call,
        IMethodSymbol? callSymbol)
    {
        var receiver = GetCallReceiverExpression(call, callSymbol);
        if (receiver is not null)
            yield return receiver;

        foreach (var arg in call.ArgumentList.Arguments)
        {
            yield return arg.Expression;
        }
    }

    private static ExpressionSyntax? GetCallReceiverExpression(InvocationExpressionSyntax call, IMethodSymbol? callSymbol)
    {
        if (call.Expression is MemberAccessExpressionSyntax memberAccess)
        {
            if (callSymbol is null || callSymbol.ReducedFrom is not null || !callSymbol.IsStatic)
                return memberAccess.Expression;
        }
        else if (call.Expression is MemberBindingExpressionSyntax
            && call.Parent is ConditionalAccessExpressionSyntax conditionalAccess)
        {
            return conditionalAccess.Expression;
        }
        return null;
    }

    private static IReadOnlyList<INamedTypeSymbol> ResolveTargetContextsForOperand(
        ExpressionSyntax expr,
        Dictionary<ISymbol, HashSet<INamedTypeSymbol>> genericContextMap,
        IReadOnlyList<INamedTypeSymbol> factoryContexts,
        SemanticModel model)
    {
        var genericContexts = CollectGenericBuilderContexts(expr, genericContextMap, model);
        return genericContexts.Count > 0 ? genericContexts : factoryContexts;
    }

    private static bool IsDeclaredInsideScope(ISymbol symbol, SyntaxNode scopeNode)
    {
        if (symbol is IParameterSymbol { RefKind: RefKind.Ref or RefKind.Out })
            return false;
        if (symbol is not (ILocalSymbol or IParameterSymbol))
            return false;
        foreach (var syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.SyntaxTree == scopeNode.SyntaxTree
                && scopeNode.Span.Contains(syntaxRef.Span))
            {
                return true;
            }
        }
        return false;
    }

    private static ArgumentSyntax? FindProviderOptionsActionArgument(InvocationExpressionSyntax invocation, IMethodSymbol method)
    {
        var args = invocation.ArgumentList.Arguments;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            IParameterSymbol? param = null;
            if (arg.NameColon is not null)
            {
                var name = arg.NameColon.Name.Identifier.ValueText;
                param = method.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.Ordinal));
            }
            else if (i < method.Parameters.Length)
            {
                param = method.Parameters[i];
            }

            if (param?.Type is INamedTypeSymbol { Name: "Action", TypeArguments.Length: 1 } actionType
                && IsTrustedRelationalOptionsBuilder(actionType.TypeArguments[0]))
            {
                return arg;
            }
        }
        return null;
    }

    private static SyntaxNode FindEnclosingExecutableScope(SyntaxNode node, SyntaxNode fallbackRoot)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is BaseMethodDeclarationSyntax
                or AccessorDeclarationSyntax
                or PropertyDeclarationSyntax
                or CompilationUnitSyntax)
            {
                return current;
            }
            if (ReferenceEquals(current, fallbackRoot))
                return fallbackRoot;
        }
        return fallbackRoot;
    }

    private static IReadOnlyList<(INamedTypeSymbol Context, string ConfigKind, string ConfigSurface, SyntaxNode? ScopeNode, bool UncertainReceiver)>
        ResolveContextBindings(
            InvocationExpressionSyntax invocation,
            ExpressionSyntax? receiverExpression,
            SyntaxNode fileRoot,
            Dictionary<ISymbol, HashSet<INamedTypeSymbol>> fileGenericBuilderMap,
            HashSet<ISymbol> fileUncertainSymbols,
            SemanticModel model)
    {
        var enclosingExecutableScope = FindEnclosingExecutableScope(invocation, fileRoot);
        var enclosingTypeNode = invocation.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();

        // 1. Generic receiver DbContextOptionsBuilder<TContext> directly carries TContext!
        if (receiverExpression is not null
            && model.GetTypeInfo(receiverExpression).Type is { } receiverType
            && IsTrustedDbContextOptionsBuilder(receiverType, out var genericContext)
            && genericContext is not null)
        {
            if (enclosingTypeNode is not null
                && model.GetDeclaredSymbol(enclosingTypeNode) is INamedTypeSymbol typeSymbol
                && ImplementsDesignTimeFactoryFor(typeSymbol, genericContext))
            {
                return [(genericContext, "design-time-factory", "design-time", enclosingExecutableScope, false)];
            }
            return [(genericContext, "options-builder-generic", "runtime", enclosingExecutableScope, false)];
        }

        // 2. Walk back along trusted fluent/cast/parenthesized DbContextOptionsBuilder chain to root expression.
        bool IsTrustedOptionsFluent(IMethodSymbol m) =>
            IsTrustedEfCoreOptionsBuilderMethod(m) || MatchAllowlistedProviderExtension(m) is not null;
        var rootExpr = UnwrapTrustedFluentExpression(
            receiverExpression,
            IsTrustedOptionsFluent,
            t => IsTrustedDbContextOptionsBuilder(t, out _),
            model);
        var rootSymbol = rootExpr is not null ? model.GetSymbolInfo(rootExpr).Symbol : null;

        // 2a. Search ALL enclosing AddDbContext* / AddDbContextFactory / AddPooledDbContextFactory / ConfigureDbContext lambdas
        // (innermost to outermost) so captured options builders inside nested lambdas (e.g. Action configure = () => o.UseSqlServer(...))
        // still bind to the enclosing registration while retaining deferred-execution detection.
        foreach (var enclosingLambda in invocation.Ancestors().OfType<AnonymousFunctionExpressionSyntax>())
        {
            if (enclosingLambda.Parent is not ArgumentSyntax lambdaArg
                || lambdaArg.Parent?.Parent is not InvocationExpressionSyntax outerDiCall
                || !TryGetTrustedDiRegistrationFromInvocation(outerDiCall, model, out var diKind, out var diContext, out _, out _)
                || diContext is null)
            {
                continue;
            }

            var optionsParam = FindOptionsBuilderLambdaParameter(enclosingLambda, model);
            if (optionsParam is null)
                continue;

            var provenOptions = CollectProvenOriginAliases(
                enclosingLambda,
                optionsParam,
                IsTrustedOptionsFluent,
                t => IsTrustedDbContextOptionsBuilder(t, out _),
                model);
            if (rootSymbol is not null && provenOptions.Contains(rootSymbol))
            {
                return [(diContext, diKind, "runtime", enclosingLambda, false)];
            }

            var mayOptions = CollectSeededMayAliases(
                enclosingLambda,
                optionsParam,
                t => IsTrustedDbContextOptionsBuilder(t, out _),
                model);
            if (ExpressionReferencesSymbols(
                receiverExpression,
                mayOptions,
                t => IsTrustedDbContextOptionsBuilder(t, out _),
                model))
            {
                return [(diContext, diKind, "runtime", enclosingLambda, true)];
            }
        }

        // 2b. Check enclosing DbContext.OnConfiguring(DbContextOptionsBuilder) using strict proven-origin vs may-alias tracking.
        var enclosingMethodNode = invocation.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (enclosingMethodNode is not null
            && model.GetDeclaredSymbol(enclosingMethodNode) is IMethodSymbol enclosingMethodSym
            && IsTrustedOnConfiguringOverride(enclosingMethodSym)
            && enclosingMethodSym.ContainingType is { } onConfiguringContext
            && DerivesFromTrustedDbContext(onConfiguringContext))
        {
            var optionsParam = enclosingMethodSym.Parameters.FirstOrDefault();
            if (optionsParam is not null)
            {
                var provenOptions = CollectProvenOriginAliases(
                    enclosingMethodNode,
                    optionsParam,
                    IsTrustedOptionsFluent,
                    t => IsTrustedDbContextOptionsBuilder(t, out _),
                    model);
                if (rootSymbol is not null && provenOptions.Contains(rootSymbol))
                {
                    return [(onConfiguringContext, "on-configuring", "runtime", enclosingMethodNode, false)];
                }

                var mayOptions = CollectSeededMayAliases(
                    enclosingMethodNode,
                    optionsParam,
                    t => IsTrustedDbContextOptionsBuilder(t, out _),
                    model);
                if (ExpressionReferencesSymbols(
                    receiverExpression,
                    mayOptions,
                    t => IsTrustedDbContextOptionsBuilder(t, out _),
                    model))
                {
                    return [(onConfiguringContext, "on-configuring", "runtime", enclosingMethodNode, true)];
                }
            }
        }

        // 2c. Generic DbContextOptionsBuilder<TContext> local, multi-context alias/ternary (including top-level statements,
        // constructors, property accessors, and methods), or untyped local in IDesignTimeDbContextFactory<T>.
        if (receiverExpression is not null)
        {
            var aliasedGenericContexts = CollectGenericBuilderContexts(receiverExpression, fileGenericBuilderMap, model);
            if (aliasedGenericContexts.Count > 0)
            {
                var isUncertain = aliasedGenericContexts.Count > 1
                    || (rootSymbol is not null && fileUncertainSymbols.Contains(rootSymbol))
                    || rootExpr is ConditionalExpressionSyntax or SwitchExpressionSyntax
                    || (rootExpr is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.CoalesceExpression));

                var results = new List<(INamedTypeSymbol, string, string, SyntaxNode?, bool)>(aliasedGenericContexts.Count);
                var enclosingTypeSym = enclosingTypeNode is not null
                    ? model.GetDeclaredSymbol(enclosingTypeNode) as INamedTypeSymbol
                    : null;
                foreach (var ctx in aliasedGenericContexts)
                {
                    if (enclosingTypeSym is not null && ImplementsDesignTimeFactoryFor(enclosingTypeSym, ctx))
                    {
                        results.Add((ctx, "design-time-factory", "design-time", enclosingExecutableScope, isUncertain));
                    }
                    else
                    {
                        results.Add((ctx, "options-builder-generic", "runtime", enclosingExecutableScope, isUncertain));
                    }
                }
                return results;
            }
        }

        if (rootSymbol is ILocalSymbol local)
        {
            if (IsTrustedDbContextOptionsBuilder(local.Type, out var localContext) && localContext is not null)
            {
                if (enclosingTypeNode is not null
                    && model.GetDeclaredSymbol(enclosingTypeNode) is INamedTypeSymbol typeSymbol
                    && ImplementsDesignTimeFactoryFor(typeSymbol, localContext))
                {
                    return [(localContext, "design-time-factory", "design-time", enclosingExecutableScope, false)];
                }
                return [(localContext, "options-builder-generic", "runtime", enclosingExecutableScope, false)];
            }

            if (enclosingTypeNode is not null
                && model.GetDeclaredSymbol(enclosingTypeNode) is INamedTypeSymbol factoryType
                && TryGetSingleDesignTimeFactoryContext(factoryType, out var factoryContext)
                && factoryContext is not null)
            {
                return [(factoryContext, "design-time-factory", "design-time", enclosingExecutableScope, false)];
            }
        }

        return [];
    }

    private static IReadOnlyList<(INamedTypeSymbol Context, string ConfigKind)> TryResolveContextsFromEnclosingScope(
        InvocationExpressionSyntax invocation,
        Dictionary<ISymbol, HashSet<INamedTypeSymbol>> fileGenericBuilderMap,
        SemanticModel model)
    {
        var genericContexts = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        if (invocation.Expression is MemberAccessExpressionSyntax memberAccess)
        {
            foreach (var ctx in CollectGenericBuilderContexts(memberAccess.Expression, fileGenericBuilderMap, model))
                genericContexts.Add(ctx);
        }

        foreach (var arg in invocation.ArgumentList.Arguments)
        {
            foreach (var ctx in CollectGenericBuilderContexts(arg.Expression, fileGenericBuilderMap, model))
                genericContexts.Add(ctx);
        }

        if (genericContexts.Count > 0)
        {
            return genericContexts
                .OrderBy(c => CreateContextSymbolId(c) ?? c.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat), StringComparer.Ordinal)
                .Select(c => (c, "options-builder-generic"))
                .ToArray();
        }

        foreach (var lambda in invocation.Ancestors().OfType<AnonymousFunctionExpressionSyntax>())
        {
            if (lambda.Parent is ArgumentSyntax outerArg && outerArg.Parent?.Parent is InvocationExpressionSyntax outerCall
                && TryGetTrustedDiRegistrationFromInvocation(outerCall, model, out var diKind, out var diContext, out _, out _)
                && diContext is not null)
            {
                return [(diContext, diKind)];
            }
        }

        var methodNode = invocation.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (methodNode is not null
            && model.GetDeclaredSymbol(methodNode) is IMethodSymbol methodSymbol
            && IsTrustedOnConfiguringOverride(methodSymbol)
            && methodSymbol.ContainingType is { } onConfiguringContext
            && DerivesFromTrustedDbContext(onConfiguringContext))
        {
            return [(onConfiguringContext, "on-configuring")];
        }

        var typeNode = invocation.Ancestors().OfType<TypeDeclarationSyntax>().FirstOrDefault();
        if (typeNode is not null
            && model.GetDeclaredSymbol(typeNode) is INamedTypeSymbol factoryType
            && TryGetSingleDesignTimeFactoryContext(factoryType, out var factoryContext)
            && factoryContext is not null)
        {
            return [(factoryContext, "design-time-factory")];
        }

        return [];
    }

    private static bool TryGetTrustedDiRegistrationFromInvocation(
        InvocationExpressionSyntax outerCall,
        SemanticModel model,
        out string configurationKind,
        out INamedTypeSymbol? concreteContext,
        out bool isGenericTypeParameterContext,
        out IMethodSymbol? matchedMethod)
    {
        configurationKind = string.Empty;
        concreteContext = null;
        isGenericTypeParameterContext = false;
        matchedMethod = null;

        var info = model.GetSymbolInfo(outerCall);
        if (info.Symbol is IMethodSymbol resolved)
        {
            if (TryGetTrustedDiRegistration(resolved, out configurationKind, out concreteContext, out isGenericTypeParameterContext))
            {
                matchedMethod = resolved;
                return true;
            }
            return false;
        }

        // When a lambda body contains a compilation error (e.g., an unresolved UseSqlite or helper call),
        // Roslyn may leave info.Symbol null while keeping the trusted AddDbContext* overload(s) in CandidateSymbols.
        INamedTypeSymbol? matchedContext = null;
        string? matchedKind = null;
        IMethodSymbol? candidateMethod = null;
        var sawGenericParam = false;
        foreach (var candidate in info.CandidateSymbols.OfType<IMethodSymbol>())
        {
            if (!TryGetTrustedDiRegistration(candidate, out var kind, out var ctx, out var isGen))
                continue;
            if (isGen)
            {
                sawGenericParam = true;
                candidateMethod ??= candidate;
                continue;
            }
            if (ctx is null)
                continue;
            if (matchedContext is not null && !SymbolEqualityComparer.Default.Equals(matchedContext, ctx))
                return false;
            matchedContext = ctx;
            matchedKind ??= kind;
            if (candidateMethod is null || FindOptionsActionArgument(outerCall, candidate) is not null)
            {
                candidateMethod = candidate;
            }
        }

        if (matchedContext is not null && matchedKind is not null)
        {
            configurationKind = matchedKind;
            concreteContext = matchedContext;
            matchedMethod = candidateMethod;
            return true;
        }
        if (sawGenericParam)
        {
            isGenericTypeParameterContext = true;
            matchedMethod = candidateMethod;
            return true;
        }
        return false;
    }

    private static ExpressionSyntax? GetExtensionReceiverExpression(InvocationExpressionSyntax invocation, IMethodSymbol targetMethod)
    {
        if (targetMethod.ReducedFrom is not null && invocation.Expression is MemberAccessExpressionSyntax memberAccess)
        {
            return memberAccess.Expression;
        }
        if (invocation.Expression is MemberBindingExpressionSyntax
            && invocation.Parent is ConditionalAccessExpressionSyntax conditionalAccess)
        {
            return conditionalAccess.Expression;
        }
        return FindArgumentForParameter(invocation, targetMethod, 0)?.Expression;
    }

    private static ProviderExtensionSpec? MatchAllowlistedProviderExtension(IMethodSymbol originalMethod)
    {
        if (originalMethod.DeclaringSyntaxReferences.Length > 0
            || originalMethod.Locations.Any(l => l.IsInSource)
            || originalMethod.ContainingAssembly is not { } asm
            || asm.Locations.Any(l => l.IsInSource)
            || originalMethod.ContainingType is null)
        {
            return null;
        }

        var ns = FrameworkMigrationEvidenceExtractor.GetNamespace(originalMethod.ContainingType);
        foreach (var spec in AllowlistedProviderExtensions)
        {
            if (!originalMethod.Name.Equals(spec.MethodName, StringComparison.Ordinal))
                continue;
            if (!asm.Identity.Name.Equals(spec.AssemblyName, StringComparison.Ordinal))
                continue;
            if (!ns.Equals(spec.ContainingNamespace, StringComparison.Ordinal))
                continue;
            if (spec.RequireMicrosoftPublicKeyToken
                && !FrameworkMigrationEvidenceExtractor.PublicKeyToken(asm).Equals(EfPublicKeyToken, StringComparison.Ordinal))
            {
                continue;
            }
            return spec;
        }
        return null;
    }

    private static bool TryGetTrustedDiRegistration(
        IMethodSymbol method,
        out string configurationKind,
        out INamedTypeSymbol? concreteContext,
        out bool isGenericTypeParameterContext)
    {
        configurationKind = string.Empty;
        concreteContext = null;
        isGenericTypeParameterContext = false;

        var original = (method.ReducedFrom ?? method).OriginalDefinition;
        if (!IsTrustedEfCoreType(original.ContainingType, EfCoreAssembly, ServiceCollectionExtensionsMetadataName))
            return false;

        configurationKind = original.Name switch
        {
            "AddDbContext" => "di-add-dbcontext",
            "AddDbContextPool" => "di-add-dbcontext-pool",
            "AddDbContextFactory" => "di-add-dbcontext-factory",
            "AddPooledDbContextFactory" => "di-add-pooled-dbcontext-factory",
            "ConfigureDbContext" => "di-configure-dbcontext",
            _ => string.Empty
        };
        if (configurationKind.Length == 0 || method.TypeArguments.Length == 0)
            return false;

        // AddDbContext<TContextService, TContextImplementation> and
        // AddDbContextPool<TContextService, TContextImplementation> carry the DbContext
        // implementation in type argument 1; AddDbContextFactory<TContext, TFactory>,
        // AddPooledDbContextFactory<TContext>, and ConfigureDbContext<TContext> carry it in 0.
        var contextArgIndex = original.Name is "AddDbContext" or "AddDbContextPool"
            && method.TypeArguments.Length >= 2
                ? 1
                : 0;
        var targetTypeArg = method.TypeArguments[contextArgIndex];
        if (targetTypeArg is ITypeParameterSymbol)
        {
            isGenericTypeParameterContext = true;
            return true;
        }
        if (targetTypeArg is INamedTypeSymbol named && DerivesFromTrustedDbContext(named))
        {
            concreteContext = named;
            return true;
        }
        return false;
    }

    private static ArgumentSyntax? FindOptionsActionArgument(InvocationExpressionSyntax invocation, IMethodSymbol method)
    {
        var args = invocation.ArgumentList.Arguments;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            IParameterSymbol? param = null;
            if (arg.NameColon is not null)
            {
                var name = arg.NameColon.Name.Identifier.ValueText;
                param = method.Parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.Ordinal));
            }
            else if (i < method.Parameters.Length)
            {
                param = method.Parameters[i];
            }

            if (param?.Type is INamedTypeSymbol { Name: "Action" } actionType
                && actionType.TypeArguments.Any(t => IsTrustedDbContextOptionsBuilder(t, out _)))
            {
                return arg;
            }
        }
        return null;
    }

    private static IParameterSymbol? FindOptionsBuilderLambdaParameter(AnonymousFunctionExpressionSyntax lambda, SemanticModel model)
    {
        if (model.GetSymbolInfo(lambda).Symbol is not IMethodSymbol lambdaSymbol)
            return null;
        return lambdaSymbol.Parameters.FirstOrDefault(p => IsTrustedDbContextOptionsBuilder(p.Type, out _));
    }

    private static bool IsTrustedEfCoreOptionsBuilderMethod(IMethodSymbol originalMethod)
    {
        var asm = originalMethod.ContainingAssembly;
        if (asm is null || originalMethod.DeclaringSyntaxReferences.Length > 0 || originalMethod.Locations.Any(l => l.IsInSource))
            return false;
        return (asm.Identity.Name.Equals(EfCoreAssembly, StringComparison.Ordinal)
                || asm.Identity.Name.Equals(EfRelationalAssembly, StringComparison.Ordinal))
            && FrameworkMigrationEvidenceExtractor.PublicKeyToken(asm).Equals(EfPublicKeyToken, StringComparison.Ordinal)
            && asm.Locations.All(l => !l.IsInSource);
    }

    private static bool IsTrustedOnConfiguringOverride(IMethodSymbol method)
    {
        if (method.MethodKind != MethodKind.Ordinary || !method.IsOverride || method.Name != "OnConfiguring")
            return false;
        for (var current = method.OverriddenMethod; current is not null; current = current.OverriddenMethod)
        {
            if (IsTrustedEfCoreType(current.ContainingType, EfCoreAssembly, DbContextMetadataName))
                return true;
        }
        return false;
    }

    private static bool ImplementsDesignTimeFactoryFor(INamedTypeSymbol typeSymbol, INamedTypeSymbol contextSymbol) =>
        GetDesignTimeFactoryContexts(typeSymbol).Any(c => SymbolEqualityComparer.Default.Equals(c, contextSymbol));

    private static bool TryGetSingleDesignTimeFactoryContext(INamedTypeSymbol typeSymbol, out INamedTypeSymbol? contextSymbol)
    {
        var contexts = GetDesignTimeFactoryContexts(typeSymbol);
        if (contexts.Count == 1)
        {
            contextSymbol = contexts[0];
            return true;
        }
        contextSymbol = null;
        return false;
    }

    private static List<INamedTypeSymbol> GetDesignTimeFactoryContexts(INamedTypeSymbol typeSymbol)
    {
        var contexts = new List<INamedTypeSymbol>();
        foreach (var iface in typeSymbol.AllInterfaces)
        {
            if (!FrameworkMigrationEvidenceExtractor.MetadataName(iface).Equals(DesignTimeFactoryMetadataName, StringComparison.Ordinal))
                continue;
            var asm = iface.ContainingAssembly;
            if (asm is null
                || iface.DeclaringSyntaxReferences.Length > 0
                || iface.Locations.Any(l => l.IsInSource)
                || asm.Locations.Any(l => l.IsInSource)
                || !FrameworkMigrationEvidenceExtractor.PublicKeyToken(asm).Equals(EfPublicKeyToken, StringComparison.Ordinal)
                || (asm.Identity.Name != EfCoreAssembly && asm.Identity.Name != EfDesignAssembly))
            {
                continue;
            }
            if (iface.TypeArguments.Length == 1
                && iface.TypeArguments[0] is INamedTypeSymbol ctx
                && DerivesFromTrustedDbContext(ctx)
                && !contexts.Any(existing => SymbolEqualityComparer.Default.Equals(existing, ctx)))
            {
                contexts.Add(ctx);
            }
        }
        return contexts;
    }

    private static bool IsTrustedDbContextAttribute(INamedTypeSymbol? type) =>
        type is not null
        && (IsTrustedEfCoreType(type, EfCoreAssembly, DbContextAttributeMetadataName)
            || IsTrustedEfCoreType(type, EfRelationalAssembly, DbContextAttributeMetadataName));

    private static bool DerivesFromTrustedDbContext(INamedTypeSymbol? type)
    {
        if (type is null || type is IErrorTypeSymbol)
            return false;
        if (IsTrustedEfCoreType(type, EfCoreAssembly, DbContextMetadataName))
            return false;
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (IsTrustedEfCoreType(current, EfCoreAssembly, DbContextMetadataName))
                return true;
        }
        return false;
    }

    private static bool IsTrustedDbContextOptionsBuilder(ITypeSymbol? type, out INamedTypeSymbol? genericContextType)
    {
        genericContextType = null;
        for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            if (IsTrustedEfCoreType(current.OriginalDefinition, EfCoreAssembly, DbContextOptionsBuilderGenericMetadataName))
            {
                if (current.TypeArguments.Length == 1
                    && current.TypeArguments[0] is INamedTypeSymbol ctx
                    && DerivesFromTrustedDbContext(ctx))
                {
                    genericContextType = ctx;
                }
                return true;
            }
            if (IsTrustedEfCoreType(current, EfCoreAssembly, DbContextOptionsBuilderMetadataName))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsTrustedRelationalOptionsBuilder(ITypeSymbol? type)
    {
        for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            if (IsTrustedEfCoreType(current.OriginalDefinition, EfRelationalAssembly, RelationalOptionsBuilderMetadataName))
                return true;
        }
        return false;
    }

    private static bool IsTrustedEfCoreType(INamedTypeSymbol? type, string expectedAssembly, string expectedMetadataName)
    {
        var asm = type?.ContainingAssembly;
        return type is not null
            && type.DeclaringSyntaxReferences.Length == 0
            && type.Locations.All(l => !l.IsInSource)
            && asm is not null
            && asm.Locations.All(l => !l.IsInSource)
            && asm.Identity.Name.Equals(expectedAssembly, StringComparison.Ordinal)
            && FrameworkMigrationEvidenceExtractor.PublicKeyToken(asm).Equals(EfPublicKeyToken, StringComparison.Ordinal)
            && FrameworkMigrationEvidenceExtractor.MetadataName(type).Equals(expectedMetadataName, StringComparison.Ordinal);
    }

    private static bool IsInAdmittedSet(IReadOnlyDictionary<INamedTypeSymbol, TypeDeclarationSyntax> admitted, INamedTypeSymbol symbol)
    {
        foreach (var key in admitted.Keys)
        {
            if (SymbolEqualityComparer.Default.Equals(key, symbol))
                return true;
        }
        return false;
    }

    private static List<(int Start, int End)> ComputeConditionalDirectiveSpans(SyntaxNode root)
    {
        var ranges = new List<(int Start, int End)>();
        var stack = new Stack<int>();
        foreach (var trivia in root.DescendantTrivia(descendIntoTrivia: true))
        {
            if (!trivia.HasStructure)
                continue;
            switch (trivia.GetStructure())
            {
                case IfDirectiveTriviaSyntax:
                    stack.Push(trivia.SpanStart);
                    break;
                case EndIfDirectiveTriviaSyntax:
                    if (stack.Count > 0)
                    {
                        var start = stack.Pop();
                        ranges.Add((start, trivia.Span.End));
                    }
                    break;
            }
        }
        return ranges;
    }

    private static bool IsInsideSpan(int position, List<(int Start, int End)> ranges) =>
        ranges.Any(r => position >= r.Start && position <= r.End);

    private static SortedSet<string> FindProvidersInDisabledText(SyntaxNode scopeNode)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var trivia in scopeNode.DescendantTrivia(descendIntoTrivia: true))
        {
            if (!trivia.IsKind(SyntaxKind.DisabledTextTrivia))
                continue;
            var text = trivia.ToString();
            foreach (Match match in DisabledProviderCallRegex().Matches(text))
            {
                if (AllowlistedMethodFamilies.TryGetValue(match.Groups["method"].Value, out var family))
                {
                    found.Add(family);
                }
            }
        }
        return found;
    }

    private static string? TryExtractSyntaxContextName(InvocationExpressionSyntax invocation)
    {
        // Check enclosing AddDbContext<TContext>(...) / AddDbContextFactory<TContext>(...) / AddPooledDbContextFactory<TContext>(...)
        foreach (var outer in invocation.Ancestors().OfType<InvocationExpressionSyntax>())
        {
            var outerName = InvocationName(outer);
            if (outerName is "AddDbContext" or "AddDbContextPool" or "AddDbContextFactory" or "AddPooledDbContextFactory" or "ConfigureDbContext")
            {
                var generic = outer.Expression switch
                {
                    MemberAccessExpressionSyntax { Name: GenericNameSyntax g } => g,
                    GenericNameSyntax g => g,
                    _ => null
                };
                if (generic is not null && generic.TypeArgumentList.Arguments.Count > 0)
                {
                    var contextIndex = outerName is "AddDbContext" or "AddDbContextPool"
                        && generic.TypeArgumentList.Arguments.Count >= 2
                            ? 1
                            : 0;
                    return generic.TypeArgumentList.Arguments[contextIndex].ToString();
                }
            }
        }

        // Check enclosing OnConfiguring inside a class declaration.
        var method = invocation.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (method?.Identifier.ValueText == "OnConfiguring")
        {
            var cls = method.Ancestors().OfType<ClassDeclarationSyntax>().FirstOrDefault();
            if (cls is not null)
                return cls.Identifier.ValueText;
        }

        return null;
    }

    private static (string Status, string? AssemblyName) TryExtractSyntaxMigrationsAssembly(InvocationExpressionSyntax providerCall)
    {
        foreach (var call in providerCall.ArgumentList.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!string.Equals(InvocationName(call), "MigrationsAssembly", StringComparison.Ordinal))
                continue;
            var firstArg = call.ArgumentList.Arguments.FirstOrDefault()?.Expression;
            if (firstArg is LiteralExpressionSyntax literal
                && literal.IsKind(SyntaxKind.StringLiteralExpression)
                && literal.Token.Value is string value
                && !string.IsNullOrWhiteSpace(value))
            {
                return ("literal", value);
            }
            return ("dynamic-unavailable", null);
        }
        return ("none", null);
    }

    private static string SimpleAttributeName(AttributeSyntax attr)
    {
        var raw = attr.Name.ToString();
        var dot = raw.LastIndexOf('.');
        return dot >= 0 ? raw[(dot + 1)..] : raw;
    }

    private static string InvocationName(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax memberAccess => memberAccess.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax memberBinding => memberBinding.Name.Identifier.ValueText,
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        GenericNameSyntax generic => generic.Identifier.ValueText,
        _ => string.Empty
    };

    private static void CollectInheritedOnConfiguringBaseContexts(
        INamedTypeSymbol contextSymbol,
        out List<string> inheritedBaseSymbolIds,
        out bool hasExternalInheritedOnConfiguring)
    {
        inheritedBaseSymbolIds = [];
        hasExternalInheritedOnConfiguring = false;

        static bool OnConfiguringCallsBase(IMethodSymbol method)
        {
            if (method.DeclaringSyntaxReferences.Length == 0)
                return true;
            foreach (var syntaxRef in method.DeclaringSyntaxReferences)
            {
                var node = syntaxRef.GetSyntax();
                foreach (var inv in node.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (inv.Expression is MemberAccessExpressionSyntax
                        {
                            Expression: BaseExpressionSyntax,
                            Name.Identifier.ValueText: "OnConfiguring"
                        })
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // If the derived context itself overrides OnConfiguring without calling base.OnConfiguring,
        // inherited base OnConfiguring implementations do not execute.
        var selfOverride = contextSymbol.GetMembers("OnConfiguring")
            .OfType<IMethodSymbol>()
            .FirstOrDefault(IsTrustedOnConfiguringOverride);
        if (selfOverride is not null && !OnConfiguringCallsBase(selfOverride))
            return;

        for (var baseCtx = contextSymbol.BaseType; baseCtx is not null && DerivesFromTrustedDbContext(baseCtx); baseCtx = baseCtx.BaseType)
        {
            var baseOverride = baseCtx.GetMembers("OnConfiguring")
                .OfType<IMethodSymbol>()
                .FirstOrDefault(IsTrustedOnConfiguringOverride);
            if (baseOverride is null)
                continue;

            if (baseOverride.DeclaringSyntaxReferences.Length == 0)
            {
                hasExternalInheritedOnConfiguring = true;
            }
            else
            {
                if (CreateContextSymbolId(baseCtx) is { } baseId
                    && !inheritedBaseSymbolIds.Contains(baseId, StringComparer.Ordinal))
                {
                    inheritedBaseSymbolIds.Add(baseId);
                }
                if (IsConstructedGenericNamedType(baseCtx)
                    && CreateContextSymbolId(baseCtx.OriginalDefinition) is { } openBaseId
                    && !inheritedBaseSymbolIds.Contains(openBaseId, StringComparer.Ordinal))
                {
                    inheritedBaseSymbolIds.Add(openBaseId);
                }
            }

            if (!OnConfiguringCallsBase(baseOverride))
                break;
        }
    }

    private static SemanticFactCandidate CreateSemanticGap(
        string? projectPath,
        string filePath,
        SyntaxNode node,
        string ruleId,
        string gapKind,
        string? migrationSymbolId = null,
        string? contextSymbolId = null,
        (string Key, string Value)? extra = null,
        string? configurationKind = null)
    {
        var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["coverageLabel"] = ruleId == RuleIds.DatabaseEfCoreProviderConfig
                ? "reduced-static-efcore-provider"
                : "reduced-static-migration",
            ["frameworkFamily"] = "ef-core",
            ["gapKind"] = gapKind,
            ["limitations"] = GapLimitations,
            ["providerScope"] = "unknown",
            ["runtimeUseProven"] = "false"
        };
        if (!string.IsNullOrWhiteSpace(migrationSymbolId))
            props["migrationTypeSymbolId"] = migrationSymbolId;
        if (!string.IsNullOrWhiteSpace(contextSymbolId))
            props["contextTypeSymbolId"] = contextSymbolId;
        if (!string.IsNullOrWhiteSpace(configurationKind))
            props["configurationKind"] = configurationKind;
        if (extra is { } pair && !string.IsNullOrWhiteSpace(pair.Value))
            props[pair.Key] = pair.Value;

        return new SemanticFactCandidate(
            FactTypes.AnalysisGap,
            ruleId,
            EvidenceTiers.Tier4Unknown,
            Evidence(filePath, node, syntaxFallback: false),
            projectPath,
            ContractElement: gapKind,
            Properties: props);
    }

    private static EvidenceSpan Evidence(string filePath, SyntaxNode node, bool syntaxFallback)
    {
        var span = node.GetLocation().GetLineSpan();
        return new EvidenceSpan(
            FileInventory.NormalizeRelativePath(filePath),
            span.StartLinePosition.Line + 1,
            Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1),
            null,
            syntaxFallback ? "FrameworkMigrationSyntaxFallbackExtractor" : "FrameworkMigrationEvidenceExtractor",
            syntaxFallback ? ScannerVersions.FrameworkMigrationSyntaxFallbackExtractor : ScannerVersions.FrameworkMigrationEvidenceExtractor);
    }

    private static string? CreateContextSymbolId(INamedTypeSymbol? contextSymbol)
    {
        if (contextSymbol is null)
            return null;
        var baseId = CSharpSymbolIdentityProvider.TryCreate(contextSymbol)?.SymbolId;
        if (string.IsNullOrWhiteSpace(baseId))
            return null;
        if (!IsConstructedGenericNamedType(contextSymbol))
            return baseId;

        var constructedKey = BuildConstructedTypeIdentityKey(contextSymbol);
        return $"{baseId}#{FactFactory.Hash(constructedKey, 16)}";
    }

    private static bool IsConstructedGenericNamedType(INamedTypeSymbol? type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsGenericType && !SymbolEqualityComparer.Default.Equals(current, current.OriginalDefinition))
                return true;
        }
        return false;
    }

    private static string BuildConstructedTypeIdentityKey(ITypeSymbol type)
    {
        switch (type)
        {
            case INamedTypeSymbol named:
                var sb = new System.Text.StringBuilder();
                if (named.ContainingType is not null)
                {
                    sb.Append(BuildConstructedTypeIdentityKey(named.ContainingType));
                    sb.Append('+');
                }
                else
                {
                    sb.Append(FrameworkMigrationEvidenceExtractor.AssemblyIdentity(named.ContainingAssembly));
                    sb.Append('|');
                    sb.Append(FrameworkMigrationEvidenceExtractor.GetNamespace(named));
                    sb.Append('.');
                }
                sb.Append(named.MetadataName);
                if (named.TypeArguments.Length > 0)
                {
                    sb.Append('<');
                    for (var i = 0; i < named.TypeArguments.Length; i++)
                    {
                        if (i > 0) sb.Append(',');
                        sb.Append(BuildConstructedTypeIdentityKey(named.TypeArguments[i]));
                    }
                    sb.Append('>');
                }
                return sb.ToString();
            case IArrayTypeSymbol arr:
                return $"{BuildConstructedTypeIdentityKey(arr.ElementType)}[{new string(',', Math.Max(0, arr.Rank - 1))}]";
            default:
                return type.ToDisplayString(FrameworkMigrationEvidenceExtractor.DisplayFormat);
        }
    }

    private static void InspectDisabledContextRegistrations(
        string? projectPath,
        string filePath,
        SyntaxNode root,
        SemanticModel model,
        List<SemanticFactCandidate> gaps)
    {
        var disabledTrivia = root.DescendantTrivia(descendIntoTrivia: true)
            .Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia))
            .ToArray();
        if (disabledTrivia.Length == 0)
            return;

        List<INamedTypeSymbol>? compilationDbContexts = null;
        HashSet<string>? fileUsingNamespaces = null;
        var reportedDisabled = new HashSet<(string ContextId, int SpanStart)>();

        foreach (var trivia in disabledTrivia)
        {
            var text = trivia.ToString();
            if (string.IsNullOrWhiteSpace(text))
                continue;

            var disabledProviders = new SortedSet<string>(StringComparer.Ordinal);
            foreach (Match m in DisabledProviderCallRegex().Matches(text))
            {
                if (AllowlistedMethodFamilies.TryGetValue(m.Groups["method"].Value, out var family))
                    disabledProviders.Add(family);
            }

            // 1. Disabled generic registrations / builders / factories mentioning a DbContext type argument.
            var extractedContextNames = ExtractDisabledRegistrationContextNames(text);
            if (extractedContextNames.Count > 0)
            {
                compilationDbContexts ??= CollectAllDbContextTypes(model.Compilation);
                fileUsingNamespaces ??= CollectFileNamespaces(root);

                foreach (var rawContextName in extractedContextNames)
                {
                    foreach (var matchedCtx in ResolveDbContextBySyntaxName(rawContextName, compilationDbContexts, fileUsingNamespaces))
                    {
                        var ctxId = CreateContextSymbolId(matchedCtx);
                        if (string.IsNullOrWhiteSpace(ctxId) || !reportedDisabled.Add((ctxId, trivia.SpanStart)))
                            continue;

                        var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["contextTypeSymbolId"] = ctxId,
                            ["coverageLabel"] = "reduced-static-efcore-provider",
                            ["frameworkFamily"] = "ef-core",
                            ["gapKind"] = "ConditionalCompilationProviderUnavailable",
                            ["limitations"] = GapLimitations,
                            ["providerScope"] = "unknown",
                            ["reason"] = "disabled-context-registration",
                            ["runtimeUseProven"] = "false"
                        };
                        if (disabledProviders.Count > 0)
                        {
                            props["disabledBranchProviders"] = string.Join(',', disabledProviders);
                        }

                        gaps.Add(new SemanticFactCandidate(
                            FactTypes.AnalysisGap,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            EvidenceTiers.Tier4Unknown,
                            Evidence(filePath, trivia),
                            projectPath,
                            ContractElement: "ConditionalCompilationProviderUnavailable",
                            Properties: props));
                    }
                }
            }

            // 2. Disabled OnConfiguring override inside an active DbContext class declaration.
            if (DisabledOnConfiguringRegex().IsMatch(text))
            {
                var enclosingType = trivia.Token.Parent?.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().FirstOrDefault();
                if (enclosingType is not null
                    && model.GetDeclaredSymbol(enclosingType) is INamedTypeSymbol enclosingSym
                    && DerivesFromTrustedDbContext(enclosingSym))
                {
                    var ctxId = CreateContextSymbolId(enclosingSym);
                    if (!string.IsNullOrWhiteSpace(ctxId) && reportedDisabled.Add((ctxId, trivia.SpanStart)))
                    {
                        var props = new SortedDictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["configurationKind"] = "on-configuring",
                            ["contextTypeSymbolId"] = ctxId,
                            ["coverageLabel"] = "reduced-static-efcore-provider",
                            ["frameworkFamily"] = "ef-core",
                            ["gapKind"] = "ConditionalCompilationProviderUnavailable",
                            ["limitations"] = GapLimitations,
                            ["providerScope"] = "unknown",
                            ["reason"] = "disabled-on-configuring",
                            ["runtimeUseProven"] = "false"
                        };
                        if (disabledProviders.Count > 0)
                        {
                            props["disabledBranchProviders"] = string.Join(',', disabledProviders);
                        }

                        gaps.Add(new SemanticFactCandidate(
                            FactTypes.AnalysisGap,
                            RuleIds.DatabaseEfCoreProviderConfig,
                            EvidenceTiers.Tier4Unknown,
                            Evidence(filePath, trivia),
                            projectPath,
                            ContractElement: "ConditionalCompilationProviderUnavailable",
                            Properties: props));
                    }
                }
            }
        }
    }

    private static List<string> ExtractDisabledRegistrationContextNames(string disabledText)
    {
        var names = new List<string>();
        foreach (Match match in DisabledGenericContextRegistrationRegex().Matches(disabledText))
        {
            var kind = match.Groups["kind"].Value;
            var argsStart = match.Index + match.Length;
            var depth = 1;
            var pos = argsStart;
            while (pos < disabledText.Length && depth > 0)
            {
                if (disabledText[pos] == '<') depth++;
                else if (disabledText[pos] == '>') depth--;
                pos++;
            }
            if (depth != 0)
                continue;

            var innerArgs = disabledText[argsStart..(pos - 1)];
            var splitArgs = SplitTopLevelTypeArguments(innerArgs);
            if (splitArgs.Count == 0)
                continue;

            var selected = kind is "AddDbContext" or "AddDbContextPool" && splitArgs.Count >= 2
                ? splitArgs[1]
                : splitArgs[0];
            var trimmed = selected.Trim();
            if (!string.IsNullOrWhiteSpace(trimmed) && !names.Contains(trimmed, StringComparer.Ordinal))
            {
                names.Add(trimmed);
            }
        }
        return names;
    }

    private static List<string> SplitTopLevelTypeArguments(string text)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '<') depth++;
            else if (ch == '>') depth--;
            else if (ch == ',' && depth == 0)
            {
                result.Add(text[start..i].Trim());
                start = i + 1;
            }
        }
        if (start <= text.Length)
        {
            var tail = text[start..].Trim();
            if (tail.Length > 0)
                result.Add(tail);
        }
        return result;
    }

    private static List<INamedTypeSymbol> CollectAllDbContextTypes(Compilation compilation)
    {
        var results = new List<INamedTypeSymbol>();
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        static void VisitNamespace(INamespaceSymbol ns, List<INamedTypeSymbol> output, HashSet<INamedTypeSymbol> seen)
        {
            foreach (var type in ns.GetTypeMembers())
                VisitType(type, output, seen);
            foreach (var childNs in ns.GetNamespaceMembers())
                VisitNamespace(childNs, output, seen);
        }

        static void VisitType(INamedTypeSymbol type, List<INamedTypeSymbol> output, HashSet<INamedTypeSymbol> seen)
        {
            if (seen.Add(type) && DerivesFromTrustedDbContext(type))
                output.Add(type);
            foreach (var nested in type.GetTypeMembers())
                VisitType(nested, output, seen);
        }

        VisitNamespace(compilation.Assembly.GlobalNamespace, results, visited);
        foreach (var reference in compilation.References)
        {
            if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol refAsm)
                continue;
            var asmName = refAsm.Identity.Name;
            if (asmName.StartsWith("System.", StringComparison.Ordinal)
                || asmName is "System" or "mscorlib" or "netstandard"
                || asmName.StartsWith("Microsoft.", StringComparison.Ordinal))
            {
                continue;
            }
            VisitNamespace(refAsm.GlobalNamespace, results, visited);
        }
        return results;
    }

    private static HashSet<string> CollectFileNamespaces(SyntaxNode root)
    {
        var namespaces = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            if (u.Name is not null)
                namespaces.Add(u.Name.ToString());
        }
        foreach (var ns in root.DescendantNodes().OfType<BaseNamespaceDeclarationSyntax>())
        {
            namespaces.Add(ns.Name.ToString());
        }
        return namespaces;
    }

    private static IReadOnlyList<INamedTypeSymbol> ResolveDbContextBySyntaxName(
        string rawTypeName,
        List<INamedTypeSymbol> compilationDbContexts,
        HashSet<string> fileNamespaces)
    {
        var normalized = rawTypeName.Replace("global::", string.Empty, StringComparison.Ordinal).Trim();
        var genericIdx = normalized.IndexOf('<');
        var baseName = genericIdx >= 0 ? normalized[..genericIdx].Trim() : normalized;
        var simpleName = baseName.Contains('.', StringComparison.Ordinal)
            ? baseName[(baseName.LastIndexOf('.') + 1)..]
            : baseName;

        var candidates = new List<INamedTypeSymbol>();
        foreach (var ctx in compilationDbContexts)
        {
            if (baseName.Contains('.', StringComparison.Ordinal))
            {
                var full = $"{FrameworkMigrationEvidenceExtractor.GetNamespace(ctx)}.{ctx.Name}".TrimStart('.');
                if (string.Equals(full, baseName, StringComparison.Ordinal))
                    candidates.Add(ctx);
            }
            else if (string.Equals(ctx.Name, simpleName, StringComparison.Ordinal))
            {
                candidates.Add(ctx);
            }
        }

        if (candidates.Count <= 1 || baseName.Contains('.', StringComparison.Ordinal))
            return candidates;

        var inScope = candidates
            .Where(c => fileNamespaces.Contains(FrameworkMigrationEvidenceExtractor.GetNamespace(c)))
            .ToList();
        return inScope.Count > 0 ? inScope : candidates;
    }

    private static EvidenceSpan Evidence(string filePath, SyntaxTrivia trivia)
    {
        var span = trivia.GetLocation().GetLineSpan();
        return new EvidenceSpan(
            FileInventory.NormalizeRelativePath(filePath),
            span.StartLinePosition.Line + 1,
            Math.Max(span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1),
            null,
            "FrameworkMigrationEvidenceExtractor",
            ScannerVersions.FrameworkMigrationEvidenceExtractor);
    }

    private static bool HasDisabledMigrationsAssembly(SyntaxNode scopeNode) =>
        scopeNode.DescendantTrivia(descendIntoTrivia: true)
            .Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia))
            .Any(t => DisabledMigrationsAssemblyRegex().IsMatch(t.ToString()));

    private static bool HasDisabledDbContextAttribute(SyntaxNode scopeNode) =>
        scopeNode.DescendantTrivia(descendIntoTrivia: true)
            .Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia))
            .Any(t => DisabledDbContextAttributeRegex().IsMatch(t.ToString()));

    [GeneratedRegex(@"\b(?<method>UseNpgsql|UseSqlServer|UseSqlite|UseMySql|UseMySQL|UseOracle)\s*(?:<[^>]+>)?\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex DisabledProviderCallRegex();

    [GeneratedRegex(@"\b(?<kind>AddDbContext|AddDbContextPool|AddDbContextFactory|AddPooledDbContextFactory|ConfigureDbContext|DbContextOptionsBuilder|IDesignTimeDbContextFactory)\s*<", RegexOptions.CultureInvariant)]
    private static partial Regex DisabledGenericContextRegistrationRegex();

    [GeneratedRegex(@"\boverride\s+void\s+OnConfiguring\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex DisabledOnConfiguringRegex();

    [GeneratedRegex(@"\bMigrationsAssembly\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex DisabledMigrationsAssemblyRegex();

    [GeneratedRegex(@"\bDbContext(?:Attribute)?\s*\(\s*typeof\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex DisabledDbContextAttributeRegex();
}
