# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/).

## [Unreleased]

### Changed
- **Runtime: .NET 8 to .NET 10 (LTS).** All projects target `net10.0` (the Windows Forms client `net10.0-windows`). EF Core, the SQL Server and SQLite providers, the health check package and `Microsoft.AspNetCore.Mvc.Testing` move to 10.0.16; `Microsoft.Extensions.TimeProvider.Testing` to 10.11.1. The Docker image uses `mcr.microsoft.com/dotnet/sdk:10.0` and `aspnet:10.0` (Ubuntu based; the non-root `app` user and port 8080 are unchanged) and CI uses `dotnet-version: 10.0.x`. The HTTP contract, status codes, JSON shapes, routes and the data model are unchanged; no new EF migration is needed (`dotnet ef migrations has-pending-model-changes` reports none for SQL Server).
- Swashbuckle.AspNetCore 6.5 to 10.3.1 (Microsoft.OpenApi 2.x). The two Swagger filters were adapted to the new object model; Swagger UI stays at `/swagger` and error responses are still documented as `application/problem+json`. The generated document is OpenAPI 3.0.4 instead of 3.0.1, standard status phrases replace the generic response descriptions ("OK" instead of "Success"), the three file endpoints (`label.zpl` x2, `datamatrix`) now list their `text/plain` / `image/svg+xml` response content, and operations carry a top-level tag list.
- Forwarded headers now use `System.Net.IPNetwork` and `ForwardedHeadersOptions.KnownIPNetworks` (the `Microsoft.AspNetCore.HttpOverrides.IPNetwork` and `KnownNetworks` members are obsolete in ASP.NET Core 10). Same trusted networks, same behaviour.

### Added
- Build hygiene: `Directory.Packages.props` (central package management, every version pinned exactly, no floating versions), `Directory.Build.props` (`Nullable` and `ImplicitUsings`, previously repeated in every project), `global.json` (SDK 10.0, `rollForward: latestFeature`) and a minimal `.editorconfig` (charset, indentation, end of line, final newline). Warnings are not treated as errors yet.

### Tests
- The test host replaces the database with `RemoveAll<IDbContextOptionsConfiguration<AppDbContext>>()` in addition to the options registration: since EF Core 9 every `AddDbContext` call keeps its configuration, so removing only the options left the SQL Server provider registered next to SQLite.
- The demo reset schedule tests wait for the first "Next demo reset" log after `StartAsync`: since .NET 10 `BackgroundService.StartAsync` returns before `ExecuteAsync` has started. The assertions are unchanged.

## [1.6.0] - 2026-12-21

### Changed
- **Breaking: one error contract for the whole API.** Every error response is now RFC 7807 `application/problem+json` with `status`, `title` and `detail`. Business-rule failures used to answer plain text (`BadRequest(ex.Message)`); clients that read the body as text must read `detail` instead. Model binding errors (malformed JSON) also carry a `detail` now.
- **Breaking: status codes follow the failure, not the endpoint.** `400` means the request itself is invalid (bad GTIN/GLN, quantity of 0, empty box, undefined status, GS1 parse error, a resource named in the body that does not exist: product of an unknown customer, work order of an unknown product, unknown serial or box ids). `404` means the resource addressed by the route does not exist. `409` means a valid request that conflicts with the current state. Moved from `400` to `409`: duplicate GLN or GTIN, deleting a customer that has products or a product that has work orders, changing the GTIN of a product that has work orders, starting production on a completed or cancelled work order, aggregation with no verified serials, serials or boxes that are not eligible or already packed, an overlapping serial range, an exhausted SSCC reference space, a customer GLN that cannot yield an SSCC prefix, the configured work order and storage limits. Moved from `400` to `404`: print, print with count, verify, aggregate, boxes, pallets, PLC start and stop and serialization status of an unknown work order. `GET /api/products/customer/{customerId}` answered `200` with an empty list for an unknown customer and answers `404` now.
- **Breaking: four endpoints no longer answer `200` for an unknown id.** `POST /api/serialization/{id}/verify-single` and `/retry-verify` returned `200` with `success: false` and the message "Serial number not found"; `GET /api/plc/{id}/status` returned `200` with "Production has not been started" for any id; `POST /api/plc/pallet/{id}/complete` returned `200` with `false` for an unknown pallet (and for a box id). All four answer `404` now. `POST /api/plc/pallet/{id}/complete` returns `true` or `404`.
- **Breaking: `POST /api/workorders/{id}/boxes` and `/pallets` answer `201` instead of `200`.** There is no `Location` header because there is no endpoint for a single packing unit.
- The services report these failures with `NotFoundException`, `InvalidRequestException` and `ConflictException` (`Trackflow.Application.Exceptions`) instead of `ArgumentException`; one global MVC exception filter (`ApplicationExceptionFilter`) turns them into the response and the controllers no longer catch anything. The filter handles them inside MVC, so routine 404 / 409 / 400 answers are not logged as unhandled exceptions by the exception handler middleware; real 500s still are. An `ArgumentException` from a coding error is not mapped and stays a `500` without its message.
- Application errors are built with the framework's `ProblemDetailsFactory`, so they carry the same members (`type`, `title`, `status`, `detail`, `traceId`) as the framework's validation errors.
- Answers that had no body (unmatched route, an id that is not a GUID, 405) are now `application/problem+json` too (`UseStatusCodePages` through the ProblemDetails service, with a `detail`).
- A box or pallet request that names ids that do not exist in the work order answers `400`; ids that exist but are not eligible (not verified, already packed) answer `409`. Listing an id twice answers `400`.
- Swagger documents the success and error codes of every action, with `application/problem+json` for errors.
- `scripts/demo.sh` prints the problem details of a failed call before it stops (`curl --fail-with-body`, curl 7.76 or newer).
- `ConcurrencyConflictExceptionHandler` moved to the `Trackflow.API.Hosting` namespace, next to the other handlers.

## [1.5.0] - 2026-12-21

### Added
- Selectable database provider: `Database:Provider` is `SqlServer` (default, unchanged) or `Sqlite`; any other value stops the start. SQLite gets its schema from the model (`EnsureCreated`) and, on every connection, WAL mode, a busy timeout (`Database:SqliteBusyTimeoutSeconds`, default 5, also the EF command timeout because Microsoft.Data.Sqlite retries a busy statement until then), `foreign_keys=ON` and `synchronous=NORMAL`. A write that cannot get SQLite's write lock in time answers 503 with `Retry-After` (409 when it went through a parent lock and ran out of retries) instead of 500. The parent lock now also retries SQLite lock timeouts, and begins its transaction inside the retry (SQLite takes the write lock at BEGIN, so a busy database fails there).
- Demo mode (`Demo:Enabled`, default off): seeds one fictional customer, product, a work order taken through print, verify and aggregation, and a fresh work order, all through the existing services with valid GS1 numbers on the GS1 example company prefix; resets the database once a day at `Demo:ResetHourUtc` (UTC, injectable clock). On SQLite the new database is built in a second file and swapped in with one rename while a gate refuses new requests (503 with `Retry-After`) and waits for running ones; on SQL Server the reset refuses to run unless `Demo:AllowResetOnSqlServer=true`, then drops and recreates the database in place. Seeding only happens when no customer exists besides the model seed (deleted customers count).
- Abuse limits, all off by default: per-client-address rate limiting with the built-in rate limiter (`RateLimit:*`, a general and a stricter write limit, 429 as `application/problem+json` with `Retry-After`, health endpoints exempt, IPv6 counted per /64); forwarded client address only with `Proxy:TrustForwardedHeaders=true` and only from loopback or private peers (`X-Forwarded-For`, rightmost entry, or `CF-Connecting-IP` via `Proxy:ForwardedForHeader`); `Limits:MaxWorkOrderQuantity`, `Limits:MaxLiveWorkOrders`, `Limits:MaxStoredSerialNumbers` (deleted serials count) answering 400 with the reason, and `Limits:MaxRequestBodyBytes` (413).
- `GET /` redirects to the Swagger UI. In demo mode the Swagger description says that this is a public demo of a simulation, that the data is reset daily and how to authorise.
- `docker-compose.demo.yml`: one container, SQLite on a named volume, Production environment, demo mode and limits on, key and port from the environment (`TRACKFLOW_API_KEY` required), bound to 127.0.0.1, healthcheck, memory limit, log rotation, read-only root file system. `.env.example` lists the variables.
- `scripts/race-check.sh -d sqlite -V <volume> [-l <container>]`: the same integrity checks against the SQLite file of the demo stack (and a count of "database is locked" log lines).
- Tests: provider selection and SQLite settings, concurrent HTTP load on a real SQLite file (duplicates, parent locks, SSCC allocation, a write lock held by another process), demo seed, schedule, reset, gate and SQL Server guard, rate limit and proxy header behaviour, resource limits.

### Changed
- The `Dockerfile` builds on the build machine's architecture and produces an image for `linux/amd64` and `linux/arm64`, and the container runs as the non-root `app` user (UID 1654); `/data` is owned by that user.
- `ParentLockPolicy.Default.IsRetryable` is `IsLockConflict` (deadlock victim or SQLite busy) instead of `IsDeadlock`.
- When `Limits:MaxRequestBodyBytes` is set, a rejected oversized body answers 413 as problem details instead of the 500 that the exception handler middleware would produce.

### Limitations
- The SQLite deployment differs from SQL Server: one writer at a time, text column lengths are not enforced by the database, text comparison is case sensitive, no migrations, `synchronous=NORMAL` (the last transactions can be lost on power failure). The race check passes against it, but that is not a production claim.
- Rate limits are per client address and only as good as the proxy that supplies it; the demo key is public by design.

## [1.4.0] - 2026-12-21

### Added
- EPCIS 2.0 event export: `GET /api/workorders/{id}/epcis` returns one `EPCISDocument` (`application/ld+json`) with commissioning (`ObjectEvent` ADD, `commissioning`, `active`, lot and expiry as `ilmd`), inspection (`ObjectEvent` OBSERVE, `inspecting`, `conformant` / `non_conformant`) and packing (`AggregationEvent` ADD, `packing`, box and pallet SSCC as `parentID`) events. Identifiers are canonical GS1 Digital Link URIs (`https://id.gs1.org/01/{gtin}/21/{serial}`, `/00/{sscc}`, `/414/{gln}`) because URNs need the company prefix length. Events are derived from the recorded state at request time (no event store), grouped by timestamp, ordered by time and deterministic for unchanged data; soft-deleted rows are not exported; 404 for an unknown or deleted work order; open under the existing authentication (GET). Every event uses the customer's GLN as read point and business location, a simplification. Event IDs are omitted on purpose (see the README).
- `SerialNumber.PrintedAt` and `SerialNumber.InspectedAt` (nullable, UTC, millisecond precision), stamped by the printer and camera services (one shared timestamp per batch call; verify, reject and manual retry all stamp `InspectedAt`) and cleared by work order reset and by re-aggregation, so events always match the serial's current status. Migration `AddSerialStepTimestamps` adds the columns and backfills existing rows from `COALESCE(UpdatedAt, CreatedAt)` by status; backfilled times are approximations.
- `scripts/epcis-validate.sh`: fetches an export and validates it against the official EPCIS 2.0 JSON schema (downloaded at run time in a pinned throwaway container, not stored in the repo); non-zero exit and printed violations on failure. `scripts/demo.sh` ends with the export and its event count.
- Tests for the export (envelope, each event type, grouping, ordering, reset, soft delete, 404, content type, anonymous access under an API key), the Digital Link encoding and the step timestamps.

### Limitations
- Validated against the JSON schema only, not the SHACL shapes; not certified. No capture or query interface, no sensor, transformation or transaction events.

## [1.3.0] - 2026-12-21

### Changed
- Deleting customers, products and work orders is now a soft delete: rows get `IsDeleted` and `DeletedAt` (UTC) and are hidden by global query filters instead of being removed. Deleting a work order also marks its serial numbers and packing units. Work order reset and re-aggregation mark the old packing units instead of removing them.
- A customer that still has products, or a product that still has work orders, cannot be deleted; the API answers HTTP 400 (it used to fail on the foreign key and return HTTP 500).
- Unique indexes on customer GLN and product GTIN apply to non-deleted rows only, so a deleted GLN or GTIN can be registered again.
- Serial numbers are reserved per GTIN forever: creating a work order now also rejects ranges that belonged to soft-deleted work orders, including ones of a deleted product row that carried the same GTIN (a serial may already be printed on a physical item). The 400 message says the range is already used or reserved and names no record ids. Reset and re-aggregation are unaffected. No migration: the check uses the existing `Products(GTIN)`, work order foreign key and `SerialNumbers(WorkOrderId, Serial)` indexes.
- The GTIN of a product cannot be changed once any work order has existed for it, deleted ones included (HTTP 400, "The GTIN of a product that has had work orders cannot be changed"). Serials and their stored barcodes are issued under the GTIN at that time and stay reserved for it; changing it would have unprotected the old (GTIN, serial) pairs and left barcodes that disagree with the product. Sending the same GTIN (also unpadded) and editing name or customer keep working. The check and the write run under the product row lock that work order creation takes (after the target customer lock, the only place two parent locks are held: customer, then product), so a GTIN change and a concurrent work order create can no longer interleave. Reproduced on SQL Server before the fix: 193 of 200 simultaneous GTIN change / work order create pairs left serials whose barcode GTIN differs from the product.
- SSCCs are never reissued: the next serial reference is taken from the highest SSCC including deleted packing units, and the SSCC index stays unfiltered.
- Lookups by id no longer use `FindAsync`, which ignored the delete filter.

### Fixed
- Startup after a SQL Server restart: the compose healthcheck (`SELECT 1`) reported healthy while the application database was still in recovery, the API then saw the database as missing, tried `CREATE DATABASE`, got error 1801 "already exists" and exited, and without a restart policy it stayed down. The `sqlserver` healthcheck now also requires every database to be online (`sys.databases` has no row with `state <> 0`; healthy on a fresh volume too), the startup migration is retried on `SqlException` with increasing delays for about a minute (2, 4, 8, 16, 30 s; each failure is logged as a warning without the connection string; the last error is rethrown), and both compose services have `restart: unless-stopped`.
- Referential integrity race under soft delete: with hard deletes the foreign keys stopped a child from being created under a parent that was being deleted, but a soft-deleted parent still exists, so a concurrent "delete customer" and "create product" (or "delete product" / "create work order", "delete work order" / "aggregate") could both succeed and leave a live child under a deleted parent. Reproduced on SQL Server before the fix (the customer/product pair left an orphan in all 200 iterations of a stress run). Both sides of every pair now take a lock on the parent row inside a transaction (`WithParentLockAsync`: an ordinary `UPDATE` of the parent, so it behaves the same on SQL Server and SQLite) before they check or change children: customer delete against product create and product move, product delete against work order create, work order delete against aggregation, box and pallet creation and reset. The side that loses answers with the normal validation error (HTTP 400 "Customer has products...", "Customer not found", ...) or HTTP 404; a deadlock victim is retried a bounded number of times and then answers HTTP 409. Creating work orders for the same product is serialized as well, which also closes the race on overlapping serial ranges.
- Aggregation runs in one transaction, so a failure half-way no longer leaves the old packing units cleared.
- Duplicate GLN / GTIN under concurrency: two simultaneous requests with the same GLN (customer create or update) or the same GTIN (product create or update, also under different customers) both passed the "not used yet" check and the second one hit the unique index, which surfaced as HTTP 500. The losing request now gets the same HTTP 400 as a sequential duplicate ("A customer with this GLN already exists", "A product with this GTIN already exists"). A provider-aware helper (`IsUniqueViolation`: SQL Server errors 2601/2627 naming the index, SQLite `UNIQUE constraint failed: Table.Column`) recognises only the violation of that specific index; every other database error still surfaces. Inside the parent-lock transaction the translated error rolls the transaction back and is never retried. Reproduced on SQL Server before the fix: 100 of 100 simultaneous same-GLN creates and 99 of 100 same-GTIN creates answered the loser with 500.
- SSCC allocation under concurrency: the next serial reference was "highest stored SSCC + 1", and the work order lock only serializes requests for the same work order, so aggregations of two work orders of one company computed the same reference and one failed on the unique SSCC index (HTTP 500). References now come from a counter per company prefix (table `SsccCounters`, not soft-deletable) that one atomic `UPDATE` advances by the whole block a request needs (all boxes and pallets of an aggregation, or 1 for a manual box or pallet); the row lock it takes is held until the transaction commits, so requests for one prefix queue up and each gets its own block. The update also checks the capacity (9 digits, 999,999,999 references per prefix): when exhausted the request is rejected with HTTP 400 and nothing changes, instead of issuing a 19-digit SSCC. References are never reissued; numbering has gaps. Reproduced on SQL Server before the fix: 292 of 400 simultaneous aggregations of four work orders of one company failed with 500.
- Work order status: `PUT /api/workorders/{id}/status` stored any number (body `99` answered 204). A value that is not a defined `WorkOrderStatus` is now rejected with HTTP 400 ("Invalid work order status: 99") and nothing is stored. No transition rules were added.
- Empty box or pallet: `POST /api/workorders/{id}/boxes` and `/pallets` with an empty list created a packing unit without content and used an SSCC. An empty (or missing) list is now rejected with HTTP 400 before an SSCC reference is reserved. Duplicate ids in the list were already rejected with HTTP 400 and still are.
- PLC start on a finished work order: `POST /api/plc/{id}/start` moved a `Completed` or `Cancelled` work order back to `InProgress`. It now answers HTTP 400 and leaves the work order and the PLC state unchanged; `Created` and `InProgress` start as before. Stop is unchanged.
- Manual retry verify (`retry-verify`) no longer accepts a serial whose stored barcode fails the GS1 format check: it answers `Success = false` ("GS1 format error") and the serial stays `Rejected`. A serial rejected by a (simulated) camera read failure can still be accepted manually.

### Added
- API key authentication for every endpoint that writes: `X-Api-Key` header, ASP.NET Core authentication scheme `ApiKey` and a fallback authorization policy (write methods need the key unless an endpoint is marked `[AllowAnonymous]`; GET, health, Swagger and `POST /api/gs1/parse` stay open). The key is read from `Auth:ApiKey` (`Auth__ApiKey`, Compose: `TRACKFLOW_API_KEY`), compared in constant time and never logged. Missing or wrong key: `401` with `application/problem+json` and `WWW-Authenticate: ApiKey`. Without a key the API runs open in the `Development` environment (warning at startup) and refuses to start in any other environment; a configured key is enforced everywhere. Swagger gets an "Authorize" button and marks only the write operations. `scripts/demo.sh`, `scripts/race-check.sh` and the Windows client send the key when `TRACKFLOW_API_KEY` is set. Shared single key, no users or roles, no rotation (see Limitations in the README).
- API integration tests (`Microsoft.AspNetCore.Mvc.Testing`, SQLite in memory) including a guard that fails when a non-GET endpoint is anonymous without being on an explicit allow-list. For this, `Program` is `public partial` and startup creates the schema from the model (`EnsureCreated`) when the provider is not SQL Server; on SQL Server it still applies the migrations as before.
- Migration `AddSoftDelete` (adds the columns with default `0`, recreates the GLN and GTIN indexes; safe on an existing database).
- Migration `AddSsccCounters`: creates `SsccCounters` and seeds one row per company prefix that already has SSCCs with the highest issued reference + 1 (soft-deleted packing units included), so an existing database continues above its current maximum. Prefixes without SSCCs get their row on first use.
- Tests for every delete path (`SoftDeleteTests`), for the parent lock (`ParentLockTests`) and for the answers of requests that lose a race (`ReferentialIntegrityTests`).
- `scripts/race-check.sh`: stress script that runs the delete/create races against the Docker stack and fails on any orphan or 5xx response (and, in the `gtinchange` scenario, on any serial barcode whose GTIN differs from its product's). The `duplicate` scenario (same GLN / same GTIN at once: exactly one 201 and one 400, no duplicate live value) and the `sscc` scenario (four work orders of one company aggregated at once: all 200, distinct valid 18-digit SSCCs) cover the unique-value and SSCC allocation fixes.
- Tests for the production line simulation (printer, camera, PLC) and for every controller through the HTTP pipeline, including an end-to-end flow (customer to ZPL labels); `coverlet.collector` in the test project makes the coverage measurement reproducible (about 99% line, 94% branch, migrations and the WinForms client excluded, see the README).
- Not added: an endpoint to list or restore deleted rows.

## [1.2.0] - 2026-12-21

### Added
- GS1 element string parser: `POST /api/gs1/parse` reads the bracketed form `(01)...(21)...` and raw scanner data (`]d2` / `]C1` / `]Q3` prefix, GS-terminated variable fields). Supports AIs 00, 01, 10, 11, 17 and 21, validates check digits and dates (including `DD = 00` and the GS1 century window) and reports problems per element; unknown AIs and broken structure return HTTP 400.
- ZPL II item label: `GET /api/serialization/{serialId}/label.zpl` (203 dpi, about 50 x 30 mm) with a GS1 DataMatrix (`^BX`, ECC 200, FNC1 as `#1` escape) and human-readable GTIN, serial, expiry, lot and product name. Rendered and decoded in a test run; not printed on a physical Zebra printer.
- ZPL II SSCC logistic label: `GET /api/packing-units/{id}/label.zpl` for a box or pallet (203 dpi, 4 x 6 inch). GS1-128 barcode of AI (00) + SSCC (`^BC` with `>;>8`: start code C, FNC1), SSCC in clear text, and company, product, box/item or pallet/box count, lot and expiry. Rendered with Labelary and the barcode decoded with ZXing-cpp (Code 128, `]C1`, `(00)` + SSCC); not printed on a physical Zebra printer.

## [1.1.0] - 2026-12-20

### Changed
- Code base, API contract (JSON property names), database schema and client UI are now in English.
- Database password and connection string are supplied through environment variables (`.env`); nothing secret is stored in the repository.
- SQL Server port is published on `127.0.0.1` only.
- Serial numbers are unique per product (GTIN) instead of globally.
- Product GTINs are stored in their 14-digit form, so the same GTIN cannot be registered twice in different lengths.
- Work order quantity is capped at 10,000 units; health endpoints no longer return exception text.
- SSCC serial references continue from the highest value already allocated for the company prefix.

### Fixed
- GTIN check digit was weighted from the wrong end; valid GTINs were rejected.
- Seed data now carries valid GTIN and GLN check digits.
- Re-running aggregation with invalid input no longer discards the previous aggregation.
- Packing unit item counts in the work order detail response.

### Added
- GS1 DataMatrix generation (SVG) for serialized units: `GET /api/serialization/{serialId}/datamatrix`.
- `scripts/demo.sh`, a walkthrough of the whole flow against a running API.
- Input validation for customers (GLN), products (GTIN) and work orders, returned as HTTP 400.
- `Trackflow.Tests` unit test project and a GitHub Actions build/test workflow.
- XML documentation comments in Swagger UI.

## [1.0.0] - 2026-01-30

### Added
- Layered solution: Domain, Application, Infrastructure, Shared, API and a Windows Forms client.
- Customers, products and work orders (CRUD) with serial number generation.
- GS1 element string generation, SSCC generation, box/pallet aggregation.
- Simulated printer, camera verification and PLC line control.
- Health check endpoints, Swagger UI, Docker Compose setup (SQL Server + API).
