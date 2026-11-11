using JobScraper.IntegrationTests.Host.HttpMocks;
using JobScraper.IntegrationTests.Host.Persistence;
using JobScraper.IntegrationTests.Host.Services;
using JobScraper.Web.Features.CustomScrapers.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace JobScraper.IntegrationTests.Host;

/// <summary> Host builder (services, DI and configuration) for integration tests </summary>
internal sealed class WebApiTestFactory(string connectionString) : WebApplicationFactory<Program>
{
    private readonly TestLoggerProvider testLoggerProvider = new();
    private SqliteConnection? keepAliveConnection;

    public ITestOutputHelper? TestOutput
    {
        set => testLoggerProvider.TestOutput = value;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureLogging(loggingBuilder =>
        {
            loggingBuilder.ClearProviders();
            loggingBuilder.SetMinimumLevel(LogLevel.Error);
            loggingBuilder.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Information); // sql queries from ef in test output
            loggingBuilder.AddProvider(testLoggerProvider);
        });

        builder.ConfigureAppConfiguration(config =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["AppSettings:TickerQ:DisableJobs"] = "true",
            });
        });

        builder.ConfigureServices(s =>
        {
            keepAliveConnection = s.AddTestPersistence(connectionString);
            s.MockAllHttpClients();
            s.AddTimeProviderMock();
            s.AddObjectMother();
            s.AddSingleton(_ =>
            {
                var agent = Substitute.For<IScriptRepairAgent>();
                agent.ProposeAsync(Arg.Any<RepairAgentRequest>(), Arg.Any<CancellationToken>())
                    .Returns(Task.FromException<string>(new InvalidOperationException("Configure the AI boundary explicitly before testing repair.")));
                return agent;
            });

            s.AddAuthentication(TestAuthHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                    TestAuthHandler.SchemeName,
                    _ =>
                    { });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;

        keepAliveConnection?.Dispose();
        keepAliveConnection = null;
    }
}
