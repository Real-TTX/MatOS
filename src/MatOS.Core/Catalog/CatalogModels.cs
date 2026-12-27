using YamlDotNet.Serialization;

namespace MatOS.Core.Catalog;

/// <summary>What an app is for in the setup wizard.</summary>
public static class AppRoles
{
    public const string Proxy = "proxy";
    public const string Ddns = "ddns";
    public const string Docker = "docker";
    public const string App = "app";

    /// <summary>The single sign-on of the family (MatIdentity).</summary>
    public const string Identity = "identity";

    /// <summary>The mail relay of the family (MatSMTP).</summary>
    public const string Mail = "mail";

    /// <summary>The AI of the apps (MatAi): it provides <c>ai.openai</c>.</summary>
    public const string Ai = "ai";
}

/// <summary>
/// How far an app is along in MatOS (the catalog's <c>state</c>): shown in the store and listed in the README (the owner's table of 2026-11-26).
/// </summary>
public static class AppStates
{
    /// <summary>Fully part of MatOS: it does its part for every app, or uses the engines and is tested end to end.</summary>
    public const string Integrated = "integrated";

    /// <summary>Uses the engines (the one sign-in, ...), not yet tested end to end through MatOS.</summary>
    public const string Beta = "beta";

    /// <summary>Installs and runs; what makes it part of MatOS is not released yet.</summary>
    public const string Alpha = "alpha";

    /// <summary>Announced, not installable yet (its image is not published).</summary>
    public const string Preview = "preview";

    /// <summary>Not a Mat app: it runs as its maker built it; where it can, MatOS connects it to the one sign-in and the mail (its note says).</summary>
    public const string ThirdParty = "third-party";

    /// <summary>From the most to the least part of MatOS: the order of the store's filter and of the README table.</summary>
    public static readonly IReadOnlyList<string> All = [Integrated, Beta, Alpha, Preview, ThirdParty];

    /// <summary>The state of a catalog copy in <c>/data/catalog</c> that does not name one.</summary>
    public const string Default = Beta;

    public static bool IsKnown(string? state) => state is not null && All.Contains(state);

    /// <summary>The name shown in the store and the README.</summary>
    public static string Label(string state) => state switch
    {
        Integrated => "Integrated",
        Beta => "Beta",
        Alpha => "Alpha",
        Preview => "Preview",
        ThirdParty => "Third-party",
        _ => state,
    };

    /// <summary>What the state means, in plain words (the install page and the README).</summary>
    public static string Meaning(string state) => state switch
    {
        Integrated => "Fully part of MatOS and tested through it: an engine that does its part for every app, or an app that uses all of them.",
        Beta => "Works with MatOS and its one sign-in, but is not yet tested from start to end through MatOS.",
        Alpha => "Installs and runs, but is not yet tied into MatOS: expect rough edges, and do not keep anything important only in it yet.",
        Preview => "Announced, not ready to install yet.",
        ThirdParty => "Not a Mat app: it runs as its maker built it. Where it can, MatOS connects it to the one sign-in and the mail; the note says what it has.",
        _ => string.Empty,
    };

    /// <summary>The position in <see cref="All"/>; an unknown state comes last.</summary>
    public static int Rank(string state)
    {
        for (var i = 0; i < All.Count; i++)
        {
            if (All[i] == state)
            {
                return i;
            }
        }

        return All.Count;
    }

    /// <summary>A preview app is only announced: MatOS does not install it.</summary>
    public static bool CanInstall(string state) => state != Preview;
}

/// <summary>
/// One entry of the app catalog. A catalog entry is a normal <c>docker compose</c> file plus a top-level
/// <c>x-matos</c> block with what the store and the installer need (name, icon, which service has the UI, the
/// install questions). Compose ignores <c>x-*</c> keys, so the same file also runs with plain <c>docker compose</c>.
/// </summary>
public sealed class CatalogApp
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Tagline { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Category { get; set; } = "Apps";

    /// <summary>One of <see cref="AppRoles"/>.</summary>
    public string Role { get; set; } = AppRoles.App;

    /// <summary>File name below <c>wwwroot/img/apps/</c> or an absolute URL. Empty = a generated tile.</summary>
    public string? Icon { get; set; }

    public string? Homepage { get; set; }

    /// <summary>Pictures of the app for its page in the store: a file below <c>wwwroot/img/store/</c> or an https URL, each with a caption.</summary>
    public List<CatalogScreenshot> Screenshots { get; set; } = new();

    /// <summary>Offered first in the setup wizard.</summary>
    public bool Recommended { get; set; }

    /// <summary>An engine (MatDock, Matcad, Matddns, MatIdentity, MatSMTP): installed by the setup wizard as part of MatOS and not removable from the app list.</summary>
    public bool Core { get; set; }

    /// <summary>
    /// How far the app is along in MatOS: one of <see cref="AppStates"/>. Every built-in entry names it (a test checks); a catalog copy in
    /// <c>/data/catalog</c> without it is <see cref="AppStates.Default"/>.
    /// </summary>
    public string State { get; set; } = string.Empty;

    /// <summary>One sentence: what is missing for the next state (for an integrated app: what it does for MatOS).</summary>
    public string? StateNote { get; set; }

    /// <summary>The entry did not name its state: the parser gave it <see cref="AppStates.Default"/>.</summary>
    [YamlIgnore]
    public bool StateDefaulted { get; set; }

    /// <summary>
    /// What the one sign-in means for this app, one sentence: the store shows it instead of "No new password to remember" (an app that still asks for a password of its
    /// own after the sign-in, as Vaultwarden its master password).
    /// </summary>
    public string? SignInNote { get; set; }

    /// <summary>Short notes shown on the install page (limits, hints).</summary>
    public List<string> Notes { get; set; } = new();

    public CatalogUi? Ui { get; set; }

    /// <summary>Services that are also attached to the shared network (the UI service always is).</summary>
    public List<string> Shared { get; set; } = new();

    /// <summary>
    /// A provider of <c>web.route</c> (the reverse proxy): the service that listens for the routes. Without a domain every app gets a port route, and MatOS
    /// publishes those ports on this service (the apps publish none themselves).
    /// </summary>
    public CatalogRoutes? Routes { get; set; }

    /// <summary>Key of a built-in provisioner that runs after the install (for example <c>matcad</c>).</summary>
    public string? Provision { get; set; }

    /// <summary>
    /// A provider whose bindings name one of its containers (an SMTP host on the shared network): the variable of its entry that says on which address of this
    /// machine its compose file publishes that port (<c>127.0.0.1</c> by default, so nobody else reaches it). When an app on another node is bound to it, MatOS sets
    /// it to <c>0.0.0.0</c> and deploys the provider again, and the app gets the address of this machine instead of the container (docs/ARCHITECTURE.md "Nodes",
    /// docs/CATALOG.md "For the apps of the nodes"). Null: an app on a node is not bound to it and keeps its own settings.
    /// </summary>
    public string? NodeListen { get; set; }

    public List<CatalogVariable> Variables { get; set; } = new();

    public List<CatalogCredential> Credentials { get; set; } = new();

    /// <summary>
    /// The data folders the person may put on a volume of their own (docs/CATALOG.md "Data folders"): a named volume of the compose file, what it holds, read-only or
    /// not. Without a choice it stays the app's own volume; with one MatOS renders it as that external volume (a local one or a network share).
    /// </summary>
    public List<CatalogFolder> Folders { get; set; } = new();

    /// <summary>
    /// What the app may add to the home screen besides itself, each a choice of the install (docs/CATALOG.md "Choices for the home screen"): a few launchers of its
    /// <c>/api</c> that the person takes or leaves (Matgate's Terminal, SSH, Remote Desktop and VNC). Left out, they wait in All apps.
    /// </summary>
    public CatalogHome? Home { get; set; }

    /// <summary>The app speaks the platform contract (MatDesign docs/PLATFORM.md): MatOS gives it a key (<c>MAT_API_KEY</c>) and shows its <c>/api</c> on the page of the app.</summary>
    public bool Platform { get; set; }

    /// <summary>
    /// What the app uses of other apps (MatDesign docs/PLATFORM.md "Capabilities"): the broker binds each to a provider that is installed and passes its variables
    /// (`identity.oidc` → `MATIDENTITY_*`, `mail.smtp` → `MATSMTP_*`, ...). For an image that does not say it in its own `/api`; what the app's `/api` says is added.
    /// </summary>
    public List<CatalogConsumes> Consumes { get; set; } = new();

    /// <summary>The old key of an entry that signs in through MatIdentity: read into <see cref="Consumes"/> as <c>identity.oidc</c> (a catalog copy of an earlier MatOS).</summary>
    public CatalogIdentity? Identity { get; set; }

    /// <summary>The old key of an entry that sends mail: read into <see cref="Consumes"/> as <c>mail.smtp</c> (a catalog copy of an earlier MatOS).</summary>
    public CatalogMail? Mail { get; set; }

    /// <summary>True when the app uses <paramref name="capability"/> (as the catalog says).</summary>
    public bool Uses(string capability) => Consumes.Any(c => c.Capability == capability);

    // ---- filled by the loader, not part of the YAML block ----

    [YamlIgnore]
    public string ComposeYaml { get; set; } = string.Empty;

    [YamlIgnore]
    public List<string> ServiceNames { get; set; } = new();

    /// <summary>Host ports that the compose file itself publishes (for example 80/443 of a reverse proxy).</summary>
    [YamlIgnore]
    public List<CatalogPort> FixedPorts { get; set; } = new();

    /// <summary>
    /// An app written by the App Builder of this MatOS (docs/ARCHITECTURE.md "The App Builder"): its entry is in <c>/data/builder/catalog</c>, the store does not list it, it
    /// is installed and changed from the builder.
    /// </summary>
    public bool MadeHere { get; set; }

    [YamlIgnore]
    public bool BuiltIn { get; set; } = true;

    [YamlIgnore]
    public string Source { get; set; } = "built-in";

    /// <summary>
    /// In a stack read back from the engine: where the data of each mounted volume of the file really lies, the name of the external volume or empty for the app's own (one
    /// of which that cannot be told is left out). Empty in an entry.
    /// </summary>
    [YamlIgnore]
    public Dictionary<string, string> DeployedOn { get; set; } = new(StringComparer.Ordinal);

    /// <summary>The app source the entry came from (docs/ARCHITECTURE.md "App sources"); null for the built-in catalog, the owner's own files and the App Builder.</summary>
    [YamlIgnore]
    public long? SourceId { get; set; }

    /// <summary>The name of that source: the pill of the store and its filter.</summary>
    [YamlIgnore]
    public string? SourceName { get; set; }

    /// <summary>An entry of the owner's own files in <c>/data/catalog</c>: the pill "Your own".</summary>
    [YamlIgnore]
    public bool IsOwn => !BuiltIn && SourceId is null && !MadeHere;
}

/// <summary>One picture of an app on its page in the store.</summary>
public sealed class CatalogScreenshot
{
    /// <summary>A path below <c>wwwroot/img/store/</c> (<c>matphoto/photos.webp</c>) or an https URL.</summary>
    public string Src { get; set; } = string.Empty;

    /// <summary>What it shows, in a few words: the alt text and the line under it.</summary>
    public string Caption { get; set; } = string.Empty;

    /// <summary>True when <see cref="Src"/> is an address of its own (https, or a file of an app source as MatOS serves it), not a file of MatOS.</summary>
    [YamlIgnore]
    public bool IsUrl => Src.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || Src.StartsWith(Sources.SourceFolder.UrlPrefix, StringComparison.Ordinal);
}

public sealed class CatalogUi
{
    /// <summary>The compose service that serves the web UI.</summary>
    public string Service { get; set; } = string.Empty;

    /// <summary>The port inside that container.</summary>
    public int Port { get; set; }

    /// <summary>The host port MatOS tries first; a free one from the pool is used when it is taken.</summary>
    public int? HostPort { get; set; }

    /// <summary>Appended to the address when the app is opened (for example <c>/login</c>).</summary>
    public string? Path { get; set; }

    /// <summary>
    /// Where the sign-in of the app starts (<c>/Account/Login</c>), for an app whose start page does not ask who is there (a page with "Sign in" and "Create account").
    /// While the app signs people in through MatIdentity, MatOS opens it here instead: the app sends the person on to MatIdentity, which knows them already,
    /// and they land in the app without a click. Without MatIdentity it is not used.
    /// </summary>
    public string? SignIn { get; set; }

    /// <summary>
    /// The app works only over HTTPS (Bitwarden's web vault and apps refuse a server on plain HTTP, also on <c>localhost</c>). MatOS serves an app over HTTPS only under
    /// a domain (<see cref="Apps.AppAddresses.HttpsMissing"/>): without one the store and the page of the app say so, before the person finds it broken.
    /// </summary>
    public bool Https { get; set; }
}

/// <summary>One question of the install form; the answer reaches compose as <c>${KEY}</c> from the <c>.env</c> file.</summary>
public sealed class CatalogVariable
{
    public string Key { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    /// <summary><c>text</c>, <c>secret</c>, <c>number</c>.</summary>
    public string Type { get; set; } = "text";

    public string? Default { get; set; }

    public string? Help { get; set; }

    public bool Required { get; set; }

    /// <summary>Generate a random value when the field is left empty (passwords, keys).</summary>
    public bool Generate { get; set; }

    /// <summary>Not shown in the form at all: always generated or defaulted (API keys).</summary>
    public bool Hidden { get; set; }

    /// <summary>Shown below "Advanced" instead of the main form.</summary>
    public bool Advanced { get; set; }

    [YamlIgnore]
    public bool IsSecret => string.Equals(Type, "secret", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A data folder of an app that may lie on a volume the person chooses (the catalog's <c>folders</c>).</summary>
public sealed class CatalogFolder
{
    /// <summary>The named volume of the compose file (a key of its top-level <c>volumes</c>) that holds the folder.</summary>
    public string Volume { get; set; } = string.Empty;

    /// <summary>What the person reads: <c>Photo library</c>.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>What it is for, in one sentence (the hint of the choice).</summary>
    public string? Purpose { get; set; }

    /// <summary>The app only reads it: a chosen volume is mounted read-only.</summary>
    public bool ReadOnly { get; set; }

    /// <summary>Where the services mount it (<c>web:/storage/photos</c>), read from the compose file.</summary>
    [YamlIgnore]
    public List<string> Mounts { get; set; } = new();

    /// <summary>The variable that keeps the choice (the name of the chosen volume, empty for the app's own): <c>MATOS_FOLDER_&lt;VOLUME&gt;</c>.</summary>
    [YamlIgnore]
    public string Key => FolderKeys.Of(Volume);

    /// <summary>The catalog entry names it in its <c>folders</c> (its words); otherwise it is a volume of the compose file that MatOS found itself.</summary>
    [YamlIgnore]
    public bool Declared { get; set; }

    /// <summary>What it holds, as far as its mounts tell (<see cref="Guess"/>).</summary>
    [YamlIgnore]
    public FolderKind Kind { get; set; }

    /// <summary>A database wants a disk of this machine: on a network share it is slow or breaks (locks, fsync).</summary>
    [YamlIgnore]
    public bool WantsLocalDisk => Kind == FolderKind.Database;

    /// <summary>What a volume holds, guessed from the paths it is mounted at (<c>db:/var/lib/postgresql/data</c> is a database).</summary>
    public static FolderKind Guess(IEnumerable<string> mounts)
    {
        foreach (var mount in mounts)
        {
            var path = (mount.Contains(':') ? mount[(mount.IndexOf(':') + 1)..] : mount).ToLowerInvariant();
            var service = mount.Contains(':') ? mount[..mount.IndexOf(':')].ToLowerInvariant() : string.Empty;
            if (DatabaseWords.Any(w => path.Contains(w, StringComparison.Ordinal)) || service is "db" or "database" || DatabaseWords.Any(w => service.Contains(w, StringComparison.Ordinal)))
            {
                return FolderKind.Database;
            }

            if (path.Contains("/config", StringComparison.Ordinal) || path.Contains("/settings", StringComparison.Ordinal) || path.EndsWith("/etc", StringComparison.Ordinal))
            {
                return FolderKind.Settings;
            }

            if (path.Contains("/log", StringComparison.Ordinal))
            {
                return FolderKind.Logs;
            }

            if (path.Contains("/backup", StringComparison.Ordinal))
            {
                return FolderKind.Backups;
            }

            if (MediaWords.Any(w => path.Contains(w, StringComparison.Ordinal)))
            {
                return FolderKind.Media;
            }

            if (FileWords.Any(w => path.Contains(w, StringComparison.Ordinal)))
            {
                return FolderKind.Files;
            }

            if (path.Contains("/cache", StringComparison.Ordinal) || path.Contains("/.cache", StringComparison.Ordinal))
            {
                return FolderKind.Cache;
            }
        }

        return FolderKind.Data;
    }

    /// <summary>The name of a folder MatOS found itself, from the key of its volume: <c>db-data</c> is <c>Db data</c>.</summary>
    public static string NameOf(string volume)
    {
        var words = (volume ?? string.Empty).Replace('_', ' ').Replace('-', ' ').Replace('.', ' ').Trim();
        return words.Length == 0 ? volume ?? string.Empty : char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>The sentence of a folder MatOS found itself: what it holds and of which service (<c>The database of db.</c>).</summary>
    public static string Describe(FolderKind kind, IReadOnlyCollection<string> mounts)
    {
        var services = mounts.Select(m => m.Contains(':') ? m[..m.IndexOf(':')] : m).Distinct(StringComparer.Ordinal).ToList();
        var what = kind switch
        {
            FolderKind.Database => "The database",
            FolderKind.Settings => "The settings",
            FolderKind.Logs => "The logs",
            FolderKind.Backups => "The backups",
            FolderKind.Media => "The media",
            FolderKind.Files => "The files",
            FolderKind.Cache => "The cache",
            _ => "The data",
        };
        return services.Count == 0 ? what + "." : $"{what} of {string.Join(" and ", services)}.";
    }

    private static readonly string[] DatabaseWords = ["postgres", "mysql", "mariadb", "mongo", "redis", "valkey", "sqlite", "couchdb", "influx", "clickhouse", "elasticsearch", "/pgdata"];
    private static readonly string[] MediaWords = ["/media", "/photo", "/pictures", "/music", "/video", "/movies", "/tv", "/library"];
    private static readonly string[] FileWords = ["/upload", "/files", "/storage", "/documents", "/share", "/nextcloud", "/drive"];
}

/// <summary>What a data folder holds (it changes the words and the warnings, nothing else).</summary>
public enum FolderKind
{
    Data,
    Database,
    Settings,
    Logs,
    Backups,
    Media,
    Files,
    Cache,
}

/// <summary>The variables that keep the choices of the data folders.</summary>
public static class FolderKeys
{
    public const string Prefix = "MATOS_FOLDER_";

    /// <summary><c>matphoto-photos</c> becomes <c>MATOS_FOLDER_MATPHOTO_PHOTOS</c>.</summary>
    public static string Of(string volume)
        => Prefix + new string((volume ?? string.Empty).ToUpperInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray());
}

/// <summary>An entry of the "credentials" card of an app (initial logins). <c>${KEY}</c> is replaced by the variable's value.</summary>
public sealed class CatalogCredential
{
    public string Label { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public bool Secret { get; set; }
}

public sealed class CatalogPort
{
    public string Raw { get; set; } = string.Empty;

    public int HostPort { get; set; }

    public string Protocol { get; set; } = "tcp";
}

/// <summary>A capability an app uses, as the catalog writes it: its name, the version it speaks and what it passes to the provider (`sender` of `mail.smtp`, ...).</summary>
/// <summary>The service of a reverse proxy that listens for the routes of the apps (<c>routes: { service: caddy }</c>).</summary>
public sealed class CatalogRoutes
{
    public string Service { get; set; } = string.Empty;
}

public sealed class CatalogConsumes
{
    public string Capability { get; set; } = string.Empty;

    public int Version { get; set; } = 1;

    public Dictionary<string, string> Params { get; set; } = new();
}

/// <summary>The capabilities of the engines that the old catalog keys stood for.</summary>
public static class Capabilities
{
    public const string IdentityOidc = "identity.oidc";
    public const string MailSmtp = "mail.smtp";

    /// <summary>The OpenAI-compatible API of MatAi: a binding is a client with its key (<c>MATAI_URL</c>, <c>MATAI_KEY</c>, <c>MATAI_MODEL</c>).</summary>
    public const string AiOpenAi = "ai.openai";

    /// <summary>MatAi's agents use the MCP tools of the consumer (a key the provider makes, <c>MAT_AI_TOOLS_KEY</c>); MatOS binds its own <c>/mcp</c> (Integrations/ToolsLink).</summary>
    public const string AiTools = "ai.tools";
    public const string WebRoute = "web.route";
    public const string ShellEmbed = "shell.embed";

    /// <summary>The notifications of MatOS: an app hands a notification to MatOS, which brings it to the people (MATOS_NOTIFY_URL, MATOS_NOTIFY_TOKEN). MatOS is the provider.</summary>
    public const string Notify = "notify";
}

/// <summary>Where an app receives the sign-in from MatIdentity (paths of its own address; the defaults are those of ASP.NET Core).</summary>
public sealed class CatalogIdentity
{
    public string Callback { get; set; } = "/signin-oidc";

    public string SignedOut { get; set; } = "/signout-callback-oidc";

    /// <summary>
    /// Where MatIdentity posts its logout tokens (OpenID Connect Back-Channel Logout; MatPlatform 1.4.0 maps it): registered with the app's address on the
    /// shared network, since MatIdentity calls it server to server.
    /// </summary>
    public string Backchannel { get; set; } = "/signout-backchannel";
}

/// <summary>How an app sends its mail through MatSMTP (MatDesign docs/PLATFORM.md, "Mail through MatSMTP").</summary>
public sealed class CatalogMail
{
    /// <summary>The part of the sender address before the <c>@</c>; default: the slug of the app (<c>matsplit@example.com</c>).</summary>
    public string? Sender { get; set; }
}

/// <summary>The choices of an entry for the home screen (the catalog's <c>home</c>).</summary>
public sealed class CatalogHome
{
    public List<CatalogHomeExtra> Extras { get; set; } = new();
}

/// <summary>
/// A group of launchers of the app's <c>/api</c> the person takes onto the home screen or leaves in All apps: a checkbox of the install, kept as the variable
/// <see cref="Key"/> (<c>true</c> or <c>false</c>; an app installed before it was there has <see cref="Default"/>).
/// </summary>
public sealed class CatalogHomeExtra
{
    /// <summary>Lowercase letters, digits and dashes: <c>quick-connect</c>.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>The words of the checkbox: <c>Quick connect apps</c>.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>One sentence under it: what they are.</summary>
    public string? Text { get; set; }

    /// <summary>The ids of the launchers of the app's <c>/api</c> (its <c>contributes.launchers</c>).</summary>
    public List<string> Launchers { get; set; } = new();

    /// <summary>Ticked unless the person says otherwise.</summary>
    public bool Default { get; set; } = true;

    /// <summary>The variable that keeps the choice: <c>MATOS_HOME_QUICK_CONNECT</c>.</summary>
    [YamlIgnore]
    public string Key => HomeExtras.KeyOf(Id);
}

/// <summary>The choices for the home screen of the installed apps (<see cref="CatalogHomeExtra"/>).</summary>
public static class HomeExtras
{
    public const string Prefix = "MATOS_HOME_";

    public static string KeyOf(string id) => Prefix + id.ToUpperInvariant().Replace('-', '_');

    /// <summary>Whether <paramref name="extra"/> is on the home screen with the values of an app: <c>false</c> leaves it out, anything else is its default.</summary>
    public static bool Chosen(CatalogHomeExtra extra, IReadOnlyDictionary<string, string> values)
        => values.TryGetValue(extra.Key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? !string.Equals(value.Trim(), "false", StringComparison.OrdinalIgnoreCase)
            : extra.Default;

    /// <summary>The launchers of <paramref name="app"/> the person left out of the home screen: they start in All apps.</summary>
    public static IReadOnlySet<string> LeftOut(CatalogApp? app, IReadOnlyDictionary<string, string> values)
        => (app?.Home?.Extras ?? []).Where(extra => !Chosen(extra, values)).SelectMany(extra => extra.Launchers).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// The plain values of an app's stored variables (<c>InstalledApp.VariablesJson</c>) without unprotecting anything: enough for the choices, which are never
    /// secret. Unreadable is none.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Read(string? variablesJson)
    {
        if (string.IsNullOrWhiteSpace(variablesJson))
        {
            return new Dictionary<string, string>();
        }

        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(variablesJson) ?? new Dictionary<string, string>();
        }
        catch (System.Text.Json.JsonException)
        {
            return new Dictionary<string, string>();
        }
    }
}

/// <summary>The names of the variables MatOS fills itself (MatDesign docs/PLATFORM.md): the same in every app of the family.</summary>
public static class ManagedVariables
{
    public const string ApiKey = "MAT_API_KEY";

    /// <summary>The addresses of MatOS that may show the app in a frame (the window of its home screen), separated by spaces.</summary>
    public const string FrameAncestors = "MAT_FRAME_ANCESTORS";
    public const string IdentityAuthority = "MATIDENTITY_AUTHORITY";
    public const string IdentityInternalUrl = "MATIDENTITY_INTERNAL_URL";
    public const string IdentityClientId = "MATIDENTITY_CLIENT_ID";
    public const string IdentityClientSecret = "MATIDENTITY_CLIENT_SECRET";

    /// <summary>The issuer of MatIdentity itself (its public address), set by MatOS when it installs MatIdentity.</summary>
    public const string IdentityIssuer = "MATIDENTITY_ISSUER";

    /// <summary>Mail through MatSMTP: where it is on the shared network, the relay user of the app, its sender and the TLS mode.</summary>
    public const string MailHost = "MATSMTP_HOST";
    public const string MailPort = "MATSMTP_PORT";
    public const string MailUsername = "MATSMTP_USERNAME";
    public const string MailPassword = "MATSMTP_PASSWORD";
    public const string MailFrom = "MATSMTP_FROM";
    public const string MailTls = "MATSMTP_TLS";

    /// <summary>The notifications through MatOS (<c>notify</c>): where an app posts them and its token.</summary>
    public const string NotifyUrl = "MATOS_NOTIFY_URL";
    public const string NotifyToken = "MATOS_NOTIFY_TOKEN";

    /// <summary>The six mail variables, in the order of the documentation.</summary>
    public static readonly IReadOnlyList<string> Mail = [MailHost, MailPort, MailUsername, MailPassword, MailFrom, MailTls];
}
