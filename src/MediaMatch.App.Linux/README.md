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

- Exercise the Uno file and folder pickers through the GTK XDG desktop portal
  in the Cross-Platform Build workflow.
- Construct a rename preview through the current application services; a
  successful provider match is not guaranteed by the automated smoke.
- Read the existing undo journal on the History page.
- Resolve Unix encryption, hard-link, clone, and network-detection services.
- Keep Rename apply disabled pending the separate clone/undo safety gates.

The Debug-only native smoke launches the real portal-backed picker, selects a
temporary file and folder, and validates preview construction with the selected
file path. It does not prove a successful metadata-provider match. The smoke
hook is absent from Release builds.
Each driven dialog must be owned by `xdg-desktop-portal-gtk`; merely having
the D-Bus service installed does not pass. A separate startup/DI/preview smoke
still executes the Release build.
