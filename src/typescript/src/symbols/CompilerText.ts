import path from "node:path";
import { isUnderPath, repoRelative } from "../util/Paths";

// Compiler display names include quoted absolute modules, also nested in
// import types and sometimes truncated by the checker. Project before hashing.
export function compilerText(root: string, text: string): string {
  return text.replace(/"((?:[A-Za-z]:[\\/]|[\\/])[^"\r\n]*)/g, (_, raw: string) => {
    const module = raw.replaceAll("\\", "/");
    if (module.startsWith("//") || !path.isAbsolute(module) || !isUnderPath(module, root)) {
      return '"<external-module>';
    }
    return '"./' + repoRelative(root, module);
  });
}
