# Ceremonies

> Team meetings that happen before or after work. Each squad configures their own.

## Design Review

| Field | Value |
|-------|-------|
| **Trigger** | auto |
| **When** | before |
| **Condition** | multi-agent task involving 2+ agents modifying shared systems |
| **Facilitator** | lead |
| **Participants** | all-relevant |
| **Time budget** | focused |
| **Enabled** | ✅ yes |

**Agenda:**
1. Review the task and requirements
2. Agree on interfaces and contracts between components
3. Identify risks and edge cases
4. Assign action items

---

## Retrospective

| Field | Value |
|-------|-------|
| **Trigger** | auto |
| **When** | after |
| **Condition** | build failure, test failure, or reviewer rejection |
| **Facilitator** | lead |
| **Participants** | all-involved |
| **Time budget** | focused |
| **Enabled** | ✅ yes |

**Agenda:**
1. What happened? (facts only)
2. Root cause analysis
3. What should change?
4. Action items for next iteration

---

## UI Review Gate

| Field | Value |
|-------|-------|
| **Trigger** | manual |
| **When** | after |
| **Condition** | only when swigerb explicitly requests a UX review of a change touching `*.xaml`, `*.xaml.cs`, resource/theme dictionaries, window chrome/navigation, or UI-state view-model logic. Never start it automatically for a UI change |
| **Facilitator** | kobayashi |
| **Participants** | kobayashi + the implementing specialist |
| **Time budget** | focused |
| **Enabled** | ✅ yes |

**Agenda:**
1. Kobayashi loads `winui-design` and `winui-code-review` (plus `winui-ui-testing` when a runnable disposable target exists)
2. Kobayashi runs the EVERY UI CHANGE checklist from `.squad/agents/kobayashi/charter.md`
3. Kobayashi reports Blocker/Major/Minor findings with file:line and concrete fixes; required tools that are unavailable are marked BLOCKED/not verified
4. Any Blocker means no merge; a different agent from the original author owns the fix per the Reviewer Rejection Protocol

---

## UI Proposal Review

| Field | Value |
|-------|-------|
| **Trigger** | manual |
| **When** | before |
| **Condition** | only when swigerb explicitly requests a UX review of a planned non-trivial UI change (new or reworked page/layout, navigation, title bar/chrome, theme or resource dictionaries, new controls). Never start it automatically |
| **Facilitator** | kobayashi |
| **Participants** | kobayashi + the implementing specialist |
| **Time budget** | focused |
| **Enabled** | ✅ yes |

**Agenda:**
1. Kobayashi loads `winui-design` and reviews the proposed layout, controls, typography, spacing and theme resources
2. Query BOTH Microsoft Learn AND Uno Platform docs for each control/property choice. If either required documentation tool is unavailable, that choice is BLOCKED / not verified and is not approved
3. Agree on accessibility (names, focus visuals, keyboard-only flow) and Light/Dark/High Contrast expectations up front
4. Record approval or required changes; the UI Review Gate runs afterward only if swigerb requests it

