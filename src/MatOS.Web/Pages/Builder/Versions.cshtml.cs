using MatOS.Core.Builder;
using MatOS.Core.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Web.Pages.Builder;

/// <summary>Every version of a built app, newest first, with what was asked, what came of it and its checklist; two of them compared.</summary>
public class VersionsModel : BuilderPageModel
{
    public VersionsModel(BuilderService builder, JobService jobs) : base(builder, jobs)
    {
    }

    public override string ActiveTab => "versions";

    public IReadOnlyList<int> BuiltNumbers { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(long id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        BuiltNumbers = App.Versions.Where(v => v.State == BuildState.Built).Select(v => v.Number).OrderByDescending(v => v).ToList();
        return Page();
    }
}
