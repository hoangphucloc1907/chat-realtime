---
title: "Privacy request procedures (access, rectification, export, erasure)"
status: approved
related:
  - ./data-inventory-and-retention.md
  - ../04-decisions/ADR-0022-data-retention-deletion.md
  - ../03-design/message-flows.md
---

# Privacy request procedures

## Purpose & audience

| | |
|---|---|
| **What this document covers** | The step-by-step procedure for exercising data subject rights: access, rectification, data export and account deletion, including requests that arrive outside the application and restores from backup. |
| **Who reads it** | Operators (handling requests); engineers (implementing `IPersonalDataHandler`). |
| **When to update** | When adding a module with personal data; when changing retention periods. |

## 1. Overview

| Right | How it is exercised | System time limit | FR |
|---|---|---|---|
| Access | The application shows the profile, sessions and conversations; data export package | Immediate | FR-006, FR-007 |
| Rectification | Edit the profile in the application | Immediate | FR-006 |
| Export (access, portability) | `POST /v1/me/data-exports` | ≤ 48 hours | FR-010, BR-022 |
| Erasure | `POST /v1/me/deletion` | 30-day grace period, deletion completed ≤ 24 hours after it; backups ≤ 35 days | FR-011, BR-021, NFR-031 |
| Withdraw sent messages | Recall each message | Immediate | FR-048 |
| Object to notifications | Turn off push, turn off previews | Immediate | FR-028, FR-082 |

## 2. Data export

1. The user makes a request; the system creates `privacy_requests (export, queued)`; if a request is already running → `409`.
2. The worker calls each module's `ExportAsync(user_id)` in order; each module returns a JSON part and a list of objects:

| Module | Exported content |
|---|---|
| Identity | Profile, email, settings, usernames still held after a change, list of sessions/devices (no hashes or tokens) |
| Messaging | List of conversations I take part in (title, join/leave times); **messages I sent** (content, time, conversation); my reactions |
| Media | Files I uploaded that still exist |
| Notification | List of push subscriptions (device, time) |
| Trust & Safety | List of people I blocked; reports I submitted (without the snapshots of other people's messages) |
| Presence | Last seen |
| Analytics | Nothing of its own: the days on which I wrote in a conversation follow from the messages I sent, which are in the part of Messaging |

3. Package `exports/{request_id}.zip` (JSON with a `README` explaining the fields), store it in a private bucket; email a download link (presigned, 7 days); audit `privacy.export.completed`.
4. Messages sent by other people are **not** in the package (they are those people's data, `RV-004`); the data export screen explains this.

## 3. Account deletion

1. The user confirms with their password → `pending_deletion`, all sessions revoked, hidden from search; confirmation email with instructions for cancelling.
2. Within 30 days: signing in → the user is asked whether to cancel (`DELETE /v1/me/deletion`).
3. When the grace period ends, the `erase` job calls each module's `EraseAsync(user_id)` (idempotent, records `progress`):

| Order | Module | Action |
|---|---|---|
| 1 | Messaging | Leave all groups (transfer ownership per `BR-007`, create system messages); 1-1 conversations are kept for the other person; sent messages keep their content, the sender is shown as "Deleted user"; reactions deleted |
| 2 | Media | Delete all uploaded files (related messages show "file no longer available"); delete the profile picture |
| 3 | Notification | Delete push subscriptions |
| 4 | Trust & Safety | Delete blocks by/of this person; reports submitted by this person: `reporter_id = NULL` |
| 5 | Presence, Search | Delete `last_seen`; the search index is kept (the messages remain) but no longer has the sender's name |
| 6 | Analytics | Delete the rows of `conversation_senders` with this sender (past values of `KPI-01` can become smaller) |
| 7 | Identity | Delete email, credentials, sessions, devices, tokens, held usernames; `display_name = "Deleted user"`, `username = NULL`, `status = deleted` |

4. Write `erasure_log (user_id, erased_at)`; `privacy_requests completed`; event `user.deleted`.
5. Verification: an e2e test creates a user with every kind of data → deletes them → queries every schema by `user_id` and finds only the permitted (anonymised) rows.

## 4. Requests arriving outside the application

People who cannot sign in (forgotten email, suspended account) send a request through the project's contact channel:
1. Verify identity with the registered email (send a confirmation link to that address); if it cannot be verified, do not proceed.
2. The operator runs the corresponding CLI command (`privacy export|erase --user-id`) to create the same kind of `privacy_requests`; audit with `actor_type = admin`.
3. Respond within the time limits in section 1.

## 5. Restore from backup

Before reopening the service after a restore (runbook [RB-07](../06-operations/runbooks.md#rb-07-postgresql-unavailable-and-restore-from-backup)):
1. Take the `erasure_log` list from the latest logical backup made **after** the restore point, or from the export kept outside the DB (the deletion job also writes `erasure_log` to a file in object storage).
2. Run `EraseAsync` again for each `user_id`.
3. Audit `privacy.erasure.replayed`.

## Recommendations & future extensions

- Add "also delete the messages I sent" as an option when deleting an account if `OQ-017` concludes that it is needed.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-017` | See [data-inventory-and-retention.md](./data-inventory-and-retention.md) | Section 3 | Keep messages, anonymised | EM/PO |
