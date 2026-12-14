# MediaMatch.App.Web

**Status: Experimental.**

This is the Uno 7 Skia browser head. It targets `net11.0-browserwasm` and uses
the pinned .NET 11.0.101 `wasm-tools` workload in CI.

## Build

```bash
dotnet workload install wasm-tools --version 11.0.101
dotnet build src/MediaMatch.App.Web -c Release
```

Local builds require that pinned workload. The browser head is excluded from
`MediaMatch.slnx` so a normal desktop build does not require WebAssembly tooling.

## Implemented experimental surfaces

- Expose the browser file input through `FileOpenPicker`; the CI smoke covers
  this fallback without claiming native desktop picker parity.
- Show uploaded names and request a metadata/rename preview without guaranteeing
  a successful remote provider match.
- Fail the browser smoke on `Preview failed:`; only the expected
  `No match found from any provider` result passes for its synthetic file.
- Read browser-sandbox settings and history.
- Keep Rename apply disabled because the browser has no native destination
  filesystem.

Browser execution is not equivalent to the desktop heads. A browser CI build is
not startup evidence. CI additionally drives a real browser upload fallback in
headless Chrome, selects a temporary media file, and verifies the rendered
preview result.
