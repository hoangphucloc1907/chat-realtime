---
title: "Message flows"
status: approved
related:
  - ./realtime-protocol.md
  - ./contracts/openapi.yaml
  - ./contracts/asyncapi.yaml
  - ./data-model.md
  - ../02-architecture/architecture.md
---

# Message flows

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Sequence diagrams for the 13 mandatory flows (prompt §13.3) and 6 additional ones, so that every Must FR has at least one diagram. Each flow lists the related FRs, the endpoints/frames used and the failure points. |
| **Who reads it** | Implementing engineers; QA writing test scenarios; reviewers checking consistency with the contracts. |
| **When to update** | When a flow, endpoint or frame changes; checked again in the consistency step (step 9). |

**Common notation:** `C` client (sync engine), `API` api role, `GW` gateway role, `WK` worker role, `PG` PostgreSQL, `R` Redis/Valkey, `S3` object storage. Endpoint and frame names match [openapi.yaml](./contracts/openapi.yaml) and [asyncapi.yaml](./contracts/asyncapi.yaml).

| ID | Flow | Main FRs |
|---|---|---|
| F01 | Sign in and open the WebSocket | FR-003, FR-070 |
| F02 | Send a 1-1 message across two gateways | FR-040, FR-041, FR-049, FR-060 |
| F03 | Group fan-out | FR-041, FR-060 |
| F04 | Retry after a lost ACK | FR-050 |
| F05 | Reconnection, catch-up and history | FR-027, FR-042, FR-072 |
| F06 | Multi-device sync | FR-070, FR-071 |
| F07 | Read receipts | FR-060, FR-061 |
| F08 | Presence | FR-062, FR-063, FR-064 |
| F09 | Upload a file | FR-043, FR-044 |
| F10 | Push when offline | FR-080, FR-081, FR-082 |
| F11 | Gateway crash | FR-072 |
| F12 | Deploy with draining | FR-072 |
| F13 | Event bus interruption | FR-040 |
| F14 | Registration, email verification, profile | FR-001, FR-002, FR-006 |
| F15 | Forgotten password, change password | FR-005, FR-009 |
| F16 | Session list, sign-out, remote sign-out | FR-004, FR-007, FR-008 |
| F17 | Data export, account deletion | FR-010, FR-011 |
| F18 | Find people, open a 1-1, manage groups, mute, message requests | FR-020–FR-025, FR-028, FR-031 |
| F19 | Blocking, reports, rate limits, audit | FR-090–FR-093, FR-095 |

---

## F01. Sign in and open the WebSocket

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant API as api
    participant PG as PostgreSQL
    participant R as Redis/Valkey
    participant GW as gateway

    C->>API: POST /v1/auth/login {email, password, device}
    API->>PG: One query: account, password hash, is the device known to it?
    API->>R: Sign-in rate limit (address; account and who tries; account)
    API->>API: Argon2id, a few at a time; without a hash with a substitute
    alt Refused for whatever reason
        API->>PG: audit auth.login.failed with the reason
        API-->>C: 401 (the same for every reason)
    else Correct and active
        API->>PG: One transaction: lock the account, check it again; devices; revoke the session of the device and those beyond 20; INSERT sessions; audit auth.login.succeeded
        API->>R: Revoked sessions into auth:revoked; give the tokens of the rate limits back
        API-->>C: 200 {access_token (5 minutes)} + Set-Cookie refresh (HttpOnly)
    end
    C->>API: POST /v1/realtime/tickets (Bearer)
    API->>R: Rate limit (session)
    API->>PG: Is the session still active, and until when? Otherwise 401
    API->>R: SET rt:ticket:{hash of t} user, session, device, workspace, expiry EX 30
    API-->>C: 201 {ticket, url, expires_at}
    C->>GW: WSS /rt/v1?ticket=t (chatcore.v1)
    GW->>GW: Check Origin; otherwise 403
    GW->>R: GETDEL rt:ticket:{hash of t}
    GW->>R: SADD rt:session:{s} gateway; then EXISTS auth:revoked:{s}
    alt Invalid ticket
        GW-->>C: close 4001
    else Session has ended
        GW-->>C: close 4003
    else Valid
        C->>GW: hello {client, capabilities}
        GW->>R: HSET rt:route:{user} device→gateway; SET presence:{user} EX 60
        GW-->>C: hello_ok {capabilities, heartbeat 25 s}
        Note over C: Run sync (F05)
    end
```

Failure points: Argon2id is CPU-intensive → rate limit before hashing, and each process computes only as many hashes at the same time as it has processors (`Auth__MaxConcurrentPasswordHashes`); the others wait up to 2 s (`ASSUMPTION`) and then get `503`. Administrators have a sign-in of their own with a second factor (F19, ADR-0033); here they get the `401` of a wrong password.

**The answer shows nothing about the account** (TH-11): an unknown email, a wrong password and an account that is unverified, suspended or being deleted get the same `401` after the same statements and one Argon2id check with the same parameters. The audit entry has the reason. Measured on 2026-12-25 on the development machine with 300 requests of each kind in random order: median 27.71 ms (unknown email), 27.72 (wrong password), 27.56 (unverified) and 27.83 (suspended, right password), with half of the requests of one kind spread over about 3 ms.

**Limits** (`BR-025`, `FR-003`). Only failures count, because a success gives the tokens back. Whoever tries has a limit of their own for the account: 10 per 15 minutes and 30 per day (`ASSUMPTION`), so the wait grows from 90 seconds to 48 minutes. "Whoever" is the address, or the device if it has signed in to this account before. So a stranger uses up only their own limit. Against guessing from many addresses there is a limit for all unknown devices together (100 per 15 minutes, `ASSUMPTION`); while an attack lasts, the owner still gets in from every device they have used, because nobody else knows its ID. **Remaining risk:** somebody with many networks (about 10 at a time and 320 per day, calculated from the limits) can keep the owner out on a **new** device for as long as the attack goes on (TH-10). The assumptions are to be checked with `chat_ratelimit_rejected_total` during the first demo with testers.

**`failed_login_count`** of `identity.credentials` is not used: only an existing account has the row, so writing it would take time that shows the difference.

**The ticket is in no log, trace, metric or key.** It is stored under its SHA-256 hash, because errors and the slow log of Valkey contain the names of keys. `ChatCore.Platform` cuts the query from every URL in a log text, also in those of ASP.NET Core, which writes them from the level `Information` on, also in the text of an exception, and from the attributes of a span. Traefik writes no access log and no traces; `compose.yaml` says what is needed before switching the access log on. Checked on 2026-12-25 in the running `local` profile: 34 tickets, none of them in the logs of the containers, Loki, 35 WebSocket traces in Tempo or the metric labels, nor in the log of a gateway at the level `Trace`.

### Refresh

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant API as api
    participant PG as PostgreSQL
    participant R as Redis/Valkey

    C->>API: POST /v1/auth/refresh (cookie, Origin)
    API->>API: Origin is the web client? Otherwise 403
    API->>PG: Find the session by the family of the token; lock it
    alt Current token, 20 s old or older
        API->>PG: New token: hash, and sealed for the old one; idle expiry +30 days
        API-->>C: 200 {access_token} + Set-Cookie with the new token
    else Current token, younger
        API-->>C: 200 {access_token}, no Set-Cookie: the client has the right one
    else Replaced at most 10 s ago
        API-->>C: 200 {access_token} + Set-Cookie with the current token
    else Any earlier token
        API->>PG: revoked_at, reason reuse_detected; audit; outbox session.revoked
        API->>R: SET auth:revoked:{s} EX 960
        API-->>C: 401
    end
```

Why: ADR-0030. An unknown token, an expired or revoked session and a suspended account get the same `401`. The cookie stays, because the answer may arrive after a new sign-in. The web client sends the request with `fetch` in its default mode; with `mode: "same-origin"` and the policy `no-referrer` browsers send `Origin: null`, which is refused.

**The web client** ([session.ts](../../web/src/api/session.ts), STORY-0304):

- The access token is only in the memory of the tab. After a reload the client asks for a new one with the cookie.
- Refresh, sign-in and sign-out hold one lock of the Web Locks API across all tabs until their answer is here, so no second refresh starts while an answer is pending, and a late cookie of a refresh cannot replace the one of a new sign-in. Every request has a time limit, so the lock is always given back; it is never taken by force.
- Each tab gets its own access token, 30 s before the old one expires, and only while somebody looks at the tab. Tabs tell each other only "signed in" and "signed out", never a token.
- Only a `401` ends the session. After no answer or any other error the client stays signed in and tries again: the first time after at most 1 s, because the replaced token is accepted for only 10 s, then with growing pauses up to 60 s, and at once when the network is back. A refresh waits at most 6 s for its answer (`ASSUMPTION`, together with the pause below the 10 s of ADR-0030; to be checked with `chat_auth_refresh_reuse_total`).
- Signing in while somebody is signed in, as after completing the registration of another account, first ends that session on the server. Otherwise its cookie would be replaced, and nobody could end it from this browser.
- Signing out without an answer of the server leaves the user signed in and says so: only the server can delete the cookie.
- Every request of a signed-in user carries the access token. A `401` with the code `unauthorized` leads to one refresh, shared by all requests that are waiting, and each of them is sent once more; the server refused the first one before doing anything, so this is safe also for a `POST`. It is not repeated when the refresh gets no answer or when somebody else has signed in meanwhile. Any other `401`, such as `auth.invalid_credentials` for a wrong current password, is an answer and causes neither (STORY-0315).
- A session that ended elsewhere closes the WebSocket with `4003` (F16). The client then asks for a new token at once, and the `401` signs the tab out. A tab without a WebSocket notices it at its next refresh, after at most 4.5 minutes while it is visible.

**`device_id` is in `localStorage`** (`chat-core.device`) and stays after signing out, so that the next sign-in belongs to the same device (`BR-026`) and has its own limit of attempts. This is acceptable because it is a random number that opens nothing: without the password it is no proof, the server replaces one that does not belong to the account, and it is in no address and no log. Whoever can run a script in the page could read it and use up the attempts of this device, but could do more harm with the open session (TH-04). If the browser blocks storage, every sign-in is a new device.

## F02. Send a 1-1 message across two gateways

```mermaid
sequenceDiagram
    autonumber
    participant A as Client A (gateway-1)
    participant API as api
    participant PG as PostgreSQL
    participant R as Redis/Valkey
    participant G2 as gateway-2
    participant B as Client B
    participant WK as worker

    A->>A: client_msg_id = UUIDv7; store in pending_messages (IndexedDB)
    A->>API: POST /v1/conversations/{c}/messages {client_msg_id, type:text, content}
    API->>R: Rate limit (user, conversation)
    API->>API: before_persist: schema by type registry, size, IBlockQuery, generate fallback
    API->>PG: BEGIN; UPDATE conversations SET last_seq+1 RETURNING seq, membership_version
    API->>PG: Check A's window; INSERT messages; update A's last_read_seq; INSERT outbox; COMMIT
    API-->>A: 201 Message {seq} (ACK)
    A->>A: pending → sent; show "sent"
    par after_persist
        API->>R: HGET conv:members:{c} (used if the version matches, otherwise read PG)
        API->>R: Look up the members' rt:route; gateway alive?
        API->>R: XADD rt:gw:gateway-2 {targets:[B.dev], payload: message.new}
        API->>R: XADD rt:gw:gateway-1 {targets:[A's other devices], payload: message.new}
        API->>R: SET fanout:done:{c}:{seq} EX 60
    end
    G2->>R: XREAD BLOCK rt:gw:gateway-2
    G2->>B: message.new
    alt seq = L+1
        B->>B: Apply, display
    else unknown type
        B->>B: Show fallback (FR-049)
    else seq > L+1
        B->>API: GET …/messages?after_seq=L (fill the gap)
    end
    B->>G2: ack_delivered {c, seq}
    G2->>R: XADD cmd:receipts
    WK->>R: Relay outbox → XADD events:messaging (message.created)
```

## F03. Group fan-out

```mermaid
sequenceDiagram
    autonumber
    participant S as Sender
    participant API as api
    participant PG as PostgreSQL
    participant R as Redis/Valkey
    participant G1 as gateway-1
    participant G2 as gateway-2
    participant M as 150 online devices

    S->>API: POST …/messages (group of 500 people)
    API->>PG: Send transaction (as in F02) → seq = 1201, membership_version = 9
    API-->>S: 201 (ACK)
    API->>R: HGETALL conv:members:{c}
    alt cached version = 9
        API->>API: Use the cached list
    else Different (RV-006)
        API->>PG: SELECT members with an open window
        API->>R: Overwrite conv:members:{c} (version 9)
    end
    API->>API: before_deliver (blocked flag for collapsing the message)
    API->>R: Pipelined HMGET rt:route:{u} for 499 people → 150 devices
    API->>R: XADD rt:gw:gateway-1 {targets: 80 devices}
    API->>R: XADD rt:gw:gateway-2 {targets: 70 devices}
    G1->>M: message.new ×80 (per-connection send queue)
    G2->>M: message.new ×70
```

The number of `XADD` commands is proportional to the number of gateways (2), not devices (150). Push for the 349 offline people goes through F10.

**Why the cached list is safe** (STORY-0402, `RV-006`): letting somebody in or out raises `membership_version` while the transaction holds the row of the conversation, and a message gets its `seq` and reads the version under the same lock. Between two transactions with the same version nobody came or went. So a list that was read together with version 9 is exactly the list of recipients for every message with version 9, no matter how old the entry is or when the message is delivered. Any other version means reading PostgreSQL, by read window, and writing the list again with the version of that moment. The system messages about members have no version and always read PostgreSQL. A slower process may put an older list over a newer one; then the next message reads it again.

**When the api does not get that far** (STORY-0403, ADR-0005 §6, `FM-04`): it dies after the commit, stops while messages are still in its queue, or Valkey is away. The event of the message was committed together with it, so the consumer `fanout-repair` in the worker always sees it. It looks for the mark `fanout:done` that the api sets after its last `XADD`; if the mark is still missing 5 s after the message (`ASSUMPTION`), the worker reads the message again and delivers it itself, also `membership.changed` where the message is about members.

- It never decides who is right: a message may arrive twice, and clients show it once by `seq`.
- The recipients come from the read windows in PostgreSQL. Somebody removed before the repair gets what was sent before the removal and the removal itself, and nothing after it.
- After 60 s the marks have expired, and nobody knows any more what was delivered. Then only the newest message of a conversation is sent, and to people who have left their last one: clients find everything before it by `seq`, and a long backlog does not send everything again.
- Measured on 2026-12-27 in the `local` profile on the development machine, with 100 messages per second, bursts of 300 and the api killed in the middle of each: 3,860 messages in two runs, about 1,000 of them delivered by the repair, none missing, the slowest after 6.4 s. Far above the planned load (about 600 per second, `W-LOAD` is 100) nothing was missing either, but the slowest took 16 s, because events are handled one after the other.

**What else is sent:** `message.updated` goes to everybody whose read window contains the message, also to people who have left (`BR-008`, `OQ-029`); `conversation.updated` goes to all devices of the people it concerns. Muting sends it (STORY-0212, F18), only to the person who mutes. The other use cases that send them come with STORY-0206, STORY-0207, STORY-0310, STORY-0311 and STORY-0313: they call `RealtimeUpdates` after their commit. Whoever missed a change finds it with `GET …/changes` (ADR-0009).

**The web client** ([sync/](../../web/src/sync/), STORY-0305, ADR-0018):

- One IndexedDB per account, `chat-core.data.<user id>`, with the tables `conversations`, `messages`, `sync_state` (the pointers of a conversation), `pending_messages`, `pending_files` (the content of files that wait, apart from their messages, which change with every attempt) and `inbox` (how far down the list was read). The database is deleted in every tab when nobody is signed in any more: after signing out (`FR-004`) and after the server has ended the session (F16). A tab that still has it open closes it and does not open it again. When somebody signs in, the databases of other accounts are deleted. `chat-core.visit` in `localStorage`, a random number, tells a tab that learns late of a sign-out that somebody has signed in again; it then leaves the new data alone.
- Every change is one transaction that reads and then writes, by the rules of [realtime-protocol §7](./realtime-protocol.md). So it does not matter how often, in which order or in which tab something arrives.
- A message is stored in `pending_messages` before it is shown, and it stays there until the server has it. It leaves in the same transaction that stores the confirmed message. Per conversation one tab sends, the one with the Web Lock, one message after the other in the order in which they were written. All tabs get in line as soon as something waits, so when that tab closes, crashes or is frozen, the next one goes on.
- **Files wait in the same queue** (STORY-0704). When somebody sends them, each file is stored with a message of its own, all of them in one transaction or none. When its turn comes, the tab asks for a form, uploads, and reports it. Only then it stores the ID of the file with the message and sends it. So everything before that can be repeated from the beginning: a reload or another tab begins a new upload, and the server deletes what was left over after a day. Only when the answer to the report is lost, the same tab repeats just the report. The message itself keeps its `client_msg_id`, so it is there once whatever happens. As long as the message was not sent the user can delete it, also during the upload; sending it begins with a transaction that looks whether it is still there. A form that has expired or a file that the server no longer has leads to a new upload, at most three times (`ASSUMPTION`), then it waits for the user.
- No answer, `5xx` and `429` are tried again by themselves after `random(0, min(30 s, 1 s × 2^n))`, never earlier than `Retry-After`, and at once when the network is back. The status decides, not the code, with one exception: a `404` without a code comes from Traefik while no api runs, and is tried again as well. Any other refusal waits for the user and does not hold up the messages after it (`FR-050`). A message that may have arrived cannot be deleted until the server refuses it.
- With a WebSocket nothing asks every 15 s. The tabs of a browser share one connection (STORY-0405, [realtime-protocol §9](./realtime-protocol.md)): what the tab with the connection stores, the others see at once. They tell each other over the channel `chat-core.tabs.<user id>` what the store does not say: a new connection, another `data_epoch`, a new read window, receipts that have to be read again, and who is online.
- **After an interruption** (STORY-0404, F05) the client reads the list with the heads of all conversations, then the messages and changes of the open conversations, then one after the other those of every other conversation of which it has messages. It goes down the list until a page has nothing new and reaches back to 5 minutes before the last sync, by `server_time`; conversations that were never read here do not count while they are quiet. Every page is stored with its pointers, so the next sync goes on where an interrupted one has stopped. When more than 1,000 messages are missing, the stored ones are dropped and the newest page is read; for an open conversation also the messages where the user stopped reading, in the same transaction.
- **Messages with a gap before the newest ones** (STORY-0508): when the first new message is older than the stored range, `around_seq` brings the 100 messages around it, and `sync_state.apart` (`first`, `last`, `hasOlder`) names them. There is at most one such part, always before `first`; another one takes its place. `L` and `M` belong to the newest range only, so the sync and the reports of what was received do not know of it. Changes are applied to messages in both; those for a message in the gap are left out, because its page brings the current state. A page that touches both makes them one range. The screen shows one of them at a time, never both with the gap between them.
- `sync_state` holds `last` (`L`) and `lastModSeq` (`M`). `M` moves with `GET …/changes`, or with a `message.updated` that follows directly; one that does not leads to `…/changes`. Former members are not told how many changes there are, so the client asks once after the end of the membership, until there are no more. An older page that was asked for before a change is asked for again.
- **Another `data_epoch`** in `hello_ok` or in the list deletes conversations, messages and pointers in one transaction. What waits in the send queue stays.

## F04. Retry after a lost ACK

```mermaid
sequenceDiagram
    autonumber
    participant A as Client A
    participant API as api
    participant PG as PostgreSQL

    A->>API: POST …/messages {client_msg_id: X}
    API->>PG: Send transaction, COMMIT (seq = 42)
    API--xA: Response lost (network drop)
    Note over A: The message is still in pending_messages (survives page reloads)
    A->>A: Timeout 10 s; wait random(0, min(30 s, 1 s×2^n))
    A->>API: POST …/messages {client_msg_id: X} (2nd attempt)
    API->>PG: BEGIN; allocate seq 43; INSERT … ON CONFLICT DO NOTHING → 0 rows
    API->>PG: ROLLBACK (seq 43 is not used); SELECT the message by (c, A, X)
    API-->>A: 200 Message {seq: 42}
    A->>A: pending → sent; if message.new seq 42 arrived earlier, match by client_msg_id
    Note over A: Permanent error (4xx other than 408/429) → "failed" state, no automatic resend
```

## F05. Reconnection, catch-up and history

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant API as api
    participant GW as gateway

    Note over C: Connection lost; backoff with jitter
    C->>API: POST /v1/realtime/tickets
    C->>GW: WSS + hello → hello_ok
    Note over C: Buffer all realtime events until catch-up is done
    loop Inbox pages until a page matches completely and is older than the previous sync − 5 minutes
        C->>API: GET /v1/sync/inbox?cursor=…
        API-->>C: items[] {head, me.last_read_seq, me.unread_count, last_message}
    end
    loop Each conversation that differs, the open one first
        C->>API: GET …/messages?after_seq=L&limit=100
        Note over C: Stop at 1,000 messages; beyond that, load the latest page (before_seq) and mark "older messages available"
        C->>API: GET …/changes?after_mod_seq=M
    end
    C->>C: Apply the catch-up, then the buffered events (deduplicate by seq/mod_seq)
    Note over C: Scrolling up in the conversation
    C->>API: GET …/messages?before_seq=S&limit=50
    API-->>C: items, has_more_before (only within the read window)
```

## F06. Multi-device sync

```mermaid
sequenceDiagram
    autonumber
    participant D1 as Device 1 (laptop)
    participant G1 as gateway-1
    participant R as Redis/Valkey
    participant WK as worker
    participant PG as PostgreSQL
    participant G2 as gateway-2
    participant D2 as Device 2 (phone)

    D1->>G1: mark_read {c, seq: 57}
    G1->>R: XADD cmd:receipts {user, c, read: 57}
    WK->>R: XREADGROUP cmd:receipts (batch ≤ 500 or 200 ms)
    WK->>WK: Merge by (c, user), keep the max
    WK->>PG: UPDATE conversation_members SET last_read_seq = GREATEST(…, 57), last_delivered_seq = GREATEST(…), at most up to the end of the window
    WK->>R: Look up rt:route:{user} → D2 on gateway-2
    WK->>R: XADD rt:gw:gateway-2 {targets:[D2], payload: read_marker {c, 57}}
    WK->>R: XACK and XDEL cmd:receipts
    G2->>D2: read_marker
    D2->>D2: unread = last_seq − 57 (≤ 2 s, QS-019)
    Note over D1,D2: Messages sent from D1 reach D2 through message.new (F02, "my other devices")
```

**Failures.** The worker acknowledges a batch only after the pointers are stored **and** told. If it fails in between, the batch comes again, and then every device is told, also when nothing moved any more; a worker that finds entries which another one has held for 30 s takes them over. Applying a report twice or in another order changes nothing (`INV-18`). The first report after a pause is applied at once, further ones are collected for 200 ms. A batch waits at most 0.5 s for a row that somebody else has locked and then comes again, so that PostgreSQL never has to end the transaction of a sender because of a deadlock. An entry that cannot be read is dropped. Reports are lost only with Valkey (`FM-23`).

**Without a WebSocket:** `POST /v1/conversations/{id}/read` writes the same entry and answers `202`; `404` without access, `503` `receipts.unavailable` when Valkey is away. It counts towards `SyncPerUser`.

## F07. Read receipts

```mermaid
sequenceDiagram
    autonumber
    participant B as Reader
    participant WK as worker
    participant PG as PostgreSQL
    participant R as Redis/Valkey
    participant A as Sender (online)

    Note over B,WK: mark_read travels to the worker as in F06
    WK->>PG: Update B's pointer (only increases)
    alt 1-1 or group ≤ 50 people
        WK->>R: XADD rt:gw:* {targets: devices of online members, capability: receipts.v1, payload: receipt {B, delivered, read}}
        R-->>A: receipt (the gateway leaves out connections without receipts.v1)
        A->>A: Messages with seq ≤ everyone else's read → "read"
    else Group > 50 people
        WK->>WK: Batch for 2 s; count people with last_read_seq ≥ seq for each sender's recent messages
        WK->>R: XADD {targets: the sender's devices, payload: receipt.summary}
    end
    Note over A: Who has read so far: from the store, without a request
    Note over A: Details of one message: GET …/messages/{id}/receipts (FR-061)
```

Nobody is told about the reading of a former member, or of somebody who has not accepted the conversation (`BR-008`, `BR-019`); their own devices are. Whoever writes a message has read the ones before it. In a 1-1 and a group of up to 50 people the others see that from `message.new`; for larger groups the `after_persist` hook `SenderReceiptHook` of the api puts a report of the sender into `cmd:receipts`, and the worker counts again.

What waits for the 2 s round is only in the memory of the worker: if it is lost, the next reader brings the right numbers, because they are counted and not added up.

**When a conversation is opened, and after a sync:** `GET /v1/conversations/{id}/receipts` tells what the frames told before (`OQ-038`): the pointers of each other current member, or in groups > 50 people the numbers for the caller's own messages among the newest 100 of the conversation (`ASSUMPTION`, the same limit as for `receipt.summary`). `PostgreSqlReceiptStore` decides for both, frames and endpoint, who may be told about: not former members, nor somebody who has not accepted the conversation; neither are they counted. It counts towards `SyncPerUser`; outsiders and former members get `404`.

**The details of one message (`FR-061`):** `GET /v1/conversations/{id}/messages/{message_id}/receipts` answers every current member about every message they can read, whoever wrote it. In a 1-1 and a group of up to 50 people they know the pointers of everybody anyway; in larger groups the answer has only two numbers. It leaves out the author, and the same people as above, also those who joined after the message. `404` also for a system message and one outside the own read window. It counts towards `SyncPerUser`.

## F08. Presence

```mermaid
sequenceDiagram
    autonumber
    participant V as Viewer
    participant GV as V's gateway
    participant R as Redis/Valkey
    participant GU as U's gateway
    participant U as User U

    V->>GV: presence_subscribe {user_ids:[U, …]} (≤ 100)
    GV->>R: SUBSCRIBE ch:presence:{U}
    GV->>R: One script: does V hide? U in user:shares:{V}? does U hide? presence:state:{U}
    GV-->>V: presence {U, online}, or {U, hidden} for every reason not to see U
    Note over U: U closes the tab normally
    U->>GU: close 1000
    GU->>R: DEL the device's route; the connection ends in 5 s
    GU->>R: After 5 s, no other connection: offline, PUBLISH ch:presence:{U} (≤ once/10 s); last_seen (PG through the worker)
    R-->>GV: Something about U is different
    GV->>R: The same script
    GV-->>V: presence {U, offline, last_seen_at}
    Note over U: Abrupt network loss: presence:{U} ends after 60 s → any gateway publishes offline (≤ 75 s, FR-062)
    Note over V: U hides their status (FR-063): the worker writes presence:hidden:{U}; V receives status "hidden"
    Note over V,U: Typing (FR-064): typing {c, start} → PUBLISH ch:typing:{c} → typing to members with the conversation open
```

**Who notices that somebody is gone (STORY-0504):** nobody publishes when a key expires, and a gateway that was killed cannot. So every connection has a time at which it ends, and `presence:due` lists the people by the next time at which something about them changes. Every gateway looks at this list at least once per second and settles whoever is due, also people of other gateways, in one script: remove the connections that have ended, compare with what others were told, publish the difference. Because the script is atomic, several gateways that look at the same time announce a change once. As long as anybody is connected to see the change, there is a gateway to notice it.

| Case | How it ends | Others see it after |
|---|---|---|
| Opening the app | Counts from `hello_ok` | At once |
| Closing the tab, signing out, a gateway that stops | The connection counts for 5 s more (`ASSUMPTION`), so a page that reloads or moves to another gateway changes nothing | 5 to 6 s |
| Network gone, browser or gateway killed | 60 s after the last sign of life | 60 to 61 s after it, normally the last ping |
| Any of these within 10 s of the previous change | Waits until the 10 s are over; then the state at that moment counts, or nothing if the person is back | At most 10 s after the previous change |

Measured on 2026-12-31 on the development machine, 5 runs each, from the action to the frame at a viewer: opening 0.01 s, closing 5.01 to 5.02 s, a silent connection 60.0 s after its last frame, a gateway that was killed 60.0 s after the last ping (35.7 to 56.7 s after the kill), hiding 0.07 to 0.09 s, showing again 0.03 to 0.05 s, removal from the only shared group 0.12 to 0.14 s.

With several devices the last connection decides. Reports of the gateway go through a queue with a limit and never hold up a connection; one that is lost is made up for by the next ping. Every frame of the client is a sign of life, reported at most every 10 s. After an interruption of Valkey each gateway first reports all its connections again and settles nobody for 5 s, or for 60 s when the interruption was longer than 30 s, because the gateways find Valkey again up to a minute apart (`ASSUMPTION`). Otherwise everybody would go offline and come back.

**Last seen** is the last sign of life: the last ping, or the moment of closing. The gateway notes it in Valkey when somebody goes offline, and every 5 minutes while they are online; the worker stores the notes every 2 s (`presence.last_seen`), without those about people who hide.

**Who may see whom.** The gateway does not access PostgreSQL. It learns a status only from one script, which reads the rights and the state of one moment. The worker writes the rights from what Identity and Messaging say:

- `user:shares:{V}`: the people who share a conversation with V now. Not former members, and nobody while one of the two has not accepted the conversation (`BR-019`), as for receipts.
- `presence:hidden:{U}`: apart from it, because hiding has to take effect for everybody at once. An account that does not exist, is not verified or is deleted counts as hidden.
- When one of the two is missing, after 10 minutes or because Valkey has lost it, the gateway tells the client **nothing** and asks the worker through `presence:asked`; the worker looks it up and says so. So a missing set neither lets anybody see something nor hides everybody. It asks only about people the viewer shares a conversation with, so a stranger cannot cause work.

**What a viewer gets who may not see somebody:** always `hidden` with `last_seen_at: null`, whether they are strangers, the other hides, the viewer hides, or there is no such account. So the answer does not tell the reason. That a status disappears at a certain moment cannot be concealed.

**When rights change** while somebody is subscribed, the consumer `presence-acl` deletes the sets of the people concerned, and the gateways look again for those of them who are viewers. No new connection is needed. It takes effect within 5 s, normally below 1 s (outbox, consumer, one look). A lookup that began before the change cannot store its answer afterwards (`presence:acl-version`). Changes of the rights do not count towards the 10 s between two changes: whoever hides must not wait for it.

**Signals may get lost** (Pub/Sub). Therefore every gateway looks at everything again every 30 s, and 5 s after a failed attempt. When nothing can be found out about somebody for two looks in a row, because Valkey or the worker is away, the client gets `hidden`: an old "online" does not stay.

**Showing the status again:** the change itself is a sign of life, so "last seen" is not earlier than it. When the person was here while they hid is told to nobody and not stored in PostgreSQL.

## F09. Upload a file

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant API as api
    participant PG as PostgreSQL
    participant S3 as Object storage
    participant WK as worker

    C->>API: POST /v1/attachments {name, size, mime, purpose: message}
    API->>API: BR-012: size, declared type, quota
    API->>PG: INSERT attachments (pending)
    API-->>C: 201 {attachment, upload {url, fields (policy: exactly this size, ≤ 25 MB), expires 10 minutes}}
    C->>S3: POST multipart (presigned) — show progress
    S3-->>C: 204
    C->>API: POST /v1/attachments/{id}/complete
    API->>S3: HEAD (size), copy to a key that no form names
    API->>S3: GET of the copy: first 8 KB (magic bytes), for a ZIP also its list of files
    alt Real type not allowed or different from declared
        API->>S3: DELETE object
        API-->>C: 415
    else Valid
        API->>PG: status = uploaded; outbox attachment.uploaded
        API-->>C: 200 AttachmentInfo
    end
    C->>API: POST …/messages {type: media, content: [attachment, text?]}
    Note over API: before_persist: IAttachmentQuery (mine, uploaded|ready, not attached)
    API-->>C: 201 Message (attachments[].status = uploaded)
    WK->>WK: media-processing: safe decoding, remove EXIF, thumbnail → media/
    WK->>PG: status = ready; outbox attachment.ready (or rejected; attachment.rejected)
    API->>S3: DELETE the original from uploads (every 5 s)
    WK->>WK: media-binding (message.created): bound_at, conversation_id, seq
    WK->>WK: attachment.ready → fan-out message.updated {change: attachments}
    Note over C: Recipient: POST /v1/attachments/links → check the read window → links for 5 minutes (file domain)
```

**Why a copy** (STORY-0701): the form works until it expires, also after the check, so the uploader could replace a checked file. The copy is of exactly one version (`x-amz-copy-source-if-match`), only the copy is checked, and only its key is stored. What the form writes later belongs to nothing.

**What the check knows:** images and PDF by their first bytes; Office documents by the names in the archive, without macros; a text (also UTF-16) is a file without control characters in its first 8 KB; what follows is not read, and a text is only ever a download. A ZIP is accepted without looking into the files it contains. `complete` is safe to repeat: one of several reports at the same time wins, writes the event, and all get the same answer. A lost answer of the storage is `503`, and the client reports again. Files that never became an attachment, and copies left by a crash, are deleted later (see "Cleaning up" below).

**The size of a picture is known early** (STORY-0702). `complete` reads it from the head of the file and stores it, so a client can leave the right place before the picture is ready, and nothing jumps. It follows the parts of the file until the one with the size (at most 32 reads of 8 KB) and applies the orientation of the camera. The processing measures again and has the last word.

**What the processing does** (consumer `media-processing`, STORY-0702):

1. It asks `MalwareScanner`. Until `OQ-015` is decided nothing is scanned, and the file keeps `not_scanned`. A file that is no picture is `ready` then, as it was uploaded.
2. A picture is decoded and written anew by a program of its own, `ChatCore.ImageProcessor`, which the worker starts for each picture. A file that crashes the decoder, or uses up the memory ends only that program. The worker goes on, and the file is `rejected`; a crash is tried once more, because it can come from outside. After 24 s (`ASSUMPTION`) the program is stopped; the event comes again, and after three times the file is refused. When the program does not even start, nothing is refused, because that says nothing about the file: the event comes again as after any other failure.
3. More than 50 million pixels are refused before anything is decoded (`ASSUMPTION`, ADR-0012). All frames of a GIF or WebP count together. Only JPEG, PNG, WebP and GIF can be read, each only as the type that `complete` has found.
4. The orientation is applied and the colours are converted to sRGB; then all metadata go: EXIF with GPS, XMP, IPTC, comments, previews and the colour profile. The type stays the same; a GIF keeps its motion. Writing a GIF anew takes far longer than any other picture, so GIFs have a consumer of their own (`media-processing-gif`) and hold up only each other. The thumbnail is one still frame as WebP, at most 640 × 640 pixels, for a profile picture a square of 256 out of the middle (`ASSUMPTION`).
5. The copies go to the bucket `media` under keys that follow from the ID of the attachment. So the same event twice, two workers, or a crash before the database was written lead to the same two objects. Whoever is first in the database writes the event.

**The original is not reachable.** No answer and no link ever names it: only copies of pictures are handed out. The api deletes it from `uploads` within a few seconds after the picture is ready or refused. The worker does not do it, because it handles files that nobody trusts and therefore may only read `uploads` ([ADR-0021](../04-decisions/ADR-0021-secrets-management.md) §3).

**A file in a message** (STORY-0703):

1. The types `media` (a picture) and `file` (anything else) are handlers in the type registry, and the check of the file is a `before_persist` hook; the send pipeline did not change (`NFR-041`). One file per message for now, with at most one text as its caption.
2. The hook refuses a file of somebody else, one that was not reported, was refused, was sent before, or was uploaded for a profile. Then it writes what is known about the file (name, type, size, width and height, status) into the stored block. So history, frames and events have it without a question to Media. On the wire it is `attachments[]`.
3. `media-binding` attaches the file when `message.created` arrives (`RV-008`). When two messages name the same file, the first one gets it (`INV-30`), and for the other one Media writes `attachment.unavailable`. When the file was processed in the moment between sending and attaching, `media-binding` writes the result again, now with the place of the message.
4. `message-attachments` in Messaging takes `ready`, `rejected` and `unavailable`, reads the current state from Media, changes the stored message with the next `mod_seq` of the conversation, and sends `message.updated` with `change` `attachments` to everybody whose read window has the message. Nothing leads back from refused or gone. An event that comes twice changes nothing.

**How a browser gets a file.** The download needs the access token, which an `<img>` cannot send, and the answer is a redirect to another origin. So a page asks for links: `POST /v1/attachments/links` checks the rights for up to 50 files at once and returns a link for each, valid for 5 minutes. The page puts the link into `<img src>`; the browser needs no CORS for that and keeps the picture as long as the link is used. Rejected: loading every picture with `fetch` and the token (50 requests to the api and 50 to the storage for a list, CORS, and every picture in the memory of the page), and a cookie for the files (they are on another origin on purpose, `TH-06`). `GET …/download` stays for clients that can follow a redirect with their token.

Everything that is no picture is only ever saved: type `application/octet-stream`, `Content-Disposition: attachment`, with the name as RFC 8187 writes it. `X-Content-Type-Options: nosniff` cannot be part of a link; the proxy in front of the file domain has to add it (STORY-0010). Locally the storage answers itself, without it.

**Who may read a file** is `INV-31`, in one place (`FileRights`): the read window of the message, also for former members, not when it was recalled or the group is archived; for a profile picture, that it is the current one. Everybody else gets the same `404` as for a file that does not exist. A recipient can be faster than `media-binding`; then the message itself is looked up by the ID of the file (`messages_attachment_idx`).

**Cleaning up:**

| What | When | Who |
|---|---|---|
| A file that belongs to nothing, also an upload that was never reported | 24 h after it was asked for; it can be sent for 23 h | worker, every hour (`UnattachedCleanup`). Before that it asks the messages and the profiles and attaches what they name: an event that is late costs nobody a file |
| The upload of a file that was refused, deleted or replaced by a copy | within seconds | api (`LeftoverRemover`) |
| The copies of a deleted file | within seconds | worker (`LeftoverRemover`) |
| An object in `uploads` that no record names: written again with an old form, or left by a crash | 48 h after it was written, looked for once a day | api (`OrphanSweep`), instead of a lifecycle rule of the storage, which cannot know what has a record |

## F10. Push when offline

```mermaid
sequenceDiagram
    autonumber
    participant B as Browser B (Service Worker)
    participant API as api
    participant WK as worker (notification)
    participant R as Redis/Valkey
    participant PG as PostgreSQL
    participant PS as Web Push service

    B->>API: GET /v1/push/vapid-public-key
    B->>B: pushManager.subscribe (after the user taps to enable)
    B->>API: POST /v1/push/subscriptions {endpoint, keys}, again whenever the app starts
    API->>API: HTTPS endpoint, host on the allowlist (INV-40)
    API-->>B: 201
    Note over WK: There is a message.created for B's conversation
    WK->>R: XREADGROUP events:messaging (group notification)
    WK->>PG: pending_pushes: look at (B, c) now, or 10 s after the last push; confirm the event
    Note over WK: The dispatcher, every 0.5 s
    WK->>PG: Claim who is due (SKIP LOCKED, lease 45 s)
    WK->>R: IPresenceQuery: HVALS presence:active:{B} (when was a device visible last, and ≤ 30 s ago?)
    WK->>PG: Member, muted_until, last_read_seq, newest unread message, subscriptions, sessions, language, preview; IBlockQuery (STORY-0901)
    alt Nothing unread and unseen of the last 5 minutes except from people B has blocked, muted, or no member
        WK->>PG: Nothing to do (BR-020)
    else Active
        WK->>PG: Look again 30 s after the message
    else The last push is less than 10 s old
        WK->>PG: Look again when they are over
    else Push needed
        WK->>PS: Web Push (VAPID, payload RFC 8291, Topic = hash of (B, c), TTL: what is left of 5 minutes)
        alt 404/410 from the push service
            WK->>PG: Delete the subscription
        else 429, 5xx, no answer, 401/403
            WK->>PG: Look again later, only for the browsers that did not get it
        end
        WK->>PG: Everything up to this message is done
    end
    PS-->>B: push
    B->>B: showNotification (tag = c replaces the old notification); preview by setting
    B->>B: Tap → open /c/{conversation_id}?seq=…
```

**Whose subscription it is** (STORY-0801). One browser has one endpoint, and it belongs to whoever stored it last: signing in as somebody else and turning notifications on moves it, with another ID, and the person before gets nothing there any more. Three things keep their messages away also without that:

1. The end of a session deletes what it stored or confirmed last (`EVT-004`), for every reason, also from another device. By session and not by device: the same device may have signed in again before the event arrives.
2. A browser in which nobody is signed in, or somebody else, ends its subscription itself, without the server, and closes the notifications that are still shown.
3. The worker looks at the session once more before it sends, and deletes the row of one that has expired: that leaves no event.

**What the client checks.** Browser, server and page can disagree, so nothing is believed from memory. When the app starts, when somebody comes back to it and when the settings open, the client compares the permission, the subscription of the browser and the key of the server. With the permission it repairs everything without asking: a missing subscription, one for another key, one that the browser has replaced, a row that the server has lost. Without the permission it says what has happened: taken away by the browser (`default`, although it was on here) or blocked by the user (`denied`). "Who has turned it on here" and "No thanks" are in `localStorage`. A sign-out turns notifications off; a session that ended by itself does not, and the same person has them back after signing in.

**Who is active** (STORY-0505): `IPresenceQuery.FindLastVisibleAsync` answers for many people at once, whichever gateway they are connected to: when the page was visible last, and whether that makes them active. Whoever nothing is known about is not active: one notification too many is better than one that never comes. While Valkey is away it throws, and the consumer has to try again. How the times get there: [realtime-protocol](./realtime-protocol.md) §5.

**Just after somebody has left** (`OQ-039`, STORY-0802): for 30 s they still count as active, and a decision made then would skip the message for ever. So whoever is active is looked at once more 30 s after the message. Active at that moment means that the page was visible after the message had arrived, so they could see it, and there is no push. The same holds for a look that comes late, for example after the worker was down: whoever is not active any more, but had the page visible after the message, gets none. For that the last time is kept for 6 minutes. Otherwise everything is checked again (muted, read, member), because it may have changed. Once is enough: after the second look nothing is left open. The postponed decision MUST survive a restart of the worker, and the limit of 5 minutes for old pushes counts from the message.

**Two steps** (STORY-0802). The consumer only writes down who has to be looked at, in `notification.pending_pushes`, and confirms its event at once. So no waiting holds the stream back (ADR-0032), whatever the push services do. The dispatcher decides: it takes who is due, and reads everything anew. What follows from that:

- **The last message of a burst is never lost.** The row says "look at this person", not "send this message". What arrives in the 10 s after a push makes the person due when they are over, and the look finds the newest text and the right number.
- **A restart and a second worker change nothing.** A claimed row has a lease of 45 s; when the worker dies, another one looks again. Then a push can come twice, with the same tag, so the second replaces the first. What was claimed when a worker stops in order is finished first.
- **Whoever waits and is away by now is not kept waiting:** a new message brings the look forward, to 5 s after the last one at the latest (`ASSUMPTION`), but never into the 10 s after a push.
- **Nobody knows who is active while Valkey is away:** everybody is looked at again 2 s later.

**Who gets one.** Current members who have accepted the conversation (`BR-019`) and have a browser with notifications, except the author, on any device. Only messages that somebody wrote: `system.*` gives none and never takes the place of a message in the text. Accounts that are locked or being deleted get none. The number in the title is the unread count of the list (`BR-013`).

**Blocking is not checked yet** (`BR-018`, `BR-020`). STORY-0901 MUST add it to the dispatcher, where everything else is read anew, and not to the consumer: the block may come while somebody waits. In a group, messages of a person whom the recipient has blocked are left out when the newest unread message is chosen, as `system.*` is. So an older message of somebody else still gives a push, and the text never comes from the blocked person. They stay in the number, because they count as unread.

**Push services** (`FM-06`). Each has at most 100 requests at once, 10 s for an answer, and a circuit breaker of its own: after half of at least 10 requests in 30 s have failed, it gets nothing for 15 s. All hosts of one entry of `Push__AllowedHosts` count as one service.

| Answer | What happens |
|---|---|
| 2xx | Done for this browser |
| `404`, `410` | The subscription is deleted |
| `429`, `5xx` with `Retry-After` | This browser gets nothing before (`retry_at`, at most 1 hour); the others of the person go on |
| `429`, `5xx`, no answer | Again after 2 s, doubled up to 30 s with jitter, until the message is 5 minutes old |
| `401`, `403` | Our key is wrong: an error in the log once a minute, tried again in the same way, nothing is deleted |
| Other | Given up for this message, and counted |

**What it says** is finished on the server, in the language of the person: [design.md](./ui/design.md) §4. Without the preview (`push_preview_enabled`) nothing of the message is in the payload. Texts are cut between characters, so that the encrypted body stays within 4,096 bytes. The `Topic` is a hash, because the push service sees it: with the ID of the conversation it could tell who is in one together.

## F11. Gateway crash

```mermaid
sequenceDiagram
    autonumber
    participant C as Client (previously on gateway-1)
    participant G1 as gateway-1
    participant R as Redis/Valkey
    participant API as api
    participant G2 as gateway-2
    participant WK as worker

    Note over G1: kill -9
    G1--xC: TCP broken (or no more pong)
    Note over R: rt:gw:gateway-1:alive reaches its 30 s TTL
    API->>R: Fan-out of a new message: the route points to gateway-1 but the liveness key is gone → skip
    C->>C: Backoff with jitter (FM-01)
    C->>API: POST /v1/realtime/tickets
    C->>G2: WSS + hello → hello_ok; route updated to gateway-2
    C->>API: Sync (F05): recover messages missed while disconnected
    Note over R: 10 minutes after its last refresh the stream rt:gw:gateway-1 expires
```

## F12. Deploy with draining

```mermaid
sequenceDiagram
    autonumber
    participant CD as Deploy script
    participant T as Traefik
    participant Gold as gateway (old)
    participant Gnew as gateway (new)
    participant C as Client

    CD->>Gnew: docker compose up gateway (new version)
    Gnew-->>T: /health/ready = 200 → accepts new connections
    CD->>Gold: SIGTERM
    Gold->>Gold: /health/ready = 503 → Traefik stops routing new connections
    loop Each connection
        Gold->>C: reconnect {after_ms: random[0, 60000)}
    end
    C->>C: Wait after_ms
    C->>Gnew: New connection (ticket, hello) → hello_ok
    C->>Gold: close 1000 on the old connection
    C->>C: Catch-up (in case messages went through the old gateway during the switch)
    Note over Gold: After 60 s: close the rest with 1012, exit
```

## F13. Event bus interruption

```mermaid
sequenceDiagram
    autonumber
    participant A as Client
    participant API as api
    participant PG as PostgreSQL
    participant WK as worker (relay)
    participant R as Redis/Valkey

    Note over R: Cannot write to events:* (or Redis/Valkey is down)
    A->>API: POST …/messages
    API->>PG: Send transaction + outbox → COMMIT
    API-->>A: 201 (the ACK still succeeds)
    API-xR: Fan-out fails → log, metric (FM-04/FM-13)
    WK-xR: XADD events:messaging fails → keep published_at = NULL, retry with backoff
    Note over WK: "Outbox backlog" alert when the oldest event is > 60 s old (QS-018)
    Note over A: Client without a WebSocket → poll REST /v1/sync/inbox every 15 s
    Note over R: Recovery
    WK->>PG: SELECT … WHERE published_at IS NULL ORDER BY id LIMIT 500
    WK->>R: XADD in batches; WAIT 1; UPDATE published_at
    R-->>WK: Consumers process the backlog (pushes older than 5 minutes are dropped, BR-020)
    Note over WK: fanout-repair replays fan-out for messages without a fanout:done mark
```

## F14. Registration, email verification, profile

**Decided on 2026-12-25 (`OQ-030`), built in STORY-0109.** Registration takes only the email and the language. The owner of the mailbox sets password, display name and username after opening the link, so it does not matter who registered the address.

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant API as api
    participant PG as PostgreSQL
    participant WK as worker (identity-mailer)
    participant M as Email (Mailpit in the demo)

    C->>API: POST /v1/auth/register {email, locale}
    API->>API: Rate limit per address
    API->>PG: INSERT users (unverified, no password, no name) ON CONFLICT (email) DO NOTHING
    API->>PG: SELECT the id of the account with this email
    API->>PG: Outbox: user.registered (new) or user.registration_repeated (existing)
    API-->>C: 202 (identical in every case, also when sending again)
    alt New or still unverified
        WK->>PG: Create verification_token (stored hashed, 24 hours)
        WK->>M: Email with the link (at most 5 per hour and address, then nothing)
    else Verified
        WK->>M: "Someone tried to register with your email" message (at most 3 per hour and account)
    end
    C->>API: POST /v1/auth/verify-email/check {token}, when the link is opened
    API-->>C: 200 {email}; or 410, and the page offers a new link
    Note over C: The page behind the link asks for password, display name and username
    C->>API: POST /v1/auth/verify-email {token, password, display_name, username}
    API->>PG: Token unused and valid? Otherwise 410, before anything else is done or said
    API->>API: Rate limit per account; BR-002: length, breached password list (k-anonymity); Argon2id
    API->>PG: One transaction: users (active, names) if still unverified; credentials; all tokens of the user used; outbox user.email_verified
    API-->>C: 204; or 400, 409 (username taken), 422 (password rejected), 429, 503, and the token stays valid
```

**The time of the answer does not show whether the email exists** (TH-11): a new, an unverified and a verified address run the same three statements and one commit; everything else, including the limit for emails, is work of the worker. Measured on the local Compose environment on 2026-12-25 with 600 requests each, in random order: median 6.80, 6.53 and 6.62 ms, with half of the requests of one kind spread over about 1 ms. An address is new only for the first request, so nobody can average the difference out.

**Of several requests with one token at the same time only one succeeds:** the transaction changes the account only while it is unverified, and the row lock lets the others wait and then find it active (`410`). The unique index decides between two accounts that want one username (`409`).

**A request without a valid token** receives `410` before its password is hashed or its username is looked up, so the endpoint does not tell strangers which usernames exist. Somebody with a link has 30 attempts per hour and account (`CompleteRegistrationPerUser`, `ASSUMPTION`).

**Checking the link** (`OQ-034`, STORY-0304) does not use it up and does not count as an attempt; the limit is 60 per hour and address (`CheckVerificationLinkPerAddress`, `ASSUMPTION`). If the check gets no answer or any other error than `410`, the page shows the form anyway. The answer names the email of the account: the client needs it to sign in with the password just set, and the link does not contain it. It tells nothing new to whoever has the link, because the link lets them take over the account. If that sign-in fails, the client goes to the sign-in page, which says that the account is ready.

**The breached password service does not answer:** completing the registration fails with `503` and `Retry-After` (fail closed, coding-guidelines §6); the attempt is not counted. **The link** has the token in the fragment (`{Public__AppUrl}/verify-email#token=…`), which browsers do not send to a server; the page behind it (STORY-0304) posts it. **Emails contain no text that somebody entered**, because anybody can cause them to anybody. `Idempotency-Key` has no effect on registration: the answer has no content, and a retry creates no second account, but sends another email.

**Sending again** is `POST /v1/auth/register` with the same address; all links work until one is used. The language stays the one of the first registration; the user changes it in the settings.

**The first username** does not set `username_changed_at`: it is not a change, so a typing error can be corrected once without waiting for 30 days (`BR-001`).

**Accounts from before STORY-0109:** a verified one keeps its password and has no username yet (`PUT /v1/me/username`). For an unverified one, the link replaces the stored password and display name.

**Changing the profile (STORY-0105):** `PATCH /v1/me` locks the row of the user, changes the fields that were sent, all or none, and writes `user.profile_updated` (`EVT-003`) with the names of the changed fields in the same transaction; no event when nothing changed, or only the language or the push preview. A user has 60 changes per hour (`UpdateProfilePerUser`, `ASSUMPTION`). `push_preview_enabled` decides what a push says (`FR-082`, F10). The picture comes with STORY-0702: `POST /v1/attachments {purpose: avatar}` as in F09, then `PATCH /v1/me {avatar_attachment_id}`; until then only `null` is accepted. The flag `accounts.profile` switches both changes off.

**Changing the username (`BR-001`):**

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant API as api
    participant PG as PostgreSQL

    C->>API: PUT /v1/me/username {username}
    API->>API: Form; 30 attempts per hour and user
    API->>PG: Lock the row of the user, then read it
    Note over API,PG: Same username → 200, nothing changes. Last change < 30 days ago → 422 with retry_after_seconds
    API->>PG: UPDATE users: the unique index decides, and waits for a transaction that has the username
    API->>PG: Remove a hold that has expired or is the user's own; any other hold → 409
    API->>PG: Hold the old username for 30 days; outbox user.profile_updated
    API-->>C: 200 with the profile; or 409 (taken or held, not distinguished)
```

- **The hold is looked up after the username is written, never before.** Somebody may be giving the username up at this moment. The unique index then waits for the end of that transaction, so the statement after it sees the new hold; a look before the write would miss it. Completing a registration does the same.
- **Two people who swap usernames at the same moment** can block each other; PostgreSQL ends one of the transactions, and both receive `409`, because both usernames were in use.
- **The previous owner may take the username back during the hold:** `BR-001` holds it against others, and nobody can be impersonated by the person it belonged to. It is still a change, so the limit of one per 30 days applies as well. As both periods begin with the same change, the owner has in practice no head start when the hold ends. An exception to the limit would allow switching between two usernames at will.
- **`409` does not say whether a username is taken or held,** so nobody learns that somebody has just given it up.

**Display names** follow one rule, here and in `POST /v1/auth/verify-email` ([DisplayName.cs](../../src/Modules/Identity/ChatCore.Identity/Domain/DisplayName.cs)): stored in NFC, with single spaces and none around the name (RFC 8266 §2.1); 1 to 64 code points, at least one of them visible; no control characters, no character with the Unicode property `Bidi_Control` or `Default_Ignorable_Code_Point`, no noncharacter, and none of the four symbols that Unicode describes as blank (U+2800, U+13441, U+13442, U+1D159). Exceptions, only where the character changes what is displayed: joiners and selectors in emoji (UTS #51), the flags of England, Scotland and Wales, joiners after a virama in the scripts of India and Sinhala, the joiner after ra in Bengali and Kannada, and the non-joiner between Arabic letters, which Persian needs (after RFC 5892 appendix A).

| Way to define the rule | Invisible characters | Joined emoji, Persian | Verdict |
|---|---|---|---|
| General categories only (`Cc`, `Cf`, …), built into .NET | Lets 4,036 of 4,186 through, such as U+3164, with which a name looks empty | Refuses all 1,614 joined emoji | No |
| PRECIS `FreeformClass` (RFC 8264, the base of the nicknames of RFC 8266) | Refuses them | Refuses joined emoji: the joiner is allowed only after a virama | No |
| **Unicode properties with exceptions by context** | Refuses all 4,186 | Allows every sequence of Unicode 17 | **Chosen** |

Counted on 2026-12-25 with the files `DerivedCoreProperties.txt`, `PropList.txt`, `emoji-sequences.txt` and `emoji-zwj-sequences.txt` of Unicode 17.0 (4,186 is the sum of both properties, some characters have both). The tables are not copied into the repo, because their licence (Unicode-3.0) is not among the allowed ones: .NET knows the format characters, [DisplayName.cs](../../src/Modules/Identity/ChatCore.Identity/Domain/DisplayName.cs) lists the 10 other ranges, and [display-name.test.mjs](../../scripts/tests/display-name.test.mjs) compares them with the Unicode data in Node.js. Known limits: between Arabic letters that do not connect anyway the non-joiner stays invisible, because .NET does not know which letters connect; the same is true for a joiner between two symbols that form no emoji (`©` and `®`) and for one after a virama at the end, which older Malayalam texts need; variants of Chinese characters and of Mongolian letters that need a selector are refused; letters that look alike (`а` and `a`) are not compared, because display names are not unique.

## F15. Forgotten password, change password

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant API as api
    participant PG as PostgreSQL
    participant R as Redis/Valkey
    participant WK as worker (identity-mailer)
    participant M as EmailSender

    C->>API: POST /v1/auth/password/forgot {email}
    API->>API: Rate limit per address
    API->>PG: SELECT the id of the account with this email
    API->>PG: Outbox: user.password_reset_requested (user_id null without an account)
    API-->>C: 202 (always identical)
    opt The account is active, at most 5 per hour and account
        WK->>PG: Lock the account; create a reset token (stored hashed, 1 hour), unless the password has changed since the request
        WK->>M: Email with the link, in the language of the account (timeout 5 s)
        WK->>PG: Use up the earlier reset tokens
    end
    C->>API: POST /v1/auth/password/reset/check {token}, when the link is opened
    API->>API: Rate limit per address
    API->>PG: Token unused and valid, account active?
    API-->>C: 204, or 410: the page asks for the email again
    C->>API: POST /v1/auth/password/reset {token, new_password, device?}
    API->>PG: Token unused and valid, account active? Otherwise 410, before anything else is done
    API->>API: Rate limit per account; BR-002: length, breached password list; Argon2id
    API->>PG: One transaction: lock the account, check the token again; password_hash; all reset tokens used; device; revoke ALL sessions; audit; outbox session.revoked ×N, user.password_changed
    API->>R: Revoked sessions into auth:revoked
    API-->>C: 204, or 200 {device_id} for a request with a device; after 400, 422, 429 and 503 the token stays valid
    WK->>M: Password change notification email
    Note over C,API: Change password while signed in (FR-009)
    C->>API: POST /v1/auth/password/change {current_password, new_password, revoke_other_sessions: true}
    API->>API: Rate limits per account (all attempts, wrong passwords); Argon2id of the current one; BR-002; Argon2id of the new one
    API->>PG: One transaction: lock the account, check that hash and session are still the same; password_hash; all reset tokens used; revoke the other sessions if asked; audit; outbox as above
    API->>R: Revoked sessions into auth:revoked
    API-->>C: 204; or 401 (current password wrong; audit auth.password.change_failed)
    WK->>M: Password change notification email
```

**The answer to `forgot` shows nothing about the account** (TH-11): every address runs one query and one insert into the outbox, and whether an email follows is decided by the worker. So the event is written also when there is no account, with `user_id` `null`. An unverified, suspended or closing account gets nothing. Measured on the local Compose environment on 2026-12-25 with 600 requests of each kind in random order: median 6.88 ms (active), 6.92 (suspended), 7.06 (unverified) and 7.09 (unknown), with half of the requests of one kind spread over about 2 ms. (Changed in STORY-0104: the api no longer sends the email itself, because waiting for the mail server only for existing accounts would show the difference. The token is created by the worker, so it is still in no event.)

**The newest link replaces the earlier ones,** as soon as its email has left: while the mail server is down, the link that the owner already has goes on working. A reset or a change uses up all of them, and a request from before it, which the worker handles late, sends nothing. Beyond the limit of 5 emails per hour and account (`PasswordResetEmailPerUser`, `ASSUMPTION`) nothing is sent and the last link stays valid, so somebody who keeps asking for an account that is not theirs cannot keep its owner without a link.

**Whoever sets a password locks the row of `identity.users` first** (data-model §2.1). Then the token, or the hash that the current password matched, is checked again, so of several requests at the same time only one succeeds:

| At the same time as a reset | First the reset | First the other |
|---|---|---|
| Sign-in with the old password | `401`: the hash is another one | Succeeds, and the reset ends its session |
| Refresh | `401`: the session has ended | Succeeds, and the reset ends the session with its new token |
| Change of the password | `401`: the hash is another one, and the session has ended | Succeeds; the link gets `410`, and the owner asks for another one |

**The WebSockets close as well:** every session that a reset or a change ends writes `EVT-004`, so its connections close with `4003` within 5 seconds (F16, `QS-014`). After a change the current session stays connected.

**The device that did the reset** counts as known to the account when the request names it (`device`, as for signing in), so the owner gets in there even while strangers use up the limit for unknown devices (F01, TH-10). The client stores the `device_id` of the answer and signs in with it.

**Limits:** `forgot` 20 per hour and address (`ForgotPasswordPerAddress`); `reset` 30 attempts per hour and account with a valid link (`ResetPasswordPerUser`); `change` 10 wrong current passwords per hour and account (`WrongPasswordPerUser`), against guessing from a stolen session, and 30 attempts altogether (`ChangePasswordPerUser`), because each costs password hashes and a change also an event and an email. All of them are an `ASSUMPTION`. Whoever uses up the limits of `change` keeps the owner from changing the password, but not from resetting it, which also ends the stolen session.

**A wrong current password writes the audit entry** `auth.password.change_failed` (`FR-095`; EM/PO, 2026-12-25), also when the client does not wait for the answer. It names the account as the target and not as the actor, because the session may be stolen, and has the ID of the session, never the input. There is none for `429`, `422` and `503`, nor when the password was right but it changed, or the session ended, before the change got the lock.

**The link** is `{Public__AppUrl}/reset-password#token=…`: the token is in the fragment, which browsers do not send to a server. The page takes it out of the address before anything renders and keeps it only in memory.

**Checking the link** (`OQ-037`) follows the rules of the other link (F14): it does not use the link up, does not count as an attempt and is limited to 60 per hour and address (`CheckPasswordResetLinkPerAddress`, `ASSUMPTION`); without an answer, or with any error other than `410`, the page shows the form. It answers `204` and does not name the email: after a reset the user signs in anyway.

**In the web client** a reset asks for the session once more, so a browser that was signed in to this account shows the sign-in page, and one that is signed in to another account keeps that session. When the answer to a reset is lost and the next attempt gets `410`, the page says that the password may have been changed. The same happens under the field for the current password when the answer to a change was lost. A wrong current password (`auth.invalid_credentials`) starts no refresh; only `unauthorized` does.

## F16. Session list, sign-out, remote sign-out

```mermaid
sequenceDiagram
    autonumber
    participant C1 as Current device
    participant API as api
    participant PG as PostgreSQL
    participant R as Redis/Valkey
    participant WK as worker (realtime-control)
    participant GW as gateway
    participant C2 as Signed-out device

    C1->>API: GET /v1/me/sessions
    API->>PG: Active sessions of the user with their devices
    API-->>C1: items[] (device, browser, last activity, current; location: OQ-036)
    C1->>API: DELETE /v1/me/sessions/{s2}
    API->>PG: Lock the account; is the session of the caller still active (else 401), is s2 one of the same account (else 404)?
    API->>PG: sessions.revoked_at = now, reason remote_logout; audit; outbox session.revoked
    API->>R: SET auth:revoked:{s2} EX 960 (REST refuses immediately)
    API-->>C1: 204
    WK->>R: events:identity → SET auth:revoked:{s2}; then SMEMBERS rt:session:{s2} → XADD rt:gw:* {control: close_session, session_id: s2}
    GW->>C2: close 4003
    C2->>C2: Delete IndexedDB, return to the sign-in screen (≤ 5 s, QS-014)
    Note over C1: Signing oneself out (FR-004): POST /v1/auth/logout → as above for the current session; the client deletes local data
```

**Signing out** (STORY-0102) ends the session of the access token and the one of the refresh cookie, so it also works after the access token has expired, and it needs the `Origin` of the web client. Every request checks `auth:revoked`; while Valkey does not answer, the api asks PostgreSQL instead, so REST goes on (`FM-13`) and no ended session gets in.

**Signing out other devices** (STORY-0103). `DELETE /v1/me/sessions/{id}` ends one session, `POST /v1/me/sessions/revoke-others` all but the one of the request. Both lock the account first, as signing in and changing the password do. So a sign-in at the same moment is either found and ended, or it comes afterwards and stays; a refresh at the same moment does not save the session, whichever comes first. A session that has just been ended itself ends no others any more (`401`): when two devices sign each other out at once, exactly one is left. Ending a session again answers `204` and writes only `auth:revoked` again, in case Valkey did not answer the first time. At most 60 of these requests per minute and session (`ASSUMPTION`), counted per session so that a stolen one cannot use up the limit of the owner. The list shows when a device last signed in or refreshed, so the time of a device in use can be about 5 minutes old. The address (`ip_last`) is not in the answer.

**No connection outlives its session** (STORY-0106), also when the session ends while the connection is being opened. Both sides write first and read afterwards, on the same Valkey, which runs one command after the other:

| | First | Then |
|---|---|---|
| Gateway, after `GETDEL` and before it reads the first frame | has the connection in its memory; `SADD rt:session:{s}` | `EXISTS auth:revoked:{s}`: closes with `4003` |
| Worker, for `EVT-004` | `SET auth:revoked:{s}` | `SMEMBERS rt:session:{s}`: a `control` entry to each of these gateways |

If the gateway reads before the worker has written, the worker reads later and finds the gateway; otherwise the gateway finds the key. Without an answer from Valkey the gateway refuses the connection (`1011`). The gateway repeats its side every 20 s and after every interruption, because `rt:session` expires after 120 s and Valkey can lose both keys.

- **Not the route of the device:** `rt:route` names only the newest connection of a device. An older one can be open on another gateway until its next ping, and after a new sign-in the route already belongs to the next session. For the same reason everything goes by session: a repeated or late event does not touch the next session of the device.
- **Valkey away when the session ends:** the event waits in the outbox. Once Valkey is back, the worker writes `auth:revoked`, so REST refuses the token, too. Until then PostgreSQL is asked. Between the return of Valkey and the event, a few seconds, such a token can still be accepted.
- **Measured** on 2026-12-25 on the development machine, from sending the sign-out to receiving `4003`: median 42 ms, maximum 223 ms (20 sign-outs through Traefik in the `local` profile). After Valkey was killed and started again: about 3 s, with and without its data.
- **Valkey loses the key after the event was handled:** nobody writes it again. REST accepts the access token until it expires (at most 5.5 minutes), but `POST /v1/realtime/tickets` asks PostgreSQL, so no connection comes out of it.
- **A session that expires** has no event. The ticket says until when the session lasts without a refresh; the gateway then closes with `1001`, and the client finds out with its next ticket whether the session goes on.
- **A gateway without Valkey for more than 10 minutes** may have missed the end of a session whose keys are gone by now. When Valkey is back, it closes all its connections with `1001`, and every client comes back with a new ticket.
- **Remaining risk:** if the host crashes in the second after the end of a session was handled, Valkey can lose the key and the entry (`everysec`, ADR-0027) although the event counts as processed. The connection then stays open until it breaks for another reason or the session would have expired; no refresh and no new ticket is possible.

## F17. Data export, account deletion

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant API as api
    participant PG as PostgreSQL
    participant WK as worker
    participant S3 as Object storage

    C->>API: POST /v1/me/data-exports (Idempotency-Key)
    API->>PG: privacy_requests (export, queued, due = +48 hours); audit
    API-->>C: 202
    WK->>WK: Call each module's IPersonalDataHandler.ExportAsync
    WK->>S3: exports/{id}.zip (JSON + my files)
    WK->>PG: completed; email with a link (presigned, 7 days)
    C->>API: POST /v1/me/deletion {password}
    API->>PG: users.pending_deletion; revoke all sessions; privacy_requests (erase, due +30 days); audit
    API-->>C: 202
    Note over WK: 30 days elapsed (scheduled job)
    loop Each module (idempotent, records progress)
        WK->>WK: IPersonalDataHandler.EraseAsync(user)
    end
    Note over WK: Identity deletes email, password, sessions; keeps the users row "deleted". Messaging leaves groups (BR-007), keeps sent messages (anonymised). Media deletes files. Notification deletes push subscriptions.
    WK->>PG: erasure_log; privacy_requests completed; outbox user.deleted
```

## F18. Find people, open a 1-1, manage groups

```mermaid
sequenceDiagram
    autonumber
    participant O as Owner
    participant API as api
    participant PG as PostgreSQL
    participant R as Redis/Valkey
    participant N as New member

    O->>API: GET /v1/users/lookup?username=lan (30/minute)
    API-->>O: UserPublic (or 404 if nonexistent / blocked / suspended)
    O->>API: POST /v1/conversations/direct {user_id}
    API->>PG: The conversation of the pair, if there is one (→ 200); IUserDirectory: the person
    API->>API: Person not active → 404; limit of 30 new ones per hour (BR-025)
    API->>PG: Transaction: INSERT … direct_key = "{min}:{max}" ON CONFLICT DO NOTHING → existing conversation (INV-14); both members (joined_at_seq = 0); membership_version = 1; outbox conversation.created
    API-->>O: 201 or 200, with the other person as peer
    O->>API: POST /v1/conversations/groups {title, member_ids} + Idempotency-Key
    API->>PG: Known Idempotency-Key → first answer (201), nothing else happens
    API->>PG: IUserDirectory: everybody at once; somebody not active → 422 cannot_add
    API->>API: Limit 10/hour (BR-025); before_persist hooks for the system message
    API->>PG: Transaction: idempotency key (known → first answer, being processed → 409); conversations; system.group_created message (seq 1); members (joined_at_seq = 0, owner = O); membership_version = 1; outbox; answer under the key
    API-->>O: 201
    API->>R: Fan-out message.new (system, seq 1) to everyone
    O->>API: POST /v1/conversations/{c}/members {user_ids:[N]}
    API->>PG: Without a lock: who is a member already; IUserDirectory: who is active; role, ≤ 500 → who will be added
    API->>API: before_persist hooks for the system message, which names exactly these people
    API->>PG: Transaction: idempotency key; lock the row; check the same again (other people than planned → roll back and plan again); system.member_added message (seq s); members N (joined_at_seq = s − 1); membership_version + 1; outbox member.added, message.created; answer under the key
    API->>R: Fan-out message.new (system) to everyone; membership.changed {added} to N
    API-->>O: 200 {added, rejected}
    O->>API: PATCH …/members/{N} {role: admin | member | owner}
    API->>PG: Without a lock: role of O, N is a member; IUserDirectory: public data of N
    API->>PG: Transaction: lock the row; check the same again; system.role_changed or system.owner_transferred message; role of N, and with owner in the same statement O becomes admin; membership_version + 1; outbox member.role_changed per person, message.created; audit
    API->>R: Fan-out message.new (system) to everyone; membership.changed {role_changed} to N, and to O after a transfer
    API-->>O: 200 with N as a member (nothing is stored if N has the role already)
    O->>API: DELETE …/members/{N}
    API->>PG: Transaction: lock the row; check the role; system.member_removed message (seq r); left_at_seq = r, with the name and picture of the group at this moment; membership_version + 1; outbox member.removed, message.created; audit conversation.member.removed
    API-->>O: 204 (also when N is not a member any more; then nothing is stored)
    API->>R: Fan-out message.new (system) to everyone, also to N; membership.changed {removed} to N (N can still read up to seq r; no member_count, BR-008)
    N->>API: DELETE …/members/{N}: leaving is the same with system.member_left, without audit; an owner with other members gets 422 (BR-007)
    Note over API,PG: An owner who is alone leaves in the same way; member_count becomes 0, so the same UPDATE sets status = archived; outbox also conversation.updated {status}; membership.changed {removed} without conversation
```

**One change after the other:** adding, removing and leaving lock the row of the conversation, like sending a message (F02). A message that a person sends while being removed gets a `seq` before the removal, or `404`; the same person added twice at the same time is added once; and of a removal and a leaving at the same time, only the first one posts a message.

**Exactly one owner (`INV-16`).** What a request has read before the lock may be wrong when it gets the lock, so the rules are checked again there:

| First | Then | Result of the second |
|---|---|---|
| B leaves or is removed | Ownership to B | `404`; the owner stays |
| Ownership to B | B leaves / an admin removes B | `422` `group.owner_must_transfer` / `403` |
| Ownership to B | The same owner transfers to C | `403`: they are an admin now |
| Somebody is added | The owner, alone until then, leaves | `422`; the owner stays |
| The owner, alone, leaves | Somebody is added, or a message is sent | `404`: the group is archived |

**An archived group** has no members, never gets any again, and is `404` for everybody, also for people who left earlier and could read their part of the history until then (`BR-007`). They get no frame about it and find out with their next sync (realtime-protocol §7). Its rows are deleted after 90 days (data-model §6). Repeating a message that was acknowledged before still gives its first answer.

**Do the people exist?** Messaging asks `IUserDirectory` of Identity, with one query for everybody in the request, before its own transaction and never while it holds the lock of a conversation. Only `active` accounts can be brought into a conversation (`BR-003`, `BR-024`) or become the owner of a group:

| Request | Somebody unknown, unverified, suspended, being deleted or deleted |
|---|---|
| `POST …/direct` | `404`. A conversation that exists already is still opened with `200`: it is in the list of the caller anyway |
| `POST …/groups` | `422`, `errors[0]` = `cannot_add` with a pointer to the first such person; no group, and the limit is not used up |
| `POST …/members` | In `rejected` with `cannot_add`; the others are added. A current member is `already_member`, whatever the state of the account |
| `PATCH …/members/{user_id}` with `owner` | `422` `group.cannot_be_owner`: nobody could take the ownership back from an account that nobody can use. `admin` and `member` work, because the owner can change them again |

An account that is suspended between this check and the commit is still brought in, as if the request had come a moment earlier. That is harmless, because nobody can sign in to it, and avoiding it would need a transaction across modules (ADR-0002). Blocks (STORY-0901) belong to the same places, with the same answers, and into the lookup.

**Muting (`FR-028`, STORY-0212).** `PATCH /v1/conversations/{id}/me` changes one row, the own one in `conversation_members`, without locking the conversation: nobody who sends a message waits for it. It is for current members only; everybody else gets `404`.

- **Whose clock:** the client sends `muted_for_seconds`, and the database adds them to its own time. `muted_until` takes a moment too, for clients that want one, and `infinity` or `null`. What is shown follows the clock of the server as well: the web client takes it from `server_time` of the inbox and looks every 5 s (`ASSUMPTION`), and when somebody comes back to the page, so a computer that was asleep notices the end too. Nothing is written when the time is over.
- **Who learns of it:** the answer goes to the device that asked, `conversation.updated` to all devices of this person. There is no event, no system message and nothing in the list of members.
- **Which state is newer:** muting does not change `head`. So each change raises `settings_version`, and a client keeps the settings with the larger number (realtime-protocol §7).
- **What stays:** messages arrive, count and order the list as before. Somebody who is removed keeps the setting in their row, cannot change it any more, and finds it again when they are added again (`OQ-029`).
- **Not yet:** `pinned` and `archived` are refused with `422` `conversation.setting_not_available` until STORY-0207, and nothing else in the request is stored then. Ignoring them would look like a success.
- **A device that was offline** learns of it with the next sync, for every conversation that is in the list on screen. One further down that has been quiet since is not read by a sync (ADR-0009 §1); its sign is right as soon as the list is opened that far.

**Names of members.** Messages carry only `sender_id`. `GET …/members` gives the current members of a group or a 1-1 with their public data, for current members only; everybody else gets `404`. One statement checks the reader and reads the page, ordered by user ID; when it is over, one question to `IUserDirectory` brings the names of the whole page. Clients keep the list and read it again when `membership_version` in the head has changed. A member without a row in Identity is shown like a deleted account, as in `peer` below. Somebody who has left is not in the list, although their messages are still in the history, and a former member gets no list at all: a client that has no name for a `sender_id` shows "Former member" in the language of the reader until `OQ-035` is decided.

**A new 1-1** has no system message (`last_seq` 0) and is in the inbox of both people at once. The web client hides it, except in the browser in which this user opened it: the other person should not see a conversation in which nobody wrote (EM/PO, 2026-12-25; `FR-027`). The answer of the inbox does not say who opened it, so the client keeps the IDs in `localStorage` until signing out (STORY-0315). Two requests for one pair at the same time: the second `INSERT` waits for the first transaction and then finds its conversation. Only the request that creates the conversation uses up the limit.

**Testing accounts:** the answers above tell whether an account is active, and refusals do not count towards `BR-025`. So every request for a new 1-1 or group also takes from a limit of its own, 60 per minute and user (`CheckPeoplePerUser`, `ASSUMPTION`, to be checked with `chat_ratelimit_rejected_total`); adding members already counts as sending.

**What `peer` shows.** The other person's public data as they are now, read with one query for the whole page:

| Account | `peer` |
|---|---|
| Active, suspended, being deleted | Name, username and picture, `deleted: false`. A suspension or a deletion in its grace period can be undone and concerns only that person, so it is not told. Such a person cannot be found by username, and with STORY-0901 a message to them is refused like one to somebody who has blocked the sender (F19) |
| Deleted, or without a row | `display_name` "Deleted user", `username` and `avatar_attachment_id` null, `deleted: true`, whatever is still in the row (ADR-0022) |

**Message requests** (`FR-031`, `BR-019`; to be built in STORY-0208, decided by the EM/PO on 2027-01-01):

- The first message of a 1-1 (`seq` 1) sets `request_state` of its recipient to `pending`, in the send transaction. Conversations that have messages already are not touched, also when nobody has answered.
- Until the recipient accepts or writes, only the sender has written. So the limit of 3 is `last_seq < 3`, checked under the lock of the conversation that the send transaction holds anyway: two messages at the same time cannot exceed it, and no query is added. The fourth is refused with `422` `conversation.request_limit`.
- A message of the recipient sets `accepted`. The sender learns of the acceptance through `conversation.updated`, and of nothing when declined: `me.awaiting_acceptance` stays `true`. Messages that are sent after declining are stored and count towards the 3; the conversation stays hidden.
- The requests of the inbox name up to 3 groups that both are in now (`shared_groups`). Only the recipient gets them.
- The client sends `decline` when its message with "Undo" goes away, so there is no request for taking it back. If the page ends before, the request is simply there again.

## F19. Blocking, reports, rate limits, audit

```mermaid
sequenceDiagram
    autonumber
    participant V as Victim
    participant API as api
    participant PG as PostgreSQL
    participant X as Harasser
    participant AD as Administrator (own host, own account)

    X->>API: POST …/messages ×25 trong 10 s
    API-->>X: 429 Retry-After (BR-025, FR-092)
    V->>API: POST /v1/reports {target_user_id: X, message_id, reason: harassment}
    Note over API: At most 20 reports in 24 hours, counted in trust.reports
    API->>PG: Snapshot the reported message + ≤ 20 preceding messages within V's window (BR-023); reports (open); audit; outbox report.created
    API-->>V: 201 → suggest blocking
    V->>API: PUT /v1/me/blocks/{X}
    API->>PG: blocks; outbox user.blocked; audit
    API-->>V: 204
    X->>API: POST …/messages to the 1-1 conversation with V
    API->>API: before_persist (1-1 only): IBlockQuery and the state of V's account
    API-->>X: 422 conversation.cannot_send (the same for every reason)
    AD->>API: GET /v1/admin/reports?status=open (amr contains otp): people and numbers, no content
    AD->>API: GET /v1/admin/reports/{id}: reported message and note
    API->>PG: audit admin.report.opened
    AD->>API: POST /v1/admin/auth/verify {code}, when the last code is older than 10 minutes
    AD->>API: POST /v1/admin/reports/resolve {report_ids, status: actioned, action: user_locked}
    API->>PG: users.locked; revoke X's sessions; audit admin.user.locked; outbox user.locked, report.resolved
    Note over X: All of X's connections close with 4003 (≤ 5 s)
```

**Blocking** (`BR-018`; to be built in STORY-0901 and STORY-0906, decided by the EM/PO on 2027-01-01):

- **One refusal for every reason.** A message in a 1-1 gets `422` `conversation.cannot_send` when one of the two has blocked the other, and when the account of the other person is suspended, being deleted or deleted. An error that came only from a block would name it. Both checks always run, so that the time of the answer does not differ either; they are one hook of `before_persist`, outside the transaction, and do not run for groups. Until STORY-0901 a message to a suspended account is stored.
- What cannot be hidden: the status disappears (F08), and somebody may draw their conclusions from refused messages.
- **In groups nothing changes on the server** except the push (F10). The client collapses messages by its list from `GET /v1/me/blocks`, because stored messages and history have no mark; it reads the list at the start, after every reconnection and when the page becomes visible again, so another device follows then. The read pointer follows the usual rule, and a collapsed row on the screen counts like a message, because the pointer is one number and passes over these messages anyway. The client never moves it only because blocked people have written: the group would see a false "seen".
- Blocking a stranger also takes their request out of the list. Unblocking does not bring it back, and does not deliver what was refused.

**Reports** (`BR-023`; STORY-0902 and STORY-0907): the limit is counted in `trust.reports` over the last 24 hours and not with the token bucket, so it survives a restart of Valkey, and `Retry-After` is the moment at which the oldest of the 20 no longer counts. Without `message_id` the snapshot is empty. Report and block are two requests: when only the report succeeds, the client says so and offers to block again. An `Idempotency-Key` makes sure that trying again after a lost answer reports once.

**Pictures as evidence** (`BR-023`; STORY-0902, decided by the EM/PO on 2027-01-02): after `report.created` the worker copies the processed pictures of the reported message, at most 10, to `evidence/{report_id}/` in the bucket `media`. So the deletion of files after a recall stays as it is, and the copy survives it. Repeating the copy is harmless. A message that is recalled within the seconds before the copy has no picture any more, and the administration says so. The copies are deleted 30 days after the report was closed; reopening it stops that while it is open.

**Handling reports** (`FR-093`; STORY-0904, decided by the EM/PO on 2027-01-02):

- **The list has no content**, so that what nobody has opened never leaves the server. A report, the messages before it, each group of messages of people not involved and each picture are requests of their own, each audited (`admin.report.opened`, `admin.report.context_opened`, `admin.report.picture_opened`).
- **One decision for several reports** names their IDs; all are of one person. In one transaction the rows are locked and decided, or, when one of them is not `open` any more, nothing happens and the answer is `409` with who decided what. A report that came meanwhile is not in the list and stays open. `message_removed` and `user_locked` happen with the decision, never without it.
- **Order of the queue:** people with an `illegal` report first, then by the oldest open report.
- **Own reports:** everything about a report whose target is the chat account of the caller (`users.chat_user_id`) answers `404`; the list only says that there is one. For other administrators the queue says whose chat account it is, and it can be suspended like any other.
- **Email to administrators:** a consumer of `report.created` sends the number of people waiting and a link, at most one email per hour (`ASSUMPTION`). Reports during that hour are in the next one.

**Administrator accounts** (`BR-027`, ADR-0033; STORY-0909, decided by the EM/PO on 2027-01-02):

- **Creating one:** `create-admin` of `ChatCore.Host` stores the account with its email, its name and, if it was given, the chat account of the same person, and prints a link to the administration. The token in it works once within 1 hour and is in the fragment of the address; only its hash is stored. The page behind it shows the email and asks for a password (`BR-002`), then for the first code. In the transaction that confirms the code the link is used up and the session starts; the owner gets an email. Until then nobody can sign in.
- **`reset-admin`** after a lost phone or password deletes the password and the secret, ends all sessions and prints a new link. `remove-admin` does the same without a link; the row stays, because the audit log and decisions name it.
- **Sign-in** is at `/v1/admin/auth` on the host of the administration, with the password and then the code, and with the limits of F01. Chat accounts get the same `401` there as a wrong password, and administrators get it at `/v1/auth/login`. `POST /v1/auth/password/forgot` sends nothing for the email of an administrator, and its answer is the usual one.
- **Codes:** the session stores when the last one was entered (`sessions.otp_at`) and when the administration was used last (`sessions.admin_seen_at`), and the admin endpoints read both there, not in the access token. A code works once: the account stores the last time step that was accepted (RFC 6238 §5.2). After 5 wrong codes in a row the account waits for 15 minutes (`ASSUMPTION`) on that device.
- **The session** ends 24 hours after the sign-in. After 1 hour without use a code opens it again.

## Recommendations & future extensions

1. Each diagram is an integration or e2e test scenario with the same flow ID (F01–F19), mapped in `traceability-matrix.md`.
2. Phase 2: add flows for an agent receiving `message.created`, streaming `message.delta`, and action approval cards.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-039` | `BR-020` sends no push while somebody was active within the last 30 s. A message that arrives in the 30 s after they have hidden or closed the page therefore gets no push, and nothing sends it later: they learn of it only with the next message or the next visit. (a) Leave it so. (b) The consumer keeps such a message and decides once more when the 30 s are over: no message is missed, and nobody is notified about what they have read; costs a delayed decision per person and conversation. (c) `hidden` ends the activity at once, and the 30 s count only for connections that end without it: smaller gap, but a push for everybody who looks at another tab for a moment, and `BR-020` changes | A missed notification about exactly the message that comes just after somebody leaves (`FR-081`) | (a), because no push is sent before STORY-0802. **Closed on 2027-01-01:** (b), once more 30 s after the message (`BR-020`, F10) | EM/PO |
| `OQ-035` | How does a client get the name of a sender who is not a current member any more, and how does a former member get any names? `GET …/members` lists current members for current members only. (a) History and `changes` get an additional field `users` with the public data of everybody who is named on the page (senders, `actor_id`, `target_ids`): one question to `IUserDirectory` per page, and only people whose messages the reader may read anyway. (b) `GET …/members` gets a parameter for former members: does not help former members, and shows who was in the group before the reader came. (c) An endpoint for names by ID: every ID could be asked, so it needs a check of shared conversations. Proposed: (a), an additive change of the contract | Without it a new device shows no names for people who have left, and none at all in a group the reader has left | The client uses a name it already knows, otherwise "Former member" | EM/PO |
