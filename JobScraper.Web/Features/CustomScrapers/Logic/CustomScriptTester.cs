using System.Globalization;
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
    public TimeSpan ScenarioTimeout { get; set; } = TimeSpan.FromSeconds(90);
    public TimeSpan ScrollWait { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan RepairTimeout { get; set; } = TimeSpan.FromMinutes(3);
}

public sealed class CustomScriptTester(
    IDbContextFactory<JobsDbContext> dbFactory,
    IOptions<AppSettings> settings,
    IOptions<ScriptTestOptions> options,
    IPublicPageTransport transport,
    ScriptContractValidator validator) : ICustomScriptTester
{
    private const int ScenarioMaxRequests = 300;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public Task<ScriptTestResult> TestAsync(ScriptTestRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!PublicNetworkPolicy.TryGetUri(request.Url, out _))
            return Task.FromResult(AccessFailure("Wymagany publiczny URL HTTP(S), port 80/443, bez poświadczeń."));
        if (!Enum.IsDefined(request.Type) || string.IsNullOrWhiteSpace(request.Script) ||
            request.Script.Length > ScriptContractValidator.MaxScriptLength || request.PageNumber < 1)
            return Task.FromResult(InputFailure("Wymagany typ skryptu, kod do 10 000 znaków i numer strony od 1."));

        if (request.Type == TestCustomScript.ScriptType.Pagination && !string.IsNullOrWhiteSpace(request.ListScript))
        {
            if (request.ListScript.Length > ScriptContractValidator.MaxScriptLength)
                return Task.FromResult(InputFailure("Skrypt listy przekracza 10 000 znaków."));
            var scenario = request with { PaginationScript = request.Script };
            return RunAsync(request.Url, options.Value.ScenarioTimeout, ScenarioMaxRequests,
                (page, isolation, token) => RunScenarioAsync(page, isolation, scenario, false, token), ct);
        }

        return RunAsync(request.Url, options.Value.Timeout, 100, async (page, _, token) =>
        {
            var argument = request.Type == TestCustomScript.ScriptType.Pagination
                ? request.PageNumber.ToString(CultureInfo.InvariantCulture)
                : "";
            var (raw, error) = await EvaluateAsync(page, request.Script, argument, null, token, request.Type == TestCustomScript.ScriptType.Pagination);
            var validation = error ?? validator.Validate(raw, request.Type, request.DetailsRequired);
            if (request.Type == TestCustomScript.ScriptType.Pagination && validation.IsValid)
                validation = validation with
                {
                    QualityIssues = ["Test paginacji wymaga skryptu listy, aby potwierdzić przejście do nowych ofert."],
                };
            return validation;
        }, ct);
    }

    public Task<ScriptTestResult> TestScenarioAsync(ScriptTestRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!PublicNetworkPolicy.TryGetUri(request.Url, out _))
            return Task.FromResult(AccessFailure("Wymagany publiczny URL HTTP(S), port 80/443, bez poświadczeń."));
        if (string.IsNullOrWhiteSpace(request.ListScript) ||
            new[] { request.ListScript, request.PaginationScript, request.DetailsScript }
                .Any(x => x?.Length > ScriptContractValidator.MaxScriptLength))
            return Task.FromResult(InputFailure("Scenariusz wymaga skryptu listy; każdy skrypt może mieć do 10 000 znaków."));

        return RunAsync(request.Url, options.Value.ScenarioTimeout, ScenarioMaxRequests,
            (page, isolation, token) => RunScenarioAsync(page, isolation, request, true, token), ct);
    }

    private async Task<ScriptValidation> RunScenarioAsync(
        IPage page,
        IsolatedScriptPage isolation,
        ScriptTestRequest request,
        bool includeDetails,
        CancellationToken token)
    {
        var quality = new List<string>();
        var warnings = new List<string>();
        var summary = new Dictionary<string, object?> { ["Page"] = 1 };

        var (firstOffers, failure) = await ReadListAsync(page, request, "Lista, strona 1", token);
        if (failure is not null)
            return Finish(failure);
        summary["OffersOnPage1"] = firstOffers.Length;
        var offer = firstOffers[0];

        if (string.IsNullOrWhiteSpace(request.PaginationScript))
            warnings.Add("Brak skryptu paginacji: sprawdzono wyłącznie pierwszą stronę.");
        else
        {
            var (raw, error) = await EvaluateAsync(page, request.PaginationScript, "1", "Paginacja", token, true);
            var validation = error ?? Stage("Paginacja", validator.Validate(raw, TestCustomScript.ScriptType.Pagination));
            if (!validation.IsValid)
                return Finish(validation);

            var pagination = JsonSerializer.Deserialize<CustomPaginationResult>(raw!, JsonOptions)!;
            summary["Pagination"] = pagination;
            if (!pagination.HasNextPage)
                warnings.Add("Paginacja zgłosiła koniec listy na pierwszej stronie; przejścia do kolejnej strony nie sprawdzono.");
            else
            {
                var scrolling = pagination.NextPageUrl is null;
                if (scrolling)
                    await WaitForPageUpdateAsync(page, token);
                else
                    await isolation.NavigateAsync(pagination.NextPageUrl!).WaitAsync(token);

                var (nextOffers, nextFailure) = await ReadListAsync(page, request, "Lista, strona 2", token);
                if (nextFailure is not null)
                    return Finish(nextFailure);

                var known = firstOffers.Select(x => x.Url).ToHashSet(StringComparer.Ordinal);
                var added = nextOffers.Where(x => !known.Contains(x.Url)).ToArray();
                summary["Page"] = 2;
                summary["OffersOnPage2"] = nextOffers.Length;
                summary["NewOffers"] = added.Length;
                if (added.Length == 0)
                {
                    // Stop here: a later page failure must not mask the actual pagination error.
                    quality.Add(scrolling
                        ? "Paginacja przez przewijanie zgłosiła kolejną stronę, ale lista nie zawiera nowych ofert (brak postępu)."
                        : "Przejście na NextPageUrl nie dało nowych ofert (pozorna paginacja).");
                    return Finish();
                }
                offer = added[0];
            }
        }

        summary["FirstOffer"] = offer;
        if (!includeDetails)
            return Finish();

        if (!request.DetailsRequired)
            warnings.Add("Pobieranie szczegółów jest wyłączone; skryptu szczegółów nie uruchomiono.");
        else if (string.IsNullOrWhiteSpace(request.DetailsScript))
            quality.Add("Pobieranie szczegółów jest włączone, ale brak skryptu szczegółów.");
        else
        {
            await isolation.NavigateAsync(offer.Url!).WaitAsync(token);
            var (raw, error) = await EvaluateAsync(page, request.DetailsScript, "", "Szczegóły", token);
            var validation = error ?? Stage("Szczegóły", validator.Validate(raw, TestCustomScript.ScriptType.Details));
            if (validation.FormatErrors.Count == 0 && raw is not null)
                summary["Details"] = JsonSerializer.Deserialize<CustomDetailsData>(raw, JsonOptions);
            if (!validation.IsValid)
                return Finish(validation);
        }

        return Finish();

        ScriptValidation Finish(ScriptValidation? failed = null)
        {
            failed ??= new ScriptValidation("", [], [], [], [], []);
            return failed with
            {
                RawResult = JsonSerializer.Serialize(summary),
                QualityIssues = failed.QualityIssues.Concat(quality).ToArray(),
                Warnings = warnings.Concat(failed.Warnings).ToArray(),
            };
        }
    }

    private async Task<(CustomJobData[] Offers, ScriptValidation? Failure)> ReadListAsync(
        IPage page, ScriptTestRequest request, string stage, CancellationToken token)
    {
        var (raw, error) = await EvaluateAsync(page, request.ListScript, "", stage, token);
        var validation = error ?? Stage(stage, validator.Validate(raw, TestCustomScript.ScriptType.List, request.DetailsRequired));
        return validation.IsValid
            ? (JsonSerializer.Deserialize<CustomJobData[]>(raw!, JsonOptions)!, null)
            : ([], validation);
    }

    private async Task WaitForPageUpdateAsync(IPage page, CancellationToken token)
    {
        try
        {
            await page.WaitForLoadStateAsync(LoadState.NetworkIdle,
                new PageWaitForLoadStateOptions { Timeout = (float)options.Value.ScrollWait.TotalMilliseconds }).WaitAsync(token);
        }
        catch (TimeoutException) { }

        await page.WaitForTimeoutAsync((float)Math.Min(options.Value.ScrollWait.TotalMilliseconds, 500)).WaitAsync(token);
    }

    private static async Task<(string? Raw, ScriptValidation? Error)> EvaluateAsync(
        IPage page, string script, string argument, string? stage, CancellationToken token, bool requireFunction = false)
    {
        var code = script.Trim().TrimEnd(';');
        var prefix = stage is null ? "" : stage + ": ";
        JsonElement result;
        try
        {
            result = await page.EvaluateAsync<JsonElement>($$"""
                async () => {
                    const candidate = ({{code}});
                    if ({{requireFunction.ToString().ToLowerInvariant()}} && typeof candidate !== 'function')
                        return { error: 'Skrypt paginacji musi być funkcją.' };
                    const result = await (typeof candidate === 'function' ? candidate({{argument}}) : candidate);
                    if (typeof result !== 'string') return { error: 'Wymagany tekst JSON, nie obiekt JavaScript.' };
                    if (result.length > {{ScriptContractValidator.MaxResultLength}}) return { error: 'Wynik przekracza limit 256 000 znaków.' };
                    return { raw: result };
                }
                """).WaitAsync(token);
        }
        catch (PlaywrightException ex) when (!token.IsCancellationRequested)
        {
            return (null, ScriptValidation.Failure(prefix + "Błąd wykonania JavaScript: " + Detail(ex)));
        }

        return result.TryGetProperty("error", out var error)
            ? (null, new ScriptValidation("", [], [prefix + error.GetString()], [], [], []))
            : (result.GetProperty("raw").GetString(), null);
    }

    private async Task<ScriptTestResult> RunAsync(
        string url,
        TimeSpan timeout,
        int maxRequests,
        Func<IPage, IsolatedScriptPage, CancellationToken, Task<ScriptValidation>> body,
        CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lifetime.CancelAfter(timeout);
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
            factory = new DefaultPageFactory
            {
                AppSettings = settings.Value,
                ScrapeConfig = config,
                IsolatedValidation = true,
                ValidationCancellation = token,
            };
            page = await factory.NewPageAsync().WaitAsync(token);
            isolation = new IsolatedScriptPage(page, transport, token, maxRequests);
            await isolation.InitializeAsync().WaitAsync(token);
            await isolation.NavigateAsync(url).WaitAsync(token);
            snapshot = DomSnapshotSanitizer.Sanitize(await page.EvaluateAsync<string>(DomSnapshotSanitizer.CaptureScript).WaitAsync(token));
            validation = await body(page, isolation, token);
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
            validation = ScriptValidation.Failure(page is null
                ? "Nie udało się uruchomić izolowanej przeglądarki. " + Detail(ex)
                : "Błąd wykonania JavaScript: " + Detail(ex));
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

    private static ScriptValidation Stage(string stage, ScriptValidation validation)
    {
        return validation with
        {
            ExecutionErrors = Prefix(validation.ExecutionErrors),
            FormatErrors = Prefix(validation.FormatErrors),
            QualityIssues = Prefix(validation.QualityIssues),
            Warnings = Prefix(validation.Warnings),
        };

        string[] Prefix(IEnumerable<string> items) => items.Select(x => $"{stage}: {x}").ToArray();
    }

    private static string Detail(PlaywrightException ex)
    {
        var detail = DomSnapshotSanitizer.Sanitize(ex.Message);
        return detail[..Math.Min(detail.Length, 1200)];
    }

    private static ScriptTestResult AccessFailure(string message) => new(new("", [], [], [], [message], []));

    private static ScriptTestResult InputFailure(string message) => new(new("", [], [message], [], [], []));
}
