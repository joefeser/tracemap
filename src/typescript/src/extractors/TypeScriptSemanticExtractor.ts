import { compilerText, moduleName } from "../symbols/CompilerText";
import { invocationOccurrence } from "./InvocationOccurrence";
import path from "node:path";
import ts from "typescript";
import { CodeFact, EvidenceTiers, FactTypes, ScanManifest } from "../facts/Models";
import { createEvidence, createFact } from "../facts/FactFactory";
import { RuleIds, ScannerVersions } from "../facts/RuleIds";
import { hash } from "../util/Hash";
import { repoRelative } from "../util/Paths";
import { isDrizzleConfigPath } from "../scan/FileInventory";
import { TypeScriptSymbolIdentityProvider } from "../symbols/TypeScriptSymbolIdentityProvider";
import { LoadedProject } from "./TypeScriptProjectLoader";

export async function extractSemanticFacts(repoPath: string, manifest: ScanManifest, projects: readonly LoadedProject[]): Promise<CodeFact[]> {
  const provider = new TypeScriptSymbolIdentityProvider(repoPath);
  const facts: CodeFact[] = [];
  for (const project of projects) {
    for (const sourceFile of project.sourceFiles) {
      if (isDrizzleConfigPath(repoRelative(repoPath, sourceFile.fileName))) {
        continue;
      }
      await visit(repoPath, manifest, project, sourceFile, sourceFile, provider, facts);
    }
  }
  return facts;
}

async function visit(
  repoPath: string,
  manifest: ScanManifest,
  project: LoadedProject,
  node: ts.Node,
  sourceFile: ts.SourceFile,
  provider: TypeScriptSymbolIdentityProvider,
  facts: CodeFact[]
): Promise<void> {
  await addDeclarationFact(repoPath, manifest, project, node, sourceFile, provider, facts);
  await addPropertyAccessFact(repoPath, manifest, project, node, sourceFile, provider, facts);
  await addCallFacts(repoPath, manifest, project, node, sourceFile, provider, facts);
  await addObjectCreationFact(repoPath, manifest, project, node, sourceFile, provider, facts);
  await addLocalAliasFact(repoPath, manifest, project, node, sourceFile, provider, facts);
  await addRelationshipFacts(repoPath, manifest, project, node, sourceFile, provider, facts);
  for (const child of childrenOf(node)) {
    await visit(repoPath, manifest, project, child, sourceFile, provider, facts);
  }
}

async function addDeclarationFact(
  repoPath: string,
  manifest: ScanManifest,
  project: LoadedProject,
  node: ts.Node,
  sourceFile: ts.SourceFile,
  provider: TypeScriptSymbolIdentityProvider,
  facts: CodeFact[]
): Promise<void> {
  const named = node as { name?: ts.Node };
  if (!named.name || !ts.isIdentifier(named.name)) {
    return;
  }
  const factType = declarationFactType(node);
  if (!factType) {
    return;
  }
  const symbol = project.checker.getSymbolAtLocation(named.name);
  if (!symbol) {
    return;
  }
  const symbolId = await provider.symbolId(symbol, project.checker, sourceFile, node, named.name.text, {
    declarationNode: node,
    preferTypeDeclaration: factType === FactTypes.TypeDeclared
  });
  const packageIdentity = await provider.packageFor(sourceFile.fileName);
  const displayName = moduleName(repoPath, project.checker.getFullyQualifiedName(symbol)).replace(/^".*"\./, "");
  const namespace = namespaceFor(displayName);
  const properties = symbolProperties("target", symbolId, named.name.text, symbolKind(node), displayName, packageIdentity);
  const overloadProps: Record<string, string> = {};
  if (factType === FactTypes.MethodDeclared && isOverloadedCallable(symbol, project.checker, node)) {
    overloadProps.targetDeclarationSymbolId = await provider.declarationFamilySymbolId(symbol, sourceFile, node, named.name.text);
    overloadProps.overloadKind = hasCallableBody(node) ? "implementation" : "overload";
  }
  facts.push(
    createFact(
      manifest,
      factType,
      RuleIds.TypeScriptSemanticDeclarations,
      EvidenceTiers.Tier1Semantic,
      evidence(node, repoPath, sourceFile),
      {
        projectPath: project.projectPath,
        targetSymbol: displayName,
        contractElement: named.name.text,
        properties: {
          ...properties,
          ...overloadProps,
          name: named.name.text,
          typeName: named.name.text,
          namespace,
          targetSymbol: displayName,
          declarationKind: ts.SyntaxKind[node.kind],
          declarationSource: sourceFile.fileName.endsWith(".d.ts") ? "declaration" : "implementation",
          packageName: packageIdentity.name,
          packageVersion: packageIdentity.version
        }
      }
    )
  );
}

async function addPropertyAccessFact(
  repoPath: string,
  manifest: ScanManifest,
  project: LoadedProject,
  node: ts.Node,
  sourceFile: ts.SourceFile,
  provider: TypeScriptSymbolIdentityProvider,
  facts: CodeFact[]
): Promise<void> {
  if (!ts.isPropertyAccessExpression(node)) {
    return;
  }
  const rawSymbol = project.checker.getSymbolAtLocation(node.name);
  if (!rawSymbol) {
    return;
  }
  const propertyName = node.name.text;
  const resolution = resolveAliasedSymbol(rawSymbol, project.checker, project.program.getCompilerOptions());
  if (resolution.kind === "unresolved") {
    facts.push(
      createFact(manifest, FactTypes.AnalysisGap, RuleIds.TypeScriptImportCallGap, EvidenceTiers.Tier4Unknown, evidence(node, repoPath, sourceFile), {
        projectPath: project.projectPath,
        properties: {
          ...invocationOccurrence(repoRelative(repoPath, sourceFile.fileName), sourceFile, node),
          gapKind: "UnresolvedImportPropertyAccess",
          localAlias: propertyName,
          reason: resolution.reason
        }
      })
    );
    return;
  }
  const symbol = resolution.symbol;
  const symbolId = await provider.symbolId(symbol, project.checker, sourceFile, node.name, symbol.getName());
  const displayName = moduleName(repoPath, project.checker.getFullyQualifiedName(symbol)).replace(/^".*"\./, "");
  const packageIdentity = await provider.packageFor(sourceFile.fileName);
  const containingType = compilerText(repoPath, containingTypeName(symbol, project.checker, node));
  facts.push(
    createFact(
      manifest,
      FactTypes.PropertyAccessed,
      RuleIds.TypeScriptSemanticPropertyAccess,
      EvidenceTiers.Tier1Semantic,
      evidence(node, repoPath, sourceFile),
      {
        projectPath: project.projectPath,
        sourceSymbol: await containingSymbol(repoPath, project, sourceFile, node, provider),
        targetSymbol: displayName,
        contractElement: propertyName,
        properties: {
          ...invocationOccurrence(repoRelative(repoPath, sourceFile.fileName), sourceFile, node),
          ...symbolProperties("target", symbolId, propertyName, "property", displayName, packageIdentity),
          ...(resolution.kind === "resolved" ? { localAlias: propertyName } : {}),
          propertyName,
          memberName: propertyName,
          name: propertyName,
          containingType,
          targetSymbol: displayName,
          accessKind: isWriteAccess(node) ? "write" : "read",
          packageName: packageIdentity.name,
          packageVersion: packageIdentity.version
        }
      }
    )
  );
}

async function addCallFacts(
  repoPath: string,
  manifest: ScanManifest,
  project: LoadedProject,
  node: ts.Node,
  sourceFile: ts.SourceFile,
  provider: TypeScriptSymbolIdentityProvider,
  facts: CodeFact[]
): Promise<void> {
  if (!ts.isCallExpression(node)) {
    return;
  }
  const signature = project.checker.getResolvedSignature(node);
  const signatureDeclaration = signature?.getDeclaration();
  const declarationSymbol = signatureDeclaration ? (signatureDeclaration as ts.Declaration & { symbol?: ts.Symbol }).symbol : undefined;
  const rawSymbol = signatureDeclaration ? project.checker.getSymbolAtLocation(callNameNode(node)) ?? declarationSymbol : project.checker.getSymbolAtLocation(callNameNode(node));
  const methodName = callName(node.expression, sourceFile);
  if (!rawSymbol && !signature) {
    return;
  }
  const occurrence = invocationOccurrence(repoRelative(repoPath, sourceFile.fileName), sourceFile, node);
  // The checker also returns a recovery signature for missing, cyclic, or ambiguous imports.
  // A local alias alone cannot identify a callable declaration.
  let symbol = rawSymbol;
  let localAlias: string | undefined;
  if (rawSymbol) {
    const resolution = resolveAliasedSymbol(rawSymbol, project.checker, project.program.getCompilerOptions());
    if (resolution.kind === "unresolved") {
      facts.push(createFact(manifest, FactTypes.AnalysisGap, RuleIds.TypeScriptImportCallGap,
        EvidenceTiers.Tier4Unknown, evidence(node, repoPath, sourceFile), {
          projectPath: project.projectPath,
          properties: { ...occurrence, gapKind: "UnresolvedImportCall", localAlias: methodName,
            reason: resolution.reason }
        }));
      return;
    }
    if (resolution.kind === "resolved") {
      if (!signatureDeclaration) {
        facts.push(createFact(manifest, FactTypes.AnalysisGap, RuleIds.TypeScriptImportCallGap,
          EvidenceTiers.Tier4Unknown, evidence(node, repoPath, sourceFile), {
            projectPath: project.projectPath,
            properties: { ...occurrence, gapKind: "UnresolvedImportCall", localAlias: methodName,
              reason: "missing-target-or-call-signature" }
          }));
        return;
      }
      symbol = resolution.symbol;
      localAlias = methodName;
    }
  }
  const declaration = signatureDeclaration ?? node.expression;
  const canonicalName = symbol ? moduleName(repoPath, symbol.getName()) : methodName;
  const overloaded = Boolean(symbol && isOverloadedCallable(symbol, project.checker, declaration));
  if (overloaded && symbol && hasUnmatchedOverloadDiagnostic(project.diagnostics, sourceFile, node, project.checker)) {
    const familyId = await provider.declarationFamilySymbolId(symbol, sourceFile, declaration, canonicalName);
    facts.push(
      createFact(manifest, FactTypes.AnalysisGap, RuleIds.TypeScriptSemanticCallGraph, EvidenceTiers.Tier4Unknown, evidence(node, repoPath, sourceFile), {
        projectPath: project.projectPath,
        sourceSymbol: await containingSymbol(repoPath, project, sourceFile, node, provider),
        targetSymbol: moduleName(repoPath, project.checker.getFullyQualifiedName(symbol)).replace(/^".*"\./, ""),
        contractElement: canonicalName,
        properties: {
          ...occurrence,
          ...(localAlias ? { localAlias } : {}),
          gapKind: "UnresolvedOverloadCall",
          reason: "no-overload-matches-call",
          targetDeclarationSymbolId: familyId
        }
      })
    );
    return;
  }
  const symbolId = await provider.symbolId(symbol, project.checker, sourceFile, declaration, canonicalName, {
    resolvedSignature: signatureDeclaration ? signature : undefined
  });
  const displayName = symbol ? moduleName(repoPath, project.checker.getFullyQualifiedName(symbol)).replace(/^".*"\./, "") : methodName;
  const packageIdentity = await provider.packageFor(sourceFile.fileName);
  const caller = await containingSymbol(repoPath, project, sourceFile, node, provider);
  const containingType = symbol ? compilerText(repoPath, containingTypeName(symbol, project.checker, node)) : "";
  const overloadProps: Record<string, string> = {};
  if (overloaded && symbol) {
    overloadProps.targetDeclarationSymbolId = await provider.declarationFamilySymbolId(symbol, sourceFile, declaration, canonicalName);
    const declSignature =
      signatureDeclaration && isSignatureDeclarationNode(signatureDeclaration)
        ? project.checker.getSignatureFromDeclaration(signatureDeclaration) ?? signature
        : signature;
    if (declSignature && signatureDeclaration) {
      const sigParams = declSignature.parameters
        .map((param) => project.checker.typeToString(project.checker.getTypeOfSymbolAtLocation(param, signatureDeclaration)))
        .join(",");
      overloadProps.selectedOverloadSignature = compilerText(repoPath, `${canonicalName}(${sigParams})`);
    }
  }
  const aliasProps: Record<string, string> = localAlias ? { localAlias } : {};
  facts.push(
    createFact(
      manifest,
      FactTypes.MethodInvoked,
      RuleIds.TypeScriptSemanticMethodInvocation,
      EvidenceTiers.Tier1Semantic,
      evidence(node, repoPath, sourceFile),
      {
        projectPath: project.projectPath,
        sourceSymbol: caller,
        targetSymbol: displayName,
        contractElement: canonicalName,
        properties: {
          ...occurrence,
          ...symbolProperties("target", symbolId, canonicalName, "method", displayName, packageIdentity),
          ...aliasProps,
          ...overloadProps,
          methodName: canonicalName,
          memberName: canonicalName,
          name: canonicalName,
          containingType,
          targetSymbol: displayName,
          argumentCount: node.arguments.length,
          packageName: packageIdentity.name,
          packageVersion: packageIdentity.version
        }
      }
    )
  );
  facts.push(
    createFact(
      manifest,
      FactTypes.CallEdge,
      RuleIds.TypeScriptSemanticCallGraph,
      EvidenceTiers.Tier1Semantic,
      evidence(node, repoPath, sourceFile),
      {
        projectPath: project.projectPath,
        sourceSymbol: caller,
        targetSymbol: displayName,
        contractElement: canonicalName,
        properties: {
          ...occurrence,
          ...symbolProperties("target", symbolId, canonicalName, "method", displayName, packageIdentity),
          ...aliasProps,
          ...overloadProps,
          methodName: canonicalName,
          callKind: "method",
          containingType,
          packageName: packageIdentity.name,
          packageVersion: packageIdentity.version
        }
      }
    )
  );
  await addArgumentFacts(repoPath, manifest, project, node, sourceFile, provider, facts, signature, caller, displayName, packageIdentity);
}

async function addArgumentFacts(
  repoPath: string,
  manifest: ScanManifest,
  project: LoadedProject,
  node: ts.CallExpression,
  sourceFile: ts.SourceFile,
  provider: TypeScriptSymbolIdentityProvider,
  facts: CodeFact[],
  signature: ts.Signature | undefined,
  caller: string | null,
  callee: string,
  packageIdentity: { name: string; version: string }
): Promise<void> {
  const parameters = signature?.parameters ?? [];
  for (let index = 0; index < node.arguments.length; index++) {
    const argument = node.arguments[index];
    const parameter = parameters[index];
    const argumentSymbol = project.checker.getSymbolAtLocation(argument);
    const argumentSymbolId = argumentSymbol ? await provider.symbolId(argumentSymbol, project.checker, sourceFile, argument, argumentSymbol.getName()) : null;
    const parameterName = parameter?.getName() ?? `arg${index}`;
    const parameterType = parameter ? compilerText(repoPath, project.checker.typeToString(project.checker.getTypeOfSymbolAtLocation(parameter, argument))) : "";
    const parameterSymbolId = parameter ? await provider.symbolId(parameter, project.checker, sourceFile, argument, parameterName) : null;
    const argumentDisplayName = argumentSymbol ? moduleName(repoPath, project.checker.getFullyQualifiedName(argumentSymbol)).replace(/^".*"\./, "") : "";
    const parameterDisplayName = parameter ? moduleName(repoPath, project.checker.getFullyQualifiedName(parameter)).replace(/^".*"\./, "") : "";
    const roleProperties = {
      ...(argumentSymbol && argumentSymbolId ? symbolProperties("argument", argumentSymbolId, moduleName(repoPath, argumentSymbol.getName()), "symbol", argumentDisplayName, packageIdentity) : {}),
      ...(parameter && parameterSymbolId ? symbolProperties("parameter", parameterSymbolId, parameterName, "parameter", parameterDisplayName, packageIdentity) : {})
    };
    facts.push(
      createFact(
        manifest,
        FactTypes.ArgumentPassed,
        RuleIds.TypeScriptSemanticValueFlow,
        EvidenceTiers.Tier1Semantic,
        evidence(argument, repoPath, sourceFile, undefined, undefined, hash(argument.getText(sourceFile))),
        {
          projectPath: project.projectPath,
          sourceSymbol: caller,
          targetSymbol: callee,
          contractElement: parameterName,
          properties: {
            ...roleProperties,
            ...invocationOccurrence(repoRelative(repoPath, sourceFile.fileName), sourceFile, argument),
            parentOccurrenceId: invocationOccurrence(repoRelative(repoPath, sourceFile.fileName), sourceFile, node).occurrenceId,
            parameterName,
            parameterType,
            parameterOrdinal: index,
            argumentOrdinal: index,
            argumentExpressionKind: ts.SyntaxKind[argument.kind],
            argumentExpressionHash: hash(argument.getText(sourceFile)),
            argumentSymbol: argumentSymbol ? moduleName(repoPath, argumentSymbol.getName()) : "",
            argumentSymbolId: argumentSymbolId ?? "",
            argumentSymbolKind: argumentSymbol ? "symbol" : "",
            argumentType: compilerText(repoPath, project.checker.typeToString(project.checker.getTypeAtLocation(argument))),
            packageName: packageIdentity.name,
            packageVersion: packageIdentity.version
          }
        }
      )
    );
  }
}

async function addObjectCreationFact(
  repoPath: string,
  manifest: ScanManifest,
  project: LoadedProject,
  node: ts.Node,
  sourceFile: ts.SourceFile,
  provider: TypeScriptSymbolIdentityProvider,
  facts: CodeFact[]
): Promise<void> {
  if (!ts.isNewExpression(node)) {
    return;
  }
  const type = project.checker.getTypeAtLocation(node.expression);
  const exprNode = ts.isPropertyAccessExpression(node.expression) ? node.expression.name : node.expression;
  const exprSymbol = project.checker.getSymbolAtLocation(exprNode);
  const rawSymbol = exprSymbol && (exprSymbol.flags & ts.SymbolFlags.Alias) ? exprSymbol : (type.symbol ?? exprSymbol);
  const createdType = safeExpressionName(node.expression) ?? `new-${ts.SyntaxKind[node.expression.kind]}`;
  let symbol = rawSymbol;
  let localAlias: string | undefined;
  if (rawSymbol) {
    const resolution = resolveAliasedSymbol(rawSymbol, project.checker, project.program.getCompilerOptions());
    if (resolution.kind === "unresolved") {
      facts.push(
        createFact(manifest, FactTypes.AnalysisGap, RuleIds.TypeScriptImportCallGap, EvidenceTiers.Tier4Unknown, evidence(node, repoPath, sourceFile), {
          projectPath: project.projectPath,
          properties: {
            ...invocationOccurrence(repoRelative(repoPath, sourceFile.fileName), sourceFile, node),
            gapKind: "UnresolvedImportObjectCreation",
            localAlias: createdType,
            reason: resolution.reason
          }
        })
      );
      return;
    }
    if (resolution.kind === "resolved") {
      symbol = resolution.symbol;
      localAlias = createdType;
    }
  }
  const symbolId = await provider.symbolId(symbol, project.checker, sourceFile, node.expression, createdType, {
    preferTypeDeclaration: true
  });
  const packageIdentity = await provider.packageFor(sourceFile.fileName);
  const target = symbol ? moduleName(repoPath, project.checker.getFullyQualifiedName(symbol)).replace(/^".*"\./, "") : createdType;
  facts.push(
    createFact(
      manifest,
      FactTypes.ObjectCreated,
      RuleIds.TypeScriptSemanticObjectCreation,
      EvidenceTiers.Tier1Semantic,
      evidence(node, repoPath, sourceFile),
      {
        projectPath: project.projectPath,
        sourceSymbol: await containingSymbol(repoPath, project, sourceFile, node, provider),
        targetSymbol: target,
        contractElement: createdType,
        properties: {
          ...invocationOccurrence(repoRelative(repoPath, sourceFile.fileName), sourceFile, node),
          ...symbolProperties("target", symbolId, createdType, "type", target, packageIdentity),
          ...(localAlias ? { localAlias } : {}),
          name: createdType,
          typeName: createdType,
          expressionHash: hash(node.expression.getText(sourceFile)),
          assignedTo: assignedToName(node, sourceFile) ?? "",
          argumentCount: node.arguments?.length ?? 0,
          packageName: packageIdentity.name,
          packageVersion: packageIdentity.version
        }
      }
    )
  );
}

async function addLocalAliasFact(
  repoPath: string,
  manifest: ScanManifest,
  project: LoadedProject,
  node: ts.Node,
  sourceFile: ts.SourceFile,
  provider: TypeScriptSymbolIdentityProvider,
  facts: CodeFact[]
): Promise<void> {
  if (!ts.isVariableDeclaration(node) || !node.initializer || !ts.isIdentifier(node.name)) {
    return;
  }
  const aliasSymbol = project.checker.getSymbolAtLocation(node.name);
  const rawOriginSymbol = project.checker.getSymbolAtLocation(node.initializer);
  if (!aliasSymbol || !rawOriginSymbol) {
    return;
  }
  const originResolution = resolveAliasedSymbol(rawOriginSymbol, project.checker, project.program.getCompilerOptions());
  if (originResolution.kind === "unresolved") {
    facts.push(
      createFact(manifest, FactTypes.AnalysisGap, RuleIds.TypeScriptImportCallGap, EvidenceTiers.Tier4Unknown, evidence(node, repoPath, sourceFile), {
        projectPath: project.projectPath,
        sourceSymbol: await containingSymbol(repoPath, project, sourceFile, node, provider),
        targetSymbol: aliasSymbol.getName(),
        contractElement: aliasSymbol.getName(),
        properties: {
          ...invocationOccurrence(repoRelative(repoPath, sourceFile.fileName), sourceFile, node.initializer),
          gapKind: "UnresolvedImportLocalAlias",
          aliasSymbol: aliasSymbol.getName(),
          localAlias: rawOriginSymbol.getName(),
          reason: originResolution.reason
        }
      })
    );
    return;
  }
  const originSymbol = originResolution.symbol;
  const aliasId = await provider.symbolId(aliasSymbol, project.checker, sourceFile, node.name, node.name.text);
  const originId = await provider.symbolId(originSymbol, project.checker, sourceFile, node.initializer, originSymbol.getName());
  facts.push(
    createFact(
      manifest,
      FactTypes.LocalAlias,
      RuleIds.TypeScriptSemanticLocalAlias,
      EvidenceTiers.Tier1Semantic,
      evidence(node, repoPath, sourceFile, undefined, undefined, hash(node.initializer.getText(sourceFile))),
      {
        projectPath: project.projectPath,
        sourceSymbol: await containingSymbol(repoPath, project, sourceFile, node, provider),
        targetSymbol: aliasSymbol.getName(),
        contractElement: aliasSymbol.getName(),
        properties: {
          aliasSymbol: aliasSymbol.getName(),
          aliasSymbolId: aliasId,
          targetSymbolId: aliasId,
          aliasSymbolKind: "local",
          aliasType: compilerText(repoPath, project.checker.typeToString(project.checker.getTypeAtLocation(node.name))),
          originSymbol: moduleName(repoPath, originSymbol.getName()),
          originSymbolId: originId,
          ...(originResolution.kind === "resolved" ? { originLocalAlias: rawOriginSymbol.getName() } : {}),
          originSymbolKind: "symbol",
          originType: compilerText(repoPath, project.checker.typeToString(project.checker.getTypeAtLocation(node.initializer))),
          expressionHash: hash(node.initializer.getText(sourceFile))
        }
      }
    )
  );
}

async function addRelationshipFacts(
  repoPath: string,
  manifest: ScanManifest,
  project: LoadedProject,
  node: ts.Node,
  sourceFile: ts.SourceFile,
  provider: TypeScriptSymbolIdentityProvider,
  facts: CodeFact[]
): Promise<void> {
  if (!ts.isClassDeclaration(node) && !ts.isInterfaceDeclaration(node)) {
    return;
  }
  if (!node.name) {
    return;
  }
  const sourceSymbol = project.checker.getSymbolAtLocation(node.name);
  if (!sourceSymbol) {
    return;
  }
  const sourceId = await provider.symbolId(sourceSymbol, project.checker, sourceFile, node.name, node.name.text, {
    declarationNode: node,
    preferTypeDeclaration: true
  });
  for (const clause of node.heritageClauses ?? []) {
    const relationshipKind = clause.token === ts.SyntaxKind.ExtendsKeyword
      ? ts.isInterfaceDeclaration(node)
        ? "ExtendsInterface"
        : "ExtendsClass"
      : "ImplementsInterface";
    for (const typeNode of clause.types) {
      const rawTargetSymbol = project.checker.getSymbolAtLocation(typeNode.expression);
      if (!rawTargetSymbol) {
        continue;
      }
      const targetName = safeExpressionName(typeNode.expression) ?? rawTargetSymbol.getName();
      const resolution = resolveAliasedSymbol(rawTargetSymbol, project.checker, project.program.getCompilerOptions());
      if (resolution.kind === "unresolved") {
        facts.push(
          createFact(manifest, FactTypes.AnalysisGap, RuleIds.TypeScriptImportCallGap, EvidenceTiers.Tier4Unknown, evidence(typeNode, repoPath, sourceFile), {
            projectPath: project.projectPath,
            sourceSymbol: sourceSymbol.getName(),
            properties: {
              ...invocationOccurrence(repoRelative(repoPath, sourceFile.fileName), sourceFile, typeNode),
              gapKind: "UnresolvedImportHeritage",
              localAlias: targetName,
              relationshipKind,
              reason: resolution.reason
            }
          })
        );
        continue;
      }
      const targetSymbol = resolution.symbol;
      const targetId = await provider.symbolId(targetSymbol, project.checker, sourceFile, typeNode.expression, targetSymbol.getName(), {
        preferTypeDeclaration: true
      });
      const canonicalTargetName = targetSymbol.getName();
      facts.push(
        createFact(
          manifest,
          FactTypes.SymbolRelationship,
          RuleIds.TypeScriptSemanticSymbolRelationship,
          EvidenceTiers.Tier1Semantic,
          evidence(typeNode, repoPath, sourceFile),
          {
            projectPath: project.projectPath,
            sourceSymbol: sourceSymbol.getName(),
            targetSymbol: canonicalTargetName,
            contractElement: canonicalTargetName,
            properties: {
              relationshipKind,
              sourceSymbol: sourceSymbol.getName(),
              targetSymbol: canonicalTargetName,
              sourceSymbolId: sourceId,
              targetSymbolId: targetId,
              ...(resolution.kind === "resolved" ? { localAlias: targetName } : {}),
              name: canonicalTargetName
            }
          }
        )
      );
    }
  }
  if (ts.isClassDeclaration(node)) {
    for (const member of node.members) {
      const modifiers = ts.getModifiers(member as ts.HasModifiers) ?? [];
      if (!modifiers.some((modifier) => modifier.kind === ts.SyntaxKind.OverrideKeyword)) {
        continue;
      }
      const named = member as { name?: ts.Node };
      if (!named.name || !ts.isIdentifier(named.name)) {
        continue;
      }
      const memberSymbol = project.checker.getSymbolAtLocation(named.name);
      if (!memberSymbol) {
        continue;
      }
      const memberId = await provider.symbolId(memberSymbol, project.checker, sourceFile, named.name, named.name.text);
      facts.push(
        createFact(
          manifest,
          FactTypes.SymbolRelationship,
          RuleIds.TypeScriptSemanticSymbolRelationship,
          EvidenceTiers.Tier1Semantic,
          evidence(member, repoPath, sourceFile),
          {
            projectPath: project.projectPath,
            sourceSymbol: memberSymbol.getName(),
            targetSymbol: memberSymbol.getName(),
            contractElement: memberSymbol.getName(),
            properties: {
              relationshipKind: "Overrides",
              sourceSymbol: memberSymbol.getName(),
              targetSymbol: memberSymbol.getName(),
              sourceSymbolId: memberId,
              targetSymbolId: memberId,
              name: memberSymbol.getName()
            }
          }
        )
      );
    }
  }
}

function declarationFactType(node: ts.Node): string | null {
  if (ts.isClassDeclaration(node) || ts.isInterfaceDeclaration(node) || ts.isTypeAliasDeclaration(node) || ts.isEnumDeclaration(node)) {
    return FactTypes.TypeDeclared;
  }
  if (ts.isFunctionDeclaration(node) || ts.isMethodDeclaration(node) || ts.isMethodSignature(node)) {
    return FactTypes.MethodDeclared;
  }
  if (ts.isPropertyDeclaration(node) || ts.isPropertySignature(node)) {
    return FactTypes.PropertyDeclared;
  }
  if (ts.isParameter(node)) {
    return FactTypes.ParameterDeclared;
  }
  return null;
}

function symbolProperties(
  role: "source" | "target" | "argument" | "parameter" | "origin",
  symbolId: string,
  symbolName: string,
  symbolKind: string,
  displayName: string,
  packageIdentity: { name: string; version: string }
): Record<string, string> {
  return {
    [`${role}SymbolId`]: symbolId,
    [`${role}Symbol`]: symbolName,
    [`${role}SymbolLanguage`]: "typescript",
    [`${role}SymbolKind`]: symbolKind,
    [`${role}SymbolDisplayName`]: displayName,
    [`${role}DisplayName`]: displayName,
    [`${role}AssemblyName`]: packageIdentity.name,
    [`${role}AssemblyVersion`]: packageIdentity.version
  };
}

function symbolKind(node: ts.Node): string {
  if (ts.isClassDeclaration(node)) return "class";
  if (ts.isInterfaceDeclaration(node)) return "interface";
  if (ts.isTypeAliasDeclaration(node)) return "type";
  if (ts.isEnumDeclaration(node)) return "enum";
  if (ts.isFunctionDeclaration(node) || ts.isMethodDeclaration(node) || ts.isMethodSignature(node)) return "method";
  if (ts.isPropertyDeclaration(node) || ts.isPropertySignature(node)) return "property";
  if (ts.isParameter(node)) return "parameter";
  return "symbol";
}

function namespaceFor(displayName: string): string {
  const index = displayName.lastIndexOf(".");
  return index > 0 ? displayName.slice(0, index) : "";
}

function containingTypeName(symbol: ts.Symbol, checker: ts.TypeChecker, node: ts.Node): string {
  const parent = symbol.valueDeclaration?.parent;
  if (parent && (ts.isClassDeclaration(parent) || ts.isInterfaceDeclaration(parent)) && parent.name) {
    return parent.name.text;
  }
  const type = checker.getTypeAtLocation(node);
  return checker.typeToString(type);
}

async function containingSymbol(
  repoPath: string,
  project: LoadedProject,
  sourceFile: ts.SourceFile,
  node: ts.Node,
  provider: TypeScriptSymbolIdentityProvider
): Promise<string | null> {
  let current: ts.Node | undefined = node.parent;
  while (current) {
    const named = current as { name?: ts.Node };
    if ((ts.isFunctionDeclaration(current) || ts.isMethodDeclaration(current) || ts.isConstructorDeclaration(current) || ts.isArrowFunction(current) || ts.isFunctionExpression(current)) && named.name && ts.isIdentifier(named.name)) {
      const symbol = project.checker.getSymbolAtLocation(named.name);
      return symbol ? provider.symbolId(symbol, project.checker, sourceFile, named.name, named.name.text, { declarationNode: current }) : named.name.text;
    }
    if (ts.isConstructorDeclaration(current)) {
      const containingClass = current.parent;
      if (ts.isClassDeclaration(containingClass) && containingClass.name) {
        const symbol = project.checker.getSymbolAtLocation(containingClass.name);
        const name = `${containingClass.name.text}.constructor`;
        return symbol ? `${await provider.symbolId(symbol, project.checker, sourceFile, containingClass.name, containingClass.name.text)} constructor` : name;
      }
    }
    if ((ts.isArrowFunction(current) || ts.isFunctionExpression(current)) && ts.isVariableDeclaration(current.parent) && ts.isIdentifier(current.parent.name)) {
      const symbol = project.checker.getSymbolAtLocation(current.parent.name);
      return symbol ? provider.symbolId(symbol, project.checker, sourceFile, current.parent.name, current.parent.name.text) : current.parent.name.text;
    }
    current = current.parent;
  }
  return null;
}

function callNameNode(node: ts.CallExpression): ts.Node {
  return ts.isPropertyAccessExpression(node.expression) ? node.expression.name : node.expression;
}

function callName(expression: ts.Expression, sourceFile: ts.SourceFile): string {
  if (ts.isPropertyAccessExpression(expression)) return expression.name.text;
  if (ts.isIdentifier(expression)) return expression.text;
  return ts.SyntaxKind[expression.kind];
}

function isWriteAccess(node: ts.PropertyAccessExpression): boolean {
  const parent = node.parent;
  return ts.isBinaryExpression(parent) && parent.left === node && parent.operatorToken.kind === ts.SyntaxKind.EqualsToken;
}

function assignedToName(node: ts.Node, sourceFile: ts.SourceFile): string | null {
  const parent = node.parent;
  if (ts.isVariableDeclaration(parent)) {
    return bindingName(parent.name);
  }
  if (ts.isBinaryExpression(parent) && parent.operatorToken.kind === ts.SyntaxKind.EqualsToken) {
    return safeExpressionName(parent.left);
  }
  return null;
}

function bindingName(name: ts.BindingName): string {
  if (ts.isIdentifier(name)) {
    return name.text;
  }
  return ts.isObjectBindingPattern(name) ? "object-binding-pattern" : "array-binding-pattern";
}

function safeExpressionName(expression: ts.Expression): string | null {
  if (ts.isIdentifier(expression)) {
    return expression.text;
  }
  if (ts.isPropertyAccessExpression(expression)) {
    const receiver = safeExpressionName(expression.expression);
    return receiver ? `${receiver}.${expression.name.text}` : expression.name.text;
  }
  if (expression.kind === ts.SyntaxKind.ThisKeyword) {
    return "this";
  }
  if (expression.kind === ts.SyntaxKind.SuperKeyword) {
    return "super";
  }
  return null;
}

function evidence(node: ts.Node, repoPath: string, sourceFile: ts.SourceFile, startLine?: number, endLine?: number, snippetHash: string | null = null) {
  const start = sourceFile.getLineAndCharacterOfPosition(node.getStart(sourceFile)).line + 1;
  const end = sourceFile.getLineAndCharacterOfPosition(node.getEnd()).line + 1;
  return createEvidence(repoRelative(repoPath, sourceFile.fileName), startLine ?? start, endLine ?? end, "typescript-semantic", ScannerVersions.TypeScriptSemanticExtractor, snippetHash);
}

function childrenOf(node: ts.Node): ts.Node[] {
  const children: ts.Node[] = [];
  ts.forEachChild(node, (child) => {
    children.push(child);
  });
  return children;
}

type AliasResolution =
  | { kind: "not-alias"; symbol: ts.Symbol }
  | { kind: "resolved"; symbol: ts.Symbol; localAlias: string }
  | { kind: "unresolved"; localAlias: string; reason: "missing-target-or-call-signature" | "cyclic-import-alias" | "ambiguous-import-alias" };

const moduleSymbolIds = new WeakMap<ts.Symbol, number>();
let nextModuleSymbolId = 1;

function moduleSymbolKey(modSym: ts.Symbol, exportName: string): string {
  let id = moduleSymbolIds.get(modSym);
  if (id === undefined) {
    id = nextModuleSymbolId++;
    moduleSymbolIds.set(modSym, id);
  }
  return `${id}::${exportName}`;
}

function allowsSyntheticDefaultImports(options: ts.CompilerOptions | undefined): boolean {
  if (!options) {
    return false;
  }
  if (options.allowSyntheticDefaultImports !== undefined) {
    return Boolean(options.allowSyntheticDefaultImports);
  }
  const mod = options.module;
  const isNodeModule = mod !== undefined && mod >= ts.ModuleKind.Node16 && mod <= ts.ModuleKind.NodeNext;
  const esModuleInterop = options.esModuleInterop ?? (isNodeModule || mod === ts.ModuleKind.Preserve);
  return Boolean(
    esModuleInterop ||
    mod === ts.ModuleKind.System ||
    mod === ts.ModuleKind.Preserve ||
    options.moduleResolution === ts.ModuleResolutionKind.Bundler
  );
}

function resolveAliasedSymbol(
  symbol: ts.Symbol,
  checker: ts.TypeChecker,
  compilerOptions?: ts.CompilerOptions
): AliasResolution {
  if (!(symbol.flags & ts.SymbolFlags.Alias)) {
    return { kind: "not-alias", symbol };
  }
  const localAlias = symbol.getName();
  const traced = traceAliasSymbol(symbol, checker, compilerOptions, new Set<string>());
  if (traced.cyclic && traced.targets.length === 0) {
    return { kind: "unresolved", localAlias, reason: "cyclic-import-alias" };
  }
  if (traced.targets.length > 1) {
    return { kind: "unresolved", localAlias, reason: "ambiguous-import-alias" };
  }
  if (traced.targets.length === 1) {
    const target = traced.targets[0];
    if (isValidResolvedSymbol(target, symbol)) {
      return { kind: "resolved", symbol: target, localAlias };
    }
    return { kind: "unresolved", localAlias, reason: "missing-target-or-call-signature" };
  }
  // Fallback for ambient/CommonJS alias forms (e.g. import = require, export = ...)
  // where explicit ES module specifier tracing had no AST edge.
  if (!traced.handled) {
    const aliased = checker.getAliasedSymbol(symbol);
    if (isValidResolvedSymbol(aliased, symbol)) {
      return { kind: "resolved", symbol: aliased, localAlias };
    }
  }
  return { kind: "unresolved", localAlias, reason: "missing-target-or-call-signature" };
}

function isValidResolvedSymbol(candidate: ts.Symbol | undefined, original: ts.Symbol): candidate is ts.Symbol {
  if (!candidate || candidate === original) {
    return false;
  }
  if (candidate.flags === 0 || (candidate.flags & ts.SymbolFlags.Alias) !== 0) {
    return false;
  }
  if (candidate.escapedName === "unknown") {
    return false;
  }
  return Boolean(candidate.declarations && candidate.declarations.length > 0);
}

function traceAliasSymbol(
  symbol: ts.Symbol,
  checker: ts.TypeChecker,
  compilerOptions: ts.CompilerOptions | undefined,
  visited: Set<string>
): { targets: ts.Symbol[]; cyclic: boolean; handled: boolean } {
  const declarations = symbol.declarations ?? [];
  if (declarations.length === 0) {
    return { targets: [], cyclic: false, handled: false };
  }
  const targets: ts.Symbol[] = [];
  let cyclic = false;
  let handled = false;
  const addTarget = (candidate: ts.Symbol) => {
    if (!targets.includes(candidate)) {
      targets.push(candidate);
    }
  };
  for (const decl of declarations) {
    if (ts.isImportSpecifier(decl)) {
      handled = true;
      const exportName = decl.propertyName?.text ?? decl.name.text;
      const moduleSpecifier = decl.parent.parent.parent.moduleSpecifier;
      const res = resolveModuleExport(moduleSpecifier, exportName, checker, compilerOptions, new Set(visited), false);
      res.targets.forEach(addTarget);
      cyclic = cyclic || res.cyclic;
    } else if (ts.isImportClause(decl) && decl.name) {
      handled = true;
      const moduleSpecifier = decl.parent.moduleSpecifier;
      const res = resolveModuleExport(moduleSpecifier, "default", checker, compilerOptions, new Set(visited), true);
      res.targets.forEach(addTarget);
      cyclic = cyclic || res.cyclic;
    } else if (ts.isNamespaceImport(decl)) {
      handled = true;
      const modSym = checker.getSymbolAtLocation(decl.parent.parent.moduleSpecifier);
      if (modSym && modSym.declarations?.length) {
        addTarget(modSym);
      }
    } else if (ts.isExportSpecifier(decl)) {
      handled = true;
      const exportDecl = decl.parent.parent;
      const exportName = decl.propertyName?.text ?? decl.name.text;
      if (exportDecl.moduleSpecifier) {
        const res = resolveModuleExport(exportDecl.moduleSpecifier, exportName, checker, compilerOptions, new Set(visited), false);
        res.targets.forEach(addTarget);
        cyclic = cyclic || res.cyclic;
      } else {
        // Resolve the export specifier's immediate local binding so `import { x } from "./ambig"; export { x };`
        // traces through the import chain instead of collapsing to TypeScript's recovery target.
        const localTarget = checker.getExportSpecifierLocalTargetSymbol(decl);
        if (localTarget && localTarget !== symbol) {
          const res = resolveExportSymbol(localTarget, checker, compilerOptions, new Set(visited));
          res.targets.forEach(addTarget);
          cyclic = cyclic || res.cyclic;
        }
      }
    }
  }
  return { targets, cyclic, handled };
}

function resolveExportSymbol(
  candidate: ts.Symbol,
  checker: ts.TypeChecker,
  compilerOptions: ts.CompilerOptions | undefined,
  visited: Set<string>
): { targets: ts.Symbol[]; cyclic: boolean } {
  if (candidate.flags & ts.SymbolFlags.Alias) {
    const next = traceAliasSymbol(candidate, checker, compilerOptions, visited);
    if (next.handled) {
      return { targets: next.targets, cyclic: next.cyclic };
    }
    const aliased = checker.getAliasedSymbol(candidate);
    return isValidResolvedSymbol(aliased, candidate)
      ? { targets: [aliased], cyclic: false }
      : { targets: [], cyclic: false };
  }
  return candidate.declarations?.length ? { targets: [candidate], cyclic: false } : { targets: [], cyclic: false };
}

function resolveModuleExport(
  moduleSpecifier: ts.Expression,
  exportName: string,
  checker: ts.TypeChecker,
  compilerOptions: ts.CompilerOptions | undefined,
  visited: Set<string>,
  isDefaultImport: boolean
): { targets: ts.Symbol[]; cyclic: boolean } {
  const modSym = checker.getSymbolAtLocation(moduleSpecifier);
  if (!modSym) {
    return { targets: [], cyclic: false };
  }
  const modFile = (modSym.valueDeclaration ?? modSym.declarations?.[0])?.getSourceFile();
  if (!modFile) {
    return { targets: [], cyclic: false };
  }
  const visitKey = moduleSymbolKey(modSym, exportName);
  if (visited.has(visitKey)) {
    return { targets: [], cyclic: true };
  }
  visited.add(visitKey);

  // Explicit named export takes precedence over `export *` in TypeScript.
  const escapedExportName = ts.escapeLeadingUnderscores(exportName);
  const explicit = modSym.exports?.get(escapedExportName);
  if (explicit) {
    return resolveExportSymbol(explicit, checker, compilerOptions, visited);
  }

  // CommonJS `export =` assignments:
  // - Default imports (`import x from "./cjs"`) require synthetic default interop (`esModuleInterop` / `allowSyntheticDefaultImports`).
  // - Named imports (`import { work } from "./cjs"`) resolve exported members of the `export =` target.
  const exportEquals = modSym.exports?.get(ts.InternalSymbolName.ExportEquals);
  if (exportEquals) {
    if (isDefaultImport) {
      return allowsSyntheticDefaultImports(compilerOptions)
        ? resolveExportSymbol(exportEquals, checker, compilerOptions, visited)
        : { targets: [], cyclic: false };
    }
    const target = exportEquals.flags & ts.SymbolFlags.Alias ? checker.getAliasedSymbol(exportEquals) : exportEquals;
    if (target && target !== exportEquals) {
      const exportedMember = target.exports?.get(escapedExportName);
      if (exportedMember) {
        return resolveExportSymbol(exportedMember, checker, compilerOptions, visited);
      }
      const targetDecl = target.valueDeclaration ?? target.declarations?.[0];
      if (targetDecl) {
        const propertyMember = checker.getTypeOfSymbolAtLocation(target, targetDecl).getProperty(exportName);
        if (propertyMember) {
          return resolveExportSymbol(propertyMember, checker, compilerOptions, visited);
        }
      }
    } else if (exportEquals.valueDeclaration) {
      const propertyMember = checker.getTypeOfSymbolAtLocation(exportEquals, exportEquals.valueDeclaration).getProperty(exportName);
      if (propertyMember) {
        return resolveExportSymbol(propertyMember, checker, compilerOptions, visited);
      }
    }
    if (exportName === "default" && allowsSyntheticDefaultImports(compilerOptions)) {
      return resolveExportSymbol(exportEquals, checker, compilerOptions, visited);
    }
    return { targets: [], cyclic: false };
  }

  // ES module `export * from "..."` never re-exports `default`.
  if (exportName === "default") {
    return { targets: [], cyclic: false };
  }

  // Otherwise inspect `export * from "..."` declarations; multiple distinct targets are ambiguous (TS2308).
  const targets: ts.Symbol[] = [];
  let cyclic = false;
  const statementLists: ts.Statement[][] = [];
  for (const decl of modSym.declarations ?? []) {
    if (ts.isModuleDeclaration(decl) && decl.body && ts.isModuleBlock(decl.body)) {
      statementLists.push([...decl.body.statements]);
    } else if (ts.isSourceFile(decl)) {
      statementLists.push([...decl.statements]);
    }
  }
  if (statementLists.length === 0) {
    statementLists.push([...modFile.statements]);
  }
  for (const statements of statementLists) {
    for (const stmt of statements) {
      if (ts.isExportDeclaration(stmt) && !stmt.exportClause && stmt.moduleSpecifier) {
        const branch = resolveModuleExport(stmt.moduleSpecifier, exportName, checker, compilerOptions, new Set(visited), isDefaultImport);
        for (const candidate of branch.targets) {
          if (!targets.includes(candidate)) {
            targets.push(candidate);
          }
        }
        cyclic = cyclic || branch.cyclic;
      }
    }
  }
  return { targets, cyclic };
}

function isOverloadedCallable(symbol: ts.Symbol, checker: ts.TypeChecker, declaration: ts.Node): boolean {
  const callableDecls = (symbol.declarations ?? []).filter(
    (decl) =>
      ts.isFunctionDeclaration(decl) ||
      ts.isMethodDeclaration(decl) ||
      ts.isMethodSignature(decl) ||
      ts.isConstructorDeclaration(decl) ||
      ts.isCallSignatureDeclaration(decl)
  );
  if (callableDecls.length > 1) {
    return true;
  }
  if (ts.isFunctionDeclaration(declaration) || ts.isMethodDeclaration(declaration) || ts.isMethodSignature(declaration)) {
    const type = checker.getTypeOfSymbolAtLocation(symbol, declaration);
    return checker.getSignaturesOfType(type, ts.SignatureKind.Call).length > 1;
  }
  return false;
}

function hasCallableBody(node: ts.Node): boolean {
  return (ts.isFunctionDeclaration(node) || ts.isMethodDeclaration(node) || ts.isConstructorDeclaration(node)) && Boolean(node.body);
}

function isSignatureDeclarationNode(node: ts.Node): node is ts.SignatureDeclaration {
  return (
    ts.isMethodDeclaration(node) ||
    ts.isMethodSignature(node) ||
    ts.isFunctionDeclaration(node) ||
    ts.isConstructorDeclaration(node) ||
    ts.isCallSignatureDeclaration(node)
  );
}

function hasUnmatchedOverloadDiagnostic(
  diagnostics: readonly ts.Diagnostic[],
  sourceFile: ts.SourceFile,
  node: ts.CallExpression,
  checker: ts.TypeChecker
): boolean {
  const start = node.getStart(sourceFile);
  const end = node.getEnd();
  return diagnostics.some((diagnostic) => {
    if (
      diagnostic.code !== 2769 ||
      diagnostic.file?.fileName !== sourceFile.fileName ||
      diagnostic.start === undefined
    ) {
      return false;
    }
    const diagStart = diagnostic.start;
    const diagEnd = diagStart + (diagnostic.length ?? 0);
    if (diagStart < start || diagEnd > end) {
      return false;
    }
    return !hasDescendantOverloadCallOwningDiagnostic(node, sourceFile, checker, diagStart, diagEnd);
  });
}

function hasDescendantOverloadCallOwningDiagnostic(
  root: ts.CallExpression,
  sourceFile: ts.SourceFile,
  checker: ts.TypeChecker,
  diagStart: number,
  diagEnd: number
): boolean {
  let found = false;
  const visitChild = (child: ts.Node): void => {
    if (found) {
      return;
    }
    if (child !== root && ts.isCallExpression(child)) {
      const childStart = child.getStart(sourceFile);
      const childEnd = child.getEnd();
      if (diagStart >= childStart && diagEnd <= childEnd) {
        // A TS2769 whose exact span is the entire descendant call expression diagnoses that call's
        // result as an argument/return value of an enclosing call (e.g. `outer(inner())`), not the
        // descendant call itself.
        const spansWholeDescendant = diagStart === childStart && diagEnd === childEnd;
        if (!spansWholeDescendant) {
          const calleeType = checker.getTypeAtLocation(child.expression);
          if (checker.getSignaturesOfType(calleeType, ts.SignatureKind.Call).length > 1) {
            found = true;
            return;
          }
        }
      }
    }
    ts.forEachChild(child, visitChild);
  };
  ts.forEachChild(root, visitChild);
  return found;
}
