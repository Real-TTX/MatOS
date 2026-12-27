using System.Text.RegularExpressions;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace MatOS.Core.Catalog;

/// <summary>
/// Turns a catalog file (compose + <c>x-matos</c>) into a <see cref="CatalogApp"/>. A file of Mattiverse (<c>x-mattiverse</c>: a catalog copy in
/// <c>/data/catalog</c>, the compose file of a stack it gave MatDock) is read the same way; with both blocks <c>x-matos</c> wins.
/// </summary>
public static partial class CatalogParser
{
    /// <summary>The block of a catalog entry.</summary>
    public const string Block = "x-matos";

    private static readonly IDeserializer MetaDeserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private static readonly IDeserializer GenericDeserializer = new DeserializerBuilder().Build();

    private sealed class Document
    {
        [YamlMember(Alias = Block, ApplyNamingConventions = false)]
        public CatalogApp? Meta { get; set; }

        [YamlMember(Alias = Configuration.Mattiverse.CatalogBlock, ApplyNamingConventions = false)]
        public CatalogApp? LegacyMeta { get; set; }
    }

    /// <summary>
    /// Parses one file. Throws <see cref="FormatException"/> with a readable message when it is not a valid entry. <paramref name="filesBesideEntry"/>: an entry of an
    /// app source (docs/ARCHITECTURE.md "App sources"), whose pictures are files of its repository, relative to the entry (<see cref="Sources.SourceFolder"/> finds them).
    /// <paramref name="deployed"/>: the compose file MatOS wrote from an entry of any origin (<see cref="ComposeRenderer"/>), read back from the engine: its pictures are
    /// those of either kind, and a data folder the person put on a volume of their own is an external volume there.
    /// </summary>
    public static CatalogApp Parse(string yaml, string source, bool filesBesideEntry = false, bool deployed = false)
    {
        try
        {
            return ParseEntry(yaml, source, filesBesideEntry || deployed, deployed);
        }
        catch (Exception ex) when (ex is not (FormatException or OutOfMemoryException))
        {
            // An entry may be anyone's: what is wrong with one never takes the catalog down, and with it every other app.
            throw new FormatException($"{source}: the '{Block}' block cannot be read, a value it needs may be empty ({ex.Message})", ex);
        }
    }

    private static CatalogApp ParseEntry(string yaml, string source, bool filesBesideEntry, bool deployed)
    {
        Document document;
        try
        {
            document = YamlText.Deserialize<Document>(MetaDeserializer, yaml) ?? new Document();
        }
        catch (Exception ex)
        {
            throw new FormatException($"{source}: {ex.Message}", ex);
        }

        var app = document.Meta ?? document.LegacyMeta ?? throw new FormatException($"{source}: the top-level '{Block}' block is missing.");
        DropEmpty(app);
        if (!IdRegex().IsMatch(app.Id))
        {
            throw new FormatException($"{source}: 'id' must be lowercase letters, digits and dashes (got '{app.Id}').");
        }

        if (string.IsNullOrWhiteSpace(app.Name))
        {
            throw new FormatException($"{source}: 'name' is missing.");
        }

        ReadState(app, source);
        ReadScreenshots(app, source, filesBesideEntry);
        app.ComposeYaml = yaml;
        app.Source = source;
        ReadServices(app, yaml, source);

        if (app.Ui is not null)
        {
            if (!app.ServiceNames.Contains(app.Ui.Service))
            {
                throw new FormatException($"{source}: ui.service '{app.Ui.Service}' is not a service of the compose file.");
            }

            if (app.Ui.Port is <= 0 or > 65535)
            {
                throw new FormatException($"{source}: ui.port is missing or invalid.");
            }
        }

        foreach (var shared in app.Shared.Except(app.ServiceNames, StringComparer.Ordinal))
        {
            throw new FormatException($"{source}: shared service '{shared}' is not a service of the compose file.");
        }

        if (app.Routes is { } routes && !app.ServiceNames.Contains(routes.Service))
        {
            throw new FormatException($"{source}: routes.service '{routes.Service}' is not a service of the compose file.");
        }

        if (app.Mail?.Sender is { } sender && !SenderRegex().IsMatch(sender))
        {
            throw new FormatException($"{source}: mail.sender must be the part of an address before the @ (letters, digits, dots, dashes; got '{sender}').");
        }

        // The old keys of the engines' capabilities, read into the generic list (a catalog copy of an earlier MatOS keeps working).
        if (app.Identity is { } identity && !app.Uses(Capabilities.IdentityOidc))
        {
            app.Consumes.Add(new CatalogConsumes
            {
                Capability = Capabilities.IdentityOidc,
                Params = new Dictionary<string, string> { ["callback"] = identity.Callback, ["signedOut"] = identity.SignedOut, ["backchannel"] = identity.Backchannel },
            });
        }

        if (app.Mail is { } mail && !app.Uses(Capabilities.MailSmtp))
        {
            app.Consumes.Add(new CatalogConsumes
            {
                Capability = Capabilities.MailSmtp,
                Params = mail.Sender is { } named ? new Dictionary<string, string> { ["sender"] = named } : new Dictionary<string, string>(),
            });
        }

        foreach (var consumed in app.Consumes)
        {
            consumed.Params ??= new Dictionary<string, string>();
            // area.verb (mail.smtp), or notify: MatOS's own, one word (docs/CATALOG.md "The platform contract and what an app uses").
            if (!(CapabilityRegex().IsMatch(consumed.Capability ?? string.Empty) || consumed.Capability == Capabilities.Notify) || consumed.Version < 1)
            {
                throw new FormatException($"{source}: consumes: \"{consumed.Capability}\" version {consumed.Version} is not a capability like mail.smtp with a version from 1.");
            }

            if (consumed.Params.TryGetValue("sender", out var senderParam) && !SenderRegex().IsMatch(senderParam))
            {
                throw new FormatException($"{source}: the sender of {consumed.Capability} must be the part of an address before the @ (letters, digits, dots, dashes; got '{senderParam}').");
            }
        }

        if ((app.Platform || app.Uses(Capabilities.IdentityOidc)) && app.Ui is null)
        {
            throw new FormatException($"{source}: 'platform' and 'identity.oidc' need a 'ui' (the service that answers /api and /signin-oidc).");
        }

        if (app.NodeListen is { } listen && app.Variables.All(v => v.Key != listen))
        {
            throw new FormatException($"{source}: nodeListen names '{listen}', which is not a variable of the entry.");
        }

        ReadFolders(app, yaml, source, deployed);
        ReadHome(app, source);
        AddManagedVariables(app);
        return app;
    }

    /// <summary>
    /// A key without a value (<c>tagline:</c>) is null in YAML, as is an empty item of a list: it counts as one that is not there, in the items of a list as well
    /// (<c>type:</c> of a variable is <c>text</c>). A variable without a key is not there either: its answer would reach nothing. It is left out, not refused, because the
    /// app works without it and may be installed already.
    /// </summary>
    private static void DropEmpty(CatalogApp app)
    {
        static List<T> Given<T>(List<T>? list) => list?.Where(item => item is not null).ToList() ?? [];

        app.Id ??= string.Empty;
        app.Tagline ??= string.Empty;
        app.Description ??= string.Empty;
        app.Category ??= new CatalogApp().Category;
        app.Role ??= AppRoles.App;
        app.Screenshots = Given(app.Screenshots);
        app.Notes = Given(app.Notes);
        app.Shared = Given(app.Shared);
        app.Variables = Given(app.Variables).Where(v => !string.IsNullOrWhiteSpace(v.Key)).ToList();
        app.Credentials = Given(app.Credentials);
        app.Folders = Given(app.Folders);
        app.Consumes = Given(app.Consumes);
        foreach (var variable in app.Variables)
        {
            variable.Label ??= string.Empty;
            variable.Type ??= new CatalogVariable().Type;
        }

        foreach (var credential in app.Credentials)
        {
            credential.Label ??= string.Empty;
            credential.Value ??= string.Empty;
        }

        if (app.Identity is { } identity)
        {
            var usual = new CatalogIdentity();
            identity.Callback ??= usual.Callback;
            identity.SignedOut ??= usual.SignedOut;
            identity.Backchannel ??= usual.Backchannel;
        }
    }

    /// <summary>
    /// The choices for the home screen (docs/CATALOG.md "Choices for the home screen"): each with an id, words and at least one launcher, an id once, and only for
    /// an app of the platform contract (the launchers come from its <c>/api</c>). Each gets a hidden variable (<see cref="CatalogHomeExtra.Key"/>) with its default,
    /// so the choice is kept like every value of the app.
    /// </summary>
    private static void ReadHome(CatalogApp app, string source)
    {
        if (app.Home is not { } home)
        {
            return;
        }

        home.Extras ??= new();
        if (home.Extras.Count > 0 && !app.Platform)
        {
            throw new FormatException($"{source}: home.extras needs 'platform: true': the launchers come from the app's /api.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var keys = app.Variables.Select(v => v.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var extra in home.Extras)
        {
            extra.Id ??= string.Empty;
            if (!IdRegex().IsMatch(extra.Id))
            {
                throw new FormatException($"{source}: home.extras: the id must be lowercase letters, digits and dashes (got '{extra.Id}').");
            }

            if (!seen.Add(extra.Id))
            {
                throw new FormatException($"{source}: home.extras: '{extra.Id}' is named twice.");
            }

            if (string.IsNullOrWhiteSpace(extra.Label))
            {
                throw new FormatException($"{source}: home.extras: '{extra.Id}' needs a label (the words of its checkbox).");
            }

            extra.Launchers = (extra.Launchers ?? []).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).Distinct(StringComparer.Ordinal).ToList();
            if (extra.Launchers.Count == 0)
            {
                throw new FormatException($"{source}: home.extras: '{extra.Id}' names no launcher.");
            }

            if (keys.Add(extra.Key))
            {
                app.Variables.Add(new CatalogVariable { Key = extra.Key, Label = extra.Label, Default = extra.Default ? "true" : "false", Hidden = true });
            }
        }
    }

    /// <summary>
    /// The state of the app (<see cref="AppStates"/>): a known one, or none (a catalog copy in <c>/data/catalog</c>, an entry of Mattiverse), which is
    /// <see cref="AppStates.Default"/>. The note is one sentence on one line.
    /// </summary>
    private static void ReadState(CatalogApp app, string source)
    {
        var state = app.State?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(state))
        {
            app.State = AppStates.Default;
            app.StateDefaulted = true;
        }
        else if (AppStates.IsKnown(state))
        {
            app.State = state;
        }
        else
        {
            throw new FormatException($"{source}: 'state' must be one of {string.Join(", ", AppStates.All)} (got '{app.State}').");
        }

        app.StateNote = string.IsNullOrWhiteSpace(app.StateNote) ? null : app.StateNote.Trim();
        if (app.StateNote is { } note && note.Contains('\n'))
        {
            throw new FormatException($"{source}: 'stateNote' is one sentence on one line.");
        }
    }

    /// <summary>
    /// The variables MatOS fills itself for an app that speaks the platform contract (the key of its /api), signs in through MatIdentity (where MatIdentity
    /// is and the app's client) or sends mail through MatSMTP (where MatSMTP is, the app's relay user, its sender): hidden in the form, written to the <c>.env</c> like every variable, so the compose file uses them as <c>${MAT_API_KEY}</c> and so on.
    /// An entry that declares one of them itself keeps its own declaration.
    /// </summary>
    private static void AddManagedVariables(CatalogApp app)
    {
        void Add(string key, string label, bool secret, bool generate = false)
        {
            if (app.Variables.All(v => v.Key != key))
            {
                app.Variables.Add(new CatalogVariable { Key = key, Label = label, Type = secret ? "secret" : "text", Generate = generate, Hidden = true });
            }
        }

        if (app.Platform)
        {
            Add(ManagedVariables.ApiKey, "Platform API key", secret: true, generate: true);
        }

        // The variables of the bindings (MATIDENTITY_*, MATSMTP_*, MAT_FRAME_ANCESTORS, ...) are not variables of the entry: the broker passes them (BindingBroker).
    }

    /// <summary>The pictures of the store page: a file below <c>wwwroot/img/store/</c> (no way out of it) or an https address, each with a caption.</summary>
    private static void ReadScreenshots(CatalogApp app, string source, bool filesBesideEntry)
    {
        foreach (var shot in app.Screenshots)
        {
            shot.Src = shot.Src?.Trim() ?? string.Empty;
            shot.Caption = shot.Caption?.Trim() ?? string.Empty;
            var https = shot.Src.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (filesBesideEntry && !https && !Sources.SourceFolder.IsRelativeFile(shot.Src))
            {
                throw new FormatException($"{source}: screenshots: '{shot.Src}' is neither a picture of the repository beside the entry (like screenshots/home.webp) nor an https address.");
            }

            if (!filesBesideEntry && !https && !ScreenshotRegex().IsMatch(shot.Src))
            {
                throw new FormatException($"{source}: screenshots: '{shot.Src}' is neither a picture below img/store (like app/home.webp) nor an https address.");
            }

            if (shot.Caption.Length == 0)
            {
                throw new FormatException($"{source}: screenshots: '{shot.Src}' needs a caption (what it shows, in a few words).");
            }
        }
    }

    private static void ReadServices(CatalogApp app, string yaml, string source)
    {
        object? root;
        try
        {
            root = YamlText.Deserialize<object>(GenericDeserializer, yaml);
        }
        catch (Exception ex)
        {
            throw new FormatException($"{source}: {ex.Message}", ex);
        }

        if (root is not IDictionary<object, object> map ||
            !map.TryGetValue("services", out var servicesRaw) ||
            servicesRaw is not IDictionary<object, object> services ||
            services.Count == 0)
        {
            throw new FormatException($"{source}: the compose file has no 'services'.");
        }

        services = WithSharedBlocks(services, yaml);
        foreach (var (name, definition) in services)
        {
            var serviceName = name.ToString() ?? string.Empty;
            if (serviceName.Length > MaxServiceName || !ServiceNameRegex().IsMatch(serviceName))
            {
                throw new FormatException($"{source}: the name of a service is letters, digits, dots, dashes and underscores, at most {MaxServiceName} of them (got '{(serviceName.Length > 60 ? serviceName[..60] + "..." : serviceName)}').");
            }

            app.ServiceNames.Add(serviceName);
            if (definition is IDictionary<object, object> service && service.TryGetValue("ports", out var portsRaw) && portsRaw is IList<object> ports)
            {
                foreach (var port in ports)
                {
                    var parsed = ParsePort(port);
                    if (parsed is not null)
                    {
                        app.FixedPorts.Add(parsed);
                    }
                }
            }
        }
    }

    /// <summary>The services with what they take over from a shared block (<c>&lt;&lt;: *name</c>): its ports and mounts are theirs, as in the file MatOS writes.</summary>
    private static IDictionary<object, object> WithSharedBlocks(IDictionary<object, object> services, string yaml)
        => yaml.Contains("<<", StringComparison.Ordinal) ? (IDictionary<object, object>)YamlBlocks.Merged(services)! : services;

    /// <summary>
    /// The data folders (docs/CATALOG.md "Data folders"): every named volume of the top-level <c>volumes</c> that a service mounts and that is not external. The entry's
    /// <c>folders</c> give one its words (name, purpose, read-only) and must name a volume that is there, once; every other volume becomes a folder too, its name the
    /// volume's and what it holds guessed from where it is mounted (<see cref="CatalogFolder.Guess"/>). An engine (<c>core</c>) keeps only the folders it names.
    /// The mounts are read from the services (short <c>volume:/path[:ro]</c> or long <c>{type: volume, source, target}</c>). In a <paramref name="deployed"/> stack a named
    /// folder may be external, the volume the person chose, and where every volume really lies is kept (<see cref="CatalogApp.DeployedOn"/>).
    /// </summary>
    private static void ReadFolders(CatalogApp app, string yaml, string source, bool deployed)
    {
        var root = YamlText.Deserialize<object>(GenericDeserializer, yaml) as IDictionary<object, object>;
        var declared = root is not null && root.TryGetValue("volumes", out var volumesRaw) && volumesRaw is IDictionary<object, object> volumes ? volumes : new Dictionary<object, object>();
        var services = root is not null && root.TryGetValue("services", out var servicesRaw) && servicesRaw is IDictionary<object, object> s ? WithSharedBlocks(s, yaml) : new Dictionary<object, object>();
        var mountsOf = MountsByVolume(services, declared);
        static bool IsExternal(object? definition)
            => definition is IDictionary<object, object> map && map.TryGetValue("external", out var external) && external?.ToString() is "true" or "True";

        foreach (var volume in mountsOf.Select(m => m.Key))
        {
            app.DeployedOn[volume] = DeployedOn(volume, declared[volume]);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in app.Folders)
        {
            folder.Volume = folder.Volume?.Trim() ?? string.Empty;
            folder.Name = folder.Name?.Trim() ?? string.Empty;
            folder.Purpose = string.IsNullOrWhiteSpace(folder.Purpose) ? null : folder.Purpose.Trim();
            folder.Declared = true;
            if (!declared.ContainsKey(folder.Volume))
            {
                throw new FormatException($"{source}: folders: '{folder.Volume}' is not a volume of the compose file (its top-level volumes).");
            }

            if (!deployed && IsExternal(declared[folder.Volume]))
            {
                throw new FormatException($"{source}: folders: '{folder.Volume}' is an external volume already.");
            }

            if (folder.Name.Length == 0)
            {
                throw new FormatException($"{source}: folders: '{folder.Volume}' needs a name (what it holds, in a few words).");
            }

            if (!seen.Add(folder.Volume))
            {
                throw new FormatException($"{source}: folders: '{folder.Volume}' is named twice.");
            }

            folder.Mounts.AddRange(mountsOf[folder.Volume]);
            // In a stack the person's own volume may stand at its place instead (AppMounts.Validate).
            if (folder.Mounts.Count == 0 && !deployed)
            {
                throw new FormatException($"{source}: folders: no service mounts the volume '{folder.Volume}'.");
            }

            folder.Kind = CatalogFolder.Guess(folder.Mounts);
        }

        if (app.Core)
        {
            return;
        }

        foreach (var (key, definition) in declared)
        {
            var volume = key?.ToString() ?? string.Empty;
            if (volume.Length == 0 || seen.Contains(volume) || IsExternal(definition))
            {
                continue;
            }

            var mounts = mountsOf[volume].ToList();
            if (mounts.Count == 0)
            {
                continue;
            }

            var kind = CatalogFolder.Guess(mounts);
            var folder = new CatalogFolder { Volume = volume, Name = CatalogFolder.NameOf(volume), Kind = kind, Purpose = CatalogFolder.Describe(kind, mounts) };
            folder.Mounts.AddRange(mounts);
            app.Folders.Add(folder);
        }
    }

    /// <summary>
    /// Where a volume lies: the name of the external volume, empty for the app's own, null when that is not to be told here (a merge key, a variable, an own volume with a
    /// name of its own). As Docker Compose reads it, because the stack may be written by hand: <c>external</c> is any word YAML has for true, or the older
    /// <c>external: { name: x }</c>.
    /// </summary>
    private static string? DeployedOn(string volume, object? definition)
    {
        var map = definition as IDictionary<object, object>;
        object? named = null;
        map?.TryGetValue("name", out named);
        if (map?.ContainsKey("<<") == true)
        {
            return null;
        }

        var own = named is null ? string.Empty : null;
        if (map is null || !map.TryGetValue("external", out var external) || external is null)
        {
            return own;
        }

        if (external is IDictionary<object, object> older)
        {
            return older.TryGetValue("name", out var inner) && inner?.ToString() is { Length: > 0 } text ? text : NameOf();
        }

        return external.ToString()?.ToLowerInvariant() switch
        {
            "true" or "yes" or "y" or "on" or "1" => NameOf(),
            "false" or "no" or "n" or "off" or "0" => own,
            _ => null,
        };

        string NameOf() => named?.ToString() is { Length: > 0 } text ? text : volume;
    }

    /// <summary>
    /// Where the services mount each volume of the file (<paramref name="declared"/>): <c>service:/path</c>. All in one walk: a file of many volumes and many mounts costs
    /// their sum, not their product; and as each mount repeats the name of its service, that name has a longest (<see cref="MaxServiceName"/>).
    /// </summary>
    private static ILookup<string, string> MountsByVolume(IDictionary<object, object> services, IDictionary<object, object> declared)
    {
        var result = new List<(string Volume, string Mount)>();
        foreach (var (serviceName, serviceRaw) in services)
        {
            if (serviceRaw is not IDictionary<object, object> service || !service.TryGetValue("volumes", out var mountsRaw) || mountsRaw is not IList<object> mounts)
            {
                continue;
            }

            foreach (var mount in mounts)
            {
                var (volume, target) = mount switch
                {
                    string text when text.Split(':') is { Length: >= 2 } parts => (parts[0], parts[1]),
                    IDictionary<object, object> map when map.TryGetValue("source", out var src) && map.TryGetValue("target", out var dst) => (src?.ToString(), dst?.ToString()),
                    _ => (null, null),
                };
                if (volume is not null && target is not null && declared.ContainsKey(volume))
                {
                    result.Add((volume, $"{serviceName}:{target}"));
                }
            }
        }

        return result.ToLookup(m => m.Volume, m => m.Mount, StringComparer.Ordinal);
    }

    private static CatalogPort? ParsePort(object? definition)
    {
        string? text = definition switch
        {
            string s => s,
            IDictionary<object, object> map when map.TryGetValue("published", out var published) => published.ToString() +
                ":" + (map.TryGetValue("target", out var target) ? target : "0") +
                (map.TryGetValue("protocol", out var protocol) ? "/" + protocol : string.Empty),
            _ => null,
        };

        return text is null ? null : ParsePort(text);
    }

    /// <summary>
    /// Reads <c>"80:80"</c>, <c>"443:443/udp"</c>, <c>"127.0.0.1:9293:9293"</c> and <c>"${PORT:-25}:25"</c> (the default
    /// is used). Returns <c>null</c> for a port without a fixed host side (<c>"8080"</c>).
    /// </summary>
    public static CatalogPort? ParsePort(string text)
    {
        var protocolName = "tcp";
        var slash = text.LastIndexOf('/');
        var body = text;
        if (slash >= 0)
        {
            protocolName = text[(slash + 1)..];
            body = text[..slash];
        }

        // Resolve ${VAR:-default} to its default so the published port is known without the variables.
        body = Apps.EnvSubstitution.Apply(body, null);
        var parts = body.Split(':');
        if (parts.Length < 2)
        {
            return null; // "8080" only: an ephemeral host port, nothing fixed.
        }

        var hostPart = parts.Length == 3 ? parts[1] : parts[0];
        return int.TryParse(hostPart, out var hostPort)
            ? new CatalogPort { Raw = text, HostPort = hostPort, Protocol = protocolName }
            : null;
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]*(/[a-z0-9][a-z0-9_.-]*)*\.(webp|png|jpg|jpeg|svg)$")]
    private static partial Regex ScreenshotRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,40}$")]
    private static partial Regex IdRegex();

    /// <summary>The longest name of a service. Compose has no limit; the longest of a real file (Sentry) has 40 characters, and as a host name Docker resolves 63.</summary>
    public const int MaxServiceName = 128;

    // What Docker Compose takes as the name of a service.
    [GeneratedRegex(@"^[a-zA-Z0-9._-]+\z")]
    private static partial Regex ServiceNameRegex();

    [GeneratedRegex("^[a-z0-9]([a-z0-9._-]{0,62}[a-z0-9])?$")]
    private static partial Regex SenderRegex();

    [GeneratedRegex(@"^[a-z][a-z0-9]*(\.[a-z][a-z0-9]*)+$")]
    private static partial Regex CapabilityRegex();
}
