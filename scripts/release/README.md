# Windows release packaging

Run the Windows 11 x64 Velopack packaging route from PowerShell at the repository root:

```powershell
.\scripts\release\pack-windows.ps1
```

The script restores through `https://packagefeedproxy.microsoft.io/nuget/v3/index.json`, publishes
an unpackaged self-contained WinUI payload to `artifacts\publish\win-x64`, and creates the
`0.3.0-preview.1` `win-x64-preview` Velopack release in `artifacts\velopack`.

The Velopack package ID is `MediaMatch.Desktop`, so the installer owns only
`%LOCALAPPDATA%\MediaMatch.Desktop`. Application settings, logs, cache, and undo data continue to
use `%LOCALAPPDATA%\MediaMatch`, outside the directory Velopack removes during uninstall.

The script expects `dotnet.exe` under `$env:ProgramFiles\dotnet` and `vpk.exe` under
`$env:USERPROFILE\.dotnet\tools`. Both paths can be overridden with `-DotNetPath` and `-VpkPath`.

The Velopack route disables trimming and ReadyToRun for WinUI/CsWinRT runtime compatibility. It does
not remove or modify the MSIX manifest; the existing MSIX route remains the default. The installer
is unsigned and may trigger a Windows SmartScreen warning. Do not install certificates or bypass
that warning.

## Windows UI smoke test

Run the UI smoke helper only in Windows Sandbox (`$env:USERNAME` is `WDAGUtilityAccount`) or another
disposable profile/VM.

```powershell
.\scripts\release\smoke-windows.ps1 -ExePath C:\path\to\MediaMatch.App.exe -TimeoutSeconds 30
```

The script fails closed outside Windows Sandbox unless `-DisposableProfileAcknowledged` is passed.
That switch confirms the run uses the CURRENT user's real Windows known folders; it is not profile
isolation. Do not use it on a host profile or a machine containing real MediaMatch settings or undo data.
