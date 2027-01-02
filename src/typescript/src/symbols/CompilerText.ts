import path from "node:path";
import ts from "typescript";

// TypeScript prints forward slashes even for Windows module identities.
function projectModule(root: string, raw: string): string {
  const windows = /^(?:[a-z]:[\\/]|[\\/]{2})/i;
  const paths = windows.test(raw) ? path.win32 : path.posix;
  if (!paths.isAbsolute(raw)) return raw;
  if (windows.test(root) !== windows.test(raw)) return "<external-module>";
  const relative = paths.relative(root, raw);
  if (paths.isAbsolute(relative) || relative === ".." || relative.startsWith(".." + paths.sep)) {
    return "<external-module>";
  }
  return "./" + relative.split(paths.sep).join("/");
}

// Only compiler symbol names can start with a bare quoted module path.
// A type string in the same shape can instead be a route literal.
export function moduleName(root: string, name: string): string {
  return name.replace(/^"([^"\r\n]*)/, (_, raw: string) => '"' + projectModule(root, raw));
}

// Scan type text for import specifiers. A quoted string containing the
// word import is a single token. Preserve all other text verbatim.
export function compilerText(root: string, text: string): string {
  if (!text.includes("import(")) return text;
  const scanner = ts.createScanner(ts.ScriptTarget.Latest, true, ts.LanguageVariant.Standard, text);
  let result = "";
  let offset = 0;
  // The scanner needs parser context at the end of each template
  // substitution. Object types and nested templates can introduce braces.
  const substitutions: number[] = [];
  let braces = 0;
  let previous = ts.SyntaxKind.Unknown;
  let beforePrevious = ts.SyntaxKind.Unknown;
  for (;;) {
    let token = scanner.scan();
    if (token === ts.SyntaxKind.EndOfFileToken) break;
    if (token === ts.SyntaxKind.TemplateHead) {
      substitutions.push(braces);
    } else if (token === ts.SyntaxKind.OpenBraceToken) {
      braces++;
    } else if (token === ts.SyntaxKind.CloseBraceToken) {
      if (substitutions.at(-1) === braces) {
        token = scanner.reScanTemplateToken(false);
        if (token === ts.SyntaxKind.TemplateTail) substitutions.pop();
      } else {
        braces--;
      }
    }
    const specifier = beforePrevious === ts.SyntaxKind.ImportKeyword &&
      previous === ts.SyntaxKind.OpenParenToken && token === ts.SyntaxKind.StringLiteral;
    beforePrevious = previous;
    previous = token;
    if (!specifier) continue;
    const start = scanner.getTokenPos() + 1;
    const end = scanner.getTextPos() - (scanner.isUnterminated() ? 0 : 1);
    result += text.slice(offset, start) + projectModule(root, text.slice(start, end));
    offset = end;
  }
  return result + text.slice(offset);
}
