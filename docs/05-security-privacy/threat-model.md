---
title: "Threat model (STRIDE)"
status: approved
related:
  - ./security-requirements.md
  - ./data-inventory-and-retention.md
  - ../02-architecture/architecture.md
  - ../04-decisions/ADR-0013-authentication-sessions.md
  - ../04-decisions/ADR-0023-demo-on-demand-deployment.md
---

# Threat model (STRIDE)

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Identifies the assets, trust boundaries, STRIDE threats per component, measures and residual risks. Covers all mandatory threats: IDOR, session hijacking, XSS, malicious files/MIME spoofing, spam/flooding, token leakage, report abuse. |
| **Who reads it** | Engineers; the Security Engineer role; the person doing the security review at G3. |
| **When to update** | When adding a component, trust boundary or data flow; after every security incident; before every milestone (quick review). |

**Method:** draw a DFD with trust boundaries → apply STRIDE (Spoofing, Tampering, Repudiation, Information disclosure, Denial of service, Elevation of privilege) to each component and boundary-crossing flow → measures → residual risk (Low/Medium/High) after the measures. Each threat has a `TH-xx` ID for traceability to `security-requirements.md` and tests.

## 1. Assets

| Asset | Classification | Why it matters |
|---|---|---|
| Message content, files | Confidential | User privacy |
| Credentials (password hashes, TOTP secrets) | Restricted | Account takeover |
| Refresh tokens, access tokens, tickets, JWT signing keys | Restricted | Session hijacking |
| Emails, usernames, who talks to whom (metadata) | Confidential | Exposure of the social graph |
| Audit log, abuse reports | Confidential | Evidence, the reporter's privacy |
| Service availability | — | Demo and SLOs |
| CI/CD pipeline, images | — | Supply chain |

## 2. DFD and trust boundaries

```mermaid
flowchart LR
    subgraph TB0["TB0: Internet (untrusted)"]
        U["User's browser<br/>SPA + IndexedDB + Service Worker"]
        ATT["Attacker"]
        PUSH["Web Push service"]
    end
    subgraph TB1["TB1: Edge (demo: Cloudflare Tunnel; reference: managed LB)"]
        EDGE["TLS termination"]
    end
    subgraph TB2["TB2: Application host"]
        T["Traefik"]
        API["api"]
        GW["gateway"]
        WK["worker"]
    end
    subgraph TB3["TB3: Data (internal network only)"]
        PG[("PostgreSQL")]
        R[("Redis/Valkey")]
        S3[("Object storage")]
    end
    subgraph TB4["TB4: Operations"]
        GH["GitHub Actions, GHCR"]
        OPS["Operator"]
    end
    MAIL["Email"]

    U -- "HTTPS REST, WSS" --> EDGE --> T
    U -- "presigned POST/GET (file domain)" --> EDGE
    ATT -.-> EDGE
    T --> API
    T --> GW
    API --> PG & R & S3
    GW --> R
    WK --> PG & R & S3
    WK -- "Web Push" --> PUSH --> U
    WK --> MAIL --> U
    GH -- "signed images, secrets" --> TB2
    OPS -- "SSH / localhost" --> TB2
```

| Boundary | Flows crossing it | Main controls |
|---|---|---|
| TB0 → TB1 | All requests from browsers | TLS; IP rate limits; demo: Cloudflare Tunnel (no inbound ports opened) |
| TB1 → TB2 | Decrypted requests | Traefik routes only allowed paths; `X-Forwarded-*` headers trusted only from the edge |
| TB2 → TB3 | SQL, Redis commands, S3 | Internal Docker network; separate credentials per role, least privilege |
| TB2 → TB0 (outbound) | Web Push, email | Allowed host list (SSRF protection) |
| TB4 → TB2 | Deployment, operations | Signed images (cosign), signature checked before deploy; key-based SSH; secrets from GitHub Environments |

## 3. STRIDE table by component

### 3.1. Mandatory threats

| ID | Threat | STRIDE | Component | Measures | Residual risk | Reference |
|---|---|---|---|---|---|---|
| `TH-01` | **IDOR**: reading/changing other people's conversations, messages, files or sessions by changing an ID | I, E | api, gateway | All access goes through `IMembershipQuery` with the read window; no right → `404`; IDs are hard-to-guess UUIDv7 but this is **not** relied upon; automated negative authorization tests for every endpoint and frame (`NFR-021`); `typing`, `presence_subscribe` are checked at the gateway; `ack_delivered`/`mark_read` are checked in the worker | Low | QS-012, SEC-020 |
| `TH-02` | **IDOR through fan-out**: a person removed from a group still receives messages | I | api | `membership_version` (`RV-006`); the read window applies to history, sync, files and search | Low | ADR-0005 |
| `TH-03` | **Session hijacking** with a stolen refresh token | S | Identity | Rotating refresh tokens, reuse of any earlier one → session revoked (`INV-03`), except for 10 s after the replacement, when it gives the same new token and no second one (ADR-0030); cookie `HttpOnly; Secure; SameSite=Strict; Path=/v1/auth`; session list + remote sign-out; email on password change; a wrong current password when changing it is limited and in the audit log (F15) | Medium (an attacker who uses it before the victim still has a window until the next refresh) | QS-013 |
| `TH-04` | **Session hijacking** with an access token leaked through XSS | S, I | SPA | Access token only in memory, valid for 5 minutes; strict CSP; no `localStorage` | Medium (XSS can still use the token while the page is open) | TH-05 |
| `TH-05` | **Stored XSS** through message content, display names, file names, group names | T, E | SPA | Displayed only as text nodes (React escapes by default, `dangerouslySetInnerHTML` forbidden by lint); no HTML blocks (ADR-0015); links only `http(s)`; CSP `default-src 'self'; connect-src 'self' <address of the gateway> <file domain>; img-src 'self' blob: <file domain>; frame-src <file domain>; script-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'` (`blob:` only for pictures, which cannot run code: those that somebody has chosen and that are only in this browser; a frame only to save a file, hidden and with `sandbox="allow-downloads"`); Trusted Types where the browser supports them | Low | SEC-010 |
| `TH-06` | **Malicious files, MIME spoofing**: uploading HTML/SVG/JS disguised as an image to run on the application's origin | T, E | Media, object storage | Real type by magic bytes, allowlist without SVG/HTML; separate file domain; `Content-Disposition: attachment` for non-image files; `nosniff`; images are decoded and re-encoded by libvips (removes hidden payloads and all metadata), and the original is deleted; pixel limits against decompression bombs; the image processing worker runs with least privilege | Medium (no malware scanning yet, `OQ-015`) | ADR-0012 |
| `TH-07` | **Spam/flooding** of messages, conversation creation, WebSocket connections | D | api, gateway | Three-layer rate limits (`BR-025`); frame and connection limits; email verification before messaging; message requests from strangers (`FR-031`, Should); blocking | Medium (mass junk accounts are still possible; no CAPTCHA yet) | FR-092 |
| `TH-08` | **Token leakage** through logs, URLs, Referer | I | Edge, Traefik, app | Single-use 30 s WebSocket ticket instead of a token in the URL; the query of every URL cut from logs and spans of the app, no access log in Traefik, tickets stored under a hash (F01); `Authorization` and cookies masked in logs (app and Collector); `Referrer-Policy: no-referrer`; presigned URLs valid for 5 minutes | Low | ADR-0013, ADR-0017 |
| `TH-09` | **Report abuse**: mass reporting to harass, or to get someone suspended | D, R | Trust & Safety | Limit of 20 reports/day; no automatic suspension by report count; administrators view the content snapshot; the reported person does not know who reported them; audit log of every decision | Low | BR-023, FR-093 |

### 3.2. By component

| ID | Component | STRIDE | Threat | Measures | Residual risk |
|---|---|---|---|---|---|
| `TH-10` | Identity | S | Password guessing (brute force, credential stuffing) | Rate limits by account and IP, growing waits; a stranger cannot use up the limit of a device that the owner has used; from many networks together they can keep the owner out on new devices while the attack lasts (F01; accepted by the EM/PO on 2026-12-25, section 4); at most as many hashes at the same time as processors; Argon2id; breached password check; existence of an email is not revealed | Medium |
| `TH-11` | Identity | I | Account enumeration through registration/sign-in/forgotten password/username lookup, and through opening a 1-1, creating a group or adding members with the ID of an account | Sign-in gives the same `401` after the same work for every reason (F01); Uniform `202` response; registration, also when it asks for another link, does the same work whether the email exists or not, and the worker sends what follows from the difference (F14); so does a forgotten password (F15); a username is checked only for somebody with a valid link, 30 attempts per hour; exact username lookup rate-limited to 30/minute (`RV-018`); opening a new 1-1 (`404`), creating a group (`422`) and adding members (`cannot_add`) also tell whether an account is active, but not why it is not (F18): a new 1-1 and a group are limited together to 60 requests per minute and user, also refused ones (`CheckPeoplePerUser`, `ASSUMPTION`, to be checked with `chat_ratelimit_rejected_total`), adding members like sending (`SendPerUser`, `BR-025`) | Low |
| `TH-28` | Identity | S | Impersonation with a display name that contains invisible characters or changes the text direction, or with a username that somebody has just given up | One rule for display names in registration and profile; old usernames are held for 30 days (`BR-001`); the same `409` for taken and held (F14) | Low: letters that look alike are possible, and display names are not unique; the username tells people apart |
| `TH-12` | Identity | E | Privilege escalation to administrator | A chat account never becomes an administrator; administrator accounts are made only by a command on the server, and password and codes are set only with its single-use link (`BR-027`, ADR-0033); tokens of the chat have another audience; each code works once; admin endpoints require `amr` with `otp` + re-authentication within 10 minutes for write operations (`RV-019`); audit | Low |
| `TH-13` | Gateway | S | Cross-site WebSocket hijacking | A ticket can be obtained only with an access token (not a cookie); `Origin` check, `403` also without the header (`SEC_TH13_RealtimeTickets`) | Low |
| `TH-14` | Gateway | D | Opening thousands of connections, deliberately slow clients | At most 20 connections per user, one for each session (`BR-026`), and a limit per gateway; bounded send queue, close with `4008`; 10 s `hello` timeout | Low |
| `TH-15` | Messaging | T | Forging `seq` or `sender_id`, faking system messages | `seq`, `sender_id` and system `type` values are set by the server; users can create only `text`, `media`, `file` (`AllowedCreators`) | Low |
| `TH-16` | Messaging | R | A user denies having sent/recalled a message | Messages store `sender_id`, `created_at`; a recall records `deleted_by`; administrative actions are audited | Low |
| `TH-17` | Notification | I, E | **SSRF** through an arbitrary Web Push endpoint (`RV-017`) | Allowlist of push service hosts, compared as whole names; HTTPS only, no port, no user name; checked when it is stored and again before sending; redirects not followed | Low |
| `TH-18` | Notification | I | Message content shown on the lock screen | Option to turn off previews (`FR-082`); RFC 8291-encrypted payload, so the push service cannot read it | Low |
| `TH-19` | Object storage | I | Files exposed through guessable URLs or a public bucket | Private bucket; random object keys; 5-minute presigned GET after a permission check | Low |
| `TH-20` | PostgreSQL, Redis/Valkey | I, T | Direct access to the data stores | Internal network only; separate credentials per role; the gateway has no DB rights; Redis/Valkey has a password and ACLs | Low |
| `TH-21` | Outbox, events | I | Message content leaking into consumer logs | Consumer rules (`events-catalog` §4); filtering at the Collector; weekly log sample checks (`NFR-030`) | Medium |
| `TH-22` | Admin | E, I | XSS in the application escalating to administrative actions; administrators reading unrelated messages | A host, accounts and sessions of their own (ADR-0033): a script in the chat has neither the origin nor the token; `Origin` checked where the cookie counts, because both hosts are one site; TOTP re-authentication for write operations; report snapshots limited to 20 messages; the list has no content, messages before the reported one and those of people not involved come only on request and without names; every opening audited; removing messages only through a report about them | Medium |
| `TH-23` | SPA, IndexedDB | I | Shared computers: the next person reads messages left in IndexedDB (`RV-021`) | Signing out deletes IndexedDB; guidance not to use shared computers | Medium |
| `TH-24` | Edge (demo) | I | Cloudflare Tunnel terminates TLS at the edge; the edge provider processes decrypted data | Test data and invited testers only; stated in the DPIA; the reference topology uses its own infrastructure's LB | Medium (accepted for the demo) |
| `TH-25` | CI/CD | T, E | Malicious dependency, malicious action, replaced image | Actions pinned by SHA; Dependabot; dependency and image scanning; SBOM; cosign signing and verification before deploy; minimal `GITHUB_TOKEN` permissions | Medium |
| `TH-26` | Entire system | D | Reconnect storm or retry storm causing an outage | FM-01, FM-06: jitter, rate limits, circuit breaker | Low |
| `TH-27` | Media worker | E | Vulnerability in the image decoding library (RCE); a file that crashes the decoder or uses up memory and time | Keep libvips/NetVips up to date; the decoder is a program of its own for each picture, with a time limit, without the settings of the worker, able to read four formats only, and the first to be ended when the memory runs out (STORY-0702); the worker runs non-root with a read-only filesystem and no unnecessary credentials, and its key of the storage may not change uploads. What remains: the program runs as the same user and could read the secret files of the worker; STORY-0705 gives it a container of its own before the demo is public (ADR-0002) | Medium |

## 4. Accepted residual risks

| Risk | Reason for acceptance | Revisit when |
|---|---|---|
| No malware scanning yet (TH-06) | Cost; test users; non-image files are always downloaded as attachments | There are real users (`OQ-015`) |
| No CAPTCHA, no protection against mass junk accounts yet (TH-07) | Demo scale | Abnormal registrations are observed |
| Somebody with many networks can keep an owner out on a new device while the attack lasts (TH-10) | Decision of the EM/PO, 2026-12-25: no separate story. Devices that have signed in before are not affected; after a reset through the email the device that did it counts as known, so the owner gets in there (F15) | Owners report it, or `chat_ratelimit_rejected_total` shows such an attack |
| MFA for administrators only (TH-03, TH-10) | G1 decision (`OQ-011`) | There are real users |
| TLS terminated at Cloudflare's edge (TH-24) | Zero cost for the demo | Moving to the reference topology |

## Recommendations & future extensions

1. Rerun a quick threat model (30 minutes) at the start of each milestone; update it when flows are added.
2. Phase 2: add agent threats: prompt injection from message content, agents exceeding read permissions, executing unapproved actions, data leaking to the LLM provider.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-015` | Enable real malware scanning before the beta? | TH-06 | No | EM/PO, at G3 |
| `OQ-030` | Somebody registers first with an address that is not theirs, and its owner opens the verification link (account pre-hijacking): whose password counts? | TH-11, `FR-001`, `FR-002`, `FR-006`, `BR-003`, F14 | **Closed on 2026-12-25:** registration takes only the email and the language; password, display name and username are set after opening the link, so they belong to the owner of the mailbox. An unverified account has no password and cannot sign in (`INV-02`). Another email is sent by entering the address again, always with the same response. Built in STORY-0109 | EM/PO |
