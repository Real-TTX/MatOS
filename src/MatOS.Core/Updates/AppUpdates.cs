using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MatOS.Core.Catalog;
using YamlDotNet.RepresentationModel;

namespace MatOS.Core.Updates;

/// <summary>
/// What the automatic updates do with one app (docs/ARCHITECTURE.md "The updates of the apps"): <see cref="UpdateSettings.AppPolicies"/>, by the id of the app.
/// Without a choice of its own an app follows the automatic updates: installed at night when they are on, else only told.
/// </summary>
public static class AppUpdatePolicy
{
    /// <summary>As the automatic updates say (no entry).</summary>
    public const string Default = "";

    /// <summary>Installed in the night's window.</summary>
    public const string Auto = "auto";

    /// <summary>Looked for and told (a mark, a notification), installed only by a click.</summary>
    public const string Notify = "notify";

    /// <summary>Neither looked for nor told; Update on its page still works.</summary>
    public const string Off = "off";

    public static readonly IReadOnlyList<string> Choices = [Default, Auto, Notify, Off];

    /// <summary>A known choice, or <see cref="Default"/>.</summary>
    public static string Normalize(string? policy)
        => Choices.FirstOrDefault(c => string.Equals(c, policy?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Default;

    public static string Label(string? policy) => Normalize(policy) switch
    {
        Auto => "Install automatically",
        Notify => "Only tell me",
        Off => "Off",
        _ => "As the automatic updates say",
    };

    /// <summary>What applies to an app: its own choice, else install at night when the automatic updates are on, else tell.</summary>
    public static string Effective(UpdateSettings settings, long appId)
    {
        var own = Normalize(settings.AppPolicies.GetValueOrDefault(Key(appId)));
        return own != Default ? own : settings.EffectiveMode == UpdateMode.Off ? Notify : Auto;
    }

    public static string Key(long appId) => appId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>How an update of an app comes about.</summary>
public static class AppUpdateKind
{
    /// <summary>The registry has a newer image under the same tag (<c>:latest</c> moved).</summary>
    public const string Image = "image";

    /// <summary>A newer version tag (<c>1.2</c> → <c>1.3</c>) that MatDock's rule takes.</summary>
    public const string Version = "version";

    /// <summary>The catalog of MatOS names another image for a service than the app runs (a newer entry).</summary>
    public const string Definition = "definition";
}

/// <summary>One service of an app with something newer: what runs now, what comes.</summary>
public sealed record AppUpdateItem(string Service, string Current, string Target, string Kind)
{
    /// <summary>The change in plain words: <c>web: a newer image of ghcr.io/x/y:latest</c>, <c>db: postgres:17 → postgres:18</c>.</summary>
    [JsonIgnore]
    public string Text => Kind switch
    {
        AppUpdateKind.Image when Target == AppUpdateRules.DownloadedTarget => $"{Service}: a newer image of {Current} is downloaded and waits to be started",
        AppUpdateKind.Image => $"{Service}: a newer image of {Current}",
        _ => $"{Service}: {Current} → {Target}",
    };
}

/// <summary>
/// What MatOS last found about the updates of one app (<c>SystemConfig.Updates.Apps</c>, by the id of the app): kept, so the pages, the marks and the night need
/// no request, and it survives a restart of MatDock (which keeps its own look in memory only).
/// </summary>
public sealed class AppUpdateState
{
    /// <summary>When it was last looked for (UTC); null: never.</summary>
    public DateTime? CheckedAt { get; set; }

    /// <summary>Who looked: <c>matdock</c> (its check of the registries) or <c>registry</c> (MatOS itself, when MatDock could not).</summary>
    public string? Source { get; set; }

    public List<AppUpdateItem> Items { get; set; } = [];

    /// <summary>What the look could not find out, in plain words (a registry that did not answer, a private image); the rest is still true.</summary>
    public List<string> Problems { get; set; } = [];

    /// <summary>How the last update ended (UTC, ok, what it said); null before one.</summary>
    public DateTime? UpdatedAt { get; set; }

    public bool? UpdateOk { get; set; }

    public string? UpdateMessage { get; set; }

    [JsonIgnore]
    public bool Pending => Items.Count > 0;

    /// <summary>
    /// Its image is only on this machine (the App Builder's, a local build: <see cref="AppUpdateRules.BuiltHere"/>): no registry is asked and nothing is said
    /// about it; the App Builder brings its new versions.
    /// </summary>
    [JsonIgnore]
    public bool BuiltHere => Source == AppUpdateRules.BuiltHereSource;

    /// <summary>One line: <c>2 updates</c>, <c>Up to date</c>, <c>Could not check</c>, <c>Not checked yet</c>.</summary>
    [JsonIgnore]
    public string Summary => BuiltHere ? "Built here: its versions come from the App Builder"
        : CheckedAt is null ? "Not checked yet"
        : Items.Count > 0 ? (Items.Count == 1 ? "1 update" : $"{Items.Count} updates")
        : Problems.Count > 0 ? "Could not check"
        : "Up to date";
}

/// <summary>
/// The rules of the updates of the apps, pure (docs/ARCHITECTURE.md "The updates of the apps"): MatDock's overview (<c>GET /api/v1/updates</c>) read into
/// <see cref="AppUpdateState"/>, MatDock's and the registries' words made plain, the images a newer catalog entry changes, and how many wait.
/// </summary>
public static class AppUpdateRules
{
    /// <summary>
    /// One row of MatDock's overview as the state of an app: its <c>updates</c> (a moved tag, or a version its rule takes), the error of the look, and the notes
    /// of the images that could not be compared (apiVersion 12: <c>images[].note</c>).
    /// </summary>
    public static AppUpdateState FromMatDock(JsonObject row, DateTime nowUtc)
    {
        var state = new AppUpdateState
        {
            CheckedAt = Date(row["checkedAt"]) ?? nowUtc,
            Source = "matdock",
        };
        foreach (var update in row["updates"] as JsonArray ?? [])
        {
            if (update is not JsonObject item)
            {
                continue;
            }

            var kind = item["kind"]?.GetValue<string>() == "version" ? AppUpdateKind.Version : AppUpdateKind.Image;
            state.Items.Add(new AppUpdateItem(
                item["service"]?.GetValue<string>() ?? "?",
                item["current"]?.GetValue<string>() ?? string.Empty,
                item["target"]?.GetValue<string>() ?? string.Empty,
                kind));
        }

        if (row["error"]?.GetValue<string>() is { Length: > 0 } error)
        {
            state.Problems.Add(Plain(error));
        }

        foreach (var image in row["images"] as JsonArray ?? [])
        {
            if (image is JsonObject i && i["note"]?.GetValue<string>() is { Length: > 0 } note && !Quiet(note))
            {
                var words = $"{i["service"]?.GetValue<string>() ?? "?"}: {Plain(note)}";
                if (!state.Problems.Contains(words))
                {
                    state.Problems.Add(words);
                }
            }
        }

        return state;
    }

    /// <summary>The source of the state of an app whose image is only on this machine (<see cref="AppUpdateState.BuiltHere"/>).</summary>
    public const string BuiltHereSource = "here";

    /// <summary>
    /// The state of an app whose image is only on this machine (owner, 2026-12-07: an app of the App Builder showed a warning of its updates): nothing to look for in a
    /// registry, nothing waits, no problem; so neither *Update all* nor the night nor a notification takes it. Its last update stays as it was.
    /// </summary>
    public static AppUpdateState BuiltHere(AppUpdateState? kept, DateTime nowUtc) => new()
    {
        CheckedAt = nowUtc,
        Source = BuiltHereSource,
        UpdatedAt = kept?.UpdatedAt,
        UpdateOk = kept?.UpdateOk,
        UpdateMessage = kept?.UpdateMessage,
    };

    /// <summary>A note of MatDock that is no problem: a pinned service is left out on purpose.</summary>
    private static bool Quiet(string note) => note.StartsWith("Pinned", StringComparison.Ordinal);

    /// <summary>MatDock's and the registries' words, plain: what is wrong and what to do.</summary>
    public static string Plain(string message)
    {
        var m = message.Trim();
        return m switch
        {
            _ when m.Contains("rate", StringComparison.OrdinalIgnoreCase) && m.Contains("limit", StringComparison.OrdinalIgnoreCase)
                || m.Contains("too many requests", StringComparison.OrdinalIgnoreCase) || m.Contains("429", StringComparison.Ordinal)
                => "The registry asks to wait (too many requests): the next look tries again.",
            _ when m.Contains("credentials", StringComparison.OrdinalIgnoreCase) && m.Contains("unreachable", StringComparison.OrdinalIgnoreCase)
                => "The registry did not answer, or the image is private (it needs a sign-in MatDock does not have).",
            _ when m.Contains("private", StringComparison.OrdinalIgnoreCase) || m.Contains("sign-in", StringComparison.OrdinalIgnoreCase)
                || m.Contains("401", StringComparison.Ordinal) || m.Contains("403", StringComparison.Ordinal)
                => "The image is private: the registry wants a sign-in.",
            _ when m.Contains("does not know the tag", StringComparison.OrdinalIgnoreCase) || m.Contains("404", StringComparison.Ordinal)
                || m.Contains("not found", StringComparison.OrdinalIgnoreCase)
                => "The registry does not know this image or tag (any more).",
            _ when m.Contains("Local digest unknown", StringComparison.OrdinalIgnoreCase) || m.Contains("built on this machine", StringComparison.OrdinalIgnoreCase)
                => "The image was built on this machine: there is no registry to compare it with.",
            _ when m.Contains("did not answer", StringComparison.OrdinalIgnoreCase) || m.Contains("unreachable", StringComparison.OrdinalIgnoreCase)
                || m.Contains("timed out", StringComparison.OrdinalIgnoreCase) || m.Contains("timeout", StringComparison.OrdinalIgnoreCase)
                => "The registry did not answer: no internet, or it is down. The next look tries again.",
            _ => m.TrimEnd('.') + ".",
        };
    }

    /// <summary>The target of an item whose newer image is on this machine already (the update only re-creates the container).</summary>
    public const string DownloadedTarget = "downloaded already";

    /// <summary>A container runs another image than its tag names on this machine now: a newer one was downloaded and not started.</summary>
    public static bool Downloaded(string runningImageId, string? taggedImageId)
        => !string.IsNullOrEmpty(taggedImageId) && !string.Equals(runningImageId, taggedImageId, StringComparison.OrdinalIgnoreCase);

    /// <summary>The image of every service of a compose file (<c>services.&lt;name&gt;.image</c>); a service without one (it is built) is left out.</summary>
    public static Dictionary<string, string> ImagesOf(string? compose)
    {
        var images = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(compose))
        {
            return images;
        }

        YamlStream yaml;
        try
        {
            yaml = YamlText.Load(compose);
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return images;
        }

        if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode root
            || !root.Children.TryGetValue(new YamlScalarNode("services"), out var servicesNode) || servicesNode is not YamlMappingNode services)
        {
            return images;
        }

        foreach (var (name, node) in services.Children)
        {
            if (name is YamlScalarNode { Value: { } service } && node is YamlMappingNode definition
                && definition.Children.TryGetValue(new YamlScalarNode("image"), out var image) && image is YamlScalarNode { Value: { Length: > 0 } value })
            {
                images[service] = value.Trim();
            }
        }

        return images;
    }

    /// <summary>
    /// The services whose image the catalog names differently from the deployed stack: a newer catalog entry (<c>postgres:17</c> → <c>postgres:18</c>). Images with a
    /// variable in them are left out (the deployed file has the value); a stack the person changed in the engine is not compared (the update keeps their version).
    /// </summary>
    public static List<AppUpdateItem> DefinitionChanges(IReadOnlyDictionary<string, string> catalog, IReadOnlyDictionary<string, string> deployed)
        => catalog
            .Where(c => !c.Value.Contains('$', StringComparison.Ordinal) && deployed.TryGetValue(c.Key, out var now) && !now.Contains('$', StringComparison.Ordinal)
                        && !string.Equals(Normalize(c.Value), Normalize(now), StringComparison.OrdinalIgnoreCase))
            .Select(c => new AppUpdateItem(c.Key, deployed[c.Key], c.Value, AppUpdateKind.Definition))
            .OrderBy(i => i.Service, StringComparer.Ordinal)
            .ToList();

    /// <summary>An image as Docker reads it: <c>docker.io/library/</c> left out, no tag means <c>:latest</c>.</summary>
    public static string Normalize(string image)
    {
        var name = image.Trim();
        foreach (var prefix in new[] { "docker.io/library/", "docker.io/", "index.docker.io/library/", "index.docker.io/" })
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                name = name[prefix.Length..];
                break;
            }
        }

        var lastSlash = name.LastIndexOf('/');
        return name.IndexOf('@', StringComparison.Ordinal) < 0 && name.IndexOf(':', lastSlash + 1) < 0 ? name + ":latest" : name;
    }

    /// <summary>Merges what was looked for now into what is kept: the items and problems are the new ones, how the last update ended stays.</summary>
    public static AppUpdateState Merge(AppUpdateState? kept, AppUpdateState found)
    {
        found.UpdatedAt = kept?.UpdatedAt;
        found.UpdateOk = kept?.UpdateOk;
        found.UpdateMessage = kept?.UpdateMessage;
        return found;
    }

    /// <summary>
    /// Whether an update is backed up first (when the automatic updates say so): only an app with something new, or one whose look could not tell (a problem, or
    /// not looked at); an app the look found up to date is not, because a backup may stop it and the engine changes nothing then.
    /// </summary>
    public static bool BackupNeeded(AppUpdateState? found) => found?.CheckedAt is null || found.Pending || found.Problems.Count > 0;

    /// <summary>
    /// An app whose look could not tell (no update found, but a problem: a private image, a registry that did not answer) and that is looked for (not
    /// <see cref="AppUpdatePolicy.Off"/>): *Update all* takes it, as the night does (<see cref="NightApps"/>).
    /// </summary>
    public static bool Unsure(UpdateSettings settings, long id)
        => settings.Apps.GetValueOrDefault(AppUpdatePolicy.Key(id)) is { CheckedAt: not null, Pending: false, Problems.Count: > 0 }
           && AppUpdatePolicy.Effective(settings, id) != AppUpdatePolicy.Off;

    /// <summary>The apps with something to install that are looked for (not <see cref="AppUpdatePolicy.Off"/>), by id.</summary>
    public static List<long> Waiting(UpdateSettings settings, IEnumerable<long> installed)
        => installed.Where(id => settings.Apps.TryGetValue(AppUpdatePolicy.Key(id), out var s) && s.Pending
                                 && AppUpdatePolicy.Effective(settings, id) != AppUpdatePolicy.Off).ToList();

    /// <summary>
    /// What the night installs: the apps set to install by themselves (<see cref="AppUpdatePolicy.Effective"/>) that have something new, or whose look was unsure
    /// (nothing found, but a registry did not answer; or not looked at): as before the checks, such an app is updated, with its backup first.
    /// </summary>
    public static List<long> NightApps(IEnumerable<long> installed, IReadOnlyDictionary<long, AppUpdateState> found, UpdateSettings settings)
        => installed.Where(id => AppUpdatePolicy.Effective(settings, id) == AppUpdatePolicy.Auto
                                 && (!found.TryGetValue(id, out var state) || state.Pending || state.Problems.Count > 0)).ToList();

    /// <summary>How many apps have something new that waits for a click (only told: <see cref="AppUpdatePolicy.Notify"/>).</summary>
    public static int Told(IEnumerable<long> installed, IReadOnlyDictionary<long, AppUpdateState> found, UpdateSettings settings)
        => installed.Count(id => AppUpdatePolicy.Effective(settings, id) == AppUpdatePolicy.Notify && found.TryGetValue(id, out var state) && state.Pending);

    /// <summary>
    /// What waits, as a short key (the apps and what each would get): the notification of the waiting updates is raised again only when this changes, not on
    /// every look that finds the same.
    /// </summary>
    public static string WaitingKey(UpdateSettings settings, IEnumerable<long> apps)
    {
        var text = string.Join('|', apps.OrderBy(id => id).Select(id =>
            AppUpdatePolicy.Key(id) + ":" + string.Join(',', (settings.Apps.GetValueOrDefault(AppUpdatePolicy.Key(id))?.Items ?? [])
                .OrderBy(i => i.Service, StringComparer.Ordinal).Select(i => i.Service + "=" + i.Target))));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..16].ToLowerInvariant();
    }

    /// <summary>Whether the night has anything to do: the automatic updates are on, or an app is set to install by itself.</summary>
    public static bool NightRuns(UpdateSettings settings)
        => settings.EffectiveMode != UpdateMode.Off || settings.AppPolicies.Values.Any(p => AppUpdatePolicy.Normalize(p) == AppUpdatePolicy.Auto);

    /// <summary>
    /// How far an update of several apps is, from its log (<see cref="AppUpdateService.UpdateManyAsync"/>: <see cref="AppUpdateService.CountLine"/> with how many,
    /// then <see cref="AppUpdateService.AppMark"/> and the name before each): how many are done, how many in all, the one now.
    /// </summary>
    public static (int Done, int Total, string? Current) Progress(string log)
    {
        string? current = null;
        var started = 0;
        var total = 0;
        foreach (var raw in log.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (Sections.Contains(line.Trim()))
            {
                // the parts of Update all and of the night (this computer, MatOS) are not apps
                continue;
            }

            if (line.StartsWith(AppUpdateService.CountLine, StringComparison.Ordinal)
                && int.TryParse(line[AppUpdateService.CountLine.Length..].Trim().TrimEnd('.'), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n))
            {
                total = n;
            }
            else if (line.StartsWith(AppUpdateService.AppMark, StringComparison.Ordinal))
            {
                started++;
                current = line[AppUpdateService.AppMark.Length..].Trim();
            }
        }

        total = Math.Max(total, started);
        return (Math.Max(0, started - 1), total, current);
    }

    /// <summary>The apps an update of several has begun so far, from its log (<see cref="AppUpdateService.AppMark"/> and the name), in order; the last one runs.</summary>
    public static List<string> Started(string log)
        => log.Split('\n').Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith(AppUpdateService.AppMark, StringComparison.Ordinal) && !Sections.Contains(l.Trim()))
            .Select(l => l[AppUpdateService.AppMark.Length..].Trim())
            .ToList();

    private static readonly HashSet<string> Sections = new([AutoUpdate.HostSection, AutoUpdate.SelfSection, AutoUpdate.AppsSection], StringComparer.Ordinal);

    /// <summary>
    /// Which of the apps asked for an *Update* takes (Settings, Updates: the button of a row, Update selected; the page of an app): every installed one asked
    /// for, whatever its last look found and whatever the automatic updates do with it. An app that looked up to date, could not be checked, was never looked
    /// for or is set to off is updated all the same (the engine pulls and re-creates only what changed); before, Settings, Updates offered an update only to
    /// the apps its last look had found something for. Only one that already has an update of its own queued or running is left out (<paramref name="busy"/>).
    /// In the order of the night (<paramref name="installed"/>: the engines first); an id that is not installed is dropped.
    /// </summary>
    public static (List<long> Take, List<long> Busy) Request(IReadOnlyList<long> installed, IEnumerable<long> requested, IReadOnlySet<long> busy)
    {
        var asked = requested.ToHashSet();
        var take = installed.Where(id => asked.Contains(id) && !busy.Contains(id)).ToList();
        var left = installed.Where(id => asked.Contains(id) && busy.Contains(id)).ToList();
        return (take, left);
    }

    /// <summary>What a finished update of an app says when the engine had nothing to change (it pulled, and nothing was newer).</summary>
    public const string NothingNew = "Nothing new to install: it already runs the newest images.";

    private static DateTime? Date(JsonNode? node)
        => node is null ? null : node.GetValueKind() == System.Text.Json.JsonValueKind.String && DateTime.TryParse(node.GetValue<string>(),
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
            ? at : null;
}
