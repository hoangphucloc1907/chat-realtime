---
title: "Domain events catalogue"
status: approved
related:
  - ./contracts/schemas/events.schema.json
  - ../04-decisions/ADR-0014-transactional-outbox.md
  - ./domain-model.md
---

# Domain events catalogue

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Lists every domain event (`EVT-xxx`): who emits it, when, on which stream, its schema, consumers, ordering rules and privacy. It is the contract for all current and future consumers (search, AI pipeline, webhooks, analytics). |
| **Who reads it** | Engineers writing producers or consumers; Phase 2 designers. |
| **When to update** | When adding an event, a version or a consumer; in the same PR as `events.schema.json`. |

## 1. Conventions

- **CloudEvents 1.0** envelope (JSON): `specversion`, `id` (= `outbox_events.id`), `source` (`/chat-core/{context}`), `type`, `subject` (aggregate ID), `time`, `datacontenttype`, `dataschema`, `data`; extensions `workspaceid`, `traceparent` (ADR-0014).
- `type` = `chatcore.{context}.{entity}.{action}.v{n}`; `dataschema` = `https://schemas.chat-core.local/events.schema.json#/$defs/{Name}V{n}`.
- Redis Streams: `events:identity`, `events:messaging`, `events:media`, `events:trust`.
- **At-least-once**; consumers are idempotent by `id`. **No strict ordering is promised** between events (`RV-007`); consumers that need ordering use `seq`, `mod_seq`, `membership_version` in `data`.
- **Copies are normal, not only after a failure:** every start or takeover of the relay publishes the events of the last 10 s before it again (ADR-0027). The framework skips what a consumer has completed; an event that is being handled at that moment can run twice, so the work of a consumer MUST be safe to repeat, and its story tests this.
- Additive changes stay within the same `v{n}`; breaking changes are published in parallel as `v{n+1}` for at least one release.
- Events are written in the **same transaction** as the change (outbox). High-frequency signals that are not important state (receipts, presence, typing) are **not** domain events.

## 2. Catalogue

| ID | `type` | Producer | When | `data` (schema) | Consumers |
|---|---|---|---|---|---|
| `EVT-001` | `chatcore.identity.user.registered.v1` | Identity | An address was registered for the first time; the account has no password and no name yet | `UserRegisteredV1` | Identity (sends the verification email), Analytics |
| `EVT-002` | `chatcore.identity.user.email_verified.v1` | Identity | Registration completed: email verified, password and names set | `UserEmailVerifiedV1` | Analytics (`KPI-02`, `03`) |
| `EVT-003` | `chatcore.identity.user.profile_updated.v1` | Identity | Name, username, picture or status hiding changed; `changed` names the fields, never their values. Not for the language and the push preview, which concern nobody else, and not for the names set in a registration (`EVT-002`) | `UserProfileUpdatedV1` | Presence (status hiding); profile cache, which does not exist yet |
| `EVT-004` | `chatcore.identity.session.revoked.v1` | Identity | Sign-out, remote sign-out, password change, token reuse detected, suspension, deletion | `SessionRevokedV1` | RealtimeControl (closes connections with `4003`), Notification (deletes the push subscription that the session stored or confirmed last) |
| `EVT-005` | `chatcore.identity.user.locked.v1` | Identity (command from Trust & Safety) | Suspended by an administrator | `UserLockedV1` | RealtimeControl (closes all connections with `4003`); user lookup (`/v1/users/lookup`) reads `status` directly, so it needs no consumer |
| `EVT-006` | `chatcore.identity.user.unlocked.v1` | Identity | Suspension lifted | `UserUnlockedV1` | — |
| `EVT-007` | `chatcore.identity.user.deletion_requested.v1` | Identity | Account deletion requested | `UserDeletionRequestedV1` | Analytics |
| `EVT-008` | `chatcore.identity.user.deletion_cancelled.v1` | Identity | Cancelled during the grace period | `UserDeletionCancelledV1` | — |
| `EVT-009` | `chatcore.identity.user.deleted.v1` | Identity | Deletion completed in every module (ADR-0022) | `UserDeletedV1` | Cache (deletes the profile), Analytics |
| `EVT-010` | `chatcore.messaging.conversation.created.v1` | Messaging | 1-1 or group created | `ConversationCreatedV1` | Analytics |
| `EVT-011` | `chatcore.messaging.conversation.updated.v1` | Messaging | Name, image, state or `settings` changed. So far only `status`: the last member has left and the group is archived (STORY-0204) | `ConversationUpdatedV1` | Media (attaches the group image) |
| `EVT-012` | `chatcore.messaging.member.added.v1` | Messaging | Members added: one event for all people added at once, also when a group is created (then including the owner) | `MemberAddedV1` | Presence (updates `user:shares`), Analytics |
| `EVT-013` | `chatcore.messaging.member.removed.v1` | Messaging | Removed or left (STORY-0203); account deleted (STORY-1002) | `MemberRemovedV1` | RealtimeControl (removes typing subscriptions), Presence |
| `EVT-014` | `chatcore.messaging.member.role_changed.v1` | Messaging | Role changed; ownership transferred: one event for the new and one for the previous owner, with the same `seq` (STORY-0204) | `MemberRoleChangedV1` | Audit (already recorded in the transaction; the event is for integrations) |
| `EVT-015` | `chatcore.messaging.message.created.v1` | Messaging | Message sent (including system messages) | `MessageCreatedV1` | Notification (push), Media (attaches files), Search (indexes), FanoutRepair, Analytics (`KPI-01`) |
| `EVT-016` | `chatcore.messaging.message.edited.v1` | Messaging | Message edited | `MessageEditedV1` | Search |
| `EVT-017` | `chatcore.messaging.message.recalled.v1` | Messaging | Message recalled | `MessageRecalledV1` | Media (deletes files), Search (removes from the index), Notification (withdraws the push if possible) |
| `EVT-018` | `chatcore.messaging.reaction.changed.v1` | Messaging | Reaction added/removed | `ReactionChangedV1` | Analytics |
| `EVT-020` | `chatcore.media.attachment.uploaded.v1` | Media | `complete` passed the checks | `AttachmentUploadedV1` | Media worker (scanning, image processing) |
| `EVT-021` | `chatcore.media.attachment.ready.v1` | Media | Processing completed | `AttachmentReadyV1` | Messaging (fan-out `message.updated` with `change = attachments` if attached to a message) |
| `EVT-022` | `chatcore.media.attachment.rejected.v1` | Media | Rejected during processing | `AttachmentRejectedV1` | Messaging (as above) |
| `EVT-023` | `chatcore.media.attachment.unavailable.v1` | Media | A message names a file that belongs to an earlier message or was deleted (`INV-30`) | `AttachmentUnavailableV1` | Messaging (as above) |
| `EVT-030` | `chatcore.trust.user.blocked.v1` | Trust & Safety | User blocked | `UserBlockedV1` | Presence (removes presence subscriptions between the two people) |
| `EVT-031` | `chatcore.trust.user.unblocked.v1` | Trust & Safety | User unblocked | `UserUnblockedV1` | Presence |
| `EVT-032` | `chatcore.trust.report.created.v1` | Trust & Safety | Report submitted | `ReportCreatedV1` | Trust & Safety in the worker: copies the pictures of the reported message (STORY-0902); email to administrators, at most one per hour (STORY-0904; F19) |
| `EVT-033` | `chatcore.trust.report.resolved.v1` | Trust & Safety | Report resolved | `ReportResolvedV1` | Analytics (`KPI-10`) |
| `EVT-034` | `chatcore.identity.user.registration_repeated.v1` | Identity | Somebody entered the email of an existing account to register (`FR-001`); the subject is that account | `UserRegistrationRepeatedV1` | Identity (not verified yet: sends another link, `FR-002`; verified: tells the owner) |
| `EVT-035` | `chatcore.identity.user.verification_requested.v1` | Identity | Not written any more since STORY-0109 (`EVT-034` took its place). Before: an unverified user asked for another verification email | `UserVerificationRequestedV1` | Identity (sends it, for events that are still in the stream) |
| `EVT-036` | `chatcore.identity.user.password_reset_requested.v1` | Identity | Somebody entered an email to reset a forgotten password (`FR-005`). Written for every request: `user_id` is `null`, and the subject a new ID, when no account has the email (TH-11) | `UserPasswordResetRequestedV1` | Identity (active account whose password has not changed since: sends the link) |
| `EVT-037` | `chatcore.identity.user.password_changed.v1` | Identity | The password was reset or changed (`FR-005`, `FR-009`) | `UserPasswordChangedV1` | Identity (tells the owner) |

`attachment.ready` and `attachment.rejected` come again with the place of the message when the file was processed before it was attached (F09). `attachment_ids` of `EVT-015` is always empty so far: the send pipeline does not know the types, and the blocks of `content` name the files.

`EVT-019` and the numbers after `EVT-023` up to 29 are left free for later events in the same groups.

## 3. Consumers and consumer groups

| Consumer (group) | Role | Stream | Idempotency | Notes |
|---|---|---|---|---|
| `push-subscriptions` | worker | `events:identity` | Deleting twice changes nothing | Deletes the subscriptions of a session that has ended (`EVT-004`); also while `notifications.push` is off |
| `notification` | worker | `events:messaging` | One row for each person and conversation, which says only that somebody has to look | Notes who may need a push, and confirms at once; a dispatcher of the worker decides per `BR-020` and sends (F10). Flag `notifications.push`, read at startup; off: events are confirmed and nothing is sent |
| `media-binding` | worker | `events:messaging`, `events:identity` | The row of the file is locked; a file with this place already is left alone | ADR-0012 (`RV-008`). `EVT-015`: attaches the files of a message. `EVT-003` with `avatar`: the current picture belongs to the person, earlier ones to nothing |
| `message-attachments` | worker | `events:media` | Reads the current state; nothing changes when it is stored already | `EVT-021`, `EVT-022`, `EVT-023` with a place: changes the message and sends `message.updated` (F09) |
| `media-processing`, `media-processing-gif` | worker | `events:media` | By attachment state; the keys of the copies follow from the ID | `EVT-020`: scanning, image processing (F09); the second one only for GIFs, which take far longer. Flag `media.processing`, read at startup |
| `search-indexer` | worker | `events:messaging` | Upsert by `(conversation_id, seq)` | STORY-1101; behind flag `search.messages` |
| `fanout-repair` | worker | `events:messaging` | Clients deduplicate by `seq` | ADR-0005 §6; reads the message again, so an event never brings back what was recalled. Flag `messaging.fanout_repair`, read at startup |
| `realtime-control` | worker | `events:identity` | Writing the key and closing a connection are idempotent; everything goes by session ID | So far `EVT-004`: writes `auth:revoked` (also for the case that the api could not), then `XADD`s a `control` entry to every gateway in `rt:session:{session_id}` (F16). `EVT-005` follows with STORY-0905 |
| `presence-acl` | worker | `events:messaging`, `events:identity`; `events:trust` with STORY-0901 | Always looks up what is stored now, so copies and the order do not matter | `EVT-010`, `EVT-012`, `EVT-013`: deletes `user:shares:{user_id}` of everybody in the conversation; it is filled again when a gateway asks. `EVT-003` with `presence_hidden`: writes `presence:hidden:{user_id}` (F08). Flag `presence.status`, read at startup |
| `identity-mailer` | worker | `events:identity` | By `event.id` | Verification email (`EVT-001`; `EVT-034` and `EVT-035` for an unverified account; at most 5 per hour and account), notice of a repeated registration (`EVT-034` for a verified account, at most 3 per hour and account), link for a password reset (`EVT-036` for an active account, at most 5 per hour and account), notice of a new password (`EVT-037`). A crash between sending and recording sends the email twice, each with a token that works; of two links for a reset only the newer one does |
| `analytics` | worker | `events:messaging`; others with their metrics | Upsert of the earliest and latest time per day, conversation and sender | So far `KPI-01` from `EVT-015`; keeps IDs and times, never content. Flag `analytics.consumer`, read at startup |

## 4. Privacy

- Only `message.created.v1` and `message.edited.v1` carry message content; consumers MUST NOT write content to logs, traces or metrics (`NFR-030`).
- Events contain no emails, passwords or tokens.
- An event stays on its stream for 24 hours once every consumer has confirmed it, and for 7 days at most (ADR-0032); after an account is deleted, old events containing the `user_id` expire with the stream (ADR-0022).
- Phase 2: AI consumers MUST implement `IPersonalDataHandler` for derived data.

## 5. Example

```json
{
  "specversion": "1.0",
  "id": "0193b0e4-8a00-7c11-b3a2-9d1e0f2a3b4c",
  "source": "/chat-core/messaging",
  "type": "chatcore.messaging.message.created.v1",
  "subject": "0193b0d1-1111-7aaa-8bbb-ccccdddd0001",
  "time": "2026-11-17T08:30:00.120Z",
  "datacontenttype": "application/json",
  "dataschema": "https://schemas.chat-core.local/events.schema.json#/$defs/MessageCreatedV1",
  "workspaceid": "0193b0d1-0000-7000-8000-000000000001",
  "traceparent": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
  "data": {
    "conversation_id": "0193b0d1-1111-7aaa-8bbb-ccccdddd0001",
    "conversation_kind": "group",
    "seq": 42,
    "message_id": "0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e5f",
    "sender_id": "0193b0d1-2222-7aaa-8bbb-ccccdddd0002",
    "sender_type": "user",
    "type": "text",
    "content": [{ "type": "text", "text": "Let's meet at 3 o'clock" }],
    "fallback": "Let's meet at 3 o'clock",
    "attachment_ids": [],
    "reply_to_seq": null,
    "membership_version": 7,
    "created_at": "2026-11-17T08:30:00.118Z"
  }
}
```

## Recommendations & future extensions

- A command-line tool to replay events from the DLQ and re-read streams by time range (needed for operations, M2).
- Phase 2: events `agent.run.*`, `action.requested/approved/executed`; outbound webhooks are a consumer of this catalogue.
