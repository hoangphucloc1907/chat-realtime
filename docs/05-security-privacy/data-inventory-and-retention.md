---
title: "Data inventory, retention periods and lightweight DPIA"
status: approved
related:
  - ./privacy-requests.md
  - ./threat-model.md
  - ../03-design/data-model.md
  - ../04-decisions/ADR-0022-data-retention-deletion.md
  - ../04-decisions/ADR-0023-demo-on-demand-deployment.md
---

# Data inventory, retention periods and lightweight DPIA

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Lists every kind of personal data the system processes: where, why, classification, how long it is kept and how it is deleted (`NFR-032`); assesses the data protection impact (DPIA) at a lightweight level. |
| **Who reads it** | EM/PO; engineers when adding data fields; the author of the privacy policy. |
| **When to update** | When adding a table, field, data store or processor; at every milestone. |

> **Legal note:** the project is a portfolio, designed "as if" operated in Vietnam under the Law on Personal Data Protection (Law No. 91/2025/QH15) and its guiding documents. This document is **not legal advice**; points that need checking against specific provisions are recorded as `OQ` items.

## 1. Classification

| Level | Definition | Examples |
|---|---|---|
| Public | Anyone can see it | Documentation, source code |
| Internal | Other users in the same conversation/workspace | Display name, username, profile picture |
| Confidential | Only the data subject and people with read permission | Message content, files, emails, conversation metadata, IPs, reports |
| Restricted | Exposure causes direct harm | Password hashes, TOTP secrets, tokens, signing keys |

Message content may contain sensitive personal data (health, finances…) entered by users; the system does not analyse content but treats all of it as **Confidential**.

## 2. Inventory

| Data | Store | Classification | Purpose | Retention | How it is deleted |
|---|---|---|---|---|---|
| Email | `identity.users` | Confidential | Sign-in, recovery, security notifications | Until account deletion | Set to `NULL` on deletion |
| Password hash, TOTP secret | `identity.credentials` | Restricted | Authentication | Until account deletion | Row deleted |
| Administrator accounts: email, name, chat account of the same person (ADR-0033) | `identity.users` | Confidential | Sign-in; hiding reports about oneself | While the person is an administrator; the row stays for the audit log | `remove-admin`: credentials and sessions deleted, email and chat account set to `NULL` |
| Display name, username, profile picture, language, settings | `identity.users`, `media` | Internal | Profile | Until account deletion | Overwritten with "Deleted user", picture deleted |
| Usernames that were given up, with the user they belonged to | `identity.username_holds` | Internal | Nobody can take over somebody's old name at once (`BR-001`) | 30 days | Retention job (STORY-1003), until then an expired row is only ignored; account deletion (STORY-1002) |
| Sessions, devices, latest IP, user agent | `identity.sessions`, `devices` | Confidential | Security, `FR-007` | Expired/revoked sessions: 30 days | Retention job |
| Refresh tokens: hashes, and the current one encrypted with a key that only the token before it yields (ADR-0030) | `identity.sessions` | Restricted | Keeping the user signed in | As the session | Row deleted |
| Tickets for the WebSocket (under a hash) and which gateway has a connection of a session: IDs of user, session, device and gateway | Valkey `rt:ticket`, `rt:session` | Restricted | Opening the connection and closing it when the session ends (F01, F16) | 30 s; 120 s after the last connection | Expiry in Valkey |
| Emails sent (address, link with token) | Mailpit, temporary file in the container | Confidential | Demo without real emails | Until the container restarts | Restart |
| Verification/reset tokens (hashed) | `identity.verification_tokens` | Restricted | Verification | Expiry + 1 day | Retention job |
| Conversations, members (for former members also the group name and picture at their removal), read pointers, until when somebody has muted a conversation (only for themselves) | `messaging` | Confidential | Core service | While the conversation has members; archived groups without members: 90 days | Hard delete |
| Reports about received and read messages that are not applied yet (IDs of user, device and conversation, `seq`, time) | Valkey `cmd:receipts` | Confidential | `FR-060`, `FR-071` | Until a worker has applied them, normally less than 1 s | Deleted by the worker with the acknowledgement |
| Message content | `messaging.messages` | Confidential | Core service | Indefinite; recall → content deleted; account deletion → sender anonymised (`OQ-017`) | Overwrite/anonymise |
| Files, images, thumbnails | Object storage `uploads/`, `media/` | Confidential | Service | Same as the containing message; unattached and earlier profile pictures: 24 hours; the original of a picture: seconds | Object deleted |
| About files: name, type, size, uploader, message | `media.attachments`; name, type and size also in `messaging.messages` | Confidential | Service | Same as the containing message | The name is emptied when the file is deleted; the row stays |
| Last seen | `presence.last_seen`; Valkey `presence:state`, `presence:unsaved` | Internal | `FR-062` | Until account deletion; in Valkey 7 days after the last visit. Not stored in PostgreSQL while the person hides their status | Row deleted; expiry |
| Who may see whose status: IDs of people who share a conversation, whether somebody hides | Valkey `user:shares`, `presence:hidden` | Confidential | `FR-063`, `BR-016` | 10 minutes | Expiry |
| Online status, device routes | Redis/Valkey | Internal | Realtime | TTL 60–120 s | Expiry |
| When the page was visible last on each device (IDs of user and device, time) | Valkey `presence:active` | Confidential | `BR-020`: no push to somebody who has the page in front of them. Only the worker reads it; it is never shown to anybody, and also noted for people who hide their status, because it is about their own notifications | 6 minutes after the page was visible last | Expiry |
| Web Push subscriptions: address of the browser at its push service, keys, IDs of user, device and session | `notification.push_subscriptions` | Confidential; the address recognises a browser, so it is in no log and not readable for `app_readonly` | `FR-080` | Until the session ends (one that only expires leaves no event: the worker looks before it sends and deletes the row then), the user turns notifications off, somebody else uses the browser, or the push service rejects it; at most 10 for each person | Row deleted (STORY-1002 for a deleted account) |
| Who has to be told about which conversation: IDs, positions, times | `notification.pending_pushes` | Confidential | `BR-020`: waiting that survives a restart, at most one push in 10 s. No text and no address | 10 minutes after the last look | Row deleted by the worker |
| Text, sender and name of the conversation in a push | The push service of the browser | Confidential | `FR-081`. Encrypted for the browser (RFC 8291): the push service sees only sizes, times and a hash as topic. Not in it when the person has turned the preview off | At most 5 minutes (`TTL`) | By the push service |
| Blocks | `trust.blocks` | Confidential | `FR-090` | Until unblocked or either party deletes their account | Row deleted |
| Reports and content snapshots | `trust.reports` | Confidential | Safety | 1 year after closing | Deleted; if the reporter deleted their account → `reporter_id = NULL` |
| Copies of the pictures of a reported message | Object storage `media`, `evidence/` | Confidential | Evidence that stays when the message is recalled (`BR-023`) | 30 days after closing (`ASSUMPTION`) | Objects deleted |
| Audit log (IDs, actions, IPs) | `platform.audit_logs` | Confidential | Security, accountability | 1 year | Retention job |
| Domain events (with message content) | Redis Streams `events:*`, `platform.outbox_events` | Confidential | Internal integration | Streams: 24 hours once every consumer has confirmed the event, 7 days at most (ADR-0032); outbox: 7 days | Stream expiry; outbox deletion |
| Answers to requests with an `Idempotency-Key` (group name, IDs) | `platform.idempotency_keys` | Confidential | A repeated request creates nothing twice | 24 hours | Retention job (STORY-1003); until then an expired row is only ignored |
| Who wrote in which conversation on which day (IDs, time of the first and last message, no content) | `analytics.conversation_senders` | Confidential | Product metric `KPI-01` | 35 days (`ASSUMPTION`: the 4 weeks of baseline data of success-metrics plus the 7-day window) | Retention job (STORY-1003), until then rows stay; account deletion (STORY-1002) |
| Search index | `search.message_index` | Confidential | `FR-100` | Same as the message | Replaced on edit, removed on recall/deletion. What people search for is not stored |
| Data export packages | Object storage `exports/` | Confidential | `FR-010` | 7 days | Lifecycle rule |
| Application logs (IDs, no content) | Loki | Confidential | Operations | 14 days | Loki retention |
| Traces, metrics | Tempo, Prometheus | Internal | Operations | 7 days / 30 days | Retention |
| Backups (entire DB) | WAL-G → off-host object storage | Confidential | Recovery | Base backups 35 days | Natural expiry; `erasure_log` replayed on restore |
| Local data (messages, conversations, what the other members have received and read) | IndexedDB in the browser | Confidential | Fast opening, offline | Until sign-out | Deleted on sign-out |
| ID of the device (a random number), chosen language and theme | `localStorage` in the browser | Internal | One session per device (`BR-026`), display | Until the user clears the data of the site; also after sign-out (F01) | By the user |
| ID of the user who turned notifications on in this browser; that nobody wants to be asked again | `localStorage` in the browser | Internal | Repairing the subscription without asking, never using one of somebody else (`FR-080`) | The ID until the user turns them off or signs out; "No thanks" until notifications are turned on or the data of the site is cleared | By the client or the user |
| IDs of 1-1 conversations that the user opened in this browser, at most 100 | `localStorage` in the browser | Internal | A conversation without messages is shown only where it was opened (`FR-027`) | Until the user signs out; they stay when the session ends by itself | Deleted on sign-out |

## 3. Processors and where data passes through

| Party | Data | Demo profile | Reference topology |
|---|---|---|---|
| Cloudflare (Tunnel, edge) | All HTTPS traffic, decrypted at the edge | Yes (only during a public demo) | No (own infrastructure's LB) |
| Off-host backup storage (e.g. R2) | DB backups encrypted client-side by WAL-G (libsodium) | Yes | Bucket in another region |
| Browser Web Push services | RFC 8291-encrypted payload, endpoint | Yes | Yes |
| Email provider | Email, links with tokens | No (local Mailpit) | Yes |
| Pwned Passwords (haveibeenpwned.com, behind Cloudflare) | First 5 of 40 characters of the SHA-1 hash of a new password, address of the server; no email and no user | Yes | Yes |
| GitHub | Source code, secrets (GitHub Environments), images | Yes | Yes |

Cross-border data transfer: edge infrastructure and backups may be located outside Vietnam. For the demo's test data the risk is accepted; for real users the filings required by regulation must be prepared (`OQ-023`).

## 4. Lightweight DPIA

### 4.1. Description of the processing

A messaging service for individuals and groups; it processes identification data (email, name), communication content, metadata (who talks to whom, when) and technical data (IP, device). Basis for processing: consent at registration and performance of the service the user requested. Phase 1 has only invited test users (`OQ-005`).

### 4.2. Necessity and proportionality

| Question | Answer |
|---|---|
| Is as little as possible collected? | No phone number, no contacts, no precise location (session location is only approximated from the IP for display and not stored separately); EXIF/GPS is removed from images |
| Is it kept for as short as possible? | Retention periods in section 2; keeping messages indefinitely is inherent in the service, and users can recall them |
| Can data subjects exercise their rights? | View and edit profile; export data; delete account; recall messages ([privacy-requests.md](./privacy-requests.md)) |
| Is it transparent? | The privacy policy states: sent messages are kept (anonymised) after account deletion, backups ≤ 35 days, the demo's edge |

### 4.3. Risks to data subjects

| Risk | Likelihood | Severity | Measures | Residual |
|---|---|---|---|---|
| Message content exposed by an authorization bug | Low | High | TH-01, TH-02, negative tests | Low |
| Account takeover | Medium | High | TH-03, TH-10 | Medium |
| Administrators reading unrelated messages through reports (`RV-020`) | Low | Medium | 20-message limit; only the reported message is shown at first, others on request and without names; every opening audited (F19) | Low |
| Deleted data remaining in backups | Certain (≤ 35 days) | Low | Stated in the policy; `erasure_log` replayed on restore | Accepted |
| Message content remaining (anonymised) after account deletion | Certain | Medium | Stated in the policy; users can recall messages before deletion | `OQ-017` |
| Edge decrypting traffic in the demo | Certain | Low for test data | Invited testers only | Accepted for the demo |
| Data exposed on shared computers | Medium | Medium | IndexedDB deleted on sign-out | Medium |

### 4.4. Conclusion

Within the demo's scope (invited testers, test data), the residual risk is acceptable. **Before opening to real users**, it is mandatory to: close `OQ-017`, `OQ-023`; have a privacy policy and terms; reconsider MFA and malware scanning.

## 5. Personal data breach notification

When a personal data breach is discovered: handle it as SEV1 ([incident-response.md](../06-operations/incident-response.md)); record the time of discovery; assess the scope; notify the competent authority and data subjects within the period set by current regulations (Decree 13/2023/ND-CP formerly set 72 hours; to be checked against the guiding documents of Law 91/2025, `OQ-023`).

## Recommendations & future extensions

1. Add an automated check that "every new column must have a row in the section 2 table" by comparing the column list in migrations with a declaration file.
2. Phase 2: AI-derived data (embeddings, summaries) is personal data; it must be in this table and follow the lifecycle of the original message.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-017` | Does keeping sent message content (anonymised) after account deletion comply with the applicable law? | `BR-021`, privacy policy | Keep, anonymised; applies only to the demo with test users | EM/PO, before there are real users |
| `OQ-023` | Specific obligations under the guiding documents of Law 91/2025 (cross-border transfers, breach notification period, impact assessment filings) | Sections 3, 5 | Not applied to the demo; to be checked when there are real users | EM/PO, before there are real users |
