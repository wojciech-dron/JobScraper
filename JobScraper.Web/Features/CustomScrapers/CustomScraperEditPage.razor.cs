using BlazorBootstrap;
using BlazorMonaco.Editor;
using JobScraper.Web.Blazor.Extensions;
using JobScraper.Web.Common.Entities;
using JobScraper.Web.Features.CustomScrapers.Logic;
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
    IJSRuntime js
) : IAsyncDisposable
{
    private readonly List<ToastMessage> _toasts = [];
    private readonly CancellationTokenSource _cts = new();

    private CustomScraperConfig config = null!;
    private bool isWorking;
    private List<CustomScraperScriptHistory> history = [];
    private CustomScraperScriptHistory? selectedHistory;
    private ScriptState? activeScripts;
    private FormState? savedForm;

    private sealed record ScriptState(string List, string? Details, string? Pagination, bool DetailsEnabled)
    {
        public static ScriptState From(CustomScraperConfig value) => new(
            value.ListScraperScript, value.DetailsScraperScript, value.PaginationScript, value.DetailsScrapingEnabled);

        public static ScriptState From(CustomScraperScriptHistory value) => new(
            value.ListScraperScript, value.DetailsScraperScript, value.PaginationScript, value.DetailsScrapingEnabled);

        public void ApplyTo(CustomScraperConfig value)
        {
            value.ListScraperScript = List;
            value.DetailsScraperScript = Details;
            value.PaginationScript = Pagination;
            value.DetailsScrapingEnabled = DetailsEnabled;
        }
    }

    private sealed record FormState(ScriptState Scripts, string DataOrigin, string Domain,
        string? TestListUrl, string? TestDetailsUrl);

    private FormState CurrentForm(ScriptState scripts) => new(
        scripts, config.DataOrigin, config.Domain, config.TestListUrl, config.TestDetailsUrl);

    private StandaloneCodeEditor listScriptEditor = null!;
    private StandaloneCodeEditor detailsScriptEditor = null!;
    private StandaloneCodeEditor paginationScriptEditor = null!;

    private string testResult = "";
    private bool isTesting;

    [Parameter]
    public long Id { get; set; }

    private bool IsNew => Id == 0;

    protected override async Task OnInitializedAsync()
    {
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
        if (isWorking || isTesting)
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
            var entity = IsNew ? new CustomScraperConfig() : await dbContext.CustomScraperConfigs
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
        if (isWorking)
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
        if (isWorking || isTesting)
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
                .FirstOrDefaultAsync(h => h.Id == historyId && h.CustomScraperConfigId == entity.Id, _cts.Token)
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
            savedForm = new FormState(restored, entity.DataOrigin, entity.Domain, entity.TestListUrl, entity.TestDetailsUrl);
            await LoadHistoryAsync();
            _toasts.PushMessage(changed ? "Scripts restored successfully. Other fields were not saved." :
                "Scripts already match the saved state. No history entry was created. Other fields were not saved.");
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
                DetailsRequired = config.DetailsScrapingEnabled,
                ListScript = listScript,
            }, _cts.Token);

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

        var lines = new List<string> { validation.IsValid ? "Validation: OK" : "Validation: FAILED" };
        AddSection("Page access", validation.PageAccessErrors);
        AddSection("Execution", validation.ExecutionErrors);
        AddSection("Format", validation.FormatErrors);
        AddSection("Quality", validation.QualityIssues);
        AddSection("Warnings", validation.Warnings);
        if (!string.IsNullOrWhiteSpace(response.RawResult))
            lines.AddRange(["", response.RawResult]);
        return string.Join(Environment.NewLine, lines);

        void AddSection(string title, IReadOnlyList<string> items)
        {
            if (items.Count > 0)
                lines.Add($"{title}:{Environment.NewLine}- {string.Join(Environment.NewLine + "- ", items)}");
        }
    }

    private async Task OnBeforeInternalNavigation(LocationChangingContext ctx)
    {
        if (isWorking || isTesting)
        {
            var confirm = await js.InvokeAsync<bool>("confirm",
                "Operation in progress. Are you sure you want to leave this page?");
            if (!confirm)
                ctx.PreventNavigation();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _cts.Dispose();
    }
}
