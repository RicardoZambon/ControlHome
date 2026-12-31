# Phase 3, milestone 3.2: home modes, presence and notifications

Status: built, in review. This milestone builds on the engine of [milestone 3.1](phase-3-automation.md).

## Goal

- The home has a **mode**: home, away, night or vacation.
- The home knows its **people**, and whether each one is at home. A person says it by hand, or a device says it.
- Automations can react to both, and can set the mode.
- **Notifications** are stored for each person. Nobody misses one because no page was open.

## Rules that never bend

1. **The person decides.** Somebody with an account switches their own tracking and sharing on. An Admin cannot do it for them.
2. **Private by default.** A new person is not tracked and not shared.
3. **What is hidden is hidden everywhere**: people list, device pages, live updates, history, automation runs, notifications, audit log and logs.
4. **Presence alone never opens anything.** A safety-critical command needs the Admin's approval from 3.1. On top of that, the arrival must come from a device, not from a button on a page.
5. **Silence is not absence.** A device that stops reporting never makes a person "away".

## Who sees where a person is

| | Shared with the household | Private |
|---|---|---|
| The person | yes | yes |
| Admin | yes | no (yes for a person without an account, e.g. a child) |
| Member | yes | no |
| Viewer | no | no |

A Viewer is often a guest or a tablet on the wall, so Viewers see only themselves.

**How a person turns it off.** Two switches on their own card on the People page:

- **Share with the household** off: only the person sees their state.
- **Use my devices** off: the devices no longer count and the state becomes unknown. The person can still set it by hand.

Both work at once, and also for the past: old automation runs that mention the person disappear for everybody, the
person included.

**An Admin** adds and deletes people and picks their devices. The person gets a notification when their devices change or when they are removed. An Admin can switch sharing or tracking off for somebody, never on. Only the person can unlink a device from their card. Until then an Admin cannot remove it, delete the card or replace the device: each of these would show where the person is. The account of a person is chosen once and stays. When the account is deleted, the person goes with it, so a private person never turns into one that the Admin manages.

**The device behind a person.** Today everybody can open the page of a phone and read "present". So a device that is linked to a person shows no values, no availability and no history to anybody. Runs of automations that show a value of it, from before it was linked, are hidden too. No new history is recorded while it is linked. Automations cannot use its values directly; they use the person.

**Limits we state openly.** The owner of the server can read the database. A light that an automation switches on is visible to all. A notification that somebody already received stays with them. When a device is
no longer linked to a person, its values, its older history and those older runs are visible again.

An Admin still controls the server and its devices. So these ways remain: a phone that was never linked is a device like any other, and an Admin can link it to a person without an account. The same phone seen through a second integration is a second device. Deleting the account, or deleting the integration and adding it again, ends the link. The audit log names the automation that sent a command or changed the mode, and Admins can read it.

## A phone that loses its connection

- **Home** counts at once, as soon as one device reports it.
- **Away** counts only when *every* device of the person has reported "not present" without a break for the person's waiting time: 10 minutes, adjustable from 1 to 60.
- A device that is offline or unknown stops the wait. After that, and after a start of the app, its old value does not count until it reports again. The person keeps the last state and the page says that it is not confirmed.
- The wait is measured in elapsed time. A correction of the clock neither ends nor extends it.
- A restart starts the wait again. It never reports an arrival or a departure by itself.

**By hand and by device.** A choice by hand holds until the devices report something *new*. Example: somebody chooses "away" while the phone is still at home. The phone then leaves (nothing changes) and comes back: now they are at home.

If the database fails while the links between people and devices are read, every presence sensor counts as somebody's phone until they are read again. The app tries every 30 seconds.

## Presence and safety-critical commands

The same holds for a control on which an Admin turned on "Ask for the safety PIN".

| What starts the run | May it unlock, open or disarm? |
|---|---|
| A device reports that the person arrived | Only with the Admin's approval, given with their PIN |
| The person sets "home" by hand | No, also not with an approval |
| The home mode changes, or the mode is a condition | No. Saving such an automation is refused |
| "Somebody" arrives, or "anybody is home" as a condition | No. The Admin must name the person, because the household grows when somebody starts to share |
| Any trigger, with a condition on a state set by hand | No |
| Any trigger, with a condition on a person whose devices are silent | No. The state counts as unknown, so the condition is not met |
| A wait ("the light is on for 1 minute") that goes on after the app restarted or the trigger changed | No. Nobody knows any more what began it |
| A run that itself started in one of these ways ("Ana arrives, by hand" switches on a light, and the light starts the next one) | No. The mark passes on for as long as a change counts as caused by a run: 30 seconds, also over the mode |

Without this, a Viewer could press "I am home" from anywhere and open the door. The mode is excluded because every Member may set it. The run then says that no device proved the start.

Two limits remain. A light that such a run switched on is a normal light 30 seconds later. And a condition on the light itself ("only if the light is on") does not know who switched it on. So approve only automations whose triggers and conditions you trust.

Changing the devices of a person changes who can open the door. So it needs the Admin's PIN when an approved automation uses presence. A device that belongs to a person cannot be replaced.

## Automations

| Part | New |
|---|---|
| Triggers | `mode` (changes to a mode), `presence` (a person arrives or leaves) |
| Conditions | `mode` (is), `presence` (a person is at home or away) |
| Actions | `mode` (set the mode) |

Without a person, `presence` means the household: "arrives" is the first one who comes home, "leaves" is the last one who goes, "home" is anybody, "away" is everybody.

- Only people who share count. Switching sharing on or off is not a movement and starts nothing.
- One person with an unknown state makes "everybody is away" unknown, and unknown never counts as met.
- A mode set by a run counts for loop protection like a command.
- A run remembers which people it looked at. Only somebody who may see all of them sees the run and gets its notifications.

## Notifications

- One row per recipient, so each person reads and deletes their own.
- Recipients are all active accounts; for a run that looked at people, only the accounts that may see them.
- **No repeats.** The same message of the same automation, still unread, becomes "3 times" on one entry. It pops up again only after five quiet minutes.
- Pages show new ones live. After a lost connection the page loads the list again and pops nothing up twice.
- Kept for 90 days, at most 200 per person.
- Sending outside the app (Telegram, ntfy, web push) is milestone 5.3. Finding phones on the network is 4.4.

## Backup

People come back with their devices, but always private. A file cannot share somebody. Somebody who already has a card in the new home keeps it: the devices are linked to it, the automations use it, and the person gets a notification. The current state, the mode and notifications are not part of a backup.

## Decisions

| Question | Decision | Why |
|---|---|---|
| Fixed or free modes? | Four fixed ones | Enough for the common cases; no texts to translate, no broken references |
| Does presence change the mode? | Not by itself; an automation template does it | One place for rules, and it shows in the runs |
| Who sets the mode? | Admins and Members | Like controlling a device |
| Does a private person count as "everybody"? | No | Otherwise the result would reveal their state; the page tells them |
| Which movements start an automation? | Only one that a device was seen making: from away to home, or back | A first value, a restart or a new link is not a movement |
| Who is told about a movement? | Only pages of accounts that may see the person | Even an empty message would say that somebody moved |
| When is a notification read? | When its page shows it | No extra button to press |
| What does "delete read ones" delete? | Those that were read before the page was opened | The new ones may not have been looked at yet |
| Hide the tracker per user or for all? | For all | One rule in one place, no live update can reach the wrong page |

## Steps

1. Domain: modes, people, presence rules, new parts of a definition. Tests first.
2. Engine: triggers, conditions, action, runs without permission. Tests first.
3. Database, services and endpoints for the mode and people; the tracker of a person is hidden.
4. Notification center: stored, per person, repeats merged, retention.
5. Backup, device replacement, account deletion.
6. Web: People page, mode picker, notification center, automation editor. English and Portuguese.
7. E2E spec, independent review, documentation.
