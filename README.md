# Trackflow

A GS1 serialization and aggregation **simulation** built with .NET 10. It is a demo project: the printer, camera and PLC are software, and it is not a certified or production GS1 implementation.

**Live demo: https://trackflow.ahmetfarukalacam.com** (fictional sample data, reset every night; reading needs no key)

The demo opens on a sign-in page with a public demo account. It can also be browsed read-only without signing in:

![The sign-in page with the demo account shown beside the form](docs/panel-sign-in.png)

A completed work order, as the panel shows it:

![The web panel: a completed work order with its pallet, box and serial hierarchy and the SSCC label of pallet 1](docs/panel-work-order.png)

The demo also has a public operator account, so the workflow can be tried without the API key:

![The panel signed in as the demo operator: a work order in progress with Print all, Verify all and Aggregate enabled](docs/panel-operator.png)

## What it shows

Each point below is backed by code in this repository.

- **Serial numbers to pallets.** A work order generates a serial number and a GS1 element string per unit, simulates printing and camera verification, and aggregates verified units into boxes and pallets with SSCCs (`Trackflow.Application`).
- **SSCC allocation under concurrency.** References come from a counter per company prefix; `scripts/race-check.sh` fires deletes, creates, duplicates and aggregations at the same moment against a running stack and checks the database for orphans, duplicate values and colliding SSCCs.
- **One error contract.** Every error is RFC 7807 `application/problem+json`, with status codes that follow the failure (`400`, `404`, `409`); see [Errors](#errors).
- **Typed JSON and OpenAPI 3.1.** Enums are strings, expiry is a date, instants carry `+00:00`, required request fields are enforced, and the generated OpenAPI 3.1 document is pinned by tests.
- **Request cancellation.** A client that disconnects cancels the work down to the database call, and a cancelled write leaves nothing partial.
- **EPCIS 2.0 export** of a work order (commissioning, inspection and packing events), checked against the EPCIS JSON schema by `scripts/epcis-validate.sh`.
- **A Blazor WebAssembly panel** (`Trackflow.Web`), served by the API at `/`: work order hierarchy, DataMatrix and logistic labels drawn in the browser, trace by SSCC or serial number, products and customers. It reads without a key; on the demo a visitor can also sign in as the demo operator and run the workflow (see [Demo operator sign-in](#demo-operator-sign-in)), everything else stays locked.
- **1,311 tests** (xUnit, bUnit for the panel) that run the real HTTP pipeline on in-memory SQLite.

The work order list holds about five weeks of sample history: totals over all work orders, a status filter, a text filter over lot, product and customer, sortable columns, and the filter and sort kept in the address:

![The work order list: totals, filters and 41 work orders in different states](docs/panel-work-orders.png)

A serial number selected in the panel, with its DataMatrix symbol and element string:

![A serial number in the panel: GS1 DataMatrix, element string and application identifiers](docs/panel-serial.png)

The trace screen finds a code across all work orders:

![A trace result: work order, product, customer and the chain from pallet to unit](docs/panel-trace.png)

## Run it locally

Needs the .NET 10 SDK. This runs the API and the panel on SQLite with sample data and no API key (Development environment):

```bash
git clone https://github.com/faraday208/trackflow-gs1-serialization.git && cd trackflow-gs1-serialization
export Database__Provider=Sqlite ConnectionStrings__DefaultConnection="Data Source=trackflow.db" Demo__Enabled=true
dotnet run --project Trackflow.API --launch-profile http
```

Then open http://localhost:5101 (the panel; the API docs are at `/swagger`). For the SQL Server stack with Docker Compose see [Running it](#running-it).

The terminal walkthrough `scripts/demo.sh` runs the same flow through the API (customer, product, work order, print, verify, aggregate, DataMatrix, ZPL, EPCIS):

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
Trackflow.Infrastructure  EF Core DbContext, entity configurations, migrations (SQL Server; the live demo uses SQLite)
Trackflow.Shared          DTOs and enums shared by the API, the web panel and the client
Trackflow.Web             Blazor WebAssembly panel (work orders, trace, products, customers), served by the API at `/`
Trackflow.API             ASP.NET Core Web API, hosts the panel, OpenAPI document + Swagger UI, health checks
Trackflow.Client          Windows Forms operator client; kept working against the API but frozen, the web panel is the main interface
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
| Web panel | http://localhost:5101 |
| Swagger UI | http://localhost:5101/swagger |
| Health | http://localhost:5101/health (also `/health/ready` and `/health/live`) |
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

`scripts/race-check.sh` is the concurrency proof: against the running stack it fires deletes and creates of parent and child at the same moment (checking SQL Server, or the SQLite file of the demo stack with `-d sqlite`, for orphans: live rows under soft-deleted parents), simultaneous creates with the same GLN or GTIN (exactly one wins, the other gets 409), and simultaneous aggregations of several work orders of one company (no duplicate SSCC). It exits non-zero on any integrity violation, 5xx or unexpected answer.

Or explore the endpoints in Swagger UI (the page at `/swagger` renders the OpenAPI document that ASP.NET Core generates at `/swagger/v1/swagger.json`, so generated clients and other tools can read the same file):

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

# set the work order status by name (a JSON string; a number is rejected with 400)
curl -X PUT $API/api/workorders/<workOrderId>/status -H 'Content-Type: application/json' -d '"Cancelled"'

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

# one box or pallet (children or serials) and its GS1-128 barcode (AI 00 + SSCC) as SVG
curl $API/api/packing-units/<packingUnitId>
curl $API/api/packing-units/<packingUnitId>/barcode.svg -o sscc.svg

# deployment info: version, demo mode, next demo reset, whether writes need a key
curl $API/api/meta

# where is a code? an SSCC, a serial number or a GS1 element string (url-encode the brackets);
# the answer is the chain work order -> product -> customer -> pallet -> box -> unit for every match
curl "$API/api/trace?code=<sscc-or-serial>"
curl "$API/api/trace?code=%2801%2904006381333931%2821%290000000001"

# parse a GS1 element string (bracketed form; raw scanner data with ]d2 and GS works too)
curl -X POST $API/api/gs1/parse -H 'Content-Type: application/json' \
  -d '{"data":"(01)04006381333931(21)0000000001(17)280630(10)LOT2026A"}'
```

### JSON format

- **Enums are strings** with the member names as declared: work order `status` is `Created`, `InProgress`, `Completed` or `Cancelled`, serial number `status` is `Generated`, `Printed`, `Verified`, `Rejected` or `Aggregated`, packing unit `type` is `Box` or `Pallet`. A number is rejected with `400`.
- **Timestamps** (`createdAt`, `printedAt`, `startedAt`, `stoppedAt`, health `timestamp`) are UTC with an explicit offset: `"2026-12-21T18:09:04.5721811+00:00"`.
- **`expiryDate`** is a calendar date, `"2028-06-30"`, without time or time zone; a value with a time component is rejected with `400`.
- **Required fields.** A request body must contain every field that has no documented default; leaving one out, or sending `null`, answers `400` and `errors` has one entry per field (`"ExpiryDate": ["The ExpiryDate field is required."]`). Optional: `description` of customers, and `serialStart` (default `1`), `boxCapacity` (`10`) and `palletCapacity` (`10`) of a work order. The OpenAPI document lists the same `required` and `default` for every request schema.

```json
{ "id": "...", "lotNumber": "LOT2026A", "expiryDate": "2028-06-30", "status": "InProgress", "createdAt": "2026-12-21T18:09:04.5721811+00:00" }
```

### Windows client

The operator client is a Windows Forms application and needs Windows with the .NET 10 SDK:

```bash
dotnet run --project Trackflow.Client
```

It connects to `http://localhost:5101` by default. If the API is protected, set `TRACKFLOW_API_KEY` before starting the client; it is sent as the `X-Api-Key` header with every request. When the API answers an error, the client shows the server's own message (the `detail` of the problem details and, for a validation error, one line per field in `errors`) instead of a bare HTTP status; an answer that is not problem details falls back to the status code. The Settings page checks the API at `/health`.

### Tests

```bash
dotnet test Trackflow.Tests/Trackflow.Tests.csproj
```

The API tests (authentication and every controller) run the real HTTP pipeline on SQLite in memory, so they need no SQL Server. The tests cover the check digit calculation against known GTINs, element string format, SSCC generation, work order validation, serial range overlap, aggregation, DataMatrix encoding (including a decode round trip), element string parsing and ZPL label generation. The printer and camera simulations fail units at random and the random source is not injectable, so their tests assert the invariants that hold for every outcome (status matches the reported result, counts add up) and use tampered barcodes and the manual retry for the deterministic paths.

Measured on 2026-12-22 with `dotnet test -c Release --collect:"XPlat Code Coverage"` (995 tests, Cobertura report, lines and branches summed per assembly). Without EF Core migrations and compiler-generated code (the OpenAPI XML-comment support and regular expression sources) line coverage is 98.8% and branch coverage 94.6% across the five server assemblies; per assembly:

| Assembly | Lines | Branches |
|---|---|---|
| Trackflow.Application | 99.4% | 98.4% |
| Trackflow.Shared | 100% | 95.2% |
| Trackflow.Infrastructure | 98.3% | 81.0% |
| Trackflow.API | 97.7% | 92.2% |
| Trackflow.Domain | 96.3% | no branches |
| Trackflow.Web (Blazor panel) | 73.8% | 70.7% |

The panel figure is low on purpose to report: bUnit renders the tree, the record and trace components and the model classes, but the page components, the label components and the layout are only exercised in a browser (checked by hand in headless Chrome, not by tests). Counting everything, including generated code, the five server assemblies are at 96.3% lines and 87.4% branches. The figures move by a few tenths between runs because the simulated printer and camera fail at random. The remaining lines are SQL Server only code (the startup migration and the demo reset on SQL Server), one private defensive guard and a few unreachable branches. The Windows Forms client (`Trackflow.Client`) is not covered. Most tests use SQLite in memory as a stand-in for SQL Server; the demo, rate limit, resource limit and SQLite concurrency tests host the API on a real SQLite file with real concurrent requests (duplicate values, parent locks, SSCC allocation, a write lock held by another process). Locking and deadlock behaviour on SQL Server is not measured by the tests (see `scripts/race-check.sh`). To reproduce the measurement:

```bash
dotnet test Trackflow.Tests/Trackflow.Tests.csproj --collect:"XPlat Code Coverage" --results-directory TestResults \
  -- DataCollectionRunSettings.DataCollectors.DataCollector.Configuration.Exclude='[*]*.Migrations.*'
```

The report is `TestResults/<guid>/coverage.cobertura.xml` (git-ignored).

## Live demo

A public instance of the demo runs at https://trackflow.ahmetfarukalacam.com. The root address serves the web panel (the Swagger UI is at `/swagger`). Everything that only reads (GET) works without a key; to create, change or delete data click **Authorize** and enter the demo API key: `demo-ab4179597d26d177e9b2cc36`. The key is published here on purpose: the instance is a shared sandbox whose data is thrown away every day, and the limits below protect it, not the key.

It is the same code as the default stack, with a few switches (the sections below are the details):

- **Database:** SQLite instead of SQL Server, because SQL Server does not run on the small ARM64 server that hosts it.
- **Sample data:** three invented manufacturers, 14 products (generic substance names, no brands) and 41 work orders spread over the last five weeks, 6,752 serial numbers in all. Most are finished and aggregated (some with units that stayed rejected); a few are on the line (printed and not yet verified, verified and not yet packed, partly packed with loose boxes, with rejected units waiting), three are not started and one is cancelled. One small finished work order (25 units, 3 boxes, 2 pallets) and a fresh one next to it are what the panel opens with. Everything is fictional and written deterministically: the same data after every reset, only the dates move (they are counted back from the moment of the reset). The GLNs, GTINs and SSCCs are valid GS1 numbers built with the project's own check digit code, on company prefixes that are not issued to ordinary companies: `0614141` (the example prefix of the GS1 General Specifications) and `9501101` and `9521234` (in the 950 and 952 ranges that GS1 reserves for GS1 Global Office). That these are unassigned was not checked against a GS1 registry. The rows are written in batches, not through the simulated printer and camera, and `DemoSeedDataTests` holds them to the rules of the services (unique serial per GTIN, unique SSCCs with the counters standing above them, capacities, status consistency) and runs the real aggregation on top.
- **Daily reset:** at 03:00 UTC the database is recreated and the sample data is created again. Everything visitors added is gone, and so are the ids of the sample data. The new database is built beside the old one and swapped in with one rename, so a failed reset leaves the old data in place. While it is swapped in (well under a second, plus the time running requests need to finish) requests get `503` with `Retry-After`, never a `500`. The simulated line state (PLC start and stop) is held in memory and is not part of the database.
- **Limits** (the values of `docker-compose.demo.yml`; all configurable): 300 requests and 30 write requests (everything except GET, HEAD, OPTIONS) per client address and minute, answered with `429` (`application/problem+json`, `Retry-After`); health endpoints are exempt. A work order has at most 200 units, at most 60 work orders exist at a time (the sample data uses 41), at most 10,000 serial numbers are stored (deleted ones count: they stay in the database; the sample data uses about 6,750), a request body is at most 64 KB (`413` above that). A limit hit by a work order request answers `409` with the reason.

### Demo operator sign-in

A visitor can sign in to the panel as a demo operator, without the API key. The account exists only when `Demo:Enabled` is true and `Demo:Operator:Email` and `Demo:Operator:Password` are both set (the demo compose file sets them from `DEMO_OPERATOR_EMAIL` and `DEMO_OPERATOR_PASSWORD`, default `operator@trackflow.example` and `user1234`). Otherwise `/api/auth/*` answers `404` and `/api/meta` reports `signIn.available=false`. The credential is **public on purpose**: the sign-in page shows it with a "Fill in" button, because the instance is a shared sandbox that is reset every night. On such a deployment the panel opens on the sign-in page; **Browse without signing in** opens the featured work order read-only instead, and the panel remembers the choice for the browser tab. Direct links to a work order, the trace and the lists stay open to everyone, and without the demo operator account the panel opens on the featured work order as before.

What a signed-in operator can do, besides everything a visitor can read: create a work order (`POST /api/workorders`), print (`.../print`, `.../print/{count}`), verify (`.../verify`, `verify-single`, `retry-verify`) and pack (`.../aggregate`, `.../boxes`, `.../pallets`). Everything else (customers and products, PLC, status changes, deleting, resetting) still needs the API key and answers `403` to the operator. The existing limits (quantity, work order and serial caps, request body size, write rate limit) apply to the operator as they do to a key holder; sign-in attempts have their own limit (`RateLimit:LoginLimit`, 10 per client address and window).

How it works: `POST /api/auth/login` answers `204` and sets the `trackflow.session` cookie (HttpOnly, SameSite=Strict, `Secure` when the request is HTTPS, 8 hours, fixed). `GET /api/auth/session` tells who is signed in and `POST /api/auth/logout` ends the session on the server. A request that is authenticated by the cookie and is not a GET must carry `X-Trackflow-Panel: 1` (a cross-site request cannot add it), otherwise it answers `403`. Requests with the API key are unaffected. Sessions and the cookie keys are held in memory, so a restart signs everybody out; there is no volume for them. With the demo disabled, or without the operator settings, nothing changes.

### Running the demo stack

```bash
export TRACKFLOW_API_KEY=demo-ab4179597d26d177e9b2cc36
docker compose -f docker-compose.demo.yml up -d --build
```

One `api` container, the SQLite file on the named volume `demodata` (`/data/trackflow.db`), `ASPNETCORE_ENVIRONMENT=Production`, the host port bound to `127.0.0.1` only (default `5201`), `restart: unless-stopped`, a healthcheck on `/health/ready`, a memory limit and rotated logs. The container runs as the non-root `app` user (UID 1654) with a read-only root file system. HTTPS comes from a reverse proxy or a Cloudflare Tunnel in front of it (for example cloudflared forwarding to `http://127.0.0.1:5201`). The compose file refuses to start without `TRACKFLOW_API_KEY`. The image builds for `linux/amd64` and `linux/arm64` (`docker buildx build --platform linux/arm64 -f Trackflow.API/Dockerfile .`): the build stage runs on the build machine and the published output is architecture independent apart from the native SQLite libraries, which ship for both.

| Variable | Default | Meaning |
|---|---|---|
| `TRACKFLOW_API_KEY` | none, required | API key of the write endpoints; the demo key published above |
| `DEMO_PORT` | `5201` | host port on `127.0.0.1` |
| `DEMO_ENABLED` | `true` | demo mode: sample data, daily reset, demo text in Swagger |
| `DEMO_RESET_HOUR_UTC` | `3` | UTC hour of the daily reset |
| `PROXY_TRUST_FORWARDED_HEADERS` | `true` | take the client address from the proxy headers (see below) |
| `PROXY_FORWARDED_FOR_HEADER` | `X-Forwarded-For` | header with the client address; `CF-Connecting-IP` also works behind Cloudflare |
| `RATE_LIMIT_ENABLED` | `true` | per-client-address rate limits |
| `RATE_LIMIT_PERMITS` / `RATE_LIMIT_WRITES` / `RATE_LIMIT_WINDOW_SECONDS` | `300` / `30` / `60` | requests, write requests and window |
| `RATE_LIMIT_LOGINS` | `10` | sign-in attempts per client address and window |
| `DEMO_OPERATOR_EMAIL` / `DEMO_OPERATOR_PASSWORD` | `operator@trackflow.example` / `user1234` | demo operator sign-in; public on purpose; leave either empty to switch it off |
| `LIMIT_MAX_QUANTITY` | `200` | largest work order quantity (the built-in maximum of 10,000 always applies) |
| `LIMIT_MAX_LIVE_WORK_ORDERS` | `60` | largest number of work orders that are not deleted |
| `LIMIT_MAX_STORED_SERIALS` | `10000` | largest number of stored serial numbers, deleted ones included |
| `LIMIT_MAX_BODY_BYTES` | `65536` | largest request body |
| `DEMO_MEMORY_LIMIT` | `512m` | container memory limit |

**Client address behind the tunnel.** The rate limits are per client address, so the API must know it. With `Proxy:TrustForwardedHeaders=true` it uses the forwarded header, but only on requests whose direct peer is a loopback or private address (the tunnel daemon on the same host, or the Docker bridge gateway when the port is published). It uses `X-Forwarded-For` with a forward limit of 1, which means the rightmost entry: Cloudflare appends the address it saw to whatever the client sent, so a value a client prepends is ignored. `CF-Connecting-IP`, which Cloudflare overwrites at its edge, can be selected instead. The trust is a matter of network position, not of the header: anything that can reach the port from a private address can pick its own client address, so the port must stay bound to `127.0.0.1` and only the tunnel may talk to it. Without the option the peer address is used, which behind a proxy puts all visitors in one bucket. IPv6 clients are counted per /64.

**What differs from the SQL Server stack.**

- Writes are serialized by SQLite (one writer at a time), and the parent locks of the services become a database-wide write lock (the SQLite driver takes the write lock when a transaction begins). That cannot deadlock and keeps the same integrity guarantees, but write throughput is lower. A write that cannot get the lock within `Database:SqliteBusyTimeoutSeconds` (5) answers `503` (plain writes) or, after the parent lock's retries, `409`; reads are never blocked (WAL mode).
- SQLite does not enforce the maximum lengths of text columns that SQL Server does; the request body limit bounds them in the demo. Text comparison is case sensitive (identifiers here are digits).
- The schema is created from the model on first start; EF migrations are not used, so a schema change needs a new database (the daily reset creates one anyway).
- `synchronous=NORMAL` in WAL mode cannot corrupt the database, but after a power loss the most recent transactions can be missing. The data is recreated every day.
- The SQLite file must be on a local file system (WAL does not work on network shares).

The same integrity checks as for SQL Server run against it: `scripts/race-check.sh -d sqlite -V <volume> -l <container> -u http://127.0.0.1:5201` (see the script header; the rate limit and the work order limits must be off or raised for a load of that size, for example `RATE_LIMIT_ENABLED=false DEMO_ENABLED=false`).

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

Settings use the usual ASP.NET Core configuration (environment variable `Section__Key`). Everything below is optional; the defaults leave the SQL Server behaviour unchanged.

| Key | Default | Meaning |
|---|---|---|
| `Database:Provider` | `SqlServer` | `SqlServer` or `Sqlite` (case-insensitive); anything else stops the start. The connection string stays `ConnectionStrings:DefaultConnection` (`Data Source=/data/trackflow.db` for SQLite) |
| `Database:SqliteBusyTimeoutSeconds` | `5` | SQLite: how long a writer waits for the write lock; also the command timeout |
| `Demo:Enabled` | `false` | demo mode: seeds sample data when the database has none, daily reset, demo text in Swagger |
| `Demo:ResetHourUtc` | `3` | UTC hour of the daily reset |
| `Demo:Operator:Email` / `Demo:Operator:Password` | unset | demo operator sign-in; available only with `Demo:Enabled` and both set. Not in `appsettings.json` |
| `Demo:AllowResetOnSqlServer` | `false` | the reset drops and recreates the database; on SQL Server it refuses to run unless this is `true` (set it only for a database that holds nothing but demo data) |
| `Demo:ResetDrainTimeoutSeconds` / `Demo:ResetRetryMinutes` | `30` / `15` | how long a reset waits for running requests; delay before a failed reset is tried again |
| `RateLimit:Enabled` | `false` | per-client-address rate limits |
| `RateLimit:PermitLimit` / `WriteLimit` / `WindowSeconds` | `300` / `30` / `60` | requests and write requests per address and window |
| `RateLimit:LoginLimit` | `10` | sign-in attempts per address and window (active when `RateLimit:Enabled`) |
| `Proxy:TrustForwardedHeaders` | `false` | use the forwarded client address, from loopback and private peers only |
| `Proxy:ForwardedForHeader` | `X-Forwarded-For` | header with the client address |
| `Limits:MaxWorkOrderQuantity` | unset | largest work order quantity (never above the built-in 10,000) |
| `Limits:MaxLiveWorkOrders` | unset | largest number of work orders that are not deleted |
| `Limits:MaxStoredSerialNumbers` | unset | largest number of stored serial numbers, deleted ones included |
| `Limits:MaxRequestBodyBytes` | unset (Kestrel default, about 30 MB) | largest request body; above it the answer is `413` |

The work order limits are checked inside the lock of the product row. On SQLite that transaction holds the single write lock, so the limit is exact; on SQL Server two requests for different products can pass the check at the same moment, so it can be exceeded by the number of simultaneous requests.

### Authentication

Every endpoint that writes (POST, PUT, PATCH, DELETE) requires an API key in the `X-Api-Key` header. It is a standard ASP.NET Core authentication scheme (`ApiKey`) plus a fallback authorization policy, so a new write endpoint is protected by default. A missing or wrong key answers `401` with a generic `application/problem+json` body and `WWW-Authenticate: ApiKey`. The key is compared in constant time and never logged.

Open without a key: all GET endpoints (lists, details, DataMatrix image, SSCC barcode image, ZPL labels, work order status, `/api/meta`), `/health*`, Swagger, and `POST /api/gs1/parse` (pure computation, writes nothing). Note that the simulation steps that change state (PLC start/stop, print, verify, aggregate, reset) are writes and need the key.

The key comes from the `Auth__ApiKey` environment variable (configuration `Auth:ApiKey`). With Docker Compose set `TRACKFLOW_API_KEY` in `.env` or in the shell:

```bash
export TRACKFLOW_API_KEY=$(openssl rand -hex 32)
docker compose up -d
curl -X POST http://localhost:5101/api/customers -H "X-Api-Key: $TRACKFLOW_API_KEY" -H 'Content-Type: application/json' -d '{...}'
scripts/demo.sh            # reads TRACKFLOW_API_KEY, as do scripts/race-check.sh and the Windows client
```

Without a key the behaviour depends on the environment: in `Development` (what `docker compose up` uses) authentication is switched off, all endpoints work without a header and the API logs a warning at startup; in any other environment the API refuses to start. A key that is configured is enforced in every environment, Development included. In Swagger UI use the "Authorize" button to enter the key.

### Errors

Every error response is RFC 7807 `application/problem+json` with `status`, `title` and a human-readable `detail`; the status code tells a client what to do:

| Status | Meaning | Examples |
|---|---|---|
| `400` | The request itself is invalid, or a resource named in the body does not exist | bad GTIN or GLN, quantity of 0, empty box, undefined status value, GS1 parse error, malformed JSON, a required field that is missing or `null`, `customerId` of a new product that does not exist |
| `401` | Missing or wrong API key | see Authentication |
| `404` | The resource addressed by the route does not exist (or is deleted) | every `{id}` endpoint, including print, verify, aggregate, boxes, pallets, PLC and serialization status |
| `409` | The request is valid but conflicts with the current state | duplicate GLN or GTIN, deleting a customer that has products or a product that has work orders, changing the GTIN of a product that has work orders, starting production on a completed or cancelled work order, serials or boxes that are not eligible or already packed, a serial range that is taken, a concurrency conflict that ran out of retries |
| `413`, `429`, `503` | Body too large, rate limit, database busy | see Live demo and Limitations |

Unmatched routes, ids that are not GUIDs and `405` answer the same shape. A `500` carries no exception message. A request that the client abandons (the connection is closed before the answer is sent) is cancelled all the way down to the database: nothing of a cancelled write is stored, the server records it as status `499` and logs one Information line, not an error (whatever exception type the database driver raised for the cancelled command). Creating a box or a pallet answers `201` (without a `Location` header: there is no endpoint that returns a single packing unit); the other create endpoints answer `201` with a `Location`.

## Limitations

- Printer, camera and PLC are simulations; line state is kept in memory and is lost on restart.
- Authentication is one shared API key for all write endpoints: no users, no roles, no per-client keys, no key rotation without a restart, and reads are open. Rate limiting exists but is off by default and per client address only (see Live demo); the address is only as trustworthy as the proxy in front of the API, and a visitor with many addresses is not slowed down further. It is demo-grade protection, not an identity system. The key travels in a header, so use HTTPS when the API is reachable beyond localhost (the compose stack serves plain HTTP). There is no multi-tenancy.
- Deleting is a soft delete: rows get `IsDeleted` / `DeletedAt` and disappear from the API, but stay in the database. There is no endpoint to list or restore them and no audit trail of who deleted what.
- Parent/child integrity under soft delete is protected by a lock on the parent row (customer, product, work order), so concurrent delete and create requests cannot leave a live child under a deleted parent. The other half of the database's old guarantees is unchanged: status updates from print, verify and the PLC simulation are not serialized against a delete and may touch a row that was just deleted.
- SSCC serial references are reserved from a counter per company prefix (7 digits, taken from the customer GLN), so concurrent aggregations never collide, but the numbering has gaps (a block is reserved per request, and references of soft-deleted packing units are never reused). A prefix has 999,999,999 references; when they run out the request is rejected with `409`. Customers whose GLNs share a prefix share the counter.
- Work order status changes are validated only for being a defined status name (`Created`, `InProgress`, `Completed`, `Cancelled`; a number or an unknown name answers `400`); there are no transition rules, and the PLC start refuses only `Completed` and `Cancelled` work orders. The PLC stop does not change the work order status (there is no paused status).
- The EPCIS export is derived from state at request time: no event store, no capture interface (`POST /events`), no query interface, no history (a manually retried serial shows only its last inspection, a reset erases the events), no sensor, transformation, association or transaction events, no shipping or receiving events. All events use one location (the customer's GLN) as a simplification. Timestamps backfilled by the migration are approximations. Validated against the JSON schema only, not against the SHACL shapes, and not certified.
- Migrations are applied automatically at startup, which suits a demo but not a production deployment.
- The live demo runs on SQLite, not SQL Server (see Live demo for what differs): one writer at a time, no enforced text column lengths, case-sensitive text comparison, a schema created from the model instead of migrations, `synchronous=NORMAL`. The SQLite path was exercised with the same race check as SQL Server, but a load of that size is not a measure of what a busy site would need; a single SQLite file is not a production database for this system. The demo reset is atomic only for SQLite (new file swapped in); on SQL Server (opt-in) it drops and recreates the database in place.
- The demo limits bound the growth of the data but are not a security boundary: the demo key is public, all visitors share all data, and anyone can delete or change anything between two resets. The customer and product tables have no cap beyond the write rate limit.

## License

[MIT](LICENSE)
