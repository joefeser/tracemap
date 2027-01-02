using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace TraceMap.Core;

internal static class VisualBasicLexicalScope
{
    public static bool IsInDeclarationScope(
        SyntaxNode declaration,
        int targetPosition,
        SyntaxNode? expectedContainer = null)
    {
        var container = FindEnclosingExecutableContainer(declaration);
        if (container is null || (expectedContainer is not null && !ReferenceEquals(container, expectedContainer)))
        {
            return false;
        }

        var span = GetDeclarationScopeSpan(declaration, container);
        return span.Contains(targetPosition);
    }

    public static void AddObjectCreationLexicalScopeProperties(
        SortedDictionary<string, string> properties,
        ObjectCreationExpressionSyntax creation,
        string? assignedVariableName)
    {
        var scopeSpan = GetObjectCreationReceiverScopeSpan(creation, assignedVariableName);
        if (scopeSpan is null)
        {
            return;
        }

        var lineSpan = creation.SyntaxTree.GetLineSpan(scopeSpan.Value);
        properties["lexicalScopeStartLine"] = (lineSpan.StartLinePosition.Line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        properties["lexicalScopeEndLine"] = Math.Max(
            lineSpan.StartLinePosition.Line + 1,
            lineSpan.EndLinePosition.Line + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static TextSpan? GetObjectCreationReceiverScopeSpan(
        ObjectCreationExpressionSyntax creation,
        string? assignedVariableName)
    {
        var container = FindEnclosingExecutableContainer(creation);
        if (container is null)
        {
            return null;
        }

        if (creation.Parent is AsNewClauseSyntax { Parent: VariableDeclaratorSyntax asNewDeclarator })
        {
            return GetDeclarationScopeSpan(asNewDeclarator, container);
        }

        if (creation.Parent is EqualsValueSyntax { Parent: VariableDeclaratorSyntax equalsDeclarator })
        {
            return GetDeclarationScopeSpan(equalsDeclarator, container);
        }

        if (creation.Parent is AssignmentStatementSyntax && !string.IsNullOrWhiteSpace(assignedVariableName))
        {
            var trimmed = assignedVariableName.Trim();
            if (trimmed.Contains('.', StringComparison.Ordinal))
            {
                return container.Span;
            }

            var nearestLocal = container.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                .Where(declarator => declarator.SpanStart < creation.SpanStart
                    && ReferenceEquals(FindEnclosingExecutableContainer(declarator), container)
                    && declarator.Names.Any(name => name.Identifier.ValueText.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                    && GetDeclarationScopeSpan(declarator, container).Contains(creation.SpanStart))
                .OrderByDescending(declarator => declarator.SpanStart)
                .FirstOrDefault();
            if (nearestLocal is not null)
            {
                return GetDeclarationScopeSpan(nearestLocal, container);
            }

            for (SyntaxNode? current = creation.Parent; current is not null && !ReferenceEquals(current, container); current = current.Parent)
            {
                if (current is CatchBlockSyntax { CatchStatement.IdentifierName: { } catchIdentifier }
                    && catchIdentifier.Identifier.ValueText.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return current.Span;
                }

                if (current is ForBlockSyntax { ForStatement.ControlVariable: VariableDeclaratorSyntax forDeclarator }
                    && forDeclarator.Names.Any(name => name.Identifier.ValueText.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    return current.Span;
                }

                if (current is ForEachBlockSyntax { ForEachStatement.ControlVariable: VariableDeclaratorSyntax forEachDeclarator }
                    && forEachDeclarator.Names.Any(name => name.Identifier.ValueText.Equals(trimmed, StringComparison.OrdinalIgnoreCase)))
                {
                    return current.Span;
                }
            }

            // Outer parameters, containing-type fields, and Option Explicit Off
            // method-scoped implicit locals remain in scope for the container.
            return container.Span;
        }

        return GetDeclarationScopeSpan(creation, container);
    }

    private static SyntaxNode? FindEnclosingExecutableContainer(SyntaxNode node) =>
        node.Ancestors().FirstOrDefault(ancestor => ancestor is LambdaExpressionSyntax or MethodBlockBaseSyntax);

    private static TextSpan GetDeclarationScopeSpan(SyntaxNode declaration, SyntaxNode container)
    {
        var child = declaration;
        for (var parent = declaration.Parent; parent is not null && !ReferenceEquals(parent, container); child = parent, parent = parent.Parent)
        {
            switch (parent)
            {
                case MultiLineIfBlockSyntax ifBlock:
                {
                    var end = FirstBranchBoundaryBefore(
                        ifBlock.SpanStart,
                        ifBlock.ElseIfBlocks.FirstOrDefault(),
                        ifBlock.ElseBlock) ?? ifBlock.Span.End;
                    return TextSpan.FromBounds(ifBlock.SpanStart, end);
                }
                case SingleLineIfStatementSyntax singleLineIf:
                {
                    if (ReferenceEquals(child, singleLineIf.ElseClause))
                    {
                        return singleLineIf.ElseClause.Span;
                    }

                    var end = FirstBranchBoundaryBefore(singleLineIf.SpanStart, singleLineIf.ElseClause)
                        ?? singleLineIf.Span.End;
                    return TextSpan.FromBounds(singleLineIf.SpanStart, end);
                }
                case TryBlockSyntax tryBlock:
                {
                    var end = FirstBranchBoundaryBefore(
                        tryBlock.SpanStart,
                        tryBlock.CatchBlocks.FirstOrDefault(),
                        tryBlock.FinallyBlock) ?? tryBlock.Span.End;
                    return TextSpan.FromBounds(tryBlock.SpanStart, end);
                }
                case ElseIfBlockSyntax
                    or ElseBlockSyntax
                    or CatchBlockSyntax
                    or FinallyBlockSyntax
                    or CaseBlockSyntax
                    or ForBlockSyntax
                    or ForEachBlockSyntax
                    or WhileBlockSyntax
                    or DoLoopBlockSyntax
                    or UsingBlockSyntax
                    or WithBlockSyntax
                    or SyncLockBlockSyntax:
                    return parent.Span;
            }
        }

        return container.Span;
    }

    private static int? FirstBranchBoundaryBefore(int minStart, params SyntaxNode?[] subsequentBranches)
    {
        foreach (var branch in subsequentBranches)
        {
            if (branch is null)
            {
                continue;
            }

            var firstToken = branch.GetFirstToken();
            var previousToken = firstToken.GetPreviousToken();
            var boundary = previousToken.RawKind == 0 ? branch.SpanStart : previousToken.Span.End;
            return Math.Max(minStart, boundary);
        }

        return null;
    }
}
