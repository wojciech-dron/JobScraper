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
using JobScraper.Web.Integration.AiProvider;
using JobScraper.Web.Modules.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace JobScraper.IntegrationTests.Features.CustomScrapers;

public class RepairCustomScriptTests(BaseTestingFixture fixture, ITestOutputHelper outputHelper)
    : IntegrationTestBase(fixture, outputHelper)
{
    private const string Provider = "TestProvider";
    private const string BrokenList = "() => JSON.stringify([...document.querySelectorAll('.offer a')].map(a => ({ Title: a.textContent, Url: a.href })))";
    private const string FixedList = "() => JSON.stringify([...document.querySelectorAll('.job-card a')].map(a => ({ Title: a.textContent, Url: a.href })))";
    private const string StillBrokenList = "() => JSON.stringify([...document.querySelectorAll('.missing a')].map(a => ({ Title: a.textContent, Url: a.href })))";
    private const string Pagination = "() => JSON.stringify({ HasNextPage: !!document.querySelector('a.next'), NextPageUrl: document.querySelector('a.next')?.href ?? null })";
    private const string Details = "() => JSON.stringify({ Description: document.querySelector('.description')?.textContent ?? '', Keywords: [] })";

    private static string Cards(params int[] ids) => string.Concat(ids.Select(id =>
        $"<section class=\"job-card\"><h2><a href=\"/job/{id}\">Developer {id}</a></h2></section>"));

    private static readonly Dictionary<string, string> Pages = new()
    {
        ["/jobs"] = $"<title>Jobs</title>{Cards(1, 2)}<a class=\"next\" href=\"/jobs?page=2\">Next</a>",
        ["/jobs?page=2"] = $"<title>Jobs</title>{Cards(3, 4)}",
        ["/job/3"] = "<title>Job</title><div class=\"description\">Developing Blazor applications with a focused product team.</div>",
    };

    private static string Answer(string code) =>
        JsonSerializer.Serialize(new { code, explanation = "Updated selectors to the new layout", limitations = new[] { "Tested on one page" } });

    private Task<RepairCustomScript.Handler> CreateHandlerAsync(ScriptedAgent agent, FixtureTransport transport, TimeSpan? repairTimeout = null)
    {
        Scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, CurrentUserName)], "Test")),
        };
        return CreateAsync(agent, transport, repairTimeout ?? TimeSpan.FromMinutes(3));
    }

    private async Task<RepairCustomScript.Handler> CreateAsync(ScriptedAgent agent, FixtureTransport transport, TimeSpan repairTimeout)
    {
        if (!await DbContext.ScraperConfigs.AnyAsync(CancellationToken))
        {
            ObjectMother.CreateScraperConfig();
            await ObjectMother.SaveChangesAsync();
        }

        var options = Options.Create(new ScriptTestOptions
        {
            Timeout = TimeSpan.FromSeconds(20),
            ScenarioTimeout = TimeSpan.FromSeconds(30),
            ScrollWait = TimeSpan.FromSeconds(1),
            RepairTimeout = repairTimeout,
        });
        var tester = new CustomScriptTester(
            Scope.ServiceProvider.GetRequiredService<IDbContextFactory<JobsDbContext>>(),
            Options.Create(new AppSettings { ContainerizedApp = true, PlaywrightMode = PlaywrightModeEnum.Local }),
            options, transport, Scope.ServiceProvider.GetRequiredService<ScriptContractValidator>());
        var providers = new AiProvidersConfig { [Provider] = new ProviderConfig { ApiKey = "test-key", ModelId = "test-model" } };
        return new RepairCustomScript.Handler(tester, agent, Options.Create(providers), options, NullLogger<RepairCustomScript.Handler>.Instance);
    }

    private static RepairCustomScript.Command Command(string script = BrokenList, IProgress<RepairProgress>? progress = null) =>
        new("https://example.com/jobs", script, TestCustomScript.ScriptType.List, Provider,
            ListUrl: "https://example.com/jobs", PaginationScript: Pagination, DetailsScript: Details, Progress: progress);

    [Fact]
    public async Task Repair_ShouldRetryWithRealDiagnostics_ReturnTestedProposal_AndNotSaveAnything()
    {
        var saved = ObjectMother.CreateCustomScraperConfig(listScraperScript: BrokenList);
        await ObjectMother.SaveChangesAsync();
        var historyCount = await DbContext.CustomScraperScriptHistories.CountAsync(CancellationToken);
        var agent = new ScriptedAgent("not json at all", Answer(StillBrokenList), Answer(FixedList));
        var progress = new List<RepairProgress>();
        var handler = await CreateHandlerAsync(agent, new FixtureTransport());

        var result = await handler.Handle(Command(progress: new SyncProgress(progress)), CancellationToken);

        result.IsError.ShouldBeFalse();
        var response = result.Value;
        response.Success.ShouldBeTrue(response.Message + " " + string.Join("; ", response.FinalValidation.QualityIssues));
        response.Proposal!.Code.ShouldBe(FixedList);
        response.OriginalValidation.QualityIssues.ShouldContain(x => x.Contains("Brak ofert"));
        response.FinalValidation.IsValid.ShouldBeTrue();
        response.Attempts.Select(x => x.Number).ShouldBe([1, 2, 3]);
        response.Attempts[0].Validation.ExecutionErrors.ShouldContain(x => x.Contains("nie spełnia kontraktu"));

        agent.Requests.Count.ShouldBe(3);
        agent.Requests[0].Script.ShouldBe(BrokenList);
        agent.Requests[0].DomSnapshot.ShouldContain("job-card");
        agent.Requests[1].Validation.QualityIssues.ShouldContain(x => x.Contains("Brak ofert"));
        agent.Requests[1].Validation.Warnings.ShouldContain(x => x.Contains("Previous answer was rejected"));
        agent.Requests[2].Script.ShouldBe(StillBrokenList);
        agent.Requests[2].Validation.QualityIssues.ShouldContain(x => x.Contains("Brak ofert"));
        progress.ShouldContain(x => x.Message.Contains("scenariusza"));

        ResetServiceScope();
        (await DbContext.CustomScraperConfigs.SingleAsync(x => x.Id == saved.Id, CancellationToken)).ListScraperScript.ShouldBe(BrokenList);
        (await DbContext.CustomScraperScriptHistories.CountAsync(CancellationToken)).ShouldBe(historyCount);
    }

    [Fact]
    public async Task Repair_ShouldStopAfterThreeFailedAttempts()
    {
        var agent = new ScriptedAgent(Answer(StillBrokenList), Answer(StillBrokenList), Answer(StillBrokenList), Answer(FixedList));
        var handler = await CreateHandlerAsync(agent, new FixtureTransport());

        var response = (await handler.Handle(Command(), CancellationToken)).Value;

        response.Success.ShouldBeFalse();
        response.Proposal.ShouldBeNull();
        response.Attempts.Count.ShouldBe(RepairCustomScript.MaxAttempts);
        agent.Requests.Count.ShouldBe(RepairCustomScript.MaxAttempts);
        response.FinalValidation.QualityIssues.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Repair_ShouldRequireFullScenario_BeforeSuccess()
    {
        var fakePagination = "() => JSON.stringify({ HasNextPage: true, NextPageUrl: location.href })";
        var agent = new ScriptedAgent(Answer(FixedList), Answer(FixedList), Answer(FixedList));
        var handler = await CreateHandlerAsync(agent, new FixtureTransport());

        var response = (await handler.Handle(Command() with { PaginationScript = fakePagination }, CancellationToken)).Value;

        response.Success.ShouldBeFalse();
        var final = response.FinalValidation;
        final.QualityIssues.ShouldContain(x => x.Contains("pozorna paginacja"), string.Join("; ",
            final.ExecutionErrors.Concat(final.FormatErrors).Concat(final.QualityIssues).Concat(final.PageAccessErrors)) + " | " + response.Message);
    }

    [Fact]
    public async Task UnavailablePage_ShouldNotCallAgent()
    {
        var agent = new ScriptedAgent(Answer(FixedList));
        var handler = await CreateHandlerAsync(agent, new FixtureTransport(403));

        var response = (await handler.Handle(Command(), CancellationToken)).Value;

        response.Success.ShouldBeFalse();
        response.OriginalValidation.PageUnavailable.ShouldBeTrue();
        response.Message.ShouldContain("niedostępna");
        agent.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Unknown")]
    public async Task UnconfiguredProvider_ShouldBeValidationError(string provider)
    {
        var agent = new ScriptedAgent();
        var handler = await CreateHandlerAsync(agent, new FixtureTransport());
        var result = await handler.Handle(Command() with { ProviderName = provider }, CancellationToken);
        result.IsError.ShouldBeTrue();
        agent.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task UserCancellation_ShouldPropagate()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        var agent = new ScriptedAgent { OnRequest = cts.Cancel };
        var handler = await CreateHandlerAsync(agent, new FixtureTransport());

        await Should.ThrowAsync<OperationCanceledException>(async () => await handler.Handle(Command(), cts.Token));
        agent.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task TotalTimeout_ShouldReturnFailure_WithoutProposal()
    {
        var agent = new ScriptedAgent { Delay = TimeSpan.FromSeconds(30) };
        var handler = await CreateHandlerAsync(agent, new FixtureTransport(), TimeSpan.FromSeconds(8));

        var response = (await handler.Handle(Command(), CancellationToken)).Value;

        response.Success.ShouldBeFalse();
        response.Proposal.ShouldBeNull();
        response.Message.ShouldContain("limit czasu");
    }

    private sealed class SyncProgress(List<RepairProgress> items) : IProgress<RepairProgress>
    {
        public void Report(RepairProgress value) => items.Add(value);
    }

    private sealed class ScriptedAgent(params string[] answers) : IScriptRepairAgent
    {
        private readonly Queue<string> _answers = new(answers);
        public List<RepairAgentRequest> Requests { get; } = [];
        public Action? OnRequest { get; init; }
        public TimeSpan Delay { get; init; }

        public async Task<string> ProposeAsync(RepairAgentRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            OnRequest?.Invoke();
            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, ct);
            ct.ThrowIfCancellationRequested();
            return _answers.Count > 0 ? _answers.Dequeue() : throw new InvalidOperationException("No scripted answer");
        }
    }

    private sealed class FixtureTransport(int status = 200) : IPublicPageTransport
    {
        public ConcurrentQueue<string> Requests { get; } = new();

        public Task<PublicPageResponse> GetAsync(Uri uri, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Enqueue(uri.AbsoluteUri);
            var found = Pages.TryGetValue(uri.PathAndQuery, out var html);
            return Task.FromResult(new PublicPageResponse(status != 200 ? status : found ? 200 : 404,
                new Dictionary<string, string> { ["Content-Type"] = "text/html; charset=utf-8" },
                Encoding.UTF8.GetBytes(html ?? "<title>Not found</title>")));
        }
    }
}
