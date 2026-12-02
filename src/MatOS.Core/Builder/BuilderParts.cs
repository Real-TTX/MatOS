using System.Text.Json;
using System.Text.Json.Serialization;

namespace MatOS.Core.Builder;

/// <summary>A setting a built app reads from an environment variable (the manifest's <c>options</c>): a variable of its catalog entry, asked at the install.</summary>
public sealed class BuilderOption
{
    /// <summary>The environment variable: capitals, digits and <c>_</c>, starting with a letter.</summary>
    public string Key { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    /// <summary><c>text</c>, <c>secret</c> (generated when left empty) or <c>number</c>.</summary>
    public string Type { get; set; } = "text";

    public string? Default { get; set; }

    public string? Help { get; set; }

    public bool Required { get; set; }

    [JsonIgnore]
    public bool IsSecret => Type == "secret";
}

/// <summary>A folder of a built app of its own beyond the data folder (the manifest's <c>volumes</c>): a volume, backed up with the app.</summary>
public sealed class BuilderVolume
{
    /// <summary>The name of the volume in the compose file: lowercase letters, digits and <c>-</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Where it is in the container (an absolute path, like the data folder).</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>What it holds, in a few words (the data folders of the app's page).</summary>
    public string Label { get; set; } = string.Empty;
}

/// <summary>
/// The containers MatOS runs beside a built app when its manifest asks for them (docs/ARCHITECTURE.md "The App Builder", "What an app may ask for"): a fixed list,
/// each with a pinned image, a volume of its own and, for a database, a password MatOS generates. The AI never writes a compose file or chooses an image of its own.
/// </summary>
public static class BuilderCompanions
{
    public const string Postgres = "postgres";
    public const string Redis = "redis";

    public static readonly IReadOnlyList<string> All = [Postgres, Redis];

    public static bool IsKnown(string? name) => name is not null && All.Contains(name);

    public static string Image(string name) => name switch
    {
        Postgres => "postgres:17-alpine",
        Redis => "redis:7.4-alpine",
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    public static string Label(string name) => name switch
    {
        Postgres => "PostgreSQL 17",
        Redis => "Redis 7",
        _ => name,
    };

    /// <summary>Where the companion keeps its data in its container.</summary>
    public static string DataPath(string name) => name switch
    {
        Postgres => "/var/lib/postgresql/data",
        _ => "/data",
    };

    /// <summary>The variable of the entry that holds the password of the database (generated, hidden).</summary>
    public const string PostgresPasswordKey = "MADE_POSTGRES_PASSWORD";

    /// <summary>The database and its user in the companion PostgreSQL.</summary>
    public const string PostgresDatabase = "app";

    /// <summary>The environment the app gets for its companions, with the host each one has (the service name in the app's compose project, a container name in the smoke test).</summary>
    public static Dictionary<string, string> Environment(IEnumerable<string> companions, Func<string, string> host, string postgresPassword)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var name in companions)
        {
            if (name == Postgres)
            {
                var h = host(Postgres);
                env["POSTGRES_HOST"] = h;
                env["POSTGRES_PORT"] = "5432";
                env["POSTGRES_DB"] = PostgresDatabase;
                env["POSTGRES_USER"] = PostgresDatabase;
                env["POSTGRES_PASSWORD"] = postgresPassword;
                env["DATABASE_URL"] = $"postgres://{PostgresDatabase}:{postgresPassword}@{h}:5432/{PostgresDatabase}";
            }
            else if (name == Redis)
            {
                env["REDIS_URL"] = $"redis://{host(Redis)}:6379";
            }
        }

        return env;
    }
}

/// <summary>What the person set on the page Settings of a built app; every version keeps it, whatever the AI answers (null: the AI's).</summary>
public sealed class BuilderLocks
{
    public string? Name { get; set; }

    public string? Tagline { get; set; }

    public string? Description { get; set; }

    public string? Category { get; set; }

    public string? Accent { get; set; }

    [JsonIgnore]
    public bool Any => Name is not null || Tagline is not null || Description is not null || Category is not null || Accent is not null;

    /// <summary>The locked values written over a manifest.</summary>
    public void Apply(BuilderManifest manifest)
    {
        manifest.Name = Name ?? manifest.Name;
        manifest.Tagline = Tagline ?? manifest.Tagline;
        manifest.Description = Description ?? manifest.Description;
        manifest.Category = Category ?? manifest.Category;
        manifest.Accent = Accent ?? manifest.Accent;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string? ToJson() => Any ? JsonSerializer.Serialize(this, Json) : null;

    public static BuilderLocks FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new BuilderLocks();
        }

        try
        {
            return JsonSerializer.Deserialize<BuilderLocks>(json, Json) ?? new BuilderLocks();
        }
        catch (JsonException)
        {
            return new BuilderLocks();
        }
    }
}

/// <summary>One line of the checklist of a version: what was checked, how it ended, and a word more.</summary>
public sealed record BuildCheck(string Name, string State, string? Detail = null)
{
    public const string Ok = "ok";
    public const string Failed = "failed";
    public const string Skipped = "skipped";
    public const string Warning = "warning";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string ToJson(IEnumerable<BuildCheck> checks) => JsonSerializer.Serialize(checks.ToList(), Json);

    public static IReadOnlyList<BuildCheck> FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<BuildCheck>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The pill of a state.</summary>
    public static string Pill(string state) => state switch
    {
        Ok => "mat-pill--ok",
        Failed => "mat-pill--error",
        Warning => "mat-pill--warning",
        _ => string.Empty,
    };

    public static string Word(string state) => state switch
    {
        Ok => "Passed",
        Failed => "Failed",
        Warning => "Warning",
        _ => "Skipped",
    };
}
