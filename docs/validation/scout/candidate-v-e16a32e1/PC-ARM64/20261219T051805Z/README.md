# Candidate V | PC-ARM64 | 20261219T051805Z

**BLOCKED before Setup.** Both default directories existed at intake. After the reported uninstall, only the default application profile remained. No approved clean image was identified. No V app interaction, product failure or acceptance is claimed.

**Follow-up, 2026-12-19 05:22:37 UTC (observations.json, followUp):** No app process or installation root was present. The remaining profile was neither opened nor changed. An elevated read-only check identified only the current Windows loader and Windows Recovery; Hyper-V was disabled. This snapshot cannot establish what the uninstaller wrote or satisfy either T17 case. The intake archive below remains unchanged.

**New installer observation (KIT):** Setup has PE machine 0xAA64. Its final 106,841,380 bytes starting at offset 6,010,880 have the same SHA-256 as the supplied full package. This does not prove installation or process architecture.

Previous attempt 20261219T045500Z remains separate. Verified previous manifest 0F4125D9A6C32A83E7D7DE62BD9ED2F41B916DE59339F942941675624847733F and all three payloads. No V test result carried forward.

## Identity and custody

Scout intake 2026-12-19T05:18:05.7474490Z to 2026-12-19T05:19:07.3954523Z, UTC; intermittent checks, not a soak. Operator: Scout. Witness PENDING. Evidence IDs resolve via observations.json into evidence-redacted.zip (9438 bytes, SHA-256 23A8845B96CAB648033E1B248105477705B0291538713DD8D65B4B625690998D). The archive contains technical intake records and missing-cell tables only.

| Check | Observation |
|---|---|
| PRE | Surface Laptop for Business 15in 8th Ed Snapdragon X2 Elite; Windows 11 Enterprise 26H1 10.0.28000.3784 ARM64; host 3270 x 2180. Physical status unconfirmed; no disposable image ID. No V DPI, text scale, theme, bounds or focus measurement. |
| PRE | No active MediaMatch.App at intake. Both default paths present; existence only. No user overrides or U test directory. No installation, reset, restart or uninstall. No approved test image identified. Non-elevated boot enumeration denied; no Hyper-V service detected. |
| KIT | Source e16a32e1d5d52328f640acc8d24efd7580640afd / tree ab5603c06c5402067f7c2ff94f9d122e6406b81e. Source/tree and supplied references agree with the GitHub comparison recorded in 20261219T045500Z. Fresh #215 handoff lookup was API rate limited. Exact supplied T-to-V src delta retained in identity/source-delta.txt. Trusted checkout rev-parse and original-machine transfer verification outstanding. |
| KIT | 52/52 entries matched. KIT-SHA256.txt SHA-256 A4272B23D197129D47E9C0D4F152046C69730E3321FFB510ECED5C06A883D6E0 matches supplied HANDOFF record. |
| Supplied only | MediaMatch.Desktop-win-arm64-Setup.exe, 112852260 bytes, NotSigned, SHA-256 3EEAB6333476A8414F83A515C59F91413B7E7EE6CFDB0585486A9070D1A345AB. **Executed V Setup hash: unavailable.** |
| Supplied only | MediaMatch.Desktop-1.0.0-win-arm64-full.nupkg, 106841380 bytes, SHA-256 2B6834D609E8D199143E1D1304EC938AFCD984302084D4DC8189CC0957C9195B. |
| Unobserved V install | Target MediaMatch.Desktop 1.0.0 win-arm64; expected 1.0.0+e16a32e1d5d52328f640acc8d24efd7580640afd. Installed package, channel, EXE/DLL ProductVersion and Task Manager PID/ARM64 unknown. |
| KIT | pwsh 7.6.11 ARM64. Supplied V checker matched expected SHA-256 88382CEC648A6B72426CC17302D1FA86DC3DE980ED4B6CDCDBE9150815EC607D. No installed scan, output or exit code. |
| CLI | Run 50390313537 artifact 17269600647 wrapper D63CECAB91C25D3253AF83302516857C7D878832573FE3831C29EE7762215F4F; inner 8AA772071A1349115CA7DF71FDE023BED0E9BFD62DAFC052236E4134B5B1C529. No new runtime, command or architecture observation. |
| OLD | Legacy 2026-12-18 record (no contract run ID); 72/72 manifest entries matched. Manifest SHA-256 84A14D9760BE67C332182870FDAE441A1DC969726EAB06841093B74229A03EEF. Original files remain private and unchanged. |

### Earlier desktop: not V

OLD, 2026-12-18T21:06:05Z to 2026-12-18T21:39:04Z: EXE/DLL 1.0.0+5e38c979e5f66d3ec772f1c91113fe2dab84ff37, MediaMatch.Desktop 1.0.0 win-arm64, native ARM64 per prior process API. Available old Setup 112850862 bytes, SHA-256 006D1F3AEE6B1CB1C74254B16488C6FC6434B15B8D1C59CC166F804CE50BEF61, corroborated by #210 comment 7845979074. Not a witnessed install-time measurement or a binding to the intake PID. The V CLI record at 21:32:23-31Z matches the supplied archives but lacks documented supervision. No earlier score transfers.

Earlier report only: automatic Escape settled on Add files instead of a review action (4/4); Home Undo reached pane toggle or Back; successive History reverts reached Export twice; a locked revert left old success visible. At 520 x 640 DIP Choose folder clipped and Skip was offscreen in both themes. Recheck #181, #74, #167, #191, #195 and #225 after ARM-ID, not as V defects.

## Results

ARM-ID BLOCKED; ARM-SMOKE BLOCKED (aggregate only). KIT measures inputs, not a passed test. Zero required product failures observed is not evidence of correctness.

| Requirement | PASS | FAIL | BLOCKED | NOT RUN |
|---|---:|---:|---:|---:|
| required | 0 | 0 | 18 | 0 |
| conditional | 0 | 0 | 1 | 0 |
| optional | 0 | 0 | 1 | 8 |
| supplemental | 0 | 0 | 0 | 1 |
| deferred | 0 | 0 | 0 | 0 |
| not-applicable | 0 | 0 | 0 | 1 |
| post-landing | 0 | 0 | 0 | 1 |

| Test | Requirement | Result | IDs | Outcome or missing evidence |
|---|---|---|---|---|
| ARM-ID | required | BLOCKED | PRE, KIT, OLD | Existing roots; no verified V process, installed EXE/DLL, channel, Task Manager row or installed scan. |
| T0 | required | BLOCKED | PRE, KIT, OLD | Both default directories present; cannot establish pristine Setup, writer attribution, splash or auto-launch. |
| T1 | required | BLOCKED | PRE, GRID | No clean V Home for Add actions, guidance or disabled Match and Apply. |
| T2 | required | BLOCKED | PRE, GRID | No V window for themes, title DPI, 703 px density, shortcuts or About. |
| T4 | required | BLOCKED | PRE | No isolated V session for live Match, Test Plan, verified Copy, Move and Undo. |
| F-07 | required | BLOCKED | PRE | No observed provider counter or positive controls for either V trial. All counts and deltas unknown. |
| T5 | required | BLOCKED | PRE | In-app BLOCKED: no V console for help, help rename, help nosuch, --help or rename --help; exits and effects unknown. Terminal NOT RUN. |
| T7 | required | BLOCKED | PRE | No reviewed V movie and episode copies, no-op, mixed batch, journal or 2 to 1 to 0 proof. |
| T9 | required | BLOCKED | PRE, GRID | No V automatic or manual cancel, Ctrl+M, moved-focus, keyboard or speech samples. |
| T10 | required | BLOCKED | PRE, GRID | No V sessions for successive filtered reverts, expansion, Tab order or speech. |
| T11 | required | BLOCKED | PRE | No disposable V settings for save, reopen, lock or corruption recovery. Existing app not restarted. |
| T12 | required | BLOCKED | PRE | No two listeners or V 500-file cycles; neither per-phase event counts nor speech available. |
| U-FR | required | BLOCKED | PRE, GRID | No genuine V onboarding or independent clean Home capture. |
| U-NAR | required | BLOCKED | PRE | No live V load, clear or spot checks with consented audio or verbatim witness transcript. |
| V-190 | required | BLOCKED | PRE | No approved alias working set for case, short, extended, subst, link or different-file checks. |
| V-191 | required | BLOCKED | PRE, GRID | No V filtered success and separate held-lock failure or settled focus, filter and spoken error evidence. |
| T17-absent | required | BLOCKED | PRE | No pristine image or before/during/after observer timeline. Existing installation excluded. |
| T17-seeded | required | BLOCKED | PRE | No separately reset image, synthetic baseline or remover trace. No removal attempted. |
| U-39 | conditional | BLOCKED | PRE | Physical maintainer drag not established. Conditional requirement unresolved; no simulated substitute. |
| T6 | optional | NOT RUN |  | Ambiguous picker deferred until V is isolated. |
| T13 | optional | BLOCKED | PRE | No physical Explorer drop into a verified V session. |
| T14 | optional | NOT RUN |  | Narrator and UIA tour deferred; no V session or speech witness. |
| T16 | optional | NOT RUN |  | No disposable V console for the 10,500-file stream. |
| U-B | optional | NOT RUN |  | No verified console for chord, modal or minimum-layout checks. |
| U-68 | optional | NOT RUN |  | No isolated V picker for ten UIA cancellations; zero attempts. |
| V-131 | optional | NOT RUN |  | No authorized V index or subtitle test session and speech capture. |
| V-195 | optional | NOT RUN |  | No reviewed V conflict destination or compact keyboard and speech test. |
| ARM-CLI | optional | NOT RUN | KIT, OLD | Archives verified only. No approved clean terminal session; earlier automation not witnessed. |
| TOUR | supplemental | NOT RUN |  | No verified V app; no populated surface, picker or modal explored. |
| U-UP | not-applicable | NOT RUN |  | No ARM64 preview.9. No x64 substitution. |
| IDENTITY-POST | post-landing | NOT RUN |  | Coordinator only after landing and release-workflow identity reconciliation. |

No V journey from Add to Undo occurred. No verified files, side effects, history, U-D observer phases, T17 timelines, keyboard recovery or speech. Both F-07 trials have null counts and deltas, not zero. T12 load1, clear1, load2 and clear2 have no listener or spoken samples. No attempt at U-68. Candidate S F-01, F-02, F-03, F-04, F-05, F-06, F-07, F-08, F-09 and F-10: each not comparable without installed V evidence.

### GRID: all cells missing

Light, Dark, Aquatic and Desert x 100% and 200% text x default, minimum 520 x 640 DIP and maximized. The seven named groups including both U-FR states imply at least 168 cells. Splitting empty/populated, automatic/manual, successive reverts and V-191 recovery states gives 13 tracked states, 312 missing cells total (not additive). Every CSV row is a gap, not a capture.

| Archive path | Observed | Missing |
|---|---:|---:|
| matrix/T1-Home.csv | 0 | 24 |
| matrix/T2-empty.csv | 0 | 24 |
| matrix/U-FR-onboarding.csv | 0 | 24 |
| matrix/U-FR-clean-Home.csv | 0 | 24 |
| matrix/T9-automatic.csv | 0 | 24 |
| matrix/T10-first-success.csv | 0 | 24 |
| matrix/V-191-held-lock-failure.csv | 0 | 24 |
| matrix/T2-populated.csv | 0 | 24 |
| matrix/T9-manual.csv | 0 | 24 |
| matrix/T10-second-success.csv | 0 | 24 |
| matrix/V-191-automatic.csv | 0 | 24 |
| matrix/V-191-manual.csv | 0 | 24 |
| matrix/V-191-filtered-success.csv | 0 | 24 |

## Blocker and decisions

- ENV-01 / P0 environment blocker, not a product defect: T0 preflight found both roots present again rather than absent (PRE). No cleanup. Repeat this check first on the new image. No pre-Setup Process Monitor baseline, verified positive provider counter, WinApp session, independent listeners or consented speech evidence established.
- Scout attests only to read-only intake and report work. Maintainer PENDING for all V steps. Which steps did you personally observe? Accept, reject or defer those observations for this exact build? What failed or still needs attention? Record a dated, scoped response with permission, exceptions and installer hash separately.
- Independent ARM64 D-Q8 request for #210 and #215: please review the dated source, tree, actual installed version, Setup and NUPKG hashes and native evidence when available. Return APPROVE, REJECT or BLOCKED with evidence location, exceptions and required retest. MISSING_SIGNOFF. Historical check from 20261219T045500Z only: Overall Gate Evaluation failed (50390263619, job 155466162995); not a product test. No release/feed verification, landing or publication authority.
- Reporting follow-up: verified the candidate commit and tree with git rev-parse and created evidence/scout-v-arm64-20261219T051805Z in a separate clean results checkout. Only the five report files are in scope. The original intake mirror remains unchanged. Confirm remote delivery separately.
- Next: Provide an approved disposable physical Snapdragon image with both roots absent, isolated settings and logs, a watching maintainer and Process Monitor before Setup. Rehash staged V Setup. Capture auto-launch, Task Manager ARM64 PID, package and installed PE scan before feature work. Arrange a separate seeded image and independent review.
