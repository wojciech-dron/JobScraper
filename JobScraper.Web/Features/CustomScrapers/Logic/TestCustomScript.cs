using System.Text.Json;
using ErrorOr;
using JobScraper.Web.Features.CustomScrapers.Models;
using JobScraper.Web.Features.JobOffers.Scrape.Logic.Common;
using Mediator;

namespace JobScraper.Web.Features.CustomScrapers.Logic;

public partial class TestCustomScript
{
    public record Command(string TestUrl, string Script, ScriptType Type) : IRequest<ErrorOr<Response>>
    {
        public bool DetailsRequired { get; init; } = true;
        public string ListScript { get; init; } = "";
    }

    public record Response(string RawResult)
    {
        public ScriptValidation? Validation { get; init; }
    }

    public enum ScriptType
    {
        List,
        Details,
        Pagination,
    }

    public sealed class Handler(ICustomScriptTester tester) : IRequestHandler<Command, ErrorOr<Response>>
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
        };

        public async ValueTask<ErrorOr<Response>> Handle(Command command, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(command.TestUrl) || string.IsNullOrWhiteSpace(command.Script))
                return Error.Validation("TestUrl and Script are required");

            var result = await tester.TestAsync(new ScriptTestRequest(command.TestUrl, command.Script, command.Type,
                ListScript: command.ListScript, DetailsRequired: command.DetailsRequired), ct);
            var rawResult = result.Validation.RawResult;
            try
            {
                if (result.Validation.FormatErrors.Count == 0 && rawResult.Length > 0)
                    rawResult = command.Type switch
                    {
                        ScriptType.List       => FormatListResult(rawResult),
                        ScriptType.Details    => FormatDetailsResult(rawResult),
                        ScriptType.Pagination when !string.IsNullOrWhiteSpace(command.ListScript)
                                              => FormatScenarioResult(rawResult),
                        ScriptType.Pagination => FormatPaginationResult(rawResult),
                        _                     => rawResult,
                    };
            }
            catch (JsonException) { }
            return new Response(rawResult) { Validation = result.Validation };
        }

        internal static string FormatScenarioResult(string rawResult)
        {
            var summary = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(rawResult, JsonOptions) ?? [];
            var display = summary.ToDictionary(x => x.Key, x => (object?)x.Value);
            if (summary.TryGetValue("FirstOffer", out var offer) && offer.ValueKind == JsonValueKind.Object)
                display["FirstOffer"] = JsonSerializer.Deserialize<JsonElement>(FormatListResult($"[{offer.GetRawText()}]"))[0];
            return JsonSerializer.Serialize(display, JsonOptions);
        }

        private static string FormatListResult(string rawResult)
        {
            var items = JsonSerializer.Deserialize<CustomJobData[]>(rawResult, JsonOptions) ?? [];

            var enriched = items.Select(d =>
            {
                var salaryMin = d.SalaryMinMonth;
                var salaryMax = d.SalaryMaxMonth;
                var currency = d.SalaryCurrency;
                var salaryParsed = false;

                if (!salaryMin.HasValue && !string.IsNullOrEmpty(d.SalaryToParse))
                    salaryParsed = SalaryParser.TryParseSalary(d.SalaryToParse, out salaryMin, out salaryMax, out currency);

                return new
                {
                    d.Title,
                    d.Url,
                    d.CompanyName,
                    d.Location,
                    d.Description,
                    d.OfferKeywords,
                    d.SalaryToParse,
                    SalaryMinMonth = salaryMin ?? d.SalaryMinMonth,
                    SalaryMaxMonth = salaryMax ?? d.SalaryMaxMonth,
                    SalaryCurrency = currency  ?? d.SalaryCurrency,
                    SalaryParsed = salaryParsed,
                };
            }).ToArray();

            return JsonSerializer.Serialize(enriched, JsonOptions);
        }

        private static string FormatDetailsResult(string rawResult)
        {
            var data = JsonSerializer.Deserialize<CustomDetailsData>(rawResult, JsonOptions);
            return JsonSerializer.Serialize(data, JsonOptions);
        }

        private static string FormatPaginationResult(string rawResult)
        {
            var data = JsonSerializer.Deserialize<CustomPaginationResult>(rawResult, JsonOptions);
            return JsonSerializer.Serialize(data, JsonOptions);
        }

    }
}
