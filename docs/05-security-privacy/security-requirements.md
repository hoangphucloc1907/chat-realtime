---
title: "Security requirements (mapped to OWASP ASVS L2, API Top 10, NIST SSDF)"
status: approved
related:
  - ./threat-model.md
  - ../01-requirements/quality-attributes.md
  - ../07-quality/test-strategy.md
---

# Security requirements

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Turns target `NFR-020` (OWASP ASVS Level 2) into concrete `SEC-xxx` requirements for the project, mapped by chapter to ASVS 5.0, OWASP API Security Top 10 (2023) and NIST SSDF (SP 800-218), with how each is verified. |
| **Who reads it** | Engineers; the person doing the security review at G3. |
| **When to update** | When adding a feature with a new attack surface; when a new ASVS version is released; after a security review. |

**How ASVS is applied:** mapped at the **chapter** level of ASVS 5.0. Mapping to individual ASVS requirement IDs is done in the security review at M4 (story `STORY-1206`), because that is when there is code to verify. "Verification" column: `AT` = automated test, `CR` = code review, `DAST` = OWASP ZAP, `CFG` = configuration check.

## 1. Requirements by ASVS 5.0 chapter

| ID | ASVS chapter | Project requirement | Verification | Threats |
|---|---|---|---|---|
| `SEC-001` | Encoding and Sanitization | No string concatenation into SQL (parameterised only: EF Core, Npgsql parameters); no string concatenation into Redis commands other than keys whose format has been checked | CR, SAST | — |
| `SEC-002` | Validation and Business Logic | Validate all input against JSON Schema at the boundary; limit body size (REST 64 KiB unless declared otherwise), frames 4 KiB; business rules (`BR-xxx`) are checked on the server | AT | TH-15 |
| `SEC-003` | Validation and Business Logic | Prevent abuse of business flows: rate limits per `BR-025`, report limits, conversation creation limits | AT | TH-07, TH-09 |
| `SEC-010` | Web Frontend Security | Strict CSP (threat model TH-05), `frame-ancestors 'none'`, no inline scripts; React does not use `dangerouslySetInnerHTML` (blocked by ESLint); Trusted Types where possible | CFG, DAST | TH-05 |
| `SEC-011` | Web Frontend Security | Refresh cookie `HttpOnly; Secure; SameSite=Strict`; check `Origin` at `/v1/auth/refresh`, `/v1/auth/logout` and in the WebSocket handshake | AT | TH-13 |
| `SEC-020` | API and Web Service | Object-level authorization for every endpoint and frame; `404` when there is no right to see, `403` when visible but the role is missing (api-guidelines §3); negative authorization tests | AT | TH-01, TH-02 |
| `SEC-021` | API and Web Service | Do not return other people's sensitive fields (`client_msg_id`, email, `last_seen` when hidden) | AT | TH-01 |
| `SEC-030` | File Handling | Allowlist by magic bytes; size limits enforced in storage (POST policy); separate file domain; `Content-Disposition`; pixel limits; random object keys | AT, CR | TH-06 |
| `SEC-040` | Authentication | Argon2id; passwords of 12–128 characters, breached password check, no composition rules; rate limit + backoff; generic error messages; TOTP for administrators | AT | TH-10, TH-11 |
| `SEC-041` | Authentication | Verification/reset tokens: random ≥ 128 bits, stored hashed, single use, expiring; a password reset revokes all sessions | AT | TH-03 |
| `SEC-050` | Session Management | Per-device sessions, 30-day sliding and 90-day absolute expiry; revocation ≤ 5 s on REST and WebSocket; signing out deletes local data | AT | TH-03 |
| `SEC-051` | Session Management | Refresh tokens rotate on use; reuse of any earlier one detected → session revoked + audit; grace of 10 s (ADR-0030) | AT | TH-03 |
| `SEC-060` | Authorization | Group permission matrix (`BR-006`) checked on the server; administrators have accounts, a host and an audience of their own (ADR-0033), re-authentication for write operations | AT | TH-12, TH-22 |
| `SEC-070` | Self-contained Tokens | Asymmetrically signed JWTs (EdDSA/ES256), checking a fixed `alg`, `exp`, `iss`, `aud`, `kid`; 30 s clock tolerance; revocation list by `sid` | AT | TH-03, TH-04 |
| `SEC-080` | Cryptography | Use only standard .NET libraries; TOTP secrets encrypted at rest (AES-GCM, key from a secret); no home-grown algorithms | CR | — |
| `SEC-090` | Secure Communication | TLS 1.2+ at the edge; HSTS; WebSocket only over `wss` outside local; the internal network is not public | CFG | TH-20 |
| `SEC-100` | Configuration | No secrets in the repo/image (gitleaks); secrets as read-only files; security headers (api-guidelines §10); detailed error pages off in demo/production; non-root containers, read-only filesystem where possible | CFG, CI | TH-25 |
| `SEC-110` | Data Protection | No message content/tokens in logs (`NFR-030`); `Cache-Control: no-store`; IndexedDB deleted on sign-out; data kept per its retention period (`data-inventory-and-retention.md`) | CR, CFG | TH-21, TH-23 |
| `SEC-120` | Secure Coding and Architecture | Module boundaries checked by architecture tests; dependencies scanned; SBOM | CI | TH-25 |
| `SEC-130` | Security Logging and Error Handling | Append-only audit log for sensitive actions (`FR-095`); security log for repeated authorization denials (QS-012 alert); Problem Details expose no internal details | AT | TH-16 |
| `SEC-140` | OAuth and OIDC | Not applicable in Phase 1 (no external IdP); applies when an OIDC adapter is added | — | — |
| `SEC-150` | WebRTC | Not applicable in Phase 1 | — | — |

## 2. OWASP API Security Top 10 (2023)

| Risk | Measures | SEC |
|---|---|---|
| API1 Broken Object Level Authorization | Read window, `404`, negative tests | SEC-020 |
| API2 Broken Authentication | Argon2id, rate limits, rotating refresh tokens, TOTP for administrators | SEC-040, 041, 051 |
| API3 Broken Object Property Level Authorization | Requests are read into a DTO containing only writable fields, unknown fields are ignored (ADR-0016, api-guidelines §1); explicit response DTOs that do not return other people's fields | SEC-002, 021 |
| API4 Unrestricted Resource Consumption | Rate limits, size limits, pagination capped at 100, connection limits | SEC-002, 003 |
| API5 Broken Function Level Authorization | Admin endpoints only on the host of the administration, checking audience, `platform_role` and `amr` | SEC-060 |
| API6 Unrestricted Access to Sensitive Business Flows | Limits on conversation creation, reports, username lookup | SEC-003 |
| API7 Server Side Request Forgery | Web Push host allowlist; Phase 2 webhooks block internal IPs | TH-17 |
| API8 Security Misconfiguration | Security headers, CSP, no error disclosure, configuration as code | SEC-010, 100 |
| API9 Improper Inventory Management | `openapi.yaml` is the source of truth; diff in CI; no hidden endpoints | ADR-0016 |
| API10 Unsafe Consumption of APIs | Push/email service responses are validated; timeouts, circuit breaker | FM-06 |

## 3. NIST SSDF (SP 800-218)

| Practice group | What the project does |
|---|---|
| PO (Prepare the Organization) | This document, threat model, DoD with a security section; PR review checklist |
| PS (Protect the Software) | Branch protection; signed images (cosign); SBOM kept per release; actions pinned by SHA |
| PW (Produce Well-Secured Software) | Threat model; negative authorization tests; SAST (CodeQL); dependency scanning; DAST (ZAP) per release; code review (self-review + AI review) |
| RV (Respond to Vulnerabilities) | `SECURITY.md`; patch time limits per `NFR-025`; postmortems for security incidents |

## 4. Vulnerability patch time limits

| Level (CVSS) | Time limit | Notes |
|---|---|---|
| Critical (≥ 9.0) | 7 days | Blocks releases; the demo environment is not started until patched |
| High (7.0–8.9) | 30 days | Blocks releases if a patch exists |
| Medium | 90 days | |
| Low | As opportunity allows | |

Exceptions are recorded in `.trivyignore`/the scanner configuration with a reason and an expiry date.

## Recommendations & future extensions

- Add passkeys (WebAuthn) and MFA for all users when there are real users.
- Phase 2: separate requirements for agents (token scope, action log, tool limits).

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-011` | MFA for whom? | SEC-040 | **Closed at G1:** administrators only | EM/PO |
