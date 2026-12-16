import type ts from "typescript";
import { hash } from "../util/Hash";

// Both the syntax tree and checker use offsets into the parser's UTF-16 text.
export function invocationOccurrence(filePath: string, source: ts.SourceFile, call: ts.CallExpression) {
  const start = call.getStart(source);
  const length = call.getEnd() - start;
  return {
    startUtf16: start,
    lengthUtf16: length,
    occurrenceId: "ts1-" + hash(`${filePath}|${start}|${length}`, 32)
  };
}
