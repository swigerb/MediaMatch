# MediaMatch.App.macOS

**Status: Experimental.**

This is the Uno 7 Skia desktop head for macOS. `global.json` pins
`Uno.Sdk` 7.0.22 and the project targets `net11.0-desktop`. Uno 7 removed Mac
Catalyst; no `maccatalyst` workload is installed or required.

## Build and run

```bash
dotnet build src/MediaMatch.App.macOS -c Release
dotnet run --project src/MediaMatch.App.macOS -c Release
```

CI pins the `macos-26` runner to Xcode `26.6` and fails if that toolchain is
not available. The combination is documented by the
[GitHub macOS 26 runner image manifest](https://github.com/actions/runner-images/blob/main/images/macos/macos-26-Readme.md).

## Implemented experimental surfaces

- Expose the Uno file-picker integration; AppKit picker behavior is not yet
  automated or release-validated.
- Construct a rename preview through the current application services; a
  successful provider match is not guaranteed by the automated smoke.
- Read the existing undo journal on the History page.
- Resolve Unix encryption, hard-link, clone, and network-detection services.
- Keep Rename apply disabled pending the separate clone/undo safety gates.

The automated runtime smoke validates DI and preview construction from a
temporary file. Interactive AppKit picker and successful provider-match
evidence are still required before release.
