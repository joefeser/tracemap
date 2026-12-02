# Follow-up — run the inline AJAX check on the work machine

Use your local tools now to inspect the affected ASPX page and the completed TraceMap scan we discussed. From the TraceMap checkout, run the commands below to read the investigation instructions without changing branches.

```powershell
git fetch origin
git show origin/test/webforms-rendering-patterns:docs/prompts/verify-webforms-inline-ajax.md
```

Carry out that investigation. Read the retained manifest and facts, find the page at the scanned commit, and follow each matched request fact ID to its handler facts. Return the sanitized table and three observed counts: source calls inspected, calls matching a request fact, and matched calls linked to exactly one handler. Label calls A, B, C in source order. Keep private identifiers and original source on this machine.

For one observed gap, describe the trigger and callback effect. Identify which details came from scanner facts and which came from reading source. Point to the matching construct in the reading-room fixture, or give a tiny invented example if it needs a different test case.

If an input is unavailable, report what you actually inspected, mark the missing counts unknown, and ask for the one local path you need to finish.
