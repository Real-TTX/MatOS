using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatOS.Core.Catalog;
using MatOS.Core.Security;

namespace MatOS.Core.Apps;

/// <summary>Resolves the answers of the install form against the catalog's variable definitions and stores them.</summary>
public static class AppVariables
{
    private const string Alphabet = "abcdefghijkmnopqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    /// <summary>A random password that is safe in <c>.env</c> files, URLs and connection strings (letters and digits only).</summary>
    public static string GenerateSecret(int length = 24) => RandomNumberGenerator.GetString(Alphabet, length);

    /// <summary>
    /// Builds the final value of every catalog variable from the form input: the typed value, else a generated
    /// secret, else the default. Variables that are already known (an update of an installed app) are kept.
    /// </summary>
    public static Dictionary<string, string> Resolve(
        CatalogApp app,
        IReadOnlyDictionary<string, string?> input,
        IReadOnlyDictionary<string, string>? existing,
        List<string> errors)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var variable in app.Variables)
        {
            input.TryGetValue(variable.Key, out var typed);
            var value = typed?.Trim();

            if (string.IsNullOrEmpty(value) && existing is not null && existing.TryGetValue(variable.Key, out var known) && !string.IsNullOrEmpty(known))
            {
                value = known;
            }

            if (string.IsNullOrEmpty(value) && variable.Generate)
            {
                value = GenerateSecret();
            }

            if (string.IsNullOrEmpty(value))
            {
                value = variable.Default;
            }

            if (string.IsNullOrEmpty(value))
            {
                if (variable.Required)
                {
                    errors.Add($"{LabelOf(variable)} is required.");
                }

                value = string.Empty;
            }
            else if (value.Contains('\'') || value.Contains('\n') || value.Contains('\r'))
            {
                errors.Add($"{LabelOf(variable)} must not contain a single quote or a line break.");
            }
            else if (variable.Type.Equals("number", StringComparison.OrdinalIgnoreCase) && !int.TryParse(value, out _))
            {
                errors.Add($"{LabelOf(variable)} must be a number.");
            }

            result[variable.Key] = value;
        }

        // The data folders: the name of the chosen volume, or empty for the app's own (docs/CATALOG.md "Data folders").
        var further = input.ContainsKey(AppMounts.Key) ? [] : AppMounts.Parse(existing?.GetValueOrDefault(AppMounts.Key));
        foreach (var folder in app.Folders)
        {
            var chosen = input.TryGetValue(folder.Key, out var typed) ? typed?.Trim() : null;
            if (chosen is null && existing is not null && existing.TryGetValue(folder.Key, out var known))
            {
                chosen = known;
            }

            // A folder that is new to an app whose person mounted a volume just there (an update of the entry, or of what MatOS reads in it): that volume is the choice,
            // and the app keeps its data. Never one it was given to read only: the app would write there.
            if (chosen is null && further.Find(m => folder.Mounts.Contains($"{m.Service}:{AppMounts.NormalizePath(m.Path)}", StringComparer.Ordinal)) is { } there)
            {
                if (there.ReadOnly && !folder.ReadOnly)
                {
                    errors.Add($"{app.Name} keeps data of its own at {there.Path} ({folder.Name}), where it has {there.Volume} as a further folder, read-only. Remove the further folder or choose {there.Volume} for {folder.Name}.");
                }

                chosen = there.Volume;
            }

            chosen ??= string.Empty;
            if (chosen.Length > 0 && !Volumes.VolumePaths.IsVolumeName(chosen))
            {
                errors.Add($"{folder.Name}: the volume '{chosen}' is not a name of a volume.");
                chosen = string.Empty;
            }

            result[folder.Key] = chosen;
        }

        // The extra mounts (AppMounts): typed ones are checked; the ones the app has are kept as far as they still fit (an update of the catalog entry never
        // fails on them). Kept only when there are any.
        if (input.TryGetValue(AppMounts.Key, out var typedMounts))
        {
            var text = typedMounts?.Trim() ?? string.Empty;
            var mounts = AppMounts.Parse(text);
            var problems = AppMounts.Validate(app, mounts);
            if (mounts.Count != text.Split(';', StringSplitOptions.RemoveEmptyEntries).Length)
            {
                problems.Add("A further folder could not be read.");
            }

            errors.AddRange(problems);
            if (problems.Count == 0 && mounts.Count > 0)
            {
                result[AppMounts.Key] = AppMounts.Format(mounts);
            }
        }
        else if (existing is not null && existing.TryGetValue(AppMounts.Key, out var knownMounts))
        {
            var kept = AppMounts.Parse(knownMounts).Where(m => AppMounts.Validate(app, [m]).Count == 0).ToList();
            if (kept.Count > 0)
            {
                result[AppMounts.Key] = AppMounts.Format(kept);
            }
        }

        // The networks of its choice (docs/ARCHITECTURE.md "Networks"): kept only when it is not All apps, so an app that never chose has exactly what it had.
        // Whether its groups exist is checked where the choice is made (the store page, the app's tab Network); a group that is gone is left out when it is rendered.
        var networks = input.TryGetValue(Networks.AppNetworks.Key, out var typedNetworks) ? typedNetworks : existing?.GetValueOrDefault(Networks.AppNetworks.Key);
        if (Networks.AppNetworks.Parse(networks) is { IsDefault: false } choice)
        {
            result[Networks.AppNetworks.Key] = Networks.AppNetworks.Format(choice);
        }

        return result;
    }

    /// <summary>The defaults of the variables; of one an entry names twice the last, as <see cref="Resolve"/> takes it.</summary>
    public static Dictionary<string, string> Defaults(CatalogApp app)
        => app.Variables.Where(v => v.Default is not null).GroupBy(v => v.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Default!, StringComparer.Ordinal);

    /// <summary>The extra mounts of an app (<see cref="AppMounts"/>) from its variables.</summary>
    public static List<AppMount> Mounts(IReadOnlyDictionary<string, string> variables)
        => AppMounts.Parse(variables.GetValueOrDefault(AppMounts.Key));

    /// <summary>The data folders that lie on a volume the person chose: the compose volume of the entry and the name of that volume.</summary>
    public static Dictionary<string, string> Folders(CatalogApp app, IReadOnlyDictionary<string, string> variables)
        => app.Folders
            .Where(f => variables.TryGetValue(f.Key, out var v) && !string.IsNullOrEmpty(v))
            .ToDictionary(f => f.Volume, f => variables[f.Key], StringComparer.Ordinal);

    private static string LabelOf(CatalogVariable variable)
        => string.IsNullOrWhiteSpace(variable.Label) ? variable.Key : variable.Label;

    /// <summary>The content of the app's <c>.env</c> file: the MatOS built-ins followed by the variables.</summary>
    public static string BuildEnvFile(IReadOnlyDictionary<string, string> builtIns, IReadOnlyDictionary<string, string> variables)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Generated by MatOS. Rewritten on every install and update.");
        foreach (var (key, value) in builtIns)
        {
            sb.Append(key).Append('=').AppendLine(Quote(value));
        }

        foreach (var (key, value) in variables)
        {
            sb.Append(key).Append('=').AppendLine(Quote(value));
        }

        return sb.ToString().ReplaceLineEndings("\n");
    }

    // Single quotes keep $, # and spaces literal in a compose .env file; values never contain a single quote (see Resolve).
    private static string Quote(string value) => "'" + value + "'";

    // ---------------------------------------------------------------- storage (secrets are protected at rest)

    public static string Serialize(CatalogApp app, IReadOnlyDictionary<string, string> values, ISecretProtector protector)
    {
        var stored = new Dictionary<string, string>();
        foreach (var (key, value) in values)
        {
            var secret = app.Variables.FirstOrDefault(v => v.Key == key)?.IsSecret ?? false;
            stored[key] = secret && !string.IsNullOrEmpty(value) ? protector.Protect(value) : value;
        }

        return JsonSerializer.Serialize(stored);
    }

    public static Dictionary<string, string> Deserialize(CatalogApp? app, string? json, ISecretProtector protector)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return values;
        }

        var stored = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
        foreach (var (key, value) in stored)
        {
            var secret = app?.Variables.FirstOrDefault(v => v.Key == key)?.IsSecret ?? false;
            values[key] = secret && !string.IsNullOrEmpty(value) ? TryUnprotect(protector, value) : value;
        }

        return values;
    }

    private static string TryUnprotect(ISecretProtector protector, string value)
    {
        try
        {
            return protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            // The key ring was lost: the value cannot be read any more. The app keeps running with what compose has.
            return string.Empty;
        }
    }
}

/// <summary>A line of the "credentials" card of an app.</summary>
public sealed record CredentialLine(string Label, string Value, bool Secret);

/// <summary>Builds and stores the credentials card of an installed app.</summary>
public static class AppCredentials
{
    public static List<CredentialLine> Build(CatalogApp app, IReadOnlyDictionary<string, string> variables)
        => app.Credentials
            .Select(c => new CredentialLine(c.Label, EnvSubstitution.Apply(c.Value, variables), c.Secret))
            .Where(c => !string.IsNullOrWhiteSpace(c.Value))
            .ToList();

    public static string? Serialize(IReadOnlyCollection<CredentialLine> lines, ISecretProtector protector)
    {
        if (lines.Count == 0)
        {
            return null;
        }

        var stored = lines.Select(l => new CredentialLine(l.Label, l.Secret ? protector.Protect(l.Value) : l.Value, l.Secret));
        return JsonSerializer.Serialize(stored);
    }

    public static List<CredentialLine> Deserialize(string? json, ISecretProtector protector)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        var stored = JsonSerializer.Deserialize<List<CredentialLine>>(json) ?? [];
        return stored
            .Select(l =>
            {
                if (!l.Secret)
                {
                    return l;
                }

                try
                {
                    return l with { Value = protector.Unprotect(l.Value) };
                }
                catch (CryptographicException)
                {
                    return l with { Value = "(unreadable)" };
                }
            })
            .ToList();
    }
}
