using System.Security.Cryptography;
using System.Text;
using TraceMap.Core;

namespace TraceMap.Reporting;

internal static class StaticDispatchCandidateBuilder
{
    public const string AlgorithmId = "static-dispatch-candidate-bridges.v1";
    public const string CandidateRuleId = "combined.dispatch-candidate.v1";
    public const string GapRuleId = "combined.dispatch-gap.v1";
    public const int DefaultCandidateLimit = 10;
    public const int DefaultMaxOverrideDepth = 5;
    private static readonly string[] DefaultLimitations = ["Static candidate evidence does not prove runtime dispatch or dependency-injection binding."];
    private const string OpenGenericConstraintLimitation = "Open or partially closed generic dispatch candidate only; generic type constraints (where T : ...) and runtime generic closure are not statically verified.";

    internal static IReadOnlyList<string>? NonDefaultLimitations(IReadOnlyList<string> limitations)
    {
        var nonDefault = limitations
            .Where(value => !string.IsNullOrWhiteSpace(value) && !DefaultLimitations.Contains(value, StringComparer.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        return nonDefault.Length == 0 ? null : nonDefault;
    }

    public static StaticDispatchCandidateBuildResult Build(
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        IEnumerable<StaticDispatchRelationshipEdge> relationships,
        Func<string, string?>? extractorVersionFor = null,
        StaticDispatchCandidateBuildOptions? options = null,
        IEnumerable<StaticDispatchRegistrationFact>? registrations = null,
        IEnumerable<StaticDispatchCallTarget>? callTargets = null,
        IEnumerable<StaticDispatchSourceContext>? sourceContexts = null)
    {
        var candidateLimit = Math.Max(1, options?.CandidateLimit ?? DefaultCandidateLimit);
        var maxOverrideDepth = Math.Clamp(options?.MaxOverrideDepth ?? DefaultMaxOverrideDepth, 1, DefaultMaxOverrideDepth);
        extractorVersionFor ??= static _ => null;
        var candidates = new List<StaticDispatchCandidateEdge>();
        var gaps = new List<StaticDispatchCandidateGap>();
        var allRelationships = relationships.ToArray();
        var registrationFacts = registrations?
            .OrderBy(registration => registration.FactId, StringComparer.Ordinal)
            .ToArray() ?? [];
        var calls = callTargets?
            .OrderBy(call => call.FactId, StringComparer.Ordinal)
            .ToArray() ?? [];
        var sources = sourceContexts?
            .OrderBy(source => source.SourceIndexId, StringComparer.Ordinal)
            .ToArray() ?? [];
        var registrationIndex = BuildRegistrationIndex(registrationFacts);
        var compatibleRegistrationFactIds = new HashSet<string>(StringComparer.Ordinal);
        var memberRelationshipEvidence = allRelationships
            .Where(edge => IsMemberCandidateRelationship(edge.OriginalRelationshipKind))
            .Where(edge => nodes.TryGetValue(edge.FromNodeId, out var implementation)
                && nodes.TryGetValue(edge.ToNodeId, out var abstraction)
                && IsMethodNode(implementation)
                && IsMethodNode(abstraction))
            .ToArray();
        var memberRelationships = memberRelationshipEvidence
            .Where(HasVerifiedMemberIdentity)
            .ToArray();
        var interfaceRelationships = memberRelationships
            .Where(edge => edge.OriginalRelationshipKind == "ImplementsInterfaceMember")
            .ToArray();
        var overrideRelationships = memberRelationships
            .Where(edge => edge.OriginalRelationshipKind == "Overrides")
            .ToArray();
        var overrideRelationshipsByTarget = overrideRelationships
            .GroupBy(edge => edge.ToNodeId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => SortRelationships(group, nodes).ToArray(),
                StringComparer.Ordinal);

        var closedCallTargetNodeIds = BuildClosedCallTargetNodeIds(calls);
        var callMatchedInterfaceByNode = BuildCallMatchedRelationships(
            calls,
            interfaceRelationships,
            nodes,
            out var interfaceMatchedCallNodeIds);
        var callMatchedOverrideByNode = BuildCallMatchedRelationships(
            calls,
            overrideRelationships,
            nodes,
            out var overrideMatchedCallNodeIds);
        var matchedCallTargetNodeIds = new HashSet<string>(interfaceMatchedCallNodeIds, StringComparer.Ordinal);
        matchedCallTargetNodeIds.UnionWith(overrideMatchedCallNodeIds);

        var directInterfaceGroups = GroupRelationshipsByAbstraction(interfaceRelationships, nodes)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var allInterfaceAbstractionIds = directInterfaceGroups.Keys
            .Concat(callMatchedInterfaceByNode.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(nodeId => nodes[nodeId].SourceLabel, StringComparer.Ordinal)
            .ThenBy(nodeId => nodes[nodeId].DisplayName, StringComparer.Ordinal)
            .ThenBy(nodeId => nodeId, StringComparer.Ordinal);

        foreach (var abstractionNodeId in allInterfaceAbstractionIds)
        {
            var direct = directInterfaceGroups.TryGetValue(abstractionNodeId, out var directEdges)
                ? directEdges.Select(edge => new MatchedDispatchRelationship(edge, GenericCallMatchKind.ExactCanonical))
                : [];
            var projected = callMatchedInterfaceByNode.TryGetValue(abstractionNodeId, out var projectedEdges)
                ? projectedEdges
                : [];
            var merged = DeduplicateMatchedRelationships(direct.Concat(projected));
            var sortedRelationships = SortMatchedRelationships(
                abstractionNodeId,
                merged,
                nodes,
                registrationIndex,
                closedCallTargetNodeIds).ToArray();
            foreach (var match in sortedRelationships)
            {
                AddCompatibleRegistrationFactIds(
                    compatibleRegistrationFactIds,
                    CandidateRegistrationKey(
                        nodes[abstractionNodeId].SourceIndexId,
                        match.Relationship.TargetContainingSymbolId,
                        match.Relationship.SourceContainingSymbolId),
                    nodes[abstractionNodeId],
                    nodes[match.Relationship.FromNodeId],
                    registrationIndex,
                    closedCallTargetNodeIds,
                    match.Relationship,
                    nodes);
            }
            foreach (var match in sortedRelationships.Take(candidateLimit))
            {
                var candidate = CreateCandidate(
                    nodes,
                    abstractionNodeId,
                    match.Relationship.FromNodeId,
                    match.Relationship,
                    [match.Relationship],
                    StaticDispatchBridgeKinds.InterfaceMember,
                    "interface-candidate");
                if (match.MatchKind == GenericCallMatchKind.OpenGeneric)
                {
                    candidate = ApplyOpenGenericCandidateQualifiers(candidate);
                }
                candidates.Add(candidate);
            }

            AddFanOutGapIfNeeded(gaps, sortedRelationships.Length, candidateLimit, abstractionNodeId, nodes, extractorVersionFor);
        }

        var directOverrideGroups = GroupRelationshipsByAbstraction(overrideRelationships, nodes)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var allOverrideAbstractionIds = directOverrideGroups.Keys
            .Concat(callMatchedOverrideByNode.Keys)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(nodeId => nodes[nodeId].SourceLabel, StringComparer.Ordinal)
            .ThenBy(nodeId => nodes[nodeId].DisplayName, StringComparer.Ordinal)
            .ThenBy(nodeId => nodeId, StringComparer.Ordinal);

        var overrideRelationshipsByTargetDeclaration = overrideRelationships
            .Where(edge => !string.IsNullOrWhiteSpace(EffectiveDeclarationId(edge.TargetSymbolId, edge.TargetDeclarationSymbolId)))
            .GroupBy(edge => EffectiveDeclarationId(edge.TargetSymbolId, edge.TargetDeclarationSymbolId)!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => SortRelationships(group, nodes).ToArray(),
                StringComparer.Ordinal);

        foreach (var abstractionNodeId in allOverrideAbstractionIds)
        {
            var directPaths = directOverrideGroups.ContainsKey(abstractionNodeId)
                ? BuildOverrideCandidatePaths(abstractionNodeId, overrideRelationshipsByTarget, nodes, maxOverrideDepth)
                : new OverrideCandidatePathResult([], false);
            var projectedExpansion = callMatchedOverrideByNode.TryGetValue(abstractionNodeId, out var projectedOverrides)
                ? ExpandProjectedOverridePaths(
                    abstractionNodeId,
                    projectedOverrides,
                    overrideRelationshipsByTarget,
                    overrideRelationshipsByTargetDeclaration,
                    nodes,
                    maxOverrideDepth,
                    gaps,
                    extractorVersionFor)
                : new ProjectedOverrideExpansionResult([], false);
            var matchedPaths = directPaths.Paths
                .Select(path => new MatchedOverrideCandidatePath(path, GenericCallMatchKind.ExactCanonical))
                .Concat(projectedExpansion.Paths)
                .GroupBy(item => item.Path.CandidateNodeId, StringComparer.Ordinal)
                .Select(group => group.OrderBy(item => MatchKindRank(item.MatchKind)).First())
                .ToArray();

            var sortedPaths = matchedPaths
                .OrderBy(item => MatchKindRank(item.MatchKind))
                .ThenBy(item => RegistrationRank(
                    CandidateRegistrationKey(abstractionNodeId, item.Path, nodes),
                    nodes[abstractionNodeId],
                    nodes[item.Path.CandidateNodeId],
                    registrationIndex,
                    closedCallTargetNodeIds,
                    item.Path.RelationshipChain.FirstOrDefault(),
                    nodes))
                .ThenBy(item => nodes[item.Path.CandidateNodeId].SourceLabel, StringComparer.Ordinal)
                .ThenBy(item => nodes[item.Path.CandidateNodeId].DisplayName, StringComparer.Ordinal)
                .ThenBy(item => item.Path.LeafRelationship.FilePath, StringComparer.Ordinal)
                .ThenBy(item => item.Path.LeafRelationship.StartLine ?? 0)
                .ThenBy(item => item.Path.CandidateNodeId, StringComparer.Ordinal)
                .ToArray();
            foreach (var item in sortedPaths)
            {
                AddCompatibleRegistrationFactIds(
                    compatibleRegistrationFactIds,
                    CandidateRegistrationKey(abstractionNodeId, item.Path, nodes),
                    nodes[abstractionNodeId],
                    nodes[item.Path.CandidateNodeId],
                    registrationIndex,
                    closedCallTargetNodeIds,
                    item.Path.RelationshipChain.FirstOrDefault(),
                    nodes);
            }

            foreach (var item in sortedPaths.Take(candidateLimit))
            {
                var candidate = CreateCandidate(
                    nodes,
                    abstractionNodeId,
                    item.Path.CandidateNodeId,
                    item.Path.LeafRelationship,
                    item.Path.RelationshipChain,
                    StaticDispatchBridgeKinds.OverrideMember,
                    "override-candidate");
                if (item.MatchKind == GenericCallMatchKind.OpenGeneric)
                {
                    candidate = ApplyOpenGenericCandidateQualifiers(candidate);
                }
                candidates.Add(candidate);
            }

            AddFanOutGapIfNeeded(gaps, sortedPaths.Length, candidateLimit, abstractionNodeId, nodes, extractorVersionFor);
            AddOverrideDepthGapIfNeeded(gaps, directPaths.TruncatedByDepth || projectedExpansion.TruncatedByDepth, maxOverrideDepth, abstractionNodeId, nodes, extractorVersionFor);
        }

        ApplyRegistrationContext(
            candidates,
            gaps,
            nodes,
            registrationFacts,
            registrationIndex,
            compatibleRegistrationFactIds,
            allRelationships.ToDictionary(relationship => relationship.EdgeId, StringComparer.Ordinal),
            closedCallTargetNodeIds,
            extractorVersionFor);
        ApplyCoverageAndMissingMemberContext(
            candidates,
            gaps,
            nodes,
            allRelationships,
            memberRelationships,
            memberRelationshipEvidence,
            registrationFacts,
            calls,
            sources,
            matchedCallTargetNodeIds,
            candidateLimit,
            extractorVersionFor);

        return new StaticDispatchCandidateBuildResult(
            candidates
                .OrderBy(candidate => EvidenceTierRank(candidate.EvidenceTier))
                .ThenBy(candidate => RegistrationContextRank(candidate.RegistrationContext))
                .ThenBy(candidate => candidate.BridgeKind, StringComparer.Ordinal)
                .ThenBy(candidate => nodes[candidate.CandidateSymbolId].SourceLabel, StringComparer.Ordinal)
                .ThenBy(candidate => nodes[candidate.CandidateSymbolId].DisplayName, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.FilePath, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.StartLine ?? 0)
                .ThenBy(candidate => candidate.EndLine ?? 0)
                .ThenBy(candidate => candidate.CandidateSymbolId, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.CandidateId, StringComparer.Ordinal)
                .ToArray(),
            gaps
                .OrderBy(gap => gap.GapKind, StringComparer.Ordinal)
                .ThenBy(gap => gap.SourceLabel, StringComparer.Ordinal)
                .ThenBy(gap => gap.FilePath, StringComparer.Ordinal)
                .ThenBy(gap => gap.StartLine ?? 0)
                .ThenBy(gap => gap.GapId, StringComparer.Ordinal)
                .ToArray());
    }

    private static void ApplyCoverageAndMissingMemberContext(
        List<StaticDispatchCandidateEdge> candidates,
        List<StaticDispatchCandidateGap> gaps,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        IReadOnlyList<StaticDispatchRelationshipEdge> allRelationships,
        IReadOnlyList<StaticDispatchRelationshipEdge> memberRelationships,
        IReadOnlyList<StaticDispatchRelationshipEdge> memberRelationshipEvidence,
        IReadOnlyList<StaticDispatchRegistrationFact> registrations,
        IReadOnlyList<StaticDispatchCallTarget> calls,
        IReadOnlyList<StaticDispatchSourceContext> sources,
        IReadOnlySet<string> matchedCallTargetNodeIds,
        int candidateLimit,
        Func<string, string?> extractorVersionFor)
    {
        var relevantSourceIds = allRelationships.Select(relationship => nodes.GetValueOrDefault(relationship.FromNodeId)?.SourceIndexId)
            .Concat(registrations.Select(registration => registration.SourceIndexId))
            .Concat(calls.Select(call => call.SourceIndexId))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Cast<string>()
            .ToHashSet(StringComparer.Ordinal);
        var reducedSourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources.Where(source => relevantSourceIds.Contains(source.SourceIndexId)))
        {
            var reason = SourceReductionReason(source);
            if (reason is null)
            {
                continue;
            }

            reducedSourceIds.Add(source.SourceIndexId);
            gaps.Add(CreateContextGap(
                "DispatchCandidateReducedCoverage",
                reason,
                "Static dispatch candidate derivation has reduced or unsupported source coverage; candidate absence is not a clean conclusion.",
                source.SourceIndexId,
                source.SourceLabel,
                null,
                source.CommitSha,
                source.ScannerVersion,
                [],
                null,
                null,
                null));
        }

        var missingExtractorFacts = allRelationships
            .Where(relationship => string.IsNullOrWhiteSpace(relationship.ExtractorVersion))
            .SelectMany(relationship => relationship.SupportingFactIds.Select(factId => new
            {
                Source = nodes.GetValueOrDefault(relationship.FromNodeId),
                FactId = factId,
                EvidenceKind = "relationship"
            }))
            .Where(item => item.Source is not null)
            .Select(item => new
            {
                SourceIndexId = item.Source!.SourceIndexId,
                item.Source.SourceLabel,
                item.Source.CommitSha,
                item.FactId,
                item.EvidenceKind
            })
            .Concat(calls
                .Where(call => string.IsNullOrWhiteSpace(call.ExtractorVersion))
                .Select(call => new
                {
                    call.SourceIndexId,
                    call.SourceLabel,
                    call.CommitSha,
                    FactId = call.FactId,
                    EvidenceKind = "call"
                }))
            .Concat(registrations
                .Where(registration => string.IsNullOrWhiteSpace(registration.ExtractorVersion))
                .Select(registration => new
                {
                    registration.SourceIndexId,
                    registration.SourceLabel,
                    registration.CommitSha,
                    FactId = registration.FactId,
                    EvidenceKind = "registration"
                }))
            .GroupBy(item => item.SourceIndexId, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        var missingExtractorFactIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in missingExtractorFacts)
        {
            var first = group.OrderBy(item => item.FactId, StringComparer.Ordinal).First();
            var callEvidence = group.Where(item => item.EvidenceKind == "call")
                .Select(item => item.FactId).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var relationshipEvidence = group.Where(item => item.EvidenceKind == "relationship")
                .Select(item => item.FactId).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            var registrationEvidence = group.Where(item => item.EvidenceKind == "registration")
                .Select(item => item.FactId).Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray();
            missingExtractorFactIds.UnionWith(callEvidence);
            missingExtractorFactIds.UnionWith(relationshipEvidence);
            missingExtractorFactIds.UnionWith(registrationEvidence);
            gaps.Add(CreateContextGap(
                "DispatchCandidateReducedCoverage",
                "supporting-fact-extractor-identity-unavailable",
                "Static dispatch supporting evidence lacks per-fact extractor identity; directly supported candidates are review-only and candidate absence is not conclusive.",
                group.Key,
                first.SourceLabel,
                null,
                first.CommitSha,
                null,
                registrationEvidence.Take(candidateLimit)
                    .Concat(relationshipEvidence.Take(candidateLimit))
                    .Concat(callEvidence.Take(candidateLimit))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray(),
                null,
                null,
                null) with
            {
                GroupedEvidenceCount = callEvidence.Length + relationshipEvidence.Length + registrationEvidence.Length,
                SupportingFactLimit = candidateLimit,
                CallEvidenceCount = callEvidence.Length,
                RelationshipEvidenceCount = relationshipEvidence.Length,
                RegistrationEvidenceCount = registrationEvidence.Length
            });
        }

        foreach (var relationship in memberRelationshipEvidence.Where(relationship => !HasVerifiedMemberIdentity(relationship)))
        {
            var source = nodes[relationship.FromNodeId];
            gaps.Add(CreateContextGap(
                "DispatchCandidateIdentityUnverified",
                "member-relationship-identity-unverified",
                "Member-level dispatch relationship evidence lacks canonical source or target symbol identity; no traversable candidate was created from display text.",
                source.SourceIndexId,
                source.SourceLabel,
                relationship.ToNodeId,
                source.CommitSha,
                relationship.ExtractorVersion ?? extractorVersionFor(source.SourceIndexId),
                relationship.SupportingFactIds,
                relationship.FilePath,
                relationship.StartLine,
                relationship.EndLine));
        }

        for (var index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            var hasMissingExtractorSupport = candidate.SupportingFactIds
                .Concat(candidate.SupportingRegistrationFactIds)
                .Any(missingExtractorFactIds.Contains);
            if (!reducedSourceIds.Contains(candidate.SourceIndexId) && !hasMissingExtractorSupport)
            {
                continue;
            }

            candidates[index] = candidate with
            {
                State = StaticDispatchCandidateStates.WeakerCandidate,
                EvidenceTier = WeakestEvidenceTier([candidate.EvidenceTier, EvidenceTiers.Tier4Unknown]),
                Limitations = candidate.Limitations
                    .Append(reducedSourceIds.Contains(candidate.SourceIndexId)
                        ? "Source coverage is reduced or unsupported; this candidate is review context only and candidate absence is not conclusive."
                        : "Direct supporting evidence lacks extractor identity; this candidate is review context only.")
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray()
            };
        }

        var memberTargets = memberRelationships
            .Select(relationship => relationship.ToNodeId)
            .ToHashSet(StringComparer.Ordinal);
        var unverifiedCallTargetNodeIds = new HashSet<string>(StringComparer.Ordinal);
        var typeRelationships = allRelationships
            .Where(relationship => IsTypeCandidateRelationship(relationship.OriginalRelationshipKind))
            .ToArray();
        foreach (var call in calls)
        {
            if (memberTargets.Contains(call.TargetNodeId) || matchedCallTargetNodeIds.Contains(call.TargetNodeId))
            {
                var matchingMemberRelationships = memberRelationships
                    .Where(relationship => string.Equals(relationship.ToNodeId, call.TargetNodeId, StringComparison.Ordinal)
                        || ClassifyCallRelationshipMatch(call, relationship, nodes) != GenericCallMatchKind.None)
                    .ToArray();
                if (string.IsNullOrWhiteSpace(call.TargetSymbolId)
                    || string.IsNullOrWhiteSpace(call.TargetContainingSymbolId)
                    || !matchingMemberRelationships.Any(relationship =>
                        (string.Equals(relationship.TargetSymbolId, call.TargetSymbolId, StringComparison.Ordinal)
                            && string.Equals(relationship.TargetContainingSymbolId, call.TargetContainingSymbolId, StringComparison.Ordinal))
                        || ClassifyCallRelationshipMatch(call, relationship, nodes) != GenericCallMatchKind.None))
                {
                    unverifiedCallTargetNodeIds.Add(call.TargetNodeId);
                    var supportingRegistrationFactIds = candidates
                        .Where(candidate => string.Equals(candidate.AbstractionSymbolId, call.TargetNodeId, StringComparison.Ordinal))
                        .SelectMany(candidate => candidate.SupportingRegistrationFactIds)
                        .Distinct(StringComparer.Ordinal);
                    gaps.Add(CreateContextGap(
                        "DispatchCandidateIdentityUnverified",
                        "call-target-identity-unverified",
                        "Call evidence targeting a dispatch abstraction lacks matching canonical member/type identity; relationship-backed candidates were withheld for that target.",
                        call.SourceIndexId,
                        call.SourceLabel,
                        call.TargetNodeId,
                        call.CommitSha,
                        call.ExtractorVersion ?? extractorVersionFor(call.SourceIndexId),
                        [
                            call.FactId,
                            .. matchingMemberRelationships.SelectMany(relationship => relationship.SupportingFactIds),
                            .. supportingRegistrationFactIds
                        ],
                        call.FilePath,
                        call.StartLine,
                        call.EndLine));
                }

                continue;
            }

            var matchingTypeRelationships = typeRelationships
                .Where(relationship => nodes.TryGetValue(relationship.ToNodeId, out var targetType)
                    && targetType.SourceIndexId == call.SourceIndexId
                    && TypeRelationshipMatchesCall(relationship, targetType, call)
                    && !HasClosedDisjointMemberEvidenceForType(relationship, call, memberRelationships, nodes))
                .OrderBy(relationship => relationship.EdgeId, StringComparer.Ordinal)
                .ToArray();
            if (matchingTypeRelationships.Length == 0)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(call.TargetSymbolId)
                || string.IsNullOrWhiteSpace(call.TargetContainingSymbolId)
                || matchingTypeRelationships.Any(relationship =>
                    string.IsNullOrWhiteSpace(relationship.SourceSymbolId)
                    || string.IsNullOrWhiteSpace(relationship.TargetSymbolId)))
            {
                gaps.Add(CreateContextGap(
                    "DispatchCandidateIdentityUnverified",
                    "candidate-identity-unverified",
                    "Type-level dispatch context was present, but source-local canonical member/type identity was unavailable; no candidate was joined by display text.",
                    call.SourceIndexId,
                    call.SourceLabel,
                    call.TargetNodeId,
                    call.CommitSha,
                    call.ExtractorVersion ?? extractorVersionFor(call.SourceIndexId),
                    [call.FactId, .. matchingTypeRelationships.SelectMany(relationship => relationship.SupportingFactIds)],
                    call.FilePath,
                    call.StartLine,
                    call.EndLine));
                continue;
            }

            gaps.Add(CreateContextGap(
                "MemberCandidateUnavailable",
                "type-level-relationship-only",
                "Type-level implementation or inheritance evidence exists, but matching member-level relationship evidence is unavailable; no type-only candidate edge was inferred.",
                call.SourceIndexId,
                call.SourceLabel,
                call.TargetNodeId,
                call.CommitSha,
                call.ExtractorVersion ?? extractorVersionFor(call.SourceIndexId),
                [call.FactId, .. matchingTypeRelationships.SelectMany(relationship => relationship.SupportingFactIds)],
                call.FilePath,
                call.StartLine,
                call.EndLine));
        }

        var callFactIds = calls.Select(call => call.FactId).ToHashSet(StringComparer.Ordinal);
        var registrationFactIds = registrations.Select(registration => registration.FactId).ToHashSet(StringComparer.Ordinal);
        ConsolidateCallContextGaps(
            gaps,
            candidateLimit,
            callFactIds,
            registrationFactIds);
        for (var index = 0; index < gaps.Count; index++)
        {
            var gap = gaps[index];
            if (gap.GapKind == "DispatchCandidateFanOut"
                && gap.NodeId is not null
                && unverifiedCallTargetNodeIds.Contains(gap.NodeId))
            {
                var matchingIdentityGaps = gaps
                    .Where(candidateGap => candidateGap.GapKind == "DispatchCandidateIdentityUnverified"
                        && string.Equals(candidateGap.SourceIndexId, gap.SourceIndexId, StringComparison.Ordinal)
                        && string.Equals(candidateGap.NodeId, gap.NodeId, StringComparison.Ordinal))
                    .ToArray();
                var supportingFactIds = matchingIdentityGaps
                    .SelectMany(candidateGap => candidateGap.SupportingFactIds)
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(value => value, StringComparer.Ordinal)
                    .ToArray();
                var abstractionDisplay = nodes.GetValueOrDefault(gap.NodeId)?.DisplayName ?? "the abstraction";
                gaps[index] = gap with
                {
                    Message = $"Static dispatch candidate derivation found {gap.CandidateCount} candidates for `{abstractionDisplay}`, but all candidates were withheld because at least one call identity was unverified; verified relationship evidence remains non-traversable for this abstraction and the configured candidate cap is {gap.CandidateLimit}.",
                    SupportingFactIds = supportingFactIds,
                    GroupedEvidenceCount = matchingIdentityGaps.Sum(item => item.GroupedEvidenceCount ?? 1),
                    SupportingFactLimit = candidateLimit,
                    CallEvidenceCount = matchingIdentityGaps.Sum(item => item.CallEvidenceCount ?? item.SupportingFactIds.Count(callFactIds.Contains)),
                    RelationshipEvidenceCount = matchingIdentityGaps.Sum(item => item.RelationshipEvidenceCount ?? item.SupportingFactIds.Count(value => !callFactIds.Contains(value) && !registrationFactIds.Contains(value))),
                    RegistrationEvidenceCount = matchingIdentityGaps.Sum(item => item.RegistrationEvidenceCount ?? item.SupportingFactIds.Count(registrationFactIds.Contains))
                };
            }
        }

        candidates.RemoveAll(candidate => unverifiedCallTargetNodeIds.Contains(candidate.AbstractionSymbolId));
    }

    private static void ConsolidateCallContextGaps(
        List<StaticDispatchCandidateGap> gaps,
        int supportingFactLimit,
        IReadOnlySet<string> callFactIds,
        IReadOnlySet<string> registrationFactIds)
    {
        var grouped = gaps
            .Where(gap => gap.Reason is "call-target-identity-unverified" or "type-level-relationship-only" or "candidate-identity-unverified" or "member-relationship-identity-unverified")
            .GroupBy(gap => new
            {
                gap.SourceIndexId,
                NodeId = gap.Reason == "member-relationship-identity-unverified" ? null : gap.NodeId,
                gap.Reason
            })
            .ToArray();
        foreach (var group in grouped)
        {
            var ordered = group
                .OrderBy(gap => gap.FilePath, StringComparer.Ordinal)
                .ThenBy(gap => gap.StartLine ?? 0)
                .ThenBy(gap => gap.GapId, StringComparer.Ordinal)
                .ToArray();
            var first = ordered[0];
            var allSupportingFactIds = ordered
                .SelectMany(gap => gap.SupportingFactIds)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            var registrationEvidence = allSupportingFactIds.Where(registrationFactIds.Contains).ToArray();
            var relationshipEvidence = allSupportingFactIds
                .Where(value => !registrationFactIds.Contains(value) && !callFactIds.Contains(value))
                .ToArray();
            var callEvidence = allSupportingFactIds.Where(callFactIds.Contains).ToArray();
            var supportingFactIds = registrationEvidence.Take(supportingFactLimit)
                .Concat(relationshipEvidence.Take(supportingFactLimit))
                .Concat(callEvidence.Take(supportingFactLimit))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            gaps.RemoveAll(gap => group.Contains(gap));
            gaps.Add(CreateContextGap(
                first.GapKind,
                first.Reason!,
                $"{first.Message} {ordered.Length} evidence row(s) were summarized; call, relationship, and registration supporting facts are each capped at {supportingFactLimit}, with exact pre-cap counts preserved.",
                first.SourceIndexId!,
                first.SourceLabel!,
                group.Key.NodeId,
                first.CommitSha,
                first.ExtractorVersion,
                supportingFactIds,
                first.FilePath,
                first.StartLine,
                first.EndLine) with
            {
                GroupedEvidenceCount = ordered.Length,
                SupportingFactLimit = supportingFactLimit,
                CallEvidenceCount = callEvidence.Length,
                RelationshipEvidenceCount = relationshipEvidence.Length,
                RegistrationEvidenceCount = registrationEvidence.Length
            });
        }
    }

    private static StaticDispatchCandidateGap CreateContextGap(
        string gapKind,
        string reason,
        string message,
        string sourceIndexId,
        string sourceLabel,
        string? nodeId,
        string? commitSha,
        string? extractorVersion,
        IReadOnlyList<string> supportingFactIds,
        string? filePath,
        int? startLine,
        int? endLine) => new(
            $"gap:dispatch:context:{Hash($"{gapKind}:{sourceIndexId}:{nodeId}:{reason}:{string.Join("|", supportingFactIds.OrderBy(value => value, StringComparer.Ordinal))}", 16)}",
            gapKind,
            StaticDispatchCandidateStates.CandidateGap,
            message,
            sourceIndexId,
            sourceLabel,
            nodeId,
            GapRuleId,
            EvidenceTiers.Tier4Unknown,
            filePath,
            startLine,
            reason,
            commitSha,
            extractorVersion,
            "dispatch-candidate-context",
            endLine,
            supportingFactIds.Distinct(StringComparer.Ordinal).OrderBy(value => value, StringComparer.Ordinal).ToArray());

    private static string? SourceReductionReason(StaticDispatchSourceContext source)
    {
        if (!string.Equals(source.Language, "csharp", StringComparison.OrdinalIgnoreCase))
        {
            return "adapter-member-relationships-unavailable";
        }

        if (!string.Equals(source.AnalysisLevel, "Level1SemanticAnalysis", StringComparison.Ordinal)
            || !string.Equals(source.BuildStatus, "Succeeded", StringComparison.Ordinal))
        {
            return "reduced-semantic-coverage";
        }

        if (string.IsNullOrWhiteSpace(source.CommitSha) || source.CommitSha == "unknown")
        {
            return "commit-identity-unverified";
        }

        return string.IsNullOrWhiteSpace(source.ScannerVersion) ? "extractor-identity-unavailable" : null;
    }

    private static bool IsTypeCandidateRelationship(string? originalRelationshipKind) =>
        originalRelationshipKind is "ImplementsInterface" or "InheritsFrom" or "ExtendsInterface";

    private static bool HasVerifiedMemberIdentity(StaticDispatchRelationshipEdge relationship) =>
        !string.IsNullOrWhiteSpace(relationship.SourceSymbolId)
        && !string.IsNullOrWhiteSpace(relationship.TargetSymbolId);

    private static bool TypeRelationshipMatchesCall(
        StaticDispatchRelationshipEdge relationship,
        StaticDispatchCandidateNode targetType,
        StaticDispatchCallTarget call)
    {
        if (!string.IsNullOrWhiteSpace(call.TargetContainingSymbolId)
            && !string.IsNullOrWhiteSpace(relationship.TargetSymbolId))
        {
            return string.Equals(call.TargetContainingSymbolId, relationship.TargetSymbolId, StringComparison.Ordinal);
        }

        return string.Equals(ContainingTypeDisplay(call.TargetDisplayName), targetType.DisplayName, StringComparison.Ordinal);
    }

    private static void ApplyRegistrationContext(
        List<StaticDispatchCandidateEdge> candidates,
        List<StaticDispatchCandidateGap> gaps,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        IReadOnlyList<StaticDispatchRegistrationFact> registrations,
        IReadOnlyDictionary<RegistrationCompatibilityKey, StaticDispatchRegistrationFact[]> registrationIndex,
        IReadOnlySet<string> compatibleRegistrationFactIds,
        IReadOnlyDictionary<string, StaticDispatchRelationshipEdge> relationshipsById,
        IReadOnlySet<string> closedCallTargetNodeIds,
        Func<string, string?> extractorVersionFor)
    {
        if (registrations.Count == 0)
        {
            return;
        }

        var annotatedRegistrationFactIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            var abstraction = nodes[candidate.AbstractionSymbolId];
            var implementation = nodes[candidate.CandidateSymbolId];
            var candidateRelationship = candidate.SupportingRelationshipIds
                .Where(relationshipsById.ContainsKey)
                .Select(id => relationshipsById[id])
                .FirstOrDefault();
            var registrationKey = CandidateRegistrationKey(candidate, relationshipsById);
            var matchingRegistrations = registrationKey is not null
                && registrationIndex.TryGetValue(registrationKey.Value, out var indexedRegistrations)
                    ? indexedRegistrations
                        .Where(registration => RegistrationDisplaysMatch(registration, abstraction, implementation, closedCallTargetNodeIds, candidateRelationship, nodes))
                        .ToArray()
                    : [];
            if (matchingRegistrations.Length == 0)
            {
                continue;
            }

            var registrationFactIds = matchingRegistrations
                .Select(registration => registration.FactId)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            annotatedRegistrationFactIds.UnionWith(registrationFactIds);
            var supportingFactIds = candidate.SupportingFactIds
                .Concat(registrationFactIds)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            var limitations = candidate.Limitations
                .Append("Static DI registration context supports review ordering only and does not prove runtime binding, registration order, object lifetime, or execution.")
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray();
            candidates[index] = candidate with
            {
                CandidateId = $"dispatch-candidate:{Hash($"{candidate.CandidateId}:{string.Join("|", registrationFactIds)}", 16)}",
                State = StaticDispatchCandidateStates.WeakerCandidate,
                EvidenceTier = WeakestEvidenceTier([
                    candidate.EvidenceTier,
                    .. matchingRegistrations.Select(registration => registration.EvidenceTier)
                ]),
                SupportingFactIds = supportingFactIds,
                SupportingRegistrationFactIds = registrationFactIds,
                RegistrationContext = StaticDispatchRegistrationContexts.Candidate,
                Limitations = limitations
            };
        }

        var methodNodesByContainingType = nodes.Values
            .Where(IsMethodNode)
            .Select(node => (Node: node, ContainingType: ContainingTypeDisplay(node.DisplayName)))
            .Where(item => !string.IsNullOrWhiteSpace(item.ContainingType))
            .GroupBy(
                item => new RegistrationServiceDisplayKey(item.Node.SourceIndexId, NormalizeDisplayName(item.ContainingType ?? string.Empty)),
                item => item.Node)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(node => node.DisplayName, StringComparer.Ordinal)
                    .ThenBy(node => node.NodeId, StringComparer.Ordinal)
                    .ToArray());
        var methodNodesByOpenGenericType = nodes.Values
            .Where(IsMethodNode)
            .Select(node => (Node: node, ContainingType: ContainingTypeDisplay(node.DisplayName)))
            .Where(item => !string.IsNullOrWhiteSpace(item.ContainingType) && ContainsGenericArguments(item.ContainingType!))
            .GroupBy(
                item => new RegistrationServiceDisplayKey(
                    item.Node.SourceIndexId,
                    RemoveGenericArguments(NormalizeDisplayName(item.ContainingType ?? string.Empty))),
                item => item.Node)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(node => node.DisplayName, StringComparer.Ordinal)
                    .ThenBy(node => node.NodeId, StringComparer.Ordinal)
                    .ToArray());
        foreach (var registration in registrations)
        {
            var normalizedServiceType = NormalizeDisplayName(registration.ServiceType);
            if (!methodNodesByContainingType.TryGetValue(
                    new RegistrationServiceDisplayKey(registration.SourceIndexId, normalizedServiceType),
                    out var matchingAbstractions))
            {
                if (registration.Shape != StaticDispatchRegistrationShapes.OpenGeneric
                    || !ContainsGenericArguments(normalizedServiceType)
                    || !methodNodesByOpenGenericType.TryGetValue(
                        new RegistrationServiceDisplayKey(registration.SourceIndexId, RemoveGenericArguments(normalizedServiceType)),
                        out matchingAbstractions))
                {
                    continue;
                }
            }

            if (annotatedRegistrationFactIds.Contains(registration.FactId)
                || compatibleRegistrationFactIds.Contains(registration.FactId))
            {
                continue;
            }

            var (gapKind, reason, message) = registration.Shape switch
            {
                StaticDispatchRegistrationShapes.OpenGeneric => (
                    "GenericCandidateNeedsReview",
                    "open-generic-registration",
                    "Open or partially closed registration evidence requires call-site generic closure and remains review context; no dispatch candidate was selected from it."),
                StaticDispatchRegistrationShapes.Unsupported => (
                    "UnsupportedRegistrationShape",
                    "unsupported-registration-shape",
                    "The registration uses a factory, keyed/named, instance, scanning, custom-container, or otherwise unsupported shape; no dispatch candidate was selected from it."),
                StaticDispatchRegistrationShapes.ObservationOnly => (
                    "RegistrationCompatibilityUnproven",
                    "registration-observation-only",
                    "Registration evidence is syntax-only or otherwise insufficient to prove compatibility; no dispatch candidate was selected from it."),
                _ => (
                    "RegistrationCompatibilityUnproven",
                    "registration-compatibility-unproven",
                    "Registration evidence does not agree with a relationship-backed implementation candidate; no dispatch candidate was created from registration evidence alone.")
            };
            foreach (var abstraction in matchingAbstractions)
            {
                gaps.Add(new StaticDispatchCandidateGap(
                    $"gap:dispatch:registration:{Hash($"{gapKind}:{registration.FactId}:{abstraction.NodeId}", 16)}",
                    gapKind,
                    StaticDispatchCandidateStates.CandidateGap,
                    message,
                    registration.SourceIndexId,
                    registration.SourceLabel,
                    abstraction.NodeId,
                    GapRuleId,
                    EvidenceTiers.Tier4Unknown,
                    registration.FilePath,
                    registration.StartLine,
                    reason,
                    registration.CommitSha,
                    registration.ExtractorVersion ?? extractorVersionFor(registration.SourceIndexId),
                    "dependency-registration-context",
                    registration.EndLine,
                    [registration.FactId]));
            }
        }
    }

    private static IOrderedEnumerable<IGrouping<string, StaticDispatchRelationshipEdge>> GroupRelationshipsByAbstraction(
        IEnumerable<StaticDispatchRelationshipEdge> relationships,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes)
    {
        return relationships
            .GroupBy(edge => edge.ToNodeId, StringComparer.Ordinal)
            .OrderBy(group => nodes[group.Key].SourceLabel, StringComparer.Ordinal)
            .ThenBy(group => nodes[group.Key].DisplayName, StringComparer.Ordinal)
            .ThenBy(group => group.Key, StringComparer.Ordinal);
    }

    private static IEnumerable<StaticDispatchRelationshipEdge> SortRelationships(
        IEnumerable<StaticDispatchRelationshipEdge> relationships,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        IReadOnlyDictionary<RegistrationCompatibilityKey, StaticDispatchRegistrationFact[]>? registrationIndex = null)
    {
        return relationships
            .OrderBy(edge => RegistrationRank(
                CandidateRegistrationKey(
                    nodes[edge.ToNodeId].SourceIndexId,
                    edge.TargetContainingSymbolId,
                    edge.SourceContainingSymbolId),
                nodes[edge.ToNodeId],
                nodes[edge.FromNodeId],
                registrationIndex))
            .ThenBy(edge => nodes[edge.FromNodeId].SourceLabel, StringComparer.Ordinal)
            .ThenBy(edge => nodes[edge.FromNodeId].DisplayName, StringComparer.Ordinal)
            .ThenBy(edge => edge.FilePath, StringComparer.Ordinal)
            .ThenBy(edge => edge.StartLine ?? 0)
            .ThenBy(edge => edge.EdgeId, StringComparer.Ordinal);
    }

    private static OverrideCandidatePathResult BuildOverrideCandidatePaths(
        string abstractionNodeId,
        IReadOnlyDictionary<string, StaticDispatchRelationshipEdge[]> byTarget,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        int maxOverrideDepth)
    {
        var results = new List<OverrideCandidatePath>();
        var seenCandidates = new HashSet<string>(StringComparer.Ordinal);
        var frontier = new List<OverrideTraversalFrame>
        {
            new(abstractionNodeId, [], [abstractionNodeId])
        };

        for (var depth = 1; depth <= maxOverrideDepth && frontier.Count > 0; depth++)
        {
            var next = new List<OverrideTraversalFrame>();
            foreach (var frame in frontier
                .OrderBy(item => nodes[item.CurrentNodeId].SourceLabel, StringComparer.Ordinal)
                .ThenBy(item => nodes[item.CurrentNodeId].DisplayName, StringComparer.Ordinal)
                .ThenBy(item => item.CurrentNodeId, StringComparer.Ordinal))
            {
                if (!byTarget.TryGetValue(frame.CurrentNodeId, out var outgoing))
                {
                    continue;
                }

                foreach (var relationship in outgoing)
                {
                    if (frame.VisitedNodeIds.Contains(relationship.FromNodeId))
                    {
                        continue;
                    }

                    var chain = frame.RelationshipChain.Append(relationship).ToArray();
                    var visited = frame.VisitedNodeIds.Append(relationship.FromNodeId).ToArray();
                    if (!seenCandidates.Add(relationship.FromNodeId))
                    {
                        continue;
                    }

                    results.Add(new OverrideCandidatePath(
                        relationship.FromNodeId,
                        relationship,
                        chain));
                    next.Add(new OverrideTraversalFrame(
                        relationship.FromNodeId,
                        chain,
                        visited));
                }
            }

            frontier = next;
        }

        var truncatedByDepth = frontier.Any(frame =>
            byTarget.TryGetValue(frame.CurrentNodeId, out var outgoing)
            && outgoing.Any(relationship => !frame.VisitedNodeIds.Contains(relationship.FromNodeId)));
        var sortedResults = results
            .OrderBy(path => nodes[path.CandidateNodeId].SourceLabel, StringComparer.Ordinal)
            .ThenBy(path => nodes[path.CandidateNodeId].DisplayName, StringComparer.Ordinal)
            .ThenBy(path => path.LeafRelationship.FilePath, StringComparer.Ordinal)
            .ThenBy(path => path.LeafRelationship.StartLine ?? 0)
            .ThenBy(path => path.CandidateNodeId, StringComparer.Ordinal)
            .ToArray();
        return new OverrideCandidatePathResult(sortedResults, truncatedByDepth);
    }

    private static StaticDispatchCandidateEdge CreateCandidate(
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        string abstractionNodeId,
        string candidateNodeId,
        StaticDispatchRelationshipEdge leafRelationship,
        IReadOnlyList<StaticDispatchRelationshipEdge> relationshipChain,
        string bridgeKind,
        string edgeKind)
    {
        var abstractionNode = nodes[abstractionNodeId];
        var relationshipIds = relationshipChain
            .Select(edge => edge.EdgeId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        var supportingEdges = relationshipChain
            .SelectMany(edge => edge.SupportingCombinedEdgeIds.Append(edge.EdgeId))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        var candidateHashInput = relationshipChain.Count == 1
            && string.Equals(leafRelationship.ToNodeId, abstractionNodeId, StringComparison.Ordinal)
            && string.Equals(leafRelationship.FromNodeId, candidateNodeId, StringComparison.Ordinal)
            ? $"{leafRelationship.EdgeId}:{leafRelationship.ToNodeId}:{leafRelationship.FromNodeId}"
            : $"{abstractionNodeId}:{candidateNodeId}:{string.Join("|", relationshipIds)}";
        return new StaticDispatchCandidateEdge(
            $"dispatch-candidate:{Hash(candidateHashInput, 16)}",
            AlgorithmId,
            StaticDispatchCandidateStates.SymbolBackedCandidate,
            abstractionNode.SourceIndexId,
            abstractionNode.SourceLabel,
            null,
            abstractionNodeId,
            candidateNodeId,
            candidateNodeId,
            null,
            leafRelationship.OriginalRelationshipKind,
            bridgeKind,
            edgeKind,
            WeakestEvidenceTier(relationshipChain),
            CandidateRuleId,
            relationshipChain
                .SelectMany(edge => edge.SupportingFactIds)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray(),
            supportingEdges,
            relationshipIds,
            [],
            StaticDispatchRegistrationContexts.None,
            leafRelationship.FilePath,
            leafRelationship.StartLine,
            leafRelationship.EndLine,
            DefaultLimitations,
            []);
    }

    private static void AddFanOutGapIfNeeded(
        List<StaticDispatchCandidateGap> gaps,
        int candidateCount,
        int candidateLimit,
        string abstractionNodeId,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        Func<string, string?> extractorVersionFor)
    {
        if (candidateCount <= candidateLimit)
        {
            return;
        }

        var abstractionNode = nodes[abstractionNodeId];
        gaps.Add(new StaticDispatchCandidateGap(
            $"gap:dispatch:fanout:{Hash($"{abstractionNodeId}:{candidateCount}", 16)}",
            "DispatchCandidateFanOut",
            StaticDispatchCandidateStates.CandidateGap,
            $"Static dispatch candidate derivation found {candidateCount} candidates for `{abstractionNode.DisplayName}`; only the first {candidateLimit} deterministic candidates were traversed.",
            abstractionNode.SourceIndexId,
            abstractionNode.SourceLabel,
            abstractionNode.NodeId,
            GapRuleId,
            EvidenceTiers.Tier4Unknown,
            abstractionNode.FilePath,
            abstractionNode.StartLine,
            "dispatch-candidate-fanout",
            abstractionNode.CommitSha,
            extractorVersionFor(abstractionNode.SourceIndexId),
            "combined-symbol-relationships",
            abstractionNode.EndLine,
            [],
            candidateCount,
            candidateLimit));
    }

    private static void AddOverrideDepthGapIfNeeded(
        List<StaticDispatchCandidateGap> gaps,
        bool truncatedByDepth,
        int maxOverrideDepth,
        string abstractionNodeId,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        Func<string, string?> extractorVersionFor)
    {
        if (!truncatedByDepth)
        {
            return;
        }

        var abstractionNode = nodes[abstractionNodeId];
        gaps.Add(new StaticDispatchCandidateGap(
            $"gap:dispatch:override-depth:{Hash($"{abstractionNodeId}:{maxOverrideDepth}", 16)}",
            "DispatchCandidateTruncatedByLimit",
            StaticDispatchCandidateStates.CandidateGap,
            $"Static override candidate chain traversal for `{abstractionNode.DisplayName}` reached the max depth of {maxOverrideDepth}; deeper override candidates were not traversed.",
            abstractionNode.SourceIndexId,
            abstractionNode.SourceLabel,
            abstractionNode.NodeId,
            GapRuleId,
            EvidenceTiers.Tier4Unknown,
            abstractionNode.FilePath,
            abstractionNode.StartLine,
            "override-depth",
            abstractionNode.CommitSha,
            extractorVersionFor(abstractionNode.SourceIndexId),
            "combined-symbol-relationships",
            abstractionNode.EndLine,
            [],
            CandidateLimit: maxOverrideDepth));
    }

    private static bool IsMemberCandidateRelationship(string? originalRelationshipKind)
    {
        return originalRelationshipKind is "ImplementsInterfaceMember" or "Overrides";
    }

    private static bool IsMethodNode(StaticDispatchCandidateNode node)
    {
        return string.Equals(node.NodeKind, "Method", StringComparison.Ordinal)
            || node.DisplayName.IndexOf('(', StringComparison.Ordinal) >= 0;
    }

    private static IReadOnlyDictionary<RegistrationCompatibilityKey, StaticDispatchRegistrationFact[]> BuildRegistrationIndex(
        IReadOnlyList<StaticDispatchRegistrationFact> registrations)
    {
        return registrations
            .Where(registration => registration.Shape == StaticDispatchRegistrationShapes.ClosedTypePair)
            .Where(registration => IsStrongRegistrationEvidence(registration.EvidenceTier))
            .Where(registration => !string.IsNullOrWhiteSpace(registration.ServiceTypeSymbolId)
                && !string.IsNullOrWhiteSpace(registration.ImplementationTypeSymbolId))
            .GroupBy(
                registration => new RegistrationCompatibilityKey(
                    registration.SourceIndexId,
                    registration.ServiceTypeSymbolId ?? string.Empty,
                    registration.ImplementationTypeSymbolId ?? string.Empty))
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(registration => registration.FactId, StringComparer.Ordinal).ToArray());
    }

    private static RegistrationCompatibilityKey? CandidateRegistrationKey(
        string sourceIndexId,
        string? serviceTypeSymbolId,
        string? implementationTypeSymbolId)
    {
        return string.IsNullOrWhiteSpace(serviceTypeSymbolId) || string.IsNullOrWhiteSpace(implementationTypeSymbolId)
            ? null
            : new RegistrationCompatibilityKey(sourceIndexId, serviceTypeSymbolId, implementationTypeSymbolId);
    }

    private static RegistrationCompatibilityKey? CandidateRegistrationKey(
        string abstractionNodeId,
        OverrideCandidatePath path,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes)
    {
        var abstractionRelationship = path.RelationshipChain
            .FirstOrDefault(relationship => relationship.ToNodeId == abstractionNodeId);
        var implementationRelationship = path.RelationshipChain
            .FirstOrDefault(relationship => relationship.FromNodeId == path.CandidateNodeId);
        return CandidateRegistrationKey(
            nodes[abstractionNodeId].SourceIndexId,
            abstractionRelationship?.TargetContainingSymbolId,
            implementationRelationship?.SourceContainingSymbolId);
    }

    private static RegistrationCompatibilityKey? CandidateRegistrationKey(
        StaticDispatchCandidateEdge candidate,
        IReadOnlyDictionary<string, StaticDispatchRelationshipEdge> relationshipsById)
    {
        var candidateRelationships = candidate.SupportingRelationshipIds
            .Where(relationshipsById.ContainsKey)
            .Select(id => relationshipsById[id])
            .ToArray();
        return CandidateRegistrationKey(
            candidate.SourceIndexId,
            (candidateRelationships.FirstOrDefault(relationship => relationship.ToNodeId == candidate.AbstractionSymbolId)
                ?? candidateRelationships.FirstOrDefault())
                ?.TargetContainingSymbolId,
            (candidateRelationships.FirstOrDefault(relationship => relationship.FromNodeId == candidate.CandidateSymbolId)
                ?? candidateRelationships.LastOrDefault())
                ?.SourceContainingSymbolId);
    }

    private static int RegistrationRank(
        RegistrationCompatibilityKey? key,
        StaticDispatchCandidateNode abstraction,
        StaticDispatchCandidateNode implementation,
        IReadOnlyDictionary<RegistrationCompatibilityKey, StaticDispatchRegistrationFact[]>? registrationIndex,
        IReadOnlySet<string>? closedCallTargetNodeIds = null,
        StaticDispatchRelationshipEdge? relationship = null,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode>? nodes = null)
    {
        return key is not null
            && registrationIndex is not null
            && registrationIndex.TryGetValue(key.Value, out var registrations)
            && registrations.Any(registration => RegistrationDisplaysMatch(registration, abstraction, implementation, closedCallTargetNodeIds, relationship, nodes))
                ? 0
                : 1;
    }

    private static void AddCompatibleRegistrationFactIds(
        HashSet<string> compatibleFactIds,
        RegistrationCompatibilityKey? key,
        StaticDispatchCandidateNode abstraction,
        StaticDispatchCandidateNode implementation,
        IReadOnlyDictionary<RegistrationCompatibilityKey, StaticDispatchRegistrationFact[]> registrationIndex,
        IReadOnlySet<string>? closedCallTargetNodeIds = null,
        StaticDispatchRelationshipEdge? relationship = null,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode>? nodes = null)
    {
        if (key is null || !registrationIndex.TryGetValue(key.Value, out var registrations))
        {
            return;
        }

        compatibleFactIds.UnionWith(registrations
            .Where(registration => RegistrationDisplaysMatch(registration, abstraction, implementation, closedCallTargetNodeIds, relationship, nodes))
            .Select(registration => registration.FactId));
    }

    private static bool RegistrationDisplaysMatch(
        StaticDispatchRegistrationFact registration,
        StaticDispatchCandidateNode abstraction,
        StaticDispatchCandidateNode implementation,
        IReadOnlySet<string>? closedCallTargetNodeIds = null,
        StaticDispatchRelationshipEdge? relationship = null,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode>? nodes = null)
    {
        var abstractionIsClosed = closedCallTargetNodeIds?.Contains(abstraction.NodeId) == true;
        if (!IsMemberOfType(abstraction.DisplayName, registration.ServiceType, requireExactGenericMatch: abstractionIsClosed))
        {
            return false;
        }

        var implContainingType = ContainingTypeDisplay(implementation.DisplayName);
        var implIsClosed = implContainingType is not null
            && ContainsGenericArguments(implContainingType)
            && LooksClosedGenericTypeDisplay(implContainingType);
        if (!IsMemberOfType(implementation.DisplayName, registration.ImplementationType, requireExactGenericMatch: implIsClosed))
        {
            return false;
        }

        // When the implementation is an open generic type and the registration closes it
        // (e.g. AddScoped<IHandler<int>, GenericHandler<string>>()), verify that any type
        // parameters bound by the service type match the registration's implementation type.
        if (implContainingType is not null
            && ContainsGenericArguments(implContainingType)
            && !implIsClosed
            && ContainsGenericArguments(registration.ImplementationType))
        {
            var openServiceDisplay = relationship is not null
                && nodes is not null
                && nodes.TryGetValue(relationship.ToNodeId, out var relTargetNode)
                ? ContainingTypeDisplay(relTargetNode.DisplayName)
                : ContainingTypeDisplay(abstraction.DisplayName);
            var concreteServiceDisplay = abstractionIsClosed
                ? ContainingTypeDisplay(abstraction.DisplayName)
                : NormalizeDisplayName(registration.ServiceType);
            if (!VerifyOpenImplementationRegistrationClosure(
                    openServiceDisplay,
                    concreteServiceDisplay,
                    implContainingType,
                    NormalizeDisplayName(registration.ImplementationType)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool VerifyOpenImplementationRegistrationClosure(
        string? openServiceType,
        string? concreteServiceType,
        string openImplementationType,
        string concreteImplementationType)
    {
        if (string.IsNullOrWhiteSpace(openServiceType) || string.IsNullOrWhiteSpace(concreteServiceType))
        {
            return false;
        }

        var normalizedOpenService = NormalizeDisplayName(openServiceType);
        var normalizedConcreteService = NormalizeDisplayName(concreteServiceType);
        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        var openServiceIsGeneric = ContainsGenericArguments(normalizedOpenService);
        var concreteServiceIsGeneric = ContainsGenericArguments(normalizedConcreteService);
        if (openServiceIsGeneric || concreteServiceIsGeneric)
        {
            if (!TryExtractDisplayGenericArgs(normalizedOpenService, out var openServiceArgs)
                || !TryExtractDisplayGenericArgs(normalizedConcreteService, out var concreteServiceArgs)
                || openServiceArgs.Count != concreteServiceArgs.Count)
            {
                return false;
            }

            for (var i = 0; i < openServiceArgs.Count; i++)
            {
                if (!TryUnifyDisplayArg(openServiceArgs[i], concreteServiceArgs[i], bindings))
                {
                    return false;
                }
            }
        }

        var normalizedOpenImpl = NormalizeDisplayName(openImplementationType);
        if (!TryExtractDisplayGenericArgs(normalizedOpenImpl, out var openImplArgs)
            || !TryExtractDisplayGenericArgs(concreteImplementationType, out var concreteImplArgs)
            || openImplArgs.Count != concreteImplArgs.Count)
        {
            return false;
        }

        for (var i = 0; i < openImplArgs.Count; i++)
        {
            if (!TryMatchOpenDisplayArg(openImplArgs[i], concreteImplArgs[i], bindings))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryExtractDisplayGenericArgs(string typeDisplay, out List<string> args)
    {
        args = [];
        var segments = SplitTopLevelSegments(typeDisplay, '.');
        if (segments is null || segments.Count == 0)
        {
            return false;
        }

        var collected = new List<string>();
        foreach (var rawSegment in segments)
        {
            var segment = rawSegment.Trim();
            var open = segment.IndexOf('<');
            if (open < 0)
            {
                continue;
            }

            if (!segment.EndsWith('>') || open == 0)
            {
                return false;
            }

            var split = SplitTopLevelSegments(segment[(open + 1)..^1], ',');
            if (split is null || split.Count == 0)
            {
                return false;
            }

            foreach (var item in split)
            {
                var trimmed = item.Trim();
                if (trimmed.Length == 0)
                {
                    return false;
                }

                collected.Add(trimmed);
            }
        }

        if (collected.Count == 0)
        {
            return false;
        }

        args = collected;
        return true;
    }

    private static bool IsDisplayTypeParameterToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token)
            || token.Contains('.', StringComparison.Ordinal)
            || token.Contains('<', StringComparison.Ordinal)
            || token.Contains('[', StringComparison.Ordinal)
            || token.Contains('*', StringComparison.Ordinal)
            || IsBuiltInCSharpTypeKeyword(token))
        {
            return false;
        }

        return true;
    }

    private static bool TryUnifyDisplayArg(string pattern, string concrete, Dictionary<string, string> bindings)
    {
        pattern = pattern.Trim();
        concrete = concrete.Trim();
        if (pattern.EndsWith('*') && concrete.EndsWith('*'))
        {
            return TryUnifyDisplayArg(pattern[..^1], concrete[..^1], bindings);
        }

        if (pattern.EndsWith(']') && concrete.EndsWith(']'))
        {
            var pOpen = pattern.LastIndexOf('[');
            var cOpen = concrete.LastIndexOf('[');
            if (pOpen > 0 && cOpen > 0 && string.Equals(pattern[pOpen..], concrete[cOpen..], StringComparison.Ordinal))
            {
                return TryUnifyDisplayArg(pattern[..pOpen], concrete[..cOpen], bindings);
            }

            return false;
        }

        if (IsDisplayTypeParameterToken(pattern))
        {
            if (bindings.TryGetValue(pattern, out var existing))
            {
                return string.Equals(existing, concrete, StringComparison.Ordinal);
            }

            bindings[pattern] = concrete;
            return true;
        }

        if (TryExtractDisplayGenericArgs(pattern, out var pArgs) && TryExtractDisplayGenericArgs(concrete, out var cArgs))
        {
            if (pArgs.Count != cArgs.Count
                || !string.Equals(RemoveGenericArguments(pattern), RemoveGenericArguments(concrete), StringComparison.Ordinal))
            {
                return false;
            }

            for (var i = 0; i < pArgs.Count; i++)
            {
                if (!TryUnifyDisplayArg(pArgs[i], cArgs[i], bindings))
                {
                    return false;
                }
            }

            return true;
        }

        return string.Equals(pattern, concrete, StringComparison.Ordinal);
    }

    private static bool TryMatchOpenDisplayArg(
        string openPattern,
        string concreteActual,
        IReadOnlyDictionary<string, string> bindings)
    {
        openPattern = openPattern.Trim();
        concreteActual = concreteActual.Trim();

        if (openPattern.EndsWith('*') && concreteActual.EndsWith('*'))
        {
            return TryMatchOpenDisplayArg(openPattern[..^1], concreteActual[..^1], bindings);
        }

        if (openPattern.EndsWith(']') && concreteActual.EndsWith(']'))
        {
            var pOpen = openPattern.LastIndexOf('[');
            var aOpen = concreteActual.LastIndexOf('[');
            if (pOpen > 0 && aOpen > 0 && string.Equals(openPattern[pOpen..], concreteActual[aOpen..], StringComparison.Ordinal))
            {
                return TryMatchOpenDisplayArg(openPattern[..pOpen], concreteActual[..aOpen], bindings);
            }

            return false;
        }

        if (IsDisplayTypeParameterToken(openPattern))
        {
            // If bound from the service interface, require exact match to the bound concrete type
            // (never re-classify a bound global-namespace concrete type like "Order" as a wildcard).
            if (bindings.TryGetValue(openPattern, out var bound))
            {
                return string.Equals(bound, concreteActual, StringComparison.Ordinal);
            }

            // An extra unbound implementation type parameter (e.g. U in GenericHandler<T, U>)
            // may be closed to any concrete type in the registration.
            return true;
        }

        if (TryExtractDisplayGenericArgs(openPattern, out var pArgs) && TryExtractDisplayGenericArgs(concreteActual, out var aArgs))
        {
            if (pArgs.Count != aArgs.Count
                || !string.Equals(RemoveGenericArguments(openPattern), RemoveGenericArguments(concreteActual), StringComparison.Ordinal))
            {
                return false;
            }

            for (var i = 0; i < pArgs.Count; i++)
            {
                if (!TryMatchOpenDisplayArg(pArgs[i], aArgs[i], bindings))
                {
                    return false;
                }
            }

            return true;
        }

        return string.Equals(openPattern, concreteActual, StringComparison.Ordinal);
    }

    private static string? ContainingTypeDisplay(string memberDisplayName)
    {
        var normalized = NormalizeDisplayName(memberDisplayName);
        var parameterStart = normalized.IndexOf('(', StringComparison.Ordinal);
        var memberPrefix = parameterStart < 0 ? normalized : normalized[..parameterStart];
        var memberSeparator = memberPrefix.LastIndexOf('.');
        return memberSeparator < 0 ? null : memberPrefix[..memberSeparator];
    }

    private static string WeakestEvidenceTier(IReadOnlyList<StaticDispatchRelationshipEdge> relationships)
    {
        return relationships
            .Select(edge => NormalizeEvidenceTier(edge.EvidenceTier))
            .OrderByDescending(EvidenceTierRank)
            .ThenBy(value => value, StringComparer.Ordinal)
            .FirstOrDefault() ?? EvidenceTiers.Tier4Unknown;
    }

    private static string WeakestEvidenceTier(IEnumerable<string> tiers)
    {
        return tiers
            .Select(NormalizeEvidenceTier)
            .OrderByDescending(EvidenceTierRank)
            .ThenBy(value => value, StringComparer.Ordinal)
            .FirstOrDefault() ?? EvidenceTiers.Tier4Unknown;
    }

    private static bool IsStrongRegistrationEvidence(string evidenceTier)
    {
        return evidenceTier is EvidenceTiers.Tier1Semantic or EvidenceTiers.Tier2Structural;
    }

    private static bool IsMemberOfType(string memberDisplayName, string typeDisplayName, bool requireExactGenericMatch = false)
    {
        var member = NormalizeDisplayName(memberDisplayName);
        var type = NormalizeDisplayName(typeDisplayName);
        if (member.StartsWith($"{type}.", StringComparison.Ordinal))
        {
            return true;
        }

        if (requireExactGenericMatch)
        {
            return false;
        }

        var memberContainingType = ContainingTypeDisplay(member);
        // The registration index has already required exact compiler-backed type-definition IDs.
        // Displays may still differ because relationship members retain <T> while registrations
        // retain their closed type arguments, so compare their display definitions only when
        // the member containing type is not already closed to a distinct type argument.
        return memberContainingType is not null
            && ContainsGenericArguments(memberContainingType)
            && ContainsGenericArguments(type)
            && !LooksClosedGenericTypeDisplay(memberContainingType)
            && string.Equals(
                RemoveGenericArguments(memberContainingType),
                RemoveGenericArguments(type),
                StringComparison.Ordinal);
    }

    private static bool LooksClosedGenericTypeDisplay(string typeDisplay)
    {
        if (!TryExtractDisplayGenericArgs(typeDisplay, out var args))
        {
            return false;
        }

        foreach (var rawArg in args)
        {
            var arg = rawArg.Trim();
            if (arg.Length == 0)
            {
                return false;
            }

            if (arg.Contains('.', StringComparison.Ordinal)
                || arg.Contains('<', StringComparison.Ordinal)
                || arg.Contains('[', StringComparison.Ordinal)
                || arg.Contains('*', StringComparison.Ordinal)
                || IsBuiltInCSharpTypeKeyword(arg))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBuiltInCSharpTypeKeyword(string value) =>
        value is "bool" or "byte" or "sbyte" or "char" or "decimal" or "double" or "float"
            or "int" or "uint" or "nint" or "nuint" or "long" or "ulong" or "short" or "ushort"
            or "object" or "string" or "dynamic";

    private static StaticDispatchCandidateEdge ApplyOpenGenericCandidateQualifiers(StaticDispatchCandidateEdge candidate)
    {
        return candidate with
        {
            State = StaticDispatchCandidateStates.WeakerCandidate,
            EvidenceTier = WeakestEvidenceTier([candidate.EvidenceTier, EvidenceTiers.Tier2Structural]),
            Limitations = candidate.Limitations
                .Append(OpenGenericConstraintLimitation)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToArray()
        };
    }

    private static HashSet<string> BuildClosedCallTargetNodeIds(IReadOnlyList<StaticDispatchCallTarget> calls)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in calls)
        {
            if (TryExtractConstructedTypeTree(call.TargetSymbolId, out var tree)
                && tree is not null
                && !HasTypeVariable(tree))
            {
                result.Add(call.TargetNodeId);
            }
        }

        return result;
    }

    private static Dictionary<string, MatchedDispatchRelationship[]> BuildCallMatchedRelationships(
        IReadOnlyList<StaticDispatchCallTarget> calls,
        IReadOnlyList<StaticDispatchRelationshipEdge> relationships,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        out HashSet<string> matchedCallNodeIds)
    {
        matchedCallNodeIds = new HashSet<string>(StringComparer.Ordinal);
        var byCallNode = new Dictionary<string, List<MatchedDispatchRelationship>>(StringComparer.Ordinal);
        if (calls.Count == 0 || relationships.Count == 0)
        {
            return [];
        }

        foreach (var call in calls)
        {
            if (!nodes.ContainsKey(call.TargetNodeId)
                || string.IsNullOrWhiteSpace(call.TargetSymbolId)
                || string.IsNullOrWhiteSpace(call.TargetContainingSymbolId))
            {
                continue;
            }

            foreach (var relationship in relationships)
            {
                var matchKind = ClassifyCallRelationshipMatch(call, relationship, nodes, out var bindings);
                if (matchKind == GenericCallMatchKind.None)
                {
                    continue;
                }

                matchedCallNodeIds.Add(call.TargetNodeId);
                if (string.Equals(relationship.ToNodeId, call.TargetNodeId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!byCallNode.TryGetValue(call.TargetNodeId, out var list))
                {
                    list = [];
                    byCallNode[call.TargetNodeId] = list;
                }

                list.Add(new MatchedDispatchRelationship(relationship, matchKind, bindings));
            }
        }

        return byCallNode.ToDictionary(
            pair => pair.Key,
            pair => DeduplicateMatchedRelationships(pair.Value).ToArray(),
            StringComparer.Ordinal);
    }

    private static IReadOnlyList<MatchedDispatchRelationship> DeduplicateMatchedRelationships(
        IEnumerable<MatchedDispatchRelationship> matches)
    {
        return matches
            .GroupBy(item => item.Relationship.FromNodeId, StringComparer.Ordinal)
            .Select(group => group
                .OrderBy(item => MatchKindRank(item.MatchKind))
                .ThenBy(item => item.Relationship.EdgeId, StringComparer.Ordinal)
                .First())
            .ToArray();
    }

    private static IEnumerable<MatchedDispatchRelationship> SortMatchedRelationships(
        string abstractionNodeId,
        IEnumerable<MatchedDispatchRelationship> matches,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        IReadOnlyDictionary<RegistrationCompatibilityKey, StaticDispatchRegistrationFact[]> registrationIndex,
        IReadOnlySet<string> closedCallTargetNodeIds)
    {
        var abstraction = nodes[abstractionNodeId];
        return matches
            .OrderBy(item => MatchKindRank(item.MatchKind))
            .ThenBy(item => RegistrationRank(
                CandidateRegistrationKey(
                    abstraction.SourceIndexId,
                    item.Relationship.TargetContainingSymbolId,
                    item.Relationship.SourceContainingSymbolId),
                abstraction,
                nodes[item.Relationship.FromNodeId],
                registrationIndex,
                closedCallTargetNodeIds,
                item.Relationship,
                nodes))
            .ThenBy(item => nodes[item.Relationship.FromNodeId].SourceLabel, StringComparer.Ordinal)
            .ThenBy(item => nodes[item.Relationship.FromNodeId].DisplayName, StringComparer.Ordinal)
            .ThenBy(item => item.Relationship.FilePath, StringComparer.Ordinal)
            .ThenBy(item => item.Relationship.StartLine ?? 0)
            .ThenBy(item => item.Relationship.EdgeId, StringComparer.Ordinal);
    }

    private static int MatchKindRank(GenericCallMatchKind kind) => kind switch
    {
        GenericCallMatchKind.ExactCanonical => 0,
        GenericCallMatchKind.OpenGeneric => 1,
        _ => 2
    };

    private static bool HasClosedDisjointMemberEvidenceForType(
        StaticDispatchRelationshipEdge typeRelationship,
        StaticDispatchCallTarget call,
        IReadOnlyList<StaticDispatchRelationshipEdge> memberRelationships,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes)
    {
        if (string.IsNullOrWhiteSpace(typeRelationship.SourceSymbolId)
            || string.IsNullOrWhiteSpace(call.TargetContainingSymbolId))
        {
            return false;
        }

        var callDeclarationId = EffectiveDeclarationId(call.TargetSymbolId, call.TargetDeclarationSymbolId);
        if (string.IsNullOrWhiteSpace(callDeclarationId))
        {
            return false;
        }

        return memberRelationships.Any(memberRel =>
            nodes.TryGetValue(memberRel.ToNodeId, out var targetNode)
            && string.Equals(targetNode.SourceIndexId, call.SourceIndexId, StringComparison.Ordinal)
            && string.Equals(memberRel.SourceContainingSymbolId, typeRelationship.SourceSymbolId, StringComparison.Ordinal)
            && string.Equals(memberRel.TargetContainingSymbolId, call.TargetContainingSymbolId, StringComparison.Ordinal)
            && string.Equals(EffectiveDeclarationId(memberRel.TargetSymbolId, memberRel.TargetDeclarationSymbolId), callDeclarationId, StringComparison.Ordinal)
            && TryExtractConstructedTypeTree(memberRel.TargetSymbolId, out var relTree)
            && relTree is not null
            && !HasTypeVariable(relTree));
    }

    private static GenericCallMatchKind ClassifyCallRelationshipMatch(
        StaticDispatchCallTarget call,
        StaticDispatchRelationshipEdge relationship,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes) =>
        ClassifyCallRelationshipMatch(call, relationship, nodes, out _);

    private static GenericCallMatchKind ClassifyCallRelationshipMatch(
        StaticDispatchCallTarget call,
        StaticDispatchRelationshipEdge relationship,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        out IReadOnlyDictionary<string, TypePatternNode>? bindings)
    {
        bindings = null;
        if (!nodes.TryGetValue(relationship.ToNodeId, out var relationshipTargetNode)
            || !string.Equals(relationshipTargetNode.SourceIndexId, call.SourceIndexId, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(call.TargetSymbolId)
            || string.IsNullOrWhiteSpace(call.TargetContainingSymbolId)
            || string.IsNullOrWhiteSpace(relationship.TargetSymbolId)
            || string.IsNullOrWhiteSpace(relationship.TargetContainingSymbolId)
            || !string.Equals(call.TargetContainingSymbolId, relationship.TargetContainingSymbolId, StringComparison.Ordinal))
        {
            return GenericCallMatchKind.None;
        }

        if (string.Equals(call.TargetSymbolId, relationship.TargetSymbolId, StringComparison.Ordinal))
        {
            return GenericCallMatchKind.ExactCanonical;
        }

        var callDecl = EffectiveDeclarationId(call.TargetSymbolId, call.TargetDeclarationSymbolId);
        var relDecl = EffectiveDeclarationId(relationship.TargetSymbolId, relationship.TargetDeclarationSymbolId);
        if (string.IsNullOrWhiteSpace(callDecl)
            || !string.Equals(callDecl, relDecl, StringComparison.Ordinal))
        {
            return GenericCallMatchKind.None;
        }

        // Direct open-declaration implementation (e.g., nested type implementing its own enclosing generic interface)
        if (string.IsNullOrWhiteSpace(relationship.TargetDeclarationSymbolId)
            && string.Equals(call.TargetDeclarationSymbolId, relationship.TargetSymbolId, StringComparison.Ordinal)
            && TryExtractConstructedTypeTree(call.TargetSymbolId, out var directCallTree)
            && directCallTree is not null)
        {
            return GenericCallMatchKind.OpenGeneric;
        }

        if (!TryExtractConstructedTypeTree(relationship.TargetSymbolId, out var relTree)
            || relTree is null
            || !HasTypeVariable(relTree)
            || !TryExtractConstructedTypeTree(call.TargetSymbolId, out var callTree)
            || callTree is null)
        {
            return GenericCallMatchKind.None;
        }

        var matchedBindings = new Dictionary<string, TypePatternNode>(StringComparer.Ordinal);
        if (!TryUnifyOneWayNodes(relTree, callTree, matchedBindings))
        {
            return GenericCallMatchKind.None;
        }

        bindings = matchedBindings;
        return GenericCallMatchKind.OpenGeneric;
    }

    private static ProjectedOverrideExpansionResult ExpandProjectedOverridePaths(
        string abstractionNodeId,
        IReadOnlyList<MatchedDispatchRelationship> initialMatches,
        IReadOnlyDictionary<string, StaticDispatchRelationshipEdge[]> overrideRelationshipsByTarget,
        IReadOnlyDictionary<string, StaticDispatchRelationshipEdge[]> overrideRelationshipsByTargetDeclaration,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        int maxOverrideDepth,
        List<StaticDispatchCandidateGap> gaps,
        Func<string, string?> extractorVersionFor)
    {
        var results = new List<MatchedOverrideCandidatePath>();
        var seenBest = new Dictionary<string, GenericCallMatchKind>(StringComparer.Ordinal);
        var frontier = new List<ProjectedOverrideFrame>();
        var unverifiedContinuationKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var match in initialMatches
            .OrderBy(item => MatchKindRank(item.MatchKind))
            .ThenBy(item => nodes[item.Relationship.FromNodeId].SourceLabel, StringComparer.Ordinal)
            .ThenBy(item => nodes[item.Relationship.FromNodeId].DisplayName, StringComparer.Ordinal)
            .ThenBy(item => item.Relationship.EdgeId, StringComparer.Ordinal))
        {
            var candidateNodeId = match.Relationship.FromNodeId;
            if (string.Equals(candidateNodeId, abstractionNodeId, StringComparison.Ordinal))
            {
                continue;
            }

            if (seenBest.TryGetValue(candidateNodeId, out var existing) && MatchKindRank(existing) <= MatchKindRank(match.MatchKind))
            {
                continue;
            }

            seenBest[candidateNodeId] = match.MatchKind;
            var path = new OverrideCandidatePath(candidateNodeId, match.Relationship, [match.Relationship]);
            results.Add(new MatchedOverrideCandidatePath(path, match.MatchKind));
            frontier.Add(new ProjectedOverrideFrame(
                candidateNodeId,
                match.Relationship,
                [match.Relationship],
                [abstractionNodeId, candidateNodeId],
                match.MatchKind,
                match.TypeArgumentBindings));
        }

        var truncatedByDepth = false;
        for (var depth = 2; depth <= maxOverrideDepth && frontier.Count > 0; depth++)
        {
            var next = new List<ProjectedOverrideFrame>();
            foreach (var frame in frontier
                .OrderBy(item => nodes[item.CurrentNodeId].SourceLabel, StringComparer.Ordinal)
                .ThenBy(item => nodes[item.CurrentNodeId].DisplayName, StringComparer.Ordinal)
                .ThenBy(item => item.CurrentNodeId, StringComparer.Ordinal))
            {
                foreach (var childMatch in FindDownstreamOverrides(
                    frame,
                    abstractionNodeId,
                    overrideRelationshipsByTarget,
                    overrideRelationshipsByTargetDeclaration,
                    nodes,
                    gaps,
                    unverifiedContinuationKeys,
                    extractorVersionFor))
                {
                    if (frame.VisitedNodeIds.Contains(childMatch.Relationship.FromNodeId))
                    {
                        continue;
                    }

                    var combinedKind = frame.MatchKind == GenericCallMatchKind.OpenGeneric
                        || childMatch.MatchKind == GenericCallMatchKind.OpenGeneric
                        ? GenericCallMatchKind.OpenGeneric
                        : GenericCallMatchKind.ExactCanonical;
                    var candidateNodeId = childMatch.Relationship.FromNodeId;
                    if (seenBest.TryGetValue(candidateNodeId, out var existing) && MatchKindRank(existing) <= MatchKindRank(combinedKind))
                    {
                        continue;
                    }

                    seenBest[candidateNodeId] = combinedKind;
                    var chain = frame.RelationshipChain.Append(childMatch.Relationship).ToArray();
                    var visited = frame.VisitedNodeIds.Append(candidateNodeId).ToArray();
                    results.Add(new MatchedOverrideCandidatePath(
                        new OverrideCandidatePath(candidateNodeId, childMatch.Relationship, chain),
                        combinedKind));
                    next.Add(new ProjectedOverrideFrame(
                        candidateNodeId,
                        childMatch.Relationship,
                        chain,
                        visited,
                        combinedKind,
                        childMatch.TypeArgumentBindings));
                }
            }

            frontier = next;
        }

        if (frontier.Count > 0)
        {
            foreach (var frame in frontier)
            {
                if (FindDownstreamOverrides(
                    frame,
                    abstractionNodeId,
                    overrideRelationshipsByTarget,
                    overrideRelationshipsByTargetDeclaration,
                    nodes,
                    gaps,
                    unverifiedContinuationKeys,
                    extractorVersionFor).Any(child => !frame.VisitedNodeIds.Contains(child.Relationship.FromNodeId)))
                {
                    truncatedByDepth = true;
                    break;
                }
            }
        }

        return new ProjectedOverrideExpansionResult(results, truncatedByDepth);
    }

    private static IReadOnlyList<MatchedDispatchRelationship> FindDownstreamOverrides(
        ProjectedOverrideFrame frame,
        string abstractionNodeId,
        IReadOnlyDictionary<string, StaticDispatchRelationshipEdge[]> overrideRelationshipsByTarget,
        IReadOnlyDictionary<string, StaticDispatchRelationshipEdge[]> overrideRelationshipsByTargetDeclaration,
        IReadOnlyDictionary<string, StaticDispatchCandidateNode> nodes,
        List<StaticDispatchCandidateGap> gaps,
        HashSet<string> unverifiedContinuationKeys,
        Func<string, string?> extractorVersionFor)
    {
        var matches = new List<MatchedDispatchRelationship>();
        if (overrideRelationshipsByTarget.TryGetValue(frame.CurrentNodeId, out var directChildren))
        {
            foreach (var child in directChildren)
            {
                matches.Add(new MatchedDispatchRelationship(child, frame.MatchKind, frame.TypeArgumentBindings));
            }
        }

        var sourceDeclId = EffectiveDeclarationId(frame.CurrentRelationship.SourceSymbolId, frame.CurrentRelationship.SourceDeclarationSymbolId);
        if (string.IsNullOrWhiteSpace(sourceDeclId)
            || !overrideRelationshipsByTargetDeclaration.TryGetValue(sourceDeclId, out var declarationChildren))
        {
            return matches;
        }

        var indirectChildren = declarationChildren
            .Where(child => !string.Equals(child.ToNodeId, frame.CurrentNodeId, StringComparison.Ordinal)
                && nodes.TryGetValue(child.ToNodeId, out var childTargetNode)
                && string.Equals(childTargetNode.SourceIndexId, nodes[frame.CurrentNodeId].SourceIndexId, StringComparison.Ordinal))
            .ToArray();
        if (indirectChildren.Length == 0)
        {
            return matches;
        }

        if (!TryBuildSubstitutedSourceTypeTree(frame.CurrentRelationship.SourceSymbolId, frame.TypeArgumentBindings, out var substitutedTree)
            || substitutedTree is null)
        {
            var gapKey = $"{abstractionNodeId}:{frame.CurrentNodeId}";
            if (unverifiedContinuationKeys.Add(gapKey))
            {
                var abstractionNode = nodes[abstractionNodeId];
                gaps.Add(CreateContextGap(
                    "GenericCandidateNeedsReview",
                    "open-generic-override-continuation-unverified",
                    $"Downstream override evidence targets `{nodes[frame.CurrentNodeId].DisplayName}`, but generic type-argument substitution could not be uniquely verified for `{abstractionNode.DisplayName}`; deeper override candidates were not inferred.",
                    abstractionNode.SourceIndexId,
                    abstractionNode.SourceLabel,
                    abstractionNodeId,
                    abstractionNode.CommitSha,
                    extractorVersionFor(abstractionNode.SourceIndexId),
                    frame.RelationshipChain.SelectMany(edge => edge.SupportingFactIds)
                        .Concat(indirectChildren.SelectMany(child => child.SupportingFactIds))
                        .Distinct(StringComparer.Ordinal)
                        .ToArray(),
                    frame.CurrentRelationship.FilePath,
                    frame.CurrentRelationship.StartLine,
                    frame.CurrentRelationship.EndLine));
            }

            return matches;
        }

        var substitutedKey = SerializeTypePattern(substitutedTree);
        foreach (var child in indirectChildren)
        {
            if (!TryExtractConstructedTypeTree(child.TargetSymbolId, out var childTargetTree) || childTargetTree is null)
            {
                continue;
            }

            if (!HasTypeVariable(childTargetTree))
            {
                if (string.Equals(SerializeTypePattern(childTargetTree), substitutedKey, StringComparison.Ordinal))
                {
                    matches.Add(new MatchedDispatchRelationship(child, GenericCallMatchKind.OpenGeneric, null));
                }

                continue;
            }

            var childBindings = new Dictionary<string, TypePatternNode>(StringComparer.Ordinal);
            if (TryUnifyOneWayNodes(childTargetTree, substitutedTree, childBindings))
            {
                matches.Add(new MatchedDispatchRelationship(child, GenericCallMatchKind.OpenGeneric, childBindings));
            }
        }

        return matches;
    }

    private static bool TryBuildSubstitutedSourceTypeTree(
        string? sourceMethodSymbolId,
        IReadOnlyDictionary<string, TypePatternNode>? bindings,
        out TypePatternNode? substitutedTree)
    {
        substitutedTree = null;
        if (bindings is null || bindings.Count == 0 || !TryExtractConstructedTypeComponents(sourceMethodSymbolId, out var assemblyKey, out var typeName))
        {
            return false;
        }

        // SourceSymbolId of an open generic class method uses DisplayFormat (e.g. Demo.GenericWorker<T>),
        // whereas constructed target IDs use MetadataName + arity (e.g. Demo.GenericWorker`1<...>).
        if (!TryConvertOpenDisplayTypeToSubstitutedPattern(assemblyKey, typeName, bindings, out substitutedTree)
            || substitutedTree is null)
        {
            return false;
        }

        return !HasTypeVariable(substitutedTree);
    }

    private static bool TryConvertOpenDisplayTypeToSubstitutedPattern(
        string assemblyKey,
        string displayTypeName,
        IReadOnlyDictionary<string, TypePatternNode> bindings,
        out TypePatternNode? tree)
    {
        tree = null;
        var segments = SplitTopLevelSegments(displayTypeName, '.');
        if (segments is null || segments.Count == 0)
        {
            return false;
        }

        var substitutedSegments = new List<string>(segments.Count);
        var cumulativeOrdinal = 0;
        foreach (var segment in segments)
        {
            var open = segment.IndexOf('<');
            if (open < 0)
            {
                substitutedSegments.Add(segment);
                continue;
            }

            if (!segment.EndsWith('>') || open == 0)
            {
                return false;
            }

            var baseName = segment[..open];
            var inner = segment[(open + 1)..^1];
            var rawParams = SplitTopLevelSegments(inner, ',');
            if (rawParams is null || rawParams.Count == 0)
            {
                return false;
            }

            var substitutedArgs = new List<string>(rawParams.Count);
            for (var i = 0; i < rawParams.Count; i++)
            {
                var paramName = rawParams[i].Trim();
                if (!TryResolveTypeParameterBinding(bindings, cumulativeOrdinal++, paramName, out var boundNode) || boundNode is null)
                {
                    return false;
                }

                substitutedArgs.Add(FormatTypePatternAsTypeKey(boundNode));
            }

            substitutedSegments.Add($"{baseName}`{rawParams.Count}<{string.Join(",", substitutedArgs)}>");
        }

        var fullPattern = $"{assemblyKey}:{string.Join(".", substitutedSegments)}";
        return TryParseTypePattern(fullPattern, out tree) && tree is not null;
    }

    private static string FormatTypePatternAsTypeKey(TypePatternNode node)
    {
        if (node.Args.Count == 0)
        {
            return node.Name;
        }

        if (node.Name == "*" && node.Args.Count == 1)
        {
            return $"{FormatTypePatternAsTypeKey(node.Args[0])}*";
        }

        if (node.Name.StartsWith('[') && node.Name.EndsWith(']') && node.Args.Count == 1)
        {
            return $"{FormatTypePatternAsTypeKey(node.Args[0])}{node.Name}";
        }

        if (node.Name == ".")
        {
            return string.Join(".", node.Args.Select(FormatTypePatternAsTypeKey));
        }

        return $"{node.Name}<{string.Join(",", node.Args.Select(FormatTypePatternAsTypeKey))}>";
    }

    private static bool TryResolveTypeParameterBinding(
        IReadOnlyDictionary<string, TypePatternNode> bindings,
        int ordinal,
        string paramName,
        out TypePatternNode? boundNode)
    {
        boundNode = null;
        if (bindings.TryGetValue($"typeParameter:{ordinal}:{paramName}", out boundNode)
            || bindings.TryGetValue($"typeParameter:type:{ordinal}:{paramName}", out boundNode))
        {
            return true;
        }

        // Match owner-qualified typeParameter:{ordinal}:{name}@... or typeParameter:type:{ordinal}:{name}@...
        var plainPrefix = $"typeParameter:{ordinal}:{paramName}@";
        var kindPrefix = $"typeParameter:type:{ordinal}:{paramName}@";
        foreach (var pair in bindings)
        {
            if (pair.Key.StartsWith(plainPrefix, StringComparison.Ordinal)
                || pair.Key.StartsWith(kindPrefix, StringComparison.Ordinal))
            {
                boundNode = pair.Value;
                return true;
            }
        }

        return false;
    }

    private static string? EffectiveDeclarationId(string? symbolId, string? declarationSymbolId) =>
        !string.IsNullOrWhiteSpace(declarationSymbolId) ? declarationSymbolId : symbolId;

    private static bool TryExtractConstructedTypeTree(string? methodSymbolId, out TypePatternNode? tree)
    {
        tree = null;
        if (!TryExtractConstructedTypeComponents(methodSymbolId, out var assemblyKey, out var typeName))
        {
            return false;
        }

        return TryParseTypePattern($"{assemblyKey}:{typeName}", out tree) && tree is not null;
    }

    private static bool TryExtractConstructedTypeComponents(
        string? methodSymbolId,
        out string assemblyKey,
        out string typeName)
    {
        assemblyKey = string.Empty;
        typeName = string.Empty;
        if (string.IsNullOrWhiteSpace(methodSymbolId))
        {
            return false;
        }

        const string prefix = "csharp method v3 ";
        if (!methodSymbolId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = methodSymbolId[prefix.Length..];
        var separator = rest.IndexOf(' ');
        if (separator <= 0)
        {
            return false;
        }

        string containingTypeId;
        try
        {
            containingTypeId = Uri.UnescapeDataString(rest[..separator]);
        }
        catch (UriFormatException)
        {
            return false;
        }

        const string typePrefix = "csharp type ";
        if (!containingTypeId.StartsWith(typePrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var typeRest = containingTypeId[typePrefix.Length..];
        var typeSep = typeRest.IndexOf(' ');
        if (typeSep <= 0)
        {
            return false;
        }

        try
        {
            assemblyKey = Uri.UnescapeDataString(typeRest[..typeSep]);
            typeName = Uri.UnescapeDataString(typeRest[(typeSep + 1)..]);
        }
        catch (UriFormatException)
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(assemblyKey) && !string.IsNullOrWhiteSpace(typeName);
    }

    private static bool TryParseTypePattern(string text, out TypePatternNode? node)
    {
        node = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        text = text.Trim();
        // Parse pointer and array wrappers BEFORE recognizing typeParameter: variables,
        // so typeParameter:0:T[] parses as Array(TypeVar(T)) rather than an unconstrained variable.
        if (text.EndsWith('*'))
        {
            if (!TryParseTypePattern(text[..^1], out var pointed) || pointed is null)
            {
                return false;
            }

            node = new TypePatternNode("*", IsVariable: false, [pointed]);
            return true;
        }

        if (text.EndsWith(']'))
        {
            var openBracket = text.LastIndexOf('[');
            if (openBracket <= 0)
            {
                return false;
            }

            var suffix = text[openBracket..];
            for (var i = 1; i < suffix.Length - 1; i++)
            {
                if (suffix[i] != ',')
                {
                    return false;
                }
            }

            if (!TryParseTypePattern(text[..openBracket], out var elem) || elem is null)
            {
                return false;
            }

            node = new TypePatternNode(suffix, IsVariable: false, [elem]);
            return true;
        }

        if (text.StartsWith("typeParameter:", StringComparison.Ordinal))
        {
            node = new TypePatternNode(text, IsVariable: true, []);
            return true;
        }

        var segments = SplitTopLevelSegments(text, '.');
        if (segments is null || segments.Count == 0)
        {
            return false;
        }

        var parsedSegments = new List<TypePatternNode>(segments.Count);
        foreach (var segment in segments)
        {
            if (!TryParseTypeSegment(segment, out var parsedSegment) || parsedSegment is null)
            {
                return false;
            }

            parsedSegments.Add(parsedSegment);
        }

        node = parsedSegments.Count == 1
            ? parsedSegments[0]
            : new TypePatternNode(".", IsVariable: false, parsedSegments);
        return true;
    }

    private static bool TryParseTypeSegment(string segment, out TypePatternNode? node)
    {
        node = null;
        var open = segment.IndexOf('<');
        if (open < 0)
        {
            if (segment.Contains('>'))
            {
                return false;
            }

            node = new TypePatternNode(segment, IsVariable: false, []);
            return true;
        }

        if (!segment.EndsWith('>') || open == 0)
        {
            return false;
        }

        var head = segment[..open];
        var inner = segment[(open + 1)..^1];
        if (inner.Length == 0)
        {
            node = new TypePatternNode(head + "<>", IsVariable: false, []);
            return true;
        }

        var rawArgs = SplitTopLevelSegments(inner, ',');
        if (rawArgs is null || rawArgs.Count == 0)
        {
            return false;
        }

        var args = new List<TypePatternNode>(rawArgs.Count);
        foreach (var rawArg in rawArgs)
        {
            if (!TryParseTypePattern(rawArg, out var parsedArg) || parsedArg is null)
            {
                return false;
            }

            args.Add(parsedArg);
        }

        node = new TypePatternNode(head, IsVariable: false, args);
        return true;
    }

    private static List<string>? SplitTopLevelSegments(string input, char delimiter)
    {
        var result = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch == '<')
            {
                depth++;
            }
            else if (ch == '>')
            {
                depth--;
                if (depth < 0)
                {
                    return null;
                }
            }
            else if (ch == delimiter && depth == 0)
            {
                result.Add(input[start..i]);
                start = i + 1;
            }
        }

        if (depth != 0)
        {
            return null;
        }

        result.Add(input[start..]);
        return result;
    }

    private static IEnumerable<string> SplitTopLevelGenericArgs(string inner) =>
        SplitTopLevelSegments(inner, ',') ?? [inner];

    private static bool HasTypeVariable(TypePatternNode node) =>
        node.IsVariable || node.Args.Any(HasTypeVariable);

    private static bool TryUnifyOneWayNodes(
        TypePatternNode pattern,
        TypePatternNode target,
        Dictionary<string, TypePatternNode> bindings)
    {
        if (pattern.IsVariable)
        {
            if (bindings.TryGetValue(pattern.Name, out var existing))
            {
                return string.Equals(SerializeTypePattern(existing), SerializeTypePattern(target), StringComparison.Ordinal);
            }

            bindings[pattern.Name] = target;
            return true;
        }

        if (target.IsVariable
            || !string.Equals(pattern.Name, target.Name, StringComparison.Ordinal)
            || pattern.Args.Count != target.Args.Count)
        {
            return false;
        }

        for (var i = 0; i < pattern.Args.Count; i++)
        {
            if (!TryUnifyOneWayNodes(pattern.Args[i], target.Args[i], bindings))
            {
                return false;
            }
        }

        return true;
    }

    private static string SerializeTypePattern(TypePatternNode node)
    {
        if (node.Args.Count == 0)
        {
            return node.Name;
        }

        return $"{node.Name}({string.Join(",", node.Args.Select(SerializeTypePattern))})";
    }

    private static bool ContainsGenericArguments(string value)
    {
        return value.IndexOf('<', StringComparison.Ordinal) >= 0;
    }

    private static string RemoveGenericArguments(string value)
    {
        var result = new StringBuilder(value.Length);
        var depth = 0;
        foreach (var character in value)
        {
            if (character == '<')
            {
                depth++;
                continue;
            }

            if (character == '>' && depth > 0)
            {
                depth--;
                continue;
            }

            if (depth == 0)
            {
                result.Append(character);
            }
        }

        return result.ToString();
    }

    private static string NormalizeDisplayName(string value)
    {
        return value.Trim().Replace("global::", string.Empty, StringComparison.Ordinal);
    }

    private static int RegistrationContextRank(string context)
    {
        return context == StaticDispatchRegistrationContexts.Candidate ? 0 : 1;
    }

    private static string NormalizeEvidenceTier(string tier)
    {
        return tier switch
        {
            EvidenceTiers.Tier1Semantic
                or EvidenceTiers.Tier2Structural
                or EvidenceTiers.Tier3SyntaxOrTextual
                or EvidenceTiers.Tier4Unknown => tier,
            _ => EvidenceTiers.Tier4Unknown
        };
    }

    private static int EvidenceTierRank(string tier)
    {
        return tier switch
        {
            EvidenceTiers.Tier1Semantic => 1,
            EvidenceTiers.Tier2Structural => 2,
            EvidenceTiers.Tier3SyntaxOrTextual => 3,
            EvidenceTiers.Tier4Unknown => 4,
            _ => 5
        };
    }

    private static string Hash(string value, int length)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        var text = Convert.ToHexString(bytes).ToLowerInvariant();
        return text[..Math.Min(length, text.Length)];
    }
}

internal sealed record StaticDispatchCandidateBuildOptions(
    int CandidateLimit = StaticDispatchCandidateBuilder.DefaultCandidateLimit,
    int MaxOverrideDepth = StaticDispatchCandidateBuilder.DefaultMaxOverrideDepth);

internal sealed record StaticDispatchCandidateBuildResult(
    IReadOnlyList<StaticDispatchCandidateEdge> Edges,
    IReadOnlyList<StaticDispatchCandidateGap> Gaps);

internal static class StaticDispatchCandidateStates
{
    public const string SymbolBackedCandidate = nameof(SymbolBackedCandidate);
    public const string WeakerCandidate = nameof(WeakerCandidate);
    public const string CandidateGap = nameof(CandidateGap);
}

internal static class StaticDispatchBridgeKinds
{
    public const string InterfaceMember = "interface-member";
    public const string OverrideMember = "override-member";
}

internal static class StaticDispatchRegistrationContexts
{
    public const string None = "none";
    public const string Candidate = "registration-context-candidate";
}

internal static class StaticDispatchRegistrationShapes
{
    public const string ClosedTypePair = "closed-type-pair";
    public const string OpenGeneric = "open-generic";
    public const string ObservationOnly = "observation-only";
    public const string Unsupported = "unsupported";
}

internal sealed record OverrideCandidatePath(
    string CandidateNodeId,
    StaticDispatchRelationshipEdge LeafRelationship,
    IReadOnlyList<StaticDispatchRelationshipEdge> RelationshipChain);

internal sealed record OverrideCandidatePathResult(
    IReadOnlyList<OverrideCandidatePath> Paths,
    bool TruncatedByDepth);

internal sealed record OverrideTraversalFrame(
    string CurrentNodeId,
    IReadOnlyList<StaticDispatchRelationshipEdge> RelationshipChain,
    IReadOnlyList<string> VisitedNodeIds);

internal readonly record struct RegistrationCompatibilityKey(
    string SourceIndexId,
    string ServiceTypeSymbolId,
    string ImplementationTypeSymbolId);

internal readonly record struct RegistrationServiceDisplayKey(
    string SourceIndexId,
    string ServiceTypeDisplay);

internal sealed record StaticDispatchCandidateNode(
    string NodeId,
    string NodeKind,
    string DisplayName,
    string SourceIndexId,
    string SourceLabel,
    string? CommitSha,
    string? FilePath,
    int? StartLine,
    int? EndLine);

internal sealed record StaticDispatchRelationshipEdge(
    string EdgeId,
    string EdgeKind,
    string? OriginalRelationshipKind,
    string FromNodeId,
    string ToNodeId,
    string EvidenceTier,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> SupportingCombinedEdgeIds,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    string? SourceContainingSymbolId = null,
    string? TargetContainingSymbolId = null,
    string? SourceSymbolId = null,
    string? TargetSymbolId = null,
    string? ExtractorVersion = null,
    string? SourceDeclarationSymbolId = null,
    string? TargetDeclarationSymbolId = null);

internal sealed record StaticDispatchCallTarget(
    string FactId,
    string SourceIndexId,
    string SourceLabel,
    string TargetNodeId,
    string TargetDisplayName,
    string? TargetSymbolId,
    string? TargetContainingSymbolId,
    string EvidenceTier,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    string? CommitSha,
    string? ExtractorVersion,
    string? TargetDeclarationSymbolId = null);

internal enum GenericCallMatchKind
{
    None,
    ExactCanonical,
    OpenGeneric
}

internal sealed record MatchedDispatchRelationship(
    StaticDispatchRelationshipEdge Relationship,
    GenericCallMatchKind MatchKind,
    IReadOnlyDictionary<string, TypePatternNode>? TypeArgumentBindings = null);

internal sealed record ProjectedOverrideFrame(
    string CurrentNodeId,
    StaticDispatchRelationshipEdge CurrentRelationship,
    IReadOnlyList<StaticDispatchRelationshipEdge> RelationshipChain,
    IReadOnlyList<string> VisitedNodeIds,
    GenericCallMatchKind MatchKind,
    IReadOnlyDictionary<string, TypePatternNode>? TypeArgumentBindings);

internal sealed record ProjectedOverrideExpansionResult(
    IReadOnlyList<MatchedOverrideCandidatePath> Paths,
    bool TruncatedByDepth);

internal sealed record MatchedOverrideCandidatePath(
    OverrideCandidatePath Path,
    GenericCallMatchKind MatchKind);

internal sealed record TypePatternNode(
    string Name,
    bool IsVariable,
    IReadOnlyList<TypePatternNode> Args);

internal sealed record StaticDispatchSourceContext(
    string SourceIndexId,
    string SourceLabel,
    string? Language,
    string AnalysisLevel,
    string BuildStatus,
    string? CommitSha,
    string? ScannerVersion);

internal sealed record StaticDispatchRegistrationFact(
    string FactId,
    string SourceIndexId,
    string SourceLabel,
    string ServiceType,
    string ImplementationType,
    string? ServiceTypeSymbolId,
    string? ImplementationTypeSymbolId,
    string RegistrationKind,
    string Shape,
    string EvidenceTier,
    string RuleId,
    string FilePath,
    int StartLine,
    int EndLine,
    string? CommitSha,
    string? ExtractorVersion);

internal sealed record StaticDispatchCandidateEdge(
    string CandidateId,
    string AlgorithmId,
    string State,
    string SourceIndexId,
    string SourceLabel,
    string? CallEdgeId,
    string AbstractionSymbolId,
    string CandidateSymbolId,
    string? CandidateMemberSymbolId,
    string? CandidateTypeSymbolId,
    string? RelationshipKind,
    string BridgeKind,
    string ConsumerEdgeKind,
    string EvidenceTier,
    string RuleId,
    IReadOnlyList<string> SupportingFactIds,
    IReadOnlyList<string> SupportingEdgeIds,
    IReadOnlyList<string> SupportingRelationshipIds,
    IReadOnlyList<string> SupportingRegistrationFactIds,
    string RegistrationContext,
    string? FilePath,
    int? StartLine,
    int? EndLine,
    IReadOnlyList<string> Limitations,
    IReadOnlyList<string> Gaps);

internal sealed record StaticDispatchCandidateGap(
    string GapId,
    string GapKind,
    string State,
    string Message,
    string? SourceIndexId,
    string? SourceLabel,
    string? NodeId,
    string RuleId,
    string EvidenceTier,
    string? FilePath,
    int? StartLine,
    string? Reason,
    string? CommitSha,
    string? ExtractorVersion,
    string? EvidenceScope,
    int? EndLine,
    IReadOnlyList<string> SupportingFactIds,
    int? CandidateCount = null,
    int? CandidateLimit = null,
    int? GroupedEvidenceCount = null,
    int? SupportingFactLimit = null,
    int? CallEvidenceCount = null,
    int? RelationshipEvidenceCount = null,
    int? RegistrationEvidenceCount = null);
