using System.Text.Json;
using ErrorOr;
using JobScraper.Web.Features.CustomScrapers.Models;
using JobScraper.Web.Integration.AiProvider;
using Mediator;
using Microsoft.Extensions.Options;

namespace JobScraper.Web.Features.CustomScrapers.Logic;

public class RepairCustomScript
{
    public const int MaxAttempts = 3;

    public record Command(
        string TestUrl,
        string Script,
        TestCustomScript.ScriptType Type,
        string ProviderName,
        string ListUrl = "",
        string ListScript = "",
        string PaginationScript = "",
        string DetailsScript = "",
        bool DetailsRequired = true,
        IProgress<RepairProgress>? Progress = null) : IRequest<ErrorOr<Response>>;

    public record Response(
        bool Success,
        ScriptRepairProposal? Proposal,
        ScriptValidation OriginalValidation,
        ScriptValidation FinalValidation,
        IReadOnlyList<RepairAttempt> Attempts,
        string Message);

    public sealed class Handler(
        ICustomScriptTester tester,
        IScriptRepairAgent agent,
        IOptions<AiProvidersConfig> providers,
        IOptions<ScriptTestOptions> options,
        ILogger<Handler> logger) : IRequestHandler<Command, ErrorOr<Response>>
    {
        public async ValueTask<ErrorOr<Response>> Handle(Command command, CancellationToken ct)
        {
            if (!Enum.IsDefined(command.Type) || !Uri.TryCreate(command.TestUrl, UriKind.Absolute, out var url) ||
                url.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(command.Script) ||
                command.Script.Length > 10_000)
                return Error.Validation(description: "Wymagany jest URL HTTP(S) i skrypt o długości do 10 000 znaków.");

            if (string.IsNullOrWhiteSpace(command.ProviderName) ||
                !providers.Value.TryGetValue(command.ProviderName, out var provider) ||
                string.IsNullOrWhiteSpace(provider.ApiKey) || string.IsNullOrWhiteSpace(provider.ModelId) ||
                !Uri.TryCreate(provider.BaseUrl, UriKind.Absolute, out _))
                return Error.Validation(description: "Wybierz skonfigurowanego dostawcę AI.");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(options.Value.RepairTimeout);
            var token = timeout.Token;
            var attempts = new List<RepairAttempt>();
            var original = ScriptValidation.Failure("Nie ukończono testu oryginalnego skryptu.");
            var current = original;
            var script = command.Script;
            var snapshot = "";

            try
            {
                command.Progress?.Report(new RepairProgress(0, "Testowanie bieżącego skryptu i pobieranie DOM"));
                var baseline = await tester.TestAsync(CreateTest(command, script), token);
                original = current = baseline.Validation;
                snapshot = baseline.DomSnapshot;
                if (current.PageUnavailable)
                    return Failed("Strona jest niedostępna lub blokuje dostęp. Naprawa nie została uruchomiona.");

                // Diagnostics of the last real test; an invalid AI answer must not replace them.
                var feedback = current;

                for (var attempt = 1; attempt <= MaxAttempts; attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    command.Progress?.Report(new RepairProgress(attempt, "Generowanie poprawki"));
                    ScriptRepairProposal proposal;
                    try
                    {
                        var answer = await agent.ProposeAsync(new RepairAgentRequest(
                            command.ProviderName, command.Type, command.TestUrl, script,
                            GetContract(command.Type, command.DetailsRequired), feedback, snapshot, attempt), token);
                        proposal = ScriptRepairProposal.Parse(answer);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Scraper repair proposal failed on attempt {Attempt}", attempt);
                        var invalidAnswer = ex is JsonException or ArgumentException;
                        current = ScriptValidation.Failure(invalidAnswer
                            ? "Odpowiedź AI nie spełnia kontraktu: " + ex.Message
                            : "Nie udało się uzyskać odpowiedzi dostawcy AI.");
                        attempts.Add(new RepairAttempt(attempt, current));
                        if (invalidAnswer)
                            feedback = feedback with
                            {
                                Warnings = [..feedback.Warnings, $"Previous answer was rejected: {ex.Message} Respond with the required JSON object only."],
                            };
                        continue;
                    }

                    script = proposal.Code;
                    command.Progress?.Report(new RepairProgress(attempt, "Testowanie poprawki w nowej sesji przeglądarki"));
                    var test = await tester.TestAsync(CreateTest(command, script), token);
                    current = test.Validation;
                    if (test.DomSnapshot.Length > 0)
                        snapshot = test.DomSnapshot;

                    if (current.IsValid && !string.IsNullOrWhiteSpace(command.ListUrl) &&
                        !string.IsNullOrWhiteSpace(command.Type == TestCustomScript.ScriptType.List ? script : command.ListScript))
                    {
                        command.Progress?.Report(new RepairProgress(attempt, "Sprawdzanie scenariusza lista → paginacja → szczegóły"));
                        var scenario = await tester.TestScenarioAsync(CreateScenario(command, script), token);
                        current = scenario.Validation;
                    }

                    feedback = current;
                    attempts.Add(new RepairAttempt(attempt, current));
                    if (current.IsValid)
                        return new Response(true, proposal, original, current, attempts,
                            "Propozycja przeszła walidację. Porównaj kod i zaakceptuj zmianę; zapis wymaga przycisku Save.");
                    if (current.PageUnavailable)
                        return Failed("Nie można zweryfikować poprawki: strona jest niedostępna lub blokuje dostęp.");
                }

                return Failed("Żadna z trzech prób nie przeszła walidacji. Bieżący skrypt nie został zmieniony.");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                current = ScriptValidation.Failure("Przekroczono łączny limit czasu naprawy.");
                return Failed($"Przekroczono limit czasu naprawy ({options.Value.RepairTimeout.TotalMinutes:0.#} min). Bieżący skrypt nie został zmieniony.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Scraper repair validation failed");
                current = ScriptValidation.Failure("Nie udało się ukończyć testu skryptu.");
                return Failed("Naprawa nie została ukończona. Bieżący skrypt nie został zmieniony.");
            }

            Response Failed(string message) => new(false, null, original, current, attempts, message);
        }

        private static ScriptTestRequest CreateTest(Command command, string script) => new(
            command.TestUrl, script, command.Type, command.ListScript, command.PaginationScript,
            command.DetailsScript, command.DetailsRequired);

        private static ScriptTestRequest CreateScenario(Command command, string script) => new(
            command.ListUrl, script, command.Type,
            command.Type == TestCustomScript.ScriptType.List ? script : command.ListScript,
            command.Type == TestCustomScript.ScriptType.Pagination ? script : command.PaginationScript,
            command.Type == TestCustomScript.ScriptType.Details ? script : command.DetailsScript,
            command.DetailsRequired);
    }

    public static string GetContract(TestCustomScript.ScriptType type, bool detailsRequired) => type switch
    {
        TestCustomScript.ScriptType.List => "Return a JSON STRING (JSON.stringify) containing an array of objects: " +
            "Title (nonempty string), Url (absolute HTTP(S) URL), CompanyName, Location, Description, " +
            "OfferKeywords (string array), SalaryToParse, SalaryMinMonth (integer), SalaryMaxMonth (integer), SalaryCurrency. " +
            "Optional fields may be null. Extract actual offers; do not fabricate data or hardcode results.",
        TestCustomScript.ScriptType.Details => "Return a JSON STRING (JSON.stringify) containing an object with " +
            "Description (string) and Keywords (string array). " +
            (detailsRequired ? "Description must contain meaningful job details." : "Description may be empty when details are not required."),
        TestCustomScript.ScriptType.Pagination => "Return a JavaScript FUNCTION accepting pageNumber (one-based current page). " +
            "It must return a JSON STRING (JSON.stringify) containing HasNextPage (boolean), NextPageUrl (absolute HTTP(S) URL or null). " +
            "For infinite scrolling, actually load more offers and return HasNextPage=true with NextPageUrl=null. " +
            "Never claim progress without real new offers or navigation. HasNextPage=false is valid only at the end.",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}