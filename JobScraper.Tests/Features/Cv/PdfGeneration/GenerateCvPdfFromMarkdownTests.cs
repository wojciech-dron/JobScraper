using System.Text;
using JobScraper.Web.Features.Cv.PdfGeneration;
using JobScraper.Web.Modules.QuestPdf;
using Microsoft.AspNetCore.Builder;
using QuestPDF;
using Shouldly;

namespace JobScraper.Tests.Features.Cv.PdfGeneration;

public class GenerateCvPdfFromMarkdownTests
{
    private const string TestDisclaimer = "Wyrażam zgodę na przetwarzanie moich danych osobowych dla potrzeb niezbędnych " +
        "do realizacji procesu rekrutacji zgodnie z Rozporządzeniem Parlamentu Europejskiego i Rady (UE) 2016/679 "        +
        "z dnia 27 kwietnia 2016 r. w sprawie ochrony osób fizycznych w związku z przetwarzaniem danych osobowych "        +
        "i w sprawie swobodnego przepływu takich danych oraz uchylenia dyrektywy 95/46/WE (RODO).";

    public GenerateCvPdfFromMarkdownTests()
    {
        Settings.EnableDetailedLayoutErrors = true;
        WebApplication.CreateBuilder().AddQuestPdf();
    }

    [Fact]
    public async Task GenerateCvPdf_FromRealMarkdown_SavesToFile()
    {
        // Arrange
        var handler = new GenerateCvPdfFromMarkdown.Handler();

        // Find project root by looking for the .sln file or project directory
        var currentDir = new DirectoryInfo(AppContext.BaseDirectory);
        while (currentDir != null && !File.Exists(Path.Combine(currentDir.FullName, "JobScraper.slnx")))
            currentDir = currentDir.Parent;

        var projectDir = Path.Combine(currentDir!.FullName, "JobScraper.Tests");
        var markdownPath = Path.Combine(projectDir, "Features", "Cv", "PdfGeneration", "CV_content.md");
        var outputPath = Path.Combine(AppContext.BaseDirectory, "CV_output.pdf");
        var imagePath = Path.Combine(projectDir, "Features", "Cv", "PdfGeneration", "image.jpg");

        if (!File.Exists(markdownPath))
        {
            // Fallback for different environments
            markdownPath = Path.Combine(AppContext.BaseDirectory, "Features", "Cv", "CV_content.md");
            imagePath = Path.Combine(Path.GetDirectoryName(markdownPath)!, "image.jpg");
        }

        var markdown = await File.ReadAllTextAsync(markdownPath);
        var image = await File.ReadAllBytesAsync(imagePath);
        var content = new CvContent(markdown, image, TestDisclaimer);

        var command = new GenerateCvPdfFromMarkdown.Request(content, new LayoutConfig());

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        result.IsError.ShouldBeFalse();
        var resultBytes = result.Value;
        result.Value.ShouldNotBeNull();

        await File.WriteAllBytesAsync(outputPath, resultBytes);

        File.Exists(outputPath).ShouldBeTrue();
        var header = Encoding.ASCII.GetString([.. resultBytes.Take(4)]);
        header.ShouldBe("%PDF");
    }

    [Fact]
    public async Task GenerateCvPdf_WithUnavailableFonts_UsesFallback()
    {
        var handler = new GenerateCvPdfFromMarkdown.Handler();
        var content = new CvContent("# Example\n\n```csharp\nvar value = 1;\n```");
        var layout = new LayoutConfig { FontFamily = "JobScraper unavailable font" };

        var result = await handler.Handle(new GenerateCvPdfFromMarkdown.Request(content, layout), CancellationToken.None);

        result.IsError.ShouldBeFalse();
        Encoding.ASCII.GetString(result.Value[..4]).ShouldBe("%PDF");
    }
}
