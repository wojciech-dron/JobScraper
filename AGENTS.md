# JobScraper agent notes

## Build and test

- Run commands from this directory. The solution targets .NET 10 (`Directory.Build.props`); the README's .NET 9 prerequisite is outdated.
- Build: `dotnet build JobScraper.slnx`. Run: `dotnet run --project JobScraper.Web` (HTTP launch profile: `http://localhost:5163`).
- All tests: `dotnet test JobScraper.slnx`. Focused example: `dotnet test JobScraper.Tests/JobScraper.Tests.csproj --filter 'FullyQualifiedName~JjitSalaryTests'`. Use `JobScraper.IntegrationTests/JobScraper.IntegrationTests.csproj` for integration tests.
- Unit tests use xUnit v2; integration tests use xUnit v3. Integration tests inherit `IntegrationTestBase`: the shared host uses in-memory SQLite, resets it with Respawn, disables scheduled jobs and mocks HTTP clients. `BaseTestingFixture` currently selects SQLite despite the PostgreSQL container code.

## Architecture and gotchas

- `JobScraper.Web/Program.cs` is the composition root. Business features are vertical slices in `Features/`; shared infrastructure lives in `Modules/`, entities and EF configurations in `Common/Entities/`, and external integrations in `Integration/`. Register module services/endpoints through the existing setup methods.
- In Blazor components use `IDbContextFactory<JobsDbContext>`, not a directly injected context. `UserJobsContextFactory` sets the current user for ownership query filters; preserve this behavior when changing persistence.
- SQLite migrations run automatically on startup. To create a migration, run `pwsh ./add-migration.ps1 <Name>` **from `scripts/`** with `dotnet-ef` installed; the script's project path is relative to the working directory.
- Local scraping invokes Playwright's `install --with-deps` for the selected browser. `compose.yaml` runs the published image and browserless Chrome, rather than building local changes; see `README.md` and `.env.example` for deployment settings.
- Scraper JavaScript and seeded custom-scraper scripts are embedded resources declared in `JobScraper.Web.csproj`; add new resources there when needed. Mediator and mapping code use source generators.
- Follow `CLAUDE.md` for established handler and Blazor patterns and `.editorconfig` for formatting. Prefer primary constructors for DI, sealed handlers, and `ErrorOr<T>` for failable operations.
