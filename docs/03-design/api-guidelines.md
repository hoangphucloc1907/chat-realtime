---
title: "REST API design guidelines"
status: approved
related:
  - ./contracts/openapi.yaml
  - ../04-decisions/ADR-0016-protocol-api-versioning.md
  - ../04-decisions/ADR-0008-delivery-semantics.md
---

# REST API design guidelines

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Mandatory conventions for every REST endpoint so that the API is consistent, secure and evolvable. Every endpoint in [openapi.yaml](./contracts/openapi.yaml) follows this document. |
| **Who reads it** | Engineers adding or changing endpoints; PR reviewers. |
| **When to update** | When adding a convention; changing one requires an ADR if it affects compatibility. |

## 1. Contract-first

1. Edit `openapi.yaml` (and the shared JSON Schemas) **before** writing code; the PR contains both.
2. CI checks (STORY-0006):
   - **Lint** of `openapi.yaml` and `asyncapi.yaml` with Redocly CLI ([redocly.yaml](../../redocly.yaml)).
   - **No breaking change** compared with the branch that receives the PR: [check-contract-changes.mjs](../../scripts/check-contract-changes.mjs) gives REST, the WebSocket frames, the internal streams and the domain events to oasdiff. [contract-severity.txt](../../scripts/contract-severity.txt) adapts its rules to ADR-0016: an optional field may not disappear, and a new enum value is an addition. A new major version (`/v2/…`, a new channel, `…V2`) stands beside the old one, which counts as an addition; increasing `info.version` alone does not allow a break. An old endpoint may go when it was marked `deprecated` with `x-sunset` at least 184 days ahead and that date has passed. Until the demo is public, the EM/PO can accept single changes in [accepted-breaking-changes.json](./contracts/accepted-breaking-changes.json) ([ADR-0029](../04-decisions/ADR-0029-accepted-breaking-changes.md)).
   - **Contract tests:** the integration tests compare every REST answer and every server frame they receive with the schemas ([Contract.cs](../../tests/ChatCore.IntegrationTests/Contract.cs)); an endpoint, a status or a media type that is not in the contract fails them.
   - **Client types:** `web/src/api/generated/contract.ts` must be what [generate-api-types.mjs](../../scripts/generate-api-types.mjs) writes. The functions in `web/src/api/` name the type of their body (`Schema<'MessageDraft'>`), so that TypeScript refuses misspelled fields.
3. The server validates requests against the schema at the boundary; a declared field with the wrong type or value, or a missing required field: `400`. **Unknown fields: both server and client MUST ignore them** (ADR-0016), so that a new client can still send messages while the server is rolling back or partway through a deploy. The server neither stores nor forwards unknown fields (explicit DTOs) and counts them with `chat_api_unknown_fields_total`. Misspelled field names are caught in CI: contract tests check client requests in strict mode (treating every object as closed). Request schemas therefore do not declare `additionalProperties: false`.

## 2. URLs and resources

| Rule | Example |
|---|---|
| Major version prefix | `/v1/...` |
| Plural nouns, `kebab-case` for multi-word segments | `/v1/conversations/{conversation_id}/messages`, `/v1/me/data-exports` |
| Path parameters in `snake_case` | `{conversation_id}` |
| The caller's own resources under `/v1/me` | `/v1/me/sessions` |
| Actions that do not map to CRUD: a verb below the resource, `POST` | `/messages/{id}/recall`, `/attachments/{id}/complete` |
| Sub-resources only when the lifecycle depends on the parent | Messages sit under conversations; attachments are a root resource because they exist before the message |

## 3. Methods and status codes

| Operation | Method | Success |
|---|---|---|
| Read | `GET` | `200` |
| Create | `POST` | `201` (with the resource); `202` if processed asynchronously |
| Create or return the existing one (naturally idempotent) | `POST` | `201` newly created, `200` already exists (e.g. `/conversations/direct`, sending with a duplicate `client_msg_id`) |
| Partial update | `PATCH` with `application/merge-patch+json` (RFC 7396) | `200` with the resource |
| Set a state idempotently | `PUT` | `204` (e.g. block, reaction) |
| Delete | `DELETE` | `204`; deleting something that no longer exists → still `204` |

| Error | When |
|---|---|
| `400` | Does not match the schema |
| `401` | Missing or invalid token; session revoked |
| `403` | **Is a member** but lacks the role (e.g. a member removing an admin). Not used when the caller has no right to see the resource |
| `404` | Does not exist **or** no right to see it (prevents IDOR existence probing, NFR-021) |
| `409` | State conflict (username taken, a data export request already running) |
| `410` | Verification token expired; API version no longer supported |
| `413` | Size limit exceeded |
| `415` | Content/file type not allowed |
| `422` | Business rule violation (`code` identifies the BR); `Idempotency-Key` reused with a different body |
| `429` | Rate limit; with `Retry-After` |
| `503` | Dependency temporarily failing; may be retried; with `Retry-After` |

## 4. Errors per RFC 9457

```json
{
  "type": "/problems/business-rule",
  "title": "The message cannot be edited",
  "status": 422,
  "code": "message.edit_window_expired",
  "detail": "Messages can only be edited within 15 minutes of being sent.",
  "instance": "/v1/conversations/0193.../messages/0193...",
  "trace_id": "4bf92f3577b34da6a3ce929d0e0e4736"
}
```

- `type`: a stable relative URI per group (`/problems/validation-error`, `/problems/not-found`, `/problems/business-rule`, `/problems/rate-limited`...).
- `code`: a stable, detailed code for the client to translate (`FR-110`); the code catalogue lives in the source (enum) and documentation is generated from it.
- `errors[]` for per-field errors: `{pointer: "/content/0/text", code: "too_long"}` (JSON Pointer).
- Never include stack traces, SQL statements, table names or internal information.
- `title` and `detail` follow the caller's `Accept-Language` (vi/en).

## 5. Pagination

- **Cursor-based**, no `OFFSET` (prompt §7.9).
- General lists: `?cursor=&limit=` (default 50, maximum 100) → `{items, next_cursor}`; `next_cursor = null` means the end.
- The cursor is an opaque string (base64url of the sort key, e.g. `(last_activity_at, id)`), HMAC-signed so that clients cannot forge it.
- Messages use `seq` directly (`after_seq`, `before_seq`, `around_seq`) because `seq` is a public concept of the protocol (ADR-0007).
- Totals (`total`) are not returned for large lists.

## 6. Idempotency

| Case | Mechanism |
|---|---|
| Sending a message | `client_msg_id` in the body (ADR-0008); duplicate → `200` with the existing message |
| `PUT`, `DELETE` | Naturally idempotent |
| Other `POST` requests with side effects | `Idempotency-Key` header (8–128 characters). The server stores `(user_id, key)` → status code + response body for 24 hours (`platform.idempotency_keys`). Same key + same body hash → returns the earlier response. Same key + different body → `422` `idempotency_key_reused`. Previous request still being processed → `409` `request_in_progress` |

The web client sends an `Idempotency-Key` for every `POST` with side effects and keeps the same key when retrying.

## 7. Authentication and authorization

- `Authorization: Bearer <access token>` for every endpoint except register, sign in, verify, forgot/reset password and refresh.
- Every request: verify the JWT (`ES256` only, `kid`, `typ` `at+jwt`, issuer, audience, expiry with 30 s of tolerance, `SEC-070`); check that `sid` is not in the revocation set (ADR-0013).
- `POST /v1/auth/refresh` and `/v1/auth/logout` also need the `Origin` of the web client (`Public__AppUrl`); otherwise `403` with the code `origin_not_allowed`. Those below `/v1/admin/auth` need the one of the administration (`Public__AdminUrl`).
- **Authorization in the handler, not only at the route:** all access to conversation data goes through `IMembershipQuery` with the read window. Every endpoint has negative authorization tests (outsider, former member, person in a different window) (`NFR-021`).
- `/v1/admin/*` endpoints exist only on the host of the administration and accept only access tokens with its audience, which are accepted nowhere else (ADR-0033). They require `platform_role = admin` and an `amr` claim containing `otp`; write operations also a code entered within the last 10 minutes (`POST /v1/admin/auth/verify`; `403` with `admin.code_required` otherwise), and all of them no pause longer than 1 hour (`admin.locked`; `BR-027`, `RV-019`, F19).
- Administrator accounts do not exist for the chat: wherever a request names a person, the answer for one is that for an unknown ID.
- No bulk operations on other people's resources through client-supplied IDs without checking each ID.

## 8. Data representation

| Rule | Details |
|---|---|
| Field names | `snake_case` |
| IDs | UUID as a string |
| Time | RFC 3339 UTC with `Z` |
| `seq` | JSON integer (≤ 2^53 − 1) |
| Empty values | Nullable fields return an explicit `null`; the field is not omitted |
| Enums | Lowercase strings; clients MUST tolerate unknown values (ADR-0016) |
| Currency, large numbers | None in Phase 1 |
| Language | `Accept-Language` for error messages and emails |

## 9. Rate limits

- IP layer (register, sign in, forgot password) and user/conversation layer (`BR-025`).
- `429` responses include `Retry-After` (seconds) and a Problem `code` identifying the limit type.
- The informational headers `RateLimit` / `RateLimit-Policy` (per the IETF draft) are optional and not part of the contract.

## 10. Security headers and CORS

- `Strict-Transport-Security`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `Cache-Control: no-store` for every response containing user data.
- The demo profile uses the same origin for the SPA and the API, so CORS is not needed. Reference topology (API on its own subdomain): CORS allows only the SPA's origin, with `credentials` for `/v1/auth/refresh`.
- The SPA's Content Security Policy is in `security-requirements.md`.

## 11. Compatibility and deprecation

Per ADR-0016: only additive changes within `/v1`; deprecation is announced with the `Deprecation` (RFC 9745) and `Sunset` (RFC 8594) headers; old versions are supported for ≥ 6 months.

## 12. Endpoint review checklist

- [ ] Present in `openapi.yaml` with examples and every possible error code.
- [ ] Authorization in the handler + negative authorization tests.
- [ ] Appropriate rate limit.
- [ ] `Idempotency-Key` if it is a `POST` with side effects.
- [ ] Cursor-based pagination if it returns a list.
- [ ] No data exposed outside the read window; other people's `client_msg_id` is not returned.
- [ ] Audit log if it is a sensitive action (`FR-095`).
- [ ] Logs contain no message content or tokens (`NFR-030`).

## Recommendations & future extensions

- Generate a TypeScript SDK from OpenAPI as an internal package for the web; later use it for mobile (React Native) or generate Swift/Kotlin SDKs.
- Phase 2: the bot/agent API uses the same conventions, with tokens scoped per conversation.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-022` | Source code licence of the repo (MIT, Apache-2.0, AGPL, or not public)? | `openapi.yaml`, README, dependencies with copyleft licences | **Closed at G2:** MIT ([LICENSE](../../LICENSE)) | EM/PO |
