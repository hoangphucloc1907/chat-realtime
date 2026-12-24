---
title: "Personas and Jobs-to-be-Done"
status: approved
related:
  - ./prd.md
  - ./success-metrics.md
---

# Personas and Jobs-to-be-Done

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Describes the users Phase 1 serves and what they need to get done, so that every `FR-xxx` in the SRS traces back to a specific need and scope cuts are justified. |
| **Who reads it** | EM/PO; engineers writing acceptance criteria; UI designers. |
| **When to update** | When data from real users becomes available (interviews, beta) or when a persona is added or removed. |

> **Confidence.** These are **proto-personas**: hypotheses built from the product context in the prompt, **without user research**. Every description of behaviour and pain points below is an `ASSUMPTION`. See `OQ-010`.

## 1. Personas

### PER-01. Personal user

| | |
|---|---|
| **Context** | Chats with friends and family; mostly 1-1 and a few small groups. Uses a browser on phone and computer. |
| **Goal** | Talk as naturally as if they were side by side; know that the other person has received and read the message. |
| **Pain points** | Unsure whether a sent message has arrived; bothered by strangers; worried about others using their data and account. |
| **Success is** | Never having to ask "did you get my message?". |
| **Key features** | 1-1 chat, sent/delivered/read status, images, blocking and reporting, session management. |

### PER-02. Work group member

| | |
|---|---|
| **Context** | Works in groups of 5–50 people; keeps chat open all day on the computer and catches up on the phone. |
| **Goal** | Keep up with the group's discussion without being pulled into every message. |
| **Pain points** | Unread counts differ between two machines; messages lost after losing the network; notification storms from busy groups. |
| **Success is** | Seeing the same state on every device; only being interrupted when it matters. |
| **Key features** | Multi-device sync, catch-up, muting, grouped push, files, replies. |

### PER-03. Group coordinator (owner/admin)

| | |
|---|---|
| **Context** | Team lead or group creator; responsible for who is in the group. |
| **Goal** | Create groups quickly, add and remove people at the right time, delegate management. |
| **Pain points** | People who left the group can still read messages; unclear who has which permissions. |
| **Success is** | Membership changes take effect immediately and are visible. |
| **Key features** | Creating groups, adding/removing members, owner/admin/member roles. |

### PER-04. Platform administrator

| | |
|---|---|
| **Context** | Operates the system; in this project, the only engineer. |
| **Goal** | Handle abuse reports quickly, with evidence and a trail. |
| **Pain points** | Reports lack context; administrative actions are not recorded. |
| **Success is** | Every report has a clear status; every account suspension has an audit log entry. |
| **Key features** | Report list, account suspension, audit log. |

### PER-05. Bot/agent integration developer (future)

Not served in Phase 1. Included as a reminder that the membership model (`member_type`), message model and event outbox must be open enough for them in Phase 2. No Phase 1 `FR` traces to this persona.

### Anti-personas

| Who | Why not served in Phase 1 |
|---|---|
| Enterprises that need SSO, central administration and industry compliance | Requires multi-tenancy and SSO, which are out of scope |
| Large communities and broadcast channels with thousands of people | Groups are limited to 500 and there are no one-way channels |
| People who need absolute secrecy, even from the operator | The core has no E2EE |

## 2. Jobs-to-be-Done

Template: *When [situation], I want to [motivation], so that [outcome]*.

| ID | Job | Persona | Measurable outcome | Feature group | Priority |
|---|---|---|---|---|---|
| `JTBD-01` | When I need to tell someone something right away, I want to send a message and be certain it arrived, so that I do not have to ask again. | PER-01, PER-02 | Sent/delivered/read status is visible; no message is lost after being reported as sent | Messages, Status | Must |
| `JTBD-02` | When I reopen the app after being offline or on another device, I want to see exactly what I missed, so that I can continue without missing messages. | PER-01, PER-02 | All messages, in the right order, without duplicates; unread counts match across devices | Multi-device, Conversations | Must |
| `JTBD-03` | When I need to coordinate several people, I want a shared group and control over who is in it, so that information reaches the right people. | PER-03 | Membership and role changes take effect immediately | Conversations (groups) | Must |
| `JTBD-04` | When I am away from the screen, I want to be told about important messages without being disturbed by the rest, so that I can stay focused. | PER-02 | Push is received when offline; muted conversations do not notify; notifications are grouped | Notifications, muting | Must |
| `JTBD-05` | When I need to share an image or document, I want to send it right in the conversation, so that the recipient has the full context. | PER-01, PER-02 | Upload succeeds; the recipient can view and download it | Messages (images, files) | Must |
| `JTBD-06` | When I am bothered or harassed, I want to block and report, so that I stop receiving messages from that person. | PER-01 | A blocked person cannot send 1-1 messages | Trust & Safety | Must |
| `JTBD-07` | When I am worried about my account and data, I want to view and revoke sign-in sessions and export or delete my data, so that I stay in control. | PER-01, PER-02 | Revoked sessions lose access immediately; the export is received | Account | Must |
| `JTBD-08` | When I receive an abuse report, I want to see the evidence and act quickly, so that I can protect other users. | PER-04 | Reports have a status; actions have an audit log | Trust & Safety (administration) | Should |

### Supporting jobs

These support the main jobs; all are Should or Could.

| Job | Main job | Feature | Priority |
|---|---|---|---|
| Reply to a specific message in a busy group | JTBD-01 | Reply | Should |
| Respond quickly without typing | JTBD-01 | Reaction | Should |
| Fix a typo or take back a message sent by mistake | JTBD-01 | Edit, recall | Should |
| Know that the other person is replying | JTBD-01 | Typing indicator | Should |
| Keep important conversations on top and put old ones away | JTBD-02 | Pin, archive | Should |
| Find information exchanged earlier | JTBD-02 | Message search | Could |

## 3. Persona ↔ journey mapping

`UJ-xx` are defined in [prd.md](./prd.md), section 6.

| | UJ-01 | UJ-02 | UJ-03 | UJ-04 | UJ-05 | UJ-06 | UJ-07 | UJ-08 |
|---|---|---|---|---|---|---|---|---|
| PER-01 | ● | ● | | ● | ● | ● | ● | ● |
| PER-02 | ● | ● | | ● | ● | ● | | ● |
| PER-03 | | | ● | | | | | |
| PER-04 | | | | | | | ● | |

Every Must journey has at least one primary persona; no primary persona lacks a journey.

## Recommendations & future extensions

1. **Interview 5 people** from PER-01 and PER-02 before M3 to validate the pain points around notifications and multiple devices; these are the two areas where the Should priorities are most likely to be wrong.
2. **Use the closed beta as research:** add one short in-app feedback question after the first week.
3. **Phase 2:** write a full persona for PER-05 and add a persona for "a user working with an agent" when Phase 2 Discovery starts.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-010` | Should user research (interviews) be done to validate the personas? | Confidence in the Should/Could priorities | Not before G2; consider before M3 | EM/PO |
