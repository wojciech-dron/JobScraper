using JobScraper.Web.Features.CustomScrapers.Logic;

namespace JobScraper.Web.Features.CustomScrapers.Models;

public sealed record ScriptRepairContext(
    TestCustomScript.ScriptType Type,
    string ListScript,
    string? DetailsScript,
    string? PaginationScript,
    bool DetailsRequired,
    string? ListUrl,
    string? DetailsUrl)
{
    public string OriginalScript => Type switch
    {
        TestCustomScript.ScriptType.List => ListScript,
        TestCustomScript.ScriptType.Details => DetailsScript ?? "",
        TestCustomScript.ScriptType.Pagination => PaginationScript ?? "",
        _ => throw new ArgumentOutOfRangeException(nameof(Type)),
    };

    public string TestUrl => Type == TestCustomScript.ScriptType.Details
        ? DetailsUrl ?? ""
        : ListUrl ?? "";

    public (TestCustomScript.ScriptType Type, string Code)? GetAcceptedChange(
        ScriptRepairContext current, ScriptRepairProposal proposal) =>
        this == current ? (Type, proposal.Code) : null;
}
