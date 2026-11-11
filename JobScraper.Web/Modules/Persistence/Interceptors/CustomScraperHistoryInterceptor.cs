using System.Runtime.CompilerServices;
using JobScraper.Web.Common.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace JobScraper.Web.Modules.Persistence.Interceptors;

public sealed class CustomScraperHistoryInterceptor : SaveChangesInterceptor
{
    private readonly ConditionalWeakTable<DbContext, List<CustomScraperScriptHistory>> _pending = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is { } context)
            PrepareAsync(context, false, default).GetAwaiter().GetResult();
        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context is { } context)
            await PrepareAsync(context, true, cancellationToken);
        return result;
    }

    private async Task PrepareAsync(DbContext context, bool async, CancellationToken ct)
    {
        Cleanup(context);
        var pending = _pending.GetOrCreateValue(context);
        try
        {
            var entries = context.ChangeTracker.Entries<CustomScraperConfig>()
                .Where(x => x.State is EntityState.Added or EntityState.Modified).ToList();
            foreach (var entry in entries)
            {
                var now = DateTime.UtcNow;
                var current = entry.CurrentValues;
                if (entry.State == EntityState.Modified)
                {
                    var stored = async ? await entry.GetDatabaseValuesAsync(ct) : entry.GetDatabaseValues();
                    if (stored is null)
                        throw new DbUpdateConcurrencyException("Custom scraper configuration no longer exists.");
                    current = stored.Clone();
                    foreach (var property in entry.Properties.Where(x => x.IsModified))
                        current[property.Metadata.Name] = property.CurrentValue;
                    if (SameScripts(stored, current))
                        continue;
                    var query = context.Set<CustomScraperScriptHistory>()
                        .Where(x => x.CustomScraperConfigId == entry.Entity.Id);
                    var hasHistory = async ? await query.AnyAsync(ct) : query.Any();
                    if (!hasHistory)
                        pending.Add(Snapshot(entry.Entity, stored, now.AddTicks(-1)));
                }
                pending.Add(Snapshot(entry.Entity, current, now));
            }
            context.AddRange(pending);
        }
        catch
        {
            Cleanup(context);
            throw;
        }
    }

    private static bool SameScripts(PropertyValues left, PropertyValues right) =>
        Equals(left[nameof(CustomScraperConfig.ListScraperScript)], right[nameof(CustomScraperConfig.ListScraperScript)]) &&
        Equals(left[nameof(CustomScraperConfig.DetailsScraperScript)], right[nameof(CustomScraperConfig.DetailsScraperScript)]) &&
        Equals(left[nameof(CustomScraperConfig.PaginationScript)], right[nameof(CustomScraperConfig.PaginationScript)]) &&
        Equals(left[nameof(CustomScraperConfig.DetailsScrapingEnabled)], right[nameof(CustomScraperConfig.DetailsScrapingEnabled)]);

    private static CustomScraperScriptHistory Snapshot(CustomScraperConfig config, PropertyValues values, DateTime time) => new()
    {
        CustomScraperConfig = config,
        CreatedAt = time,
        ListScraperScript = values.GetValue<string>(nameof(CustomScraperConfig.ListScraperScript)),
        DetailsScraperScript = values.GetValue<string?>(nameof(CustomScraperConfig.DetailsScraperScript)),
        PaginationScript = values.GetValue<string?>(nameof(CustomScraperConfig.PaginationScript)),
        DetailsScrapingEnabled = values.GetValue<bool>(nameof(CustomScraperConfig.DetailsScrapingEnabled)),
    };

    private void Cleanup(DbContext? context)
    {
        if (context is null || !_pending.TryGetValue(context, out var pending))
            return;
        foreach (var history in pending)
            context.Entry(history).State = EntityState.Detached;
        _pending.Remove(context);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (eventData.Context is { } context) _pending.Remove(context);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(SavedChanges(eventData, result));

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Cleanup(eventData.Context);
    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Cleanup(eventData.Context);
        return Task.CompletedTask;
    }

    public override void SaveChangesCanceled(DbContextEventData eventData) => Cleanup(eventData.Context);
    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        Cleanup(eventData.Context);
        return Task.CompletedTask;
    }
}