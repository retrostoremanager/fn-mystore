# fn-mystore — Azure Functions Backend

## Efficiency Rules (READ FIRST)

**These rules exist to prevent hitting spending caps. Follow them strictly.**

1. **Never run Glob, LS, or Find.** The full file map is below — use it.
2. **Read each file at most once per session.** If you've read it, you have the content — don't re-read it.
3. **For new features:** read only the interface file(s) for the domain you're touching, plus `Program.cs` to check DI registration. Do NOT read every existing service/repo "for context."
4. **For bug fixes:** read the diff (`gh pr diff N`) first. Only `Read` files that appear in the diff.
5. **Before your first tool call:** write a one-sentence plan stating which files you'll read and why. Commit to it.
6. **If the task requires >5 files read:** stop and reconsider — you're probably exploring instead of implementing.

## Complete File Map

Do not Glob or LS. Every file is listed here.

### MyStore.Functions/
- `Program.cs` — DI registration (always check here before adding new services)
- `Functions/AccountFunctions.cs` — login, register, email verification, password reset
- `Functions/BillingFunctions.cs` — Stripe webhooks, payment methods, trial status, subscription
- `Functions/CompanyProfileFunctions.cs` — company profile get/update, logo upload
- `Functions/CustomerFunctions.cs` — customer CRUD
- `Functions/GameFunctions.cs` — game search and catalog
- `Functions/HealthFunctions.cs` — health check endpoint
- `Functions/InventoryFunctions.cs` — inventory CRUD
- `Functions/PermissionFunctions.cs` — RBAC permission queries
- `Functions/RoleFunctions.cs` — role CRUD
- `Functions/SalesFunctions.cs` — sales transactions
- `Functions/StoreSalePriceFunctions.cs` — timer trigger (06:00 UTC) for the store-sale price aggregation sent to GameDB (RSM-2)
- `Functions/TrialConversionFunctions.cs` — timer trigger for trial-to-paid conversion
- `Functions/TrialNotificationFunctions.cs` — timer trigger for trial expiry emails
- `Functions/TrialSuspensionFunctions.cs` — timer trigger for suspending expired trials
- `Functions/UserFunctions.cs` — user management (invite, deactivate, roles)
- `Helpers/CompanyHelper.cs` — `GetCompanyIdRequired(req)` multi-tenant extraction
- `Middleware/CorsMiddleware.cs`, `JwtAuthenticationMiddleware.cs`, `CompanyAccessMiddleware.cs`, `RbacMiddleware.cs` — request pipeline
- `Attributes/RequirePermissionAttribute.cs` — RBAC decoration
- `Services/LogoStorageService.cs` — Azure Blob logo storage

### MyStore.Services/
Interfaces: `ICompanyService`, `ICustomerService`, `IEmailService`, `IGameService`, `IIgdbService`, `IInventoryService`, `IPaymentService`, `IPermissionService`, `ISalesService`, `ISubscriptionChangeService`, `ISubscriptionService`, `ITrialConversionService`, `ITrialSuspensionService`, `IUserService`

Implementations: matching `*Service.cs` files for each interface above, plus:
- `StripeOptions.cs` — Stripe config (SecretKey, WebhookSecret, PriceId*)
- `StripeErrorMapper.cs` — maps Stripe exceptions to user-friendly messages
- `IStoreSalePriceService.cs` / `StoreSalePriceService.cs` — aggregates store sale prices across companies, stores them in `store_sale_price_aggregate`, sends them to GameDB and withdraws rows that no longer qualify
- `StoreSalePriceOptions.cs` — GameDB store-sale config (`GameDbStoreSales__BaseUrl`, `__FunctionKey`, `__MinSampleSize`, `__MinDistinctStores`, `__WindowDays`); `__MinDistinctStores` has a hard floor of 3 (`MinDistinctStoresFloor`)

**Cross-tenant read:** `StoreSalePriceFunctions` / `StoreSalePriceService` is the one intended cross-tenant read. It lists company ids with `ICompanyRepository.GetAllIdsAsync()` (plain connection; `company` is not a tenant table), then reads each company's sales through its own `TenantConnection` in `StoreSalePriceRepository.GetSaleSamplesAsync`. Only anonymous figures (GameDB id, bucket flags, price) leave each read; distinct stores are counted by loop index, and company ids never reach the aggregates, payload or logs. No bypass role, extra connection string or `SECURITY DEFINER` function is used.

### MyStore.Repositories/
Interfaces: `ICompanyRepository`, `ICustomerRepository`, `IGameRepository`, `IInventoryRepository`, `ILocationRepository`, `IPaymentRepository`, `IRoleRepository`, `ISalesRepository`, `ISubscriptionRepository`, `IUserRepository`

Implementations: matching `*Repository.cs` for each above. All use Dapper + NpgsqlConnection. Connection string from env `ConnectionStrings__DefaultConnection`.
- `IStoreSalePriceRepository.cs` / `StoreSalePriceRepository.cs` — per-company sale samples (via `TenantConnection`) and `store_sale_price_aggregate` read/upsert/delete (plain connection; not a tenant table)

### MyStore.Models/
- `ApiResponse.cs` — `ApiResponse<T>` wrapper with `SuccessResponse(data)` / `ErrorResponse(msg)`
- `Company.cs` — Company, TrialStatusResponse, CompanyProfile, TrialConversionCandidate, SubscriptionStatusResponse
- `Customer.cs`, `Game.cs`, `InventoryItem.cs`, `PaymentMethod.cs`, `Role.cs`, `Sale.cs`, `Subscription.cs`, `SubscriptionChangeModels.cs`, `User.cs`
- `StoreSalePrice.cs` — StoreSaleSample (anonymous, no company id), StoreSalePriceAggregate, StoreSalePriceRunResult

### MyStore.Tests/
- `Functions/` — BillingFunctionsTests, AccountFunctionsTests, StoreSalePriceFunctionsTests, TrialConversionFunctionsTests, TrialNotificationFunctionsTests
- `Services/` — CompanyServiceTests, InventoryServiceTests, StoreSalePriceServiceTests, StripeErrorMapperTests, SubscriptionServiceTests, TrialConversionServiceTests
- `Repositories/` — CompanyRepositoryTests, StoreSalePriceRepositoryTests
- `Helpers/TestHelpers.cs` — `MockHttpRequestData`, `MockHttpResponseData`, `CreateHttpRequestDataWithRawBody`, `ReadResponseBody`
- `Helpers/StripeTestHelpers.cs` — `CreateSubscriptionObjectPayload`, `WrapInEventPayload`, `CreateSignedPayloadAndHeader`
- `Helpers/CompanyHelperTests.cs`

## Build & Test

```bash
dotnet restore MyStore.sln
dotnet build MyStore.sln --configuration Release --no-restore
dotnet test MyStore.Tests/MyStore.Tests.csproj --no-build
```

## Project Structure

- `MyStore.Functions/` — Azure Function classes (HTTP triggers, one class per domain)
- `MyStore.Services/` — Business logic (interfaces + implementations)
- `MyStore.Repositories/` — Data access layer (SQL Server via Dapper)
- `MyStore.Models/` — Shared DTOs and domain models
- `MyStore.Tests/` — xUnit + Moq + FluentAssertions

Entry point / DI registration: `MyStore.Functions/Program.cs`

## Coding Standards

Read `AGENTS.md` for the full coding standards, architecture patterns, and step-by-step guide for adding new features.

## Key Conventions

- All HTTP functions use `HttpRequestData` / `HttpResponseData` (isolated worker model)
- Multi-tenant: always extract company ID via `CompanyHelper.GetCompanyIdRequired(req)`
- Wrap all responses in `ApiResponse<T>`
- Repository → Service → Function layering; keep functions thin
- Never use `.Result` / `.Wait()` — async all the way

## When Opening PRs

Target the `development` branch. Include a brief summary of what changed and why.
