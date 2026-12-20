# Changelog

All notable changes to this project are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/).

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
