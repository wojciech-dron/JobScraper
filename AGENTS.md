# JobScraper agent notes

Repository-wide instructions for coding agents. Keep project guidance here as the single source of truth.

## Project and layout

JobScraper is a Polish-focused job-offer and application manager with scraping, CV/PDF management, custom scrapers, and AI-assisted summaries and CV editing. It is an ASP.NET Core Blazor app using Interactive Server rendering, EF Core SQLite, ASP.NET Core Identity, Mediator, Playwright, Semantic Kernel, and TickerQ.

- `JobScraper.slnx`: solution containing the web app, unit tests, integration tests, and a documentation project excluded from the solution build.
- `JobScraper.Web/Program.cs`: composition root; services and endpoints are registered through existing `Add...` / `Use...` / `Map...` setup methods.
- `JobScraper.Web/Features/`: vertical slices for `Account`, `AiSummary`, `CustomScrapers`, `Cv`, `JobOffers`, `Legal`, and `Users`. Keep feature logic, models, validators, and UI close to the feature.
- `JobScraper.Web/Blazor/`: shared components, layouts, routing, and UI setup. Feature pages also live under `Features/`; follow existing `*.razor` / `*.razor.cs` code-behind pairs and colocated `*.razor.js` where applicable.
- `JobScraper.Web/Common/Entities/`: entities and their `IEntityTypeConfiguration<T>` implementations, usually in the same file.
- `JobScraper.Web/Modules/`: persistence, authentication, jobs, logging, settings, and other shared infrastructure.
- `JobScraper.Web/Integration/`: external AI providers and HTTP integration setup.
- `JobScraper.Tests/` and `JobScraper.IntegrationTests/`: unit and integration tests, with feature-oriented folder structures.
- `Data/`: local runtime data, including the SQLite database, saved pages, keys, and logs. Do not delete or overwrite user data as part of development or test cleanup.

Unless prefixed with a project name, application paths below are relative to `JobScraper.Web/`; paths in a test-project section are relative to that test project.

## Build and test

- Run commands from the repository root unless stated otherwise.
- The solution targets .NET 10 with nullable reference types and implicit usings enabled (`Directory.Build.props`). `global.json` requests SDK `10.0.100` with `rollForward: latestFeature` and no prerelease SDKs. The README's .NET 9 prerequisite is outdated.

```bash
dotnet build JobScraper.slnx
dotnet run --project JobScraper.Web --launch-profile http
dotnet test JobScraper.slnx
dotnet test JobScraper.Tests/JobScraper.Tests.csproj --filter 'FullyQualifiedName~JjitSalaryTests'
dotnet test JobScraper.IntegrationTests/JobScraper.IntegrationTests.csproj
```

- The `http` launch profile serves `http://localhost:5163`; `https` also serves `https://localhost:7046`. Launch profiles select the Development environment.
- Prefer focused tests for the changed feature, then expand coverage as needed. Documentation-only changes do not require a build or test run.

## Code conventions and feature patterns

- Follow `.editorconfig` and the surrounding code: four-space indentation in C#/Razor, file-scoped namespaces, `var`, no unnecessary `this.`, and trailing commas in multiline lists. Braces are optional for single statements. Project/XML and YAML files use two-space indentation.
- Prefer primary constructors for dependency injection; do not introduce constructors that merely copy dependencies into fields. Private readonly fields use `_camelCase`, other private fields use `camelCase`, and constants use `PascalCase`.
- Use `sealed` for new handlers. Existing code has exceptions to these conventions; do not use a focused task as a reason to refactor unrelated code.
- A vertical slice normally groups request (`Command`, `Query`, or `Request`) and `Response` records with a nested handler implementing `IRequestHandler<TRequest, TResponse>`. `Handle` returns `ValueTask<TResponse>`; propagate its `CancellationToken` to asynchronous operations.
- Use `ErrorOr<T>` for failable operations, returning errors such as `Error.Failure(...)` or `Error.Validation(...)`. Follow the feature's FluentValidation and error-handling conventions; validators are registered from the web assembly.
- Minimal API endpoints belong in static endpoint classes with `Map...Endpoints` extensions. Register them through the feature setup (for example, `Features/Cv/Setup.cs`), retain authorization/role requirements, and preserve ownership checks.
- Use `[LoggerMessage]` partial methods in partial classes for source-generated structured logging, following nearby implementations.
- Mediator handlers, Facet projections/models, and Mapperly mappings use source generation. Update source declarations and attributes rather than generated output in `obj/`. Mediator registration is in `Modules/Mediator/Setup.cs`; the presence of Wolverine packages and a setup class does not mean Wolverine is enabled in `Program.cs`.
- Keep changes focused. Prefer editing existing files where appropriate, and do not add comments or documentation to unchanged code.

## Persistence and ownership

- `Modules/Persistence/Setup.cs` configures a pooled SQLite context factory and decorates it with `UserJobsContextFactory`. A scoped `JobsDbContext` is resolved through that factory for handlers and request-scoped services.
- In Blazor components, inject `IDbContextFactory<JobsDbContext>`, not `JobsDbContext` directly; create and dispose contexts for the operation. Some existing pages still inject a context directly: do not copy that pattern into new code.
- `UserJobsContextFactory` sets `JobsDbContext.CurrentUserName` from the HTTP identity on each context creation. Query filters apply to `IOwnable` entities, and `OwnerInterceptor` sets the owner when inserting them; a null current user prevents these inserts. Preserve this behavior, including when creating contexts in background work or tests, and do not casually bypass ownership filters.
- `DefaultAppConfiguration` also installs `UpdatableInterceptor`, `CustomScraperHistoryInterceptor`, and Projectables. Preserve these registrations: saves can have effects beyond the explicitly edited entity, including custom-scraper history snapshots.
- Register new entity configurations explicitly in `JobsDbContext.OnModelCreating`, following the existing `ApplyConfiguration(...)` calls.
- SQLite migrations under `Modules/Persistence/Migrations/` run automatically at startup through `PrepareDbAsync()`. Keep model changes, migrations, and the snapshot consistent.
- To create a migration, install a compatible `dotnet-ef` tool. Starting at the repository root, use the commands below so that the script executes **from `scripts/`**; its project path is relative to the working directory. Supply the name to avoid an interactive prompt.

```powershell
cd scripts
pwsh ./add-migration.ps1 <Name>
```

## Testing

Follow [docs/testy-integracyjne.md](docs/testy-integracyjne.md) for the default test-writing workflow, examples, and detailed infrastructure caveats.

### Default approach

- Default to integration tests for new or changed application features: inherit `IntegrationTestBase`, prepare data with `ObjectMother`, exercise production queries/handlers/endpoints against real SQLite, and assert both results and persisted effects. An integration test does not have to make an HTTP request.
- Mock external boundaries, not the behavior under test. Avoid real network, AI-provider, or browser calls in automated tests.
- Use unit tests for pure isolated logic without database/host dependencies or when explicitly requested. Do not rewrite existing tests unnecessarily.

### Unit tests (`JobScraper.Tests/`)

- xUnit v2, Shouldly, and NSubstitute; handlers can be instantiated directly without a DI container.
- Mirror feature folders under `Features/`. Use `{ClassName}Tests` and descriptive test method names.

### Integration tests (`JobScraper.IntegrationTests/`)

- xUnit v3. `WebApiTestFactory` boots the application with `WebApplicationFactory<Program>`, disables scheduled TickerQ jobs, and installs test authentication and HTTP mocks.
- `IntegrationTestBase` joins the shared fixture collection and exposes `DbContext`, `ObjectMother`, `TimeProvider` (`TimeProviderMock`), and `MockHttpMessageHandler`.
- The active provider is shared in-memory SQLite, held open for the host lifetime. `BaseTestingFixture` currently selects SQLite despite the PostgreSQL container code and package references; do not assume Docker/PostgreSQL is required or that these tests validate PostgreSQL compatibility.
- The fixture resets the database with Respawn and clears HTTP mocks **before each test**. Keep tests using this shared database in the existing collection; do not introduce competing parallel collections against it.
- Factories in `Factories/` extend `ObjectMother`. Creating/adding entities does not save them: call `SaveChangesAsync()` explicitly. Set ownership and behavior-relevant values explicitly instead of relying on random defaults.
- Use `ResetServiceScope()` when assertions need a fresh context rather than tracked instances. It replaces the DI scope, not the database or HTTP mocks; scoped services, including the test clock, are recreated.
- The test clock controls injected `ITimeProvider`, not direct `DateTime.UtcNow` calls or another scope's clock. Set relevant dates explicitly for deterministic assertions.
- Configure outbound HTTP with `RichardSzalay.MockHttp` through `MockHttpMessageHandler`; registration is in `Host/HttpMocks/Setup.cs`. It intercepts clients from `IHttpClientFactory`, not arbitrary `new HttpClient()`, Playwright traffic, or SDK-owned transports.
- Test authentication does not verify real login/JWT flows. Add appropriate coverage when changing authentication rather than relying solely on the test auth handler.
- Mirror feature folders under `Features/`; do not leave generated PDFs or other test output in source directories.

## Scraping, configuration, and deployment

- Scraping implementation and shared browser infrastructure live under `Features/JobOffers/Scrape/`; configurable scripts and their editor live under `Features/CustomScrapers/`.
- `DefaultPageFactory` invokes Playwright's `install --with-deps` for the selected browser when running locally outside a container. Scraping can therefore download browsers/install system dependencies; merely starting the app is not a browser smoke test.
- Remote scraping uses `AppSettings:PlaywrightMode` / `AppSettings:CdpEndpointUrl` and CDP; only Chromium is offered in CDP mode. Follow the existing settings and browser setup rather than adding a second browser lifecycle.
- Scraper JavaScript and seeded custom-scraper scripts are embedded resources declared in `JobScraper.Web.csproj`. Add new embedded scripts there when needed, including under `Modules/Persistence/Seed/CustomScrapers/Scripts/`.
- Configuration comes from `appsettings*.json` and environment variables (`__` separates configuration sections). Keep credentials out of code, logs, and test fixtures; use environment variables or local secret configuration.
- `compose.yaml` runs the published `combi71/jobscraper.web:latest` image plus browserless Chrome; it does **not** build or run local source changes. The app is exposed on port `12986`, with `~/JobScraper/Data` mounted at `/home/app/data`.
- See `README.md` and `.env.example` for deployment configuration, including `TICKER_PASSWORD` and optional `OPENROUTER_APIKEY`. Check actual project/config files when README instructions disagree with them.
