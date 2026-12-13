# Matching identity calibration

The automatic-rename gate is intentionally fail-closed and was not loosened for the reviewed near-match cases.

## Calibrated evidence

- A movie needs a normalized exact-title match. A supplied filename year must equal the provider year.
- A title-and-year movie match receives `0.97`; a normalized exact-title match without a year receives `0.86`.
- A filename or bounded folder season/episode identity must match the provider record exactly. An episode record also supplies the complete filename range before it can be selected.
- The apply-ready threshold remains `0.85`, with ambiguity separately blocking apply. The movie-without-year score retains a 0.01 margin above the gate; fuzzy title near-matches return zero identity confidence.

## Independently authored near-match corpus

Regression coverage exercises these unsafe identities through real preview and real apply using a physical temporary file system:

1. `Show.S01E05.mkv` against a season 2, episode 5 record.
2. `Show.mkv` without supported season/episode identity.
3. `Real.Movie.2019.mkv` against `Home Video (2005)`.
4. `Real.Movie.2019.mkv` against `Different Movie (2019)`.
5. `Real.Movie.2019.mkv` against `Real Movie (2020)`.

Each case must leave the source bytes and complete directory inventory unchanged. Separate normalization fixtures preserve intended punctuation, spacing, Unicode, and article behavior while checking that `Home Video` / `Home Alone`, `Dark` / `Darker`, `The Batman` / `Batman Begins`, `Blade Runner` / `Blade Runner 2049`, and `Alien` / `Aliens` do not become identity matches.

This calibration is evidence-based around discrete identity invariants, not a score tuned to individual examples. Manual candidate selection remains the explicit path for ambiguous or alternate provider identities.
