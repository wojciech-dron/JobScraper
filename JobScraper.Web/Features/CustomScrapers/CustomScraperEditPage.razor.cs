using BlazorBootstrap;
using BlazorMonaco.Editor;
using Microsoft.Extensions.Options;
using JobScraper.Web.Blazor.Extensions;
using JobScraper.Web.Common.Entities;
using JobScraper.Web.Features.CustomScrapers.Logic;
using JobScraper.Web.Features.CustomScrapers.Models;
using JobScraper.Web.Integration.AiProvider;
using JobScraper.Web.Modules.Persistence;
using Mediator;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.JSInterop;

namespace JobScraper.Web.Features.CustomScrapers;

public sealed partial class CustomScraperEditPage(
    IDbContextFactory<JobsDbContext> dbFactory,
    IMediator mediator,
    NavigationManager navigationManager,
    IJSRuntime js,
    IOptions<AiProvidersConfig> aiProviders
) : IAsyncDisposable
{
    private readonly List<ToastMessage> _toasts = [];
    private readonly CancellationTokenSource _cts = new();

    private readonly string[] _availableProviders = aiProviders.Value
        .Where(entry => entry.Value.Visible && !string.IsNullOrWhiteSpace(entry.Value.ApiKey) &&
                        !string.IsNullOrWhiteSpace(entry.Value.ModelId) &&
                        Uri.TryCreate(entry.Value.BaseUrl, UriKind.Absolute, out _))
        .Select(entry => entry.Key)
        .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private CustomScraperConfig config = null!;
    private bool isWorking;
    private bool isRepairing;
    private bool isCancellingRepair;
    private bool isDisposed;
    private List<CustomScraperScriptHistory> history = [];
    private CustomScraperScriptHistory? selectedHistory;
    private ScriptState? activeScripts;
    private FormState? savedForm;

    private sealed record ScriptState(string List, string? Details, string? Pagination, bool DetailsEnabled)
    {
        public static ScriptState From(CustomScraperConfig value) => new(
            value.ListScraperScript,
            value.DetailsScraperScript,
            value.PaginationScript,
            value.DetailsScrapingEnabled);

        public static ScriptState From(CustomScraperScriptHistory value) => new(
            value.ListScraperScript,
            value.DetailsScraperScript,
            value.PaginationScript,
            value.DetailsScrapingEnabled);

        public void ApplyTo(CustomScraperConfig value)
        {
            value.ListScraperScript = List;
            value.DetailsScraperScript = Details;
            value.PaginationScript = Pagination;
            value.DetailsScrapingEnabled = DetailsEnabled;
        }
    }

    private sealed record FormState(
        ScriptState Scripts,
        string DataOrigin,
        string Domain,
        string? TestListUrl,
        string? TestDetailsUrl);

    private FormState CurrentForm(ScriptState scripts) => new(
        scripts,
        config.DataOrigin,
        config.Domain,
        config.TestListUrl,
        config.TestDetailsUrl);

    private StandaloneCodeEditor listScriptEditor = null!;
    private StandaloneCodeEditor detailsScriptEditor = null!;
    private StandaloneCodeEditor paginationScriptEditor = null!;

    private string testResult = "";
    private bool isTesting;
    private string selectedProviderName = "";
    private CancellationTokenSource? repairCts;
    private RepairProgress? repairProgress;
    private RepairCustomScript.Response? repairResponse;
    private ScriptRepairContext? repairContext;
    private string repairOriginalScript = "";
    private string repairDiffEditorId = "";
    private string repairStatusMessage = "";
    private bool isRepairStatusError;
    private bool proposalIsStale;
    private bool proposalAccepted;
    private long _repairGeneration;

    private bool CanStartRepair => !isWorking && !isTesting && !isRepairing &&
                                   _availableProviders.Length > 0 && !string.IsNullOrWhiteSpace(selectedProviderName);

    [Parameter] public long Id { get; set; }

    private bool IsNew => Id == 0;

    protected override async Task OnInitializedAsync()
    {
        selectedProviderName = _availableProviders.FirstOrDefault() ?? "";
        await using var dbContext = await dbFactory.CreateDbContextAsync(_cts.Token);
        if (IsNew)
            config = new CustomScraperConfig();
        else
            config = await dbContext.CustomScraperConfigs.AsNoTracking()
                         .FirstOrDefaultAsync(c => c.Id == Id, _cts.Token)
                     ?? throw new InvalidOperationException($"CustomScraperConfig with ID {Id} not found");

        savedForm = CurrentForm(ScriptState.From(config));
        if (!IsNew)
            await LoadHistoryAsync();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        await Global.SetTheme(js, "vs-dark");
    }

    private StandaloneEditorConstructionOptions ListScriptEditorOptions(StandaloneCodeEditor editor) => new()
    {
        AutomaticLayout = true,
        Language = "javascript",
        Theme = "vs-dark",
        Value = config.ListScraperScript,
        FontSize = 13,
        ScrollBeyondLastColumn = 5,
        WordWrap = "on",
    };

    private StandaloneEditorConstructionOptions DetailsScriptEditorOptions(StandaloneCodeEditor editor) => new()
    {
        AutomaticLayout = true,
        Language = "javascript",
        Theme = "vs-dark",
        Value = config.DetailsScraperScript ?? "",
        FontSize = 13,
        ScrollBeyondLastColumn = 5,
        WordWrap = "on",
    };

    private StandaloneEditorConstructionOptions PaginationScriptEditorOptions(StandaloneCodeEditor editor) => new()
    {
        AutomaticLayout = true,
        Language = "javascript",
        Theme = "vs-dark",
        Value = config.PaginationScript ?? "",
        FontSize = 13,
        ScrollBeyondLastColumn = 5,
        WordWrap = "on",
    };

    public async Task SaveAsync()
    {
        if (isWorking || isTesting || isRepairing)
            return;

        var scripts = await ReadScriptsAsync();

        if (string.IsNullOrWhiteSpace(config.DataOrigin) || string.IsNullOrWhiteSpace(config.Domain))
        {
            _toasts.PushMessage("DataOrigin and Domain are required", ToastType.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(scripts.List))
        {
            _toasts.PushMessage("List Scraper Script is required", ToastType.Warning);
            return;
        }

        isWorking = true;
        StateHasChanged();

        try
        {
            await using var dbContext = await dbFactory.CreateDbContextAsync(_cts.Token);
            var entity = IsNew
                ? new CustomScraperConfig()
                : await dbContext.CustomScraperConfigs
                      .FirstOrDefaultAsync(c => c.Id == Id, _cts.Token)
                  ?? throw new InvalidOperationException("Custom scraper not found or access denied.");
            if (IsNew)
                dbContext.Add(entity);

            scripts.ApplyTo(entity);
            entity.DataOrigin = config.DataOrigin;
            entity.Domain = config.Domain;
            entity.TestListUrl = config.TestListUrl;
            entity.TestDetailsUrl = config.TestDetailsUrl;

            await dbContext.SaveChangesAsync(_cts.Token);
            scripts.ApplyTo(config);
            config.Id = entity.Id;
            config.UpdatedAt = entity.UpdatedAt;
            savedForm = CurrentForm(scripts);
            ClearRepairResult();
            _toasts.PushMessage("Saved successfully");

            if (IsNew)
                navigationManager.NavigateTo($"custom-scrapers/edit/{config.Id}", true);
            else
                await LoadHistoryAsync();
        }
        catch (Exception ex)
        {
            _toasts.PushMessage("Failed to save: " + ex.Message, ToastType.Danger);
        }
        finally
        {
            isWorking = false;
        }
    }

    private async Task<ScriptState> ReadScriptsAsync()
    {
        var details = await detailsScriptEditor.GetValue();
        var pagination = await paginationScriptEditor.GetValue();
        return new ScriptState(await listScriptEditor.GetValue(),
            details == (config.DetailsScraperScript ?? "") ? config.DetailsScraperScript : details,
            pagination == (config.PaginationScript ?? "") ? config.PaginationScript : pagination,
            config.DetailsScrapingEnabled);
    }

    private async Task LoadHistoryAsync()
    {
        await using var dbContext = await dbFactory.CreateDbContextAsync(_cts.Token);
        var entity = await dbContext.CustomScraperConfigs.AsNoTracking()
                         .FirstOrDefaultAsync(c => c.Id == Id, _cts.Token)
                     ?? throw new InvalidOperationException("Custom scraper not found or access denied.");
        activeScripts = ScriptState.From(entity);
        history = await dbContext.CustomScraperScriptHistories.AsNoTracking()
            .Where(h => h.CustomScraperConfigId == entity.Id)
            .OrderByDescending(h => h.CreatedAt).ThenByDescending(h => h.Id)
            .ToListAsync(_cts.Token);
        selectedHistory = selectedHistory is null ? null : history.FirstOrDefault(h => h.Id == selectedHistory.Id);
    }

    private async Task CompareAsync(long historyId)
    {
        if (isWorking || isRepairing)
            return;

        isWorking = true;
        try
        {
            await LoadHistoryAsync();
            selectedHistory = history.FirstOrDefault(h => h.Id == historyId);
            if (selectedHistory is null)
                _toasts.PushMessage("History entry not found or access denied.", ToastType.Warning);
        }
        catch (Exception ex)
        {
            _toasts.PushMessage("Failed to load history: " + ex.Message, ToastType.Danger);
        }
        finally
        {
            isWorking = false;
        }
    }

    private async Task RestoreAsync(long historyId)
    {
        if (isWorking || isTesting || isRepairing)
            return;

        isWorking = true;
        try
        {
            var draft = await ReadScriptsAsync();
            if (CurrentForm(draft) != savedForm && !await js.InvokeAsync<bool>("confirm",
                    "There are unsaved changes. Restore will discard unsaved scripts and the Details Scraping Enabled flag. " +
                    "Other fields (Data Origin, Domain and test URLs) will remain unsaved in the form. Continue?"))
                return;

            if (!await js.InvokeAsync<bool>("confirm",
                    "Restore this history entry? Only the three complete scripts and Details Scraping Enabled will be saved. " +
                    "Data Origin, Domain and test URLs will NOT be saved or restored. The current saved scripts will be retained in history if changed."))
                return;

            await using var dbContext = await dbFactory.CreateDbContextAsync(_cts.Token);
            var entity = await dbContext.CustomScraperConfigs
                             .FirstOrDefaultAsync(c => c.Id == Id, _cts.Token)
                         ?? throw new InvalidOperationException("Custom scraper not found or access denied.");
            var entry = await dbContext.CustomScraperScriptHistories.AsNoTracking()
                            .FirstOrDefaultAsync(h => h.Id == historyId && h.CustomScraperConfigId == entity.Id,
                                _cts.Token)
                        ?? throw new InvalidOperationException("History entry not found or access denied.");
            var restored = ScriptState.From(entry);
            var changed = restored != ScriptState.From(entity);
            if (changed)
            {
                restored.ApplyTo(entity);
                await dbContext.SaveChangesAsync(_cts.Token);
            }

            restored.ApplyTo(config);
            await listScriptEditor.SetValue(restored.List);
            await detailsScriptEditor.SetValue(restored.Details ?? "");
            await paginationScriptEditor.SetValue(restored.Pagination ?? "");
            ClearRepairResult();
            savedForm = new FormState(restored,
                entity.DataOrigin,
                entity.Domain,
                entity.TestListUrl,
                entity.TestDetailsUrl);
            await LoadHistoryAsync();
            _toasts.PushMessage(changed
                ? "Scripts restored successfully. Other fields were not saved."
                : "Scripts already match the saved state. No history entry was created. Other fields were not saved.");
        }
        catch (Exception ex)
        {
            _toasts.PushMessage("Failed to restore: " + ex.Message, ToastType.Danger);
        }
        finally
        {
            isWorking = false;
        }
    }

    private async Task TestListScriptAsync()
    {
        if (isWorking || isTesting || isRepairing)
            return;

        if (string.IsNullOrWhiteSpace(config.TestListUrl))
        {
            _toasts.PushMessage("Enter a test URL first", ToastType.Warning);
            return;
        }

        var script = await listScriptEditor.GetValue();
        await RunTestAsync(config.TestListUrl, script, TestCustomScript.ScriptType.List);
    }

    private async Task TestDetailsScriptAsync()
    {
        if (isWorking || isTesting || isRepairing)
            return;

        if (string.IsNullOrWhiteSpace(config.TestDetailsUrl))
        {
            _toasts.PushMessage("Enter a test URL first", ToastType.Warning);
            return;
        }

        var script = await detailsScriptEditor.GetValue();
        await RunTestAsync(config.TestDetailsUrl, script, TestCustomScript.ScriptType.Details);
    }

    private async Task TestPaginationScriptAsync()
    {
        if (isWorking || isTesting || isRepairing)
            return;

        if (string.IsNullOrWhiteSpace(config.TestListUrl))
        {
            _toasts.PushMessage("Enter a test URL first", ToastType.Warning);
            return;
        }

        var script = await paginationScriptEditor.GetValue();
        var listScript = await listScriptEditor.GetValue();
        await RunTestAsync(config.TestListUrl, script, TestCustomScript.ScriptType.Pagination, listScript);
    }

    private async Task TestFullScenarioAsync()
    {
        if (isWorking || isTesting || isRepairing)
            return;

        if (string.IsNullOrWhiteSpace(config.TestListUrl))
        {
            _toasts.PushMessage("Enter a List/Pagination URL first", ToastType.Warning);
            return;
        }

        var listScript = await listScriptEditor.GetValue();
        if (string.IsNullOrWhiteSpace(listScript))
        {
            _toasts.PushMessage("List script is empty", ToastType.Warning);
            return;
        }

        var paginationScript = await paginationScriptEditor.GetValue();
        var detailsScript = await detailsScriptEditor.GetValue();

        isTesting = true;
        testResult = "";
        StateHasChanged();

        try
        {
            var result = await mediator.Send(
                new TestFullScenario.Command(
                    config.TestListUrl,
                    listScript,
                    paginationScript,
                    detailsScript) { DetailsRequired = config.DetailsScrapingEnabled },
                _cts.Token);

            testResult = result.IsError
                ? $"Error: {result.FirstError.Description}"
                : FormatTestResult(result.Value);
        }
        catch (Exception ex)
        {
            testResult = $"Error: {ex.Message}";
        }
        finally
        {
            isTesting = false;
        }
    }

    private async Task RunTestAsync(string url, string script, TestCustomScript.ScriptType type, string listScript = "")
    {
        if (isWorking || isTesting || isRepairing)
            return;

        if (string.IsNullOrWhiteSpace(url))
        {
            _toasts.PushMessage("Enter a test URL first", ToastType.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(script))
        {
            _toasts.PushMessage("Script is empty", ToastType.Warning);
            return;
        }

        isTesting = true;
        testResult = "";
        StateHasChanged();

        try
        {
            var result = await mediator.Send(new TestCustomScript.Command(url, script, type)
                {
                    DetailsRequired = config.DetailsScrapingEnabled, ListScript = listScript,
                },
                _cts.Token);

            if (result.IsError)
                testResult = $"Error: {result.FirstError.Description}";
            else
                testResult = FormatTestResult(result.Value);
        }
        catch (Exception ex)
        {
            testResult = $"Error: {ex.Message}";
        }
        finally
        {
            isTesting = false;
        }
    }

    private static string FormatTestResult(TestCustomScript.Response response)
    {
        if (response.Validation is not { } validation)
            return response.RawResult;

        return FormatValidation(validation, response.RawResult);
    }

    private static string FormatValidation(ScriptValidation validation, string? resultToDisplay = null)
    {
        var lines = new List<string> { validation.IsValid ? "Validation: OK" : "Validation: FAILED" };
        AddSection("Page access", validation.PageAccessErrors);
        AddSection("Execution", validation.ExecutionErrors);
        AddSection("Format", validation.FormatErrors);
        AddSection("Quality", validation.QualityIssues);
        AddSection("Warnings", validation.Warnings);
        var rawResult = resultToDisplay ?? validation.RawResult;
        if (!string.IsNullOrWhiteSpace(rawResult))
            lines.AddRange(["", rawResult]);
        return string.Join(Environment.NewLine, lines);

        void AddSection(string title, IReadOnlyList<string> items)
        {
            if (items.Count > 0)
                lines.Add($"{title}:{Environment.NewLine}- {string.Join(Environment.NewLine + "- ", items)}");
        }
    }

    private async Task OnBeforeInternalNavigation(LocationChangingContext ctx)
    {
        if (isWorking || isTesting || isRepairing || proposalAccepted)
        {
            var confirm = await js.InvokeAsync<bool>("confirm",
                isRepairing
                    ? "AI repair is in progress. Cancel it and leave this page?"
                    : proposalAccepted
                        ? "The accepted proposal has not been saved. Are you sure you want to leave this page?"
                        : "Operation in progress. Are you sure you want to leave this page?");
            if (!confirm)
                ctx.PreventNavigation();
            else if (isRepairing)
                await CancelRepairAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        isDisposed = true;
        await _cts.CancelAsync();
        _cts.Dispose();
    }

    private async Task RepairScriptAsync(TestCustomScript.ScriptType type)
    {
        if (!CanStartRepair)
            return;

        var scripts = await ReadScriptsAsync();
        var context = CreateRepairContext(type, scripts);
        if (string.IsNullOrWhiteSpace(context.ListUrl) || string.IsNullOrWhiteSpace(context.ListScript))
        {
            _toasts.PushMessage("Enter a List / Pagination URL and a list script for full-scenario validation",
                ToastType.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(context.TestUrl))
        {
            _toasts.PushMessage(type == TestCustomScript.ScriptType.Details
                    ? "Enter a details test URL first"
                    : "Enter a list test URL first",
                ToastType.Warning);
            return;
        }

        if (string.IsNullOrWhiteSpace(context.OriginalScript))
        {
            _toasts.PushMessage("The selected script is empty", ToastType.Warning);
            return;
        }

        repairResponse = null;
        repairContext = context;
        repairOriginalScript = context.OriginalScript;
        repairDiffEditorId = "script-repair-" + Guid.NewGuid().ToString("N");
        repairProgress = new RepairProgress(0, "Starting repair");
        repairStatusMessage = "";
        proposalIsStale = false;
        proposalAccepted = false;
        isCancellingRepair = false;
        isRepairStatusError = false;
        isRepairing = true;

        var operationCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        var operationGeneration = Interlocked.Increment(ref _repairGeneration);
        repairCts = operationCts;
        var progress = new Progress<RepairProgress>(value =>
        {
            if (isDisposed || _repairGeneration != operationGeneration)
                return;

            repairProgress = value;
            _ = InvokeAsync(StateHasChanged);
        });
        var command = new RepairCustomScript.Command(
            context.TestUrl,
            context.OriginalScript,
            type,
            selectedProviderName,
            context.ListUrl ?? "",
            context.ListScript,
            context.PaginationScript ?? "",
            context.DetailsScript ?? "",
            context.DetailsRequired,
            progress);

        try
        {
            var result = await mediator.Send(command, operationCts.Token);
            if (isDisposed || operationCts.IsCancellationRequested || !ReferenceEquals(repairCts, operationCts))
                return;

            if (result.IsError)
            {
                repairStatusMessage = result.FirstError.Description;
                isRepairStatusError = true;
                return;
            }

            repairResponse = result.Value;
            if (repairResponse.Proposal is not null)
            {
                proposalIsStale = context.GetAcceptedChange(
                    await CreateRepairContextAsync(type), repairResponse.Proposal) is null;
                repairStatusMessage = proposalIsStale
                    ? "A proposal was tested, but the editor context changed while the repair was running."
                    : "A tested proposal is ready for comparison.";
            }
            else
            {
                repairStatusMessage = repairResponse.Message;
                isRepairStatusError = true;
            }
        }
        catch (OperationCanceledException) when (operationCts.IsCancellationRequested)
        {
            if (!isDisposed)
            {
                repairStatusMessage = "Naprawa anulowana. Skrypty i historia nie zostały zmienione.";
                isRepairStatusError = false;
            }
        }
        catch (Exception ex)
        {
            if (!isDisposed)
            {
                repairStatusMessage = "Repair failed: " + ex.Message;
                isRepairStatusError = true;
            }
        }
        finally
        {
            if (ReferenceEquals(repairCts, operationCts))
            {
                repairCts = null;
                isRepairing = false;
                isCancellingRepair = false;
                operationCts.Dispose();
                if (!isDisposed)
                    await InvokeAsync(StateHasChanged);
            }
        }
    }

    private ScriptRepairContext CreateRepairContext(TestCustomScript.ScriptType type, ScriptState scripts) => new(
        type,
        scripts.List,
        scripts.Details,
        scripts.Pagination,
        scripts.DetailsEnabled,
        config.TestListUrl,
        config.TestDetailsUrl);

    private async Task<ScriptRepairContext> CreateRepairContextAsync(TestCustomScript.ScriptType type) =>
        CreateRepairContext(type, await ReadScriptsAsync());

    private async Task CancelRepairAsync()
    {
        if (repairCts is null || repairCts.IsCancellationRequested)
            return;

        isCancellingRepair = true;
        repairProgress = repairProgress is null
            ? new RepairProgress(0, "Cancelling")
            : repairProgress with { Message = "Cancelling" };
        await repairCts.CancelAsync();
    }

    private async Task AcceptRepairProposalAsync()
    {
        if (isWorking || isTesting || isRepairing || repairResponse?.Proposal is not { } proposal ||
            repairContext is null || proposalAccepted)
            return;

        var acceptedChange = repairContext.GetAcceptedChange(
            await CreateRepairContextAsync(repairContext.Type), proposal);
        if (acceptedChange is null)
        {
            proposalIsStale = true;
            repairStatusMessage =
                "The scripts, details flag or test URLs changed. Run repair again before accepting this proposal.";
            isRepairStatusError = true;
            return;
        }

        await GetScriptEditor(acceptedChange.Value.Type).SetValue(acceptedChange.Value.Code);
        proposalAccepted = true;
        repairStatusMessage =
            "Proposal copied into the editor. Save to persist the change and create a history version.";
        isRepairStatusError = false;
    }

    private StandaloneCodeEditor GetScriptEditor(TestCustomScript.ScriptType type) => type switch
    {
        TestCustomScript.ScriptType.List => listScriptEditor,
        TestCustomScript.ScriptType.Details => detailsScriptEditor,
        TestCustomScript.ScriptType.Pagination => paginationScriptEditor,
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    private void RejectRepairProposal()
    {
        if (isRepairing)
            return;

        ClearRepairResult();
        repairStatusMessage = "Proposal rejected. Scripts and history were not changed.";
        isRepairStatusError = false;
    }

    private void ClearRepairResult()
    {
        repairResponse = null;
        repairContext = null;
        repairProgress = null;
        repairOriginalScript = "";
        repairStatusMessage = "";
        proposalIsStale = false;
        proposalAccepted = false;
        isRepairStatusError = false;
    }
}
