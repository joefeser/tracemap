using Acornima;
using Acornima.Ast;
using Microsoft.CodeAnalysis.Text;

namespace TraceMap.Core;

public static partial class LegacyWebFormsExtractor
{
    private sealed class InlineScriptLimit : Exception { }

    private sealed record SortableRequest(ClientEventContext Trigger, Dictionary<string, string> CallbackOperations,
        string[] CallbackKinds, string ParsedScript, int OptionsStart, int OptionsEnd);

    // Index by the AJAX call's exact offset. Lexical proximity alone cannot link a widget to a request.
    private static Dictionary<int, SortableRequest> SortableRequests(string script, int offset, SourceText source,
        ScanManifest manifest, WebFormsPage page, CodeFact pageFact, List<CodeFact> facts)
    {
        var result = new Dictionary<int, SortableRequest>();
        if (!script.Contains("sortable", StringComparison.Ordinal)) return result;
        Dictionary<int, SortableRequest> Incomplete(string reason)
        {
            facts.Add(CreateGap(manifest, page.FilePath, LineAt(source, offset), "IncompleteWebFormsSortableAnalysis",
                "Inspect the inline script for sortable request attribution.", [pageFact.FactId],
                new Dictionary<string, string> { ["reason"] = reason }));
            return result;
        }
        if (script.Length > 262_144) return Incomplete("character-limit");
        var parsedScript = script;
        var holes = new HashSet<int>();
        Script root;
        try
        {
            var tokens = 0;
            var parser = new Parser(new ParserOptions { OnToken = (in Token _) =>
            {
                if (++tokens > 64_000) throw new InlineScriptLimit();
            } });
            while (true)
            {
                try
                {
                    root = parser.ParseScript(parsedScript);
                    break;
                }
                catch (ParseErrorException error)
                {
                    var start = error.Error.Index;
                    if (start < 0 || holes.Count >= 16 || !parsedScript.AsSpan(start).StartsWith("<%=", StringComparison.Ordinal))
                        return Incomplete("unsupported-syntax");
                    var end = parsedScript.IndexOf("%>", start + 3, StringComparison.Ordinal);
                    if (end < 0) return Incomplete("unsupported-syntax");
                    var expression = parsedScript.AsSpan(start + 3, end - start - 3);
                    if (expression.Trim().IsEmpty || expression.Contains("<%", StringComparison.Ordinal)) return Incomplete("unsupported-syntax");
                    var chars = parsedScript.ToCharArray();
                    for (var i = start + 1; i < end + 2; i++)
                        if (chars[i] is not ('\r' or '\n' or '\u2028' or '\u2029')) chars[i] = ' ';
                    chars[start] = '0';
                    holes.Add(start);
                    parsedScript = new string(chars);
                }
            }
        }
        catch (InlineScriptLimit) { return Incomplete("token-limit"); }
        catch (InsufficientExecutionStackException) { return Incomplete("parser-depth-limit"); }

        var unverified = new HashSet<int>(holes);
        var pending = new Stack<(Node Node, Node Scope)>();
        pending.Push((root, root));
        var blocks = new List<(BlockStatement Block, Node Scope)>();
        var aliasUses = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        while (pending.TryPop(out var frame))
        {
            var (node, scope) = frame;
            if (node is IFunction) scope = node;
            // Only a complete initializer or call argument can stand for an opaque server value.
            if (node is VariableDeclarator { Id: Identifier, Init: NumericLiteral init }) unverified.Remove(init.Start);
            if (node is CallExpression call)
                foreach (var argument in call.Arguments)
                    if (argument is NumericLiteral literal) unverified.Remove(literal.Start);
            if (node is BlockStatement block) blocks.Add((block, scope));
            foreach (var child in node.ChildNodes)
            {
                pending.Push((child, scope));
                if (child is not Identifier id) continue;
                if (node is MemberExpression member && member.Object == id) continue;
                if (node is MemberExpression { Computed: false } access && access.Property == id) continue;
                if (node is Property { Computed: false, Shorthand: false } prop && prop.Key == id) continue;
                if (!aliasUses.TryGetValue(id.Name, out var positions)) aliasUses[id.Name] = positions = [];
                positions.Add(id.Start);
            }
        }

        if (unverified.Count != 0) return Incomplete("unsupported-server-value-position");
        foreach (var positions in aliasUses.Values) positions.Sort();
        InspectStatements(root.Body, root);
        foreach (var (block, scope) in blocks) InspectStatements(block.Body, scope);
        return result;

        // Within the owning function, the declaration must be the only use other
        // than a member receiver. Include nested closures that could write to it.
        bool OnlyDeclaration(Identifier id, Node scope)
        {
            var positions = aliasUses[id.Name];
            var i = positions.BinarySearch(id.Start);
            return (i == 0 || positions[i - 1] < scope.Start)
                && (i + 1 == positions.Count || positions[i + 1] >= scope.End);
        }

        void InspectStatements(in NodeList<Statement> statements, Node scope)
        {
            var aliases = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var statement in statements)
            {
                if (statement is VariableDeclaration variables)
                    foreach (var variable in variables.Declarations)
                        if (variable.Id is Identifier id && OnlyDeclaration(id, scope) && LiteralSelector(variable.Init) is { } selector)
                            aliases[id.Name] = selector;

                if (statement is not ExpressionStatement { Expression: CallExpression { Optional: false } widget }
                    || widget.Callee is not MemberExpression { Computed: false, Optional: false, Property: Identifier { Name: "sortable" } } method
                    || widget.Arguments.Count != 1 || widget.Arguments[0] is not ObjectExpression options
                    || CallbackBody(PlainProperties(options)?.GetValueOrDefault("update")) is not { } update)
                    continue;
                var receiver = LiteralSelector(method.Object) ?? (method.Object is Identifier alias ? aliases.GetValueOrDefault(alias.Name) : null);
                if (receiver is null) continue;
                var requests = DirectCalls(update).Where(call => !call.Optional && call.Callee is MemberExpression
                    { Computed: false, Optional: false, Object: Identifier { Name: "$" }, Property: Identifier { Name: "ajax" } }
                    && call.Arguments.Count == 1 && call.Arguments[0] is ObjectExpression).ToArray();
                if (requests.Length == 0) continue;

                const string eventName = "sortable:update";
                var info = ClassifyClientSelector(receiver, page.Controls);
                var identity = $"webforms-client-event:{FactFactory.Hash($"{SurfaceIdentity(page.FilePath)}|{eventName}|{offset + widget.Start}", 24)}";
                var properties = new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["behaviorKind"] = "widget-event-binding", ["clientEventName"] = eventName,
                    ["selectorHash"] = FactFactory.Hash(receiver, 32), ["selectorKind"] = info.Kind,
                    ["selectorTarget"] = info.Target ?? "unavailable", ["targetResolution"] = info.Resolution,
                    ["surfaceIdentity"] = SurfaceIdentity(page.FilePath)
                };
                if (holes.Count > 0) properties["serverExpressionValues"] = "unknown";
                var binding = CreateStaticCompositionFact(manifest, FactTypes.WebFormsClientEventBindingCandidate,
                    RuleIds.LegacyWebFormsInlineClientBehavior, EvidenceTiers.Tier3SyntaxOrTextual, page.FilePath,
                    LineAt(source, offset + widget.Start), FactFactory.Hash(script[widget.Start..widget.End], 32),
                    SurfaceIdentity(page.FilePath), identity, eventName, "bounded-static-webforms-inline-client-behavior",
                    "Literal jQuery-compatible sortable syntax with a direct AJAX statement in the update callback; runtime plugin identity, selected DOM nodes and execution remain unknown.",
                    [pageFact.FactId], properties, LineAt(source, offset + widget.End - 1));
                facts.Add(binding);
                var context = new ClientEventContext(identity, binding.FactId, info, eventName, offset + update.Start, offset + update.End - 1);
                foreach (var request in requests)
                {
                    var optionsNode = (ObjectExpression)request.Arguments[0];
                    var callbacks = PlainProperties(optionsNode);
                    var kinds = callbacks?.Where(p => (p.Key is "success" or "error" or "fail" or "complete") && CallbackBody(p.Value) is not null)
                        .Select(p => p.Key).Order(StringComparer.Ordinal).ToArray() ?? [];
                    result.Add(offset + request.Start, new(context, DirectCallbackOperations(callbacks), kinds,
                        parsedScript, optionsNode.Start, optionsNode.End));
                }
            }
        }
    }

    private static Node? CallbackBody(Node? callback) => callback switch
    {
        FunctionExpression { Generator: false } function => function.Body,
        ArrowFunctionExpression arrow => arrow.Body,
        _ => null
    };

    private static IEnumerable<CallExpression> DirectCalls(Node body) => body switch
    {
        BlockStatement block => block.Body.OfType<ExpressionStatement>().Select(s => s.Expression).OfType<CallExpression>(),
        CallExpression call => [call],
        _ => []
    };

    // A direct setter call inside a named callback is candidate evidence for an operation,
    // even when the selector resolves to no node. Never retain arguments or response data.
    private static Dictionary<string, string> DirectCallbackOperations(Dictionary<string, Node>? properties)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kind in new[] { "success", "error", "complete" })
        {
            if (CallbackBody(properties?.GetValueOrDefault(kind)) is not { } body) continue;
            var operations = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var call in DirectCalls(body))
            {
                if (call.Optional
                    || call.Callee is not MemberExpression { Computed: false, Optional: false, Property: Identifier method } member
                    || LiteralSelector(member.Object) is null) continue;
                if ((method.Name is "show" or "hide" && call.Arguments.Count == 0)
                    || (method.Name == "text" && call.Arguments.Count == 1 && call.Arguments[0] is StringLiteral))
                    operations.Add(method.Name);
            }
            if (operations.Count > 0) result.Add(kind + "UiOperations", string.Join(",", operations));
        }
        return result;
    }

    private static string? LiteralSelector(Node? expression) =>
        expression is CallExpression { Optional: false, Callee: Identifier { Name: "$" } } call && call.Arguments.Count == 1
        && call.Arguments[0] is StringLiteral literal && literal.Value.Length is > 0 and <= 256 ? literal.Value : null;

    private static Dictionary<string, Node>? PlainProperties(ObjectExpression expression)
    {
        var properties = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var item in expression.Properties)
        {
            if (item is not Property { Computed: false, Method: false, Shorthand: false, Kind: PropertyKind.Init } p
                || (p.Key switch { Identifier id => id.Name, StringLiteral literal => literal.Value, _ => null }) is not { } key
                || !properties.TryAdd(key, p.Value)) return null;
        }
        return properties;
    }
}
