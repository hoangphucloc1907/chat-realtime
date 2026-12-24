---
title: "ADR-0022: Data retention and deletion: grace period, anonymisation, expiry in backups"
status: approved
adr_status: accepted
related:
  - ../01-requirements/srs.md
  - ./ADR-0006-message-storage.md
  - ./ADR-0012-file-storage.md
---

# ADR-0022: Data retention and deletion

## Purpose & audience

Fixes how account deletion, message recall, retention periods and data in backups are handled. Audience: engineers, Security Engineer, authors of `data-inventory-and-retention.md` and `privacy-requests.md`.

## Context

- `FR-010`, `FR-011`, `FR-048`, `BR-011`, `BR-021`, `BR-022`; `NFR-031`, `NFR-032`.
- Clarifying question 7 (default): messages are kept indefinitely; deleting an account anonymises the sender and deletes their files.
- Vietnam's Law on Personal Data Protection (`CON-006`) gives data subjects the right to request deletion; messages in shared conversations are also the recipients' data.
- Individual rows in backups cannot be modified.

## Decision drivers

1. Carry out the user's right to deletion in a verifiable way.
2. Do not break other people's conversation history (order, `seq`, replies).
3. Handle data in backups.
4. Simple to operate.

## Options

**A. Immediate hard deletion** of all data, including sent messages.
**B. Grace period + anonymisation:** after the grace period, profile data and files are deleted; messages sent in shared conversations keep their content but are detached from the identity; backups expire naturally.
**C. Crypto-shredding:** each user's data is encrypted with a separate key; deleting the key deletes the data, including in backups.

## Comparison

| Criterion | A. Immediate hard deletion | B. Grace period + anonymisation | C. Crypto-shredding |
|---|---|---|---|
| Operational complexity | Low | Medium | High (per-user key management) |
| Performance | Good | Good | Decryption on every read; affects search |
| Scalability | Good | Good | Medium |
| Cost | Low | Low | High |
| Risk | `seq` gaps, broken replies; accidental deletion is unrecoverable | Backups keep data for up to ≤ 35 days | Losing a key means losing data; complex |
| Lock-in | None | None | Depends on the key management system |
| Maturity | High | High (the model of many chat apps) | Medium |
| Hiring difficulty | Easy | Easy | Hard |

## Decision

Choose **B**.

**Account deletion (`BR-021`):**
1. Request → state `pending_deletion`, all sessions revoked, profile hidden from search immediately.
2. After 30 days (`ASSUMPTION`) → a worker job calls each module in turn through the interface `IPersonalDataHandler.EraseAsync(user_id)` (an extension point: a new module only has to implement the interface):
   - Identity: deletes email, password hash, profile, sessions and devices; keeps one `users` row with `status = deleted` and the display name "Deleted user" so that foreign keys do not break.
   - Messaging: leaves all groups according to `BR-007`; sent messages keep their content and `seq`, and `sender_id` still points to the `deleted` row.
   - Media: deletes all uploaded files (including those in messages); the related messages show "file no longer available".
   - Notification: deletes push subscriptions. Presence: deletes keys. Trust & Safety: keeps related reports for their retention period and anonymises the reporter.
   - Audit log: kept for the audit log's retention period (`NFR-027`), because it is a security obligation; it contains only IDs.
3. Each step is idempotent; progress is stored per module so that it can be rerun.

**Message recall (`BR-011`):** erase `content`, `fallback` and `metadata` (overwritten), set `deleted_at`, delete attachments, remove from the search index; the message row is kept as a tombstone with `seq`, `sender_id` and `created_at`.

**Retention periods** (`ASSUMPTION`; full table in `data-inventory-and-retention.md`):

| Data | Period |
|---|---|
| Messages, files in messages | Indefinitely while the conversation has members; `archived` groups without members are deleted after 90 days |
| Expired/revoked sessions | 30 days |
| Published outbox rows | 7 days |
| Application logs | 14 days |
| Audit log | 1 year |
| Abuse reports | 1 year after closing |
| Data export packages | 7 days |
| PITR backups | 30 days; daily logical backups are kept for 35 days |

**Backups:** backups are not modified. Deleted data disappears from backups after ≤ 35 days (`NFR-031`). When restoring from a backup, the list of deletions carried out after the backup was taken (table `erasure_log`, containing only IDs and kept for ≥ 35 days) is replayed before the service reopens. This policy is stated clearly in the privacy policy.

## Consequences

- Positive: other people's conversation history does not break; the right to deletion is carried out verifiably; simple operations.
- Negative: the content of sent messages remains after account deletion (anonymised), which must be made clear to users. Data exists in backups for up to 35 days.
- Follow-up: the deletion job has an end-to-end test; the restore runbook includes a step for replaying `erasure_log`.

## Conditions for revisiting

- Legal advice requires deleting the content of sent messages too: add the option "also delete the messages I sent" (bulk recall).
- Data must be removed from backups faster than 35 days: move to C for files and message content.

## Recommendations & future extensions

- Phase 2: derived data (embeddings, summaries) MUST implement `IPersonalDataHandler` and be deleted together with the original message.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-017` | Does keeping the content of sent messages (anonymised) after account deletion comply with the applicable law? | `BR-021`, privacy policy | Keep, anonymised; reassess in the DPIA (step 7) | EM/PO, in step 7 |
