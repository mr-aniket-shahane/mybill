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

## Sign in and enter data
- Email: `admin@mybill.local`
- Password: the existing seeded password, or the value of `MyBill:DevelopmentAdminPassword` when the account is first seeded
- Role: `GlobalAdmin`

Seed creates JEC (Jyoti Electric Centre), ECO (Eco Electric Co), and standard chart-of-account ledgers for each tenant. Change the demo password and JWT signing key before exposing the service.

## Configuration
Configure `MongoDbSettings:ConnectionString`, `JwtSettings:Key` (at least 64 bytes), and `MyBill:DevelopmentAdminPassword` (needed for the first admin seed) in API User Secrets for development or environment variables outside source control. Configure `ApiBaseUrl` in Blazor appsettings. Rotate any credentials previously present in source control; removing them from the current file does not revoke them. Production must use HTTPS, a secret store/environment variables, a strong random JWT key, restricted CORS, and MongoDB credentials/TLS.

Start the API and Blazor applications, sign in, and select JEC or ECO. Use Parties, Items, or Chart of Accounts to add or edit records; use Documents to create drafts. The UI session is held in the server circuit, so refreshing the browser requires signing in again. Lists currently show at most 500 records. Document posting, conversion and payments are not available in the UI.

GlobalAdmin can create a company under **Tenants**, then select **Refresh companies** in the top bar. The standard accounts for a newly created company are currently seeded on the next API startup. Creating a company or party does not automatically create a sign-in.

To create a sign-in, select the company and open **Users** as GlobalAdmin or TenantAdmin. Enter the person's name, email, role and an initial password of 12 to 256 characters. For a customer or supplier, create the party first and select it for the party sign-in. Party users can view all parties and documents in their own company, but cannot modify them or access staff endpoints. Administrators can activate/deactivate company users or reset their passwords; share passwords securely. Signed-in users can change their own password using the top-bar link and must then sign in again.

Email-based password recovery, login rate limiting and granular staff permissions are not implemented. User management and authorization changes have not yet been integration-tested against MongoDB and must not be considered production-ready.

### Reset the development admin password

Changing the seed password does not update an existing account. For a **development database only**, run this in an interactive PowerShell terminal from the repository root:

```powershell
dotnet run --project .\src\MyBill.Api -- --reset-development-admin
```

Confirm the displayed database name, then enter and confirm a new password of at least 12 characters. Input is not displayed. Sign in as `admin@mybill.local` with that password. The command uses the configured MongoDB connection and requires the Development environment and an existing active seeded GlobalAdmin; it does not create an account. Do not point it at a shared or production database. The reset invalidates existing sessions when using the updated API.

## API surface
- `POST /api/auth/login`
- `POST /api/auth/change-password` (authenticated users)
- `GET/POST /api/tenants`, `PATCH /api/tenants/{id}/status`, `POST /api/tenants/switch` (GlobalAdmin)
- `GET/POST /api/users`, `PUT /api/users/{id}/status`, `PUT /api/users/{id}/password` (GlobalAdmin or TenantAdmin)
- Tenant CRUD: `/api/accounts`, `/api/parties`, `/api/items`, `/api/documents`
- `POST /api/documents/{id}/post`
- `GET /api/stock`, `/api/journals`, `/api/reports/trial-balance`, `/api/audit`
- `GET /api/health`

Send `Authorization: Bearer <token>`. For GlobalAdmin tenant-scoped operations send `X-Tenant-Id: <tenant mongo id>`. Standard users are always bound to their signed tenant claim; a mismatched header returns 403. GlobalAdmin can list companies; audit records remain scoped to the selected company. Tokens issued before the identity update must be replaced by signing in again.

## Phase 1 implementation notes / hardening backlog
This is an incomplete foundation, not a production-certified ERP. The existing posting endpoint is non-transactional and must not be used for production accounting. Before production use, implement transactional and idempotent posting, reversal workflows, purchase and voucher workflows, stock valuation, complete GST rules, period locking, granular authorization, user management, complete reports, and integration/security tests. The UI currently supports master data, draft documents and a few read-only views; it does not provide complete billing or accounting workflows.

## Index policy
Every tenant-owned collection receives a compound `{ TenantId: 1, CreatedAtUtc: 1 }` index. Tenant repositories always combine `TenantId` and document ID in read/update/delete filters. Add workload-specific tenant-prefixed indexes as query patterns expand.
