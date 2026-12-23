# CLI Native AOT and globalization assessment

**Decision: no Native AOT or trimming for 1.1.** Use the untrimmed
[self-contained ReadyToRun build](cli.md). A trimmed `scan --json` already
fails at runtime, independent of whether the native linker is available.

## Local measurements

Windows x64, SDK 11.0.101, runtime packs 11.0.1, working tree based on
`f08510234d34460091d6b33cd32e8baf4cedc17c` (1.0.0 CLI sources). These are
engineering measurements, not 1.1 release binaries or sign-off. The four
single-file archives were extracted, checked against the notice sources and
the published executable, and hashed. Only the Windows x64 command ran here.

| RID | Apphost bytes | Warm `--help` median |
|---|---:|---:|
| win-x64 | 126,944,201 | 178.35 ms |
| win-arm64 | 144,090,071 | Not run (cross-publish) |
| linux-x64 | 123,874,737 | Not run (cross-publish) |
| osx-arm64 | 138,565,839 | Not run (cross-publish) |

On x64 Windows, the framework-dependent baseline was 301.08 ms. The script
alternated 11 launches of each build after warm-up, including process startup
and consuming help output. This is not cold extraction latency. Repeat the
measurements on native runners for the release commit.

## AOT spike

Reproduce with separate, new artifact directories. The warning override is
only for diagnostics, not part of the release build.

```powershell
$project = 'src\MediaMatch.CLI\MediaMatch.CLI.csproj'
dotnet publish $project -c Release -r win-x64 --self-contained true `
  --artifacts-path artifacts\cli-aot -p:PublishAot=true `
  -p:TreatWarningsAsErrors=false -p:TrimmerSingleWarn=false
dotnet publish $project -c Release -r win-x64 --self-contained true `
  --artifacts-path artifacts\cli-trim -p:PublishTrimmed=true -p:EnableAotAnalyzer=true `
  -p:TreatWarningsAsErrors=false -p:TrimmerSingleWarn=false
```

The AOT publish reported **51 source diagnostics**: 23 IL2026 (trimming),
27 IL3050 (dynamic code) and one IL2091 (generic member annotations). It
stopped at native toolchain discovery: `vswhere.exe` did not find the Visual
C++ x64 tools. There is no Native AOT runtime result or final ILC warning
count. A separate ILLink publish completed and reported **15** additional
link-stage messages (14 IL2026, one IL2091). Count source `: warning IL`
lines once in the first log and `: Trim analysis warning IL` lines in the
second; don't sum duplicate findings across builds.

| Surface | Source warnings | ILLink warnings | Interpretation |
|---|---:|---:|---|
| Scriban 7.6.1 | 0 | 0 | No attributed warning, not proof that reflected helpers and dynamic template bindings survive AOT. Exercise real templates in a linked build. |
| Infrastructure provider JSON | 18 | 1 | Nine IL2026 and nine IL3050 across AcoustId, Azure OpenAI, MusicBrainz, Ollama, OpenAI and ProviderKeyValidator. ILLink flags the validator. Other providers can already use generated `JsonTypeInfo`; don't infer 19 broken providers from the issue estimate. |
| Infrastructure HTTP and cache | 5 | 0 | Three dynamic-code warnings in `MediaMatchHttpClient`, one warning pair in `MetadataCache`. |
| CLI JSON envelope | 2 | 1 | `CliJsonOutput` delegates to `CommandJsonEnvelope.Serialize`, which serializes an anonymous object with an `object` payload. |
| System.CommandLine 3.0.1 and Spectre.Console 0.57.2 | 0 each | 0 each | Neither library emitted an attributed warning in these phases. Native behavior remains untested. |
| Other first-party code | 26 | 13 | Reviewed plans, legacy configuration, command contracts, undo and DI activation. |

With `MEDIAMATCH_SETTINGS_DIR` and `MEDIAMATCH_LOG_DIR` isolated, the
trimmed `scan --path <test-directory> --json` exited abnormally with
`InvalidOperationException: Reflection-based serialization has been disabled`.
The error path also failed at `CommandJsonEnvelope.cs:49` via
`CliJsonOutput.cs:21`. Before revisiting AOT, replace reflection-dependent
JSON with typed contracts and generated metadata, address DI annotations,
validate template bindings and run native success **and** failure paths with
the C++ workload available. No spike output ships.

## Globalization

`ScribanExpressionEngineTests` passed 24/24 normally and 24/24 with
`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`. That suite tests string casing
but does not establish equivalent title formatting for named cultures.
Keep normal globalization, including ICU where required. Reconsider only
with explicit locale-sensitive rename and template fixtures.
