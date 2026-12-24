---
title: "ADR-0012: Store files in S3-compatible object storage, uploaded directly through presigned POST"
status: approved
adr_status: accepted
related:
  - ../01-requirements/srs.md
  - ./ADR-0022-data-retention-deletion.md
---

# ADR-0012: Store files in S3-compatible object storage, uploaded directly through presigned POST

> **Partly superseded by [ADR-0024](./ADR-0024-self-hosted-data-services.md):** Garage instead of MinIO as the local and CI adapter. The rest stays in force.

## Purpose & audience

Fixes where files are stored, how they are uploaded/downloaded and how they are checked. Audience: engineers, Security Engineer. Revisit when adding malware scanning or changing provider.

## Context

- `FR-043`, `044`, `BR-012`: ≤ 25 MB, allowlist by real content, EXIF removal, thumbnails.
- ~3 GB of new files per day at launch (`ASSUMPTION`).
- User-uploaded files are untrusted input: spoofed MIME types, malicious files, images that exhaust memory when decoded (decompression bombs).

## Decision drivers

1. Files do not pass through the API process (bandwidth, memory).
2. The size limit is enforced by storage, not only by the client.
3. Real content is checked before a file is used in a message.
4. User files are not served from the application's origin (prevents XSS).

## Options

**A. Upload through the API** (streamed through the API process and then written to storage).
**B. Presigned PUT directly to object storage.**
**C. Presigned POST directly**, with a policy limiting size and content type.
**D. A resumable upload protocol** (tus) through a tus server.

## Comparison

| Criterion | A. Through the API | B. Presigned PUT | C. Presigned POST | D. tus |
|---|---|---|---|---|
| Operational complexity | Low | Low | Low | High (one more server) |
| Performance | Poor; the API carries the bandwidth | Good | Good | Good; resumes after network drops |
| Scalability | Poor | Good | Good | Good |
| Cost | Bandwidth through the API | Low | Low | More infrastructure |
| Risk | Low in terms of control | **The size limit cannot be enforced** on the storage side | Low; `content-length-range` in the policy | More attack surface |
| Lock-in | None | Low (S3 API) | Low (S3 API; MinIO, R2 and most providers support POST policies, to be checked with the chosen provider) | Low |
| Maturity | High | High | High | Medium |
| Hiring difficulty | Easy | Easy | Easy | Medium |

## Decision

Choose **C**, behind the `ObjectStorage` port. Default adapter: MinIO locally and in CI; the provider's S3-compatible service on staging and production (ADR-0019).

Process:

1. The client requests an upload: `POST /v1/attachments` with name, size and declared type. Media checks the quota and `BR-012`, creates an `attachments` record in the `pending` state and returns a presigned POST (valid for 10 minutes, `content-length-range` ≤ 25 MB, a random object key that does not contain the file name).
2. The client uploads directly to the `uploads` bucket (private).
3. The client reports completion: `POST /v1/attachments/{id}/complete`. Media checks that the object exists and its size, and reads the first few KB to **determine the real type by magic bytes**; if it differs from the declared type or is not on the allowlist, the object is deleted and the state becomes `rejected`.
4. State `uploaded` → event `attachment.uploaded` → worker processing:
   - **Malware scanning:** port `MalwareScanner`, with the default adapter `NoopScanner` recording `scan_status = not_scanned` (extension path: ClamAV, a provider's scanning service).
   - **Images:** decode with a pixel limit (e.g. ≤ 50 megapixels, `ASSUMPTION`), remove EXIF/GPS metadata, normalise the format, create thumbnails; write the processed copy to the `media` bucket. Library: NetVips (libvips), running in the worker, not in the API.
   - State `ready`.
5. Sending a message with a file (revised after comment `RV-008`): in `before_persist`, Messaging calls `IAttachmentQuery` to check that the file belongs to the sender, is in the `uploaded` or `ready` state and is not attached to any message. **Attaching** the file to the conversation and message is not done by a synchronous call (the two modules share no transaction, ADR-0002); Media does it when it receives the `message.created` event (idempotent by `attachment_id`). If two messages reference the same file, the later one is not attached and shows "file no longer available". Image messages show a placeholder until `ready`.
6. Download: `GET /v1/attachments/{id}/download` checks read access (membership, message `seq` within the `BR-008` window) and redirects to a presigned GET valid for 5 minutes on a **separate domain for user content**, with `Content-Disposition: attachment` for non-image files and `X-Content-Type-Options: nosniff`.
7. Cleanup: `pending`/`uploaded`/`ready` files not attached to a message after 24 hours are deleted by a scheduled Media job. Before deleting, the job checks that no pending `message.created` event references the file (the condition is consumer lag < 24 hours, with a backlog alert). Objects in `uploads` without a matching record are deleted by a bucket lifecycle rule after 48 hours.

## Consequences

- Positive: the API carries no file bandwidth; the size limit is enforced by storage; the real type is checked and metadata removed before recipients see the file.
- Negative: a three-step upload flow; images take a few seconds to process.
- Follow-up: bucket CORS only for the application's origin; confirm that the provider supports POST policies.

## Conditions for revisiting

- Upload failures caused by the network > 5% for large files: add multipart uploads or tus.
- A legal requirement or an incident involving malicious files: enable a real malware scanning adapter before a file becomes `ready`.

## Recommendations & future extensions

- A CDN in front of the `media` bucket when download bandwidth grows.
- Phase 2: agents read files through the same permission check and never access the bucket directly.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-015` | Should real malware scanning (ClamAV) be enabled before beta? | Worker cost, security | No; `not_scanned` shows a warning when downloading non-image files | EM/PO, at G3 |
