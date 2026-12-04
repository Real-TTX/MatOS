using System.Net;
using System.Net.Sockets;

namespace MatOS.Core.Networks;

/// <summary>
/// The subnets of the networks MatOS makes (<c>MatOS__NetworkSubnets</c>, a range like <c>10.253.128.0/20</c>, docs/ARCHITECTURE.md "Networks"): a /24 each, the first one
/// that no network of this machine overlaps. Without a range Docker chooses, which fails once its default address pools are used up. Pure.
/// </summary>
public static class SubnetPool
{
    /// <summary>
    /// The next free /24 of <paramref name="range"/>, skipping every subnet in <paramref name="taken"/> (those of the networks of this machine and of the groups). The subnet is
    /// null without a range (Docker chooses); the error says why there is none (the range cannot be read, or it is full).
    /// </summary>
    public static (string? Subnet, string? Error) Next(string? range, IEnumerable<string?> taken)
    {
        if (string.IsNullOrWhiteSpace(range))
        {
            return (null, null);
        }

        if (!TryParse(range.Trim(), out var start, out var prefix) || prefix is < 16 or > 24)
        {
            return (null, $"MatOS__NetworkSubnets is not a range of /16 to /24 like 10.253.128.0/20: {range.Trim()}.");
        }

        var used = taken.Select(t => TryParse(t?.Trim(), out var net, out var bits) ? (net, bits) : ((uint, int)?)null).OfType<(uint Net, int Bits)>().ToList();
        var count = 1u << (24 - prefix);
        for (var i = 0u; i < count; i++)
        {
            var candidate = start + (i << 8);
            if (!used.Any(u => Overlaps(candidate, 24, u.Net, u.Bits)))
            {
                return (ToText(candidate) + "/24", null);
            }
        }

        return (null, $"Every /24 of {range.Trim()} (MatOS__NetworkSubnets) is used: give MatOS a larger range, or remove networks nothing uses.");
    }

    /// <summary>Whether two IPv4 networks share an address.</summary>
    public static bool Overlaps(uint a, int aBits, uint b, int bBits)
    {
        var bits = Math.Min(aBits, bBits);
        var mask = bits == 0 ? 0u : uint.MaxValue << (32 - bits);
        return (a & mask) == (b & mask);
    }

    /// <summary>An IPv4 network <c>a.b.c.d/n</c>: its first address (masked) and its prefix.</summary>
    public static bool TryParse(string? cidr, out uint network, out int prefix)
    {
        network = 0;
        prefix = 0;
        if (string.IsNullOrWhiteSpace(cidr) || cidr.Split('/') is not [var address, var bits]
            || !IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork
            || !int.TryParse(bits, out prefix) || prefix is < 0 or > 32)
        {
            return false;
        }

        var bytes = ip.GetAddressBytes();
        var value = (uint)bytes[0] << 24 | (uint)bytes[1] << 16 | (uint)bytes[2] << 8 | bytes[3];
        network = prefix == 0 ? 0 : value & (uint.MaxValue << (32 - prefix));
        return true;
    }

    private static string ToText(uint value) => $"{value >> 24}.{(value >> 16) & 255}.{(value >> 8) & 255}.{value & 255}";
}
