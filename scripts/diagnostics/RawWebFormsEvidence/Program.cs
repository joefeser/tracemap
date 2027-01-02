using TraceMap.Reporting;

try
{
    if (args.Length == 3 && args[0] == "--validate-application-workbench-inputs")
    {
        var packet = WebFormsModernizationPacketReporter.ReadValidatedPacket(args[1]);
        if (args[2] != "-") WebFormsAgentEvidenceHandoff.ValidateEvidenceCorpus(args[2], packet.Sources[0].ScanId, packet.Sources[0].CommitSha, packet.PacketId);
        Console.WriteLine("application-workbench-inputs=valid");
        return 0;
    }
    if (args.Length is 4 or 5 && args[0] == "--code-path-review-set-handoff")
    {
        var indexPath = args[3] == "-" ? null : args[3];
        var corpusRoot = args.Length == 5 && args[4] != "-" ? args[4] : null;
        foreach (var line in WebFormsAgentEvidenceHandoff.WriteSet(
            args[1], args[2], Path.Combine(args[2], "agent-evidence-handoff.json"), indexPath, corpusRoot)) Console.WriteLine(line);
        return 0;
    }
    if (args.Length is 5 or 6 or 7 or 8 && args[0] == "--code-path-review")
    {
        if (args.Length >= 6 && !int.TryParse(args[5], out _)) throw new InvalidDataException("CodePathReviewInvalidLimit");
        var triggerContextLines = args.Length == 5 ? 12 : int.Parse(args[5], System.Globalization.CultureInfo.InvariantCulture);
        var returnHref = args.Length >= 7 && args[6] != "--include-raw-source" ? args[6] : null;
        var includeRawSource = args.Length >= 7 && args[^1] == "--include-raw-source";
        if (args.Length == 8 && args[7] != "--include-raw-source") throw new InvalidDataException("CodePathReviewRawSourceOptionInvalid");
        foreach (var line in WebFormsCodePathReview.Run(args[1], args[2], args[3], args[4], triggerContextLines: triggerContextLines, returnHref: returnHref, includeRawSource: includeRawSource)) Console.WriteLine(line);
        return 0;
    }
    if (args.Length == 4 && args[0] == "--batch-inspection")
    {
        foreach (var line in WebFormsRawEvidenceAudit.Run(args[1], args[2], inspectionPath: args[3], inspectAllHandlers: true)) Console.WriteLine(line);
        return 0;
    }
    if (args.Length == 4 && args[0] == "--page-graph-dump")
    {
        foreach (var line in WebFormsRawEvidenceAudit.Run(args[1], args[2], inspectionPath: args[3], inspectAllHandlers: true, includeEveryResolvedHandler: true)) Console.WriteLine(line);
        return 0;
    }
    if (args.Length is >= 4 and <= 6 && args[0] == "--vb-receiver-bridge-audit")
    {
        var optionSet = new HashSet<string>(args.Skip(4), StringComparer.Ordinal);
        if (optionSet.Count != args.Length - 4
            || optionSet.Any(option => option is not ("--include-private-identities" or "--include-whole-index-diagnostics")))
        {
            throw new InvalidDataException("ReceiverBridgeAuditPrivateOptionInvalid");
        }
        foreach (var line in WebFormsVisualBasicReceiverBridgeAudit.Run(
            args[1],
            args[2],
            args[3],
            includePrivateIdentities: optionSet.Contains("--include-private-identities"),
            includeWholeIndexDiagnostics: optionSet.Contains("--include-whole-index-diagnostics")))
        {
            Console.WriteLine(line);
        }
        return 0;
    }
    if (args.Length == 6 && args[0] == "--vb-constructor-hop-audit")
    {
        foreach (var line in WebFormsVisualBasicReceiverBridgeAudit.Run(
            args[1], args[2], args[3], focusHandlerName: args[4], focusCreatedTypeName: args[5]))
            if (line.StartsWith("constructorHop", StringComparison.Ordinal)) Console.WriteLine(line);
        return 0;
    }
    if (args.Length == 3 && args[0] == "--database-evidence")
    {
        foreach (var line in WebFormsDatabaseEvidenceAudit.Run(args[1], args[2], Console.WriteLine)) Console.WriteLine(line);
        return 0;
    }
    if (args.Length is not (2 or 3 or 4)) throw new InvalidDataException();
    foreach (var line in WebFormsRawEvidenceAudit.Run(args[0], args[1], inspectionPath: args.Length >= 3 ? args[2] : null, startingMethodName: args.Length == 4 ? args[3] : null)) Console.WriteLine(line);
    return 0;
}
catch (Exception error)
{
    // Do not echo native SQLite exceptions, private paths, symbols, or JSON values.
    string[] safeCodes = ["RawAuditInvalidLimit", "RawAuditReportLimit", "RawAuditSchemaMismatch",
        "RawAuditSourceMismatch", "RawAuditProvenanceMismatch", "RawAuditHandlerLimit",
        "RawAuditHandlerNotFound", "RawAuditHandlerSymbolMissing", "RawAuditInputLimit", "RawAuditTextLimit", "RawAuditInspectionUnavailable",
        "RawAuditMethodHintInvalid", "RawAuditMethodAmbiguous", "RawAuditMethodNotFound", "RawAuditFillCallerUnavailable",
        "RawAuditNoRecognizedFillHop", "RawAuditFillCallerIdentityMissing", "RawAuditMultipleFillCallers", "RawAuditFillIndexWitnessMissing"];
    safeCodes = [.. safeCodes, "CodePathReviewInvalidLimit", "CodePathReviewCaseInvalid", "CodePathReviewInspectionUnavailable",
        "CodePathReviewSourceRootUnavailable", "CodePathReviewSchemaMismatch", "CodePathReviewCaseUnavailable",
        "CodePathReviewSourcePathInvalid", "CodePathReviewSourceUnavailable", "CodePathReviewExcerptLimit", "CodePathReviewSourceSpanInvalid",
        "CodePathReviewSourceLineLimit", "CodePathReviewSourceAggregateLineLimit", "CodePathReviewSourceAggregateOutputLimit",
        "CodePathReviewAnonymousLeak", "CodePathReviewReturnLinkInvalid", "CodePathReviewRawSourceOptionInvalid", "CodePathReviewCandidateWorkLimit"];
    safeCodes = [.. safeCodes, "AgentHandoffSchemaMismatch", "AgentHandoffContractInvalid", "AgentHandoffEvidenceLimit",
        "AgentHandoffInputLimit", "AgentHandoffRecipeUnavailable", "AgentHandoffRecipeParameterInvalid", "AgentHandoffInspectionUnavailable",
        "AgentHandoffOutputInvalid", "AgentHandoffCaseLimit", "AgentHandoffCaseUnavailable", "AgentHandoffProvenanceMismatch",
        "AgentHandoffIndexUnavailable", "AgentHandoffIndexProvenanceMismatch", "AgentHandoffCorpusUnavailable", "AgentHandoffCorpusLimit",
        "AgentHandoffCorpusSchemaMismatch", "AgentHandoffCorpusProvenanceMismatch", "AgentHandoffCorpusIntegrityMismatch",
        "AgentHandoffRecipeSchemaMismatch", "AgentHandoffRecipeCatalogMismatch"];
    safeCodes = [.. safeCodes, "ApplicationWorkbenchPacketUnavailable", "ApplicationWorkbenchPacketSchemaMismatch"];
    safeCodes = [.. safeCodes, "ReceiverBridgeAuditInputLimit", "ReceiverBridgeAuditSchemaMismatch", "ReceiverBridgeAuditPrivateOptionInvalid", "ReceiverBridgeAuditFocusInvalid"];
    var code = error is InvalidDataException && safeCodes.Contains(error.Message, StringComparer.Ordinal)
        ? error.Message : "RawAuditInputOrRuntimeFailure";
    Console.Error.WriteLine($"raw-webforms-evidence=failed;code={code}");
    return 1;
}
