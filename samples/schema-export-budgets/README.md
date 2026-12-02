# Synthetic inventory schemas

Generate either dialect into a fresh directory. The SQL Server file contains 434 tables followed by a procedure with 192 sibling `IF` statements and a reference to the last table. The PostgreSQL file creates the same 434 tables and a view referencing the last table. Each table has 19 columns.

```sh
out=$(mktemp -d)
mkdir "$out/sqlserver" "$out/postgresql"
python3 samples/schema-export-budgets/generate.py sqlserver > "$out/sqlserver/schema.sql"
python3 samples/schema-export-budgets/generate.py postgresql > "$out/postgresql/schema.sql"
```

For SQL Server, list the generated file and its exact SHA-256 in a local definitions input manifest as described in the [workspace SQL guide](../../docs/WORKSPACE_SQL_GETTING_STARTED.md). Run `tracemap sqlserver-definitions verify` or `collect` with that manifest and the generated directory as the source root. Expect 435 definitions and one resolved relation reference from `dbo.final_inspection` to `dbo.inspection_433`.

For a database round trip, load the appropriate script into an empty disposable database with `sqlcmd -b -i` or `psql -v ON_ERROR_STOP=1 -f`. For PostgreSQL, export with `pg_dump --schema-only --no-owner --no-privileges`, save the dump as a `.sql` file in a fresh Git repository, commit it, then run `tracemap scan --repo <dump-repo> --out <new-output>`. Expect 434 distinct `PostgresSchemaTableDeclared` facts and 8,246 `PostgresSchemaColumnDeclared` facts for the generated tables.
