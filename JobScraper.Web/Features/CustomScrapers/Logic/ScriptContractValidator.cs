using System.Text.Json;
using System.Text.RegularExpressions;
using JobScraper.Web.Features.CustomScrapers.Logic.Validation;
using JobScraper.Web.Features.CustomScrapers.Models;

namespace JobScraper.Web.Features.CustomScrapers.Logic;

public sealed class ScriptContractValidator
{
    public const int MaxResultLength = 256_000;
    public const int MaxScriptLength = 10_000;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public ScriptValidation Validate(string? raw, TestCustomScript.ScriptType type, bool detailsRequired = true)
    {
        var format = new List<string>();
        var quality = new List<string>();
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxResultLength)
            return new("", [], ["Skrypt musi zwrócić niepusty tekst JSON (do 256 000 znaków)."], [], [], []);

        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            switch (type)
            {
                case TestCustomScript.ScriptType.List:
                    if (root.ValueKind != JsonValueKind.Array)
                        throw new JsonException();
                    var offers = root.Deserialize<CustomJobData?[]>(JsonOptions)!;
                    if (offers.Length == 0)
                    {
                        quality.Add("Brak ofert: niewystarczające dane do potwierdzenia poprawności skryptu.");
                        warnings.Add("Pusta lista nie jest dowodem zmiany układu strony.");
                    }
                    for (var i = 0; i < offers.Length; i++)
                    {
                        var offer = offers[i];
                        if (offer is null)
                        {
                            format.Add($"Oferta {i + 1}: wymagany obiekt.");
                            continue;
                        }
                        if (string.IsNullOrWhiteSpace(offer.Title))
                            quality.Add($"Oferta {i + 1}: wymagany niepusty tytuł.");
                        if (!PublicNetworkPolicy.TryGetUri(offer.Url, out _))
                            quality.Add($"Oferta {i + 1}: wymagany publiczny URL HTTP(S) bez poświadczeń.");
                        if (!detailsRequired && !MeaningfulDescription(offer.Description))
                            quality.Add($"Oferta {i + 1}: wymagany opis, gdy pobieranie szczegółów jest wyłączone.");
                    }
                    break;
                case TestCustomScript.ScriptType.Details:
                    if (root.ValueKind != JsonValueKind.Object)
                        throw new JsonException();
                    var details = root.Deserialize<CustomDetailsData>(JsonOptions)!;
                    if (detailsRequired && !MeaningfulDescription(details.Description))
                        quality.Add("Wymagany jest sensowny opis oferty (co najmniej 20 znaków tekstu).");
                    break;
                case TestCustomScript.ScriptType.Pagination:
                    if (root.ValueKind != JsonValueKind.Object)
                        throw new JsonException();
                    var fields = root.EnumerateObject().ToArray();
                    var next = fields.Where(x => x.Name.Equals("HasNextPage", StringComparison.OrdinalIgnoreCase)).ToArray();
                    var url = fields.Where(x => x.Name.Equals("NextPageUrl", StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (next.Length != 1 || next[0].Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                        url.Length != 1 || url[0].Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.String))
                        throw new JsonException();
                    var pagination = root.Deserialize<CustomPaginationResult>(JsonOptions)!;
                    if (pagination.NextPageUrl is not null && !PublicNetworkPolicy.TryGetUri(pagination.NextPageUrl, out _))
                        quality.Add("NextPageUrl musi być publicznym URL-em HTTP(S) lub null.");
                    if (!pagination.HasNextPage && pagination.NextPageUrl is not null)
                        quality.Add("Koniec listy wymaga NextPageUrl=null.");
                    warnings.Add("Sam kontrakt paginacji nie potwierdza przejścia do nowych ofert.");
                    break;
                default:
                    format.Add("Nieznany typ skryptu.");
                    break;
            }
        }
        catch (JsonException)
        {
            format.Add("Wynik nie spełnia kontraktu JSON dla wybranego typu skryptu.");
        }

        return new(raw, [], format, quality, [], warnings);
    }

    private static bool MeaningfulDescription(string? description) => description is not null &&
        Regex.Replace(description, "<[^>]*>|&[a-zA-Z0-9#]+;", " ", RegexOptions.None, TimeSpan.FromSeconds(1))
            .Count(char.IsLetterOrDigit) >= 20;
}