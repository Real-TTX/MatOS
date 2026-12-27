using MatOS.Core.Configuration;
using MatOS.Core.Sources;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Catalog;

/// <summary>
/// The app catalog, in layers: the built-in entries (embedded <c>catalog/*.yml</c>), then any <c>*.yml</c> the user drops into <c>/data/catalog</c> (a file
/// with the same <c>id</c> replaces the built-in entry, so an app definition can be adjusted without rebuilding MatOS), then the app sources in their order
/// (docs/ARCHITECTURE.md "App sources": an entry of a source never replaces one before it, its conflict is listed on the source), then the App Builder's.
/// Registered as a singleton; <see cref="Reload"/> picks up new files.
/// </summary>
public sealed class CatalogService
{
    private readonly AppPaths _paths;
    private readonly ILogger<CatalogService> _logger;
    private readonly CatalogSourceList? _sources;
    private readonly object _gate = new();
    private IReadOnlyList<CatalogApp>? _apps;
    private Dictionary<long, SourceReport> _reports = new();

    public CatalogService(AppPaths paths, ILogger<CatalogService> logger, CatalogSourceList? sources = null)
    {
        _paths = paths;
        _logger = logger;
        _sources = sources;
    }

    public IReadOnlyList<CatalogApp> GetAll()
    {
        lock (_gate)
        {
            return _apps ??= Load();
        }
    }

    /// <summary>The icon file (or URL) of a catalog entry, <c>null</c> when it has none or no longer exists.</summary>
    public string? IconOf(string? id) => Get(id)?.Icon;

    public CatalogApp? Get(string? id)
        => string.IsNullOrEmpty(id) ? null : GetAll().FirstOrDefault(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Entries offered for one wizard question, recommended ones first.</summary>
    public IReadOnlyList<CatalogApp> GetByRole(string role)
        => GetAll().Where(a => a.Role == role).OrderByDescending(a => a.Recommended).ThenBy(a => a.Name).ToList();

    public IReadOnlyList<string> GetCategories()
        => GetAll().Where(a => a.Role == AppRoles.App).Select(a => a.Category).Distinct().Order().ToList();

    /// <summary>What the catalog made of an app source: its apps and the problems of its files; null for a source that is off or not read.</summary>
    public SourceReport? ReportOf(long sourceId)
    {
        GetAll();
        lock (_gate)
        {
            return _reports.GetValueOrDefault(sourceId);
        }
    }

    public void Reload()
    {
        lock (_gate)
        {
            _apps = null;
        }
    }

    private List<CatalogApp> Load()
    {
        var apps = new Dictionary<string, CatalogApp>(StringComparer.OrdinalIgnoreCase);

        var assembly = typeof(CatalogService).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith("catalog/", StringComparison.Ordinal)).Order())
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            TryAdd(apps, reader.ReadToEnd, resource, builtIn: true);
        }

        if (Directory.Exists(_paths.CatalogPath))
        {
            foreach (var file in Directory.EnumerateFiles(_paths.CatalogPath, "*.yml").Order())
            {
                TryAdd(apps, () => File.ReadAllText(file), file, builtIn: false);
            }
        }

        // The app sources, the first one first: an id that is there already stays (docs/ARCHITECTURE.md "App sources").
        var reports = new Dictionary<long, SourceReport>();
        foreach (var source in _sources?.Read() ?? [])
        {
            try
            {
                var scan = SourceFolder.Scan(source, _paths.SourceRepo(source.Id));
                var added = SourceFolder.Merge(apps, scan);
                reports[source.Id] = new SourceReport(source.Id, added, scan.Problems);
                foreach (var problem in scan.Problems)
                {
                    _logger.LogWarning("App source {Source}: {File}: {Message}", source.Name, problem.File, problem.Message);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Whatever it is: a source is anyone's, and the store, the home screen and the page that removes the source all read the catalog.
                _logger.LogWarning(ex, "The files of the app source {Source} could not be read", source.Name);
                reports[source.Id] = new SourceReport(source.Id, [], [new SourceProblem("/", "Its files could not be read: " + ex.Message)]);
            }
        }

        _reports = reports;

        // The apps built here (docs/ARCHITECTURE.md "The App Builder"): their ids are made-<slug>, so they never replace an entry of the store.
        if (Directory.Exists(_paths.BuilderCatalogPath))
        {
            foreach (var file in Directory.EnumerateFiles(_paths.BuilderCatalogPath, "*.yml").Order())
            {
                TryAdd(apps, () => File.ReadAllText(file), file, builtIn: false, madeHere: true);
            }
        }

        return apps.Values.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private void TryAdd(Dictionary<string, CatalogApp> apps, Func<string> read, string source, bool builtIn, bool madeHere = false)
    {
        try
        {
            var app = CatalogParser.Parse(read(), source);
            if (!Builder.BuiltEntry.Belongs(app, madeHere))
            {
                _logger.LogError("Catalog entry skipped: {Source} is {What}.", source, madeHere ? "not an entry of the App Builder" : "marked madeHere outside the App Builder's folder");
                return;
            }

            app.BuiltIn = builtIn;
            apps[app.Id] = app;
        }
        catch (FormatException ex)
        {
            _logger.LogError("Catalog entry skipped: {Message}", ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("Catalog entry skipped: {Source} could not be read ({Message}).", source, ex.Message);
        }
    }
}
