[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$ReviewRoot,
    [Parameter(Mandatory = $true)][ValidatePattern('^page-[0-9]{3,4}$')][string]$PriorPageId,
    [string]$StandaloneReviewRoot = '',
    [switch]$IncludePrivateReceiverIdentities,
    [switch]$IncludeWholeIndexReceiverDiagnostics
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_POWERSHELL_7_REQUIRED' }

function Read-BoundedJson([string]$Path, [long]$MaximumBytes, [string]$ErrorCode) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw $ErrorCode }
    $file = Get-Item -LiteralPath $Path
    if ($file.Length -le 0 -or $file.Length -gt $MaximumBytes) { throw $ErrorCode }
    try { return [IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json -Depth 50 }
    catch { throw $ErrorCode }
}

function Read-ReceiptedApplication([string]$Root) {
    $receipt = Read-BoundedJson (Join-Path $Root 'run-receipt.json') 16MB 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_RECEIPT_UNAVAILABLE'
    if ($receipt.schemaVersion -ne 'focused-webforms-review-run-receipt.v1' -or
        $receipt.run.state -ne 'completed' -or $receipt.stages.workbench.state -ne 'completed') {
        throw 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_RUN_INCOMPLETE'
    }
    $artifact = @($receipt.stages.workbench.artifacts | Where-Object {
        ([string]$_.path).Replace('\', '/').Equals('workbench/application-handoff.json', [StringComparison]::OrdinalIgnoreCase)
    })
    if ($artifact.Count -ne 1) { throw 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_ARTIFACT_NOT_RECEIPTED' }
    $path = Join-Path $Root 'workbench/application-handoff.json'
    $file = Get-Item -LiteralPath $path -ErrorAction Stop
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($file.Length -ne [long]$artifact[0].bytes -or $hash -ne [string]$artifact[0].sha256) {
        throw 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_ARTIFACT_MISMATCH'
    }
    $application = Read-BoundedJson $path 128MB 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_APPLICATION_UNAVAILABLE'
    if ($application.schemaVersion -ne 'webforms-application-handoff.v1') { throw 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_APPLICATION_INVALID' }
    return $application
}

function Sum-Property([object[]]$Items, [string]$Name) {
    $sum = @($Items | ForEach-Object {
        $property = $_.PSObject.Properties[$Name]
        if ($null -ne $property -and $null -ne $property.Value) { [long]$property.Value } else { 0L }
    } | Measure-Object -Sum).Sum
    if ($null -eq $sum) { return 0L }
    return [long]$sum
}

function Property-Value([object]$Value, [string]$Name) {
    if ($null -eq $Value) { return $null }
    $property = $Value.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Write-Groups([string]$Prefix, [object[]]$Values) {
    foreach ($group in @($Values | ForEach-Object { [string]$_ } | Where-Object { $_ -match '^[A-Za-z0-9.-]{1,128}$' } | Group-Object | Sort-Object Name)) {
        Write-Output "$Prefix.$($group.Name)=$($group.Count)"
    }
}

$root = [IO.Path]::GetFullPath($ReviewRoot).TrimEnd('\', '/')
if (!$StandaloneReviewRoot) {
    $selected = @(Get-ChildItem -LiteralPath $root -Directory -Filter 'webforms-standalone-review-*' |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'run-receipt.json') -PathType Leaf } |
        Sort-Object LastWriteTimeUtc, FullName -Descending | Select-Object -First 1)
    if ($selected.Count -ne 1) { throw 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_STANDALONE_REVIEW_UNAVAILABLE' }
    $StandaloneReviewRoot = $selected[0].FullName
}
$standalone = [IO.Path]::GetFullPath($StandaloneReviewRoot).TrimEnd('\', '/')
$priorApplication = Read-ReceiptedApplication $root
$currentApplication = Read-ReceiptedApplication $standalone
$priorPage = @($priorApplication.pages | Where-Object { $_.pageId -eq $PriorPageId })
if ($priorPage.Count -ne 1) { throw 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_PRIOR_PAGE_UNAVAILABLE' }
$priorRoute = [string]$priorPage[0].filePath
$currentPage = @($currentApplication.pages | Where-Object {
    ([string]$_.filePath).Replace('\', '/').Equals($priorRoute.Replace('\', '/'), [StringComparison]::OrdinalIgnoreCase)
})
if ($currentPage.Count -ne 1) { throw 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_ROUTE_MATCH_UNAVAILABLE' }

$snapshotPath = Join-Path $standalone 'workbench/webforms-modernization.snapshot.json'
$snapshotFile = Get-Item -LiteralPath $snapshotPath -ErrorAction Stop
$snapshotHash = (Get-FileHash -LiteralPath $snapshotPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($snapshotHash -ne [string]$currentApplication.provenance.inputSha256) {
    throw 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_PACKET_MISMATCH'
}
$packet = Read-BoundedJson $snapshotPath 512MB 'WEBFORMS_PAGE_TRAVERSAL_SUMMARY_PACKET_UNAVAILABLE'
$surfaceId = [string]$currentPage[0].surfaceId
$chains = @($packet.eventChains | Where-Object { [string]$_.surfaceId -eq $surfaceId })
$boundaries = @($packet.downstreamBoundaries | Where-Object { [string]$_.surfaceId -eq $surfaceId })
$observations = @($chains | ForEach-Object { Property-Value $_ 'traversalObservation' } | Where-Object { $null -ne $_ })
$inputLimits = @($packet.gaps | Where-Object {
    [string](Property-Value $_ 'classification') -eq 'WebFormsModernizationInputLimitReached'
} | ForEach-Object { Property-Value $_ 'scopeId' })
$selectedPageIdentity = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
if ($surfaceId) { [void]$selectedPageIdentity.Add($surfaceId) }
foreach ($chain in $chains) {
    foreach ($prop in @('chainId', 'bindingFactId', 'handlerId', 'handlerFactId', 'legacyPathId')) {
        $val = [string](Property-Value $chain $prop)
        if ($val) { [void]$selectedPageIdentity.Add($val) }
    }
    foreach ($arrProp in @('supportingFactIds', 'supportingEdgeIds')) {
        foreach ($val in @(Property-Value $chain $arrProp)) {
            if ($null -ne $val -and [string]$val) { [void]$selectedPageIdentity.Add([string]$val) }
        }
    }
    foreach ($callItem in @(Property-Value $chain 'callEvidence')) {
        $cid = [string](Property-Value $callItem 'callEvidenceId')
        if ($cid) { [void]$selectedPageIdentity.Add($cid) }
    }
}
foreach ($boundary in $boundaries) {
    foreach ($prop in @('boundaryId', 'chainId', 'handlerId', 'terminalEvidenceId')) {
        $val = [string](Property-Value $boundary $prop)
        if ($val) { [void]$selectedPageIdentity.Add($val) }
    }
    foreach ($arrProp in @('supportingFactIds', 'supportingEdgeIds')) {
        foreach ($val in @(Property-Value $boundary $arrProp)) {
            if ($null -ne $val -and [string]$val) { [void]$selectedPageIdentity.Add([string]$val) }
        }
    }
}
$singlePageFallbackAllowed = @($currentApplication.pages).Count -le 1
$receiverBridgeGapList = [Collections.Generic.List[string]]::new()
$truncatedReceiverBridgeGapList = [Collections.Generic.List[string]]::new()
foreach ($gap in @($packet.gaps)) {
    $classification = [string](Property-Value $gap 'classification')
    if ($classification -notmatch '^ProjectlessVisualBasic(Implicit)?Receiver[A-Za-z]+$') { continue }
    $gapMeta = Property-Value $gap 'safeMetadata'
    $gapSurfaceIds = if ($null -ne $gapMeta) { [string](Property-Value $gapMeta 'surfaceIds') } else { '' }
    $surfaceIdsTruncated = $null -ne $gapMeta -and ([string](Property-Value $gapMeta 'surfaceIdsTruncated')) -eq 'true'
    $gapChainIds = if ($null -ne $gapMeta) { [string](Property-Value $gapMeta 'chainIds') } else { '' }
    $chainIdsTruncated = $null -ne $gapMeta -and ([string](Property-Value $gapMeta 'chainIdsTruncated')) -eq 'true'

    if ($gapSurfaceIds -and @($gapSurfaceIds -split ';' | Where-Object { $_ -and $selectedPageIdentity.Contains([string]$_) }).Count -gt 0) {
        $receiverBridgeGapList.Add($classification)
        continue
    }
    if ($gapChainIds -and @($gapChainIds -split ';' | Where-Object { $_ -and $selectedPageIdentity.Contains([string]$_) }).Count -gt 0) {
        $receiverBridgeGapList.Add($classification)
        continue
    }
    if (($gapSurfaceIds -and !$surfaceIdsTruncated) -or ($gapChainIds -and !$chainIdsTruncated)) {
        continue
    }

    $scopeId = [string](Property-Value $gap 'scopeId')
    if ($scopeId -and $selectedPageIdentity.Contains($scopeId)) {
        $receiverBridgeGapList.Add($classification)
        continue
    }
    $supportIds = @(Property-Value $gap 'supportingFactIds' | Where-Object { $null -ne $_ -and [string]$_ })
    $matchedSupport = $false
    foreach ($rawId in $supportIds) {
        $idText = [string]$rawId
        if ($selectedPageIdentity.Contains($idText)) { $matchedSupport = $true; break }
        $colon = $idText.IndexOf(':')
        if ($colon -ge 0 -and $selectedPageIdentity.Contains($idText.Substring($colon + 1))) { $matchedSupport = $true; break }
    }
    if ($matchedSupport) {
        $receiverBridgeGapList.Add($classification)
        continue
    }
    if ($surfaceIdsTruncated -or $chainIdsTruncated) {
        $truncatedReceiverBridgeGapList.Add($classification)
        continue
    }
    if ($supportIds.Count -eq 0 -and $singlePageFallbackAllowed) {
        $receiverBridgeGapList.Add($classification)
    }
}
$receiverBridgeGaps = @($receiverBridgeGapList)
$truncatedReceiverBridgeGaps = @($truncatedReceiverBridgeGapList)

Write-Output 'pageTraversalSummary=valid'
Write-Output "priorPageId=$PriorPageId"
Write-Output "currentPageId=$([string]$currentPage[0].pageId)"
Write-Output "packetSha256=$snapshotHash"
Write-Output "packetBytes=$($snapshotFile.Length)"
Write-Output "packetTruncated=$([bool]$packet.summary.truncated)"
Write-Output "chains=$($chains.Count)"
Write-Output "boundaries=$($boundaries.Count)"
Write-Output "observations=$($observations.Count)"
Write-Output "reachedNodes=$(Sum-Property $observations 'reachedNodeCount')"
Write-Output "traversedEdges=$(Sum-Property $observations 'traversedEdgeCount')"
Write-Output "downstreamEdges=$(Sum-Property $observations 'downstreamEdgeCount')"
Write-Output "terminalPaths=$(Sum-Property $observations 'terminalPathCount')"
Write-Output "truncatedObservations=$(@($observations | Where-Object { [bool](Property-Value $_ 'truncated') }).Count)"
Write-Groups 'inputLimit' $inputLimits
Write-Groups 'receiverBridgeGap' $receiverBridgeGaps
if ($truncatedReceiverBridgeGaps.Count -gt 0) {
    Write-Output 'receiverBridgeAssociationTruncated=true'
    Write-Groups 'receiverBridgeTruncatedAssociationGap' $truncatedReceiverBridgeGaps
}
Write-Groups 'terminalKind' @($chains | ForEach-Object { Property-Value $_ 'terminalKind' })
Write-Groups 'stopState' @($observations | ForEach-Object { Property-Value $_ 'stopState' })
Write-Groups 'callEvidenceState' @($observations | ForEach-Object { Property-Value $_ 'callEvidenceState' })
Write-Groups 'traversedEdge' @($observations | ForEach-Object { @(Property-Value $_ 'traversedEdgeKinds') })
Write-Groups 'traversedRule' @($observations | ForEach-Object { @(Property-Value $_ 'traversedRuleIds') })
Write-Groups 'leafNode' @($observations | ForEach-Object { @(Property-Value $_ 'leafNodeKinds') })
Write-Groups 'leafSurface' @($observations | ForEach-Object { @(Property-Value $_ 'leafSurfaceKinds') })
Write-Groups 'leafRule' @($observations | ForEach-Object { @(Property-Value $_ 'leafRuleIds') })
Write-Groups 'leafReconciliation' @($observations | ForEach-Object { @(Property-Value $_ 'leafReconciliationStates') })
Write-Groups 'leafCallEvidence' @($observations | ForEach-Object { @(Property-Value $_ 'leafCallEvidenceStates') })
Write-Groups 'leafSourceAvailability' @($observations | ForEach-Object { @(Property-Value $_ 'leafSourceAvailabilityStates') })
Write-Groups 'frontierNode' @($observations | ForEach-Object { @(Property-Value $_ 'frontierNodeKinds') })
Write-Groups 'frontierSurface' @($observations | ForEach-Object { @(Property-Value $_ 'frontierSurfaceKinds') })
Write-Groups 'frontierRule' @($observations | ForEach-Object { @(Property-Value $_ 'frontierRuleIds') })
Write-Groups 'truncationReason' @($observations | ForEach-Object { @(Property-Value $_ 'truncationReasons') })
Write-Output "diagnosticShapesTruncated=$(@($observations | Where-Object { [bool](Property-Value $_ 'diagnosticShapesTruncated') }).Count)"

$combinedIndex = Join-Path $root 'combined/index.sqlite'
if (Test-Path -LiteralPath $combinedIndex -PathType Leaf) {
    $project = Join-Path $PSScriptRoot 'diagnostics/RawWebFormsEvidence/RawWebFormsEvidence.csproj'
    dotnet build $project -c Release --nologo -v quiet | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'WEBFORMS_PAGE_TRAVERSAL_RECEIVER_AUDIT_BUILD_FAILED' }
    $dll = Join-Path $PSScriptRoot 'diagnostics/RawWebFormsEvidence/bin/Release/net10.0/RawWebFormsEvidence.dll'
    $auditArguments = @('--vb-receiver-bridge-audit', $combinedIndex, $snapshotPath, $surfaceId)
    if ($IncludePrivateReceiverIdentities) { $auditArguments += '--include-private-identities' }
    if ($IncludeWholeIndexReceiverDiagnostics) { $auditArguments += '--include-whole-index-diagnostics' }
    dotnet $dll @auditArguments
    if ($LASTEXITCODE -ne 0) { throw 'WEBFORMS_PAGE_TRAVERSAL_RECEIVER_AUDIT_FAILED' }
}
