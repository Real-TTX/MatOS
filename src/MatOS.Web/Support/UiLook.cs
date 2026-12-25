using System.Security.Claims;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;
using Microsoft.AspNetCore.Html;

namespace MatOS.Web.Support;

/// <summary>The look of the account in the markup. Apart from <c>Ui.cs</c>, which MatOS.Services links too: the services know no accounts of MatOS and no looks.</summary>
public static partial class Ui
{
    /// <summary>
    /// The look the person chose, on the <c>&lt;html&gt;</c> of every layout but the first start's (<c>data-os-look</c>, <see cref="Looks"/>): the stylesheets of a look (<c>css/retro.css</c>,
    /// <c>css/os-retro.css</c>) apply under it only. The look of MatOS writes nothing. <c>data-look</c> beside it is the toolkit's.
    /// </summary>
    public static IHtmlContent? LookAttribute(ClaimsPrincipal user)
        => user.GetLook() is var look && look != Looks.Default ? new HtmlString($"data-os-look=\"{look}\"") : null;

    public static partial class Chrome
    {
        /// <summary>The look Retro: its taskbar (<c>--os-chrome</c> in <c>css/os-retro.css</c>).</summary>
        public const string RetroLight = "#c0c0c0";
        public const string RetroDark = "#3a3a3e";

        /// <summary>The look Modern: its taskbar, solid (<c>--os-chrome</c> in <c>css/os-modern.css</c>).</summary>
        public const string ModernLight = "#eef3f9";
        public const string ModernDark = "#1f2226";

        public static (string Light, string Dark) Of(string look) => look switch
        {
            Looks.Retro => (RetroLight, RetroDark),
            Looks.Modern => (ModernLight, ModernDark),
            _ => (Light, Dark),
        };
    }
}
