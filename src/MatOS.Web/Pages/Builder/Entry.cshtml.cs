using MatOS.Core.Builder;
using MatOS.Core.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Web.Pages.Builder;

/// <summary>
/// What MatOS writes for a built app (never the AI): the catalog entry with its compose file, of the version the app is on, what it is made of in words (the services,
/// the volumes, the options, what it uses of the family), and what changes for the installed app when it runs an older version.
/// </summary>
public class EntryModel : BuilderPageModel
{
    public EntryModel(BuilderService builder, JobService jobs) : base(builder, jobs)
    {
    }

    public override string ActiveTab => "entry";

    public string? Entry { get; private set; }

    /// <summary>The entry the installed app runs, compared with the one of the version the app is on (when they differ).</summary>
    public IReadOnlyList<FileChange> Changes { get; private set; } = [];

    public BuilderSwitches Switches { get; private set; } = BuilderSwitches.None;

    public async Task<IActionResult> OnGetAsync(long id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        Entry = Builder.RenderEntry(App);
        Switches = BuilderService.SwitchesOf(App, App.Versions.FirstOrDefault(v => v.Number == App.CurrentVersion));
        if (Waits && Entry is not null && Builder.RenderEntry(App, App.AppliedVersion) is { } applied)
        {
            var name = BuiltEntry.CatalogId(App.Slug) + ".yml";
            Changes = TextDiff.Compare(new Dictionary<string, string> { [name] = applied }, new Dictionary<string, string> { [name] = Entry });
        }

        return Page();
    }
}
