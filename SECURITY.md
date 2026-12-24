# Security policy

## Supported versions

The project is under development (Phase 1). Only the latest version on `main` and the current demo environment receive security fixes.

## Reporting a vulnerability

**Do not** open a public issue for a security vulnerability.

Report it privately through GitHub's **Private vulnerability reporting** (the *Security* tab → *Report a vulnerability*) on this repository. If that feature is not enabled, open an issue containing only the title "Security contact request" (no details) so that the maintainer can get back to you.

Please include:
- A description of the vulnerability and its potential impact.
- Steps to reproduce (requests, WebSocket frames, test accounts).
- The version or commit, and the environment (local or demo).

## Response commitments

| Action | Deadline |
|---|---|
| Acknowledge receipt | 3 working days |
| Initial assessment and severity | 7 days |
| Fix | Critical 7 days, High 30 days, Medium 90 days from confirmation (`NFR-025`) |

Reporters are credited in the advisory if they agree.

## Scope

In scope: the source code in this repo and the official demo environment. Out of scope: denial-of-service attacks, attacks on third-party infrastructure (Cloudflare, GitHub), and social engineering. When testing on the demo environment, use only your own accounts and do not access other people's data.

## References

Threat model: [docs/05-security-privacy/threat-model.md](docs/05-security-privacy/threat-model.md). Handling procedure: [RB-12](docs/06-operations/runbooks.md#rb-12-security-incident).
