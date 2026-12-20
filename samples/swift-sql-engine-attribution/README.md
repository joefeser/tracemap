# Swift SQL engine attribution fixture

Synthetic, public-safe fixture for the contract that recognizing SQL text does
not prove the database engine (`#1024`). The scanner does not build the package
or resolve its imports.

| Source | `frameworkFamily` | `engineEvidence` | Rule |
| --- | --- | --- | --- |
| `Migrations/001.sql` | `unknown` | `unknown` | `swift.storage.sql.v1` |
| `Resources/sqlite_reminders.sql` | `unknown` | `unknown` | `swift.storage.sql.v1` |
| `Sources/App/Database.swift` `execute(sql:)`, `fetchAll(sql:)`, `executeUpdate` literals | `unknown` | `unknown` | `swift.storage.sql.v1` |
| `Sources/App/Database.swift` `sqlite3_prepare_v2` literal | `sqlite` | `identified-api-site` | `swift.storage.sqlite.sql.v1` |

Both `.sql` files keep their text hash, shape hash, `operationName`, `tableName`,
`sqlSourceKind=sql-file`, span and Tier 2. The `FileInventoried` facts for the
`.sql` files use `swift.storage.sql.v1`. Four `swift-storage-dynamic-sql` gaps
cover `Sources/App/Database.swift`: the two interpolated sites (one
`frameworkFamily=unknown`, one `sqlite` with `engineEvidence=identified-api-site`)
and two hits of the unchanged indirect-argument pass on the `sql: String`
parameter declarations (both `unknown`).
`Resources/empty.sql` produces `swift-storage-sql-resource-empty` and no SQL fact.
An unreadable resource is covered by the self-test, which writes invalid UTF-8.
No fact carries `frameworkFamily=sqlite` without
`engineEvidence=identified-api-site`.

## Smoke

```bash
swift run --package-path src/swift tracemap-swift scan \
  --repo samples/swift-sql-engine-attribution --out /tmp/tracemap-swift-sql-engine-attribution
```

Inspect `facts.ndjson`, `index.sqlite` and `report.md` ("By SQL Engine Evidence").
