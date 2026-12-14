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

## Independent near-match corpus result

The separately authored test corpus in `tests/MediaMatch.Application.Tests/ReleaseGate/NearMatchIdentityCorpusTests.cs`
uses the real `MatchingPipeline`, `RenamePreviewService`, and physical temporary-file apply path. It is not
derived from provider scores and does not tune thresholds.

Labeled outcomes observed in the focused test run:

| Case | Independent label | Observed result |
|---|---|---|
| `Ocean's.Eleven.2001.1080p.mkv` vs `Ocean's Eleven` (2001) | Positive / apply-ready | Accepted and previewed |
| `The.Godfather.Part.II.1974.BluRay.mkv` vs `The Godfather Part II` (1974) | Positive / article and sequel | Exact identity and destination previewed |
| `Toy.Story.2.1999.mkv` vs `Toy Story` (1999) | Negative / sequel title | Rejected |
| `The.Fly.1986.mkv` vs `The Fly` (1958) | Negative / remake year mismatch | Rejected |
| `Dune.mkv` vs Dune 1984 and Dune 2021 | Ambiguous / manual | Automatic preview blocked; explicit 2021 selection previewed |
| `The.Office.S02E03.mkv` vs season 2 episode 3 | Positive / apply-ready | Exact identity and `The Office - S02E03 - Candidate.mkv` previewed |
| `The.Office.S01E03.mkv` vs season 2 episode 3 | Negative / wrong season | Rejected with no mutation |
| `The.Office.mkv` vs season 2 episode 3 | Negative / missing identity | Rejected with no mutation |
| `The.Office.S02E99.mkv` vs season 2 episode 3 | Negative / absent episode | Rejected with no mutation |
| `Sherlock.S01E01.mkv` vs `Young Sherlock` season 1 episode 1 | Negative / near-title | Rejected with no mutation |

The corpus has 18 meaningful executions: ten labeled pipeline/preview cases, seven unsafe automatic
apply cases, and one explicit manual selection. Positive cases assert title, year or episode identity,
provider ID, and the exact destination rather than success alone. Episode providers return their
candidate for any query so near-title rejection cannot pass merely because the mock returns no results.
Unsafe automatic cases must preserve the source bytes and complete directory inventory.

These cases validate discrete identity invariants. They do not sample near-threshold confidence scores,
calibrate the numeric `0.85` cutoff, or establish live-provider accuracy. Production thresholds are
unchanged; this bounded evidence must not be presented as universal statistical calibration.
