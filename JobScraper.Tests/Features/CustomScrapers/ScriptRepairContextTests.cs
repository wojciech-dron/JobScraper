using JobScraper.Web.Features.CustomScrapers.Logic;
using JobScraper.Web.Features.CustomScrapers.Models;
using Shouldly;

namespace JobScraper.Tests.Features.CustomScrapers;

public class ScriptRepairContextTests
{
    [Fact]
    public void ContextEquality_ShouldIncludeAllScriptsDetailsFlagAndTestUrls()
    {
        var original = CreateContext();

        (original with { ListScript = "changed" }).ShouldNotBe(original);
        (original with { DetailsScript = "changed" }).ShouldNotBe(original);
        (original with { PaginationScript = "changed" }).ShouldNotBe(original);
        (original with { DetailsRequired = false }).ShouldNotBe(original);
        (original with { ListUrl = "https://example.com/other-jobs" }).ShouldNotBe(original);
        (original with { DetailsUrl = "https://example.com/other-job" }).ShouldNotBe(original);
        (original with { Type = TestCustomScript.ScriptType.Pagination }).ShouldNotBe(original);
        CreateContext().ShouldBe(original);
    }

    [Theory]
    [InlineData(TestCustomScript.ScriptType.List, "https://example.com/jobs", "list script")]
    [InlineData(TestCustomScript.ScriptType.Pagination, "https://example.com/jobs", "pagination script")]
    [InlineData(TestCustomScript.ScriptType.Details, "https://example.com/job/1", "details script")]
    public void Context_ShouldResolveTargetScriptAndTestUrl(
        TestCustomScript.ScriptType type,
        string expectedUrl,
        string expectedScript)
    {
        var context = CreateContext() with { Type = type };

        context.TestUrl.ShouldBe(expectedUrl);
        context.OriginalScript.ShouldBe(expectedScript);
    }

    [Theory]
    [InlineData(TestCustomScript.ScriptType.List)]
    [InlineData(TestCustomScript.ScriptType.Details)]
    [InlineData(TestCustomScript.ScriptType.Pagination)]
    public void ProposalAcceptance_ShouldReturnOnlyTheTargetEditorChangeWhenContextMatches(
        TestCustomScript.ScriptType type)
    {
        var context = CreateContext() with { Type = type };
        var proposal = new ScriptRepairProposal("proposed code", "explanation", []);

        var change = context.GetAcceptedChange(context, proposal);

        change.ShouldNotBeNull();
        change.Value.Type.ShouldBe(type);
        change.Value.Code.ShouldBe("proposed code");
        context.GetAcceptedChange(context with { ListScript = "edited during repair" }, proposal).ShouldBeNull();
    }

    private static ScriptRepairContext CreateContext() => new(
        TestCustomScript.ScriptType.List,
        "list script",
        "details script",
        "pagination script",
        true,
        "https://example.com/jobs",
        "https://example.com/job/1");
}
