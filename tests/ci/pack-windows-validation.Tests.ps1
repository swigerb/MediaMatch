Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'pack-windows package validation' {
    BeforeAll {
        $script:RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $script:PackScriptPath =
            Join-Path $script:RepoRoot 'scripts/release/pack-windows.ps1'
        $tokens = $null
        $errors = $null
        $script:PackAst = [Management.Automation.Language.Parser]::ParseFile(
            $script:PackScriptPath,
            [ref]$tokens,
            [ref]$errors)
        if ($errors.Count -ne 0) {
            throw "Unable to parse pack-windows.ps1: $($errors -join '; ')"
        }

        $functionNames = @(
            'Get-VelopackChannel',
            'Assert-NoLeftoverFrameworkFiles',
            'Assert-NoUnusedWindowsAppSdkFiles',
            'Assert-VelopackPackageChannel',
            'Write-ReleaseProvenance'
        )
        $functionText = @(
            $script:PackAst.FindAll({
                param($node)
                $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
                    $node.Name -in $functionNames
            }, $true) |
                Sort-Object { $_.Extent.StartOffset } |
                ForEach-Object { $_.Extent.Text }
        ) -join "`n`n"
        . ([scriptblock]::Create($functionText))
        $script:ProvenanceFunctionText = $script:PackAst.Find({
            param($node)
            $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
                $node.Name -eq 'Write-ReleaseProvenance'
        }, $true).Extent.Text

        Add-Type -AssemblyName System.IO.Compression.FileSystem
    }

    BeforeEach {
        $script:PackagePath =
            Join-Path $env:TEMP "MediaMatch-tests/package-$([guid]::NewGuid()).nupkg"
    }

    AfterEach {
        if (Test-Path -LiteralPath $script:PackagePath) {
            Remove-Item -LiteralPath $script:PackagePath -Force
        }
    }

    It 'rejects <Name>' -ForEach @(
        @{ Name = 'DirectML.dll' }
        @{ Name = 'onnxruntime.dll' }
        @{ Name = 'Microsoft.Windows.AI.dll' }
        @{ Name = 'Microsoft.Windows.Search.Projection.dll' }
        @{ Name = 'Microsoft.Windows.Widgets.dll' }
    ) {
        New-Item -Path (Join-Path $TestDrive "payload/$Name") -ItemType File -Force | Out-Null
        { Assert-NoUnusedWindowsAppSdkFiles -Directory (Join-Path $TestDrive 'payload') } |
            Should -Throw "*$Name*"
    }

    It 'accepts the Windows App SDK files that the app uses' {
        foreach ($name in 'Microsoft.ui.xaml.dll', 'Microsoft.Windows.SDK.NET.dll',
            'Microsoft.Windows.ApplicationModel.Resources.dll', 'Microsoft.WindowsAppRuntime.dll') {
            New-Item -Path (Join-Path $TestDrive "used/$name") -ItemType File -Force | Out-Null
        }
        { Assert-NoUnusedWindowsAppSdkFiles -Directory (Join-Path $TestDrive 'used') } |
            Should -Not -Throw
    }

    Context 'framework leftovers' {
        BeforeEach {
            $script:Payload = Join-Path $TestDrive ([guid]::NewGuid())
            foreach ($language in 'en-us', 'de-DE', 'es-ES', 'es-MX', 'fr-FR', 'ja-JP') {
                New-Item -Path (Join-Path $script:Payload "$language/Microsoft.ui.xaml.dll.mui") `
                    -ItemType File -Force | Out-Null
            }
            # Not $name: it would replace the test case's $Name.
            foreach ($file in 'coreclr.dll', 'Microsoft.Windows.ApplicationModel.Resources.dll',
                'de/System.CommandLine.resources.dll') {
                New-Item -Path (Join-Path $script:Payload $file) -ItemType File -Force | Out-Null
            }
        }

        It 'accepts the offered languages and the .NET runtime' {
            { Assert-NoLeftoverFrameworkFiles -Directory $script:Payload } | Should -Not -Throw
        }

        It 'rejects <Name>' -ForEach @(
            @{ Name = 'createdump.exe' }
            @{ Name = 'mscordaccore.dll' }
            @{ Name = 'mscordaccore_amd64_amd64_11.0.126.57004.dll' }
            @{ Name = 'mscordbi.dll' }
            @{ Name = 'Microsoft.DiaSymReader.Native.arm64.dll' }
            @{ Name = 'fil-PH/Microsoft.ui.xaml.dll.mui' }
            @{ Name = 'zh-Hans/System.CommandLine.resources.dll' }
        ) {
            New-Item -Path (Join-Path $script:Payload $Name) -ItemType File -Force | Out-Null
            { Assert-NoLeftoverFrameworkFiles -Directory $script:Payload } | Should -Throw "*$Name*"
        }

        It 'requires the interface text of every offered language' {
            Remove-Item -LiteralPath (Join-Path $script:Payload 'ja-JP') -Recurse
            { Assert-NoLeftoverFrameworkFiles -Directory $script:Payload } | Should -Throw '*ja-JP*'
        }
    }

    It 'accepts the expected package-only sq.version channel' {
        $archive = [IO.Compression.ZipFile]::Open(
            $script:PackagePath,
            [IO.Compression.ZipArchiveMode]::Create)
        try {
            $entry = $archive.CreateEntry('lib/app/sq.version')
            $writer = [IO.StreamWriter]::new($entry.Open())
            try {
                $writer.Write(
                    '<package><metadata><channel>win-x64-preview</channel>' +
                    '</metadata></package>')
            }
            finally {
                $writer.Dispose()
            }
        }
        finally {
            $archive.Dispose()
        }

        $archive = [IO.Compression.ZipFile]::OpenRead($script:PackagePath)
        try {
            {
                Assert-VelopackPackageChannel `
                    -Archive $archive `
                    -ExpectedChannel 'win-x64-preview'
            } | Should -Not -Throw
        }
        finally {
            $archive.Dispose()
        }
    }

    It 'rejects a missing package-only sq.version channel' {
        $archive = [IO.Compression.ZipFile]::Open(
            $script:PackagePath,
            [IO.Compression.ZipArchiveMode]::Create)
        try {
            $entry = $archive.CreateEntry('lib/app/sq.version')
            $writer = [IO.StreamWriter]::new($entry.Open())
            try {
                $writer.Write('<package><metadata></metadata></package>')
            }
            finally {
                $writer.Dispose()
            }
        }
        finally {
            $archive.Dispose()
        }

        $archive = [IO.Compression.ZipFile]::OpenRead($script:PackagePath)
        try {
            {
                Assert-VelopackPackageChannel `
                    -Archive $archive `
                    -ExpectedChannel 'win-x64-preview'
            } | Should -Throw '*missing the required package/metadata/channel element*'
        }
        finally {
            $archive.Dispose()
        }
    }

    It 'rejects a wrong package-only sq.version channel' {
        $archive = [IO.Compression.ZipFile]::Open(
            $script:PackagePath,
            [IO.Compression.ZipArchiveMode]::Create)
        try {
            $entry = $archive.CreateEntry('lib/app/sq.version')
            $writer = [IO.StreamWriter]::new($entry.Open())
            try {
                $writer.Write(
                    '<package><metadata><channel>win-x64</channel>' +
                    '</metadata></package>')
            }
            finally {
                $writer.Dispose()
            }
        }
        finally {
            $archive.Dispose()
        }

        $archive = [IO.Compression.ZipFile]::OpenRead($script:PackagePath)
        try {
            {
                Assert-VelopackPackageChannel `
                    -Archive $archive `
                    -ExpectedChannel 'win-x64-preview'
            } | Should -Throw "*channel 'win-x64' does not equal expected*"
        }
        finally {
            $archive.Dispose()
        }
    }

    It 'keeps release provenance visible by default' {
        $probePath =
            Join-Path $env:TEMP "MediaMatch-tests/provenance-$([guid]::NewGuid()).ps1"
        try {
            @(
                $script:ProvenanceFunctionText
                "Write-ReleaseProvenance " +
                    "-Message 'Published LICENSE.txt from repository/LICENSE'"
            ) | Set-Content -LiteralPath $probePath

            $output = @(
                & pwsh -NoLogo -NoProfile -NonInteractive -File $probePath
            )
            $LASTEXITCODE | Should -Be 0
            $output |
                Should -Contain 'Published LICENSE.txt from repository/LICENSE'
        }
        finally {
            if (Test-Path -LiteralPath $probePath) {
                Remove-Item -LiteralPath $probePath -Force
            }
        }
    }

    It 'routes every provenance line through the visible writer' {
        $calls = @($script:PackAst.FindAll({
            param($node)
            $node -is [Management.Automation.Language.CommandAst] -and
                $node.GetCommandName() -in @(
                    'Write-ReleaseProvenance',
                    'Assert-VelopackPackageChannel'
                )
        }, $true))

        @($calls | Where-Object {
            $_.GetCommandName() -eq 'Write-ReleaseProvenance'
        }).Count |
            Should -Be 4
        @($calls | Where-Object {
            $_.GetCommandName() -eq 'Assert-VelopackPackageChannel'
        }).Count |
            Should -Be 1
    }

    It 'checks the Velopack package channel outside the publish-file loop' {
        $channelCalls = @($script:PackAst.FindAll({
            param($node)
            $node -is [Management.Automation.Language.CommandAst] -and
                $node.GetCommandName() -eq 'Assert-VelopackPackageChannel'
        }, $true))
        $channelCalls.Count | Should -Be 1

        $ancestor = $channelCalls[0].Parent
        $foreachAncestors = while ($null -ne $ancestor) {
            if ($ancestor -is [Management.Automation.Language.ForEachStatementAst]) {
                $ancestor
            }
            $ancestor = $ancestor.Parent
        }

        @($foreachAncestors).Count |
            Should -Be 0 -Because 'package-only metadata is not a publish file'
    }

    It 'scans both supported Windows architectures' {
        $script:PackAst.Extent.Text |
            Should -Match '\$RuntimeIdentifier -in @\(' +
                "'win-x64', 'win-arm64'\)"
    }
}
