# TraceMap Python Adapter

`tracemap-py` scans Python repositories into TraceMap-compatible artifacts:

```text
scan-manifest.json
facts.ndjson
index.sqlite
report.md
logs/analyzer.log
```

Install locally from source:

```bash
cd src/python
python -m pip install -e '.[dev]'
tracemap-py scan --repo ../../samples/python-fastapi-sample --out ../../.tracemap-python
```

Use the existing .NET CLI for reducer/export/combine/endpoint workflows:

```bash
dotnet run --project ../dotnet/TraceMap.Cli -- reduce \
  --index ../../.tracemap-python/index.sqlite \
  --contract-delta ../../samples/contract-deltas/python-fastapi.order-status.json \
  --out ../../.tracemap-python/impact-report.md
```

The MVP uses AST/package/config evidence only. It does not import target modules, run framework startup, execute decorators, install dependencies, or claim full semantic coverage.

### Invocation witnesses

For named AST calls, correlate InvocationName and CallEdge by occurrenceId
within one scan. The py1- suffix is the first 32 hex digits of SHA-256 over
UTF-8 `relativePath|startLine|startByteColumn|endLine|endByteColumn`.
Evidence lines are one-based. AST columns are zero-based UTF-8 bytes per
line, with exclusive end, even when the input is read as Unicode. A tab is one
byte and a supplementary code point takes four. LF and CRLF delimit lines.
Missing positions or historical IDs are unknown. Re-scan for site comparisons.
This is syntax evidence only. Unresolved imports do not bind calls. Invalid
files can produce gaps without recovered calls, while valid siblings remain.

### Python coverage

The source denominator counts inventoried `.py` files after include and exclude
filters. Oversized files and read or parse failures stay in the denominator.
Stubs are outside it. A valid sibling still contributes AST facts when a file
fails. A project file or lockfile does not establish compile-set membership.

Each parsed `import` or `from ... import` statement produces one Tier4Unknown
`AnalysisGap` under `python.ast.import-resolution.v1`. The statement count
includes relative, conditional and nested imports. An alias list counts once.
Dynamic calls are outside this count. Evidence lines and UTF-8 byte columns
locate the statement even when two share a line. The manifest summarizes
`PythonImportResolutionNotAttempted` once when any statements are present.
The reason is `static-syntax-only`. Neither package declarations nor the
absence of a local module proves whether an import will succeed.

The standalone and project regression fixtures on `5cb64f165` retained a
valid sibling call with zero import-resolution gaps. Both now report four
unassessed import statements and one parsed source out of three. Both retain
`FailedOrPartial` coverage.
