[CmdletBinding()]
param(
    [Parameter(Mandatory)][System.Diagnostics.Process]$Process,
    [Parameter(Mandatory)][string]$ExecutablePath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class StoreWindowDpi {
    [DllImport("user32.dll")]
    public static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")]
    public static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
}
'@

$Process.Refresh()
if ($Process.HasExited -or $Process.Path -ine $ExecutablePath -or
    $Process.MainWindowHandle -eq [IntPtr]::Zero -or -not $Process.Responding) {
    throw 'DPI verification requires a responsive window owned by the installed executable.'
}
# GetProcessDpiAwareness reports the same value for per-monitor v1 and v2.
$context = [StoreWindowDpi]::GetWindowDpiAwarenessContext($Process.MainWindowHandle)
$perMonitorV2 = [IntPtr]::new(-4)
if ($context -eq [IntPtr]::Zero -or
    -not [StoreWindowDpi]::AreDpiAwarenessContextsEqual($context, $perMonitorV2)) {
    throw "The installed window did not report PerMonitorV2 DPI awareness: $ExecutablePath"
}
'PerMonitorV2'
