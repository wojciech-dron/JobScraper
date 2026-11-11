using JobScraper.Web.Features.CustomScrapers.Logic;

namespace JobScraper.Web.Features.CustomScrapers.Models;

public record ScriptValidation(
    string RawResult,
    IReadOnlyList<string> ExecutionErrors,
    IReadOnlyList<string> FormatErrors,
    IReadOnlyList<string> QualityIssues,
    IReadOnlyList<string> PageAccessErrors,
    IReadOnlyList<string> Warnings)
{
    public bool IsValid => ExecutionErrors.Count == 0 && FormatErrors.Count == 0 &&
        QualityIssues.Count == 0 && PageAccessErrors.Count == 0;

    public bool PageUnavailable => PageAccessErrors.Count > 0;

    public static ScriptValidation Failure(string message) => new("", [message], [], [], [], []);
}

public record ScriptTestRequest(
    string Url,
    string Script,
    TestCustomScript.ScriptType Type,
    string ListScript = "",
    string PaginationScript = "",
    string DetailsScript = "",
    bool DetailsRequired = true,
    int PageNumber = 1);

public record ScriptTestResult(ScriptValidation Validation, string DomSnapshot = "");

public interface ICustomScriptTester
{
    Task<ScriptTestResult> TestAsync(ScriptTestRequest request, CancellationToken ct);
    Task<ScriptTestResult> TestScenarioAsync(ScriptTestRequest request, CancellationToken ct);
}