Set-StrictMode -Version 3

function Test-UxPath {
    param([AllowNull()][string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    return $Path -match '(?i)\.(xaml|xaml\.cs)$|(^|[/\\])(Themes|Styles|Resources)([/\\])'
}

function Test-XamlPath {
    param([AllowNull()][string]$Path)
    return -not [string]::IsNullOrWhiteSpace($Path) -and $Path -match '(?i)\.xaml$'
}

function Test-UxWriteTool {
    param([AllowNull()][string]$ToolName)
    return -not [string]::IsNullOrWhiteSpace($ToolName) -and
        $ToolName -match '(?i)(^|[.:_-])(edit|create|apply_patch|write)(?:_file)?$'
}

function Get-RelativeUiPath {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$Path)

    $candidate = if ([IO.Path]::IsPathRooted($Path)) {
        $Path
    } else {
        Join-Path $Root $Path
    }
    $fullRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/')
    $fullPath = [IO.Path]::GetFullPath($candidate)
    $prefix = "$fullRoot$([IO.Path]::DirectorySeparatorChar)"
    if (-not $fullPath.Equals($fullRoot, [StringComparison]::OrdinalIgnoreCase) -and
        -not $fullPath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "UI path is outside the repository: $Path"
    }
    return $fullPath.Substring($fullRoot.Length).TrimStart('\', '/').Replace('\', '/')
}

function Get-UiPathsFromToolArgs {
    param([AllowNull()]$ToolArgs)

    $paths = [Collections.Generic.List[string]]::new()
    if ($null -eq $ToolArgs) { return @($paths) }

    if ($ToolArgs -is [string]) {
        $text = $ToolArgs
        $parsed = $null
        try { $parsed = $text | ConvertFrom-Json -ErrorAction Stop } catch { }
        if ($null -ne $parsed) {
            foreach ($item in Get-UiPathsFromToolArgs -ToolArgs $parsed) {
                $paths.Add($item)
            }
        }
        foreach ($match in [regex]::Matches($text, '(?im)^\*\*\* (?:Update|Add|Delete) File: (.+)$')) {
            $paths.Add($match.Groups[1].Value.Trim())
        }
        if ($text.Trim() -notmatch '[\s";|><]' -and $text -match '(?i)\.xaml(?:\.cs)?$') {
            $paths.Add($text.Trim())
        }
        return @($paths | Select-Object -Unique)
    }

    $properties = @($ToolArgs.PSObject.Properties)
    foreach ($name in @('path', 'filePath', 'file_path', 'filename', 'target')) {
        $property = $properties | Where-Object Name -eq $name | Select-Object -First 1
        if ($null -ne $property -and $property.Value -is [string] -and (Test-UxPath $property.Value)) {
            $paths.Add($property.Value)
        }
    }
    foreach ($name in @('patch', 'input', 'command', 'args')) {
        $property = $properties | Where-Object Name -eq $name | Select-Object -First 1
        if ($null -ne $property -and ($property.Value -is [string] -or $property.Value -is [array])) {
            $value = if ($property.Value -is [array]) { $property.Value -join ' ' } else { $property.Value }
            foreach ($item in Get-UiPathsFromToolArgs -ToolArgs $value) {
                $paths.Add($item)
            }
        }
    }
    return @($paths | Select-Object -Unique)
}

function New-UxFinding {
    param(
        [Parameter(Mandatory)][string]$Rule,
        [Parameter(Mandatory)][string]$File,
        [Parameter(Mandatory)][int]$Line,
        [Parameter(Mandatory)][string]$Message
    )
    [ordered]@{
        severity = 'blocker'
        rule = $Rule
        file = $File
        line = $Line
        message = $Message
    }
}

function Invoke-UxStaticAudit {
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter()][AllowEmptyCollection()][string[]]$Files = @()
    )

    $findings = [Collections.Generic.List[object]]::new()
    $info = [Collections.Generic.List[object]]::new()
    $audited = [Collections.Generic.List[string]]::new()
    $existingUxPaths = [Collections.Generic.List[string]]::new()
    $colorPattern = [regex]'(?i)#(?:[0-9a-f]{3}|[0-9a-f]{4}|[0-9a-f]{6}|[0-9a-f]{8})(?![0-9a-f])'
    $brushAttributes = [regex]'(?i)(?:Background|Foreground|BorderBrush|Stroke|Fill|Brush|Color)$'
    $staticBrush = [regex]'(?i)^\s*\{StaticResource\s+[^}]*Brush(?:\s*,[^}]*)?\}\s*$'
    # The Windows app's Font size setting reaches text only through the type scale resources, read
    # with ThemeResource. A number, or a StaticResource that is read once, keeps text at one size.
    $fixedFontSize = [regex]'(?i)^\s*(?:[-+]?\d+(?:\.\d+)?(?:px)?|\{StaticResource\s+[^}]*\})\s*$'
    $interactive = @(
        'Button', 'AppBarButton', 'ToggleButton', 'RepeatButton', 'SplitButton',
        'DropDownButton', 'HyperlinkButton', 'TextBox', 'PasswordBox', 'ComboBox',
        'CheckBox', 'RadioButton', 'ToggleSwitch', 'Slider', 'ListView', 'GridView',
        'NavigationViewItem', 'MenuBarItem', 'MenuFlyoutItem', 'CommandBarButton'
    )

    foreach ($relative in @($Files | Sort-Object -Unique)) {
        if (-not (Test-UxPath $relative)) { continue }
        $normalized = Get-RelativeUiPath -Root $Root -Path $relative
        $fullPath = Join-Path $Root $normalized
        if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
            if (Test-XamlPath $relative) {
                $info.Add([ordered]@{
                    severity = 'info'
                    rule = 'xaml-missing'
                    file = $normalized
                    line = 0
                    message = 'Changed XAML file is missing from the working tree; no XAML remains to audit.'
                })
            }
            continue
        }
        $existingUxPaths.Add($normalized)
        if (-not (Test-XamlPath $relative)) { continue }
        $audited.Add($normalized)
        $followsTypeScale = $normalized -match '(?i)^src/MediaMatch\.App/'

        $reader = $null
        $stream = $null
        $stack = [Collections.Generic.List[object]]::new()
        try {
            $settings = [Xml.XmlReaderSettings]::new()
            $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
            $stream = [IO.File]::OpenRead($fullPath)
            $reader = [Xml.XmlReader]::Create($stream, $settings)
            $lineInfo = [Xml.IXmlLineInfo]$reader
            $depth = -1
            while ($reader.Read()) {
                if ($reader.NodeType -eq [Xml.XmlNodeType]::Whitespace -or
                    $reader.NodeType -eq [Xml.XmlNodeType]::Text -or
                    $reader.NodeType -eq [Xml.XmlNodeType]::CDATA) {
                    continue
                }

                if ($reader.NodeType -eq [Xml.XmlNodeType]::EndElement) {
                    while ($stack.Count -gt 0 -and $stack[$stack.Count - 1].Depth -ge $depth) {
                        $frame = $stack[$stack.Count - 1]
                        if ($frame.IsControl -and
                            -not $frame.HasAutomationName -and -not $frame.HasLabeledBy) {
                            $findings.Add((New-UxFinding 'automation-name' $normalized $frame.Line `
                                "$($frame.Name) requires AutomationProperties.Name or AutomationProperties.LabeledBy under the MediaMatch UX policy."))
                        }
                        $stack.RemoveAt($stack.Count - 1)
                    }
                    $depth--
                    continue
                }
                if ($reader.NodeType -ne [Xml.XmlNodeType]::Element) { continue }

                $depth++
                $attributes = [Collections.Generic.List[object]]::new()
                if ($reader.HasAttributes) {
                    for ($index = 0; $index -lt $reader.AttributeCount; $index++) {
                        [void]$reader.MoveToAttribute($index)
                        $attributes.Add([ordered]@{
                            Name = $reader.Name
                            LocalName = $reader.LocalName
                            Value = $reader.Value
                        })
                    }
                    [void]$reader.MoveToElement()
                }
                $keyAttribute = $attributes | Where-Object { $_.LocalName -eq 'Key' } | Select-Object -First 1
                $key = if ($null -ne $keyAttribute) { $keyAttribute.Value } else { $null }
                $parentInThemes = @(
                    $stack | Where-Object { $_.Depth -lt $depth -and $_.InThemeDictionaries }
                ).Count -gt 0
                $approvedThemeDictionary = $parentInThemes -and
                    $reader.LocalName -eq 'ResourceDictionary' -and $key -in @('Light', 'Dark', 'HighContrast')
                $parentApproved = @(
                    $stack | Where-Object { $_.Depth -lt $depth -and $_.ApprovedThemeDictionary }
                ).Count -gt 0
                $approvedThemeDictionary = $approvedThemeDictionary -or $parentApproved
                $line = if ($lineInfo.HasLineInfo()) { $lineInfo.LineNumber } else { 0 }

                $automationName = @($attributes | Where-Object {
                    $_.Name -eq 'AutomationProperties.Name' -or
                    ($_.LocalName -eq 'Name' -and $_.Name -match 'AutomationProperties')
                } | Where-Object { -not [string]::IsNullOrWhiteSpace($_.Value) }).Count -gt 0
                $labeledBy = @($attributes | Where-Object {
                    $_.Name -eq 'AutomationProperties.LabeledBy' -or
                    ($_.LocalName -eq 'LabeledBy' -and $_.Name -match 'AutomationProperties')
                } | Where-Object { -not [string]::IsNullOrWhiteSpace($_.Value) }).Count -gt 0
                $frame = [ordered]@{
                    Depth = $depth
                    Name = $reader.LocalName
                    Line = $line
                    IsControl = $reader.LocalName -in $interactive
                    HasAutomationName = $automationName
                    HasLabeledBy = $labeledBy
                    InThemeDictionaries = $reader.LocalName -eq 'ResourceDictionary.ThemeDictionaries' -or
                        $parentInThemes
                    ApprovedThemeDictionary = $approvedThemeDictionary
                }
                $setterProperty = if ($reader.LocalName -eq 'Setter') {
                    ($attributes | Where-Object { $_.LocalName -eq 'Property' } | Select-Object -First 1)
                } else { $null }
                $setterValue = if ($reader.LocalName -eq 'Setter') {
                    ($attributes | Where-Object { $_.LocalName -eq 'Value' } | Select-Object -First 1)
                } else { $null }
                if (-not $approvedThemeDictionary -and $null -ne $setterProperty -and
                    $null -ne $setterValue -and $brushAttributes.IsMatch($setterProperty.Value)) {
                    if ($colorPattern.IsMatch($setterValue.Value)) {
                        $findings.Add((New-UxFinding 'hardcoded-color' $normalized $line `
                            "Setter for '$($setterProperty.Value)' contains hardcoded color '$($setterValue.Value)'; use a ThemeResource token."))
                    }
                    if ($staticBrush.IsMatch($setterValue.Value)) {
                        $findings.Add((New-UxFinding 'static-brush' $normalized $line `
                            "Setter for '$($setterProperty.Value)' uses StaticResource for a brush; use ThemeResource for runtime theme switching."))
                    }
                }
                if ($followsTypeScale -and $null -ne $setterProperty -and $null -ne $setterValue -and
                    $setterProperty.Value -match '(?i)(^|\.)FontSize$' -and $fixedFontSize.IsMatch($setterValue.Value)) {
                    $findings.Add((New-UxFinding 'hardcoded-font-size' $normalized $line `
                        "Setter for '$($setterProperty.Value)' uses a fixed size '$($setterValue.Value)' that ignores the Font size setting; use a text style or a type scale key through ThemeResource (docs/type-scale.md)."))
                }

                foreach ($attribute in $attributes) {
                    if ($followsTypeScale -and $attribute.LocalName -match '(?i)(^|\.)FontSize$' -and
                        $fixedFontSize.IsMatch($attribute.Value)) {
                        $findings.Add((New-UxFinding 'hardcoded-font-size' $normalized $line `
                            "$($attribute.Name) uses a fixed size '$($attribute.Value)' that ignores the Font size setting; use a text style or a type scale key through ThemeResource (docs/type-scale.md)."))
                    }
                    if (-not $approvedThemeDictionary -and
                        $brushAttributes.IsMatch($attribute.Name) -and
                        $colorPattern.IsMatch($attribute.Value)) {
                        $findings.Add((New-UxFinding 'hardcoded-color' $normalized $line `
                            "$($attribute.Name) contains hardcoded color '$($attribute.Value)'; use a ThemeResource token."))
                    }
                    if ($attribute.LocalName -match '(?i)Brush$|(?:Background|Foreground|BorderBrush|Stroke|Fill)$' -and
                        $staticBrush.IsMatch($attribute.Value)) {
                        $findings.Add((New-UxFinding 'static-brush' $normalized $line `
                            "$($attribute.Name) uses StaticResource for a brush; use ThemeResource for runtime theme switching."))
                    }
                }
                if (-not $approvedThemeDictionary -and $reader.LocalName -in @('Color', 'SolidColorBrush')) {
                    $colorAttribute = $attributes | Where-Object { $_.LocalName -eq 'Color' } | Select-Object -First 1
                    $value = if ($null -ne $colorAttribute) { $colorAttribute.Value } else { '' }
                    if ($reader.LocalName -eq 'Color' -or $colorPattern.IsMatch($value)) {
                        $findings.Add((New-UxFinding 'hardcoded-color' $normalized $line `
                            "$($reader.LocalName) defines a hardcoded theme-sensitive color; use a ThemeResource token."))
                    }
                }

                if ($reader.IsEmptyElement) {
                    if ($frame.IsControl -and
                        -not $frame.HasAutomationName -and -not $frame.HasLabeledBy) {
                        $findings.Add((New-UxFinding 'automation-name' $normalized $frame.Line `
                            "$($frame.Name) requires AutomationProperties.Name or AutomationProperties.LabeledBy under the MediaMatch UX policy."))
                    }
                    $depth--
                } else {
                    $stack.Add([pscustomobject]$frame)
                }
            }
        } catch [System.Xml.XmlException] {
            $line = if ($_.Exception.LineNumber -gt 0) { $_.Exception.LineNumber } else { 0 }
            $column = $_.Exception.LinePosition
            $findings.Add((New-UxFinding 'malformed-xaml' $normalized $line `
                "XAML XML parse error at line $line, column ${column}: $($_.Exception.Message)"))
        } catch {
            $findings.Add((New-UxFinding 'xaml-audit-error' $normalized 0 `
                "XAML audit failed: $($_.Exception.Message)"))
        } finally {
            if ($null -ne $reader) { $reader.Dispose() }
            if ($null -ne $stream) { $stream.Dispose() }
        }
    }

    $existingUxCount = @($existingUxPaths | Sort-Object -Unique).Count
    $auditedCount = @($audited).Count
    $nonXamlUxCount = $existingUxCount - $auditedCount
    $verdict = if ($existingUxCount -eq 0) {
        'NOT_APPLICABLE'
    } elseif ($auditedCount -eq 0) {
        $info.Add([ordered]@{
            severity = 'info'
            rule = 'non-xaml-ux-review-required'
            file = ''
            line = 0
            message = "0 XAML audited; $nonXamlUxCount non-XAML UX files require reviewer review."
        })
        'SIGNED_OFF'
    } elseif (@($findings).Count -eq 0) {
        'SIGNED_OFF'
    } else {
        'NOT_SIGNED_OFF'
    }
    [ordered]@{
        verdict = $verdict
        files = @($audited | Sort-Object)
        findings = @($findings)
        info = @($info)
        summary = if ($auditedCount -eq 0 -and $existingUxCount -gt 0) {
            "Audited 0 XAML file(s); $nonXamlUxCount non-XAML UX file(s) require reviewer review."
        } else {
            "Audited $($audited.Count) XAML file(s); $($findings.Count) blocking finding(s)."
        }
    }
}

function Get-SessionStatePath {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][string]$SessionId)
    $bytes = [Text.Encoding]::UTF8.GetBytes($SessionId)
    $sha = [Security.Cryptography.SHA256]::HashData($bytes)
    $key = [Convert]::ToHexString($sha).ToLowerInvariant()
    Join-Path (Join-Path $Root '.squad/.ux-audit') $key
}

function Get-UxContentHash {
    param([string]$Root, [string]$Path)
    $fullPath = Join-Path $Root $Path.Replace('/', '\')
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) { return '(missing)' }
    (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-WorkingUiState {
    param([Parameter(Mandatory)][string]$Root)
    $result = [ordered]@{}
    $statusLines = @(& git -C $Root status --porcelain=v1 --untracked-files=all 2>$null)
    foreach ($line in $statusLines) {
        if ($line.Length -lt 4) { continue }
        $path = $line.Substring(3).Trim().Trim('"')
        if ($path -match ' -> ') { $path = ($path -split ' -> ', 2)[-1] }
        if (-not (Test-UxPath $path)) { continue }
        $result[$path.Replace('\', '/')] = Get-UxContentHash -Root $Root -Path $path
    }
    return $result
}

function Get-UiFilesChangedSinceBaseline {
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)]$Baseline)

    $changed = [Collections.Generic.List[string]]::new()
    if ($Baseline.head) {
        $currentHead = (& git -C $Root rev-parse HEAD 2>$null).Trim()
        if ($LASTEXITCODE -eq 0 -and $currentHead -ne $Baseline.head) {
            @(& git -C $Root diff --name-only $Baseline.head $currentHead 2>$null) |
                Where-Object { Test-UxPath $_ } | ForEach-Object { $changed.Add($_.Replace('\', '/')) }
        }
    }

    $currentDirty = Get-WorkingUiState -Root $Root
    $baselineDirty = if ($null -ne $Baseline.dirty) {
        $Baseline.dirty
    } else {
        [pscustomobject]@{}
    }
    foreach ($path in $currentDirty.Keys) {
        $baselineProperty = $baselineDirty.PSObject.Properties[$path]
        if ($null -eq $baselineProperty -or [string]$baselineProperty.Value -ne [string]$currentDirty[$path]) {
            $changed.Add($path)
        }
    }
    foreach ($path in @($baselineDirty.PSObject.Properties | ForEach-Object Name)) {
        if (-not $currentDirty.Contains($path)) {
            $changed.Add($path)
        }
    }
    @(
        $changed | Sort-Object -Unique | Where-Object {
            Test-Path -LiteralPath (Join-Path $Root $_.Replace('/', '\')) -PathType Leaf
        }
    )
}
