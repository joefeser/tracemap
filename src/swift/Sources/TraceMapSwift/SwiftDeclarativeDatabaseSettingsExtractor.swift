import Foundation
import SwiftParser
import SwiftSyntax

struct SwiftDeclarativeDatabaseExtraction {
    let facts: [CodeFact]
    let gaps: [CoverageGap]
    let secretBearingConfigPaths: Set<String>
}

enum SwiftDeclarativeDatabaseSettingsExtractor {
    static let adapterName = "swift"
    static let extractorId = "swift-declarative-db-settings"
    static let extractorVersion = "0.1.0"

    private static let ownershipSchemaVersion = "sql-ownership/v1"
    private static let ownershipManifestName = "tracemap-sql-ownership.json"
    private static let ownershipSidecarSuffix = ".sql.tracemap-sql-ownership.json"

    private static let settingLimitation =
        "Secret-safe static declarative database setting only; exact allowlisted non-secret Vapor/Fluent dialect factory tokens are retained without inspecting configuration arguments, connection strings, URLs, credentials, hosts, or environment values. Does not build, execute Swift code, or prove runtime provider selection."
    private static let sqlResourceLimitation =
        "Neutral standalone SQL resource attribution only; requires explicit sql-ownership/v1 linkage to a Swift package or target, isolates test targets, keeps unmapped Vapor SQL resources neutral at Tier4Unknown, does not add dedicated SQLite/MySQL/Oracle/T-SQL DDL parsing, and never proves runtime selection or execution."
    private static let gapLimitation =
        "Declarative database setting or standalone SQL ownership evidence is missing, dynamic, conditional, unsupported, ambiguous, conflicting, or unparseable; unresolved settings stay unknown without inspecting or hashing secret values."

    // Closed exact allowlist for Vapor Fluent `databases.use(...)` dialect factory names.
    private static let fluentDialectAllowlist: [String: String] = [
        "postgres": "postgresql",
        "mysql": "mysql",
        "sqlite": "sqlite",
        "mongo": "mongodb"
    ]

    // Closed safe alias allowlist for Vapor Fluent `databases.use(..., as: .<alias>)`.
    private static let safeFluentAliasAllowlist: Set<String> = [
        "psql",
        "postgres",
        "mysql",
        "sqlite",
        "mongo",
        "default"
    ]

    // Closed target-scoped SwiftPM driver product allowlist (multi-engine ORMs like Fluent/FluentKit/SQLKit/Vapor excluded).
    private static let swiftDriverProducts: [String: String] = [
        "FluentPostgresDriver": "postgresql",
        "PostgresNIO": "postgresql",
        "FluentMySQLDriver": "mysql",
        "MySQLNIO": "mysql",
        "FluentSQLiteDriver": "sqlite",
        "SQLiteNIO": "sqlite",
        "FluentMongoDriver": "mongodb"
    ]

    // Closed declaration-only engine vocabulary aligned with sql-ownership/v1 (#1029).
    private static let ownershipIntentEngineFamilies: Set<String> = [
        "postgresql",
        "sqlserver",
        "sqlite",
        "mysql",
        "oracle",
        "unknown"
    ]

    private static let dbConfigTypeNames: Set<String> = [
        "SQLPostgresConfiguration",
        "PostgresConfiguration",
        "MySQLConfiguration",
        "SQLiteConfiguration",
        "MongoConfiguration",
        "DatabaseConfigurationFactory"
    ]

    private static let manifestRootKeys: Set<String> = ["schemaVersion", "mappings"]
    private static let manifestMappingKeys: Set<String> = [
        "ownerProject",
        "migrationSetId",
        "sqlPaths",
        "sqlDirectories",
        "recursive",
        "engineFamily"
    ]
    private static let sidecarRootKeys: Set<String> = [
        "schemaVersion",
        "ownerProject",
        "migrationSetId",
        "engineFamily"
    ]

    // MARK: - Secret-Bearing File Detection & Secret-Safe Projections

    static func isOwnershipFile(_ relativePath: String) -> Bool {
        let base = URL(fileURLWithPath: relativePath).lastPathComponent
        return base == ownershipManifestName || relativePath.hasSuffix(ownershipSidecarSuffix)
    }

    static func isSecretBearingSwiftDatabaseConfigFile(text: String) -> Bool {
        // Trivia-insensitive lexical pre-filter before running SwiftParser: never require
        // contiguous `databases.use` because valid Swift may split across whitespace/comments.
        let hasDatabasesUseTokens = text.contains("databases") && text.contains("use")
        let hasConfigType = dbConfigTypeNames.contains(where: { text.contains($0) })
        guard hasDatabasesUseTokens || hasConfigType else {
            return false
        }
        let tree = Parser.parse(source: text)
        let detector = DatabaseConfigDetectorVisitor(viewMode: .sourceAccurate)
        detector.walk(tree)
        return detector.detected
    }

    /// Redacts database-configuration call arguments and non-SQL string literals in a secret-bearing
    /// Swift database configuration file while preserving exact newline counts so downstream
    /// syntax/HTTP/UI/storage extractors retain identical line numbers and never see or hash secrets.
    static func redactSecretBearingSwiftDatabaseConfig(text: String) -> String {
        let tree = Parser.parse(source: text)
        let collector = SecretRedactionRangeCollector(viewMode: .sourceAccurate)
        collector.walk(tree)
        let redacted = applyLinePreservingRedactions(to: text, ranges: collector.ranges)
        return stripSwiftCommentsPreservingLines(redacted)
    }

    private static func stripSwiftCommentsPreservingLines(_ text: String) -> String {
        let scalars = Array(text.unicodeScalars)
        var out: [UnicodeScalar] = []
        out.reserveCapacity(scalars.count)
        var i = 0
        var inString = false
        var escaped = false
        var blockDepth = 0
        var inLineComment = false

        while i < scalars.count {
            let s = scalars[i]
            let next: UnicodeScalar? = (i + 1 < scalars.count) ? scalars[i + 1] : nil
            if inLineComment {
                if s == "\n" {
                    inLineComment = false
                    out.append(s)
                }
                i += 1
                continue
            }
            if blockDepth > 0 {
                if s == "/" && next == "*" {
                    blockDepth += 1
                    i += 2
                    continue
                }
                if s == "*" && next == "/" {
                    blockDepth -= 1
                    i += 2
                    continue
                }
                if s == "\n" {
                    out.append(s)
                }
                i += 1
                continue
            }
            if inString {
                out.append(s)
                if escaped {
                    escaped = false
                } else if s == "\\" {
                    escaped = true
                } else if s == "\"" {
                    inString = false
                }
                i += 1
                continue
            }
            if s == "/" && next == "/" {
                inLineComment = true
                i += 2
                continue
            }
            if s == "/" && next == "*" {
                blockDepth = 1
                i += 2
                continue
            }
            if s == "\"" {
                inString = true
            }
            out.append(s)
            i += 1
        }
        return String(String.UnicodeScalarView(out))
    }

    /// Computes a strictly secret-safe canonical projection of a secret-bearing Swift database
    /// configuration file for `sourceSnapshotDigest`. Credential literals, configuration arguments,
    /// unrecognized factory tokens, custom aliases, and arbitrary file byte lengths are excluded so
    /// secret rotations never perturb persisted digests, scan IDs, or fact IDs, while non-secret
    /// dialect/structural changes still update the digest.
    static func secretSafeSnapshotProjection(relativePath: String, text: String) -> String {
        let tree = Parser.parse(source: text)
        let converter = SourceLocationConverter(fileName: relativePath, tree: tree)
        let visitor = FluentUseVisitor(filePath: relativePath, converter: converter)
        visitor.walk(tree)

        let redacted = redactSecretBearingSwiftDatabaseConfig(text: text)
        // `redacted` has already stripped all comments, database configuration arguments, and
        // non-SQL string/numeric literals while deliberately preserving recognized inline SQL
        // call literals for SwiftStorageExtractor. Do NOT strip string literals again so mutations
        // to preserved inline SQL evidence still update `sourceSnapshotDigest` and `scanId`.
        let structural = redacted
            .replacingOccurrences(of: #"\s+"#, with: " ", options: .regularExpression)
            .trimmed()

        let entries = visitor.observations.map { obs -> String in
            [
                String(obs.startLine),
                String(obs.endLine),
                obs.configKey,
                obs.outcome,
                obs.providerToken ?? "",
                obs.providerFamily ?? "",
                obs.isConditionalOrBranched ? "cond" : "uncond"
            ].joined(separator: "|")
        }.joined(separator: "\n")

        return [
            "swift-declarative-db-snapshot/v1",
            relativePath,
            tree.hasError ? "parse-error" : "parse-ok",
            sha256Hex(structural),
            entries
        ].joined(separator: "\u{1e}")
    }

    // MARK: - Main Extraction Entry Point

    static func extract(
        manifest: ScanManifest,
        scanRoot: URL,
        inventory: [InventoryItem]
    ) -> SwiftDeclarativeDatabaseExtraction {
        var secretBearingConfigPaths: Set<String> = []
        var swiftTexts: [String: String] = [:]

        for item in inventory where item.selected && item.kind == "swift-source" {
            let url = scanRoot.appendingPathComponent(item.relativePath)
            guard let text = try? String(contentsOf: url, encoding: .utf8) else { continue }
            if isSecretBearingSwiftDatabaseConfigFile(text: text) {
                secretBearingConfigPaths.insert(item.relativePath)
                swiftTexts[item.relativePath] = text
            }
        }

        let sqlItems = inventory.filter { $0.kind == "sql-resource" }
        let ownershipItems = inventory.filter { isOwnershipFile($0.relativePath) }
        let manifestItems = inventory.filter { $0.kind == "swiftpm-manifest" }

        // Parse Package.swift targets only if there are DB configs, SQL resources, or ownership files.
        // Also parse Package.swift if any selected Package.swift declares target-scoped DB driver products
        // alongside Swift DB config or SQL resources. If a repository has NO DB configs, NO SQL resources,
        // and NO ownership manifests, emit zero declarative DB facts (preserving legacy compatibility!).
        guard !secretBearingConfigPaths.isEmpty || !sqlItems.isEmpty || !ownershipItems.isEmpty else {
            return SwiftDeclarativeDatabaseExtraction(facts: [], gaps: [], secretBearingConfigPaths: [])
        }

        var facts: [CodeFact] = []
        var gaps: [CoverageGap] = []

        // 1. Parse all inventoried Package.swift manifests for target declarations & target-scoped drivers.
        var packagesByPath: [String: ParsedSwiftPackage] = [:]
        var targetsBySourceDir: [String: SwiftTargetInfo] = [:]
        var ambiguousTargetSourceDirs: Set<String> = []
        var testTargetsBySourceDir: [String: SwiftTargetInfo] = [:]
        var uninventoriedManifestCache: [String: Bool] = [:]

        for item in manifestItems.sorted(by: { $0.relativePath < $1.relativePath }) {
            let parsed = parseSwiftPackageManifest(
                manifest: manifest,
                scanRoot: scanRoot,
                item: item,
                facts: &facts,
                gaps: &gaps
            )
            packagesByPath[item.relativePath] = parsed
            for target in parsed.targets {
                if target.isTestTarget {
                    testTargetsBySourceDir[target.sourceDir] = target
                } else {
                    if targetsBySourceDir[target.sourceDir] != nil {
                        ambiguousTargetSourceDirs.insert(target.sourceDir)
                    } else {
                        targetsBySourceDir[target.sourceDir] = target
                    }
                }
            }
        }
        for ambiguousDir in ambiguousTargetSourceDirs {
            targetsBySourceDir.removeValue(forKey: ambiguousDir)
        }

        // 2. Extract Vapor/Fluent declarative settings from secret-bearing Swift source files.
        var scopeStates: [String: TargetSettingState] = [:]
        func ensureScopeState(_ scope: SwiftModuleScope) -> TargetSettingState {
            let key = scope.stateKey
            if let existing = scopeStates[key] {
                return existing
            }
            let created = TargetSettingState(scope: scope)
            scopeStates[key] = created
            return created
        }

        // Pre-populate states for all non-test targets so target-scoped dependency conflicts are reconciled even without Swift DB config calls.
        for target in targetsBySourceDir.values.sorted(by: { $0.sourceDir < $1.sourceDir }) {
            let scope = SwiftModuleScope(
                module: target.sourceDir,
                modulePath: target.packagePath,
                packageName: target.packageName,
                targetName: target.name,
                scope: "target"
            )
            _ = ensureScopeState(scope)
        }

        for item in inventory where item.selected && secretBearingConfigPaths.contains(item.relativePath) {
            guard let text = swiftTexts[item.relativePath] else { continue }
            let resolvedScope = resolveSwiftSourceScope(
                scanRoot: scanRoot,
                relativePath: item.relativePath,
                packagesByPath: packagesByPath,
                targetsBySourceDir: targetsBySourceDir,
                testTargetsBySourceDir: testTargetsBySourceDir,
                uninventoriedManifestCache: &uninventoriedManifestCache
            )
            // Strictly isolate test targets: test DB fixtures (e.g. .sqlite(.memory) in Tests/)
            // must never establish or conflict with production target provider attribution.
            if resolvedScope.isTestTarget {
                continue
            }
            let state = ensureScopeState(resolvedScope.moduleScope)
            extractFluentSettingsFromSwiftFile(
                manifest: manifest,
                item: item,
                text: text,
                scope: resolvedScope.moduleScope,
                state: state,
                facts: &facts,
                gaps: &gaps
            )
        }

        // 3. Reconcile per-target summaries (combining declarative settings + target-scoped driver products).
        var summariesByKey: [String: SwiftModuleSummary] = [:]
        for key in scopeStates.keys.sorted() {
            guard let state = scopeStates[key] else { continue }
            let targetInfo = state.scope.scope == "target" ? targetsBySourceDir[state.scope.module] : nil
            let summary = reconcileTargetState(
                manifest: manifest,
                state: state,
                targetInfo: targetInfo,
                facts: &facts,
                gaps: &gaps
            )
            summariesByKey[key] = summary
        }

        // Also build package-level summaries for every inventoried Package.swift.
        for pkgPath in packagesByPath.keys.sorted() {
            guard let pkg = packagesByPath[pkgPath] else { continue }
            let nonTestTargets = pkg.targets.filter { !$0.isTestTarget }
            let pkgScope = SwiftModuleScope(
                module: pkg.packageDir,
                modulePath: pkg.manifestPath,
                packageName: pkg.packageName,
                targetName: nonTestTargets.count == 1 ? nonTestTargets[0].name : nil,
                scope: "package"
            )
            let pkgSummary = buildPackageLevelSummary(
                pkg: pkg,
                pkgScope: pkgScope,
                nonTestTargets: nonTestTargets,
                summariesByKey: summariesByKey
            )
            summariesByKey[pkgScope.stateKey] = pkgSummary
        }

        // 4. Parse explicit sql-ownership/v1 manifests & per-file sidecars.
        let sqlPathsSet = Set(sqlItems.map(\.relativePath))
        var claimsBySqlPath: [String: [SwiftOwnershipClaim]] = [:]
        var invalidExplicitSqlPaths: Set<String> = []

        for item in ownershipItems.sorted(by: { $0.relativePath < $1.relativePath }) {
            parseOwnershipFile(
                manifest: manifest,
                scanRoot: scanRoot,
                item: item,
                packagesByPath: packagesByPath,
                targetsBySourceDir: targetsBySourceDir,
                testTargetsBySourceDir: testTargetsBySourceDir,
                sqlItems: sqlItems,
                sqlPathsSet: sqlPathsSet,
                uninventoriedManifestCache: &uninventoriedManifestCache,
                claimsBySqlPath: &claimsBySqlPath,
                invalidExplicitSqlPaths: &invalidExplicitSqlPaths,
                facts: &facts,
                gaps: &gaps
            )
        }

        // 5. Emit neutral SqlResourceDeclared facts for every inventoried `.sql` file.
        for sqlItem in sqlItems.sorted(by: { $0.relativePath < $1.relativePath }) {
            emitSqlResourceFact(
                manifest: manifest,
                sqlItem: sqlItem,
                claims: claimsBySqlPath[sqlItem.relativePath] ?? [],
                hasInvalidExplicitIntent: invalidExplicitSqlPaths.contains(sqlItem.relativePath),
                summariesByKey: summariesByKey,
                facts: &facts,
                gaps: &gaps
            )
        }

        return SwiftDeclarativeDatabaseExtraction(
            facts: facts,
            gaps: gaps,
            secretBearingConfigPaths: secretBearingConfigPaths
        )
    }

    // MARK: - Package.swift Target-Scoped Parsing

    private struct SwiftTargetInfo {
        let name: String
        let packagePath: String
        let packageDir: String
        let packageName: String?
        let sourceDir: String
        let isTestTarget: Bool
        let driverProductsByFamily: [String: [String]]
        let hasDynamicDependencies: Bool
        let declarationLine: Int
    }

    private struct ParsedSwiftPackage {
        let manifestPath: String
        let packageDir: String
        let packageName: String?
        let targets: [SwiftTargetInfo]
        let hasDynamicTargets: Bool
        let hasParseError: Bool
    }

    private static func parseSwiftPackageManifest(
        manifest: ScanManifest,
        scanRoot: URL,
        item: InventoryItem,
        facts: inout [CodeFact],
        gaps: inout [CoverageGap]
    ) -> ParsedSwiftPackage {
        let pkgDir = posixDirname(item.relativePath)
        guard item.selected else {
            return ParsedSwiftPackage(
                manifestPath: item.relativePath,
                packageDir: pkgDir,
                packageName: nil,
                targets: [],
                hasDynamicTargets: true,
                hasParseError: true
            )
        }
        let url = scanRoot.appendingPathComponent(item.relativePath)
        guard let text = try? String(contentsOf: url, encoding: .utf8) else {
            return ParsedSwiftPackage(
                manifestPath: item.relativePath,
                packageDir: pkgDir,
                packageName: nil,
                targets: [],
                hasDynamicTargets: true,
                hasParseError: true
            )
        }

        let tree = Parser.parse(source: text)
        let converter = SourceLocationConverter(fileName: item.relativePath, tree: tree)
        let visitor = PackageManifestVisitor(
            manifestPath: item.relativePath,
            packageDir: pkgDir,
            converter: converter
        )
        visitor.walk(tree)

        return ParsedSwiftPackage(
            manifestPath: item.relativePath,
            packageDir: pkgDir,
            packageName: visitor.packageName,
            targets: visitor.targets,
            hasDynamicTargets: visitor.hasDynamicTargets,
            hasParseError: tree.hasError
        )
    }

    private final class PackageManifestVisitor: SyntaxVisitor {
        let manifestPath: String
        let packageDir: String
        let converter: SourceLocationConverter
        var packageName: String?
        var targets: [SwiftTargetInfo] = []
        var hasDynamicTargets = false
        private var conditionalDepth = 0

        init(manifestPath: String, packageDir: String, converter: SourceLocationConverter) {
            self.manifestPath = manifestPath
            self.packageDir = packageDir
            self.converter = converter
            super.init(viewMode: .sourceAccurate)
        }

        override func visit(_ node: IfConfigDeclSyntax) -> SyntaxVisitorContinueKind {
            conditionalDepth += 1
            let text = node.trimmedDescription
            if text.contains("targets") || text.contains("dependencies") || text.contains("product") || text.contains("target") || text.contains("executableTarget") {
                hasDynamicTargets = true
            }
            return .visitChildren
        }

        override func visitPost(_ node: IfConfigDeclSyntax) {
            if conditionalDepth > 0 { conditionalDepth -= 1 }
        }

        override func visit(_ node: FunctionCallExprSyntax) -> SyntaxVisitorContinueKind {
            if let member = node.calledExpression.as(MemberAccessExprSyntax.self),
               ["append", "insert", "removeAll", "remove"].contains(member.declName.baseName.text) {
                let baseText = member.base?.trimmedDescription ?? ""
                if baseText.contains("targets") || baseText.contains("dependencies") {
                    hasDynamicTargets = true
                }
            }
            guard let declRef = node.calledExpression.as(DeclReferenceExprSyntax.self),
                  declRef.baseName.text == "Package" else {
                return .visitChildren
            }
            if conditionalDepth > 0 {
                hasDynamicTargets = true
            }
            for arg in node.arguments {
                if arg.label?.text == "name", let raw = staticStringLiteralValue(arg.expression), isSafeLabel(raw) {
                    packageName = raw
                }
            }
            for arg in node.arguments where arg.label?.text == "targets" {
                parseTargetsArgument(arg.expression)
            }
            return .skipChildren
        }

        private func parseTargetsArgument(_ expr: ExprSyntax) {
            if containsConditionalCompilation(expr) {
                hasDynamicTargets = true
            }
            let unwrapped = unwrapParensAndTry(expr)
            guard let arrayExpr = unwrapped.as(ArrayExprSyntax.self) else {
                hasDynamicTargets = true
                return
            }
            for element in arrayExpr.elements {
                let targetExpr = unwrapParensAndTry(element.expression)
                guard let call = targetExpr.as(FunctionCallExprSyntax.self),
                      let member = call.calledExpression.as(MemberAccessExprSyntax.self) else {
                    hasDynamicTargets = true
                    continue
                }
                let kind = member.declName.baseName.text
                guard kind == "target" || kind == "executableTarget" || kind == "testTarget" else {
                    continue
                }
                let isTest = (kind == "testTarget")
                var name: String?
                var customPath: String?
                var customPathInvalid = false
                var depProductsByFamily: [String: Set<String>] = [:]
                var hasDynamicDeps = conditionalDepth > 0

                for arg in call.arguments {
                    let label = arg.label?.text
                    if label == "name" {
                        if let lit = staticStringLiteralValue(arg.expression), isSafeLabel(lit) {
                            name = lit
                        } else {
                            hasDynamicTargets = true
                        }
                    } else if label == "path" {
                        if let lit = staticStringLiteralValue(arg.expression),
                           let bounded = resolveBoundedRelativePath(baseDir: packageDir, rawRelative: lit),
                           isWithinDirectory(bounded, directory: packageDir) {
                            customPath = bounded
                        } else {
                            customPathInvalid = true
                        }
                    } else if label == "dependencies" {
                        parseTargetDependencies(
                            arg.expression,
                            isTestTarget: isTest,
                            into: &depProductsByFamily,
                            hasDynamicDeps: &hasDynamicDeps
                        )
                    }
                }

                guard let targetName = name, !customPathInvalid else {
                    hasDynamicTargets = true
                    continue
                }
                let defaultRel = (isTest ? "Tests/" : "Sources/") + targetName
                let sourceDir: String
                if let customPath {
                    sourceDir = customPath
                } else {
                    sourceDir = packageDir == "." ? defaultRel : "\(packageDir)/\(defaultRel)"
                }
                let line = max(1, call.startLocation(converter: converter, afterLeadingTrivia: true).line)
                let sortedDeps = depProductsByFamily.mapValues { Array($0).sorted() }
                targets.append(SwiftTargetInfo(
                    name: targetName,
                    packagePath: manifestPath,
                    packageDir: packageDir,
                    packageName: packageName,
                    sourceDir: sourceDir,
                    isTestTarget: isTest,
                    driverProductsByFamily: isTest ? [:] : sortedDeps,
                    hasDynamicDependencies: isTest ? false : hasDynamicDeps,
                    declarationLine: line
                ))
            }
        }

        private func parseTargetDependencies(
            _ expr: ExprSyntax,
            isTestTarget: Bool,
            into productsByFamily: inout [String: Set<String>],
            hasDynamicDeps: inout Bool
        ) {
            // Test target dependencies are strictly isolated and never evaluated for production hints.
            if isTestTarget { return }

            if containsConditionalCompilation(expr) {
                hasDynamicDeps = true
            }
            let unwrapped = unwrapParensAndTry(expr)
            guard let arrayExpr = unwrapped.as(ArrayExprSyntax.self) else {
                hasDynamicDeps = true
                return
            }
            for element in arrayExpr.elements {
                let depExpr = unwrapParensAndTry(element.expression)
                if let literal = staticStringLiteralValue(depExpr) {
                    if let family = swiftDriverProducts[literal] {
                        productsByFamily[family, default: []].insert(literal)
                    }
                    continue
                }
                if let call = depExpr.as(FunctionCallExprSyntax.self),
                   let member = call.calledExpression.as(MemberAccessExprSyntax.self) {
                    let memberName = member.declName.baseName.text
                    if memberName == "product" || memberName == "byName" || memberName == "target" {
                        let hasCondition = call.arguments.contains { $0.label?.text == "condition" }
                        let prodName = call.arguments.first(where: { $0.label?.text == "name" })
                            .flatMap { staticStringLiteralValue($0.expression) }
                        if let prodName, let family = swiftDriverProducts[prodName] {
                            if hasCondition {
                                // Guarded/conditional driver product dependency fails closed and never establishes an unconditional hint.
                                hasDynamicDeps = true
                            } else {
                                productsByFamily[family, default: []].insert(prodName)
                            }
                        } else if prodName == nil {
                            hasDynamicDeps = true
                        }
                        continue
                    }
                }
                // Unknown/dynamic expression inside target dependencies (e.g. variable or ternary).
                hasDynamicDeps = true
            }
        }
    }

    // MARK: - Module & Target Scope Resolution

    private struct SwiftModuleScope {
        let module: String
        let modulePath: String
        let packageName: String?
        let targetName: String?
        let scope: String // "target" | "package" | "repository" | "unowned"

        var stateKey: String {
            "\(scope)|\(modulePath)|\(module)"
        }
    }

    private struct ResolvedSwiftSourceScope {
        let moduleScope: SwiftModuleScope
        let isTestTarget: Bool
    }

    private static func resolveSwiftSourceScope(
        scanRoot: URL,
        relativePath: String,
        packagesByPath: [String: ParsedSwiftPackage],
        targetsBySourceDir: [String: SwiftTargetInfo],
        testTargetsBySourceDir: [String: SwiftTargetInfo],
        uninventoriedManifestCache: inout [String: Bool]
    ) -> ResolvedSwiftSourceScope {
        // 1. Find nearest enclosing Package.swift (failing closed on uninventoried Package.swift).
        let nearestPkg = findNearestPackage(
            scanRoot: scanRoot,
            relativePath: relativePath,
            packagesByPath: packagesByPath,
            uninventoriedManifestCache: &uninventoriedManifestCache
        )

        if let pkg = nearestPkg.package {
            // Check declared test targets first (longest directory prefix match).
            let matchingTest = pkg.targets
                .filter { $0.isTestTarget && isPathUnderDirectory(relativePath, directory: $0.sourceDir) }
                .sorted { $0.sourceDir.count > $1.sourceDir.count }
                .first
            if let matchingTest {
                return ResolvedSwiftSourceScope(
                    moduleScope: SwiftModuleScope(
                        module: matchingTest.sourceDir,
                        modulePath: pkg.manifestPath,
                        packageName: pkg.packageName,
                        targetName: matchingTest.name,
                        scope: "target"
                    ),
                    isTestTarget: true
                )
            }

            // Check declared non-test targets (longest directory prefix match).
            let matchingTarget = pkg.targets
                .filter { !$0.isTestTarget && isPathUnderDirectory(relativePath, directory: $0.sourceDir) }
                .sorted { $0.sourceDir.count > $1.sourceDir.count }
                .first
            if let matchingTarget {
                return ResolvedSwiftSourceScope(
                    moduleScope: SwiftModuleScope(
                        module: matchingTarget.sourceDir,
                        modulePath: pkg.manifestPath,
                        packageName: pkg.packageName,
                        targetName: matchingTarget.name,
                        scope: "target"
                    ),
                    isTestTarget: false
                )
            }

            // Check standard Tests/<Name> fallback under package dir.
            let relWithinPkg = pkg.packageDir == "." ? relativePath : String(relativePath.dropFirst(pkg.packageDir.count + 1))
            let pkgParts = relWithinPkg.split(separator: "/").map(String.init)
            if pkgParts.count >= 2 && pkgParts[0] == "Tests" {
                let testMod = pkg.packageDir == "." ? "Tests/\(pkgParts[1])" : "\(pkg.packageDir)/Tests/\(pkgParts[1])"
                return ResolvedSwiftSourceScope(
                    moduleScope: SwiftModuleScope(
                        module: testMod,
                        modulePath: pkg.manifestPath,
                        packageName: pkg.packageName,
                        targetName: safeLabel(pkgParts[1]),
                        scope: "target"
                    ),
                    isTestTarget: true
                )
            }

            return ResolvedSwiftSourceScope(
                moduleScope: SwiftModuleScope(
                    module: pkg.packageDir,
                    modulePath: pkg.manifestPath,
                    packageName: pkg.packageName,
                    targetName: nil,
                    scope: "package"
                ),
                isTestTarget: false
            )
        }

        // Uninventoried Package.swift boundary encountered or no Package.swift in repo.
        let parts = relativePath.split(separator: "/").map(String.init)
        if parts.count >= 3 && parts[0] == "Tests" {
            return ResolvedSwiftSourceScope(
                moduleScope: SwiftModuleScope(
                    module: "Tests/\(parts[1])",
                    modulePath: "",
                    packageName: nil,
                    targetName: safeLabel(parts[1]),
                    scope: "target"
                ),
                isTestTarget: true
            )
        }
        if !nearestPkg.blockedByUninventoried && parts.count >= 3 && parts[0] == "Sources" {
            return ResolvedSwiftSourceScope(
                moduleScope: SwiftModuleScope(
                    module: "Sources/\(parts[1])",
                    modulePath: "",
                    packageName: nil,
                    targetName: safeLabel(parts[1]),
                    scope: "target"
                ),
                isTestTarget: false
            )
        }
        return ResolvedSwiftSourceScope(
            moduleScope: SwiftModuleScope(
                module: nearestPkg.blockedDir ?? ".",
                modulePath: "",
                packageName: nil,
                targetName: nil,
                scope: "repository"
            ),
            isTestTarget: false
        )
    }

    private static func findNearestPackage(
        scanRoot: URL,
        relativePath: String,
        packagesByPath: [String: ParsedSwiftPackage],
        uninventoriedManifestCache: inout [String: Bool]
    ) -> (package: ParsedSwiftPackage?, blockedByUninventoried: Bool, blockedDir: String?) {
        var current = posixDirname(relativePath)
        while true {
            let candidate = current == "." ? "Package.swift" : "\(current)/Package.swift"
            if let found = packagesByPath[candidate] {
                return (found, false, nil)
            }
            if uninventoriedManifestExists(scanRoot: scanRoot, candidateRelativePath: candidate, cache: &uninventoriedManifestCache) {
                return (nil, true, current)
            }
            if current == "." {
                break
            }
            current = posixDirname(current)
        }
        return (nil, false, nil)
    }

    private static func uninventoriedManifestExists(
        scanRoot: URL,
        candidateRelativePath: String,
        cache: inout [String: Bool]
    ) -> Bool {
        if let cached = cache[candidateRelativePath] {
            return cached
        }
        let resolvedRoot = scanRoot.standardizedFileURL.path
        let candidateURL = scanRoot.appendingPathComponent(candidateRelativePath).standardizedFileURL
        guard candidateURL.path == resolvedRoot || candidateURL.path.hasPrefix(resolvedRoot + "/") else {
            cache[candidateRelativePath] = false
            return false
        }
        var isDir: ObjCBool = false
        let exists = FileManager.default.fileExists(atPath: candidateURL.path, isDirectory: &isDir) && !isDir.boolValue
        cache[candidateRelativePath] = exists
        return exists
    }

    // MARK: - Vapor / Fluent Declarative Setting Extraction

    private struct ParsedSetting {
        let scope: SwiftModuleScope
        let filePath: String
        let startLine: Int
        let endLine: Int
        let configurationKey: String
        let providerToken: String
        let providerFamily: String
        let tier: EvidenceTier
        let occurrenceOrdinal: Int
    }

    private final class TargetSettingState {
        let scope: SwiftModuleScope
        var settings: [ParsedSetting] = []
        var hasDynamicOrInvalidGap = false

        init(scope: SwiftModuleScope) {
            self.scope = scope
        }
    }

    private struct FluentUseObservation {
        let startLine: Int
        let endLine: Int
        let configKey: String
        let outcome: String // "literal" | "unsupported" | "dynamic" | "conditional"
        let providerToken: String?
        let providerFamily: String?
        let isConditionalOrBranched: Bool
    }

    private static func extractFluentSettingsFromSwiftFile(
        manifest: ScanManifest,
        item: InventoryItem,
        text: String,
        scope: SwiftModuleScope,
        state: TargetSettingState,
        facts: inout [CodeFact],
        gaps: inout [CoverageGap]
    ) {
        let tree = Parser.parse(source: text)
        let converter = SourceLocationConverter(fileName: item.relativePath, tree: tree)
        let hasParseError = tree.hasError
        if hasParseError {
            state.hasDynamicOrInvalidGap = true
            let gapFact = makeDbGap(
                manifest: manifest,
                filePath: item.relativePath,
                startLine: 1,
                endLine: 1,
                scope: scope,
                gapKind: "swift-config-parse-error",
                configurationKey: "fluent.databases",
                settingSource: "vapor-fluent",
                message: "Swift database configuration file contained syntax parse diagnostics.",
                gaps: &gaps
            )
            facts.append(gapFact)
        }

        let visitor = FluentUseVisitor(filePath: item.relativePath, converter: converter)
        visitor.walk(tree)

        for (index, obs) in visitor.observations.enumerated() {
            switch obs.outcome {
            case "literal":
                guard let token = obs.providerToken, let family = obs.providerFamily else { continue }
                let tier: EvidenceTier = hasParseError ? .tier3SyntaxOrTextual : .tier2Structural
                let setting = ParsedSetting(
                    scope: scope,
                    filePath: item.relativePath,
                    startLine: obs.startLine,
                    endLine: obs.endLine,
                    configurationKey: obs.configKey,
                    providerToken: token,
                    providerFamily: family,
                    tier: tier,
                    occurrenceOrdinal: index
                )
                state.settings.append(setting)
                facts.append(makeSettingFact(manifest: manifest, setting: setting))

            case "unsupported":
                state.hasDynamicOrInvalidGap = true
                // NEVER echo, log, or hash the unrecognized factory token.
                facts.append(makeDbGap(
                    manifest: manifest,
                    filePath: item.relativePath,
                    startLine: obs.startLine,
                    endLine: obs.endLine,
                    scope: scope,
                    gapKind: "unsupported-database-provider-token",
                    configurationKey: obs.configKey,
                    settingSource: "vapor-fluent",
                    message: "Vapor Fluent databases.use dialect factory token is outside the closed secret-safe allowlist.",
                    gaps: &gaps
                ))

            case "conditional":
                state.hasDynamicOrInvalidGap = true
                facts.append(makeDbGap(
                    manifest: manifest,
                    filePath: item.relativePath,
                    startLine: obs.startLine,
                    endLine: obs.endLine,
                    scope: scope,
                    gapKind: "dynamic-database-setting",
                    configurationKey: obs.configKey,
                    settingSource: "vapor-fluent",
                    message: "Vapor Fluent databases.use declaration appears inside conditional compilation or runtime branching.",
                    gaps: &gaps
                ))

            default:
                state.hasDynamicOrInvalidGap = true
                facts.append(makeDbGap(
                    manifest: manifest,
                    filePath: item.relativePath,
                    startLine: obs.startLine,
                    endLine: obs.endLine,
                    scope: scope,
                    gapKind: "dynamic-database-setting",
                    configurationKey: obs.configKey,
                    settingSource: "vapor-fluent",
                    message: "Vapor Fluent databases.use factory argument is dynamic or non-allowlisted.",
                    gaps: &gaps
                ))
            }
        }
    }

    private final class FluentUseVisitor: SyntaxVisitor {
        let filePath: String
        let converter: SourceLocationConverter
        var observations: [FluentUseObservation] = []
        private var conditionalDepth = 0
        private var branchDepth = 0

        init(filePath: String, converter: SourceLocationConverter) {
            self.filePath = filePath
            self.converter = converter
            super.init(viewMode: .sourceAccurate)
        }

        override func visit(_ node: IfConfigDeclSyntax) -> SyntaxVisitorContinueKind {
            conditionalDepth += 1
            return .visitChildren
        }

        override func visitPost(_ node: IfConfigDeclSyntax) {
            if conditionalDepth > 0 { conditionalDepth -= 1 }
        }

        override func visit(_ node: IfExprSyntax) -> SyntaxVisitorContinueKind {
            branchDepth += 1
            return .visitChildren
        }

        override func visitPost(_ node: IfExprSyntax) {
            if branchDepth > 0 { branchDepth -= 1 }
        }

        override func visit(_ node: SwitchCaseSyntax) -> SyntaxVisitorContinueKind {
            branchDepth += 1
            return .visitChildren
        }

        override func visitPost(_ node: SwitchCaseSyntax) {
            if branchDepth > 0 { branchDepth -= 1 }
        }

        override func visit(_ node: GuardStmtSyntax) -> SyntaxVisitorContinueKind {
            // Only the `else { ... }` body of a guard statement is a conditional branch;
            // statements following the guard continue in normal flow.
            branchDepth += 1
            walk(node.body)
            branchDepth -= 1
            return .skipChildren
        }

        override func visit(_ node: CatchClauseSyntax) -> SyntaxVisitorContinueKind {
            branchDepth += 1
            return .visitChildren
        }

        override func visitPost(_ node: CatchClauseSyntax) {
            if branchDepth > 0 { branchDepth -= 1 }
        }

        override func visit(_ node: TernaryExprSyntax) -> SyntaxVisitorContinueKind {
            branchDepth += 1
            return .visitChildren
        }

        override func visitPost(_ node: TernaryExprSyntax) {
            if branchDepth > 0 { branchDepth -= 1 }
        }

        override func visit(_ node: FunctionCallExprSyntax) -> SyntaxVisitorContinueKind {
            guard isFluentDatabasesUseCall(node) else {
                return .visitChildren
            }
            let isConditional = conditionalDepth > 0 || branchDepth > 0
            let alias = extractSafeAlias(from: node.arguments)
            let configKey = "fluent.databases.\(alias)"

            guard let firstArg = node.arguments.first else {
                let line = lineOf(node)
                observations.append(FluentUseObservation(
                    startLine: line,
                    endLine: line,
                    configKey: configKey,
                    outcome: "dynamic",
                    providerToken: nil,
                    providerFamily: nil,
                    isConditionalOrBranched: isConditional
                ))
                return .skipChildren
            }

            let factoryExpr = unwrapParensAndTry(firstArg.expression)
            // Only allow `.postgres(...)` or `DatabaseConfigurationFactory.postgres(...)` (or `.postgres` static member).
            // NEVER inspect any arguments inside `(...)`!
            var memberAccess: MemberAccessExprSyntax?
            if let innerCall = factoryExpr.as(FunctionCallExprSyntax.self),
               let member = innerCall.calledExpression.as(MemberAccessExprSyntax.self) {
                memberAccess = member
            } else if let member = factoryExpr.as(MemberAccessExprSyntax.self) {
                memberAccess = member
            }

            guard let member = memberAccess, isAllowedFactoryBase(member.base) else {
                let line = lineOf(firstArg.expression)
                observations.append(FluentUseObservation(
                    startLine: line,
                    endLine: line,
                    configKey: configKey,
                    outcome: "dynamic",
                    providerToken: nil,
                    providerFamily: nil,
                    isConditionalOrBranched: isConditional
                ))
                return .skipChildren
            }

            let token = member.declName.baseName.text
            let tokenLine = lineOf(member.declName)

            guard let family = fluentDialectAllowlist[token] else {
                observations.append(FluentUseObservation(
                    startLine: tokenLine,
                    endLine: tokenLine,
                    configKey: configKey,
                    outcome: "unsupported",
                    providerToken: nil,
                    providerFamily: nil,
                    isConditionalOrBranched: isConditional
                ))
                return .skipChildren
            }

            if isConditional {
                observations.append(FluentUseObservation(
                    startLine: tokenLine,
                    endLine: tokenLine,
                    configKey: configKey,
                    outcome: "conditional",
                    providerToken: nil,
                    providerFamily: nil,
                    isConditionalOrBranched: true
                ))
                return .skipChildren
            }

            observations.append(FluentUseObservation(
                startLine: tokenLine,
                endLine: tokenLine,
                configKey: configKey,
                outcome: "literal",
                providerToken: token,
                providerFamily: family,
                isConditionalOrBranched: false
            ))
            return .skipChildren
        }

        private func isAllowedFactoryBase(_ base: ExprSyntax?) -> Bool {
            guard let base else { return true } // Implicit member `.postgres(...)`
            if let ref = base.as(DeclReferenceExprSyntax.self) {
                return ref.baseName.text == "DatabaseConfigurationFactory"
            }
            if let member = base.as(MemberAccessExprSyntax.self) {
                return member.declName.baseName.text == "DatabaseConfigurationFactory"
            }
            return false
        }

        private func extractSafeAlias(from arguments: LabeledExprListSyntax) -> String {
            guard let asArg = arguments.first(where: { $0.label?.text == "as" }) else {
                return "default"
            }
            let expr = unwrapParensAndTry(asArg.expression)
            if let member = expr.as(MemberAccessExprSyntax.self) {
                let baseAllowed: Bool
                if let base = member.base {
                    if let ref = base.as(DeclReferenceExprSyntax.self) {
                        baseAllowed = ref.baseName.text == "DatabaseID"
                    } else {
                        baseAllowed = false
                    }
                } else {
                    baseAllowed = true
                }
                if baseAllowed {
                    let name = member.declName.baseName.text
                    if safeFluentAliasAllowlist.contains(name) {
                        return name
                    }
                }
            }
            // Non-allowlisted or custom DatabaseID alias (e.g. `.init("...")`): never echo or hash.
            return "custom"
        }

        private func lineOf(_ node: some SyntaxProtocol) -> Int {
            max(1, node.startLocation(converter: converter, afterLeadingTrivia: true).line)
        }
    }

    // MARK: - Reconciliation

    private struct SwiftModuleSummary {
        let scope: SwiftModuleScope
        let configuredFamily: String
        let configuredFamilySource: String
        let configuredSettingKey: String
        let configuredSettingStatus: String // "resolved" | "ambiguous" | "conflicting" | "dynamic" | "none"
        let configuredTier: EvidenceTier
        let observedConfiguredFamilies: [String]
        let dependencyHintFamily: String
        let dependencyHintStatus: String // "resolved" | "conflicting-families" | "dynamic" | "none"
        let dependencyHintPackages: [String]
        let observedDependencyFamilies: [String]
        let settingDependencyConflict: Bool
    }

    private static func reconcileTargetState(
        manifest: ScanManifest,
        state: TargetSettingState,
        targetInfo: SwiftTargetInfo?,
        facts: inout [CodeFact],
        gaps: inout [CoverageGap]
    ) -> SwiftModuleSummary {
        let distinctFamilies = Array(Set(state.settings.map(\.providerFamily))).sorted()
        let distinctConfigKeys = Array(Set(state.settings.map(\.configurationKey))).sorted()
        let primaryFile = state.settings.first?.filePath ?? (state.scope.modulePath.isEmpty ? "." : state.scope.modulePath)

        var configuredFamily = "unknown"
        var configuredFamilySource = "none"
        var configuredSettingKey = "none"
        var configuredSettingStatus = "none"
        var configuredTier: EvidenceTier = .tier4Unknown

        if distinctFamilies.count > 1 {
            configuredSettingStatus = "conflicting"
            facts.append(makeDbGap(
                manifest: manifest,
                filePath: primaryFile,
                startLine: 1,
                endLine: 1,
                scope: state.scope,
                gapKind: "conflicting-database-settings",
                configurationKey: "fluent.databases",
                settingSource: "vapor-fluent",
                extra: ["conflictingFamilies": distinctFamilies.joined(separator: ",")],
                message: "Swift target declares conflicting declarative database providers across Fluent registrations.",
                gaps: &gaps
            ))
        } else if distinctConfigKeys.count > 1 || state.settings.count > 1 {
            configuredSettingStatus = "ambiguous"
            facts.append(makeDbGap(
                manifest: manifest,
                filePath: primaryFile,
                startLine: 1,
                endLine: 1,
                scope: state.scope,
                gapKind: "multiple-database-datasources",
                configurationKey: "fluent.databases",
                settingSource: "vapor-fluent",
                extra: ["datasourceCount": String(state.settings.count)],
                message: "Swift target registers multiple Fluent database declarations; single-target attribution stays unknown.",
                gaps: &gaps
            ))
        } else if state.hasDynamicOrInvalidGap {
            configuredSettingStatus = state.settings.isEmpty ? "dynamic" : "ambiguous"
        } else if distinctFamilies.count == 1, !state.settings.isEmpty {
            configuredFamily = distinctFamilies[0]
            configuredFamilySource = "vapor-fluent"
            configuredSettingKey = state.settings.count == 1 ? state.settings[0].configurationKey : "multiple"
            configuredSettingStatus = "resolved"
            configuredTier = state.settings.contains(where: { $0.tier == .tier3SyntaxOrTextual })
                ? .tier3SyntaxOrTextual
                : .tier2Structural
        }

        // Target-scoped Package.swift driver product hints.
        var depHintFamily = "unknown"
        var depHintStatus = "none"
        var depHintPackages: [String] = []
        var observedDepFamilies: [String] = []

        if let targetInfo {
            let families = targetInfo.driverProductsByFamily.keys.sorted()
            observedDepFamilies = families
            depHintPackages = targetInfo.driverProductsByFamily.values.flatMap { $0 }.sorted()
            if families.count > 1 {
                depHintStatus = "conflicting-families"
                facts.append(makeDbGap(
                    manifest: manifest,
                    filePath: targetInfo.packagePath,
                    startLine: targetInfo.declarationLine,
                    endLine: targetInfo.declarationLine,
                    scope: state.scope,
                    gapKind: "conflicting-database-dependencies",
                    configurationKey: "package.target.dependencies",
                    settingSource: "swiftpm-manifest",
                    extra: [
                        "conflictingFamilies": families.joined(separator: ","),
                        "dependencyHintPackages": depHintPackages.joined(separator: ",")
                    ],
                    message: "SwiftPM target declares conflicting database driver product families.",
                    gaps: &gaps
                ))
            } else if targetInfo.hasDynamicDependencies {
                depHintStatus = "dynamic"
                facts.append(makeDbGap(
                    manifest: manifest,
                    filePath: targetInfo.packagePath,
                    startLine: targetInfo.declarationLine,
                    endLine: targetInfo.declarationLine,
                    scope: state.scope,
                    gapKind: "dynamic-database-setting",
                    configurationKey: "package.target.dependencies",
                    settingSource: "swiftpm-manifest",
                    message: "SwiftPM target dependencies contain conditional or dynamic expressions; driver hint stays unknown.",
                    gaps: &gaps
                ))
            } else if families.count == 1 {
                depHintFamily = families[0]
                depHintStatus = "resolved"
            }
        }

        var settingDependencyConflict = false
        if configuredSettingStatus == "resolved",
           depHintStatus == "resolved",
           configuredFamily != depHintFamily {
            settingDependencyConflict = true
            facts.append(makeDbGap(
                manifest: manifest,
                filePath: state.scope.modulePath.isEmpty ? primaryFile : state.scope.modulePath,
                startLine: 1,
                endLine: 1,
                scope: state.scope,
                gapKind: "database-setting-dependency-conflict",
                configurationKey: configuredSettingKey,
                settingSource: "vapor-fluent",
                extra: [
                    "configuredFamily": configuredFamily,
                    "dependencyHintFamily": depHintFamily
                ],
                message: "Swift target declarative Fluent database setting conflicts with its scoped Package.swift driver product dependency.",
                gaps: &gaps
            ))
        }

        return SwiftModuleSummary(
            scope: state.scope,
            configuredFamily: configuredFamily,
            configuredFamilySource: configuredFamilySource,
            configuredSettingKey: configuredSettingKey,
            configuredSettingStatus: configuredSettingStatus,
            configuredTier: configuredTier,
            observedConfiguredFamilies: distinctFamilies,
            dependencyHintFamily: depHintFamily,
            dependencyHintStatus: depHintStatus,
            dependencyHintPackages: depHintPackages,
            observedDependencyFamilies: observedDepFamilies,
            settingDependencyConflict: settingDependencyConflict
        )
    }

    private static func buildPackageLevelSummary(
        pkg: ParsedSwiftPackage,
        pkgScope: SwiftModuleScope,
        nonTestTargets: [SwiftTargetInfo],
        summariesByKey: [String: SwiftModuleSummary]
    ) -> SwiftModuleSummary {
        if pkg.hasDynamicTargets || pkg.hasParseError {
            return SwiftModuleSummary(
                scope: pkgScope,
                configuredFamily: "unknown",
                configuredFamilySource: "none",
                configuredSettingKey: "none",
                configuredSettingStatus: "dynamic",
                configuredTier: .tier4Unknown,
                observedConfiguredFamilies: [],
                dependencyHintFamily: "unknown",
                dependencyHintStatus: "dynamic",
                dependencyHintPackages: [],
                observedDependencyFamilies: [],
                settingDependencyConflict: false
            )
        }
        // Single non-test target: package-level ownership unambiguously inherits that target's summary.
        if nonTestTargets.count == 1 {
            let target = nonTestTargets[0]
            let targetKey = "target|\(pkg.manifestPath)|\(target.sourceDir)"
            if let targetSummary = summariesByKey[targetKey] {
                return SwiftModuleSummary(
                    scope: pkgScope,
                    configuredFamily: targetSummary.configuredFamily,
                    configuredFamilySource: targetSummary.configuredFamilySource,
                    configuredSettingKey: targetSummary.configuredSettingKey,
                    configuredSettingStatus: targetSummary.configuredSettingStatus,
                    configuredTier: targetSummary.configuredTier,
                    observedConfiguredFamilies: targetSummary.observedConfiguredFamilies,
                    dependencyHintFamily: targetSummary.dependencyHintFamily,
                    dependencyHintStatus: targetSummary.dependencyHintStatus,
                    dependencyHintPackages: targetSummary.dependencyHintPackages,
                    observedDependencyFamilies: targetSummary.observedDependencyFamilies,
                    settingDependencyConflict: targetSummary.settingDependencyConflict
                )
            }
        }
        // Multi-target package without target-specific ownership: fail closed!
        // Collect all observed target families for explicit-intent lower-layer disagreement detection.
        var allObservedConfigured: Set<String> = []
        var allObservedDeps: Set<String> = []
        for target in nonTestTargets {
            let targetKey = "target|\(pkg.manifestPath)|\(target.sourceDir)"
            if let s = summariesByKey[targetKey] {
                allObservedConfigured.formUnion(s.observedConfiguredFamilies)
                allObservedDeps.formUnion(s.observedDependencyFamilies)
            }
        }
        let status: String
        if nonTestTargets.count > 1 {
            status = allObservedConfigured.count > 1 ? "conflicting" : "ambiguous"
        } else {
            status = "none"
        }
        let depStatus: String
        if nonTestTargets.count > 1 {
            depStatus = allObservedDeps.count > 1 ? "conflicting-families" : (allObservedDeps.isEmpty ? "none" : "ambiguous")
        } else {
            depStatus = "none"
        }
        return SwiftModuleSummary(
            scope: pkgScope,
            configuredFamily: "unknown",
            configuredFamilySource: "none",
            configuredSettingKey: "none",
            configuredSettingStatus: status,
            configuredTier: .tier4Unknown,
            observedConfiguredFamilies: Array(allObservedConfigured).sorted(),
            dependencyHintFamily: "unknown",
            dependencyHintStatus: depStatus,
            dependencyHintPackages: [],
            observedDependencyFamilies: Array(allObservedDeps).sorted(),
            settingDependencyConflict: false
        )
    }

    // MARK: - sql-ownership/v1 Manifest & Sidecar Parsing

    private struct SwiftOwnershipClaim {
        let sqlPath: String
        let ownerScope: SwiftModuleScope
        let ownershipBasis: String // "explicit-sql-ownership-manifest" | "explicit-sql-ownership-sidecar"
        let migrationSetId: String
        let explicitIntentEngine: String
        let sourcePath: String
    }

    private static func parseOwnershipFile(
        manifest: ScanManifest,
        scanRoot: URL,
        item: InventoryItem,
        packagesByPath: [String: ParsedSwiftPackage],
        targetsBySourceDir: [String: SwiftTargetInfo],
        testTargetsBySourceDir: [String: SwiftTargetInfo],
        sqlItems: [InventoryItem],
        sqlPathsSet: Set<String>,
        uninventoriedManifestCache: inout [String: Bool],
        claimsBySqlPath: inout [String: [SwiftOwnershipClaim]],
        invalidExplicitSqlPaths: inout Set<String>,
        facts: inout [CodeFact],
        gaps: inout [CoverageGap]
    ) {
        let baseDir = posixDirname(item.relativePath)
        let isSidecar = item.relativePath.hasSuffix(ownershipSidecarSuffix)
        let sidecarTargetSql: String? = isSidecar
            ? String(item.relativePath.dropLast(".tracemap-sql-ownership.json".count))
            : nil
        let nearestPkg = findNearestPackage(
            scanRoot: scanRoot,
            relativePath: item.relativePath,
            packagesByPath: packagesByPath,
            uninventoriedManifestCache: &uninventoriedManifestCache
        )
        let fileScope = SwiftModuleScope(
            module: nearestPkg.package?.packageDir ?? (nearestPkg.blockedDir ?? "."),
            modulePath: nearestPkg.package?.manifestPath ?? "",
            packageName: nearestPkg.package?.packageName,
            targetName: nil,
            scope: nearestPkg.package != nil ? "package" : "repository"
        )

        func markRootInvalidScope() {
            if let sidecarTargetSql {
                if sqlPathsSet.contains(sidecarTargetSql) {
                    invalidExplicitSqlPaths.insert(sidecarTargetSql)
                }
                return
            }
            let prefix = baseDir == "." ? "" : "\(baseDir)/"
            for sqlItem in sqlItems {
                if prefix.isEmpty || sqlItem.relativePath.hasPrefix(prefix) {
                    invalidExplicitSqlPaths.insert(sqlItem.relativePath)
                }
            }
        }

        func failInvalid(markRoot: Bool) {
            if markRoot {
                markRootInvalidScope()
            }
            facts.append(makeDbGap(
                manifest: manifest,
                filePath: item.relativePath,
                startLine: 1,
                endLine: 1,
                scope: fileScope,
                gapKind: "invalid-sql-ownership-mapping",
                configurationKey: ownershipSchemaVersion,
                settingSource: "sql-ownership",
                message: "SQL ownership mapping failed sql-ownership/v1 schema or path validation.",
                gaps: &gaps
            ))
        }

        guard item.selected else {
            failInvalid(markRoot: true)
            return
        }
        let url = scanRoot.appendingPathComponent(item.relativePath)
        guard let text = try? String(contentsOf: url, encoding: .utf8),
              !hasDuplicateJsonKeys(text),
              let data = text.data(using: .utf8),
              let parsed = try? JSONSerialization.jsonObject(with: data, options: []),
              let root = parsed as? [String: Any] else {
            failInvalid(markRoot: true)
            return
        }

        if isSidecar {
            guard keysWithin(root, allowed: sidecarRootKeys),
                  (root["schemaVersion"] as? String) == ownershipSchemaVersion else {
                failInvalid(markRoot: true)
                return
            }
            guard let targetSql = sidecarTargetSql, sqlPathsSet.contains(targetSql) else {
                failInvalid(markRoot: false)
                return
            }
            let owner = resolveOwnerScope(
                baseDir: baseDir,
                rawOwnerProject: root["ownerProject"],
                packagesByPath: packagesByPath,
                targetsBySourceDir: targetsBySourceDir,
                testTargetsBySourceDir: testTargetsBySourceDir
            )
            let intent = parseOptionalEngineFamily(root["engineFamily"])
            let setId = parseOptionalMigrationSetId(root["migrationSetId"])
            guard let owner, let intent, let setId else {
                failInvalid(markRoot: true)
                return
            }
            let finalSetId = setId.isEmpty
                ? deterministicMigrationSetId(ownerModule: owner.module, scopeDirectory: posixDirname(targetSql), basis: "explicit-sql-ownership-sidecar")
                : setId
            claimsBySqlPath[targetSql, default: []].append(SwiftOwnershipClaim(
                sqlPath: targetSql,
                ownerScope: owner,
                ownershipBasis: "explicit-sql-ownership-sidecar",
                migrationSetId: finalSetId,
                explicitIntentEngine: intent,
                sourcePath: item.relativePath
            ))
            return
        }

        guard keysWithin(root, allowed: manifestRootKeys),
              (root["schemaVersion"] as? String) == ownershipSchemaVersion,
              let mappings = root["mappings"] as? [Any] else {
            failInvalid(markRoot: true)
            return
        }

        for entry in mappings {
            guard let mapping = entry as? [String: Any] else {
                failInvalid(markRoot: false)
                continue
            }
            let recursiveVal: Bool?
            if mapping["recursive"] == nil {
                recursiveVal = false
            } else if let boolVal = mapping["recursive"] as? Bool, !isJsonNumberNotBool(mapping["recursive"]) {
                recursiveVal = boolVal
            } else {
                recursiveVal = nil
            }
            let effectiveRecursive = recursiveVal ?? true

            var matchedSqlPaths: Set<String> = []
            var pathsValid = true

            if let rawPathsObj = mapping["sqlPaths"] {
                if let rawPaths = rawPathsObj as? [Any] {
                    for rawPath in rawPaths {
                        guard let str = rawPath as? String,
                              let resolved = resolveBoundedRelativePath(baseDir: baseDir, rawRelative: str) else {
                            pathsValid = false
                            continue
                        }
                        if sqlPathsSet.contains(resolved) {
                            matchedSqlPaths.insert(resolved)
                        }
                    }
                } else {
                    pathsValid = false
                }
            }

            if let rawDirsObj = mapping["sqlDirectories"] {
                if let rawDirs = rawDirsObj as? [Any] {
                    for rawDir in rawDirs {
                        guard let str = rawDir as? String,
                              let resolvedDir = resolveBoundedRelativePath(baseDir: baseDir, rawRelative: str) else {
                            pathsValid = false
                            continue
                        }
                        for sqlItem in sqlItems {
                            let sqlDir = posixDirname(sqlItem.relativePath)
                            if effectiveRecursive
                                ? (resolvedDir == "." || sqlDir == resolvedDir || sqlDir.hasPrefix("\(resolvedDir)/"))
                                : sqlDir == resolvedDir {
                                matchedSqlPaths.insert(sqlItem.relativePath)
                            }
                        }
                    }
                } else {
                    pathsValid = false
                }
            }

            let keysValid = keysWithin(mapping, allowed: manifestMappingKeys)
            let owner = resolveOwnerScope(
                baseDir: baseDir,
                rawOwnerProject: mapping["ownerProject"],
                packagesByPath: packagesByPath,
                targetsBySourceDir: targetsBySourceDir,
                testTargetsBySourceDir: testTargetsBySourceDir
            )
            let intent = parseOptionalEngineFamily(mapping["engineFamily"])
            let setId = parseOptionalMigrationSetId(mapping["migrationSetId"])
            let hasSelector = mapping["sqlPaths"] != nil || mapping["sqlDirectories"] != nil

            guard keysValid, let owner, let intent, let setId, recursiveVal != nil, pathsValid, hasSelector else {
                for sqlPath in matchedSqlPaths {
                    invalidExplicitSqlPaths.insert(sqlPath)
                }
                failInvalid(markRoot: false)
                continue
            }

            for sqlPath in matchedSqlPaths.sorted() {
                let finalSetId = setId.isEmpty
                    ? deterministicMigrationSetId(ownerModule: owner.module, scopeDirectory: posixDirname(sqlPath), basis: "explicit-sql-ownership-manifest")
                    : setId
                claimsBySqlPath[sqlPath, default: []].append(SwiftOwnershipClaim(
                    sqlPath: sqlPath,
                    ownerScope: owner,
                    ownershipBasis: "explicit-sql-ownership-manifest",
                    migrationSetId: finalSetId,
                    explicitIntentEngine: intent,
                    sourcePath: item.relativePath
                ))
            }
        }
    }

    private static func resolveOwnerScope(
        baseDir: String,
        rawOwnerProject: Any?,
        packagesByPath: [String: ParsedSwiftPackage],
        targetsBySourceDir: [String: SwiftTargetInfo],
        testTargetsBySourceDir: [String: SwiftTargetInfo]
    ) -> SwiftModuleScope? {
        guard let rawStr = rawOwnerProject as? String,
              let resolved = resolveBoundedRelativePath(baseDir: baseDir, rawRelative: rawStr) else {
            return nil
        }
        // Reject test targets explicitly.
        if testTargetsBySourceDir[resolved] != nil {
            return nil
        }
        // 1. Target-specific owner (e.g. "Sources/Orders" or "Services/Orders/Sources/Orders").
        if let target = targetsBySourceDir[resolved] {
            return SwiftModuleScope(
                module: target.sourceDir,
                modulePath: target.packagePath,
                packageName: target.packageName,
                targetName: target.name,
                scope: "target"
            )
        }
        // 2. Package-level owner (e.g. "Package.swift" or "Services/Orders/Package.swift").
        if let pkg = packagesByPath[resolved] {
            let nonTestTargets = pkg.targets.filter { !$0.isTestTarget }
            return SwiftModuleScope(
                module: pkg.packageDir,
                modulePath: pkg.manifestPath,
                packageName: pkg.packageName,
                targetName: nonTestTargets.count == 1 ? nonTestTargets[0].name : nil,
                scope: "package"
            )
        }
        return nil
    }

    // MARK: - Neutral SqlResourceDeclared Emission

    private static func emitSqlResourceFact(
        manifest: ScanManifest,
        sqlItem: InventoryItem,
        claims: [SwiftOwnershipClaim],
        hasInvalidExplicitIntent: Bool,
        summariesByKey: [String: SwiftModuleSummary],
        facts: inout [CodeFact],
        gaps: inout [CoverageGap]
    ) {
        let distinctOwnerKeys = Array(Set(claims.map { $0.ownerScope.stateKey })).sorted()

        if distinctOwnerKeys.isEmpty {
            let resolvedBasis = hasInvalidExplicitIntent ? "invalid-explicit-intent" : "unknown"
            facts.append(makeDeclarativeFact(
                manifest: manifest,
                projectPath: nil,
                factType: "SqlResourceDeclared",
                ruleId: RuleIds.swiftDatabaseSqlResource,
                evidenceTier: .tier4Unknown,
                sourceSymbol: sqlItem.relativePath,
                targetSymbol: "unknown",
                contractElement: "unowned",
                filePath: sqlItem.relativePath,
                startLine: 1,
                endLine: 1,
                properties: [
                    "adapter": adapterName,
                    "configuredFamily": "unknown",
                    "configuredFamilySource": "none",
                    "configuredSettingKey": "none",
                    "configuredSettingStatus": "none",
                    "dependencyHintFamily": "unknown",
                    "dependencyHintStatus": "not-evaluated-unowned",
                    "explicitIntentEngine": "unknown",
                    "limitations": sqlResourceLimitation,
                    "lowerLayerDisagreement": "false",
                    "migrationSetId": "unowned",
                    "module": "unowned",
                    "modulePath": "",
                    "ownershipBasis": "unowned",
                    "ownershipStatus": "unowned",
                    "parserSwitchAllowed": "false",
                    "resolvedProviderBasis": resolvedBasis,
                    "resolvedProviderFamily": "unknown",
                    "runtimeUseProven": "false",
                    "scope": "unowned",
                    "useProven": "false"
                ]
            ))
            facts.append(makeDbGap(
                manifest: manifest,
                filePath: sqlItem.relativePath,
                startLine: 1,
                endLine: 1,
                scope: SwiftModuleScope(module: "unowned", modulePath: "", packageName: nil, targetName: nil, scope: "unowned"),
                gapKind: "unowned-sql-resource",
                configurationKey: "sql-resource",
                settingSource: "sql-resource",
                message: "Standalone Swift SQL resource lacks explicit ownership linkage and remained neutral.",
                gaps: &gaps
            ))
            return
        }

        if distinctOwnerKeys.count > 1 {
            facts.append(makeDeclarativeFact(
                manifest: manifest,
                projectPath: nil,
                factType: "SqlResourceDeclared",
                ruleId: RuleIds.swiftDatabaseSqlResource,
                evidenceTier: .tier4Unknown,
                sourceSymbol: sqlItem.relativePath,
                targetSymbol: "unknown",
                contractElement: "competing",
                filePath: sqlItem.relativePath,
                startLine: 1,
                endLine: 1,
                properties: [
                    "adapter": adapterName,
                    "configuredFamily": "unknown",
                    "configuredFamilySource": "none",
                    "configuredSettingKey": "none",
                    "configuredSettingStatus": "none",
                    "dependencyHintFamily": "unknown",
                    "dependencyHintStatus": "not-evaluated-unowned",
                    "explicitIntentEngine": "unknown",
                    "limitations": sqlResourceLimitation,
                    "lowerLayerDisagreement": "false",
                    "migrationSetId": "competing",
                    "module": "competing",
                    "modulePath": "",
                    "ownershipBasis": "competing",
                    "ownershipStatus": "competing",
                    "parserSwitchAllowed": "false",
                    "resolvedProviderBasis": "conflicting-inference",
                    "resolvedProviderFamily": "unknown",
                    "runtimeUseProven": "false",
                    "scope": "unowned",
                    "useProven": "false"
                ]
            ))
            facts.append(makeDbGap(
                manifest: manifest,
                filePath: sqlItem.relativePath,
                startLine: 1,
                endLine: 1,
                scope: SwiftModuleScope(module: "competing", modulePath: "", packageName: nil, targetName: nil, scope: "unowned"),
                gapKind: "competing-sql-ownership",
                configurationKey: "sql-resource",
                settingSource: "sql-ownership",
                message: "Multiple Swift packages or targets claimed static ownership of the same standalone SQL resource.",
                gaps: &gaps
            ))
            return
        }

        // Single owning Swift target or package.
        let primaryClaim = selectPrimaryClaim(claims)
        let ownerScope = primaryClaim.ownerScope
        let summary = summariesByKey[ownerScope.stateKey]

        let distinctIntents = Array(Set(claims.map(\.explicitIntentEngine).filter { $0 != "unknown" })).sorted()
        let intentConflict = distinctIntents.count > 1
        let explicitIntentEngine = (!hasInvalidExplicitIntent && distinctIntents.count == 1) ? distinctIntents[0] : "unknown"

        let configuredFamily = summary?.configuredFamily ?? "unknown"
        let configuredFamilySource = summary?.configuredFamilySource ?? "none"
        let configuredSettingKey = summary?.configuredSettingKey ?? "none"
        let configuredSettingStatus = summary?.configuredSettingStatus ?? "none"
        let dependencyHintFamily = summary?.dependencyHintFamily ?? "unknown"
        let dependencyHintStatus = summary?.dependencyHintStatus ?? "none"
        let dependencyHintPackages = summary?.dependencyHintPackages ?? []
        let observedConfiguredFamilies = summary?.observedConfiguredFamilies ?? []
        let observedDependencyFamilies = summary?.observedDependencyFamilies ?? []

        var resolvedProviderFamily = "unknown"
        var resolvedProviderBasis = "unknown"
        var resolvedTier: EvidenceTier = .tier4Unknown
        var lowerLayerDisagreement = false

        if hasInvalidExplicitIntent {
            // Invalid explicit sql-ownership/v1 declarations fail closed and never fall through.
            resolvedProviderFamily = "unknown"
            resolvedProviderBasis = "invalid-explicit-intent"
            resolvedTier = .tier4Unknown
        } else if intentConflict {
            resolvedProviderFamily = "unknown"
            resolvedProviderBasis = "conflicting-inference"
            resolvedTier = .tier4Unknown
            facts.append(makeDbGap(
                manifest: manifest,
                filePath: sqlItem.relativePath,
                startLine: 1,
                endLine: 1,
                scope: ownerScope,
                gapKind: "sql-resource-conflicting-provider-evidence",
                configurationKey: ownershipSchemaVersion,
                settingSource: "sql-ownership",
                message: "Conflicting explicit sql-ownership/v1 engineFamily declarations for the same SQL resource.",
                gaps: &gaps
            ))
        } else if explicitIntentEngine != "unknown" {
            resolvedProviderFamily = explicitIntentEngine
            resolvedProviderBasis = "explicit-sql-ownership-intent"
            resolvedTier = .tier2Structural
            let configuredDisagrees = observedConfiguredFamilies.contains { $0 != explicitIntentEngine }
            let dependencyDisagrees = observedDependencyFamilies.contains { $0 != explicitIntentEngine }
            if configuredDisagrees || dependencyDisagrees {
                lowerLayerDisagreement = true
                var extra: [String: String] = [
                    "configuredFamily": configuredFamily,
                    "dependencyHintFamily": dependencyHintFamily,
                    "explicitIntentEngine": explicitIntentEngine
                ]
                if !observedConfiguredFamilies.isEmpty {
                    extra["observedConfiguredFamilies"] = observedConfiguredFamilies.joined(separator: ",")
                }
                if !observedDependencyFamilies.isEmpty {
                    extra["observedDependencyFamilies"] = observedDependencyFamilies.joined(separator: ",")
                }
                facts.append(makeDbGap(
                    manifest: manifest,
                    filePath: sqlItem.relativePath,
                    startLine: 1,
                    endLine: 1,
                    scope: ownerScope,
                    gapKind: "sql-attribution-intent-lower-layer-disagreement",
                    configurationKey: ownershipSchemaVersion,
                    settingSource: "sql-resource",
                    extra: extra,
                    message: "Explicit sql-ownership/v1 engineFamily disagreed with lower-layer declarative setting or dependency hint.",
                    gaps: &gaps
                ))
            }
        } else {
            let hasModuleConflict = (summary?.settingDependencyConflict ?? false)
                || configuredSettingStatus == "conflicting"
                || configuredSettingStatus == "ambiguous"
                || configuredSettingStatus == "dynamic"
                || dependencyHintStatus == "conflicting-families"
                || dependencyHintStatus == "dynamic"
                || dependencyHintStatus == "ambiguous"

            if hasModuleConflict {
                resolvedProviderFamily = "unknown"
                resolvedProviderBasis = "conflicting-inference"
                resolvedTier = .tier4Unknown
            } else if configuredFamily != "unknown" {
                resolvedProviderFamily = configuredFamily
                resolvedProviderBasis = "declarative-database-setting"
                resolvedTier = summary?.configuredTier ?? .tier2Structural
            } else if dependencyHintFamily != "unknown" {
                resolvedProviderFamily = dependencyHintFamily
                resolvedProviderBasis = "scoped-dependency-hint"
                resolvedTier = .tier2Structural
            }
        }

        var properties: [String: String] = [
            "adapter": adapterName,
            "configuredFamily": configuredFamily,
            "configuredFamilySource": configuredFamilySource,
            "configuredSettingKey": configuredSettingKey,
            "configuredSettingStatus": configuredSettingStatus,
            "dependencyHintFamily": dependencyHintFamily,
            "dependencyHintStatus": dependencyHintStatus,
            "explicitIntentEngine": explicitIntentEngine,
            "limitations": sqlResourceLimitation,
            "lowerLayerDisagreement": lowerLayerDisagreement ? "true" : "false",
            "migrationSetId": primaryClaim.migrationSetId,
            "module": ownerScope.module,
            "modulePath": ownerScope.modulePath,
            "ownershipBasis": primaryClaim.ownershipBasis,
            "ownershipStatus": "owned",
            "parserSwitchAllowed": "false",
            "resolvedProviderBasis": resolvedProviderBasis,
            "resolvedProviderFamily": resolvedProviderFamily,
            "runtimeUseProven": "false",
            "scope": ownerScope.scope,
            "useProven": "false"
        ]
        if let packageName = ownerScope.packageName {
            properties["packageName"] = packageName
        }
        if let targetName = ownerScope.targetName {
            properties["targetName"] = targetName
        }
        if !dependencyHintPackages.isEmpty {
            properties["dependencyHintPackages"] = dependencyHintPackages.joined(separator: ",")
        }

        facts.append(makeDeclarativeFact(
            manifest: manifest,
            projectPath: ownerScope.modulePath.isEmpty ? nil : ownerScope.modulePath,
            factType: "SqlResourceDeclared",
            ruleId: RuleIds.swiftDatabaseSqlResource,
            evidenceTier: resolvedTier,
            sourceSymbol: sqlItem.relativePath,
            targetSymbol: resolvedProviderFamily,
            contractElement: primaryClaim.migrationSetId,
            filePath: sqlItem.relativePath,
            startLine: 1,
            endLine: 1,
            properties: properties
        ))
    }

    private static func selectPrimaryClaim(_ claims: [SwiftOwnershipClaim]) -> SwiftOwnershipClaim {
        func rank(_ basis: String) -> Int {
            basis == "explicit-sql-ownership-sidecar" ? 0 : 1
        }
        return claims.sorted { a, b in
            if rank(a.ownershipBasis) != rank(b.ownershipBasis) {
                return rank(a.ownershipBasis) < rank(b.ownershipBasis)
            }
            if a.sourcePath != b.sourcePath {
                return a.sourcePath < b.sourcePath
            }
            return a.migrationSetId < b.migrationSetId
        }[0]
    }

    // MARK: - Fact Builders

    private static func makeSettingFact(manifest: ScanManifest, setting: ParsedSetting) -> CodeFact {
        var properties: [String: String] = [
            "adapter": adapterName,
            "configurationKey": setting.configurationKey,
            "limitations": settingLimitation,
            "module": setting.scope.module,
            "modulePath": setting.scope.modulePath,
            "parserSwitchAllowed": "false",
            "providerFamily": setting.providerFamily,
            "providerToken": setting.providerToken,
            "runtimeUseProven": "false",
            "scope": setting.scope.scope,
            "settingSource": "vapor-fluent",
            "useProven": "false"
        ]
        if let packageName = setting.scope.packageName {
            properties["packageName"] = packageName
        }
        if let targetName = setting.scope.targetName {
            properties["targetName"] = targetName
        }
        return makeDeclarativeFact(
            manifest: manifest,
            projectPath: setting.scope.modulePath.isEmpty ? nil : setting.scope.modulePath,
            factType: "DatabaseSettingDeclared",
            ruleId: RuleIds.swiftDeclarativeDbSettings,
            evidenceTier: setting.tier,
            sourceSymbol: setting.scope.module,
            targetSymbol: setting.providerFamily,
            contractElement: setting.configurationKey,
            filePath: setting.filePath,
            startLine: setting.startLine,
            endLine: setting.endLine,
            identityDiscriminator: "\(setting.configurationKey)|\(setting.providerToken)|\(setting.startLine)|\(setting.occurrenceOrdinal)",
            properties: properties
        )
    }

    private static func makeDbGap(
        manifest: ScanManifest,
        filePath: String,
        startLine: Int,
        endLine: Int,
        scope: SwiftModuleScope,
        gapKind: String,
        configurationKey: String,
        settingSource: String,
        extra: [String: String] = [:],
        message: String,
        gaps: inout [CoverageGap]
    ) -> CodeFact {
        let gapOrdinal = gaps.count
        gaps.append(CoverageGap(
            kind: gapKind,
            ruleId: RuleIds.swiftDeclarativeDbSettingsGap,
            message: message,
            filePath: filePath,
            startLine: max(1, startLine),
            endLine: max(max(1, startLine), endLine)
        ))
        var properties: [String: String] = [
            "adapter": adapterName,
            "category": gapKind,
            "configurationKey": configurationKey,
            "coverageLabel": "reduced",
            "gapKind": gapKind,
            "limitations": gapLimitation,
            "module": scope.module,
            "modulePath": scope.modulePath,
            "scope": scope.scope,
            "settingSource": settingSource
        ]
        if let packageName = scope.packageName {
            properties["packageName"] = packageName
        }
        if let targetName = scope.targetName {
            properties["targetName"] = targetName
        }
        for (k, v) in extra {
            properties[k] = v
        }
        let extraDiscriminator = extra.sorted { $0.key < $1.key }.map { "\($0.key)=\($0.value)" }.joined(separator: ",")
        return makeDeclarativeFact(
            manifest: manifest,
            projectPath: scope.modulePath.isEmpty ? nil : scope.modulePath,
            factType: "AnalysisGap",
            ruleId: RuleIds.swiftDeclarativeDbSettingsGap,
            evidenceTier: .tier4Unknown,
            sourceSymbol: nil,
            targetSymbol: configurationKey,
            contractElement: gapKind,
            filePath: filePath,
            startLine: startLine,
            endLine: endLine,
            identityDiscriminator: "\(gapKind)|\(settingSource)|\(scope.module)|\(extraDiscriminator)|\(gapOrdinal)",
            properties: properties
        )
    }

    private static func makeDeclarativeFact(
        manifest: ScanManifest,
        projectPath: String?,
        factType: String,
        ruleId: String,
        evidenceTier: EvidenceTier,
        sourceSymbol: String?,
        targetSymbol: String?,
        contractElement: String?,
        filePath: String,
        startLine: Int,
        endLine: Int,
        identityDiscriminator: String? = nil,
        properties: [String: String]
    ) -> CodeFact {
        let sortedProperties = Dictionary(uniqueKeysWithValues: properties.sorted { $0.key < $1.key })
        let identity = [
            manifest.scanId,
            factType,
            ruleId,
            evidenceTier.rawValue,
            filePath,
            String(max(1, startLine)),
            String(max(max(1, startLine), endLine)),
            sourceSymbol ?? "",
            targetSymbol ?? "",
            contractElement ?? "",
            identityDiscriminator ?? ""
        ].joined(separator: "\n")
        return CodeFact(
            factId: "swift-fact-" + sha256Hex(identity, length: 32),
            scanId: manifest.scanId,
            repo: manifest.repoName,
            commitSha: manifest.commitSha,
            projectPath: projectPath,
            factType: factType,
            ruleId: ruleId,
            evidenceTier: evidenceTier,
            sourceSymbol: sourceSymbol,
            targetSymbol: targetSymbol,
            contractElement: contractElement,
            evidence: EvidenceSpan(
                filePath: filePath,
                startLine: max(1, startLine),
                endLine: max(max(1, startLine), endLine),
                ruleId: ruleId,
                snippetHash: nil,
                extractorId: extractorId,
                extractorVersion: extractorVersion
            ),
            properties: sortedProperties
        )
    }

    // MARK: - AST Helpers & Redaction Visitors

    private static func isFluentDatabasesUseCall(_ node: FunctionCallExprSyntax) -> Bool {
        guard let member = node.calledExpression.as(MemberAccessExprSyntax.self),
              member.declName.baseName.text == "use",
              let base = member.base else {
            return false
        }
        if let baseRef = base.as(DeclReferenceExprSyntax.self) {
            return baseRef.baseName.text == "databases"
        }
        if let baseMember = base.as(MemberAccessExprSyntax.self) {
            return baseMember.declName.baseName.text == "databases"
        }
        return false
    }

    private static func isDatabaseConfigConstructorCall(_ node: FunctionCallExprSyntax) -> Bool {
        if let ref = node.calledExpression.as(DeclReferenceExprSyntax.self) {
            return dbConfigTypeNames.contains(ref.baseName.text)
        }
        if let member = node.calledExpression.as(MemberAccessExprSyntax.self) {
            if dbConfigTypeNames.contains(member.declName.baseName.text) {
                return true
            }
            if let baseRef = member.base?.as(DeclReferenceExprSyntax.self),
               dbConfigTypeNames.contains(baseRef.baseName.text) {
                return true
            }
        }
        return false
    }

    private final class DatabaseConfigDetectorVisitor: SyntaxVisitor {
        var detected = false

        override func visit(_ node: FunctionCallExprSyntax) -> SyntaxVisitorContinueKind {
            if detected { return .skipChildren }
            if isFluentDatabasesUseCall(node) || isDatabaseConfigConstructorCall(node) {
                detected = true
                return .skipChildren
            }
            return .visitChildren
        }
    }

    private struct ByteRange {
        let start: Int
        let end: Int
        let replacement: String
    }

    private final class SecretRedactionRangeCollector: SyntaxVisitor {
        var ranges: [ByteRange] = []
        private var insideSqlCallDepth = 0

        override func visit(_ node: FunctionCallExprSyntax) -> SyntaxVisitorContinueKind {
            if isFluentDatabasesUseCall(node) || isDatabaseConfigConstructorCall(node) {
                // Redact the ENTIRE argument list inside `(...)` while preserving exact newline count,
                // even when a syntax error leaves `rightParen` missing!
                if let left = node.leftParen {
                    let start = left.endPositionBeforeTrailingTrivia.utf8Offset
                    let end = node.rightParen?.positionAfterSkippingLeadingTrivia.utf8Offset
                        ?? node.endPositionBeforeTrailingTrivia.utf8Offset
                    if end > start {
                        ranges.append(ByteRange(start: start, end: end, replacement: ""))
                    }
                }
                if let trailing = node.trailingClosure {
                    walk(trailing)
                }
                for additional in node.additionalTrailingClosures {
                    walk(additional)
                }
                return .skipChildren
            }
            let isSqlApi = isRecognizedSwiftSqlCall(node)
            if isSqlApi {
                insideSqlCallDepth += 1
            }
            return .visitChildren
        }

        override func visitPost(_ node: FunctionCallExprSyntax) {
            if isRecognizedSwiftSqlCall(node), insideSqlCallDepth > 0 {
                insideSqlCallDepth -= 1
            }
        }

        override func visit(_ node: StringLiteralExprSyntax) -> SyntaxVisitorContinueKind {
            if insideSqlCallDepth > 0 {
                return .skipChildren
            }
            let start = node.positionAfterSkippingLeadingTrivia.utf8Offset
            let end = node.endPositionBeforeTrailingTrivia.utf8Offset
            if end > start {
                ranges.append(ByteRange(start: start, end: end, replacement: "\"\""))
            }
            return .skipChildren
        }

        override func visit(_ node: IntegerLiteralExprSyntax) -> SyntaxVisitorContinueKind {
            if insideSqlCallDepth > 0 {
                return .skipChildren
            }
            let start = node.positionAfterSkippingLeadingTrivia.utf8Offset
            let end = node.endPositionBeforeTrailingTrivia.utf8Offset
            if end > start {
                ranges.append(ByteRange(start: start, end: end, replacement: "0"))
            }
            return .skipChildren
        }

        override func visit(_ node: FloatLiteralExprSyntax) -> SyntaxVisitorContinueKind {
            if insideSqlCallDepth > 0 {
                return .skipChildren
            }
            let start = node.positionAfterSkippingLeadingTrivia.utf8Offset
            let end = node.endPositionBeforeTrailingTrivia.utf8Offset
            if end > start {
                ranges.append(ByteRange(start: start, end: end, replacement: "0.0"))
            }
            return .skipChildren
        }

        private func isRecognizedSwiftSqlCall(_ node: FunctionCallExprSyntax) -> Bool {
            if let ref = node.calledExpression.as(DeclReferenceExprSyntax.self) {
                return ref.baseName.text == "sqlite3_prepare_v2"
                    || ref.baseName.text == "executeQuery"
                    || ref.baseName.text == "executeUpdate"
            }
            if let member = node.calledExpression.as(MemberAccessExprSyntax.self) {
                let name = member.declName.baseName.text
                return ["execute", "fetchAll", "fetchOne", "fetchCursor", "executeQuery", "executeUpdate"].contains(name)
            }
            return false
        }
    }

    private static func applyLinePreservingRedactions(to text: String, ranges: [ByteRange]) -> String {
        guard !ranges.isEmpty else { return text }
        let utf8 = Array(text.utf8)
        let sorted = ranges.sorted { lhs, rhs in
            if lhs.start != rhs.start { return lhs.start < rhs.start }
            return lhs.end > rhs.end
        }
        // Filter out nested ranges already covered by an outer redaction range.
        var merged: [ByteRange] = []
        var cursor = 0
        for r in sorted {
            guard r.start >= cursor, r.end <= utf8.count else { continue }
            merged.append(r)
            cursor = r.end
        }

        var output: [UInt8] = []
        output.reserveCapacity(utf8.count)
        var pos = 0
        for r in merged {
            if r.start > pos {
                output.append(contentsOf: utf8[pos..<r.start])
            }
            output.append(contentsOf: r.replacement.utf8)
            // Preserve the exact number of newlines from the redacted span so line numbers never drift.
            let newlineCount = utf8[r.start..<r.end].reduce(0) { $0 + ($1 == 0x0A ? 1 : 0) }
            if newlineCount > 0 {
                output.append(contentsOf: repeatElement(UInt8(0x0A), count: newlineCount))
            }
            pos = r.end
        }
        if pos < utf8.count {
            output.append(contentsOf: utf8[pos..<utf8.count])
        }
        return String(decoding: output, as: UTF8.self)
    }

    private final class ConditionalCompilationFinder: SyntaxVisitor {
        var found = false
        override func visit(_ node: IfConfigDeclSyntax) -> SyntaxVisitorContinueKind {
            found = true
            return .skipChildren
        }
    }

    private static func containsConditionalCompilation(_ node: some SyntaxProtocol) -> Bool {
        let finder = ConditionalCompilationFinder(viewMode: .sourceAccurate)
        finder.walk(node)
        return finder.found
    }

    private static func unwrapParensAndTry(_ expr: ExprSyntax) -> ExprSyntax {
        var current = expr
        while true {
            if let tryExpr = current.as(TryExprSyntax.self) {
                current = tryExpr.expression
                continue
            }
            if let awaitExpr = current.as(AwaitExprSyntax.self) {
                current = awaitExpr.expression
                continue
            }
            if let tuple = current.as(TupleExprSyntax.self), tuple.elements.count == 1, let only = tuple.elements.first {
                current = only.expression
                continue
            }
            return current
        }
    }

    private static func staticStringLiteralValue(_ expr: ExprSyntax) -> String? {
        let unwrapped = unwrapParensAndTry(expr)
        guard let strExpr = unwrapped.as(StringLiteralExprSyntax.self) else { return nil }
        var result = ""
        for segment in strExpr.segments {
            guard let stringSegment = segment.as(StringSegmentSyntax.self) else {
                // String interpolation is dynamic, not a static literal.
                return nil
            }
            result += stringSegment.content.text
        }
        return result
    }

    // MARK: - Path, JSON & Validation Utilities

    private static func posixDirname(_ relativePath: String) -> String {
        let normalized = normalizeRelativePath(relativePath)
        guard let lastSlash = normalized.lastIndex(of: "/") else {
            return "."
        }
        let prefix = String(normalized[..<lastSlash])
        return prefix.isEmpty ? "." : prefix
    }

    private static func resolveBoundedRelativePath(baseDir: String, rawRelative: String) -> String? {
        let trimmed = rawRelative.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty,
              !trimmed.contains("\\"),
              !trimmed.hasPrefix("/"),
              trimmed.range(of: #"^[A-Za-z]:"#, options: .regularExpression) == nil,
              !trimmed.contains("://"),
              !trimmed.contains("@") else {
            return nil
        }
        let combined = baseDir == "." ? trimmed : "\(baseDir)/\(trimmed)"
        var stack: [String] = []
        for rawPart in combined.split(separator: "/", omittingEmptySubsequences: true) {
            let part = String(rawPart)
            if part == "." { continue }
            if part == ".." {
                if stack.isEmpty {
                    // Escapes repository root!
                    return nil
                }
                stack.removeLast()
            } else {
                stack.append(part)
            }
        }
        return stack.isEmpty ? "." : stack.joined(separator: "/")
    }

    private static func isWithinDirectory(_ path: String, directory: String) -> Bool {
        if directory == "." { return true }
        return path == directory || path.hasPrefix("\(directory)/")
    }

    private static func isPathUnderDirectory(_ filePath: String, directory: String) -> Bool {
        if directory == "." { return true }
        return filePath == directory || filePath.hasPrefix("\(directory)/")
    }

    private static func keysWithin(_ dict: [String: Any], allowed: Set<String>) -> Bool {
        dict.keys.allSatisfy { allowed.contains($0) }
    }

    private static func parseOptionalEngineFamily(_ value: Any?) -> String? {
        guard let value else { return "unknown" }
        guard let str = value as? String, ownershipIntentEngineFamilies.contains(str) else {
            return nil
        }
        return str
    }

    private static func parseOptionalMigrationSetId(_ value: Any?) -> String? {
        guard let value else { return "" }
        guard let str = value as? String,
              str.range(of: #"^[A-Za-z0-9._-]{1,128}$"#, options: .regularExpression) != nil else {
            return nil
        }
        return str
    }

    private static func deterministicMigrationSetId(ownerModule: String, scopeDirectory: String, basis: String) -> String {
        "sqlset-" + sha256Hex("sql-migration-set/v1|\(ownerModule)|\(scopeDirectory)|\(basis)", length: 24)
    }

    private static func isJsonNumberNotBool(_ value: Any?) -> Bool {
        guard let number = value as? NSNumber else { return false }
        return CFGetTypeID(number) != CFBooleanGetTypeID()
    }

    /// Detects duplicate keys within any JSON object before Foundation's JSONSerialization silently drops one.
    private static func hasDuplicateJsonKeys(_ text: String) -> Bool {
        let scalars = Array(text.unicodeScalars)
        var index = 0

        func skipWhitespace() {
            while index < scalars.count {
                let s = scalars[index]
                if s == " " || s == "\t" || s == "\n" || s == "\r" {
                    index += 1
                } else {
                    break
                }
            }
        }

        func readString() -> String? {
            guard index < scalars.count, scalars[index] == "\"" else { return nil }
            index += 1
            var result = ""
            while index < scalars.count {
                let s = scalars[index]
                if s == "\"" {
                    index += 1
                    return result
                }
                if s == "\\" {
                    index += 1
                    guard index < scalars.count else { return nil }
                    let esc = scalars[index]
                    index += 1
                    switch esc {
                    case "\"": result.append("\"")
                    case "\\": result.append("\\")
                    case "/": result.append("/")
                    case "b": result.append("\u{08}")
                    case "f": result.append("\u{0C}")
                    case "n": result.append("\n")
                    case "r": result.append("\r")
                    case "t": result.append("\t")
                    case "u":
                        guard index + 4 <= scalars.count else { return nil }
                        let hex = String(String.UnicodeScalarView(scalars[index..<(index + 4)]))
                        index += 4
                        if let code = UInt32(hex, radix: 16), let uni = UnicodeScalar(code) {
                            result.append(Character(uni))
                        } else {
                            return nil
                        }
                    default:
                        return nil
                    }
                    continue
                }
                result.append(Character(s))
                index += 1
            }
            return nil
        }

        func parseValue() -> Bool {
            skipWhitespace()
            guard index < scalars.count else { return false }
            let s = scalars[index]
            if s == "{" {
                index += 1
                skipWhitespace()
                var seenKeys: Set<String> = []
                if index < scalars.count, scalars[index] == "}" {
                    index += 1
                    return false
                }
                while index < scalars.count {
                    skipWhitespace()
                    guard let key = readString() else { return false }
                    if !seenKeys.insert(key).inserted {
                        return true // Duplicate key detected!
                    }
                    skipWhitespace()
                    guard index < scalars.count, scalars[index] == ":" else { return false }
                    index += 1
                    if parseValue() { return true }
                    skipWhitespace()
                    guard index < scalars.count else { return false }
                    if scalars[index] == "," {
                        index += 1
                    } else if scalars[index] == "}" {
                        index += 1
                        return false
                    } else {
                        return false
                    }
                }
                return false
            } else if s == "[" {
                index += 1
                skipWhitespace()
                if index < scalars.count, scalars[index] == "]" {
                    index += 1
                    return false
                }
                while index < scalars.count {
                    if parseValue() { return true }
                    skipWhitespace()
                    guard index < scalars.count else { return false }
                    if scalars[index] == "," {
                        index += 1
                    } else if scalars[index] == "]" {
                        index += 1
                        return false
                    } else {
                        return false
                    }
                }
                return false
            } else if s == "\"" {
                _ = readString()
                return false
            } else {
                while index < scalars.count {
                    let c = scalars[index]
                    if c == "," || c == "}" || c == "]" || c == " " || c == "\t" || c == "\n" || c == "\r" {
                        break
                    }
                    index += 1
                }
                return false
            }
        }

        return parseValue()
    }
}
