$ErrorActionPreference = 'Stop'
$scripts = Split-Path -Parent $PSScriptRoot
$subject = Join-Path $scripts 'Show-FocusedWebFormsPageTraversalSummary.ps1'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('tracemap-page-traversal-summary-' + [Guid]::NewGuid().ToString('N'))
$prior = Join-Path $temp 'review'
$current = Join-Path $prior 'webforms-standalone-review-20260914-000000-fixture'

function Write-Json([string]$Path, [object]$Value, [int]$Depth = 20) {
    [IO.Directory]::CreateDirectory((Split-Path -Parent $Path)) | Out-Null
    [IO.File]::WriteAllText($Path, (($Value | ConvertTo-Json -Depth $Depth) + "`n"), [Text.UTF8Encoding]::new($false))
}

function Write-Application([string]$Root, [string]$InputHash) {
    $applicationPath = Join-Path $Root 'workbench/application-handoff.json'
    Write-Json $applicationPath ([ordered]@{
        schemaVersion = 'webforms-application-handoff.v1'
        provenance = [ordered]@{ inputSha256 = $InputHash }
        pages = @([ordered]@{ pageId = 'page-001'; surfaceId = 'surface-fixture'; filePath = 'Pages/Fixture.aspx' })
    })
    $file = Get-Item -LiteralPath $applicationPath
    $hash = (Get-FileHash -LiteralPath $applicationPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Json (Join-Path $Root 'run-receipt.json') ([ordered]@{
        schemaVersion = 'focused-webforms-review-run-receipt.v1'
        run = [ordered]@{ state = 'completed' }
        stages = [ordered]@{ workbench = [ordered]@{
            state = 'completed'
            artifacts = @([ordered]@{ path = 'workbench/application-handoff.json'; bytes = $file.Length; sha256 = $hash })
        } }
    })
}

try {
    [IO.Directory]::CreateDirectory($temp) | Out-Null
    Write-Application $prior 'prior-input'
    $packetPath = Join-Path $current 'workbench/webforms-modernization.snapshot.json'
    Write-Json $packetPath ([ordered]@{
        schemaVersion = 'webforms-modernization-packet.v1'
        summary = [ordered]@{ truncated = $true }
        eventChains = @(
            [ordered]@{
                surfaceId = 'surface-fixture'
                terminalKind = 'sql-query'
                traversalObservation = [ordered]@{
                    stopState = 'observed-downstream-without-supported-terminal'
                    reachedNodeCount = 4
                    traversedEdgeCount = 3
                    downstreamEdgeCount = 2
                    terminalPathCount = 0
                    truncated = $false
                    callEvidenceState = 'joined-downstream-edge-observed'
                    traversedEdgeKinds = @('projectless-vb-receiver-bridge')
                    traversedRuleIds = @('combined.paths.projectless-vb-receiver-bridge.v1')
                    leafNodeKinds = @('Symbol')
                    leafSurfaceKinds = @('database')
                    leafRuleIds = @('vb.semantic.callgraph.v1')
                    leafReconciliationStates = @('exact-symbol')
                    leafCallEvidenceStates = @('retained-call-edge')
                    leafSourceAvailabilityStates = @('exact-declaration-or-body-evidence-retained')
                    frontierNodeKinds = @('SymbolCandidate')
                    frontierSurfaceKinds = @('database')
                    frontierRuleIds = @('vb.syntax.callgraph.v1')
                    truncationReasons = @()
                    diagnosticShapesTruncated = $true
                }
            },
            [ordered]@{ surfaceId = 'surface-fixture' }
        )
        downstreamBoundaries = @()
        gaps = @(
            [ordered]@{ classification = 'WebFormsModernizationInputLimitReached'; scopeId = 'graph-frontier' },
            [ordered]@{ classification = 'ProjectlessVisualBasicReceiverTargetUnavailable'; scopeId = 'private-node-id' }
        )
    })
    $packetHash = (Get-FileHash -LiteralPath $packetPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Application $current $packetHash

    $output = @(& $subject -ReviewRoot $prior -PriorPageId page-001 -StandaloneReviewRoot $current)
    foreach ($expected in @(
        'pageTraversalSummary=valid', 'chains=2', 'boundaries=0', 'observations=1',
        'reachedNodes=4', 'traversedEdges=3', 'downstreamEdges=2', 'terminalPaths=0',
        'inputLimit.graph-frontier=1',
        'receiverBridgeGap.ProjectlessVisualBasicReceiverTargetUnavailable=1',
        'terminalKind.sql-query=1',
        'stopState.observed-downstream-without-supported-terminal=1',
        'callEvidenceState.joined-downstream-edge-observed=1',
        'traversedEdge.projectless-vb-receiver-bridge=1',
        'traversedRule.combined.paths.projectless-vb-receiver-bridge.v1=1',
        'leafNode.Symbol=1', 'leafSurface.database=1', 'leafRule.vb.semantic.callgraph.v1=1',
        'leafSourceAvailability.exact-declaration-or-body-evidence-retained=1',
        'frontierNode.SymbolCandidate=1', 'frontierSurface.database=1', 'frontierRule.vb.syntax.callgraph.v1=1',
        'diagnosticShapesTruncated=1')) {
        if ($expected -notin $output) { throw "Traversal summary omitted: $expected" }
    }
    if (@($output | Where-Object { $_ -match 'Fixture|surface-fixture' }).Count -gt 0) {
        throw 'Traversal summary disclosed private fixture identities.'
    }

    # Multi-page isolation: receiverBridgeGap must count only the selected surface's gaps, not other pages' gaps.
    $multiPrior = Join-Path $temp 'multi-review'
    $multiCurrent = Join-Path $multiPrior 'webforms-standalone-review-20260914-000001-multi'
    $multiAppPriorPath = Join-Path $multiPrior 'workbench/application-handoff.json'
    Write-Json $multiAppPriorPath ([ordered]@{
        schemaVersion = 'webforms-application-handoff.v1'
        provenance = [ordered]@{ inputSha256 = 'multi-prior' }
        pages = @(
            [ordered]@{ pageId = 'page-001'; surfaceId = 'surface-one'; filePath = 'Pages/One.aspx' },
            [ordered]@{ pageId = 'page-002'; surfaceId = 'surface-two'; filePath = 'Pages/Two.aspx' }
        )
    })
    $multiPriorFile = Get-Item -LiteralPath $multiAppPriorPath
    $multiPriorHash = (Get-FileHash -LiteralPath $multiAppPriorPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Json (Join-Path $multiPrior 'run-receipt.json') ([ordered]@{
        schemaVersion = 'focused-webforms-review-run-receipt.v1'
        run = [ordered]@{ state = 'completed' }
        stages = [ordered]@{ workbench = [ordered]@{
            state = 'completed'
            artifacts = @([ordered]@{ path = 'workbench/application-handoff.json'; bytes = $multiPriorFile.Length; sha256 = $multiPriorHash })
        } }
    })
    $multiPacketPath = Join-Path $multiCurrent 'workbench/webforms-modernization.snapshot.json'
    $seventyChainIds = (@(1..69 | ForEach-Object { ('chain-other-{0:D3}' -f $_) }) + @('chain-one')) -join ';'
    Write-Json $multiPacketPath ([ordered]@{
        schemaVersion = 'webforms-modernization-packet.v1'
        summary = [ordered]@{ truncated = $false }
        eventChains = @(
            [ordered]@{ chainId = 'chain-one'; surfaceId = 'surface-one'; supportingFactIds = @('fact-call-one') },
            [ordered]@{ chainId = 'chain-two'; surfaceId = 'surface-two'; supportingFactIds = @('fact-call-two') }
        )
        downstreamBoundaries = @()
        gaps = @(
            [ordered]@{
                classification = 'ProjectlessVisualBasicReceiverTargetUnavailable'
                scopeId = 'node-shared-70'
                supportingFactIds = @('web:fact-shared-downstream')
                safeMetadata = [ordered]@{ chainIds = $seventyChainIds }
            },
            [ordered]@{
                classification = 'ProjectlessVisualBasicReceiverCreationUnavailable'
                scopeId = 'node-two'
                supportingFactIds = @('web:fact-call-two')
                safeMetadata = [ordered]@{ chainIds = 'chain-two'; surfaceIds = 'surface-two' }
            },
            [ordered]@{
                classification = 'ProjectlessVisualBasicReceiverCreationUnavailable'
                scopeId = 'node-unlinked'
                supportingFactIds = @('web:fact-unrelated')
            },
            [ordered]@{
                classification = 'ProjectlessVisualBasicReceiverTargetAmbiguous'
                scopeId = 'node-truncated-membership'
                supportingFactIds = @('web:fact-truncated-shared')
                safeMetadata = [ordered]@{ chainIds = 'chain-other-001;chain-other-002'; chainIdsTruncated = 'true'; associatedChainCount = '4097' }
            }
        )
    })
    $multiPacketHash = (Get-FileHash -LiteralPath $multiPacketPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $multiAppCurrentPath = Join-Path $multiCurrent 'workbench/application-handoff.json'
    Write-Json $multiAppCurrentPath ([ordered]@{
        schemaVersion = 'webforms-application-handoff.v1'
        provenance = [ordered]@{ inputSha256 = $multiPacketHash }
        pages = @(
            [ordered]@{ pageId = 'page-001'; surfaceId = 'surface-one'; filePath = 'Pages/One.aspx' },
            [ordered]@{ pageId = 'page-002'; surfaceId = 'surface-two'; filePath = 'Pages/Two.aspx' }
        )
    })
    $multiCurrentFile = Get-Item -LiteralPath $multiAppCurrentPath
    $multiCurrentHash = (Get-FileHash -LiteralPath $multiAppCurrentPath -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Json (Join-Path $multiCurrent 'run-receipt.json') ([ordered]@{
        schemaVersion = 'focused-webforms-review-run-receipt.v1'
        run = [ordered]@{ state = 'completed' }
        stages = [ordered]@{ workbench = [ordered]@{
            state = 'completed'
            artifacts = @([ordered]@{ path = 'workbench/application-handoff.json'; bytes = $multiCurrentFile.Length; sha256 = $multiCurrentHash })
        } }
    })
    $multiOutput = @(& $subject -ReviewRoot $multiPrior -PriorPageId page-001 -StandaloneReviewRoot $multiCurrent)
    if ('receiverBridgeGap.ProjectlessVisualBasicReceiverTargetUnavailable=1' -notin $multiOutput) {
        throw 'Multi-page summary omitted selected page receiver gap past 64 chain associations.'
    }
    if (@($multiOutput | Where-Object { $_ -like 'receiverBridgeGap.ProjectlessVisualBasicReceiverCreationUnavailable=*' }).Count -gt 0) {
        throw 'Multi-page summary leaked unrelated page receiver gap counts into selected page output.'
    }
    if ('receiverBridgeAssociationTruncated=true' -notin $multiOutput -or
        'receiverBridgeTruncatedAssociationGap.ProjectlessVisualBasicReceiverTargetAmbiguous=1' -notin $multiOutput) {
        throw 'Multi-page summary silently excluded a receiver gap whose chainIds metadata was marked truncated.'
    }

    Write-Host 'PASS focused Web Forms page traversal summary'
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Recurse -Force }
}
