using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Globalization;

namespace TraceMap.Core;

internal static class DotNetOccurrence
{
    public static IReadOnlyDictionary<string, string>? AttachCSharp(string type, string file,
        Microsoft.CodeAnalysis.SyntaxNode node, IReadOnlyDictionary<string, string>? properties)
    {
        if (node is not InvocationExpressionSyntax ||
            type is not (FactTypes.InvocationName or FactTypes.MethodInvoked or FactTypes.CallEdge or "InvocationUnresolved"))
            return properties;

        return Attach("cs1-", file, node, properties);
    }

    public static IReadOnlyDictionary<string, string>? AttachVisualBasic(string type, string file,
        Microsoft.CodeAnalysis.SyntaxNode node, IReadOnlyDictionary<string, string>? properties)
    {
        if (type == FactTypes.HttpCallDetected && node is Microsoft.CodeAnalysis.VisualBasic.Syntax.InvocationExpressionSyntax)
            return Attach("vb1-", file, node, properties);

        // A bound VB call may be a parenthesis-free expression. Constructors and
        // getter projections also emit edges, but are not method invocation sites.
        if (type is FactTypes.MethodInvoked or FactTypes.VisualBasicEventBindingDeclared or FactTypes.VisualBasicEventRaised ||
            type == FactTypes.CallEdge && properties?.GetValueOrDefault("callKind") == "SemanticMethodInvocation" ||
            type is FactTypes.InvocationName or FactTypes.CallEdge &&
                node is Microsoft.CodeAnalysis.VisualBasic.Syntax.InvocationExpressionSyntax)
            return Attach("vb1-", file, node, properties);

        if (type is FactTypes.PropertyAccessed or FactTypes.MemberAccessName or FactTypes.ObjectCreated)
            return Attach("vb1-", file, node, properties);
        if (type == FactTypes.ArgumentPassed)
        {
            var site = new Dictionary<string, string>(Attach("vb1-", file, node, properties), StringComparer.Ordinal);
            var parent = node.Parent?.Parent;
            if (parent is Microsoft.CodeAnalysis.VisualBasic.Syntax.InvocationExpressionSyntax or
                Microsoft.CodeAnalysis.VisualBasic.Syntax.ObjectCreationExpressionSyntax)
                site["parentOccurrenceId"] = Attach("vb1-", file, parent, null)["occurrenceId"];
            return site;
        }
        return properties;
    }

    private static IReadOnlyDictionary<string, string> Attach(string prefix, string file,
        Microsoft.CodeAnalysis.SyntaxNode node, IReadOnlyDictionary<string, string>? properties)
    {
        var start = node.SpanStart.ToString(CultureInfo.InvariantCulture);
        var length = node.Span.Length.ToString(CultureInfo.InvariantCulture);
        return new Dictionary<string, string>(properties ?? new Dictionary<string, string>(), StringComparer.Ordinal)
        {
            ["startUtf16"] = start,
            ["lengthUtf16"] = length,
            ["occurrenceId"] = prefix + FactFactory.Hash($"{file}|{start}|{length}", 32)
        };
    }
}
