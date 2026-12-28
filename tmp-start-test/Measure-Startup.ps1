# Compares the start time of published Media Match builds, using throwaway settings and logs.
# Usage: .\Measure-Startup.ps1 -Before <publish dir> -After <publish dir> -Work <empty dir>
param([Parameter(Mandatory)][string]$Before, [Parameter(Mandatory)][string]$After,
      [Parameter(Mandatory)][string]$Work, [int]$Warm = 12, [int]$Cold = 6)
$ErrorActionPreference = 'Stop'
if (Get-Process MediaMatch.App -ErrorAction SilentlyContinue) { throw 'Media Match is already running. Close it first.' }
New-Item -ItemType Directory -Force $Work | Out-Null
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices; using Microsoft.Win32.SafeHandles;
public static class Cache {
  [DllImport("kernel32", CharSet=CharSet.Unicode, SetLastError=true)]
  static extern SafeFileHandle CreateFileW(string n, uint a, uint s, IntPtr p, uint d, uint f, IntPtr t);
  // Opening a file unbuffered makes Windows drop its cached pages.
  public static void Drop(string p) { using (CreateFileW(p, 0x80000000, 7, IntPtr.Zero, 3, 0x20000000, IntPtr.Zero)) {} }
}
'@
function Start-One([string]$Name, [string]$Dir, [bool]$IsCold, [int]$Index) {
    if ($IsCold) { Get-ChildItem $Dir -File -Recurse | ForEach-Object { [Cache]::Drop($_.FullName) } }
    $logs = Join-Path $Work "$Name-$IsCold-$Index-logs"
    $psi = [Diagnostics.ProcessStartInfo]::new((Join-Path $Dir 'MediaMatch.App.exe'))
    $psi.UseShellExecute = $false; $psi.WorkingDirectory = $Dir
    $psi.Environment['MEDIAMATCH_SETTINGS_DIR'] = Join-Path $Work "$Name-settings"
    $psi.Environment['MEDIAMATCH_LOG_DIR'] = $logs
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $p = [Diagnostics.Process]::Start($psi)
    try {
        $window = $nav = 0
        while ($clock.ElapsedMilliseconds -lt 60000 -and -not ($window -and $nav)) {
            if ($p.HasExited) { throw "$Name exited with code $($p.ExitCode). Logs: $logs" }
            if (-not $window) { $p.Refresh(); if ($p.MainWindowHandle -ne 0) { $window = $clock.ElapsedMilliseconds } }
            if (-not $nav -and (Test-Path $logs)) {
                foreach ($f in [IO.Directory]::GetFiles($logs)) {
                    $s = [IO.File]::Open($f, 'Open', 'Read', 'ReadWrite,Delete')
                    try { $t = [IO.StreamReader]::new($s).ReadToEnd() } finally { $s.Dispose() }
                    if ($t.Contains('Startup navigation completed')) { $nav = $clock.ElapsedMilliseconds }
                }
            }
            Start-Sleep -Milliseconds 5
        }
        if (-not ($window -and $nav)) { throw "$Name did not finish starting. Logs: $logs" }
        [void]$p.WaitForInputIdle(30000); $idle = $clock.ElapsedMilliseconds
        Start-Sleep -Milliseconds 1500; $p.Refresh(); $cpu = [int]$p.TotalProcessorTime.TotalMilliseconds
        [pscustomobject]@{ Build = $Name; Cold = $IsCold; Run = $Index; Window = $window; Navigated = $nav; Idle = $idle; Cpu = $cpu }
    } finally {
        if (-not $p.HasExited) { [void]$p.CloseMainWindow(); if (-not $p.WaitForExit(5000)) { $p.Kill() } }   # only the process started here
        Start-Sleep -Milliseconds 400
    }
}
$rows = @()
foreach ($mode in $false, $true) {
    $n = if ($mode) { $Cold } else { $Warm }
    0..$n | ForEach-Object {
        $i = $_; $order = @(@('before', $Before), @('after', $After)); if ($i % 2) { [array]::Reverse($order) }
        foreach ($b in $order) { $r = Start-One $b[0] $b[1] $mode $i; if ($i -gt 0) { $rows += $r } }   # run 0 only warms up
    }
}
$rows | Export-Csv (Join-Path $Work 'startup.csv') -NoTypeInformation
function Med($v) { $s = @($v | Sort-Object); $m = [int][math]::Floor($s.Count / 2); if ($s.Count % 2) { $s[$m] } else { ($s[$m - 1] + $s[$m]) / 2 } }
$rows | Group-Object Cold, Build | ForEach-Object {
    $g = $_.Group
    [pscustomobject]@{ Build = $g[0].Build; Cold = $g[0].Cold; Runs = $g.Count; Window = Med $g.Window; Navigated = Med $g.Navigated
        Idle = Med $g.Idle; Cpu = Med $g.Cpu; MinNav = ($g.Navigated | Measure-Object -Min).Minimum; MaxNav = ($g.Navigated | Measure-Object -Max).Maximum }
} | Format-Table -AutoSize
