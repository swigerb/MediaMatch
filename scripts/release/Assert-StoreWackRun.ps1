[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('\A[A-Za-z0-9._-]+/[A-Za-z0-9._-]+\z')][string]$Repository,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-f]{40}\z')][string]$SourceSha,
    [Parameter(Mandatory)][ValidatePattern('\A[1-9][0-9]*\z')][string]$RunId,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$UploadSha256
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Read-Api([string]$Path) {
    $json = & gh api --hostname github.com "repos/$Repository/$Path"
    if ($LASTEXITCODE -ne 0) { throw "GitHub could not verify $Path." }
    return ($json -join "`n" | ConvertFrom-Json -ErrorAction Stop)
}

$tip = Read-Api 'git/ref/heads/master'
if ($tip.object.sha -cne $SourceSha) { throw 'Qualification is not for the current integrated master.' }
$workflow = Read-Api 'actions/workflows/store-qualification.yml'
$run = Read-Api "actions/runs/$RunId"
if ([string]$run.id -cne $RunId -or $run.workflow_id -ne $workflow.id -or
    $run.path -cne '.github/workflows/store-qualification.yml' -or
    $run.repository.full_name -ine $Repository -or $run.head_repository.full_name -ine $Repository -or
    $run.event -cne 'workflow_dispatch' -or $run.head_branch -cne 'master' -or
    $run.head_sha -cne $SourceSha -or $run.status -cne 'completed' -or $run.conclusion -cne 'success' -or
    [string]$run.run_attempt -notmatch '\A[1-9][0-9]*\z') {
    throw 'Require a successful integrated Store qualification workflow run on the exact release SHA.'
}
$attempt = $run.run_attempt
$page = Read-Api "actions/runs/$RunId/attempts/$attempt/jobs?per_page=100"
if ($page.total_count -ne @($page.jobs).Count) { throw 'Incomplete WACK job history.' }
$required = [ordered]@{
    'Build integrated Store upload' = 'Build once and pin upload and build evidence'
    'Installed WACK x64' = 'Install, launch and run WACK'
    'Installed WACK arm64' = 'Install, launch and run WACK'
    "Qualify Store upload $($UploadSha256.ToUpperInvariant())" = 'Verify both native reports and promote the tested bytes'
}
foreach ($name in $required.Keys) {
    $job = @($page.jobs | Where-Object name -CEQ $name)
    if ($job.Count -ne 1 -or $job[0].status -cne 'completed' -or $job[0].conclusion -cne 'success') {
        throw "Missing or unsuccessful exact-build qualification job: $name."
    }
    $step = @($job[0].steps | Where-Object name -CEQ $required[$name])
    if ($step.Count -ne 1 -or $step[0].status -cne 'completed' -or $step[0].conclusion -cne 'success') {
        throw "Required qualification step did not execute successfully: $($required[$name])."
    }
}
Write-Output "Verified Store WACK run $RunId attempt $attempt for $SourceSha and upload $UploadSha256."
