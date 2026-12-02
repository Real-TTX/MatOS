using System.Text;
using System.Text.Json;
using MatOS.Core.Catalog;

namespace MatOS.Core.Builder;

/// <summary>What the catalog entry of a built app is made of: the app, its manifest, the person's switches, the image of the version and the volume of its source.</summary>
public sealed record BuiltEntryInput(string Slug, BuilderManifest Manifest, BuilderSwitches Switches, string Image, string SourceVolume, int Version, string? Subnet = null);

/// <summary>
/// The catalog entry of a built app (docs/ARCHITECTURE.md "The App Builder"), written by MatOS, never by the AI: one service from the image built on this machine
/// (<c>pull_policy: never</c>), its data on a volume of its own, its source volume mounted read-only at <c>/source</c> (so a backup of the app holds it), and the
/// capabilities the person switched on. The entry is an ordinary entry of the catalog (<c>x-matos</c>), marked <c>madeHere</c>; <see cref="CatalogParser"/> reads it.
/// </summary>
public static class BuiltEntry
{
    /// <summary>The prefix of the catalog id of a built app: <c>made-&lt;slug&gt;</c>, never one of the store's ids.</summary>
    public const string IdPrefix = "made-";

    /// <summary>The service of a built app in its compose file.</summary>
    public const string Service = "app";

    /// <summary>Where the source volume is mounted in the app (read-only).</summary>
    public const string SourcePath = "/source";

    /// <summary>Where a built app with the sign-in starts it (Instructions/identity.md): MatOS opens it there, so the person lands in the app without a click.</summary>
    public const string SignInPath = "/signin";

    /// <summary>The repository of the images built here; the tag is the version.</summary>
    public const string ImageRepository = "matos-made";

    public static string CatalogId(string slug) => IdPrefix + slug;

    /// <summary>
    /// Whether an entry may come from where it was found: in the builder's folder only entries marked <c>madeHere</c> with an id <c>made-…</c>, elsewhere none
    /// marked so (a copy in <c>/data/catalog</c> cannot pose as a built app, a file of the builder cannot replace an app of the store).
    /// </summary>
    public static bool Belongs(CatalogApp app, bool inBuilderFolder)
        => inBuilderFolder ? app.MadeHere && app.Id.StartsWith(IdPrefix, StringComparison.Ordinal) : !app.MadeHere;

    public static string ImageOf(string slug, int version) => $"{ImageRepository}/{slug}:{version}";

    /// <summary>The icon of a built app as MatOS serves it (MatOS.Web BuilderEndpoints), with the version so a new icon is fetched.</summary>
    public static string IconUrl(string slug, int version) => $"/builder/icon/{slug}?v={version}";

    public static string Render(BuiltEntryInput input)
    {
        var m = input.Manifest;
        var s = input.Switches;
        var yaml = new StringBuilder();
        yaml.Append("# Written by MatOS's App Builder for version ").Append(input.Version).Append(" of ").Append(input.Slug).Append(": a change here is replaced by the next version.\n");
        yaml.Append("x-matos:\n");
        yaml.Append("  id: ").Append(CatalogId(input.Slug)).Append('\n');
        yaml.Append("  name: ").Append(Q(m.Name.Length > 0 ? m.Name : input.Slug)).Append('\n');
        yaml.Append("  tagline: ").Append(Q(m.Tagline)).Append('\n');
        yaml.Append("  description: ").Append(Q(m.Description)).Append('\n');
        yaml.Append("  category: ").Append(Q(m.Category)).Append('\n');
        yaml.Append("  role: app\n");
        yaml.Append("  icon: ").Append(Q(IconUrl(input.Slug, input.Version))).Append('\n');
        yaml.Append("  state: beta\n");
        yaml.Append("  stateNote: ").Append(Q("Made here with the App Builder.")).Append('\n');
        yaml.Append("  madeHere: true\n");
        yaml.Append("  ui:\n");
        yaml.Append("    service: ").Append(Service).Append('\n');
        yaml.Append("    port: ").Append(m.Port).Append('\n');
        if (s.Identity)
        {
            yaml.Append("    signIn: ").Append(SignInPath).Append('\n');
        }

        if (s.Platform)
        {
            yaml.Append("  platform: true\n");
        }

        var consumes = Consumes(input.Slug, s);
        if (consumes.Count > 0)
        {
            yaml.Append("  consumes:\n");
            foreach (var (capability, parameters) in consumes)
            {
                yaml.Append("    - capability: ").Append(capability).Append('\n');
                if (parameters.Count > 0)
                {
                    yaml.Append("      params:\n");
                    foreach (var (key, value) in parameters)
                    {
                        yaml.Append("        ").Append(key).Append(": ").Append(Q(value)).Append('\n');
                    }
                }
            }
        }

        // The settings the app reads (the manifest's options) and the password of a companion database: variables of the entry, asked at the install or generated.
        var companions = m.CompanionList;
        if (m.OptionList.Count > 0 || companions.Contains(BuilderCompanions.Postgres))
        {
            yaml.Append("  variables:\n");
            foreach (var option in m.OptionList)
            {
                yaml.Append("    - key: ").Append(option.Key).Append('\n');
                yaml.Append("      label: ").Append(Q(option.Label)).Append('\n');
                yaml.Append("      type: ").Append(option.Type).Append('\n');
                if (option.Default is { Length: > 0 } value)
                {
                    yaml.Append("      default: ").Append(Q(value)).Append('\n');
                }

                if (option.Help is { Length: > 0 } help)
                {
                    yaml.Append("      help: ").Append(Q(help)).Append('\n');
                }

                // Required is asked at the install (BuilderService.InstallAsync), not written here: an update that adds a required option must not fail on it.
                if (option.IsSecret)
                {
                    yaml.Append("      generate: true\n");
                }
            }

            if (companions.Contains(BuilderCompanions.Postgres))
            {
                yaml.Append("    - key: ").Append(BuilderCompanions.PostgresPasswordKey).Append('\n');
                yaml.Append("      label: ").Append(Q("Password of the database")).Append('\n');
                yaml.Append("      type: secret\n");
                yaml.Append("      generate: true\n");
                yaml.Append("      hidden: true\n");
            }
        }

        yaml.Append("  folders:\n");
        yaml.Append("    - volume: data\n");
        yaml.Append("      name: Data\n");
        yaml.Append("      purpose: ").Append(Q($"What {(m.Name.Length > 0 ? m.Name : input.Slug)} keeps.")).Append('\n');
        foreach (var volume in m.VolumeList)
        {
            yaml.Append("    - volume: ").Append(volume.Name).Append('\n');
            yaml.Append("      name: ").Append(Q(volume.Label)).Append('\n');
        }

        foreach (var companion in companions)
        {
            yaml.Append("    - volume: ").Append(companion).Append('\n');
            yaml.Append("      name: ").Append(Q(companion == BuilderCompanions.Postgres ? "Database" : "Cache")).Append('\n');
            yaml.Append("      purpose: ").Append(Q($"The data of {BuilderCompanions.Label(companion)} beside the app.")).Append('\n');
        }

        yaml.Append('\n');
        yaml.Append("services:\n");
        yaml.Append("  ").Append(Service).Append(":\n");
        yaml.Append("    image: ").Append(Q(input.Image)).Append('\n');
        yaml.Append("    pull_policy: never\n");
        yaml.Append("    restart: unless-stopped\n");
        if (companions.Count > 0)
        {
            yaml.Append("    depends_on:\n");
            foreach (var companion in companions)
            {
                yaml.Append("      ").Append(companion).Append(":\n");
                yaml.Append("        condition: ").Append(companion == BuilderCompanions.Postgres ? "service_healthy" : "service_started").Append('\n');
            }
        }

        yaml.Append("    environment:\n");
        yaml.Append("      TZ: ${TZ:-UTC}\n");

        // MatOS's addresses for the app's own frame-ancestors (it sends a policy of its own, Instructions/security.md), and its public address when it has one.
        yaml.Append("      MAT_FRAME_ANCESTORS: ${MAT_FRAME_ANCESTORS:-}\n");
        yaml.Append("      MAT_PUBLIC_URL: ${MAT_PUBLIC_URL:-}\n");
        if (s.Platform)
        {
            yaml.Append("      MAT_API_KEY: ${MAT_API_KEY}\n");
        }

        foreach (var option in m.OptionList)
        {
            yaml.Append("      ").Append(option.Key).Append(": ${").Append(option.Key).Append(":-}\n");
        }

        foreach (var (key, value) in BuilderCompanions.Environment(companions, name => name, "${" + BuilderCompanions.PostgresPasswordKey + "}"))
        {
            yaml.Append("      ").Append(key).Append(": ").Append(value.Contains("${", StringComparison.Ordinal) ? value : Q(value)).Append('\n');
        }

        yaml.Append("    volumes:\n");
        yaml.Append("      - data:").Append(m.DataPath).Append('\n');
        foreach (var volume in m.VolumeList)
        {
            yaml.Append("      - ").Append(volume.Name).Append(':').Append(volume.Path).Append('\n');
        }

        yaml.Append("      - source:").Append(SourcePath).Append(":ro\n");
        foreach (var companion in companions)
        {
            yaml.Append('\n');
            AppendCompanion(yaml, companion);
        }

        yaml.Append('\n');
        yaml.Append("volumes:\n");
        yaml.Append("  data:\n");
        foreach (var volume in m.VolumeList)
        {
            yaml.Append("  ").Append(volume.Name).Append(":\n");
        }

        foreach (var companion in companions)
        {
            yaml.Append("  ").Append(companion).Append(":\n");
        }

        yaml.Append("  source:\n");
        yaml.Append("    external: true\n");
        yaml.Append("    name: ").Append(Q(input.SourceVolume)).Append('\n');
        if (input.Subnet is { Length: > 0 } subnet)
        {
            yaml.Append('\n');
            yaml.Append("networks:\n");
            yaml.Append("  default:\n");
            yaml.Append("    ipam:\n");
            yaml.Append("      config:\n");
            yaml.Append("        - subnet: ").Append(subnet).Append('\n');
        }

        return yaml.ToString();
    }

    /// <summary>
    /// The /24 of a range (<see cref="Configuration.MatOSOptions.BuilderSubnets"/>) for the app with this id, or null when there is no range or it cannot be read. The
    /// apps take the /24s in turn by their id.
    /// </summary>
    public static string? SubnetFor(string? range, long id)
    {
        if (string.IsNullOrWhiteSpace(range) || range.Split('/') is not [var address, var bits]
            || !System.Net.IPAddress.TryParse(address, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
            || !int.TryParse(bits, out var prefix) || prefix is < 16 or > 24)
        {
            return null;
        }

        var bytes = ip.GetAddressBytes();
        var start = ((uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8) & (uint.MaxValue << (32 - prefix));
        var count = 1u << (24 - prefix);
        var net = start + ((uint)((id - 1) % count + count) % count << 8);
        return $"{net >> 24}.{(net >> 16) & 255}.{(net >> 8) & 255}.0/24";
    }

    /// <summary>The capabilities a built app consumes by the switches, with their parameters.</summary>
    public static IReadOnlyList<(string Capability, IReadOnlyDictionary<string, string> Params)> Consumes(string slug, BuilderSwitches s)
    {
        var list = new List<(string, IReadOnlyDictionary<string, string>)>();
        if (s.Identity)
        {
            list.Add((Capabilities.IdentityOidc, new Dictionary<string, string>
            {
                ["callback"] = "/signin-oidc",
                ["signedOut"] = "/signout-callback-oidc",
                ["backchannel"] = string.Empty,
            }));
        }

        if (s.Mail)
        {
            list.Add((Capabilities.MailSmtp, new Dictionary<string, string> { ["sender"] = slug }));
        }

        if (s.Ai)
        {
            list.Add((Capabilities.AiOpenAi, new Dictionary<string, string>()));
        }

        if (s.Notify)
        {
            list.Add((Capabilities.Notify, new Dictionary<string, string>()));
        }

        return list;
    }

    /// <summary>The service of a companion (an image of the fixed list, its volume, the password MatOS generated, a check of its health for the app to wait on).</summary>
    private static void AppendCompanion(StringBuilder yaml, string companion)
    {
        yaml.Append("  ").Append(companion).Append(":\n");
        yaml.Append("    image: ").Append(Q(BuilderCompanions.Image(companion))).Append('\n');
        yaml.Append("    restart: unless-stopped\n");
        if (companion == BuilderCompanions.Postgres)
        {
            yaml.Append("    environment:\n");
            yaml.Append("      POSTGRES_DB: ").Append(BuilderCompanions.PostgresDatabase).Append('\n');
            yaml.Append("      POSTGRES_USER: ").Append(BuilderCompanions.PostgresDatabase).Append('\n');
            yaml.Append("      POSTGRES_PASSWORD: ${").Append(BuilderCompanions.PostgresPasswordKey).Append("}\n");
            yaml.Append("    healthcheck:\n");
            yaml.Append("      test: [\"CMD-SHELL\", \"pg_isready -U ").Append(BuilderCompanions.PostgresDatabase).Append(" -d ").Append(BuilderCompanions.PostgresDatabase).Append("\"]\n");
            yaml.Append("      interval: 5s\n");
            yaml.Append("      timeout: 3s\n");
            yaml.Append("      retries: 30\n");
        }
        else
        {
            yaml.Append("    command: [\"redis-server\", \"--appendonly\", \"yes\"]\n");
        }

        yaml.Append("    volumes:\n");
        yaml.Append("      - ").Append(companion).Append(':').Append(BuilderCompanions.DataPath(companion)).Append('\n');
    }

    /// <summary>A YAML string in double quotes (JSON's escapes are YAML's), so no text of the AI can end the value.</summary>
    private static string Q(string value) => JsonSerializer.Serialize(value ?? string.Empty);
}
