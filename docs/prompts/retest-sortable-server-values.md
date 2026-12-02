# Retest sortable attribution with bare ASPX output

Use the updated reading-room branch on the work machine. Build its CLI and run the fixture and verifier from the sample README in a fresh output directory. Check the version on the actual widget and request facts: `legacy-webforms/0.38.8`. The fixture now places an unquoted ASPX output expression in a variable initializer and another in a call argument in the same script as the sortable registration.

After the public control passes, run the previously used work scan with that same CLI and Core DLL, the same application commit and original scan options, and a new output directory. Inspect the same POST as before. Determine whether its `clientEventName` is `sortable:update`, whether its supporting IDs include a `WebFormsClientEventBindingCandidate` with `behaviorKind=widget-event-binding` and `serverExpressionValues=unknown`, and whether its original unique handler link still resolves in this run. Match IDs within each scan.

Report only the extractor version, public control pass/fail, trigger before and after, linked fact types, and handler link count. If the trigger is still absent, report the first independently demonstrated difference from the public fixture. Keep private source and artifacts on the work machine.
