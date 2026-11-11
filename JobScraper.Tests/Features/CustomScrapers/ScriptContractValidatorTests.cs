using JobScraper.Web.Features.CustomScrapers.Logic;
using Shouldly;

namespace JobScraper.Tests.Features.CustomScrapers;

public class ScriptContractValidatorTests
{
    private readonly ScriptContractValidator _validator = new();

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("not json")]
    [InlineData("[null]")]
    [InlineData("[{\"Title\":123,\"Url\":\"https://example.com/job\"}]")]
    [InlineData("[{\"Title\":\"Developer\",\"Url\":\"https://example.com/job\",\"OfferKeywords\":[1]}]")]
    public void List_InvalidShape_ShouldReturnFormatErrors(string raw)
    {
        var result = _validator.Validate(raw, TestCustomScript.ScriptType.List);
        result.IsValid.ShouldBeFalse();
        result.FormatErrors.ShouldNotBeEmpty();
        result.RawResult.ShouldBe(raw);
    }

    [Fact]
    public void EmptyList_ShouldBeInconclusive_NotLayoutFailure()
    {
        var result = _validator.Validate("[]", TestCustomScript.ScriptType.List);
        result.IsValid.ShouldBeFalse();
        result.FormatErrors.ShouldBeEmpty();
        result.QualityIssues.ShouldNotBeEmpty();
        result.PageUnavailable.ShouldBeFalse();
        result.Warnings.Single().ShouldContain("nie jest dowodem");
    }

    [Theory]
    [InlineData("/job")]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///etc/passwd")]
    [InlineData("http://localhost/job")]
    [InlineData("http://127.0.0.1/job")]
    [InlineData("https://user:password@example.com/job")]
    public void List_InvalidUrls_ShouldReturnQualityIssues(string url)
    {
        var raw = System.Text.Json.JsonSerializer.Serialize(new[] { new { Title = "Developer", Url = url } });
        _validator.Validate(raw, TestCustomScript.ScriptType.List).QualityIssues.ShouldNotBeEmpty();
    }

    [Fact]
    public void List_ShouldRequireTitle_AndDescriptionWhenDetailsDisabled()
    {
        _validator.Validate("[{\"Title\":\" \",\"Url\":\"https://example.com/job\"}]", TestCustomScript.ScriptType.List)
            .QualityIssues.ShouldNotBeEmpty();
        const string raw = "[{\"Title\":\"Developer\",\"Url\":\"https://example.com/job\"}]";
        _validator.Validate(raw, TestCustomScript.ScriptType.List).IsValid.ShouldBeTrue();
        _validator.Validate(raw, TestCustomScript.ScriptType.List, false).IsValid.ShouldBeFalse();
    }

    [Theory]
    [InlineData("{}", true, false)]
    [InlineData("{}", false, true)]
    [InlineData("{\"Description\":\"<p> </p>\"}", true, false)]
    [InlineData("{\"Description\":\"Build and maintain reliable business applications\",\"Keywords\":[\"C#\"]}", true, true)]
    [InlineData("{\"Description\":1}", false, false)]
    public void Details_ShouldRespectRequiredDescription(string raw, bool required, bool valid) =>
        _validator.Validate(raw, TestCustomScript.ScriptType.Details, required).IsValid.ShouldBe(valid);

    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"HasNextPage\":\"true\",\"NextPageUrl\":null}", false)]
    [InlineData("{\"HasNextPage\":true}", false)]
    [InlineData("{\"HasNextPage\":false,\"NextPageUrl\":\"https://example.com/2\"}", false)]
    [InlineData("{\"HasNextPage\":true,\"NextPageUrl\":\"file:///tmp/a\"}", false)]
    [InlineData("{\"HasNextPage\":false,\"NextPageUrl\":null}", true)]
    [InlineData("{\"HasNextPage\":true,\"NextPageUrl\":null}", true)]
    [InlineData("{\"hasNextPage\":true,\"nextPageUrl\":\"https://example.com/2\"}", true)]
    public void Pagination_ShouldValidateRequiredFields(string raw, bool valid) =>
        _validator.Validate(raw, TestCustomScript.ScriptType.Pagination).IsValid.ShouldBe(valid);

    [Fact]
    public void OversizedResult_ShouldBeRejectedWithoutRetainingPayload()
    {
        var result = _validator.Validate(new string('x', ScriptContractValidator.MaxResultLength + 1), TestCustomScript.ScriptType.List);
        result.FormatErrors.ShouldNotBeEmpty();
        result.RawResult.ShouldBeEmpty();
    }
}