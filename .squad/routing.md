# Work Routing

How to decide who handles what.

## Routing Table

| Work Type | Route To | Examples |
|-----------|----------|----------|
| Architecture & design | Keaton | Solution structure, project layout, dependency decisions, tech stack choices |
| UI / XAML / views | McManus | General WinUI 3 pages, MVVM view models, XAML templates |
| WinUI 3 app workflows | Redfoot | App startup/DI, GUI workflows matching previews, CsWinRT-safe code, feature gating |
| Fluent UI design | Edie | Fluent 2 tokens, theming, accessibility, AutomationProperties, dialogs/InfoBars |
| Windows 11 platform & packaging | Kujan | Windows build, Velopack, unpackaged Windows App SDK, installers, release scripts |
| Uno / cross-platform heads | Rabin | Linux, macOS, WebAssembly heads, Infrastructure.Unix, Uno toolchain |
| Backend / services | Fenster | Media matching engine, metadata APIs, file operations, logging, telemetry |
| UI / UX design review gate | Kobayashi | Independent review of UI proposals, XAML, theme dictionaries and UI diffs, only when swigerb explicitly requests a UX review; never the implementer |
| Code review | Keaton | Review PRs, architecture review, quality gates, release orchestration |
| Testing | Hockney | Unit tests, integration tests, edge cases, coverage |
| Documentation & release notes | Baer | README, install guides, release notes, feature-status truthfulness |
| Scope & priorities | Keaton | What to build next, trade-offs, technical decisions |
| Session logging | Scribe | Automatic — never needs routing |

## Issue Routing

| Label | Action | Who |
|-------|--------|-----|
| `squad` | Triage: analyze issue, assign `squad:{member}` label | Lead |
| `squad:{name}` | Pick up issue and complete the work | Named member |

### How Issue Assignment Works

1. When a GitHub issue gets the `squad` label, the **Lead** triages it — analyzing content, assigning the right `squad:{member}` label, and commenting with triage notes.
2. When a `squad:{member}` label is applied, that member picks up the issue in their next session.
3. Members can reassign by removing their label and adding another member's label.
4. The `squad` label is the "inbox" — untriaged issues waiting for Lead review.

## Rules

1. **Eager by default** — spawn all agents who could usefully start work, including anticipatory downstream work.
2. **Scribe always runs** after substantial work, always as `mode: "background"`. Never blocks.
3. **Quick facts → coordinator answers directly.** Don't spawn an agent for "what port does the server run on?"
4. **When two agents could handle it**, pick the one whose domain is the primary concern.
5. **"Team, ..." → fan-out.** Spawn all relevant agents in parallel as `mode: "background"`.
6. **Anticipate downstream work.** If a feature is being built, spawn the tester to write test cases from requirements simultaneously.
7. **Issue-labeled work** — when a `squad:{member}` label is applied to an issue, route to that member. The Lead handles all `squad` (base label) triage.
8. **UX review runs only on explicit request.** Route to Kobayashi only when swigerb explicitly asks for a UX review; never auto-route a UI change or start a UX ceremony on your own. Kobayashi is never the implementer of the change under review. In a requested review, any Blocker finding triggers the Reviewer Rejection Protocol. Every PR still gets the deterministic static `Overall Gate Evaluation` check, which is not a designer review.
9. **Copilot model routing** — resolve named specialist overrides from `.squad/config.json` before the default. Keaton owns lead/architecture assignments; Baer owns docs-only work (including release notes); Scribe owns session logging and decision merging. All other assignments, including developer and tester work, use the default. When documentation accompanies code or tests, keep it with the owning developer or tester; do not reroute it solely to get a cheaper model. The same rule applies to separate specialist pins and to Claude Code settings, which are independent.
