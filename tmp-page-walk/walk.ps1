param($Dir, $Work)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
$A = [Windows.Automation.AutomationElement]; $T = [Windows.Automation.TreeScope]
New-Item -ItemType Directory -Force "$Work\shots", "$Work\media" | Out-Null
$files = 'The Office S01E01.mkv', 'Heat (1995).mkv' | ForEach-Object { $f = "$Work\media\$_"; Set-Content $f 'x'; $f }
$env:MEDIAMATCH_SETTINGS_DIR = "$Work\settings"; $env:MEDIAMATCH_LOG_DIR = "$Work\logs"
$p = Start-Process "$Dir\MediaMatch.App.exe" -ArgumentList (@('--explorer') + ($files | ForEach-Object { "`"$_`"" })) -PassThru
$win = $null
1..60 | ForEach-Object { if (-not $win) { Start-Sleep -Milliseconds 500; $p.Refresh(); if ($p.MainWindowHandle -ne 0) { $win = $A::FromHandle($p.MainWindowHandle) } } }
Start-Sleep 3
function Find($id) {
  if ($id -like 'name:*') { $all = $win.FindAll($T::Descendants, [Windows.Automation.PropertyCondition]::new($A::NameProperty, $id.Substring(5))) ; return $all | Where-Object { $_.GetSupportedPatterns().Count } | Select-Object -First 1 }
  $win.FindFirst($T::Descendants, [Windows.Automation.PropertyCondition]::new($A::AutomationIdProperty, $id))
}
function Dialogs { @($win.FindAll($T::Descendants, [Windows.Automation.PropertyCondition]::new($A::ClassNameProperty, 'ContentDialog')) | ForEach-Object { $_.Current.Name }) }
function Shot($n) { $r = $win.Current.BoundingRectangle; $b = [Drawing.Bitmap]::new([int]$r.Width, [int]$r.Height); $g = [Drawing.Graphics]::FromImage($b); $g.CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $b.Size); $b.Save("$Work\shots\$n.png"); $g.Dispose() }
function Act($id) {
  $e = Find $id; if (-not $e) { return "MISSING" }
  $q = $null
  try {
    if ($e.TryGetCurrentPattern([Windows.Automation.ScrollItemPattern]::Pattern, [ref]$q)) { $q.ScrollIntoView() }
    if ($e.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern, [ref]$q)) { $q.Invoke() }
    elseif ($e.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$q)) { $q.Select() }
    elseif ($e.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$q)) { $q.Expand() }
    elseif ($e.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern, [ref]$q)) { $q.Toggle() }
    else { return 'NOPATTERN' }
  } catch { return "ERR $($_.Exception.Message)" }
  Start-Sleep -Milliseconds 1200; 'ok'
}
$script:n = 0
function Step($label, $id, $expect) {
  $script:n++; $r = if ($id) { Act $id } else { 'ok' }
  $seen = if ($expect) { [bool](Find $expect) } else { '-' }
  if ($p.HasExited) { "WALK EXITED at $label code $($p.ExitCode)"; return }
  Shot ('{0:00}-{1}' -f $script:n, $label)
  $texts = @($win.FindAll($T::Descendants, [Windows.Automation.PropertyCondition]::new($A::ControlTypeProperty, [Windows.Automation.ControlType]::Text)) | ForEach-Object { $_.Current.Name } | Where-Object { $_ })
  "WALK $label texts=$($texts.Count) last='$(($texts | Select-Object -Last 1))' action=$r expected=$seen dialogs=[$((Dialogs) -join '|')]"
}
Add-Type -Name W -Namespace N -MemberDefinition '[DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr h);'
function Keys($k) { [void][N.W]::SetForegroundWindow($p.MainWindowHandle); [Windows.Forms.SendKeys]::SendWait($k); Start-Sleep -Milliseconds 1200 }
function Esc { if (@(Dialogs).Count) { $null = Act 'CloseButton'; if (@(Dialogs).Count) { "WALK   still open: $((Dialogs) -join '|')"; Keys '{ESC}' } } else { Keys '{ESC}' } }
Step rename $null PairedReviewList
Step more MoreButton; Step mediainfo MediaInfoInspectorButton; Esc
Step more2 MoreButton; Step editformat EditFormatButton; Esc
Step match MatchPreviewButton; Start-Sleep 12; Step matched $null
Step choosematch ChooseMatchButton MatchRecoveryDialog; Esc
Step providerid MatchByProviderIdButton; Esc
Step presetsmenu HomeRenamePresets
$menu = @($win.FindAll($T::Descendants, [Windows.Automation.PropertyCondition]::new($A::ControlTypeProperty, [Windows.Automation.ControlType]::MenuItem)) | ForEach-Object { "$($_.Current.AutomationId)=$($_.Current.Name)" }); "WALK   menu: $($menu -join '; ')"
Step presetmanager "name:Edit Presets$([char]0x2026)" PresetList; Step preseteditor AddPresetButton PresetName; Step presetexpression EditPresetExpression; Esc; Esc; Esc
foreach ($page in 'Episodes', 'Subtitles', 'Tools', 'Checksums', 'Tools', 'Filter', 'Tools', 'List', 'History', 'About') { Step $page "MainNavigation$page" }
Step datasources AboutDataSourcesExpander
Step settings name:Settings SettingsHeading
foreach ($g in 'Appearance', 'Providers', 'Patterns', 'OutputFolders', 'Maintenance') { Step "settings-$g" "Settings${g}Group" }
Step expression EditMovieExpression ExpressionEditorHelpText; Esc
Step log LogViewerButton; Esc
Keys '{F1}'; Step shortcuts $null; Esc
Step console MainNavigationConsole CommandConsoleSplitter
Step home MainNavigationHome PairedReviewList
if (-not $p.HasExited) { [void]$p.CloseMainWindow(); if (-not $p.WaitForExit(8000)) { 'WALK had to kill'; $p.Kill() } else { "WALK exit code $($p.ExitCode)" } }
Get-ChildItem "$Work\logs" -File | ForEach-Object { Get-Content $_.FullName } | Where-Object { $_ -match '\[?(WRN|ERR|FTL|Warning|Error|Fatal)|Exception' } | ForEach-Object { "LOG $_" }
"LOG lines total: $((Get-ChildItem "$Work\logs" -File | Get-Content | Measure-Object).Count)"
