package com.tracemap.jvm.extract;

import com.tracemap.jvm.util.Hashes;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/** Lexical JVM candidates. A chained receiver can start earlier in javac,
 * but both passes agree on the closing parenthesis of each complete call. */
final class InvocationSites {
    private InvocationSites() {}

    record Argument(int start, int end, int startLine, int endLine) {}
    record Site(String callee, int start, int end, int endLine, boolean creation, List<Argument> arguments) {
        int argumentCount() { return arguments.size(); }
    }
    private static final class Frame {
        final String callee;
        final int start;
        final int line;
        int nested;
        final boolean creation;
        final List<Argument> arguments = new ArrayList<>();
        int argumentStart = -1;
        int argumentLine;

        Frame(String callee, int start, int line, boolean creation) {
            this.creation = creation;
            this.callee = callee;
            this.start = start;
            this.line = line;
        }

        // Only the top frame sees separators. Quoted commas and nested calls
        // therefore cannot steal an ordinal from their enclosing argument.
        void token(String source, char c, int index, int lineNo) {
            if (c == ')' || (c == ',' && nested == 0)) {
                if (argumentStart >= 0) {
                    int end = index;
                    int endLine = lineNo;
                    while (end > argumentStart && Character.isWhitespace(source.charAt(end - 1))) {
                        char space = source.charAt(--end);
                        if (space == '\n' || (space == '\r' && source.charAt(end + 1) != '\n')) endLine--;
                    }
                    arguments.add(new Argument(argumentStart, end, argumentLine, endLine));
                    argumentStart = -1;
                }
            } else if (argumentStart < 0 && !Character.isWhitespace(c)) {
                argumentStart = index;
                argumentLine = lineNo;
            }
            if (c == '{' || c == '[') nested++;
            if (c == '}' || c == ']') nested--;
        }
    }

    static String id(String path, long end) {
        String prefix = path.endsWith(".java") ? "java1-" : "kt1-";
        return prefix + Hashes.sha256(path + "|" + end, 32);
    }

    static Map<String, String> attach(Map<String, String> props, String path, long start, long end) {
        if (start >= 0 && end > start) {
            props.put("occurrenceId", id(path, end));
            props.put("startUtf16", Long.toString(start));
            props.put("lengthUtf16", Long.toString(end - start));
        }
        return props;
    }

    private record Template(String quote, int depth) {}

    static Map<Integer, List<Site>> find(String source, boolean java) {
        Map<Integer, List<Site>> result = new HashMap<>();
        var stack = new ArrayDeque<Frame>();
        var templates = new ArrayDeque<Template>();
        int depth = 0;
        int lastCommentEnd = -1;
        int line = 1;
        String quote = null;
        int blockDepth = 0;
        boolean comment = false;
        for (int i = 0; i < source.length(); i++) {
            char c = source.charAt(i);
            if (!stack.isEmpty() && !comment && blockDepth == 0 && quote == null
                && !(c == '/' && (source.startsWith("//", i) || source.startsWith("/*", i)))) {
                stack.peek().token(source, c, i, line);
            }
            if (c == '\r' || c == '\n') {
                if (source.startsWith("\r\n", i)) i++;
                line++;
                if (comment) lastCommentEnd = i;
                comment = false;
                if (quote != null && quote.length() == 1) quote = null;
            } else if (comment) {
                continue;
            } else if (blockDepth > 0) {
                if (source.startsWith("*/", i)) { blockDepth--; i++; }
                else if (!java && source.startsWith("/*", i)) { blockDepth++; i++; }
            } else if (quote != null) {
                if (!java && !quote.equals("'") && source.startsWith("${", i)) {
                    templates.push(new Template(quote, depth));
                    if (!stack.isEmpty()) stack.peek().token(source, '{', i, line);
                    depth++;
                    quote = null;
                    i++;
                } else if (source.startsWith(quote, i)) {
                    i += quote.length() - 1;
                    quote = null;
                } else if (c == '\\' && (java || quote.length() == 1) && i + 1 < source.length()
                    && "\r\n".indexOf(source.charAt(i + 1)) < 0) {
                    i++;
                }
            } else if (source.startsWith("//", i)) {
                comment = true;
            } else if (source.startsWith("/*", i)) {
                blockDepth++;
                i++;
            } else if (c == '"' || c == '\'') {
                quote = source.startsWith("\"\"\"", i) ? "\"\"\"" : String.valueOf(c);
                i += quote.length() - 1;
            } else if (c == '{') {
                depth++;
            } else if (c == '}') {
                depth--;
                if (!templates.isEmpty() && templates.peek().depth() == depth) quote = templates.pop().quote();
            } else if (c == '(') {
                int end = i;
                int startLine = line;
                while (end > 0 && Character.isWhitespace(source.charAt(end - 1))) {
                    char space = source.charAt(--end);
                    if (space == '\n' || (space == '\r' && source.charAt(end + 1) != '\n')) startLine--;
                }
                int start = end;
                while (start > 0 && (Character.isJavaIdentifierPart(source.charAt(start - 1))
                    || source.charAt(start - 1) == '.')) start--;
                // A numeric receiver (42.toLong()) is not part of the name.
                while (start < end && !Character.isJavaIdentifierStart(source.charAt(start))) {
                    while (start < end && source.charAt(start) != '.') start++;
                    if (start < end) start++;
                }
                String name = source.substring(start, end);
                int before = start;
                while (before > 0 && Character.isWhitespace(source.charAt(before - 1))) before--;
                boolean creation = java && before >= 3 && source.startsWith("new", before - 3)
                    && (before == 3 || !Character.isJavaIdentifierPart(source.charAt(before - 4)));
                if (creation) {
                    for (int j = before; j < start; j++) {
                        if (source.charAt(j) == '\n' || (source.charAt(j) == '\r' && source.charAt(j + 1) != '\n')) startLine--;
                    }
                    start = before - 3;
                }
                stack.push(new Frame(start > lastCommentEnd && !name.isEmpty() && !name.endsWith(".") ? name : null,
                    start, startLine, creation));
            } else if (c == ')' && !stack.isEmpty()) {
                Frame frame = stack.pop();
                if (frame.callee != null) {
                    result.computeIfAbsent(frame.line, ignored -> new ArrayList<>())
                        .add(new Site(frame.callee, frame.start, i + 1, line, frame.creation, frame.arguments));
                }
            }
        }
        return result;
    }
}
