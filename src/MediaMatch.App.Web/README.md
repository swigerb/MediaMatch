# MediaMatch.App.Web

**Status: Experimental.**

This is the Uno 7 Skia browser head. It targets `net11.0-browserwasm` and uses
the pinned .NET 11.0.100 `wasm-tools` workload in CI.

## Build

```bash
dotnet workload install wasm-tools --version 11.0.100 --skip-manifest-update
dotnet build src/MediaMatch.App.Web -c Release
```

Local builds require that pinned workload. The browser head is excluded from
`MediaMatch.slnx` so a normal desktop build does not require WebAssembly tooling.

## Current support

- Upload files through the browser file input exposed by `FileOpenPicker`.
- Show uploaded names and request a metadata/rename preview.
- Read browser-sandbox settings and history.
- Keep Rename apply disabled because the browser has no native destination
  filesystem.

Browser execution is not equivalent to the desktop heads. A browser CI build is
not startup evidence. CI additionally drives a real browser upload fallback in
headless Chrome, selects a temporary media file, and verifies the rendered
preview result.
