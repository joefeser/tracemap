package com.tracemap.jvm;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import com.tracemap.jvm.model.CodeFact;
import com.tracemap.jvm.model.EvidenceTiers;
import com.tracemap.jvm.model.FactTypes;
import com.tracemap.jvm.model.RuleIds;
import com.tracemap.jvm.model.ScanOptions;
import com.tracemap.jvm.model.ScanResult;
import com.tracemap.jvm.model.ScannerVersions;
import com.tracemap.jvm.scan.ScanEngine;
import com.tracemap.jvm.util.Hashes;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.sql.DriverManager;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.TimeUnit;
import java.util.stream.Collectors;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

final class DeclarativeDatabaseSettingsTest {
    @TempDir
    Path temp;

    @Test
    void fx13ModuleLocalDriverDialectAndMavenScopingIsolateModulesAndUnmappedSql() throws Exception {
        Path repo = createGitRepo(Map.ofEntries(
            Map.entry("pom.xml", """
                <project xmlns="http://maven.apache.org/POM/4.0.0">
                  <modelVersion>4.0.0</modelVersion>
                  <groupId>com.example</groupId>
                  <artifactId>fx13-root</artifactId>
                  <version>1.0.0</version>
                  <packaging>pom</packaging>
                  <modules>
                    <module>orders</module>
                    <module>billing</module>
                  </modules>
                  <dependencyManagement>
                    <dependencies>
                      <dependency>
                        <groupId>org.postgresql</groupId>
                        <artifactId>postgresql</artifactId>
                        <version>42.7.3</version>
                      </dependency>
                      <dependency>
                        <groupId>com.mysql</groupId>
                        <artifactId>mysql-connector-j</artifactId>
                        <version>8.4.0</version>
                      </dependency>
                    </dependencies>
                  </dependencyManagement>
                  <build>
                    <plugins>
                      <plugin>
                        <groupId>org.flywaydb</groupId>
                        <artifactId>flyway-maven-plugin</artifactId>
                        <dependencies>
                          <dependency>
                            <groupId>org.xerial</groupId>
                            <artifactId>sqlite-jdbc</artifactId>
                            <version>3.46.0.0</version>
                          </dependency>
                        </dependencies>
                      </plugin>
                    </plugins>
                  </build>
                  <profiles>
                    <profile>
                      <id>mssql-profile</id>
                      <dependencies>
                        <dependency>
                          <groupId>com.microsoft.sqlserver</groupId>
                          <artifactId>mssql-jdbc</artifactId>
                          <version>12.6.0.jre11</version>
                        </dependency>
                      </dependencies>
                    </profile>
                  </profiles>
                </project>
                """),
            Map.entry("orders/pom.xml", """
                <project xmlns="http://maven.apache.org/POM/4.0.0">
                  <modelVersion>4.0.0</modelVersion>
                  <parent>
                    <groupId>com.example</groupId>
                    <artifactId>fx13-root</artifactId>
                    <version>1.0.0</version>
                  </parent>
                  <artifactId>orders</artifactId>
                  <dependencies>
                    <dependency>
                      <groupId>org.postgresql</groupId>
                      <artifactId>postgresql</artifactId>
                    </dependency>
                    <dependency>
                      <groupId>com.mysql</groupId>
                      <artifactId>mysql-connector-j</artifactId>
                      <scope>test</scope>
                    </dependency>
                    <dependency>
                      <groupId>org.xerial</groupId>
                      <artifactId>sqlite-jdbc</artifactId>
                      <optional>true</optional>
                    </dependency>
                    <dependency>
                      <groupId>org.hibernate.orm</groupId>
                      <artifactId>hibernate-core</artifactId>
                      <version>6.5.2.Final</version>
                    </dependency>
                  </dependencies>
                </project>
                """),
            Map.entry("orders/src/main/resources/application.properties", """
                # spring.datasource.driver-class-name=com.mysql.cj.jdbc.Driver
                spring.datasource.driver-class-name=org.postgresql.Driver
                spring.jpa.database-platform=org.hibernate.dialect.PostgreSQLDialect
                spring.datasource.url=jdbc:postgresql://orders-db.internal:5432/orders
                """),
            Map.entry("orders/src/test/resources/application.properties", """
                spring.datasource.driver-class-name=com.mysql.cj.jdbc.Driver
                spring.datasource.password=TEST_RES_SECRET_1031
                """),
            Map.entry("orders/src/main/resources/db/migration/V1__init.sql",
                "CREATE TABLE orders (id BIGINT PRIMARY KEY);\n"),
            Map.entry("orders/src/main/resources/db/unmapped_in_orders.sql",
                "SELECT id FROM orders;\n"),
            Map.entry("billing/pom.xml", """
                <project xmlns="http://maven.apache.org/POM/4.0.0">
                  <modelVersion>4.0.0</modelVersion>
                  <parent>
                    <groupId>com.example</groupId>
                    <artifactId>fx13-root</artifactId>
                    <version>1.0.0</version>
                  </parent>
                  <artifactId>billing</artifactId>
                  <dependencies>
                    <dependency>
                      <groupId>com.mysql</groupId>
                      <artifactId>mysql-connector-j</artifactId>
                    </dependency>
                  </dependencies>
                </project>
                """),
            Map.entry("billing/src/main/resources/application.yml", """
                spring:
                  datasource:
                    driver-class-name: com.mysql.cj.jdbc.Driver
                """),
            Map.entry("billing/src/main/resources/db/V1__billing.sql",
                "CREATE TABLE invoices (id BIGINT PRIMARY KEY);\n"),
            Map.entry("sql/standalone_unmapped.sql", "SELECT 1;\n"),
            Map.entry("tracemap-sql-ownership.json", """
                {
                  "schemaVersion": "sql-ownership/v1",
                  "mappings": [
                    {
                      "ownerProject": "orders/pom.xml",
                      "migrationSetId": "orders-flyway",
                      "sqlPaths": ["orders/src/main/resources/db/migration/V1__init.sql"]
                    }
                  ]
                }
                """)
        ));

        Path out = temp.resolve("fx13-out");
        ScanResult result = scan(repo, out);

        assertEquals(ScannerVersions.TRACEMAP_JVM, result.manifest().scannerVersion());
        assertNotEquals("tracemap-jvm-mvp", result.manifest().scannerVersion());

        List<CodeFact> dbSettings = result.facts().stream()
            .filter(f -> FactTypes.DATABASE_SETTING_DECLARED.equals(f.factType()))
            .toList();
        assertEquals(3, dbSettings.size(), "Expected 2 settings in orders + 1 in billing (test resources isolated)");

        CodeFact ordersDriver = dbSettings.stream()
            .filter(f -> "orders".equals(f.properties().get("module"))
                && "spring.datasource.driver-class-name".equals(f.properties().get("configurationKey")))
            .findFirst()
            .orElseThrow();
        assertEquals(RuleIds.DECLARATIVE_DB_SETTINGS, ordersDriver.ruleId());
        assertEquals(EvidenceTiers.TIER2_STRUCTURAL, ordersDriver.evidenceTier());
        assertEquals("orders/pom.xml", ordersDriver.projectPath());
        assertEquals("postgresql", ordersDriver.targetSymbol());
        assertEquals("spring.datasource.driver-class-name", ordersDriver.contractElement());
        assertEquals("orders/src/main/resources/application.properties", ordersDriver.evidence().filePath());
        assertEquals(2, ordersDriver.evidence().startLine());
        assertEquals(2, ordersDriver.evidence().endLine());
        assertNull(ordersDriver.evidence().snippetHash());
        assertEquals("jvm", ordersDriver.properties().get("adapter"));
        assertEquals("orders", ordersDriver.properties().get("module"));
        assertEquals("orders/pom.xml", ordersDriver.properties().get("modulePath"));
        assertEquals("module", ordersDriver.properties().get("scope"));
        assertEquals("org.postgresql.Driver", ordersDriver.properties().get("providerToken"));
        assertEquals("postgresql", ordersDriver.properties().get("providerFamily"));
        assertEquals("jvm-properties", ordersDriver.properties().get("settingSource"));
        assertEquals("false", ordersDriver.properties().get("runtimeUseProven"));
        assertEquals("false", ordersDriver.properties().get("useProven"));
        assertEquals("false", ordersDriver.properties().get("parserSwitchAllowed"));
        assertNotNull(ordersDriver.properties().get("limitations"));

        // Test resources MUST NOT emit production DatabaseSettingDeclared or cause conflict.
        assertFalse(dbSettings.stream().anyMatch(f -> f.evidence().filePath().contains("src/test/")));
        assertFalse(result.facts().stream().anyMatch(f ->
            FactTypes.ANALYSIS_GAP.equals(f.factType())
                && ("conflicting-database-settings".equals(f.properties().get("gapKind"))
                    || "database-setting-dependency-conflict".equals(f.properties().get("gapKind"))
                    || "conflicting-database-dependencies".equals(f.properties().get("gapKind")))));

        List<CodeFact> sqlResources = result.facts().stream()
            .filter(f -> FactTypes.SQL_RESOURCE_DECLARED.equals(f.factType()))
            .toList();
        assertEquals(4, sqlResources.size());

        CodeFact linkedOrdersSql = sqlResources.stream()
            .filter(f -> "orders/src/main/resources/db/migration/V1__init.sql".equals(f.evidence().filePath()))
            .findFirst()
            .orElseThrow();
        assertEquals(RuleIds.DATABASE_SQL_RESOURCE, linkedOrdersSql.ruleId());
        assertEquals(EvidenceTiers.TIER2_STRUCTURAL, linkedOrdersSql.evidenceTier());
        assertEquals("orders/pom.xml", linkedOrdersSql.projectPath());
        assertEquals("postgresql", linkedOrdersSql.targetSymbol());
        assertEquals("orders-flyway", linkedOrdersSql.contractElement());
        assertNull(linkedOrdersSql.evidence().snippetHash());
        assertEquals("jvm", linkedOrdersSql.properties().get("adapter"));
        assertEquals("owned", linkedOrdersSql.properties().get("ownershipStatus"));
        assertEquals("explicit-sql-ownership-manifest", linkedOrdersSql.properties().get("ownershipBasis"));
        assertEquals("orders-flyway", linkedOrdersSql.properties().get("migrationSetId"));
        assertEquals("unknown", linkedOrdersSql.properties().get("explicitIntentEngine"));
        assertEquals("postgresql", linkedOrdersSql.properties().get("configuredFamily"));
        assertEquals("resolved", linkedOrdersSql.properties().get("configuredSettingStatus"));
        assertEquals("postgresql", linkedOrdersSql.properties().get("dependencyHintFamily"));
        assertEquals("resolved", linkedOrdersSql.properties().get("dependencyHintStatus"));
        assertEquals("org.postgresql:postgresql", linkedOrdersSql.properties().get("dependencyHintPackages"));
        assertEquals("false", linkedOrdersSql.properties().get("lowerLayerDisagreement"));
        assertEquals("postgresql", linkedOrdersSql.properties().get("resolvedProviderFamily"));
        assertEquals("declarative-database-setting", linkedOrdersSql.properties().get("resolvedProviderBasis"));
        assertEquals("false", linkedOrdersSql.properties().get("runtimeUseProven"));
        assertEquals("false", linkedOrdersSql.properties().get("useProven"));
        assertEquals("false", linkedOrdersSql.properties().get("parserSwitchAllowed"));

        for (String unmapped : List.of(
            "orders/src/main/resources/db/unmapped_in_orders.sql",
            "billing/src/main/resources/db/V1__billing.sql",
            "sql/standalone_unmapped.sql")) {
            CodeFact res = sqlResources.stream()
                .filter(f -> unmapped.equals(f.evidence().filePath()))
                .findFirst()
                .orElseThrow();
            assertEquals(EvidenceTiers.TIER4_UNKNOWN, res.evidenceTier());
            assertNull(res.projectPath());
            assertEquals("unknown", res.targetSymbol());
            assertEquals("unowned", res.properties().get("ownershipStatus"));
            assertEquals("unknown", res.properties().get("configuredFamily"));
            assertEquals("unknown", res.properties().get("dependencyHintFamily"));
            assertEquals("unknown", res.properties().get("resolvedProviderFamily"));
            assertEquals("false", res.properties().get("runtimeUseProven"));
            assertEquals("false", res.properties().get("useProven"));
        }

        // Test resource secret sentinel MUST NOT appear anywhere.
        assertFalse(Files.readString(out.resolve("facts.ndjson")).contains("TEST_RES_SECRET_1031"));
        assertFalse(Files.readString(out.resolve("facts.ndjson")).contains(Hashes.sha256("TEST_RES_SECRET_1031", 32)));
    }

    @Test
    void extractsAllowlistedDriversAndDialectsAcrossPropertiesYamlPersistenceXmlHibernateCfgAndGradle() throws Exception {
        Path repo = createGitRepo(Map.ofEntries(
            Map.entry("mod-pg-quarkus/pom.xml", pom("mod-pg-quarkus", "org.postgresql", "postgresql")),
            Map.entry("mod-pg-quarkus/src/main/resources/application.properties",
                "quarkus.datasource.db-kind=postgresql\n"),

            Map.entry("mod-mariadb-yaml/pom.xml", pom("mod-mariadb-yaml", "org.mariadb.jdbc", "mariadb-java-client")),
            Map.entry("mod-mariadb-yaml/src/main/resources/application.yaml", """
                spring:
                  datasource:
                    driverClassName: org.mariadb.jdbc.Driver
                  jpa:
                    properties:
                      hibernate.dialect: org.hibernate.dialect.MariaDBDialect
                """),

            Map.entry("mod-mssql-jpa/pom.xml", pom("mod-mssql-jpa", "com.microsoft.sqlserver", "mssql-jdbc")),
            Map.entry("mod-mssql-jpa/src/main/resources/META-INF/persistence.xml", """
                <persistence xmlns="https://jakarta.ee/xml/ns/persistence" version="3.0">
                  <persistence-unit name="mssqlUnit">
                    <properties>
                      <property name="jakarta.persistence.jdbc.driver" value="com.microsoft.sqlserver.jdbc.SQLServerDriver"/>
                      <property name="hibernate.dialect" value="org.hibernate.dialect.SQLServerDialect"/>
                    </properties>
                  </persistence-unit>
                </persistence>
                """),

            Map.entry("mod-oracle-hibernate/pom.xml", pom("mod-oracle-hibernate", "com.oracle.database.jdbc", "ojdbc11")),
            Map.entry("mod-oracle-hibernate/src/main/resources/hibernate.cfg.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <!DOCTYPE hibernate-configuration PUBLIC
                  "-//Hibernate/Hibernate Configuration DTD 3.0//EN"
                  "http://www.hibernate.org/dtd/hibernate-configuration-3.0.dtd">
                <hibernate-configuration>
                  <session-factory>
                    <property name="hibernate.connection.driver_class">oracle.jdbc.OracleDriver</property>
                    <property name="hibernate.dialect">org.hibernate.dialect.OracleDialect</property>
                  </session-factory>
                </hibernate-configuration>
                """),

            Map.entry("mod-sqlite-gradle/build.gradle", """
                plugins { id 'java' }
                dependencies {
                    implementation 'org.xerial:sqlite-jdbc:3.46.0.0'
                    testImplementation 'com.mysql:mysql-connector-j:8.4.0'
                }
                """),
            Map.entry("mod-sqlite-gradle/src/main/resources/application.properties", """
                spring.datasource.driver-class-name=org.sqlite.JDBC
                spring.jpa.properties.hibernate.dialect=org.hibernate.community.dialect.SQLiteDialect
                """),
            Map.entry("mod-sqlite-gradle/db/001.sql", "CREATE TABLE items (id INTEGER PRIMARY KEY);\n"),
            Map.entry("mod-sqlite-gradle/db/001.sql.tracemap-sql-ownership.json", """
                {
                  "schemaVersion": "sql-ownership/v1",
                  "ownerProject": "../build.gradle",
                  "migrationSetId": "sqlite-gradle-set"
                }
                """),

            Map.entry("mod-kts-gradle/build.gradle.kts", "plugins { java }\n"),
            Map.entry("mod-kts-gradle/src/main/resources/application.properties",
                "spring.datasource.driver-class-name=org.postgresql.Driver\n"),
            Map.entry("mod-kts-gradle/db/001.sql", "CREATE TABLE kts_items (id BIGINT PRIMARY KEY);\n"),
            Map.entry("mod-kts-gradle/db/001.sql.tracemap-sql-ownership.json", """
                {
                  "schemaVersion": "sql-ownership/v1",
                  "ownerProject": "../build.gradle.kts",
                  "migrationSetId": "kts-gradle-set"
                }
                """)
        ));

        ScanResult result = scan(repo, temp.resolve("formats-out"));
        List<CodeFact> settings = result.facts().stream()
            .filter(f -> FactTypes.DATABASE_SETTING_DECLARED.equals(f.factType()))
            .toList();

        Map<String, Set<String>> familiesByModule = settings.stream()
            .collect(Collectors.groupingBy(
                f -> f.properties().get("module"),
                Collectors.mapping(f -> f.properties().get("providerFamily"), Collectors.toSet())));

        assertEquals(Set.of("postgresql"), familiesByModule.get("mod-pg-quarkus"));
        assertEquals(Set.of("mysql"), familiesByModule.get("mod-mariadb-yaml"));
        assertEquals(Set.of("sqlserver"), familiesByModule.get("mod-mssql-jpa"));
        assertEquals(Set.of("oracle"), familiesByModule.get("mod-oracle-hibernate"));
        assertEquals(Set.of("sqlite"), familiesByModule.get("mod-sqlite-gradle"));
        assertEquals(Set.of("postgresql"), familiesByModule.get("mod-kts-gradle"));

        CodeFact gradleSql = result.facts().stream()
            .filter(f -> FactTypes.SQL_RESOURCE_DECLARED.equals(f.factType())
                && "mod-sqlite-gradle/db/001.sql".equals(f.evidence().filePath()))
            .findFirst()
            .orElseThrow();
        assertEquals(EvidenceTiers.TIER2_STRUCTURAL, gradleSql.evidenceTier());
        assertEquals("sqlite", gradleSql.properties().get("resolvedProviderFamily"));
        assertEquals("sqlite", gradleSql.properties().get("dependencyHintFamily"));
        assertEquals("org.xerial:sqlite-jdbc", gradleSql.properties().get("dependencyHintPackages"));
        assertEquals("declarative-database-setting", gradleSql.properties().get("resolvedProviderBasis"));

        CodeFact ktsSql = sqlResource(result, "mod-kts-gradle/db/001.sql");
        assertEquals(EvidenceTiers.TIER2_STRUCTURAL, ktsSql.evidenceTier());
        assertEquals("postgresql", ktsSql.properties().get("resolvedProviderFamily"));
        assertEquals("mod-kts-gradle/build.gradle.kts", ktsSql.properties().get("modulePath"));
    }

    @Test
    void failsClosedOnDynamicPlaceholdersProfileConfigsMultiDocYamlUnsupportedTokensAndMultiDatasource() throws Exception {
        Path repo = createGitRepo(Map.ofEntries(
            Map.entry("mod-dyn-env/pom.xml", pom("mod-dyn-env")),
            Map.entry("mod-dyn-env/src/main/resources/application.properties",
                "spring.datasource.driver-class-name=${DB_DRIVER:org.postgresql.Driver}\n"),

            Map.entry("mod-unsupported/pom.xml", pom("mod-unsupported")),
            Map.entry("mod-unsupported/src/main/resources/application.properties",
                "spring.datasource.driver-class-name=com.evil.CustomUnsupportedDriver\n"),

            Map.entry("mod-profile-file/pom.xml", pom("mod-profile-file")),
            Map.entry("mod-profile-file/src/main/resources/application.properties",
                "spring.datasource.driver-class-name=org.postgresql.Driver\n"),
            Map.entry("mod-profile-file/src/main/resources/application-prod.properties",
                "spring.datasource.driver-class-name=com.mysql.cj.jdbc.Driver\n"),
            Map.entry("mod-profile-file/sql/001.sql", "CREATE TABLE t (id INT);\n"),
            Map.entry("mod-profile-file/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"prof-set"}
                """),

            Map.entry("mod-quarkus-profile/pom.xml", pom("mod-quarkus-profile")),
            Map.entry("mod-quarkus-profile/src/main/resources/application.properties",
                "%prod.quarkus.datasource.db-kind=postgresql\n"),

            Map.entry("mod-multidoc-yaml/pom.xml", pom("mod-multidoc-yaml")),
            Map.entry("mod-multidoc-yaml/src/main/resources/application.yml", """
                spring:
                  datasource:
                    driver-class-name: org.postgresql.Driver
                ---
                spring:
                  config:
                    activate:
                      on-profile: mysql
                  datasource:
                    driver-class-name: com.mysql.cj.jdbc.Driver
                """),
            Map.entry("mod-multidoc-yaml/sql/001.sql", "CREATE TABLE y (id INT);\n"),
            Map.entry("mod-multidoc-yaml/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"yaml-set"}
                """),

            Map.entry("mod-dup-key/pom.xml", pom("mod-dup-key")),
            Map.entry("mod-dup-key/src/main/resources/application.properties", """
                spring.datasource.driver-class-name=org.postgresql.Driver
                spring.datasource.driver-class-name=org.postgresql.Driver
                """),

            Map.entry("mod-dup-yaml-parent/pom.xml", pom("mod-dup-yaml-parent")),
            Map.entry("mod-dup-yaml-parent/src/main/resources/application.yml", """
                spring:
                  datasource:
                    driver-class-name: org.postgresql.Driver
                spring:
                  application:
                    name: overwritten
                """),

            Map.entry("mod-multi-pu/pom.xml", pom("mod-multi-pu")),
            Map.entry("mod-multi-pu/src/main/resources/META-INF/persistence.xml", """
                <persistence xmlns="https://jakarta.ee/xml/ns/persistence" version="3.0">
                  <persistence-unit name="primary">
                    <properties>
                      <property name="jakarta.persistence.jdbc.driver" value="org.postgresql.Driver"/>
                    </properties>
                  </persistence-unit>
                  <persistence-unit name="analytics">
                    <properties>
                      <property name="jakarta.persistence.jdbc.driver" value="org.postgresql.Driver"/>
                    </properties>
                  </persistence-unit>
                </persistence>
                """),
            Map.entry("mod-multi-pu/sql/001.sql", "CREATE TABLE pu (id INT);\n"),
            Map.entry("mod-multi-pu/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"pu-set"}
                """),

            Map.entry("mod-multi-quarkus/pom.xml", pom("mod-multi-quarkus")),
            Map.entry("mod-multi-quarkus/src/main/resources/application.properties", """
                quarkus.datasource.orders.db-kind=postgresql
                quarkus.datasource.audit.db-kind=postgresql
                """)
        ));

        Path out = temp.resolve("fail-closed-out");
        ScanResult result = scan(repo, out);
        List<CodeFact> gaps = dbGaps(result);

        assertTrue(gaps.stream().anyMatch(g -> "mod-dyn-env".equals(g.properties().get("module"))
            && "dynamic-database-setting".equals(g.properties().get("gapKind"))));
        assertTrue(gaps.stream().anyMatch(g -> "mod-unsupported".equals(g.properties().get("module"))
            && "unsupported-database-provider-token".equals(g.properties().get("gapKind"))));
        // Rejected unsupported token MUST NEVER be echoed!
        assertFalse(Files.readString(out.resolve("facts.ndjson")).contains("CustomUnsupportedDriver"));

        assertTrue(gaps.stream().anyMatch(g -> "mod-profile-file".equals(g.properties().get("module"))
            && "profile-specific-database-setting".equals(g.properties().get("gapKind"))));
        CodeFact profSql = sqlResource(result, "mod-profile-file/sql/001.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, profSql.evidenceTier());
        assertEquals("unknown", profSql.properties().get("resolvedProviderFamily"));

        assertTrue(gaps.stream().anyMatch(g -> "mod-quarkus-profile".equals(g.properties().get("module"))
            && "profile-specific-database-setting".equals(g.properties().get("gapKind"))));

        assertTrue(gaps.stream().anyMatch(g -> "mod-multidoc-yaml".equals(g.properties().get("module"))
            && ("profile-specific-database-setting".equals(g.properties().get("gapKind"))
                || "multi-document-yaml-database-conflict".equals(g.properties().get("gapKind")))));
        CodeFact yamlSql = sqlResource(result, "mod-multidoc-yaml/sql/001.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, yamlSql.evidenceTier());
        assertEquals("unknown", yamlSql.properties().get("resolvedProviderFamily"));

        assertTrue(gaps.stream().anyMatch(g -> "mod-dup-key".equals(g.properties().get("module"))
            && "duplicate-database-setting".equals(g.properties().get("gapKind"))));
        assertTrue(gaps.stream().anyMatch(g -> "mod-dup-yaml-parent".equals(g.properties().get("module"))
            && "duplicate-database-setting".equals(g.properties().get("gapKind"))));

        assertTrue(gaps.stream().anyMatch(g -> "mod-multi-pu".equals(g.properties().get("module"))
            && "multiple-database-datasources".equals(g.properties().get("gapKind"))));
        CodeFact puSql = sqlResource(result, "mod-multi-pu/sql/001.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, puSql.evidenceTier());
        assertEquals("unknown", puSql.properties().get("resolvedProviderFamily"));

        assertTrue(gaps.stream().anyMatch(g -> "mod-multi-quarkus".equals(g.properties().get("module"))
            && "multiple-database-datasources".equals(g.properties().get("gapKind"))));
    }

    @Test
    void failsClosedOnDriverDialectConflictConfigDependencyConflictAndMultipleDrivers() throws Exception {
        Path repo = createGitRepo(Map.ofEntries(
            Map.entry("mod-driver-vs-dialect/pom.xml", pom("mod-driver-vs-dialect")),
            Map.entry("mod-driver-vs-dialect/src/main/resources/application.properties", """
                spring.datasource.driver-class-name=org.postgresql.Driver
                spring.jpa.database-platform=org.hibernate.dialect.MySQL8Dialect
                """),
            Map.entry("mod-driver-vs-dialect/sql/001.sql", "CREATE TABLE a (id INT);\n"),
            Map.entry("mod-driver-vs-dialect/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"drv-dia"}
                """),

            Map.entry("mod-cfg-vs-dep/pom.xml", pom("mod-cfg-vs-dep", "com.mysql", "mysql-connector-j")),
            Map.entry("mod-cfg-vs-dep/src/main/resources/application.properties",
                "spring.datasource.driver-class-name=org.postgresql.Driver\n"),
            Map.entry("mod-cfg-vs-dep/sql/001.sql", "CREATE TABLE b (id INT);\n"),
            Map.entry("mod-cfg-vs-dep/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"cfg-dep"}
                """),

            Map.entry("mod-dual-dep/pom.xml", """
                <project xmlns="http://maven.apache.org/POM/4.0.0">
                  <modelVersion>4.0.0</modelVersion>
                  <groupId>com.example</groupId>
                  <artifactId>mod-dual-dep</artifactId>
                  <version>1.0.0</version>
                  <dependencies>
                    <dependency><groupId>org.postgresql</groupId><artifactId>postgresql</artifactId><version>42.7.3</version></dependency>
                    <dependency><groupId>com.mysql</groupId><artifactId>mysql-connector-j</artifactId><version>8.4.0</version></dependency>
                  </dependencies>
                </project>
                """),
            Map.entry("mod-dual-dep/src/main/resources/application.properties",
                "spring.datasource.driver-class-name=org.postgresql.Driver\n"),
            Map.entry("mod-dual-dep/sql/001.sql", "CREATE TABLE c (id INT);\n"),
            Map.entry("mod-dual-dep/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"dual-dep"}
                """)
        ));

        ScanResult result = scan(repo, temp.resolve("conflicts-out"));
        List<CodeFact> gaps = dbGaps(result);

        assertTrue(gaps.stream().anyMatch(g -> "mod-driver-vs-dialect".equals(g.properties().get("module"))
            && "conflicting-database-settings".equals(g.properties().get("gapKind"))));
        CodeFact drvDia = sqlResource(result, "mod-driver-vs-dialect/sql/001.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, drvDia.evidenceTier());
        assertEquals("unknown", drvDia.properties().get("resolvedProviderFamily"));
        assertEquals("conflicting-inference", drvDia.properties().get("resolvedProviderBasis"));

        assertTrue(gaps.stream().anyMatch(g -> "mod-cfg-vs-dep".equals(g.properties().get("module"))
            && "database-setting-dependency-conflict".equals(g.properties().get("gapKind"))));
        CodeFact cfgDep = sqlResource(result, "mod-cfg-vs-dep/sql/001.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, cfgDep.evidenceTier());
        assertEquals("unknown", cfgDep.properties().get("resolvedProviderFamily"));
        assertEquals("conflicting-inference", cfgDep.properties().get("resolvedProviderBasis"));

        assertTrue(gaps.stream().anyMatch(g -> "mod-dual-dep".equals(g.properties().get("module"))
            && "conflicting-database-dependencies".equals(g.properties().get("gapKind"))));
        CodeFact dualDep = sqlResource(result, "mod-dual-dep/sql/001.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, dualDep.evidenceTier());
        assertEquals("unknown", dualDep.properties().get("resolvedProviderFamily"));
        assertEquals("conflicting-inference", dualDep.properties().get("resolvedProviderBasis"));
    }

    @Test
    void enforcesExplicitIntentPrecedenceDisagreementInvalidFailClosedAndPerEntryIsolation() throws Exception {
        Path repo = createGitRepo(Map.ofEntries(
            // 1. Explicit intent overrides conflicting lower layers & records disagreement
            Map.entry("mod-intent-conflict/pom.xml", """
                <project xmlns="http://maven.apache.org/POM/4.0.0">
                  <modelVersion>4.0.0</modelVersion>
                  <groupId>com.example</groupId>
                  <artifactId>mod-intent-conflict</artifactId>
                  <version>1.0.0</version>
                  <dependencies>
                    <dependency><groupId>org.postgresql</groupId><artifactId>postgresql</artifactId><version>42.7.3</version></dependency>
                    <dependency><groupId>com.mysql</groupId><artifactId>mysql-connector-j</artifactId><version>8.4.0</version></dependency>
                  </dependencies>
                </project>
                """),
            Map.entry("mod-intent-conflict/src/main/resources/application.properties", """
                spring.datasource.driver-class-name=org.postgresql.Driver
                spring.jpa.database-platform=org.hibernate.dialect.MySQL8Dialect
                """),
            Map.entry("mod-intent-conflict/sql/001.sql", "CREATE TABLE ic (id INT);\n"),
            Map.entry("mod-intent-conflict/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"ic-set","engineFamily":"postgresql"}
                """),

            // 2. Invalid sidecar MUST NOT fall through to valid module config/dep
            Map.entry("mod-invalid-sidecar/pom.xml", pom("mod-invalid-sidecar", "org.postgresql", "postgresql")),
            Map.entry("mod-invalid-sidecar/src/main/resources/application.properties",
                "spring.datasource.driver-class-name=org.postgresql.Driver\n"),
            Map.entry("mod-invalid-sidecar/sql/001.sql", "CREATE TABLE inv (id INT);\n"),
            Map.entry("mod-invalid-sidecar/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"bad-set","engineFamily":"bogus"}
                """),

            // 3. Corrupt root manifest fails closed across its directory scope
            Map.entry("mod-corrupt-manifest/pom.xml", pom("mod-corrupt-manifest", "org.postgresql", "postgresql")),
            Map.entry("mod-corrupt-manifest/sql/001.sql", "CREATE TABLE cm (id INT);\n"),
            Map.entry("mod-corrupt-manifest/tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v999","mappings":[]}
                """),

            // 4. Duplicate JSON key fails closed
            Map.entry("mod-dup-json/pom.xml", pom("mod-dup-json", "org.postgresql", "postgresql")),
            Map.entry("mod-dup-json/sql/001.sql", "CREATE TABLE dj (id INT);\n"),
            Map.entry("mod-dup-json/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","engineFamily":"postgresql","engineFamily":"mysql"}
                """),

            // 5. Competing ownership + per-entry manifest isolation + sqlDirectories recursive=false/true
            Map.entry("mod-a/pom.xml", pom("mod-a", "org.postgresql", "postgresql")),
            Map.entry("mod-a/sql/good.sql", "CREATE TABLE ga (id INT);\n"),
            Map.entry("mod-a/dir-flat/001.sql", "CREATE TABLE flat (id INT);\n"),
            Map.entry("mod-a/dir-flat/nested/002.sql", "CREATE TABLE nested_unowned (id INT);\n"),
            Map.entry("mod-a/dir-rec/sub/003.sql", "CREATE TABLE rec_owned (id INT);\n"),
            Map.entry("mod-a/sql/bad_entry.sql", "CREATE TABLE bad_entry (id INT);\n"),
            Map.entry("mod-b/pom.xml", pom("mod-b", "com.mysql", "mysql-connector-j")),
            Map.entry("shared/competing.sql", "CREATE TABLE comp (id INT);\n"),
            Map.entry("tracemap-sql-ownership.json", """
                {
                  "schemaVersion": "sql-ownership/v1",
                  "mappings": [
                    null,
                    {"ownerProject": "mod-a/pom.xml"},
                    {"ownerProject": "mod-a/pom.xml", "sqlPaths": ["mod-a/sql/bad_entry.sql"], "engineFamily": "bogus"},
                    {"ownerProject": "mod-a/pom.xml", "migrationSetId": "a-good", "sqlPaths": ["mod-a/sql/good.sql"]},
                    {"ownerProject": "mod-a/pom.xml", "migrationSetId": "a-flat", "sqlDirectories": ["mod-a/dir-flat"], "recursive": false},
                    {"ownerProject": "mod-a/pom.xml", "migrationSetId": "a-rec", "sqlDirectories": ["mod-a/dir-rec"], "recursive": true},
                    {"ownerProject": "mod-a/pom.xml", "sqlPaths": ["shared/competing.sql"]},
                    {"ownerProject": "mod-b/pom.xml", "sqlPaths": ["shared/competing.sql"]}
                  ]
                }
                """)
        ));

        ScanResult result = scan(repo, temp.resolve("ownership-out"));
        List<CodeFact> gaps = dbGaps(result);

        CodeFact icSql = sqlResource(result, "mod-intent-conflict/sql/001.sql");
        assertEquals(EvidenceTiers.TIER2_STRUCTURAL, icSql.evidenceTier());
        assertEquals("postgresql", icSql.properties().get("resolvedProviderFamily"));
        assertEquals("explicit-sql-ownership-intent", icSql.properties().get("resolvedProviderBasis"));
        assertEquals("true", icSql.properties().get("lowerLayerDisagreement"));
        assertTrue(gaps.stream().anyMatch(g ->
            "mod-intent-conflict/sql/001.sql".equals(g.evidence().filePath())
                && "sql-attribution-intent-lower-layer-disagreement".equals(g.properties().get("gapKind"))
                && "mysql,postgresql".equals(g.properties().get("observedConfiguredFamilies"))
                && "mysql,postgresql".equals(g.properties().get("observedDependencyFamilies"))));

        for (String invalidPath : List.of(
            "mod-invalid-sidecar/sql/001.sql",
            "mod-corrupt-manifest/sql/001.sql",
            "mod-dup-json/sql/001.sql")) {
            CodeFact invalidSql = sqlResource(result, invalidPath);
            assertEquals(EvidenceTiers.TIER4_UNKNOWN, invalidSql.evidenceTier());
            assertEquals("unknown", invalidSql.properties().get("resolvedProviderFamily"));
            assertEquals("invalid-explicit-intent", invalidSql.properties().get("resolvedProviderBasis"));
        }

        // Valid sibling entry survives stray null/selectorless entries in same manifest
        CodeFact goodSql = sqlResource(result, "mod-a/sql/good.sql");
        assertEquals(EvidenceTiers.TIER2_STRUCTURAL, goodSql.evidenceTier());
        assertEquals("owned", goodSql.properties().get("ownershipStatus"));
        assertEquals("postgresql", goodSql.properties().get("resolvedProviderFamily"));
        assertEquals("scoped-dependency-hint", goodSql.properties().get("resolvedProviderBasis"));

        // Per-entry invalid engineFamily fails closed ONLY for its targeted SQL without poisoning siblings
        CodeFact badEntrySql = sqlResource(result, "mod-a/sql/bad_entry.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, badEntrySql.evidenceTier());
        assertEquals("invalid-explicit-intent", badEntrySql.properties().get("resolvedProviderBasis"));
        assertEquals("unknown", badEntrySql.properties().get("resolvedProviderFamily"));

        // sqlDirectories recursive=false vs recursive=true
        CodeFact flatSql = sqlResource(result, "mod-a/dir-flat/001.sql");
        assertEquals(EvidenceTiers.TIER2_STRUCTURAL, flatSql.evidenceTier());
        assertEquals("owned", flatSql.properties().get("ownershipStatus"));
        assertEquals("postgresql", flatSql.properties().get("resolvedProviderFamily"));
        CodeFact nestedUnowned = sqlResource(result, "mod-a/dir-flat/nested/002.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, nestedUnowned.evidenceTier());
        assertEquals("unowned", nestedUnowned.properties().get("ownershipStatus"));
        CodeFact recOwned = sqlResource(result, "mod-a/dir-rec/sub/003.sql");
        assertEquals(EvidenceTiers.TIER2_STRUCTURAL, recOwned.evidenceTier());
        assertEquals("owned", recOwned.properties().get("ownershipStatus"));
        assertEquals("postgresql", recOwned.properties().get("resolvedProviderFamily"));

        CodeFact competingSql = sqlResource(result, "shared/competing.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, competingSql.evidenceTier());
        assertEquals("competing", competingSql.properties().get("ownershipStatus"));
        assertEquals("unknown", competingSql.properties().get("resolvedProviderFamily"));
        assertTrue(gaps.stream().anyMatch(g ->
            "shared/competing.sql".equals(g.evidence().filePath())
                && "competing-sql-ownership".equals(g.properties().get("gapKind"))));
    }

    @Test
    void enforcesStrictSentinelSecretAbsenceAcrossAllArtifactsSqliteReportsLogsAndGaps() throws Exception {
        String propUrl = "jdbc:postgresql://secret-host.internal:5432/prod";
        String propUser = "PROP_USER_SENTINEL_1031";
        String propPass = "TOP_SECRET_JVM_1031";
        String leakDriver = "jdbc:postgresql://leak:LEAK_DRV_SECRET_1031@leak-host.internal:5432/db";
        String yamlUrl = "jdbc:mysql://yaml-secret-host.internal:3306/billing";
        String yamlPass = "YAML_PASS_SECRET_1031";
        String jpaUrl = "jdbc:sqlserver://jpa-secret-host.internal:1433;databaseName=erp";
        String jpaPass = "JPA_PASS_SECRET_1031";
        String xmlCommentSecret = "XML_COMMENT_SECRET_1031";
        String hibUrl = "jdbc:oracle:thin:@oracle-secret-host.internal:1521:ORCL";
        String hibPass = "HIBERNATE_PASS_SECRET_1031";
        String badYamlSecret = "BROKEN_YAML_SECRET_1031";
        String badXmlSecret = "BROKEN_XML_SECRET_1031";
        String testPass = "TEST_SCOPE_PASS_SECRET_1031";

        Path repo = createGitRepo(Map.ofEntries(
            Map.entry("orders/pom.xml", pom("orders", "org.postgresql", "postgresql")),
            Map.entry("orders/src/main/resources/application.properties", String.join("\n",
                "spring.datasource.driver-class-name=org.postgresql.Driver",
                "spring.datasource.url=" + propUrl,
                "spring.datasource.username=" + propUser,
                "spring.datasource.password=" + propPass)),
            Map.entry("orders/src/test/resources/application.properties", String.join("\n",
                "spring.datasource.driver-class-name=org.sqlite.JDBC",
                "spring.datasource.password=" + testPass)),

            Map.entry("leak-mod/pom.xml", pom("leak-mod")),
            Map.entry("leak-mod/src/main/resources/application.properties",
                "spring.datasource.driver-class-name=" + leakDriver + "\n"),

            Map.entry("billing/pom.xml", pom("billing", "com.mysql", "mysql-connector-j")),
            Map.entry("billing/src/main/resources/application.yml", String.join("\n",
                "spring:",
                "  datasource:",
                "    driver-class-name: com.mysql.cj.jdbc.Driver",
                "    url: " + yamlUrl,
                "    password: " + yamlPass)),

            Map.entry("erp/pom.xml", pom("erp")),
            Map.entry("erp/src/main/resources/META-INF/persistence.xml", String.join("\n",
                "<persistence xmlns=\"https://jakarta.ee/xml/ns/persistence\" version=\"3.0\">",
                "  <!-- " + xmlCommentSecret + " -->",
                "  <persistence-unit name=\"erp\">",
                "    <properties>",
                "      <property name=\"jakarta.persistence.jdbc.driver\" value=\"com.microsoft.sqlserver.jdbc.SQLServerDriver\"/>",
                "      <property name=\"jakarta.persistence.jdbc.url\" value=\"" + jpaUrl + "\"/>",
                "      <property name=\"jakarta.persistence.jdbc.password\" value=\"" + jpaPass + "\"/>",
                "    </properties>",
                "  </persistence-unit>",
                "</persistence>")),

            Map.entry("legacy/pom.xml", pom("legacy")),
            Map.entry("legacy/src/main/resources/hibernate.cfg.xml", String.join("\n",
                "<hibernate-configuration>",
                "  <session-factory>",
                "    <property name=\"hibernate.connection.driver_class\">oracle.jdbc.OracleDriver</property>",
                "    <property name=\"hibernate.connection.url\">" + hibUrl + "</property>",
                "    <property name=\"hibernate.connection.password\">" + hibPass + "</property>",
                "  </session-factory>",
                "</hibernate-configuration>")),

            Map.entry("broken-yaml/pom.xml", pom("broken-yaml")),
            Map.entry("broken-yaml/src/main/resources/application.yml",
                "spring:\n  datasource:\n    password: [unclosed " + badYamlSecret + "\n"),

            Map.entry("broken-xml/pom.xml", pom("broken-xml")),
            Map.entry("broken-xml/src/main/resources/hibernate.cfg.xml",
                "<hibernate-configuration><password>" + badXmlSecret + "</unclosed>")
        ));

        Path out = temp.resolve("sentinel-out");
        scan(repo, out);

        List<String> sentinels = List.of(
            propUrl, propUser, propPass, leakDriver, yamlUrl, yamlPass,
            jpaUrl, jpaPass, xmlCommentSecret, hibUrl, hibPass,
            badYamlSecret, badXmlSecret, testPass,
            "secret-host.internal", "leak-host.internal", "yaml-secret-host.internal",
            "jpa-secret-host.internal", "oracle-secret-host.internal");

        List<String> derivedHashes = new ArrayList<>();
        for (String sentinel : sentinels) {
            derivedHashes.add(Hashes.sha256(sentinel, 64));
            derivedHashes.add(Hashes.sha256(sentinel, 32));
            derivedHashes.add(Hashes.sha256(sentinel, 20));
            derivedHashes.add(Hashes.sha256(sentinel, 16));
        }

        List<String> artifacts = new ArrayList<>();
        artifacts.add(Files.readString(out.resolve("facts.ndjson")));
        artifacts.add(Files.readString(out.resolve("report.md")));
        artifacts.add(Files.readString(out.resolve("scan-manifest.json")));
        artifacts.add(Files.readString(out.resolve("logs/analyzer.log")));
        byte[] sqliteBytes = Files.readAllBytes(out.resolve("index.sqlite"));
        artifacts.add(new String(sqliteBytes, StandardCharsets.ISO_8859_1));

        StringBuilder sqliteDump = new StringBuilder();
        try (var connection = DriverManager.getConnection("jdbc:sqlite:" + out.resolve("index.sqlite").toAbsolutePath());
             var statement = connection.createStatement()) {
            for (String table : List.of("scan_manifest", "facts", "symbols", "symbol_occurrences",
                "fact_symbols", "symbol_relationships", "call_edges", "object_creations", "argument_flows", "local_aliases")) {
                try (var rs = statement.executeQuery("select * from " + table)) {
                    int cols = rs.getMetaData().getColumnCount();
                    while (rs.next()) {
                        for (int c = 1; c <= cols; c++) {
                            String v = rs.getString(c);
                            if (v != null) {
                                sqliteDump.append(v).append('\n');
                            }
                        }
                    }
                }
            }
        }
        artifacts.add(sqliteDump.toString());

        for (String content : artifacts) {
            for (String sentinel : sentinels) {
                assertFalse(content.contains(sentinel), "Leaked plaintext sentinel: " + sentinel);
            }
            for (String digest : derivedHashes) {
                assertFalse(content.contains(digest), "Leaked secret-derived hash: " + digest);
            }
        }
    }

    @Test
    void keepsSnapshotDigestScanIdFactsAndReportInvariantWhenOnlySecretsRotate() throws Exception {
        Path repo = createGitRepo(Map.ofEntries(
            Map.entry("orders/pom.xml", pom("orders", "org.postgresql", "postgresql")),
            Map.entry("orders/src/main/resources/application.properties", String.join("\n",
                "spring.datasource.driver-class-name=org.postgresql.Driver",
                "spring.datasource.url=jdbc:postgresql://host-a.internal:5432/db",
                "spring.datasource.password=ALPHA_1031")),
            Map.entry("orders/src/main/resources/application.yml", String.join("\n",
                "spring:",
                "  jpa:",
                "    database-platform: org.hibernate.dialect.PostgreSQLDialect",
                "  datasource:",
                "    password: YAML_ALPHA_1031")),
            Map.entry("orders/src/main/resources/META-INF/persistence.xml", String.join("\n",
                "<persistence xmlns=\"https://jakarta.ee/xml/ns/persistence\" version=\"3.0\">",
                "  <persistence-unit name=\"orders\">",
                "    <properties>",
                "      <property name=\"jakarta.persistence.jdbc.driver\" value=\"org.postgresql.Driver\"/>",
                "      <property name=\"jakarta.persistence.jdbc.password\" value=\"JPA_ALPHA\"/>",
                "    </properties>",
                "  </persistence-unit>",
                "</persistence>")),
            Map.entry("orders/src/main/resources/hibernate.cfg.xml", String.join("\n",
                "<hibernate-configuration>",
                "  <session-factory>",
                "    <property name=\"hibernate.connection.driver_class\">org.postgresql.Driver</property>",
                "    <property name=\"hibernate.connection.password\">HIB_ALPHA</property>",
                "  </session-factory>",
                "</hibernate-configuration>")),
            Map.entry("orders/src/main/resources/db/V1__init.sql", "CREATE TABLE orders (id BIGINT);\n"),
            Map.entry("orders/src/main/resources/db/V1__init.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../../../../pom.xml","migrationSetId":"orders-v1"}
                """)
        ));

        // Write Alpha secrets locally (dirty working tree on the baseline commit SHA),
        // then rotate to much longer Beta secrets on the exact same commit SHA and dirty state.
        Files.writeString(repo.resolve("orders/src/main/resources/application.properties"), String.join("\n",
            "spring.datasource.driver-class-name=org.postgresql.Driver",
            "spring.datasource.url=jdbc:postgresql://host-alpha.internal:5432/db",
            "spring.datasource.password=ALPHA_SECRET_1031"));
        Files.writeString(repo.resolve("orders/src/main/resources/application.yml"), String.join("\n",
            "spring:",
            "  jpa:",
            "    database-platform: org.hibernate.dialect.PostgreSQLDialect",
            "  datasource:",
            "    password: YAML_ALPHA_SECRET_1031"));

        Path outAlpha = temp.resolve("rot-alpha");
        ScanResult alpha = scan(repo, outAlpha);
        String alphaFacts = Files.readString(outAlpha.resolve("facts.ndjson"));
        String alphaReport = Files.readString(outAlpha.resolve("report.md"));

        // Verify sizeBytes is redacted for secret-bearing JVM declarative DB config files.
        for (String cfgPath : List.of(
            "orders/src/main/resources/application.properties",
            "orders/src/main/resources/application.yml",
            "orders/src/main/resources/META-INF/persistence.xml",
            "orders/src/main/resources/hibernate.cfg.xml")) {
            CodeFact inv = alpha.facts().stream()
                .filter(f -> FactTypes.FILE_INVENTORIED.equals(f.factType()) && cfgPath.equals(f.evidence().filePath()))
                .findFirst()
                .orElseThrow();
            assertEquals("true", inv.properties().get("sizeBytesRedacted"));
            assertFalse(inv.properties().containsKey("sizeBytes"));
        }

        // Rotate ONLY secrets to much longer values on the same git commit!
        Files.writeString(repo.resolve("orders/src/main/resources/application.properties"), String.join("\n",
            "spring.datasource.driver-class-name=org.postgresql.Driver",
            "spring.datasource.url=jdbc:postgresql://rotated-super-secret-host-prod.internal:6432/orders_production_db?sslmode=require",
            "spring.datasource.password=MUCH_LONGER_ROTATED_SECRET_BETA_99999999999999999"));
        Files.writeString(repo.resolve("orders/src/main/resources/application.yml"), String.join("\n",
            "spring:",
            "  jpa:",
            "    database-platform: org.hibernate.dialect.PostgreSQLDialect",
            "  datasource:",
            "    password: MUCH_LONGER_YAML_ROTATED_SECRET_BETA_99999999999999999"));
        Files.writeString(repo.resolve("orders/src/main/resources/META-INF/persistence.xml"), String.join("\n",
            "<persistence xmlns=\"https://jakarta.ee/xml/ns/persistence\" version=\"3.0\">",
            "  <persistence-unit name=\"orders\">",
            "    <properties>",
            "      <property name=\"jakarta.persistence.jdbc.driver\" value=\"org.postgresql.Driver\"/>",
            "      <property name=\"jakarta.persistence.jdbc.password\" value=\"MUCH_LONGER_JPA_ROTATED_SECRET_BETA_999999999\"/>",
            "    </properties>",
            "  </persistence-unit>",
            "</persistence>"));
        Files.writeString(repo.resolve("orders/src/main/resources/hibernate.cfg.xml"), String.join("\n",
            "<hibernate-configuration>",
            "  <session-factory>",
            "    <property name=\"hibernate.connection.driver_class\">org.postgresql.Driver</property>",
            "    <property name=\"hibernate.connection.password\">MUCH_LONGER_HIBERNATE_ROTATED_SECRET_BETA_999999999</property>",
            "  </session-factory>",
            "</hibernate-configuration>"));

        Path outBeta = temp.resolve("rot-beta");
        ScanResult beta = scan(repo, outBeta);
        String betaFacts = Files.readString(outBeta.resolve("facts.ndjson"));
        String betaReport = Files.readString(outBeta.resolve("report.md"));

        assertEquals(alpha.manifest().sourceSnapshotDigest(), beta.manifest().sourceSnapshotDigest());
        assertEquals(alpha.manifest().scanId(), beta.manifest().scanId());
        assertEquals(alphaFacts, betaFacts);
        assertEquals(alphaReport, betaReport);

        // Changing a non-secret declarative DB setting MUST update sourceSnapshotDigest and scanId!
        Files.writeString(repo.resolve("orders/src/main/resources/application.properties"), String.join("\n",
            "spring.datasource.driver-class-name=com.mysql.cj.jdbc.Driver",
            "spring.datasource.url=jdbc:postgresql://rotated-super-secret-host-prod.internal:6432/orders_production_db?sslmode=require",
            "spring.datasource.password=MUCH_LONGER_ROTATED_SECRET_BETA_99999999999999999"));

        ScanResult changed = scan(repo, temp.resolve("rot-changed"));
        assertNotEquals(alpha.manifest().sourceSnapshotDigest(), changed.manifest().sourceSnapshotDigest());
        assertNotEquals(alpha.manifest().scanId(), changed.manifest().scanId());
    }

    @Test
    void respectsExcludedModuleBoundaryPreservesDeterminismAndRejectsXxeEntities() throws Exception {
        Path repo = createGitRepo(Map.ofEntries(
            Map.entry("pom.xml", pom("root", "org.postgresql", "postgresql")),
            Map.entry("nested/pom.xml", pom("nested", "com.mysql", "mysql-connector-j")),
            Map.entry("nested/src/main/resources/application.properties",
                "spring.datasource.driver-class-name=com.mysql.cj.jdbc.Driver\n"),
            Map.entry("xxe/pom.xml", pom("xxe")),
            Map.entry("xxe/src/main/resources/hibernate.cfg.xml", """
                <?xml version="1.0"?>
                <!DOCTYPE foo [ <!ENTITY xxe SYSTEM "file:///etc/passwd"> ]>
                <hibernate-configuration>
                  <session-factory>
                    <property name="hibernate.connection.driver_class">org.postgresql.Driver</property>
                  </session-factory>
                </hibernate-configuration>
                """)
        ));

        // Exclude nested/pom.xml — nested's application.properties MUST NOT climb up to root pom.xml!
        Path out1 = temp.resolve("det-1");
        Path out2 = temp.resolve("det-2");
        ScanOptions opts1 = new ScanOptions(repo, out1, List.of(), List.of(), List.of("nested/pom.xml"), 1024 * 1024, false, "all");
        ScanOptions opts2 = new ScanOptions(repo, out2, List.of(), List.of(), List.of("nested/pom.xml"), 1024 * 1024, false, "all");
        ScanResult first = new ScanEngine().scan(opts1);
        ScanResult second = new ScanEngine().scan(opts2);

        CodeFact nestedSetting = first.facts().stream()
            .filter(f -> FactTypes.DATABASE_SETTING_DECLARED.equals(f.factType())
                && "nested/src/main/resources/application.properties".equals(f.evidence().filePath()))
            .findFirst()
            .orElseThrow();
        assertEquals("", nestedSetting.properties().get("modulePath"));
        assertEquals("repository", nestedSetting.properties().get("scope"));

        // XXE <!ENTITY declaration MUST fail closed with xml-config-parse-error and emit no setting!
        assertFalse(first.facts().stream().anyMatch(f ->
            FactTypes.DATABASE_SETTING_DECLARED.equals(f.factType())
                && f.evidence().filePath().startsWith("xxe/")));
        assertTrue(dbGaps(first).stream().anyMatch(g ->
            "xxe/src/main/resources/hibernate.cfg.xml".equals(g.evidence().filePath())
                && "xml-config-parse-error".equals(g.properties().get("gapKind"))));

        // Repeated clean scans are byte-identical!
        assertEquals(first.manifest().scanId(), second.manifest().scanId());
        assertEquals(first.manifest().sourceSnapshotDigest(), second.manifest().sourceSnapshotDigest());
        assertEquals(Files.readString(out1.resolve("facts.ndjson")), Files.readString(out2.resolve("facts.ndjson")));
        assertEquals(Files.readString(out1.resolve("report.md")), Files.readString(out2.resolve("report.md")));
    }

    @Test
    void failsClosedOnSpringPropertiesProfileActivationMultiDocPropertiesAndNonObjectYamlParentDuplicates() throws Exception {
        Path repo = createGitRepo(Map.ofEntries(
            // 1. application.properties with spring.config.activate.on-profile (before and after driver)
            Map.entry("mod-prop-on-profile/pom.xml", pom("mod-prop-on-profile")),
            Map.entry("mod-prop-on-profile/src/main/resources/application.properties", """
                spring.datasource.driver-class-name=org.postgresql.Driver
                spring.config.activate.on-profile=dev
                """),
            Map.entry("mod-prop-on-profile/sql/001.sql", "CREATE TABLE p1 (id INT);\n"),
            Map.entry("mod-prop-on-profile/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"p1-set"}
                """),

            // 2. application.properties with spring.config.activate.on-cloud-platform
            Map.entry("mod-prop-cloud/pom.xml", pom("mod-prop-cloud")),
            Map.entry("mod-prop-cloud/src/main/resources/application.properties", """
                spring.config.activate.on-cloud-platform=kubernetes
                spring.datasource.driver-class-name=org.postgresql.Driver
                """),

            // 3. Multi-document application.properties with #--- and profile-guarded doc 2
            Map.entry("mod-prop-multidoc/pom.xml", pom("mod-prop-multidoc")),
            Map.entry("mod-prop-multidoc/src/main/resources/application.properties", """
                spring.datasource.driver-class-name=org.postgresql.Driver
                #---
                spring.config.activate.on-profile=mysql
                spring.datasource.driver-class-name=com.mysql.cj.jdbc.Driver
                """),
            Map.entry("mod-prop-multidoc/sql/001.sql", "CREATE TABLE p2 (id INT);\n"),
            Map.entry("mod-prop-multidoc/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"p2-set"}
                """),

            // 4. Multi-document application.properties with !--- unguarded override
            Map.entry("mod-prop-bang-multidoc/pom.xml", pom("mod-prop-bang-multidoc")),
            Map.entry("mod-prop-bang-multidoc/src/main/resources/application.properties", """
                spring.datasource.driver-class-name=org.postgresql.Driver
                !---
                spring.datasource.driver-class-name=org.postgresql.Driver
                """),

            // 5. Positive control: #--- doc 2 has profile guard + logging only (no DB keys)
            Map.entry("mod-prop-multidoc-clean/pom.xml", pom("mod-prop-multidoc-clean")),
            Map.entry("mod-prop-multidoc-clean/src/main/resources/application.properties", """
                spring.datasource.driver-class-name=org.postgresql.Driver
                #---
                spring.config.activate.on-profile=prod
                logging.level.root=INFO
                """),
            Map.entry("mod-prop-multidoc-clean/sql/001.sql", "CREATE TABLE p3 (id INT);\n"),
            Map.entry("mod-prop-multidoc-clean/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"p3-set"}
                """),

            // 6. Duplicate YAML parent with null value (`spring: null`)
            Map.entry("mod-yaml-dup-null/pom.xml", pom("mod-yaml-dup-null")),
            Map.entry("mod-yaml-dup-null/src/main/resources/application.yml", """
                spring:
                  datasource:
                    driver-class-name: org.postgresql.Driver
                spring: null
                """),
            Map.entry("mod-yaml-dup-null/sql/001.sql", "CREATE TABLE y1 (id INT);\n"),
            Map.entry("mod-yaml-dup-null/sql/001.sql.tracemap-sql-ownership.json", """
                {"schemaVersion":"sql-ownership/v1","ownerProject":"../pom.xml","migrationSetId":"y1-set"}
                """),

            // 7. Duplicate YAML parent with scalar value (`spring: "overwritten"`)
            Map.entry("mod-yaml-dup-scalar/pom.xml", pom("mod-yaml-dup-scalar")),
            Map.entry("mod-yaml-dup-scalar/src/main/resources/application.yml", """
                spring:
                  datasource:
                    driver-class-name: org.postgresql.Driver
                spring: "overwritten"
                """),

            // 8. Duplicate YAML parent with array value (`spring: [1, 2]`)
            Map.entry("mod-yaml-dup-array/pom.xml", pom("mod-yaml-dup-array")),
            Map.entry("mod-yaml-dup-array/src/main/resources/application.yml", """
                spring:
                  datasource:
                    driver-class-name: org.postgresql.Driver
                spring: [1, 2]
                """),

            // 9. Non-object parent BEFORE nested object (`spring: null` first)
            Map.entry("mod-yaml-null-first/pom.xml", pom("mod-yaml-null-first")),
            Map.entry("mod-yaml-null-first/src/main/resources/application.yml", """
                spring: null
                spring:
                  datasource:
                    driver-class-name: org.postgresql.Driver
                """),

            // 10. Dotted leaf + non-object parent (`spring.datasource.driver-class-name` + `spring: null`)
            Map.entry("mod-yaml-dotted-null/pom.xml", pom("mod-yaml-dotted-null")),
            Map.entry("mod-yaml-dotted-null/src/main/resources/application.yml", """
                spring.datasource.driver-class-name: org.postgresql.Driver
                spring: null
                """),

            // 11. Nested + dotted non-object child prefix (`spring.datasource: null`)
            Map.entry("mod-yaml-nested-dotted-null/pom.xml", pom("mod-yaml-nested-dotted-null")),
            Map.entry("mod-yaml-nested-dotted-null/src/main/resources/application.yml", """
                spring:
                  datasource:
                    driver-class-name: org.postgresql.Driver
                spring.datasource: null
                """)
        ));

        ScanResult result = scan(repo, temp.resolve("invariant-out"));
        List<CodeFact> settings = result.facts().stream()
            .filter(f -> FactTypes.DATABASE_SETTING_DECLARED.equals(f.factType()))
            .toList();
        List<CodeFact> gaps = dbGaps(result);

        // NONE of the 10 fail-closed modules may emit DatabaseSettingDeclared!
        for (String failClosedMod : List.of(
            "mod-prop-on-profile",
            "mod-prop-cloud",
            "mod-prop-multidoc",
            "mod-prop-bang-multidoc",
            "mod-yaml-dup-null",
            "mod-yaml-dup-scalar",
            "mod-yaml-dup-array",
            "mod-yaml-null-first",
            "mod-yaml-dotted-null",
            "mod-yaml-nested-dotted-null")) {
            assertFalse(settings.stream().anyMatch(s -> failClosedMod.equals(s.properties().get("module"))),
                "Expected zero DatabaseSettingDeclared for fail-closed module: " + failClosedMod);
        }

        // Properties profile & multi-doc gaps + Tier4Unknown owned SQL
        assertTrue(gaps.stream().anyMatch(g -> "mod-prop-on-profile".equals(g.properties().get("module"))
            && "profile-specific-database-setting".equals(g.properties().get("gapKind"))));
        CodeFact p1Sql = sqlResource(result, "mod-prop-on-profile/sql/001.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, p1Sql.evidenceTier());
        assertEquals("unknown", p1Sql.properties().get("resolvedProviderFamily"));

        assertTrue(gaps.stream().anyMatch(g -> "mod-prop-cloud".equals(g.properties().get("module"))
            && "profile-specific-database-setting".equals(g.properties().get("gapKind"))));

        assertTrue(gaps.stream().anyMatch(g -> "mod-prop-multidoc".equals(g.properties().get("module"))
            && "multi-document-properties-database-conflict".equals(g.properties().get("gapKind"))));
        assertTrue(gaps.stream().anyMatch(g -> "mod-prop-multidoc".equals(g.properties().get("module"))
            && "profile-specific-database-setting".equals(g.properties().get("gapKind"))));
        CodeFact p2Sql = sqlResource(result, "mod-prop-multidoc/sql/001.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, p2Sql.evidenceTier());
        assertEquals("unknown", p2Sql.properties().get("resolvedProviderFamily"));

        assertTrue(gaps.stream().anyMatch(g -> "mod-prop-bang-multidoc".equals(g.properties().get("module"))
            && "multi-document-properties-database-conflict".equals(g.properties().get("gapKind"))));

        // Positive control: clean doc 1 + non-DB doc 2 resolves to postgresql at Tier2Structural!
        assertTrue(settings.stream().anyMatch(s -> "mod-prop-multidoc-clean".equals(s.properties().get("module"))
            && "postgresql".equals(s.properties().get("providerFamily"))));
        CodeFact p3Sql = sqlResource(result, "mod-prop-multidoc-clean/sql/001.sql");
        assertEquals(EvidenceTiers.TIER2_STRUCTURAL, p3Sql.evidenceTier());
        assertEquals("postgresql", p3Sql.properties().get("resolvedProviderFamily"));

        // All 6 YAML non-object/duplicate parent cases emit duplicate-database-setting and fail closed!
        for (String yamlDupMod : List.of(
            "mod-yaml-dup-null",
            "mod-yaml-dup-scalar",
            "mod-yaml-dup-array",
            "mod-yaml-null-first",
            "mod-yaml-dotted-null",
            "mod-yaml-nested-dotted-null")) {
            assertTrue(gaps.stream().anyMatch(g -> yamlDupMod.equals(g.properties().get("module"))
                && "duplicate-database-setting".equals(g.properties().get("gapKind"))),
                "Expected duplicate-database-setting gap for: " + yamlDupMod);
        }
        CodeFact y1Sql = sqlResource(result, "mod-yaml-dup-null/sql/001.sql");
        assertEquals(EvidenceTiers.TIER4_UNKNOWN, y1Sql.evidenceTier());
        assertEquals("unknown", y1Sql.properties().get("resolvedProviderFamily"));
    }

    @Test
    void emitsZeroDbSettingOrSqlResourceFactsWhenRepoHasNoDbConfigsOrSqlFiles() throws Exception {
        Path repo = createGitRepo(Map.of(
            "pom.xml", pom("plain-app"),
            "src/main/java/com/example/App.java", "package com.example; public class App {}\n"
        ));
        ScanResult result = scan(repo, temp.resolve("plain-out"));
        assertFalse(result.facts().stream().anyMatch(f -> FactTypes.DATABASE_SETTING_DECLARED.equals(f.factType())));
        assertFalse(result.facts().stream().anyMatch(f -> FactTypes.SQL_RESOURCE_DECLARED.equals(f.factType())));
        assertFalse(result.facts().stream().anyMatch(f -> RuleIds.DECLARATIVE_DB_SETTINGS_GAP.equals(f.ruleId())));
    }

    private static List<CodeFact> dbGaps(ScanResult result) {
        return result.facts().stream()
            .filter(f -> FactTypes.ANALYSIS_GAP.equals(f.factType())
                && RuleIds.DECLARATIVE_DB_SETTINGS_GAP.equals(f.ruleId()))
            .toList();
    }

    private static CodeFact sqlResource(ScanResult result, String path) {
        return result.facts().stream()
            .filter(f -> FactTypes.SQL_RESOURCE_DECLARED.equals(f.factType())
                && path.equals(f.evidence().filePath()))
            .findFirst()
            .orElseThrow(() -> new AssertionError("Missing SqlResourceDeclared for " + path));
    }

    @Test
    void failsClosedOnYamlMergeKeysAndAliasesAndPreservesRedactedConfigKeys() throws Exception {
        Path repo = createGitRepo(Map.ofEntries(
            // 1. YAML merge key under spring.datasource alongside spring.jpa.database must fail closed
            Map.entry("mod-merge-key/pom.xml", pom("mod-merge-key")),
            Map.entry("mod-merge-key/src/main/resources/application.yml", """
                mysql_ds: &mysql_ds
                  driver-class-name: com.mysql.cj.jdbc.Driver

                spring:
                  jpa:
                    database: POSTGRESQL
                  datasource:
                    <<: *mysql_ds
                """),
            // 2. YAML alias assigned to spring.datasource prefix must fail closed
            Map.entry("mod-prefix-alias/pom.xml", pom("mod-prefix-alias")),
            Map.entry("mod-prefix-alias/src/main/resources/application.yml", """
                mysql_ds: &mysql_ds
                  driver-class-name: com.mysql.cj.jdbc.Driver

                spring:
                  jpa:
                    database: POSTGRESQL
                  datasource: *mysql_ds
                """),
            // 3. Leaf YAML alias whose anchor name happens to look like an allowlisted token must fail closed
            Map.entry("mod-leaf-alias/pom.xml", pom("mod-leaf-alias")),
            Map.entry("mod-leaf-alias/src/main/resources/application.yml", """
                anchors:
                  kind: &postgresql mysql

                quarkus:
                  datasource:
                    db-kind: *postgresql
                """),
            // 4. Near-miss control: merge key under unrelated logging subtree + non-secret config keys preserved
            Map.entry("mod-control/pom.xml", pom("mod-control")),
            Map.entry("mod-control/src/main/resources/application.yml", """
                log_defaults: &log_defaults
                  level: INFO
                logging:
                  <<: *log_defaults
                orders:
                  retry:
                    count: 3
                spring:
                  jpa:
                    database: POSTGRESQL
                """),
            Map.entry("mod-control/src/main/resources/application.properties", """
                orders.retry.count=3
                spring.datasource.password=CONTROL_SECRET_1068\\
                  continued_with_equals=SHOULD_NOT_BE_KEY
                """)
        ));

        Path out = temp.resolve("yaml-alias-and-redacted-keys-out");
        ScanResult result = scan(repo, out);
        List<CodeFact> settings = result.facts().stream()
            .filter(f -> FactTypes.DATABASE_SETTING_DECLARED.equals(f.factType()))
            .toList();
        List<CodeFact> gaps = dbGaps(result);

        // Only mod-control may emit DatabaseSettingDeclared!
        assertEquals(1, settings.size(), "Only unrelated logging merge control should emit DatabaseSettingDeclared");
        assertEquals("mod-control", settings.get(0).properties().get("module"));
        assertEquals("postgresql", settings.get(0).properties().get("providerFamily"));

        for (String mod : List.of("mod-merge-key", "mod-prefix-alias", "mod-leaf-alias")) {
            assertTrue(gaps.stream().anyMatch(g ->
                mod.equals(g.properties().get("module"))
                    && "dynamic-database-setting".equals(g.properties().get("gapKind"))),
                "Expected dynamic-database-setting gap for " + mod);
        }

        // Opus P2-2: Non-secret ConfigKeyDeclared keys survive in application.properties and application.yml,
        // with valueRedacted=true and without valueHash/valueKind or secret/continuation leakage.
        List<CodeFact> controlConfigKeys = result.facts().stream()
            .filter(f -> FactTypes.CONFIG_KEY_DECLARED.equals(f.factType())
                && f.evidence().filePath().startsWith("mod-control/"))
            .toList();
        CodeFact propKey = controlConfigKeys.stream()
            .filter(f -> "mod-control/src/main/resources/application.properties".equals(f.evidence().filePath())
                && "orders.retry.count".equals(f.properties().get("keyPath")))
            .findFirst()
            .orElseThrow();
        assertEquals("true", propKey.properties().get("valueRedacted"));
        assertNull(propKey.properties().get("valueHash"));
        assertNull(propKey.properties().get("valueKind"));

        CodeFact yamlKey = controlConfigKeys.stream()
            .filter(f -> "mod-control/src/main/resources/application.yml".equals(f.evidence().filePath())
                && "orders.retry.count".equals(f.properties().get("keyPath")))
            .findFirst()
            .orElseThrow();
        assertEquals("true", yamlKey.properties().get("valueRedacted"));
        assertNull(yamlKey.properties().get("valueHash"));
        assertNull(yamlKey.properties().get("valueKind"));

        String allFactsText = Files.readString(out.resolve("facts.ndjson"));
        assertFalse(allFactsText.contains("CONTROL_SECRET_1068"));
        assertFalse(allFactsText.contains("SHOULD_NOT_BE_KEY"));
        assertFalse(allFactsText.contains("continued_with_equals"));
    }

    private static String pom(String artifactId) {
        return """
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>%s</artifactId>
              <version>1.0.0</version>
            </project>
            """.formatted(artifactId);
    }

    private static String pom(String artifactId, String depGroup, String depArtifact) {
        return """
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>%s</artifactId>
              <version>1.0.0</version>
              <dependencies>
                <dependency>
                  <groupId>%s</groupId>
                  <artifactId>%s</artifactId>
                  <version>1.0.0</version>
                </dependency>
              </dependencies>
            </project>
            """.formatted(artifactId, depGroup, depArtifact);
    }

    private static ScanResult scan(Path repo, Path out) throws Exception {
        return new ScanEngine().scan(new ScanOptions(repo, out, List.of(), List.of(), List.of(), 1024 * 1024, false, "all"));
    }

    private Path createGitRepo(Map<String, String> files) throws Exception {
        Path repo = Files.createTempDirectory(temp, "fx13-repo-");
        for (Map.Entry<String, String> entry : files.entrySet()) {
            Path target = repo.resolve(entry.getKey());
            Files.createDirectories(target.getParent());
            Files.writeString(target, entry.getValue(), StandardCharsets.UTF_8);
        }
        run(repo, "git", "init", "-q");
        run(repo, "git", "config", "user.email", "tracemap@example.invalid");
        run(repo, "git", "config", "user.name", "TraceMap Test");
        run(repo, "git", "add", ".");
        run(repo, "git", "commit", "-qm", "fx13-fixture");
        return repo;
    }

    private static void run(Path cwd, String... command) throws Exception {
        Process process = new ProcessBuilder(command)
            .directory(cwd.toFile())
            .redirectErrorStream(true)
            .start();
        assertTrue(process.waitFor(30, TimeUnit.SECONDS), "command timed out");
        String output = new String(process.getInputStream().readAllBytes(), StandardCharsets.UTF_8);
        if (process.exitValue() != 0) {
            throw new IOException("Command failed: " + String.join(" ", command) + "\n" + output);
        }
    }
}
