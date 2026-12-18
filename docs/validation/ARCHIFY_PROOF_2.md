# TraceMap → Archify Data Flow v1 Proof #2 Readout (`#998`)

Bounded follow-up experiment to [ARCHIFY_PROOF_1.md](ARCHIFY_PROOF_1.md) (`#996`, merged in `#997`), coordinated alongside `#908` ([DNN_SQL_VALIDATION.md](DNN_SQL_VALIDATION.md)), `#710` (LikeC4), and `#960` (GitHub Next Projections).

**Authority boundary:** TraceMap canonical facts (`scan-manifest.json`, `facts.ndjson`) and bounded local SQL reports (`binding.local.json`) remain the sole evidence authority. Archify is an optional, replaceable visualization consumer. Rendering establishes neither static correctness, runtime dispatch, SQL execution, nor schema compatibility.

## Pinned Replay Environment

- **TraceMap base:** `58721896b11ab0aa4b17d5b8effbcaa3963ffae1` (`origin/dev`, zero edits to `src/dotnet/` or `contracts/`)
- **Node runtime:** `24.22.1` (zero npm dependencies)
- **Archify renderer:** `v3.3.5` (offline: `ARCHIFY_UPDATE_CHECK_DISABLED=1`, `ARCHIFY_UPDATE_NOTICE_DISABLED=1`, `finalize --quality showcase`, `visual-check --require-provenance`)
- **DNN SQL public slice:** `dnnsoftware/Dnn.Platform` `v9.13.8` (`33b8fbe440ab665b8423599789db1f34d2a500fc`), fetched via `scripts/dnn-sql-validation/public_slice.py --fetch` (9 C# files, 1 consolidated `.SqlDataProvider` install script, `LICENSE`, `NOTICE.md`, plus generated `public-slice.json`; zero build, restore, or execution)
- **Synthetic compiled SQL control:** `samples/dnn-sql-validation/csharp/Contracts.csproj` (independently authored static fixture; never executed)

## Three Replayed Artifacts

### 1. DNN `GetRoleGroups` Native Static Scan (`--mode native-scan`) — Absence Stays Absent

- **Native scan facts (`58721896b`):** `6,077` facts (historical `b4494b01` baseline in `DNN_SQL_VALIDATION.md` was `6,031`; drift reflects newer extractor facts while preserving the exact `validate_slice.py` baseline: `Level3SyntaxAnalysis`, `BuildStatus: NotRun`, `RepoScanned` inventory = `10`).
- **Independent baseline check (`validate_slice.py`):** `PASS bounded static DNN expectations: 1 inspected operation; 3 incidental Tier3 candidates; selected reader join UNAVAILABLE; runtime NOT RUN`.
- **Rendered Data Flow v1 (`3 stages`, `5 nodes`, `2 flows`, `visibility: "public-fixture"`):**
  - Stage 1 (`Syntax-Scanned Files`): `PetaPocoHelper.cs` (`L80, L125`), `SqlDatabaseConnectionProvider.cs` (`L28`).
  - Stage 2 (`Incidental Candidates`): `[T3] ExecuteNonQuery` (`execute-candidate · no cmdText · 3 sites`).
  - Stage 3 (`Absent / Unassessed`): `No Admitted SQL Join` (`0 DB targets · reader unavail`) and `Outside Inventory` (`3 unassessed: DotNetNuke.Schema.SqlDataProvider, LICENSE, NOTICE.md`, attributed strictly to comparing independent `public-slice.json` against `FileInventoried`/`RepoScanned` — **zero** fabricated per-file `AnalysisGap` facts and **zero** incoming arrows).
- **Determinism & checks:** Byte-identical `evidence-ledger.json` and `provenance-bundle.json` across fresh directories; Archify `validate` + `finalize --quality showcase` = `pass` (`inputIrUnmodified: true`); `visual-check --require-provenance` = `pass`; zero `"async batch"` strings in IR or HTML.

### 2. DNN `GetRoleGroups` Separately Admitted Local-Only Binding (`--mode source-binding`)

- **Input:** Real `binding.local.json` generated offline by `tracemap sqlserver-source-binding compare` (`version: "sqlserver-source-binding/1"`, `visibility: "local-only"`, `profile: "dnn-reader-wrapper/1"`, `template: dbo / DnnTrial_`, `valuesOrigin: "review-scenario"`).
- **Rendered Data Flow v1 (`5 stages`, `7 nodes`, `6 flows`, `visibility: "local-only"`):**
  - Five bounded `Tier3SyntaxOrTextual` AST observations (`DataProvider.GetRoleGroups` → `SqlDataProvider.ExecuteReader` → `SqlDatabaseConnectionProvider.ExecuteReader` → `PetaPocoHelper.ExecuteReader` → `DataUtil.GenerateExecuteStoredProcedureSql`), rendered with `dashed` arrows (`Tier3 conditional AST candidate`).
  - Conditional positional mapping `[T3] conditional · E5` (`portalId[0] -> @PortalID`) to `[T2] DnnTrial_GetRoleGroups` (`resultShape: unknown`).
  - Declared SQL reference `[T2] declared ref · E6` (`default` solid arrow: `Tier2 declared SQL ref`) to `[T2] DnnTrial_RoleGroups` (`8 declared cols`, `SELECT *` shape unmodeled).
  - All **13 explicit `Tier4Unknown` gaps** (9 source-binding + 4 SQL selection) and `visibility: "local-only"` surfaced in bottom cards and preserved verbatim in `evidence-ledger.json`.
- **Determinism & checks:** Byte-identical repeat outputs; `finalize --quality showcase` = `pass` (`inputIrUnmodified: true`); `visual-check --require-provenance` = `pass`; zero `"async batch"` strings in IR or HTML.

### 3. Synthetic Compiled SQL Control (`--mode native-scan` on `Contracts.csproj`)

- **Native scan facts:** `527` facts, `Level1SemanticAnalysis`, `BuildStatus: Succeeded`, `12` `Tier1Semantic` `DatabaseOperationCandidate` facts (`10` `StoredProcedure` + `hash-only-constant`, `1` `Text` + `hash-only-constant`, `1` `StoredProcedure` + `dynamic`), `16` `AnalysisGap` facts (`12` `DatabaseOperationTargetUnavailable`, `2` `dynamic-sql-boundary`, `1` `repo.manifest.v1`, `1` `vb.semantic.workspace.v1`).
- **Rendered Data Flow v1 (`3 stages`, `10 nodes`, `9 flows`, `visibility: "public-fixture"`):**
  - 4 aligned representative Stage 0 callers (`Contracts.ReadGood`, `Contracts.Channels`, `Contracts.TextControl`, `Contracts.Execute`) connected by 4 straight horizontal `[T1]` solid green arrows (`Tier1 ADO.NET op`) to 4 distinct Stage 1 ADO.NET operation groups (`ExecuteReader StoredProc`, `ExecuteNonQuery StoredProc`, `ExecuteReader Text`, `ExecuteScalar dynamic`).
  - Remaining 8 callers sharing the same operation group are recorded explicitly in `evidence-ledger.json` `omissions` (respecting Archify's 5-row-per-stage ceiling).
  - Stage 2 explicit `[T4]` gaps (`[T4] DB Target Unavail`, `[T4] Dynamic SQL Gap`) connected ONLY via actual TraceMap paired `AnalysisGap` facts (`Tier4 TraceMap gap`); zero invented SQL procedure or table names from `commandTextHash`.
- **Determinism & checks:** Byte-identical repeat outputs; `finalize --quality showcase` = `pass` (`inputIrUnmodified: true`); `visual-check --require-provenance` = `pass`.

## Observed Archify Data Flow v1 Constraints

1. **Legend trap mitigated fail-closed:** Archify's default `dataflow` legend labels `variant: "dashed"` as `"async batch"`. Proof #2 overrides `meta.legend.entries` explicitly for every active variant (`emphasis`, `default`, `dashed`, `security`, `database`), separates meanings strictly so no variant encodes two tiers, and asserts that delivered HTML does not contain `"async batch"`.
2. **Stage row and box-width ceilings:** Archify `dataflow` v1 enforces `row` indices `0..4` (at most 5 nodes per stage) and 168px automatic stage band width. Proof #2 caps stage rows at `<= 5`, aligns Stage 0 callers to Stage 1 operation rows to eliminate crossings, and keeps compact box labels while preserving full untruncated identifiers in node `explanation` (Semantic Passport) and `evidence-ledger.json`.
3. **Desktop vs. mobile viewports:** Chrome screenshots verified clean, collision-free layouts with unobstructed legends at `1440px` across all three diagrams. At `390px` mobile width, Archify's fixed-width `dataflow` SVG overflows horizontally (matching Proof #1's `architecture` behavior), while the four bottom summary cards stack cleanly.
4. **No ERD emitted:** Per the Proof #2 boundary, no Archify `erd` diagram was generated because the bounded SQL selection admits a single table and procedure reference without multi-table schema foreign-key relationships.

## Automated Verification

- Offline tests (`node --test scripts/archify-proof/test/proof1.test.mjs scripts/archify-proof/test/proof2.test.mjs`): **12 pass, 2 skipped (live Archify), 0 fail**.
- Live Archify `v3.3.5` tests (`ARCHIFY_BIN=.../archify/bin/archify.mjs`): **14 pass, 0 fail**.
- Private-path check (`bash scripts/check-private-paths.sh`): **passed**.
- **Scope boundary:** Proof #2 establishes technical and epistemic feasibility for SQL Data Flow v1 views; packaging, standalone repository creation, community registration, and downstream integrations remain **HOLD** pending human-review evaluation (Proof #1 Gate 5 + Proof #2 reviewer sign-off).
