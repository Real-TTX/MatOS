using MatOS.Core.Integrations;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace MatOS.Web.Controls;

/// <summary>
/// The menus a page shows in the status bar of the home screen while its window is in front (MatDesign docs/PLATFORM.md "The menus of the window in front"): a
/// <c>&lt;template data-app-menu&gt;</c> with the JSON of <see cref="AppMenus.ToJson"/>. A template is never run or shown; js/window-mode.js sends it to the home screen.
/// Usage: <c>&lt;app-menu model="SettingsMenu.For(...)" /&gt;</c>. Nothing is written when no menu is left after the rules.
/// </summary>
[HtmlTargetElement("app-menu", TagStructure = TagStructure.WithoutEndTag)]
public sealed class AppMenuTagHelper : TagHelper
{
    public IEnumerable<AppMenu>? Model { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        var menus = AppMenus.Clean(Model);
        if (menus.Count == 0)
        {
            output.SuppressOutput();
            return;
        }

        output.TagName = "template";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Attributes.SetAttribute("data-app-menu", string.Empty);
        // The encoder of System.Text.Json writes < > & ' " as < and so on: the text cannot close the template or start a character reference.
        output.Content.SetHtmlContent(AppMenus.ToJson(menus));
    }
}
