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
