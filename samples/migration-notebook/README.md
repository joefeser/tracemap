# Portable migration notebook

Independently authored public fixture under the repository Apache-2.0 license.
Requires .NET 10; no external packages, database, credentials or services.
This is a portable migration workflow pilot, not DNN/Web Forms qualification.

Run `dotnet run --project samples/migration-notebook` and open
http://127.0.0.1:18820. Read the note, edit, save, and reload. The baseline
intentionally loses edits when the process restarts. Synthetic data only;
loopback-only, no authentication, not a deployable application.

The first proposed transformation replaces only `NoteStore.cs` with bounded,
local persistence. A retained scan describes static evidence. Runtime restart
checks and human approval remain separate evidence and do not raise scanner
tiers or clear its gaps. The Who-Decides migration pilot owns the proposal,
review card, checkpoint, and verification receipts.
