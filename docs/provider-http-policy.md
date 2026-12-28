# Provider HTTP policy

All provider operations that can cross the network use `MediaMatchHttpClient`, including JSON searches and details, AniDB and AniDB-TVDb XML, and OpenSubtitles binary downloads.

An operation has one shared budget:

- `MaxRetries` is the maximum number of additional attempts for network, transient HTTP, and HTTP 429 failures. The first request plus that many retries is the total attempt limit.
- `TimeoutSeconds` is the total operation deadline, including per-provider throttling, server-directed backoff, retries, and response-body reads.
- `Retry-After` supports delta-seconds and HTTP-date values. Each delay is clamped to the lesser of 30 seconds and the remaining operation budget.
- Caller cancellation is linked to the operation deadline and applies immediately while waiting to throttle, backing off, sending, or reading the response.

General API providers use `ApiConfiguration`; AniDB and its mapping download use `AniDbConfiguration`. AniDB's configured per-request interval is applied before every retry attempt in addition to the shared HTTP retry policy. Unconfigured providers return without making a request. Provider methods retain their fallback behavior: a failed metadata lookup is isolated and does not authorize a rename.

AcoustID lookups are limited to three a second and MusicBrainz lookups to one every 1.1 seconds. Only songs without a title, artist and album tag are looked up, and both answers are cached. The AcoustID keys are sent as headers, so they don't appear in logged addresses.

Tests use `FakeTimeProvider` and mocked `HttpMessageHandler` instances. Persistent 429, deadline expiry, caller cancellation, Retry-After date handling, mapping/XML access, and binary downloads do not sleep or use live network services.
