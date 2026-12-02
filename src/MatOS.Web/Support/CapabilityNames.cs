using MatOS.Core.Catalog;

namespace MatOS.Web.Support;

/// <summary>
/// A capability of the bindings (MatDesign docs/PLATFORM.md contract 2) in plain words and with an icon of the sprite, for the page of an app. It knows the
/// capabilities, never an app: whoever provides one is read from the binding. An unknown capability keeps its own name.
/// </summary>
public static class CapabilityNames
{
    public static string Label(string capability) => capability switch
    {
        Capabilities.IdentityOidc => "Sign-in",
        Capabilities.MailSmtp => "Mail",
        Capabilities.WebRoute => "Address",
        Capabilities.AiOpenAi => "AI",
        Capabilities.AiTools => "Tools for the AI",
        Capabilities.ShellEmbed => "Window",
        Capabilities.Notify => "Notifications",
        _ => capability,
    };

    public static string Icon(string capability) => capability switch
    {
        Capabilities.IdentityOidc => "key",
        Capabilities.MailSmtp => "mail",
        Capabilities.WebRoute => "globe",
        Capabilities.AiOpenAi or Capabilities.AiTools => "sparkles",
        Capabilities.ShellEmbed => "monitor",
        Capabilities.Notify => "bell",
        _ => "plug",
    };
}
