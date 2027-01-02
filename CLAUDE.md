# MediaMatch

Project conventions are shared with GitHub Copilot. Read them first:

@.github/copilot-instructions.md

<!-- squad:begin (managed by Squad; do not edit between markers) -->
## Squad

This project uses Squad. Run `claude --agent squad --mcp-config .mcp.json` (interactive Claude Code does not load project-scoped `.mcp.json` servers until approved, so pass the config explicitly; or delegate to the `squad` subagent) to work with the team defined in `.squad/team.md`. Shared state is served by the `squad_state` MCP server in `.mcp.json`.
<!-- squad:end -->

## MediaMatch rules for Squad on Claude Code

These rules win over the Squad block above, `.claude/agents/squad.md` and the Squad skills.

- **Branches:** `dev` and `main` are the only long-lived branches. Start work from `dev` and open pull requests against `dev`; a pull request from `dev` to `main` then ships it. Merge that one with a merge commit, not a squash, so the two branches keep a shared history. Releases run from `main` only. Do not create the `insiders` or `preview` branches that Squad's `git-workflow` skill describes.
- **Member models:** when you spawn a member, omit `model` so the member's own `.claude/agents/<member>.md` model applies, unless the user names a model for that spawn. The models in `.squad/config.json` are for GitHub Copilot. Do not pass the session model to members.
- **Keep Copilot working:** do not change `.squad/config.json` models, `.github/agents/`, `.github/skills/` or `.github/hooks/` to suit Claude.
- **UX review:** Kobayashi reviews only when swigerb asks for it. The XAML audit hook runs in Copilot only, so rely on the `ux-audit` pull request check for UI changes made here.
- **Releases:** cut every Media Match release with [docs/releasing.md](docs/releasing.md), including the WACK check before every Store submission. Squad's `release-process` and `versioning-policy` skills describe how the Squad tool itself is released; don't follow them here.
- **Upgrading Squad:** `squad upgrade` replaces this repository's customized `squad-heartbeat.yml`, its template and `ralph-reference.md`. It also brings back the Copilot co-author trailers removed from `issue-lifecycle.md` and the `pr-review-response` skill. Restore all of these afterwards and delete the `.local-backup` files. It also adds back the placeholder workflows `squad-ci.yml`, `squad-release.yml`, `squad-docs.yml`, `squad-preview.yml`, `squad-insider-release.yml` and `squad-promote.yml` under `.github/workflows/`; delete them again, because they only print "No build commands configured" or serve the `insider` and `preview` branches this repository doesn't have. Use `@bradygaster/squad-cli`; plain `npx squad` is a different package.
