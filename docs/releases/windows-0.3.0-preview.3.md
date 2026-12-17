# Media Match 0.3.0-preview.3 for Windows 11

**Private preview — not a public release.** This candidate updates the Windows
desktop startup and installer branding while preserving the `MediaMatch.Desktop` package
identity so an installed preview.2 can upgrade in place.

## What changed

- Windows displays the application as **Media Match**, with the same friendly
  name in package metadata, shortcuts, and executable file properties.
- The newer cyan/blue/purple M mark is used for the application and installer
  icons.
- The full Media Match site logo, branded progress color, and friendly application
  title replace the old installer branding.
- App and MSIX visual assets now use the same logo family.
- Existing-profile startup no longer fails resolving `MediaDetector` for
  `ProductionWorkflowSettings` when opening Home. Desktop composition uses the shared
  application registrations, and the production Home and panel graph is covered directly.
- Velopack lifecycle hooks are dispatched first and exit without logging; for normal launches, Serilog starts before WinRT and XAML initialization, includes version, process and run identifiers,
  and records startup phases, successful navigation, binding failures, fatal exceptions,
  background task failures, and shutdown. Fatal XAML exceptions are not swallowed.
  See [Windows startup diagnostics](../../README.md#windows-startup-diagnostics).

## Installer experience

Velopack 1.2.161 Setup.exe provides native splash artwork, progress styling, shortcut
placement, and a friendly title. It does not show a multi-step wizard.
Welcome/license/readme/conclusion pages are options for the separate machine-wide MSI
bootstrapper, which this preview does not produce. Adopting MSI would change the
installation scope and needs a separate upgrade design; this preview keeps the
existing per-user Setup.exe route. License and notice files are installed with the app.

The package remains unsigned and private. Do not bypass SmartScreen or other
organizational software restrictions.

## Version and identity

- Version: `0.3.0-preview.3`
- Technical package ID: `MediaMatch.Desktop`
- Friendly package title: `Media Match`
- Windows channel: `win-x64-preview`

The technical package ID and install directory are intentionally unchanged.
User-visible naming and artwork changed without creating a second update
identity.

## Current verification limits

The startup regression was reproduced through the actual desktop registration method,
then corrected. The maintainer subsequently installed preview.3 with the Velopack
installer, saw the splash screen, and reported that the app fired up without a security
alert. This establishes successful user install/startup on that host. It is not a full
native Windows matrix and does not independently certify every UI workflow or platform
feature.

An earlier debug deployment in the separate Windows Sandbox test target
was stopped by Smart App Control/Application Control (`0x800711C7`, Code Integrity
events 3077/3033). No security policy was changed or bypassed. That debug-target
denial is distinct from the normal Velopack installation and startup now reported on
the maintainer's host.

The reported [folder drag/drop failure](https://github.com/swigerb/MediaMatch/issues/39)
and [stale two-arrow titlebar glyph](https://github.com/swigerb/MediaMatch/issues/37)
remain outstanding and are not marked resolved by this installation report. Issue
[#32](https://github.com/swigerb/MediaMatch/issues/32) remains open for documentation
and feature-truthfulness work across the native app, CLI examples, and the broader
platform/status matrix.

Linux/macOS Uno file-picker-to-preview checks remain experimental work under
[#8](https://github.com/swigerb/MediaMatch/issues/8), not a prerequisite for installing
the Windows package. On December 13, 2026, the maintainer confirmed that the preview.3
logo was created with Google Gemini and that they own the artwork and distribution
rights. This resolves the previously missing logo provenance confirmation in
[#33](https://github.com/swigerb/MediaMatch/issues/33). The attestation does not replace
the existing third-party dependency notices and license obligations. It is not an
independent legal opinion about Google's service terms.
