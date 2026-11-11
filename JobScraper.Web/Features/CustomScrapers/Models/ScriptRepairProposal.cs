using System.Text.Json;
using JobScraper.Web.Features.CustomScrapers.Logic;

namespace JobScraper.Web.Features.CustomScrapers.Models;

public record ScriptRepairProposal(string Code, string Explanation, IReadOnlyList<string> Limitations)
{
    public static ScriptRepairProposal Parse(string answer)
    {
        if (string.IsNullOrWhiteSpace(answer) || answer.Length > 24_000)
            throw new JsonException("Odpowiedź jest pusta lub zbyt długa.");

        using var document = JsonDocument.Parse(answer);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("code", out var code) ||
            code.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(code.GetString()) ||
            code.GetString()!.Length > 10_000 || !root.TryGetProperty("explanation", out var explanation) ||
            explanation.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(explanation.GetString()) ||
            explanation.GetString()!.Length > 2000 || !root.TryGetProperty("limitations", out var limitations) ||
            limitations.ValueKind != JsonValueKind.Array || limitations.GetArrayLength() > 10 ||
            limitations.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || x.GetString()!.Length > 1000))
            throw new JsonException("Wymagane pola: code (do 10 000 znaków), explanation, limitations (tablica tekstów).");

        return new ScriptRepairProposal(code.GetString()!, explanation.GetString()!,
            limitations.EnumerateArray().Select(x => x.GetString()!).ToArray());
    }
}

public record RepairProgress(int Attempt, string Message);
public record RepairAttempt(int Number, ScriptValidation Validation);

public record RepairAgentRequest(
    string ProviderName,
    TestCustomScript.ScriptType Type,
    string Url,
    string Script,
    string Contract,
    ScriptValidation Validation,
    string DomSnapshot,
    int Attempt);

public interface IScriptRepairAgent
{
    Task<string> ProposeAsync(RepairAgentRequest request, CancellationToken ct);
}