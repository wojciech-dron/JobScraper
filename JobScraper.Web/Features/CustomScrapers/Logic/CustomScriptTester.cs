using System.Text.Json;
using JobScraper.Web.Common.Models;
using JobScraper.Web.Features.CustomScrapers.Logic.Validation;
using JobScraper.Web.Features.CustomScrapers.Models;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.Common;
using JobScraper.Web.Modules.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace JobScraper.Web.Features.CustomScrapers.Logic;

public sealed class ScriptTestOptions
{
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}

public sealed class CustomScriptTester(
    IDbContextFactory<JobsDbContext> dbFactory,
    IOptions<AppSettings> settings,
    IOptions<ScriptTestOptions> options,
    IPublicPageTransport transport,
    ScriptContractValidator validator) : ICustomScriptTester
{
    public async Task<ScriptTestResult> TestAsync(ScriptTestRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!PublicNetworkPolicy.TryGetUri(request.Url, out _))
            return AccessFailure("Wymagany publiczny URL HTTP(S), port 80/443, bez poświadczeń.");
        if (!Enum.IsDefined(request.Type) || string.IsNullOrWhiteSpace(request.Script) ||
            request.Script.Length > ScriptContractValidator.MaxScriptLength || request.PageNumber < 1)
            return new(new("", [], ["Wymagany typ skryptu, kod do 10 000 znaków i numer strony od 1."], [], [], []));

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(options.Value.Timeout);
        var token = lifetime.Token;
        DefaultPageFactory? factory = null;
        IPage? page = null;
        IsolatedScriptPage? isolation = null;
        var snapshot = "";
        var validation = ScriptValidation.Failure("Nie ukończono testu.");
        try
        {
            await using var db = await dbFactory.CreateDbContextAsync(token);
            var config = await db.ScraperConfigs.AsNoTracking().FirstOrDefaultAsync(token);
            if (config is null)
                return AccessFailure("Brak konfiguracji przeglądarki do testu.");
            factory = new DefaultPageFactory { AppSettings = settings.Value, ScrapeConfig = config, IsolatedValidation = true };
            page = await factory.NewPageAsync().WaitAsync(token);
            isolation = new IsolatedScriptPage(page, transport, token);
            await isolation.InitializeAsync().WaitAsync(token);
            await isolation.NavigateAsync(request.Url).WaitAsync(token);
            snapshot = DomSnapshotSanitizer.Sanitize(await page.EvaluateAsync<string>(DomSnapshotSanitizer.CaptureScript).WaitAsync(token));

            var script = request.Script.Trim().TrimEnd(';');
            var argument = request.Type == TestCustomScript.ScriptType.Pagination ? request.PageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
            var result = await page.EvaluateAsync<JsonElement>($$"""
                async () => {
                    const candidate = ({{script}});
                    const result = await (typeof candidate === 'function' ? candidate({{argument}}) : candidate);
                    if (typeof result !== 'string') return { error: 'Wymagany tekst JSON, nie obiekt JavaScript.' };
                    if (result.length > {{ScriptContractValidator.MaxResultLength}}) return { error: 'Wynik przekracza limit 256 000 znaków.' };
                    return { raw: result };
                }
                """).WaitAsync(token);
            validation = result.TryGetProperty("error", out var error)
                ? new("", [], [error.GetString()!], [], [], [])
                : validator.Validate(result.GetProperty("raw").GetString(), request.Type, request.DetailsRequired);
            if (request.Type == TestCustomScript.ScriptType.Pagination && validation.IsValid)
                validation = validation with { QualityIssues = ["Test pojedynczego skryptu nie potwierdza efektu paginacji; wymagany test z ponownym odczytem listy."] };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            validation = ScriptValidation.Failure("Przekroczono limit czasu testu; sesja przeglądarki została zamknięta.");
        }
        catch (OperationCanceledException) { throw; }
        catch (PageAccessException ex)
        {
            validation = new("", [], [], [], [ex.Message], []);
        }
        catch (PlaywrightException ex)
        {
            var detail = DomSnapshotSanitizer.Sanitize(ex.Message);
            detail = detail[..Math.Min(detail.Length, 1200)];
            validation = ScriptValidation.Failure(page is null
                ? "Nie udało się uruchomić izolowanej przeglądarki. " + detail
                : "Błąd wykonania JavaScript: " + detail);
        }
        finally
        {
            lifetime.Cancel();
            if (page is not null)
            {
                try { await page.Context.CloseAsync().WaitAsync(TimeSpan.FromSeconds(3), CancellationToken.None); }
                catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { }
            }
            if (factory is not null)
            {
                try { await factory.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3), CancellationToken.None); }
                catch (Exception ex) when (ex is PlaywrightException or TimeoutException) { }
            }
        }

        ct.ThrowIfCancellationRequested();
        if (isolation?.Errors.Count > 0)
            validation = validation with { PageAccessErrors = validation.PageAccessErrors.Concat(isolation.Errors).Distinct().ToArray() };
        return new(validation, snapshot);
    }

    public Task<ScriptTestResult> TestScenarioAsync(ScriptTestRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new ScriptTestResult(ScriptValidation.Failure("Pełny scenariusz nie jest jeszcze obsługiwany przez wspólny tester.")));
    }

    private static ScriptTestResult AccessFailure(string message) => new(new("", [], [], [], [message], []));
}