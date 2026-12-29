# Provider HTTP policy

All metadata and subtitle provider operations that can cross the network use `MediaMatchHttpClient`, including JSON searches and details, AniDB and AniDB-TVDb XML, and OpenSubtitles binary downloads.

An operation has one shared budget:

- `MaxRetries` is the maximum number of additional attempts for network, transient HTTP, and HTTP 429 failures. The first request plus that many retries is the total attempt limit.
- `TimeoutSeconds` is the total operation deadline, including per-provider throttling, server-directed backoff, retries, and response-body reads.
- `Retry-After` supports delta-seconds and HTTP-date values. Each delay is clamped to the lesser of 30 seconds and the remaining operation budget.
- Caller cancellation is linked to the operation deadline and applies immediately while waiting to throttle, backing off, sending, or reading the response.

## Several files at once

A preview matches up to four files at the same time. `PreviewBatch` owns that limit, also when files with different naming patterns or destinations need separate preview calls.

- Each file sends one request at a time, so at most four requests of a preview wait for or use a provider.
- Rate limits belong to the provider and are shared by all files. TVmaze, Wikidata, AniList, Jikan and AniDB keep their own limits, so matching with them takes about as long as one file at a time. TMDb is limited to 35 requests per second, below its limit of about 40.
- Time in a provider's queue counts toward the operation deadline. The deadline for the providers with tight limits includes extra time for it.
- Files that need the same answer share one request through `MetadataCache`.
- Cancelling stops files that have not started. Results keep the order of the files.

## Size limits

`HttpResponseLimits` sets how much of a reply is read, by the kind of content:

| Content | Limit |
|---|---|
| Metadata (JSON and XML), including AI and music services | 32 MB |
| One subtitle file | 10 MB |
| One poster or background | 25 MB |
| IMDb data file, compressed (about 200 MB today) | 1 GB |
| IMDb data file, decompressed (about 1 GB today) | 5 GB, and 1 MB for one title |

- A reply that states a larger length is refused before its body is read. Any other reply is read only up to the limit.
- An oversized reply is not retried and does not count towards pausing the provider. It is logged and reported by name, and matching continues with the next provider.
- `GetStreamAsync` has no default limit, so each kind of download has to choose one.
- The app shows posters through the platform's own image control, which loads them itself. They don't pass through these clients.

## Providers that are down

`ProviderOutageTracker` is shared by every provider client, so files matched one after another or at the same time use the same state. It tracks each provider host separately.

- A provider is paused after at least three failed attempts in a row that span at least five seconds. A timeout counts as two. One short network drop therefore never pauses a provider, even when it hits several files at once.
- Connection errors, timeouts, HTTP 408 and HTTP 5xx count as failures. HTTP 5xx pauses a provider only when more than one request fails, because a server can reject one particular query. Every other answer, including HTTP 429, a rejected key and HTTP 404, shows that the provider works and clears the count.
- While a provider is paused, its requests fail at once without a retry and matching continues with the next provider. The first pause lasts 30 seconds.
- After the pause, one request without retries tests the provider while the others still skip it. If it answers, the provider is used normally again. If it fails, the next pause is twice as long, up to two minutes.
- The app and the CLI name each skipped provider. A key test in **Settings** is always sent.

## AI services

OpenAI, Azure OpenAI and Ollama don't use `MediaMatchHttpClient`. They are asked only when the user chooses **Suggest a match**, once per click.

- A request is never retried, because each one can cost the user money. A paused provider doesn't affect it.
- Redirects aren't followed, so the file name and the key only go to the address the user agreed to.
- OpenAI and Azure OpenAI have 60 seconds to answer. Ollama has three minutes, because it may have to load the model first.
- An answer can have at most 4,000 tokens and 1 MB. Anything that doesn't fit the requested JSON shape is rejected.
- Errors never quote the file name, the key or the answer.

## Configuration

General API providers use `ApiConfiguration`; AniDB and its mapping download use `AniDbConfiguration`. AniDB's configured per-request interval is applied before every retry attempt in addition to the shared HTTP retry policy. Unconfigured providers return without making a request. Provider methods retain their fallback behavior: a failed metadata lookup is isolated and does not authorize a rename.

AcoustID lookups are limited to three a second and MusicBrainz lookups to one every 1.1 seconds. Only songs without a title, artist and album tag are looked up, and both answers are cached. The AcoustID keys are sent as headers, so they don't appear in logged addresses.

Tests use `FakeTimeProvider` and mocked `HttpMessageHandler` instances. Persistent 429, deadline expiry, caller cancellation, Retry-After date handling, mapping/XML access, and binary downloads do not sleep or use live network services.
