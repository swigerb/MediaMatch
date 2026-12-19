# Media Match: Windows ARM64 validation summary

**Candidate V desktop: BLOCKED. Candidate V CLI: PASS.** The desktop and CLI checks used different builds. No human or independent release sign-off is claimed.

| Scope | Result |
|---|---|
| Candidate V CLI | Native execution, help, scan, keyless matching, reviewed dry-run, Move and Undo passed. Applying without confirmation or with an occupied destination was refused. |
| Candidate V source | The regular test suite had 3,083 passes, no failures and 10 skips. Separate probes reproduced two response-file fixture failures when the temporary path contained spaces, and an opt-in test that assumed a single search result. |
| Early desktop build | Copy and Move matched the reviewed destinations. Undo restored the originals. Repeating Copy created no additional work. The console picker cancelled successfully in all ten trials. |
| Candidate V desktop | The exact installer was not tested on a clean disposable image. Do not carry the early desktop results forward. |

## Retest priorities

- **#181, #191:** Escape from automatic match recovery moved focus to Add files. Manual recovery returned to the correct row action. Successive History reverts moved focus to Export. A later refusal left a stale success message visible.
- **#74, #195:** Undo Batch returned focus to navigation. At the minimum window size, Choose folder was clipped and Skip was offscreen. Existing destinations were preserved.
- **#238:** Checked-file recovery preserved unchecked and edited outputs in the tested cases. Result focus and compact layout still need review. The Replace workflow was not exercised.
- **#243:** Assert that the window is maximized, not merely that a state change was requested. Do not wait for a Settings button that appears only after an edit.

Keep #210 and #215 open pending the required desktop validation and approvals. See [structured results](observations.json) for the distinct test scopes.
