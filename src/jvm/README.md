# TraceMap JVM Scanner

`tracemap-jvm` scans Java/Kotlin repositories into TraceMap-compatible artifacts:

```text
scan-manifest.json
facts.ndjson
index.sqlite
report.md
logs/analyzer.log
```

The scanner is deterministic and evidence-backed. It does not run Maven, Gradle, annotation processors, target application code, LLMs, embeddings, or network restore commands during scan.

## Build

```bash
JAVA_HOME=/opt/homebrew/opt/openjdk@21/libexec/openjdk.jdk/Contents/Home gradle -p src/jvm test
JAVA_HOME=/opt/homebrew/opt/openjdk@21/libexec/openjdk.jdk/Contents/Home gradle -p src/jvm installDist
```

## Scan

```bash
src/jvm/build/install/tracemap-jvm/bin/tracemap-jvm scan \
  --repo samples/jvm-modern-sample \
  --out .tracemap-jvm
```

Then reduce with the existing .NET reducer:

```bash
dotnet run --project src/dotnet/TraceMap.Cli -- reduce \
  --index .tracemap-jvm/index.sqlite \
  --contract-delta samples/contract-deltas/jvm-modern.order-status.json \
  --out .tracemap-jvm/impact-report.md
```

Minimum useful input is a Git checkout with a concrete commit SHA and at least one supported source/config/build file. Java semantic analysis uses JDK compiler APIs where possible; Kotlin MVP support is syntax fallback only.

## Validation

Run JVM unit/integration tests:

```bash
JAVA_HOME=/opt/homebrew/opt/openjdk@21/libexec/openjdk.jdk/Contents/Home gradle -p src/jvm test
```

Run the local JVM sample smoke:

```bash
JAVA_HOME=/opt/homebrew/opt/openjdk@21/libexec/openjdk.jdk/Contents/Home gradle -p src/jvm installDist
src/jvm/build/install/tracemap-jvm/bin/tracemap-jvm scan --repo samples/jvm-modern-sample --out /tmp/tracemap-jvm-modern
dotnet run --project src/dotnet/TraceMap.Cli -- reduce \
  --index /tmp/tracemap-jvm-modern/index.sqlite \
  --contract-delta samples/contract-deltas/jvm-modern.order-status.json \
  --out /tmp/tracemap-jvm-modern-impact.md
```

Expected high-signal sample checks:

- `Level1SemanticAnalysis` and `buildStatus = "Succeeded"`.
- one `HttpRouteBinding`: `GET /api/orders/{id}` to `com.example.orders.OrderController.getOrder`.
- populated `call_edges`, `object_creations`, and `argument_flows` tables.
- SQL/config/Jackson/JPA integration facts.
- reducer finding `DefiniteImpact` for `OrderResponse.status`.

Pinned public JVM smoke repos are documented in [Validation guide](../../docs/VALIDATION.md):

- `sourcegraph/scip-java` at `825463cb15d540d45c680593aad1f634330435cf`
- `spring-projects/spring-petclinic` at `a2c2ef994340d3970eb6db51247456a51bb161f8`
- `square/okio` at `cad7ff1057307142149b1a28dfcb49117e89b0d3`

Run all pinned public smoke fixtures:

```bash
scripts/smoke-open-source-repos.sh /tmp/tracemap-oss-cache /tmp/tracemap-oss-smoke
```

### Invocation witnesses

For complete calls the closing parenthesis distinguishes nested, chained and
repeated sites. Within a scan, correlate by occurrenceId (java1- or kt1- and
the first 32 hex digits of SHA-256 over UTF-8 `relativePath|exclusiveEndUtf16`).
Start and length are zero-based UTF-16 code units in decoded source. End is
start plus length. CRLF and supplementary characters each occupy two units.
A lexical name can begin later than the javac receiver on a chain. Keep the
separate ranges, fact IDs and tiers. Ignore absent IDs for site counting,
including synthetic javac calls with unavailable positions and old indexes.
Regenerate older indexes for comparisons. Recovery positions can be incomplete.

The lexical pass balances parentheses and skips comments and quoted text
except Kotlin template expressions. Invocation argument counts ignore commas
inside nested parentheses, braces, brackets, comments and quoted text.
Generic type argument commas can still inflate lexical counts. Counts can change where old regexes
matched strings, comments, qualified constructors or function type syntax.
It is still a candidate detector. Declarations and annotations may match.
Bare trailing lambdas, escaped identifiers, generics, Unicode escapes, trivia
between name and parentheses, and malformed code can limit discovery. Kotlin
has no compiler binding here. Argument-flow extraction retains its own rules.

## JVM compilation coverage

The denominator is every Java, Kotlin and Kotlin script file in the selected
inventory after scan filters, including size skips. Each contributes one
`CompilationMembership` row under `jvm.project.membership.v1`. The report
groups these rows by kind, build membership, analysis and reason.

- Java membership is `unknown` with or without build metadata. TraceMap asks
  javac to analyze eligible inventory files together. A `javac-visited` unit
  can have compiler diagnostics. This establishes neither a successful build
  nor inclusion in a Maven or Gradle compile set.
- Kotlin and Kotlin scripts (including inventoried Gradle Kotlin scripts)
  have `outside-scope` semantic membership. They receive syntax analysis only.
- Oversized files are `omitted`. Disabled or unverified Java semantic analysis
  leaves eligible files with syntax analysis only.

With semantic facts the scan reports reduced coverage and `FailedOrPartial`.
Without semantic facts it reports syntax coverage and `NotRun`. Check the
membership rows for actual visits, including empty compilation units.

## Secret-safe declarative database settings (`FX-13`)

`tracemap-jvm/0.2.0` (`jvm-declarative-db-settings/0.1.0`) extracts bounded,
secret-safe declarative database settings (`DatabaseSettingDeclared`,
`jvm.database.declarative-settings.v1`), neutral standalone SQL resource
attribution (`SqlResourceDeclared`, `jvm.database.sql-resource.v1`), and
fail-closed gaps (`AnalysisGap`, `jvm.database.declarative-settings.gap.v1`).

### Bounded config files & secret-safety boundaries

- Inspected module-local production resources: `application.properties`,
  `application.yml`, `application.yaml`, `META-INF/persistence.xml`, and
  `hibernate.cfg.xml` (plus profile-specific `application-*.{properties,yml,yaml}`
  solely to fail closed when profile-scoped DB settings are declared).
- Test resource directories (`src/test/`, `src/integrationTest/`,
  `src/functionalTest/`, `src/testFixtures/`, `src/it/`, `src/androidTest/`,
  `src/testResources/`) are excluded from production config attribution while
  remaining protected against secret hashing and leakage.
- JDBC URLs (`spring.datasource.url`, `jdbc:*`, `jakarta.persistence.jdbc.url`,
  `hibernate.connection.url`, `quarkus.datasource.jdbc.url`), usernames,
  passwords, connection properties, environment variable values, rejected
  tokens, parser error snippets, and raw config `sizeBytes` are NEVER inspected,
  stored, logged, or hashed. `sourceSnapshotDigest` hashes only a secret-safe
  canonical projection of declarative DB config files so secret rotation never
  perturbs `sourceSnapshotDigest`, `scanId`, or emitted facts.
- Every emitted setting and SQL resource fact carries `runtimeUseProven="false"`,
  `useProven="false"`, and `parserSwitchAllowed="false"`.

### Closed allowlists

- **JDBC driver class keys** (`spring.datasource.driver-class-name`,
  `spring.datasource.driverClassName`, `spring.datasource.hikari.driver-class-name`,
  `spring.datasource.hikari.driverClassName`, `jakarta.persistence.jdbc.driver`,
  `javax.persistence.jdbc.driver`, `hibernate.connection.driver_class`,
  `spring.jpa.properties.hibernate.connection.driver_class`,
  `spring.jpa.properties.jakarta.persistence.jdbc.driver`,
  `spring.jpa.properties.javax.persistence.jdbc.driver`, and Hibernate
  `connection.driver_class`):
  - `org.postgresql.Driver` -> `postgresql`
  - `com.mysql.cj.jdbc.Driver`, `com.mysql.jdbc.Driver`, `org.mariadb.jdbc.Driver` -> `mysql`
  - `com.microsoft.sqlserver.jdbc.SQLServerDriver` -> `sqlserver`
  - `org.sqlite.JDBC` -> `sqlite`
  - `oracle.jdbc.OracleDriver`, `oracle.jdbc.driver.OracleDriver` -> `oracle`
- **Quarkus `db-kind` keys** (`quarkus.datasource.db-kind`, `quarkus.datasource.<name>.db-kind`):
  - `postgresql`, `pgsql` -> `postgresql`
  - `mysql`, `mariadb` -> `mysql`
  - `mssql` -> `sqlserver`
  - `sqlite` -> `sqlite`
  - `oracle` -> `oracle`
- **Spring JPA database enum key** (`spring.jpa.database`):
  - `POSTGRESQL`/`postgresql` -> `postgresql`, `MYSQL`/`mysql` -> `mysql`,
    `SQL_SERVER`/`sql_server` -> `sqlserver`, `ORACLE`/`oracle` -> `oracle`
- **Hibernate / JPA ORM dialect keys** (`spring.jpa.database-platform`,
  `spring.jpa.databasePlatform`, `spring.jpa.properties.hibernate.dialect`,
  `hibernate.dialect`, and Hibernate `dialect`):
  - PostgreSQL: `org.hibernate.dialect.PostgreSQLDialect`, `PostgreSQL10Dialect`,
    `PostgreSQL95Dialect`, `PostgreSQL94Dialect`, `PostgreSQL92Dialect`,
    `PostgreSQL9Dialect`, `PostgresPlusDialect`
  - MySQL / MariaDB: `org.hibernate.dialect.MySQLDialect`, `MySQL8Dialect`,
    `MySQL57Dialect`, `MySQL55Dialect`, `MySQL5InnoDBDialect`, `MySQL5Dialect`,
    `MariaDBDialect`, `MariaDB106Dialect`, `MariaDB103Dialect`,
    `MariaDB102Dialect`, `MariaDB10Dialect`
  - SQL Server: `org.hibernate.dialect.SQLServerDialect`, `SQLServer2016Dialect`,
    `SQLServer2012Dialect`, `SQLServer2008Dialect`
  - Oracle: `org.hibernate.dialect.OracleDialect`, `Oracle12cDialect`,
    `Oracle10gDialect`
  - SQLite: `org.hibernate.community.dialect.SQLiteDialect`,
    `org.hibernate.dialect.SQLiteDialect`
- **Module-local direct compile/runtime JDBC driver coordinates** (Maven
  `declarationRole="direct-dependency"`, `directness="direct"`,
  `dependencyScope="runtime"`, non-optional, literal coordinates; Gradle
  `dependencyScope="runtime"` from build files only):
  - PostgreSQL: `org.postgresql:postgresql`, `com.impossibl.pgjdbc-ng:pgjdbc-ng`,
    `io.quarkus:quarkus-jdbc-postgresql`
  - MySQL / MariaDB: `com.mysql:mysql-connector-j`, `mysql:mysql-connector-java`,
    `org.mariadb.jdbc:mariadb-java-client`, `io.quarkus:quarkus-jdbc-mysql`,
    `io.quarkus:quarkus-jdbc-mariadb`
  - SQL Server: `com.microsoft.sqlserver:mssql-jdbc`, `io.quarkus:quarkus-jdbc-mssql`
  - SQLite: `org.xerial:sqlite-jdbc`
  - Oracle: `com.oracle.database.jdbc:ojdbc11`, `com.oracle.database.jdbc:ojdbc10`,
    `com.oracle.database.jdbc:ojdbc8`, `com.oracle.ojdbc:ojdbc8`,
    `io.quarkus:quarkus-jdbc-oracle`

### Explicit `sql-ownership/v1` linkage & fail-closed rules

- Standalone `.sql` files stay `ownershipStatus="unowned"` and
  `resolvedProviderFamily="unknown"` at `Tier4Unknown` unless linked by an
  explicit `tracemap-sql-ownership.json` manifest or
  `<script>.sql.tracemap-sql-ownership.json` sidecar targeting an inventoried
  JVM module manifest (`pom.xml`, `build.gradle`, `build.gradle.kts`).
- Dynamic placeholders (`${...}`, `#{...}`, `$(...)`, `@...@`), profile-specific
  config files or keys, multi-document YAML conflicts, duplicate keys,
  unsupported tokens, multiple persistence units/datasources, driver-vs-dialect
  conflicts, config-vs-dependency conflicts, invalid explicit intent, and
  parse/XXE/size failures all fail closed to `Tier4Unknown` with explicit gaps.
