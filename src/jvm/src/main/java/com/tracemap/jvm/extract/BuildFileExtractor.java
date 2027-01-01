package com.tracemap.jvm.extract;

import com.fasterxml.jackson.databind.JsonNode;
import com.tracemap.jvm.facts.FactFactory;
import com.tracemap.jvm.model.CodeFact;
import com.tracemap.jvm.model.EvidenceTiers;
import com.tracemap.jvm.model.FactTypes;
import com.tracemap.jvm.model.FileInventoryItem;
import com.tracemap.jvm.model.RuleIds;
import com.tracemap.jvm.model.ScanManifest;
import com.tracemap.jvm.model.ScannerVersions;
import com.tracemap.jvm.scan.AnalysisGapCollector;
import com.tracemap.jvm.util.Hashes;
import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.nio.charset.Charset;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Deque;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import javax.xml.parsers.DocumentBuilderFactory;
import javax.xml.parsers.SAXParser;
import javax.xml.parsers.SAXParserFactory;
import org.w3c.dom.Document;
import org.w3c.dom.Element;
import org.w3c.dom.Node;
import org.w3c.dom.NodeList;
import org.xml.sax.Attributes;
import org.xml.sax.InputSource;
import org.xml.sax.Locator;
import org.xml.sax.helpers.DefaultHandler;

public final class BuildFileExtractor {
    private static final Pattern GRADLE_COORDINATE = Pattern.compile("\\b([A-Za-z][A-Za-z0-9_]*)\\s*\\(?\\s*['\"]([A-Za-z0-9_.-]+):([A-Za-z0-9_.-]+):([^'\"]+)['\"]");
    private static final Pattern GRADLE_GROUP = Pattern.compile("\\bgroup\\s*=\\s*['\"]([^'\"]+)['\"]");
    private static final Pattern GRADLE_VERSION = Pattern.compile("\\bversion\\s*=\\s*['\"]([^'\"]+)['\"]");
    private static final Pattern GRADLE_INCLUDE = Pattern.compile("\\binclude\\s*\\(?\\s*['\"]([^'\"]+)['\"]");

    private BuildFileExtractor() {
    }

    public static List<CodeFact> extract(ScanManifest manifest, List<FileInventoryItem> files, AnalysisGapCollector gaps) {
        List<CodeFact> facts = new ArrayList<>();
        java.util.Set<java.nio.file.Path> reactorModules = collectReactorModulePoms(files);
        for (FileInventoryItem file : files) {
            if (file.skipped()) {
                continue;
            }
            switch (file.kind()) {
                case "MavenProject" -> extractMaven(manifest, file, reactorModules, facts, gaps);
                case "GradleBuild", "GradleSettings" -> extractGradle(manifest, file, facts, gaps);
                default -> {
                }
            }
        }
        return facts;
    }

    private static java.util.Set<java.nio.file.Path> collectReactorModulePoms(List<FileInventoryItem> files) {
        java.util.Set<java.nio.file.Path> modules = new java.util.HashSet<>();
        for (FileInventoryItem file : files) {
            if (file.skipped() || !"MavenProject".equals(file.kind())) {
                continue;
            }
            try {
                byte[] rawBytes = Files.readAllBytes(file.absolutePath());
                String decodedText = decodeXmlText(rawBytes);
                Document document = parseXmlWithLines(rawBytes, decodedText);
                Element project = document.getDocumentElement();
                if (project == null || !"project".equals(project.getTagName())) {
                    continue;
                }
                Element modulesEl = firstDirectChild(project, "modules");
                if (modulesEl == null) {
                    continue;
                }
                var pomDir = file.absolutePath().getParent();
                if (pomDir == null) {
                    continue;
                }
                for (Element moduleEl : directChildren(modulesEl, "module")) {
                    String modText = moduleEl.getTextContent();
                    if (modText == null || modText.isBlank()) {
                        continue;
                    }
                    String trimmed = modText.trim();
                    var candidate = pomDir.resolve(trimmed).normalize();
                    if (Files.isDirectory(candidate)) {
                        candidate = candidate.resolve("pom.xml").normalize();
                    } else if (!candidate.getFileName().toString().endsWith(".xml")) {
                        candidate = candidate.resolve("pom.xml").normalize();
                    }
                    modules.add(candidate.toAbsolutePath().normalize());
                }
            } catch (Exception ignored) {
                // Parse failures are reported during extractMaven.
            }
        }
        return modules;
    }

    private static final Pattern XML_ENCODING_DECL = Pattern.compile("<\\?xml\\b[^>]*\\bencoding\\s*=\\s*['\"]([^'\"]+)['\"]");
    private static final java.util.Set<String> MAVEN_POM_NAMESPACES = java.util.Set.of(
        "http://maven.apache.org/POM/4.0.0",
        "http://maven.apache.org/POM/4.1.0");

    private static void extractMaven(
        ScanManifest manifest,
        FileInventoryItem file,
        java.util.Set<java.nio.file.Path> reactorModules,
        List<CodeFact> facts,
        AnalysisGapCollector gaps) {
        try {
            byte[] rawBytes = Files.readAllBytes(file.absolutePath());
            String decodedText = decodeXmlText(rawBytes);
            String[] sourceLines = decodedText.split("\r\n|\n|\r", -1);
            Document document = parseXmlWithLines(rawBytes, decodedText);
            Element project = document.getDocumentElement();
            if (project == null || !"project".equals(project.getTagName())) {
                int rootStart = project == null ? 1 : elementStartLine(project);
                int rootEnd = project == null ? 1 : elementEndLine(project);
                String message = "Maven POM root element must be unprefixed <project>";
                facts.add(mavenGap(manifest, file, rootStart, rootEnd, sourceLines, "MavenInvalidRootElement", message, Map.of()));
                gaps.add("MavenInvalidRootElement: " + file.relativePath());
                facts.add(mavenLockfileCapabilityGap(manifest, file));
                gaps.add("MavenLockfileUnavailable: " + file.relativePath());
                return;
            }
            String groupId = firstDirectText(project, "groupId");
            String artifactId = firstDirectText(project, "artifactId");
            String version = firstDirectText(project, "version");
            String packaging = firstDirectText(project, "packaging");
            Element parent = firstDirectChild(project, "parent");
            String parentCoordinate = null;
            if (parent != null) {
                String parentGroup = firstDirectText(parent, "groupId");
                String parentArtifact = firstDirectText(parent, "artifactId");
                String parentVersion = firstDirectText(parent, "version");
                if (parentGroup != null || parentArtifact != null) {
                    parentCoordinate = safe(parentGroup) + ":" + safe(parentArtifact) + (parentVersion != null ? ":" + parentVersion : "");
                }
                if (groupId == null) groupId = parentGroup;
                if (version == null) version = parentVersion;
                String relativePath = firstDirectText(parent, "relativePath");
                if (relativePath != null && !relativePath.isBlank()) {
                    var parentPath = file.absolutePath().getParent().resolve(relativePath).normalize();
                    if (!Files.exists(parentPath)) {
                        gaps.add("ParentPomNotLocal: " + file.relativePath());
                    }
                }
            }
            Element modulesElement = firstDirectChild(project, "modules");
            boolean isAggregator = modulesElement != null && !directChildren(modulesElement, "module").isEmpty();
            boolean isReactorModule = reactorModules.contains(file.absolutePath().toAbsolutePath().normalize());
            boolean hasParent = parent != null;
            boolean isPomPackaging = "pom".equalsIgnoreCase(packaging);
            String projectRole;
            if (isAggregator && isReactorModule) {
                projectRole = "aggregator-and-module";
            } else if (isAggregator) {
                projectRole = "aggregator";
            } else if (isReactorModule) {
                projectRole = "module";
            } else if (isPomPackaging) {
                projectRole = "pom-only";
            } else if (hasParent) {
                projectRole = "inherits-parent";
            } else {
                projectRole = "standalone";
            }
            String modulePath = moduleDirectory(file.relativePath());
            String packageName = safe(groupId) + ":" + safe(artifactId);

            int projectStart = elementStartLine(project);
            int projectEnd = elementEndLine(project);
            Map<String, String> projectProps = props(
                "buildTool", "maven",
                "ecosystem", "maven",
                "groupId", safe(groupId),
                "artifactId", safe(artifactId),
                "version", safe(version),
                "packaging", packaging == null ? "jar" : packaging,
                "modulePath", modulePath,
                "projectRole", projectRole,
                "name", packageName,
                "manifestKind", "pom.xml",
                "packageManager", "maven",
                "sourceKind", "build-file");
            if (parentCoordinate != null) {
                projectProps.put("parentCoordinate", parentCoordinate);
            }
            facts.add(FactFactory.create(
                manifest,
                FactTypes.PROJECT_DECLARED,
                RuleIds.BUILD_FILE,
                EvidenceTiers.TIER2_STRUCTURAL,
                FactFactory.evidence(file.relativePath(), projectStart, projectEnd, snippetHash(sourceLines, projectStart, projectEnd), "BuildFileExtractor", ScannerVersions.BUILD_FILE),
                file.relativePath(),
                null,
                packageName,
                null,
                projectProps));

            int[] ordinalCounter = new int[] { 0 };
            MavenPomContext pomCtx = new MavenPomContext(manifest, file, sourceLines, packageName, modulePath, projectRole, facts, gaps, ordinalCounter);

            // 1. Direct project dependencies (<project>/<dependencies>/<dependency>).
            extractDependencyList(pomCtx, firstDirectChild(project, "dependencies"),
                "direct-dependency", "project.dependencies", "direct", "none", null, null, null);

            // 2. Managed project dependencies (<project>/<dependencyManagement>/<dependencies>/<dependency>).
            Element depMgmt = firstDirectChild(project, "dependencyManagement");
            if (depMgmt != null) {
                extractDependencyList(pomCtx, firstDirectChild(depMgmt, "dependencies"),
                    "dependency-management", "project.dependencyManagement.dependencies", "managed", "dependencyManagement", null, null, null);
            }

            // 3. Build plugin and pluginManagement dependencies.
            extractBuildPlugins(pomCtx, firstDirectChild(project, "build"), "project.build", false, null, null);

            // 4. Profiles (<project>/<profiles>/<profile>) — never evaluated or assumed active.
            Element profiles = firstDirectChild(project, "profiles");
            if (profiles != null) {
                for (Element profile : directChildren(profiles, "profile")) {
                    String profileId = firstDirectText(profile, "id");
                    if (profileId == null || profileId.isBlank()) {
                        profileId = "<unnamed-profile>";
                    }
                    String activation = profileActivationKind(firstDirectChild(profile, "activation"));
                    extractDependencyList(pomCtx, firstDirectChild(profile, "dependencies"),
                        "profile-dependency", "project.profiles.profile.dependencies", "profile-unverified", "none",
                        null, profileId, activation);
                    Element profileDepMgmt = firstDirectChild(profile, "dependencyManagement");
                    if (profileDepMgmt != null) {
                        extractDependencyList(pomCtx, firstDirectChild(profileDepMgmt, "dependencies"),
                            "profile-dependency-management", "project.profiles.profile.dependencyManagement.dependencies",
                            "profile-unverified", "dependencyManagement", null, profileId, activation);
                    }
                    extractBuildPlugins(pomCtx, firstDirectChild(profile, "build"), "project.profiles.profile.build", true, profileId, activation);
                }
            }

            facts.add(mavenLockfileCapabilityGap(manifest, file));
            gaps.add("MavenLockfileUnavailable: " + file.relativePath());
        } catch (Exception exception) {
            gaps.add("MavenParseFailed: " + file.relativePath() + " (" + exception.getClass().getSimpleName() + ")");
        }
    }

    private record MavenPomContext(
        ScanManifest manifest,
        FileInventoryItem file,
        String[] sourceLines,
        String projectName,
        String modulePath,
        String projectRole,
        List<CodeFact> facts,
        AnalysisGapCollector gaps,
        int[] ordinalCounter) {
    }

    private static void extractBuildPlugins(
        MavenPomContext ctx,
        Element build,
        String buildSectionPrefix,
        boolean inProfile,
        String profileId,
        String profileActivation) {
        if (build == null) {
            return;
        }
        Element plugins = firstDirectChild(build, "plugins");
        if (plugins != null) {
            for (Element plugin : directChildren(plugins, "plugin")) {
                String pluginCoord = pluginCoordinate(plugin);
                extractDependencyList(ctx, firstDirectChild(plugin, "dependencies"),
                    inProfile ? "profile-plugin-dependency" : "plugin-dependency",
                    buildSectionPrefix + ".plugins.plugin.dependencies",
                    inProfile ? "profile-unverified" : "plugin",
                    "none",
                    pluginCoord,
                    profileId,
                    profileActivation);
            }
        }
        Element pluginMgmt = firstDirectChild(build, "pluginManagement");
        if (pluginMgmt != null) {
            Element managedPlugins = firstDirectChild(pluginMgmt, "plugins");
            if (managedPlugins != null) {
                for (Element plugin : directChildren(managedPlugins, "plugin")) {
                    String pluginCoord = pluginCoordinate(plugin);
                    extractDependencyList(ctx, firstDirectChild(plugin, "dependencies"),
                        inProfile ? "profile-plugin-management-dependency" : "plugin-management-dependency",
                        buildSectionPrefix + ".pluginManagement.plugins.plugin.dependencies",
                        inProfile ? "profile-unverified" : "plugin",
                        "pluginManagement",
                        pluginCoord,
                        profileId,
                        profileActivation);
                }
            }
        }
    }

    private static String pluginCoordinate(Element plugin) {
        String pg = firstDirectText(plugin, "groupId");
        String pa = firstDirectText(plugin, "artifactId");
        return (pg == null ? "org.apache.maven.plugins" : pg) + ":" + safe(pa);
    }

    private static String profileActivationKind(Element activation) {
        if (activation == null) {
            return "explicit-id-unverified";
        }
        String activeByDefault = firstDirectText(activation, "activeByDefault");
        if ("true".equalsIgnoreCase(activeByDefault)) {
            return "declared-active-by-default-unverified";
        }
        return "conditional-unverified";
    }

    private static void extractDependencyList(
        MavenPomContext ctx,
        Element dependenciesElement,
        String baseRole,
        String sectionPath,
        String directness,
        String managementProvenance,
        String pluginCoordinate,
        String profileId,
        String profileActivation) {
        if (dependenciesElement == null) {
            return;
        }
        for (Element dep : directChildren(dependenciesElement, "dependency")) {
            int ordinal = ++ctx.ordinalCounter()[0];
            int startLine = elementStartLine(dep);
            int endLine = elementEndLine(dep);
            String depGroup = firstDirectText(dep, "groupId");
            String depArtifact = firstDirectText(dep, "artifactId");
            String depVersion = firstDirectText(dep, "version");
            String depScope = firstDirectText(dep, "scope");
            String depType = firstDirectText(dep, "type");
            String depClassifier = firstDirectText(dep, "classifier");
            String depOptional = firstDirectText(dep, "optional");
            Element exclusions = firstDirectChild(dep, "exclusions");
            int exclusionCount = exclusions == null ? 0 : directChildren(exclusions, "exclusion").size();

            if (depGroup == null || depArtifact == null) {
                String message = "Maven dependency missing groupId or artifactId in " + sectionPath;
                ctx.facts().add(mavenGap(ctx.manifest(), ctx.file(), startLine, endLine, ctx.sourceLines(),
                    "MavenIncompleteDependencyCoordinate", message,
                    props("declarationOrdinal", String.valueOf(ordinal), "declarationRole", baseRole, "sectionPath", sectionPath)));
                ctx.gaps().add("MavenIncompleteDependencyCoordinate: " + ctx.file().relativePath() + ":" + startLine);
                continue;
            }

            String effectiveType = depType == null ? "jar" : depType;
            boolean isOptional = "true".equalsIgnoreCase(depOptional);
            boolean isBomImport = ("dependency-management".equals(baseRole) || "profile-dependency-management".equals(baseRole))
                && "pom".equalsIgnoreCase(effectiveType)
                && "import".equalsIgnoreCase(depScope);
            String effectiveRole = isBomImport
                ? ("profile-dependency-management".equals(baseRole) ? "profile-bom-import" : "bom-import")
                : baseRole;
            String effectiveMgmtProvenance = isBomImport ? "bom-import" : managementProvenance;

            boolean unresolvedCoordinate = depGroup.contains("${") || depArtifact.contains("${");
            if (unresolvedCoordinate) {
                String coordRaw = depGroup + ":" + depArtifact;
                String coordHash = Hashes.sha256(coordRaw, 32);
                String message = "Unresolved Maven coordinate expression in " + sectionPath;
                ctx.facts().add(mavenGap(ctx.manifest(), ctx.file(), startLine, endLine, ctx.sourceLines(),
                    "MavenUnresolvedCoordinateExpression", message,
                    props("coordinateHash", coordHash, "declarationOrdinal", String.valueOf(ordinal),
                        "declarationRole", effectiveRole, "sectionPath", sectionPath)));
                ctx.gaps().add("DynamicBuildValue: " + ctx.file().relativePath() + ":" + startLine + " (" + effectiveRole + ", coordinateHash=" + coordHash.substring(0, 16) + ")");
            }
            if (depVersion != null && depVersion.contains("${")) {
                String coordHash = Hashes.sha256(depGroup + ":" + depArtifact, 16);
                ctx.gaps().add("DynamicBuildValue: " + ctx.file().relativePath() + ":" + startLine + " (version, coordinateHash=" + coordHash + ")");
            }

            String dependencyName = depGroup + ":" + depArtifact;
            String resolvedScope = mavenEffectiveScope(effectiveRole, depScope);
            String legacyDependencyGroup = "direct-dependency".equals(effectiveRole) ? safe(depScope) : effectiveRole;
            String versionState = depVersion == null
                ? "omitted-or-managed"
                : depVersion.contains("${")
                    ? "interpolated-unresolved"
                    : "declared-literal";

            Map<String, String> depProps = props(
                "artifactId", depArtifact,
                "buildTool", "maven",
                "coordinateResolution", unresolvedCoordinate ? "unresolved-expression" : "declared-literal",
                "declarationOrdinal", String.valueOf(ordinal),
                "declarationRole", effectiveRole,
                "declaredScope", safe(depScope),
                "dependencyGroup", legacyDependencyGroup,
                "dependencyScope", resolvedScope,
                "directness", directness,
                "ecosystem", "maven",
                "groupId", depGroup,
                "managementProvenance", effectiveMgmtProvenance,
                "manifestKind", "pom.xml",
                "modulePath", ctx.modulePath(),
                "name", dependencyName,
                "optional", isOptional ? "true" : "false",
                "packageManager", "maven",
                "packageName", dependencyName,
                "projectRole", ctx.projectRole(),
                "sectionPath", sectionPath,
                "sourceKind", "build-file",
                "surfaceKind", "package-config",
                "type", effectiveType,
                "versionState", versionState);
            if (depClassifier != null) {
                depProps.put("classifier", depClassifier);
            }
            if (exclusionCount > 0) {
                depProps.put("hasExclusions", "true");
                depProps.put("exclusionCount", String.valueOf(exclusionCount));
            }
            if (isBomImport) {
                depProps.put("bomImport", "true");
                depProps.put("bomResolution", "not-loaded-offline");
            }
            if (pluginCoordinate != null) {
                depProps.put("pluginCoordinate", pluginCoordinate);
            }
            if (profileId != null) {
                depProps.put("profileId", profileId);
                depProps.put("profileActivation", profileActivation);
                depProps.put("profileActivationState", "unverified");
            }
            putVersion(depProps, depVersion);

            String tier = unresolvedCoordinate ? EvidenceTiers.TIER3_SYNTAX_OR_TEXTUAL : EvidenceTiers.TIER2_STRUCTURAL;
            ctx.facts().add(FactFactory.create(
                ctx.manifest(),
                FactTypes.PACKAGE_REFERENCED,
                RuleIds.BUILD_FILE,
                tier,
                FactFactory.evidence(ctx.file().relativePath(), startLine, endLine, snippetHash(ctx.sourceLines(), startLine, endLine), "BuildFileExtractor", ScannerVersions.BUILD_FILE),
                ctx.file().relativePath(),
                ctx.projectName(),
                dependencyName,
                null,
                depProps));
        }
    }

    private static String mavenEffectiveScope(String role, String declaredScope) {
        return switch (role) {
            case "direct-dependency" -> mavenScope(declaredScope);
            case "dependency-management", "bom-import" -> "dependencyManagement";
            case "plugin-dependency" -> "build";
            case "plugin-management-dependency" -> "pluginManagement";
            case "profile-dependency" -> "profile";
            case "profile-dependency-management", "profile-bom-import" -> "profileDependencyManagement";
            case "profile-plugin-dependency" -> "profileBuild";
            case "profile-plugin-management-dependency" -> "profilePluginManagement";
            default -> "unknown";
        };
    }

    private static CodeFact mavenGap(
        ScanManifest manifest,
        FileInventoryItem file,
        int startLine,
        int endLine,
        String[] sourceLines,
        String gapKind,
        String message,
        Map<String, String> extraProps) {
        Map<String, String> gapProps = new LinkedHashMap<>();
        gapProps.put("gapKind", gapKind);
        gapProps.put("message", message);
        gapProps.put("messageHash", Hashes.sha256(message, 32));
        gapProps.putAll(extraProps);
        return FactFactory.create(
            manifest,
            FactTypes.ANALYSIS_GAP,
            RuleIds.BUILD_FILE,
            EvidenceTiers.TIER4_UNKNOWN,
            FactFactory.evidence(file.relativePath(), startLine, endLine, snippetHash(sourceLines, startLine, endLine), "BuildFileExtractor", ScannerVersions.BUILD_FILE),
            file.relativePath(),
            null,
            gapKind + ":" + file.relativePath() + ":" + startLine,
            null,
            gapProps);
    }

    private static String decodeXmlText(byte[] rawBytes) {
        Charset charset = detectXmlCharset(rawBytes);
        String decoded = new String(rawBytes, charset);
        if (!decoded.isEmpty() && decoded.charAt(0) == '\uFEFF') {
            return decoded.substring(1);
        }
        return decoded;
    }

    private static Charset detectXmlCharset(byte[] rawBytes) {
        if (rawBytes.length >= 2) {
            int b0 = rawBytes[0] & 0xFF;
            int b1 = rawBytes[1] & 0xFF;
            if (b0 == 0xFE && b1 == 0xFF) {
                return StandardCharsets.UTF_16BE;
            }
            if (b0 == 0xFF && b1 == 0xFE) {
                return StandardCharsets.UTF_16LE;
            }
            if (rawBytes.length >= 3 && b0 == 0xEF && b1 == 0xBB && (rawBytes[2] & 0xFF) == 0xBF) {
                return StandardCharsets.UTF_8;
            }
            if (rawBytes.length >= 4) {
                int b2 = rawBytes[2] & 0xFF;
                int b3 = rawBytes[3] & 0xFF;
                // XML 1.0 Appendix F BOM-less UTF-16BE / UTF-16LE auto-detection ("<?" or "<p").
                if (b0 == 0x00 && b1 == 0x3C && b2 == 0x00 && b3 != 0x00) {
                    return StandardCharsets.UTF_16BE;
                }
                if (b0 == 0x3C && b1 == 0x00 && b2 != 0x00 && b3 == 0x00) {
                    return StandardCharsets.UTF_16LE;
                }
            }
        }
        int prologLen = Math.min(rawBytes.length, 512);
        String prolog = new String(rawBytes, 0, prologLen, StandardCharsets.ISO_8859_1);
        Matcher matcher = XML_ENCODING_DECL.matcher(prolog);
        if (matcher.find()) {
            try {
                return Charset.forName(matcher.group(1).trim());
            } catch (Exception ignored) {
                // Fall back to UTF-8 if an unrecognized encoding label is declared.
            }
        }
        return StandardCharsets.UTF_8;
    }

    private static Document parseXmlWithLines(byte[] rawBytes, String decodedText) throws Exception {
        DocumentBuilderFactory docFactory = DocumentBuilderFactory.newInstance();
        docFactory.setNamespaceAware(true);
        docFactory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true);
        Document document = docFactory.newDocumentBuilder().newDocument();

        SAXParserFactory saxFactory = SAXParserFactory.newInstance();
        saxFactory.setNamespaceAware(true);
        saxFactory.setXIncludeAware(false);
        saxFactory.setFeature("http://apache.org/xml/features/disallow-doctype-decl", true);
        saxFactory.setFeature("http://xml.org/sax/features/external-general-entities", false);
        saxFactory.setFeature("http://xml.org/sax/features/external-parameter-entities", false);
        saxFactory.setFeature("http://apache.org/xml/features/nonvalidating/load-external-dtd", false);
        SAXParser parser = saxFactory.newSAXParser();

        int[] lineStarts = computeLineStarts(decodedText);
        Deque<Element> stack = new ArrayDeque<>();
        DefaultHandler handler = new DefaultHandler() {
            private Locator locator;

            @Override
            public void setDocumentLocator(Locator locator) {
                this.locator = locator;
            }

            @Override
            public void startElement(String uri, String localName, String qName, Attributes attributes) {
                String effectiveUri = (uri == null || uri.isEmpty()) ? null : uri;
                String effectiveQName = (qName == null || qName.isEmpty()) ? localName : qName;
                Element element = document.createElementNS(effectiveUri, effectiveQName);
                for (int i = 0; i < attributes.getLength(); i++) {
                    String attrUri = attributes.getURI(i);
                    String attrQName = attributes.getQName(i);
                    if (attrUri != null && !attrUri.isEmpty()) {
                        element.setAttributeNS(attrUri, attrQName, attributes.getValue(i));
                    } else {
                        element.setAttribute(attrQName, attributes.getValue(i));
                    }
                }
                int endOfOpenLine = locator == null ? 1 : Math.max(1, locator.getLineNumber());
                int endOfOpenCol = locator == null ? -1 : locator.getColumnNumber();
                int startLine = resolveOpeningTagStartLine(decodedText, lineStarts, endOfOpenLine, endOfOpenCol);
                element.setUserData("startLine", startLine, null);
                element.setUserData("endLine", endOfOpenLine, null);
                if (stack.isEmpty()) {
                    document.appendChild(element);
                } else {
                    stack.peek().appendChild(element);
                }
                stack.push(element);
            }

            @Override
            public void characters(char[] ch, int start, int length) {
                if (!stack.isEmpty() && length > 0) {
                    stack.peek().appendChild(document.createTextNode(new String(ch, start, length)));
                }
            }

            @Override
            public void endElement(String uri, String localName, String qName) {
                if (!stack.isEmpty()) {
                    Element closed = stack.pop();
                    int startLine = elementStartLine(closed);
                    int endLine = locator == null ? startLine : Math.max(startLine, locator.getLineNumber());
                    closed.setUserData("endLine", endLine, null);
                }
            }
        };
        parser.parse(new InputSource(new ByteArrayInputStream(rawBytes)), handler);
        return document;
    }

    private static int[] computeLineStarts(String text) {
        List<Integer> starts = new ArrayList<>();
        starts.add(0);
        for (int i = 0; i < text.length(); i++) {
            char ch = text.charAt(i);
            if (ch == '\r') {
                if (i + 1 < text.length() && text.charAt(i + 1) == '\n') {
                    i++;
                }
                starts.add(i + 1);
            } else if (ch == '\n') {
                starts.add(i + 1);
            }
        }
        int[] result = new int[starts.size()];
        for (int i = 0; i < starts.size(); i++) {
            result[i] = starts.get(i);
        }
        return result;
    }

    private static int resolveOpeningTagStartLine(String text, int[] lineStarts, int locatorLine, int locatorColumn) {
        if (text.isEmpty() || lineStarts.length == 0 || locatorLine < 1 || locatorLine > lineStarts.length) {
            return Math.max(1, locatorLine);
        }
        int lineStart = lineStarts[locatorLine - 1];
        int lineEnd = locatorLine < lineStarts.length ? lineStarts[locatorLine] : text.length();
        int cursor = locatorColumn > 0
            ? Math.min(text.length(), lineStart + locatorColumn - 1)
            : Math.min(text.length(), lineEnd);
        int idx = Math.min(text.length() - 1, cursor - 1);
        char activeQuote = 0;
        while (idx >= 0) {
            char ch = text.charAt(idx);
            if (activeQuote != 0) {
                if (ch == activeQuote) {
                    activeQuote = 0;
                }
            } else if (ch == '"' || ch == '\'') {
                activeQuote = ch;
            } else if (ch == '<') {
                int pos = Arrays.binarySearch(lineStarts, idx);
                return pos >= 0 ? pos + 1 : -pos - 1;
            }
            idx--;
        }
        return Math.max(1, locatorLine);
    }

    private static int elementStartLine(Element element) {
        Object value = element.getUserData("startLine");
        return value instanceof Integer line ? Math.max(1, line) : 1;
    }

    private static int elementEndLine(Element element) {
        Object value = element.getUserData("endLine");
        return value instanceof Integer line ? Math.max(elementStartLine(element), line) : elementStartLine(element);
    }

    private static String snippetHash(String[] lines, int startLine, int endLine) {
        if (lines.length == 0) {
            return Hashes.sha256("", 32);
        }
        int from = Math.max(0, Math.min(startLine - 1, lines.length - 1));
        int to = Math.max(from, Math.min(endLine - 1, lines.length - 1));
        StringBuilder builder = new StringBuilder();
        for (int i = from; i <= to; i++) {
            if (i > from) {
                builder.append('\n');
            }
            builder.append(lines[i]);
        }
        return Hashes.sha256(builder.toString(), 32);
    }

    private static String moduleDirectory(String relativePath) {
        int slash = relativePath.lastIndexOf('/');
        return slash < 0 ? "." : relativePath.substring(0, slash);
    }

    private static boolean isMavenElement(Element element, String expectedLocalName) {
        String local = element.getLocalName();
        if (local == null || local.isEmpty()) {
            local = localTagName(element);
        }
        if (!expectedLocalName.equals(local)) {
            return false;
        }
        String ns = element.getNamespaceURI();
        return ns == null || ns.isEmpty() || MAVEN_POM_NAMESPACES.contains(ns);
    }

    private static String localTagName(Element element) {
        String tagName = element.getTagName();
        int colon = tagName.indexOf(':');
        return colon >= 0 ? tagName.substring(colon + 1) : tagName;
    }

    private static List<Element> directChildren(Element parent, String tag) {
        List<Element> result = new ArrayList<>();
        if (parent == null) {
            return result;
        }
        NodeList children = parent.getChildNodes();
        for (int i = 0; i < children.getLength(); i++) {
            Node child = children.item(i);
            if (child instanceof Element element && isMavenElement(element, tag)) {
                result.add(element);
            }
        }
        return result;
    }

    private static CodeFact mavenLockfileCapabilityGap(ScanManifest manifest, FileInventoryItem file) {
        String message = "Maven has no standard lockfile; resolved-version and artifact-digest lockfile evidence is unavailable for Maven dependencies";
        return FactFactory.create(
            manifest,
            FactTypes.ANALYSIS_GAP,
            RuleIds.BUILD_FILE,
            EvidenceTiers.TIER4_UNKNOWN,
            FactFactory.evidence(file.relativePath(), 1, 1, "BuildFileExtractor", ScannerVersions.BUILD_FILE),
            file.relativePath(),
            null,
            "MavenLockfileUnavailable:" + file.relativePath(),
            null,
            props("gapKind", "MavenLockfileUnavailable", "message", message, "messageHash", Hashes.sha256(message, 32)));
    }

    private static void extractGradle(ScanManifest manifest, FileInventoryItem file, List<CodeFact> facts, AnalysisGapCollector gaps) {
        try {
            String text = Files.readString(file.absolutePath());
            if (text.contains("libs.") || text.contains("versionCatalog") || text.contains("buildSrc") || text.contains("${")) {
                gaps.add("DynamicBuildValue: " + file.relativePath());
            }
            String group = firstMatch(GRADLE_GROUP, text, 1);
            String version = firstMatch(GRADLE_VERSION, text, 1);
            String projectName = file.relativePath();
            facts.add(FactFactory.create(
                manifest,
                FactTypes.PROJECT_DECLARED,
                RuleIds.BUILD_FILE,
                EvidenceTiers.TIER2_STRUCTURAL,
                FactFactory.evidence(file.relativePath(), 1, 1, "BuildFileExtractor", ScannerVersions.BUILD_FILE),
                file.relativePath(),
                null,
                projectName,
                null,
                props("buildTool", "gradle", "ecosystem", "gradle", "groupId", safe(group), "artifactId", projectName, "version", safe(version), "name", projectName, "manifestKind", "gradle", "packageManager", "gradle", "sourceKind", "build-file")));
            Matcher dependencyMatcher = GRADLE_COORDINATE.matcher(text);
            while (dependencyMatcher.find()) {
                if (isCommentedGradleMatch(text, dependencyMatcher.start())) {
                    continue;
                }

                String configuration = dependencyMatcher.group(1);
                String dependencyName = dependencyMatcher.group(2) + ":" + dependencyMatcher.group(3);
                int line = lineOf(text, dependencyMatcher.start());
                Map<String, String> depProps = props("artifactId", dependencyMatcher.group(3), "buildTool", "gradle", "dependencyGroup", configuration, "dependencyScope", gradleScope(configuration), "ecosystem", "gradle", "groupId", dependencyMatcher.group(2), "manifestKind", "gradle", "name", dependencyName, "packageManager", "gradle", "packageName", dependencyName, "sourceKind", "build-file", "surfaceKind", "package-config");
                putVersion(depProps, dependencyMatcher.group(4));
                facts.add(FactFactory.create(
                    manifest,
                    FactTypes.PACKAGE_REFERENCED,
                    RuleIds.BUILD_FILE,
                    EvidenceTiers.TIER2_STRUCTURAL,
                    FactFactory.evidence(file.relativePath(), line, line, "BuildFileExtractor", ScannerVersions.BUILD_FILE),
                    file.relativePath(),
                    projectName,
                    dependencyName,
                    null,
                    depProps));
            }
            Matcher includeMatcher = GRADLE_INCLUDE.matcher(text);
            while (includeMatcher.find()) {
                int line = lineOf(text, includeMatcher.start());
                facts.add(FactFactory.create(
                    manifest,
                    FactTypes.PROJECT_DECLARED,
                    RuleIds.BUILD_FILE,
                    EvidenceTiers.TIER2_STRUCTURAL,
                    FactFactory.evidence(file.relativePath(), line, line, "BuildFileExtractor", ScannerVersions.BUILD_FILE),
                    file.relativePath(),
                    null,
                    includeMatcher.group(1),
                    null,
                    props("buildTool", "gradle", "includedProject", includeMatcher.group(1), "name", includeMatcher.group(1))));
            }
        } catch (IOException exception) {
            gaps.add("GradleParseFailed: " + file.relativePath());
        }
    }

    private static String firstDirectText(Element parent, String tag) {
        Element child = firstDirectChild(parent, tag);
        if (child == null) {
            return null;
        }
        String value = child.getTextContent();
        return value == null || value.isBlank() ? null : value.trim();
    }

    private static Element firstDirectChild(Element parent, String tag) {
        NodeList children = parent.getChildNodes();
        for (int i = 0; i < children.getLength(); i++) {
            Node child = children.item(i);
            if (child instanceof Element element && isMavenElement(element, tag)) {
                return element;
            }
        }
        return null;
    }

    private static String firstMatch(Pattern pattern, String text, int group) {
        Matcher matcher = pattern.matcher(text);
        return matcher.find() ? matcher.group(group) : null;
    }

    private static int lineOf(String text, int offset) {
        int line = 1;
        for (int i = 0; i < Math.min(offset, text.length()); i++) {
            if (text.charAt(i) == '\n') line++;
        }
        return line;
    }

    private static String safe(String value) {
        return value == null ? "" : value;
    }

    private static String mavenScope(String scope) {
        if (scope == null || scope.isBlank() || "compile".equals(scope) || "runtime".equals(scope)) {
            return "runtime";
        }
        if ("test".equals(scope)) {
            return "test";
        }
        if ("provided".equals(scope)) {
            return "build";
        }
        if ("system".equals(scope)) {
            return "runtime";
        }
        if ("import".equals(scope)) {
            return "dependencyManagement";
        }
        return "unknown";
    }

    private static String gradleScope(String configuration) {
        if (configuration == null || configuration.isBlank()) {
            return "unknown";
        }
        String lower = configuration.toLowerCase();
        if (lower.contains("test")) {
            return "test";
        }
        if (lower.contains("compileonly") || lower.contains("annotationprocessor")) {
            return "build";
        }
        if (lower.contains("runtime") || lower.contains("implementation") || lower.equals("api") || lower.equals("compile")) {
            return "runtime";
        }
        return "unknown";
    }

    private static boolean isCommentedGradleMatch(String text, int offset) {
        int startOfLine = text.lastIndexOf('\n', offset) + 1;
        String prefix = text.substring(startOfLine, offset);
        return prefix.contains("//") || prefix.trim().startsWith("*");
    }

    private static void putVersion(Map<String, String> props, String version) {
        if (version == null || version.isBlank()) {
            props.put("version", "");
            return;
        }
        String trimmed = version.trim();
        if (unsafePackageVersion(trimmed)) {
            props.put("versionHash", Hashes.sha256(trimmed, 32));
            props.put("redactionReason", "unsafe-package-version");
        } else {
            props.put("version", trimmed);
        }
    }

    static boolean unsafePackageVersion(String value) {
        String lower = value.toLowerCase();
        return value.contains("://")
            || value.contains("\\")
            || value.startsWith("/")
            || value.startsWith("./")
            || value.startsWith("../")
            || lower.startsWith("file:")
            || lower.startsWith("git+")
            || value.contains("${")
            || value.contains("$(")
            || value.contains("%");
    }

    private static Map<String, String> props(String... values) {
        Map<String, String> props = new LinkedHashMap<>();
        for (int i = 0; i + 1 < values.length; i += 2) {
            props.put(values[i], values[i + 1]);
        }
        return props;
    }
}
