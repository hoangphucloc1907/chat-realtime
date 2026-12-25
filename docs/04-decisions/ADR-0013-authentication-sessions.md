---
title: "ADR-0013: Authentication, session management and WebSocket authentication"
status: approved
adr_status: accepted
related:
  - ./ADR-0004-realtime-protocol.md
  - ./ADR-0021-secrets-management.md
  - ./ADR-0030-refresh-token-grace.md
  - ../01-requirements/srs.md
---

# ADR-0013: Authentication, session management and WebSocket authentication

## Purpose & audience

Fixes the mechanisms for sign-in, tokens, per-device sessions, session revocation and authentication of WebSocket connections. Item 3 of the decision is supplemented by [ADR-0030](./ADR-0030-refresh-token-grace.md). Audience: engineers, Security Engineer.

## Context

- `FR-001`–`009`, `BR-026`, `BR-027`; `NFR-023`: session revocation takes effect within ≤ 5 s on REST and WebSocket.
- The client is an SPA; browsers do not allow setting the `Authorization` header when opening a WebSocket.
- Target ASVS L2; an extension path to enterprise OIDC/SSO.

## Decision drivers

1. Nearly immediate session revocation.
2. Tokens are not easily stolen through XSS.
3. No long-lived tokens in URLs.
4. Extensible to external IdPs.

## Options

**A. Server-side sessions + cookie** (an opaque session ID in an HttpOnly cookie; every request looks up the session).
**B. Short-lived JWT access token in memory + rotating refresh token in an HttpOnly cookie**, with sessions stored on the server and a revocation list check.
**C. External IdP** (self-hosted Keycloak, or a managed service such as Auth0/Entra) with OIDC.

For WebSocket:
**W1.** Access token in the query string.
**W2.** Cookie sent with the handshake.
**W3.** A single-use, short-lived ticket obtained over authenticated REST and sent in the query string.

## Comparison

| Criterion | A. Session + cookie | B. Short JWT + refresh | C. External IdP |
|---|---|---|---|
| Operational complexity | Low | Medium | High (Keycloak) or dependent on a service |
| Performance | Session lookup on every request (cacheable) | Local signature verification + a small revocation list lookup | Same as B |
| Scalability | Good with a cache | Good; other services (gateway, Phase 2) verify tokens without calling Identity | Good |
| Cost | 0 | 0 | High (managed) or more operations |
| Risk | CSRF must be handled for every request | Rotation and reuse detection must be done correctly | External dependency; user data leaves the country |
| Lock-in | None | None | High with a managed service |
| Maturity | High | High (OAuth 2.0 Security BCP, RFC 9700) | High |
| Hiring difficulty | Easy | Easy | Medium |

| Criterion (WebSocket) | W1. Token in the URL | W2. Cookie | W3. Single-use ticket |
|---|---|---|---|
| Risk | A long-lived token leaks through proxy logs and history | Cross-site WebSocket hijacking if `Origin` is not checked; difficult when the API and gateway are on different domains | A ticket leaked through logs is valid for only 30 s and a single use |
| Complexity | Low | Low | 1 extra REST request |

## Decision

Choose **B + W3**, behind the `IdentityProvider` port (default adapter: local credentials).

1. **Passwords:** hashed with Argon2id using at least the parameters in the current OWASP recommendation (e.g. m = 19 MiB, t = 2, p = 1), behind the `IPasswordHasher` interface; the specific library is chosen in M0, on the criterion that it is still maintained. Breached passwords are checked with a k-anonymity mechanism (`BR-002`).
2. **Access token:** an asymmetrically signed JWT (EdDSA or ES256), valid for 5 minutes, containing `sub`, `sid` (session ID), `did` (device ID) and `wid` (workspace). The client keeps it in memory, not in `localStorage`.
3. **Refresh token:** opaque, 256 random bits, stored hashed on the server; cookie `HttpOnly; Secure; SameSite=Strict; Path=/v1/auth`. **Rotated on every use**; reusing a rotated token revokes the whole session chain and writes an audit entry (`QS-013`).
4. **Sessions:** the `sessions` table has one row per device, following `BR-026`; it is the source for `FR-007`.
5. **Revocation ≤ 5 s:** on revocation, the `sid` is written to a revocation set in Redis/Valkey (TTL = access token lifetime). The API checks this set on every request (one O(1) command). A `session.revoked` event goes to the gateway holding that session's connection, which closes it with code `4003`.
6. **WebSocket (W3):** `POST /v1/realtime/tickets` (requires an access token) returns a random ticket, valid for 30 s and a single use, stored in Redis/Valkey with the `user_id`, `sid` and `did`. The client opens `wss://rt.<domain>/v1?ticket=...`. The gateway consumes the ticket atomically (`GETDEL`), checks that the `Origin` header is on the allowlist, and binds the connection to the session. Load balancer and gateway logs MUST mask the `ticket` parameter.
7. **WebSocket connections outlive access tokens:** the gateway does not need a valid access token; the connection's rights are tied to the session, and when the session is revoked the connection is closed (item 5).
8. **Signing keys:** have a `kid` and are published through an internal JWKS; rotated every 90 days, with old keys kept for verification until the last token expires (ADR-0021).
9. **Administrators:** TOTP is mandatory (`BR-027`); admin endpoints require an `amr` claim containing `otp`.
10. **CSRF:** the API only accepts access tokens through the `Authorization` header, so it is not vulnerable to CSRF; only the refresh endpoint relies on a `SameSite=Strict` cookie plus an `Origin` check.

## Consequences

- Positive: fast revocation; tokens are not in storage readable by JavaScript; a ticket leaked through logs is harmless; Phase 2 and the gateway verify tokens without calling Identity.
- Negative: in-house refresh flow and reuse detection; reloading the page must call refresh to get a new access token.
- Follow-up: security tests for refresh token reuse, expired tickets, tickets used twice and unknown `Origin` values.

## Conditions for revisiting

- Enterprise SSO is required: add an OIDC adapter (Identity becomes a relying party), keeping internal sessions and tokens.
- MFA for all users or passkeys are required (`OQ-011`).

## Recommendations & future extensions

- Passkeys (WebAuthn) are the logical next step and reduce password risk.
- Phase 2: agents use separate tokens scoped to conversations (`member_type = agent`), issued by the same signing service.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-011` | MFA only for administrators or for all users? (defined in the SRS) | Identity scope | **Closed at G1:** administrators only | EM/PO |
