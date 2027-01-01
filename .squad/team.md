# Squad Team

> MediaMatch

## Coordinator

| Name | Role | Notes |
|------|------|-------|
| Squad | Coordinator | Routes work, enforces handoffs and reviewer gates. |

## Members

| Name | Role | Charter | Status |
|------|------|---------|--------|
| Keaton | Lead / Architect | .squad/agents/keaton/charter.md | 🏗️ Lead |
| McManus | UI Dev | .squad/agents/mcmanus/charter.md | ⚛️ Frontend |
| Fenster | Backend Dev | .squad/agents/fenster/charter.md | 🔧 Backend |
| Hockney | Tester | .squad/agents/hockney/charter.md | 🧪 QA |
| Kujan | Windows 11 Platform / Velopack Engineer | .squad/agents/kujan/charter.md | ⚙️ Platform |
| Redfoot | WinUI 3 Dev | .squad/agents/redfoot/charter.md | ⚛️ Frontend |
| Edie | Fluent UI Dev | .squad/agents/edie/charter.md | ⚛️ Frontend |
| Rabin | Uno Platform Dev | .squad/agents/rabin/charter.md | ⚛️ Frontend |
| Baer | Docs / Release Notes | .squad/agents/baer/charter.md | 📝 Docs |
| Kobayashi | UX / Designer Reviewer | .squad/agents/kobayashi/charter.md | 🎨 UX Gate |
| Scribe | Session Logger | .squad/agents/scribe/charter.md | 📋 Scribe |
| Ralph | Work Monitor | .squad/agents/ralph/charter.md | 🔄 Monitor |

## Project Context

- **Project:** MediaMatch — modern open-source media organizer
- **User:** swigerb
- **Created:** 2026-04-27
- **Source Reference:** https://github.com/barry-allen07/FB-Mod (FB-Mod v4.7.9 open-source reference)
- **Tech Stack:** .NET 11 STS, WinUI 3, Fluent 2, Velopack, OpenTelemetry, Serilog
- **Goal:** Complete rewrite from Java to modern .NET desktop app with enhanced features
- **Universe:** The Usual Suspects

## Model Preferences

**GitHub Copilot** — set by swigerb and persisted in `.squad/config.json`:

- Lead / Architect (Keaton): `claude-opus-5.6`
- Docs / Release Notes (Baer) and Scribe (session logging): `mai-code-2-flash`
- All other agents, including developers, Hockney (testing), Kobayashi and Ralph: `mai-code-2.1` (default)
- Docs-only assignments go to Baer; code and test assignments, including documentation bundled with implementation or tests, stay with the owning developer or tester at the default model. The named specialist overrides above take precedence.

**Claude Code** — set in each charter's `## Model`, which `squad upgrade` copies to `.claude/agents/`:

- Coordinator (`.claude/settings.json`) and Lead / Architect (Keaton): `claude-opus-5-6`
- Developers, tester and reviewers (McManus, Fenster, Hockney, Kujan, Redfoot, Edie, Rabin, Kobayashi, Rai, Fact Checker): `claude-sonnet-5-6`
- Docs, logging and monitoring (Baer, Scribe, Ralph): `claude-haiku-5-5`
