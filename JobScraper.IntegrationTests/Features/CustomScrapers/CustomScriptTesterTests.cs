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
using Microsoft.Extensions.Options;

namespace JobScraper.IntegrationTests.Features.CustomScrapers;

public class CustomScriptTesterTests(BaseTestingFixture fixture, ITestOutputHelper outputHelper)
    : IntegrationTestBase(fixture, outputHelper)
{
    private const string ListScript = """
        () => JSON.stringify([...document.querySelectorAll('.offer')].map(x => ({
            Title: x.querySelector('a').textContent, Url: x.querySelector('a').href,
            SalaryToParse: '10 000 - 15 000 PLN'
        })))
        """;

    private const string Html = """
        <!doctype html><title>Job board</title>
        <article class="offer"><a href="/job/1?token=private">Software developer</a></article>
        <form><input value="sensitive-form-value"><textarea>private-message</textarea></form>
        <script>const secret = 'secret-script-content';</script>
        <div data-api-key="private-attribute">admin@example.com token=secret-token-value</div>
        """;

    private Task<CustomScriptTester> CreateTesterAsync(FixtureTransport transport, double timeoutSeconds = 10)
    {
        Scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, CurrentUserName)], "Test")),
        };
        return CreateAsync();

        async Task<CustomScriptTester> CreateAsync()
        {
            if (!await DbContext.ScraperConfigs.AnyAsync(CancellationToken))
            {
                ObjectMother.CreateScraperConfig();
                await ObjectMother.SaveChangesAsync();
            }
            return new CustomScriptTester(
                Scope.ServiceProvider.GetRequiredService<IDbContextFactory<JobsDbContext>>(),
                Scope.ServiceProvider.GetRequiredService<IOptions<AppSettings>>(),
                Options.Create(new ScriptTestOptions { Timeout = TimeSpan.FromSeconds(timeoutSeconds) }),
                transport,
                Scope.ServiceProvider.GetRequiredService<ScriptContractValidator>());
        }
    }

    private static ScriptTestRequest Request(string script = ListScript, TestCustomScript.ScriptType type = TestCustomScript.ScriptType.List) =>
        new("https://example.com/jobs", script, type);

    [Fact]
    public async Task Handler_ShouldUseUnsavedScript_PreserveSalaryAndDiagnostics_WithoutSaving()
    {
        var saved = ObjectMother.CreateCustomScraperConfig(listScraperScript: "saved code");
        await ObjectMother.SaveChangesAsync();
        var historyCount = await DbContext.CustomScraperScriptHistories.CountAsync(CancellationToken);
        var tester = await CreateTesterAsync(new FixtureTransport());
        Scope.ServiceProvider.GetRequiredService<ICustomScriptTester>().ShouldBeOfType<CustomScriptTester>();
        var handler = new TestCustomScript.Handler(tester);

        var result = await handler.Handle(new TestCustomScript.Command("https://example.com/jobs", ListScript, TestCustomScript.ScriptType.List), CancellationToken);

        result.IsError.ShouldBeFalse();
        var validation = result.Value.Validation.ShouldNotBeNull();
        validation.IsValid.ShouldBeTrue(string.Join("; ", validation.ExecutionErrors.Concat(validation.PageAccessErrors)));
        using var display = JsonDocument.Parse(result.Value.RawResult);
        display.RootElement[0].GetProperty("SalaryMinMonth").GetInt32().ShouldBe(10_000);
        display.RootElement[0].GetProperty("SalaryMaxMonth").GetInt32().ShouldBe(15_000);
        display.RootElement[0].GetProperty("SalaryParsed").GetBoolean().ShouldBeTrue();
        validation.RawResult.ShouldContain("Software developer");
        ResetServiceScope();
        (await DbContext.CustomScraperConfigs.SingleAsync(x => x.Id == saved.Id, CancellationToken)).ListScraperScript.ShouldBe("saved code");
        (await DbContext.CustomScraperScriptHistories.CountAsync(CancellationToken)).ShouldBe(historyCount);
    }

    [Fact]
    public async Task Snapshot_ShouldExcludeScriptsFormsAttributesAndSecrets()
    {
        var tester = await CreateTesterAsync(new FixtureTransport());
        var result = await tester.TestAsync(Request(), CancellationToken);
        result.Validation.IsValid.ShouldBeTrue(string.Join("; ", result.Validation.ExecutionErrors.Concat(result.Validation.PageAccessErrors)));
        result.DomSnapshot.ShouldContain("class=\"offer\"");
        foreach (var secret in new[] { "sensitive-form-value", "private-message", "secret-script-content", "private-attribute", "secret-token-value", "admin@example.com", "?token=" })
            result.DomSnapshot.ShouldNotContain(secret);
        result.DomSnapshot.Length.ShouldBeLessThanOrEqualTo(DomSnapshotSanitizer.MaxLength);
    }

    [Fact]
    public async Task EachTest_ShouldStartWithoutCookiesOrStorage()
    {
        var tester = await CreateTesterAsync(new FixtureTransport());
        var first = await tester.TestAsync(Request("""
            () => { document.cookie = 'session=private'; localStorage.setItem('secret', 'private');
                sessionStorage.setItem('secret', 'private'); return JSON.stringify([{Title:'Developer',Url:'https://example.com/job'}]); }
            """), CancellationToken);
        first.Validation.IsValid.ShouldBeTrue();
        var second = await tester.TestAsync(Request("""
            () => JSON.stringify([{Title: !document.cookie && !localStorage.length && !sessionStorage.length ? 'clean' : '', Url:'https://example.com/job'}])
            """), CancellationToken);
        second.Validation.IsValid.ShouldBeTrue();
        second.Validation.RawResult.ShouldContain("clean");
    }

    [Theory]
    [InlineData("() => ({ Title: 'not JSON' })", "format")]
    [InlineData("() => 'invalid json'", "format")]
    [InlineData("() => 'x'.repeat(256001)", "format")]
    [InlineData("() => document.querySelector('.missing').textContent", "execution")]
    [InlineData("() => JSON.stringify([])", "quality")]
    public async Task InvalidScript_ShouldReturnCategorizedDiagnostics(string script, string category)
    {
        var tester = await CreateTesterAsync(new FixtureTransport());
        var result = await tester.TestAsync(Request(script), CancellationToken);
        result.Validation.IsValid.ShouldBeFalse();
        result.Validation.PageUnavailable.ShouldBeFalse();
        var errors = category switch
        {
            "format" => result.Validation.FormatErrors,
            "execution" => result.Validation.ExecutionErrors,
            _ => result.Validation.QualityIssues,
        };
        errors.ShouldNotBeEmpty();
        result.DomSnapshot.ShouldNotBeEmpty();
    }

    [Theory]
    [InlineData(403, "<title>Forbidden</title>")]
    [InlineData(429, "<title>Too many requests</title>")]
    [InlineData(200, "<title>Verify you are human</title><div data-sitekey='challenge'></div>")]
    public async Task AccessBlocked_ShouldNotBeReportedAsBadScript(int status, string html)
    {
        var tester = await CreateTesterAsync(new FixtureTransport(status, html));
        var result = await tester.TestAsync(Request("() => { throw new Error('must not run'); }"), CancellationToken);
        result.Validation.PageUnavailable.ShouldBeTrue();
        result.Validation.ExecutionErrors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("http://127.0.0.1/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("data:text/html,test")]
    public async Task InvalidNavigation_ShouldBeBlockedBeforeBrowserOrTransport(string url)
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);
        var result = await tester.TestAsync(Request() with { Url = url }, CancellationToken);
        result.Validation.PageUnavailable.ShouldBeTrue();
        transport.Requests.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("file:///etc/passwd")]
    public async Task Redirect_ShouldNotReachUnsafeTarget(string target)
    {
        var transport = new FixtureTransport(302, "", new Dictionary<string, string> { ["Location"] = target });
        var tester = await CreateTesterAsync(transport);
        var result = await tester.TestAsync(Request(), CancellationToken);
        result.Validation.PageUnavailable.ShouldBeTrue();
        transport.Requests.ShouldBe(["https://example.com/jobs"]);
    }

    [Theory]
    [InlineData("async () => { await fetch('http://127.0.0.1/private').catch(() => {}); return JSON.stringify([]); }")]
    [InlineData("async () => { await fetch('/mutate', {method:'POST', body:'danger'}).catch(() => {}); return JSON.stringify([]); }")]
    public async Task UnsafeResourceRequests_ShouldBeBlockedBeforeTransport(string script)
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);
        var result = await tester.TestAsync(Request(script), CancellationToken);
        result.Validation.IsValid.ShouldBeFalse();
        transport.Requests.ShouldBe(["https://example.com/jobs"]);
    }

    [Fact]
    public async Task BlockedNonGetRequest_ShouldReportSanitizedRequestLocation()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);

        var result = await tester.TestAsync(Request("""
            async () => {
                await fetch('https://analytics.example/collect?token=private-token-value', { method: 'POST', body: 'private-body' }).catch(() => {});
                return JSON.stringify([]);
            }
            """), CancellationToken);

        result.Validation.PageAccessErrors.ShouldContain(x =>
            x.Contains("method=POST") && x.Contains("host=analytics.example") && x.Contains("path=/collect"));
        result.Validation.PageAccessErrors.ShouldNotContain(x =>
            x.Contains("private-token-value") || x.Contains("private-body") || x.Contains("token="));
        transport.Requests.ShouldBe(["https://example.com/jobs"]);
    }

    [Fact]
    public async Task AnalyticsBeacon_ShouldBeSkippedWithoutBlockingThePage()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);

        var result = await tester.TestAsync(Request("""
            async () => {
                navigator.sendBeacon('https://analytics.tiktok.com/api/v2/pixel?token=private-token-value', 'private-body');
                await new Promise(resolve => setTimeout(resolve, 50));
                return JSON.stringify([{ Title: 'Developer', Url: 'https://example.com/job/1', SalaryToParse: '10 000 PLN' }]);
            }
            """), CancellationToken);

        result.Validation.IsValid.ShouldBeTrue(string.Join("; ", result.Validation.PageAccessErrors));
        result.Validation.PageAccessErrors.ShouldBeEmpty();
        transport.Requests.ShouldBe(["https://example.com/jobs"]);
    }

    [Fact]
    public async Task BypassChannelsAndPopups_ShouldBeUnavailable()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);
        var result = await tester.TestAsync(Request("""
            () => JSON.stringify([{Title: [WebSocket,WebTransport,RTCPeerConnection,Worker,SharedWorker].every(x => x === undefined)
                && open('https://example.com/popup') === null ? 'isolated' : '', Url:'https://example.com/job'}])
            """), CancellationToken);
        result.Validation.IsValid.ShouldBeTrue(string.Join("; ", result.Validation.ExecutionErrors.Concat(result.Validation.PageAccessErrors)));
        transport.Requests.ShouldBe(["https://example.com/jobs"]);
    }

    [Fact]
    public async Task InfiniteJavaScript_ShouldTimeOut_CloseBrowser_AndAllowNextTest()
    {
        var tester = await CreateTesterAsync(new FixtureTransport(), 3);
        var result = await tester.TestAsync(Request("() => { while (true) {} }"), CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken);
        result.Validation.ExecutionErrors.ShouldContain(x => x.Contains("limit czasu"));
        var next = await tester.TestAsync(Request(), CancellationToken);
        next.Validation.IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task Cancellation_ShouldStopRunningJavaScript_AndPropagate()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        var running = tester.TestAsync(Request("async () => { await fetch('/started'); while (true) {} }"), cts.Token);
        await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(8), CancellationToken);
        await Task.Delay(100, CancellationToken);
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(6), CancellationToken));
        (await tester.TestAsync(Request(), CancellationToken)).Validation.IsValid.ShouldBeTrue();
    }

    [Fact]
    public async Task PreCancelledTest_ShouldNotStartBrowserOrTransport()
    {
        var transport = new FixtureTransport();
        var tester = await CreateTesterAsync(transport);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => tester.TestAsync(Request(), cts.Token));
        transport.Requests.ShouldBeEmpty();
    }

    private sealed class FixtureTransport(int status = 200, string html = Html, IReadOnlyDictionary<string, string>? headers = null) : IPublicPageTransport
    {
        public ConcurrentQueue<string> Requests { get; } = new();
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PublicPageResponse> GetAsync(Uri uri, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Enqueue(uri.AbsoluteUri);
            if (uri.AbsolutePath == "/started") Started.TrySetResult();
            return Task.FromResult(new PublicPageResponse(status,
                headers ?? new Dictionary<string, string> { ["Content-Type"] = "text/html; charset=utf-8" }, Encoding.UTF8.GetBytes(html)));
        }
    }
}
