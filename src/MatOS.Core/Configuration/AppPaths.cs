using Microsoft.Extensions.Options;

namespace MatOS.Core.Configuration;

/// <summary>
/// Resolves the concrete file-system layout under <see cref="MatOSOptions.DataPath"/> and makes
/// sure the required directories exist. Registered as a singleton.
/// </summary>
public sealed class AppPaths
{
    public AppPaths(IOptions<MatOSOptions> options)
        : this(options.Value.DataPath)
    {
    }

    public AppPaths(string dataPath)
    {
        DataPath = dataPath;
        ConfigPath = Path.Combine(dataPath, "config");
        KeysPath = Path.Combine(dataPath, "dataprotection-keys");
        LogsPath = Path.Combine(dataPath, "logs");
        BackupsPath = Path.Combine(dataPath, "backups");
        AppsPath = Path.Combine(dataPath, "apps");
        CatalogPath = Path.Combine(dataPath, "catalog");
        BuilderPath = Path.Combine(dataPath, "builder");
        BuilderCatalogPath = Path.Combine(BuilderPath, "catalog");
        SourcesPath = Path.Combine(dataPath, "sources");
        DatabasePath = Path.Combine(dataPath, "matos.db");
    }

    public string DataPath { get; }

    /// <summary>JSON configuration files (system.json, ...).</summary>
    public string ConfigPath { get; }

    public string KeysPath { get; }

    public string LogsPath { get; }

    /// <summary>One sub-folder per app with the backup archives: <c>backups/&lt;slug&gt;/&lt;timestamp&gt;/</c>.</summary>
    public string BackupsPath { get; }

    /// <summary>One sub-folder per installed app with its compose files: <c>apps/&lt;slug&gt;/docker-compose.yml</c>.</summary>
    public string AppsPath { get; }

    /// <summary>Optional user-provided catalog files (<c>*.yml</c>) next to the built-in catalog.</summary>
    public string CatalogPath { get; }

    /// <summary>The App Builder's own folder: <c>catalog/</c> with the entries of the built apps, <c>work/</c> for the builds (emptied after each).</summary>
    public string BuilderPath { get; }

    /// <summary>The catalog entries of the apps built here (<c>made-&lt;slug&gt;.yml</c>), the third source of the catalog.</summary>
    public string BuilderCatalogPath { get; }

    /// <summary>The fetched app sources (docs/ARCHITECTURE.md "App sources"): <c>sources/&lt;id&gt;/repo</c> with the files of the last good fetch.</summary>
    public string SourcesPath { get; }

    public string DatabasePath { get; }

    public string SqliteConnectionString => $"Data Source={DatabasePath}";

    public string AppFolder(string slug) => Path.Combine(AppsPath, slug);

    public string BackupFolder(string slug) => Path.Combine(BackupsPath, slug);

    /// <summary>The folder of one app source: <c>repo</c> (the files the catalog reads) and, while a fetch runs, <c>next</c>.</summary>
    public string SourceFolder(long id) => Path.Combine(SourcesPath, id.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The files of the last good fetch of an app source.</summary>
    public string SourceRepo(long id) => Path.Combine(SourceFolder(id), "repo");

    /// <summary>Creates the data directories if they do not yet exist.</summary>
    public void EnsureCreated()
    {
        foreach (var path in new[] { DataPath, ConfigPath, KeysPath, LogsPath, BackupsPath, AppsPath, CatalogPath })
        {
            Directory.CreateDirectory(path);
        }
    }
}
