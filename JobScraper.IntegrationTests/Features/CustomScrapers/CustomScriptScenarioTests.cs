using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using JobScraper.IntegrationTests.Factories;
using JobScraper.IntegrationTests.Host;
using JobScraper.Web.Common.Models;
using JobScraper.Web.Features.CustomScrapers.Logic;
using JobScraper.Web.Features.CustomScrapers.Logic.Validation;
using JobScraper.Web.Features.CustomScrapers.Models;
using JobScraper.Web.Modules.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace JobScraper.IntegrationTests.Features.CustomScrapers;

public class CustomScriptScenarioTests(BaseTestingFixture fixture, ITestOutputHelper outputHelper)
    : IntegrationTestBase(fixture, outputHelper)
{
    private const string ListScript = """
        () => JSON.stringify([...document.querySelectorAll('.offer a')].map(a => ({
            Title: a.textContent, Url: a.href, SalaryToParse: '10 000 - 15 000 PLN',
            Description: a.dataset.description || null
        })))
        """;

    private const string LinkPagination = """
        (pageNumber) => {
            const next = document.querySelector('a.next');
            return JSON.stringify({ HasNextPage: !!next, NextPageUrl: next ? next.href : null });
        }
        """;

    private const string ScrollPagination = """
        (pageNumber) => {
            document.querySelector('#more')?.click();
            window.scrollTo(0, document.body.scrollHeight);
            return JSON.stringify({ HasNextPage: true, NextPageUrl: null });
        }
        """;

    private const string DetailsScript = """
        () => JSON.stringify({ Description: document.querySelector('.description')?.textContent ?? '', Keywords: ['C#'] })
        """;

    private static string Offers(params int[] ids) => string.Concat(ids.Select(id =>
        $"<article class=\"offer\"><a href=\"/job/{id}\" data-description=\"Offer {id} with a detailed description of duties\">Developer {id}</a></article>"));

    private static readonly string OptionalResources = string.Concat(Enumerable.Range(0, 110).Select(i =>
        $"<img src=\"/images/{i}.png\"><link rel=\"stylesheet\" href=\"/styles/{i}.css\">"));

    private static readonly Dictionary<string, string> Pages = new()
    {
        ["/nested/jobs"] = "<title>Jobs</title><article class=\"offer\"><a href=\"job/1\" data-description=\"A detailed description of the job and its duties\">Developer</a></article>",
        ["/jobs?page=1"] = $"<title>Jobs</title><div id=\"list\">{Offers(1, 2)}</div><a class=\"next\" href=\"/jobs?page=2\">Next</a>",
        ["/jobs?page=2"] = $"<title>Jobs</title><div id=\"list\">{Offers(3, 4)}</div>",
        ["/fake"] = $"<title>Jobs</title><div id=\"list\">{Offers(1, 2)}</div><a class=\"next\" href=\"/fake?page=2\">Next</a>",
        ["/fake?page=2"] = $"<title>Jobs</title><div id=\"list\">{Offers(1, 2)}</div>",
        ["/scroll"] = $"""
            <title>Jobs</title><div id="list">{Offers(1, 2)}</div>
            <button id="more" onclick="fetch('/scroll/more').then(r => r.text()).then(h => document.querySelector('#list').insertAdjacentHTML('beforeend', h))">More</button>
            """,
        ["/scroll/more"] = Offers(3, 4),
        ["/scroll-fake"] = $"<title>Jobs</title><div id=\"list\">{Offers(1, 2)}</div>",
        ["/new-layout"] = "<title>Jobs</title><section class=\"job-card\"><h2><a href=\"/job/1\">Developer 1</a></h2></section>",
        ["/with-frame"] = $"<title>Jobs</title><iframe src=\"https://tracker.example/frame\"></iframe><div id=\"list\">{Offers(1, 2)}</div>",
        ["/with-failed-resource"] = $"<title>Jobs</title><script src=\"https://tracker.example/analytics.js\"></script><div id=\"list\">{Offers(1, 2)}</div>",
        ["/with-optional-resources?page=1"] = $"<title>Jobs</title><div id=\"list\">{Offers(1, 2)}</div>{OptionalResources}<a class=\"next\" href=\"/with-optional-resources?page=2\">Next</a>",
        ["/with-optional-resources?page=2"] = $"<title>Jobs</title><div id=\"list\">{Offers(3, 4)}</div>{OptionalResources}",
        ["/job/1"] = "<title>Job</title><div class=\"description\">Building and maintaining backend services in C# and .NET.</div>",
        ["/job/3"] = "<title>Job</title><div class=\"description\">Developing Blazor applications with a focused product team.</div>",
    };

    // Not async: IHttpContextAccessor uses AsyncLocal, so the user must be set in the caller's execution context.
    private Task<CustomScriptTester> CreateTesterAsync(IPublicPageTransport transport, double timeoutSeconds = 20)
    {
        Scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, CurrentUserName)], "Test")),
        };
        return CreateAsync(transport, timeoutSeconds);
    }

    private async Task<CustomScriptTester> CreateAsync(IPublicPageTransport transport, double timeoutSeconds)
    {
        if (!await DbContext.ScraperConfigs.AnyAsync(CancellationToken))
        {
            ObjectMother.CreateScraperConfig();
            await ObjectMother.SaveChangesAsync();
        }

        return new CustomScriptTester(
            Scope.ServiceProvider.GetRequiredService<IDbContextFactory<JobsDbContext>>(),
            Scope.ServiceProvider.GetRequiredService<IOptions<AppSettings>>(),
            Options.Create(new ScriptTestOptions
            {
                Timeout = TimeSpan.FromSeconds(timeoutSeconds),
                ScenarioTimeout = TimeSpan.FromSeconds(timeoutSeconds),
                ScrollWait = TimeSpan.FromSeconds(1),
            }),
            transport,
            Scope.ServiceProvider.GetRequiredService<ScriptContractValidator>());
    }

    private static ScriptTestRequest Scenario(string path, string pagination = LinkPagination, string details = DetailsScript, bool detailsRequired = true) =>
        new("https://example.com" + path, ListScript, TestCustomScript.ScriptType.List, ListScript, pagination, details, detailsRequired);

    private static string Describe(ScriptValidation v) => string.Join("; ",
        v.ExecutionErrors.Concat(v.FormatErrors).Concat(v.QualityIssues).Concat(v.PageAccessErrors));

    [Fact]
    public async Task FullScenarioHandler_UrlPagination_ShouldConfirmNewOffersAndDetails_WithoutSaving()
    {
        var saved = ObjectMother.CreateCustomScraperConfig(listScraperScript: "saved code");
        await ObjectMother.SaveChangesAsync();
        var historyCount = await DbContext.CustomScraperScriptHistories.CountAsync(CancellationToken);
        var transport = new FixtureTransport();
        var handler = new TestFullScenario.Handler(await CreateTesterAsync(transport), NullLogger<TestFullScenario.Handler>.Instance);

        var result = await handler.Handle(new TestFullScenario.Command("https://example.com/jobs?page=1", ListScript, LinkPagination, DetailsScript), CancellationToken);

        result.IsError.ShouldBeFalse();
        var validation = result.Value.Validation.ShouldNotBeNull();
        validation.IsValid.ShouldBeTrue(Describe(validation));
        using var display = JsonDocument.Parse(result.Value.RawResult);
        display.RootElement.GetProperty("Page").GetInt32().ShouldBe(2);
        display.RootElement.GetProperty("NewOffers").GetInt32().ShouldBe(2);
        var offer = display.RootElement.GetProperty("FirstOffer");
        offer.GetProperty("Url").GetString().ShouldBe("https://example.com/job/3");
        offer.GetProperty("SalaryMinMonth").GetInt32().ShouldBe(10_000);
        offer.GetProperty("SalaryParsed").GetBoolean().ShouldBeTrue();
        display.RootElement.GetProperty("Details").GetProperty("Description").GetString().ShouldContain("Blazor");
        transport.Requests.ShouldBe(["https://example.com/jobs?page=1", "https://example.com/jobs?page=2", "https://example.com/job/3"]);

        ResetServiceScope();
        (await DbContext.CustomScraperConfigs.SingleAsync(x => x.Id == saved.Id, CancellationToken)).ListScraperScript.ShouldBe("saved code");
        (await DbContext.CustomScraperScriptHistories.CountAsync(CancellationToken)).ShouldBe(historyCount);
    }

    [Fact]
    public async Task OptionalResources_ShouldNotConsumeRequestLimitOrBreakListPaginationAndDetails()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);

        var result = await tester.TestScenarioAsync(Scenario("/with-optional-resources?page=1"), CancellationToken);

        result.Validation.IsValid.ShouldBeTrue(Describe(result.Validation));
        transport.Requests.ShouldBe([
            "https://example.com/with-optional-resources?page=1",
            "https://example.com/with-optional-resources?page=2",
            "https://example.com/job/3",
        ]);
    }

    [Fact]
    public async Task UrlPagination_WithoutNewOffers_ShouldBeRejectedAsFake()
    {
        var tester = await CreateTesterAsync(new FixtureTransport());
        var result = await tester.TestScenarioAsync(Scenario("/fake"), CancellationToken);
        result.Validation.IsValid.ShouldBeFalse();
        result.Validation.PageUnavailable.ShouldBeFalse();
        result.Validation.QualityIssues.ShouldContain(x => x.Contains("pozorna paginacja"));
    }

    [Fact]
    public async Task ScrollPagination_ShouldRequireActuallyLoadedOffers()
    {
        var tester = await CreateTesterAsync(new FixtureTransport());

        var loaded = await tester.TestScenarioAsync(Scenario("/scroll", ScrollPagination), CancellationToken);
        loaded.Validation.IsValid.ShouldBeTrue(Describe(loaded.Validation));
        using var display = JsonDocument.Parse(loaded.Validation.RawResult);
        display.RootElement.GetProperty("OffersOnPage2").GetInt32().ShouldBe(4);
        display.RootElement.GetProperty("NewOffers").GetInt32().ShouldBe(2);

        var claimed = await tester.TestScenarioAsync(Scenario("/scroll-fake", ScrollPagination), CancellationToken);
        claimed.Validation.IsValid.ShouldBeFalse();
        claimed.Validation.QualityIssues.ShouldContain(x => x.Contains("brak postępu"));
    }

    [Fact]
    public async Task EndOfList_ShouldBeValidWithWarning()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);
        var result = await tester.TestScenarioAsync(Scenario("/jobs?page=2"), CancellationToken);
        result.Validation.IsValid.ShouldBeTrue(Describe(result.Validation));
        result.Validation.Warnings.ShouldContain(x => x.Contains("koniec listy"));
        transport.Requests.ShouldBe(["https://example.com/jobs?page=2", "https://example.com/job/3"]);
    }

    [Fact]
    public async Task OldScriptOnNewLayout_ShouldReportInsufficientEvidence_NotUnavailablePage()
    {
        var tester = await CreateTesterAsync(new FixtureTransport());
        var result = await tester.TestScenarioAsync(Scenario("/new-layout"), CancellationToken);
        result.Validation.IsValid.ShouldBeFalse();
        result.Validation.PageUnavailable.ShouldBeFalse();
        result.Validation.QualityIssues.ShouldContain(x => x.StartsWith("Lista, strona 1") && x.Contains("Brak ofert"));
        result.DomSnapshot.ShouldContain("job-card");
    }

    [Fact]
    public async Task Redirect_ShouldBeFollowedByValidatedTransport()
    {
        var transport = new RedirectTransport(new FixtureTransport());
        var tester = await CreateTesterAsync(transport);

        var result = await tester.TestAsync(new ScriptTestRequest(
            "https://example.com/redirect", ListScript, TestCustomScript.ScriptType.List, DetailsRequired: false), CancellationToken);

        result.Validation.IsValid.ShouldBeTrue(Describe(result.Validation));
        transport.Requests.ShouldBe(["https://example.com/redirect", "https://example.com/jobs?page=1"]);
    }

    [Fact]
    public async Task Redirect_ShouldUseFinalUrlForRelativeLinks()
    {
        var tester = await CreateTesterAsync(new RedirectTransport(new FixtureTransport()));
        var result = await tester.TestAsync(new ScriptTestRequest(
            "https://example.com/redirect-relative", ListScript, TestCustomScript.ScriptType.List, DetailsRequired: false), CancellationToken);

        result.Validation.IsValid.ShouldBeTrue(Describe(result.Validation));
        result.Validation.RawResult.ShouldContain("https://example.com/nested/job/1");
    }

    [Fact]
    public async Task PaginationExpression_ShouldBeRejected_WhenItIsNotAFunction()
    {
        var tester = await CreateTesterAsync(new FixtureTransport());
        const string expression = "JSON.stringify({ HasNextPage: false, NextPageUrl: null })";
        var result = await tester.TestScenarioAsync(Scenario("/jobs?page=1", expression), CancellationToken);

        result.Validation.IsValid.ShouldBeFalse();
        result.Validation.FormatErrors.ShouldContain(x => x.Contains("musi być funkcją"));
    }

    [Fact]
    public async Task BlockedThirdPartyFrame_ShouldNotMakeMainPageUnavailable()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);

        var result = await tester.TestScenarioAsync(Scenario("/with-frame"), CancellationToken);

        result.Validation.IsValid.ShouldBeTrue(Describe(result.Validation));
        result.Validation.PageUnavailable.ShouldBeFalse();
        transport.Requests.ShouldBe(["https://example.com/with-frame", "https://example.com/job/1"]);
    }

    [Fact]
    public async Task FailedOptionalSubresource_ShouldNotMakeMainPageUnavailable()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(new FailingSubresourceTransport(transport));

        var result = await tester.TestScenarioAsync(Scenario("/with-failed-resource"), CancellationToken);

        result.Validation.IsValid.ShouldBeTrue(Describe(result.Validation));
        result.Validation.PageUnavailable.ShouldBeFalse();
        transport.Requests.ShouldBe(["https://example.com/with-failed-resource", "https://example.com/job/1"]);
    }

    [Fact]
    public async Task FailedResourceRequest_ShouldIncludeSanitizedCause()
    {
        var tester = await CreateTesterAsync(new FailingTransport());

        var result = await tester.TestScenarioAsync(Scenario("/jobs?page=1"), CancellationToken);

        result.Validation.PageUnavailable.ShouldBeTrue();
        result.Validation.PageAccessErrors.ShouldContain(x =>
            x.Contains("HttpRequestException") && x.Contains("Connection refused"));
        result.Validation.PageAccessErrors.ShouldNotContain("Nawigacja do adresu innego niż publiczny HTTP(S) jest zabroniona.");
    }

    [Theory]
    [InlineData("() => JSON.stringify({ Description: 'short', Keywords: [] })", "Szczegóły")]
    [InlineData("", "brak skryptu szczegółów")]
    public async Task RequiredDetails_ShouldBeMeaningful(string details, string expected)
    {
        var tester = await CreateTesterAsync(new FixtureTransport());
        var result = await tester.TestScenarioAsync(Scenario("/jobs?page=2", details: details), CancellationToken);
        result.Validation.IsValid.ShouldBeFalse();
        result.Validation.QualityIssues.ShouldContain(x => x.Contains(expected));
    }

    [Fact]
    public async Task DisabledDetails_ShouldSkipDetailsPage_AndRequireListDescription()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);
        var result = await tester.TestScenarioAsync(Scenario("/jobs?page=2", details: "", detailsRequired: false), CancellationToken);
        result.Validation.IsValid.ShouldBeTrue(Describe(result.Validation));
        transport.Requests.ShouldBe(["https://example.com/jobs?page=2"]);

        var withoutDescription = Scenario("/jobs?page=2", details: "", detailsRequired: false) with
        {
            ListScript = "() => JSON.stringify([...document.querySelectorAll('.offer a')].map(a => ({ Title: a.textContent, Url: a.href })))",
        };
        var invalid = await tester.TestScenarioAsync(withoutDescription, CancellationToken);
        invalid.Validation.QualityIssues.ShouldContain(x => x.Contains("wymagany opis"));
    }

    [Fact]
    public async Task PaginationTest_ShouldUseListScriptToConfirmEffect()
    {
        var transport = new FixtureTransport();
        var handler = new TestCustomScript.Handler(await CreateTesterAsync(transport));

        var confirmed = await handler.Handle(new TestCustomScript.Command("https://example.com/jobs?page=1", LinkPagination,
            TestCustomScript.ScriptType.Pagination) { ListScript = ListScript }, CancellationToken);
        confirmed.Value.Validation!.IsValid.ShouldBeTrue(Describe(confirmed.Value.Validation));
        confirmed.Value.RawResult.ShouldContain("\"NewOffers\": 2");
        transport.Requests.ShouldNotContain("https://example.com/job/3");

        var fake = await handler.Handle(new TestCustomScript.Command("https://example.com/fake", LinkPagination,
            TestCustomScript.ScriptType.Pagination) { ListScript = ListScript }, CancellationToken);
        fake.Value.Validation!.QualityIssues.ShouldContain(x => x.Contains("pozorna paginacja"));

        var unconfirmed = await handler.Handle(new TestCustomScript.Command("https://example.com/jobs?page=1", LinkPagination,
            TestCustomScript.ScriptType.Pagination), CancellationToken);
        unconfirmed.Value.Validation!.QualityIssues.ShouldContain(x => x.Contains("wymaga skryptu listy"));
    }

    [Fact]
    public async Task UnsafeNextPageUrl_ShouldNotBeVisited()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);
        var result = await tester.TestScenarioAsync(Scenario("/jobs?page=1",
            "() => JSON.stringify({ HasNextPage: true, NextPageUrl: 'http://169.254.169.254/latest' })"), CancellationToken);
        result.Validation.IsValid.ShouldBeFalse();
        result.Validation.QualityIssues.ShouldContain(x => x.StartsWith("Paginacja"));
        transport.Requests.ShouldBe(["https://example.com/jobs?page=1"]);
    }

    private sealed class FixtureTransport : IPublicPageTransport
    {
        public ConcurrentQueue<string> Requests { get; } = new();

        public Task<PublicPageResponse> GetAsync(Uri uri, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Enqueue(uri.AbsoluteUri);
            var found = Pages.TryGetValue(uri.PathAndQuery, out var html);
            return Task.FromResult(new PublicPageResponse(found ? 200 : 404,
                new Dictionary<string, string> { ["Content-Type"] = "text/html; charset=utf-8" },
                Encoding.UTF8.GetBytes(html ?? "<title>Not found</title>")));
        }
    }

    private sealed class RedirectTransport(IPublicPageTransport inner) : IPublicPageTransport
    {
        public ConcurrentQueue<string> Requests { get; } = new();

        public Task<PublicPageResponse> GetAsync(Uri uri, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Enqueue(uri.AbsoluteUri);
            if (uri.AbsolutePath == "/redirect-relative")
                return Task.FromResult(new PublicPageResponse(302, new Dictionary<string, string> { ["Location"] = "/nested/jobs" }, []));
            return uri.AbsolutePath == "/redirect"
                ? Task.FromResult(new PublicPageResponse(308, new Dictionary<string, string> { ["Location"] = "/jobs?page=1" }, []))
                : inner.GetAsync(uri, ct);
        }
    }

    private sealed class FailingTransport : IPublicPageTransport
    {
        public Task<PublicPageResponse> GetAsync(Uri uri, CancellationToken ct)
            => Task.FromException<PublicPageResponse>(new HttpRequestException("Connection refused"));
    }

    private sealed class FailingSubresourceTransport(IPublicPageTransport inner) : IPublicPageTransport
    {
        public Task<PublicPageResponse> GetAsync(Uri uri, CancellationToken ct) => uri.Host == "tracker.example"
            ? Task.FromException<PublicPageResponse>(new HttpRequestException("Tracker DNS failure"))
            : inner.GetAsync(uri, ct);
    }
}
