---
title: "ADR-0028: System messages have no client_msg_id in the send pipeline"
status: approved
adr_status: accepted
related:
  - ./ADR-0008-delivery-semantics.md
  - ./ADR-0015-message-content-model.md
  - ../02-architecture/extensibility.md
  - ../03-design/contracts/schemas/message.schema.json
---

# ADR-0028: System messages have no `client_msg_id` in the send pipeline

## Purpose & audience

Records a small change to the core (fan-out) that STORY-0202 needed. Audience: EM/PO, backend engineers. Approved by the EM/PO on 2026-12-25 and built in STORY-0202.

## Context

- `message.schema.json` says that `client_msg_id` is null for system messages. STORY-0202 stores null, and REST answers are correct for everyone.
- The record that carries a stored message to the fan-out, `PersistedMessage`, has a `ClientMsgId` that cannot be null, and `MessageView.From` shows it to the sender. For `system.group_created` STORY-0202 first passed the ID of the message itself.
- Result, before this decision: one frame differs from the contract. `message.new` on the **other devices of the creator** has the message ID in `client_msg_id`, where REST returns null. All other members get null. No client matches it to a pending message, because no client has sent this ID.
- Every later system message (STORY-0203, STORY-0204, STORY-0206) has the same problem, and the state convergence test (test-strategy §2) would report the difference.

## Decision drivers

1. An event gives the same state as reloading.
2. The change to the core is as small as possible.
3. Existing hooks keep working.

## Options

**A. `ClientMsgId` becomes optional** in `PersistedMessage`: `Guid?`, null for messages that no client sent. `MessageView.From` passes it on.
**B. The view knows system messages:** `MessageView.From` returns null when the type starts with `system.`.
**C. Leave it** and allow the difference in the contract.

## Comparison

| Criterion | A. Optional | B. By type name | C. Leave it |
|---|---|---|---|
| Operational complexity | None | None | None |
| Performance | Unchanged | Unchanged | Unchanged |
| Scalability | Unchanged | Unchanged | Unchanged |
| Cost | About 3 lines | 1 line | None now; an exception in the convergence test and in clients |
| Risk | Changes a type of `ChatCore.Messaging.Contracts`; no hook outside the module uses it yet | The core learns the names of types, against `QS-015` | Clients may start to rely on the wrong value |
| Lock-in | None | None | Part of the protocol |
| Ecosystem maturity | Ordinary | Ordinary | Ordinary |
| Hiring difficulty | Easy | Easy | Easy |

## Decision

Choose **A** (approved by the EM/PO on 2026-12-25). It states the fact where it arises and keeps type names out of the core.

## Consequences

- Positive: frames and REST agree for system messages.
- Negative: a hook that reads `ClientMsgId` has to handle null.
- Done in STORY-0202: `PersistedMessage` and `CreateGroupHandler` changed; a test compares the frame on the creator's second device with REST.

## Conditions for revisiting

- Bots or agents (Phase 2) send messages without a `client_msg_id`.
