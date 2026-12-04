using System.Text.Json.Nodes;

namespace MatOS.Core.Networks;

/// <summary>A container on a network, as MatDock says it: its name and its address there.</summary>
public sealed record NetworkEndpoint(string Name, string? Ipv4);

/// <summary>
/// A Docker network as MatDock answers it (<c>GET /api/v1/networks</c>, apiVersion 14, docs/ENGINES.md): its name, driver, subnet, whether Docker made it
/// (<see cref="BuiltIn"/>: bridge, host, none), the mark of who made it and the containers on it.
/// </summary>
public sealed record NetworkInfo(
    string Name,
    string? Id,
    string? Driver,
    bool Internal,
    string? Subnet,
    string? Gateway,
    bool BuiltIn,
    bool InUse,
    string? ManagedBy,
    string? Description,
    string? ComposeProject,
    IReadOnlyList<NetworkEndpoint> Containers)
{
    /// <summary>MatOS made it (or Mattiverse before it): only such a network is removed.</summary>
    public bool Ours => Owner.IsOurs(ManagedBy);

    /// <summary>One network of MatDock's answer; null without a name.</summary>
    public static NetworkInfo? Parse(JsonNode? node)
    {
        if (node is not JsonObject o || Text(o, "name") is not { Length: > 0 } name)
        {
            return null;
        }

        var containers = new List<NetworkEndpoint>();
        if (o["containers"] is JsonArray list)
        {
            foreach (var item in list)
            {
                switch (item)
                {
                    case JsonObject c when Text(c, "name") is { Length: > 0 } container:
                        containers.Add(new NetworkEndpoint(container.TrimStart('/'), Text(c, "ipv4")));
                        break;
                    case JsonValue v when v.TryGetValue<string>(out var plain) && plain.Length > 0:
                        containers.Add(new NetworkEndpoint(plain.TrimStart('/'), null));
                        break;
                }
            }
        }

        return new NetworkInfo(name, Text(o, "id"), Text(o, "driver"), Flag(o, "internal"), Text(o, "subnet"), Text(o, "gateway"),
            Flag(o, "builtIn") || Flag(o, "predefined"), Flag(o, "inUse") || containers.Count > 0, Text(o, "managedBy"), Text(o, "description"),
            Text(o, "composeProject"), containers);
    }

    /// <summary>Every network of MatDock's answer that has a name.</summary>
    public static List<NetworkInfo> ParseAll(JsonArray? array)
        => (array ?? []).Select(Parse).OfType<NetworkInfo>().ToList();

    private static string? Text(JsonObject o, string key)
        => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Flag(JsonObject o, string key)
        => o[key] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
}
