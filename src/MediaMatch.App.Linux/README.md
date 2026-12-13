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

## Implemented experimental surfaces

- Expose the Uno file-picker integration; native portal behavior is not yet
  automated or release-validated.
- Construct a rename preview through the current application services; a
  successful provider match is not guaranteed by the automated smoke.
- Read the existing undo journal on the History page.
- Resolve Unix encryption, hard-link, clone, and network-detection services.
- Keep Rename apply disabled pending the separate clone/undo safety gates.

The automated runtime smoke validates DI and preview construction from a
temporary file. It does not automate a real portal-backed picker or prove a
successful metadata-provider match. Both remain required before release.
