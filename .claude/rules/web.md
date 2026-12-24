---
paths:
  - "web/**"
---

# Web client rules

Conventions: `docs/03-design/coding-guidelines.md` §4 and §5.2; design: ADR-0018. ESLint enforces the import direction, the pure `sync/core/`, where Dexie may be used, and no raw HTML; do not disable these rules to get past an error.

- Order messages by `seq`, never by the client clock. ACK means the server has committed.
- Ignore unknown fields, frames, blocks and enum values; show `fallback` for unknown message types (ADR-0016).
- A new message type is a new renderer; it does not change `sync/`.
- Contract-first: change `docs/03-design/contracts/` before the code, in the same PR.
- Do not log or store message content, tokens or emails outside the local store defined in ADR-0018.
- A new client event, or a change to one, needs a case in the state convergence test (`docs/07-quality/test-strategy.md` §2).
- New features are behind a feature flag. User-facing text goes through i18n (`CG-48`).
