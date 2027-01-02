---
title: "ADR-0033: The administration has an address and accounts of its own"
status: approved
adr_status: accepted
related:
  - ./ADR-0013-authentication-sessions.md
  - ./ADR-0023-demo-on-demand-deployment.md
  - ../01-requirements/srs.md
  - ../03-design/message-flows.md
  - ../05-security-privacy/threat-model.md
---

# ADR-0033: The administration has an address and accounts of its own

## Purpose & audience

Decides where administrators handle reports and with which account. Supplements [ADR-0013](./ADR-0013-authentication-sessions.md) item 9; **everything else in ADR-0013 stays in force**. Audience: engineers who work on sign-in, the administration or the deployment, Security Engineer.

**Who decided what.** On 2027-01-02 the EM/PO decided that the administration gets an address and accounts of its own, and approved the sketch of it. How this is done (items 1 to 7 below) was proposed here and accepted by the EM/PO on the same day.

## Context

- `FR-093`, `FR-094`, `BR-027`. Until now an administrator was a chat account with `platform_role = admin`, and the administration a page `/admin` beside the chat.
- The chat shows what strangers write. A script that gets into the chat (`TH-05`) runs in the same origin as `/admin` and could use the session of an administrator there (`RV-019`, `TH-22`).
- ASVS 5.0 requirement 3.5.4 (level 2, the level this project aims at): separate applications are on different hostnames, to use the same-origin policy and the restrictions of cookies.
- Whether there is a domain of our own is open (`OQ-021`). A Quick Tunnel has one random hostname.

## Decision drivers

1. A flaw in the chat does not lead into the administration.
2. Little new code for passwords and sessions, because it is the code that must not be wrong.
3. Works without a domain and without cost (ADR-0023).
4. Few steps for the administrator.

## Options

**A. A role on the chat account, a page in the chat** (until now). Mastodon 5.0.4 works like this, and asks for the password again before sensitive actions.
**B. A role on the chat account, a host of its own.** The same account signs in on both hosts.
**C. Accounts only for the administration, in the table of all accounts, and a host of its own.** Ozone 0.1.111, the moderation tool of Bluesky, asks for a domain of its own and for a service account that is not the personal one.
**D. A system of its own for administrators:** own tables, own sign-in, own sessions, or an external identity provider.

## Comparison

| Criterion | A. Role, same page | B. Role, own host | C. Own accounts, own host | D. Own system |
|---|---|---|---|---|
| Operational complexity | Low | Medium: a second host | Medium: a second host, accounts made by a command | High: a second sign-in to maintain, or a service to run |
| Performance | Same | Same | Same | Same |
| Scalability | Same | Same | Same | Same |
| Cost | 0 | 0 with a domain or on the server itself | As B | As B, more with a provider |
| Risk | A script in the chat reaches the administration | The password and the email of the chat also open the administration; the same person is found and written to in the chat | Every place that looks up people has to leave these accounts out; one forgotten place shows one | Mistakes in new code for passwords and sessions |
| Lock-in | None | None | None | With a provider |
| Ecosystem maturity | High: Mastodon, Discourse, GitLab | Medium | High: recommended by the NCSC and Microsoft for privileged accounts | High |
| Hiring difficulty | Easy | Easy | Easy | Medium |

**Against C:** NIST SP 800-53 AC-6(2) accepts a change of role instead of a second account when it gives the same assurance. GitLab 15.11 called its Admin Mode on the same account the more secure solution; its current documentation names both ways without a preference. A role is enough where everybody in the system is known. Here anybody can register and write to an administrator.

## Decision

Choose **C**.

1. **Address:** `Public__AdminUrl`, a host that differs from `Public__AppUrl`, or the application does not start. Traefik sends only that host to the administration and to `/v1/admin`; on the host of the chat both are `404`. Nothing in the chat names the address. Without a domain of our own it is `http://admin.localhost:18080` and can be reached only on the server itself, which the Synapse documentation advises for its admin API anyway. Then it is not in the tunnel.
2. **Account:** a row in `identity.users` with `platform_role = admin`, which is set when the row is made and never changes. It has no username, so nobody finds it. Every place that looks up a person by ID (1-1, groups, blocking, reports, presence) treats it like an account that does not exist. Its email differs from the one of a chat account, because emails are unique.
3. **Commands on the server**, after the pattern of `replay-outbox`: `create-admin` (email, name, and the username of the same person in the chat if there is one), `reset-admin` (lost phone or password: takes away both and ends all sessions) and `remove-admin`. The first two print a link that works once and for 1 hour. There is no way to a new password by email.
4. **Setting up:** the link asks for a password, then for the first code. Only then can anybody sign in, and they are signed in at once.
5. **Sign-in and session:** endpoints of their own below `/v1/admin/auth`, which use the same code for passwords, rate limits and refresh tokens (ADR-0030). The access token has an audience of its own: `/v1/admin` accepts only that one, everything else only the one of the chat. The refresh cookie is `__Host-chatcore_admin` (ASVS 3.3.3) with `Path=/`. Requests with that cookie need the `Origin` of `Public__AdminUrl`, because the two hosts are the same *site* and `SameSite` does not separate them. A session ends 24 hours after the sign-in; after 1 hour without use it needs a code.
6. **The other direction:** signing in to the chat with an administrator account gets the same `401` as a wrong password, and the administration refuses chat accounts in the same way. The answers do not say which it was.
7. **The same person in both:** `chat_user_id` links to the chat account that `create-admin` was told. It only serves to keep reports about oneself out of sight (`FR-093`). The chat account has no rights from it, and it can be suspended like any other.

## Consequences

- Positive: a script in the chat has neither the origin nor the session of the administration. A stolen chat password opens nothing there. Administrators cannot be found or written to. MFA disappears from the API of the chat.
- Negative: a second password, and no number of waiting reports in the chat; the email about new reports is the way to learn of them. Whoever forgets the password needs the operator of the server.
- Negative: an administrator who does not name their chat account sees reports about it. This is a rule for people, and the audit log shows who opened what.
- Negative: both hosts are one site. A flaw in the chat can still send requests to the administration, so item 5 needs its `Origin` check and the separate audience, each with a test.
- Follow-up: STORY-0909 (accounts, address, sign-in), then STORY-0904 and STORY-0908. About 2 more ideal days together (`ASSUMPTION`).

## Conditions for revisiting

- More than about 5 administrators (`ASSUMPTION`), or an external identity provider: then D with OpenID Connect.
- MFA or passkeys for all users (`OQ-011`).

## References

Read on 2027-01-02; nothing was copied, and no dependency is added.

- OWASP ASVS 5.0, V3.3.3 and V3.5.4: `5.0/en/0x12-V3-Web-Frontend-Security.md` in `OWASP/ASVS`.
- Ozone v0.1.111 (MIT or Apache-2.0): `HOSTING.md`.
- Mastodon v5.0.4 (AGPL-3.0, read only): `config/routes/admin.rb`, `app/controllers/admin/reports_controller.rb`, `app/controllers/concerns/challengable_concern.rb`.
- Element Admin v0.1.22 (AGPL-3.0 or commercial, read only): `README.md`. An application of its own with a domain name of its own, for Synapse.
- Synapse, `docs/reverse_proxy.md`, "Synapse administration endpoints" (branch `develop`).
- NCSC, "Systems administration architectures"; NIST SP 800-53 Rev. 5, AC-6(2).
- GitLab, "Sign-in restrictions", current and 15.11.
- Not found: public descriptions of the internal tools of Discord or Slack.
