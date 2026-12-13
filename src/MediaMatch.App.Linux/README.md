# MediaMatch.App.Linux

**Status: Experimental.**

This is the Uno 7 Skia desktop head for Linux. `global.json` pins
`Uno.Sdk` 7.0.22 and the project targets `net11.0-desktop`.

## Build and run

```bash
dotnet build src/MediaMatch.App.Linux -c Release
dotnet run --project src/MediaMatch.App.Linux -c Release
```

The X11 host requires D-Bus, fontconfig, OpenGL, and X11 runtime libraries.
CI installs the exact required packages and starts the app under Xvfb.

## Current support

- Load files through the Uno file picker.
- Generate a rename preview using the current application services.
- Read the existing undo journal on the History page.
- Resolve Unix encryption, hard-link, clone, and network-detection services.
- Keep Rename apply disabled pending the separate clone/undo safety gates.

The automated runtime smoke validates DI and preview construction from a
temporary file. It does not automate a real portal-backed file picker or a
successful metadata-provider match. Those remain required before release.
