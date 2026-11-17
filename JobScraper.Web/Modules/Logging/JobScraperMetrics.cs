using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace JobScraper.Web.Modules.Logging;

internal static class JobScraperMetrics
{
    internal const string MeterName = "JobScraper.Web";
    internal const string ScrapeResultCompleted = "completed";
    internal const string ScrapeResultFailed = "failed";
    internal const string ScrapeResultSkipped = "skipped";

    private static readonly Meter _meter = new(MeterName);
    private static readonly Counter<long> _scrapeRuns = _meter.CreateCounter<long>("jobscraper.scrape.runs");

    private static readonly Histogram<double> _scrapeDuration =
        _meter.CreateHistogram<double>("jobscraper.scrape.duration", "s");

    internal static void RecordScrapeRun(string result, double durationSeconds)
    {
        var tags = new TagList { { "result", result } };
        _scrapeRuns.Add(1, tags);
        _scrapeDuration.Record(durationSeconds, tags);
    }
}
