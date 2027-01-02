# SQL Parameter Synthetic Coverage Matrix Fixtures (#865)

Compile- and scan-only public synthetic fixtures backing
[SQL_PARAMETER_COVERAGE_MATRIX.md](../../docs/validation/SQL_PARAMETER_COVERAGE_MATRIX.md)
and `SqlParameterCoverageMatrixTests`.

- **Never execute** any fixture method, SQL statement, or database connection.
- Zero private paths, zero work-machine contributions, and zero live database access.
- Every declared cell (`PM01`–`PM33g`) has an independently named method so missing
  cells cannot silently pass.

## Layout

| Directory | Mode | Purpose |
| --- | --- | --- |
| `projectless-vb/` | Projectless VB `App_Code` | Projectless website (`Web.config` + `App_Code/*.vb`, no `.vbproj`) scanned via syntax fallback and native CLI smoke. |
| `wrapper-library/` | Separate public library (`net472`) | Compiled wrapper library with overloaded parameter forwarding methods (`ParameterWrapperLibrary.dll`). |
| `semantic-vb/` | Semantic VB + Admitted IL (`net472`) | Project-backed VB matrix referencing `ParameterWrapperLibrary` and signed `System.Data` 4.0 + `Microsoft.Data.SqlClient` 6.1.1. |
| `semantic-csharp/` | Semantic C# + Admitted IL (`net472`) | Project-backed C# matrix referencing `ParameterWrapperLibrary` and signed `System.Data` 4.0 + `Microsoft.Data.SqlClient` 6.1.1. |
