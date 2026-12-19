import { compilerText, moduleName } from "./CompilerText";
import path from "node:path";
import ts from "typescript";
import { PackageIdentity, findNearestPackageIdentity } from "../extractors/PackageJsonExtractor";
import { normalizePath, repoRelative } from "../util/Paths";

export interface SymbolIdOptions {
  readonly preferTypeDeclaration?: boolean;
  readonly declarationNode?: ts.Node;
  readonly resolvedSignature?: ts.Signature;
}

export class TypeScriptSymbolIdentityProvider {
  private readonly packageCache = new Map<string, PackageIdentity>();

  constructor(private readonly repoPath: string) {}

  async packageFor(filePath: string): Promise<PackageIdentity> {
    const directory = path.dirname(filePath);
    const cached = this.packageCache.get(directory);
    if (cached) {
      return cached;
    }
    const identity = await findNearestPackageIdentity(this.repoPath, filePath);
    this.packageCache.set(directory, identity);
    return identity;
  }

  async symbolId(
    symbol: ts.Symbol | undefined,
    checker: ts.TypeChecker,
    sourceFile: ts.SourceFile,
    node: ts.Node,
    fallbackName: string,
    options?: SymbolIdOptions
  ): Promise<string> {
    const name = symbol ? moduleName(this.repoPath, symbol.getName()) : fallbackName;
    if (!symbol || name === "__function" || name === "__object") {
      return this.localSymbolKey(sourceFile, node, name);
    }
    const declaration = selectDeclaration(symbol, node, options);
    const identityDeclaration = selectIdentityDeclaration(symbol, declaration, this.repoPath);
    const declarationSourceFile = identityDeclaration.getSourceFile();
    const identitySourceFile = isInsidePath(this.repoPath, declarationSourceFile.fileName) ? declarationSourceFile : sourceFile;
    const identity = await this.packageFor(identitySourceFile.fileName);
    const modulePath = normalizePath(path.relative(identity.rootPath, identitySourceFile.fileName).replace(/\.(tsx?|d\.ts)$/, ""));
    const descriptor = compilerText(this.repoPath, descriptorFor(symbol, checker, declaration, name, options?.resolvedSignature));
    return `typescript package ${identity.name} ${identity.version} ${modulePath} ${descriptor}`;
  }

  async declarationFamilySymbolId(
    symbol: ts.Symbol,
    sourceFile: ts.SourceFile,
    node: ts.Node,
    fallbackName: string
  ): Promise<string> {
    const name = moduleName(this.repoPath, symbol.getName()) || fallbackName;
    const declaration = symbol.valueDeclaration ?? symbol.declarations?.[0] ?? node;
    const identityDeclaration = selectIdentityDeclaration(symbol, declaration, this.repoPath);
    const declarationSourceFile = identityDeclaration.getSourceFile();
    const identitySourceFile = isInsidePath(this.repoPath, declarationSourceFile.fileName) ? declarationSourceFile : sourceFile;
    const identity = await this.packageFor(identitySourceFile.fileName);
    const modulePath = normalizePath(path.relative(identity.rootPath, identitySourceFile.fileName).replace(/\.(tsx?|d\.ts)$/, ""));
    const qualified = compilerText(this.repoPath, qualifyName(declaration, name));
    return `typescript package ${identity.name} ${identity.version} ${modulePath} ${qualified}(*).`;
  }

  localSymbolKey(sourceFile: ts.SourceFile, node: ts.Node, name: string): string {
    const position = sourceFile.getLineAndCharacterOfPosition(node.getStart(sourceFile));
    return `typescript local ${repoRelative(this.repoPath, sourceFile.fileName)}:${position.line + 1}:${position.character + 1}:${name}`;
  }
}

export function localSymbolKey(repoPath: string, sourceFile: ts.SourceFile, node: ts.Node, name: string): string {
  const position = sourceFile.getLineAndCharacterOfPosition(node.getStart(sourceFile));
  return `typescript local ${repoRelative(repoPath, sourceFile.fileName)}:${position.line + 1}:${position.character + 1}:${name}`;
}

function selectIdentityDeclaration(symbol: ts.Symbol, selectedDeclaration: ts.Node, repoPath: string): ts.Node {
  const declarations = symbol.declarations ?? [];
  if (declarations.length <= 1) {
    return selectedDeclaration;
  }
  const inRepoDeclarations = declarations.filter((decl) => isInsidePath(repoPath, decl.getSourceFile().fileName));
  if (inRepoDeclarations.length === 0) {
    return selectedDeclaration;
  }
  if (symbol.valueDeclaration && isInsidePath(repoPath, symbol.valueDeclaration.getSourceFile().fileName)) {
    return symbol.valueDeclaration;
  }
  return [...inRepoDeclarations].sort((left, right) => {
    const leftPath = normalizePath(repoRelative(repoPath, left.getSourceFile().fileName));
    const rightPath = normalizePath(repoRelative(repoPath, right.getSourceFile().fileName));
    if (leftPath !== rightPath) {
      return leftPath < rightPath ? -1 : 1;
    }
    return left.pos - right.pos;
  })[0];
}

function selectDeclaration(symbol: ts.Symbol, fallbackNode: ts.Node, options?: SymbolIdOptions): ts.Node {
  if (options?.declarationNode && symbol.declarations?.includes(options.declarationNode as ts.Declaration)) {
    return options.declarationNode;
  }
  if (options?.preferTypeDeclaration && symbol.declarations?.length) {
    const typeDecl = symbol.declarations.find(
      (decl) =>
        ts.isClassDeclaration(decl) ||
        ts.isInterfaceDeclaration(decl) ||
        ts.isTypeAliasDeclaration(decl) ||
        ts.isEnumDeclaration(decl)
    );
    if (typeDecl) {
      return typeDecl;
    }
  }
  const sigDecl = options?.resolvedSignature?.getDeclaration();
  if (
    sigDecl &&
    isCallableDeclaration(sigDecl) &&
    symbol.declarations?.includes(sigDecl as ts.Declaration)
  ) {
    return sigDecl;
  }
  return symbol.valueDeclaration ?? symbol.declarations?.[0] ?? fallbackNode;
}

function isCallableDeclaration(node: ts.Node): node is ts.SignatureDeclaration {
  return (
    ts.isMethodDeclaration(node) ||
    ts.isMethodSignature(node) ||
    ts.isFunctionDeclaration(node) ||
    ts.isConstructorDeclaration(node) ||
    ts.isCallSignatureDeclaration(node)
  );
}

function isStaticMember(declaration: ts.Node): boolean {
  if (!ts.canHaveModifiers(declaration)) {
    return false;
  }
  const modifiers = ts.getModifiers(declaration);
  return Boolean(modifiers?.some((modifier) => modifier.kind === ts.SyntaxKind.StaticKeyword));
}

function enclosingContainerChain(declaration: ts.Node): string[] {
  const chain: string[] = [];
  let current: ts.Node | undefined = declaration.parent;
  while (current) {
    if (ts.isClassDeclaration(current)) {
      if (current.name) {
        chain.push(current.name.text);
      }
    } else if (ts.isClassExpression(current)) {
      if (current.name) {
        chain.push(current.name.text);
      } else if (ts.isVariableDeclaration(current.parent) && ts.isIdentifier(current.parent.name)) {
        chain.push(current.parent.name.text);
      }
    } else if (ts.isInterfaceDeclaration(current) || ts.isEnumDeclaration(current)) {
      chain.push(current.name.text);
    } else if (ts.isModuleDeclaration(current) && ts.isIdentifier(current.name) && !(current.flags & ts.NodeFlags.GlobalAugmentation)) {
      chain.push(current.name.text);
    }
    current = current.parent;
  }
  chain.reverse();
  return chain;
}

function qualifyName(declaration: ts.Node, name: string): string {
  const containers = enclosingContainerChain(declaration);
  if (containers.length > 0 && isStaticMember(declaration)) {
    containers[containers.length - 1] = `${containers[containers.length - 1]}[static]`;
  }
  return containers.length > 0 ? `${containers.join(".")}.${name}` : name;
}

function descriptorFor(
  symbol: ts.Symbol,
  checker: ts.TypeChecker,
  declaration: ts.Node,
  name: string,
  resolvedSignature?: ts.Signature
): string {
  if (ts.isParameter(declaration)) {
    return parameterDescriptor(declaration);
  }
  const qualifiedName = qualifyName(declaration, name);
  if (ts.isClassDeclaration(declaration) || ts.isInterfaceDeclaration(declaration) || ts.isTypeAliasDeclaration(declaration) || ts.isEnumDeclaration(declaration)) {
    return `${qualifiedName}#`;
  }
  if (isCallableDeclaration(declaration)) {
    const signature =
      checker.getSignatureFromDeclaration(declaration) ??
      resolvedSignature ??
      checker.getSignaturesOfType(checker.getTypeOfSymbolAtLocation(symbol, declaration), ts.SignatureKind.Call)[0];
    const sigLocation = signature?.getDeclaration() ?? declaration;
    const params = signature
      ? signature.parameters.map((param) => checker.typeToString(checker.getTypeOfSymbolAtLocation(param, sigLocation))).join(",")
      : "";
    return `${qualifiedName}(${params}).`;
  }
  return `${qualifiedName}.`;
}

function parameterDescriptor(declaration: ts.ParameterDeclaration): string {
  const owner = declaration.parent;
  const ownerName = callableOwnerName(owner);
  const ordinal = "parameters" in owner ? owner.parameters.findIndex((parameter) => parameter === declaration) : -1;
  const parameterName = ts.isIdentifier(declaration.name) ? declaration.name.text : `binding-${ordinal}`;
  return `${ownerName} parameter ${ordinal}:${parameterName}`;
}

function callableOwnerName(node: ts.Node): string {
  if (ts.isConstructorDeclaration(node)) {
    const containers = enclosingContainerChain(node);
    const prefix = containers.length > 0 ? containers.join(".") : "anonymous-class";
    return `${prefix}.constructor`;
  }

  const named = node as { name?: ts.Node };
  const localName = named.name && ts.isIdentifier(named.name) ? named.name.text : ts.SyntaxKind[node.kind];
  return qualifyName(node, localName);
}

function isInsidePath(rootPath: string, filePath: string): boolean {
  const root = path.resolve(rootPath);
  const candidate = path.resolve(filePath);
  return candidate === root || candidate.startsWith(root + path.sep);
}
