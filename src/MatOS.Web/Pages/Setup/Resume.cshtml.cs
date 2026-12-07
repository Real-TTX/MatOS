using MatOS.Core.Configuration;
using MatOS.Core.Setup;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Setup;

/// <summary>
/// *Setup assistant* of the menus (docs/ARCHITECTURE.md "The first start"): goes where the first start stands, its progress screen with every line, Try
/// again and the way on to the account and the mail, or *Getting started* for a MatOS set up before the runs (<see cref="SetupFlow.ResumeTarget"/>). It
/// replaces the old wizard (/Wizard, which still leads here).
/// </summary>
public class ResumeModel : PageModel
{
    private readonly SystemConfigService _config;

    public ResumeModel(SystemConfigService config) => _config = config;

    public async Task<IActionResult> OnGetAsync()
        => Redirect(SetupFlow.ResumeTarget(await _config.GetAsync(HttpContext.RequestAborted)));
}
