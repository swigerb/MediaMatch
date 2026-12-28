[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][string]$Repository,
    [Parameter(Mandatory)][string]$SourceSha,
    [string]$SignerWorkflow,
    [string]$GhPath,
    # GitHub can take a moment to serve a new build record.
    [int]$Attempts = 3,
    [double]$RetrySeconds = 10
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($SourceSha -cnotmatch '^[0-9a-f]{40}$') {
    throw 'SourceSha must be a full lowercase commit SHA.'
}
if ([string]::IsNullOrWhiteSpace($GhPath)) {
    $GhPath = (Get-Command gh -CommandType Application | Select-Object -First 1).Source
}
$files = @(Get-ChildItem -LiteralPath $Directory -File -Force | Sort-Object Name)
if ($files.Count -eq 0) {
    throw "No files to verify in '$Directory'."
}
$policy = @('--repo', $Repository, '--source-digest', $SourceSha, '--deny-self-hosted-runners')
if (-not [string]::IsNullOrWhiteSpace($SignerWorkflow)) {
    $policy += @('--signer-workflow', "$Repository/$SignerWorkflow")
}

# A failed gh call must reach the retry below, whatever the caller prefers.
$PSNativeCommandUseErrorActionPreference = $false
foreach ($file in $files) {
    for ($attempt = 1; ; $attempt++) {
        $output = & $GhPath attestation verify $file.FullName @policy 2>&1
        if ($LASTEXITCODE -eq 0) {
            break
        }
        if ($attempt -ge $Attempts) {
            throw "No valid build record for $($file.Name): $($output -join ' ')"
        }
        Start-Sleep -Milliseconds ($RetrySeconds * 1000)
    }
}
"Verified the build record of $($files.Count) files from commit $SourceSha."
