# Media Match 1.1.0

These are the prepared Windows notes for the first release after 1.0.0. The
product version remains unchanged in source until release preparation updates it.

## Windows package

The 1.1.0 Windows release additionally contains
`MediaMatch.Desktop-win-arm64-Setup.exe` on a separate `win-arm64` channel.
The existing x64 channel and asset names remain unchanged.

The ARM64 package is a native WinUI 3 payload for Windows 11 ARM64 devices.
Snapdragon-native installation and runtime acceptance remain a maintainer
verification gate. The installer is unsigned, so Windows SmartScreen or Smart
App Control can warn.

Both architectures use the same `MediaMatch.Desktop` package identity. Until a
cross-architecture replacement path has native evidence, uninstall the existing
x64 package before switching to ARM64, or vice versa.
