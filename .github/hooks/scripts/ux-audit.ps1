[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [ValidateSet('sessionStart', 'postToolUse', 'sessionEnd')]
    [string]$Mode,
    [string]$PayloadJson
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ux-audit-core.ps1')
$maxAdditionalContextLength = 12000

if ($env:MEDIAMATCH_UX_AUDIT_WORKER -eq '1') {
    '{}'
    exit 0
}

try {
    $rawPayload = if ($PayloadJson) { $PayloadJson } else { [Console]::In.ReadToEnd() }
    $payload = $rawPayload | ConvertFrom-Json -ErrorAction Stop
    $root = if ($payload.cwd) { [IO.Path]::GetFullPath([string]$payload.cwd) } else {
        [IO.Path]::GetFullPath((git rev-parse --show-toplevel 2>$null).Trim())
    }
    $sessionId = [string]$payload.sessionId
    if (-not $sessionId) { throw 'Hook payload did not contain sessionId.' }
    $stateDirectory = Get-SessionStatePath -Root $root -SessionId $sessionId
    New-Item -ItemType Directory -Force -Path $stateDirectory | Out-Null
    $baselinePath = Join-Path $stateDirectory 'baseline.json'
    $statePath = Join-Path $stateDirectory 'state.json'

    if ($Mode -eq 'sessionStart') {
        $baseline = [ordered]@{
            sessionId = $sessionId
            createdAt = [DateTimeOffset]::UtcNow
            head = (& git -C $root rev-parse HEAD 2>$null).Trim()
            dirty = Get-WorkingUiState -Root $root
        }
        $baseline | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $baselinePath -Encoding utf8
        [ordered]@{ recordedFiles = @(); findingsByFile = [ordered]@{}; findings = @() } |
            ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $statePath -Encoding utf8
        '{}'
        exit 0
    }

    $state = if (Test-Path -LiteralPath $statePath -PathType Leaf) {
        Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    } else {
        [pscustomobject]@{ recordedFiles = @(); findings = @() }
    }
    $recorded = [Collections.Generic.List[string]]::new()
    @($state.recordedFiles) | ForEach-Object { $recorded.Add([string]$_) }
    $findings = [Collections.Generic.List[object]]::new()
    @($state.findings) | ForEach-Object { $findings.Add($_) }
    $findingsByFile = [ordered]@{}
    if ($null -ne $state.PSObject.Properties['findingsByFile'] -and
        $null -ne $state.findingsByFile) {
        foreach ($property in $state.findingsByFile.PSObject.Properties) {
            $findingsByFile[$property.Name] = @($property.Value)
        }
    } else {
        foreach ($file in @($findings | ForEach-Object { [string]$_.file } | Sort-Object -Unique)) {
            $findingsByFile[$file] = @($findings | Where-Object { [string]$_.file -eq $file })
        }
    }

    if ($Mode -eq 'postToolUse') {
        $toolName = [string]$payload.toolName
        $isWriteTool = Test-UxWriteTool $toolName
        $isShellTool = $toolName -match '(?i)(^|[.:_-])(powershell|bash|shell|terminal)$'
        $paths = if ($isWriteTool) {
            @(Get-UiPathsFromToolArgs -ToolArgs $payload.toolArgs)
        } else {
            @()
        }
        if ($isShellTool) {
            $baseline = if (Test-Path -LiteralPath $baselinePath -PathType Leaf) {
                Get-Content -LiteralPath $baselinePath -Raw | ConvertFrom-Json
            } else { [pscustomobject]@{ head = ''; dirty = [pscustomobject]@{} } }
            $paths = @(Get-UiFilesChangedSinceBaseline -Root $root -Baseline $baseline)
        }
        $xaml = [Collections.Generic.List[string]]::new()
        foreach ($path in $paths) {
            if (-not (Test-UxPath $path)) { continue }
            $normalized = Get-RelativeUiPath -Root $root -Path $path
            $recorded.Add($normalized)
            if (Test-XamlPath $normalized) { $xaml.Add($normalized) }
        }
        $recorded = [Collections.Generic.List[string]](@($recorded | Sort-Object -Unique))
        if ($xaml.Count -gt 0) {
            $auditedPaths = @($xaml | Sort-Object -Unique)
            $audit = Invoke-UxStaticAudit -Root $root -Files $auditedPaths
            foreach ($path in $auditedPaths) {
                $findingsByFile[$path] = @($audit.findings | Where-Object { [string]$_.file -eq $path })
            }
            $findings = [Collections.Generic.List[object]]::new()
            foreach ($entry in $findingsByFile.GetEnumerator()) {
                foreach ($finding in @($entry.Value)) { $findings.Add($finding) }
            }
        }
        [ordered]@{
            recordedFiles = @($recorded)
            findingsByFile = $findingsByFile
            findings = @($findings)
        } |
            ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $statePath -Encoding utf8
        if (-not $isWriteTool -and -not $isShellTool) {
            '{}'
            exit 0
        }
        $context = if ($findings.Count -eq 0) {
            "UX static audit: no findings in $($xaml.Count) edited XAML file(s)."
        } else {
            "UX static audit: $($findings.Count) blocking finding(s). $($findings | ConvertTo-Json -Depth 6 -Compress)"
        }
        if ($context.Length -gt $maxAdditionalContextLength) {
            $note = "`n[truncated to $maxAdditionalContextLength characters; inspect state.json for the current full set]"
            $context = $context.Substring(0, $maxAdditionalContextLength - $note.Length) + $note
        }
        [ordered]@{ additionalContext = $context } | ConvertTo-Json -Depth 8 -Compress
        exit 0
    }

    $baseline = if (Test-Path -LiteralPath $baselinePath -PathType Leaf) {
        Get-Content -LiteralPath $baselinePath -Raw | ConvertFrom-Json
    } else {
        [pscustomobject]@{ head = (& git -C $root rev-parse HEAD 2>$null).Trim(); dirty = [pscustomobject]@{} }
    }
    $changed = [Collections.Generic.List[string]]::new()
    foreach ($path in $recorded) { $changed.Add($path) }
    foreach ($path in Get-UiFilesChangedSinceBaseline -Root $root -Baseline $baseline) { $changed.Add($path) }
    $changed = [Collections.Generic.List[string]](@($changed | Sort-Object -Unique))
    if ($changed.Count -eq 0) { exit 0 }

    $manifestPath = Join-Path $stateDirectory 'request.json'
    $spawnedPath = Join-Path $stateDirectory 'spawned.marker'
    if (Test-Path -LiteralPath $spawnedPath -PathType Leaf) { exit 0 }
    $manifest = [ordered]@{
        schemaVersion = 1
        sessionId = $sessionId
        root = $root
        baseline = $baseline
        changedFiles = @($changed)
        recordedStaticFindings = @($findings)
    }
    $manifest | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    Set-Content -LiteralPath $spawnedPath -Value ([DateTimeOffset]::UtcNow.ToString('O')) -Encoding utf8
    if ($PSCmdlet.ShouldProcess($ManifestPath, 'Start detached UX reviewer worker')) {
        $pwsh = (Get-Command pwsh -ErrorAction SilentlyContinue)
        if ($null -eq $pwsh) { $pwsh = Get-Command powershell -ErrorAction Stop }
        $worker = Join-Path $PSScriptRoot 'ux-audit-worker.ps1'
        $args = @(
            '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass',
            '-File', "`"$worker`"", '-ManifestPath', "`"$manifestPath`""
        )
        $env:MEDIAMATCH_UX_AUDIT_WORKER = '1'
        Start-Process -FilePath $pwsh.Source -ArgumentList $args -WindowStyle Hidden | Out-Null
        $env:MEDIAMATCH_UX_AUDIT_WORKER = $null
    }
} catch {
    $message = "UX audit hook error (reported, not blocking): $($_.Exception.Message)"
    if ($Mode -eq 'postToolUse' -or $Mode -eq 'sessionStart') {
        [ordered]@{ additionalContext = $message } | ConvertTo-Json -Compress
    } else {
        [Console]::Error.WriteLine($message)
    }
}
exit 0
