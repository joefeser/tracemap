import fs from "node:fs";
import path from "node:path";
import ts from "typescript";
import { FileInventoryItem, ScanOptions } from "../facts/Models";
import { createCompilerHostWithCache, CompilerHostCache } from "../util/CompilerHost";
import { hash, hashBytes } from "../util/Hash";
import { isUnderPath, repoRelative } from "../util/Paths";
import { isDrizzleConfigPath } from "../scan/FileInventory";

export interface LoadedProject {
  projectPath: string;
  parsed: ts.ParsedCommandLine;
  program: ts.Program;
  checker: ts.TypeChecker;
  sourceFiles: ts.SourceFile[];
  configFailed: boolean;
  diagnostics: ts.Diagnostic[];
  skippedFiles: Set<string>;
}

export interface LoadedProjectSet {
  projects: LoadedProject[];
  compilerInputTokens: string[];
}

export async function loadTypeScriptProjects(
  repoPath: string,
  options: ScanOptions,
  inventory: readonly FileInventoryItem[],
  capturedFileContents: ReadonlyMap<string, string> = new Map()
): Promise<LoadedProjectSet> {
  const projectPaths = discoverProjectPaths(repoPath, options, inventory);
  const visited = new Set<string>();
  const loaded: LoadedProject[] = [];
  const cache: CompilerHostCache = { parsedCommandLines: new Map(), sourceFiles: new Map(), configFiles: new Map() };
  const selectedPaths = new Set(inventory.filter((item) => !item.skipped).map((item) => path.resolve(item.absolutePath)));
  for (const projectPath of projectPaths) {
    loadProjectRecursive(repoPath, projectPath, options, selectedPaths, capturedFileContents, cache, visited, loaded);
  }
  return {
    projects: loaded,
    compilerInputTokens: [
      ...[...cache.sourceFiles.entries()]
        .filter(([fileName]) => !selectedPaths.has(path.resolve(fileName)) && !isDrizzleConfigPath(fileName))
        .map(([fileName, [sourceFile]]) => {
          const analyzedText = Buffer.from(sourceFile.text, "utf8");
          return `source\0${compilerInputPath(repoPath, fileName)}\0${analyzedText.byteLength}\0${hashBytes(analyzedText)}\0`;
        }),
      ...[...cache.configFiles.entries()]
        .filter(([fileName]) => !selectedPaths.has(path.resolve(fileName)))
        .map(([fileName, configText]) => {
          const analyzedText = Buffer.from(configText, "utf8");
          return `config\0${compilerInputPath(repoPath, fileName)}\0${analyzedText.byteLength}\0${hashBytes(analyzedText)}\0`;
        })
    ].sort()
  };
}

function compilerInputPath(repoPath: string, fileName: string): string {
  const absolutePath = path.resolve(fileName);
  if (isUnderPath(absolutePath, repoPath)) {
    return repoRelative(repoPath, absolutePath);
  }

  // External inputs live outside the checkout. Hash the complete normalized
  // path to keep colliding path tails distinct without publishing the path.
  const normalizedExternalPath = absolutePath.replaceAll("\\", "/");
  return `external/${hash(normalizedExternalPath, 32)}/${path.basename(absolutePath)}`;
}

export { compilerInputPath };

export function discoverProjectPaths(repoPath: string, options: ScanOptions, inventory: readonly FileInventoryItem[]): string[] {
  if (options.projectPaths.length > 0) {
    const selectedPaths = new Set(inventory.filter((item) => !item.skipped).map((item) => path.resolve(item.absolutePath)));
    return options.projectPaths
      .map((projectPath) => {
        const absolute = path.resolve(repoPath, projectPath);
        return fs.existsSync(absolute) && fs.statSync(absolute).isDirectory() ? path.join(absolute, "tsconfig.json") : absolute;
      })
      .filter((projectPath) => selectedPaths.has(path.resolve(projectPath)));
  }
  return inventory
    .filter((item) => path.basename(item.relativePath) === "tsconfig.json")
    .map((item) => item.absolutePath)
    .sort();
}

function loadProjectRecursive(
  repoPath: string,
  projectPath: string,
  options: ScanOptions,
  selectedPaths: ReadonlySet<string>,
  capturedFileContents: ReadonlyMap<string, string>,
  cache: CompilerHostCache,
  visited: Set<string>,
  loaded: LoadedProject[]
): void {
  const normalizedProjectPath = path.resolve(projectPath);
  if (visited.has(normalizedProjectPath) || !fs.existsSync(normalizedProjectPath)) {
    return;
  }
  visited.add(normalizedProjectPath);
  const config = ts.readConfigFile(normalizedProjectPath, (fileName) => readCapturedFile(fileName, capturedFileContents));
  if (config.error) {
    const parsed = emptyParsed(normalizedProjectPath);
    const program = ts.createProgram([], parsed.options);
    loaded.push({
      projectPath: repoRelative(repoPath, normalizedProjectPath),
      parsed,
      program,
      checker: program.getTypeChecker(),
      sourceFiles: [],
      configFailed: true,
      diagnostics: [config.error],
      skippedFiles: new Set()
    });
    return;
  }
  const parseConfigHost: ts.ParseConfigHost = {
    useCaseSensitiveFileNames: ts.sys.useCaseSensitiveFileNames,
    readDirectory: ts.sys.readDirectory,
    fileExists: ts.sys.fileExists,
    readFile: (fileName) => {
      const text = readCapturedFile(fileName, capturedFileContents);
      if (text !== undefined) {
        cache.configFiles.set(path.resolve(fileName), text);
      }
      return text;
    }
  };
  const parsed = ts.parseJsonConfigFileContent(config.config, parseConfigHost, path.dirname(normalizedProjectPath), undefined, normalizedProjectPath);
  cache.parsedCommandLines.set(normalizedProjectPath, parsed);
  for (const reference of parsed.projectReferences ?? []) {
    const referencePath = path.resolve(path.dirname(normalizedProjectPath), reference.path);
    const configPath = fs.existsSync(referencePath) && fs.statSync(referencePath).isDirectory() ? path.join(referencePath, "tsconfig.json") : referencePath;
    if (selectedPaths.has(path.resolve(configPath))) {
      loadProjectRecursive(repoPath, configPath, options, selectedPaths, capturedFileContents, cache, visited, loaded);
    }
  }
  parsed.fileNames = parsed.fileNames.filter((fileName) => selectedPaths.has(path.resolve(fileName)));
  const skippedFiles = new Set<string>();
  const host = createCompilerHostWithCache(
    parsed.options,
    cache,
    options.maxFileByteSize,
    skippedFiles,
    (fileName) => {
      const absoluteFileName = path.resolve(fileName);
      return !isUnderPath(absoluteFileName, repoPath)
        || selectedPaths.has(absoluteFileName)
        || isCompilerDependencyInput(repoPath, absoluteFileName);
    },
    capturedFileContents);
  const program = ts.createProgram(parsed.fileNames, parsed.options, host);
  const configDiagnostics = [
    ...parsed.errors,
    ...program.getConfigFileParsingDiagnostics(),
    ...program.getOptionsDiagnostics()
  ];
  const diagnostics = [
    ...configDiagnostics,
    ...program.getSyntacticDiagnostics(),
    ...program.getSemanticDiagnostics()
  ];
  // tsconfig excludes apply to root discovery. Imports can still bring a
  // source into the program, but scanner-level exclusions always win.
  const roots = new Set(parsed.fileNames.map(file => path.resolve(file)));
  const sourceFiles = program.getSourceFiles().filter(source => {
    const file = path.resolve(source.fileName);
    return selectedPaths.has(file) && (roots.has(file) || /\.[tj]sx?$/.test(file));
  });
  loaded.push({
    projectPath: repoRelative(repoPath, normalizedProjectPath),
    parsed,
    program,
    checker: program.getTypeChecker(),
    sourceFiles,
    configFailed: configDiagnostics.some(d => d.category === ts.DiagnosticCategory.Error),
    diagnostics,
    skippedFiles
  });
}

function readCapturedFile(fileName: string, capturedFileContents: ReadonlyMap<string, string>): string | undefined {
  const normalizedFileName = path.resolve(fileName);
  return capturedFileContents.has(normalizedFileName)
    ? capturedFileContents.get(normalizedFileName)
    : ts.sys.readFile(fileName);
}

function isCompilerDependencyInput(repoPath: string, fileName: string): boolean {
  const relative = path.relative(repoPath, fileName);
  return relative.split(path.sep).some((segment) => segment === "node_modules" || segment === ".pnpm-store");
}

function emptyParsed(configPath: string): ts.ParsedCommandLine {
  return {
    options: {},
    fileNames: [],
    errors: [],
    projectReferences: undefined,
    typeAcquisition: { enable: false },
    raw: {},
    wildcardDirectories: {},
    compileOnSave: false
  } satisfies ts.ParsedCommandLine;
}
