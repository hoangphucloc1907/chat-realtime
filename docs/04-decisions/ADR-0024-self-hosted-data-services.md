---
title: "ADR-0024: Self-hosted data services: Garage, PostgreSQL 18, Valkey 9.1"
status: approved
adr_status: accepted
related:
  - ./ADR-0005-gateway-pubsub.md
  - ./ADR-0006-message-storage.md
  - ./ADR-0012-file-storage.md
  - ./ADR-0014-transactional-outbox.md
  - ./ADR-0023-demo-on-demand-deployment.md
  - ../06-operations/environments-and-config.md
---

# ADR-0024: Self-hosted data services: Garage, PostgreSQL 18, Valkey 9.1

## Purpose & audience

Chooses the object storage software and the major versions of PostgreSQL and Valkey for the `local` and `demo` profiles, before STORY-0003 builds the Compose file. Audience: engineers, SRE. Revisit under the conditions below.

## Context

- `OQ-020` is open. ADR-0023 uses MinIO only "if a usable official image still exists".
- The MinIO community repository is archived, and its README says it is no longer maintained. Its last release is from 2025-10.
- ADR-0012 needs presigned POST with `content-length-range`, presigned GET, bucket CORS and expiry of orphaned uploads.
- ADR-0023 fixes PostgreSQL 17 and Valkey 8. ADR-0006 already allows "PostgreSQL 17 or later".
- M4 is likely to finish in 2028-06, and in 2029-06 in the worst case (roadmap §2). No data exists yet, so changing versions now needs no migration.

## Decision drivers

1. Supported with security fixes beyond the worst-case end of Phase 1.
2. Meets ADR-0012 without changing its upload flow.
3. Zero cost, runs on one host, simple for one person (ADR-0023).
4. Licence allowed by CLAUDE.md §6 for separately run services.

## Options

**Object storage:** **A.** Garage 2.6 · **B.** SeaweedFS 4.59 · **C.** RustFS 1.1 · **D.** MinIO, last community release.

**Database and broker versions:** **E.** Keep PostgreSQL 17 and Valkey 8 · **F.** PostgreSQL 18 and Valkey 9.1 · **G.** PostgreSQL 19 and Valkey 9.2.

## Comparison

### Object storage

| Criterion | A. Garage | B. SeaweedFS | C. RustFS | D. MinIO |
|---|---|---|---|---|
| Operational complexity | Low: one binary, `--single-node` mode | Medium: several server roles and a larger feature set | Low | Low |
| Performance | Sufficient for a demo (`ASSUMPTION`, measured by the M3 load test) | Sufficient (`ASSUMPTION`) | Sufficient (`ASSUMPTION`) | Sufficient (`ASSUMPTION`) |
| Scalability | Multi-node replication | Multi-node, large scale | Multi-node | Multi-node |
| Cost | 0 | 0 | 0 | 0 |
| Risk | No bucket versioning; lifecycle limited to expiration and aborting multipart uploads | Large surface: critical and high advisories published on 2026-11-09, some in features this project does not use | Young: 1.x since 2026; several high advisories published on 2026-12-21 | **No further security fixes** |
| Lock-in | Low (S3 API, behind `ObjectStorage`) | Low | Low | Low |
| Ecosystem maturity | Medium | High | Low | High, but ended |
| Hiring difficulty | Easy (S3 API) | Easy | Easy | Easy |

Licences: Garage is AGPL-3.0, allowed because it runs as a separate, unmodified container that is not distributed with the product. SeaweedFS and RustFS are Apache-2.0; MinIO is AGPL-3.0.

### Database and broker versions

| Criterion | E. PostgreSQL 17, Valkey 8 | F. PostgreSQL 18, Valkey 9.1 | G. PostgreSQL 19, Valkey 9.2 |
|---|---|---|---|
| Operational complexity | Low | Low; the PostgreSQL 18 image uses a new `PGDATA` path | Low |
| Performance | Baseline | Adds asynchronous I/O and B-tree skip scan | Builds further on asynchronous I/O |
| Scalability | Same | Same | Same |
| Cost | 0 | 0 | 0 |
| Risk | PostgreSQL 17 support ends 2029-11, five months after the worst-case M4 | Low: 18.7 and 9.1.5 have had several patch releases | Both released on 2026-11-19; PostgreSQL 19 has no patch release yet |
| Lock-in | Low | Low | Low |
| Ecosystem maturity | Very high | High | Low so far |
| Hiring difficulty | Easy | Easy | Easy |

End of support: PostgreSQL 18 in 2030-11, PostgreSQL 19 in 2031-11, Valkey 8.1 in 2030-03, Valkey 9.1 in 2031-05.

## Decision

Choose **A + F** (approved by the EM/PO on 2026-12-25).

1. **Object storage:** Garage 2.6 for `local`, `demo` and CI, behind the existing `ObjectStorage` port. SeaweedFS is the named fallback.
2. **PostgreSQL 18** and **Valkey 9.1**, always on the latest patch release, with images pinned by digest.
3. The application uses only S3 operations supported by both Garage and SeaweedFS, and only commands common to Valkey and Redis (ADR-0005).
4. UUIDv7 values are still generated in the application (ADR-0007), not by the PostgreSQL 18 `uuidv7()` function.
5. The reference topology (ADR-0019) keeps managed services; the provider must offer PostgreSQL 18 or later, or this decision is reviewed with `OQ-016`.

**Check in STORY-0003, before Garage is final:** against the running Garage container, a presigned POST larger than the limit is rejected, one within the limit succeeds, a presigned GET works, and CORS allows only the application's origin. If any check fails, use SeaweedFS and record the result here.

**Result (STORY-0003, 2026-12-25): passed, Garage 2.6.0 stays.** Repeatable with `node scripts/check-object-storage.mjs` while the `local` profile runs: a POST of 1,025 bytes against a limit of 1,024 is rejected (`400`) and stores nothing, one of 1,024 bytes succeeds (`204`), and a presigned GET returns the object. In Microsoft Edge, a page on the application's origin can upload and download; a page on another origin is blocked in both cases. One deviation from S3: Garage adds `Access-Control-Allow-Origin: *` to every **error** answer ([error.rs at v2.6.0](https://git.deuxfleurs.fr/Deuxfleurs/garage/src/tag/v2.6.0/src/api/s3/error.rs)), so any site can read the error text, which contains the path and the region but no object data.

This ADR replaces the MinIO, PostgreSQL 17 and Valkey 8 choices in ADR-0005, ADR-0012 and ADR-0023; the rest of those decisions stays in force. It also closes `OQ-020`.

## Consequences

- Positive: every service stays supported beyond the worst-case end of Phase 1; the ADR-0012 upload flow is unchanged.
- Negative: Garage has a smaller community than MinIO had, and no bucket versioning. Backups that need versioning must use the off-host bucket (ADR-0023).
- Follow-up in STORY-0003: mount the PostgreSQL volume at `/var/lib/postgresql`, as the PostgreSQL 18 image requires.

**Not verified yet:** StackExchange.Redis and Npgsql against these exact versions (covered by the integration tests of STORY-0009), and which managed providers offer them.

## Conditions for revisiting

- Garage fails the acceptance check, or has no release for 12 months.
- Bucket versioning or object lock becomes a requirement.
- A chosen managed provider (`OQ-016`) does not offer these versions.

## Recommendations & future extensions

- Reconsider PostgreSQL 19 at the start of M3, together with the next .NET LTS (`RISK-019`).

## References

Checked on 2026-12-24.

- MinIO status: [README](https://github.com/minio/minio)
- Garage: [S3 compatibility](https://garagehq.deuxfleurs.fr/documentation/reference-manual/s3-compatibility/), [POST policy code at v2.6.0](https://git.deuxfleurs.fr/Deuxfleurs/garage/src/tag/v2.6.0/src/api/s3/post_object.rs), [LICENSE at v2.6.0](https://git.deuxfleurs.fr/Deuxfleurs/garage/src/tag/v2.6.0/LICENSE)
- SeaweedFS: [LICENSE at 4.59](https://github.com/seaweedfs/seaweedfs/blob/4.59/LICENSE), [security advisories](https://github.com/seaweedfs/seaweedfs/security/advisories)
- RustFS: [repository](https://github.com/rustfs/rustfs), [security advisories](https://github.com/rustfs/rustfs/security/advisories)
- PostgreSQL: [18 release announcement](https://www.postgresql.org/about/news/postgresql-18-released-3142/), [19 release announcement](https://www.postgresql.org/about/news/postgresql-19-released-3449/), [support dates](https://endoflife.date/postgresql), [licence at 18.7](https://github.com/postgres/postgres/blob/REL_18_7/COPYRIGHT), [image `PGDATA` change](https://github.com/docker-library/postgres/pull/1259)
- Valkey: [support dates](https://endoflife.date/valkey), [licence at 9.1.5](https://github.com/valkey-io/valkey/blob/9.1.5/COPYING)

## Open questions

None. `OQ-020`, defined in [ADR-0023](./ADR-0023-demo-on-demand-deployment.md), is closed by this ADR.
