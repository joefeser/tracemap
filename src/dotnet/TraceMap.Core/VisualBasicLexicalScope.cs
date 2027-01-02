using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace TraceMap.Core;

internal static class VisualBasicLexicalScope
{
    public static bool IsInDeclarationScope(
        SyntaxNode declaration,
        SyntaxNode targetNode)
    {
        var container = FindEnclosingExecutableContainer(declaration);
        if (container is null || !IsEnclosingContainer(container, targetNode))
        {
            return false;
        }

        var span = GetDeclarationScopeSpan(declaration, container);
        return span.Contains(targetNode.SpanStart);
    }

    public static SyntaxNode? FindEnclosingExecutableContainer(SyntaxNode node) =>
        node.Ancestors().FirstOrDefault(ancestor => ancestor is LambdaExpressionSyntax or MethodBlockBaseSyntax);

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
            var outerMethod = creation.Ancestors().OfType<MethodBlockBaseSyntax>().FirstOrDefault() ?? container;
            if (trimmed.Contains('.', StringComparison.Ordinal))
            {
                return outerMethod.Span;
            }

            SyntaxNode boundaryStart = creation.Parent;
            foreach (var candidateContainer in creation.Ancestors().Where(ancestor => ancestor is LambdaExpressionSyntax or MethodBlockBaseSyntax))
            {
                var nearestLocal = candidateContainer.DescendantNodes().OfType<VariableDeclaratorSyntax>()
                    .Where(declarator => declarator.SpanStart < creation.SpanStart
                        && ReferenceEquals(FindEnclosingExecutableContainer(declarator), candidateContainer)
                        && declarator.Names.Any(name => name.Identifier.ValueText.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
                        && GetDeclarationScopeSpan(declarator, candidateContainer).Contains(creation.SpanStart))
                    .OrderByDescending(declarator => declarator.SpanStart)
                    .FirstOrDefault();
                if (nearestLocal is not null)
                {
                    return GetDeclarationScopeSpan(nearestLocal, candidateContainer);
                }

                for (SyntaxNode? current = boundaryStart; current is not null && !ReferenceEquals(current, candidateContainer); current = current.Parent)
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

                if (DeclaresParameter(candidateContainer, trimmed))
                {
                    return candidateContainer.Span;
                }

                boundaryStart = candidateContainer;
            }

            // Containing-type fields and Option Explicit Off method-scoped
            // implicit locals remain in scope across the enclosing method.
            return outerMethod.Span;
        }

        return GetDeclarationScopeSpan(creation, container);
    }

    private static bool IsEnclosingContainer(SyntaxNode container, SyntaxNode targetNode) =>
        targetNode.Ancestors().Any(ancestor => ReferenceEquals(ancestor, container));

    private static bool DeclaresParameter(SyntaxNode container, string parameterName) =>
        container switch
        {
            LambdaExpressionSyntax lambda => (lambda.SubOrFunctionHeader.ParameterList?.Parameters ?? default)
                .Any(parameter => parameter.Identifier.Identifier.ValueText.Equals(parameterName, StringComparison.OrdinalIgnoreCase)),
            MethodBlockBaseSyntax { BlockStatement: MethodBaseSyntax method } => (method.ParameterList?.Parameters ?? default)
                .Any(parameter => parameter.Identifier.Identifier.ValueText.Equals(parameterName, StringComparison.OrdinalIgnoreCase)),
            _ => false
        };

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
