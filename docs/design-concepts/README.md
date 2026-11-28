# AdminCore — UX concepts for RC.3.2 and RC.4

**Status: conceptual references only. Not production code, not final design, not screenshots of the running product.**

These standalone HTML mockups recreate the interaction ideas discussed with the operator. They use fictional data and local JavaScript only; no API, authentication, real persistence, or external dependencies. Open them locally in a browser (GitHub may display source rather than execute HTML).

## RC.3.2 — [interactive concept](rc3.2.html)

- Align Web and native Avalonia Desktop user-editor structure: Profile / Permissions / Visibility.
- Keep header and tabs stable; pin the save/cancel footer to the available editor viewport. Only the central parameters area scrolls. The footer must not move vertically when switching tabs, regardless of content length. Adapt to window size and DPI; reserve room for the status and actions, avoid layout jumps and clipping.
- Preserve one draft across inner tabs; show yellow counts of actually changed parameters per tab and total; reverting a value removes its change count. Save all tabs explicitly; discard restores the last confirmed server values. Global navigation (other account, group, module, exit) prompts Save and continue / Discard / Stay; on failure retain edits, do not navigate. No autosaving permission changes.
- Account catalog clearly marks inactive accounts without replacing login. Fix clipped select text. Theme selection has its own coherent section with light/dark miniature previews; preserve actual theme preferences.
- Also fix native mention caret position and move draft indicator to the form header, accurately describing its temporary lifetime. These two issues are not simulated in this HTML.

## RC.4 — [interactive concept](rc4.html)

- A separately installable Notifications module, own database; no required sidebar entry. Generic shell extension zones for toolbar and profile settings, optional full history reachable via bell.
- Bell appears only when installed/enabled/authorized; unload UI and stop polling when unavailable. Real extension contract must be generic, not hardcoded to Notifications. Prove with an independent fixture and unchanged host binaries.
- Center with unread count, read state, personal/information/critical events, filters, optional Windows notices while client runs. Source modules generate meaningful events, not every telemetry poll. Permissions, privacy, retry/deduplication and failure isolation belong to production design.
- Task Manager owns optional default assignee setting; active user with management permission, fallback unassigned, no retroactive reassignment. Scheduling is future work.
- All data and simulated delivery in the mockup are fictional; it does not deliver actual Windows notifications.

## Guidance for Codex

Do **not** copy these prototypes pixel-for-pixel or paste their CSS/JS into the production client. Preserve AdminCore's existing design system, actual data, authorization, native Avalonia architecture and Web Components. Use the concepts to understand layout, visual hierarchy, interaction and intended behavior. Adapt sizes, spacing, typography, icon set and component implementation to each client. The approved requirements and actual runtime tests take precedence over any mockup details. The prototypes intentionally simplify many business rules and are not acceptance evidence.

RC.3.2 must be finished and accepted before RC.4 begins. Do not merge this reference branch into main or deploy the HTML as application UI.