# Trackflow

A GS1 serialization and aggregation **simulation** built with .NET 8.

Trackflow models what a line-level serialization system does on a packaging line: it takes a work order, generates a serial number for every unit, builds the GS1 element string that would be printed on it, pretends to print and camera-verify each code, and then aggregates the verified units into boxes and pallets identified by SSCCs. For every unit it can also render the GS1 DataMatrix symbol that would be printed on the pack.

This is a demo project. There is no real printer, camera or PLC behind it — those parts are simulated in software — and it is not a certified or production GS1 implementation.

![Demo run: customer, product, work order, print, verify, aggregate, DataMatrix](docs/demo.gif)

## What it demonstrates

| GS1 concept | In this project |
|---|---|
| **GTIN** | Products carry a GTIN (8–14 digits). The mod-10 check digit is validated when a product is created or updated. |
| **GLN** | Customers carry a 13-digit GLN, validated the same way. A helper endpoint generates a random demo GLN with a valid check digit. |
| **Serial number** | Each work order generates sequential, zero-padded 10-digit serials from a chosen start value. Serials are unique per GTIN and stay reserved after their work order (or product) is deleted: an overlapping range for the same GTIN is rejected. For the same reason a product's GTIN cannot be changed once it has had a work order. |
| **Application Identifiers** | Every serialized unit gets a human-readable element string with AIs (01) GTIN, (21) serial, (17) expiry date and (10) lot: `(01)04006381333931(21)0000000001(17)280630(10)LOT2026A` |
| **GS1 DataMatrix** | The same data can be rendered as a GS1 DataMatrix symbol (ECC 200, FNC1 in first position, FNC1 separator after the variable-length serial), returned as SVG. A ZPL II label with the same symbol is available too. |
| **GS1-128 logistic label** | A box or pallet can be exported as a ZPL II logistic label (4 x 6 inch): GS1-128 barcode of AI (00) + SSCC, SSCC in clear text, company, product, contents, lot and expiry. |
| **Element string parsing** | `POST /api/gs1/parse` reads a bracketed or raw scanner element string (AIs 00, 01, 10, 11, 17, 21), checks check digits and dates and returns the elements with a per-element verdict. |
| **SSCC** | Boxes and pallets get an 18-digit SSCC: extension digit, a 7-digit company prefix taken from the customer GLN, a 9-digit serial reference and a check digit. |
| **Aggregation** | Verified units are packed into boxes and boxes onto pallets according to the capacities on the work order, giving a unit → box → pallet hierarchy. |
| **EPCIS 2.0** | `GET /api/workorders/{id}/epcis` exports the work order as an EPCIS 2.0 JSON-LD document: commissioning, inspection and packing events with GS1 Digital Link identifiers (see [EPCIS 2.0 export](#epcis-20-export)). |

<img src="docs/datamatrix-sample.svg" width="140" alt="GS1 DataMatrix sample">

The symbol above encodes `(01)04006381333931(21)0000000001(17)280630(10)LOT2026A`. Generated symbols were read back with two decoders (ZXing.Net and libdmtx); they have not been graded with a barcode verifier or tested on a physical print.

The ZPL label (`label.zpl`) is one fixed 50 x 30 mm layout. Its output was rendered with the Labelary API and the rendered symbol was decoded back with ZXing-cpp (GS1 content, `]d2`, GS separator after the serial) and libdmtx (FNC1 codewords at the start and after the serial). It has not been printed on a physical Zebra printer.

The SSCC logistic label (`/api/packing-units/{id}/label.zpl`, a simplified GS1 logistic label) was checked the same way: rendered with Labelary, and the rendered GS1-128 barcode was decoded with ZXing-cpp (Code 128, `]C1`, content `(00)` + SSCC). The `^BC` encoding (`>;>8`) follows Zebra's ZPL II Programming Guide. Not printed on a physical Zebra printer, not graded with a barcode verifier.

Not covered: configurable label design, printing to hardware, further logistic label fields (ship-to, content AIs), EPCIS capture and query interfaces, randomized serials, regulatory reporting.

## Workflow

1. Create a customer (GLN) and a product (GTIN).
2. Create a work order: quantity, lot number, expiry date, serial start, box and pallet capacity. Serial numbers and element strings are generated immediately.
3. Start the line (simulated PLC).
4. Print — a simulated printer marks units as printed; some fail at random.
5. Verify — a simulated camera reads each printed code back and marks it verified or rejected; rejected units can be re-verified.
6. Aggregate — verified units are grouped into boxes and pallets, each with its own SSCC, and the work order is completed.
7. Fetch the DataMatrix symbol of any unit as SVG, or its ZPL label; fetch the ZPL logistic label of any box or pallet.
8. Export the work order as an EPCIS 2.0 document.

A serial number moves through `Generated → Printed → Verified / Rejected → Aggregated`.

## Architecture

```
Trackflow.Domain          Entities: Customer, Product, WorkOrder, SerialNumber, PackingUnit
Trackflow.Application     GS1 logic (check digits, element strings, SSCC, DataMatrix) and services
Trackflow.Infrastructure  EF Core DbContext, entity configurations, migrations (SQL Server)
Trackflow.Shared          DTOs and enums shared by the API and the client
Trackflow.API             ASP.NET Core Web API, Swagger, health checks
Trackflow.Client          Windows Forms operator client that talks to the API
Trackflow.Tests           xUnit tests (GS1 logic and services on in-memory SQLite)
```

Dependencies point inwards: the API depends on Application and Infrastructure, and both depend on Domain. The client only knows the API and the shared DTOs. Services use the `DbContext` directly; there is no repository layer.

## Running it

Requirements: Docker with Docker Compose.

```bash
cp .env.example .env        # then set MSSQL_SA_PASSWORD
docker compose up -d --build
```

| Service | Address |
|---|---|
| Swagger UI | http://localhost:5101/swagger |
| Health | http://localhost:5101/health |
| SQL Server | localhost:1433 (bound to 127.0.0.1) |

The database schema and a small set of demo data are created on first start. Ports can be changed in `.env`.

Both containers use `restart: unless-stopped`. The SQL Server healthcheck is healthy only when every database is online, and the API retries its startup migration for about a minute if SQL Server is still recovering after a restart, so the stack comes back by itself after a server reboot.

```bash
docker compose logs -f api   # follow API logs
docker compose down          # stop
docker compose down -v       # stop and delete the database volume
```

### Trying the API

The quickest way is the walkthrough script, which runs the whole flow shown in the animation above (needs `curl` and `jq`):

```bash
scripts/demo.sh
```

`scripts/race-check.sh` is the concurrency proof: against the running stack it fires deletes and creates of parent and child at the same moment (checking SQL Server for orphans: live rows under soft-deleted parents), simultaneous creates with the same GLN or GTIN (exactly one wins, the other gets 400), and simultaneous aggregations of several work orders of one company (no duplicate SSCC). It exits non-zero on any integrity violation, 5xx or unexpected answer.

Or explore the endpoints in Swagger UI:

![Swagger UI](docs/swagger.png)

Step by step with `curl`:

```bash
API=http://localhost:5101

# a random demo GLN, then a customer
curl $API/api/customers/generate-gln
curl -X POST $API/api/customers -H 'Content-Type: application/json' \
  -d '{"companyName":"Acme Pharma","gln":"<gln>"}'

# a product and a work order
curl -X POST $API/api/products -H 'Content-Type: application/json' \
  -d '{"customerId":"<customerId>","gtin":"4006381333931","name":"Demo Tablets 20mg"}'
curl -X POST $API/api/workorders -H 'Content-Type: application/json' \
  -d '{"productId":"<productId>","quantity":25,"lotNumber":"LOT2026A","expiryDate":"2028-06-30","serialStart":1,"boxCapacity":10,"palletCapacity":2}'

# run the line
curl -X POST $API/api/plc/<workOrderId>/start
curl -X POST $API/api/serialization/<workOrderId>/print
curl -X POST $API/api/serialization/<workOrderId>/verify
curl -X POST $API/api/workorders/<workOrderId>/aggregate

# serials, element strings and the box/pallet hierarchy
curl $API/api/workorders/<workOrderId>/detail

# EPCIS 2.0 export (JSON-LD) of the work order
curl $API/api/workorders/<workOrderId>/epcis

# GS1 DataMatrix of one unit
curl $API/api/serialization/<serialId>/datamatrix -o unit.svg

# ZPL II label of one unit (send it to a Zebra printer, or render it with e.g. Labelary)
curl $API/api/serialization/<serialId>/label.zpl -o unit.zpl

# ZPL II logistic label (GS1-128, SSCC) of a box or pallet; ids are in the work order detail
curl $API/api/packing-units/<packingUnitId>/label.zpl -o pallet.zpl

# parse a GS1 element string (bracketed form; raw scanner data with ]d2 and GS works too)
curl -X POST $API/api/gs1/parse -H 'Content-Type: application/json' \
  -d '{"data":"(01)04006381333931(21)0000000001(17)280630(10)LOT2026A"}'
```

### Windows client

The operator client is a Windows Forms application and needs Windows with the .NET 8 SDK:

```bash
dotnet run --project Trackflow.Client
```

It connects to `http://localhost:5101` by default.

### Tests

```bash
dotnet test Trackflow.Tests/Trackflow.Tests.csproj
```

The API tests (authentication and every controller) run the real HTTP pipeline on SQLite in memory, so they need no SQL Server. The tests cover the check digit calculation against known GTINs, element string format, SSCC generation, work order validation, serial range overlap, aggregation, DataMatrix encoding (including a decode round trip), element string parsing and ZPL label generation. The printer and camera simulations fail units at random and the random source is not injectable, so their tests assert the invariants that hold for every outcome (status matches the reported result, counts add up) and use tampered barcodes and the manual retry for the deterministic paths.

Measured line coverage is about 99% and branch coverage about 94% (535 tests, EF Core migrations excluded; the EPCIS export code is covered at 100% of lines and branches); the figure moves by a few tenths between runs because the simulated printer and camera fail at random. The remaining lines are SQL Server only code, one private defensive guard and one unreachable branch. The Windows Forms client (`Trackflow.Client`) is not covered. SQLite stands in for SQL Server, so locking and deadlock behaviour on SQL Server is not measured by these tests (see `scripts/race-check.sh`). To reproduce the measurement:

```bash
dotnet test Trackflow.Tests/Trackflow.Tests.csproj --collect:"XPlat Code Coverage" --results-directory TestResults \
  -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Exclude='[*]*.Migrations.*'
```

The report is `TestResults/<guid>/coverage.cobertura.xml` (git-ignored).

## EPCIS 2.0 export

`GET /api/workorders/{id}/epcis` returns one `EPCISDocument` (media type `application/ld+json`, `@context` `https://ref.gs1.org/standards/epcis/2.0.0/epcis-context.jsonld`, `schemaVersion` `2.0`) for a work order, or 404 when the work order does not exist or is deleted. It is a GET, so it needs no API key. Typed classes and `System.Text.Json` build the document (`Trackflow.Shared/DTOs/EpcisDtos.cs`, `EpcisExportService`).

**Events.** They are derived from the recorded state of the work order's serials and packing units each time the endpoint is called. There is no event store, so the output is the same for unchanged data and follows later changes: a work order reset removes the events, re-aggregation replaces the packing events. Soft-deleted serials and packing units are not exported. Events are ordered by time.

| Event | Type, action | bizStep, disposition | Content |
|---|---|---|---|
| Commissioning | `ObjectEvent`, `ADD` | `commissioning`, `active` | `epcList` of the serials printed at that time (one event per print call), `ilmd` with `cbvmda:lotNumber` and `cbvmda:itemExpirationDate` |
| Inspection | `ObjectEvent`, `OBSERVE` | `inspecting`, `conformant` (verified) or `non_conformant` (rejected) | `epcList`; one event per inspection call and outcome. A serial that was verified and later aggregated counts as verified. |
| Packing | `AggregationEvent`, `ADD` | `packing`, no disposition | one event per box (`parentID` = box SSCC, `childEPCs` = its serials) and per pallet (`parentID` = pallet SSCC, `childEPCs` = its box SSCCs) |

CBV 2.0 defines no disposition for packing and calls omitting `disposition` generally preferable to `in_progress`, so packing events carry none. Event IDs are omitted: CBV 2.0 allows a `urn:uuid:` event ID only as a version 1 or 4 UUID (a deterministic ID derived from the data would not be one), and the other allowed form, the EPCIS Event Hash ID, needs a full canonicalisation that is not implemented.

**Identifiers.** GS1 Digital Link URIs in the canonical form, not `urn:epc:id:` URNs, because a URN needs the length of the GS1 company prefix and this system does not know it: serialised item `https://id.gs1.org/01/{gtin14}/21/{serial}`, logistic unit `https://id.gs1.org/00/{sscc}`, location `https://id.gs1.org/414/{gln}`. Serials are encoded as a path segment (everything except letters, digits and `-._~` is percent-encoded, which covers the GS1 82-character set; the serials this system generates are digits only).

**Where.** Every event carries `readPoint` and `bizLocation` taken from the customer's GLN. This is a simplification: the brand owner's GLN stands in for the production site, which the data model does not record.

**When.** The data model had no per-step times, so `SerialNumber` has two nullable UTC columns, `PrintedAt` and `InspectedAt` (millisecond precision). The printer stamps `PrintedAt`; the camera stamps `InspectedAt` (verify, reject and manual retry). One batch call uses a single timestamp for all serials it processes, so they form one event; the timestamp is taken when the batch starts. A reset, or a re-aggregation that sends serials back to `Generated`, clears both. Packing time is the packing unit's creation time; a pallet is never dated earlier than its boxes. A manually retried serial shows only its latest inspection (the earlier rejection is overwritten). `eventTimeZoneOffset` is always `+00:00`. `creationDate` of the document is the time of the newest event (the work order's creation time when there are no events), not the request time, so that the output stays deterministic.

The migration `AddSerialStepTimestamps` backfills rows that existed before the columns: `PrintedAt` for every serial that is printed or later and `InspectedAt` for verified, rejected and aggregated serials, both from `COALESCE(UpdatedAt, CreatedAt)`. **These times are approximations**: they are the last time the row was written, not the time of the step, so a serial that passed several steps gets the same time for each. A serial in a status that implies a step but has no timestamp is left out of the export.

**Validating it.** `scripts/epcis-validate.sh [api-base-url] [work-order-id]` fetches the export of a running API (the most recent work order when no id is given) and validates it against the official EPCIS 2.0 JSON schema (`https://ref.gs1.org/standards/epcis/epcis-json-schema.json`, JSON Schema draft-07). The schema is downloaded at run time inside a throwaway container pinned to a `python:3.12-slim` digest with `jsonschema==4.23.0` and is not stored in this repository. It exits non-zero and prints the violations when the document is invalid; `--file <path>` validates a local file. Needs `curl`, `jq` and Docker.

```bash
scripts/demo.sh && scripts/epcis-validate.sh
```

This is a validation against the JSON schema only. The document was not checked against the SHACL shapes, the CBV rules beyond the vocabulary values above, or any GS1 conformance test, and the project is not certified.

## Configuration

Nothing secret is stored in the repository. The API reads its connection string from the `ConnectionStrings__DefaultConnection` environment variable, which Docker Compose builds from `.env`. To run the API outside Docker, set that variable or use `dotnet user-secrets`.

### Authentication

Every endpoint that writes (POST, PUT, PATCH, DELETE) requires an API key in the `X-Api-Key` header. It is a standard ASP.NET Core authentication scheme (`ApiKey`) plus a fallback authorization policy, so a new write endpoint is protected by default. A missing or wrong key answers `401` with a generic `application/problem+json` body and `WWW-Authenticate: ApiKey`. The key is compared in constant time and never logged.

Open without a key: all GET endpoints (lists, details, DataMatrix image, ZPL labels, work order status), `/health*` and `/api/health*`, Swagger, and `POST /api/gs1/parse` (pure computation, writes nothing). Note that the simulation steps that change state (PLC start/stop, print, verify, aggregate, reset) are writes and need the key.

The key comes from the `Auth__ApiKey` environment variable (configuration `Auth:ApiKey`). With Docker Compose set `TRACKFLOW_API_KEY` in `.env` or in the shell:

```bash
export TRACKFLOW_API_KEY=$(openssl rand -hex 32)
docker compose up -d
curl -X POST http://localhost:5101/api/customers -H "X-Api-Key: $TRACKFLOW_API_KEY" -H 'Content-Type: application/json' -d '{...}'
scripts/demo.sh            # reads TRACKFLOW_API_KEY, as do scripts/race-check.sh and the Windows client
```

Without a key the behaviour depends on the environment: in `Development` (what `docker compose up` uses) authentication is switched off, all endpoints work without a header and the API logs a warning at startup; in any other environment the API refuses to start. A key that is configured is enforced in every environment, Development included. In Swagger UI use the "Authorize" button to enter the key.

## Limitations

- Printer, camera and PLC are simulations; line state is kept in memory and is lost on restart.
- Authentication is one shared API key for all write endpoints: no users, no roles, no per-client keys, no key rotation without a restart, no rate limiting, and reads are open. It is demo-grade protection, not an identity system. The key travels in a header, so use HTTPS when the API is reachable beyond localhost (the compose stack serves plain HTTP). There is no multi-tenancy.
- Deleting is a soft delete: rows get `IsDeleted` / `DeletedAt` and disappear from the API, but stay in the database. There is no endpoint to list or restore them and no audit trail of who deleted what.
- Parent/child integrity under soft delete is protected by a lock on the parent row (customer, product, work order), so concurrent delete and create requests cannot leave a live child under a deleted parent. The other half of the database's old guarantees is unchanged: status updates from print, verify and the PLC simulation are not serialized against a delete and may touch a row that was just deleted.
- SSCC serial references are reserved from a counter per company prefix (7 digits, taken from the customer GLN), so concurrent aggregations never collide, but the numbering has gaps (a block is reserved per request, and references of soft-deleted packing units are never reused). A prefix has 999,999,999 references; when they run out the request is rejected with a validation error. Customers whose GLNs share a prefix share the counter.
- Work order status changes are validated only for being a defined status (`Created`, `InProgress`, `Completed`, `Cancelled`); there are no transition rules, and the PLC start refuses only `Completed` and `Cancelled` work orders. The PLC stop does not change the work order status (there is no paused status).
- The EPCIS export is derived from state at request time: no event store, no capture interface (`POST /events`), no query interface, no history (a manually retried serial shows only its last inspection, a reset erases the events), no sensor, transformation, association or transaction events, no shipping or receiving events. All events use one location (the customer's GLN) as a simplification. Timestamps backfilled by the migration are approximations. Validated against the JSON schema only, not against the SHACL shapes, and not certified.
- Migrations are applied automatically at startup, which suits a demo but not a production deployment.

## License

[MIT](LICENSE)
