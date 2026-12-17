package com.tracemap.jvm.scan;

import static org.junit.jupiter.api.Assertions.*;

import com.tracemap.jvm.model.CodeFact;
import com.tracemap.jvm.model.ScanOptions;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.io.TempDir;

final class InvocationOccurrenceTest {
    @TempDir Path temp;

    @Test void javaSites() throws Exception { check(true); }
    @Test void kotlinSites() throws Exception { check(false); }

    @Test void jdbcSitesKeepSharedTextAndSeparateOccurrenceIds() throws Exception {
        Path repo = Files.createDirectory(temp.resolve("jdbc"));
        String call = "db.execute(\"SELECT id FROM demo\");";
        Files.writeString(repo.resolve("Check.java"), String.join("\r\n",
            "class Check { void check(java.sql.Statement db) throws Exception {",
            call + call, call, call, "// " + call, "}}"));
        git(repo, "init");
        git(repo, "add", ".");
        git(repo, "-c", "user.name=TraceMap", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture");
        var rows = scan(repo, "out", false);
        var sites = rows.stream().filter(f -> f.factType().equals("CallEdge") && "db.execute".equals(f.targetSymbol()))
            .map(f -> f.properties().get("occurrenceId")).sorted().toList();
        assertEquals(4, sites.stream().distinct().count());
        for (String kind : List.of("SqlTextUsed", "QueryPatternDetected")) {
            var sql = rows.stream().filter(f -> kind.equals(f.factType())).toList();
            assertEquals(sites, sql.stream().map(f -> f.properties().get("occurrenceId")).sorted().toList());
            assertEquals(1, sql.stream().map(f -> f.properties().get("textHash")).distinct().count());
            assertFalse(sql.toString().contains("SELECT id FROM demo"));
        }
    }

    @Test void kotlinTemplatesAndNumericReceivers() throws Exception {
        Path repo = Files.createDirectory(temp.resolve("templates"));
        Files.writeString(repo.resolve("Example.kt"),
            "val label = \"ignore() ${0xab.toByte()} ${one()}\" // skip()\n");
        git(repo, "init");
        git(repo, "add", ".");
        git(repo, "-c", "user.name=TraceMap", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture");
        assertEquals(List.of("one", "toByte"), scan(repo, "out", false).stream()
            .filter(f -> f.factType().equals("InvocationName")).map(CodeFact::targetSymbol).sorted().toList());
    }

    @Test void countOnlyTopLevelInvocationArguments() throws Exception {
        for (boolean java : List.of(true, false)) {
            Path repo = Files.createDirectory(temp.resolve(java ? "java" : "kotlin"));
            git(repo, "init");
            Files.writeString(repo.resolve(java ? "Check.java" : "Check.kt"), String.join("\n",
                java ? "class Check { void check() {" : "fun check() {",
                java ? "register(() -> { inner(1, 2); });" : "register({ a, b -> inner(a, b) });",
                "outer(inner(1, 2), /* , */ \"x,y\", // ,",
                "  ',');",
                java ? "items(new int[]{1, 2});" : "items(matrix[1, 2],)",
                java ? "label(\",\", 0);" : "label(\"${join(1, 2)}\", 0);",
                "empty(/* , */);",
                java ? "}}" : "}"));
            git(repo, "add", ".");
            git(repo, "-c", "user.name=TraceMap", "-c", "user.email=test@example.invalid", "commit", "-qm", "fixture");
            var rows = scan(repo, "args" + java, false);
            for (var name : List.of("register", "inner", "outer", "items", "label", "empty")) {
                var counts = rows.stream().filter(f -> f.factType().equals("InvocationName") &&
                    name.equals(f.targetSymbol())).map(f -> f.properties().get("argumentCount")).toList();
                assertEquals(switch (name) {
                    case "inner" -> List.of("2", "2");
                    case "label" -> List.of("2");
                    case "outer" -> List.of("3");
                    case "empty" -> List.of("0");
                    default -> List.of("1");
                }, counts, name);
            }
        }
    }

    private void check(boolean java) throws Exception {
        Path repo = Files.createDirectory(temp.resolve("repo"));
        Path file = repo.resolve(java ? "Check.java" : "Check.kt");
        git(repo, "init");
        for (String nl : List.of("\n", "\r\n")) {
            String source = String.join(nl, "class Check {",
                java ? "static Check one(Object... x) { return null; }" : "fun one(vararg x: Any): Check = this",
                java ? "static void check() {" : "fun check() {",
                " one(); one();", " one();", " one();", " one(1); one(2);",
                " one(one());",
                " one().toString();", " one(", " 1);",
                (java ? " String" : " val") + " label = \"é😀)\";\tone();",
                java ? " Runnable callback = () -> one();" : " val callback = { one() }",
                " // one()", "}}");
            Files.writeString(file, source);
            git(repo, "add", ".");
            git(repo, "-c", "user.name=TraceMap", "-c", "user.email=test@example.invalid", "commit", "--allow-empty", "-qm", "fixture");
            var rows = scan(repo, "first" + nl.length(), true);
            assertEquals(rows, scan(repo, "repeat" + nl.length(), true));
            var calls = rows.stream().filter(f -> f.evidence().startLine() >= 4 &&
                List.of("MethodInvoked", "InvocationName", "CallEdge").contains(f.factType())).toList();
            for (String tier : java ? List.of("Tier1Semantic", "Tier3SyntaxOrTextual") : List.of("Tier3SyntaxOrTextual")) {
                var edges = calls.stream().filter(f -> f.factType().equals("CallEdge") && tier.equals(f.evidenceTier())).toList();
                assertEquals(13, edges.size());
                for (var edge : edges) {
                    int start = Integer.parseInt(edge.properties().get("startUtf16"));
                    int end = start + Integer.parseInt(edge.properties().get("lengthUtf16"));
                    assertEquals(')', source.charAt(end - 1));
                    assertTrue(source.startsWith("one", start) || source.startsWith("toString", start));
                    assertEquals(2, calls.stream().filter(f -> tier.equals(f.evidenceTier()) &&
                        edge.properties().get("occurrenceId").equals(f.properties().get("occurrenceId"))).count());
                }
            }
            assertEquals(13, calls.stream().map(f -> f.properties().get("occurrenceId")).distinct().count());
        }
        Files.writeString(file, "class Check {\n" + (java ? "void check()" : "fun check()") +
            " {\n missing(); missing();\n x = (\n }}");
        for (boolean semantic : List.of(true, false)) {
            var partial = scan(repo, "broken" + semantic, semantic);
            assertEquals(2, partial.stream().filter(f -> f.factType().equals("InvocationName") &&
                f.evidence().startLine() == 3).map(f -> f.properties().get("occurrenceId")).distinct().count());
        }
    }

    private List<CodeFact> scan(Path repo, String name, boolean semantic) throws Exception {
        return new ScanEngine().scan(new ScanOptions(repo, temp.resolve(name), List.of(), List.of(),
            List.of(), 1024 * 1024, semantic, "all")).facts();
    }

    private static void git(Path repo, String... args) throws Exception {
        List<String> command = new java.util.ArrayList<>();
        command.add("git");
        command.add("-C");
        command.add(repo.toString());
        command.addAll(List.of(args));
        Process process = new ProcessBuilder(command).redirectErrorStream(true).start();
        String output = new String(process.getInputStream().readAllBytes());
        if (process.waitFor() != 0) {
            throw new IOException(output);
        }
    }
}
