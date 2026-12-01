using MatOS.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Sources;

/// <summary>
/// The app sources the catalog (a singleton) reads, in their order: the enabled ones, the first added first (it wins an id). Read from the database in a scope
/// of its own each time the catalog loads; a database that is not there yet (the first start before its migration) is no source.
/// </summary>
public sealed class CatalogSourceList
{
    private readonly IServiceScopeFactory? _scopes;
    private readonly ILogger<CatalogSourceList>? _logger;
    private readonly IReadOnlyList<CatalogSourceInfo>? _fixed;

    public CatalogSourceList(IServiceScopeFactory scopes, ILogger<CatalogSourceList> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    private CatalogSourceList(IReadOnlyList<CatalogSourceInfo> sources) => _fixed = sources;

    /// <summary>A list that never changes (the tests: a catalog with sources and no database).</summary>
    public static CatalogSourceList Fixed(params CatalogSourceInfo[] sources) => new(sources);

    public IReadOnlyList<CatalogSourceInfo> Read()
    {
        if (_fixed is not null)
        {
            return _fixed;
        }

        try
        {
            using var scope = _scopes!.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MatOSDbContext>();
            return db.AppSources.AsNoTracking().Where(s => s.Enabled).OrderByDescending(s => s.Official).ThenBy(s => s.Id)
                .Select(s => new CatalogSourceInfo(s.Id, s.Name, s.Official, s.Path))
                .ToList();
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            _logger?.LogDebug(ex, "The app sources could not be read; the catalog goes without them.");
            return [];
        }
    }
}
