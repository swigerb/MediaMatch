function Assert-GuestApproval($Approval, $Facts, $Lane, $ReceiptHash, $CopyHash) {
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $arch = if ($Lane -eq 'InstalledArm64') { 'arm64' } else { 'x64' }
    if ($Facts.manufacturer -ne 'Microsoft Corporation' -or $Facts.model -ne 'Virtual Machine' -or
        $Facts.uuid -notmatch '\A[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\z' -or
        $Facts.uuid -eq [guid]::Empty.ToString() -or $Approval.guestUuid -ne $Facts.uuid -or
        $Facts.osArch -ne $arch -or $Facts.shellArch -ne $arch -or $Facts.build -lt 22000 -or
        $Facts.productType -ne 1 -or !$Facts.elevated -or !$Facts.activeSession) {
        throw 'Not the approved native Windows 11 disposable Hyper-V guest/session.'
    }
    if ($Approval.lane -cne $Lane -or $Approval.receiptSha256 -ne $ReceiptHash -or
        $Approval.signedCopySha256 -ne $CopyHash -or [long]$Approval.expiresUnix -le $now -or
        [long]$Approval.expiresUnix -gt ($now + 86400)) {
        throw 'Guest approval is stale or does not bind this lane and these exact inputs.'
    }
}

function Assert-GuestLocalPath([IO.FileSystemInfo]$Item) {
    # A guest can see host-backed shares. Do not send raw WACK evidence there.
    $drive = [IO.DriveInfo]::new([IO.Path]::GetPathRoot($Item.FullName))
    if ($Item.FullName -notmatch '\A[A-Z]:\\' -or $drive.DriveType -ne 'Fixed') {
        throw 'Guest work must be on a private local fixed disk.'
    }
    while ($Item) {
        if ($Item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing redirected guest work.' }
        $Item = if ($Item -is [IO.FileInfo]) { $Item.Directory } else { $Item.Parent }
    }
}

function Get-GuestFacts {
    $os = Get-CimInstance Win32_OperatingSystem
    $computer = Get-CimInstance Win32_ComputerSystem
    $principal = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    @{
        uuid = (Get-CimInstance Win32_ComputerSystemProduct).UUID
        manufacturer = $computer.Manufacturer
        model = $computer.Model
        build = [int]$os.BuildNumber
        productType = $os.ProductType
        shellArch = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
        osArch = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
        elevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        activeSession = [Environment]::UserInteractive -and [Diagnostics.Process]::GetCurrentProcess().SessionId -ne 0
    }
}

function Read-WackResult($Report, $StartedUtc, $Receipt, $ExpectedHash) {
    $file = Get-Item -LiteralPath $Report -ErrorAction Stop
    if ($file.Length -eq 0 -or $file.LastWriteTimeUtc -lt $StartedUtc) { throw 'Empty or stale WACK report.' }
    $inputStream = $file.OpenRead()
    try {
        if ($ExpectedHash) {
            if ((Get-FileHash -InputStream $inputStream).Hash -ne $ExpectedHash) { throw 'WACK report digest mismatch.' }
            $inputStream.Position = 0
        }
        $doc = Read-QualificationXml $inputStream
    }
    finally { $inputStream.Dispose() }
    $reports = @($doc.SelectNodes("//*[local-name()='REPORT']"))
    if ($reports.Count -ne 1) { throw 'Expected one WACK REPORT.' }
    function Get-Field($Node, $Name) {
        $values = @($Node.SelectNodes("@*[local-name()='$Name']|*[local-name()='$Name']"))
        if ($values.Count -gt 1) { throw 'Ambiguous WACK field.' }
        if ($values.Count -eq 1) { return $values[0].get_InnerText().Trim() }
        return ''
    }
    $root = $reports[0]
    if ((Get-Field $root APP_NAME) -cne $Receipt.name -or (Get-Field $root APP_VERSION) -cne $Receipt.version) {
        throw 'WACK report identity/version mismatch.'
    }
    $partial = Get-Field $root PARTIAL_RUN
    $overall = Get-Field $root OVERALL_RESULT
    if ($partial -notin 'TRUE','FALSE' -or !$overall) { throw 'Missing required WACK result fields.' }
    $checks = @(foreach ($test in $root.SelectNodes(".//*[local-name()='TEST']")) {
        $name = Get-Field $test NAME
        if (!$name) { $name = Get-Field $test DESCRIPTION }
        $result = Get-Field $test RESULT
        if (!$name -or !$result) { throw 'Incomplete WACK test entry.' }
        [ordered]@{ name = $name; result = $result; optional = (Get-Field $test OPTIONAL) }
    })
    if (!$checks.Count) { throw 'WACK did not report individual checks.' }
    [ordered]@{
        overall = $overall; partial = $partial; checks = $checks
        allReportedChecksPassed = ($partial -ieq 'FALSE' -and $overall -ceq 'PASS' -and
            @($checks | Where-Object { $_.result -cne 'PASS' }).Count -eq 0)
    }
}

function Invoke-GuestWack($Kit, $Selector, $Target, $Output, $Receipt, $Evidence) {
    $PSNativeCommandUseErrorActionPreference = $false # retain XML/exit code even when appcert reports failures
    $report = Join-Path $Output 'wack.xml'
    if (Test-Path -LiteralPath $report) { throw 'Refusing to reuse a WACK report.' }
    & $Kit.FullName reset *> $null
    if ($LASTEXITCODE -ne 0) { throw 'WACK CLI reset failed.' }
    $started = [DateTime]::UtcNow
    & $Kit.FullName test $Selector $Target -reportoutputpath $report *> $null
    $Evidence.wackExitCode = $LASTEXITCODE
    if (!(Test-Path -LiteralPath $report -PathType Leaf)) { throw 'WACK CLI produced no report.' }
    $Evidence.reportSha256 = (Get-FileHash -LiteralPath $report).Hash
    $Evidence.wack = Read-WackResult $report $started $Receipt $Evidence.reportSha256
    if ($Evidence.wackExitCode -ne 0 -or !$Evidence.wack.allReportedChecksPassed) {
        throw 'WACK findings require review; see private report.'
    }
}

function Test-RetainedQualification($Directory, $Expected, $Receipt, $Arch) {
    $saved = Get-Content -Raw -LiteralPath (Join-Path $Directory 'qualification.json') | ConvertFrom-Json
    foreach ($key in 'schema','lane','sourceSha','buildRunId','runAttempt','packageName','version','expectedFamilyName','receiptSha256','signedCopySha256') {
        if ($saved.$key -cne $Expected[$key]) { throw "Evidence belongs to different inputs: $key." }
    }
    foreach ($key in 'upload','bundle','x64','arm64') {
        if ($saved.sha256.$key -ne $Expected.sha256[$key]) { throw "Evidence digest mismatch: $key." }
    }
    foreach ($architecture in 'x64','arm64') {
        foreach ($file in 'resources.pri','MediaMatch.App.pri') {
            if ($saved.priSha256.$architecture.$file -cne $Expected.priSha256[$architecture][$file]) {
                throw 'Retained PRI inventory differs from the package.'
            }
        }
    }
    $nativeArch = if ($saved.lane -eq 'InstalledArm64') { 'arm64' } else { 'x64' }
    if ($saved.status -cne 'local-observations-only' -or $saved.hostArchitecture -ne $nativeArch -or $saved.guestBuild -lt 22000) {
        throw 'Missing completed observations on the expected Windows guest.'
    }
    if (!$saved.startedUtc -or !$saved.finishedUtc -or [datetimeoffset]$saved.finishedUtc -lt [datetimeoffset]$saved.startedUtc) {
        throw 'Missing or inconsistent guest observation times.'
    }
    if ($saved.lane -ne 'StaticArm64') {
        $fullName = '{0}_{1}_{2}__{3}' -f $Receipt.name,$Receipt.version,$Arch,$Receipt.familyName.Split('_')[-1]
        if ($saved.installed.familyName -cne $Receipt.familyName -or $saved.installed.version -cne $Receipt.version -or
            $saved.installed.architecture -ne $Arch -or $saved.installed.packageFullName -cne $fullName -or
            $saved.process.packageFullName -cne $fullName -or $saved.process.native -isnot [bool] -or
            !$saved.process.native -or $saved.process.architecture -ne $Arch) { throw 'Installed/process observations mismatch.' }
    } elseif ($saved.installed -or $saved.process) { throw 'Static ARM64 evidence cannot claim native coverage.' }
    if ($saved.lane -ne 'InstalledArm64') {
        $report = Join-Path $Directory 'wack.xml'
        if (!$saved.kitVersion -or $null -eq $saved.wackExitCode -or $saved.wackExitCode -ne 0 -or
            $saved.reportSha256 -notmatch '\A[0-9a-f]{64}\z') { throw 'Missing WACK evidence or report digest.' }
        # A transferred file's mtime is not a guest clock. Recheck the exact report
        # captured at invocation, not the timestamp of a reviewer's copy.
        $parsed = Read-WackResult $report ([datetime]::MinValue) $Receipt $saved.reportSha256
        if (!$parsed.allReportedChecksPassed -or
            (ConvertTo-Json $parsed -Depth 6 -Compress) -cne (ConvertTo-Json $saved.wack -Depth 6 -Compress)) {
            throw 'Retained WACK findings differ or are incomplete.'
        }
        $Expected.kitVersion = $saved.kitVersion
        $Expected.reportSha256 = $saved.reportSha256
        $Expected.wack = $parsed
    } elseif ($saved.wack -or (Test-Path -LiteralPath (Join-Path $Directory 'wack.xml'))) {
        throw 'Unexpected WACK claim for native ARM64 observation.'
    }
    $Expected.hostArchitecture = $saved.hostArchitecture
    $Expected.guestBuild = $saved.guestBuild
    $Expected.installed = $saved.installed
    $Expected.process = $saved.process
}

function Get-LaunchedPackageProcess($Installed, $Arch) {
    # Query the running process, not the package manifest or host architecture.
    if (!('MediaMatchQualification.ProcessInfo' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;
namespace MediaMatchQualification {
    public static class ProcessInfo {
        [DllImport("kernel32", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern int GetPackageFullName(IntPtr process, ref uint length, StringBuilder name);
        [DllImport("kernel32", SetLastError = true)]
        public static extern bool IsWow64Process2(IntPtr process, out ushort machine, out ushort nativeMachine);
    }
}
'@
    }
    if (Get-Process -Name 'MediaMatch.App' -ErrorAction SilentlyContinue) { throw 'Expected no running MediaMatch app before activation.' }
    $null = Start-Process -FilePath (Join-Path $env:SystemRoot 'explorer.exe') `
        -ArgumentList ("shell:AppsFolder\{0}!App" -f $Installed.PackageFamilyName)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        foreach ($app in @(Get-Process -Name 'MediaMatch.App' -ErrorAction SilentlyContinue)) {
            try {
                [uint32]$length = 256
                $name = [Text.StringBuilder]::new([int]$length)
                if ([MediaMatchQualification.ProcessInfo]::GetPackageFullName($app.Handle, [ref]$length, $name) -ne 0 -or
                    $name.ToString() -cne $Installed.PackageFullName) { continue }
                [uint16]$machine = 0
                [uint16]$native = 0
                if (![MediaMatchQualification.ProcessInfo]::IsWow64Process2($app.Handle, [ref]$machine, [ref]$native)) {
                    throw 'Cannot measure package process architecture.'
                }
                $expected = if ($Arch -eq 'x64') { 0x8664 } else { 0xAA64 }
                if ($machine -ne 0 -or $native -ne $expected) { throw 'Not a native package process.' }
                return [ordered]@{ packageFullName = $name.ToString(); architecture = $Arch; native = $true }
            } finally { $app.Dispose() }
        }
        Start-Sleep -Milliseconds 250
    } while ($timer.Elapsed.TotalSeconds -lt 30)
    throw 'No running process with the installed package identity was observed.'
}

function Invoke-ApprovedGuestRun($Lane, $Arch, $SignedCopy, $Receipt, $Output, $Evidence) {
    if ((Get-AuthenticodeSignature -LiteralPath $SignedCopy).Status -ne 'Valid') {
        throw 'Install copy is not already trusted; no trust changes are supported.'
    }
    Import-Module Appx -UseWindowsPowerShell -WarningAction SilentlyContinue
    if (@(Get-AppxPackage -AllUsers -Name $Receipt.name).Count -or
        (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'MediaMatch.Desktop')) -or
        (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'MediaMatch')) -or
        (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA "Packages\$($Receipt.familyName)"))) {
        throw 'Existing installation or profile; use a fresh disposable guest. Nothing was removed.'
    }
    if ($Lane -ne 'InstalledArm64') {
        $kit = Get-Item -LiteralPath (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\App Certification Kit\appcert.exe')
        $Evidence.kitVersion = $kit.VersionInfo.ProductVersion
        if (!$Evidence.kitVersion) { throw 'WACK kit version unavailable.' }
    }
    if ($Lane -eq 'StaticArm64') {
        $Evidence.stage = 'arm64-package-path-wack-on-x64'
        Invoke-GuestWack $kit '-appxpackagepath' $SignedCopy $Output $Receipt $Evidence
        return
    }
    $Evidence.stage = 'install'
    Add-AppxPackage -Path $SignedCopy -ErrorAction Stop
    $matches = @(Get-AppxPackage -Name $Receipt.name)
    if ($matches.Count -ne 1 -or $matches[0].PackageFamilyName -cne $Receipt.familyName -or
        $matches[0].Publisher -cne $Receipt.publisher -or [string]$matches[0].Version -cne $Receipt.version -or
        [string]$matches[0].Architecture -ne $Arch -or [string]$matches[0].Status -ne 'Ok') {
        throw 'Installed package identity, architecture or status mismatch.'
    }
    $package = $matches[0]
    $Evidence.installed = [ordered]@{ packageFullName = $package.PackageFullName; familyName = $package.PackageFamilyName
        version = [string]$package.Version; architecture = [string]$package.Architecture }
    if ($Lane -eq 'InstalledX64') {
        $Evidence.stage = 'installed-full-name-wack'
        Invoke-GuestWack $kit '-packagefullname' $package.PackageFullName $Output $Receipt $Evidence
    }
    $Evidence.stage = 'observe-activated-process'
    $Evidence.process = Get-LaunchedPackageProcess $package $Arch
}
