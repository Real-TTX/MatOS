using MatOS.Core.Configuration;

namespace MatOS.Web.Support;

/// <summary>
/// The card of the Mattiverse account (<c>_CloudLink</c>, in Settings, Address and in the first start): linked, with the account and the way to unlink it;
/// or the sign-in by a code, and the way to create an account.
/// </summary>
/// <param name="Link">The link of this MatOS; null while it is not linked.</param>
/// <param name="CloudUrl">The address of the Mattiverse Cloud (MatOS__ServicesUrl), where the portal and the sign-up live.</param>
/// <param name="CanUnlink">Whether the card offers to unlink (Settings: yes; the first start: no).</param>
public sealed record CloudLinkCard(CloudLink? Link, string CloudUrl, bool CanUnlink)
{
    public string SignUpUrl => $"{CloudUrl}/account/signup";

    public string PortalUrl => $"{CloudUrl}/account";
}
