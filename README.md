# chat-core

A realtime messaging platform (1-1 and group) that runs across multiple servers and is built to production standards. It is a **learning/portfolio project** that simulates the full process of a product company: PRD → design → design review → approval gates → implementation → operations.

> **Status:** passed gate **G2 (Implementation Ready)** on 2026-11-22; currently in milestone **M0 Foundation**, with the solution skeleton and web client in place (STORY-0001). See [docs/README.md](docs/README.md).

## Design highlights

- **No loss, no duplicates, correct order:** every message has a contiguous per-conversation `seq`, allocated in the same transaction that stores the message; at-least-once + `client_msg_id`; ACK only after commit ([ADR-0007](docs/04-decisions/ADR-0007-ids-and-ordering.md), [ADR-0008](docs/04-decisions/ADR-0008-delivery-semantics.md)).
- **Realtime across multiple gateways:** send over REST, receive over WebSocket; fan-out through per-gateway Redis Streams; draining with jitter during deploys ([ADR-0004](docs/04-decisions/ADR-0004-realtime-protocol.md), [ADR-0005](docs/04-decisions/ADR-0005-gateway-pubsub.md)).
- **Open architecture for AI agents (Phase 2):** modular monolith with ports & adapters, transactional outbox + CloudEvents, type registry, hook pipeline ([extensibility.md](docs/02-architecture/extensibility.md)).
- **Near-zero infrastructure cost:** a single Docker Compose host started on demand, using the same image as the reference production topology ([ADR-0023](docs/04-decisions/ADR-0023-demo-on-demand-deployment.md)).

## Stack

.NET 10 (ASP.NET Core) · React + TypeScript + Vite · PostgreSQL 18 · Valkey 9.1 · S3-compatible storage (Garage) · Traefik · Docker Compose · GitHub Actions · OpenTelemetry + Grafana LGTM · k6 · Playwright

## Documentation

| Start here | |
|---|---|
| [PRD](docs/00-product/prd.md) | What, for whom, and why |
| [Architecture (arc42 + C4)](docs/02-architecture/architecture.md) | Architecture details |
| [ADRs](docs/04-decisions/) | Architecture decisions and their rationale |
| [Backlog](docs/08-delivery/backlog.md) · [Roadmap](docs/08-delivery/roadmap-and-milestones.md) | Implementation plan |

## Run locally

### Prerequisites

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 10.0.100 or later | Pinned by [global.json](global.json) |
| Node.js | 22.12+ or 24+ | Includes npm |
| Git | any recent version | |
| Docker | Engine 28+ with Compose 2.30+ (`ASSUMPTION`; tried with 29.9 and 5.7) | For the whole environment |

### Whole environment

```bash
node scripts/dev-secrets.mjs                       # once: fake secrets in .secrets/
docker compose --profile local up --build --wait   # PostgreSQL, Valkey, object storage, Traefik, api, 2 gateways, worker…
node scripts/check-object-storage.mjs              # optional: upload, download and CORS check
node scripts/walking-skeleton.mjs                  # optional: a message from A to B across two gateways
docker compose --profile local down                # stop; the data volumes are kept
```

The application is at `http://localhost:18080`, Mailpit at `http://localhost:8025` and Grafana at `http://localhost:3000`. If a port is taken, move it with a variable from [environments-and-config.md](docs/06-operations/environments-and-config.md) §2, for example `CHATCORE_GRAFANA_PORT=3001`.

### Backend

```bash
dotnet build ChatCore.slnx
dotnet test --solution ChatCore.slnx
```

To run one role outside the containers, for example with a debugger, start the environment above and then (PowerShell: `$env:NAME = "value"`):

```bash
export APP_ROLE=gateway Secrets__Path="$PWD/.secrets" Redis__Configuration=localhost:16379 Otel__Endpoint=http://localhost:14317
export Gateway__AllowedOrigins=http://localhost:18080
dotnet run --project src/ChatCore.Host --urls http://localhost:5080
curl http://localhost:5080/health/ready
```

A missing setting stops the process with a message that names it; the settings are listed in [environments-and-config.md](docs/06-operations/environments-and-config.md) §3.

The build treats every warning as an error: .NET analyzers, code style ([.editorconfig](.editorconfig)) and banned APIs ([BannedSymbols.txt](BannedSymbols.txt)), as described in [coding-guidelines.md](docs/03-design/coding-guidelines.md) §8.

### Web client

```bash
cd web
npm ci
npm run dev        # http://localhost:5173
npm run build      # typecheck + lint + production build
npm test           # Vitest
npm run format:check
```

The development server forwards `/v1` to the Compose environment. Start that with `CHATCORE_APP_URL=http://localhost:5173`, so that the links in the emails (Mailpit) open the web client, and so that the API lets it refresh the session and the gateway lets it open the WebSocket.

Browser tests, against the same environment started with another address, and with a push service that does not exist, so that no notification leaves the machine:

```bash
export CHATCORE_APP_URL=http://localhost:4173 CHATCORE_PUSH_HOSTS=push.invalid CHATCORE_BREACHED_PASSWORDS_URL=http://127.0.0.1:8090
docker compose --profile local up --build --wait api worker gateway-1 gateway-2 traefik mailpit breached-passwords
npx --prefix web playwright install --only-shell chromium   # once
npm --prefix web run test:e2e
```

How to write and repeat them, and their hard mode: [CONTRIBUTING.md](CONTRIBUTING.md#running-tests).

### Repo layout

| Path | Contents |
|---|---|
| `src/ChatCore.Host/` | Single entry point for the `api`, `gateway` and `worker` roles |
| `src/Platform/ChatCore.Platform/` | Configuration, secrets, feature flags, health, errors, telemetry for every role |
| `src/ChatCore.Migrator/`, `migrations/` | Database migrations (data-model §7) |
| `src/Modules/<Module>/` | Each module has `ChatCore.<Module>.Contracts` (public API) and `ChatCore.<Module>` (ADR-0002) |
| `tests/ChatCore.ArchitectureTests/` | Module boundary rules (ADR-0002, coding-guidelines §2.2), checked against every module |
| `compose.yaml`, `Dockerfile`, `deploy/` | Local and demo environment, application image |
| `tests/ChatCore.Host.Tests/`, `tests/ChatCore.IntegrationTests/` | Behaviour of the host; tests against real containers (need Docker) |
| `web/` | React + TypeScript + Vite, with React Compiler enabled |
| `docs/` | All product, architecture and operations documentation |

## Contributing and security

- [CONTRIBUTING.md](CONTRIBUTING.md): branching, commit and review process.
- [SECURITY.md](SECURITY.md): how to report vulnerabilities.

## License

[MIT](LICENSE).
