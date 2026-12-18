Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Describe 'sandbox-upgrade sq.version validation' {
    BeforeAll {
        $repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
        $scriptPath = Join-Path $repoRoot 'scripts/release/sandbox-upgrade.ps1'
        $tokens = $null
        $errors = $null
        $ast = [Management.Automation.Language.Parser]::ParseFile(
            $scriptPath,
            [ref]$tokens,
            [ref]$errors)
        if ($errors.Count -ne 0) {
            throw "Unable to parse sandbox-upgrade.ps1: $($errors -join '; ')"
        }

        $functionAst = $ast.Find({
            param($node)
            $node -is [Management.Automation.Language.FunctionDefinitionAst] -and
                $node.Name -eq 'Get-VelopackChannel'
        }, $true)
        . ([scriptblock]::Create($functionAst.Extent.Text))
    }

    It 'parses the channel from a namespaced sq.version document' {
        $xml = @'
<package xmlns="http://schemas.squirrel.windows">
  <metadata>
    <channel>win-x64-preview</channel>
  </metadata>
</package>
'@

        Get-VelopackChannel -Xml $xml -Source 'installed package' |
            Should -BeExactly 'win-x64-preview'
    }

    It 'rejects an empty channel element' {
        {
            Get-VelopackChannel `
                -Xml '<package><metadata><channel>  </channel></metadata></package>' `
                -Source 'installed package'
        } | Should -Throw '*installed package is missing the required*'
    }

    It 'rejects a missing channel element' {
        {
            Get-VelopackChannel `
                -Xml '<package><metadata><version>1.0.0</version></metadata></package>' `
                -Source 'installed package'
        } | Should -Throw '*installed package is missing the required*'
    }
}
