---
title: "ADR-0030: A replaced refresh token is accepted for 10 seconds and answered with the same new one"
status: approved
adr_status: accepted
related:
  - ./ADR-0013-authentication-sessions.md
  - ../03-design/domain-model.md
  - ../03-design/message-flows.md
  - ../05-security-privacy/threat-model.md
---

# ADR-0030: A replaced refresh token is accepted for 10 seconds and answered with the same new one

## Purpose & audience

Adds a short grace to the rotation of refresh tokens in [ADR-0013](./ADR-0013-authentication-sessions.md) item 3 and to `INV-03`. **Everything else in ADR-0013 stays in force.** Audience: engineers who work on sign-in or on the web client, Security Engineer.

**Who decided what.** The EM/PO decided on 2026-12-25 the grace of 10 seconds, that every earlier token of a session must be recognised, and that concurrent requests and late answers must not end a session. How this is done (options B to D below, the family in the token, the minimum age of 20 seconds) was left to the implementation in STORY-0102, with a comparison of at least two ways.

## Context

- ADR-0013 replaces the refresh token on every use and ends the session when a replaced one is used. If the answer with the new token gets lost, an honest client has only the replaced one and would be signed out.
- A browser has one cookie for all tabs. Tabs that wake up together send the same cookie at the same time, and their answers arrive in any order; the last `Set-Cookie` that arrives stays.
- `data-model.md` planned the hash of the previous token only. A token that is older than that would have been unknown: refused, but not noticed as stolen (`QS-013`).
- Requests reach different processes, whose clocks differ.

## Decision drivers

1. A stolen token is noticed: after the thief and the victim have both gone on, one of them uses a replaced token.
2. Lost, concurrent and late answers do not end a session.
3. Whoever reads the database cannot use what is stored there.
4. No table that grows with every refresh.

## Options

**A. No grace; the client takes care** (Web Locks, STORY-0304). Cannot help when an answer gets lost.
**B. An additional token for every repeated request.** During the grace every use of the replaced token creates one more valid token. Ory Hydra 26.2.0 (`rotation_grace_period`) and OpenIddict 7.10.1 (`RefreshTokenReuseLeeway`, 30 s) work like this.
**C. The same new token, calculated.** The token is a signed counter, so the server can produce the current one at any time. Supabase Auth 2.200.0 works like this; its signing key per session is in the database.
**D. The same new token, stored sealed.** Tokens are random. The new one is stored encrypted with a key derived from the token it replaces.

## Comparison

| Criterion | A. No grace | B. Additional token | C. Same token, calculated | D. Same token, sealed |
|---|---|---|---|---|
| Operational complexity | Low | Medium: a session has several valid tokens | Medium: one more key to protect and rotate | Low: no key |
| Performance | 1 update | 1 insert per use | 1 update | 1 update, AES-GCM on 64 bytes |
| Scalability | Good | A row per token, up to 25,920 per device in 90 days (one every 5 minutes) | One row per session | One row per session |
| Cost | 0 | 0 | 0 | 0 |
| Risk | Honest users are signed out | **A thief who is quick gets a branch of their own.** Victim and thief then never use the same token again, so the theft is not noticed; or the branches exclude each other, and a late answer ends the session | Whoever reads the database can make tokens, unless the key is kept elsewhere | Whoever has the replaced token **and** the database row gets the new one; within the grace the token alone is enough anyway |
| Lock-in | None | None | None | None |
| Ecosystem maturity | High (RFC 9700 §4.14.2) | High | In production at one large provider | The parts are standard (HKDF, AES-GCM); the combination is ours |
| Hiring difficulty | Easy | Easy | Medium | Medium |

## Decision

Choose **D**.

1. **Token:** 512 random bits: 256 of the *family*, which all tokens of a session share, and 256 of its own. The database has the SHA-256 of the family and of the whole token. The family finds the session, so **every** earlier token is recognised, without a list. Somebody without a token of the session cannot make one that ends it.
2. **Grace: 10 seconds** (`ASSUMPTION` of the EM/PO; to be checked with `chat_auth_refresh_reuse_total` during the first demo with testers). The token that was replaced last gets the same new token as the first request, and a new access token. After that, and for older tokens at once: the session is revoked (`reuse_detected`), with an audit entry and `EVT-004`; the answer is the same `401` as for an unknown token.
3. **Minimum age: 20 seconds**, twice the grace. A token that is younger is accepted but not replaced yet, and the answer has no cookie, because the client has the right one. Otherwise a late answer could put a token into the cookie that has already been replaced: the last answer **with** a certain token leaves at most 10 s after the token was issued, and a newer one exists after 20 s at the earliest. So an answer may be up to 10 s late without harm. In normal use (one refresh every 5 minutes) every use still replaces the token.
4. Requests for one session are processed one after the other (row lock), and only the clock of PostgreSQL counts.
5. The cookie is not deleted with a `401`, because that answer may be late, too, and the browser may have signed in again since.

`INV-03` reads from now on: a refresh token is replaced when it is used; the replaced one is accepted for 10 more seconds and gives the same new one; every other use of a replaced token revokes the session.

## Consequences

- Positive: a retry after a lost answer, and any number of tabs, keep the session signed in, without help from the client. One token per session is current at any time, so theft is still noticed.
- Negative: a thief who uses a stolen token within 10 s after it was replaced gets the current token and is noticed only at the next refresh of the victim or their own, usually after 5 minutes, instead of at once.
- Negative: a client that is offline for more than 10 s after its request reached the server has to sign in again.
- Negative: an answer that is more than 10 s late can still end the session. The Web Locks of STORY-0304 make this rarer; the web client MUST NOT start a second refresh while an answer is pending in another tab.
- Follow-up: none for STORY-0103 and STORY-0104, which only set `revoked_at`.

## Conditions for revisiting

- `chat_auth_refresh_reuse_total` rises without signs of theft: raise the grace, and the minimum age with it.
- Tokens are bound to the device (DPoP, Device Bound Session Credentials): then the grace could be longer without risk.

## References

Read on 2026-12-25 at these tags; no code was copied.

- Supabase Auth v2.200.0, MIT: `internal/tokens/service.go` (lines 474 to 580), `internal/crypto/refresh_tokens.go`. It also accepts the token before the current one without a time limit, which the decision of the EM/PO excludes.
- Ory Hydra v26.2.0, Apache-2.0: `persistence/sql/persister_oauth2.go`, `gracefulRefreshRotation`.
- OpenIddict 7.10.1, Apache-2.0: `src/OpenIddict.Server/OpenIddictServerHandlers.Protection.cs`, `IsReusableAsync`.
- RFC 9700, OAuth 2.0 Security Best Current Practice, §4.14.
