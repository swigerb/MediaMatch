using namespace System.Management.Automation.Language

BeforeAll {
    $script:repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
    $script:hyperv = Join-Path $script:repo 'infra\ux-runner\hyperv'
    $script:initializer = Join-Path $script:hyperv 'Initialize-UxReviewVmGuest.ps1'
    $script:source = Get-Content -LiteralPath $script:initializer -Raw
    $script:work = Join-Path $script:repo "artifacts\guest-$([guid]::NewGuid())"
    $null = [IO.Directory]::CreateDirectory($script:work)
    . $script:initializer -Phase Machine -RunnerRoot (Join-Path $script:work 'runner')

    function powercfg.exe {
        $script:changes.Add($args[1])
        $script:LASTEXITCODE = if ($args[1] -eq $script:failedSetting) { 9 } else { 0 }
    }

    function winget.exe {
        $script:arguments = $args -join ' '
        $script:LASTEXITCODE = 12
    }

    function Assert-PhaseBoundary {
        param([string]$SourceText)
        $errors = $null
        $ast = [Parser]::ParseInput($SourceText, [ref]$null, [ref]$errors)
        if ($errors.Count) { throw $errors[0] }
        $main = $ast.EndBlock.Statements[-1].Clauses[0].Item2.Statements[0].PipelineElements[0]
        if ($main.GetCommandName() -ne 'Invoke-UxGuestPreparation' -or
            ($main.CommandElements.Extent.Text -join ' ') -ne 'Invoke-UxGuestPreparation -Phase $Phase -OfflineManifest $OfflineManifest') {
            throw 'Invalid phase or offline manifest forwarding at script entry.'
        }
        $entry = $ast.EndBlock.Statements | Where-Object {
            $_ -is [FunctionDefinitionAst] -and $_.Name -eq 'Invoke-UxGuestPreparation'
        }
        $branches = @($entry.Body.EndBlock.Statements | Where-Object {
            $_ -is [IfStatementAst] -and $_.Clauses[0].Item1.Extent.Text -ceq '$Phase -eq ''Machine'''
        })
        if ($branches.Count -ne 2) { throw 'Missing phase guards or dispatch.' }
        foreach ($phaseName in 'Machine', 'User') {
            if ($phaseName -eq 'Machine') {
                $gate = $branches[0].Clauses[0].Item2.Statements
                $condition = '-not $token.Elevated'
                $expected = 'Assert-UxStandardUser'
                $dispatch = $branches[1].Clauses[0].Item2.Statements
            } else {
                $gate = $branches[0].ElseClause.Statements
                $condition = '$token.Elevated'
                $expected = 'Assert-UxStandardUser,Assert-UxUserSid'
                $dispatch = $branches[1].ElseClause.Statements
            }
            if ($gate[0] -isnot [IfStatementAst] -or
                $gate[0].Clauses[0].Item1.Extent.Text -cne $condition -or
                $gate[0].Clauses[0].Item2.Statements[0] -isnot [ThrowStatementAst]) {
                throw "Invalid $phaseName elevation boundary."
            }
            $names = foreach ($statement in $gate) {
                if ($statement -is [PipelineAst]) { $statement.PipelineElements[0].GetCommandName() }
            }
            if (($names -join ',') -ne $expected -or
                $dispatch[0].PipelineElements[0].GetCommandName() -ne "Invoke-Ux${phaseName}Setup") {
                throw "Invalid $phaseName identity or setup call site."
            }
        }
    }
}

AfterAll {
    Remove-Item -LiteralPath $script:work -Recurse -Force
}

Describe 'Guest setup phase boundaries' {
    It 'requires explicit phases and unconditional identity checks inside the real dispatch function' {
        $attributes = (Get-Command $script:initializer).Parameters.Phase.Attributes
        ($attributes | Where-Object { $_ -is [Management.Automation.ParameterAttribute] }).Mandatory | Should -BeTrue
        Assert-PhaseBoundary $script:source
    }

    It 'detects removal of the <Label> guard even with the other phase intact' -ForEach @(
        @{ Label = 'machine elevation'; Text = 'if (-not $token.Elevated)'; Last = $false }
        @{ Label = 'user elevation'; Text = 'if ($token.Elevated)'; Last = $false }
        @{ Label = 'machine administrator SID'; Text = 'Assert-UxStandardUser -Sid'; Last = $false }
        @{ Label = 'user administrator SID'; Text = 'Assert-UxStandardUser -Sid'; Last = $true }
        @{ Label = 'user identity'; Text = 'Assert-UxUserSid -Token'; Last = $false }
    ) {
        $index = if ($Last) { $script:source.LastIndexOf($Text) } else { $script:source.IndexOf($Text) }
        $index | Should -BeGreaterThan -1
        $mutant = $script:source.Remove($index, $script:source.IndexOf("`n", $index) - $index)
        { Assert-PhaseBoundary $mutant } | Should -Throw '*Invalid*'
    }

    It 'rejects a non-exact runner version before any setup' {
        { . $script:initializer -Phase Machine -RunnerVersion '2.339.0-preview' } | Should -Throw '*RunnerVersion*'
    }

    It 'pins the phase-specific catalog including both user installers' {
        ((Get-UxPackageCatalog Machine).Id -join ',') | Should -BeExactly (
            'Microsoft.PowerShell,Git.Git,Microsoft.DotNet.SDK.11,Microsoft.WindowsAppRuntime.2,Actions.Runner')
        ((Get-UxPackageCatalog User).Id -join ',') | Should -BeExactly 'GitHub.Copilot,Microsoft.WinAppCli,WinAppCli.Plugins'
    }
}

Describe 'Guest setup orchestration' {
    BeforeEach {
        $script:identity = [pscustomobject]@{ Sid = 'runner'; Elevated = $false; Groups = @() }
        $script:member = 'admin'
        Mock Assert-UxGuestWorkstation
        Mock Get-LocalUser { [pscustomobject]@{ SID = @{ Value = 'runner' }; Enabled = $true } }
        Mock Get-LocalGroupMember { [pscustomobject]@{ SID = @{ Value = $script:member } } }
        Mock Get-UxToken { $script:identity }
        Mock Assert-UxWinlogon
        Mock Assert-UxRunnerState
        Mock Test-UxWinget { $true }
        Mock Invoke-UxWingetPackage
        Mock Invoke-UxLocalPackage
        Mock Invoke-WebRequest { throw 'Unexpected network request' }
        Mock Invoke-UxMachineSetup
        Mock Invoke-UxUserSetup
    }

    It 'blocks <Scenario> before installation' -ForEach @(
        @{ Scenario = 'unelevated Machine'; Stage = 'Machine'; Elevated = $false; Id = 'admin'; Admin = 'admin'; Message = '*requires an elevated*' }
        @{ Scenario = 'elevated User'; Stage = 'User'; Elevated = $true; Id = 'runner'; Admin = 'admin'; Message = '*without elevation*' }
        @{ Scenario = 'an administrator runner in Machine'; Stage = 'Machine'; Elevated = $true; Id = 'admin'; Admin = 'runner'; Message = '*local Administrators*' }
        @{ Scenario = 'an administrator runner in User'; Stage = 'User'; Elevated = $false; Id = 'runner'; Admin = 'runner'; Message = '*local Administrators*' }
        @{ Scenario = 'a different signed-in user'; Stage = 'User'; Elevated = $false; Id = 'other'; Admin = 'admin'; Message = '*standard local user*' }
    ) {
        $script:identity.Elevated = $Elevated
        $script:identity.Sid = $Id
        $script:member = $Admin
        { Invoke-UxGuestPreparation -Phase $Stage } | Should -Throw $Message
        Should -Invoke Invoke-UxWingetPackage -Times 0
        Should -Invoke Invoke-UxMachineSetup -Times 0
        Should -Invoke Invoke-UxUserSetup -Times 0
    }

    It 'accepts a different elevated administrator for Machine but never runs user setup' {
        $script:identity.Elevated = $true
        $script:identity.Sid = 'admin'
        Mock Invoke-WebRequest {}
        Mock Assert-UxPackageFile
        Invoke-UxGuestPreparation -Phase Machine
        Should -Invoke Invoke-UxWingetPackage -Exactly 3 -ParameterFilter { $Scope -ceq 'machine' }
        Should -Invoke Invoke-UxLocalPackage -Exactly 2 -ParameterFilter {
            $Package.Id -in 'Microsoft.WindowsAppRuntime.2', 'Actions.Runner'
        }
        Should -Invoke Assert-UxPackageFile -Exactly 2
        Should -Invoke Invoke-UxMachineSetup -Exactly 1 -ParameterFilter { $Sid -eq 'runner' }
        Should -Invoke Invoke-UxUserSetup -Times 0
    }

    It 'rejects an administrator group in a filtered user token' {
        $script:identity.Groups = @('S-1-5-32-544')
        { Invoke-UxGuestPreparation -Phase User } | Should -Throw '*standard local user*'
        Should -Invoke Invoke-UxWingetPackage -Times 0
    }

    It 'installs only Copilot and WinApp CLI with user scope before user setup' {
        Invoke-UxGuestPreparation -Phase User
        Should -Invoke Get-LocalGroupMember -Exactly 1 -ParameterFilter { "$SID" -eq 'S-1-5-32-544' }
        foreach ($id in 'GitHub.Copilot', 'Microsoft.WinAppCli') {
            Should -Invoke Invoke-UxWingetPackage -Exactly 1 -ParameterFilter { $Package.Id -eq $id -and $Scope -ceq 'user' }
        }
        Should -Invoke Invoke-UxMachineSetup -Times 0
        Should -Invoke Invoke-UxUserSetup -Exactly 1 -ParameterFilter { -not $Offline }
    }

    It 'performs no setup or download for WhatIf' {
        Invoke-UxGuestPreparation -Phase User -WhatIf
        Should -Invoke Invoke-UxWingetPackage -Times 0
        Should -Invoke Invoke-UxUserSetup -Times 0
        Should -Invoke Invoke-WebRequest -Times 0
    }

    It 'does not fall back automatically when the online source fails' {
        Mock Invoke-UxWingetPackage { throw 'source failure' }
        { Invoke-UxGuestPreparation -Phase User } | Should -Throw '*source failure*'
        Should -Invoke Invoke-UxLocalPackage -Times 0
        Should -Invoke Invoke-UxUserSetup -Times 0
    }

    It 'accepts a complete Machine manifest, including the pinned runner, without WinGet or a download' {
        $script:identity.Sid = 'admin'
        $script:identity.Elevated = $true
        $manifest = Join-Path $script:work 'Machine.sha256'
        $script:hashByFile = @{}
        Get-UxPackageCatalog Machine | ForEach-Object {
            $script:hashByFile[$_.File] = $_.Sha256
            [IO.File]::WriteAllText((Join-Path $script:work $_.File), $_.Id)
            "$($_.Id) $($_.Version) $($_.File) $($_.Sha256)"
        } | Set-Content -LiteralPath $manifest -Encoding Ascii
        Mock Get-FileHash { @{ Hash = $script:hashByFile[[IO.Path]::GetFileName($InputStream.Name)] } }
        Mock Get-AuthenticodeSignature { @{ Status = 'Valid' } }
        Invoke-UxGuestPreparation -Phase Machine -OfflineManifest $manifest
        Should -Invoke Get-FileHash -Exactly 5 -ParameterFilter { $Algorithm -eq 'SHA256' }
        Should -Invoke Invoke-UxLocalPackage -Exactly 5
        Should -Invoke Invoke-UxMachineSetup -Exactly 1
        Should -Invoke Test-UxWinget -Times 0
        Should -Invoke Invoke-UxWingetPackage -Times 0
        Should -Invoke Invoke-WebRequest -Times 0
    }

    Context 'Explicit offline installation' {
        BeforeEach {
            $script:OfflineManifest = Join-Path $script:work 'User.sha256'
            $script:catalog = Get-UxPackageCatalog User
            $script:lines = foreach ($package in $script:catalog) {
                $path = Join-Path $script:work $package.File
                [IO.File]::WriteAllText($path, "test payload for $($package.Id)")
                $package.Sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
                "$($package.Id) $($package.Version) $($package.File) $($package.Sha256)"
            }
            [IO.File]::WriteAllLines($script:OfflineManifest, [string[]]$script:lines)
            Mock Get-UxPackageCatalog { $script:catalog }
            Mock Get-AuthenticodeSignature { @{ Status = 'Valid' } }
        }

        It 'verifies actual staged bytes before installing, holds a read lock and releases it afterward' {
            Mock Invoke-UxLocalPackage {
                $failure = { [IO.File]::WriteAllText($Path, 'changed') } | Should -Throw -PassThru
                $failure.Exception.GetBaseException().HResult | Should -Be 0x80070020 # Sharing violation
            }
            Invoke-UxGuestPreparation -Phase User -OfflineManifest $script:OfflineManifest
            Should -Invoke Invoke-UxLocalPackage -Exactly 3
            Should -Invoke Invoke-UxUserSetup -Exactly 1 -ParameterFilter { $Offline }
            Should -Invoke Test-UxWinget -Times 0
            Should -Invoke Invoke-UxWingetPackage -Times 0
            Should -Invoke Invoke-WebRequest -Times 0
            [IO.File]::WriteAllText((Join-Path $script:work $script:catalog[0].File), 'released')
        }

        It 'rejects <Scenario> without installing earlier verified artifacts' -ForEach @(
            @{ Scenario = 'an unknown package'; Change = 'unknown'; Message = '*unpinned*' }
            @{ Scenario = 'a version substitution'; Change = 'version'; Message = '*unpinned*' }
            @{ Scenario = 'a path traversal'; Change = 'path'; Message = '*unpinned*' }
            @{ Scenario = 'a duplicate'; Change = 'duplicate'; Message = '*duplicate*' }
            @{ Scenario = 'a missing package'; Change = 'missing'; Message = '*missing WinAppCli.Plugins*' }
            @{ Scenario = 'a substituted hash'; Change = 'hash'; Message = '*unpinned*' }
            @{ Scenario = 'a missing file'; Change = 'file'; Message = '*Missing or linked*' }
            @{ Scenario = 'a tampered last archive'; Change = 'tampered'; Message = '*SHA-256 mismatch*WinAppCli.Plugins*' }
            @{ Scenario = 'an invalid signature'; Change = 'signature'; Message = '*Invalid Authenticode*' }
        ) {
            $last = $script:catalog[-1]
            $path = Join-Path $script:work $last.File
            switch ($Change) {
                'unknown' { $script:lines[-1] = $script:lines[-1].Replace($last.Id, 'Unknown') }
                'version' { $script:lines[0] = $script:lines[0].Replace($script:catalog[0].Version, '1.0.0') }
                'path' { $script:lines[-1] = $script:lines[-1].Replace($last.File, "..\$($last.File)") }
                'duplicate' { $script:lines += $script:lines[0] }
                'missing' { $script:lines = $script:lines[0..1] }
                'hash' { $script:lines[-1] = $script:lines[-1].Replace($last.Sha256, ('0' * 64)) }
                'file' { Remove-Item -LiteralPath $path }
                'tampered' { [IO.File]::AppendAllText($path, 'changed') }
                'signature' { Mock Get-AuthenticodeSignature { @{ Status = 'NotTrusted' } } }
            }
            [IO.File]::WriteAllLines($script:OfflineManifest, [string[]]$script:lines)
            { Invoke-UxGuestPreparation -Phase User -OfflineManifest $script:OfflineManifest } | Should -Throw $Message
            Should -Invoke Invoke-UxLocalPackage -Times 0
            Should -Invoke Invoke-UxUserSetup -Times 0
            Should -Invoke Invoke-UxWingetPackage -Times 0
        }

        It 'rejects network, relative, provider and alternate stream paths without touching them' {
            foreach ($path in '\\server\share\manifest', 'User.sha256', 'https://example.invalid/test', 'C:\file:stream') {
                { Read-UxOfflineManifest -Path $path -Packages $script:catalog } | Should -Throw '*fixed local guest drive*'
            }
        }
    }
}

Describe 'Guest setting and installer behavior' {
    It 'treats missing or disabled AutoAdminLogon as safe and never reads a password' {
        $script:key = [pscustomobject]@{ Values = @{} }
        $script:key | Add-Member ScriptMethod GetValueNames { @($this.Values.Keys) }
        $script:key | Add-Member ScriptMethod GetValue {
            param($Name, $Fallback)
            if ($Name -ne 'AutoAdminLogon') { throw 'Unexpected value read.' }
            if ($this.Values.ContainsKey($Name)) { return $this.Values[$Name] }
            return $Fallback
        }
        Mock Get-Item { $script:key } -ParameterFilter { $LiteralPath -like '*\Winlogon' }
        { Assert-UxWinlogon } | Should -Not -Throw
        $script:key.Values.AutoAdminLogon = '0'
        { Assert-UxWinlogon } | Should -Not -Throw
        $script:key.Values.AutoAdminLogon = '1'
        { Assert-UxWinlogon } | Should -Throw '*Disable automatic logon*'
        $script:key.Values = @{ DefaultPassword = $null }
        { Assert-UxWinlogon } | Should -Throw '*plaintext Winlogon DefaultPassword*'
    }

    It 'stops at the first failed powercfg operation (<Setting>)' -ForEach @(
        @{ Setting = 'monitor-timeout-ac'; Count = 1 }
        @{ Setting = 'standby-timeout-ac'; Count = 2 }
        @{ Setting = 'hibernate-timeout-ac'; Count = 3 }
    ) {
        $script:changes = [Collections.Generic.List[string]]::new()
        $script:failedSetting = $Setting
        { Invoke-UxPowerPolicy } | Should -Throw "*$Setting*exit 9*"
        $script:changes.Count | Should -Be $Count
    }

    It 'sends exact identity, source, scope and version to WinGet and propagates failure' {
        $package = (Get-UxPackageCatalog User)[0]
        { Invoke-UxWingetPackage -Package $package -Scope user } | Should -Throw '*GitHub.Copilot*exit 12*'
        $script:arguments | Should -BeLike "install --id GitHub.Copilot --exact --version $($package.Version) --source winget --scope user *"
    }

    It 'runs only fixed installer commands for the staged packages and propagates installation failures' {
        Mock Start-Process { @{ ExitCode = 0 } }
        Mock Add-AppxPackage
        Mock Expand-Archive
        Mock Test-Path { $false } -ParameterFilter { $LiteralPath -like '*MediaMatchUxPlugins' }
        foreach ($package in @((Get-UxPackageCatalog Machine) + (Get-UxPackageCatalog User))) {
            Invoke-UxLocalPackage -Package $package -Path (Join-Path $script:work $package.File)
        }
        Should -Invoke Start-Process -Exactly 5
        Should -Invoke Start-Process -Exactly 2 -ParameterFilter {
            $FilePath -like '*\msiexec.exe' -and $ArgumentList -like '/i "*.msi" /qn /norestart'
        }
        Should -Invoke Add-AppxPackage -Exactly 1 -ParameterFilter { $Path -like '*\winappcli_x64.msix' }
        Should -Invoke Expand-Archive -Exactly 2
        Mock Start-Process { @{ ExitCode = 42 } }
        { Invoke-UxLocalPackage -Package (Get-UxPackageCatalog Machine)[1] -Path 'Git.exe' } |
            Should -Throw '*Git.Git*exit 42*'
    }

    It 'writes HKCU and installs both <Mode> plugins as the user, with a single joined result' -ForEach @(
        @{ Mode = 'marketplace'; OfflineMode = $false }
        @{ Mode = 'local'; OfflineMode = $true }
    ) {
        $script:plugins = [Collections.Generic.List[string]]::new()
        function Invoke-StubCopilot {
            $script:plugins.Add($args[2])
            $script:LASTEXITCODE = 0
        }
        Mock Resolve-UxUserApplication { 'Invoke-StubCopilot' }
        Mock Set-ItemProperty
        $output = Invoke-UxUserSetup -Offline $OfflineMode
        Should -Invoke Set-ItemProperty -Exactly 3 -ParameterFilter { $LiteralPath -eq 'HKCU:\Control Panel\Desktop' }
        $script:plugins.Count | Should -Be 2
        if ($OfflineMode) {
            $script:plugins[0] | Should -BeLike '*\plugins\winui\agent-plugin'
            $script:plugins[1] | Should -BeLike '*\plugins\winapp'
        } else {
            ($script:plugins -join ',') | Should -BeExactly 'winui@awesome-copilot,winappcli@awesome-copilot'
        }
        $output | Should -BeOfType [string]
        ($output -split "`n").Count | Should -Be 3
        $output | Should -Not -Match '-join'
    }
}

Describe 'Host Hyper-V preflight group guard' {
    It 'allows elevated or Hyper-V administrator identities only' {
        $hostScript = Join-Path $script:hyperv 'Invoke-HyperVUxReview.ps1'
        $ast = [Parser]::ParseFile($hostScript, [ref]$null, [ref]$null)
        $guard = $ast.EndBlock.Statements | Where-Object {
            $_ -is [FunctionDefinitionAst] -and $_.Name -eq 'Test-UxAdministrator'
        }
        # Substitute only the two static Windows identity constructors, not the guard logic.
        $body = $guard.Body.EndBlock.Extent.Text
        foreach ($assignment in $guard.Body.EndBlock.Statements[0..1]) {
            $body = $body.Replace($assignment.Right.Extent.Text, ('$mock' + $assignment.Left.VariablePath.UserPath))
        }
        $check = [scriptblock]::Create($body)
        $mockIdentity = [pscustomobject]@{ Groups = @([pscustomobject]@{ Value = 'S-1-5-32-545' }) }
        $mockPrincipal = [pscustomobject]@{ Elevated = $false }
        $mockPrincipal | Add-Member ScriptMethod IsInRole { $this.Elevated }
        { & $check } | Should -Throw '*Hyper-V Administrators*'
        $mockIdentity.Groups[0].Value = 'S-1-5-32-578'
        { & $check } | Should -Not -Throw
        $mockIdentity.Groups = @()
        $mockPrincipal.Elevated = $true
        { & $check } | Should -Not -Throw
    }
}
