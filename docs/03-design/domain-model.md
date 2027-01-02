---
title: "Domain model"
status: approved
related:
  - ./data-model.md
  - ./events-catalog.md
  - ../01-requirements/srs.md
  - ../04-decisions/ADR-0002-modular-monolith.md
  - ../04-decisions/ADR-0007-ids-and-ordering.md
---

# Domain model

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Describes the aggregates, entities, value objects, invariants (`INV-xx`), state machines and domain events of each bounded context. It is the bridge between the SRS (behaviour) and the data model (storage). |
| **Who reads it** | Backend engineers when writing the domain layer; reviewers when checking invariants. |
| **When to update** | When an aggregate, invariant or state is added; every change to an invariant must come with a test. |

## 1. Context map

```mermaid
flowchart LR
    ID["Identity<br/>User, Session, Device"]
    MSG["Messaging<br/>Conversation, Message"]
    PRE["Presence"]
    MED["Media<br/>Attachment"]
    NOT["Notification<br/>PushSubscription"]
    TS["Trust & Safety<br/>Block, Report"]
    SR["Search"]
    AN["Analytics"]
    GW["Realtime Gateway"]

    MSG -- "IUserDirectory (read)" --> ID
    MSG -- "IBlockQuery (read)" --> TS
    MSG -- "IAttachmentQuery (read)" --> MED
    MED -- "IMembershipQuery (read)" --> MSG
    NOT -- "IMembershipQuery, IPresenceQuery" --> MSG
    NOT --> PRE
    SR -- "IMembershipQuery" --> MSG
    TS -- "lock user (command)" --> ID
    MSG -. "event message.*, member.*" .-> NOT & MED & SR
    MSG -. "event message.created" .-> AN
    ID -. "event session.revoked, user.*" .-> GW & MSG & MED & NOT
    TS -. "event user.blocked" .-> PRE
```

Solid arrows: synchronous calls through a public interface (`*.Contracts`), without sharing a transaction. Dashed arrows: domain events through the outbox. The relationship between contexts is **customer–supplier**: Messaging is the supplier of read permission for Media, Notification and Search.

## 2. Ubiquitous language

The shared glossary is in [docs/README.md §7](../README.md#7-glossary). Additional terms:

| Term | Meaning in the domain |
|---|---|
| Principal | A party with an identity: user, bot or agent; distinguished by `kind` |
| Direct conversation | A 1-1 conversation, uniquely identified by the pair of users |
| Group conversation | A group conversation with roles |
| Membership window | The read window `(joined_at_seq, left_at_seq]` |
| Head | The tuple `(last_seq, last_mod_seq, membership_version)` of a conversation |
| System message | A message created by the system when a conversation changes, type `system.*`, with a `seq` |
| Message request | A 1-1 conversation waiting for the recipient's acceptance (`BR-019`) |

## 3. Identity

### 3.1. Aggregates

| Aggregate | Root | Components | Notes |
|---|---|---|---|
| User | `User` | `Credentials`, `Profile` (value object), `Username` (value object) | `kind ∈ {user, bot, agent}`; Phase 1 creates only `user` (closes `OQ-018`) |
| Session | `Session` | `RefreshTokenState` | One session per device |
| Device | `Device` | | Separate from Session to keep device history |
| Workspace | `Workspace` | | One default workspace in Phase 1 |

### 3.2. User state machine

```mermaid
stateDiagram-v2
    [*] --> unverified: register
    unverified --> active: open the link, set password and names
    unverified --> [*]: after 7 days (deleted)
    active --> locked: suspended by administrator
    locked --> active: suspension lifted
    active --> pending_deletion: deletion requested
    locked --> pending_deletion: deletion requested
    pending_deletion --> active: sign in and cancel within 30 days
    pending_deletion --> deleted: grace period over, deletion done
    deleted --> [*]
```

### 3.3. Invariants

| ID | Invariant |
|---|---|
| `INV-01` | Email and username are unique within a workspace (case-insensitive) when not null |
| `INV-02` | Only an `active` User can create a new session (except the cancel-deletion flow of `pending_deletion`) |
| `INV-03` | A refresh token is replaced when it is used; the replaced one is accepted for 10 more seconds and gives the same new one; every other use of a replaced token revokes the session (ADR-0030) |
| `INV-04` | Sessions of `locked`, `pending_deletion` and `deleted` Users are all revoked |
| `INV-05` | An account is for the chat or for the administration (`platform_role = admin`) from its creation to its end, never for both (ADR-0033). An administrator has no username, is in no conversation, and must have TOTP enabled to sign in |

## 4. Messaging

### 4.1. Aggregates

| Aggregate | Root | Components | Reason for the boundary |
|---|---|---|---|
| Conversation | `Conversation` | `Member` (entity), `ConversationHead` (`last_seq`, `last_mod_seq`, `membership_version`), `ConversationSettings` (value object) | Allocating `seq` and checking membership must be atomic |
| Message | `Message` | `Content` (list of `ContentBlock`), `Reaction` (entity) | Separate from Conversation to avoid loading millions of messages when operating on a conversation; `seq` is allocated by Conversation in the **same transaction** (ADR-0007) |

**Collaboration between the two aggregates in one transaction:** `Conversation.AppendMessage(draft, sender)` checks permissions, allocates `seq` and returns a `MessageSlot`; `Message.Create(slot, draft)` creates the message. This is a deliberate exception to the "one transaction, one aggregate" rule, confined to the Messaging module (ADR-0002).

### 4.2. Invariants

| ID | Invariant |
|---|---|
| `INV-10` | `seq` within a conversation starts at 1, increases by 1, has no gaps and is never reused |
| `INV-11` | A conversation's `mod_seq` only increases; every change to an existing message gets a new `mod_seq` |
| `INV-12` | A message can be created only by a member with an open read window (`left_at_seq` is null), except system messages |
| `INV-13` | A reader sees message `seq` if and only if `joined_at_seq < seq ≤ coalesce(left_at_seq, ∞)` |
| `INV-14` | Each pair of users has at most one `direct` conversation in a workspace |
| `INV-15` | A `direct` conversation has exactly 2 `user` members, no administrative roles, and cannot gain members |
| `INV-16` | A `group` conversation has exactly 1 `owner` among its current members, except an `archived` group, which has no current members and never gets any again (`BR-007`); at most 500 current members |
| `INV-17` | `membership_version` increases in every transaction that changes the set of current members or the role of one of them |
| `INV-18` | `last_delivered_seq` and `last_read_seq` only increase, never exceed `last_seq`, and `last_delivered_seq ≥ last_read_seq` |
| `INV-19` | `(conversation_id, sender_id, client_msg_id)` is unique |
| `INV-20` | A recalled message keeps its `seq`, loses `content`, `fallback`, `metadata`, and can no longer be edited |
| `INV-21` | Only the sender's own messages with `type = text` can be edited, within 15 minutes |
| `INV-22` | Every change to the member set or the roles of a `group` creates exactly one system message in the same transaction |

### 4.3. State machines

**Message.status** (ADR-0015; Phase 1 uses only `completed`):

```mermaid
stateDiagram-v2
    [*] --> pending
    [*] --> completed: user message (Phase 1)
    pending --> streaming: stream starts (Phase 2)
    pending --> failed
    streaming --> completed
    streaming --> cancelled
    streaming --> failed
    completed --> [*]
```

Recall is not a `status` value; it is the `deleted_at` attribute, applicable to every final state.

**Member (`request_state`, only for new `direct` conversations, `BR-019`):**

```mermaid
stateDiagram-v2
    [*] --> none: the conversation had messages already, or the feature is off
    [*] --> pending: first message, for its recipient
    pending --> accepted: recipient accepts or writes
    pending --> declined: recipient declines
    declined --> accepted: recipient writes
```

Only the row of the recipient changes; the sender keeps `none`. A shared group changes nothing (`BR-019`). There is no way back from `declined` to `pending`: new attempts after a time would tell the sender that they were declined, and would exceed the 3 messages (EM/PO, 2027-01-01).

### 4.4. Main behaviour (commands)

| Command | Aggregate | Result | Event |
|---|---|---|---|
| `OpenDirect(a, b)` | Conversation | Creates or returns the 1-1 conversation | `conversation.created` (when created) |
| `CreateGroup(owner, title, members)` | Conversation | Group + system message `system.group_created` | `conversation.created`, `member.added` (one event with all members), `message.created` |
| `AddMembers(actor, users)` | Conversation | New members, `joined_at_seq = system message seq − 1` | `member.added` |
| `RemoveMember(actor, user)` / `Leave(user)` | Conversation | `left_at_seq = system message seq` (the removed person still sees the message announcing their removal, and keeps the name and picture of the group at that moment, `BR-008`). When the owner leaves as the last member, the group becomes `archived` | `member.removed`, and `conversation.updated` when the group is archived |
| `ChangeRole(actor, user, role)` / `TransferOwnership` | Conversation | New role + system message `system.role_changed` or `system.owner_transferred`; the previous owner becomes `admin` | `member.role_changed` (one event per changed role: two for a transfer) |
| `UpdateGroup(actor, title, avatar)` | Conversation | New metadata + system message | `conversation.updated` |
| `SendMessage(sender, draft)` | Conversation + Message | New message with a `seq` | `message.created` |
| `EditMessage` / `RecallMessage` | Message (+ Head for `mod_seq`) | Changed message, new `mod_seq` | `message.edited` / `message.recalled` |
| `React` / `Unreact` | Message (+ Head) | Changed reactions, new `mod_seq` | `reaction.changed` |
| `AdvanceReceipts(user, delivered, read)` | Conversation.Member | Pointers increase | (not through the outbox; direct fan-out) |
| `UpdateMyConversationSettings` | Conversation.Member | `muted_until`, `pinned_at`, `archived_at` | (no event; fan-out to the person's own devices). `muted_until` since STORY-0212, the others with STORY-0207 |

## 5. Media

The state `processing` is in the contract and the table, but nobody writes it: a worker that stops halfway would leave it behind (STORY-0702).

| Aggregate | States |
|---|---|
| `Attachment` | See below |

```mermaid
stateDiagram-v2
    [*] --> pending: upload requested
    pending --> uploaded: complete, magic bytes check passed
    pending --> rejected: wrong type, too large
    uploaded --> ready: scanned, a picture written anew
    uploaded --> rejected: decoding error, pixel limit exceeded
    pending --> deleted: after 24 hours
    uploaded --> deleted: unattached after 24 hours
    ready --> deleted: message recalled, owner account deleted, unattached expiry
```

| ID | Invariant |
|---|---|
| `INV-30` | An attachment is attached to at most one message (`conversation_id`, `message_seq`) |
| `INV-31` | Download right = right to read the message it is attached to (`INV-13`); an unattached attachment can be read only by its uploader. **Addition for profile pictures (STORY-0703, proposed by the EM/PO on 2027-01-01):** whoever may see a person, because they share a conversation or find them by their exact username, may read that person's *current* picture. An earlier picture can no longer be read by others. One place decides it (`FileRights`), so that blocking (STORY-0901) would change only that. Blocking leaves it as it is: a picture that disappears would tell the block (`BR-018`; EM/PO, 2027-01-01) |
| `INV-32` | Only when `detected_mime` is on the allowlist (`BR-012`) can it move to `uploaded` |

## 6. Notification, Presence, Trust & Safety, Search, Analytics

| Context | Aggregate / model | Main invariants |
|---|---|---|
| Notification | `PushSubscription` (per device); `PendingPush` (per user + conversation: when to look next, and the time of the latest push, for grouping) | `INV-40`: the endpoint belongs to the allowed host list (`FR-080`). `INV-41`: at most 1 push per 10 s per user per conversation (`BR-020`) |
| Presence | No durable aggregate; TTL state in Redis/Valkey; durable `LastSeen` | `INV-45`: a person who hides their status is not published and cannot subscribe to others |
| Trust & Safety | `Block` (directed pair), `Report` (`open → actioned \| dismissed`) | `INV-50`: nobody can block themselves. `INV-52`: reports are decided only while they are `open`, several of one person together or none; nobody decides about a report about themselves. `INV-51`: a report snapshots the content at the time of reporting, only within the reporter's read window; without a message the snapshot is empty (`BR-023`) |
| Search | Read-only projection of messages | `INV-55`: results are always filtered by `INV-13` at query time, and by `request_state`: nothing from a request that is `pending` or `declined` (`BR-019`) |
| Analytics | Projection of messages without content: who wrote in which conversation on which day | None; the result does not depend on the order or the repetition of events |

## 7. Domain events

The full catalogue, schemas and consumers are in [events-catalog.md](./events-catalog.md). Convention: names in the past tense (`message.created`), published through the outbox in the same transaction as the change.

## Recommendations & future extensions

1. Write tests for each `INV-xx` in the domain layer before writing repositories; test names contain the invariant ID for traceability.
2. Phase 2: an `AgentRun` aggregate (durable task) in the `Agents` module, linked to the `agent.response` message through `metadata.run_id`.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-018` | Are bots/agents `users` rows with a `kind`, or a separate principal table? | Identity | **Closed at step 6:** `users` rows with `kind` (one foreign key for `sender_id`, simple for permissions and data deletion) | Principal Engineer |
