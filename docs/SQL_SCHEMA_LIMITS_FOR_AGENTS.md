# When SQL Server schema verification stops

Use this guide for `tracemap sqlserver-definitions verify` with a `sqlserver-local-definitions-input/1` manifest. Check the manifest version first. Explicit selections use a [separate contract](SQL_DEFINITION_SELECTION.md). PostgreSQL schema dumps go through `tracemap scan` and its PostgreSQL extractor.

## What 100,000 tokens means

ScriptDom, the SQL Server parser, breaks SQL text into pieces called *tokens*. In `SELECT id FROM dbo.items;`, the words, the dot, and the semicolon each contribute tokens. ScriptDom also emits tokens for whitespace and comments. TraceMap counts the entries in that token stream for each UTF-8 file. The limit measures parser work. File size measures bytes, and nesting depth measures how many constructs are open at once. An AI tokenizer, a word count, or the number of lines cannot tell you whether the SQL parser will accept a file.

## Read the refusal before changing the input

| Verification result | What to check | Agent action |
| --- | --- | --- |
| `input-size-limit`, `ddl-input-size-limit`, or `sql-local-input-size-limit` | The CLI bounds the manifest read separately. For schema sources the limit is 1 MiB (1,048,576 UTF-8 bytes) per file and across the entire manifest. | Measure the manifest and listed sources separately. Splitting a file within the same manifest keeps the same total. |
| `ddl-token-limit` | One file exceeds 100,000 ScriptDom tokens. A `GO` inside the file does not reset its token count. | If the total byte budget allows it, regenerate the export as complete objects in separate files. Update the manifest paths and SHA-256 values and verify the entire set together. |
| `ddl-syntax-complexity-limit` | The whole-schema route admits up to 128 open parentheses, 128 levels of parsed control nesting, and 1,024 `BEGIN`, `CASE`, `IF`, or `WHILE` openers per batch. Separate sibling statements can share the same depth. | Locate the failing complete batch using local copies. If one definition exceeds a bound on its own, record the refusal and inspect its source. |
| `ddl-comment-depth-limit` | Block comments nest more than 128 levels. | Inspect the comment delimiters in the indicated input file. |

Use the supported CLI to reproduce the result. Record the TraceMap commit, manifest version, byte sizes, exact refusal, and whether the intact export or an isolated batch produced it. Keep diagnostic subset results labeled as partial. If separate collections are necessary, each has its own coverage and references to objects outside that collection may remain unresolved.

A successful local verification reports partial static evidence. For a reproducible control, use the [synthetic SQL Server and PostgreSQL schemas](../samples/schema-export-budgets/README.md). For manifest preparation and collection commands, see the [workspace SQL guide](WORKSPACE_SQL_GETTING_STARTED.md).
