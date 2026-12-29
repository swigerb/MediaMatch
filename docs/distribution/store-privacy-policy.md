# Media Match privacy policy: verification notes

The published policy is [`site/privacy.html`](../../site/privacy.html), served at
`https://swigerb.github.io/MediaMatch/privacy.html` by the project site workflow.
This page records the evidence behind its statements so the owner can review
them before the Store submission. Re-check them whenever the app's data handling
changes, and update the policy page and its effective date together.

| Statement in the policy | Basis |
| --- | --- |
| No accounts, advertising or analytics; no usage data sent to the publisher | The source has no analytics SDK and no telemetry exporter. OpenTelemetry is referenced only for in-process tracing shown in the local log viewer (`OpenTelemetry`, `Api`, `Extensions.Hosting` and the Http and Runtime instrumentation; no `AddOtlpExporter` or other exporter anywhere under `src`). |
| Provider keys protected with Windows DPAPI for the current user | `ISettingsEncryption` in `src\MediaMatch.Core`, implemented under Infrastructure persistence; other settings are plain JSON. |
| Settings, history, caches and logs are local, normally under `%LOCALAPPDATA%\MediaMatch\` | `MediaMatchPaths` in `src\MediaMatch.Core\Paths`; the `MEDIAMATCH_SETTINGS_DIR` and `MEDIAMATCH_LOG_DIR` overrides move them. A Store (MSIX) install may keep this data in the package's virtualized storage, so the policy only says it stays on the device. |
| Lookups send search terms to the selected provider; keyless TVmaze and Wikidata | README "Metadata providers"; provider implementations under `src\MediaMatch.Infrastructure`. A keyless lookup is not an offline lookup. |
| Optional subtitle and AI endpoints send the query or prompt to the service you chose; subtitle search also sends a hash calculated from the video's size and parts of its content | `ISubtitleProvider` and `ILlmProvider` are optional and require configuration (`IsAvailable`). |

For the next release, review the separate local `rename-audit.jsonl` files
(filenames, not full paths; not removed by clearing undo history). In direct
builds only, choosing **Check for updates** in Settings contacts GitHub's public
Releases API, which receives the client's IP address and user agent. The request
contains no library data. **Update now** then downloads the release files from
GitHub. The Store app does not contain either service.

The effective date and the contact route (the public issue tracker) are the
owner's decisions. The policy deliberately states no retention period, no
third-party disclosure promise and no contact address beyond what is verified.
