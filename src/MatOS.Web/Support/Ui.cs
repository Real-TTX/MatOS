using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;
using Microsoft.AspNetCore.Html;

namespace MatOS.Web.Support;

/// <summary>Small helpers for the markup of the toolkit: icons and the logo tile.</summary>
public static partial class Ui
{
    [GeneratedRegex("^[a-z0-9-]+$")]
    private static partial Regex NameRegex();

    /// <summary>An icon from the page's inline sprite. The name must exist in <c>matui-icons.svg</c> (a unit test checks the pages).</summary>
    public static IHtmlContent Icon(string name, string? extraClass = null)
    {
        if (!NameRegex().IsMatch(name))
        {
            throw new ArgumentException($"'{name}' is not an icon name.", nameof(name));
        }

        var cls = string.IsNullOrEmpty(extraClass) ? "mat-icon" : $"mat-icon {extraClass}";
        return new HtmlString($"<svg class=\"{cls}\" aria-hidden=\"true\" focusable=\"false\"><use href=\"#mat-i-{name}\"></use></svg>");
    }

    /// <summary>
    /// The logo of MatOS in the tile of the toolkit (<c>mat-logo</c>): its own picture, the planet with its orbit, which the toolkit's logo allows in place of a glyph.
    /// The picture has its own rounded corners, so the tile is transparent (<c>mv-logo</c>).
    /// </summary>
    public static IHtmlContent Logo(string size = "md")
        => new HtmlString($"<span class=\"mat-logo mat-logo--{size} mv-logo\" role=\"img\" aria-label=\"{App.Name}\"><img src=\"/img/logo.svg\" alt=\"\" width=\"128\" height=\"128\" /></span>");

    /// <summary>
    /// The look the person chose, on the <c>&lt;html&gt;</c> of every layout but the first start's (<c>data-os-look</c>, <see cref="Looks"/>): the stylesheets of a look (<c>css/retro.css</c>,
    /// <c>css/os-retro.css</c>) apply under it only. The look of MatOS writes nothing. <c>data-look</c> beside it is the toolkit's.
    /// </summary>
    public static IHtmlContent? LookAttribute(ClaimsPrincipal user)
        => user.GetLook() is var look && look != Looks.Default ? new HtmlString($"data-os-look=\"{look}\"") : null;

    /// <summary>The first letters of a name, for an avatar.</summary>
    public static string Initials(string name)
        => string.Concat(name.Split([' ', '-', '_'], StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

    /// <summary>Text with the characters of HTML escaped, for the few places that build markup in C#.</summary>
    public static string Encode(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    /// <summary>How the toolkit's registry knows MatOS (the accent itself comes from <c>data-app</c> in <c>matui.css</c>).</summary>
    public static class App
    {
        public const string Id = "matos";
        public const string Name = "MatOS";
        public const string Tagline = "Your apps. Your universe.";

        /// <summary>The accent as the toolkit registry has it; it colours the bar of the browser. A unit test compares it with <c>matui.css</c>.</summary>
        public const string Accent = "#8558ec";
    }

    /// <summary>
    /// The colour of the bar of the browser on the home screen, and of the title bar of MatOS installed as an app: the colour of its status bar, so the two
    /// read as one bar (<c>--os-chrome</c> in <c>css/os.css</c>, which <c>js/os.js</c> keeps current after the first paint; a unit test holds them together).
    /// </summary>
    public static class Chrome
    {
        public const string Light = "#f6f6f8";
        public const string Dark = "#1c1c20";

        /// <summary>The look Retro: its taskbar (<c>--os-chrome</c> in <c>css/os-retro.css</c>).</summary>
        public const string RetroLight = "#c0c0c0";
        public const string RetroDark = "#3a3a3e";

        public static (string Light, string Dark) Of(string look) => look == Looks.Retro ? (RetroLight, RetroDark) : (Light, Dark);
    }
}
