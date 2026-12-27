# Phase 3 — Automation Implementation Plan

**Goal:** The home reacts on its own. An Admin builds scenes and automations in a form. ControlHome runs them, protects
against loops, and shows what happened in each run.

**Scope of this plan:** milestone 3.1 (engine MVP). Milestone 3.2 (home modes, presence, notification center) gets its own
section when it starts.

**Spec:** [`architecture.md`](../architecture.md) (Automation engine, Safety-critical commands) and
[`roadmap.md`](../roadmap.md).

## Rules that never bend

1. Every device command goes through `DeviceCommandService`. The engine has no other way to reach a device.
2. A safety-critical command runs from an automation or scene only when an Admin allowed it, and allowing it needs the
   Admin's safety PIN. The audit log records it.
3. A person who starts a scene or automation by hand gives their own PIN when it holds a safety-critical command.
4. Only the process with the runtime lease runs automations. A standby refuses changes.
5. The engine takes its time from the runtime clock, so tests can move it.

## Decisions

Nobody reviewed these before the build. Each one can be changed later.

| Topic | Decision | Why |
|---|---|---|
| Triggers | Time of day, sun, state and numeric threshold. Any automation can also be run by hand. | The milestone's list. Cron is left out: time plus weekdays covers the home cases. |
| Notify | The message appears on every open ControlHome page and stays in the run trace. Nothing is stored for people who were away. | The notification center is 3.2. The builder says this next to the field. |
| Broken references | The automation stays on. Its page shows what is missing, and the step fails in the trace. | One removed lamp should not stop the other lamps. This replaces the earlier "disable it" rule. |
| Conditions | The API accepts a tree of all / any / not. The form edits one flat list. It keeps a deeper group unchanged. | The form stays simple and never loses data. |
| Unknown values | A condition on an unknown value is not met, also inside "not". | It is safer to do nothing. |
| Run by hand | Conditions are skipped. A disabled automation can be run too. | It is how people test the actions. |
| Who may do what | Admins edit and switch on or off. Members run. Viewers read. | Same split as devices. |
| PIN when saving | Every save with "allow safety-critical commands" on needs the PIN. One PIN covers one save or one run. | A later edit could point to another door. |
| Backup | Scenes and automations are in the backup (format version 2; version 1 still imports). Safety permission is removed on import, and those automations are imported switched off. | An edited backup file must not grant it. |
| Run history | The last 50 runs and the last 20 "conditions not met" results of each automation. | Small and enough to debug. |

## Behaviour

- **Time zone:** the home's zone. A time that does not exist on a clock change day runs when the gap ends. A time that
  happens twice runs once, the first time.
- **Sun:** computed from the home's latitude and longitude. Without them, a sun trigger cannot be saved. On days without
  a sunrise or sunset, nothing runs.
- **Late timers:** a time or sun trigger that is up to 15 minutes late still runs. After that it is skipped. Triggers
  missed while the app was down are never replayed.
- **State:** runs on a change. A value restored from the database is not a change. Going from unknown to a value is not a
  change.
- **Threshold:** runs when the value crosses into the range, not on every value inside it.
- **"For" time:** the state must hold for that time. After a restart, a state wait continues from when the state last
  changed. A threshold wait needs a new crossing, because the start of the old one is not known.
- **Modes:** `single` ignores a trigger while a run is active. `restart` stops the active run and starts again.
- **Restart of the app:** runs that were active are marked as interrupted. They do not continue.
- **Loop protection:** a run caused by another run is one level deeper. A run deeper than 5 is refused. More than 30 runs
  in one minute switch the automation off, with a message and an audit entry.
- **Cause of a change:** a change on a device counts as caused by a run for 30 seconds after that run sent it a command.

## Tasks

- [ ] **A. Domain:** definition records (triggers, conditions, actions), entities, JSON.
- [ ] **B. Engine** (`ControlHome.Automation`, references Domain only): sun times, schedule, matching, conditions, runs,
  loop protection. Tests first, with a fake clock.
- [ ] **C. Persistence:** tables, migration, run recorder with pruning, reset, backup, device replace.
- [ ] **D. Runtime:** ports over the state cache and `DeviceCommandService`, start and stop with the lease.
- [ ] **E. API:** scenes, automations, run, runs; roles, PIN, validation; integration tests.
- [ ] **F. Web:** lists, scene and automation builder, templates, run trace, messages; en and pt-BR; unit tests.
- [ ] **G. E2E:** `sunset-automation` with the test clock; screenshots.
- [ ] **H. Review:** independent bug review, fixes, docs.

## Review focus

1. Clock changes, time zones and polar days.
2. No duplicate run after a restart, an edit or a clock step.
3. No way around the PIN: indirect scenes, runs by hand, imports, role checks.
4. Loops between two automations.
5. The engine keeps working when the database is slow or down.

## Not in 3.1

Cron, wait-for, if/choose, queued and parallel modes, webhook and presence triggers, home modes, the notification center,
message placeholders, "after sunset" as a condition.
