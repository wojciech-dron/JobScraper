using System.Text.Json;
using ErrorOr;
using JobScraper.Web.Features.CustomScrapers.Models;
using Mediator;

namespace JobScraper.Web.Features.CustomScrapers.Logic;

public partial class TestFullScenario
{
    public record Command(
        string ListUrl,
        string ListScript,
        string PaginationScript,
        string DetailsScript
    ) : IRequest<ErrorOr<TestCustomScript.Response>>
    {
        public bool DetailsRequired { get; init; } = true;
    }

    public sealed partial class Handler(
        ICustomScriptTester tester,
        ILogger<Handler> logger) : IRequestHandler<Command, ErrorOr<TestCustomScript.Response>>
    {
        [LoggerMessage(LogLevel.Information, "Testing full scenario against {ListUrl}")]
        private static partial void LogTesting(ILogger logger, string listUrl);

        public async ValueTask<ErrorOr<TestCustomScript.Response>> Handle(Command command, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(command.ListUrl) || string.IsNullOrWhiteSpace(command.ListScript))
                return Error.Validation("ListUrl and ListScript are required");

            LogTesting(logger, command.ListUrl);

            var result = await tester.TestScenarioAsync(new ScriptTestRequest(
                command.ListUrl,
                command.ListScript,
                TestCustomScript.ScriptType.List,
                command.ListScript,
                command.PaginationScript ?? "",
                command.DetailsScript ?? "",
                command.DetailsRequired), ct);

            var rawResult = result.Validation.RawResult;
            try
            {
                if (rawResult.Length > 0)
                    rawResult = TestCustomScript.Handler.FormatScenarioResult(rawResult);
            }
            catch (JsonException) { }

            return new TestCustomScript.Response(rawResult) { Validation = result.Validation };
        }
    }
}
