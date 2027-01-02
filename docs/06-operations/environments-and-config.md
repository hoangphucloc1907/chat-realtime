---
title: "Environments and configuration"
status: approved
related:
  - ../04-decisions/ADR-0023-demo-on-demand-deployment.md
  - ../04-decisions/ADR-0019-hosting-platform.md
  - ../04-decisions/ADR-0021-secrets-management.md
  - ./ci-cd-and-release.md
---

# Environments and configuration

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Defines the environments, the degree of parity between them, the configuration variable catalogue (12-Factor), secrets and feature flags. |
| **Who reads it** | Engineers; demo operators. |
| **When to update** | When adding a configuration variable, secret or flag, or changing an environment. Every new variable must have a row in section 3 in the same PR. |

## 1. Environments

Per the G1 decision (ADR-0023), there is no production running 24/7. "Demo" is both staging and the showcase; the reference topology (ADR-0019) is a design only.

| Environment | Purpose | Runs where | Data | Images | On when |
|---|---|---|---|---|---|
| `local` | Development | The engineer's machine, Docker Compose profile `local`; the .NET application can run outside the container for debugging | Fake seed | Built locally | While coding |
| `ci` | Automated tests | GitHub Actions; Testcontainers | Generated in tests | Built in the job | Every PR, every merge |
| `demo` | Staging + showcase + load/chaos tests | One host (personal computer or free VM), Compose profile `demo` | Invited testers; generated data for load tests | Signed images from GHCR, by digest | During demos and tests |
| `reference-production` | Reference design | Not run in Phase 1 | — | Same images | When there are real users (ADR-0023) |

**Parity:** `demo` uses the **same images** (digest) as the build that passed CI, the same Compose file as `local` (different profile), and the same PostgreSQL 18, Valkey 9.1 and Traefik; the only differences are environment variables and secrets. This is how 12-Factor "dev/prod parity" is applied within the budget.

## 2. Compose topology

| Service | `local` | `demo` | Notes |
|---|---|---|---|
| `traefik` | 1 | 1 | Port 18080 on the host (local), 443 through the Tunnel (demo) |
| `api` | 1 | 2 (`api`, `api-2`; the two colours during a deploy) | |
| `gateway` | 2 | 2 | `gateway-1`, `gateway-2`; always ≥ 2 |
| `worker` | 1 | 1 (2 when testing the standby relay) | |
| `postgres` | 1 | 1 + WAL-G | Durable volume |
| `postgres-init`, `migrate` | run once | run once | At every start: create the database roles, then apply pending migrations; `api` and `worker` wait for them |
| `valkey` | 1 | 1, AOF | Durable volume |
| `objectstore` | 1 | 1 | Garage ([ADR-0024](../04-decisions/ADR-0024-self-hosted-data-services.md)) |
| `objectstore-init` | runs once | runs once | Creates the application key, the buckets `uploads` and `media`, and their CORS rules at every start |
| `mailpit` | 1 | 1 | UI on `localhost` only |
| `lgtm` | 1 | 1 | Grafana on `localhost` only |
| `toxiproxy` | optional | optional (chaos tests) | |
| `cloudflared` | — | during a public demo | |
| `k6` | started by `scripts/reconcile.mjs` in its own container (AGPL-3.0, a separate program, not modified) | runs outside Compose, same local network | Not through the Tunnel |

The file is [compose.yaml](../../compose.yaml); `deploy/` holds the configuration of the services and [demo.env](../../deploy/demo.env) the values of the `demo` profile. The profile exists only when that file is loaded (`--env-file deploy/demo.env`, or `COMPOSE_ENV_FILES`): without it, `docker compose --profile demo up` starts nothing instead of starting with development values. This does not protect commands that name a service (`run worker`, `up api`): Compose then ignores the profile, and without the file they act on `local`. Both profiles can exist side by side: they use different project names, and therefore different volumes.

**Ports on the host** listen on `127.0.0.1` only. The defaults avoid the standard ports, which are often taken on a development machine; each can be moved with a variable.

| Service | Default port | Variable |
|---|---|---|
| Traefik (application) | 18080 | `CHATCORE_HTTP_PORT` |
| Object storage (S3 API) | 9000 | `CHATCORE_FILES_PORT` |
| PostgreSQL | 15432 | `CHATCORE_POSTGRES_PORT` |
| Valkey | 16379 | `CHATCORE_VALKEY_PORT` |
| Mailpit UI | 8025 | `CHATCORE_MAILPIT_PORT` |
| Grafana | 3000 | `CHATCORE_GRAFANA_PORT` |
| OTLP (gRPC), for an application outside the containers | 14317 | `CHATCORE_OTLP_PORT` |

**The web client is not in Compose yet** (STORY-0010). `npm --prefix web run dev` (port 5173) and `npm --prefix web run preview` (port 4173, the production build with the CSP of TH-05) forward `/v1` to `CHATCORE_API_URL`, by default `http://localhost:18080`. The WebSocket does not go through them: the browser opens the address in the ticket (`Public__RealtimeUrl`), which is another origin, so the CSP of `preview` allows the same host and port with `ws`. Files go to and come from the object storage, a third origin: `CHATCORE_FILES_URL`, or `http://localhost` with `CHATCORE_FILES_PORT`. The CSP allows nothing else. Its CORS rule allows uploads only from `CHATCORE_APP_URL`. If the address of the api and of the gateway differ, the client works without a WebSocket and asks every 15 s. For links in emails that open it, start Compose with `CHATCORE_APP_URL=http://localhost:5173`.

**How the web client has to be served** (for STORY-0010; `preview` does it already). `index.html`, `service-worker.js`, `manifest.webmanifest`, `theme.js` and `icons/` keep their addresses in every version, so they need `Cache-Control: no-cache`; only files in `assets/` have a hash in their name and may be kept for ever. The Service Worker has no `fetch` handler and keeps nothing (STORY-0603), so a new version is there with the next load, and nobody has to clear anything. Whoever adds a cache to it takes that away and needs a new decision. The CSP of TH-05 allows worker and manifest through `default-src 'self'` and `script-src 'self'`; neither needs a directive of its own.

**Several checkouts or worktrees** on one machine share the project name `chat-core`, and therefore the containers and volumes, while each has its own `.secrets/`. PostgreSQL keeps the password of the first start. Either point them to the same secrets with `CHATCORE_SECRETS_DIR` (absolute path), or give each its own `COMPOSE_PROJECT_NAME` and ports.

## 3. Configuration variables

Names follow the .NET convention (`Section__Key`). Secrets have no default values.

| Variable | Role | `local` example | `demo` example | Notes |
|---|---|---|---|---|
| `APP_ROLE` | all | `api` / `gateway` / `worker` | same as left | ADR-0002; mandatory |
| `ASPNETCORE_ENVIRONMENT` | all | `Development` | `Demo` | Detailed error pages only in `Development` |
| `Public__AppUrl` | api, worker | `http://localhost:18080` | `https://{demo-host}` | Mandatory. Links in emails (worker); the only `Origin` that may refresh a session or sign out (api), so a web client on another port, such as the one of `npm run dev`, needs it to be set to its own address |
| `Public__AdminUrl` | api, worker | `http://admin.localhost:18080` | `https://{admin-host}` with a domain of our own, otherwise as in `local` | From STORY-0909. Mandatory; another host than `Public__AppUrl`, or the application does not start. The address of the administration (ADR-0033): links in emails to administrators, and the only `Origin` for `/v1/admin/auth`. Without a domain of our own it is reached only on the server and is not in the tunnel |
| `Public__RealtimeUrl` | api | `ws://localhost:18080/rt/v1` | `wss://{demo-host}/rt/v1` | Mandatory; `ws` or `wss`, without a query. Returned with the ticket. In Compose: `CHATCORE_REALTIME_URL` |
| `Public__FilesUrl` | api | `http://localhost:9000` | `https://{files-host}` | Mandatory. Where browsers send and get files (ADR-0012): another origin than `Public__AppUrl`, or the application does not start; outside `local` another host as well. In Compose: `CHATCORE_FILES_URL` |
| `Secrets__Path` | all | `/run/secrets` (default) | same as left | Folder with one file per secret |
| `Proxy__TrustedNetworks` | all | private address ranges | same as left | CIDR ranges from which the reverse proxy connects. Only from there `X-Forwarded-For` names the client, for the audit log and IP rate limits; empty: the address of the connection counts. With Cloudflare Tunnel in front (STORY-0010), Traefik MUST also trust the address of `cloudflared` (`entryPoints.web.forwardedHeaders.trustedIPs`), or every client has the address of the tunnel |
| `Database__ConnectionString` | api, worker | `Host=postgres;Database=chatcore;Username=app_rw;Maximum Pool Size=25` | same as left | Mandatory, without the password (secret `db_app_password`); the gateway does not have it. `Maximum Pool Size` × number of `api` and `worker` processes MUST stay below `max_connections` of PostgreSQL (100) |
| `Redis__Configuration` | all | `valkey:6379` | same as left | Mandatory, without the password (secret `redis_password`) |
| `ObjectStorage__Endpoint`, `__Region`, `__Buckets__Uploads`, `__Buckets__Media` | api, worker | `http://objectstore:9000`, `garage`; the buckets are `uploads` and `media` (defaults) | same as left | Endpoint and region are mandatory |
| `Auth__Issuer`, `Auth__Audience` | api | `chat-core-local` | `chat-core-demo` | Mandatory; `iss` and `aud` of the access tokens. Different per environment, so a token of one is worth nothing in another |
| `Auth__DevTokens` | api, gateway | `true` | `false` | For tests and development, next to the real sign-in: the token `dev.{user_id}.{device_id}` is accepted without proof. It also opens a WebSocket in place of a ticket. The process refuses to start with it outside `Development` |
| `Auth__AccessTokenMinutes` | api | `5` (default) | `5` | ADR-0013 |
| `Auth__MaxConcurrentPasswordHashes` | api | `0` (default) | same as left | Argon2id computations at the same time per process, 19 MiB each; `0`: the number of processors |
| `Gateway__Id` | gateway | generated at startup | same as left | ADR-0005 §8 |
| `Gateway__MaxConnections` | gateway | `20000` (default) | same as left | Above 90% the gateway is not ready |
| `Gateway__MinClientVersion` | gateway | empty (default) | same as left | Such as `1.4.0`: older clients are closed with `4009` and have to reload (ADR-0016). Set it only after the web client of that version is served |
| `Gateway__HelloTimeoutSeconds`, `__IdleTimeoutSeconds`, `__HeartbeatSeconds` | gateway | `10`, `60`, `25` (defaults) | same as left | realtime-protocol §8, §12. The heartbeat is at most 25 s, or somebody who only reads would count as away between two pings (`BR-020`) |
| `Gateway__SendQueueFrames`, `__SendQueueBytes` | gateway | `1000`, `1048576` (defaults) | same as left | realtime-protocol §11: what may wait for one client before it is closed. At least 65536 bytes, the largest frame |
| `Gateway__DrainSeconds` | gateway | `10` | `60` | ADR-0020 |
| `Gateway__AllowedOrigins` | gateway | `http://localhost:18080` | `https://{demo-host}` | Mandatory. Origins separated by commas, without a path; no wildcard. A WebSocket from any other page, or without `Origin`, gets `403` (TH-13). In Compose: `CHATCORE_APP_URL` |
| `Push__AllowedHosts` | api, worker | `fcm.googleapis.com, updates.push.services.mozilla.com, *.push.apple.com, *.notify.windows.com` (default) | same as left | INV-40. Names separated by commas, each at least two parts long; `*.` stands for every name below. The process does not start with anything else. In Compose: `CHATCORE_PUSH_HOSTS`; the browser tests need `push.invalid`, so that nothing is sent |
| `Push__VapidSubject` | worker | `mailto:admin@example.com` | a contact address of the operator | Mandatory: `mailto:` or an https URL. Every push service sees it (RFC 8292). In Compose: `CHATCORE_PUSH_CONTACT` |
| `Push__CoalesceSeconds` | worker | `10` (default) | `10` | `INV-41`, 1 to 300. Longer in a storm ([RB-09](./runbooks.md#rb-09-web-push-failures-or-notification-storms)) |
| `Email__Provider` | worker | `smtp` (default) | same as left | Selects the adapter of the port `EmailSender`; only `smtp` exists |
| `Email__SmtpHost`, `__SmtpPort`, `__From` | worker | `mailpit`, `1025`, `chat-core <no-reply@chat-core.local>` | same as left | Host and sender are mandatory; the default port is 587. The api sends no email |
| `Email__SmtpSecurity` | worker | `None` | `None` | `StartTls` (default), `Tls` or `None`. `None` only for a server inside the Compose network: the emails contain links with tokens |
| `BreachedPasswords__BaseUrl`, `__TimeoutMilliseconds` | api | `https://api.pwnedpasswords.com`, `3000` (defaults) | same as left | Range API of Pwned Passwords, without a key; receives five characters of the SHA-1 hash. Without an answer nobody can complete a registration or set a new password (`503`), so the host needs internet access. The timeout is an `ASSUMPTION`, to be checked with the duration of the span `check breached password`. The browser tests set `CHATCORE_BREACHED_PASSWORDS_URL` to the Compose service `breached-passwords`, which knows no password and shares the network of the `api`, because `http` is accepted only for the own machine |
| `RateLimits__{limit}__Permits`, `__Seconds` | api, worker | sending: 10000 per 10 s | per `BR-025` (defaults) | Limits: `SendPerUser`, `SendPerConversation`, `CreateGroupPerUser` (10 per hour), `PushSubscriptionPerUser` (120 per 10 minutes, `ASSUMPTION`), `ConversationSettingsPerUser` (60 per minute, `ASSUMPTION`: far more than anybody mutes by hand), `UploadPerUser` (60 per hour), `FileLinksPerUser` (300 requests per minute, `ASSUMPTION`), `CreateDirectPerUser` (30 per hour, only new conversations), `LookupUserPerUser` (30 per minute), `CheckPeoplePerUser` (60 per minute, `ASSUMPTION`: requests for a new 1-1 or group, also refused ones, because the answer tells whether an account is active), `SyncPerUser` (ADR-0009 §7; 60 per 10 s is an `ASSUMPTION`, to be checked with `chat_ratelimit_rejected_total` in the load test of STORY-1202), `SignInPerAccount` (10 per 15 minutes) and `SignInPerAccountDaily` (30 per day, `ASSUMPTION`), both per account and known device or address, `SignInPerAccountFromAnywhere` (100 per 15 minutes, `ASSUMPTION`: all unknown devices together), `SignInPerAddress` (50 per 15 minutes; for these four only failures count, F01), `VerificationEmailPerUser` (`FR-002`: 5 per hour, in the worker; beyond the limit nothing is sent), `CompleteRegistrationPerUser` (30 per hour, `ASSUMPTION`: attempts with the link of one account), `ChangeUsernamePerUser` (30 per hour, `ASSUMPTION`: attempts, because the answer tells whether a username is taken), `UpdateProfilePerUser` (60 per hour, `ASSUMPTION`: every change writes an event into the outbox that messages also use), `ForgotPasswordPerAddress` (20 per hour, `ASSUMPTION`; 10000 in `local`), `PasswordResetEmailPerUser` (5 per hour, `ASSUMPTION`, in the worker; beyond the limit nothing is sent), `ResetPasswordPerUser` (30 per hour, `ASSUMPTION`: attempts with a valid link), `ChangePasswordPerUser` (30 per hour, `ASSUMPTION`: all attempts, because each costs password hashes, and a change an event and an email), `WrongPasswordPerUser` (10 per hour, `ASSUMPTION`: those with a wrong current password), `RegisterPerAddress` (20 per hour, `ASSUMPTION`; 10000 in `local`), `CheckVerificationLinkPerAddress` (60 per hour, `ASSUMPTION`; beyond it the web client shows the form without the check), `CheckPasswordResetLinkPerAddress` (the same for the link to a new password, 60 per hour, `ASSUMPTION`), `RealtimeTicketPerSession` (20 per minute, `ASSUMPTION`: a client that reconnects with backoff needs about 8 in the first minute), `ManageSessionsPerSession` (60 per minute, `ASSUMPTION`: enough to end 20 sessions one by one) and `RegistrationNoticePerUser` (3 per hour, `ASSUMPTION`, in the worker: emails "someone tried to register", which anybody can cause; beyond the limit they are left out). The assumptions are to be checked with `chat_ratelimit_rejected_total` during the first demo with testers. Token buckets: after a pause a client may send the whole limit at once, and then as fast as the bucket refills |
| `Otel__Endpoint` | all | `http://lgtm:4317` | same as left | ADR-0017; empty: nothing is exported |
| `Otel__TraceSampleRatio` | all | `1.0` (default) | `1.0` | Decided when a request starts, so a lower value also drops traces of errors. ADR-0017 samples in the Collector instead (10%, errors and slow traces always kept); `otel-lgtm` keeps everything (100%) until STORY-1201 configures that |
| `Messaging__HookTimeoutMilliseconds` | api | `1000` (default) | same as left | Limit for each `before_persist` hook; after it the send fails with a retryable `503` |
| `Receipts__BatchSize`, `__BatchWindowMs` | worker | `500`, `200` (defaults) | same as left | Reports about delivered and read messages per write, and the time in which they are collected (ADR-0010, `ASSUMPTION`; RB-08) |
| `Outbox__Replicas` | worker | `0` (default) | same as left | Replicas that must confirm events with `WAIT`; `0`: local fsync with `WAITAOF` |
| `Outbox__ConfirmTimeoutMilliseconds` | worker | `5000` (default) | same as left | Not confirmed in time → the batch is published again |
| `Events__RetryBaseMilliseconds`, `__HandlerTimeoutSeconds` | worker | `1000`, `30` (defaults) | same as left | Retries of event consumers: the pause doubles up to 5 minutes; 10 attempts |
| `Features__*` | all | see section 5 | see section 5 | |

**Startup check:** a missing or invalid mandatory setting or secret stops the process with exit code 1 and a message that names every one of them.

**Public keys** (not published by Traefik): `GET /.well-known/jwks.json` of the api returns the public part of `jwt_signing_keys` for other servers of the internal network (ADR-0013 §8). Nothing reads it yet.

**Health endpoints** (not published by Traefik): `/health/live` answers while the process runs. `/health/ready` returns `503` when the role cannot work: PostgreSQL for `api` and `worker`, Valkey for `gateway`. Losing Valkey is only `Degraded` for `api` and `worker`, because REST keeps working (`FM-13`).

## 4. Secrets

Per ADR-0021: GitHub Environment `demo` → files in `/etc/chat-core/secrets/` (mode `0400`) → readable by the user of the application image (UID 1654) → mounted read-only into the containers (key-per-file); `CHATCORE_SECRETS_DIR` tells Compose where they are. In `local`, fake secrets live in `.secrets/` (in `.gitignore`), generated by [scripts/dev-secrets.mjs](../../scripts/dev-secrets.mjs).

| Secret | Receiving role | Rotation |
|---|---|---|
| `db_app_password`, `db_migrator_password` | api, worker / migration pipeline | 180 days |
| `redis_password` | all roles | 180 days |
| `objectstore_api_access_key`, `objectstore_api_secret_key` | api: reads and writes `uploads` | 180 days |
| `objectstore_worker_access_key`, `objectstore_worker_secret_key` | worker: reads `uploads`, writes `media`. `objectstore-init` gives each key exactly these permissions and deletes the key that both shared before STORY-0701 | 180 days |
| `postgres_password` (superuser), `objectstore_rpc_secret`, `objectstore_admin_token` | postgres / objectstore only, never the application | 180 days |
| `jwt_signing_keys` (private JWK Set, EC P-256; the one key with `sign` in `key_ops` signs, all verify) | api only: the gateway checks tickets, not access tokens (ADR-0013 §7). Made and changed with [scripts/jwt-keys.mjs](../../scripts/jwt-keys.mjs) | 90 days (RB-11) |
| `vapid_private_key`, `vapid_public_key` (P-256, base64url, 32 and 65 bytes; a pair) | worker: both, and it does not start when they are no pair; api: only the public one, which browsers get | When leaked (RB-11) |
| `totp_encryption_key`, `cursor_hmac_key` | api | 180 days (the old `totp_encryption_key` is kept for decryption; after a change of `cursor_hmac_key`, clients get `400` for old cursors and start again at the first page) |
| `walg_libsodium_key`, `backup_bucket_credentials` | postgres (WAL-G) | 180 days |
| `cloudflared_token` | cloudflared | When leaked |

## 5. Feature flags

Port `FeatureFlags`, internal configuration adapter (Microsoft.FeatureManagement). Every new feature has a flag (prompt §8.7); flags are removed from the code after being stably enabled for 2 releases.

| Flag | `demo` default | Effect |
|---|---|---|
| `accounts.sessions` | on (`appsettings.json`) | FR-007, FR-008; off: `GET /v1/me/sessions`, `DELETE /v1/me/sessions/{id}` and `POST /v1/me/sessions/revoke-others` answer `404` |
| `accounts.password_change` | on (`appsettings.json`) | FR-009; off: `POST /v1/auth/password/change` answers `404` |
| `accounts.password_reset` | on (`appsettings.json`) | FR-005; off: `POST /v1/auth/password/forgot` answers `404`; links already sent keep working |
| `accounts.profile` | on (`appsettings.json`) | FR-006; off: `PATCH /v1/me` and `PUT /v1/me/username` answer `404`; the profile can still be read |
| `accounts.registration` | on (`appsettings.json`) | FR-001; off: `POST /v1/auth/register` answers `404`, so nobody can ask for another verification link either; links already sent keep working. Switch off when junk accounts appear (TH-07) |
| `accounts.sign_in` | on (`appsettings.json`) | FR-003; off: `POST /v1/auth/login` answers `404`; sessions that exist go on, and refresh and sign-out keep working |
| `analytics.consumer` | on (`appsettings.json`) | `KPI-01`; read at startup of the worker. Off: events wait on the stream for 7 days if the consumer has run before, otherwise for 24 hours (ADR-0032), and take memory in Valkey; older ones are missing in the metric when it is switched on again |
| `conversations.add_members` | on (`appsettings.json`) | FR-023; off: `POST …/members` answers `404`. Removing and leaving have no flag: people must always be able to get out. Switch off when groups are used for unwanted invitations (until blocking, STORY-0901) |
| `conversations.change_roles` | on (`appsettings.json`) | FR-025; off: `PATCH …/members/{user_id}` answers `404` for `admin` and `member`. The ownership can still be transferred, because an owner with other members cannot leave without it (`BR-007`) |
| `conversations.create_direct` | on (`appsettings.json`) | FR-021; off: `POST /v1/conversations/direct` answers `404` for a new conversation and still opens those that exist. Switch off when strangers are bothered (until blocking, STORY-0901) |
| `conversations.mute` | on (`appsettings.json`) | FR-028; off: `PATCH …/conversations/{id}/me` answers `404`. Who has muted a conversation keeps it until the time is over; the web client still offers it and says that it did not work |
| `messaging.attachments` | on (`appsettings.json`) | FR-043, FR-044; off: messages of the types `media` and `file` are refused like an unknown type. Those already sent stay |
| `messaging.fanout_repair` | on (`appsettings.json`) | FM-04; read at startup of the worker. Off: a message that the api could not hand to the gateways is seen only with the next one or the next sync; its event waits on the stream, for 7 days at most |
| `messaging.receipts` | on (`appsettings.json`) | FR-060, FR-071; read at startup, so all roles have to restart. Off: `POST …/read`, `GET …/receipts` and `GET …/messages/{id}/receipts` answer `404`, the gateway ignores `ack_delivered` and `mark_read` and does not offer `receipts.v1`, and the worker leaves the reports on the stream. Pointers then move only by sending, so unread counts grow |
| `notifications.push` | on | FR-080, FR-081; api and worker, read at startup by the worker. Off: nothing is sent, and events are confirmed all the same; `GET /v1/push/vapid-public-key` and `POST /v1/push/subscriptions` answer `404`, and the web client offers no notifications: no question, no entry in the settings menu. Deleting works all the same. In Compose: `CHATCORE_PUSH=false` |
| `users.lookup` | on (`appsettings.json`) | FR-020; off: `GET /v1/users/lookup` answers `404` for everybody. Switch off when usernames are being tried out (TH-11) |
| `messages.edit`, `messages.recall`, `messages.reactions`, `messages.reply` | on when done | FR-045–048, FR-065 (with `messages.reactions`) |
| `conversations.message_requests` | off until STORY-0208 and STORY-0213 are both done | FR-031. Off: no new requests; those that exist stay until they are answered |
| `presence.status` | on (`appsettings.json`) | FR-062, FR-063; read at startup, so gateways and workers have to restart. A connection ends for others 60 s after its last frame, so `Gateway__HeartbeatSeconds` must stay well below that. Off: nothing is noted about who is online or was last seen, the gateway does not offer `presence.v1`, and clients show no status. Events about rights wait on the stream |
| `presence.typing` | on | FR-064 |
| `realtime.tickets` | on (`appsettings.json`) | FR-070; off: `POST /v1/realtime/tickets` answers `404`, so no new WebSocket is opened and clients go on over REST; open connections stay. Closing the connections of ended sessions has no flag |
| `search.messages` | off until STORY-1101 and STORY-1102 are both done | FR-100. FR-101 (names) does not need it |
| `members.non_user` | **off** (on in tests only) | Bots/agents (extensibility §2.5) |
| `media.downloads` | on (`appsettings.json`) | FR-044; off: `POST /v1/attachments/links` and `GET /v1/attachments/{id}/download` answer `404`, so nobody can open a file; links already given out work until they expire. Switch off when malicious files are being spread (TH-06) |
| `media.malware_scan` | off | `OQ-015` |
| `media.processing` | on (`appsettings.json`) | FR-043; read at startup of the worker. Off: uploaded files stay `uploaded` and wait on the stream for 7 days if the consumer has run before, otherwise for 24 hours (ADR-0032); older ones are not processed any more when it is switched on again |
| `media.uploads` | on (`appsettings.json`) | FR-043, FR-044; off: `POST /v1/attachments` and `…/complete` answer `404` |
| `push.preview_default` | on | BR-020 |

## Recommendations & future extensions

- Generate the section 3 table automatically from `Options` classes with description attributes, to avoid documentation drift.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-021` | Own domain or Quick Tunnel (defined in ADR-0023) | `Public__*Url`; with a Quick Tunnel the administration can be used only on the server (ADR-0033) | Own domain if a stable link is wanted | EM/PO, before M3 |
| `OQ-027` | `appendfsync everysec` (ADR-0023) or `always` for Valkey? With `everysec`, Valkey 9.1.5 answers `WAITAOF` before the data is on disk: 20 of 20 confirmations came after a single `fdatasync`, and a second one a second later covered the rest (measured with `strace`, STORY-0302; cause: `flushAppendOnlyFile` in [aof.c](https://github.com/valkey-io/valkey/blob/9.1.5/src/aof.c)). With `always`, all 20 had their own `fdatasync` | If the **host** crashes, events of about the last second can be marked as published and be lost. Killing only Valkey loses nothing (`CE-06`). `always` costs about 1.8 ms per write round trip on the development machine | **Closed on 2026-12-25** by [ADR-0027](../04-decisions/ADR-0027-automatic-outbox-replay.md): keep `everysec`, and the relay replays the last 10 s when it takes over. Built in STORY-0314; a lost volume still needs the replay by hand (RB-06) | EM/PO |
