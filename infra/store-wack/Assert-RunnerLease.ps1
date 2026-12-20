# Install outside the checkout as the runner's admin-owned ACTIONS_RUNNER_HOOK_JOB_STARTED.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
try {
    $lease = Get-Content -LiteralPath (Join-Path $env:ProgramData 'MediaMatch\Qualification\runner-lease.json') -Raw |
        ConvertFrom-Json
    if ($env:GITHUB_WORKFLOW_REF -cne 'swigerb/MediaMatch/.github/workflows/store-qualification.yml@refs/heads/master' -or
        $env:GITHUB_REPOSITORY -cne 'swigerb/MediaMatch' -or $env:GITHUB_REF -cne 'refs/heads/master' -or
        $env:GITHUB_EVENT_NAME -cne 'workflow_dispatch' -or $lease.sha -cnotmatch '\A[0-9a-f]{40}\z' -or
        $lease.sha -cne $env:GITHUB_SHA -or $lease.job -cnotin @('package','x64','arm64','qualify') -or
        $lease.job -cne $env:GITHUB_JOB -or [string]$lease.runId -notmatch '\A[1-9][0-9]*\z' -or
        [string]$lease.runId -cne $env:GITHUB_RUN_ID -or [string]$lease.attempt -notmatch '\A[1-9][0-9]*\z' -or
        [string]$lease.attempt -cne $env:GITHUB_RUN_ATTEMPT) {
        throw 'Job does not match the authorized Store qualification lease.'
    }
} catch {
    [Console]::Error.WriteLine('Store runner refused job before checkout: missing or mismatched lease.')
    exit 1
}
