[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)][string]$UnsignedPackage,
    [Parameter(Mandatory)][string]$SignedPackage,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [Parameter(Mandatory)][string]$QualificationEvidence,
    [Parameter(Mandatory)][ValidateSet('x64', 'arm64')][string]$Architecture,
    [Parameter(Mandatory)][string]$ExpectedPackageName,
    [Parameter(Mandatory)][string]$ExpectedDisplayName,
    [Parameter(Mandatory)][string]$ExpectedPublisher,
    [Parameter(Mandatory)][string]$ExpectedPublisherDisplayName,
    [Parameter(Mandatory)][string]$ExpectedVersion,
    [Parameter(Mandatory)][string]$ExpectedPackageFamilyName,
    [Parameter(Mandatory)][string]$ExpectedUploadPackageSha256,
    [Parameter(Mandatory)][string]$ExpectedUploadSha256,
    [Parameter(Mandatory)][string]$SourceCommit,
    [Parameter(Mandatory)][string]$BuildRun,
    [Parameter(Mandatory)][string]$StoreId,
    [Parameter(Mandatory)][string]$SignToolPath,
    [Parameter(Mandatory)][string]$AppCertPath,
    [Parameter(Mandatory)][string]$DisposableTargetAttestation,
    [Parameter(Mandatory)][string]$TargetId,
    [Parameter(Mandatory)][string]$Confirmation,
    [Parameter(Mandatory)][switch]$AuthorizeDisposableTarget
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
. (Join-Path $PSScriptRoot 'Assert-StoreSignedPackage.ps1')

$requiredConfirmation = 'INSTALL-AND-RUN-WACK ON DISPOSABLE TARGET'
if (-not $AuthorizeDisposableTarget -or $Confirmation -cne $requiredConfirmation) {
    throw "Installation/WACK is blocked. Pass -AuthorizeDisposableTarget and -Confirmation '$requiredConfirmation' only after approving a disposable test target."
}
$machineEnvironment = Get-ItemProperty `
    -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment' `
    -Name MEDIAMATCH_DISPOSABLE_TARGET_ID -ErrorAction Stop
if ([string]$machineEnvironment.MEDIAMATCH_DISPOSABLE_TARGET_ID -cne $TargetId -or
    $env:MEDIAMATCH_DISPOSABLE_TARGET_ID -cne $TargetId) {
    throw 'TargetId does not match the pre-provisioned machine-level disposable-target marker.'
}
if (-not (Test-Path -LiteralPath $DisposableTargetAttestation -PathType Leaf)) {
    throw 'A disposable-target attestation file is required.'
}
$attestationPath = (Resolve-Path -LiteralPath $DisposableTargetAttestation).Path
$attestationRoot = [System.IO.Path]::GetFullPath((Join-Path $env:ProgramData 'MediaMatch\Qualification')).TrimEnd('\') + '\'
if (-not $attestationPath.StartsWith($attestationRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Disposable-target attestation must be provisioned under ProgramData\MediaMatch\Qualification.'
}
$attestation = Get-Content -LiteralPath $DisposableTargetAttestation -Raw | ConvertFrom-Json -ErrorAction Stop
$currentSid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$currentProfile = [System.IO.Path]::GetFullPath($env:USERPROFILE)
if ($attestation.IsDisposable -ne $true -or
    $attestation.TargetId -cne $TargetId -or
    $attestation.AuthorizedUserSid -cne $currentSid -or
    [System.IO.Path]::GetFullPath([string]$attestation.AuthorizedUserProfile) -ine $currentProfile -or
    @($attestation.AuthorizedActions | Where-Object { $_ -in @('Install', 'FirstLaunch', 'Wack') } |
        Sort-Object -Unique).Count -ne 3) {
    throw 'Disposable-target attestation does not authorize this user, target, and all required actions.'
}

$computer = Get-CimInstance -ClassName Win32_ComputerSystem -Property Model
if ([string]$computer.Model -notmatch '(?i)virtual machine|vmware|virtualbox|kvm|qemu|parallels') {
    throw "Target model '$($computer.Model)' is not a recognized virtual machine; refusing installation."
}
$nativeArchitecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
if ($nativeArchitecture -cne $Architecture) {
    throw "Target OS architecture '$nativeArchitecture' does not match requested '$Architecture'."
}
if ($SourceCommit -notmatch '\A[0-9a-fA-F]{40}\z' -or
    $ExpectedUploadPackageSha256 -notmatch '\A[0-9a-fA-F]{64}\z' -or
    $ExpectedUploadSha256 -notmatch '\A[0-9a-fA-F]{64}\z' -or
    $StoreId -notmatch '\A[A-Za-z0-9]{12}\z') {
    throw 'SourceCommit, upload package SHA-256, or StoreId is invalid.'
}
if (-not (Test-Path -LiteralPath $SignToolPath -PathType Leaf) -or
    -not (Test-Path -LiteralPath $AppCertPath -PathType Leaf)) {
    throw 'The Windows SDK SignTool and App Certification Kit appcert.exe are required.'
}
if (-not (Test-Path -LiteralPath $UnsignedPackage -PathType Leaf)) {
    throw "Unsigned package is missing or is not a file: $UnsignedPackage"
}
if (-not (Test-Path -LiteralPath $SignedPackage -PathType Leaf)) {
    throw "Signed package is missing or is not a file: $SignedPackage"
}
$unsignedPath = (Resolve-Path -LiteralPath $UnsignedPackage).Path
$signedPath = (Resolve-Path -LiteralPath $SignedPackage).Path
if ((Get-FileHash -LiteralPath $unsignedPath -Algorithm SHA256).Hash -ine $ExpectedUploadPackageSha256) {
    throw 'Unsigned package hash does not match the exact Store bundle input.'
}
Assert-StoreSignedPackage `
    -UnsignedPackagePath $unsignedPath `
    -SignedPackagePath $signedPath `
    -ExpectedArchitecture $Architecture `
    -ExpectedPackageName $ExpectedPackageName `
    -ExpectedDisplayName $ExpectedDisplayName `
    -ExpectedPublisher $ExpectedPublisher `
    -ExpectedPublisherDisplayName $ExpectedPublisherDisplayName `
    -ExpectedVersion $ExpectedVersion `
    -SignatureVerificationTool $SignToolPath

function Read-PackageManifest {
    param([Parameter(Mandatory)][string]$Path)

    $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $signature = @($archive.Entries | Where-Object { $_.FullName -ceq 'AppxSignature.p7x' })
        if ($signature.Count -ne 1) {
            throw 'The install input must contain exactly one AppxSignature.p7x entry.'
        }
        $entry = $archive.GetEntry('AppxManifest.xml')
        if (-not $entry -or $entry.Length -gt 2MB) {
            throw 'The install input has no bounded AppxManifest.xml.'
        }
        $stream = $entry.Open()
        try {
            $reader = [System.IO.StreamReader]::new($stream, [System.Text.Encoding]::UTF8, $true)
            try {
                $xmlSettings = [System.Xml.XmlReaderSettings]::new()
                $xmlSettings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
                $xmlSettings.XmlResolver = $null
                $xml = [System.Xml.XmlReader]::Create($reader, $xmlSettings)
                try {
                    $manifest = [System.Xml.XmlDocument]::new()
                    $manifest.XmlResolver = $null
                    $manifest.Load($xml)
                    return $manifest
                }
                finally { $xml.Dispose() }
            }
            finally { $reader.Dispose() }
        }
        finally { $stream.Dispose() }
    }
    finally { $archive.Dispose() }
}

$manifest = Read-PackageManifest -Path $signedPath
$identity = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Identity']")
$displayName = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Properties']/*[local-name()='DisplayName']")
$visualElements = $manifest.SelectSingleNode("/*[local-name()='Package']/*[local-name()='Applications']/*[local-name()='Application']/*[local-name()='VisualElements']")
if (-not $identity -or
    $identity.GetAttribute('Name') -cne $ExpectedPackageName -or
    $identity.GetAttribute('Publisher') -cne $ExpectedPublisher -or
    $identity.GetAttribute('Version') -cne $ExpectedVersion -or
    $identity.GetAttribute('ProcessorArchitecture') -cne $Architecture -or
    -not $displayName -or $displayName.InnerText -cne $ExpectedDisplayName -or
    -not $visualElements -or $visualElements.GetAttribute('DisplayName') -cne $ExpectedDisplayName) {
    throw 'Signed package identity, architecture, or exact display name does not match the requested qualification.'
}

$targetEvidencePath = (Resolve-Path -LiteralPath $DisposableTargetAttestation).Path
if (-not (Test-Path -LiteralPath $QualificationEvidence -PathType Leaf)) {
    throw 'Create the qualification evidence manifest with its build/upload identity before running this target.'
}
$qualificationPath = (Resolve-Path -LiteralPath $QualificationEvidence).Path
$evidenceRoot = [System.IO.Path]::GetDirectoryName($qualificationPath)
if ([System.IO.Path]::GetFullPath($EvidenceDirectory) -ine $evidenceRoot) {
    throw 'EvidenceDirectory must be the directory containing QualificationEvidence.'
}
$manifestEvidence = Get-Content -LiteralPath $qualificationPath -Raw | ConvertFrom-Json -ErrorAction Stop
foreach ($field in @('SourceCommit', 'BuildRun', 'StoreId', 'PackageFamilyName', 'PackageVersion', 'UploadSha256', 'Targets')) {
    if ($null -eq $manifestEvidence.$field) {
        throw "Qualification evidence is missing required field: $field"
    }
}
if ($manifestEvidence.SourceCommit -cne $SourceCommit -or
    $manifestEvidence.BuildRun -cne $BuildRun -or
    $manifestEvidence.StoreId -cne $StoreId -or
    $manifestEvidence.PackageFamilyName -cne $ExpectedPackageFamilyName -or
    $manifestEvidence.PackageVersion -cne $ExpectedVersion -or
    $manifestEvidence.UploadSha256 -ine $ExpectedUploadSha256) {
    throw 'Qualification evidence identity does not match the explicit source, build, and reservation.'
}
if ($manifestEvidence.Targets -isnot [System.Array]) {
    throw 'Qualification evidence Targets must be an array.'
}
$targets = @($manifestEvidence.Targets)
if ($targets | Where-Object { $_.Architecture -ceq $Architecture }) {
    throw "Qualification evidence already contains a '$Architecture' target; refusing to overwrite it."
}

$payloadValidator = Join-Path $PSScriptRoot 'Test-StorePayload.ps1'
& $payloadValidator -Package $unsignedPath -Architecture $Architecture `
    -ExpectedPackageName $ExpectedPackageName -ExpectedDisplayName $ExpectedDisplayName `
    -ExpectedPublisher $ExpectedPublisher -ExpectedPublisherDisplayName $ExpectedPublisherDisplayName `
    -ExpectedVersion $ExpectedVersion | Out-Null

$appCertVersion = (Get-Item -LiteralPath $AppCertPath).VersionInfo.FileVersion
$signToolVersion = (Get-Item -LiteralPath $SignToolPath).VersionInfo.FileVersion
if ([string]::IsNullOrWhiteSpace($appCertVersion) -or [string]::IsNullOrWhiteSpace($signToolVersion)) {
    throw 'Unable to capture the Windows SDK SignTool and App Certification Kit versions.'
}
$signedHash = (Get-FileHash -LiteralPath $signedPath -Algorithm SHA256).Hash
$wackPackageName = "$Architecture-wack-input.msix"
$reportName = "$Architecture-wack-report.xml"
$wackPackagePath = Join-Path $evidenceRoot $wackPackageName
$reportPath = Join-Path $evidenceRoot $reportName
foreach ($path in @($wackPackagePath, $reportPath)) {
    if (Test-Path -LiteralPath $path) {
        throw "Evidence output already exists; refusing to overwrite: $path"
    }
}

if (-not $PSCmdlet.ShouldProcess(
        "$TargetId ($currentSid)",
        "Install package, verify first launch, and run WACK for $Architecture")) {
    return
}

$existingPackage = @(Get-AppxPackage -AllUsers -Name $ExpectedPackageName -ErrorAction Stop)
if ($existingPackage.Count -ne 0) {
    throw 'Package identity is already installed for at least one user; refusing to replace or modify it.'
}
$runtime = @(Get-AppxPackage -Name 'Microsoft.WindowsAppRuntime.2' -PackageTypeFilter Framework -ErrorAction Stop |
    Where-Object {
        $_.Architecture -ieq $Architecture -and [version]$_.Version -ge [version]'2.7.2.0' -and
        $_.Publisher -ceq 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US' -and
        $_.SignatureKind -in 'Store', 'System' -and $_.Status -eq 'Ok'
    })
if ($runtime.Count -eq 0) {
    throw "Provision the Microsoft-signed $Architecture Windows App Runtime 2 framework (2.7.2.0 or newer) for the test account before qualification."
}
Copy-Item -LiteralPath $signedPath -Destination $wackPackagePath
if ((Get-FileHash -LiteralPath $wackPackagePath -Algorithm SHA256).Hash -ine $signedHash) {
    throw 'Evidence copy of the signed WACK input does not match the verified source package.'
}
Add-AppxPackage -Path $wackPackagePath -ErrorAction Stop
$installed = Get-AppxPackage -Name $ExpectedPackageName -ErrorAction Stop
if ($installed.PackageFamilyName -cne $ExpectedPackageFamilyName -or
    [string]$installed.Version -cne $ExpectedVersion -or
    [string]$installed.PackageFullName -cnotlike "$ExpectedPackageName`_$ExpectedVersion`_$Architecture`_*") {
    throw 'Installed package identity does not match the exact expected package.'
}

$application = $manifest.SelectSingleNode("//*[local-name()='Application']")
if (-not $application -or [string]::IsNullOrWhiteSpace($application.GetAttribute('Id'))) {
    throw 'The package application entry point is missing.'
}
$executable = [string]$application.GetAttribute('Executable')
$executablePath = Join-Path $installed.InstallLocation $executable
if (-not (Test-Path -LiteralPath $executablePath -PathType Leaf)) {
    throw 'The installed package application executable is missing.'
}
$shellTarget = "shell:AppsFolder\$ExpectedPackageFamilyName!$($application.GetAttribute('Id'))"
Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList $shellTarget
$process = $null
$launchDeadline = [DateTime]::UtcNow.AddSeconds(60)
while (-not $process -and [DateTime]::UtcNow -lt $launchDeadline) {
    $process = Get-Process -Name ([System.IO.Path]::GetFileNameWithoutExtension($executable)) `
        -ErrorAction SilentlyContinue | Where-Object {
            try {
                $_.Path -ieq $executablePath -and -not $_.HasExited -and
                    $_.MainWindowHandle -ne [IntPtr]::Zero -and $_.Responding
            } catch { $false }
        } | Select-Object -First 1
    if (-not $process) { Start-Sleep -Seconds 1 }
}
if (-not $process) {
    throw 'First launch failed: the installed executable did not own a responsive window within 60 seconds.'
}

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class StoreQualificationNativeMethods {
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);
}
'@
[ushort]$processMachine = 0
[ushort]$hostMachine = 0
if (-not [StoreQualificationNativeMethods]::IsWow64Process2(
        $process.Handle, [ref]$processMachine, [ref]$hostMachine)) {
    throw 'Could not verify the launched application process architecture.'
}
$machine = if ($processMachine -eq 0) { $hostMachine } else { $processMachine }
$processArchitecture = switch ($machine) {
    0x8664 { 'x64' }
    0xAA64 { 'arm64' }
    default { "machine-0x$($machine.ToString('X4'))" }
}
if ($processArchitecture -cne $Architecture) {
    throw "Launched application process architecture '$processArchitecture' is not native '$Architecture'."
}
$windowDpi = & "$PSScriptRoot\Test-StoreWindowDpi.ps1" -Process $process -ExecutablePath $executablePath
if ($process.HasExited -or -not $process.CloseMainWindow() -or -not $process.WaitForExit(15000)) {
    throw 'First launch did not close normally; do not start WACK against an unverified application.'
}
if ($process.ExitCode -ne 0) {
    throw "First launch exited with code $($process.ExitCode); refusing WACK promotion."
}

$wackOutput = & $AppCertPath test -packagefullname $installed.PackageFullName `
    -reportoutputpath $reportPath 2>&1
$wackExitCode = $LASTEXITCODE
if (-not (Test-Path -LiteralPath $reportPath -PathType Leaf)) {
    throw "App Certification Kit did not produce its report. Exit code: $wackExitCode. $($wackOutput -join ' ')"
}
$reportHash = (Get-FileHash -LiteralPath $reportPath -Algorithm SHA256).Hash
$reportSummary = & (Join-Path $PSScriptRoot 'Test-StoreWackReport.ps1') `
    -Report $reportPath -ExpectedArchitecture $Architecture `
    -ExpectedPackageName $ExpectedPackageName `
    -ExpectedDisplayName $ExpectedDisplayName `
    -ExpectedPublisher $ExpectedPublisher `
    -ExpectedPublisherDisplayName $ExpectedPublisherDisplayName `
    -ExpectedPackageFullName $installed.PackageFullName `
    -ExpectedVersion $ExpectedVersion `
    -ExpectedSha256 $reportHash -CreateEvidenceFromReport | ConvertFrom-Json -ErrorAction Stop

$targetEvidence = [ordered]@{
    Architecture = $Architecture
    HostArchitecture = $nativeArchitecture
    ProcessArchitecture = $processArchitecture
    PackageFamilyName = $installed.PackageFamilyName
    PackageFullName = $installed.PackageFullName
    PackageVersion = [string]$installed.Version
    UploadPackageSha256 = $ExpectedUploadPackageSha256.ToUpperInvariant()
    WackInputPackage = $wackPackageName
    WackInputPackageSha256 = $signedHash
    InstalledPackageSha256 = $signedHash
    InstallVerified = $true
    FirstLaunchPassed = $true
    WindowDpiAwareness = $windowDpi
    WackVersion = $appCertVersion
    SignToolVersion = $signToolVersion
    WackExitCode = $wackExitCode
    WackReport = $reportName
    WackReportSha256 = $reportHash
    WackOverallResult = $reportSummary.OverallResult
    WackReportVersion = $reportSummary.ReportVersion
    WackPackageName = $reportSummary.PackageName
    WackPackageVersion = $reportSummary.PackageVersion
    WackDisplayName = $reportSummary.DisplayName
    WackPublisherDisplayName = $reportSummary.PublisherDisplayName
    WackPartialRun = $reportSummary.PartialRun
    WackToolsetArchitecture = $reportSummary.ToolsetArchitecture
    WackOperatingSystem = $reportSummary.OperatingSystem
    WackOperatingSystemVersion = $reportSummary.OperatingSystemVersion
    WackReportGenerated = $reportSummary.ReportGenerated
    Checks = $reportSummary.Checks
    Findings = $reportSummary.Findings
}
$manifestEvidence.Targets = @($targets) + @([pscustomobject]$targetEvidence)
$json = ConvertTo-Json -InputObject $manifestEvidence -Depth 12
$stagedEvidencePath = "$qualificationPath.$([Guid]::NewGuid().ToString('N')).pending"
try {
    [System.IO.File]::WriteAllText($stagedEvidencePath, $json, [System.Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $stagedEvidencePath -Destination $qualificationPath -Force
}
finally {
    if (Test-Path -LiteralPath $stagedEvidencePath) {
        Remove-Item -LiteralPath $stagedEvidencePath -Force
    }
}

if ($wackExitCode -ne 0 -or -not $reportSummary.Passing) {
    throw "WACK failed or reported findings (appcert exit code $wackExitCode). Evidence and XML report were saved for review."
}
Write-Output "Qualification evidence updated for $Architecture. WACK report SHA256: $reportHash"
