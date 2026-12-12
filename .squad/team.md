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

Set by swigerb (2026-12-12) and persisted in `.squad/config.json`:

- Lead review, orchestration and releases (Keaton): `claude-opus-5.5`
- UX / Designer Reviewer gate (Kobayashi): `claude-opus-5.5`
- Implementation (Fenster, McManus, Kujan, Redfoot, Edie, Rabin): `mai-code-2`
- Tests and documentation (Hockney, Baer): `mai-code-2-flash`
