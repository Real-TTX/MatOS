using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MatOS.Core.Builder;

/// <summary>What the AI answered, read: the manifest (or null when it sent none: a change keeps the one before), the files it wrote and the files it removed.</summary>
public sealed record BuilderAnswer(BuilderManifest? Manifest, IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> Deletes, IReadOnlyList<string> Problems)
{
    public bool HasWork => Files.Count > 0 || Deletes.Count > 0;
}

/// <summary>
/// Reads the answer of the AI (the format of <c>Instructions/format.md</c>):
/// <code>
/// &lt;&lt;&lt;MANIFEST
/// { "name": "...", ... }
/// MANIFEST&gt;&gt;&gt;
/// &lt;&lt;&lt;FILE src/Program.cs
/// ...the whole file...
/// FILE&gt;&gt;&gt;
/// &lt;&lt;&lt;DELETE old.txt&gt;&gt;&gt;
/// </code>
/// Text outside the blocks is ignored (a model that talks before or after), and so are Markdown fences around a block or around a file's content.
/// </summary>
public static partial class BuilderOutput
{
    public const string ManifestStart = "<<<MANIFEST";
    public const string ManifestEnd = "MANIFEST>>>";
    public const string FileStart = "<<<FILE ";
    public const string FileEnd = "FILE>>>";
    public const string DeleteStart = "<<<DELETE ";
    public const string DeleteEnd = ">>>";

    public static BuilderAnswer Parse(string? text)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var deletes = new List<string>();
        var problems = new List<string>();
        BuilderManifest? manifest = null;

        var lines = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            var trimmed = line.Trim();

            if (trimmed == ManifestStart)
            {
                var (body, next, closed) = Block(lines, i + 1, ManifestEnd);
                i = next;
                if (!closed)
                {
                    problems.Add("The manifest is not closed with MANIFEST>>>.");
                }

                manifest = ReadManifest(StripFence(body), problems);
                continue;
            }

            if (trimmed.StartsWith(FileStart, StringComparison.Ordinal))
            {
                var path = trimmed[FileStart.Length..].Trim();
                var (body, next, closed) = Block(lines, i + 1, FileEnd);
                i = next;
                if (!closed)
                {
                    problems.Add($"The file {path} is not closed with FILE>>> (the answer may have been cut off).");
                    continue;
                }

                if (path.Length == 0)
                {
                    problems.Add("A file without a path.");
                    continue;
                }

                if (files.ContainsKey(path))
                {
                    problems.Add($"The file {path} was written twice: the last one counts.");
                }

                files[path] = StripFence(body);
                continue;
            }

            if (trimmed.StartsWith(DeleteStart, StringComparison.Ordinal) && trimmed.EndsWith(DeleteEnd, StringComparison.Ordinal))
            {
                var path = trimmed[DeleteStart.Length..^DeleteEnd.Length].Trim();
                if (path.Length > 0 && !deletes.Contains(path))
                {
                    deletes.Add(path);
                }
            }
        }

        foreach (var path in deletes.Where(files.ContainsKey).ToList())
        {
            problems.Add($"The file {path} was written and removed: it is kept as written.");
            deletes.Remove(path);
        }

        return new BuilderAnswer(manifest, files, deletes, problems);
    }

    /// <summary>The lines from <paramref name="from"/> up to the line <paramref name="end"/>; the index of that line; false when it never came.</summary>
    private static (string Body, int Next, bool Closed) Block(string[] lines, int from, string end)
    {
        var body = new StringBuilder();
        for (var j = from; j < lines.Length; j++)
        {
            if (lines[j].Trim() == end)
            {
                return (body.ToString(), j, true);
            }

            body.Append(lines[j]).Append('\n');
        }

        return (body.ToString(), lines.Length, false);
    }

    /// <summary>The content without a Markdown fence around it (<c>```csharp</c> ... <c>```</c>), which some models add; one line break at the end.</summary>
    public static string StripFence(string body)
    {
        var lines = body.Split('\n').ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var start = 0;
        while (start < lines.Count && lines[start].Trim().Length == 0)
        {
            start++;
        }

        if (lines.Count - start >= 2 && FenceOpen().IsMatch(lines[start].Trim()) && lines[^1].Trim() == "```")
        {
            lines = lines.Skip(start + 1).Take(lines.Count - start - 2).ToList();
        }

        return lines.Count == 0 ? string.Empty : string.Join('\n', lines) + "\n";
    }

    private static BuilderManifest? ReadManifest(string json, List<string> problems)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<BuilderManifest>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web) { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip });
            if (manifest is null)
            {
                problems.Add("The manifest is empty.");
                return null;
            }

            Normalize(manifest, problems);
            return manifest;
        }
        catch (JsonException ex)
        {
            problems.Add("The manifest is not valid JSON: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// The manifest made safe and complete: a name, a known category and stack, a colour, a port inside the container (1024 to 65535) and a data folder that is an
    /// absolute path of its own (not the root, not <c>/source</c>, which is the source of the app, not a folder of the system).
    /// </summary>
    public static void Normalize(BuilderManifest manifest, List<string> problems)
    {
        manifest.Name = OneLine(manifest.Name, 40);
        manifest.Tagline = OneLine(manifest.Tagline, 90);
        manifest.Description = OneLine(manifest.Description, 600);
        manifest.Summary = (manifest.Summary ?? string.Empty).Trim();
        if (manifest.Summary.Length > 1200)
        {
            manifest.Summary = manifest.Summary[..1200];
        }

        if (manifest.Name.Length == 0)
        {
            problems.Add("The manifest has no name.");
        }

        manifest.Category = BuilderManifest.Categories.FirstOrDefault(c => c.Equals(manifest.Category?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? "Productivity";
        manifest.Accent = Accent().IsMatch(manifest.Accent ?? string.Empty) ? manifest.Accent!.ToLowerInvariant() : string.Empty;
        manifest.Stack = (manifest.Stack ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "dotnet" or ".net" or "aspnet" or "csharp" => BuilderStacks.DotNet,
            "node" or "nodejs" or "node.js" => BuilderStacks.Node,
            "static" or "html" => BuilderStacks.Static,
            _ => string.Empty,
        };

        if (manifest.Port is < 1024 or > 65535)
        {
            problems.Add($"The port {manifest.Port} is not one an app may listen on (1024 to 65535): {BuilderManifest.DefaultPort} is used.");
            manifest.Port = BuilderManifest.DefaultPort;
        }

        var data = (manifest.DataPath ?? string.Empty).Trim().TrimEnd('/');
        if (data.Length == 0)
        {
            data = BuilderManifest.DefaultDataPath;
        }

        if (!DataPathPattern().IsMatch(data) || data.Split('/').Any(s => s is "." or "..") || ForbiddenData.Any(f => data == f || data.StartsWith(f + "/", StringComparison.Ordinal)))
        {
            problems.Add($"The data folder {data} cannot be used: {BuilderManifest.DefaultDataPath} is used.");
            data = BuilderManifest.DefaultDataPath;
        }

        manifest.DataPath = data;
        NormalizeExtras(manifest, problems);
    }

    public const int MaxOptions = 12;
    public const int MaxVolumes = 4;

    /// <summary>The names an option may not take: what MatOS, the bindings, the companions or the stacks set themselves.</summary>
    private static readonly string[] ReservedPrefixes = ["MAT_", "MATAI_", "MATSMTP_", "MATOS_", "MV_", "OIDC_", "POSTGRES_", "REDIS_", "ASPNETCORE_", "DOTNET_", "NODE_", "MADE_"];

    private static readonly string[] ReservedKeys = ["TZ", "PORT", "DATA_PATH", "DATABASE_URL", "PATH", "HOME", "HOSTNAME", "USER", "LANG"];

    /// <summary>
    /// What a manifest may ask of MatOS beyond its port and data folder, made safe: options with a key of its own (not one MatOS or a binding sets), a type MatOS
    /// knows and a default that fits into <c>.env</c>; volumes with a plain name at a path of their own (not over the data folder, the source or the system);
    /// companions of the fixed list; a health path that is a plain path. What does not fit is left out with a note.
    /// </summary>
    public static void NormalizeExtras(BuilderManifest manifest, List<string> problems)
    {
        var health = (manifest.HealthPath ?? string.Empty).Trim();
        if (health.Length == 0)
        {
            health = BuilderManifest.DefaultHealthPath;
        }
        else if (!HealthPattern().IsMatch(health) || health.Contains("..", StringComparison.Ordinal))
        {
            problems.Add($"The health path {health} is not a plain path: {BuilderManifest.DefaultHealthPath} is used.");
            health = BuilderManifest.DefaultHealthPath;
        }

        manifest.HealthPath = health;

        var options = new List<BuilderOption>();
        foreach (var option in manifest.OptionList)
        {
            var key = (option.Key ?? string.Empty).Trim();
            if (!OptionKey().IsMatch(key) || ReservedKeys.Contains(key) || ReservedPrefixes.Any(p => key.StartsWith(p, StringComparison.Ordinal)))
            {
                problems.Add($"The option {key} cannot be used: its name must be capitals, digits and _, and not one MatOS sets itself.");
                continue;
            }

            if (options.Any(o => o.Key == key))
            {
                continue;
            }

            if (options.Count == MaxOptions)
            {
                problems.Add($"More than {MaxOptions} options: the rest are left out.");
                break;
            }

            var type = (option.Type ?? "text").Trim().ToLowerInvariant() switch
            {
                "secret" or "password" => "secret",
                "number" or "int" or "integer" => "number",
                _ => "text",
            };
            var value = option.Default is null ? null : OneLine(option.Default, 200).Replace("’", "'", StringComparison.Ordinal);
            if (value is not null && (value.Contains('\'') || type == "secret"
                || (type == "number" && !int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out _))))
            {
                // A secret never has a default (it is generated), a single quote cannot be written into .env, and a number is a whole number (as MatOS checks it).
                value = null;
            }

            options.Add(new BuilderOption
            {
                Key = key,
                Label = OneLine(option.Label, 60) is { Length: > 0 } label ? label : key,
                Type = type,
                Default = string.IsNullOrEmpty(value) ? null : value,
                Help = OneLine(option.Help, 200) is { Length: > 0 } help ? help : null,
                Required = option.Required && type != "secret",
            });
        }

        manifest.Options = options;

        var volumes = new List<BuilderVolume>();
        foreach (var volume in manifest.VolumeList)
        {
            var name = (volume.Name ?? string.Empty).Trim().ToLowerInvariant();
            var path = (volume.Path ?? string.Empty).Trim().TrimEnd('/');
            if (!VolumeName().IsMatch(name) || name is "data" or "source" || BuilderCompanions.IsKnown(name) || volumes.Any(v => v.Name == name))
            {
                problems.Add($"The volume {name} cannot be used: a plain name (letters, digits, -) that is not data, source or a companion.");
                continue;
            }

            if (!DataPathPattern().IsMatch(path) || path.Split('/').Any(s => s is "." or "..") || ForbiddenData.Any(f => path == f || path.StartsWith(f + "/", StringComparison.Ordinal))
                || Overlaps(path, manifest.DataPath) || volumes.Any(v => Overlaps(path, v.Path)))
            {
                problems.Add($"The volume {name} at {path} cannot be used: a path of its own, not in or over the data folder, the source or the system.");
                continue;
            }

            if (volumes.Count == MaxVolumes)
            {
                problems.Add($"More than {MaxVolumes} volumes: the rest are left out.");
                break;
            }

            volumes.Add(new BuilderVolume { Name = name, Path = path, Label = OneLine(volume.Label, 60) is { Length: > 0 } label ? label : name });
        }

        manifest.Volumes = volumes;

        var companions = new List<string>();
        foreach (var companion in manifest.CompanionList)
        {
            var name = (companion ?? string.Empty).Trim().ToLowerInvariant() switch
            {
                "postgresql" or "postgres" or "pg" => BuilderCompanions.Postgres,
                var other => other,
            };
            if (!BuilderCompanions.IsKnown(name))
            {
                problems.Add($"The companion {companion} is not one MatOS runs (only {string.Join(", ", BuilderCompanions.All)}).");
                continue;
            }

            if (!companions.Contains(name))
            {
                companions.Add(name);
            }
        }

        manifest.Companions = companions;
    }

    private static bool Overlaps(string a, string b)
        => a == b || a.StartsWith(b + "/", StringComparison.Ordinal) || b.StartsWith(a + "/", StringComparison.Ordinal);

    /// <summary>Folders an app's data must not be put over.</summary>
    private static readonly string[] ForbiddenData = ["/source", "/proc", "/sys", "/dev", "/etc", "/bin", "/sbin", "/lib", "/lib64", "/usr", "/boot", "/run", "/var/run"];

    private static string OneLine(string? value, int max)
    {
        var text = string.Join(' ', (value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("'", "’", StringComparison.Ordinal);
        return text.Length > max ? text[..max].TrimEnd() : text;
    }

    [GeneratedRegex("^```[A-Za-z0-9#+._-]*$")]
    private static partial Regex FenceOpen();

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex Accent();

    [GeneratedRegex("^/[a-z0-9_][a-z0-9/_.-]*$")]
    private static partial Regex DataPathPattern();

    [GeneratedRegex("^/[A-Za-z0-9/_.-]{0,100}$")]
    private static partial Regex HealthPattern();

    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,40}$")]
    private static partial Regex OptionKey();

    [GeneratedRegex("^[a-z][a-z0-9-]{0,20}$")]
    private static partial Regex VolumeName();
}
