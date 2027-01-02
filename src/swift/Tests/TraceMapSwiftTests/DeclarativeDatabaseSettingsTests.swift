import Foundation
import XCTest
import TraceMapSwift

final class DeclarativeDatabaseSettingsTests: XCTestCase {
    func testVaporMultiTargetIsolationAndNeutralUnmappedSql() throws {
        let repo = try makeTempGitRepo(files: [
            "Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription

            let package = Package(
                name: "Fx14cVaporMonorepo",
                dependencies: [
                    .package(url: "https://github.com/vapor/vapor.git", from: "4.99.0"),
                    .package(url: "https://github.com/vapor/fluent.git", from: "4.9.0"),
                    .package(url: "https://github.com/vapor/fluent-postgres-driver.git", from: "2.8.0"),
                    .package(url: "https://github.com/vapor/fluent-mysql-driver.git", from: "4.4.0"),
                    .package(url: "https://github.com/vapor/fluent-sqlite-driver.git", from: "4.7.0")
                ],
                targets: [
                    .target(
                        name: "Orders",
                        dependencies: [
                            .product(name: "Vapor", package: "vapor"),
                            .product(name: "Fluent", package: "fluent"),
                            .product(name: "FluentPostgresDriver", package: "fluent-postgres-driver")
                        ]
                    ),
                    .target(
                        name: "Billing",
                        dependencies: [
                            .product(name: "Vapor", package: "vapor"),
                            .product(name: "Fluent", package: "fluent"),
                            .product(name: "FluentMySQLDriver", package: "fluent-mysql-driver")
                        ]
                    ),
                    .testTarget(
                        name: "OrdersTests",
                        dependencies: [
                            "Orders",
                            .product(name: "FluentSQLiteDriver", package: "fluent-sqlite-driver")
                        ]
                    )
                ]
            )
            """,
            "Sources/Orders/configure.swift": """
            import Vapor
            import Fluent
            import FluentPostgresDriver

            public func configureOrders(_ app: Application) throws {
                app.databases.use(
                    .postgres(
                        configuration: SQLPostgresConfiguration(
                            hostname: "orders-db.internal",
                            port: 5432,
                            username: "orders_user",
                            password: "ORDERS_PASS_NOT_A_SECRET_FIXTURE",
                            database: "orders"
                        )
                    ),
                    as: .psql
                )
            }
            """,
            "Sources/Orders/InlineSql.swift": """
            import SQLite3

            enum LocalCache {
                static func run(rawDb: OpaquePointer?) {
                    sqlite3_prepare_v2(rawDb, "DELETE FROM sessions WHERE expired = 1", -1, nil, nil)
                }
            }
            """,
            "Sources/Billing/configure.swift": """
            import Vapor
            import Fluent
            import FluentMySQLDriver

            public func configureBilling(_ app: Application) throws {
                app.databases.use(
                    .mysql(
                        configuration: MySQLConfiguration(
                            hostname: "billing-db.internal",
                            username: "billing_user",
                            password: "BILLING_PASS_NOT_A_SECRET_FIXTURE",
                            database: "billing"
                        )
                    ),
                    as: .mysql
                )
            }
            """,
            "Tests/OrdersTests/TestDatabase.swift": """
            import Vapor
            import Fluent
            import FluentSQLiteDriver

            func configureTestDb(_ app: Application) {
                app.databases.use(.sqlite(.memory), as: .sqlite)
            }
            """,
            "Migrations/orders/001_orders.sql": "CREATE TABLE orders (id INT PRIMARY KEY);\n",
            "Migrations/billing/001_billing.sql": "CREATE TABLE invoices (id INT PRIMARY KEY);\n",
            "Migrations/billing/001_billing.sql.tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "ownerProject": "../../Sources/Billing",
              "migrationSetId": "billing-core"
            }
            """,
            "Migrations/001_unmapped.sql": "CREATE TABLE neutral_migrations (id INT PRIMARY KEY);\n",
            "Sources/Orders/local_unmapped.sql": "SELECT id FROM orders;\n",
            "tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "mappings": [
                {
                  "ownerProject": "Sources/Orders",
                  "migrationSetId": "orders-core",
                  "sqlPaths": ["Migrations/orders/001_orders.sql"]
                }
              ]
            }
            """
        ])
        defer { try? FileManager.default.removeItem(at: repo.deletingLastPathComponent()) }

        let out = repo.deletingLastPathComponent().appendingPathComponent("out")
        let result = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: out))

        XCTAssertEqual(result.manifest.scannerVersion, "tracemap-swift/0.3.0")
        XCTAssertEqual(result.manifest.extractorVersions["swift-declarative-db-settings"], "0.1.0")

        let dbSettings = result.facts.filter { $0.factType == "DatabaseSettingDeclared" }
        XCTAssertEqual(dbSettings.count, 2, "only non-test production targets Orders and Billing should emit declarative settings")

        let ordersSetting = try XCTUnwrap(dbSettings.first { $0.properties["module"] == "Sources/Orders" })
        XCTAssertEqual(ordersSetting.ruleId, "swift.database.declarative-settings.v1")
        XCTAssertEqual(ordersSetting.evidenceTier, .tier2Structural)
        XCTAssertEqual(ordersSetting.projectPath, "Package.swift")
        XCTAssertEqual(ordersSetting.targetSymbol, "postgresql")
        XCTAssertEqual(ordersSetting.contractElement, "fluent.databases.psql")
        XCTAssertNil(ordersSetting.evidence.snippetHash)
        XCTAssertEqual(ordersSetting.evidence.extractorId, "swift-declarative-db-settings")
        XCTAssertEqual(ordersSetting.properties["adapter"], "swift")
        XCTAssertEqual(ordersSetting.properties["module"], "Sources/Orders")
        XCTAssertEqual(ordersSetting.properties["modulePath"], "Package.swift")
        XCTAssertEqual(ordersSetting.properties["targetName"], "Orders")
        XCTAssertEqual(ordersSetting.properties["packageName"], "Fx14cVaporMonorepo")
        XCTAssertEqual(ordersSetting.properties["scope"], "target")
        XCTAssertEqual(ordersSetting.properties["configurationKey"], "fluent.databases.psql")
        XCTAssertEqual(ordersSetting.properties["providerToken"], "postgres")
        XCTAssertEqual(ordersSetting.properties["providerFamily"], "postgresql")
        XCTAssertEqual(ordersSetting.properties["settingSource"], "vapor-fluent")
        XCTAssertEqual(ordersSetting.properties["runtimeUseProven"], "false")
        XCTAssertEqual(ordersSetting.properties["useProven"], "false")
        XCTAssertEqual(ordersSetting.properties["parserSwitchAllowed"], "false")

        let billingSetting = try XCTUnwrap(dbSettings.first { $0.properties["module"] == "Sources/Billing" })
        XCTAssertEqual(billingSetting.properties["providerToken"], "mysql")
        XCTAssertEqual(billingSetting.properties["providerFamily"], "mysql")
        XCTAssertEqual(billingSetting.properties["configurationKey"], "fluent.databases.mysql")

        let sqlResources = result.facts.filter { $0.factType == "SqlResourceDeclared" }
        XCTAssertEqual(sqlResources.count, 4)

        let ordersSql = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "Migrations/orders/001_orders.sql" })
        XCTAssertEqual(ordersSql.ruleId, "swift.database.sql-resource.v1")
        XCTAssertEqual(ordersSql.evidenceTier, .tier2Structural)
        XCTAssertEqual(ordersSql.projectPath, "Package.swift")
        XCTAssertEqual(ordersSql.targetSymbol, "postgresql")
        XCTAssertEqual(ordersSql.contractElement, "orders-core")
        XCTAssertEqual(ordersSql.properties["adapter"], "swift")
        XCTAssertEqual(ordersSql.properties["ownershipStatus"], "owned")
        XCTAssertEqual(ordersSql.properties["ownershipBasis"], "explicit-sql-ownership-manifest")
        XCTAssertEqual(ordersSql.properties["migrationSetId"], "orders-core")
        XCTAssertEqual(ordersSql.properties["module"], "Sources/Orders")
        XCTAssertEqual(ordersSql.properties["modulePath"], "Package.swift")
        XCTAssertEqual(ordersSql.properties["scope"], "target")
        XCTAssertEqual(ordersSql.properties["configuredFamily"], "postgresql")
        XCTAssertEqual(ordersSql.properties["configuredFamilySource"], "vapor-fluent")
        XCTAssertEqual(ordersSql.properties["configuredSettingKey"], "fluent.databases.psql")
        XCTAssertEqual(ordersSql.properties["configuredSettingStatus"], "resolved")
        XCTAssertEqual(ordersSql.properties["dependencyHintFamily"], "postgresql")
        XCTAssertEqual(ordersSql.properties["dependencyHintStatus"], "resolved")
        XCTAssertEqual(ordersSql.properties["dependencyHintPackages"], "FluentPostgresDriver")
        XCTAssertEqual(ordersSql.properties["resolvedProviderFamily"], "postgresql")
        XCTAssertEqual(ordersSql.properties["resolvedProviderBasis"], "declarative-database-setting")
        XCTAssertEqual(ordersSql.properties["lowerLayerDisagreement"], "false")
        XCTAssertEqual(ordersSql.properties["runtimeUseProven"], "false")
        XCTAssertEqual(ordersSql.properties["useProven"], "false")
        XCTAssertEqual(ordersSql.properties["parserSwitchAllowed"], "false")

        let billingSql = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "Migrations/billing/001_billing.sql" })
        XCTAssertEqual(billingSql.evidenceTier, .tier2Structural)
        XCTAssertEqual(billingSql.properties["ownershipStatus"], "owned")
        XCTAssertEqual(billingSql.properties["ownershipBasis"], "explicit-sql-ownership-sidecar")
        XCTAssertEqual(billingSql.properties["resolvedProviderFamily"], "mysql")
        XCTAssertEqual(billingSql.properties["dependencyHintPackages"], "FluentMySQLDriver")

        // #1024 preservation: unmapped Vapor SQL stays neutral even inside target directories!
        for unmappedPath in ["Migrations/001_unmapped.sql", "Sources/Orders/local_unmapped.sql"] {
            let unmapped = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == unmappedPath })
            XCTAssertEqual(unmapped.evidenceTier, .tier4Unknown)
            XCTAssertEqual(unmapped.targetSymbol, "unknown")
            XCTAssertEqual(unmapped.properties["ownershipStatus"], "unowned")
            XCTAssertEqual(unmapped.properties["resolvedProviderFamily"], "unknown")
            XCTAssertEqual(unmapped.properties["configuredFamily"], "unknown")
            XCTAssertEqual(unmapped.properties["dependencyHintFamily"], "unknown")
            XCTAssertEqual(unmapped.properties["scope"], "unowned")
            XCTAssertTrue(result.facts.contains {
                $0.factType == "AnalysisGap"
                    && $0.ruleId == "swift.database.declarative-settings.gap.v1"
                    && $0.evidence.filePath == unmappedPath
                    && $0.properties["gapKind"] == "unowned-sql-resource"
            })
        }

        // #1024 inline sqlite3_prepare_v2 remains intact!
        XCTAssertTrue(result.facts.contains {
            $0.factType == "SqlTextUsed"
                && $0.ruleId == "swift.storage.sqlite.sql.v1"
                && $0.properties["frameworkFamily"] == "sqlite"
                && $0.properties["engineEvidence"] == "identified-api-site"
        })

        // Verify SQLite persists project_path for owned declarative DB facts (facts.ndjson <-> index.sqlite parity).
        let dbPath = out.appendingPathComponent("index.sqlite").path
        let sqliteProjectPath = try runSqlite(dbPath, "select project_path from facts where fact_id = '\(ordersSql.factId)';")
        XCTAssertEqual(sqliteProjectPath, "Package.swift")
    }

    func testSingleTargetPackageOwnershipTargetDepHintOnlyAndMultiTargetPackageFailClosed() throws {
        let repo = try makeTempGitRepo(files: [
            // 1. Single-target package with target-scoped PostgresNIO + FluentPostgresDriver (same-family dedup) and NO Fluent use() call
            "Services/DepOnly/Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription
            let package = Package(
                name: "DepOnly",
                targets: [
                    .executableTarget(
                        name: "App",
                        dependencies: [
                            .product(name: "FluentPostgresDriver", package: "fluent-postgres-driver"),
                            .product(name: "PostgresNIO", package: "postgres-nio")
                        ]
                    ),
                    .testTarget(
                        name: "AppTests",
                        dependencies: [
                            "App",
                            .product(name: "FluentSQLiteDriver", package: "fluent-sqlite-driver")
                        ]
                    )
                ]
            )
            """,
            "Services/DepOnly/Sources/App/main.swift": "import FluentPostgresDriver\nprint(\"ok\")\n",
            "Services/DepOnly/sql/001.sql": "CREATE TABLE a (id INT);\n",
            "Services/DepOnly/sql/001.sql.tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "ownerProject": "../Package.swift",
              "migrationSetId": "deponly-set"
            }
            """,

            // 2. Package-level .package(url: ...fluent-postgres-driver...) ONLY — NO target-level driver dependency!
            "Services/PkgLevelOnly/Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription
            let package = Package(
                name: "PkgLevelOnly",
                dependencies: [
                    .package(url: "https://github.com/vapor/fluent-postgres-driver.git", from: "2.8.0")
                ],
                targets: [
                    .executableTarget(name: "App", dependencies: [])
                ]
            )
            """,
            "Services/PkgLevelOnly/Sources/App/main.swift": "import FluentPostgresDriver\n",
            "Services/PkgLevelOnly/sql/001.sql": "CREATE TABLE b (id INT);\n",
            "Services/PkgLevelOnly/sql/001.sql.tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "ownerProject": "../Package.swift",
              "migrationSetId": "pkgonly-set"
            }
            """,

            // 3. Multi-target package where ownership targets Package.swift instead of a specific target -> fails closed!
            "Services/MultiTarget/Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription
            let package = Package(
                name: "MultiTarget",
                targets: [
                    .target(name: "Orders", dependencies: [.product(name: "FluentPostgresDriver", package: "fluent-postgres-driver")]),
                    .target(name: "Billing", dependencies: [])
                ]
            )
            """,
            "Services/MultiTarget/Sources/Orders/configure.swift": """
            func configure(_ app: Application) {
                app.databases.use(.postgres(configuration: cfg), as: .psql)
            }
            """,
            "Services/MultiTarget/Sources/Billing/main.swift": "struct Billing {}\n",
            "Services/MultiTarget/sql/001.sql": "CREATE TABLE c (id INT);\n",
            "Services/MultiTarget/sql/001.sql.tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "ownerProject": "../Package.swift",
              "migrationSetId": "multitarget-pkg-set"
            }
            """
        ])
        defer { try? FileManager.default.removeItem(at: repo.deletingLastPathComponent()) }

        let out = repo.deletingLastPathComponent().appendingPathComponent("out")
        let result = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: out))
        let sqlResources = result.facts.filter { $0.factType == "SqlResourceDeclared" }

        // 1. Single-target package resolves via target-scoped dependency hint (testTarget SQLite isolated!)
        let depOnly = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "Services/DepOnly/sql/001.sql" })
        XCTAssertEqual(depOnly.evidenceTier, .tier2Structural)
        XCTAssertEqual(depOnly.properties["scope"], "package")
        XCTAssertEqual(depOnly.properties["configuredFamily"], "unknown")
        XCTAssertEqual(depOnly.properties["dependencyHintFamily"], "postgresql")
        XCTAssertEqual(depOnly.properties["dependencyHintPackages"], "FluentPostgresDriver,PostgresNIO")
        XCTAssertEqual(depOnly.properties["resolvedProviderFamily"], "postgresql")
        XCTAssertEqual(depOnly.properties["resolvedProviderBasis"], "scoped-dependency-hint")

        // 2. Package-level .package(...) alone NEVER establishes a target or SQL provider!
        let pkgOnly = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "Services/PkgLevelOnly/sql/001.sql" })
        XCTAssertEqual(pkgOnly.evidenceTier, .tier4Unknown)
        XCTAssertEqual(pkgOnly.properties["ownershipStatus"], "owned")
        XCTAssertEqual(pkgOnly.properties["dependencyHintFamily"], "unknown")
        XCTAssertEqual(pkgOnly.properties["resolvedProviderFamily"], "unknown")
        XCTAssertEqual(pkgOnly.properties["resolvedProviderBasis"], "unknown")

        // 3. Multi-target package without target-specific ownership fails closed (no Orders->Billing bleed!)
        let multiPkg = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "Services/MultiTarget/sql/001.sql" })
        XCTAssertEqual(multiPkg.evidenceTier, .tier4Unknown)
        XCTAssertEqual(multiPkg.properties["ownershipStatus"], "owned")
        XCTAssertEqual(multiPkg.properties["resolvedProviderFamily"], "unknown")
        XCTAssertEqual(multiPkg.properties["resolvedProviderBasis"], "conflicting-inference")
    }

    func testAllAllowlistedFluentDialectsDynamicConditionalAndConflictFailClosed() throws {
        let repo = try makeTempGitRepo(files: [
            "Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription
            let package = Package(
                name: "DialectsAndConflicts",
                targets: [
                    .target(name: "PgTarget", dependencies: [.product(name: "FluentPostgresDriver", package: "p")]),
                    .target(name: "MySqlTarget", dependencies: [.product(name: "MySQLNIO", package: "m")]),
                    .target(name: "SqliteTarget", dependencies: [.product(name: "SQLiteNIO", package: "s")]),
                    .target(name: "MongoTarget", dependencies: [.product(name: "FluentMongoDriver", package: "g")]),
                    .target(name: "ConditionalTarget"),
                    .target(name: "DynamicTarget"),
                    .target(name: "ConflictingSettingsTarget"),
                    .target(name: "MultiAliasTarget"),
                    .target(name: "SettingDepConflictTarget", dependencies: [.product(name: "FluentMySQLDriver", package: "m")]),
                    .target(name: "DualDriverTarget", dependencies: [
                        .product(name: "FluentPostgresDriver", package: "p"),
                        .product(name: "FluentMySQLDriver", package: "m")
                    ]),
                    .target(name: "GuardedDepTarget", dependencies: [
                        .product(name: "FluentPostgresDriver", package: "p", condition: .when(platforms: [.linux]))
                    ])
                ]
            )
            """,
            "Sources/PgTarget/configure.swift": "func c(_ app: Application) throws { try app.databases.use(DatabaseConfigurationFactory.postgres(configuration: cfg)) }\n",
            "Sources/MySqlTarget/configure.swift": "func c(_ app: Application) { app.databases.use(.mysql(configuration: cfg), as: .mysql) }\n",
            "Sources/SqliteTarget/configure.swift": "func c(_ app: Application) { app.databases.use(.sqlite(.file(\"db.sqlite\")), as: .sqlite) }\n",
            "Sources/MongoTarget/configure.swift": "func c(_ app: Application) throws { try app.databases.use(.mongo(connectionString: \"mongodb://u:s@h/d\"), as: .mongo) }\n",
            "Sources/ConditionalTarget/configure.swift": """
            func c(_ app: Application, usePg: Bool) {
                #if DEBUG
                app.databases.use(.sqlite(.memory), as: .sqlite)
                #endif
                if usePg {
                    app.databases.use(.postgres(configuration: cfg), as: .psql)
                }
            }
            """,
            "Sources/DynamicTarget/configure.swift": """
            func c(_ app: Application, flag: Bool) {
                app.databases.use(makeFactory())
                app.databases.use(flag ? .postgres(configuration: cfg) : .mysql(configuration: cfg))
            }
            """,
            "Sources/ConflictingSettingsTarget/configure.swift": """
            func c(_ app: Application) {
                app.databases.use(.postgres(configuration: cfg), as: .psql)
                app.databases.use(.mysql(configuration: cfg), as: .mysql)
            }
            """,
            "Sources/MultiAliasTarget/configure.swift": """
            func c(_ app: Application) {
                app.databases.use(.postgres(configuration: cfg1), as: .psql)
                app.databases.use(.postgres(configuration: cfg2), as: .default)
            }
            """,
            "Sources/SettingDepConflictTarget/configure.swift": """
            func c(_ app: Application) {
                app.databases.use(.postgres(configuration: cfg), as: .psql)
            }
            """,
            "Sources/DualDriverTarget/main.swift": "struct Dual {}\n",
            "Sources/GuardedDepTarget/main.swift": "struct Guarded {}\n",
            "sql/conditional.sql": "CREATE TABLE t1 (id INT);\n",
            "sql/dynamic.sql": "CREATE TABLE t2 (id INT);\n",
            "sql/conflict_settings.sql": "CREATE TABLE t3 (id INT);\n",
            "sql/multi_alias.sql": "CREATE TABLE t4 (id INT);\n",
            "sql/setting_dep_conflict.sql": "CREATE TABLE t5 (id INT);\n",
            "sql/dual_driver.sql": "CREATE TABLE t6 (id INT);\n",
            "sql/guarded_dep.sql": "CREATE TABLE t7 (id INT);\n",
            "tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "mappings": [
                { "ownerProject": "Sources/ConditionalTarget", "sqlPaths": ["sql/conditional.sql"] },
                { "ownerProject": "Sources/DynamicTarget", "sqlPaths": ["sql/dynamic.sql"] },
                { "ownerProject": "Sources/ConflictingSettingsTarget", "sqlPaths": ["sql/conflict_settings.sql"] },
                { "ownerProject": "Sources/MultiAliasTarget", "sqlPaths": ["sql/multi_alias.sql"] },
                { "ownerProject": "Sources/SettingDepConflictTarget", "sqlPaths": ["sql/setting_dep_conflict.sql"] },
                { "ownerProject": "Sources/DualDriverTarget", "sqlPaths": ["sql/dual_driver.sql"] },
                { "ownerProject": "Sources/GuardedDepTarget", "sqlPaths": ["sql/guarded_dep.sql"] }
              ]
            }
            """
        ])
        defer { try? FileManager.default.removeItem(at: repo.deletingLastPathComponent()) }

        let out = repo.deletingLastPathComponent().appendingPathComponent("out")
        let result = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: out))

        let dbSettings = result.facts.filter { $0.factType == "DatabaseSettingDeclared" }
        let declaredByTarget = Dictionary(uniqueKeysWithValues: dbSettings.compactMap { fact -> (String, (String, String, String))? in
            guard let target = fact.properties["targetName"],
                  ["PgTarget", "MySqlTarget", "SqliteTarget", "MongoTarget"].contains(target),
                  let token = fact.properties["providerToken"],
                  let family = fact.properties["providerFamily"],
                  let key = fact.properties["configurationKey"] else { return nil }
            return (target, (token, family, key))
        })
        XCTAssertEqual(declaredByTarget["PgTarget"]?.0, "postgres")
        XCTAssertEqual(declaredByTarget["PgTarget"]?.1, "postgresql")
        XCTAssertEqual(declaredByTarget["PgTarget"]?.2, "fluent.databases.default")
        XCTAssertEqual(declaredByTarget["MySqlTarget"]?.0, "mysql")
        XCTAssertEqual(declaredByTarget["MySqlTarget"]?.1, "mysql")
        XCTAssertEqual(declaredByTarget["SqliteTarget"]?.0, "sqlite")
        XCTAssertEqual(declaredByTarget["SqliteTarget"]?.1, "sqlite")
        XCTAssertEqual(declaredByTarget["MongoTarget"]?.0, "mongo")
        XCTAssertEqual(declaredByTarget["MongoTarget"]?.1, "mongodb")

        // ConditionalTarget must NOT emit unconditional DatabaseSettingDeclared
        XCTAssertFalse(dbSettings.contains { $0.properties["targetName"] == "ConditionalTarget" })

        let gaps = result.facts.filter { $0.factType == "AnalysisGap" && $0.ruleId == "swift.database.declarative-settings.gap.v1" }
        let gapKinds = Set(gaps.compactMap { $0.properties["gapKind"] })
        XCTAssertTrue(gapKinds.contains("dynamic-database-setting"))
        XCTAssertTrue(gapKinds.contains("conflicting-database-settings"))
        XCTAssertTrue(gapKinds.contains("multiple-database-datasources"))
        XCTAssertTrue(gapKinds.contains("database-setting-dependency-conflict"))
        XCTAssertTrue(gapKinds.contains("conflicting-database-dependencies"))

        // Every single ambiguous / dynamic / conditional / conflicting target fails closed on its SQL resource!
        let sqlResources = result.facts.filter { $0.factType == "SqlResourceDeclared" }
        for path in [
            "sql/conditional.sql",
            "sql/dynamic.sql",
            "sql/conflict_settings.sql",
            "sql/multi_alias.sql",
            "sql/setting_dep_conflict.sql",
            "sql/dual_driver.sql",
            "sql/guarded_dep.sql"
        ] {
            let res = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == path }, "missing \(path)")
            XCTAssertEqual(res.evidenceTier, .tier4Unknown, "\(path) must fail closed to Tier4Unknown")
            XCTAssertEqual(res.properties["resolvedProviderFamily"], "unknown", "\(path) must stay unknown")
            XCTAssertEqual(res.properties["resolvedProviderBasis"], "conflicting-inference", "\(path) must mark conflicting-inference")
        }
    }

    func testExplicitOwnershipPrecedenceDisagreementInvalidFailClosedAndErrorIsolation() throws {
        let repo = try makeTempGitRepo(files: [
            "Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription
            let package = Package(
                name: "OwnershipPrecedence",
                targets: [
                    .target(name: "Orders", dependencies: [.product(name: "FluentPostgresDriver", package: "p")]),
                    .target(name: "Billing", dependencies: [.product(name: "FluentMySQLDriver", package: "m")]),
                    .testTarget(name: "OrdersTests", dependencies: ["Orders"])
                ]
            )
            """,
            "Sources/Orders/configure.swift": "func c(_ app: Application) { app.databases.use(.postgres(configuration: cfg), as: .psql) }\n",
            "Sources/Billing/configure.swift": "func c(_ app: Application) { app.databases.use(.mysql(configuration: cfg), as: .mysql) }\n",
            // 1. Valid explicit intent overriding lower layer (mysql vs Orders postgres)
            "sql/intent_override.sql": "CREATE TABLE a (id INT);\n",
            "sql/intent_override.sql.tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "ownerProject": "../Sources/Orders",
              "migrationSetId": "override-set",
              "engineFamily": "mysql"
            }
            """,
            // 2. Invalid explicit engineFamily sidecar -> fails closed, no fallthrough, never echoes bogus token!
            "sql/invalid_sidecar.sql": "CREATE TABLE b (id INT);\n",
            "sql/invalid_sidecar.sql.tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "ownerProject": "../Sources/Orders",
              "engineFamily": "BOGUS_SECRET_ENGINE_1031"
            }
            """,
            // 3. Duplicate JSON keys in sidecar -> fails closed!
            "sql/dup_keys.sql": "CREATE TABLE c (id INT);\n",
            "sql/dup_keys.sql.tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "ownerProject": "../Sources/Orders",
              "engineFamily": "postgresql",
              "engineFamily": "mysql"
            }
            """,
            // 4. Competing ownership (Orders and Billing both claim competing.sql)
            "sql/competing.sql": "CREATE TABLE d (id INT);\n",
            // 5. Valid entry alongside stray invalid entries in root manifest (per-entry error isolation!)
            "sql/valid_sibling.sql": "CREATE TABLE e (id INT);\n",
            // 6. Test target ownership attempt -> rejected!
            "sql/test_owned.sql": "CREATE TABLE f (id INT);\n",
            // 7. Corrupt whole manifest in subdirectory -> fails closed across subdir!
            "corrupt/001.sql": "CREATE TABLE g (id INT);\n",
            "corrupt/tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v999",
              "mappings": []
            }
            """,
            "tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "mappings": [
                null,
                { "ownerProject": "Sources/Orders" },
                { "ownerProject": "Tests/OrdersTests", "sqlPaths": ["sql/test_owned.sql"] },
                { "ownerProject": "../outside/Package.swift", "sqlPaths": ["sql/test_owned.sql"] },
                { "ownerProject": "Sources/Orders", "sqlPaths": ["sql/competing.sql"] },
                { "ownerProject": "Sources/Billing", "sqlPaths": ["sql/competing.sql"] },
                { "ownerProject": "Sources/Orders", "migrationSetId": "valid-orders", "sqlPaths": ["sql/valid_sibling.sql"] },
                { "ownerProject": "Sources/Orders", "sqlPaths": ["sql/invalid_sidecar.sql"] }
              ]
            }
            """
        ])
        defer { try? FileManager.default.removeItem(at: repo.deletingLastPathComponent()) }

        let out = repo.deletingLastPathComponent().appendingPathComponent("out")
        let result = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: out))
        let sqlResources = result.facts.filter { $0.factType == "SqlResourceDeclared" }
        let gaps = result.facts.filter { $0.factType == "AnalysisGap" && $0.ruleId == "swift.database.declarative-settings.gap.v1" }

        // 1. Explicit intent wins + records lowerLayerDisagreement + emits disagreement gap
        let overrideRes = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "sql/intent_override.sql" })
        XCTAssertEqual(overrideRes.evidenceTier, .tier2Structural)
        XCTAssertEqual(overrideRes.properties["resolvedProviderFamily"], "mysql")
        XCTAssertEqual(overrideRes.properties["resolvedProviderBasis"], "explicit-sql-ownership-intent")
        XCTAssertEqual(overrideRes.properties["lowerLayerDisagreement"], "true")
        XCTAssertTrue(gaps.contains {
            $0.evidence.filePath == "sql/intent_override.sql"
                && $0.properties["gapKind"] == "sql-attribution-intent-lower-layer-disagreement"
                && $0.properties["explicitIntentEngine"] == "mysql"
                && $0.properties["observedConfiguredFamilies"] == "postgresql"
        })

        // 2. Invalid sidecar prevents fallthrough EVEN THOUGH root manifest also mapped sql/invalid_sidecar.sql to Orders!
        let invalidSidecar = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "sql/invalid_sidecar.sql" })
        XCTAssertEqual(invalidSidecar.evidenceTier, .tier4Unknown)
        XCTAssertEqual(invalidSidecar.properties["resolvedProviderFamily"], "unknown")
        XCTAssertEqual(invalidSidecar.properties["resolvedProviderBasis"], "invalid-explicit-intent")
        let factsText = try String(contentsOf: out.appendingPathComponent("facts.ndjson"), encoding: .utf8)
        XCTAssertFalse(factsText.contains("BOGUS_SECRET_ENGINE_1031"))

        // 3. Duplicate JSON keys fail closed!
        let dupKeys = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "sql/dup_keys.sql" })
        XCTAssertEqual(dupKeys.evidenceTier, .tier4Unknown)
        XCTAssertEqual(dupKeys.properties["resolvedProviderBasis"], "invalid-explicit-intent")

        // 4. Competing ownership
        let competing = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "sql/competing.sql" })
        XCTAssertEqual(competing.evidenceTier, .tier4Unknown)
        XCTAssertEqual(competing.properties["ownershipStatus"], "competing")
        XCTAssertEqual(competing.properties["resolvedProviderBasis"], "conflicting-inference")
        XCTAssertTrue(gaps.contains { $0.evidence.filePath == "sql/competing.sql" && $0.properties["gapKind"] == "competing-sql-ownership" })

        // 5. Per-entry error isolation: valid sibling mapping stays fully resolved!
        let validSibling = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "sql/valid_sibling.sql" })
        XCTAssertEqual(validSibling.evidenceTier, .tier2Structural)
        XCTAssertEqual(validSibling.properties["ownershipStatus"], "owned")
        XCTAssertEqual(validSibling.properties["resolvedProviderFamily"], "postgresql")

        // 6. Test target ownership rejected -> unowned / invalid-explicit-intent
        let testOwned = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "sql/test_owned.sql" })
        XCTAssertEqual(testOwned.evidenceTier, .tier4Unknown)
        XCTAssertEqual(testOwned.properties["ownershipStatus"], "unowned")
        XCTAssertEqual(testOwned.properties["resolvedProviderBasis"], "invalid-explicit-intent")

        // 7. Corrupt whole manifest fails closed across its directory scope
        let corruptSql = try XCTUnwrap(sqlResources.first { $0.evidence.filePath == "corrupt/001.sql" })
        XCTAssertEqual(corruptSql.evidenceTier, .tier4Unknown)
        XCTAssertEqual(corruptSql.properties["resolvedProviderBasis"], "invalid-explicit-intent")
    }

    func testStrictSentinelSecretAbsenceAndSecretRotationInvariance() throws {
        let passAlpha = "TOP_SECRET_SWIFT_1031"
        let hostAlpha = "secret-host.internal"
        let urlAlpha = "postgres://admin:\(passAlpha)@\(hostAlpha):5432/prod"
        let rejectedFactorySecret = "secretFactoryToken1031"
        let aliasSecret = "ALIAS_SECRET_SWIFT_1031"
        let varSecret = "LOCAL_VAR_SECRET_SWIFT_1031"
        let commentSecret = "COMMENT_SECRET_SWIFT_1031"
        let sqlCommentSecret = "SQL_COMMENT_SECRET_SWIFT_1031"

        func makeConfig(pass: String, host: String, port: Int, comment: String, varVal: String, dialect: String, extraArg: String = "") -> String {
            """
            import Vapor
            import Fluent
            import FluentPostgresDriver

            // \(comment)
            public func configure(_ app: Application) throws {
                let dbUrl = "\(varVal)"
                let dbPort = \(port)
                app.databases.use(
                    .\(dialect)(
                        configuration: SQLPostgresConfiguration(
                            hostname: "\(host)",
                            port: dbPort,
                            username: "admin",
                            password: "\(pass)",
                            database: "prod"\(extraArg)
                        )
                    ),
                    as: .psql
                )
                try routes(app)
            }

            func routes(_ app: Application) throws {}
            """
        }

        let repo = try makeTempGitRepo(files: [
            "Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription

            let package = Package(
                name: "SecretSafeVapor",
                targets: [
                    .executableTarget(
                        name: "App",
                        dependencies: [
                            .product(name: "FluentPostgresDriver", package: "fluent-postgres-driver")
                        ]
                    )
                ]
            )
            """,
            "Sources/App/configure.swift": makeConfig(
                pass: passAlpha,
                host: hostAlpha,
                port: 5432,
                comment: commentSecret,
                varVal: varSecret,
                dialect: "postgres"
            ),
            "Sources/App/other_config.swift": """
            import Vapor
            import Fluent

            func badConfig(_ app: Application) throws {
                try app.databases.use(
                    .\(rejectedFactorySecret)(url: "\(urlAlpha)"),
                    as: .init("\(aliasSecret)")
                )
            }
            """,
            "Migrations/001.sql": "-- \(sqlCommentSecret)\nCREATE TABLE items (id INT PRIMARY KEY);\n"
        ])
        defer { try? FileManager.default.removeItem(at: repo.deletingLastPathComponent()) }

        let outAlpha = repo.deletingLastPathComponent().appendingPathComponent("out-alpha")
        let alpha = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: outAlpha))

        // 1. Sentinel absence across ALL artifacts (manifest, facts, report, log, SQLite dump & raw bytes)
        let sentinels = [
            passAlpha,
            hostAlpha,
            urlAlpha,
            rejectedFactorySecret,
            aliasSecret,
            varSecret,
            commentSecret,
            sqlCommentSecret
        ]
        var digests: [String] = []
        for s in sentinels {
            let full = sha256(s)
            digests.append(full)
            digests.append(String(full.prefix(32)))
            digests.append(String(full.prefix(24)))
            digests.append(String(full.prefix(16)))
        }

        let artifactFiles = ["scan-manifest.json", "facts.ndjson", "report.md", "logs/analyzer.log"]
        var outputs: [String] = try artifactFiles.map {
            try String(contentsOf: outAlpha.appendingPathComponent($0), encoding: .utf8)
        }
        let sqliteBytes = try Data(contentsOf: outAlpha.appendingPathComponent("index.sqlite"))
        outputs.append(String(data: sqliteBytes, encoding: .isoLatin1) ?? "")

        for content in outputs {
            for sentinel in sentinels {
                XCTAssertFalse(content.contains(sentinel), "Artifact leaked sentinel: \(sentinel)")
            }
            for digest in digests {
                XCTAssertFalse(content.contains(digest), "Artifact leaked secret-derived digest: \(digest)")
            }
        }

        // Verify sizeBytes is redacted for secret-bearing Swift DB config files
        let configureInventory = try XCTUnwrap(alpha.facts.first {
            $0.factType == "FileInventoried" && $0.evidence.filePath == "Sources/App/configure.swift"
        })
        XCTAssertEqual(configureInventory.properties["sizeBytesRedacted"], "true")
        XCTAssertNil(configureInventory.properties["sizeBytes"])

        // 2. Secret-rotation invariance: rotate secrets, port, comment, and extra credential args with DIFFERENT lengths!
        let passBeta = "ROTATED_MUCH_LONGER_SECRET_SWIFT_999999999999"
        let hostBeta = "rotated-secret-host-production.internal"
        let varBeta = "ROTATED_MUCH_LONGER_LOCAL_VAR_SECRET_9999999999"
        let commentBeta = "MUCH_LONGER_ROTATED_COMMENT_SECRET_999999999999"

        try makeConfig(
            pass: passBeta,
            host: hostBeta,
            port: 15432,
            comment: commentBeta,
            varVal: varBeta,
            dialect: "postgres",
            extraArg: ", tls: .disable"
        ).write(to: repo.appendingPathComponent("Sources/App/configure.swift"), atomically: true, encoding: .utf8)

        let outBeta = repo.deletingLastPathComponent().appendingPathComponent("out-beta")
        let beta = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: outBeta))

        XCTAssertEqual(beta.manifest.sourceSnapshotDigest, alpha.manifest.sourceSnapshotDigest)
        XCTAssertEqual(beta.manifest.scanId, alpha.manifest.scanId)
        XCTAssertEqual(
            try String(contentsOf: outBeta.appendingPathComponent("facts.ndjson"), encoding: .utf8),
            try String(contentsOf: outAlpha.appendingPathComponent("facts.ndjson"), encoding: .utf8)
        )
        XCTAssertEqual(
            try String(contentsOf: outBeta.appendingPathComponent("report.md"), encoding: .utf8),
            try String(contentsOf: outAlpha.appendingPathComponent("report.md"), encoding: .utf8)
        )
        XCTAssertEqual(
            try String(contentsOf: outBeta.appendingPathComponent("logs/analyzer.log"), encoding: .utf8),
            try String(contentsOf: outAlpha.appendingPathComponent("logs/analyzer.log"), encoding: .utf8)
        )

        // 3. Changing a non-secret declarative dialect MUST update sourceSnapshotDigest and scanId!
        try makeConfig(
            pass: passBeta,
            host: hostBeta,
            port: 15432,
            comment: commentBeta,
            varVal: varBeta,
            dialect: "mysql"
        ).write(to: repo.appendingPathComponent("Sources/App/configure.swift"), atomically: true, encoding: .utf8)

        let outChanged = repo.deletingLastPathComponent().appendingPathComponent("out-changed")
        let changed = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: outChanged))
        XCTAssertNotEqual(changed.manifest.sourceSnapshotDigest, alpha.manifest.sourceSnapshotDigest)
        XCTAssertNotEqual(changed.manifest.scanId, alpha.manifest.scanId)
    }

    func testParseErrorDowngradeDeterminismAndLegacyNonDatabaseCompatibility() throws {
        // 1. Damaged Swift config file emits swift-config-parse-error, downgrades recovered setting to Tier3,
        //    and repeated clean scans produce byte-identical facts.ndjson and report.md!
        let brokenRepo = try makeTempGitRepo(files: [
            "Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription
            let package = Package(name: "Broken", targets: [.executableTarget(name: "App")])
            """,
            "Sources/App/configure.swift": """
            func configure(_ app: Application) {
                app.databases.use(.postgres(configuration: cfg), as: .psql)
                let broken =
            }
            """
        ])
        defer { try? FileManager.default.removeItem(at: brokenRepo.deletingLastPathComponent()) }

        let out1 = brokenRepo.deletingLastPathComponent().appendingPathComponent("out1")
        let out2 = brokenRepo.deletingLastPathComponent().appendingPathComponent("out2")
        let first = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: brokenRepo, outputPath: out1))
        let second = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: brokenRepo, outputPath: out2))

        let recovered = try XCTUnwrap(first.facts.first { $0.factType == "DatabaseSettingDeclared" })
        XCTAssertEqual(recovered.evidenceTier, .tier3SyntaxOrTextual)
        XCTAssertTrue(first.facts.contains {
            $0.factType == "AnalysisGap"
                && $0.ruleId == "swift.database.declarative-settings.gap.v1"
                && $0.properties["gapKind"] == "swift-config-parse-error"
        })
        XCTAssertEqual(first.manifest.scanId, second.manifest.scanId)
        XCTAssertEqual(first.manifest.sourceSnapshotDigest, second.manifest.sourceSnapshotDigest)
        XCTAssertEqual(
            try String(contentsOf: out1.appendingPathComponent("facts.ndjson"), encoding: .utf8),
            try String(contentsOf: out2.appendingPathComponent("facts.ndjson"), encoding: .utf8)
        )
        XCTAssertEqual(
            try String(contentsOf: out1.appendingPathComponent("report.md"), encoding: .utf8),
            try String(contentsOf: out2.appendingPathComponent("report.md"), encoding: .utf8)
        )

        // 2. Legacy non-database Swift repo (samples/swift-package-basic) emits ZERO declarative DB facts or gaps!
        var root = URL(fileURLWithPath: #filePath)
        for _ in 0..<5 { root.deleteLastPathComponent() }
        let sampleBasic = root.appendingPathComponent("samples/swift-package-basic")
        let sampleOut = FileManager.default.temporaryDirectory.appendingPathComponent("tracemap-swift-basic-compat-\(UUID().uuidString)")
        defer { try? FileManager.default.removeItem(at: sampleOut) }

        let basicResult = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: sampleBasic, outputPath: sampleOut))
        XCTAssertFalse(basicResult.facts.contains { $0.factType == "DatabaseSettingDeclared" })
        XCTAssertFalse(basicResult.facts.contains { $0.factType == "SqlResourceDeclared" })
        XCTAssertFalse(basicResult.facts.contains { $0.ruleId == "swift.database.declarative-settings.gap.v1" })
        XCTAssertNil(basicResult.manifest.extractorVersions["swift-declarative-db-settings"])
    }

    func testExcludedNestedPackageFailsClosedWithoutClimbingToAncestor() throws {
        let repo = try makeTempGitRepo(files: [
            "Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription
            let package = Package(
                name: "RootPkg",
                targets: [
                    .target(name: "RootApp", dependencies: [.product(name: "FluentPostgresDriver", package: "p")])
                ]
            )
            """,
            "Sources/RootApp/main.swift": "struct Root {}\n",
            "Nested/Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription
            let package = Package(
                name: "NestedPkg",
                targets: [
                    .target(name: "NestedApp", dependencies: [.product(name: "FluentMySQLDriver", package: "m")])
                ]
            )
            """,
            "Nested/Sources/NestedApp/configure.swift": "func c(_ app: Application) { app.databases.use(.mysql(configuration: cfg), as: .mysql) }\n"
        ])
        defer { try? FileManager.default.removeItem(at: repo.deletingLastPathComponent()) }

        let out = repo.deletingLastPathComponent().appendingPathComponent("out")
        let result = try SwiftScanEngine.scan(options: SwiftScanOptions(
            repoPath: repo,
            outputPath: out,
            excludeGlobs: ["Nested/Package.swift"]
        ))

        let nestedSetting = try XCTUnwrap(result.facts.first {
            $0.factType == "DatabaseSettingDeclared" && $0.evidence.filePath == "Nested/Sources/NestedApp/configure.swift"
        })
        XCTAssertEqual(nestedSetting.properties["modulePath"], "", "excluded nested Package.swift must not climb to ancestor Package.swift")
        XCTAssertEqual(nestedSetting.properties["scope"], "repository")
    }

    func testMultilineChainedDatabasesUseRedactsSecretsPreservesInlineSqlDigestSensitivityAndFailsClosedOnMultipleCustomAliases() throws {
        // Regression matrix covering:
        // 1. Multiline/comment-separated `app.databases\n    .use(.postgres(url: ...))` with no *Configuration constructor
        // 2. Preserved inline `sqlite3_prepare_v2` SQL literal changes MUST update sourceSnapshotDigest & scanId
        //    while rotating the adjacent database URL secret leaves them byte-identical
        // 3. Multiple custom DatabaseID aliases (`as: .init("primary")` and `as: .init("analytics")`)
        //    MUST fail closed as `multiple-database-datasources` without leaking custom ID strings
        let urlAlpha = "postgres://u1:MULTILINE_SECRET_ALPHA_1031@multiline-host-a.internal:5432/db"
        let urlBeta = "postgres://u2:MUCH_LONGER_MULTILINE_SECRET_BETA_999999@multiline-host-b.internal:6432/db_prod"
        let customPrimarySecret = "CUSTOM_ID_PRIMARY_SECRET_1031"
        let customAnalyticsSecret = "CUSTOM_ID_ANALYTICS_SECRET_1031"

        func makeMultilineConfig(url: String, inlineSql: String) -> String {
            """
            import Vapor
            import Fluent
            import SQLite3

            public func configure(_ app: Application, rawDb: OpaquePointer?) throws {
                try app.databases
                    /* formatting comment between member and use */
                    .use(
                        .postgres(url: "\(url)"),
                        as: .psql
                    )
                sqlite3_prepare_v2(rawDb, "\(inlineSql)", -1, nil, nil)
            }
            """
        }

        let repo = try makeTempGitRepo(files: [
            "Package.swift": """
            // swift-tools-version: 6.0
            import PackageDescription
            let package = Package(
                name: "ReviewRegressions",
                targets: [
                    .target(name: "MultilineApp", dependencies: [.product(name: "FluentPostgresDriver", package: "p")]),
                    .target(name: "MultiCustomAlias", dependencies: [.product(name: "FluentPostgresDriver", package: "p")])
                ]
            )
            """,
            "Sources/MultilineApp/configure.swift": makeMultilineConfig(
                url: urlAlpha,
                inlineSql: "SELECT id FROM users"
            ),
            "Sources/MultiCustomAlias/configure.swift": """
            import Vapor
            import Fluent

            public func configureCustom(_ app: Application) throws {
                try app.databases
                    .use(.postgres(url: "\(urlAlpha)"), as: .init("\(customPrimarySecret)"))
                try app.databases
                    .use(.postgres(url: "\(urlAlpha)"), as: .init("\(customAnalyticsSecret)"))
            }
            """,
            "sql/multiline.sql": "CREATE TABLE users (id INT);\n",
            "sql/multi_custom.sql": "CREATE TABLE events (id INT);\n",
            "tracemap-sql-ownership.json": """
            {
              "schemaVersion": "sql-ownership/v1",
              "mappings": [
                { "ownerProject": "Sources/MultilineApp", "migrationSetId": "multiline-set", "sqlPaths": ["sql/multiline.sql"] },
                { "ownerProject": "Sources/MultiCustomAlias", "migrationSetId": "custom-set", "sqlPaths": ["sql/multi_custom.sql"] }
              ]
            }
            """
        ])
        defer { try? FileManager.default.removeItem(at: repo.deletingLastPathComponent()) }

        let outAlpha = repo.deletingLastPathComponent().appendingPathComponent("out-alpha")
        let alpha = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: outAlpha))

        // 1. Multiline `app.databases\n .use(...)` must be extracted, secret-redacted, and attributed!
        let multilineSetting = try XCTUnwrap(alpha.facts.first {
            $0.factType == "DatabaseSettingDeclared" && $0.properties["targetName"] == "MultilineApp"
        })
        XCTAssertEqual(multilineSetting.properties["providerToken"], "postgres")
        XCTAssertEqual(multilineSetting.properties["providerFamily"], "postgresql")

        let multilineInventory = try XCTUnwrap(alpha.facts.first {
            $0.factType == "FileInventoried" && $0.evidence.filePath == "Sources/MultilineApp/configure.swift"
        })
        XCTAssertEqual(multilineInventory.properties["sizeBytesRedacted"], "true")
        XCTAssertNil(multilineInventory.properties["sizeBytes"])

        let multilineSql = try XCTUnwrap(alpha.facts.first {
            $0.factType == "SqlResourceDeclared" && $0.evidence.filePath == "sql/multiline.sql"
        })
        XCTAssertEqual(multilineSql.evidenceTier, .tier2Structural)
        XCTAssertEqual(multilineSql.properties["resolvedProviderFamily"], "postgresql")

        // Verify ZERO secret leakage (multiline URL AND custom DatabaseID strings)
        let alphaArtifacts = try ["scan-manifest.json", "facts.ndjson", "report.md", "logs/analyzer.log"].map {
            try String(contentsOf: outAlpha.appendingPathComponent($0), encoding: .utf8)
        }
        for content in alphaArtifacts {
            for secret in [urlAlpha, "MULTILINE_SECRET_ALPHA_1031", "multiline-host-a.internal", customPrimarySecret, customAnalyticsSecret] {
                XCTAssertFalse(content.contains(secret), "Leaked secret: \(secret)")
            }
        }

        // 3. Multiple custom DatabaseID aliases MUST emit multiple-database-datasources and fail closed!
        XCTAssertTrue(alpha.facts.contains {
            $0.factType == "AnalysisGap"
                && $0.ruleId == "swift.database.declarative-settings.gap.v1"
                && $0.properties["targetName"] == "MultiCustomAlias"
                && $0.properties["gapKind"] == "multiple-database-datasources"
                && $0.properties["datasourceCount"] == "2"
        })
        let multiCustomSql = try XCTUnwrap(alpha.facts.first {
            $0.factType == "SqlResourceDeclared" && $0.evidence.filePath == "sql/multi_custom.sql"
        })
        XCTAssertEqual(multiCustomSql.evidenceTier, .tier4Unknown)
        XCTAssertEqual(multiCustomSql.properties["resolvedProviderFamily"], "unknown")
        XCTAssertEqual(multiCustomSql.properties["resolvedProviderBasis"], "conflicting-inference")

        // 2a. Rotating ONLY the multiline URL secret leaves sourceSnapshotDigest, scanId, and facts byte-identical!
        try makeMultilineConfig(url: urlBeta, inlineSql: "SELECT id FROM users")
            .write(to: repo.appendingPathComponent("Sources/MultilineApp/configure.swift"), atomically: true, encoding: .utf8)
        let outBeta = repo.deletingLastPathComponent().appendingPathComponent("out-beta")
        let beta = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: outBeta))
        XCTAssertEqual(beta.manifest.sourceSnapshotDigest, alpha.manifest.sourceSnapshotDigest)
        XCTAssertEqual(beta.manifest.scanId, alpha.manifest.scanId)
        XCTAssertEqual(
            try String(contentsOf: outBeta.appendingPathComponent("facts.ndjson"), encoding: .utf8),
            try String(contentsOf: outAlpha.appendingPathComponent("facts.ndjson"), encoding: .utf8)
        )

        // 2b. Mutating the preserved inline `sqlite3_prepare_v2` SQL literal MUST update sourceSnapshotDigest & scanId!
        try makeMultilineConfig(url: urlBeta, inlineSql: "SELECT id FROM orders")
            .write(to: repo.appendingPathComponent("Sources/MultilineApp/configure.swift"), atomically: true, encoding: .utf8)
        let outSqlChanged = repo.deletingLastPathComponent().appendingPathComponent("out-sql-changed")
        let sqlChanged = try SwiftScanEngine.scan(options: SwiftScanOptions(repoPath: repo, outputPath: outSqlChanged))
        XCTAssertNotEqual(sqlChanged.manifest.sourceSnapshotDigest, alpha.manifest.sourceSnapshotDigest)
        XCTAssertNotEqual(sqlChanged.manifest.scanId, alpha.manifest.scanId)
        XCTAssertTrue(sqlChanged.facts.contains {
            $0.factType == "QueryPatternDetected"
                && $0.evidence.filePath == "Sources/MultilineApp/configure.swift"
                && $0.properties["tableName"] == "orders"
        })
    }

    private func makeTempGitRepo(files: [String: String]) throws -> URL {
        let base = FileManager.default.temporaryDirectory.appendingPathComponent("tracemap-swift-fx14c-\(UUID().uuidString)")
        let repo = base.appendingPathComponent("repo")
        try FileManager.default.createDirectory(at: repo, withIntermediateDirectories: true)
        for (rel, content) in files {
            let url = repo.appendingPathComponent(rel)
            try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try content.write(to: url, atomically: true, encoding: .utf8)
        }
        try runGit(repo, ["init"])
        try runGit(repo, ["config", "user.email", "swift-fx14c@example.invalid"])
        try runGit(repo, ["config", "user.name", "TraceMap Swift Test"])
        try runGit(repo, ["add", "."])
        try runGit(repo, ["commit", "-m", "fx14c-fixture"])
        return repo
    }

    private func runGit(_ repo: URL, _ args: [String]) throws {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/git")
        process.arguments = ["-C", repo.path] + args
        let err = Pipe()
        process.standardOutput = Pipe()
        process.standardError = err
        try process.run()
        process.waitUntilExit()
        if process.terminationStatus != 0 {
            let msg = String(decoding: err.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
            XCTFail("git \(args) failed: \(msg)")
        }
    }

    private func runSqlite(_ dbPath: String, _ sql: String) throws -> String {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/sqlite3")
        process.arguments = [dbPath, sql]
        let stdout = Pipe()
        process.standardOutput = stdout
        process.standardError = Pipe()
        try process.run()
        process.waitUntilExit()
        return String(decoding: stdout.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private func sha256(_ value: String) -> String {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/shasum")
        process.arguments = ["-a", "256"]
        let stdin = Pipe()
        let stdout = Pipe()
        process.standardInput = stdin
        process.standardOutput = stdout
        try? process.run()
        stdin.fileHandleForWriting.write(Data(value.utf8))
        try? stdin.fileHandleForWriting.close()
        process.waitUntilExit()
        let output = String(decoding: stdout.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
        return String(output.prefix(64))
    }
}
