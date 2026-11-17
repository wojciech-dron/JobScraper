using System.Diagnostics;
using JobScraper.Web.Common.Entities;
using JobScraper.Web.Common.Models;
using JobScraper.Web.Features.AiSummary.Logic;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.Common;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.Custom;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.Indeed;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.Jjit;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.NoFluffJobs;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.Olx;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.PracujPl;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.RocketJobs;
using JobScraper.Web.Modules.Logging;
using JobScraper.Web.Modules.Persistence;
using JobScraper.Web.Modules.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;
using Serilog.Context;
using TickerQ.Utilities.Base;

namespace JobScraper.Web.Features.JobOffers.Scrape;

public record struct ScrapeRequest(string Owner);

public sealed partial class ScrapeHandler(
    IMediator mediator,
    UserProvider userProvider,
    JobsDbContext dbContext,
    IOptions<AppSettings> appSettings,
    ILogger<ScrapeHandler> logger
)
{
    public const string FunctionName = "ScrapeJobs";
    public static readonly SemaphoreSlim ScrapeSemaphore = new(1, 1);

    [TickerFunction(FunctionName)]
    public async Task ScrapeJobs(TickerFunctionContext<ScrapeRequest> context, CancellationToken cancellationToken)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        var result = JobScraperMetrics.ScrapeResultFailed;

        try
        {
            using var activity = new Activity(FunctionName).Start();

            dbContext.CurrentUserName = context.Request.Owner;
            userProvider.UserName = context.Request.Owner;

            using var userNameScope = LogContext.PushProperty("UserName", userProvider.UserName);

            var config = await dbContext.ScraperConfigs.FirstOrDefaultAsync(cancellationToken);
            if (config is null)
            {
                result = JobScraperMetrics.ScrapeResultSkipped;
                return;
            }

            LogScrapingInProgress(context.Request.Owner);

            var newOffersCount = await ScrapeLists(config.Sources, cancellationToken);
            if (newOffersCount == -1)
                throw new ApplicationException("Scrape semaphore is locked");

            LogScrapedNewOffersFromLists(newOffersCount);

            var detailUrls = await ScrapeDetails(config.Sources, cancellationToken);
            if (detailUrls is null)
                throw new ApplicationException("Scrape semaphore is locked");

            logger.LogInformation("Scraping completed successfully");

            await ScheduleAiSummary();
            result = JobScraperMetrics.ScrapeResultCompleted;
        }
        finally
        {
            JobScraperMetrics.RecordScrapeRun(result, Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds);
        }
    }

    public async Task<int> ScrapeLists(IEnumerable<SourceConfig> sources,
        CancellationToken cancellationToken = default)
    {
        using var userNameScope = LogContext.PushProperty("UserName", userProvider.UserName);

        var offersCount = 0;
        var entered = await ScrapeSemaphore.WaitAsync(TimeSpan.FromMinutes(3), cancellationToken);
        if (!entered)
            return -1;

        try
        {
            var enableLegacy = appSettings.Value.EnableLegacyScrapers;
            var listCommands = sources
                .Where(s => !s.Disabled)
                .Select<SourceConfig, ScrapeCommand>(source => enableLegacy ? source.DataOrigin switch
                {
                    DataOrigins.Indeed      => new IndeedListScraper.Command(source),
                    DataOrigins.JustJoinIt  => new JjitListScraper.Command(source),
                    DataOrigins.NoFluffJobs => new NoFluffJobsListScraper.Command(source),
                    DataOrigins.PracujPl    => new PracujPlListScraper.Command(source),
                    DataOrigins.RocketJobs  => new RocketJobsListScraper.Command(source),
                    DataOrigins.Olx         => new OlxListScraper.Command(source),
                    _                       => new CustomListScraper.Command(source),
                } : new CustomListScraper.Command(source))
                .ToArray();

            for (var idx = 0; idx < listCommands.Length; idx++)
            {
                var command = listCommands[idx];
                LogScrapingListPages(idx + 1, listCommands.Length);

                try
                {
                    var result = await mediator.Send(command, cancellationToken);
                    offersCount += result.ScrapedOffersCount;
                }
                catch (PlaywrightException e)
                {
                    logger.LogWarning(e,
                        "PlaywrightException occurred while scraping lists. Skipping command {CommandType}",
                        command.GetType().FullName);
                }
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "Unexpected exception occurred while scraping lists. skipping scraping lists...");
        }
        finally
        {
            ScrapeSemaphore.Release();
        }

        return offersCount;
    }

    public async Task<string[]?> ScrapeDetails(IEnumerable<SourceConfig> sources,
        CancellationToken cancellationToken = default)
    {
        using var userNameScope = LogContext.PushProperty("UserName", userProvider.UserName);

        var offersScraped = new List<string>();
        var entered = await ScrapeSemaphore.WaitAsync(TimeSpan.FromMinutes(10), cancellationToken);
        if (!entered)
            return null;

        try
        {
            var enableLegacy = appSettings.Value.EnableLegacyScrapers;
            var detailsCommands = sources
                .Where(s => !s.Disabled)
                .Select<SourceConfig, ScrapeCommand?>(source => enableLegacy ? source.DataOrigin switch
                {
                    DataOrigins.Indeed      => new IndeedDetailsScraper.Command(source),
                    DataOrigins.JustJoinIt  => new JjitDetailsScraper.Command(source),
                    DataOrigins.NoFluffJobs => new NoFluffJobsDetailsScraper.Command(source),
                    DataOrigins.RocketJobs  => new RocketJobsDetailsScraper.Command(source),
                    DataOrigins.PracujPl    => null,
                    DataOrigins.Olx         => null,
                    _                       => new CustomDetailsScraper.Command(source),
                } : new CustomDetailsScraper.Command(source))
                .Where(c => c is not null)
                .ToArray();

            for (var idx = 0; idx < detailsCommands.Length; idx++)
            {
                var command = detailsCommands[idx]!;
                LogScrapingDetails(idx + 1, detailsCommands.Length);

                try
                {
                    var result = await mediator.Send(command, cancellationToken);
                    offersScraped.AddRange(result.OffersUrls);
                }
                catch (PlaywrightException e)
                {
                    logger.LogWarning(e,
                        "PlaywrightException occurred while scraping details. Skipping command {CommandType}",
                        command.GetType().FullName);
                }
            }

            var aiSummaryEnabled = dbContext.AiSummaryConfigs.Any(x => x.AiSummaryEnabled == true);
            if (aiSummaryEnabled)
            {
                await MarkOffersForAiSummary(offersScraped);
                await dbContext.SaveChangesAsync(cancellationToken);
            }
        }
        catch (Exception e)
        {
            logger.LogError(e, "Unexpected exception occurred while scraping details. skipping scraping details...");
        }
        finally
        {
            ScrapeSemaphore.Release();
        }

        return offersScraped.ToArray();
    }

    private async Task ScheduleAiSummary()
    {
        var aiSummaryEnabled = dbContext.AiSummaryConfigs.Any(x => x.AiSummaryEnabled == true);
        if (!aiSummaryEnabled)
            return;

        dbContext.ScheduleAiSummary(DateTime.UtcNow.AddMinutes(1));

        await dbContext.SaveChangesAsync();
    }

    private async Task MarkOffersForAiSummary(IEnumerable<string> offerUrls)
    {
        var offers = await dbContext.UserOffers
            .Where(uo => uo.HideStatus != HideStatus.Hidden)
            .Where(uo => offerUrls.Contains(uo.OfferUrl))
            .ToArrayAsync();

        foreach (var offer in offers)
            offer.AiSummaryStatus = AiSummaryStatus.Marked;
    }

    [LoggerMessage(LogLevel.Information, "Scraping list pages of source {index}/{commandsCount}")]
    partial void LogScrapingListPages(int index, int commandsCount);

    [LoggerMessage(LogLevel.Information, "Scraping details pages of source {index}/{commandsCount}")]
    partial void LogScrapingDetails(int index, int commandsCount);

    [LoggerMessage(LogLevel.Information, "Scraped new {newOffersCount} list jobs. Scraping details")]
    partial void LogScrapedNewOffersFromLists(int newOffersCount);

    [LoggerMessage(LogLevel.Information, "Scraping in progress for user {UserName}")]
    partial void LogScrapingInProgress(string UserName);
}
