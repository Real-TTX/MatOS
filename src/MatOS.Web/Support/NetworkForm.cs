using MatOS.Core.Networks;

namespace MatOS.Web.Support;

/// <summary>
/// The boxes of the choice of networks (docs/ARCHITECTURE.md "Networks"), as the form posts them: <see cref="Shown"/> says the boxes were there (a box that is not ticked
/// posts nothing), then All apps, Only the system and the groups ticked.
/// </summary>
public sealed class NetworkInput
{
    public bool Shown { get; set; }

    public bool All { get; set; }

    public bool Own { get; set; }

    public List<string> Groups { get; set; } = [];

    public NetworkChoice ToChoice() => AppNetworks.FromForm(All, Own, Groups);

    public static NetworkInput From(NetworkChoice choice) => new() { Shown = true, All = choice.All, Own = choice.Own, Groups = choice.Groups.ToList() };
}

/// <summary>What the partial <c>_NetworkChoice</c> draws: the boxes of the form named <paramref name="Prefix"/>, with every group.</summary>
public sealed record NetworkChoiceView(NetworkInput Input, IReadOnlyList<NetworkGroup> Groups, string Prefix = "Net", bool Disabled = false);
