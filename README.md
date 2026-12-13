# MyBill — Phase 1

Multi-tenant billing, inventory and double-entry accounting foundation for `mybill.jasptechpulse.com`.

## Projects
- `MyBill.Domain`: tenant-owned MongoDB document models and role constants.
- `MyBill.Application`: tenant context and API contracts.
- `MyBill.Infrastructure`: MongoDB store, tenant-scoped repository, indexes and seed data.
- `MyBill.Api`: JWT authentication, tenant enforcement, tenant governance, scoped CRUD, posting, stock ledger, trial balance and audit endpoints.
- `MyBill.Blazor`: responsive Material-inspired Blazor Server UI shell.

## Prerequisites
.NET 10 SDK and MongoDB 7+ (local service or Atlas). The package versions target .NET 10.

## Run locally
Terminal 1:
```bash
# from repository root
dotnet restore MyBill.slnx
dotnet build MyBill.slnx
dotnet run --project src/MyBill.Api/MyBill.Api.csproj --urls https://localhost:7101
```
Terminal 2:
```bash
dotnet run --project src/MyBill.Blazor/MyBill.Blazor.csproj --urls http://localhost:5201
```
Open `http://localhost:5201` and API Swagger at `https://localhost:7101/swagger`.

## Demo login
- Email: `admin@mybill.local`
- Password: `ChangeMe!2026`
- Role: `GlobalAdmin`

Seed creates JEC (Jyoti Electric Centre), ECO (Eco Electric Co), and standard chart-of-account ledgers for each tenant. Change the demo password and JWT signing key before exposing the service.

## Configuration
Edit `src/MyBill.Api/appsettings.json`: MongoDB connection, database name, JWT issuer/audience/key/expiry and allowed CORS origins. Configure `ApiBaseUrl` in Blazor appsettings. Production must use HTTPS, a secret store/environment variables, a strong random JWT key, restricted CORS, and MongoDB credentials/TLS.

## API surface
- `POST /api/auth/login`
- `GET/POST /api/tenants`, `PATCH /api/tenants/{id}/status`, `POST /api/tenants/switch` (GlobalAdmin)
- Tenant CRUD: `/api/accounts`, `/api/parties`, `/api/items`, `/api/documents`
- `POST /api/documents/{id}/post`
- `GET /api/stock`, `/api/journals`, `/api/reports/trial-balance`, `/api/audit`
- `GET /api/health`

Send `Authorization: Bearer <token>`. For GlobalAdmin tenant-scoped operations send `X-Tenant-Id: <tenant mongo id>`. Standard users are always bound to their signed tenant claim; a mismatched header returns 403. GlobalAdmin tenant list and cross-tenant audit are platform-level operations.

## Phase 1 implementation notes / hardening backlog
This is a runnable foundation and UI shell, not a production-certified ERP. The current posting endpoint demonstrates balanced sales invoice journals and immutable stock movements. Before production accounting use, implement transactional posting (MongoDB replica set transactions), idempotency keys/outbox, return/credit-note reversal postings, purchase bill and voucher posting workflows, COGS/inventory valuation postings, document-number sequence allocation, full GST place-of-supply/rounding rules, period locking, granular per-role authorization policies, refresh-token rotation/MFA/password reset, tenant-admin user provisioning, party/account ledger and P&L/balance-sheet report engines, immutable audit enforcement at the database boundary, and automated integration/security tests. The Blazor pages beyond the overview are intentional module placeholders awaiting API-backed forms and grids. Seeded GlobalAdmin password is demo-only.

## Index policy
Every tenant-owned collection receives a compound `{ TenantId: 1, CreatedAtUtc: 1 }` index. Tenant repositories always combine `TenantId` and document ID in read/update/delete filters. Add workload-specific tenant-prefixed indexes as query patterns expand.
