using MatOS.Core.Builder;
using MatOS.Core.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Builder;

/// <summary>What a version changed: every file that differs from the version it was asked on, line by line (read from the zips in the app's volume).</summary>
public class VersionModel : PageModel
{
    private readonly BuilderService _builder;

    public VersionModel(BuilderService builder)
    {
        _builder = builder;
    }

    public BuiltApp App { get; private set; } = default!;

    public BuiltVersion Version { get; private set; } = default!;

    /// <summary>The version it is compared with, or null for the first one (every file is new).</summary>
    public int? Before { get; private set; }

    public IReadOnlyList<FileChange> Changes { get; private set; } = [];

    /// <summary>Why the files could not be read, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether the version it is compared with was chosen (the page Versions), not the one it was asked on.</summary>
    public bool Chosen { get; private set; }

    public async Task<IActionResult> OnGetAsync(long id, int n, int? from)
    {
        var ct = HttpContext.RequestAborted;
        if (await _builder.GetAsync(id, ct) is not { } app || app.Versions.FirstOrDefault(v => v.Number == n && v.State == BuildState.Built) is not { } version)
        {
            return NotFound();
        }

        App = app;
        Version = version;
        Chosen = from is { } f && f != n && app.Versions.Any(v => v.Number == f && v.State == BuildState.Built);
        Before = Chosen ? from : version.BasedOn ?? app.Versions.Where(v => v.Number < n && v.State == BuildState.Built).Select(v => (int?)v.Number).Max();
        try
        {
            var after = await _builder.ReadTreeAsync(app, n, ct);
            var before = Before is { } b ? await _builder.ReadTreeAsync(app, b, ct) : new Dictionary<string, string>();
            Changes = TextDiff.Compare(before, after);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or InvalidDataException)
        {
            Problem = "The source could not be read from the volume: " + ex.Message;
        }

        return Page();
    }
}
