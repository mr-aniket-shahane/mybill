# MyBill Project Status

## Repository Audit - Complete

- Baseline solution builds after stopping locked local processes.
- Critical security finding: MongoDB and JWT secrets were present in source configuration and have been removed.
- Remaining core implementation is substantial; this foundation now has tenant-scoped CRUD, JWT login, demo seeding, posting, stock, trial balance and audit endpoints.

## Phase B - In Progress

Completed:
- MongoDB connection and JWT key startup validation
- Development-only demo password seeding through configuration
- Tenant-scoped compound index policy
- Atomic tenant/document sequence support
- Tenant switching endpoint validates active tenants
- Login audit event
- Idempotency guard for document posting
- Insufficient-stock posting guard
- Decimal GST, discount and balanced-journal helpers
- Initial unit tests
 - Database-aware `/api/health`
 - Removal of hardcoded dashboard financial values
 - Deployment and environment-secret guidance

Outstanding:
- Complete transactional posting and reversal
- Complete role-specific authorization policies
- Complete API-backed Blazor CRUD/UI
- Complete purchase, vouchers, returns and reports
- Integration and tenant-isolation tests

## Verification

- Final solution build: succeeded, 0 errors.
- Unit tests: 4 passed, 0 failed.
- Package security warnings remain: Microsoft.OpenApi, SharpCompress, Snappier and Microsoft.Extensions.Identity.Core advisories.
- API startup still requires external MongoDB connection, JWT key and development password for first seed.

## Exact Next Action

Implement transactional, idempotent inventory and accounting posting with integration tests against an isolated MongoDB replica set before exposing a posting action in the UI.

## UI flow update

- Added interactive sign-in, company selection and sign-out, plus create/edit forms for accounts, parties and items.
- Added draft quotation, sales invoice and purchase bill entry; read-only stock ledger, trial balance, tenant and audit views; and live record counts.
- Browser smoke test against an isolated in-memory test API covered sign-in, company selection, navigation, party and item creation, and draft creation. This did not test MongoDB or the actual API.
- Release solution build succeeded; 6 unit tests passed. Dependency vulnerability and analyzer warnings remain.
- Pending: MongoDB-backed end-to-end testing and tenant-isolation tests; complete master fields, server-side pagination, user management, safe stock/accounting posting and reversals, payments, conversions, returns, reports and exports.
- The UI does not yet support posting, conversion or payments and Phase 1 is not complete. The existing posting API is not transaction-safe; do not use it for production accounting.
- Changed in this update: Blazor project setup, session service, layout, pages and styles; API validation and audit scoping; session tests; README and this status file.

## Identity management follow-up

- GlobalAdmin can create a company from the Tenants screen and refresh the company selector. Default accounts for new companies are seeded on the next API startup.
- Email password resets and SMTP delivery remain unimplemented.
- Requested scope: administrators create staff and party accounts; GlobalAdmin creates companies; party users may access company-wide party records and company documents. SMTP should be configurable; a free provider may impose quotas.
- Added company user creation, activation/deactivation and administrator password reset, plus self-service password change. GlobalAdmin and TenantAdmin can manage company users, but not GlobalAdmin accounts.
- Added a separate, read-only Party role for company-wide party and document access. All authenticated requests now check the current user, role, tenant and security stamp; password and status changes invalidate existing tokens. Tenant suspension is checked on tenant-scoped requests. Existing tokens issued before this change require a new sign-in.
- Release build and 10 unit tests passed; the new checks cover session mismatch/revocation logic and the party UI write flag, not actual HTTP authorization or MongoDB. Docker's daemon and a local MongoDB server were unavailable, so user creation, password changes, tenant isolation and party permissions have not been tested end-to-end.
- Next action: run isolated MongoDB-backed authorization and lifecycle tests; implement secure email reset tokens, SMTP delivery, login abuse protection and granular staff policies. Then implement and test the remaining transactional accounting, inventory and reporting workflows.
- Phase 1 remains incomplete and must not be marked closed or used for production accounting.
