package com.tracemap.jvm;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import com.tracemap.jvm.model.CodeFact;
import com.tracemap.jvm.model.EvidenceTiers;
import com.tracemap.jvm.model.FactTypes;
import com.tracemap.jvm.model.ScanOptions;
import com.tracemap.jvm.model.ScanResult;
import com.tracemap.jvm.scan.ScanEngine;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
import java.util.concurrent.TimeUnit;
import java.util.stream.Collectors;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

final class MavenDependencyScopingTest {
    @TempDir
    Path temp;

    @Test
    void fx13ParentDependencyManagementIsSeparatedFromChildDirectDependency() throws Exception {
        Path repo = Files.createDirectory(temp.resolve("fx13-repo"));
        Files.createDirectories(repo.resolve("orders/src/main/resources/db/migration"));
        Files.writeString(repo.resolve("pom.xml"), """
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>parent-root</artifactId>
              <version>1.0.0</version>
              <packaging>pom</packaging>
              <modules>
                <module>orders</module>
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
            </project>
            """);
        Files.writeString(repo.resolve("orders/pom.xml"), """
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <modelVersion>4.0.0</modelVersion>
              <parent>
                <groupId>com.example</groupId>
                <artifactId>parent-root</artifactId>
                <version>1.0.0</version>
              </parent>
              <artifactId>orders</artifactId>
              <dependencies>
                <dependency>
                  <groupId>org.postgresql</groupId>
                  <artifactId>postgresql</artifactId>
                </dependency>
              </dependencies>
            </project>
            """);
        Files.writeString(repo.resolve("orders/src/main/resources/db/migration/V1__init.sql"),
            "CREATE TABLE orders (id BIGINT PRIMARY KEY);\n");
        initGit(repo);

        ScanResult result = scan(repo, temp.resolve("fx13-out"));
        List<CodeFact> pkgs = packages(result);

        List<CodeFact> parentPkgs = pkgs.stream()
            .filter(f -> "pom.xml".equals(f.evidence().filePath()))
            .toList();
        assertEquals(2, parentPkgs.size());
        for (CodeFact managed : parentPkgs) {
            assertEquals("dependencyManagement", managed.properties().get("dependencyScope"));
            assertEquals("dependency-management", managed.properties().get("declarationRole"));
            assertEquals("managed", managed.properties().get("directness"));
            assertEquals("aggregator", managed.properties().get("projectRole"));
            assertEquals(".", managed.properties().get("modulePath"));
            assertTrue(managed.evidence().startLine() > 1, "expected real start line, got " + managed.evidence().startLine());
            assertTrue(managed.evidence().endLine() >= managed.evidence().startLine());
        }

        List<CodeFact> childPkgs = pkgs.stream()
            .filter(f -> "orders/pom.xml".equals(f.evidence().filePath()))
            .toList();
        assertEquals(1, childPkgs.size());
        CodeFact childPg = childPkgs.getFirst();
        assertEquals("org.postgresql:postgresql", childPg.properties().get("packageName"));
        assertEquals("direct-dependency", childPg.properties().get("declarationRole"));
        assertEquals("direct", childPg.properties().get("directness"));
        assertEquals("runtime", childPg.properties().get("dependencyScope"));
        assertEquals("module", childPg.properties().get("projectRole"));
        assertEquals("orders", childPg.properties().get("modulePath"));
        assertEquals("omitted-or-managed", childPg.properties().get("versionState"));
        assertTrue(childPg.evidence().startLine() >= 10);
    }

    @Test
    void samePomManagedAndDirectBothOrderingsAndSameLinePreserveBothThroughDeduplication() throws Exception {
        // Order A: dependencyManagement first, direct dependency second.
        Path repoA = Files.createDirectory(temp.resolve("same-pom-a"));
        Files.writeString(repoA.resolve("pom.xml"), """
            <project>
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>same-a</artifactId>
              <version>1.0.0</version>
              <dependencyManagement>
                <dependencies>
                  <dependency>
                    <groupId>org.postgresql</groupId>
                    <artifactId>postgresql</artifactId>
                    <version>42.7.3</version>
                  </dependency>
                </dependencies>
              </dependencyManagement>
              <dependencies>
                <dependency>
                  <groupId>org.postgresql</groupId>
                  <artifactId>postgresql</artifactId>
                </dependency>
              </dependencies>
            </project>
            """);
        initGit(repoA);
        List<CodeFact> pkgsA = packages(scan(repoA, temp.resolve("same-pom-a-out")));
        assertEquals(2, pkgsA.size());
        assertEquals(Set.of("dependency-management", "direct-dependency"),
            pkgsA.stream().map(f -> f.properties().get("declarationRole")).collect(Collectors.toSet()));
        assertTrue(pkgsA.stream().allMatch(f -> f.evidence().startLine() > 1));

        // Order B: direct dependency first, dependencyManagement second.
        Path repoB = Files.createDirectory(temp.resolve("same-pom-b"));
        Files.writeString(repoB.resolve("pom.xml"), """
            <project>
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>same-b</artifactId>
              <version>1.0.0</version>
              <dependencies>
                <dependency>
                  <groupId>org.postgresql</groupId>
                  <artifactId>postgresql</artifactId>
                </dependency>
              </dependencies>
              <dependencyManagement>
                <dependencies>
                  <dependency>
                    <groupId>org.postgresql</groupId>
                    <artifactId>postgresql</artifactId>
                    <version>42.7.3</version>
                  </dependency>
                </dependencies>
              </dependencyManagement>
            </project>
            """);
        initGit(repoB);
        List<CodeFact> pkgsB = packages(scan(repoB, temp.resolve("same-pom-b-out")));
        assertEquals(2, pkgsB.size());
        assertEquals(Set.of("dependency-management", "direct-dependency"),
            pkgsB.stream().map(f -> f.properties().get("declarationRole")).collect(Collectors.toSet()));

        // Same-line declarations (including duplicates on the exact same line).
        Path repoLine = Files.createDirectory(temp.resolve("same-line"));
        Files.writeString(repoLine.resolve("pom.xml"),
            "<project><modelVersion>4.0.0</modelVersion><groupId>com.example</groupId><artifactId>same-line</artifactId><version>1.0.0</version>"
                + "<dependencyManagement><dependencies><dependency><groupId>org.postgresql</groupId><artifactId>postgresql</artifactId><version>42.7.3</version></dependency></dependencies></dependencyManagement>"
                + "<dependencies><dependency><groupId>org.postgresql</groupId><artifactId>postgresql</artifactId></dependency><dependency><groupId>org.postgresql</groupId><artifactId>postgresql</artifactId><classifier>tests</classifier><scope>test</scope></dependency></dependencies></project>\n");
        initGit(repoLine);
        List<CodeFact> pkgsLine = packages(scan(repoLine, temp.resolve("same-line-out")));
        assertEquals(3, pkgsLine.size());
        assertEquals(1, pkgsLine.stream().filter(f -> "dependency-management".equals(f.properties().get("declarationRole"))).count());
        assertEquals(2, pkgsLine.stream().filter(f -> "direct-dependency".equals(f.properties().get("declarationRole"))).count());
        assertTrue(pkgsLine.stream().anyMatch(f -> "tests".equals(f.properties().get("classifier")) && "test".equals(f.properties().get("dependencyScope"))));
    }

    @Test
    void sixPairedDeclarationFormsProduceDistinctPayloads() throws Exception {
        Map<String, String> variants = Map.of(
            "direct-jar", """
                <dependencies>
                  <dependency>
                    <groupId>com.example</groupId>
                    <artifactId>shared</artifactId>
                    <version>1.0.0</version>
                  </dependency>
                </dependencies>""",
            "direct-pom", """
                <dependencies>
                  <dependency>
                    <groupId>com.example</groupId>
                    <artifactId>shared</artifactId>
                    <version>1.0.0</version>
                    <type>pom</type>
                  </dependency>
                </dependencies>""",
            "optional", """
                <dependencies>
                  <dependency>
                    <groupId>com.example</groupId>
                    <artifactId>shared</artifactId>
                    <version>1.0.0</version>
                    <optional>true</optional>
                  </dependency>
                </dependencies>""",
            "managed", """
                <dependencyManagement>
                  <dependencies>
                    <dependency>
                      <groupId>com.example</groupId>
                      <artifactId>shared</artifactId>
                      <version>1.0.0</version>
                    </dependency>
                  </dependencies>
                </dependencyManagement>""",
            "inactive-profile", """
                <profiles>
                  <profile>
                    <id>alt</id>
                    <dependencies>
                      <dependency>
                        <groupId>com.example</groupId>
                        <artifactId>shared</artifactId>
                        <version>1.0.0</version>
                      </dependency>
                    </dependencies>
                  </profile>
                </profiles>""",
            "plugin", """
                <build>
                  <plugins>
                    <plugin>
                      <groupId>org.apache.maven.plugins</groupId>
                      <artifactId>maven-antrun-plugin</artifactId>
                      <dependencies>
                        <dependency>
                          <groupId>com.example</groupId>
                          <artifactId>shared</artifactId>
                          <version>1.0.0</version>
                        </dependency>
                      </dependencies>
                    </plugin>
                  </plugins>
                </build>"""
        );

        Map<String, Map<String, String>> normalizedPayloads = new TreeMap<>();
        for (Map.Entry<String, String> entry : variants.entrySet()) {
            Path repo = Files.createDirectory(temp.resolve("pair-" + entry.getKey()));
            Files.writeString(repo.resolve("pom.xml"), """
                <project>
                  <modelVersion>4.0.0</modelVersion>
                  <groupId>com.example</groupId>
                  <artifactId>pair-app</artifactId>
                  <version>1.0.0</version>
                """ + entry.getValue() + "\n</project>\n");
            initGit(repo);
            List<CodeFact> pkgs = packages(scan(repo, temp.resolve("pair-out-" + entry.getKey())));
            assertEquals(1, pkgs.size(), "expected 1 package for " + entry.getKey());
            normalizedPayloads.put(entry.getKey(), pkgs.getFirst().properties());
        }

        // All six variants must produce pairwise distinct payloads.
        assertEquals(6, Set.copyOf(normalizedPayloads.values()).size(),
            "All 6 paired Maven declaration forms must have distinct payloads");
        assertEquals("jar", normalizedPayloads.get("direct-jar").get("type"));
        assertEquals("pom", normalizedPayloads.get("direct-pom").get("type"));
        assertEquals("true", normalizedPayloads.get("optional").get("optional"));
        assertEquals("runtime", normalizedPayloads.get("optional").get("dependencyScope"));
        assertEquals("dependency-management", normalizedPayloads.get("managed").get("declarationRole"));
        assertEquals("profile-dependency", normalizedPayloads.get("inactive-profile").get("declarationRole"));
        assertEquals("unverified", normalizedPayloads.get("inactive-profile").get("profileActivationState"));
        assertEquals("plugin-dependency", normalizedPayloads.get("plugin").get("declarationRole"));
    }

    @Test
    void separatesBomImportsPluginManagementScopesUnresolvedCoordinatesAndDomControls() throws Exception {
        Path repo = Files.createDirectory(temp.resolve("full-maven-controls"));
        Files.writeString(repo.resolve("pom.xml"), """
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>full-app</artifactId>
              <version>1.0.0</version>
              <dependencyManagement>
                <dependencies>
                  <dependency>
                    <groupId>org.springframework.boot</groupId>
                    <artifactId>spring-boot-dependencies</artifactId>
                    <version>3.3.0</version>
                    <type>pom</type>
                    <scope>import</scope>
                  </dependency>
                </dependencies>
              </dependencyManagement>
              <dependencies>
                <!--
                <dependency>
                  <groupId>com.example</groupId>
                  <artifactId>commented-out</artifactId>
                  <version>1.0.0</version>
                </dependency>
                -->
                <dependency>
                  <groupId>  org.junit.jupiter  </groupId>
                  <artifactId><![CDATA[junit-jupiter]]></artifactId>
                  <version>${junit.version}</version>
                  <scope>test</scope>
                  <exclusions>
                    <exclusion>
                      <groupId>com.example</groupId>
                      <artifactId>excluded-transitive</artifactId>
                    </exclusion>
                  </exclusions>
                </dependency>
                <dependency>
                  <groupId>jakarta.servlet</groupId>
                  <artifactId>jakarta.servlet-api</artifactId>
                  <version>6.0.0</version>
                  <scope>provided</scope>
                </dependency>
                <dependency>
                  <groupId>${custom.group}</groupId>
                  <artifactId>dynamic-artifact</artifactId>
                  <version>1.0.0</version>
                </dependency>
              </dependencies>
              <build>
                <pluginManagement>
                  <plugins>
                    <plugin>
                      <groupId>org.codehaus.mojo</groupId>
                      <artifactId>exec-maven-plugin</artifactId>
                      <dependencies>
                        <dependency>
                          <groupId>com.example</groupId>
                          <artifactId>plugin-mgmt-dep</artifactId>
                          <version>2.0.0</version>
                        </dependency>
                      </dependencies>
                    </plugin>
                  </plugins>
                </pluginManagement>
              </build>
              <profiles>
                <profile>
                  <id>default-prof</id>
                  <activation>
                    <activeByDefault>true</activeByDefault>
                  </activation>
                  <dependencyManagement>
                    <dependencies>
                      <dependency>
                        <groupId>com.example</groupId>
                        <artifactId>profile-managed</artifactId>
                        <version>3.0.0</version>
                      </dependency>
                    </dependencies>
                  </dependencyManagement>
                </profile>
              </profiles>
            </project>
            """);
        initGit(repo);

        ScanResult first = scan(repo, temp.resolve("full-out-1"));
        ScanResult second = scan(repo, temp.resolve("full-out-2"));
        assertEquals(first.facts(), second.facts(), "Repeated Maven scans must be deterministic");

        List<CodeFact> pkgs = packages(first);
        assertFalse(pkgs.stream().anyMatch(f -> "com.example:commented-out".equals(f.properties().get("packageName"))));
        assertFalse(pkgs.stream().anyMatch(f -> "com.example:excluded-transitive".equals(f.properties().get("packageName"))));

        CodeFact bom = pkgs.stream()
            .filter(f -> "org.springframework.boot:spring-boot-dependencies".equals(f.properties().get("packageName")))
            .findFirst().orElseThrow();
        assertEquals("bom-import", bom.properties().get("declarationRole"));
        assertEquals("dependencyManagement", bom.properties().get("dependencyScope"));
        assertEquals("pom", bom.properties().get("type"));
        assertEquals("import", bom.properties().get("declaredScope"));
        assertEquals("not-loaded-offline", bom.properties().get("bomResolution"));

        CodeFact junit = pkgs.stream()
            .filter(f -> "org.junit.jupiter:junit-jupiter".equals(f.properties().get("packageName")))
            .findFirst().orElseThrow();
        assertEquals("test", junit.properties().get("dependencyScope"));
        assertEquals("test", junit.properties().get("declaredScope"));
        assertEquals("interpolated-unresolved", junit.properties().get("versionState"));
        assertEquals("true", junit.properties().get("hasExclusions"));

        CodeFact servlet = pkgs.stream()
            .filter(f -> "jakarta.servlet:jakarta.servlet-api".equals(f.properties().get("packageName")))
            .findFirst().orElseThrow();
        assertEquals("build", servlet.properties().get("dependencyScope"));
        assertEquals("provided", servlet.properties().get("declaredScope"));

        CodeFact pluginMgmt = pkgs.stream()
            .filter(f -> "com.example:plugin-mgmt-dep".equals(f.properties().get("packageName")))
            .findFirst().orElseThrow();
        assertEquals("plugin-management-dependency", pluginMgmt.properties().get("declarationRole"));
        assertEquals("pluginManagement", pluginMgmt.properties().get("dependencyScope"));

        CodeFact profManaged = pkgs.stream()
            .filter(f -> "com.example:profile-managed".equals(f.properties().get("packageName")))
            .findFirst().orElseThrow();
        assertEquals("profile-dependency-management", profManaged.properties().get("declarationRole"));
        assertEquals("unverified", profManaged.properties().get("profileActivationState"));
        assertEquals("declared-active-by-default-unverified", profManaged.properties().get("profileActivation"));

        // Unresolved coordinate expression stays explicit and downgraded to Tier3 + AnalysisGap.
        CodeFact unresolvedCoord = pkgs.stream()
            .filter(f -> "dynamic-artifact".equals(f.properties().get("artifactId")))
            .findFirst().orElseThrow();
        assertEquals(EvidenceTiers.TIER3_SYNTAX_OR_TEXTUAL, unresolvedCoord.evidenceTier());
        assertEquals("unresolved-expression", unresolvedCoord.properties().get("coordinateResolution"));
        assertTrue(first.facts().stream().anyMatch(f ->
            FactTypes.ANALYSIS_GAP.equals(f.factType())
                && "MavenUnresolvedCoordinateExpression".equals(f.properties().get("gapKind"))));
    }

    @Test
    void rejectsPrefixedRootEmitsIncompleteCoordinateGapAndSeparatesSameCoordinateAcrossModules() throws Exception {
        Path repo = Files.createDirectory(temp.resolve("multi-and-gaps"));
        Files.createDirectories(repo.resolve("orders"));
        Files.createDirectories(repo.resolve("billing"));
        Files.createDirectories(repo.resolve("prefixed"));
        Files.writeString(repo.resolve("orders/pom.xml"), """
            <project>
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>orders</artifactId>
              <version>1.0.0</version>
              <dependencies>
                <dependency>
                  <groupId>org.postgresql</groupId>
                  <artifactId>postgresql</artifactId>
                  <version>42.7.3</version>
                </dependency>
                <dependency>
                  <artifactId>missing-group</artifactId>
                  <version>1.0.0</version>
                </dependency>
              </dependencies>
            </project>
            """);
        Files.writeString(repo.resolve("billing/pom.xml"), """
            <project>
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>billing</artifactId>
              <version>1.0.0</version>
              <dependencies>
                <dependency>
                  <groupId>org.postgresql</groupId>
                  <artifactId>postgresql</artifactId>
                  <version>42.7.3</version>
                  <scope>runtime</scope>
                </dependency>
              </dependencies>
            </project>
            """);
        Files.writeString(repo.resolve("prefixed/pom.xml"), """
            <m:project xmlns:m="http://maven.apache.org/POM/4.0.0">
              <m:modelVersion>4.0.0</m:modelVersion>
            </m:project>
            """);
        initGit(repo);

        ScanResult result = scan(repo, temp.resolve("multi-and-gaps-out"));
        List<CodeFact> pg = packages(result).stream()
            .filter(f -> "org.postgresql:postgresql".equals(f.properties().get("packageName")))
            .toList();
        assertEquals(2, pg.size());
        assertEquals(Set.of("orders", "billing"),
            pg.stream().map(f -> f.properties().get("modulePath")).collect(Collectors.toSet()));
        assertTrue(result.facts().stream().anyMatch(f ->
            FactTypes.ANALYSIS_GAP.equals(f.factType())
                && "MavenIncompleteDependencyCoordinate".equals(f.properties().get("gapKind"))
                && "orders/pom.xml".equals(f.evidence().filePath())));
        assertTrue(result.facts().stream().anyMatch(f ->
            FactTypes.ANALYSIS_GAP.equals(f.factType())
                && "MavenInvalidRootElement".equals(f.properties().get("gapKind"))
                && "prefixed/pom.xml".equals(f.evidence().filePath())));
    }

    @Test
    void preservesXmlDeclaredEncodingsAndMultilineOpeningTagSpans() throws Exception {
        Path repo = Files.createDirectory(temp.resolve("encoding-and-multiline"));
        Files.createDirectories(repo.resolve("latin1"));
        Files.createDirectories(repo.resolve("utf16"));

        String latin1Pom = """
            <?xml version="1.0" encoding="ISO-8859-1"?>
            <project
              xmlns="http://maven.apache.org/POM/4.0.0"
              xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>latin1-app</artifactId>
              <version>1.0.0</version>
              <description>Caf\u00e9 service</description>
              <dependencies>
                <dependency
                  xmlns:custom="http://example.invalid/ns">
                  <groupId>org.postgresql</groupId>
                  <artifactId>postgresql</artifactId>
                  <version>42.7.3</version>
                </dependency>
              </dependencies>
            </project>
            """;
        Files.write(repo.resolve("latin1/pom.xml"), latin1Pom.getBytes(java.nio.charset.StandardCharsets.ISO_8859_1));

        String utf16Pom = """
            <?xml version="1.0" encoding="UTF-16"?>
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>utf16-app</artifactId>
              <version>1.0.0</version>
              <dependencies>
                <dependency>
                  <groupId>com.h2database</groupId>
                  <artifactId>h2</artifactId>
                  <version>2.2.224</version>
                </dependency>
              </dependencies>
            </project>
            """;
        Files.write(repo.resolve("utf16/pom.xml"), utf16Pom.getBytes(java.nio.charset.StandardCharsets.UTF_16));
        initGit(repo);

        ScanResult result = scan(repo, temp.resolve("encoding-and-multiline-out"));
        assertFalse(result.manifest().knownGaps().stream().anyMatch(g -> g.startsWith("MavenParseFailed")));

        CodeFact latin1Project = result.facts().stream()
            .filter(f -> FactTypes.PROJECT_DECLARED.equals(f.factType()) && "latin1/pom.xml".equals(f.evidence().filePath()))
            .findFirst().orElseThrow();
        assertEquals(2, latin1Project.evidence().startLine(), "Multiline <project> must start at line 2, not closing '>' line 4");
        assertEquals(18, latin1Project.evidence().endLine());

        CodeFact latin1Dep = packages(result).stream()
            .filter(f -> "latin1/pom.xml".equals(f.evidence().filePath()))
            .findFirst().orElseThrow();
        assertEquals("org.postgresql:postgresql", latin1Dep.properties().get("packageName"));
        assertEquals(11, latin1Dep.evidence().startLine(), "Multiline <dependency> must start at line 11, not line 12");
        assertEquals(16, latin1Dep.evidence().endLine());

        CodeFact utf16Dep = packages(result).stream()
            .filter(f -> "utf16/pom.xml".equals(f.evidence().filePath()))
            .findFirst().orElseThrow();
        assertEquals("com.h2database:h2", utf16Dep.properties().get("packageName"));
        assertEquals(8, utf16Dep.evidence().startLine());
        assertEquals(12, utf16Dep.evidence().endLine());
    }

    @Test
    void preservesOptionalScopedDependenciesAndDefaultMavenPluginGroupId() throws Exception {
        Path repo = Files.createDirectory(temp.resolve("optional-and-default-plugin"));
        Files.writeString(repo.resolve("pom.xml"), """
            <project>
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>opt-plugin</artifactId>
              <version>1.0.0</version>
              <dependencies>
                <dependency>
                  <groupId>com.example</groupId>
                  <artifactId>opt-test</artifactId>
                  <version>1.0.0</version>
                  <scope>test</scope>
                  <optional>true</optional>
                </dependency>
                <dependency>
                  <groupId>com.example</groupId>
                  <artifactId>opt-provided</artifactId>
                  <version>1.0.0</version>
                  <scope>provided</scope>
                  <optional>true</optional>
                </dependency>
              </dependencies>
              <build>
                <plugins>
                  <plugin>
                    <artifactId>maven-compiler-plugin</artifactId>
                    <dependencies>
                      <dependency>
                        <groupId>com.example</groupId>
                        <artifactId>compiler-helper</artifactId>
                        <version>1.0.0</version>
                      </dependency>
                    </dependencies>
                  </plugin>
                </plugins>
              </build>
            </project>
            """);
        initGit(repo);

        List<CodeFact> pkgs = packages(scan(repo, temp.resolve("opt-plugin-out")));
        CodeFact optTest = pkgs.stream().filter(f -> "opt-test".equals(f.properties().get("artifactId"))).findFirst().orElseThrow();
        assertEquals("true", optTest.properties().get("optional"));
        assertEquals("test", optTest.properties().get("dependencyScope"));
        assertEquals("test", optTest.properties().get("declaredScope"));

        CodeFact optProvided = pkgs.stream().filter(f -> "opt-provided".equals(f.properties().get("artifactId"))).findFirst().orElseThrow();
        assertEquals("true", optProvided.properties().get("optional"));
        assertEquals("build", optProvided.properties().get("dependencyScope"));
        assertEquals("provided", optProvided.properties().get("declaredScope"));

        CodeFact helper = pkgs.stream().filter(f -> "compiler-helper".equals(f.properties().get("artifactId"))).findFirst().orElseThrow();
        assertEquals("org.apache.maven.plugins:maven-compiler-plugin", helper.properties().get("pluginCoordinate"));
    }

    @Test
    void handlesBomOnlyRoleInheritsParentPrefixedChildSectionsStandaloneCrInvalidRootSpanAndSafeGaps() throws Exception {
        Path repo = Files.createDirectory(temp.resolve("sourcery-controls"));
        Files.createDirectories(repo.resolve("bom"));
        Files.createDirectories(repo.resolve("child-no-reactor"));
        Files.createDirectories(repo.resolve("prefixed-children"));
        Files.createDirectories(repo.resolve("cr-only"));
        Files.createDirectories(repo.resolve("invalid-root-prolog"));

        // Standalone BOM with packaging=pom and no <modules> must NOT claim parent role.
        Files.writeString(repo.resolve("bom/pom.xml"), """
            <project>
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>standalone-bom</artifactId>
              <version>1.0.0</version>
              <packaging>pom</packaging>
            </project>
            """);

        // Project with <parent> not listed in any aggregator's <modules> must NOT claim reactor module.
        Files.writeString(repo.resolve("child-no-reactor/pom.xml"), """
            <project>
              <modelVersion>4.0.0</modelVersion>
              <parent>
                <groupId>com.example</groupId>
                <artifactId>external-parent</artifactId>
                <version>1.0.0</version>
              </parent>
              <artifactId>independent-child</artifactId>
              <dependencies>
                <dependency>
                  <groupId>${bad}\n<b>inject</b></groupId>
                  <artifactId>safe-gap-test</artifactId>
                  <version>1.0.0</version>
                </dependency>
              </dependencies>
            </project>
            """);

        // Prefixed child sections under unprefixed <project> must still be extracted for Maven POM namespace,
        // while foreign namespaces must NOT fabricate dependency facts.
        Files.writeString(repo.resolve("prefixed-children/pom.xml"), """
            <project xmlns:m="http://maven.apache.org/POM/4.0.0" xmlns:x="http://example.invalid/foreign">
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>prefixed-child-app</artifactId>
              <version>1.0.0</version>
              <m:dependencies>
                <m:dependency>
                  <m:groupId>org.slf4j</m:groupId>
                  <m:artifactId>slf4j-api</m:artifactId>
                  <m:version>2.0.13</m:version>
                </m:dependency>
              </m:dependencies>
              <x:dependencies>
                <x:dependency>
                  <x:groupId>com.example</x:groupId>
                  <x:artifactId>foreign-phantom</x:artifactId>
                  <x:version>1.0.0</x:version>
                </x:dependency>
              </x:dependencies>
            </project>
            """);

        // BOM-less UTF-16LE POM must decode cleanly and keep accurate opening-tag line spans.
        Files.createDirectories(repo.resolve("utf16le-nobom"));
        String utf16LePom = """
            <?xml version="1.0" encoding="UTF-16LE"?>
            <project xmlns="http://maven.apache.org/POM/4.0.0">
              <modelVersion>4.0.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>utf16le-app</artifactId>
              <version>1.0.0</version>
              <dependencies>
                <dependency
                  xmlns:k="http://example.invalid/k">
                  <groupId>com.example</groupId>
                  <artifactId>utf16le-dep</artifactId>
                  <version>1.0.0</version>
                </dependency>
              </dependencies>
            </project>
            """;
        Files.write(repo.resolve("utf16le-nobom/pom.xml"), utf16LePom.getBytes(java.nio.charset.StandardCharsets.UTF_16LE));

        // Maven 4.1.0 POM namespace must also be recognized.
        Files.createDirectories(repo.resolve("maven41"));
        Files.writeString(repo.resolve("maven41/pom.xml"), """
            <project xmlns="http://maven.apache.org/POM/4.1.0">
              <modelVersion>4.1.0</modelVersion>
              <groupId>com.example</groupId>
              <artifactId>maven41-app</artifactId>
              <version>1.0.0</version>
              <dependencies>
                <dependency>
                  <groupId>org.apache.commons</groupId>
                  <artifactId>commons-lang3</artifactId>
                  <version>3.17.0</version>
                </dependency>
              </dependencies>
            </project>
            """);

        // Standalone CR line endings must slice per-dependency snippets instead of hashing the whole POM.
        String crPom = "<project>\r<modelVersion>4.0.0</modelVersion>\r<groupId>com.example</groupId>\r<artifactId>cr-app</artifactId>\r<version>1.0.0</version>\r<dependencies>\r<dependency>\r<groupId>com.example</groupId>\r<artifactId>cr-a</artifactId>\r<version>1.0.0</version>\r</dependency>\r<dependency>\r<groupId>com.example</groupId>\r<artifactId>cr-b</artifactId>\r<version>2.0.0</version>\r</dependency>\r</dependencies>\r</project>\r";
        Files.writeString(repo.resolve("cr-only/pom.xml"), crPom);

        // Prefixed root after XML prolog + comment must point gap span at line 3 and still emit MavenLockfileUnavailable.
        Files.writeString(repo.resolve("invalid-root-prolog/pom.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <!-- prolog comment -->
            <m:project xmlns:m="http://maven.apache.org/POM/4.0.0">
              <m:modelVersion>4.0.0</m:modelVersion>
            </m:project>
            """);
        initGit(repo);

        ScanResult result = scan(repo, temp.resolve("sourcery-controls-out"));

        CodeFact bomProject = result.facts().stream()
            .filter(f -> FactTypes.PROJECT_DECLARED.equals(f.factType()) && "bom/pom.xml".equals(f.evidence().filePath()))
            .findFirst().orElseThrow();
        assertEquals("pom-only", bomProject.properties().get("projectRole"));

        CodeFact childProject = result.facts().stream()
            .filter(f -> FactTypes.PROJECT_DECLARED.equals(f.factType()) && "child-no-reactor/pom.xml".equals(f.evidence().filePath()))
            .findFirst().orElseThrow();
        assertEquals("inherits-parent", childProject.properties().get("projectRole"));

        // Raw markup / newlines from unresolved coordinate must never leak into manifest gaps or report.md.
        assertFalse(result.manifest().knownGaps().stream().anyMatch(g -> g.contains("<b>inject</b>") || g.contains("\n")));
        String reportMd = Files.readString(temp.resolve("sourcery-controls-out/report.md"));
        assertFalse(reportMd.contains("<b>inject</b>"));

        assertTrue(packages(result).stream().anyMatch(f ->
            "prefixed-children/pom.xml".equals(f.evidence().filePath())
                && "org.slf4j:slf4j-api".equals(f.properties().get("packageName"))));
        assertFalse(packages(result).stream().anyMatch(f ->
            "com.example:foreign-phantom".equals(f.properties().get("packageName"))));

        CodeFact utf16LeDep = packages(result).stream()
            .filter(f -> "utf16le-nobom/pom.xml".equals(f.evidence().filePath()))
            .findFirst().orElseThrow();
        assertEquals("com.example:utf16le-dep", utf16LeDep.properties().get("packageName"));
        assertEquals(8, utf16LeDep.evidence().startLine());
        assertEquals(13, utf16LeDep.evidence().endLine());

        assertTrue(packages(result).stream().anyMatch(f ->
            "maven41/pom.xml".equals(f.evidence().filePath())
                && "org.apache.commons:commons-lang3".equals(f.properties().get("packageName"))));

        List<CodeFact> crDeps = packages(result).stream()
            .filter(f -> "cr-only/pom.xml".equals(f.evidence().filePath()))
            .toList();
        assertEquals(2, crDeps.size());
        assertNotEquals(crDeps.get(0).evidence().snippetHash(), crDeps.get(1).evidence().snippetHash());

        CodeFact invalidRootGap = result.facts().stream()
            .filter(f -> FactTypes.ANALYSIS_GAP.equals(f.factType())
                && "MavenInvalidRootElement".equals(f.properties().get("gapKind"))
                && "invalid-root-prolog/pom.xml".equals(f.evidence().filePath()))
            .findFirst().orElseThrow();
        assertEquals(3, invalidRootGap.evidence().startLine());
        assertEquals(5, invalidRootGap.evidence().endLine());
        assertTrue(result.manifest().knownGaps().contains("MavenLockfileUnavailable: invalid-root-prolog/pom.xml"));
    }

    private static List<CodeFact> packages(ScanResult result) {
        return result.facts().stream()
            .filter(f -> FactTypes.PACKAGE_REFERENCED.equals(f.factType()))
            .toList();
    }

    private static ScanResult scan(Path repo, Path out) throws Exception {
        return new ScanEngine().scan(new ScanOptions(repo, out, List.of(), List.of(), List.of(), 1024 * 1024, false, "all"));
    }

    private static void initGit(Path repo) throws Exception {
        run(repo, "git", "init");
        run(repo, "git", "config", "user.email", "test@example.invalid");
        run(repo, "git", "config", "user.name", "TraceMap Test");
        run(repo, "git", "add", ".");
        run(repo, "git", "commit", "-m", "initial");
    }

    private static void run(Path cwd, String... command) throws Exception {
        Process process = new ProcessBuilder(command)
            .directory(cwd.toFile())
            .redirectErrorStream(true)
            .start();
        assertTrue(process.waitFor(30, TimeUnit.SECONDS), "command timed out: " + String.join(" ", command));
        String output = new String(process.getInputStream().readAllBytes());
        assertEquals(0, process.exitValue(), output);
    }
}
